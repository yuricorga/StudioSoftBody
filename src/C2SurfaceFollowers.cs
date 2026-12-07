using System;
using System.Collections.Generic;
using UnityEngine;

namespace StudioSoftBody
{
    internal sealed partial class C2SoftMeshContact
    {
        // Only small, actor-owned accessory roots on an actual soft branch are
        // eligible. Scene items, held props and skeleton nodes are never targets.
        const int MaxSurfaceFollowers = 16, MaxFollowerSlots = 128;
        const int MaxFollowerRenderers = 12, MaxFollowerSources = 8;
        const int SurfaceTriangleBudget = 8192;
        const float MaxFollowerSize = .12f, MaxFollowerGap = .04f;

        sealed class SurfaceFollower
        {
            internal GameObject Item;
            internal Transform Root, Parent, Branch;
            internal int Slot, Region, A, B, C;
            internal Lease Source;
            internal Vector3 Barycentric, ProbeLocal, BoundPosition, BoundScale;
            internal Quaternion BoundRotation;
            internal Vector3 RenderA, RenderB, RenderC;
            internal bool HasRender, PositionLease, RotationLease;
            internal Vector3 NativePosition, WrittenPosition;
            internal Quaternion NativeRotation, WrittenRotation;
        }

        sealed class FollowerSourcePose
        {
            internal Lease Mesh;
            internal Matrix4x4[] Matrices;
            // A refined native bind baseline changes with the pose. Capture the
            // complete native world surface once, never combine old matrices
            // with a newer baseline during a multi-frame triangle scan.
            internal Vector3[] NativeWorld;
            internal int BlendRevision;
        }

        sealed class FollowerScan
        {
            internal SurfaceFollower Follower;
            internal readonly List<FollowerSourcePose> Sources = new List<FollowerSourcePose>();
            internal int SourceIndex, Triangle;
            internal Vector3 Pivot, Centre;
            internal float DistanceSquare;
            internal bool Complete;
        }

        readonly List<SurfaceFollower> surfaceFollowers = new List<SurfaceFollower>();
        readonly List<SurfaceFollower> surfaceFollowerQueue = new List<SurfaceFollower>();
        FollowerScan surfaceFollowerScan;
        float nextSurfaceFollowerRefresh;

        // Call before skin capture. Native/user changes to either component win:
        // undo a component only if it still equals this component's exact write.
        void BeginSurfaceFollowers()
        {
            for (int i = 0; i < surfaceFollowers.Count; i++) RestoreSurfaceFollower(surfaceFollowers[i]);
        }

        // Call after UploadChanges. A deferred mesh retains its previously
        // uploaded triangle, so its jewelry follows visible skin, not pending work.
        void ApplySurfaceFollowers()
        {
            for (int i = surfaceFollowers.Count - 1; i >= 0; i--)
                if (!ValidSurfaceFollower(surfaceFollowers[i], true))
                { RestoreSurfaceFollower(surfaceFollowers[i]); surfaceFollowers.RemoveAt(i); nextSurfaceFollowerRefresh = 0f; }
            if (Time.realtimeSinceStartup >= nextSurfaceFollowerRefresh)
            { nextSurfaceFollowerRefresh = Time.realtimeSinceStartup + 1f; QueueSurfaceFollowers(); }
            AdvanceSurfaceFollowerBindings();
            for (int i = 0; i < surfaceFollowers.Count; i++) ApplySurfaceFollower(surfaceFollowers[i]);
            ApplyGarments();
        }

        // Call on reset/disable/release, including Dispose before meshes clear.
        void RestoreSurfaceFollowers()
        {
            BeginSurfaceFollowers(); surfaceFollowers.Clear(); surfaceFollowerQueue.Clear();
            surfaceFollowerScan = null; nextSurfaceFollowerRefresh = 0f;
            RestoreGarments();
        }

