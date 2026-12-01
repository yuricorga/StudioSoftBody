using System;
using System.Collections.Generic;
using System.Diagnostics;
using Studio;
using UnityEngine;

namespace StudioSoftBody
{
    // Measured render silhouettes, represented by bounded bone-local primitives.
    // No character BakeMesh, mesh cooking, or full hierarchy walk in a query.
    internal sealed class C2CharacterGeometry : IDisposable
    {
        private const int MaxVolumes = 384, MaxPerActor = 72, MaxSourcesPerActor = 28, MaxActors = 16;
        private const int MaxSourceVertices = 32768, MaxReservedVertices = 262144;
        private const int MaxSamples = 4096, VertexChunk = 192;
        private const float DetailRadius = 3.5f;
        private sealed class Group
        {
            internal Transform Bone;
            internal Bounds Bounds;
            internal int Count, Priority;
        }
        private sealed class Volume
        {
            internal Collider Collider;
            internal Transform Anchor;
            internal Vector3 LocalCentre;
            internal float Extent;
        }
        private sealed class Source
        {
            internal Renderer Renderer;
            internal Mesh Mesh;
            internal SkinnedMeshRenderer Skin;
            internal Transform[] Bones;
            internal Transform[] TrackedBones;
            internal Matrix4x4[] Bind;
            internal Vector3[] Vertices;
            internal BoneWeight[] Weights;
            internal Vector3[] BlendDelta;
            internal float[] BlendWeights;
            internal int ShapeCursor, BlendVertex, Vertex, Stride, Reserved;
            internal int BuildCursor;
            internal bool ShapeLoaded, Built, Complete, FullCoverage, LastVisible, Dirty;
            internal int UnmeasuredShapes;
            internal readonly Dictionary<int, Group> Groups = new Dictionary<int, Group>();
            internal readonly List<Group> Ordered = new List<Group>();
            internal readonly List<Volume> Volumes = new List<Volume>();
        }
        private sealed class Actor
        {
            internal int Id;
            internal OCIChar Character;
            internal Transform Root;
            internal float NextScan;
            internal int Volumes, Skipped;
            internal readonly Stack<Transform> Scan = new Stack<Transform>();
            internal readonly Dictionary<int, Source> ByRenderer = new Dictionary<int, Source>();
            internal readonly List<Source> Sources = new List<Source>();
            internal Source Pending;
        }
        private readonly Transform self;
        private readonly Action<Collider> add, remove;
        private readonly Action changed;
        private readonly Dictionary<int, Actor> actors = new Dictionary<int, Actor>();
        private readonly List<Actor> ordered = new List<Actor>();
        private readonly List<int> gone = new List<int>();
        private readonly List<int> staleActors = new List<int>(MaxActors);
        private int actorCursor, volumeCount, reservedVertices, skippedVertices, failedSources, preparedSources, blendApproximations;
        private Vector3 centre;
        private bool disposed;

        internal C2CharacterGeometry(Transform owner, Action<Collider> onAdd, Action<Collider> onRemove, Action onChanged)
        { self = owner; add = onAdd; remove = onRemove; changed = onChanged; }
        internal string Note
        {
            get
            {
                int pending = 0, skipped = 0;
                foreach (Actor actor in ordered) { if (actor.Pending != null || actor.Scan.Count > 0) pending++; skipped += actor.Skipped; }
                return "measured character silhouettes " + volumeCount + "/" + MaxVolumes + " volumes, " + preparedSources +
                    " sources; preparing " + pending + "; reserved mesh vertices " + reservedVertices + "/" + MaxReservedVertices +
                    "; unmeasured sources " + (skipped + skippedVertices + failedSources) + "; extra blend shapes " + blendApproximations;
            }
        }

        internal void Register(int id, OCIChar character)
        {
            if (disposed || character == null || character.charInfo == null) return;
            Actor actor;
            if (actors.TryGetValue(id, out actor))
            {
                if (ReferenceEquals(actor.Character, character) && actor.Root == character.charInfo.transform) return;
                Remove(id);
            }
            Transform root = character.charInfo.transform;
            if (root == self) return;
            if (actors.Count >= MaxActors) return;
            actor = new Actor { Id = id, Character = character, Root = root };
            actor.Scan.Push(root); actors.Add(id, actor); ordered.Add(actor);
        }

