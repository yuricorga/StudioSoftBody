using System;
using System.Collections.Generic;
using UnityEngine;

namespace StudioSoftBody
{
    // Shading of the deformed skin. Each vertex keeps the normal the game gives it and turns it
    // by how the surface around it turned, both measured on the posed body in world space. (The
    // bust and nipple bones stretch the bind shape a lot, unevenly: turns measured on the bind
    // shape are wrong by tens of degrees once posed.) Copies of one point along a UV seam always
    // share one turn, and show bit-identical positions and normals, so a seam neither shades as
    // an edge nor opens, also under shader tessellation.
    internal sealed partial class C2SoftMeshContact
    {
        sealed class SurfaceNormals
        {
            internal int[] Rows, Triangles;       // what it was built for
            internal int[] Group; internal int GroupCount; // render row -> point on the surface (all seam copies of it)
            internal int[] CopyRow, CopyHead;     // seam copies that must show exactly what their head row shows
            internal int[] CoarseFaces, CoarseGroups; // body faces around every point the solver can move; those points
            internal int[] FineFaces;             // subdivided faces around them (null without subdivision)
            internal int[] Skinned;               // rows whose pose is needed
            internal int[] Out;                   // rows whose normal can change
            internal int[] Moved;                 // rows the solver can move
            // Scratch, per group / per row.
            internal Vector3[] Base, Turned, FineBase, FineTurned, Offset, Smooth;
            internal bool[] GroupDetail, RowDetail;
            internal float[] Expose;              // per row: how far its normal may be put right (0 on nipples, fading in around them)
            internal FaceSums CoarseSums, FineSums;
            // The same surface with scratch of its own, for another thread.
            internal SurfaceNormals Copy()
            {
                SurfaceNormals s = (SurfaceNormals)MemberwiseClone(); int g = GroupCount, n = Offset.Length;
                s.Base = new Vector3[g]; s.Turned = new Vector3[g]; s.Offset = new Vector3[n]; s.CoarseSums = s.FineSums = null;
                if (FineFaces != null) { s.FineBase = new Vector3[g]; s.FineTurned = new Vector3[g]; s.Smooth = new Vector3[n]; s.GroupDetail = new bool[g]; s.RowDetail = new bool[n]; }
                return s;
            }
            internal float Facing;                // 1 or -1: the faces' winding against the authored normals
        }

        // The game's own normals are wrong where a scaled or hanging breast squeezes its skin: under
        // it, the bones turn the bind normals tens of degrees away from the surface. The fold hides
        // that until the soft body lifts the breast; then the underside lit up as if it faced
        // forward. Skin that moved gets the surface's own direction there. Skin whose normal was
        // about right, and all skin at rest, keeps the game's shading.
        internal static float ExposeFrom = 0f, ExposeFull = 40f;       // error of the game's normal, degrees
        internal static float ExposeNear = .0005f, ExposeFar = .006f;    // movement, world metres
        static float Ramp(float a, float b, float v) { float t = (v - a) / (b - a); t = t < 0f ? 0f : t > 1f ? 1f : t; return t * t * (3f - 2f * t); }