        bool OwnSurfaceFollower(SurfaceFollower follower)
        {
            if (follower == null || actor == null || actor.charInfo == null || root == null ||
                actor.charInfo.transform != root || follower.Item == null || follower.Root == null ||
                follower.Root != follower.Item.transform || follower.Root == root || follower.Parent == null ||
                follower.Root.parent != follower.Parent || !follower.Root.IsChildOf(root)) return false;
            GameObject[] slots = actor.charInfo.objAccessory;
            return slots != null && follower.Slot >= 0 && follower.Slot < slots.Length && slots[follower.Slot] == follower.Item &&
                !InSurfaceFollowerExcludedTree(follower.Root);
        }

        bool ValidSurfaceFollower(SurfaceFollower follower, bool bound)
        {
            if (!OwnSurfaceFollower(follower) || !follower.Item.activeInHierarchy || follower.Branch == null ||
                !follower.Parent.IsChildOf(follower.Branch) || !SurfaceFollowerPoseUnchanged(follower)) return false;
            if (!bound) return true;
            Lease mesh = follower.Source;
            return mesh != null && meshes.Contains(mesh) && mesh.Body && Active(mesh) && mesh.Triangles != null &&
                follower.A >= 0 && follower.B >= 0 && follower.C >= 0 && follower.A < mesh.Vertices.Length &&
                follower.B < mesh.Vertices.Length && follower.C < mesh.Vertices.Length;
        }

        static bool SurfaceFollowerPoseUnchanged(SurfaceFollower follower)
        {
            return (follower.Root.localPosition - follower.BoundPosition).sqrMagnitude < .00000001f &&
                (follower.Root.localScale - follower.BoundScale).sqrMagnitude < .00000001f &&
                Mathf.Abs(Quaternion.Dot(follower.Root.localRotation, follower.BoundRotation)) > .999999f;
        }

        void QueueSurfaceFollowers()
        {
            if (actor == null || actor.charInfo == null || actor.charInfo.transform != root) return;
            GameObject[] slots = actor.charInfo.objAccessory;
            if (slots == null) return;
            for (int slot = 0; slot < slots.Length && slot < MaxFollowerSlots; slot++)
            {
                GameObject item = slots[slot];
                if (item == null || !item.activeInHierarchy || SurfaceFollowerKnown(item)) continue;
                Transform target = item.transform;
                if (target == null || target == root || target.parent == null || !target.IsChildOf(root) ||
                    InSurfaceFollowerExcludedTree(target) || OwnsNativeSkinBones(target)) continue;
                Transform branch; int region;
                if (!FindSurfaceFollowerBranch(target.parent, out branch, out region)) continue;
                Bounds bounds;
                if (!SurfaceFollowerBounds(target, out bounds)) continue;
                SurfaceFollower follower = new SurfaceFollower { Item = item, Root = target, Parent = target.parent,
                    Slot = slot, Branch = branch, Region = region, ProbeLocal = target.InverseTransformPoint(bounds.center),
                    BoundPosition = target.localPosition, BoundRotation = target.localRotation, BoundScale = target.localScale };
                if (surfaceFollowers.Count + surfaceFollowerQueue.Count + (surfaceFollowerScan != null ? 1 : 0) >= MaxSurfaceFollowers) break;
                surfaceFollowerQueue.Add(follower);
            }
        }

        bool SurfaceFollowerKnown(GameObject item)
        {
            for (int i = 0; i < surfaceFollowers.Count; i++) if (surfaceFollowers[i].Item == item) return true;
            for (int i = 0; i < surfaceFollowerQueue.Count; i++) if (surfaceFollowerQueue[i].Item == item) return true;
            return surfaceFollowerScan != null && surfaceFollowerScan.Follower.Item == item;
        }

        bool InSurfaceFollowerExcludedTree(Transform target)
        {
            if (SurfaceFollowerTreeOverlap(target, actor.charInfo.objHair) ||
                SurfaceFollowerTreeOverlap(target, actor.charInfo.objClothes)) return true;
            GameObject[] slots = actor.charInfo.objAccessory;
            if (slots != null)
                for (int i = 0; i < slots.Length; i++)
                    if (slots[i] != null && slots[i].transform != target && slots[i].transform.IsChildOf(target)) return true;
            return false;
        }