        private bool ActorVisible(Actor actor)
        {
            if (actor.Root == null || actor.Character == null || actor.Character.charInfo == null ||
                actor.Character.charInfo.transform != actor.Root || !C2Environment.CharacterVisibleNow(actor.Character)) return false;
            Studio.Studio studio = Singleton<Studio.Studio>.Instance; ObjectCtrlInfo current;
            return studio != null && studio.dicObjectCtrl != null && studio.dicObjectCtrl.TryGetValue(actor.Id, out current) && ReferenceEquals(current, actor.Character);
        }

        internal void Tick(Vector3 position, long deadline)
        {
            if (disposed) return;
            centre = position;
            // Cull once per maintenance pass; removed actors must not retain
            // cached vertex reservations and block later actors from preparing.
            staleActors.Clear();
            foreach (Actor current in ordered) if (!ActorVisible(current) ||
                (current.Root.position - centre).sqrMagnitude > 9f * 9f) staleActors.Add(current.Id);
            for (int i = 0; i < staleActors.Count; ++i) Remove(staleActors[i]);
            int work = 0;
            while (ordered.Count > 0 && work++ < 48 && Stopwatch.GetTimestamp() < deadline)
            {
                if (actorCursor >= ordered.Count) actorCursor = 0;
                Actor actor = ordered[actorCursor++];
                if (!ActorVisible(actor) || (actor.Root.position - centre).sqrMagnitude > DetailRadius * DetailRadius) continue;
                if (actor.Pending != null)
                {
                    try { if (PrepareChunk(actor, actor.Pending)) actor.Pending = null; }
                    catch (Exception) { failedSources++; DestroySource(actor, actor.Pending); actor.Pending = null; }
                    continue;
                }
                if (actor.Scan.Count == 0)
                {
                    if (Time.unscaledTime < actor.NextScan) continue;
                    // Revisit the hierarchy incrementally for outfit/accessory
                    // changes; existing renderer/mesh snapshots are reused.
                    actor.Scan.Push(actor.Root); actor.NextScan = Time.unscaledTime + 2f;
                    for (int i = actor.Sources.Count - 1; i >= 0; --i)
                    {
                        Source source = actor.Sources[i];
                        if (!SourceCurrent(source) || BlendChanged(source)) DestroySource(actor, source);
                    }
                }
                if (actor.Scan.Count == 0) continue;
                Transform transform = actor.Scan.Pop();
                if (transform == null || !transform.gameObject.activeInHierarchy || Helper(transform)) continue;
                ChaControl nestedCharacter = transform.GetComponent<ChaControl>();
                if (nestedCharacter != null && !ReferenceEquals(nestedCharacter, actor.Character.charInfo)) continue;
                for (int i = transform.childCount - 1; i >= 0; --i) actor.Scan.Push(transform.GetChild(i));
                Renderer renderer = transform.GetComponent<Renderer>();
                if (renderer == null || !renderer.enabled || !(renderer is MeshRenderer || renderer is SkinnedMeshRenderer)) continue;
                int rendererId = renderer.GetInstanceID();
                Source existing;
                if (actor.ByRenderer.TryGetValue(rendererId, out existing)) continue;
                if (actor.Sources.Count >= MaxSourcesPerActor || actor.Volumes >= MaxPerActor || volumeCount >= MaxVolumes)
                { actor.Skipped++; continue; }
                try
                {
                    SkinnedMeshRenderer skin = renderer as SkinnedMeshRenderer;
                    MeshFilter filter = skin == null ? transform.GetComponent<MeshFilter>() : null;
                    Mesh mesh = skin != null ? skin.sharedMesh : filter != null ? filter.sharedMesh : null;
                    if (mesh == null || mesh.vertexCount == 0) continue;
                    int count = mesh.vertexCount;
                    if (count > MaxSourceVertices || reservedVertices + count > MaxReservedVertices) { skippedVertices++; continue; }
                    Source source = new Source { Renderer = renderer, Skin = skin, Mesh = mesh, Reserved = count,
                        Vertices = mesh.vertices, Stride = Mathf.Max(1, (count + MaxSamples - 1) / MaxSamples), LastVisible = true };
                    if (skin != null)
                    {
                        source.Bones = skin.bones; source.TrackedBones = source.Bones;
                        source.Bind = mesh.bindposes; source.Weights = mesh.boneWeights;
                        int shapes = mesh.blendShapeCount;
                        source.BlendWeights = new float[shapes];
                        int active = 0;
                        for (int b = 0; b < shapes; ++b)
                        {
                            float weight = skin.GetBlendShapeWeight(b);
                            source.BlendWeights[b] = weight;
                            if (Mathf.Abs(weight) > .001f && ++active > 4) source.UnmeasuredShapes++;
                        }
                        if (active > 0) source.BlendDelta = new Vector3[count];
                    }
                    actor.ByRenderer.Add(rendererId, source); actor.Sources.Add(source);
                    reservedVertices += count; actor.Pending = source;
                }
                catch (Exception) { failedSources++; }
            }
        }