        static void PrepareExpose(Lease mesh, SurfaceNormals s, int count)
        {
            int source = mesh.Refinement != null ? mesh.Refinement.SourceCount : count;
            int[] coarse = mesh.Refinement != null ? mesh.SourceTriangles : mesh.Triangles, group = s.Group;
            Vector3[] p = mesh.Refinement != null ? mesh.SourceVertices : mesh.OriginalVertices; double facing = 0;
            for (int f = 0; f < s.CoarseFaces.Length; f += 3)
            {
                int a = s.CoarseFaces[f], b = s.CoarseFaces[f + 1], c = s.CoarseFaces[f + 2];
                facing += Vector3.Dot(Vector3.Cross(p[b] - p[a], p[c] - p[a]), mesh.OriginalNormals[a]);
            }
            s.Facing = facing < 0 ? -1f : 1f;
            const int rings = 5; int[] hop = new int[s.GroupCount]; for (int g = 0; g < hop.Length; g++) hop[g] = rings;
            int[] sides = SourceNippleSides(mesh);
            if (sides != null) for (int v = 0; v < sides.Length && v < source; v++) if (sides[v] != 0) hop[group[v]] = 0;
            for (int ring = 1; ring < rings; ring++)
                for (int f = 0; f + 2 < coarse.Length; f += 3)
                {
                    int a = group[coarse[f]], b = group[coarse[f + 1]], c = group[coarse[f + 2]];
                    if (hop[a] != ring - 1 && hop[b] != ring - 1 && hop[c] != ring - 1) continue;
                    if (hop[a] > ring) hop[a] = ring; if (hop[b] > ring) hop[b] = ring; if (hop[c] > ring) hop[c] = ring;
                }
            s.Expose = new float[count]; for (int v = 0; v < source; v++) s.Expose[v] = hop[group[v]] / (float)rings;
            if (mesh.Refinement == null) return;
            int[] tri = mesh.Refinement.SourceTriangles; float[] bary = mesh.Refinement.SourceBarycentric;
            for (int v = source; v < count; v++) { int o = (v - source) * 3; s.Expose[v] = bary[o] * s.Expose[tri[o]] + bary[o + 1] * s.Expose[tri[o + 1]] + bary[o + 2] * s.Expose[tri[o + 2]]; }
        }

        struct SeamPoint : IEquatable<SeamPoint>
        {
            internal int A, B, C, U, V, W;
            public bool Equals(SeamPoint o) { return A == o.A && B == o.B && C == o.C && U == o.U && V == o.V && W == o.W; }
            public override bool Equals(object o) { return o is SeamPoint && Equals((SeamPoint)o); }
            public override int GetHashCode() { unchecked { return ((((A * 397 ^ B) * 397 ^ C) * 397 ^ U) * 397 ^ V) * 397 ^ W; } }
        }

        // Rows at one position are one surface point unless they face apart (two sheets back to back).
        const float SameSheet = .3f;

        static int[] SurfaceGroups(Lease mesh, out int groups)
        {
            int count = mesh.OriginalVertices.Length, source = mesh.Refinement != null ? mesh.Refinement.SourceCount : count;
            int[] group = new int[count]; List<int> heads = new List<int>();
            Vector3[] p = mesh.Refinement != null ? mesh.SourceVertices : mesh.OriginalVertices;
            Dictionary<Vector3, List<int>> at = new Dictionary<Vector3, List<int>>(source);
            for (int v = 0; v < source; v++)
            {
                List<int> here; if (!at.TryGetValue(p[v], out here)) at.Add(p[v], here = new List<int>(1));
                int found = -1;
                foreach (int g in here) if (Vector3.Dot(mesh.OriginalNormals[heads[g]].normalized, mesh.OriginalNormals[v].normalized) > SameSheet) { found = g; break; }
                if (found < 0) { found = heads.Count; heads.Add(v); here.Add(found); }
                group[v] = found;
            }
            // A subdivided row is the same point as another when it is the same mix of the same
            // points, whichever face it was written over and in whichever corner order.
            if (source < count)
            {
                Dictionary<SeamPoint, int> mixes = new Dictionary<SeamPoint, int>(count - source);
                int[] tri = mesh.Refinement.SourceTriangles; float[] bary = mesh.Refinement.SourceBarycentric;
                int[] id = new int[3], part = new int[3];
                for (int v = source; v < count; v++)
                {
                    int o = (v - source) * 3;
                    for (int k = 0; k < 3; k++) { part[k] = Mathf.RoundToInt(bary[o + k] * 65536f); id[k] = part[k] == 0 ? -1 : group[tri[o + k]]; }
                    for (int i = 0; i < 2; i++) for (int j = 0; j < 2 - i; j++)
                        if (id[j] < id[j + 1]) { int s = id[j]; id[j] = id[j + 1]; id[j + 1] = s; s = part[j]; part[j] = part[j + 1]; part[j + 1] = s; }
                    SeamPoint key = new SeamPoint { A = id[0], B = id[1], C = id[2], U = part[0], V = part[1], W = part[2] };
                    int g; if (!mixes.TryGetValue(key, out g)) { g = heads.Count; heads.Add(v); mixes.Add(key, g); }
                    group[v] = g;
                }
            }
            groups = heads.Count; return group;
        }

