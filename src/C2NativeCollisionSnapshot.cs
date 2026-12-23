using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using UnityEngine;

namespace StudioSoftBody
{
    // Numeric copies only. No Unity object or query-scope lifetime crosses this boundary.
    // Arrays in published geometry are immutable by contract and shared with the cache.
    internal sealed class C2NativeCollisionGeometry
    {
        // Where a shape comes from, for the collision switches (body, hands, environment).
        internal const string OwnHandProvenance = "own-hand-measured-primitive", OwnFingerProvenance = "own-finger-measured-primitive";
        internal readonly int ColliderId, MeshId, OwnerActorId, OwnerSlot;
        internal readonly string Kind, Provenance, SourcePath, UnsupportedReason;
        internal readonly bool Approximation, ProvenanceNameClassified, ConvexSource;
        // Canonical topology/rest definition; current posed coordinates live in
        // C2NativeCollisionFrame.DeformingVertices and never change this identity.
        internal readonly bool DeformingMesh;
        internal readonly bool Mirrored, NonUniformScale, Sheared, RigidDefinitionSupported;
        internal readonly float[] LocalVertices, PrimitiveParameters;
        internal readonly int[] SourceTriangles, RigidTriangles;
        internal readonly float[] RigidVertices, RigidCenter, RigidCapsuleAxis;
        internal readonly float RigidRadius, RigidHeight;

        internal C2NativeCollisionGeometry(int colliderId, int meshId,
            string kind, string provenance, string path, bool approximation, bool nameClassified,
            bool convex, bool mirrored, bool nonUniform, bool sheared, string unsupported,
            float[] localVertices, int[] sourceTriangles, float[] primitive,
            float[] rigidVertices, int[] rigidTriangles, float[] rigidCenter, float[] capsuleAxis,
            float radius, float height, bool deformingMesh = false, int ownerActorId = -1, int ownerSlot = -1)
        {
            ColliderId = colliderId; MeshId = meshId;
            OwnerActorId = ownerActorId; OwnerSlot = ownerSlot;
            Kind = kind; Provenance = provenance;
            SourcePath = path; Approximation = approximation; ProvenanceNameClassified = nameClassified;
            ConvexSource = convex; Mirrored = mirrored; NonUniformScale = nonUniform; Sheared = sheared;
            UnsupportedReason = unsupported ?? ""; RigidDefinitionSupported = UnsupportedReason.Length == 0;
            LocalVertices = localVertices; SourceTriangles = sourceTriangles;
            PrimitiveParameters = primitive; RigidVertices = rigidVertices; RigidTriangles = rigidTriangles;
            RigidCenter = rigidCenter; RigidCapsuleAxis = capsuleAxis; RigidRadius = radius; RigidHeight = height;
            DeformingMesh = deformingMesh;
        }
    }

    internal sealed class C2NativeCollisionFrame
    {
        internal readonly C2NativeCollisionGeometry Geometry;
        // Translation XYZ, proper rotation quaternion XYZW. Scale/shear is baked into Geometry's rigid vertices.
        internal readonly float[] RigidPose;
        // Fresh source parameters remain observable when the canonical shape is reused.
        internal readonly float[] RawPrimitiveParameters;
        // Current posed coordinates in the proper rigid frame. Entire source
        // mesh, same ordered topology as Geometry.RigidTriangles; numeric-only.
        internal readonly float[] DeformingVertices;
        internal readonly float ContactOffset;
        internal C2NativeCollisionFrame(C2NativeCollisionGeometry geometry, float[] pose, float offset,
            float[] rawPrimitiveParameters, float[] deformingVertices = null)
        {
            Geometry = geometry; RigidPose = pose; ContactOffset = offset;
            RawPrimitiveParameters = rawPrimitiveParameters;
            DeformingVertices = deformingVertices;
        }
    }

    internal sealed class C2NativeCollisionSnapshot
    {
        internal readonly C2NativeCollisionFrame[] Colliders;
        internal readonly string Status;
        // Moving meshes (faces) lie in buffers of their exporter, which get them back once every step made from this has its result.
        internal int Users; internal Stack<float[]> Home; internal const int MostHome = 24;
        internal void Release()
        {
            if (Home == null) return;
            for (int i = 0; i < Colliders.Length; ++i) if (Colliders[i].DeformingVertices != null && Home.Count < MostHome) Home.Push(Colliders[i].DeformingVertices);
            Home = null;
        }

        internal C2NativeCollisionSnapshot(C2NativeCollisionFrame[] colliders, string status)
        {
            Colliders = colliders; Status = status;
        }
    }