        private bool PrepareChunk(Actor actor, Source source)
        {
            if (!SourceCurrent(source)) { DestroySource(actor, source); return true; }
            // Apply up to four active authored blend shapes without BakeMesh.
            // Each native delta read is bounded by MaxSourceVertices; arithmetic
            // is sliced across maintenance frames. Multi-frame shapes use their
            // final authored frame scaled by its weight (reported approximation).
            if (source.Skin != null && source.BlendDelta != null && source.ShapeCursor < source.BlendWeights.Length)
            {
                int activeBefore = 0;
                for (int i = 0; i < source.ShapeCursor; ++i) if (Mathf.Abs(source.BlendWeights[i]) > .001f) activeBefore++;
                while (source.ShapeCursor < source.BlendWeights.Length &&
                    (Mathf.Abs(source.BlendWeights[source.ShapeCursor]) <= .001f || activeBefore >= 4)) source.ShapeCursor++;
                if (source.ShapeCursor < source.BlendWeights.Length)
                {
                    int shape = source.ShapeCursor, frames = source.Mesh.GetBlendShapeFrameCount(shape);
                    if (frames == 0) { source.ShapeCursor++; return false; }
                    if (!source.ShapeLoaded)
                    {
                        source.Mesh.GetBlendShapeFrameVertices(shape, frames - 1, source.BlendDelta, null, null);
                        source.ShapeLoaded = true; source.BlendVertex = 0;
                        return false;
                    }
                    float frameWeight = source.Mesh.GetBlendShapeFrameWeight(shape, frames - 1);
                    float weight = source.BlendWeights[shape] / Mathf.Max(.001f, Mathf.Abs(frameWeight));
                    int end = Mathf.Min(source.Vertices.Length, source.BlendVertex + VertexChunk);
                    for (int i = source.BlendVertex; i < end; ++i) source.Vertices[i] += source.BlendDelta[i] * weight;
                    source.BlendVertex = end;
                    if (end == source.Vertices.Length) { source.ShapeLoaded = false; source.ShapeCursor++; }
                    return false;
                }
                source.BlendDelta = null;
            }
            int processed = 0;
            for (; !source.Built && source.Vertex < source.Vertices.Length && processed++ < VertexChunk; source.Vertex += source.Stride)
            {
                int vertex = source.Vertex, index = -1;
                if (source.Skin != null && source.Weights != null && vertex < source.Weights.Length)
                {
                    BoneWeight weight = source.Weights[vertex]; float best = weight.weight0; index = weight.boneIndex0;
                    if (weight.weight1 > best) { best = weight.weight1; index = weight.boneIndex1; }
                    if (weight.weight2 > best) { best = weight.weight2; index = weight.boneIndex2; }
                    if (weight.weight3 > best) { best = weight.weight3; index = weight.boneIndex3; }
                    if (best < .001f || source.Bones == null || source.Bind == null || index < 0 || index >= source.Bones.Length || index >= source.Bind.Length || source.Bones[index] == null) index = -1;
                }
                Transform anchor = index >= 0 ? source.Bones[index] : source.Renderer.transform;
                if (Helper(anchor)) continue;
                Vector3 point = index >= 0 ? source.Bind[index].MultiplyPoint3x4(source.Vertices[vertex]) : source.Vertices[vertex];
                if (!Finite(point)) continue;
                Group group;
                if (!source.Groups.TryGetValue(index, out group))
                { group = new Group { Bone = anchor, Bounds = new Bounds(point, Vector3.zero), Priority = Priority(anchor), Count = 1 }; source.Groups.Add(index, group); }
                else { group.Bounds.Encapsulate(point); group.Count++; }
            }
            if (source.Vertex < source.Vertices.Length) return false;
            if (!source.Built)
            {
                foreach (Group group in source.Groups.Values) if (group.Count >= 3) source.Ordered.Add(group);
                source.Ordered.Sort(delegate(Group a, Group b) { int p = b.Priority.CompareTo(a.Priority); return p != 0 ? p : b.Count.CompareTo(a.Count); });
                source.Built = true; source.BuildCursor = 0;
            }
            int built = 0;
            while (source.BuildCursor < source.Ordered.Count && built++ < 2 && actor.Volumes < MaxPerActor && volumeCount < MaxVolumes)
            {
                Group group = source.Ordered[source.BuildCursor++];
                if (CreateVolume(source, group)) { actor.Volumes++; volumeCount++; }
            }
            if (source.BuildCursor < source.Ordered.Count && actor.Volumes < MaxPerActor && volumeCount < MaxVolumes) return false;
            if (source.BuildCursor < source.Ordered.Count) actor.Skipped += source.Ordered.Count - source.BuildCursor;
            source.FullCoverage = source.BuildCursor >= source.Ordered.Count;
            source.Vertices = null; source.Weights = null; source.Bind = null; source.Bones = null; source.BlendDelta = null;
            source.Groups.Clear(); source.Ordered.Clear(); source.Dirty = false; preparedSources++;
            source.Complete = true;
            blendApproximations += source.UnmeasuredShapes;
            return true;
        }