        static bool SameWeights(BoneWeight a, BoneWeight b, float tolerance)
        {
            return Covers(a, b, tolerance) && Covers(b, a, tolerance);
        }
        static bool Covers(BoneWeight a, BoneWeight b, float tolerance)
        {
            return Mathf.Abs(BoneShare(b, a.boneIndex0) - BoneShare(a, a.boneIndex0)) <= tolerance && Mathf.Abs(BoneShare(b, a.boneIndex1) - BoneShare(a, a.boneIndex1)) <= tolerance &&
                Mathf.Abs(BoneShare(b, a.boneIndex2) - BoneShare(a, a.boneIndex2)) <= tolerance && Mathf.Abs(BoneShare(b, a.boneIndex3) - BoneShare(a, a.boneIndex3)) <= tolerance;
        }
        static float BoneShare(BoneWeight w, int bone)
        {
            return (w.boneIndex0 == bone ? w.weight0 : 0f) + (w.boneIndex1 == bone ? w.weight1 : 0f) + (w.boneIndex2 == bone ? w.weight2 : 0f) + (w.boneIndex3 == bone ? w.weight3 : 0f);
        }

        // Subdivided seam copies get their weights, position and normal from sums in a different
        // order and differ in the last bit; the head row's are used for all of them.
        static void AlignSeamCopies(Lease mesh, Mesh authoring)
        {
            int groups; int[] group = SurfaceGroups(mesh, out groups);
            int count = group.Length; int[] head = new int[groups]; for (int g = 0; g < groups; g++) head[g] = -1;
            Vector3[] p = authoring.vertices, n = authoring.normals; BoneWeight[] w = authoring.boneWeights; bool any = false;
            for (int v = 0; v < count; v++)
            {
                int h = head[group[v]]; if (h < 0) { head[group[v]] = v; continue; }
                if (v < mesh.Refinement.SourceCount || !SameWeights(w[v], w[h], 1e-4f) || (p[v] - p[h]).sqrMagnitude > 1e-10f) continue;
                w[v] = w[h]; p[v] = p[h]; any = true;
                if ((n[v] - n[h]).sqrMagnitude < 1e-6f) n[v] = n[h];
            }
            if (any) { authoring.vertices = p; authoring.normals = n; authoring.boneWeights = w; }
        }