        static bool SurfaceFollowerTreeOverlap(Transform target, GameObject[] excluded)
        {
            if (excluded != null)
                for (int i = 0; i < excluded.Length; i++)
                    if (excluded[i] != null && (target.IsChildOf(excluded[i].transform) || excluded[i].transform.IsChildOf(target))) return true;
            return false;
        }

        bool OwnsNativeSkinBones(Transform target)
        {
            for (int m = 0; m < meshes.Count; m++)
                if (meshes[m].Body && meshes[m].Bones != null)
                    for (int b = 0; b < meshes[m].Bones.Length; b++)
                        if (meshes[m].Bones[b] != null && meshes[m].Bones[b].IsChildOf(target)) return true;
            return false;
        }

        bool FindSurfaceFollowerBranch(Transform parent, out Transform branch, out int region)
        {
            branch = null; region = 0;
            for (Transform cursor = parent; cursor != null && cursor != root; cursor = cursor.parent)
            {
                string name = cursor.name ?? "";
                if (!name.StartsWith("cf_", StringComparison.OrdinalIgnoreCase) &&
                    !name.StartsWith("cm_", StringComparison.OrdinalIgnoreCase)) continue;
                // A native hand/head/firm branch cannot inherit eligibility by
                // passing through another anatomical branch farther up the rig.
                string lower = name.ToLowerInvariant();
                if (lower.IndexOf("hand") >= 0 || lower.IndexOf("wrist") >= 0 || lower.IndexOf("arm") >= 0 ||
                    lower.IndexOf("head") >= 0 || lower.IndexOf("neck") >= 0 || lower.IndexOf("hair") >= 0 ||
                    lower.IndexOf("leg") >= 0 || lower.IndexOf("knee") >= 0 || lower.IndexOf("foot") >= 0) return false;
                for (int m = 0; m < meshes.Count; m++)
                {
                    Lease mesh = meshes[m]; if (!mesh.Body || !Active(mesh) || mesh.BoneProfiles == null) continue;
                    for (int b = 0; b < mesh.BoneProfiles.Length; b++)
                    {
                        C2TissueProfiles.BoneProfile profile = mesh.BoneProfiles[b]; int candidate = (int)profile.Region;
                        if (profile.Start == cursor && candidate >= 1 && candidate <= 3)
                        { branch = cursor; region = candidate; return true; }
                    }
                }
            }
            return false;
        }

        static bool SurfaceFollowerBounds(Transform target, out Bounds bounds)
        {
            bounds = new Bounds(); bool found = false;
            Renderer[] renderers = target.GetComponentsInChildren<Renderer>(true);
            if (renderers == null || renderers.Length == 0 || renderers.Length > MaxFollowerRenderers) return false;
            for (int r = 0; r < renderers.Length; r++)
            {
                Renderer renderer = renderers[r];
                if (renderer == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy) continue;
                SkinnedMeshRenderer skin = renderer as SkinnedMeshRenderer;
                if (skin != null)
                {
                    Transform[] bones = skin.bones;
                    if (bones == null || bones.Length == 0) return false;
                    for (int b = 0; b < bones.Length; b++) if (bones[b] == null || !bones[b].IsChildOf(target)) return false;
                }
                else if (!(renderer is MeshRenderer)) return false;
                Bounds next = renderer.bounds;
                if (!SurfaceFinite(next.center) || !SurfaceFinite(next.size)) return false;
                if (!found) { bounds = next; found = true; } else { bounds.Encapsulate(next.min); bounds.Encapsulate(next.max); }
            }
            Vector3 size = bounds.size;
            return found && Mathf.Max(size.x, Mathf.Max(size.y, size.z)) <= MaxFollowerSize && size.sqrMagnitude > .00000001f;
        }