    // Construct and use on Unity's main thread. The guard enforces the creating thread;
    // it cannot discover Unity's main thread from an arbitrary background constructor.
    // Main-thread host utility only; does not tick the world, modify admission, start a backend,
    // install anything, or touch Collider.enabled itself. C2Environment owns query proxy toggles.
    internal sealed class C2NativeCollisionSnapshotExporter : IDisposable
    {
        private const int MaxCandidates = 256, MaxVertices = 65535, MaxTriangles = 131072;
        private const int MaxTotalVertices = 262144, MaxTotalTriangles = 524288, MaxCache = 256;
        internal const double ShapeAffineToleranceMetres = 1e-6;
        private sealed class Cached
        {
            internal Collider Source;
            internal C2NativeCollisionGeometry Geometry;
            internal readonly ShapeErrorMemo ShapeError = new ShapeErrorMemo();
            internal int Seen;
            // Last published frame of a primitive collider. Frames are immutable, so a
            // collider whose transform, contact offset, scope and primitive are bit-identical
            // to the previous capture republishes the same object instead of rebuilding it
            // (matrix/pose/affine arrays, a hierarchy path string and name reads per collider).
            // A full rebuild still runs every FrameReuseLimit captures.
            internal C2NativeCollisionFrame Frame;
            internal Matrix4x4 FrameMatrix;
            internal int FrameSerial, FrameAge;
            internal bool FrameOwnHand;
            // Hierarchy path and object name of Source. Building the path reads every
            // ancestor name (each Unity name read allocates) and concatenates them; keep
            // it while the parent is unchanged, re-reading every FrameReuseLimit uses.
            internal string Path, Name;
            internal Transform PathParent;
            internal int PathAge = int.MaxValue;
            internal int MeshAge; // captures since its mesh was last read
        }
        private const int FrameReuseLimit = 30;
        private const string SkinnedItem = "skinned-prop-query-snapshot; bake age unavailable";
        private readonly Stack<float[]> home = new Stack<float[]>();
        private float[] Buffer(int length) { while (home.Count > 0) { float[] b = home.Pop(); if (b.Length == length) return b; } return new float[length]; }
        // Worked on during one Read or shape check and never kept (main thread only).
        private static readonly int[] NoTriangles = new int[0], BoxTriangles = { 0,2,1,0,3,2,4,5,6,4,6,7,0,1,5,0,5,4,3,7,6,3,6,2,0,4,7,0,7,3,1,2,6,1,6,5 };
        private static readonly float[] None = new float[0], fullScratch = new float[16], affineScratch = new float[9];
        private static readonly double[] rotationScratch = new double[9], worldScratch = new double[9], applyA = new double[3], applyB = new double[3];
        // Canonical geometry is immutable. Only exact numeric shape inputs may
        // reuse the previous error; translation cancels in WorldShapeError.
        // Own the small key copies so published frame arrays cannot alter it.
        internal sealed class ShapeErrorMemo
        {
            private C2NativeCollisionGeometry geometry;
            private readonly float[] linearAndRotation = new float[13];
            private float[] primitive = new float[0];
            private double error;
            private bool ready;
            internal double Evaluate(C2NativeCollisionGeometry current, float[] full, float[] pose,
                float[] rawPrimitive)
            {
                bool hit = ready && ReferenceEquals(geometry, current) && full != null && full.Length == 16 &&
                    pose != null && pose.Length == 7 && rawPrimitive != null && Equal(primitive, rawPrimitive);
                int at = 0;
                if (hit)
                {
                    for (int row = 0; row < 3 && hit; ++row)
                        for (int column = 0; column < 3; ++column)
                            if (!linearAndRotation[at++].Equals(full[row * 4 + column])) { hit = false; break; }
                    for (int i = 0; i < 4 && hit; ++i)
                        if (!linearAndRotation[9 + i].Equals(pose[3 + i])) hit = false;
                }
                if (hit) return error;
                // Store only after full validation succeeds. Failed evaluations
                // must never make a partially updated key reusable.
                double next = WorldShapeError(current, full, pose, rawPrimitive);
                if (rawPrimitive == null) return next;
                at = 0;
                for (int row = 0; row < 3; ++row)
                    for (int column = 0; column < 3; ++column)
                        linearAndRotation[at++] = full[row * 4 + column];
                for (int i = 0; i < 4; ++i) linearAndRotation[9 + i] = pose[3 + i];
                if (primitive.Length != rawPrimitive.Length) primitive = new float[rawPrimitive.Length];
                Array.Copy(rawPrimitive, primitive, primitive.Length);
                geometry = current; error = next; ready = true;
                return error;
            }
        }
        private sealed class CharacterCached
        {
            internal C2NativeCollisionGeometry Geometry;
            internal int Seen;
        }
        private readonly int threadId = Thread.CurrentThread.ManagedThreadId;
        private readonly Collider[] candidates = new Collider[MaxCandidates];
        private readonly Dictionary<int, Cached> cache = new Dictionary<int, Cached>();
        private readonly Dictionary<int, CharacterCached> characterCache = new Dictionary<int, CharacterCached>();
        private readonly List<C2CharacterContactMesh> characterMeshes = new List<C2CharacterContactMesh>();
        private readonly List<int> stale = new List<int>();
        private int serial;
        private readonly List<C2NativeCollisionFrame> frameScratch = new List<C2NativeCollisionFrame>(64);
        private bool disposed;
        internal C2NativeCollisionSnapshot Capture(C2Environment world, Bounds[] regions, int regionCount, bool includeOwnHands)
        {
            // Do not make even a Time/Transform call from a worker thread.
            if (Thread.CurrentThread.ManagedThreadId != threadId)
                return Empty("capture requires the exporter owning main thread");
            if (disposed || world == null) return Empty(disposed ? "exporter disposed" : "environment unavailable");
            ++serial;
            // Scratch lists: the snapshot receives its own arrays below.
            List<C2NativeCollisionFrame> frames = frameScratch; frames.Clear();
            int count = 0, skippedCharacterProxies = 0;
            int totalVertices = 0, totalTriangles = 0;
            bool entered = false, closed = false, queryComplete = false, rawComplete = true;
            try
            {
                // Set entered before Begin: a partially failed BeginQueries must still be unwound.
                entered = true;
                world.BeginNativeCollisionQueries(includeOwnHands);
                queryComplete = world.GatherSoftContactSurfaces(regions, regionCount, candidates, out count);
                for (int i = 0; i < count; ++i)
                {
                    Collider source = candidates[i];
                    try
                    {
                        if (source == null) throw new InvalidOperationException("candidate was removed");
                        // Bone capsules/boxes remain useful to motor/hand queries.
                        // The native skin solver receives the exact actor meshes
                        // below rather than an additional inflated body envelope.
                        if (world.IsOtherCharacterContact(source)) { skippedCharacterProxies++; continue; }
                        frames.Add(Read(world, source, ref totalVertices, ref totalTriangles));
                    }
                    catch (Exception) { rawComplete = false; } // a shape that can't be read is left out
                }
                characterMeshes.Clear();
                if (!C2BoneCapsules.Enabled) { if (!world.CaptureCharacterMeshes(regions, regionCount, characterMeshes)) rawComplete = false; }
                // Capsule mode: only a face near the breasts, as its exact mesh (lips, mouth).
                else if (C2BoneCapsules.MouthContact) world.CaptureMouthMeshes(regions, regionCount, characterMeshes);
                foreach (C2CharacterContactMesh mesh in characterMeshes)
                {
                    try
                    {
                        if (frames.Count >= MaxCandidates) throw new InvalidOperationException("capture candidate capacity exceeded");
                        frames.Add(ReadCharacter(mesh, ref totalVertices, ref totalTriangles));
                    }
                    catch (Exception) { rawComplete = false; }
                }
                if (world.SoftContactDeferred) queryComplete = false;
            }
            catch (Exception) { rawComplete = false; }
            finally
            {
                try
                {
                    if (entered) world.EndNativeCollisionQueries();
                    closed = true;
                }
                catch (Exception) { rawComplete = false; }
                finally { Array.Clear(candidates, 0, candidates.Length); }
            }
            frames.Sort(delegate(C2NativeCollisionFrame a, C2NativeCollisionFrame b)
            { return a.Geometry.ColliderId.CompareTo(b.Geometry.ColliderId); });
            stale.Clear();
            foreach (KeyValuePair<int, Cached> pair in cache) if (pair.Value.Seen != serial) stale.Add(pair.Key);
            foreach (int id in stale) cache.Remove(id);
            stale.Clear();
            foreach (KeyValuePair<int, CharacterCached> pair in characterCache) if (pair.Value.Seen != serial) stale.Add(pair.Key);
            foreach (int id in stale) characterCache.Remove(id);
            int expected = count - skippedCharacterProxies + characterMeshes.Count;
            rawComplete = rawComplete && queryComplete && closed && frames.Count == expected;
            count = expected;
            characterMeshes.Clear();
            C2NativeCollisionSnapshot snapshot = new C2NativeCollisionSnapshot(frames.ToArray(),
                rawComplete ? "Admitted candidate snapshot copied; global scene coverage remains unknown" :
                              "Partial admitted candidate snapshot; missing geometry is not empty space");
            snapshot.Home = home;
            return snapshot;
        }