        static SurfaceNormals SurfaceFor(Lease mesh, int count)
        {
            int[] rows = SparseFor(mesh, count); SurfaceNormals s = mesh.Surface;
            if (s != null && ReferenceEquals(s.Rows, rows) && ReferenceEquals(s.Triangles, mesh.Triangles)) return s;
            s = new SurfaceNormals { Rows = rows, Triangles = mesh.Triangles };
            s.Group = SurfaceGroups(mesh, out s.GroupCount);
            int[] group = s.Group; bool[] movedGroup = new bool[s.GroupCount];
            if (rows != null) { s.Moved = rows; foreach (int r in rows) movedGroup[group[r]] = true; }
            else { s.Moved = new int[count]; for (int v = 0; v < count; v++) { s.Moved[v] = v; movedGroup[group[v]] = true; } }
            // A point's normal can change when any face around it moves: the movable points' faces'
            // corners. Their turn needs every face around them.
            int[] coarse = mesh.Refinement != null ? mesh.SourceTriangles : mesh.Triangles;
            bool[] changed = (bool[])movedGroup.Clone(), skin = new bool[count];
            SpreadFaces(coarse, group, movedGroup, changed);
            if (mesh.Refinement != null) SpreadFaces(mesh.Triangles, group, movedGroup, changed);
            // Corners of changed subdivided rows take part in their interpolation.
            if (mesh.Refinement != null)
            {
                int[] tri = mesh.Refinement.SourceTriangles; int source = mesh.Refinement.SourceCount;
                for (int v = source; v < count; v++) if (changed[group[v]]) for (int k = 0; k < 3; k++) changed[group[tri[(v - source) * 3 + k]]] = true;
            }
            s.CoarseFaces = FacesAt(coarse, group, changed, skin);
            if (mesh.Refinement != null) s.FineFaces = FacesAt(mesh.Triangles, group, changed, skin);
            List<int> list = new List<int>();
            for (int g = 0; g < s.GroupCount; g++) if (changed[g]) list.Add(g);
            s.CoarseGroups = list.ToArray(); list.Clear();
            for (int v = 0; v < count; v++) if (changed[group[v]]) { list.Add(v); skin[v] = true; }
            s.Out = list.ToArray(); list.Clear();
            foreach (int v in s.Moved) skin[v] = true;
            for (int v = 0; v < count; v++) if (skin[v]) list.Add(v);
            s.Skinned = list.ToArray();
            List<int> copy = new List<int>(), from = new List<int>(); int[] head = new int[s.GroupCount];
            for (int g = 0; g < head.Length; g++) head[g] = -1;
            Vector3[] p = mesh.AuthoredBase ?? mesh.OriginalVertices;
            for (int v = 0; v < count; v++)
            {
                int g = group[v]; if (!changed[g]) continue;
                int h = head[g]; if (h < 0) { head[g] = v; continue; }
                if (!Exact(p[v], p[h]) || !Exact(mesh.OriginalNormals[v], mesh.OriginalNormals[h]) || !mesh.Weights[v].Equals(mesh.Weights[h])) continue;
                copy.Add(v); from.Add(h);
            }
            s.CopyRow = copy.ToArray(); s.CopyHead = from.ToArray();
            PrepareExpose(mesh, s, count);
            s.Base = new Vector3[s.GroupCount]; s.Turned = new Vector3[s.GroupCount]; s.Offset = new Vector3[count];
            if (s.FineFaces != null)
            {
                s.FineBase = new Vector3[s.GroupCount]; s.FineTurned = new Vector3[s.GroupCount]; s.Smooth = new Vector3[count];
                s.GroupDetail = new bool[s.GroupCount]; s.RowDetail = new bool[count];
            }
            mesh.Surface = s; return s;
        }
        static void SpreadFaces(int[] tri, int[] group, bool[] from, bool[] to)
        {
            for (int f = 0; f + 2 < tri.Length; f += 3)
            {
                int a = group[tri[f]], b = group[tri[f + 1]], c = group[tri[f + 2]];
                if (from[a] || from[b] || from[c]) to[a] = to[b] = to[c] = true;
            }
        }
        static int[] FacesAt(int[] tri, int[] group, bool[] at, bool[] corner)
        {
            List<int> faces = new List<int>();
            for (int f = 0; f + 2 < tri.Length; f += 3)
            {
                if (!at[group[tri[f]]] && !at[group[tri[f + 1]]] && !at[group[tri[f + 2]]]) continue;
                faces.Add(tri[f]); faces.Add(tri[f + 1]); faces.Add(tri[f + 2]); corner[tri[f]] = corner[tri[f + 1]] = corner[tri[f + 2]] = true;
            }
            return faces.ToArray();
        }

        // Rows moved away from the straight blend of their body corners by more than this (world
        // metres) are shaped on their own (a finger's edge): their faces add their own turn.
        internal static float DetailOffset = 2e-5f;

        // The faces around each point, so that points can be summed over several threads. Listed in the order
        // the serial loop adds them (a face with two corners at one point twice): the same sums, bit for bit.
        sealed class FaceSums
        {
            internal int[] Triangles, Points, Start, Face; internal Vector3[] Before, After;
            internal FaceSums(int[] tri, int[] group, int groups)
            {
                Triangles = tri; int[] count = new int[groups]; int points = 0; foreach (int v in tri) if (count[group[v]]++ == 0) points++;
                Points = new int[points]; Start = new int[points + 1]; int[] at = new int[groups]; int p = 0;
                for (int g = 0; g < groups; g++) if (count[g] > 0) { Points[p] = g; Start[p + 1] = Start[p] + count[g]; at[g] = Start[p++]; }
                Face = new int[tri.Length]; for (int i = 0; i < tri.Length; i++) Face[at[group[tri[i]]]++] = i / 3;
                Before = new Vector3[tri.Length / 3]; After = new Vector3[tri.Length / 3];
            }
        }
        bool BuildSurfaceNormals(Lease mesh, Vector3[] delta, Vector3[] normals) { return mainNormals.Build(mesh, SurfaceFor(mesh, delta.Length), delta, normals); }
        static readonly SurfaceWork mainNormals = new SurfaceWork(null, false);
        // One at work at a time on each: the main thread's, and one per body on its skin thread (C2ReadySkin).
        sealed class SurfaceWork
        {
        internal C2WorkerPool Pool; readonly bool ready; // Pool null: the main thread's; ready: the pose and offsets are already there
        readonly C2WorkerPool.Body poseRows, faceRows, pointRows, detailRows, turnRows;
        internal SurfaceWork(C2WorkerPool pool, bool ready) { Pool = pool; this.ready = ready; poseRows = PoseRows; faceRows = FaceRows; pointRows = PointRows; detailRows = DetailRows; turnRows = TurnRows; }
        void For(int count, int chunks, C2WorkerPool.Body body) { if (chunks <= 1) body(0, count, 0); else if (Pool == null) C2HostParallel.For(count, chunks, body); else Pool.Run(count, chunks, body); }