        private bool CreateVolume(Source source, Group group)
        {
            if (group.Bone == null) return false;
            Bounds bounds = group.Bounds;
            Vector3 size = bounds.size, extents = bounds.extents;
            if (!Finite(size) || size.sqrMagnitude < .00001f || size.magnitude > 4f) return false;
            // Never parent under the other character: an accessory's DynamicBone
            // treats every child below its root as part of the chain, and an
            // extra child collapsed soft-penis accessories (SoS Cock Soft) flat.
            // The volume follows its bone in Enable instead.
            GameObject item = new GameObject("C2.MeasuredCharacter"); item.hideFlags = HideFlags.HideAndDontSave; item.layer = 2;
            FollowBone(item.transform, group.Bone);
            int axis = size.y >= size.x && size.y >= size.z ? 1 : size.x >= size.z ? 0 : 2;
            float along = size[axis], cross = Mathf.Max(size[(axis + 1) % 3], size[(axis + 2) % 3]);
            Collider collider;
            if (along > cross * 1.4f || group.Priority >= 4)
            {
                CapsuleCollider capsule = item.AddComponent<CapsuleCollider>(); capsule.enabled = false;
                capsule.direction = axis; capsule.center = bounds.center;
                capsule.radius = Mathf.Max(.004f, cross * .5f);
                capsule.height = Mathf.Max(capsule.radius * 2f, along + capsule.radius * .4f);
                collider = capsule;
            }
            else
            {
                BoxCollider box = item.AddComponent<BoxCollider>(); box.enabled = false;
                box.center = bounds.center; box.size = new Vector3(Mathf.Max(.008f, size.x), Mathf.Max(.008f, size.y), Mathf.Max(.008f, size.z));
                collider = box;
            }
            source.Volumes.Add(new Volume { Collider = collider, Anchor = group.Bone, LocalCentre = bounds.center, Extent = extents.magnitude + .015f });
            add(collider); return true;
        }

        internal int Enable(List<Collider> scope, Vector3 position)
        {
            if (disposed) return 0;
            int enabled = 0;
            foreach (Actor actor in ordered)
            {
                if (!ActorVisible(actor) || (actor.Root.position - position).sqrMagnitude > DetailRadius * DetailRadius) continue;
                foreach (Source source in actor.Sources)
                {
                    bool visible = SourceCurrent(source) && source.Renderer.enabled && source.Renderer.gameObject.activeInHierarchy;
                    if (visible != source.LastVisible) { source.LastVisible = visible; changed(); }
                    if (!visible) continue;
                    foreach (Volume volume in source.Volumes)
                    {
                        if (volume.Collider == null || volume.Anchor == null || !volume.Anchor.gameObject.activeInHierarchy) continue;
                        Vector3 scale = volume.Anchor.lossyScale;
                        float radius = volume.Extent * Mathf.Max(Mathf.Abs(scale.x), Mathf.Max(Mathf.Abs(scale.y), Mathf.Abs(scale.z)));
                        float range = 2.25f + radius;
                        if ((volume.Anchor.TransformPoint(volume.LocalCentre) - position).sqrMagnitude > range * range) continue;
                        FollowBone(volume.Collider.transform, volume.Anchor);
                        volume.Collider.enabled = true; scope.Add(volume.Collider); enabled++;
                    }
                }
            }
            return enabled;
        }