        private C2NativeCollisionFrame ReadCharacter(C2CharacterContactMesh mesh,
            ref int totalVertices, ref int totalTriangles)
        {
            float[] vertices = mesh.Vertices; int[] triangles = mesh.Triangles;
            if (vertices == null || vertices.Length < 9 || vertices.Length % 3 != 0 || vertices.Length / 3 > MaxVertices ||
                triangles == null || triangles.Length < 3 || triangles.Length % 3 != 0 || triangles.Length / 3 > MaxTriangles)
                throw new InvalidOperationException("invalid character mesh layout");
            totalVertices += vertices.Length / 3; totalTriangles += triangles.Length / 3;
            if (totalVertices > MaxTotalVertices || totalTriangles > MaxTotalTriangles)
                throw new InvalidOperationException("combined capture mesh capacity exceeded");
            Matrix4x4 matrix = mesh.LocalToWorld;
            float[] full = Matrix(matrix);
            Vector3 x = new Vector3(matrix.m00,matrix.m10,matrix.m20), y = new Vector3(matrix.m01,matrix.m11,matrix.m21),
                z = new Vector3(matrix.m02,matrix.m12,matrix.m22);
            float determinant = Vector3.Dot(x,Vector3.Cross(y,z));
            if (!Finite(determinant) || Mathf.Abs(determinant) < 1e-12f)
                throw new InvalidOperationException("singular character affine transform");
            // Derive a proper orthonormal pose from the full matrix. Every bit of
            // scale/shear remains in the per-frame baked mesh coordinates.
            Vector3 forward = z.normalized, up = (y-forward*Vector3.Dot(y,forward)).normalized;
            if (up.sqrMagnitude < .5f) throw new InvalidOperationException("invalid character rotation basis");
            Quaternion q = Quaternion.LookRotation(forward,up), inverse = Quaternion.Inverse(q);
            Vector3 bx=inverse*x, by=inverse*y, bz=inverse*z;
            float[] affine = {bx.x,by.x,bz.x,bx.y,by.y,bz.y,bx.z,by.z,bz.z};
            float[] pose = {matrix.m03,matrix.m13,matrix.m23,q.x,q.y,q.z,q.w};
            float[] baked = Buffer(vertices.Length); float a0=affine[0],a1=affine[1],a2=affine[2],a3=affine[3],a4=affine[4],a5=affine[5],a6=affine[6],a7=affine[7],a8=affine[8],sum=0f;
            for (int v=0;v<vertices.Length;v+=3)
            {
                float px=vertices[v],py=vertices[v+1],pz=vertices[v+2];
                sum+=(baked[v]=a0*px+a1*py+a2*pz)+(baked[v+1]=a3*px+a4*py+a5*pz)+(baked[v+2]=a6*px+a7*py+a8*pz);
            }
            if (!Finite(sum)) throw new InvalidOperationException("nonfinite geometry"); // one bad number spoils the sum
            bool mirrored=determinant<0f;
            foreach(int index in triangles)if(index<0||index>=vertices.Length/3)throw new InvalidOperationException("character triangle index outside vertices");
            string provenance = mesh.SharedOwned ? "active-character-shared-native-scene" :
                mesh.Skinned ? "other-character-native-skinned-mesh" : "other-character-render-mesh";
            CharacterCached cached;
            bool same=characterCache.TryGetValue(mesh.RendererId,out cached)&&cached.Geometry.MeshId==mesh.MeshId&&
                cached.Geometry.SourcePath==mesh.SourcePath&&cached.Geometry.Provenance==provenance&&
                cached.Geometry.OwnerActorId==mesh.OwnerActorId&&cached.Geometry.OwnerSlot==mesh.OwnerSlot&&
                cached.Geometry.LocalVertices.Length==vertices.Length&&EqualWinding(cached.Geometry.RigidTriangles,triangles,mirrored);
            C2NativeCollisionGeometry geometry;
            if(same)geometry=cached.Geometry;
            else
            {
                if(cached==null&&characterCache.Count+cache.Count>=MaxCache)throw new InvalidOperationException("definition cache capacity exceeded");
                int[] winding=(int[])triangles.Clone();
                if(mirrored)for(int i=0;i<winding.Length;i+=3){int swap=winding[i+1];winding[i+1]=winding[i+2];winding[i+2]=swap;}
                float sx=x.magnitude,sy=y.magnitude,sz=z.magnitude;
                bool nonUniform=Mathf.Abs(sx-sy)>1e-6f*Mathf.Max(sx,sy)||Mathf.Abs(sx-sz)>1e-6f*Mathf.Max(sx,sz);
                bool sheared=Mathf.Abs(Vector3.Dot(x,y))>1e-6f*sx*sy||Mathf.Abs(Vector3.Dot(x,z))>1e-6f*sx*sz||Mathf.Abs(Vector3.Dot(y,z))>1e-6f*sy*sz;
                geometry=new C2NativeCollisionGeometry(mesh.RendererId,mesh.MeshId,"mesh",provenance,
                    mesh.SourcePath,false,false,false,mirrored,nonUniform,sheared,"",(float[])vertices.Clone(),triangles,new float[0],
                    (float[])baked.Clone(),winding,new float[0],new float[0],0f,0f,true,mesh.OwnerActorId,mesh.OwnerSlot);
                if(cached==null){cached=new CharacterCached();characterCache.Add(mesh.RendererId,cached);}
                cached.Geometry=geometry;
            }
            cached.Seen=serial;
            return new C2NativeCollisionFrame(geometry,pose,0f,None,baked);
        }