        // normals already holds the native normals (copied by the caller).
        internal bool Build(Lease mesh, SurfaceNormals s, Vector3[] delta, Vector3[] normals)
        {
            surfaceMesh = mesh; surfaceOut = normals; surfaceDelta = delta;
            try
            {
                int chunks = Chunks(s.Skinned.Length); For(s.Skinned.Length, chunks, poseRows); if (Failed(chunks)) return false;
                foreach (int g in s.CoarseGroups) s.Base[g] = s.Turned[g] = Vector3.zero;
                AddFaces(ref s.CoarseSums, s.GroupCount, s.CoarseFaces, s.Group, mesh.World, s.Offset, null, s.Base, s.Turned);
                foreach (int g in s.CoarseGroups)
                {
                    // An unmoved surround gives the same sum twice, bit for bit: exactly no turn.
                    Vector3 b = s.Base[g], t = s.Turned[g]; float bl = b.magnitude, tl = t.magnitude;
                    if (!Finite(bl) || !Finite(tl)) return false;
                    if (bl < 1e-12f || tl < 1e-12f) { s.Base[g] = s.Turned[g] = Vector3.zero; continue; }
                    s.Base[g] = b / bl; s.Turned[g] = t / tl;
                }
                if (s.FineFaces != null) AddDetail(mesh, s);
                chunks = Chunks(s.Out.Length); For(s.Out.Length, chunks, turnRows);
                return !Failed(chunks);
            }
            finally { surfaceMesh = null; surfaceOut = surfaceDelta = null; }
        }
        int Chunks(int count) { int n = C2HostParallel.ChunkCount(count); for (int c = 0; c < n; c++) surfaceFail[c] = false; return n; }
        bool Failed(int chunks) { for (int c = 0; c < chunks; c++) if (surfaceFail[c]) return true; return false; }
        Lease surfaceMesh; Vector3[] surfaceOut, surfaceDelta;
        readonly bool[] surfaceFail = new bool[C2HostParallel.MaxChunks];

        // Current pose and world displacement of every row that takes part.
        void PoseRows(int start, int end, int chunk)
        {
            Lease mesh = surfaceMesh; SurfaceNormals s = mesh.Surface; Vector3[] delta = surfaceDelta;
            for (int q = start; q < end; q++)
            {
                int v = s.Skinned[q]; if (ready) continue; SkinVertex(mesh, v);
                Vector3 d = delta[v]; s.Offset[v] = d.x == 0f && d.y == 0f && d.z == 0f ? Vector3.zero : Forward(mesh, v, d);
                if (!Finite(mesh.World[v]) || !Finite(s.Offset[v])) { surfaceFail[chunk] = true; return; }
            }
        }