        FollowerScan StartSurfaceFollowerScan(SurfaceFollower follower)
        {
            if (!ValidSurfaceFollower(follower, false)) return null;
            FollowerScan scan = new FollowerScan { Follower = follower, Pivot = follower.Root.position,
                Centre = follower.Root.TransformPoint(follower.ProbeLocal), DistanceSquare = MaxFollowerGap * MaxFollowerGap };
            for (int m = 0; m < meshes.Count && scan.Sources.Count < MaxFollowerSources; m++)
            {
                Lease mesh = meshes[m];
                if (!mesh.Body || !Active(mesh) || mesh.Triangles == null || mesh.Matrices == null) continue;
                bool sameBranch = false;
                for (int b = 0; b < mesh.BoneProfiles.Length && !sameBranch; b++)
                    sameBranch = mesh.BoneProfiles[b].Start == follower.Branch && (int)mesh.BoneProfiles[b].Region == follower.Region;
                if (sameBranch) scan.Sources.Add(new FollowerSourcePose { Mesh = mesh,
                    Matrices = (Matrix4x4[])mesh.Matrices.Clone(), NativeWorld=(Vector3[])mesh.World.Clone(), BlendRevision = mesh.BlendRevision });
            }
            return scan.Sources.Count > 0 ? scan : null;
        }

        void AdvanceSurfaceFollowerBindings()
        {
            int budget = SurfaceTriangleBudget;
            while (budget > 0)
            {
                if (surfaceFollowerScan == null)
                {
                    if (surfaceFollowerQueue.Count == 0) return;
                    SurfaceFollower queued = surfaceFollowerQueue[0]; surfaceFollowerQueue.RemoveAt(0);
                    surfaceFollowerScan = StartSurfaceFollowerScan(queued);
                    if (surfaceFollowerScan == null) continue;
                }
                FollowerScan scan = surfaceFollowerScan; SurfaceFollower follower = scan.Follower;
                if (!ValidSurfaceFollower(follower, false)) { surfaceFollowerScan = null; continue; }
                if (scan.Complete)
                {
                    if (follower.Source != null && ValidSurfaceFollower(follower, true))
                    {
                        if (follower.Source.Dirty) return;
                        CaptureSurfaceFollowerRender(follower); surfaceFollowers.Add(follower);
                    }
                    surfaceFollowerScan = null; continue;
                }
                if (scan.SourceIndex >= scan.Sources.Count) { scan.Complete = true; continue; }
                FollowerSourcePose pose = scan.Sources[scan.SourceIndex]; Lease mesh = pose.Mesh;
                if (!meshes.Contains(mesh) || !Active(mesh) || mesh.BlendRevision != pose.BlendRevision)
                { surfaceFollowerScan = null; nextSurfaceFollowerRefresh = 0f; continue; }
                if (scan.Triangle + 2 >= mesh.Triangles.Length)
                { scan.SourceIndex++; scan.Triangle = 0; continue; }
                int a = mesh.Triangles[scan.Triangle], b = mesh.Triangles[scan.Triangle + 1], c = mesh.Triangles[scan.Triangle + 2];
                scan.Triangle += 3; budget--;
                if (!SurfaceFollowerVertex(mesh, a, follower) || !SurfaceFollowerVertex(mesh, b, follower) ||
                    !SurfaceFollowerVertex(mesh, c, follower)) continue;
                Vector3 pa = SurfaceNativeSnapshot(pose, a), pb = SurfaceNativeSnapshot(pose, b), pc = SurfaceNativeSnapshot(pose, c);
                if (!SurfaceFinite(pa) || !SurfaceFinite(pb) || !SurfaceFinite(pc) || Vector3.Cross(pb - pa, pc - pa).sqrMagnitude < .000000000001f) continue;
                ConsiderSurfaceFollowerTriangle(scan, mesh, a, b, c, pa, pb, pc, scan.Pivot);
                ConsiderSurfaceFollowerTriangle(scan, mesh, a, b, c, pa, pb, pc, scan.Centre);
            }
        }