        private C2NativeCollisionFrame Read(C2Environment world, Collider source,
            ref int totalVertices, ref int totalTriangles)
        {
            int id = source.GetInstanceID();
            Cached cached;
            cache.TryGetValue(id, out cached);
            Matrix4x4 matrix = source.transform.localToWorldMatrix;
            if (cached != null && cached.Frame != null && ReferenceEquals(cached.Source, source) && !(source is MeshCollider) &&
                cached.FrameSerial == serial - 1 && cached.FrameAge < FrameReuseLimit && SameMatrix(matrix, cached.FrameMatrix) &&
                ContactOffsetOf(world, source).Equals(cached.Frame.ContactOffset) && world.IsOwnHandContact(source) == cached.FrameOwnHand &&
                SamePrimitive(source, cached.Frame.RawPrimitiveParameters))
            {
                cached.FrameAge++; cached.FrameSerial = serial; cached.Seen = serial;
                return cached.Frame;
            }
            float[] full = Matrix(matrix);
            Quaternion q = source.transform.rotation;
            float length = Mathf.Sqrt(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w);
            if (!Finite(length) || length < 1e-8f) throw new InvalidOperationException("invalid proper rotation");
            q = new Quaternion(q.x / length, q.y / length, q.z / length, q.w / length);
            Quaternion inverse = Quaternion.Inverse(q);
            Vector3 x = new Vector3(matrix.m00, matrix.m10, matrix.m20);
            Vector3 y = new Vector3(matrix.m01, matrix.m11, matrix.m21);
            Vector3 z = new Vector3(matrix.m02, matrix.m12, matrix.m22);
            float determinant = Vector3.Dot(x, Vector3.Cross(y, z));
            if (!Finite(determinant) || Mathf.Abs(determinant) < 1e-12f)
                throw new InvalidOperationException("singular affine transform");
            Vector3 bx = inverse * x, by = inverse * y, bz = inverse * z;
            float[] affine = affineScratch; affine[0] = bx.x; affine[1] = by.x; affine[2] = bz.x; affine[3] = bx.y; affine[4] = by.y; affine[5] = bz.y; affine[6] = bx.z; affine[7] = by.z; affine[8] = bz.z;
            float sx = x.magnitude, sy = y.magnitude, sz = z.magnitude;
            bool mirrored = determinant < 0f;
            // Classification tolerances do not round the retained affine coefficients.
            bool nonUniform = Mathf.Abs(sx - sy) > 1e-6f * Mathf.Max(sx, sy) ||
                Mathf.Abs(sx - sz) > 1e-6f * Mathf.Max(sx, sz);
            bool sheared = Mathf.Abs(Vector3.Dot(x, y)) > 1e-6f * sx * sy ||
                Mathf.Abs(Vector3.Dot(x, z)) > 1e-6f * sx * sz || Mathf.Abs(Vector3.Dot(y, z)) > 1e-6f * sy * sz;
            string provenance = "admitted-native-collider";
            bool approximation = false, nameClassified = false;
            string sourcePath, objectName;
            Transform parent = source.transform.parent;
            if (cached != null && ReferenceEquals(cached.Source, source) && ReferenceEquals(cached.PathParent, parent) &&
                cached.PathAge < FrameReuseLimit && cached.Path != null)
            { cached.PathAge++; sourcePath = cached.Path; objectName = cached.Name; }
            else { sourcePath = Path(source.transform); objectName = source.gameObject.name; }
            if (world.IsOwnHandContact(source)) { provenance = objectName == "C2.OwnFingerContact" ? C2NativeCollisionGeometry.OwnFingerProvenance : C2NativeCollisionGeometry.OwnHandProvenance; approximation = true; }
            else if (objectName == "C2.CharacterContact" || objectName == "C2.MeasuredCharacter")
            { provenance = "other-character-query-approximation"; approximation = nameClassified = true; }
            else if (objectName == "C2.QueryGeometry")
            { provenance = "environment-query-mesh"; nameClassified = true; }

            string kind, unsupported = "";
            int meshId = 0;
            bool convex = false;
            float[] vertices = None, primitive = None, center = None, axis = None;
            Vector3[] meshPoints = null; bool unread = false;
            int[] triangles = NoTriangles;
            float radius = 0f, height = 0f;
            MeshCollider meshCollider = source as MeshCollider;
            BoxCollider box = source as BoxCollider;
            SphereCollider sphere = source as SphereCollider;
            CapsuleCollider capsule = source as CapsuleCollider;
            if (meshCollider != null)
            {
                kind = "mesh"; convex = meshCollider.convex;
                Mesh mesh = meshCollider.sharedMesh;
                if (mesh == null) throw new InvalidOperationException("missing shared mesh");
                meshId = mesh.GetInstanceID();
                if (mesh.vertexCount > MaxVertices) throw new InvalidOperationException("mesh vertex capacity exceeded");
                // No reliable native-mesh mutation revision is exposed: exact numeric content is read and compared, but a
                // collider only takes a changed mesh in when it is given it anew, so every FrameReuseLimit captures will do, and for a large room, whose copies are megabytes, less often.
                // Not for the snapshots of skinned items, which are written again as they move.
                unread = cached != null && ReferenceEquals(cached.Source, source) && cached.Geometry.MeshId == meshId && cached.MeshAge < Math.Max(FrameReuseLimit, mesh.vertexCount / 100) && cached.Geometry.Provenance != SkinnedItem &&
                    cached.Geometry.LocalVertices.Length == mesh.vertexCount * 3;
                if (unread) { ++cached.MeshAge; triangles = cached.Geometry.SourceTriangles; }
                else
                {
                Vector3[] points;
                points = mesh.vertices; triangles = mesh.triangles;
                if (points.Length == 0 || triangles.Length == 0 || triangles.Length % 3 != 0 ||
                    triangles.Length / 3 > MaxTriangles) throw new InvalidOperationException("invalid/oversized mesh topology");
                totalVertices += points.Length; totalTriangles += triangles.Length / 3;
                if (totalVertices > MaxTotalVertices || totalTriangles > MaxTotalTriangles)
                    throw new InvalidOperationException("capture mesh capacity exceeded");
                // Unity getters and finite/index validation stay capture-live.
                // Reuse only after exact comparison; unchanged definitions do
                // not need a third packed copy of the same source vertices.
                meshPoints = points;
                for (int i = 0; i < points.Length; ++i) Check(points[i]);
                foreach (int index in triangles) if (index < 0 || index >= points.Length)
                    throw new InvalidOperationException("mesh triangle index outside vertices");
                }
                if (unread) { totalVertices += cached.Geometry.LocalVertices.Length / 3; totalTriangles += triangles.Length / 3; if (totalVertices > MaxTotalVertices || totalTriangles > MaxTotalTriangles) throw new InvalidOperationException("capture mesh capacity exceeded"); }
                else if (mesh.name == "C2.PropContactSnapshot")
                { provenance = SkinnedItem; nameClassified = true; }
                if (convex) unsupported = "convex cooked hull is not exposed; shared source triangles are not the cooked hull";
                if (sheared) unsupported = "sheared mesh transform retained numerically; exact Unity cooked-shape equivalence unverified";
            }
            else if (box != null)
            {
                kind = "box"; Check(box.center); Check(box.size);
                if (box.size.x <= 0 || box.size.y <= 0 || box.size.z <= 0) throw new InvalidOperationException("invalid box dimensions");
                primitive = new float[] { box.center.x, box.center.y, box.center.z, box.size.x, box.size.y, box.size.z };
                vertices = BoxVertices(box.center, box.size);
                triangles = BoxTriangles;
            }
            else if (sphere != null)
            {
                kind = "sphere"; Check(sphere.center);
                if (!Finite(sphere.radius) || sphere.radius <= 0) throw new InvalidOperationException("invalid sphere radius");
                primitive = new float[] { sphere.center.x, sphere.center.y, sphere.center.z, sphere.radius };
                center = Point(affine, sphere.center); radius = sphere.radius * sx;
                if (nonUniform) unsupported = "nonuniform sphere: raw parameters/matrix retained; no ellipsoid or unverified Unity scale conversion";
            }
            else if (capsule != null)
            {
                kind = "capsule"; Check(capsule.center);
                if (!Finite(capsule.radius) || !Finite(capsule.height) || capsule.radius <= 0 || capsule.height < 2f * capsule.radius ||
                    capsule.direction < 0 || capsule.direction > 2) throw new InvalidOperationException("unsupported capsule dimensions/direction");
                primitive = new float[] { capsule.center.x, capsule.center.y, capsule.center.z, capsule.radius, capsule.height, capsule.direction };
                center = Point(affine, capsule.center); radius = capsule.radius * sx; height = capsule.height * sx;
                Vector3 localAxis = capsule.direction == 0 ? Vector3.right : capsule.direction == 1 ? Vector3.up : Vector3.forward;
                Vector3 bakedAxis = new Vector3(affine[0] * localAxis.x + affine[1] * localAxis.y + affine[2] * localAxis.z,
                    affine[3] * localAxis.x + affine[4] * localAxis.y + affine[5] * localAxis.z,
                    affine[6] * localAxis.x + affine[7] * localAxis.y + affine[8] * localAxis.z).normalized;
                axis = new float[] { bakedAxis.x, bakedAxis.y, bakedAxis.z };
                if (nonUniform) unsupported = "nonuniform capsule: raw parameters/matrix retained; effective Unity scale conversion unverified";
            }
            else throw new InvalidOperationException("unsupported collider type " + source.GetType().Name);
            if (!Finite(radius) || !Finite(height)) throw new InvalidOperationException("nonfinite scaled primitive");
            if (kind != "mesh" && (sheared || mirrored))
                unsupported = "primitive shear/negative scale retained numerically; exact Unity physical-shape conversion unverified";

            float[] pose = { matrix.m03, matrix.m13, matrix.m23, q.x, q.y, q.z, q.w };
            bool same = cached != null && ReferenceEquals(cached.Source, source) &&
                cached.Geometry.MeshId == meshId &&
                cached.Geometry.Kind == kind && cached.Geometry.Provenance == provenance && cached.Geometry.ConvexSource == convex &&
                cached.Geometry.Approximation == approximation && cached.Geometry.ProvenanceNameClassified == nameClassified &&
                cached.Geometry.Mirrored == mirrored && cached.Geometry.NonUniformScale == nonUniform && cached.Geometry.Sheared == sheared &&
                cached.Geometry.SourcePath == sourcePath && cached.Geometry.UnsupportedReason == unsupported &&
                (unread || (meshPoints != null ? Equal(meshPoints, cached.Geometry.LocalVertices) : Equal(cached.Geometry.LocalVertices, vertices)) &&
                Equal(cached.Geometry.SourceTriangles, triangles)) &&
                ((kind == "sphere" || kind == "capsule") || Equal(cached.Geometry.PrimitiveParameters, primitive));
            if (same)
            {
                // Compare with the immutable canonical definition, never the last
                // observed affine: many tiny changes cannot accumulate unchecked.
                same = cached.ShapeError.Evaluate(cached.Geometry, full, pose, primitive) <= ShapeAffineToleranceMetres;
            }
            C2NativeCollisionGeometry geometry;
            if (same) geometry = cached.Geometry;
            else
            {
                if (cached == null && cache.Count + characterCache.Count >= MaxCache) throw new InvalidOperationException("definition cache capacity exceeded");
                if (unread) vertices = cached.Geometry.LocalVertices;
                if (meshPoints != null)
                {
                    vertices = new float[meshPoints.Length * 3];
                    for (int i = 0; i < meshPoints.Length; ++i)
                    { vertices[i * 3] = meshPoints[i].x; vertices[i * 3 + 1] = meshPoints[i].y; vertices[i * 3 + 2] = meshPoints[i].z; }
                }
                float[] baked = BakeVertices(vertices, affine);
                int[] winding = (int[])triangles.Clone();
                if (mirrored) for (int i = 0; i < winding.Length; i += 3)
                { int swap = winding[i + 1]; winding[i + 1] = winding[i + 2]; winding[i + 2] = swap; }
                geometry = new C2NativeCollisionGeometry(id, meshId, kind, provenance,
                    sourcePath, approximation, nameClassified, convex, mirrored, nonUniform, sheared,
                    unsupported, vertices, triangles, primitive, baked, winding, center, axis, radius, height);
                if (cached == null) { cached = new Cached(); cache.Add(id, cached); }
                cached.Source = source; cached.Geometry = geometry;
                cached.ShapeError.Evaluate(geometry, full, pose, primitive); // refuses a shape that is not sound
            }
            cached.Seen = serial; if (meshPoints != null) cached.MeshAge = 0;
            if (!ReferenceEquals(cached.Path, sourcePath)) { cached.Path = sourcePath; cached.Name = objectName; cached.PathParent = parent; cached.PathAge = 0; }
            float offset = ContactOffsetOf(world, source);
            if (!Finite(offset)) throw new InvalidOperationException("invalid contact offset");
            C2NativeCollisionFrame result = new C2NativeCollisionFrame(geometry, pose, offset, primitive);
            cached.Frame = meshCollider == null ? result : null; cached.FrameMatrix = matrix; cached.FrameSerial = serial; cached.FrameAge = 0;
            cached.FrameOwnHand = world.IsOwnHandContact(source);
            return result;
        }
        // Contacts add a collider's contact offset to its radius (Studio items). The own-hand
        // proxies are measured skin radii: Unity's default 1 cm offset would hold the breast a
        // centimetre off every finger and lift fingertips past the one-sided finger limit.
        private static float ContactOffsetOf(C2Environment world, Collider source)
        { return world.IsOwnHandContact(source) ? 0f : source.contactOffset; }
        private static bool SameMatrix(Matrix4x4 a, Matrix4x4 b)
        {
            return a.m00.Equals(b.m00) && a.m01.Equals(b.m01) && a.m02.Equals(b.m02) && a.m03.Equals(b.m03) &&
                a.m10.Equals(b.m10) && a.m11.Equals(b.m11) && a.m12.Equals(b.m12) && a.m13.Equals(b.m13) &&
                a.m20.Equals(b.m20) && a.m21.Equals(b.m21) && a.m22.Equals(b.m22) && a.m23.Equals(b.m23) &&
                a.m30.Equals(b.m30) && a.m31.Equals(b.m31) && a.m32.Equals(b.m32) && a.m33.Equals(b.m33);
        }
        // Exact comparison with the raw parameters the cached frame was built from.
        private static bool SamePrimitive(Collider source, float[] raw)
        {
            BoxCollider box = source as BoxCollider;
            if (box != null)
                return raw != null && raw.Length == 6 && raw[0].Equals(box.center.x) && raw[1].Equals(box.center.y) && raw[2].Equals(box.center.z) &&
                    raw[3].Equals(box.size.x) && raw[4].Equals(box.size.y) && raw[5].Equals(box.size.z);
            SphereCollider sphere = source as SphereCollider;
            if (sphere != null)
                return raw != null && raw.Length == 4 && raw[0].Equals(sphere.center.x) && raw[1].Equals(sphere.center.y) && raw[2].Equals(sphere.center.z) &&
                    raw[3].Equals(sphere.radius);
            CapsuleCollider capsule = source as CapsuleCollider;
            if (capsule != null)
                return raw != null && raw.Length == 6 && raw[0].Equals(capsule.center.x) && raw[1].Equals(capsule.center.y) && raw[2].Equals(capsule.center.z) &&
                    raw[3].Equals(capsule.radius) && raw[4].Equals(capsule.height) && raw[5].Equals((float)capsule.direction);
            return false;
        }