        // Copies the bone's pose onto an unparented volume (same frame the old
        // child had, apart from shear under non-uniformly scaled parents).
        private static void FollowBone(Transform volume, Transform bone)
        {
            volume.position = bone.position; volume.rotation = bone.rotation;
            Vector3 scale = bone.lossyScale;
            if (Finite(scale)) volume.localScale = scale;
        }

        internal bool HasBodyCoverage(int id, Vector3 position)
        {
            Actor actor;
            if (!actors.TryGetValue(id, out actor) || !ActorVisible(actor) ||
                (actor.Root.position - position).sqrMagnitude > DetailRadius * DetailRadius) return false;
            foreach (Source source in actor.Sources)
                if (source.Complete && source.FullCoverage && source.Volumes.Count >= 8 && source.Skin != null && SourceCurrent(source) &&
                    source.Renderer.enabled && source.Renderer.gameObject.activeInHierarchy &&
                    (source.Renderer.name ?? "").IndexOf("body", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        private static bool SourceCurrent(Source source)
        {
            if (source == null || source.Renderer == null || source.Mesh == null) return false;
            if (source.Skin != null) return source.Skin.sharedMesh == source.Mesh;
            MeshFilter filter = source.Renderer.GetComponent<MeshFilter>();
            return filter != null && filter.sharedMesh == source.Mesh;
        }
        private static bool BlendChanged(Source source)
        {
            if (source.Skin == null || source.BlendWeights == null) return false;
            Transform[] bones = source.Skin.bones;
            if (source.TrackedBones == null || source.TrackedBones.Length != bones.Length) return true;
            for (int i = 0; i < bones.Length; ++i) if (bones[i] != source.TrackedBones[i]) return true;
            if (source.Mesh.blendShapeCount != source.BlendWeights.Length) return true;
            for (int i = 0; i < source.BlendWeights.Length; ++i)
                if (Mathf.Abs(source.Skin.GetBlendShapeWeight(i) - source.BlendWeights[i]) > .5f) return true;
            return false;
        }
        private static bool Helper(Transform transform)
        {
            if (transform == null) return true;
            string name = transform.name ?? "";
            return name.StartsWith("C2.", StringComparison.Ordinal) || name.IndexOf("Guide", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("hair", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("genital", StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf("penis", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("_dan", StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf("_tama", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("vagina", StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf("Particle", StringComparison.OrdinalIgnoreCase) >= 0;
        }
        private static int Priority(Transform bone)
        {
            string name = bone.name ?? "";
            if (name.IndexOf("bust", StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf("spine", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("head", StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf("hand", StringComparison.OrdinalIgnoreCase) >= 0) return 5;
            if (name.IndexOf("arm", StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf("thigh", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("leg", StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf("foot", StringComparison.OrdinalIgnoreCase) >= 0) return 4;
            return 1;
        }
        private void DestroySource(Actor actor, Source source)
        {
            if (source == null) return;
            foreach (Volume volume in source.Volumes)
            {
                if (volume.Collider == null) continue;
                remove(volume.Collider); volume.Collider.enabled = false; UnityEngine.Object.Destroy(volume.Collider.gameObject);
                volumeCount--; actor.Volumes--;
            }
            reservedVertices = Mathf.Max(0, reservedVertices - source.Reserved);
            if (source.Renderer != null) actor.ByRenderer.Remove(source.Renderer.GetInstanceID());
            else { gone.Clear(); foreach (KeyValuePair<int, Source> row in actor.ByRenderer) if (ReferenceEquals(row.Value, source)) gone.Add(row.Key); foreach (int id in gone) actor.ByRenderer.Remove(id); }
            actor.Sources.Remove(source);
            if (ReferenceEquals(actor.Pending, source)) actor.Pending = null;
            changed();
        }
        internal void Remove(int id)
        {
            Actor actor;
            if (!actors.TryGetValue(id, out actor)) return;
            for (int i = actor.Sources.Count - 1; i >= 0; --i) DestroySource(actor, actor.Sources[i]);
            actors.Remove(id); ordered.Remove(actor);
        }
        internal void Clear()
        { while (ordered.Count > 0) Remove(ordered[ordered.Count - 1].Id); }
        public void Dispose()
        {
            if (disposed) return;
            Clear();
            disposed = true;
        }
        private static bool Finite(Vector3 p)
        { return !(Single.IsNaN(p.x) || Single.IsNaN(p.y) || Single.IsNaN(p.z) || Single.IsInfinity(p.x) || Single.IsInfinity(p.y) || Single.IsInfinity(p.z)); }
    }
}