        FaceSums sumFaces; int[] sumGroup; Vector3[] sumWorld, sumOffset, sumBefore, sumAfter; SurfaceNormals sumDetail;
        void FaceRows(int start, int end, int chunk)
        {
            int[] tri = sumFaces.Triangles, group = sumGroup; Vector3[] world = sumWorld, offset = sumOffset, before = sumFaces.Before, after = sumFaces.After; SurfaceNormals detail = sumDetail;
            for (int t = start; t < end; t++)
            {
                int f = t * 3, a = tri[f], b = tri[f + 1], c = tri[f + 2];
                if (detail != null && !detail.GroupDetail[group[a]] && !detail.GroupDetail[group[b]] && !detail.GroupDetail[group[c]]) continue;
                FaceVectors(world, offset, detail, a, b, c, out before[t], out after[t]);
            }
        }
        void PointRows(int start, int end, int chunk)
        {
            FaceSums s = sumFaces; int[] tri = s.Triangles, group = sumGroup; bool[] only = sumDetail != null ? sumDetail.GroupDetail : null;
            for (int p = start; p < end; p++)
            {
                int g = s.Points[p]; Vector3 b = sumBefore[g], a = sumAfter[g];
                for (int k = s.Start[p]; k < s.Start[p + 1]; k++)
                {
                    int t = s.Face[k]; if (only != null && !only[g] && !only[group[tri[t * 3]]] && !only[group[tri[t * 3 + 1]]] && !only[group[tri[t * 3 + 2]]]) continue;
                    Vector3 n = s.Before[t], m = s.After[t]; b.x += n.x; b.y += n.y; b.z += n.z; a.x += m.x; a.y += m.y; a.z += m.z;
                }
                sumBefore[g] = b; sumAfter[g] = a;
            }
        }
        static void FaceVectors(Vector3[] world, Vector3[] offset, SurfaceNormals detail, int a, int b, int c, out Vector3 n, out Vector3 m)
        {
            Vector3 wa = world[a], wb = world[b], wc = world[c];
            float ux = wb.x - wa.x, uy = wb.y - wa.y, uz = wb.z - wa.z, vx = wc.x - wa.x, vy = wc.y - wa.y, vz = wc.z - wa.z;
            Vector3 oa = offset[a], ob = offset[b], oc = offset[c];
            float px = ux + (ob.x - oa.x), py = uy + (ob.y - oa.y), pz = uz + (ob.z - oa.z), qx = vx + (oc.x - oa.x), qy = vy + (oc.y - oa.y), qz = vz + (oc.z - oa.z);
            if (detail != null)
            {
                Vector3 sa = detail.Smooth[a], sb = detail.Smooth[b], sc = detail.Smooth[c];
                ux += sb.x - sa.x; uy += sb.y - sa.y; uz += sb.z - sa.z; vx += sc.x - sa.x; vy += sc.y - sa.y; vz += sc.z - sa.z;
            }
            n.x = uy * vz - uz * vy; n.y = uz * vx - ux * vz; n.z = ux * vy - uy * vx;
            m.x = py * qz - pz * qy; m.y = pz * qx - px * qz; m.z = px * qy - py * qx;
        }
        void AddFaces(ref FaceSums sums, int groups, int[] tri, int[] group, Vector3[] world, Vector3[] offset, SurfaceNormals detail, Vector3[] before, Vector3[] after)
        {
            int chunks = Spread ? C2HostParallel.ChunkCount(tri.Length / 3) : 1; if (chunks <= 1) { AddFaces(tri, group, world, offset, detail, before, after); return; }
            if (sums == null) sums = new FaceSums(tri, group, groups);
            sumFaces = sums; sumGroup = group; sumWorld = world; sumOffset = offset; sumDetail = detail; sumBefore = before; sumAfter = after;
            try { For(tri.Length / 3, chunks, faceRows); For(sums.Points.Length, C2HostParallel.ChunkCount(sums.Points.Length), pointRows); }
            finally { sumFaces = null; sumGroup = null; sumWorld = sumOffset = sumBefore = sumAfter = null; sumDetail = null; }
        }