        internal static float[] BakeVertices(float[] vertices, float[] affine)
        {
            float[] baked = new float[vertices.Length];
            for (int i = 0; i < vertices.Length; i += 3)
            {
                // Keep Point's arithmetic and finite guard, without one
                // short-lived float[3] allocation for every mesh vertex.
                float px = affine[0] * vertices[i] + affine[1] * vertices[i + 1] + affine[2] * vertices[i + 2];
                float py = affine[3] * vertices[i] + affine[4] * vertices[i + 1] + affine[5] * vertices[i + 2];
                float pz = affine[6] * vertices[i] + affine[7] * vertices[i + 1] + affine[8] * vertices[i + 2];
                if (!Finite(px) || !Finite(py) || !Finite(pz)) throw new InvalidOperationException("nonfinite affine-baked geometry");
                baked[i] = px; baked[i + 1] = py; baked[i + 2] = pz;
            }
            return baked;
        }

        // Numeric exported-shape bound. Translation is identical on both sides
        // and cancels. A proper quaternion is normalized in double precision;
        // comparing directly against full M also includes inverse-projection
        // roundoff and the float-baked mesh/primitive center, radius and axis.
        internal static double WorldShapeError(C2NativeCollisionGeometry geometry, float[] full, float[] pose,
            float[] rawPrimitiveParameters)
        {
            if (geometry == null || full == null || full.Length != 16 || pose == null || pose.Length != 7)
                throw new InvalidOperationException("invalid shape-error inputs");
            double x = pose[3], y = pose[4], z = pose[5], w = pose[6];
            double length = Math.Sqrt(x*x + y*y + z*z + w*w);
            if (!Finite(length) || length < 1e-12) throw new InvalidOperationException("invalid shape-error rotation");
            x /= length; y /= length; z /= length; w /= length;
            double[] rotation = rotationScratch, world = worldScratch;
            rotation[0] = 1-2*(y*y+z*z); rotation[1] = 2*(x*y-z*w); rotation[2] = 2*(x*z+y*w);
            rotation[3] = 2*(x*y+z*w); rotation[4] = 1-2*(x*x+z*z); rotation[5] = 2*(y*z-x*w);
            rotation[6] = 2*(x*z-y*w); rotation[7] = 2*(y*z+x*w); rotation[8] = 1-2*(x*x+y*y);
            for (int r = 0; r < 3; ++r) for (int k = 0; k < 3; ++k) world[r * 3 + k] = full[r * 4 + k];
            double maximum = 0.0, scale = 0.0;
            if (geometry.Kind == "mesh" || geometry.Kind == "box")
            {
                float[] source = geometry.LocalVertices, baked = geometry.RigidVertices;
                if (source.Length == 0 || source.Length % 3 != 0 || baked.Length != source.Length)
                    throw new InvalidOperationException("invalid shape-error vertices");
                double maximumSquared = 0.0, scaleSquared = 0.0;
                for (int i = 0; i < source.Length; i += 3)
                {
                    double ax=world[0]*source[i]+world[1]*source[i+1]+world[2]*source[i+2];
                    double ay=world[3]*source[i]+world[4]*source[i+1]+world[5]*source[i+2];
                    double az=world[6]*source[i]+world[7]*source[i+1]+world[8]*source[i+2];
                    double bx=rotation[0]*baked[i]+rotation[1]*baked[i+1]+rotation[2]*baked[i+2];
                    double by=rotation[3]*baked[i]+rotation[4]*baked[i+1]+rotation[5]*baked[i+2];
                    double bz=rotation[6]*baked[i]+rotation[7]*baked[i+1]+rotation[8]*baked[i+2];
                    double dx=ax-bx, dy=ay-by, dz=az-bz;
                    maximumSquared=Math.Max(maximumSquared,dx*dx+dy*dy+dz*dz);
                    scaleSquared=Math.Max(scaleSquared,Math.Max(ax*ax+ay*ay+az*az,bx*bx+by*by+bz*bz));
                }
                maximum = Math.Sqrt(maximumSquared); scale = Math.Sqrt(scaleSquared);
            }
            else if (geometry.Kind == "sphere" || geometry.Kind == "capsule")
            {
                float[] p = rawPrimitiveParameters;
                if (p == null || p.Length != (geometry.Kind == "sphere" ? 4 : 6) || geometry.RigidCenter.Length != 3 || p[3] <= 0f)
                    throw new InvalidOperationException("invalid shape-error primitive");
                for (int i = 0; i < p.Length; ++i) if (!Finite(p[i]))
                    throw new InvalidOperationException("nonfinite shape-error primitive");
                double[] a = Apply(applyA, world, p[0], p[1], p[2]);
                double[] b = Apply(applyB, rotation, geometry.RigidCenter[0], geometry.RigidCenter[1], geometry.RigidCenter[2]);
                maximum = Distance(a, b); scale = Math.Max(Norm(a), Norm(b));
                // A Frobenius norm bounds the operator norm over the entire
                // spherical end, rather than sampling a few surface directions.
                double sphereScale = (double)geometry.RigidRadius / p[3], squared = 0.0;
                for (int i = 0; i < 9; ++i)
                { double d = rotation[i] * sphereScale - world[i]; squared += d*d; }
                maximum += Math.Sqrt(squared) * p[3];
                scale += Math.Abs(geometry.RigidRadius);
                if (geometry.Kind == "capsule")
                {
                    float[] axis = geometry.RigidCapsuleAxis;
                    if (axis.Length != 3 || p[5] < 0f || p[5] > 2f || p[5] != (int)p[5])
                        throw new InvalidOperationException("invalid shape-error capsule axis");
                    double axisLength = Math.Sqrt((double)axis[0]*axis[0] + (double)axis[1]*axis[1] + (double)axis[2]*axis[2]);
                    if (!Finite(axisLength) || axisLength < 1e-12) throw new InvalidOperationException("invalid shape-error capsule axis");
                    double rawHalf = .5 * p[4] - p[3], bakedHalf = .5 * geometry.RigidHeight - geometry.RigidRadius;
                    if (rawHalf < 0.0 || bakedHalf < 0.0) throw new InvalidOperationException("invalid shape-error capsule length");
                    int direction = (int)p[5];
                    a = Apply(applyA, world, direction == 0 ? rawHalf : 0.0, direction == 1 ? rawHalf : 0.0, direction == 2 ? rawHalf : 0.0);
                    b = Apply(applyB, rotation, axis[0] / axisLength * bakedHalf, axis[1] / axisLength * bakedHalf, axis[2] / axisLength * bakedHalf);
                    maximum += Distance(a, b); scale += Math.Max(Norm(a), Norm(b));
                }
            }
            else throw new InvalidOperationException("unsupported shape-error kind");
            // Conservative allowance for double dot products and norm evaluation.
            double result = maximum + 128.0 * 2.2204460492503131e-16 * Math.Max(1.0, scale);
            if (!Finite(result) || result < 0.0) throw new InvalidOperationException("nonfinite shape-error bound");
            return result;
        }
        private static double[] Apply(double[] to, double[] a, double x, double y, double z)
        { to[0] = a[0]*x+a[1]*y+a[2]*z; to[1] = a[3]*x+a[4]*y+a[5]*z; to[2] = a[6]*x+a[7]*y+a[8]*z; return to; }
        private static double Norm(double[] a) { return Math.Sqrt(a[0]*a[0]+a[1]*a[1]+a[2]*a[2]); }
        private static double Distance(double[] a, double[] b)
        { double x=a[0]-b[0], y=a[1]-b[1], z=a[2]-b[2]; return Math.Sqrt(x*x+y*y+z*z); }

