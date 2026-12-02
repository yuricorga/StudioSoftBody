using System;
using System.Collections.Generic;
using System.Diagnostics;
using Studio;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace StudioSoftBody
{
    // A local contact world, independent of any navigation
    // graph. Proxies exist only for queries: never leave them in physics steps.
    internal sealed class C2Environment : IDisposable
    {
        // Raw current-sample geometry, before correction sums or soft limits.
        // The sample sphere bounds the local patch associated with this plane.
        internal struct BodyEnvelopeContact
        {
            internal Collider Surface;
            internal Vector3 Normal, Point, SampleCentre;
            internal float Depth, SampleRadius;
        }

        // A contact measured at an actual posed skin sample. It is a finite
        // local patch, not a half-space for a conservative breast sphere.
        internal struct SoftContactPatch
        {
            internal Collider Surface;
            internal Vector3 Normal, Point, SampleCentre;
            internal float Depth, Radius;
            internal Bounds Bounds;
        }

        private const float Skin = .025f, LocalRadius = 9f, GroundDot = .642788f;
        private const int MaxProxies = 192, MaxMeshVertices = 65535;
        private sealed class ItemRecord
        {
            internal OCIItem Item;
            internal Transform Root;
            internal int Id, Seen, Sources, Contacts, Native, Proxies, Skinned;
            internal int Hidden, Helpers, Far, Unsupported, Capacity, Large, Failed;
            internal bool Persistent, NearVisible, HasBounds;
            internal int VisibilityFrame = -1;
            internal bool VisibleNow;
            internal Bounds Bounds;
        }
        private sealed class Surface
        {
            internal MeshFilter Filter;
            internal Renderer Renderer;
            internal SkinnedMeshRenderer Skin;
            // Baked is the mesh the proxy holds; Spare receives the next bake.
            internal Mesh Mesh, Baked, Spare;
            internal MeshCollider Proxy;
            internal int Id, Seen, ItemId;
            internal float NextBake;
            internal Transform[] Bones;
            internal Matrix4x4[] BonePose;
            internal bool[] BonePresent;
            internal float[] BlendWeights;
            internal Transform PoseRoot, SourceParent;
            internal ItemRecord Owner;
            // Renderer lossy scale the skin proxy was fitted to (see FitSkinProxy).
            internal Vector3 BakeScale;
            internal bool HasPoseSnapshot, ValidationValid;
            internal int ValidationFrame = -1, IdentityGeneration = -1;
        }
        private sealed class CharacterPart
        {
            internal Transform Start, End;
            internal CapsuleCollider Proxy;
            internal float Radius;
            internal Vector3 LastA, LastB, LastScale;
            internal float LastSize;
            internal bool HasPose;
        }
        private sealed class CharacterRecord
        {
            internal int Id, Seen;
            internal OCIChar Actor;
            internal Transform Root, Rig, LeftShoulder, RightShoulder;
            internal float ShoulderWidth;
            internal readonly List<CharacterPart> Parts = new List<CharacterPart>();
        }
        private sealed class OwnHandPart
        {
            internal Transform Start, End;
            internal Collider Proxy;
            internal bool Palm, Thumb;
            internal float ReferenceLength;
            internal Vector3 LastA, LastB, LastScale;
            internal float LastRadius;
            internal bool HasPose;
        }
        private sealed class OwnHand
        {
            internal Transform Wrist, Index, Middle, Little;
            internal readonly Transform[] Joints = new Transform[20];
            internal readonly string[] Names = new string[20];
            internal readonly List<OwnHandPart> Parts = new List<OwnHandPart>(18);
            internal OwnHand(string side)
            {
                for (int f = 0; f < OwnFingerFamilies.Length; ++f)
                    for (int s = 0; s < 4; ++s)
                        Names[f * 4 + s] = "cf_j_" + OwnFingerFamilies[f] + "0" + (s + 1) + "_" + side;
            }
        }

        private readonly Transform actorRoot;
        private readonly OCIChar ownActor;
        private readonly int ownActorId;
        private readonly C2CharacterGeometry measuredCharacters;
        private readonly C2CharacterContactMeshes nativeCharacters;
        private const int MaxOwnHandParts = 36, MaxOwnHandSearch = 128, MaxOwnHandScopes = 16;
        private static readonly string[] OwnFingerFamilies = { "thumb", "index", "middle", "ring", "little" };
        private readonly OwnHand[] ownHands = { new OwnHand("L"), new OwnHand("R") };
        private readonly Transform[] ownHandSearch = new Transform[MaxOwnHandSearch];
        private readonly Transform[] ownHandCandidateJoints = new Transform[40];
        private readonly HashSet<int> ownHandProxyIds = new HashSet<int>();
        private readonly int[] ownHandScopeDepths = new int[MaxOwnHandScopes];
        private int ownHandScopeCount, softSurfaceAdmissionDepth, ownHandParts, ownHandEnabled;
        private Transform ownHandRig;
        private float nextOwnHandRefresh;
        private string ownHandNote = "own hands pending";
        private SphereCollider envelopeProbe;
        private SphereCollider softProbe;
        private CapsuleCollider blockingProbe;
        private Collider blockingSurface;
        private Vector3 blockingLocalNormal, blockingNormal;
        private int blockingChecks;
        private int softFrame = -1, softQueries, softPatches, softRejected, softCandidates;
        private bool softDeferred;
        private long softCallStarted;
        private double softElapsedMs;
        private const int MaxSoftQueries = 128;
        private const double MaxSoftSeconds = .004;
        private const int MaxSoftRegions = 32, MaxSoftRegionCandidates = 256;
        private readonly Bounds[] softSingleRegion = new Bounds[1];
        private readonly Collider[] softRegionCandidates = new Collider[MaxSoftRegions * MaxSoftRegionCandidates];
        private readonly float[] softRegionScores = new float[MaxSoftRegions * MaxSoftRegionCandidates];
        private readonly int[] softRegionCounts = new int[MaxSoftRegions];
        private int softRegionCursor;
        private int envelopeFrame = -1, envelopeQueries;
        private int envelopeRawHits, envelopeAdmittedHits, envelopePenetrationTests, envelopePenetrationPlanes;
        private int envelopeFallbackCasts, envelopeFallbackPlanes, envelopeRejectedDepth;
        private bool envelopeLimited;
        private const int MaxEnvelopeQueries = 48;
        private readonly List<Surface> surfaces = new List<Surface>();
        private readonly Dictionary<int, Surface> byFilter = new Dictionary<int, Surface>();
        private readonly Stack<Transform> inventory = new Stack<Transform>();
        private readonly HashSet<int> visited = new HashSet<int>();
        private readonly Dictionary<int, ItemRecord> items = new Dictionary<int, ItemRecord>();
        private readonly Dictionary<int, ItemRecord> itemRoots = new Dictionary<int, ItemRecord>();
        private IEnumerator<KeyValuePair<int, ObjectCtrlInfo>> itemIterator;
        private readonly HashSet<int> failedMeshes = new HashSet<int>();
        private readonly RaycastHit[] hits = new RaycastHit[128];
        private readonly RaycastHit[] largeHits = new RaycastHit[512];
        private readonly Collider[] overlaps = new Collider[128];
        private readonly Collider[] largeOverlaps = new Collider[512];
        private readonly HashSet<int> proxyIds = new HashSet<int>();
        private readonly HashSet<int> proxyObjectIds = new HashSet<int>();
        private readonly Dictionary<int, CharacterRecord> characters = new Dictionary<int, CharacterRecord>();
        private readonly HashSet<int> characterProxyIds = new HashSet<int>();
        private readonly List<Collider> scopeProxies = new List<Collider>(MaxProxies + MaxContactCharacters * 15);
        private readonly List<Collider> nativeSuppressedCharacters = new List<Collider>();
        private int nativeCollisionDepth;
        private readonly List<int> staleCharacters = new List<int>(MaxContactCharacters);
        private readonly List<int> removedItems = new List<int>();
        private readonly List<ItemRecord> publishedItems = new List<ItemRecord>();
        private readonly Dictionary<int, bool> admissionCache = new Dictionary<int, bool>(256);
        private int admissionFrame = -1, geometryRevision;
        private int perfFrame = -1, framePhysicsQueries, frameScopes, frameProxyToggles, frameCharacterRefits;
        private long scopeStarted, totalPhysicsQueries, totalBakes, totalCooks, unchangedSkinChecks;
        private double tickLastMs, tickMaxMs, physicsFrameMs, physicsQueryMaxMs, scopeMaxMs;
        private double bakeLastMs, bakeMaxMs, cookLastMs, cookMaxMs;
        private int generation, validateCursor, queryDepth, lastSceneSignature;
        private float nextInventory, verticalSpeed, contactGroundY = 1f;
        private float airborneSeconds, lastLandingSpeed;
        private Vector3 centre, lastSafePosition, airPlanarVelocity;
        private bool disposed, sweepStarted, initialInventoryComplete, sceneSignatureKnown, hasSafePosition, wasGrounded, saturated;
        private int rejectedMeshes, failedMeshCount;
        private int skippedCapacity, skippedLarge, skippedFailed, sweepCapacity, sweepLarge, sweepFailed;
        private Collider stepCollider;
        private Vector3 stepLocalPoint;
        private bool stepSupportActive;
        private float stepStartY, stepLiftLimit, frameStepTime;
        private string stepDiagnostic;
        private int cookFrame = -1, registryChanges, completedGeneration;
        private bool registryInterrupted;
        private string itemCoverage = "Workspace item inventory pending";
        private string itemDetails = "";
        private int contactQueryFrame = -1, contactQueries;
        private long contactStarted;
        private double contactElapsedMs;
        private bool contactRefinementDeferred;
        private const int MaxContactQueries = 288, MaxContactCharacters = 16;
        private int footQueryFrame = -1, footQueries;

        internal bool IsBuilding { get { return !disposed && (inventory.Count > 0 || itemIterator != null); } }
        internal int ProxyCount { get { return surfaces.Count; } }
        internal string LastNote { get; private set; }
        internal bool HasSafeSupport { get { return hasSafePosition; } }
        internal bool IsGrounded { get { return wasGrounded; } }
        internal float VerticalSpeed { get { return verticalSpeed; } }
        internal float AirborneSeconds { get { return airborneSeconds; } }
        internal float LastLandingSpeed { get { return lastLandingSpeed; } }
        internal Vector3 BlockingNormal { get { return blockingNormal; } }
        internal bool ContactRefinementAllowed
        {
            get
            {
                StartContactFrame();
                bool allowed = contactQueries < MaxContactQueries && Stopwatch.GetTimestamp() - contactStarted <= Stopwatch.Frequency * .004;
                if (!allowed) contactRefinementDeferred = true;
                return allowed;
            }
        }
        internal Vector3 LastSafeSupport { get { return lastSafePosition; } }
        internal string ItemCoverageNote { get { return itemCoverage; } }
        internal string ItemDetailsNote { get { return itemDetails; } }
        internal int InventoryVersion { get { return completedGeneration; } }
        internal int GeometryRevision { get { return geometryRevision; } }
        internal string CharacterCoverage { get { return measuredCharacters.Note+"; "+nativeCharacters.Note; } }
        internal string EnvelopeNote { get { return "body envelope " + envelopeQueries + "/" + MaxEnvelopeQueries +
            " physics calls; overlap raw/admitted " + envelopeRawHits + "/" + envelopeAdmittedHits +
            ", MTD tests/planes " + envelopePenetrationTests + "/" + envelopePenetrationPlanes +
            ", sheet casts/planes " + envelopeFallbackCasts + "/" + envelopeFallbackPlanes +
            (envelopeRejectedDepth > 0 ? ", implausible MTD " + envelopeRejectedDepth : "") +
            (envelopeLimited ? "; incomplete/budget-limited" : ""); } }
        internal string SoftContactNote { get { return "skin contacts " + softPatches + ", candidates " + softCandidates +
            ", physics " + softQueries + "/" + MaxSoftQueries + ", elapsed " +
            Milliseconds(softElapsedMs) +
            "ms, rejected " + softRejected + (softDeferred ? "; partial/budget-limited" : "") + "; " + ownHandNote; } }
        internal bool SoftContactDeferred { get { StartSoftFrame(); return softDeferred; } }
        internal int SoftContactQueriesRemaining
        {
            get { return SoftWorkAvailable() ? MaxSoftQueries - softQueries : 0; }
        }
        internal string PerformanceNote
        {
            get
            {
                return "environment tick last/max " + Milliseconds(tickLastMs) + "/" + Milliseconds(tickMaxMs) +
                    "ms; physics " + framePhysicsQueries + " calls " + Milliseconds(physicsFrameMs) + "ms, worst call " + Milliseconds(physicsQueryMaxMs) +
                    "ms; scopes " + frameScopes + ", toggles " + frameProxyToggles + ", body refits " + frameCharacterRefits +
                    "; worst scope " + Milliseconds(scopeMaxMs) + "ms; bakes/cooks " + totalBakes + "/" + totalCooks +
                    ", bake last/max " + Milliseconds(bakeLastMs) + "/" + Milliseconds(bakeMaxMs) +
                    "ms, cook last/max " + Milliseconds(cookLastMs) + "/" + Milliseconds(cookMaxMs) +
                    "ms; unchanged skin checks " + unchangedSkinChecks + "; total physics " + totalPhysicsQueries + "; " + SoftContactNote;
            }
        }
        private static string Milliseconds(double value)
        { return value.ToString("F2", System.Globalization.CultureInfo.InvariantCulture); }
        internal string CoverageNote
        {
            get
            {
                int capacity = Mathf.Max(skippedCapacity, sweepCapacity);
                int large = Mathf.Max(skippedLarge, sweepLarge);
                int failed = Mathf.Max(skippedFailed, sweepFailed);
                if (capacity + large + failed == 0)
                    return (initialInventoryComplete ? "Local mesh inventory complete" : "Local contacts are still being prepared") + "; " + itemCoverage;
                return "Incomplete contacts: " + capacity + " over surface limit; " + large + " oversized meshes; " + failed + " unusable meshes; " + itemCoverage;
            }
        }

        internal C2Environment(OCIChar owner)
        {
            if (owner == null) throw new ArgumentNullException("owner");
            ownActor = owner;
            ownActorId = -1;
            Studio.Studio studio = Singleton<Studio.Studio>.Instance;
            if (studio != null && studio.dicObjectCtrl != null)
                foreach (KeyValuePair<int, ObjectCtrlInfo> row in studio.dicObjectCtrl)
                    if (ReferenceEquals(row.Value, owner)) { ownActorId = row.Key; break; }
            actorRoot = owner.charInfo != null ? owner.charInfo.transform : null;
            measuredCharacters = new C2CharacterGeometry(actorRoot, RegisterMeasuredCharacter, RemoveMeasuredCharacter,
                delegate { geometryRevision++; });
            nativeCharacters = new C2CharacterContactMeshes(owner);
            LastNote = "Preparing nearby scene contacts";
        }

        internal void Tick(float dt, Vector3 position)
        {
            if (disposed || !Finite(position)) return;
            StartPerformanceFrame();
            long started = Stopwatch.GetTimestamp();
            try
            {
                TickCore(dt, position);
                // Cached character meshes get an independent soft1.2ms slice.
                measuredCharacters.Tick(position, Stopwatch.GetTimestamp() + (long)(Stopwatch.Frequency * .0012));
                // Exact numeric surfaces have an independent bounded discovery
                // slice, and do not depend on FinalIK/fallback capsule readiness.
                nativeCharacters.Tick(position, Stopwatch.GetTimestamp() + (long)(Stopwatch.Frequency * .0012));
            }
            finally
            {
                tickLastMs = ElapsedMilliseconds(started);
                tickMaxMs = Math.Max(tickMaxMs, tickLastMs);
            }
        }

        private void TickCore(float dt, Vector3 position)
        {
            if (disposed || !Finite(position)) return;
            centre = position;
            int signature = SceneSignature();
            if (sceneSignatureKnown && signature != lastSceneSignature) Clear();
            lastSceneSignature = signature;
            sceneSignatureKnown = true;
            if (inventory.Count == 0 && itemIterator == null && Time.unscaledTime >= nextInventory) StartInventory();
            long deadline = Stopwatch.GetTimestamp() + (long)(Stopwatch.Frequency * .0012);
            int work = 0;
            // Workspace registration is separate from Unity scene membership:
            // Studio can keep added items in DontDestroyOnLoad, which is absent
            // from SceneManager.GetSceneAt(). Register first so item ownership
            // is known even if a normal scene root reaches the same transform.
            while (itemIterator != null && work++ < 32 && Stopwatch.GetTimestamp() < deadline)
            {
                try
                {
                    if (!itemIterator.MoveNext()) { itemIterator.Dispose(); itemIterator = null; break; }
                    KeyValuePair<int, ObjectCtrlInfo> row = itemIterator.Current;
                    OCIChar other = row.Value as OCIChar;
                    if (other != null) { RegisterCharacter(row.Key, other); continue; }
                    OCIItem prop = row.Value as OCIItem;
                    if (prop == null || prop.objectItem == null) continue;
                    ItemRecord record;
                    if (!items.TryGetValue(row.Key, out record) || !ReferenceEquals(record.Item, prop))
                    { record = new ItemRecord { Id = row.Key, Item = prop }; items[row.Key] = record; }
                    if (record.Root != null && record.Root != prop.objectItem.transform) itemRoots.Remove(record.Root.GetInstanceID());
                    record.Root = prop.objectItem.transform;
                    record.Seen = generation;
                    record.Sources = record.Contacts = record.Native = record.Proxies = record.Skinned = 0;
                    record.Hidden = record.Helpers = record.Far = record.Unsupported = record.Capacity = record.Large = record.Failed = 0;
                    record.NearVisible = record.HasBounds = false;
                    record.Persistent = String.Equals(record.Root.gameObject.scene.name, "DontDestroyOnLoad", StringComparison.Ordinal);
                    itemRoots[record.Root.GetInstanceID()] = record;
                    inventory.Push(record.Root);
                }
                catch (InvalidOperationException)
                {
                    itemIterator.Dispose(); itemIterator = null;
                    registryInterrupted = true; registryChanges++;
                }
            }
            work = 0;
            while (itemIterator == null && inventory.Count > 0 && work++ < 96 && Stopwatch.GetTimestamp() < deadline)
            {
                Transform t = inventory.Pop();
                if (t == null || !visited.Add(t.GetInstanceID())) continue;
                ItemRecord owner = ItemOwner(t);
                if (!t.gameObject.activeInHierarchy || owner != null && !ItemVisible(owner))
                { if (owner != null) owner.Hidden++; continue; }
                if (IgnoredAncestry(t)) { if (owner != null) owner.Helpers++; continue; }
                // Push before building: a failed mesh must not hide child geometry.
                for (int i = t.childCount - 1; i >= 0; --i) inventory.Push(t.GetChild(i));
                MeshFilter filter = t.GetComponent<MeshFilter>();
                Renderer renderer = t.GetComponent<Renderer>();
                if (renderer == null) continue;
                if (owner != null) owner.Sources++;
                if (!renderer.enabled) { if (owner != null) owner.Hidden++; continue; }
                if (!Near(renderer.bounds)) { if (owner != null) owner.Far++; continue; }
                if (SkyRenderer(renderer)) { if (owner != null) owner.Helpers++; continue; }
                if (SelectionLayer(t.gameObject.layer) && owner == null) continue;
                SkinnedMeshRenderer skin = renderer as SkinnedMeshRenderer;
                // Deforming scenery is snapshotted only when it is an explicit
                // workspace item, never through a character/accessory renderer.
                Mesh mesh = skin != null ? owner != null ? skin.sharedMesh : null : filter != null ? filter.sharedMesh : null;
                if (mesh == null) { if (owner != null) owner.Unsupported++; continue; }
                if (owner != null)
                {
                    owner.NearVisible = true;
                    if (!owner.HasBounds) { owner.Bounds = renderer.bounds; owner.HasBounds = true; }
                    else owner.Bounds.Encapsulate(renderer.bounds);
                }
                if (owner != null && skin != null) owner.Skinned++;
                Surface old;
                int id = skin != null ? skin.GetInstanceID() : filter.GetInstanceID();
                if (byFilter.TryGetValue(id, out old))
                {
                    old.Seen = generation;
                    if (!RefreshSurface(old)) RemoveSurface(old);
                    else if (owner != null) { owner.Contacts++; owner.Proxies++; }
                    continue;
                }
                MeshCollider original = skin == null ? t.GetComponent<MeshCollider>() : null;
                if (original != null && original.enabled && !original.isTrigger && original.sharedMesh == mesh && Admitted(original))
                { if (owner != null) { owner.Contacts++; owner.Native++; } continue; }
                if (failedMeshes.Contains(mesh.GetInstanceID())) { sweepFailed++; if (owner != null) owner.Failed++; continue; }
                if (surfaces.Count >= MaxProxies) { rejectedMeshes++; sweepCapacity++; if (owner != null) owner.Capacity++; continue; }
                if (mesh.vertexCount > MaxMeshVertices) { rejectedMeshes++; sweepLarge++; if (owner != null) owner.Large++; continue; }
                // Unity mesh cooking is synchronous. Stop after the first new
                // mesh; the untouched traversal stack resumes next frame.
                cookFrame = Time.frameCount;
                bool added = AddSurface(id, filter, renderer, skin, mesh, owner);
                if (owner != null) { if (added) { owner.Contacts++; owner.Proxies++; } else owner.Failed++; }
                break;
            }
            if (inventory.Count == 0 && itemIterator == null && sweepStarted)
            {
                for (int i = surfaces.Count - 1; i >= 0; --i)
                    if (surfaces[i].Seen != generation &&
                        (!registryInterrupted || !RefreshSurface(surfaces[i]))) RemoveSurface(surfaces[i]);
                staleCharacters.Clear();
                foreach (KeyValuePair<int, CharacterRecord> row in characters)
                    if (!CharacterVisible(row.Value) || !registryInterrupted && row.Value.Seen != generation) staleCharacters.Add(row.Key);
                foreach (int id in staleCharacters) RemoveCharacter(id);
                PublishItems();
                completedGeneration = generation;
                sweepStarted = false;
                if (!registryInterrupted) initialInventoryComplete = true;
                skippedCapacity = sweepCapacity; skippedLarge = sweepLarge; skippedFailed = sweepFailed;
                sweepCapacity = sweepLarge = sweepFailed = 0;
                nextInventory = Time.unscaledTime + (registryInterrupted ? .1f : .75f);
            }
            work = 0;
            while (surfaces.Count > 0 && work++ < 16 && Stopwatch.GetTimestamp() < deadline)
            {
                if (validateCursor >= surfaces.Count) validateCursor = 0;
                Surface surface = surfaces[validateCursor++];
                if (!RefreshSurface(surface)) RemoveSurface(surface);
                else if (surface.Skin != null && Time.unscaledTime >= surface.NextBake && cookFrame != Time.frameCount)
                {
                    // Bone-relative/shape changes, not a timer, require a mesh
                    // bake and synchronous PhysX recook. A static skinned map
                    // may cover the entire room: recooking it at 4Hz freezes
                    // frames even though its rendered shape never changed.
                    surface.NextBake = Time.unscaledTime + .25f;
                    if (!SkinPoseChanged(surface)) { unchangedSkinChecks++; continue; }
                    cookFrame = Time.frameCount;
                    if (!Rebake(surface)) RemoveSurface(surface);
                    break;
                }
            }
        }

        private int SceneSignature()
        {
            int value = SceneManager.sceneCount;
            for (int i = 0; i < SceneManager.sceneCount; ++i)
            {
                UnityEngine.SceneManagement.Scene scene = SceneManager.GetSceneAt(i);
                unchecked { value = value * 397 ^ scene.GetHashCode(); }
            }
            return value;
        }

        private void StartInventory()
        {
            inventory.Clear();
            visited.Clear();
            sweepCapacity = sweepLarge = sweepFailed = 0;
            registryInterrupted = false;
            generation++;
            for (int i = 0; i < SceneManager.sceneCount; ++i)
            {
                UnityEngine.SceneManagement.Scene scene = SceneManager.GetSceneAt(i);
                if (!scene.isLoaded) continue;
                GameObject[] roots = scene.GetRootGameObjects();
                for (int r = 0; r < roots.Length; ++r)
                    if (roots[r] != null) inventory.Push(roots[r].transform);
            }
            Studio.Studio studio = Singleton<Studio.Studio>.Instance;
            if (studio != null && studio.dicObjectCtrl != null) itemIterator = studio.dicObjectCtrl.GetEnumerator();
            sweepStarted = true;
        }

        // Studio's live visibility tree is authoritative, including hidden
        // folders. The serialized flag is only a fallback without a live node.
        internal static bool CharacterVisibleNow(OCIChar character)
        {
            if (character == null || character.charInfo == null || !character.charInfo.gameObject.activeInHierarchy) return false;
            TreeNodeObject node = character.treeNodeObject;
            int depth = 0;
            for (TreeNodeObject cursor = node; cursor != null; cursor = cursor.parent)
                if (++depth > 128 || !cursor.visible) return false;
            return node != null || character.objectInfo != null && character.objectInfo.visible;
        }

        // Character skins are never baked or cooked. A small set of measured
        // bone-attached capsules moves with the live skeleton and is enabled
        // only inside the same explicit query scopes as scenery proxies.
        private void RegisterCharacter(int id, OCIChar actor)
        {
            if (actor == null || actor.charInfo == null) return;
            Transform root = actor.charInfo.transform;
            if (ReferenceEquals(actor, ownActor) || root == actorRoot) return;
            if (CharacterVisibleNow(actor) &&
                (root.position - centre).sqrMagnitude <= LocalRadius * LocalRadius) measuredCharacters.Register(id, actor);
            if (actor.finalIK == null || actor.finalIK.references == null) return;
            CharacterRecord record;
            if (characters.TryGetValue(id, out record))
            {
                if (ReferenceEquals(record.Actor, actor) && record.Root == root && actor.charInfo.animBody != null &&
                    record.Rig == actor.charInfo.animBody.transform && record.Parts.Count > 0 && record.Parts[0].Start != null)
                { record.Seen = generation; return; }
                RemoveCharacter(id);
            }
            if (characters.Count >= MaxContactCharacters || !CharacterVisibleNow(actor) ||
                (root.position - centre).sqrMagnitude > LocalRadius * LocalRadius) return;
            var b = actor.finalIK.references;
            if (b.pelvis == null || b.head == null || b.leftUpperArm == null || b.rightUpperArm == null) return;
            record = new CharacterRecord { Id = id, Seen = generation, Actor = actor, Root = root,
                Rig = actor.charInfo.animBody != null ? actor.charInfo.animBody.transform : root,
                LeftShoulder = b.leftUpperArm, RightShoulder = b.rightUpperArm };
            characters.Add(id, record);
            geometryRevision++;
            float shoulder = Vector3.Distance(b.leftUpperArm.position, b.rightUpperArm.position);
            if (Single.IsNaN(shoulder) || Single.IsInfinity(shoulder) || shoulder < .05f) shoulder = .32f;
            record.ShoulderWidth = shoulder;
            Transform spine = b.spine != null && b.spine.Length > 0 ? b.spine[b.spine.Length - 1] : null;
            if (spine == null) spine = b.head.parent;
            AddCharacterPart(record, b.pelvis, spine, shoulder * .43f);
            AddCharacterPart(record, spine, b.head.parent, shoulder * .39f);
            AddCharacterPart(record, b.head.parent, b.head, shoulder * .28f);
            AddCharacterPart(record, b.leftUpperArm, b.leftForearm, shoulder * .135f);
            AddCharacterPart(record, b.rightUpperArm, b.rightForearm, shoulder * .135f);
            AddCharacterPart(record, b.leftForearm, b.leftHand, shoulder * .105f);
            AddCharacterPart(record, b.rightForearm, b.rightHand, shoulder * .105f);
            AddCharacterPart(record, b.leftThigh, b.leftCalf, shoulder * .235f);
            AddCharacterPart(record, b.rightThigh, b.rightCalf, shoulder * .235f);
            AddCharacterPart(record, b.leftCalf, b.leftFoot, shoulder * .16f);
            AddCharacterPart(record, b.rightCalf, b.rightFoot, shoulder * .16f);
            // Hands and feet use a short anatomical continuation; accessories
            // and Studio selection/picking boxes are deliberately not admitted.
            AddCharacterPart(record, b.leftHand, FirstAnatomicalChild(b.leftHand), shoulder * .095f);
            AddCharacterPart(record, b.rightHand, FirstAnatomicalChild(b.rightHand), shoulder * .095f);
            AddCharacterPart(record, b.leftFoot, FirstAnatomicalChild(b.leftFoot), shoulder * .115f);
            AddCharacterPart(record, b.rightFoot, FirstAnatomicalChild(b.rightFoot), shoulder * .115f);
        }

        private static Transform FirstAnatomicalChild(Transform bone)
        {
            if (bone == null) return null;
            for (int i = 0; i < bone.childCount; ++i)
            {
                Transform child = bone.GetChild(i);
                string name = child.name ?? "";
                if (name.IndexOf("middle", StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf("toes", StringComparison.OrdinalIgnoreCase) >= 0)
                    return child;
            }
            return null;
        }

        private void AddCharacterPart(CharacterRecord owner, Transform start, Transform end, float radius)
        {
            if (start == null || end == null || start == end || !Finite(start.position) || !Finite(end.position)) return;
            // Not parented under the other character (DynamicBone chains adopt
            // children; see C2CharacterGeometry.CreateVolume). Placed in world
            // space by EnableCharacterQueries.
            GameObject obj = new GameObject("C2.CharacterContact");
            obj.hideFlags = HideFlags.HideAndDontSave; obj.layer = 2;
            obj.transform.position = start.position;
            CapsuleCollider proxy = obj.AddComponent<CapsuleCollider>(); proxy.enabled = false; proxy.direction = 1;
            CharacterPart part = new CharacterPart { Start = start, End = end, Proxy = proxy, Radius = Mathf.Clamp(radius, .015f, .26f) };
            owner.Parts.Add(part);
            proxyIds.Add(proxy.GetInstanceID()); characterProxyIds.Add(proxy.GetInstanceID()); proxyObjectIds.Add(obj.GetInstanceID());
        }

        private bool CharacterVisible(CharacterRecord character)
        {
            if (character.Root == null || character.Actor == null || character.Actor.charInfo == null ||
                character.Actor.charInfo.transform != character.Root || !CharacterVisibleNow(character.Actor) ||
                (character.Root.position - centre).sqrMagnitude > LocalRadius * LocalRadius) return false;
            Studio.Studio studio = Singleton<Studio.Studio>.Instance; ObjectCtrlInfo current;
            return studio != null && studio.dicObjectCtrl != null && studio.dicObjectCtrl.TryGetValue(character.Id, out current) && ReferenceEquals(current, character.Actor);
        }

        private void EnableCharacterQueries()
        {
            foreach (CharacterRecord record in characters.Values)
            {
                if (!CharacterVisible(record)) continue;
                // A coarse torso capsule must not sit outside an available
                // measured skin shell and keep the hand hovering off its skin.
                if (measuredCharacters.HasBodyCoverage(record.Id, centre)) continue;
                float size = record.LeftShoulder != null && record.RightShoulder != null ?
                    Vector3.Distance(record.LeftShoulder.position, record.RightShoulder.position) / Mathf.Max(.05f, record.ShoulderWidth) : 1f;
                size = Mathf.Clamp(size, .35f, 3f);
                foreach (CharacterPart part in record.Parts)
                {
                    if (part.Proxy == null || part.Start == null || part.End == null) continue;
                    Vector3 a = part.Start.position, b = part.End.position, span = b - a;
                    if (!Finite(a) || !Finite(b) || span.sqrMagnitude < .000001f) continue;
                    Transform t = part.Proxy.transform; Vector3 scale = part.Start.lossyScale;
                    // Motor, feet, hands and shoulder checks can share the same
                    // skeleton pose. Avoid rewriting capsule shapes/transforms
                    // in every independent scope; animated endpoint changes
                    // still refit immediately, including later in this frame.
                    if (!part.HasPose || (a - part.LastA).sqrMagnitude > .0000000025f ||
                        (b - part.LastB).sqrMagnitude > .0000000025f ||
                        (scale - part.LastScale).sqrMagnitude > .00000001f || Mathf.Abs(size - part.LastSize) > .0001f ||
                        Vector3.Dot(t.up, span.normalized) < .99999f)
                    {
                        t.localScale = Vector3.one;
                        t.position = (a + b) * .5f; t.rotation = Quaternion.FromToRotation(Vector3.up, span.normalized);
                        float radius = part.Radius * size, height = span.magnitude + radius * 2f;
                        if (Mathf.Abs(part.Proxy.radius - radius) > .00005f) part.Proxy.radius = radius;
                        if (Mathf.Abs(part.Proxy.height - height) > .00005f) part.Proxy.height = height;
                        part.LastA = a; part.LastB = b; part.LastScale = scale; part.LastSize = size; part.HasPose = true;
                        frameCharacterRefits++;
                    }
                    part.Proxy.enabled = true; scopeProxies.Add(part.Proxy); frameProxyToggles++;
                }
            }
            frameProxyToggles += measuredCharacters.Enable(scopeProxies, centre);
        }

        private void RegisterMeasuredCharacter(Collider collider)
        {
            proxyIds.Add(collider.GetInstanceID()); characterProxyIds.Add(collider.GetInstanceID());
            proxyObjectIds.Add(collider.gameObject.GetInstanceID()); geometryRevision++;
        }
        private void RemoveMeasuredCharacter(Collider collider)
        {
            proxyIds.Remove(collider.GetInstanceID()); characterProxyIds.Remove(collider.GetInstanceID());
            proxyObjectIds.Remove(collider.gameObject.GetInstanceID()); geometryRevision++;
        }

        private void RemoveCharacter(int id)
        {
            measuredCharacters.Remove(id);
            CharacterRecord record;
            if (!characters.TryGetValue(id, out record)) return;
            foreach (CharacterPart part in record.Parts)
                if (part.Proxy != null)
                {
                    proxyIds.Remove(part.Proxy.GetInstanceID()); characterProxyIds.Remove(part.Proxy.GetInstanceID());
                    proxyObjectIds.Remove(part.Proxy.gameObject.GetInstanceID()); part.Proxy.enabled = false;
                    UnityEngine.Object.Destroy(part.Proxy.gameObject);
                }
            characters.Remove(id);
            geometryRevision++;
        }

        private bool CharacterSurface(Collider collider)
        { return collider != null && characterProxyIds.Contains(collider.GetInstanceID()); }

        internal bool IsOtherCharacterContact(Collider collider) { return CharacterSurface(collider); }
        internal bool CaptureCharacterMeshes(Bounds[] regions, int regionCount,
            List<C2CharacterContactMesh> output, List<string> exclusions)
        { return nativeCharacters.Capture(regions, regionCount, output, exclusions); }
        internal bool CaptureMouthMeshes(Bounds[] regions, int regionCount,
            List<C2CharacterContactMesh> output, List<string> exclusions)
        { return nativeCharacters.Capture(regions, regionCount, output, exclusions, true); }

        // Native skin capture obtains exact numeric character surfaces. Keep
        // legacy bone volumes out of its PhysX broad phase, including when the
        // capture is nested inside an ordinary motor/hand query scope.
        internal void BeginNativeCollisionQueries(bool includeOwnHands)
        {
            bool firstNativeScope = nativeCollisionDepth++ == 0;
            // Acquire our matching nested query before any suppression work
            // that could throw. Exporter cleanup must never close its caller's
            // existing motor/hand query if this Begin only partially completes.
            BeginContactQueries(includeOwnHands);
            if (firstNativeScope)
            {
                nativeSuppressedCharacters.Clear();
                foreach (Collider collider in scopeProxies)
                    if (collider != null && collider.enabled && CharacterSurface(collider))
                    { nativeSuppressedCharacters.Add(collider); collider.enabled = false; frameProxyToggles++; }
            }
        }
        internal void EndNativeCollisionQueries()
        {
            try { EndContactQueries(); }
            finally
            {
                if (nativeCollisionDepth > 0) nativeCollisionDepth--;
                if (nativeCollisionDepth == 0)
                {
                    try
                    {
                        if (queryDepth > 0)
                            foreach (Collider collider in nativeSuppressedCharacters)
                                if (collider != null && scopeProxies.Contains(collider) && CharacterSurface(collider))
                                { collider.enabled = true; frameProxyToggles++; }
                    }
                    finally { nativeSuppressedCharacters.Clear(); }
                }
            }
        }

        // These are a bounded skeleton measurement, not a second self mesh.
        // Three palm rails use the measured index-to-little knuckle width;
        // each phalanx uses its actual joint span. Anatomical thickness remains
        // an approximation. A missing tip gets a joint sphere, never a guessed
        // fingertip extension. No BakeMesh, MeshCollider or Rigidbody is added.
        private bool OwnActorCurrent()
        {
            if (ownActor == null || ownActor.charInfo == null || ownActor.charInfo.transform != actorRoot ||
                !CharacterVisibleNow(ownActor)) return false;
            Studio.Studio studio = Singleton<Studio.Studio>.Instance; ObjectCtrlInfo current;
            return studio != null && studio.dicObjectCtrl != null && studio.dicObjectCtrl.TryGetValue(ownActorId, out current) &&
                ReferenceEquals(current, ownActor);
        }

        internal bool IsOwnHandContact(Collider surface)
        { return surface != null && ownHandProxyIds.Contains(surface.GetInstanceID()); }

        private void RefreshOwnHands()
        {
            if (!OwnActorCurrent() || ownActor.finalIK == null || ownActor.finalIK.references == null) return;
            Transform rig = ownActor.charInfo.animBody != null ? ownActor.charInfo.animBody.transform : actorRoot;
            Transform left = ownActor.finalIK.references.leftHand, right = ownActor.finalIK.references.rightHand;
            bool identityChanged = rig != ownHandRig || left != ownHands[0].Wrist || right != ownHands[1].Wrist;
            if (!identityChanged && Time.unscaledTime < nextOwnHandRefresh) return;
            nextOwnHandRefresh = Time.unscaledTime + 2f;
            Array.Clear(ownHandCandidateJoints, 0, ownHandCandidateJoints.Length);
            bool limited = false;
            for (int h = 0; h < ownHands.Length; ++h)
            {
                OwnHand hand = ownHands[h]; Transform wrist = h == 0 ? left : right;
                bool valid = wrist != null && wrist.IsChildOf(rig) && wrist.IsChildOf(actorRoot);
                int pending = 0, visitedCount = 0;
                if (valid) ownHandSearch[pending++] = wrist;
                while (pending > 0 && visitedCount++ < MaxOwnHandSearch)
                {
                    Transform current = ownHandSearch[--pending]; ownHandSearch[pending] = null;
                    if (current == null || proxyObjectIds.Contains(current.gameObject.GetInstanceID())) continue;
                    for (int j = 0; j < hand.Names.Length; ++j)
                        if (String.Equals(current.name, hand.Names[j], StringComparison.Ordinal))
                        { ownHandCandidateJoints[h * 20 + j] = current; break; }
                    for (int c = current.childCount - 1; c >= 0; --c)
                    {
                        if (pending == ownHandSearch.Length) { limited = true; break; }
                        ownHandSearch[pending++] = current.GetChild(c);
                    }
                }
                if (pending > 0) limited = true;
                Array.Clear(ownHandSearch, 0, ownHandSearch.Length);
                bool changed = identityChanged || hand.Wrist != wrist;
                for (int j = 0; !changed && j < hand.Joints.Length; ++j)
                    changed = hand.Joints[j] != ownHandCandidateJoints[h * 20 + j];
                if (!changed) continue;
                RemoveOwnHand(hand);
                hand.Wrist = valid ? wrist : null;
                for (int j = 0; j < hand.Joints.Length; ++j) hand.Joints[j] = ownHandCandidateJoints[h * 20 + j];
                hand.Index = hand.Joints[4]; hand.Middle = hand.Joints[8]; hand.Little = hand.Joints[16];
                if (hand.Wrist == null) continue;
                if (hand.Index != null && hand.Little != null)
                {
                    AddOwnHandPart(hand, hand.Wrist, hand.Index, true, false);
                    AddOwnHandPart(hand, hand.Wrist, hand.Middle, true, false);
                    AddOwnHandPart(hand, hand.Wrist, hand.Little, true, false);
                }
                for (int f = 0; f < OwnFingerFamilies.Length; ++f)
                    for (int s = 0; s < 3; ++s)
                        AddOwnHandPart(hand, hand.Joints[f * 4 + s], hand.Joints[f * 4 + s + 1], false, f == 0);
            }
            ownHandRig = rig;
            Array.Clear(ownHandCandidateJoints, 0, ownHandCandidateJoints.Length);
            ownHandNote = "own hands " + ownHandParts + "/" + MaxOwnHandParts + " measured palm/finger primitives" +
                (limited ? "; hand hierarchy scan limited" : "");
        }

        private void AddOwnHandPart(OwnHand hand, Transform start, Transform end, bool palm, bool thumb)
        {
            if (start == null || start == end || ownHandParts >= MaxOwnHandParts ||
                !Finite(start.position) || end != null && !Finite(end.position) || palm && end == null) return;
            Transform measuredEnd = end != null ? end : start.parent;
            if (measuredEnd == null) return;
            float length = Vector3.Distance(start.position, measuredEnd.position);
            if (!Finite(length) || length < .001f || length > .25f) return;
            GameObject obj = new GameObject(palm ? "C2.OwnPalmContact" : "C2.OwnFingerContact");
            obj.hideFlags = HideFlags.HideAndDontSave; obj.layer = 2;
            // Query primitives are authored in metres. Keeping them under a scaled
            // bone introduces shear even after inverse-lossyScale compensation.
            obj.transform.localScale = Vector3.one;
            Collider proxy;
            if (end == null) proxy = obj.AddComponent<SphereCollider>();
            else
            {
                CapsuleCollider capsule = obj.AddComponent<CapsuleCollider>(); capsule.direction = 1; proxy = capsule;
            }
            proxy.enabled = false;
            hand.Parts.Add(new OwnHandPart { Start = start, End = end, Proxy = proxy, Palm = palm, Thumb = thumb,
                ReferenceLength = length });
            ownHandProxyIds.Add(proxy.GetInstanceID()); proxyObjectIds.Add(obj.GetInstanceID()); ownHandParts++; geometryRevision++;
        }

        private void EnableOwnHandQueries()
        {
            if (!OwnActorCurrent() || ownActor.finalIK == null || ownActor.finalIK.references == null)
            { ownHandNote = "own hands unavailable/hidden"; return; }
            RefreshOwnHands(); ownHandEnabled = 0;
            foreach (OwnHand hand in ownHands)
            {
                if (hand.Wrist == null || ownHandRig == null || !hand.Wrist.IsChildOf(ownHandRig) ||
                    !hand.Wrist.IsChildOf(actorRoot) || !hand.Wrist.gameObject.activeInHierarchy) continue;
                float width = hand.Index != null && hand.Little != null ? Vector3.Distance(hand.Index.position, hand.Little.position) : 0f;
                foreach (OwnHandPart part in hand.Parts)
                {
                    if (part.Proxy == null || part.Start == null || !part.Start.IsChildOf(hand.Wrist) && part.Start != hand.Wrist ||
                        !part.Start.gameObject.activeInHierarchy || part.End != null && (!part.End.IsChildOf(hand.Wrist) || !part.End.gameObject.activeInHierarchy)) continue;
                    Vector3 a = part.Start.position, b = part.End != null ? part.End.position : a, span = b - a;
                    float length = part.End != null ? span.magnitude : part.Start.parent != null ? Vector3.Distance(a, part.Start.parent.position) : part.ReferenceLength;
                    if (!Finite(a) || !Finite(b) || !Finite(length) || length < .001f || length > .25f || part.Palm && (!Finite(width) || width < .004f || width > .3f)) continue;
                    float radius = part.Palm ? Mathf.Clamp(width * .24f, .004f, .035f) : Mathf.Clamp(length * (part.Thumb ? .28f : .23f), .0015f, .025f);
                    Transform t = part.Proxy.transform; Vector3 scale = part.Start.lossyScale;
                    if (!Finite(scale) || Mathf.Min(Mathf.Abs(scale.x), Mathf.Min(Mathf.Abs(scale.y), Mathf.Abs(scale.z))) < .001f) continue;
                    if (!part.HasPose || (a - part.LastA).sqrMagnitude > .0000000025f || (b - part.LastB).sqrMagnitude > .0000000025f ||
                        (scale - part.LastScale).sqrMagnitude > .00000001f || Mathf.Abs(radius - part.LastRadius) > .00005f ||
                        part.End != null && Vector3.Dot(t.up, span / length) < .99999f)
                    {
                        t.localScale = Vector3.one;
                        t.position = (a + b) * .5f; t.rotation = part.End != null ? Quaternion.FromToRotation(Vector3.up, span / length) : Quaternion.identity;
                        CapsuleCollider capsule = part.Proxy as CapsuleCollider;
                        if (capsule != null) { capsule.radius = radius; capsule.height = length + radius * 2f; }
                        else ((SphereCollider)part.Proxy).radius = radius;
                        part.LastA = a; part.LastB = b; part.LastScale = scale; part.LastRadius = radius; part.HasPose = true;
                        frameCharacterRefits++;
                    }
                    part.Proxy.enabled = true; ownHandEnabled++; frameProxyToggles++;
                }
            }
        }

        private void DisableOwnHandQueries()
        {
            if (ownHandEnabled == 0) return;
            foreach (OwnHand hand in ownHands)
                foreach (OwnHandPart part in hand.Parts)
                    if (part.Proxy != null && part.Proxy.enabled) { part.Proxy.enabled = false; frameProxyToggles++; }
            ownHandEnabled = 0;
        }

        private void RemoveOwnHand(OwnHand hand)
        {
            foreach (OwnHandPart part in hand.Parts)
                if (part.Proxy != null)
                {
                    ownHandProxyIds.Remove(part.Proxy.GetInstanceID()); proxyObjectIds.Remove(part.Proxy.gameObject.GetInstanceID());
                    part.Proxy.enabled = false; UnityEngine.Object.Destroy(part.Proxy.gameObject); ownHandParts--; geometryRevision++;
                }
            hand.Parts.Clear(); Array.Clear(hand.Joints, 0, hand.Joints.Length);
            hand.Wrist = hand.Index = hand.Middle = hand.Little = null;
        }

        private void StartSoftFrame()
        {
            if (softFrame == Time.frameCount) return;
            softFrame = Time.frameCount; softQueries = softPatches = softRejected = softCandidates = 0;
            softDeferred = false; softElapsedMs = 0; softCallStarted = 0;
        }

        private bool SoftQueryAvailable()
        {
            if (!SoftWorkAvailable()) return false;
            softQueries++; return true;
        }

        private bool SoftWorkAvailable()
        {
            StartSoftFrame();
            double elapsed = softElapsedMs + (softCallStarted != 0 ? ElapsedMilliseconds(softCallStarted) : 0);
            if (softQueries >= MaxSoftQueries || elapsed >= MaxSoftSeconds * 1000)
            { softDeferred = true; return false; }
            return true;
        }

        // Broad phase only: bounds rank which actual skin samples to test.
        // No bounds returned here are deformation evidence.
        // Partial results are usable; false reports saturation/deferred work.
        internal bool GatherSoftContactSurfaces(Bounds region, Collider[] output, out int count)
        {
            softSingleRegion[0] = region;
            return GatherSoftContactSurfaces(softSingleRegion, 1, output, out count);
        }

        // Query local anatomical AABBs rather than a clamped whole-body sphere:
        // head, feet and outstretched limbs retain their real query extent.
        // Candidate lists are merged one per region per round. Both the first
        // queried region and the final admission order rotate between calls,
        // so bounded work cannot permanently favour the torso or one limb.
        internal bool GatherSoftContactSurfaces(Bounds[] regions, int regionCount, Collider[] output, out int count)
        {
            count = 0;
            if (disposed || regions == null || regionCount <= 0 || regions.Length == 0 ||
                output == null || output.Length == 0) return false;
            int provided = Mathf.Min(regionCount, regions.Length);
            int regionLimit = Mathf.Min(provided, MaxSoftRegions);
            int perRegion = Mathf.Min(output.Length, MaxSoftRegionCandidates);
            int firstRegion = softRegionCursor % provided;
            softRegionCursor = firstRegion + 1;
            Array.Clear(softRegionCounts, 0, regionLimit);
            StartSoftFrame(); softCallStarted = Stopwatch.GetTimestamp();
            bool scoped = false;
            bool complete = provided == regionCount && provided <= MaxSoftRegions;
            try
            {
                softSurfaceAdmissionDepth++;
                scoped = true; BeginQueries();
                for (int r = 0; r < regionLimit; ++r)
                {
                    Bounds region = regions[(firstRegion + r) % provided];
                    if (!Finite(region.center) || !Finite(region.extents) || region.extents.sqrMagnitude < .00000001f)
                    { complete = false; continue; }
                    if (!SoftQueryAvailable()) { complete = false; break; }
                    Vector3 halfExtents = region.extents + Vector3.one * .006f;
                    int found = OverlapBoxNonAlloc(region.center, halfExtents, overlaps, -1, QueryTriggerInteraction.Ignore);
                    Collider[] buffer = overlaps;
                    if (found == overlaps.Length)
                    {
                        if (SoftQueryAvailable())
                        {
                            found = OverlapBoxNonAlloc(region.center, halfExtents, largeOverlaps, -1, QueryTriggerInteraction.Ignore);
                            buffer = largeOverlaps;
                        }
                        else complete = false;
                    }
                    if (found == buffer.Length) complete = false;
                    int offset = r * MaxSoftRegionCandidates;
                    for (int i = 0; i < found; ++i)
                    {
                        if ((i & 15) == 0 && !SoftWorkAvailable()) { complete = false; break; }
                        Collider surface = buffer[i];
                        if (!Admitted(surface)) continue;
                        Bounds bounds = surface.bounds;
                        if (!Finite(bounds.center) || !Finite(bounds.extents)) { complete = false; continue; }
                        bounds.Expand(.012f);
                        if (!bounds.Intersects(region)) continue;
                        int available = softRegionCounts[r];
                        bool duplicate = false;
                        for (int j = 0; j < available; ++j)
                            if (softRegionCandidates[offset + j] == surface) { duplicate = true; break; }
                        if (duplicate) continue;
                        float score = SoftCandidateScore(bounds, region.center);
                        int at = available;
                        while (at > 0 && score < softRegionScores[offset + at - 1]) --at;
                        if (available == perRegion) complete = false;
                        if (at >= perRegion) continue;
                        int last = Mathf.Min(available, perRegion - 1);
                        for (int j = last; j > at; --j)
                        {
                            softRegionCandidates[offset + j] = softRegionCandidates[offset + j - 1];
                            softRegionScores[offset + j] = softRegionScores[offset + j - 1];
                        }
                        softRegionCandidates[offset + at] = surface; softRegionScores[offset + at] = score;
                        softRegionCounts[r] = Mathf.Min(available + 1, perRegion);
                    }
                    if (!SoftWorkAvailable()) { complete = false; break; }
                }
                for (int rank = 0; rank < perRegion; ++rank)
                    for (int r = 0; r < regionLimit; ++r)
                    {
                        if (rank >= softRegionCounts[r]) continue;
                        Collider surface = softRegionCandidates[r * MaxSoftRegionCandidates + rank];
                        bool duplicate = false;
                        for (int j = 0; j < count; ++j) if (output[j] == surface) { duplicate = true; break; }
                        if (duplicate) continue;
                        if (count < output.Length) output[count++] = surface;
                        else complete = false;
                    }
                if (!complete) softDeferred = true;
                softCandidates += count;
                return complete;
            }
            catch (Exception) { softDeferred = true; return false; }
            finally
            {
                // Do not retain removed scene colliders between acquisitions.
                for (int r = 0; r < regionLimit; ++r)
                {
                    Array.Clear(softRegionCandidates, r * MaxSoftRegionCandidates, softRegionCounts[r]);
                    softRegionCounts[r] = 0;
                }
                if (scoped) { EndQueries(); softSurfaceAdmissionDepth--; }
                softElapsedMs += ElapsedMilliseconds(softCallStarted); softCallStarted = 0;
            }
        }

        private static float BoundsDistanceSquared(Bounds bounds, Vector3 point)
        {
            Vector3 min = bounds.min, max = bounds.max;
            float x = point.x < min.x ? min.x - point.x : point.x > max.x ? point.x - max.x : 0;
            float y = point.y < min.y ? min.y - point.y : point.y > max.y ? point.y - max.y : 0;
            float z = point.z < min.z ? min.z - point.z : point.z > max.z ? point.z - max.z : 0;
            return x * x + y * y + z * z;
        }

        private static float SoftCandidateScore(Bounds bounds, Vector3 point)
        {
            // At equal distance favour a finite post over a whole-room mesh.
            return BoundsDistanceSquared(bounds, point) + Mathf.Min(bounds.extents.magnitude, 10f) * .00001f;
        }

        // The cast ends at the actual posed skin plus its regional thickness.
        // Firm/bony regions can use .5mm without a hidden 4mm body offset.
        // It never tests an enclosing tissue sphere or moves the body guide.
        // basePoint must be the tissue attachment on the actor's free side.
        internal bool TrySoftContactPatch(Collider surface, Vector3 basePoint, Vector3 skinPoint,
            float thickness, float patchRadius, out SoftContactPatch patch)
        {
            patch = new SoftContactPatch();
            if (disposed || surface == null || !Finite(basePoint) || !Finite(skinPoint) ||
                !Finite(thickness) || !Finite(patchRadius)) return false;
            thickness = Mathf.Clamp(thickness, .0005f, .004f);
            patchRadius = Mathf.Clamp(patchRadius, .003f, .075f);
            Vector3 travel = skinPoint - basePoint; float length = travel.magnitude;
            if (!Finite(length) || length < .003f || length > .75f) return false;
            StartSoftFrame(); softCallStarted = Stopwatch.GetTimestamp();
            softSurfaceAdmissionDepth++;
            try
            {
                BeginQueries();
                if (!Admitted(surface) || !SoftQueryAvailable()) return false;
                Vector3 direction = travel / length;
                RaycastHit hit; bool hitSurface;
                long started = Stopwatch.GetTimestamp();
                try { hitSurface = surface.Raycast(new Ray(basePoint, direction), out hit, length + thickness); }
                finally { RecordPhysics(started); }
                MeshCollider mesh = surface as MeshCollider;
                bool reverseSheetHit = false;
                // Rendered sheets may be wound either way. Probe the SAME
                // tissue-to-skin segment from its other end, without changing
                // the game's global backface setting or extending reach.
                if (!hitSurface && mesh != null && !mesh.convex && SoftQueryAvailable())
                {
                    started = Stopwatch.GetTimestamp();
                    try { hitSurface = surface.Raycast(new Ray(skinPoint + direction * thickness, -direction), out hit, length + thickness); }
                    finally { RecordPhysics(started); }
                    reverseSheetHit = hitSurface;
                }
                if (hitSurface && Finite(hit.point) && Finite(hit.normal) && hit.normal.sqrMagnitude > .5f)
                {
                    Vector3 normal = hit.normal.normalized;
                    if (reverseSheetHit && Vector3.Dot(normal, direction) > 0) normal = -normal;
                    // A back-facing triangle never invents the pressure side.
                    if (Vector3.Dot(normal, direction) < -.015f)
                    {
                        float depth = thickness - Vector3.Dot(skinPoint - hit.point, normal);
                        if (Finite(depth) && depth > .00001f && depth <= Mathf.Min(length + thickness, .3f))
                        {
                            patch = MakeSoftPatch(surface, normal, hit.point, skinPoint, depth, patchRadius, thickness);
                            softPatches++; return true;
                        }
                    }
                }
                // Tiny sphere is only the skin's thickness. Handles contact
                // at cast start and primitive interiors; never adds a barrier.
                Bounds near = surface.bounds; near.Expand(thickness * 2);
                if (!near.Contains(skinPoint) || !SoftQueryAvailable()) return false;
                if (softProbe == null)
                {
                    GameObject probe = new GameObject("C2.SoftSkinProbe");
                    probe.hideFlags = HideFlags.HideAndDontSave; probe.layer = 2;
                    softProbe = probe.AddComponent<SphereCollider>(); softProbe.enabled = false;
                }
                softProbe.radius = thickness;
                Vector3 escape; float penetration; bool inside;
                started = Stopwatch.GetTimestamp();
                try { inside = Physics.ComputePenetration(softProbe, skinPoint, Quaternion.identity,
                    surface, surface.transform.position, surface.transform.rotation, out escape, out penetration); }
                finally { RecordPhysics(started); }
                if (!inside || !Finite(escape) || !Finite(penetration) || escape.sqrMagnitude < .5f || penetration <= .00001f) return false;
                float limit = mesh != null && !mesh.convex ? thickness * 2 + .004f : Mathf.Min(length + thickness, .3f);
                if (penetration > limit) { softRejected++; return false; }
                escape.Normalize();
                Vector3 point = skinPoint + escape * (penetration - thickness);
                if (!Finite(point)) { softRejected++; return false; }
                patch = MakeSoftPatch(surface, escape, point, skinPoint, penetration, patchRadius, thickness);
                softPatches++; return true;
            }
            catch (Exception) { softDeferred = true; return false; }
            finally
            {
                EndQueries(); softSurfaceAdmissionDepth--;
                softElapsedMs += ElapsedMilliseconds(softCallStarted); softCallStarted = 0;
            }
        }

        private static SoftContactPatch MakeSoftPatch(Collider surface, Vector3 normal, Vector3 point,
            Vector3 sample, float depth, float radius, float thickness)
        {
            Bounds bounds = surface.bounds; bounds.Expand(thickness * 2 + .004f);
            return new SoftContactPatch { Surface = surface, Normal = normal, Point = point,
                SampleCentre = sample, Depth = depth, Radius = radius, Bounds = bounds };
        }

        // Dense mesh vertices use only this finite, already measured patch.
        // Projecting to the surface before checking bounds also allows a thin
        // wall to compress tissue that has crossed its plane during this frame.
        internal static bool SoftPatchContains(SoftContactPatch patch, Vector3 worldPoint, float margin)
        {
            if (patch.Surface == null || !Finite(worldPoint)) return false;
            Vector3 relative = worldPoint - patch.SampleCentre;
            Vector3 tangent = relative - patch.Normal * Vector3.Dot(relative, patch.Normal);
            float radius = patch.Radius + Mathf.Clamp(margin, 0, .01f);
            if (tangent.sqrMagnitude > radius * radius) return false;
            Vector3 projected = worldPoint - patch.Normal * Vector3.Dot(worldPoint - patch.Point, patch.Normal);
            return patch.Bounds.Contains(projected);
        }

        private bool EnvelopeAvailable()
        {
            if (envelopeFrame != Time.frameCount)
            {
                envelopeFrame = Time.frameCount; envelopeQueries = 0; envelopeLimited = false;
                envelopeRawHits = envelopeAdmittedHits = envelopePenetrationTests = envelopePenetrationPlanes = 0;
                envelopeFallbackCasts = envelopeFallbackPlanes = 0;
                envelopeRejectedDepth = 0;
            }
            if (envelopeQueries >= MaxEnvelopeQueries) { envelopeLimited = true; return false; }
            envelopeQueries++; return true;
        }

        // Returns true for a blocking sweep, including an incomplete query.
        // An incomplete result has no collider and must never certify clearance.
        internal bool BodyEnvelopeSweep(Vector3 from, Vector3 to, float radius, out RaycastHit hit)
        {
            hit = new RaycastHit();
            if (disposed || !Finite(from) || !Finite(to) || !Finite(radius) || radius <= .001f) return true;
            Vector3 delta = to - from; float length = delta.magnitude;
            if (!Finite(length)) return true;
            if (length < .00001f) return false;
            if (!EnvelopeAvailable()) return true;
            try
            {
                BeginQueries();
                int count = SphereCastNonAlloc(from, radius, delta / length, hits, length + .003f, -1, QueryTriggerInteraction.Ignore);
                RaycastHit[] buffer = hits;
                if (count == hits.Length)
                {
                    if (!EnvelopeAvailable()) return true;
                    count = SphereCastNonAlloc(from, radius, delta / length, largeHits, length + .003f, -1, QueryTriggerInteraction.Ignore);
                    buffer = largeHits;
                    if (count == largeHits.Length) { envelopeLimited = true; return true; }
                }
                float closest = Single.PositiveInfinity;
                for (int i = 0; i < count; ++i)
                    if (buffer[i].distance < closest && Admitted(buffer[i].collider))
                    { hit = buffer[i]; closest = hit.distance; }
                return !Single.IsPositiveInfinity(closest);
            }
            catch (Exception) { envelopeLimited = true; hit = new RaycastHit(); return true; }
            finally { EndQueries(); }
        }

        // Reports a fixed-capacity manifold for the ORIGINAL sphere. Each
        // admitted obstacle consumes one shared envelope physics request; no
        // corrected intermediate centre changes another plane's measured depth.
        // False is unknown/incomplete, never permission to treat a sample clear.
        internal bool TryBodyEnvelopeContacts(Vector3 point, float radius,
            BodyEnvelopeContact[] output, int offset, int capacity, out int count)
        {
            count = 0;
            if (disposed || !Finite(point) || !Finite(radius) || radius <= .001f ||
                output == null || offset < 0 || capacity <= 0 || capacity > output.Length || offset > output.Length - capacity)
                return EnvelopeContactsIncomplete(out count);
            if (!EnvelopeAvailable()) return EnvelopeContactsIncomplete(out count);
            try
            {
                BeginQueries();
                int found = OverlapSphereNonAlloc(point, radius, overlaps, -1, QueryTriggerInteraction.Ignore);
                Collider[] buffer = overlaps;
                if (found == overlaps.Length)
                {
                    if (!EnvelopeAvailable()) return EnvelopeContactsIncomplete(out count);
                    found = OverlapSphereNonAlloc(point, radius, largeOverlaps, -1, QueryTriggerInteraction.Ignore);
                    buffer = largeOverlaps;
                    if (found == largeOverlaps.Length) return EnvelopeContactsIncomplete(out count);
                }
                envelopeRawHits += found;
                int admitted = 0;
                bool unresolvedDepth = false;
                for (int i = 0; i < found; ++i)
                {
                    Collider obstacle = buffer[i];
                    if (!Admitted(obstacle)) continue;
                    envelopeAdmittedHits++;
                    if (++admitted > 8 || !EnvelopeAvailable()) return EnvelopeContactsIncomplete(out count);
                    if (envelopeProbe == null)
                    {
                        GameObject probe = new GameObject("C2.EnvelopeProbe"); probe.hideFlags = HideFlags.HideAndDontSave; probe.layer = 2;
                        envelopeProbe = probe.AddComponent<SphereCollider>(); envelopeProbe.enabled = false;
                    }
                    envelopeProbe.radius = radius;
                    Vector3 normal; float depth; bool inside;
                    long started = Stopwatch.GetTimestamp();
                    envelopePenetrationTests++;
                    try { inside = Physics.ComputePenetration(envelopeProbe, point, Quaternion.identity,
                        obstacle, obstacle.transform.position, obstacle.transform.rotation, out normal, out depth); }
                    finally { RecordPhysics(started); }
                    if (!inside) continue;
                    if (!Finite(normal) || !Finite(depth) || normal.sqrMagnitude < .000001f || depth < 0f)
                        return EnvelopeContactsIncomplete(out count);
                    if (depth == 0f) continue;
                    if (depth > radius * 2f + .006f)
                    {
                        // A huge nonconvex room can produce a far half-space
                        // MTD. It is not a measured local skin contact. Require
                        // the outside-in sheet probes to resolve it locally;
                        // otherwise report unknown instead of a clear sample.
                        unresolvedDepth = true; envelopeRejectedDepth++; continue;
                    }
                    envelopePenetrationPlanes++;
                    normal.Normalize();
                    if (normal.sqrMagnitude < .5f) return EnvelopeContactsIncomplete(out count);
                    Vector3 planePoint = point - normal * (radius - depth);
                    if (!Finite(planePoint)) return EnvelopeContactsIncomplete(out count);
                    BodyEnvelopeContact contact = new BodyEnvelopeContact {
                        Surface = obstacle, Normal = normal, Point = planePoint, Depth = depth,
                        SampleCentre = point, SampleRadius = radius };
                    if (!AppendEnvelopeContact(contact, output, offset, capacity, ref count))
                        return EnvelopeContactsIncomplete(out count);
                }
                // Open, one-sided and nonconvex scene sheets can be visible
                // yet produce no overlap/MTD manifold at a cast's start. Probe
                // from both sides of each axis rather than changing global
                // backface settings or assuming the sheet is absent. Only a
                // measured point INSIDE the original sample is pressure proof;
                // the longer cast itself never extends the character's reach.
                if (count == 0 && !EnvelopeSheetContacts(point, radius, output, offset, capacity, ref count))
                    return EnvelopeContactsIncomplete(out count);
                if (count == 0 && unresolvedDepth) return EnvelopeContactsIncomplete(out count);
                return true;
            }
            catch (Exception) { return EnvelopeContactsIncomplete(out count); }
            finally { EndQueries(); }
        }

        private static bool AppendEnvelopeContact(BodyEnvelopeContact contact,
            BodyEnvelopeContact[] output, int offset, int capacity, ref int count)
        {
            for (int j = 0; j < count; ++j)
                if (Vector3.Dot(output[offset + j].Normal, contact.Normal) >= .985f)
                {
                    // Duplicate primitives cannot multiply one pressure;
                    // opposing normals remain independent constraints.
                    if (contact.Depth > output[offset + j].Depth) output[offset + j] = contact;
                    return true;
                }
            if (count >= capacity) return false;
            output[offset + count++] = contact;
            return true;
        }

        private bool EnvelopeSheetContacts(Vector3 point, float radius,
            BodyEnvelopeContact[] output, int offset, int capacity, ref int contacts)
        {
            float reach = radius * 2f + .01f;
            float measuredRadius = radius + .006f;
            bool unresolvedBackside = false;
            for (int axis = 0; axis < 6; ++axis)
            {
                if (!EnvelopeAvailable()) return false;
                Vector3 direction = axis == 0 ? Vector3.right : axis == 1 ? Vector3.left :
                    axis == 2 ? Vector3.up : axis == 3 ? Vector3.down : axis == 4 ? Vector3.forward : Vector3.back;
                int found = SphereCastNonAlloc(point + direction * reach, radius, -direction, hits,
                    reach, -1, QueryTriggerInteraction.Ignore);
                envelopeFallbackCasts++;
                RaycastHit[] buffer = hits;
                if (found == hits.Length)
                {
                    if (!EnvelopeAvailable()) return false;
                    found = SphereCastNonAlloc(point + direction * reach, radius, -direction, largeHits,
                        reach, -1, QueryTriggerInteraction.Ignore);
                    envelopeFallbackCasts++;
                    buffer = largeHits;
                    if (found == largeHits.Length) return false;
                }
                for (int i = 0; i < found; ++i)
                {
                    RaycastHit hit = buffer[i];
                    if (!Admitted(hit.collider) || !Finite(hit.point) || !Finite(hit.normal) ||
                        hit.normal.sqrMagnitude < .5f ||
                        (hit.point - point).sqrMagnitude > measuredRadius * measuredRadius) continue;
                    Vector3 normal = hit.normal.normalized;
                    float signedDistance = Vector3.Dot(point - hit.point, normal);
                    // Opposing casts through a two-sided sheet can observe the
                    // same triangle with opposite normals. Only the measured
                    // sample side supplies a local pressure plane. Keeping both
                    // would invent mutually impossible compression constraints.
                    // An unknown closed-volume interior is not repaired by
                    // flipping its surface normals toward the interior.
                    if (signedDistance < -.0001f) { unresolvedBackside = true; continue; }
                    if (Mathf.Abs(signedDistance) <= .0001f)
                    {
                        // On the plane itself, either side is ambiguous. Give
                        // both casts the same deterministic orientation so one
                        // sheet still contributes only one pressure direction.
                        int dominant = Mathf.Abs(normal.x) >= Mathf.Abs(normal.y) && Mathf.Abs(normal.x) >= Mathf.Abs(normal.z) ? 0 :
                            Mathf.Abs(normal.y) >= Mathf.Abs(normal.z) ? 1 : 2;
                        if (normal[dominant] < 0f) normal = -normal;
                        signedDistance = Mathf.Abs(signedDistance);
                    }
                    float depth = radius - signedDistance;
                    if (!Finite(depth) || depth <= .0001f || depth > radius * 2f + .006f) continue;
                    BodyEnvelopeContact contact = new BodyEnvelopeContact { Surface = hit.collider,
                        Point = hit.point, Normal = normal, Depth = depth, SampleCentre = point, SampleRadius = radius };
                    if (!AppendEnvelopeContact(contact, output, offset, capacity, ref contacts)) return false;
                    envelopeFallbackPlanes++;
                }
            }
            return contacts > 0 || !unresolvedBackside;
        }

        private bool EnvelopeContactsIncomplete(out int count)
        {
            count = 0; envelopeLimited = true;
            return false;
        }

        // Returns query completeness, not whether a penetration exists. A clear
        // sample returns true with zero correction. Handles cast-start overlaps.
        internal bool TryBodyEnvelopeCorrection(Vector3 point, float radius, out Vector3 correction)
        {
            correction = Vector3.zero;
            if (disposed || !Finite(point) || !Finite(radius) || radius <= .001f || !EnvelopeAvailable()) return false;
            BeginQueries();
            try
            {
                int count = OverlapSphereNonAlloc(point, radius, overlaps, -1, QueryTriggerInteraction.Ignore);
                Collider[] buffer = overlaps;
                if (count == overlaps.Length)
                {
                    if (!EnvelopeAvailable()) return false;
                    count = OverlapSphereNonAlloc(point, radius, largeOverlaps, -1, QueryTriggerInteraction.Ignore); buffer = largeOverlaps;
                    if (count == largeOverlaps.Length) { envelopeLimited = true; return false; }
                }
                int admitted = 0;
                for (int i = 0; i < count; ++i)
                {
                    Collider obstacle = buffer[i]; if (!Admitted(obstacle)) continue;
                    if (++admitted > 16 || !EnvelopeAvailable()) { envelopeLimited = true; return false; }
                    if (envelopeProbe == null)
                    {
                        GameObject probe = new GameObject("C2.EnvelopeProbe"); probe.hideFlags = HideFlags.HideAndDontSave; probe.layer = 2;
                        envelopeProbe = probe.AddComponent<SphereCollider>(); envelopeProbe.enabled = false;
                    }
                    envelopeProbe.radius = radius;
                    Vector3 direction; float depth; long started = Stopwatch.GetTimestamp(); bool inside;
                    try { inside = Physics.ComputePenetration(envelopeProbe, point + correction, Quaternion.identity,
                        obstacle, obstacle.transform.position, obstacle.transform.rotation, out direction, out depth); }
                    finally { RecordPhysics(started); }
                    if (inside && Finite(direction) && Finite(depth) && depth > 0f)
                        correction += direction * Mathf.Min(depth + .002f, .12f);
                }
                correction = Vector3.ClampMagnitude(correction, .12f);
                return true;
            }
            catch (Exception) { envelopeLimited = true; correction = Vector3.zero; return false; }
            finally { EndQueries(); }
        }

        private bool CurrentItem(ItemRecord item)
        {
            if (item == null || item.Item == null || item.Root == null || item.Item.objectItem == null || item.Item.objectItem.transform != item.Root) return false;
            Studio.Studio studio = Singleton<Studio.Studio>.Instance;
            ObjectCtrlInfo value;
            return studio != null && studio.dicObjectCtrl != null && studio.dicObjectCtrl.TryGetValue(item.Id, out value) && ReferenceEquals(value, item.Item);
        }

        // VNGE sets TreeNodeObject.visible directly. The serialized objectInfo
        // flag can then disagree with what Studio actually renders; it is a
        // fallback only when there is no live visibility node.
        internal static bool ItemVisibilityPolicy(bool hierarchyActive, bool hasTree, bool treeHierarchyVisible, bool serializedVisible)
        { return hierarchyActive && (hasTree ? treeHierarchyVisible : serializedVisible); }

        private bool ItemVisible(ItemRecord item)
        {
            if (!CurrentItem(item)) return false;
            if (item.VisibilityFrame == Time.frameCount) return item.VisibleNow;
            item.VisibilityFrame = Time.frameCount;
            TreeNodeObject node = item.Item.treeNodeObject;
            bool hasTree = node != null, treeVisible = true;
            int depth = 0;
            for (TreeNodeObject cursor = node; cursor != null; cursor = cursor.parent)
            {
                if (++depth > 128 || !cursor.visible) { treeVisible = false; break; }
            }
            bool savedVisible = item.Item.objectInfo != null && item.Item.objectInfo.visible;
            item.VisibleNow = ItemVisibilityPolicy(item.Root.gameObject.activeInHierarchy, hasTree, treeVisible, savedVisible);
            return item.VisibleNow;
        }

        private ItemRecord ItemOwner(Transform t)
        {
            int depth = 0;
            for (Transform p = t; p != null && depth++ < 128; p = p.parent)
            {
                ItemRecord record;
                if (itemRoots.TryGetValue(p.GetInstanceID(), out record) && CurrentItem(record)) return record;
            }
            return null;
        }

        private void PublishItems()
        {
            List<int> removed = removedItems; removed.Clear();
            List<ItemRecord> rows = publishedItems; rows.Clear();
            int persistent = 0, sources = 0, contacts = 0, skins = 0, hidden = 0, helper = 0, far = 0, unsupported = 0;
            foreach (KeyValuePair<int, ItemRecord> pair in items)
            {
                ItemRecord record = pair.Value;
                if (!CurrentItem(record) || !registryInterrupted && record.Seen != generation) { removed.Add(pair.Key); continue; }
                rows.Add(record);
                if (record.Persistent) persistent++;
                sources += record.Sources; contacts += record.Contacts; skins += record.Skinned;
                hidden += record.Hidden; helper += record.Helpers; far += record.Far; unsupported += record.Unsupported;
            }
            foreach (int id in removed)
            {
                ItemRecord record = items[id];
                if (record.Root != null) itemRoots.Remove(record.Root.GetInstanceID());
                items.Remove(id);
            }
            itemCoverage = "items " + rows.Count + " (DDOL " + persistent + "), contacts " + contacts + "/" + sources +
                ", skinned " + skins + ", skipped hidden/helper/far/unsupported " + hidden + "/" + helper + "/" + far + "/" + unsupported +
                (registryInterrupted ? "; workspace changed, refreshing" : "");
            rows.Sort(delegate(ItemRecord a, ItemRecord b)
            {
                int priority = b.NearVisible.CompareTo(a.NearVisible);
                return priority != 0 ? priority : b.Id.CompareTo(a.Id);
            });
            itemDetails = "";
            for (int i = 0; i < rows.Count && i < 8; ++i)
                itemDetails += (i == 0 ? "" : " | ") + DescribeItemRecord(rows[i]);
        }

        internal string DescribeItem(int id)
        {
            ItemRecord item;
            return items.TryGetValue(id, out item) ? DescribeItemRecord(item) : "item " + id + ": not registered in contact inventory";
        }

        private static string DescribeItemRecord(ItemRecord item)
        {
            string reason = item.Hidden > 0 ? "hidden" : item.Helpers > 0 ? "character/helper/sky" :
                item.Capacity > 0 ? "surface limit" : item.Large > 0 ? "mesh too large" : item.Failed > 0 ? "mesh cook failed" :
                item.Unsupported > 0 ? "no supported mesh" : item.Far > 0 ? "outside 9m" : item.Sources == 0 ? "no rendered mesh" : "eligible";
            return "item " + item.Id + (item.Persistent ? " DDOL" : " scene") + ": meshes=" + item.Sources +
                ", proxy/native=" + item.Proxies + "/" + item.Native + ", " + reason +
                (item.HasBounds ? ", bounds=" + item.Bounds.center.ToString("F3") + "/" + item.Bounds.size.ToString("F3") : "");
        }

        private bool Near(Bounds bounds)
        {
            Vector3 p = bounds.ClosestPoint(centre);
            return (p - centre).sqrMagnitude <= LocalRadius * LocalRadius;
        }

        private bool AddSurface(int id, MeshFilter filter, Renderer renderer, SkinnedMeshRenderer skin, Mesh mesh, ItemRecord owner)
        {
            GameObject item = null;
            Mesh baked = null;
            try
            {
                if (skin != null)
                {
                    baked = new Mesh(); baked.name = "C2.PropContactSnapshot"; baked.hideFlags = HideFlags.HideAndDontSave;
                    long bakeStarted = Stopwatch.GetTimestamp(); totalBakes++;
                    try { skin.BakeMesh(baked); }
                    finally { bakeLastMs = ElapsedMilliseconds(bakeStarted); bakeMaxMs = Math.Max(bakeMaxMs, bakeLastMs); }
                    if (baked.vertexCount == 0) throw new InvalidOperationException("Prop skin produced no vertices");
                }
                item = new GameObject("C2.QueryGeometry");
                item.hideFlags = HideFlags.HideAndDontSave;
                item.layer = 2; // Explicit queries include this; ordinary raycasts do not.
                item.transform.SetParent(renderer.transform, false);
                MeshCollider collider = item.AddComponent<MeshCollider>();
                collider.enabled = false;
                collider.convex = false;
                long cookStarted = Stopwatch.GetTimestamp(); totalCooks++;
                try { collider.sharedMesh = baked != null ? baked : mesh; }
                finally { cookLastMs = ElapsedMilliseconds(cookStarted); cookMaxMs = Math.Max(cookMaxMs, cookLastMs); }
                Surface surface = new Surface { Filter = filter, Renderer = renderer,
                    Mesh = mesh, Skin = skin, Baked = baked, Proxy = collider, Seen = generation, Id = id,
                    ItemId = owner == null ? -1 : owner.Id, Owner = owner, NextBake = Time.unscaledTime + SkinRefreshDelay(),
                    SourceParent = renderer.transform.parent };
                if (skin != null) { FitSkinProxy(surface); RefreshSkinLayout(surface); CaptureSkinPose(surface); }
                surfaces.Add(surface);
                byFilter[id] = surface;
                proxyIds.Add(collider.GetInstanceID());
                proxyObjectIds.Add(item.GetInstanceID());
                geometryRevision++;
                return true;
            }
            catch (Exception)
            {
                failedMeshes.Add(mesh.GetInstanceID());
                failedMeshCount++;
                sweepFailed++;
                if (item != null) UnityEngine.Object.Destroy(item);
                if (baked != null) UnityEngine.Object.Destroy(baked);
                LastNote = "Some scene meshes cannot provide physics contacts";
                return false;
            }
        }

        private float SkinRefreshDelay()
        {
            // An individual Unity bake/cook cannot be interrupted. Costly truly
            // deforming scenery therefore refreshes less frequently, while a
            // rigidly moved item inherits its transform without any rebake.
            return Mathf.Clamp((float)(Math.Max(bakeLastMs, cookLastMs) * .008), .25f, 2f);
        }

        private void RefreshSkinLayout(Surface surface)
        {
            if (surface.Skin == null || surface.Mesh == null) return;
            Transform[] current = surface.Skin.bones;
            int count = current == null ? 0 : current.Length;
            bool changed = surface.Bones == null || surface.Bones.Length != count || surface.PoseRoot != surface.Skin.rootBone;
            if (!changed)
                for (int i = 0; i < count; ++i)
                    if (surface.Bones[i] != current[i]) { changed = true; break; }
            int shapes = surface.Mesh.blendShapeCount;
            if (surface.BlendWeights == null || surface.BlendWeights.Length != shapes) changed = true;
            if (!changed) return;
            surface.Bones = current ?? new Transform[0];
            surface.BonePose = new Matrix4x4[count]; surface.BonePresent = new bool[count];
            surface.BlendWeights = new float[shapes]; surface.PoseRoot = surface.Skin.rootBone;
            surface.HasPoseSnapshot = false;
        }

        private bool SkinPoseChanged(Surface surface)
        {
            // Bone arrays can be replaced without changing the renderer/root.
            // Check at the bounded deformation cadence, not only inventory.
            RefreshSkinLayout(surface);
            if (!surface.HasPoseSnapshot || surface.Bones == null || surface.Skin.rootBone != surface.PoseRoot) return true;
            Matrix4x4 toLocal = surface.Skin.transform.worldToLocalMatrix;
            for (int i = 0; i < surface.Bones.Length; ++i)
            {
                Transform bone = surface.Bones[i]; bool present = bone != null;
                if (present != surface.BonePresent[i]) return true;
                if (!present) continue;
                Matrix4x4 pose = toLocal * bone.localToWorldMatrix;
                Matrix4x4 previous = surface.BonePose[i];
                for (int k = 0; k < 16; ++k)
                    if (Mathf.Abs(pose[k] - previous[k]) > .00005f) return true;
            }
            for (int i = 0; i < surface.BlendWeights.Length; ++i)
                if (Mathf.Abs(surface.Skin.GetBlendShapeWeight(i) - surface.BlendWeights[i]) > .001f) return true;
            return false;
        }

        private void CaptureSkinPose(Surface surface)
        {
            Matrix4x4 toLocal = surface.Skin.transform.worldToLocalMatrix;
            for (int i = 0; i < surface.Bones.Length; ++i)
            {
                Transform bone = surface.Bones[i]; bool present = bone != null;
                surface.BonePresent[i] = present;
                if (present) surface.BonePose[i] = toLocal * bone.localToWorldMatrix;
            }
            for (int i = 0; i < surface.BlendWeights.Length; ++i)
                surface.BlendWeights[i] = surface.Skin.GetBlendShapeWeight(i);
            surface.HasPoseSnapshot = true;
        }

        // SkinnedMeshRenderer.BakeMesh already applies the renderer's own scale
        // (vertices come out in its position/rotation frame at world size). The
        // proxy is a child of that renderer, so without this it is scaled twice:
        // an item whose mesh node is scaled 80x got a collision copy 80x too big.
        private static void FitSkinProxy(Surface surface)
        {
            Vector3 scale = surface.Renderer.transform.lossyScale;
            surface.Proxy.transform.localScale = new Vector3(1f / Mathf.Max(.0001f, Mathf.Abs(scale.x)),
                1f / Mathf.Max(.0001f, Mathf.Abs(scale.y)), 1f / Mathf.Max(.0001f, Mathf.Abs(scale.z)));
            surface.BakeScale = scale;
        }

        private bool Rebake(Surface surface)
        {
            try
            {
                RefreshSkinLayout(surface);
                long bakeStarted = Stopwatch.GetTimestamp(); totalBakes++;
                // Bake into the spare mesh and hand the collider a different
                // instance. Clearing and re-assigning the same instance left
                // the collider empty on every other re-bake once it had been
                // enabled for a query (Unity 5.6), so a moving skinned item
                // lost its contact half the time.
                if (surface.Spare == null)
                { surface.Spare = new Mesh(); surface.Spare.name = "C2.PropContactSnapshot"; surface.Spare.hideFlags = HideFlags.HideAndDontSave; }
                Mesh next = surface.Spare;
                try { surface.Skin.BakeMesh(next); }
                finally { bakeLastMs = ElapsedMilliseconds(bakeStarted); bakeMaxMs = Math.Max(bakeMaxMs, bakeLastMs); }
                if (next.vertexCount == 0) return false;
                long cookStarted = Stopwatch.GetTimestamp(); totalCooks++;
                try { surface.Proxy.sharedMesh = next; }
                finally { cookLastMs = ElapsedMilliseconds(cookStarted); cookMaxMs = Math.Max(cookMaxMs, cookLastMs); }
                if (surface.Proxy.sharedMesh != next) return false;
                surface.Spare = surface.Baked; surface.Baked = next;
                CaptureSkinPose(surface);
                surface.NextBake = Time.unscaledTime + SkinRefreshDelay();
                geometryRevision++;
                return true;
            }
            catch (Exception)
            {
                failedMeshCount++;
                skippedFailed++;
                return false;
            }
        }

        private bool RefreshSurface(Surface surface)
        {
            if (surface.ValidationFrame == Time.frameCount && surface.IdentityGeneration == generation) return surface.ValidationValid;
            surface.ValidationFrame = Time.frameCount; surface.ValidationValid = false;
            if (surface.Renderer == null || surface.Proxy == null ||
                !surface.Renderer.enabled || !surface.Renderer.gameObject.activeInHierarchy || !Near(surface.Renderer.bounds)) return false;
            Transform source = surface.Renderer.transform;
            // Expensive ancestry/component ownership is structural. Recheck on
            // each inventory generation or direct reparent; lightweight source
            // visibility, membership, bounds and mesh identity stay frame-live.
            if (surface.IdentityGeneration != generation || surface.SourceParent != source.parent)
            {
                if (SkyRenderer(surface.Renderer) || IgnoredAncestry(source)) return false;
                surface.Owner = ItemOwner(source);
                surface.SourceParent = source.parent; surface.IdentityGeneration = generation;
                if (surface.Skin != null) RefreshSkinLayout(surface);
            }
            ItemRecord owner = surface.Owner;
            if (owner != null && !ItemVisible(owner) || owner == null && (surface.Skin != null || SelectionLayer(surface.Renderer.gameObject.layer))) return false;
            if (surface.ItemId >= 0 && (owner == null || owner.Id != surface.ItemId)) return false;
            Mesh current = surface.Skin != null ? surface.Skin.sharedMesh : surface.Filter != null ? surface.Filter.sharedMesh : null;
            if (current == null || current != surface.Mesh) return false;
            if (surface.Skin != null && (source.lossyScale - surface.BakeScale).sqrMagnitude > 1e-8f * Mathf.Max(1f, surface.BakeScale.sqrMagnitude))
            {
                // Rescaled item: bones scale with the renderer, so the
                // bone-relative pose looks unchanged, but the bake grows.
                FitSkinProxy(surface); surface.HasPoseSnapshot = false; surface.NextBake = 0f;
            }
            surface.ValidationValid = true;
            // Proxy is a zero-offset child; transformed/moving furniture is current.
            return true;
        }

        private void RemoveSurface(Surface surface)
        {
            byFilter.Remove(surface.Id);
            surfaces.Remove(surface);
            geometryRevision++;
            if (surface.Proxy != null)
            {
                proxyIds.Remove(surface.Proxy.GetInstanceID());
                proxyObjectIds.Remove(surface.Proxy.gameObject.GetInstanceID());
                surface.Proxy.enabled = false;
                UnityEngine.Object.Destroy(surface.Proxy.gameObject);
            }
            if (surface.Baked != null) UnityEngine.Object.Destroy(surface.Baked);
            if (surface.Spare != null) UnityEngine.Object.Destroy(surface.Spare);
        }

        private bool IgnoredBranch(Transform t)
        {
            if (t == null) return true;
            if (actorRoot != null && (t == actorRoot || t.IsChildOf(actorRoot))) return true;
            if (t.GetComponent<ChaControl>() != null) return true;
            if (proxyObjectIds.Contains(t.gameObject.GetInstanceID())) return true;
            if (t.GetComponent<GuideBase>() != null || t.GetComponent<ParticleSystem>() != null) return true;
            string n = t.name ?? "";
            // Item models can inherit Studio/Select or user-defined names.
            // Only concrete helper ownership and known global helper roots may
            // prune a subtree; renderer-level admission handles selection layers.
            if ((String.Equals(n, "sky", StringComparison.OrdinalIgnoreCase) || n.IndexOf("skydome", StringComparison.OrdinalIgnoreCase) >= 0 ||
                n.IndexOf("skybox", StringComparison.OrdinalIgnoreCase) >= 0) && ItemOwner(t) == null) return true;
            return String.Equals(n, "GuideObjectWorkplace", StringComparison.OrdinalIgnoreCase) ||
                n.StartsWith("mo_koi_sky", StringComparison.OrdinalIgnoreCase);
        }

        private static bool SelectionLayer(int layer)
        {
            string name = LayerMask.LayerToName(layer) ?? "";
            return name.IndexOf("Studio/Select", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("Guide", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("Gizmo", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private bool IgnoredAncestry(Transform t)
        {
            int depth = 0;
            for (Transform p = t; p != null && depth++ < 128; p = p.parent)
                if (IgnoredBranch(p)) return true;
            return depth >= 128;
        }

        private bool Admitted(Collider collider)
        {
            if (collider == null || !collider.enabled || !collider.gameObject.activeInHierarchy || collider.isTrigger) return false;
            int id = collider.GetInstanceID();
            // Even while a soft batch exposes own hands to PhysX, ordinary
            // motor/ground/reach/clearance queries cannot admit those hands.
            if (ownHandProxyIds.Contains(id)) return ownHandScopeCount > 0 && softSurfaceAdmissionDepth > 0;
            if (proxyIds.Contains(id)) return nativeCollisionDepth == 0 || !CharacterSurface(collider);
            if (admissionFrame != Time.frameCount) { admissionFrame = Time.frameCount; admissionCache.Clear(); }
            bool admitted;
            if (admissionCache.TryGetValue(id, out admitted)) return admitted;
            admitted = AdmittedNative(collider);
            // Native hits are tested hundreds of times during digit fitting.
            // Retain one frame of structural checks, with a bounded cache.
            if (admissionCache.Count < 4096) admissionCache[id] = admitted;
            return admitted;
        }

        private bool AdmittedNative(Collider collider)
        {
            if (IgnoredAncestry(collider.transform)) return false;
            if (SkyRenderer(collider.GetComponent<Renderer>())) return false;
            ItemRecord owner = ItemOwner(collider.transform);
            if (owner != null && !ItemVisible(owner)) return false;
            if (SelectionLayer(collider.gameObject.layer))
            {
                // Native picking boxes/gizmo colliders are not obstacle proof.
                // Only an exact visible item mesh can promote a selection-layer
                // collider to terrain. Other item renderers receive real-mesh
                // query proxies rather than using their picking bounds.
                MeshCollider meshCollider = collider as MeshCollider;
                MeshFilter filter = collider.GetComponent<MeshFilter>();
                Renderer renderer = collider.GetComponent<Renderer>();
                bool exact = owner != null && meshCollider != null && filter != null && filter.sharedMesh != null &&
                    meshCollider.sharedMesh == filter.sharedMesh && renderer != null && renderer.enabled && !(renderer is SkinnedMeshRenderer);
                if (!exact) return false;
            }
            // A collider actually belonging to a particle effect is never terrain.
            if (collider.GetComponent<ParticleSystem>() != null) return false;
            return true;
        }

        private static bool SkyRenderer(Renderer renderer)
        {
            if (renderer == null) return false;
            Material material = renderer.sharedMaterial;
            if (material == null || material.shader == null) return false;
            string shader = material.shader.name ?? "";
            return shader.IndexOf("Skybox", StringComparison.OrdinalIgnoreCase) >= 0 ||
                shader.StartsWith("Sky/", StringComparison.OrdinalIgnoreCase) ||
                String.Equals(shader, "Sky", StringComparison.OrdinalIgnoreCase);
        }

        private void BeginQueries()
        {
            if (queryDepth++ > 0) return;
            StartPerformanceFrame(); frameScopes++; scopeStarted = Stopwatch.GetTimestamp();
            scopeProxies.Clear();
            for (int i = 0; i < surfaces.Count; ++i)
            {
                Surface surface = surfaces[i];
                if (!RefreshSurface(surface)) continue;
                surface.Proxy.enabled = true;
                scopeProxies.Add(surface.Proxy); frameProxyToggles++;
            }
            if (nativeCollisionDepth == 0) EnableCharacterQueries();
        }

        private void EndQueries()
        {
            if (queryDepth <= 0) return;
            if (--queryDepth > 0) return;
            for (int i = 0; i < scopeProxies.Count; ++i)
                if (scopeProxies[i] != null) { scopeProxies[i].enabled = false; frameProxyToggles++; }
            scopeProxies.Clear();
            scopeMaxMs = Math.Max(scopeMaxMs, ElapsedMilliseconds(scopeStarted));
            DisableOwnHandQueries(); ownHandScopeCount = 0;
            queryDepth = 0;
        }

        internal bool SampleGround(Vector3 origin, float range, out RaycastHit hit)
        {
            hit = new RaycastHit();
            if (disposed || !Finite(origin) || range <= 0f) return false;
            BeginQueries();
            try { return Ground(origin, range, out hit); }
            finally { EndQueries(); }
        }

        // Query-only proxies are intentionally disabled between calls; that
        // flag is not evidence that their source tread disappeared.
        internal bool IsSupportLiveCollider(Collider collider)
        {
            if (disposed || collider == null || CharacterSurface(collider)) return false;
            if (proxyIds.Contains(collider.GetInstanceID()))
            {
                for (int i = 0; i < surfaces.Count; ++i)
                    if (surfaces[i].Proxy == collider) return RefreshSurface(surfaces[i]);
                return false;
            }
            return Admitted(collider);
        }

        // Foot trajectory clearance is a separate, small terrain-only budget.
        // A character is an obstacle for the body/hands, never a usable stair.
        internal bool FootSweep(Vector3 from, Vector3 to, float radius, out RaycastHit hit)
        {
            hit = new RaycastHit();
            if (disposed || !Finite(from) || !Finite(to)) return true;
            if (footQueryFrame != Time.frameCount) { footQueryFrame = Time.frameCount; footQueries = 0; }
            if (++footQueries > 4) return true;
            Vector3 delta = to - from; float distance = delta.magnitude;
            if (distance < .0001f) return false;
            radius = Mathf.Clamp(radius, .008f, .09f);
            BeginQueries();
            try
            {
                int count = SphereCastNonAlloc(from, radius, delta / distance, hits, distance, -1, QueryTriggerInteraction.Ignore);
                RaycastHit[] buffer = hits;
                if (count == hits.Length)
                {
                    count = SphereCastNonAlloc(from, radius, delta / distance, largeHits, distance, -1, QueryTriggerInteraction.Ignore);
                    buffer = largeHits; if (count == largeHits.Length) return true;
                }
                float nearest = Single.PositiveInfinity;
                for (int i = 0; i < count; ++i)
                {
                    RaycastHit candidate = buffer[i];
                    if (!Admitted(candidate.collider) || CharacterSurface(candidate.collider) || candidate.distance >= nearest) continue;
                    nearest = candidate.distance; hit = candidate;
                }
                return !Single.IsPositiveInfinity(nearest);
            }
            finally { EndQueries(); }
        }

        // A bounded batch keeps the same validated query-only geometry enabled
        // for both hands. It is disabled again before any normal physics step.
        internal void BeginContactQueries() { BeginContactQueries(false); }
        internal void BeginContactQueries(bool includeOwnHands)
        {
            BeginQueries();
            if (!includeOwnHands) return;
            if (ownHandScopeCount >= ownHandScopeDepths.Length) { softDeferred = true; return; }
            ownHandScopeDepths[ownHandScopeCount++] = queryDepth;
            if (ownHandScopeCount == 1)
            {
                StartSoftFrame(); long started = Stopwatch.GetTimestamp();
                try { EnableOwnHandQueries(); }
                catch (Exception) { DisableOwnHandQueries(); softDeferred = true; ownHandNote = "own hands unavailable; preparation failed"; }
                finally { softElapsedMs += ElapsedMilliseconds(started); }
            }
        }
        internal void EndContactQueries()
        {
            if (ownHandScopeCount > 0 && ownHandScopeDepths[ownHandScopeCount - 1] == queryDepth)
            {
                ownHandScopeCount--;
                if (ownHandScopeCount == 0) DisableOwnHandQueries();
            }
            EndQueries();
            if (contactQueryFrame == Time.frameCount) contactElapsedMs = (Stopwatch.GetTimestamp() - contactStarted) * 1000.0 / Stopwatch.Frequency;
        }

        private void StartContactFrame()
        {
            if (contactQueryFrame == Time.frameCount) return;
            contactQueryFrame = Time.frameCount; contactQueries = 0;
            contactStarted = Stopwatch.GetTimestamp(); contactRefinementDeferred = false;
        }
        private bool ContactQueryAvailable()
        {
            StartContactFrame();
            if (contactQueries >= MaxContactQueries) return false;
            contactQueries++; return true;
        }

        internal bool ProbeContact(Vector3 origin, Vector3 direction, float range, float radius, out RaycastHit hit)
        {
            hit = new RaycastHit();
            if (disposed || !Finite(origin) || !Finite(direction) || direction.sqrMagnitude < .000001f ||
                range <= .001f || !ContactQueryAvailable()) return false;
            direction.Normalize();
            radius = Mathf.Clamp(radius, .005f, .06f);
            BeginQueries();
            try
            {
                int count = SphereCastNonAlloc(origin, radius, direction, hits, range, -1, QueryTriggerInteraction.Ignore);
                RaycastHit[] buffer = hits;
                if (count == hits.Length)
                {
                    count = SphereCastNonAlloc(origin, radius, direction, largeHits, range, -1, QueryTriggerInteraction.Ignore);
                    buffer = largeHits;
                    if (count == largeHits.Length) return false;
                }
                if (NearestContact(buffer, count, origin, range, out hit)) return true;
                // A shoulder may be closer than the probe radius to a wall.
                // Retry a point ray, rather than accepting a synthetic overlap
                // normal/point at the origin as a remote contact target.
                if (!ContactQueryAvailable()) return false;
                count = RaycastNonAlloc(origin, direction, hits, range + radius, -1, QueryTriggerInteraction.Ignore);
                buffer = hits;
                if (count == hits.Length)
                {
                    count = RaycastNonAlloc(origin, direction, largeHits, range + radius, -1, QueryTriggerInteraction.Ignore);
                    buffer = largeHits;
                    if (count == largeHits.Length) return false;
                }
                return NearestContact(buffer, count, origin, range + radius, out hit);
            }
            finally { EndQueries(); }
        }

        private bool NearestContact(RaycastHit[] buffer, int count, Vector3 origin, float range, out RaycastHit hit)
        {
            hit = new RaycastHit();
            float nearest = Single.PositiveInfinity;
            for (int i = 0; i < count; ++i)
            {
                RaycastHit candidate = buffer[i];
                if (candidate.distance <= .001f || candidate.distance >= nearest || !Finite(candidate.point) ||
                    candidate.normal.sqrMagnitude < .5f || (candidate.point - origin).sqrMagnitude > (range + .06f) * (range + .06f) ||
                    !Admitted(candidate.collider)) continue;
                hit = candidate; nearest = candidate.distance;
            }
            return !Single.IsPositiveInfinity(nearest);
        }

        internal bool ContactSegmentClear(Vector3 from, Vector3 to, float radius, Collider endSurface)
        {
            if (disposed || !Finite(from) || !Finite(to) || !ContactQueryAvailable()) return false;
            Vector3 delta = to - from;
            float length = delta.magnitude;
            if (length <= .001f) return true;
            radius = Mathf.Clamp(radius, .005f, .06f);
            BeginQueries();
            try
            {
                int count = SphereCastNonAlloc(from, radius, delta / length, hits, length, -1, QueryTriggerInteraction.Ignore);
                RaycastHit[] buffer = hits;
                if (count == hits.Length)
                {
                    count = SphereCastNonAlloc(from, radius, delta / length, largeHits, length, -1, QueryTriggerInteraction.Ignore);
                    buffer = largeHits;
                    if (count == largeHits.Length) return false;
                }
                for (int i = 0; i < count; ++i)
                {
                    RaycastHit candidate = buffer[i];
                    if (!Admitted(candidate.collider)) continue;
                    // Only the terminal palm region may touch its measured
                    // surface. Never ignore an entire floor+wall collider.
                    if (candidate.collider == endSurface && candidate.distance >= length - radius * 2f - .018f) continue;
                    return false;
                }
                return true;
            }
            finally { EndQueries(); }
        }

        // Digits need volume overlap, not a sweep: Unity's casts can miss a
        // phalanx whose start is already inside a thin handle. Check the whole
        // capsule, including both endpoints, with no terminal-surface exception.
        internal bool ContactDigitClear(Vector3 from, Vector3 to, float radius)
        {
            if (disposed || !Finite(from) || !Finite(to) || !ContactQueryAvailable()) return false;
            radius = Mathf.Clamp(radius, .002f, .035f);
            bool point = (to - from).sqrMagnitude < .0000001f;
            BeginQueries();
            try
            {
                int count = point ?
                    OverlapSphereNonAlloc(from, radius, overlaps, -1, QueryTriggerInteraction.Ignore) :
                    OverlapCapsuleNonAlloc(from, to, radius, overlaps, -1, QueryTriggerInteraction.Ignore);
                Collider[] buffer = overlaps;
                if (count == overlaps.Length)
                {
                    count = point ?
                        OverlapSphereNonAlloc(from, radius, largeOverlaps, -1, QueryTriggerInteraction.Ignore) :
                        OverlapCapsuleNonAlloc(from, to, radius, largeOverlaps, -1, QueryTriggerInteraction.Ignore);
                    buffer = largeOverlaps;
                    if (count == largeOverlaps.Length) return false;
                }
                for (int i = 0; i < count; ++i)
                    if (Admitted(buffer[i])) return false;
                return true;
            }
            finally { EndQueries(); }
        }

        private bool Ground(Vector3 origin, float range, out RaycastHit hit)
        {
            hit = new RaycastHit();
            int count = RaycastNonAlloc(origin, Vector3.down, hits, range, -1, QueryTriggerInteraction.Ignore);
            RaycastHit[] buffer = hits;
            if (count == hits.Length)
            {
                count = RaycastNonAlloc(origin, Vector3.down, largeHits, range, -1, QueryTriggerInteraction.Ignore);
                buffer = largeHits;
                if (count == largeHits.Length) { saturated = true; return false; }
            }
            float distance = Single.PositiveInfinity;
            for (int i = 0; i < count; ++i)
                if (buffer[i].distance < distance && buffer[i].normal.y >= GroundDot && Admitted(buffer[i].collider) && !CharacterSurface(buffer[i].collider))
                { hit = buffer[i]; distance = hit.distance; }
            return !Single.IsPositiveInfinity(distance);
        }

        private bool Sweep(Vector3 position, float radius, float height, Vector3 direction,
            float distance, bool ignoreFloor, out RaycastHit hit)
        {
            hit = new RaycastHit();
            if (distance <= .00001f) return false;
            // A sphere resting on an inclined plane needs r / normal.y of
            // vertical clearance. Do not start a sweep embedded in the floor.
            float lower = radius / Mathf.Max(GroundDot, contactGroundY) + Skin;
            Vector3 bottom = position + Vector3.up * lower;
            Vector3 top = position + Vector3.up * Mathf.Max(lower, height - radius);
            int count = CapsuleCastNonAlloc(bottom, top, radius, direction, hits, distance + Skin, -1, QueryTriggerInteraction.Ignore);
            RaycastHit[] buffer = hits;
            if (count == hits.Length)
            {
                count = CapsuleCastNonAlloc(bottom, top, radius, direction, largeHits, distance + Skin, -1, QueryTriggerInteraction.Ignore);
                buffer = largeHits;
                if (count == largeHits.Length) { saturated = true; return true; }
            }
            float closest = Single.PositiveInfinity;
            for (int i = 0; i < count; ++i)
            {
                RaycastHit candidate = buffer[i];
                if (candidate.distance >= closest || !Admitted(candidate.collider)) continue;
                if (ignoreFloor && candidate.normal.y >= GroundDot && !CharacterSurface(candidate.collider)) continue;
                closest = candidate.distance; hit = candidate;
            }
            return !Single.IsPositiveInfinity(closest);
        }

        private bool Occupied(Vector3 position, float radius, float height, Vector3 supportNormal)
        {
            // Floor clearance is analytic for the actual support inclination.
            // Keep the complete collider admitted: a mesh containing both floor
            // and walls must still obstruct the capsule at its wall triangles.
            float lower = Mathf.Max(radius + Skin * 2f,
                (radius - Skin) / Mathf.Max(GroundDot, supportNormal.y) + Skin * 2f);
            Vector3 bottom = position + Vector3.up * lower;
            Vector3 top = position + Vector3.up * Mathf.Max(lower, height - radius);
            int count = OverlapCapsuleNonAlloc(bottom, top, radius - Skin, overlaps, -1, QueryTriggerInteraction.Ignore);
            Collider[] buffer = overlaps;
            if (count == overlaps.Length)
            {
                count = OverlapCapsuleNonAlloc(bottom, top, radius - Skin, largeOverlaps, -1, QueryTriggerInteraction.Ignore);
                buffer = largeOverlaps;
                if (count == largeOverlaps.Length) { saturated = true; return true; }
            }
            for (int i = 0; i < count; ++i) if (Admitted(buffer[i])) return true;
            return false;
        }

        internal static bool BlockingProofPolicy(bool admitted, bool measured, float depth, float horizontalSquare, float normalY)
        {
            return admitted && measured && Finite(depth) && depth > 0f && Finite(horizontalSquare) &&
                horizontalSquare > .01f && Finite(normalY) && Math.Abs(normalY) < GroundDot;
        }

        private void ClearBlockingSurface()
        { blockingSurface = null; blockingNormal = blockingLocalNormal = Vector3.zero; }

        private void RememberBlockingSurface(RaycastHit hit)
        {
            if (hit.collider == null || !Finite(hit.normal) || Math.Abs(hit.normal.y) >= GroundDot) return;
            Vector3 planar = new Vector3(hit.normal.x, 0f, hit.normal.z);
            if (planar.sqrMagnitude < .01f) return;
            blockingSurface = hit.collider; blockingNormal = planar.normalized;
            blockingLocalNormal = blockingSurface.transform.localToWorldMatrix.transpose.MultiplyVector(blockingNormal).normalized;
        }

        private Vector3 RevalidateBlockingSurface(Vector3 position, float radius, float height)
        {
            // A gait start can have zero motor displacement. Revalidate the
            // previously measured wall independently of that displacement so
            // the resolved trajectory does not alternate between clear/blocked.
            if (blockingSurface == null || !Admitted(blockingSurface))
            { ClearBlockingSurface(); return Vector3.zero; }
            Matrix4x4 pose = blockingSurface.transform.localToWorldMatrix;
            Vector3 normal = pose.inverse.transpose.MultiplyVector(blockingLocalNormal);
            normal.y = 0f;
            if (!Finite(normal) || normal.sqrMagnitude < .01f)
            { ClearBlockingSurface(); return Vector3.zero; }
            normal.Normalize();
            if (blockingProbe == null)
            {
                GameObject probe = new GameObject("C2.BlockingFeedbackProbe");
                probe.hideFlags = HideFlags.HideAndDontSave; probe.layer = 2;
                blockingProbe = probe.AddComponent<CapsuleCollider>();
                blockingProbe.enabled = false; blockingProbe.direction = 1; blockingProbe.center = Vector3.zero;
            }
            float lower = radius / Mathf.Max(GroundDot, contactGroundY) + Skin;
            float upper = Mathf.Max(lower, height - radius);
            blockingProbe.radius = radius; blockingProbe.height = upper - lower + radius * 2f;
            // The normal movement sweep leaves Skin clearance. Eight extra
            // millimetres provide a finite release band; this disabled probe
            // never supplies a movement barrier or changes scene collision.
            Vector3 centre = position + Vector3.up * ((lower + upper) * .5f) - normal * (Skin + .008f);
            Vector3 escape; float penetration; bool measured;
            blockingChecks++; long started = Stopwatch.GetTimestamp();
            try
            {
                measured = Physics.ComputePenetration(blockingProbe, centre, Quaternion.identity,
                    blockingSurface, blockingSurface.transform.position, blockingSurface.transform.rotation, out escape, out penetration);
            }
            finally { RecordPhysics(started); }
            Vector3 horizontal = new Vector3(escape.x, 0f, escape.z);
            if (!BlockingProofPolicy(true, measured, penetration, horizontal.sqrMagnitude, escape.y))
            {
                // A non-convex thin scene mesh can supply a valid movement
                // sweep while PhysX declines its penetration query. Confirm
                // the actual finite clearance with the same capsule sweep
                // used by movement, rather than discarding its wall normal.
                // The short release band is independent of gait displacement.
                RaycastHit nearby;
                if (!Sweep(position, radius, height, -normal, Skin + .012f, true, out nearby) ||
                    saturated || nearby.collider != blockingSurface || nearby.distance > Skin + .012f ||
                    !Finite(nearby.normal) || Math.Abs(nearby.normal.y) >= GroundDot)
                { ClearBlockingSurface(); return Vector3.zero; }
                horizontal = new Vector3(nearby.normal.x, 0f, nearby.normal.z);
                if (horizontal.sqrMagnitude < .01f)
                { ClearBlockingSurface(); return Vector3.zero; }
            }
            blockingNormal = horizontal.normalized;
            blockingLocalNormal = pose.transpose.MultiplyVector(blockingNormal).normalized;
            return blockingNormal;
        }

        internal Vector3 Move(Vector3 position, Vector3 desiredVelocity, float dt, float radius,
            float height, float stepHeight, out Vector3 velocity, out bool grounded, out Vector3 wallNormal)
        {
            velocity = Vector3.zero; grounded = false; wallNormal = Vector3.zero;
            if (disposed || !Finite(position) || !Finite(desiredVelocity) || dt <= 0f) return position;
            dt = Mathf.Clamp(dt, .0001f, .05f);
            radius = Mathf.Clamp(radius, .08f, .6f);
            height = Mathf.Max(height, radius * 2f + .05f);
            stepHeight = Mathf.Clamp(stepHeight, 0f, .45f);
            frameStepTime = dt;
            saturated = false;
            blockingChecks = 0;
            stepDiagnostic = null;
            BeginQueries();
            try
            {
                if (!initialInventoryComplete)
                {
                    LastNote = "Preparing nearby scene contacts; movement held";
                    return position;
                }
                RaycastHit support;
                float supportReach = Mathf.Max(.30f, stepHeight + .06f);
                bool supported = Support(position, .12f, .12f + supportReach, radius, out support) &&
                    support.point.y <= position.y + (stepSupportActive ? stepHeight + .04f : .12f);
                // Broad support is useful while smoothing a tread, but must
                // not catch a falling actor thirty centimetres above a floor.
                // Airborne bodies land through a swept capsule below; a fresh
                // activation may establish support only with feet near it.
                bool supportInContact = supported &&
                    (wasGrounded || stepSupportActive || Mathf.Abs(position.y - support.point.y) <= Skin * 1.5f);
                contactGroundY = supportInContact ? support.normal.y : 1f;
                if (supportInContact && verticalSpeed <= 0f)
                {
                    grounded = true;
                    verticalSpeed = 0f;
                    hasSafePosition = true;
                    lastSafePosition = position;
                }
                if (grounded && desiredVelocity.y > .1f)
                { verticalSpeed = Mathf.Clamp(desiredVelocity.y, .1f, 8f); grounded = false; stepSupportActive = false; }
                Vector3 start = position;
                float startVerticalSpeed = verticalSpeed;
                Vector3 planarVelocity = new Vector3(desiredVelocity.x, 0f, desiredVelocity.z);
                if (grounded || wasGrounded || airborneSeconds <= .0001f)
                    airPlanarVelocity = planarVelocity;
                else
                {
                    // Releasing a movement key in mid-air does not remove all
                    // momentum. Active input still provides bounded steering.
                    float acceleration = planarVelocity.sqrMagnitude > .0001f ? 5f : .5f;
                    airPlanarVelocity = Vector3.MoveTowards(airPlanarVelocity, planarVelocity, acceleration * dt);
                    planarVelocity = airPlanarVelocity;
                }
                Vector3 horizontal = planarVelocity * dt;
                float riseBudget = SupportRiseSpeed(desiredVelocity) * dt;
                float fallBudget = Mathf.Max(1.15f, SupportRiseSpeed(desiredVelocity)) * dt;
                if (grounded && supported)
                {
                    horizontal = Vector3.ProjectOnPlane(horizontal, support.normal);
                    // Steep but walkable inclines must obey the same vertical
                    // speed bound as treads. Scale the whole tangent vector,
                    // preserving its measured plane instead of cutting Y off.
                    if (Mathf.Abs(horizontal.y) > riseBudget)
                        horizontal *= riseBudget / Mathf.Abs(horizontal.y);
                }
                // Do not veto an entire move for a start overlap: at a tread
                // corner a capsule can overlap the next riser before TryStep
                // gets a chance to lift it. Sweeps and final overlap checks
                // still admit the complete scene and validate the result.
                Vector3 candidate = Slide(position, horizontal, radius, height, stepHeight, grounded, out wallNormal);
                if (grounded)
                {
                    RaycastHit nextSupport;
                    float rise = Mathf.Max(stepHeight + .06f, .15f);
                    float drop = Mathf.Max(.06f, stepHeight + .035f);
                    if (Support(candidate, rise, rise + drop, radius, out nextSupport) &&
                        nextSupport.point.y - position.y <= stepHeight + .035f)
                    {
                        // A centre ray can reach the lower tread while the rear
                        // of the capsule still hangs over the upper one. Snapping
                        // straight down then fails Occupied and cancels planar
                        // travel forever. Sweep the complete body down instead:
                        // its rounded bottom clears the measured edge gradually.
                        // No stair collider or wall triangle is ignored here.
                        float targetY = Mathf.Clamp(nextSupport.point.y, start.y - fallBudget, start.y + riseBudget);
                        float descent = candidate.y - targetY;
                        if (descent > .0001f)
                        {
                            RaycastHit edge;
                            float allowed = descent;
                            if (Sweep(candidate, radius, height, Vector3.down, descent, false, out edge))
                            {
                                if (saturated) allowed = 0f;
                                else allowed = Mathf.Clamp(edge.distance - Skin, 0f, descent);
                            }
                            candidate.y -= allowed;
                            if (allowed < descent - .003f)
                                stepDiagnostic = "Descending measured tread; clearing trailing capsule edge";
                        }
                        else if (targetY > candidate.y + .0001f)
                        {
                            RaycastHit ceiling;
                            float lift = targetY - candidate.y;
                            if (Sweep(candidate, radius, height, Vector3.up, lift, false, out ceiling))
                                lift = saturated ? 0f : Mathf.Clamp(ceiling.distance - Skin, 0f, lift);
                            candidate.y += lift;
                        }
                        if (!Occupied(candidate, radius, height, nextSupport.normal))
                        { lastSafePosition = candidate; hasSafePosition = true; }
                        else
                        {
                            // Capsule casts can label a convex tread corner
                            // with an upward, sphere-derived normal. The slide
                            // sweep then treats it as ground, although final
                            // occupancy correctly sees the riser. Give that
                            // measured corner the same bounded step treatment,
                            // using a complete sweep which does not skip floor
                            // normals. No colliders are ignored for recovery.
                            RaycastHit corner;
                            Vector3 stepped;
                            float length = horizontal.magnitude;
                            if (length > .0001f && stepHeight > .01f &&
                                Sweep(position, radius, height, horizontal / length, length, false, out corner) &&
                                !saturated && TryStep(position, horizontal, radius, height, stepHeight, corner, out stepped))
                            { candidate = stepped; lastSafePosition = candidate; hasSafePosition = true; }
                            else { candidate = position; LastNote = "Low obstacle or ceiling blocks movement"; }
                        }
                    }
                    else
                    {
                        // There is no navigation safety fence at an edge. Keep
                        // this frame's collision-checked travel and let gravity
                        // take over without deleting momentum or snapping to a
                        // remembered safe position.
                        if (!saturated) { grounded = false; stepSupportActive = false; contactGroundY = 1f; }
                    }
                }
                if (!grounded && !saturated)
                {
                    float beforeGravity = verticalSpeed;
                    verticalSpeed = Mathf.Max(-12f, beforeGravity - 18f * dt);
                    float dy = (beforeGravity + verticalSpeed) * .5f * dt;
                    RaycastHit verticalHit;
                    Vector3 direction = dy >= 0f ? Vector3.up : Vector3.down;
                    if (Sweep(candidate, radius, height, direction, Mathf.Abs(dy), false, out verticalHit))
                    {
                        if (!saturated)
                            candidate += direction * Mathf.Clamp(verticalHit.distance - Skin, 0f, Mathf.Abs(dy));
                        if (!saturated && dy < 0f && verticalHit.normal.y >= GroundDot && !CharacterSurface(verticalHit.collider))
                        {
                            grounded = true;
                            lastLandingSpeed = Mathf.Max(0f, -verticalSpeed);
                            lastSafePosition = candidate;
                            hasSafePosition = true;
                            verticalSpeed = 0f;
                        }
                        else if (!saturated && dy > 0f) verticalSpeed = 0f;
                        else if (!saturated)
                        {
                            // A steep face may stop vertical travel, but it is
                            // not a floor and must not turn into a mid-air perch.
                            wallNormal = verticalHit.normal; RememberBlockingSurface(verticalHit);
                            float remainingDrop = Mathf.Max(0f, Mathf.Abs(dy) - Mathf.Max(0f, verticalHit.distance - Skin));
                            Vector3 slide = Vector3.ProjectOnPlane(Vector3.down * remainingDrop, verticalHit.normal);
                            slide.y = Mathf.Min(0f, slide.y);
                            Vector3 slideNormal;
                            candidate = Slide(candidate, slide, radius, height, 0f, false, out slideNormal);
                        }
                    }
                    else candidate.y += dy;
                }
                if (saturated)
                {
                    candidate = start;
                    verticalSpeed = startVerticalSpeed;
                    grounded = wasGrounded;
                    LastNote = "Contact query full; movement held";
                }
                else if ((candidate - start).sqrMagnitude > .000001f)
                    LastNote = wallNormal.sqrMagnitude > .1f ? "Sliding along obstacle" : (grounded ? "Grounded" : "Airborne");
                else if (horizontal.sqrMagnitude < .000001f) LastNote = grounded ? "Grounded" : "Airborne";
                if (!String.IsNullOrEmpty(stepDiagnostic))
                {
                    // A stationary blocked frame may reuse LastNote. Replace
                    // the old step suffix rather than appending it every frame.
                    int suffix = LastNote == null ? -1 : LastNote.IndexOf("; ", StringComparison.Ordinal);
                    if (suffix >= 0) LastNote = LastNote.Substring(0, suffix);
                    LastNote = (LastNote ?? "Movement") + "; " + stepDiagnostic;
                }
                // Feedback is a fresh geometric fact even when Slide had no
                // meaningful displacement to sweep. Reverse/tangent movement
                // is still resolved by the normal movement sweeps above.
                wallNormal = RevalidateBlockingSurface(candidate, radius, height);
                velocity = (candidate - start) / dt;
                airborneSeconds = grounded ? 0f : airborneSeconds + dt;
                if (grounded) airPlanarVelocity = new Vector3(velocity.x, 0f, velocity.z);
                wasGrounded = grounded;
                return candidate;
            }
            finally { EndQueries(); }
        }

        private Vector3 Slide(Vector3 position, Vector3 displacement, float radius, float height,
            float stepHeight, bool grounded, out Vector3 wallNormal)
        {
            wallNormal = Vector3.zero;
            Vector3 remaining = displacement;
            for (int i = 0; i < 3 && remaining.sqrMagnitude > .0000001f; ++i)
            {
                float length = remaining.magnitude;
                Vector3 direction = remaining / length;
                RaycastHit hit;
                if (!Sweep(position, radius, height, direction, length, grounded, out hit))
                { position += remaining; break; }
                if (saturated) break;
                if (grounded && i == 0 && stepHeight > .01f)
                {
                    Vector3 stepped;
                    if (TryStep(position, remaining, radius, height, stepHeight, hit, out stepped))
                    { position = stepped; break; }
                }
                wallNormal = hit.normal;
                RememberBlockingSurface(hit);
                float distance = Mathf.Clamp(hit.distance - Skin, 0f, length);
                position += direction * distance;
                remaining -= direction * distance;
                remaining = Vector3.ProjectOnPlane(remaining, hit.normal);
                // Walls must not redirect a planar walk upward into climbing.
                if (!grounded || hit.normal.y < GroundDot) remaining.y = Mathf.Min(0f, remaining.y);
            }
            return position;
        }

        private static float SupportRiseSpeed(Vector3 desiredVelocity)
        {
            float speed = new Vector2(desiredVelocity.x, desiredVelocity.z).magnitude;
            return Mathf.Lerp(.85f, 1.45f, Mathf.Clamp01(speed / 3f));
        }

        // A capsule first touches a riser while its centre is still one radius
        // behind the edge. Measure the tread just beyond that actual contact,
        // rather than treating this frame's tiny centre displacement as a foot.
        private bool TryStep(Vector3 position, Vector3 displacement, float radius, float height,
            float stepHeight, RaycastHit obstacle, out Vector3 stepped)
        {
            stepped = position;
            if (CharacterSurface(obstacle.collider)) { stepDiagnostic = "Another character blocks travel; body is not a stair"; return false; }
            Vector3 planar = new Vector3(displacement.x, 0f, displacement.z);
            if (planar.sqrMagnitude < .000001f) return false;
            Vector3 forward = planar.normalized;
            Vector3 leading = obstacle.point + forward * (Skin * 1.5f);
            Vector3 offset = leading - position; offset.y = 0f;
            // Degenerate cast normals/contacts must not become a distant probe.
            // Discard only the suspect hit point. The remaining six probes are
            // bounded relative to the actual capsule and still certify a tread.
            bool leadingValid = Finite(obstacle.point) && obstacle.collider != null &&
                obstacle.normal.sqrMagnitude > .25f &&
                offset.sqrMagnitude <= (radius + planar.magnitude + .1f) * (radius + planar.magnitude + .1f);
            leading.y = position.y + stepHeight + .08f;
            RaycastHit tread = new RaycastHit();
            bool measured = false;
            float measuredRise = 0f;
            // A cast against a combined floor/wall mesh may report a contact
            // on the lower floor. Also probe at the capsule's forward reach;
            // a zero-rise first ray is not evidence that no tread exists.
            Vector3 lateral = Vector3.Cross(Vector3.up, forward);
            for (int probe = 0; probe < 7; ++probe)
            {
                if (probe == 0 && !leadingValid) continue;
                Vector3 origin = probe == 0 ? leading :
                    position + forward * (radius + (probe == 1 ? Skin * 1.5f : .085f));
                if (probe >= 3)
                {
                    float side = (probe & 1) == 1 ? 1f : -1f;
                    float reach = radius + (probe < 5 ? Skin * 1.5f : .085f);
                    origin = position + forward * reach + lateral * (side * radius * .45f);
                }
                origin.y = position.y + stepHeight + .08f;
                RaycastHit found;
                if (!Ground(origin, stepHeight + .16f, out found)) continue;
                float foundRise = found.point.y - position.y;
                measuredRise = foundRise;
                // A shallow ramp's collision seam may be reported as a wall.
                // Requiring a 1.5cm riser rejected a valid gentle incline.
                if (foundRise < .002f || foundRise > stepHeight + .025f) continue;
                tread = found; measured = true; break;
            }
            if (!measured)
            {
                stepDiagnostic = "Step blocked by " + ColliderLabel(obstacle.collider) + ": no reachable tread; last measured rise " + measuredRise.ToString("F2") + " m; limit " + stepHeight.ToString("F2") + " m";
                return false;
            }
            float rise = tread.point.y - position.y;
            if (rise < .002f || rise > stepHeight + .025f)
            {
                stepDiagnostic = "Step blocked by " + ColliderLabel(obstacle.collider) + ": measured rise " + rise.ToString("F2") + " m; limit " + stepHeight.ToString("F2") + " m";
                return false;
            }
            RaycastHit hit;
            float lift = rise + Skin * 1.5f;
            if (Sweep(position, radius, height, Vector3.up, lift, false, out hit))
            {
                stepDiagnostic = "Step overhead blocked by " + ColliderLabel(hit.collider);
                return false;
            }
            Vector3 raised = position + Vector3.up * lift;
            if (Sweep(raised, radius, height, forward, planar.magnitude, false, out hit))
            {
                stepDiagnostic = "Raised step blocked by " + ColliderLabel(hit.collider);
                return false;
            }
            Vector3 fullTarget = raised + planar;
            fullTarget.y = tread.point.y;
            if (Occupied(fullTarget, radius, height, tread.normal))
            {
                stepDiagnostic = "Step body clearance blocked at " + ColliderLabel(tread.collider);
                return false;
            }
            // Certify the whole measured lift first, then execute only this
            // frame's bounded part. The body must not appear instantly on the
            // next height level. Forward travel waits at the riser until the
            // partially raised capsule can actually clear it.
            float partialLift = Mathf.Min(rise, SupportRiseSpeed(displacement / Mathf.Max(.0001f, frameStepTime)) * frameStepTime);
            Vector3 target = position + Vector3.up * partialLift;
            if (Sweep(position, radius, height, Vector3.up, partialLift, false, out hit))
            {
                stepDiagnostic = "Step lift blocked by " + ColliderLabel(hit.collider);
                return false;
            }
            float travel = planar.magnitude;
            if (Sweep(target, radius, height, forward, travel, true, out hit))
                travel = saturated ? 0f : Mathf.Clamp(hit.distance - Skin, 0f, travel);
            target += forward * travel;
            if (Occupied(target, radius, height, tread.normal))
            {
                stepDiagnostic = "Step transition clearance blocked at " + ColliderLabel(tread.collider);
                return false;
            }
            if (!stepSupportActive || stepCollider == null || stepCollider != tread.collider ||
                Mathf.Abs(stepCollider.transform.TransformPoint(stepLocalPoint).y - tread.point.y) > .035f)
                stepStartY = position.y;
            stepLiftLimit = stepHeight;
            stepSupportActive = true;
            stepCollider = tread.collider;
            stepLocalPoint = stepCollider.transform.InverseTransformPoint(tread.point);
            stepDiagnostic = "Measured tread " + rise.ToString("F2") + " m; bounded lift " + partialLift.ToString("F3") + " m at " + ColliderLabel(tread.collider);
            stepped = target;
            return true;
        }

        private bool Support(Vector3 position, float rise, float range, float radius, out RaycastHit support)
        {
            bool centreFound = Ground(position + Vector3.up * rise, range, out support);
            if (!stepSupportActive || stepCollider == null || !Admitted(stepCollider))
            { stepSupportActive = false; return centreFound; }
            Vector3 point = stepCollider.transform.TransformPoint(stepLocalPoint);
            Vector3 offset = point - position; offset.y = 0f;
            if (offset.sqrMagnitude > (radius + .14f) * (radius + .14f) ||
                Mathf.Abs(point.y - position.y) > stepLiftLimit + .07f ||
                point.y - stepStartY > stepLiftLimit + .035f)
            { stepSupportActive = false; return centreFound; }
            // Once the body centre is over the tread, ordinary centre support
            // resumes. Revalidate the leading contact while crossing the edge;
            // cached positions alone never certify a deleted or moved stair.
            if (centreFound && support.point.y >= point.y - .025f)
            { stepSupportActive = false; return true; }
            RaycastHit leading;
            Vector3 origin = point + Vector3.up * .07f;
            if (Ground(origin, .14f, out leading) && Mathf.Abs(leading.point.y - point.y) <= .035f)
            { support = leading; return true; }
            stepSupportActive = false;
            return centreFound;
        }

        private string ColliderLabel(Collider collider)
        {
            if (collider == null) return saturated ? "query limit" : "unknown geometry";
            Transform t = collider.transform;
            if (proxyIds.Contains(collider.GetInstanceID()) && t.parent != null) t = t.parent;
            return t.name + "#" + collider.GetInstanceID();
        }

        // A clearance score only: 1 means the complete desired camera path is
        // clear, 0 means blocked at its origin, invalid input, or saturation.
        // Comparing shoulders must not change the user's chosen zoom distance.
        // At most four non-allocating physics calls (two buffer sizes for the
        // initial overlap and path sweep); ordinary queries require two calls.
        internal float CameraObstruction(Vector3 anchor, Vector3 desired, float radius)
        {
            if (disposed || !Finite(anchor) || !Finite(desired) || Single.IsNaN(radius) || Single.IsInfinity(radius)) return 0f;
            Vector3 delta = desired - anchor;
            if (!Finite(delta)) return 0f;
            float length = delta.magnitude;
            if (Single.IsNaN(length) || Single.IsInfinity(length)) return 0f;
            radius = Mathf.Clamp(radius, .03f, .4f);
            try
            {
                BeginQueries();
                // A sweep beginning inside geometry may omit that collider.
                // Resolve it explicitly with the same admission rules as the
                // sweep, so self/gizmo overlaps do not hide a real obstruction.
                int overlapCount = OverlapSphereNonAlloc(anchor, radius, overlaps, -1, QueryTriggerInteraction.Ignore);
                Collider[] overlapBuffer = overlaps;
                if (overlapCount == overlaps.Length)
                {
                    overlapCount = OverlapSphereNonAlloc(anchor, radius, largeOverlaps, -1, QueryTriggerInteraction.Ignore);
                    overlapBuffer = largeOverlaps;
                    if (overlapCount == largeOverlaps.Length) return 0f;
                }
                for (int i = 0; i < overlapCount; ++i) if (Admitted(overlapBuffer[i])) return 0f;
                if (length < .001f) return 1f;
                int count = SphereCastNonAlloc(anchor, radius, delta / length, hits, length, -1, QueryTriggerInteraction.Ignore);
                RaycastHit[] buffer = hits;
                if (count == hits.Length)
                {
                    count = SphereCastNonAlloc(anchor, radius, delta / length, largeHits, length, -1, QueryTriggerInteraction.Ignore);
                    buffer = largeHits;
                    if (count == largeHits.Length) return 0f;
                }
                float nearest = Single.PositiveInfinity;
                for (int i = 0; i < count; ++i)
                {
                    RaycastHit hit = buffer[i];
                    if (!Admitted(hit.collider)) continue;
                    if (Single.IsNaN(hit.distance) || Single.IsInfinity(hit.distance) || hit.distance < 0f) return 0f;
                    if (hit.distance < nearest) nearest = hit.distance;
                }
                return Single.IsPositiveInfinity(nearest) ? 1f : Mathf.Clamp01((nearest - .04f) / length);
            }
            finally { EndQueries(); }
        }

        internal Vector3 CameraClip(Vector3 anchor, Vector3 desired, float radius)
        {
            if (disposed || !Finite(anchor) || !Finite(desired)) return anchor;
            Vector3 delta = desired - anchor;
            float length = delta.magnitude;
            if (length < .001f) return desired;
            radius = Mathf.Clamp(radius, .03f, .4f);
            BeginQueries();
            try
            {
                int count = SphereCastNonAlloc(anchor, radius, delta / length, hits, length, -1, QueryTriggerInteraction.Ignore);
                RaycastHit[] buffer = hits;
                if (count == hits.Length)
                {
                    count = SphereCastNonAlloc(anchor, radius, delta / length, largeHits, length, -1, QueryTriggerInteraction.Ignore);
                    buffer = largeHits;
                    if (count == largeHits.Length) return anchor;
                }
                float nearest = length;
                for (int i = 0; i < count; ++i)
                    if (buffer[i].distance < nearest && Admitted(buffer[i].collider)) nearest = buffer[i].distance;
                return anchor + delta / length * Mathf.Max(0f, nearest - .04f);
            }
            finally { EndQueries(); }
        }

        private static double ElapsedMilliseconds(long started)
        { return (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency; }

        private void StartPerformanceFrame()
        {
            if (perfFrame == Time.frameCount) return;
            perfFrame = Time.frameCount; framePhysicsQueries = frameScopes = frameProxyToggles = frameCharacterRefits = 0;
            physicsFrameMs = 0.0;
        }

        private void RecordPhysics(long started)
        {
            double elapsed = ElapsedMilliseconds(started);
            framePhysicsQueries++; totalPhysicsQueries++; physicsFrameMs += elapsed;
            physicsQueryMaxMs = Math.Max(physicsQueryMaxMs, elapsed);
        }

        private int RaycastNonAlloc(Vector3 origin, Vector3 direction, RaycastHit[] results, float distance, int mask, QueryTriggerInteraction trigger)
        {
            StartPerformanceFrame(); long started = Stopwatch.GetTimestamp();
            try { return Physics.RaycastNonAlloc(origin, direction, results, distance, mask, trigger); }
            finally { RecordPhysics(started); }
        }

        private int SphereCastNonAlloc(Vector3 origin, float radius, Vector3 direction, RaycastHit[] results, float distance, int mask, QueryTriggerInteraction trigger)
        {
            StartPerformanceFrame(); long started = Stopwatch.GetTimestamp();
            try { return Physics.SphereCastNonAlloc(origin, radius, direction, results, distance, mask, trigger); }
            finally { RecordPhysics(started); }
        }

        private int CapsuleCastNonAlloc(Vector3 a, Vector3 b, float radius, Vector3 direction, RaycastHit[] results, float distance, int mask, QueryTriggerInteraction trigger)
        {
            StartPerformanceFrame(); long started = Stopwatch.GetTimestamp();
            try { return Physics.CapsuleCastNonAlloc(a, b, radius, direction, results, distance, mask, trigger); }
            finally { RecordPhysics(started); }
        }

        private int OverlapSphereNonAlloc(Vector3 centre, float radius, Collider[] results, int mask, QueryTriggerInteraction trigger)
        {
            StartPerformanceFrame(); long started = Stopwatch.GetTimestamp();
            try { return Physics.OverlapSphereNonAlloc(centre, radius, results, mask, trigger); }
            finally { RecordPhysics(started); }
        }

        private int OverlapBoxNonAlloc(Vector3 centre, Vector3 halfExtents, Collider[] results, int mask, QueryTriggerInteraction trigger)
        {
            StartPerformanceFrame(); long started = Stopwatch.GetTimestamp();
            try { return Physics.OverlapBoxNonAlloc(centre, halfExtents, results, Quaternion.identity, mask, trigger); }
            finally { RecordPhysics(started); }
        }

        private int OverlapCapsuleNonAlloc(Vector3 a, Vector3 b, float radius, Collider[] results, int mask, QueryTriggerInteraction trigger)
        {
            StartPerformanceFrame(); long started = Stopwatch.GetTimestamp();
            try { return Physics.OverlapCapsuleNonAlloc(a, b, radius, results, mask, trigger); }
            finally { RecordPhysics(started); }
        }

        internal string Diagnostics()
        {
            return "contacts=" + ProxyCount + "; building=" + IsBuilding + "; skipped=" + rejectedMeshes +
                "; character bodies=" + characters.Count + "/" + MaxContactCharacters + "; body contact capsules=" + characterProxyIds.Count +
                "; hand queries=" + contactQueries + "/" + MaxContactQueries + ", contact pass " + contactElapsedMs.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) + "ms" +
                (contactRefinementDeferred ? " (new curls/acquisition deferred by soft 4ms budget)" : "") +
                "; " + PerformanceNote + "; geometry revision=" + geometryRevision +
                "; " + CharacterCoverage + "; " + EnvelopeNote +
                "; motor=" + (wasGrounded ? "grounded" : "airborne") + ", vertical=" + verticalSpeed.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) +
                "m/s, air=" + airborneSeconds.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) + "s, last landing=" + lastLandingSpeed.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) + "m/s" +
                "; blocker=" + (blockingSurface == null ? "clear" : ColliderLabel(blockingSurface)) + ", proof queries=" + blockingChecks +
                "; mesh failures=" + failedMeshCount + "; registry changes=" + registryChanges + "; " + CoverageNote +
                "; " + itemDetails + "; " + LastNote;
        }

        internal void Clear()
        {
            DisableOwnHandQueries();
            foreach (OwnHand hand in ownHands) RemoveOwnHand(hand);
            ownHandProxyIds.Clear(); ownHandRig = null; nextOwnHandRefresh = 0f;
            ownHandScopeCount = softSurfaceAdmissionDepth = ownHandParts = 0;
            ownHandNote = "own hands pending";
            measuredCharacters.Clear();
            nativeCharacters.Clear();
            for (int i = surfaces.Count - 1; i >= 0; --i) RemoveSurface(surfaces[i]);
            List<int> characterKeys = new List<int>(characters.Keys);
            foreach (int id in characterKeys) RemoveCharacter(id);
            byFilter.Clear(); proxyIds.Clear(); proxyObjectIds.Clear(); inventory.Clear(); visited.Clear(); failedMeshes.Clear();
            characterProxyIds.Clear(); admissionCache.Clear(); admissionFrame = -1; geometryRevision++;
            envelopeFrame = -1; envelopeQueries = 0; envelopeLimited = false;
            staleCharacters.Clear(); removedItems.Clear(); publishedItems.Clear(); footQueryFrame = contactQueryFrame = -1; footQueries = contactQueries = 0;
            if (itemIterator != null) { itemIterator.Dispose(); itemIterator = null; }
            items.Clear(); itemRoots.Clear();
            scopeProxies.Clear(); queryDepth = 0; validateCursor = 0;
            nativeSuppressedCharacters.Clear(); nativeCollisionDepth = 0;
            hasSafePosition = false; wasGrounded = false; verticalSpeed = 0f;
            airPlanarVelocity = Vector3.zero; airborneSeconds = lastLandingSpeed = 0f;
            ClearBlockingSurface(); blockingChecks = 0;
            nextInventory = 0f; sweepStarted = false; initialInventoryComplete = false;
            skippedCapacity = skippedLarge = skippedFailed = sweepCapacity = sweepLarge = sweepFailed = 0;
            contactGroundY = 1f;
            stepSupportActive = false; stepCollider = null; stepDiagnostic = null;
            stepStartY = stepLiftLimit = frameStepTime = 0f;
            itemCoverage = "Workspace item inventory pending"; itemDetails = "";
            LastNote = "Preparing nearby scene contacts";
        }

        public void Dispose()
        {
            if (disposed) return;
            Clear(); measuredCharacters.Dispose(); nativeCharacters.Dispose();
            if (envelopeProbe != null) UnityEngine.Object.Destroy(envelopeProbe.gameObject);
            if (softProbe != null) UnityEngine.Object.Destroy(softProbe.gameObject);
            if (blockingProbe != null) UnityEngine.Object.Destroy(blockingProbe.gameObject);
            disposed = true;
        }

        private static bool Finite(float value) { return !Single.IsNaN(value) && !Single.IsInfinity(value); }

        private static bool Finite(Vector3 p)
        {
            return !(Single.IsNaN(p.x) || Single.IsNaN(p.y) || Single.IsNaN(p.z) ||
                Single.IsInfinity(p.x) || Single.IsInfinity(p.y) || Single.IsInfinity(p.z));
        }
    }
}