        static bool SurfaceFollowerVertex(Lease mesh, int vertex, SurfaceFollower follower)
        {
            if (vertex < 0 || vertex >= mesh.Vertices.Length) return false;
            int identity, region; float share; Transform attachment;
            return SoftBranch(mesh, vertex, out identity, out region, out share, out attachment) &&
                attachment == follower.Branch && region == follower.Region && share > .2f;
        }

        static Vector3 SurfaceNativeSnapshot(FollowerSourcePose pose, int vertex)
        {
            return pose.NativeWorld[vertex];
        }

        static void ConsiderSurfaceFollowerTriangle(FollowerScan scan, Lease mesh, int a, int b, int c,
            Vector3 pa, Vector3 pb, Vector3 pc, Vector3 probe)
        {
            Vector3 bary = SurfaceClosestBarycentric(probe, pa, pb, pc);
            Vector3 point = pa * bary.x + pb * bary.y + pc * bary.z; float distance = (point - probe).sqrMagnitude;
            if (!Finite(distance) || distance >= scan.DistanceSquare) return;
            scan.DistanceSquare = distance; SurfaceFollower follower = scan.Follower;
            follower.Source = mesh; follower.A = a; follower.B = b; follower.C = c; follower.Barycentric = bary;
        }

        static Vector3 SurfaceClosestBarycentric(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
        {
            Vector3 ab = b - a, ac = c - a, ap = p - a; float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
            if (d1 <= 0f && d2 <= 0f) return new Vector3(1f, 0f, 0f);
            Vector3 bp = p - b; float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
            if (d3 >= 0f && d4 <= d3) return new Vector3(0f, 1f, 0f);
            float vc = d1 * d4 - d3 * d2;
            if (vc <= 0f && d1 >= 0f && d3 <= 0f) { float v = d1 / (d1 - d3); return new Vector3(1f - v, v, 0f); }
            Vector3 cp = p - c; float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
            if (d6 >= 0f && d5 <= d6) return new Vector3(0f, 0f, 1f);
            float vb = d5 * d2 - d1 * d6;
            if (vb <= 0f && d2 >= 0f && d6 <= 0f) { float w = d2 / (d2 - d6); return new Vector3(1f - w, 0f, w); }
            float va = d3 * d6 - d5 * d4;
            if (va <= 0f && d4 - d3 >= 0f && d5 - d6 >= 0f)
            { float w = (d4 - d3) / ((d4 - d3) + (d5 - d6)); return new Vector3(0f, 1f - w, w); }
            float inverse = 1f / (va + vb + vc), y = vb * inverse, z = vc * inverse;
            return new Vector3(1f - y - z, y, z);
        }

        static void CaptureSurfaceFollowerRender(SurfaceFollower follower)
        {
            Lease mesh = follower.Source;
            follower.RenderA = mesh.Vertices[follower.A]; follower.RenderB = mesh.Vertices[follower.B];
            follower.RenderC = mesh.Vertices[follower.C]; follower.HasRender = true;
        }

        void ApplySurfaceFollower(SurfaceFollower follower)
        {
            if (!ValidSurfaceFollower(follower, true)) return;
            Lease mesh = follower.Source;
            if (!mesh.Dirty) CaptureSurfaceFollowerRender(follower);
            if (!follower.HasRender) return;
            int a = follower.A, b = follower.B, c = follower.C;
            SkinVertex(mesh, a); SkinVertex(mesh, b); SkinVertex(mesh, c);
            Vector3 na = mesh.World[a], nb = mesh.World[b], nc = mesh.World[c];
            Vector3 da = na + Forward(mesh, a, follower.RenderA - mesh.OriginalVertices[a]);
            Vector3 db = nb + Forward(mesh, b, follower.RenderB - mesh.OriginalVertices[b]);
            Vector3 dc = nc + Forward(mesh, c, follower.RenderC - mesh.OriginalVertices[c]);
            Vector3 bary = follower.Barycentric, nativePoint = na * bary.x + nb * bary.y + nc * bary.z;
            Vector3 deformedPoint = da * bary.x + db * bary.y + dc * bary.z, displacement = deformedPoint - nativePoint;
            if (!SurfaceFinite(displacement) || displacement.sqrMagnitude > .25f) return;
            Quaternion rotation = Quaternion.identity, nativeFrame, deformedFrame;
            if (SurfaceTriangleFrame(na, nb, nc, out nativeFrame) && SurfaceTriangleFrame(da, db, dc, out deformedFrame))
            {
                Quaternion candidate = deformedFrame * Quaternion.Inverse(nativeFrame);
                // Folded/inverted triangles have no trustworthy rigid attachment
                // orientation; their finite barycentric translation remains useful.
                if (SurfaceFinite(candidate) && Mathf.Abs(Quaternion.Dot(candidate, Quaternion.identity)) >= .7071067f)
                    rotation = candidate;
            }
            Vector3 desiredWorld = deformedPoint + rotation * (follower.Root.position - nativePoint);
            Vector3 desiredLocal = follower.Parent.InverseTransformPoint(desiredWorld);
            Quaternion desiredRotation = Quaternion.Inverse(follower.Parent.rotation) * rotation * follower.Root.rotation;
            if (!SurfaceFinite(desiredLocal) || !SurfaceFinite(desiredRotation)) return;
            follower.NativePosition = follower.Root.localPosition; follower.NativeRotation = follower.Root.localRotation;
            if ((desiredLocal - follower.NativePosition).sqrMagnitude > .000000000001f)
            { follower.Root.localPosition = desiredLocal; follower.WrittenPosition = follower.Root.localPosition; follower.PositionLease = true; }
            if (Mathf.Abs(Quaternion.Dot(desiredRotation, follower.NativeRotation)) < .9999999f)
            { follower.Root.localRotation = desiredRotation; follower.WrittenRotation = follower.Root.localRotation; follower.RotationLease = true; }
        }

        static bool SurfaceTriangleFrame(Vector3 a, Vector3 b, Vector3 c, out Quaternion frameRotation)
        {
            frameRotation = Quaternion.identity;
            Vector3 edge = b - a, normal = Vector3.Cross(edge, c - a);
            if (edge.sqrMagnitude < .000000000001f || normal.sqrMagnitude < .000000000001f) return false;
            // Divided by hand: Vector3.normalized gives zero below 1e-5, and a nipple's small
            // triangles are under that, so LookRotation logged a warning every frame (FPS drop).
            Vector3 n = normal / Mathf.Sqrt(normal.sqrMagnitude), e = edge / Mathf.Sqrt(edge.sqrMagnitude);
            frameRotation = Quaternion.LookRotation(n, e);
            return SurfaceFinite(frameRotation);
        }

        void RestoreSurfaceFollower(SurfaceFollower follower)
        {
            if (OwnSurfaceFollower(follower))
            {
                if (follower.PositionLease && SurfaceExact(follower.Root.localPosition, follower.WrittenPosition))
                    follower.Root.localPosition = follower.NativePosition;
                if (follower.RotationLease && SurfaceExact(follower.Root.localRotation, follower.WrittenRotation))
                    follower.Root.localRotation = follower.NativeRotation;
            }
            follower.PositionLease = follower.RotationLease = false;
        }

        static bool SurfaceExact(Vector3 a, Vector3 b) { return a.x == b.x && a.y == b.y && a.z == b.z; }
        static bool SurfaceExact(Quaternion a, Quaternion b) { return a.x == b.x && a.y == b.y && a.z == b.z && a.w == b.w; }
        static bool SurfaceFinite(Vector3 value) { return Finite(value.x) && Finite(value.y) && Finite(value.z); }
        static bool SurfaceFinite(Quaternion value) { return Finite(value.x) && Finite(value.y) && Finite(value.z) && Finite(value.w); }
    }
}