        private C2NativeCollisionSnapshot Empty(string reason)
        {
            return new C2NativeCollisionSnapshot(new C2NativeCollisionFrame[0], reason);
        }
        private static bool Finite(float value) { return !Single.IsNaN(value) && !Single.IsInfinity(value); }
        private static bool Finite(double value) { return !Double.IsNaN(value) && !Double.IsInfinity(value); }
        private static void Check(Vector3 value)
        { if (!Finite(value.x) || !Finite(value.y) || !Finite(value.z)) throw new InvalidOperationException("nonfinite geometry"); }
        private static float[] Matrix(Matrix4x4 value)
        {
            float[] result = fullScratch;
            for (int r = 0; r < 4; ++r) for (int c = 0; c < 4; ++c)
            { float v = value[r, c]; if (!Finite(v)) throw new InvalidOperationException("nonfinite affine transform"); result[r * 4 + c] = v; }
            if (result[12] != 0f || result[13] != 0f || result[14] != 0f || result[15] != 1f)
                throw new InvalidOperationException("non-affine transform");
            return result;
        }
        private static float[] Point(float[] a, Vector3 p)
        {
            float[] result = { a[0] * p.x + a[1] * p.y + a[2] * p.z,
                a[3] * p.x + a[4] * p.y + a[5] * p.z, a[6] * p.x + a[7] * p.y + a[8] * p.z };
            foreach (float value in result) if (!Finite(value)) throw new InvalidOperationException("nonfinite affine-baked geometry");
            return result;
        }
        private static float[] BoxVertices(Vector3 center, Vector3 size)
        {
            float[] result = new float[24];
            int[,] signs = { {-1,-1,-1},{1,-1,-1},{1,1,-1},{-1,1,-1},{-1,-1,1},{1,-1,1},{1,1,1},{-1,1,1} };
            for (int i = 0; i < 8; ++i)
            { result[3 * i] = center.x + .5f * size.x * signs[i, 0]; result[3 * i + 1] = center.y + .5f * size.y * signs[i, 1]; result[3 * i + 2] = center.z + .5f * size.z * signs[i, 2]; }
            return result;
        }
        private static bool Equal(float[] a, float[] b)
        { if (a.Length != b.Length) return false; for (int i = 0; i < a.Length; ++i) if (!a[i].Equals(b[i])) return false; return true; }
        private static bool Equal(Vector3[] a, float[] b)
        {
            if (a.Length * 3 != b.Length) return false;
            for (int i = 0; i < a.Length; ++i)
                if (!a[i].x.Equals(b[i * 3]) || !a[i].y.Equals(b[i * 3 + 1]) || !a[i].z.Equals(b[i * 3 + 2])) return false;
            return true;
        }
        private static bool EqualWinding(int[] cached, int[] source, bool mirrored)
        {
            if (!mirrored) return Equal(cached, source);
            if (cached.Length != source.Length) return false;
            for (int i = 0; i < source.Length; i += 3)
                if (cached[i] != source[i] || cached[i + 1] != source[i + 2] || cached[i + 2] != source[i + 1]) return false;
            return true;
        }
        private static bool Equal(int[] a, int[] b)
        { if (a.Length != b.Length) return false; for (int i = 0; i < a.Length; ++i) if (a[i] != b[i]) return false; return true; }
        private static string Path(Transform source)
        {
            string path = ""; int depth = 0;
            for (Transform current = source; current != null && depth++ < 64; current = current.parent)
            { path = current.name + (path.Length == 0 ? "" : "/" + path); if (path.Length > 1024) return ".../" + path.Substring(path.Length - 1024); }
            return depth >= 64 ? ".../" + path : path;
        }
        public void Dispose()
        { disposed = true; cache.Clear(); characterCache.Clear(); characterMeshes.Clear(); stale.Clear(); Array.Clear(candidates, 0, candidates.Length); }
    }
}
