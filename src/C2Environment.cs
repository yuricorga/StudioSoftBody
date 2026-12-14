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
        private readonly List<Surface> surfaces = new List<Surface>();
        private readonly Dictionary<int, Surface> byFilter = new Dictionary<int, Surface>();
        private readonly Stack<Transform> inventory = new Stack<Transform>();
        private readonly HashSet<int> visited = new HashSet<int>();
        private readonly Dictionary<int, ItemRecord> items = new Dictionary<int, ItemRecord>();
        private readonly Dictionary<int, ItemRecord> itemRoots = new Dictionary<int, ItemRecord>();
        private IEnumerator<KeyValuePair<int, ObjectCtrlInfo>> itemIterator;
        private readonly HashSet<int> failedMeshes = new HashSet<int>();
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
        private float nextInventory;
        private Vector3 centre;
        private bool disposed, sweepStarted, initialInventoryComplete, sceneSignatureKnown;
        private int rejectedMeshes, failedMeshCount;
        private int skippedCapacity, skippedLarge, skippedFailed, sweepCapacity, sweepLarge, sweepFailed;
        private int cookFrame = -1, registryChanges, completedGeneration;
        private bool registryInterrupted;
        private string itemCoverage = "Workspace item inventory pending";
        private const int MaxContactCharacters = 16;

        internal bool IsBuilding { get { return !disposed && (inventory.Count > 0 || itemIterator != null); } }
        internal string LastNote { get; private set; }
        internal string ItemCoverageNote { get { return itemCoverage; } }
        internal int InventoryVersion { get { return completedGeneration; } }
        internal int GeometryRevision { get { return geometryRevision; } }
        internal string CharacterCoverage { get { return measuredCharacters.Note+"; "+nativeCharacters.Note; } }
        internal string SoftContactNote { get { return "skin contacts " + softPatches + ", candidates " + softCandidates +
            ", physics " + softQueries + "/" + MaxSoftQueries + ", elapsed " +
            Milliseconds(softElapsedMs) +
            "ms, rejected " + softRejected + (softDeferred ? "; partial/budget-limited" : "") + "; " + ownHandNote; } }
        internal bool SoftContactDeferred { get { StartSoftFrame(); return softDeferred; } }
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

        private int OverlapBoxNonAlloc(Vector3 centre, Vector3 halfExtents, Collider[] results, int mask, QueryTriggerInteraction trigger)
        {
            StartPerformanceFrame(); long started = Stopwatch.GetTimestamp();
            try { return Physics.OverlapBoxNonAlloc(centre, halfExtents, results, Quaternion.identity, mask, trigger); }
            finally { RecordPhysics(started); }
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
            staleCharacters.Clear(); removedItems.Clear(); publishedItems.Clear();
            if (itemIterator != null) { itemIterator.Dispose(); itemIterator = null; }
            items.Clear(); itemRoots.Clear();
            scopeProxies.Clear(); queryDepth = 0; validateCursor = 0;
            nativeSuppressedCharacters.Clear(); nativeCollisionDepth = 0;
            nextInventory = 0f; sweepStarted = false; initialInventoryComplete = false;
            skippedCapacity = skippedLarge = skippedFailed = sweepCapacity = sweepLarge = sweepFailed = 0;
            itemCoverage = "Workspace item inventory pending";
            LastNote = "Preparing nearby scene contacts";
        }

        public void Dispose()
        {
            if (disposed) return;
            Clear(); measuredCharacters.Dispose(); nativeCharacters.Dispose();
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