        // Face area vectors of the posed surface with offset a (or at rest if null) and offset b, summed per point.
        // only: null for every face, or the points whose faces are wanted.
        static void AddFaces(int[] tri, int[] group, Vector3[] world, Vector3[] offset, SurfaceNormals detail, Vector3[] before, Vector3[] after)
        {
            for (int f = 0; f < tri.Length; f += 3)
            {
                int a = tri[f], b = tri[f + 1], c = tri[f + 2], ga = group[a], gb = group[b], gc = group[c];
                if (detail != null && !detail.GroupDetail[ga] && !detail.GroupDetail[gb] && !detail.GroupDetail[gc]) continue;
                Vector3 wa = world[a], wb = world[b], wc = world[c];
                float ux = wb.x - wa.x, uy = wb.y - wa.y, uz = wb.z - wa.z, vx = wc.x - wa.x, vy = wc.y - wa.y, vz = wc.z - wa.z;
                Vector3 oa = offset[a], ob = offset[b], oc = offset[c];
                float px = ux + (ob.x - oa.x), py = uy + (ob.y - oa.y), pz = uz + (ob.z - oa.z), qx = vx + (oc.x - oa.x), qy = vy + (oc.y - oa.y), qz = vz + (oc.z - oa.z);
                if (detail != null)
                {
                    Vector3 sa = detail.Smooth[a], sb = detail.Smooth[b], sc = detail.Smooth[c];
                    ux += sb.x - sa.x; uy += sb.y - sa.y; uz += sb.z - sa.z; vx += sc.x - sa.x; vy += sc.y - sa.y; vz += sc.z - sa.z;
                }
                float nx = uy * vz - uz * vy, ny = uz * vx - ux * vz, nz = ux * vy - uy * vx;
                float mx = py * qz - pz * qy, my = pz * qx - px * qz, mz = px * qy - py * qx;
                before[ga].x += nx; before[ga].y += ny; before[ga].z += nz; before[gb].x += nx; before[gb].y += ny; before[gb].z += nz; before[gc].x += nx; before[gc].y += ny; before[gc].z += nz;
                after[ga].x += mx; after[ga].y += my; after[ga].z += mz; after[gb].x += mx; after[gb].y += my; after[gb].z += mz; after[gc].x += mx; after[gc].y += my; after[gc].z += mz;
            }
        }

        // The body's own faces turn each point smoothly; subdivided rows blend their corners' turns,
        // so a flat subdivided face does not show as a facet. Where rows were shaped on their own,
        // the difference between that shape and the straight blend turns the normal further.
        void AddDetail(Lease mesh, SurfaceNormals s)
        {
            foreach (int g in s.CoarseGroups) { s.GroupDetail[g] = false; s.FineBase[g] = s.FineTurned[g] = Vector3.zero; }
            bool any = false; int chunks = Spread ? C2HostParallel.ChunkCount(s.Skinned.Length) : 1; Array.Clear(detailAny, 0, detailAny.Length);
            For(s.Skinned.Length, chunks, detailRows); for (int c = 0; c < detailAny.Length; c++) any |= detailAny[c];
            if (!any) return;
            int[] f = s.FineFaces, group = s.Group;
            for (int i = 0; i < f.Length; i += 3)
                if (s.RowDetail[f[i]] || s.RowDetail[f[i + 1]] || s.RowDetail[f[i + 2]]) s.GroupDetail[group[f[i]]] = s.GroupDetail[group[f[i + 1]]] = s.GroupDetail[group[f[i + 2]]] = true;
            AddFaces(ref s.FineSums, s.GroupCount, f, group, mesh.World, s.Offset, s, s.FineBase, s.FineTurned);
        }
        readonly bool[] detailAny = new bool[C2HostParallel.MaxChunks];
        void DetailRows(int start, int end, int chunk)
        {
            Lease mesh = surfaceMesh; SurfaceNormals s = mesh.Surface; bool any = false; float limit = DetailOffset * DetailOffset;
            int source = mesh.Refinement.SourceCount; int[] tri = mesh.Refinement.SourceTriangles; float[] bary = mesh.Refinement.SourceBarycentric;
            for (int q = start; q < end; q++)
            {
                int v = s.Skinned[q]; s.RowDetail[v] = false;
                if (v < source) { s.Smooth[v] = s.Offset[v]; continue; }
                int o = (v - source) * 3; Vector3 x = s.Offset[tri[o]], y = s.Offset[tri[o + 1]], z = s.Offset[tri[o + 2]]; float a = bary[o], b = bary[o + 1], c = bary[o + 2];
                Vector3 m = new Vector3(x.x * a + y.x * b + z.x * c, x.y * a + y.y * b + z.y * c, x.z * a + y.z * b + z.z * c), d = s.Offset[v];
                float dx = d.x - m.x, dy = d.y - m.y, dz = d.z - m.z;
                if (dx * dx + dy * dy + dz * dz > limit) { s.RowDetail[v] = any = true; s.Smooth[v] = m; } else s.Smooth[v] = d;
            }
            detailAny[chunk] = any;
        }

        void TurnRows(int start, int end, int chunk)
        {
            Lease mesh = surfaceMesh; SurfaceNormals s = mesh.Surface; Vector3[] normals = surfaceOut;
            int source = mesh.Refinement != null ? mesh.Refinement.SourceCount : int.MaxValue;
            int[] tri = source != int.MaxValue ? mesh.Refinement.SourceTriangles : null; float[] bary = tri != null ? mesh.Refinement.SourceBarycentric : null;
            for (int q = start; q < end; q++)
            {
                int v = s.Out[q], g = s.Group[v]; Vector3 from, to;
                if (v < source) { from = s.Base[g]; to = s.Turned[g]; }
                else
                {
                    int o = (v - source) * 3; from = to = Vector3.zero;
                    for (int k = 0; k < 3; k++)
                    {
                        float w = bary[o + k]; if (w == 0f) continue;
                        int c = s.Group[tri[o + k]]; Vector3 b = s.Base[c], t = s.Turned[c];
                        from.x += w * b.x; from.y += w * b.y; from.z += w * b.z; to.x += w * t.x; to.y += w * t.y; to.z += w * t.z;
                    }
                }
                bool turned = !Exact(from, to) && from.sqrMagnitude > 1e-6f && to.sqrMagnitude > 1e-6f;
                bool detail = s.GroupDetail != null && s.GroupDetail[g] && s.FineBase[g].sqrMagnitude > 1e-24f && s.FineTurned[g].sqrMagnitude > 1e-24f;
                if (!turned && !detail) continue;
                // The normal the game shows here: the bone map applied to the normal, as the GPU does.
                Vector3 n = Forward(mesh, v, mesh.OriginalNormals[v] + mesh.BlendNormalOffset[v]); float length = n.magnitude;
                if (!(length > 1e-10f) || !Finite(length)) { surfaceFail[chunk] = true; return; }
                float expose = s.Expose[v];
                if (expose > 0f && turned)
                {
                    Vector3 d = s.Offset[v]; expose *= Ramp(ExposeNear, ExposeFar, Mathf.Sqrt(d.x * d.x + d.y * d.y + d.z * d.z));
                    if (expose > 0f)
                    {
                        float cos = (n.x * from.x + n.y * from.y + n.z * from.z) * s.Facing / (length * from.magnitude);
                        expose *= Ramp(ExposeFrom, ExposeFull, (float)Math.Acos(cos > 1f ? 1f : cos < -1f ? -1f : cos) * 57.29578f);
                    }
                }
                else expose = 0f;
                if (turned) n = RotateFromTo(from, to, n);
                if (expose > 0f)
                {
                    Vector3 own = n.normalized, real = to.normalized * s.Facing;
                    Vector3 mix = own + (real - own) * expose; if (mix.sqrMagnitude > 1e-4f) n = mix;
                }
                if (detail) n = RotateFromTo(s.FineBase[g], s.FineTurned[g], n);
                Vector3 local;
                if (!InverseDisplacement(mesh.AxisX[v], mesh.AxisY[v], mesh.AxisZ[v], n.normalized * length, out local)) { surfaceFail[chunk] = true; return; }
                // Unity still adds the shapes' own normal change.
                normals[v] = local - mesh.BlendNormalOffset[v];
                if (!Finite(normals[v])) { surfaceFail[chunk] = true; return; }
            }
        }
        }

        // Seam copies show exactly their head row.
        static void CloseSeams(Lease mesh, Vector3[] vertices, Vector3[] normals)
        {
            SurfaceNormals s = mesh.Surface; if (s == null) return;
            int[] to = s.CopyRow, from = s.CopyHead;
            if (vertices != null && vertices.Length == s.Group.Length) for (int i = 0; i < to.Length; i++) vertices[to[i]] = vertices[from[i]];
            if (normals != null && normals.Length == s.Group.Length) for (int i = 0; i < to.Length; i++) normals[to[i]] = normals[from[i]];
        }
    }
}
