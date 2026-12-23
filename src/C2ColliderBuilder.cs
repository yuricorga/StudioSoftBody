using System;
using System.Threading;

namespace StudioSoftBody
{
    // The host's collision snapshot and capsules as the solver's world-space shapes near one piece
    // of tissue. One per piece: it remembers where each item was the step before, for its sweep.
    internal sealed class C2ColliderBuilder
    {
        int[] remap = new int[1]; int fresh = 1; // a mesh's vertices already taken over: fresh + their row (less than fresh: an earlier mesh's)
        // Distance grids for rigid props, keyed by the exporter's immutable vertex array.
        static readonly object sdfGate = new object();
        static readonly System.Collections.Generic.Dictionary<float[], C2FastSdf> sdfCache = new System.Collections.Generic.Dictionary<float[], C2FastSdf>();
        static readonly System.Collections.Generic.HashSet<float[]> sdfBuilding = new System.Collections.Generic.HashSet<float[]>();
        // An item's mesh in its own space, by the exporter's immutable vertex array: whether it is small, and the box around every
        // Block triangles, so a room of a hundred thousand is passed over for the few near the tissue.
        sealed class Extent { internal bool Small; internal float Reach; internal float[] Boxes; }
        const int Block = 16; const float LargestSmall = 1.5f, Slack = .001f;
        readonly System.Collections.Generic.Dictionary<float[], Extent> extents = new System.Collections.Generic.Dictionary<float[], Extent>();
        Extent Measure(float[] v, int[] tris)
        {
            Extent e; if (extents.TryGetValue(v, out e)) return e;
            if (extents.Count > 64) extents.Clear();
            float[] box = new float[6]; Around(v, null, 0, v.Length / 3, box, 0); e = new Extent();
            e.Small = Math.Max(box[3] - box[0], Math.Max(box[4] - box[1], box[5] - box[2])) <= LargestSmall; for (int k = 0; k < 6; ++k) e.Reach = Math.Max(e.Reach, Math.Abs(box[k]));
            if (!e.Small)
            {
                int n = tris.Length / 3; e.Boxes = new float[(n + Block - 1) / Block * 6];
                for (int t = 0; t < n; t += Block) Around(v, tris, t * 3, Math.Min(n, t + Block) * 3, e.Boxes, t / Block * 6);
            }
            extents[v] = e; return e;
        }
        static void Around(float[] v, int[] of, int from, int to, float[] box, int at)
        {
            for (int k = 0; k < 3; ++k) { box[at + k] = float.MaxValue; box[at + 3 + k] = float.MinValue; }
            for (int i = from; i < to; ++i)
            {
                int a = (of == null ? i : of[i]) * 3; if (a < 0 || a + 2 >= v.Length) continue;
                for (int k = 0; k < 3; ++k) { box[at + k] = Math.Min(box[at + k], v[a + k]); box[at + 3 + k] = Math.Max(box[at + 3 + k], v[a + k]); }
            }
        }
        readonly float[] rotationScratch = new float[9];
        // Props up to 1.5 m across get an exact distance grid; larger meshes (rooms, floors) use triangles.
        internal int Pending; // items whose distance grid is still being made
        static C2FastSdf GetSdf(float[] vertices, int[] triangles, out bool pending)
        {
            pending = false;
            lock (sdfGate)
            {
                C2FastSdf ready;
                if (sdfCache.TryGetValue(vertices, out ready)) return ready;
                if (sdfBuilding.Contains(vertices)) { pending = true; return null; }
                if (sdfCache.Count > 64) sdfCache.Clear();
                sdfBuilding.Add(vertices);
            }
            pending = true;
            ThreadPool.QueueUserWorkItem(delegate
            {
                C2FastSdf built = null;
                try { built = C2FastSdf.Build(vertices, triangles); } catch (Exception) { }
                lock (sdfGate) { sdfBuilding.Remove(vertices); if (built != null) sdfCache[vertices] = built; }
            });
            return null;
        }

        internal void AddFinger(C2FastColliders colliders, C2FastSdf sdf, float[] R, float tx, float ty, float tz)
        { colliders.AddSdf(sdf, R, tx, ty, tz, PreviousPose(sdf, R, tx, ty, tz), true); RememberPose(sdf, R, tx, ty, tz); }

        static bool MouthPath(string path)
        {
            return path != null && path.EndsWith("/cf_O_face", StringComparison.Ordinal);
        }

        // Whether a shape of the snapshot is met at all: by where it comes from and the collision switches. person: part of somebody
        // else. With capsules characters come as those, except a face (lips, open mouth).
        internal static bool Counts(C2NativeCollisionGeometry g, SBSettings settings, bool capsules, out bool person)
        {
            string from = g.Provenance ?? ""; bool face = g.DeformingMesh && MouthPath(g.SourcePath), hand = from == C2NativeCollisionGeometry.OwnFingerProvenance || from == C2NativeCollisionGeometry.OwnHandProvenance;
            person = !hand && (face || from.StartsWith("other-character", StringComparison.Ordinal) || from.StartsWith("active-character", StringComparison.Ordinal));
            return settings.On(hand ? SB.HandContact : person ? SB.BodyContact : SB.EnvironmentContact) && (!g.DeformingMesh || !capsules || face);
        }

        // Converts the host's collision snapshot into world-space primitives near the tissue (refs: its points, pad: how far around them).
        // Collision switches (settings): body, hands, environment. The character capsules come
        // already sorted by them (C2BoneCapsules); the snapshot's shapes are sorted here by where
        // they come from.
        internal void Build(C2FastColliders colliders, SBSettings settings, float[] refs, float pad, C2NativeCollisionSnapshot snapshot, float[] capsules, float[] ends, float[] wide, int capsuleCount)
        {
            colliders.Clear(); Pending = 0;
            // Last frame's prop poses become the sweep starts; this frame's are collected anew.
            { C2FastSdf[] ts = lastSdfs; lastSdfs = nextSdfs; nextSdfs = ts; float[] tq = lastPoses; lastPoses = nextPoses; nextPoses = tq;
              lastCount = nextCount; nextCount = 0; Array.Clear(lastUsed, 0, lastUsed.Length); }
            if (capsules != null)
                for (int i = 0; i < capsuleCount && i * 7 + 6 < capsules.Length; ++i)
                {
                    int o = i * 7;
                    colliders.AddCapsule(capsules[o], capsules[o + 1], capsules[o + 2], capsules[o + 3], capsules[o + 4], capsules[o + 5], capsules[o + 6], ends != null && i < ends.Length ? ends[i] : capsules[o + 6]);
                    if (wide != null && i * 5 + 4 < wide.Length) colliders.Widen(wide[i * 5], wide[i * 5 + 1], wide[i * 5 + 2], wide[i * 5 + 3], wide[i * 5 + 4]);
                }
            bool characterCapsules = capsules != null;
            float minX = float.MaxValue, minY = float.MaxValue, minZ = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue, maxZ = float.MinValue;
            for (int i = 0; i < refs.Length; i += 3)
            {
                minX = Math.Min(minX, refs[i]); maxX = Math.Max(maxX, refs[i]);
                minY = Math.Min(minY, refs[i + 1]); maxY = Math.Max(maxY, refs[i + 1]);
                minZ = Math.Min(minZ, refs[i + 2]); maxZ = Math.Max(maxZ, refs[i + 2]);
            }
            minX -= pad; minY -= pad; minZ -= pad; maxX += pad; maxY += pad; maxZ += pad;
            if (snapshot == null || snapshot.Colliders == null) return;
            foreach (C2NativeCollisionFrame frame in snapshot.Colliders)
            {
                C2NativeCollisionGeometry g = frame == null ? null : frame.Geometry;
                bool person; if (g == null || !g.RigidDefinitionSupported || frame.RigidPose == null || frame.RigidPose.Length != 7 || !Counts(g, settings, characterCapsules, out person)) continue;
                float[] pose = frame.RigidPose;
                float tx = pose[0], ty = pose[1], tz = pose[2];
                double qx = pose[3], qy = pose[4], qz = pose[5], qw = pose[6];
                double ql = Math.Sqrt(qx * qx + qy * qy + qz * qz + qw * qw); if (!(ql > 1e-9)) continue;
                qx /= ql; qy /= ql; qz /= ql; qw /= ql;
                float r00 = (float)(1 - 2 * (qy * qy + qz * qz)), r01 = (float)(2 * (qx * qy - qz * qw)), r02 = (float)(2 * (qx * qz + qy * qw));
                float r10 = (float)(2 * (qx * qy + qz * qw)), r11 = (float)(1 - 2 * (qx * qx + qz * qz)), r12 = (float)(2 * (qy * qz - qx * qw));
                float r20 = (float)(2 * (qx * qz - qy * qw)), r21 = (float)(2 * (qy * qz + qx * qw)), r22 = (float)(1 - 2 * (qx * qx + qy * qy));
                float offset = Math.Max(0f, Math.Min(.01f, frame.ContactOffset));
                if (g.Kind == "sphere" || g.Kind == "capsule")
                {
                    float[] c = g.RigidCenter; if (c == null || c.Length != 3) continue;
                    float cx = r00 * c[0] + r01 * c[1] + r02 * c[2] + tx, cy = r10 * c[0] + r11 * c[1] + r12 * c[2] + ty, cz = r20 * c[0] + r21 * c[1] + r22 * c[2] + tz;
                    float radius = g.RigidRadius + offset;
                    if (!(radius > 0)) continue;
                    if (cx + radius < minX || cx - radius > maxX || cy + radius < minY || cy - radius > maxY || cz + radius < minZ || cz - radius > maxZ)
                    { if (g.Kind == "sphere") continue; }
                    if (g.Kind == "sphere") { colliders.AddSphere(cx, cy, cz, radius); continue; }
                    float[] axis = g.RigidCapsuleAxis; if (axis == null || axis.Length != 3) continue;
                    float al = (float)Math.Sqrt(axis[0] * axis[0] + axis[1] * axis[1] + axis[2] * axis[2]); if (!(al > 1e-9f)) continue;
                    float half = Math.Max(0f, .5f * g.RigidHeight - g.RigidRadius);
                    float ax = axis[0] / al * half, ay = axis[1] / al * half, az = axis[2] / al * half;
                    float wx = r00 * ax + r01 * ay + r02 * az, wy = r10 * ax + r11 * ay + r12 * az, wz = r20 * ax + r21 * ay + r22 * az;
                    if (Math.Max(cx + wx, cx - wx) + radius < minX || Math.Min(cx + wx, cx - wx) - radius > maxX ||
                        Math.Max(cy + wy, cy - wy) + radius < minY || Math.Min(cy + wy, cy - wy) - radius > maxY ||
                        Math.Max(cz + wz, cz - wz) + radius < minZ || Math.Min(cz + wz, cz - wz) - radius > maxZ) continue;
                    colliders.AddCapsule(cx - wx, cy - wy, cz - wz, cx + wx, cy + wy, cz + wz, radius);
                    continue;
                }
                bool mouthMesh = g.DeformingMesh && characterCapsules; // the only part of a character that comes as a mesh then
                float[] local = g.DeformingMesh && frame.DeformingVertices != null ? frame.DeformingVertices : g.RigidVertices;
                int[] tris = g.RigidTriangles;
                if (local == null || tris == null || local.Length < 9 || tris.Length < 3) continue;
                Extent extent = g.DeformingMesh ? null : Measure(local, tris);
                if (extent != null && extent.Small)
                {
                    bool pending; C2FastSdf sdf = GetSdf(local, tris, out pending);
                    if (pending) { ++Pending; continue; }
                    if (sdf == null) continue;
                    float[] R = rotationScratch;
                    R[0] = r00; R[1] = r01; R[2] = r02; R[3] = r10; R[4] = r11; R[5] = r12; R[6] = r20; R[7] = r21; R[8] = r22;
                    float[] start = PreviousPose(sdf, R, tx, ty, tz);
                    colliders.AddSdf(sdf, R, tx, ty, tz, start);
                    RememberPose(sdf, R, tx, ty, tz);
                    int last = (colliders.SdfCount - 1) * 6; float[] B = colliders.SdfBounds;
                    if (B[last + 3] < minX || B[last] > maxX || B[last + 4] < minY || B[last + 1] > maxY || B[last + 5] < minZ || B[last + 2] > maxZ)
                        colliders.SdfCount--;
                    continue;
                }
                int count = local.Length / 3;
                if (remap.Length < count) remap = new int[Math.Max(count, remap.Length * 2)];
                if (fresh > 1000000000) { Array.Clear(remap, 0, remap.Length); fresh = 1; }
                // The box around the tissue in the mesh's own space, a little larger than it is.
                float gx = 0, gy = 0, gz = 0, sx = 0, sy = 0, sz = 0;
                if (extent != null)
                {
                    float mx = (minX + maxX) * .5f - tx, my = (minY + maxY) * .5f - ty, mz = (minZ + maxZ) * .5f - tz, hx = (maxX - minX) * .5f, hy = (maxY - minY) * .5f, hz = (maxZ - minZ) * .5f;
                    float more = Slack + 1e-5f * (extent.Reach + Math.Abs(mx) + Math.Abs(my) + Math.Abs(mz) + Math.Abs(tx) + Math.Abs(ty) + Math.Abs(tz));
                    gx = r00 * mx + r10 * my + r20 * mz; gy = r01 * mx + r11 * my + r21 * mz; gz = r02 * mx + r12 * my + r22 * mz;
                    sx = Math.Abs(r00) * hx + Math.Abs(r10) * hy + Math.Abs(r20) * hz + more; sy = Math.Abs(r01) * hx + Math.Abs(r11) * hy + Math.Abs(r21) * hz + more; sz = Math.Abs(r02) * hx + Math.Abs(r12) * hy + Math.Abs(r22) * hz + more;
                }
                for (int t = 0; t + 2 < tris.Length; t += 3)
                {
                    if (extent != null && t % (Block * 3) == 0)
                    {
                        float[] q = extent.Boxes; int o = t / (Block * 3) * 6, last = q.Length - 6;
                        while (o <= last && (q[o] > gx + sx || q[o + 3] < gx - sx || q[o + 1] > gy + sy || q[o + 4] < gy - sy || q[o + 2] > gz + sz || q[o + 5] < gz - sz)) o += 6;
                        t = o / 6 * Block * 3; if (t + 2 >= tris.Length) break;
                    }
                    int a = tris[t], b = tris[t + 1], c = tris[t + 2];
                    if (a < 0 || b < 0 || c < 0 || a >= count || b >= count || c >= count) continue;
                    // Quick reject in world space using the three corners.
                    float ax, ay, az, bx, by, bz, cx, cy, cz;
                    World(local, a, r00, r01, r02, r10, r11, r12, r20, r21, r22, tx, ty, tz, out ax, out ay, out az);
                    World(local, b, r00, r01, r02, r10, r11, r12, r20, r21, r22, tx, ty, tz, out bx, out by, out bz);
                    World(local, c, r00, r01, r02, r10, r11, r12, r20, r21, r22, tx, ty, tz, out cx, out cy, out cz);
                    if (Math.Max(ax, Math.Max(bx, cx)) < minX || Math.Min(ax, Math.Min(bx, cx)) > maxX ||
                        Math.Max(ay, Math.Max(by, cy)) < minY || Math.Min(ay, Math.Min(by, cy)) > maxY ||
                        Math.Max(az, Math.Max(bz, cz)) < minZ || Math.Min(az, Math.Min(bz, cz)) > maxZ) continue;
                    if (remap[a] < fresh) remap[a] = fresh + colliders.AddVertex(ax, ay, az);
                    if (remap[b] < fresh) remap[b] = fresh + colliders.AddVertex(bx, by, bz);
                    if (remap[c] < fresh) remap[c] = fresh + colliders.AddVertex(cx, cy, cz);
                    colliders.AddTriangle(remap[a] - fresh, remap[b] - fresh, remap[c] - fresh, mouthMesh);
                }
                fresh += colliders.VertexCount;
            }
            colliders.BuildGrid(minX, minY, minZ, maxX, maxY, maxZ);
        }

        C2FastSdf[] lastSdfs = new C2FastSdf[8], nextSdfs = new C2FastSdf[8];
        float[] lastPoses = new float[96], nextPoses = new float[96], startScratch = new float[12];
        bool[] lastUsed = new bool[8];
        int lastCount, nextCount;
        const float SweepMaxTravel = .12f; // farther than this in one frame is a placement, not motion

        float[] PreviousPose(C2FastSdf sdf, float[] R, float tx, float ty, float tz)
        {
            int best = -1; float bestD = SweepMaxTravel * SweepMaxTravel;
            for (int j = 0; j < lastCount; ++j)
            {
                if (lastUsed[j] || !ReferenceEquals(lastSdfs[j], sdf)) continue;
                int a = j * 12;
                float dx = lastPoses[a + 9] - tx, dy = lastPoses[a + 10] - ty, dz = lastPoses[a + 11] - tz, d = dx * dx + dy * dy + dz * dz;
                // Rotation change under about 60 degrees: trace(R0^T R) > 1 + 2 cos 60.
                float tr = 0; for (int k = 0; k < 9; ++k) tr += lastPoses[a + k] * R[k];
                if (d <= bestD && tr > 2f) { bestD = d; best = j; }
            }
            if (best < 0) return null;
            lastUsed[best] = true;
            Array.Copy(lastPoses, best * 12, startScratch, 0, 12);
            return startScratch;
        }

        void RememberPose(C2FastSdf sdf, float[] R, float tx, float ty, float tz)
        {
            if (nextCount == nextSdfs.Length)
            {
                int cap = nextCount * 2;
                Array.Resize(ref nextSdfs, cap); Array.Resize(ref nextPoses, cap * 12);
                Array.Resize(ref lastSdfs, cap); Array.Resize(ref lastPoses, cap * 12); Array.Resize(ref lastUsed, cap);
            }
            int a = nextCount * 12; Array.Copy(R, 0, nextPoses, a, 9); nextPoses[a + 9] = tx; nextPoses[a + 10] = ty; nextPoses[a + 11] = tz;
            nextSdfs[nextCount++] = sdf;
        }

        static void World(float[] p, int i, float r00, float r01, float r02, float r10, float r11, float r12, float r20, float r21, float r22,
            float tx, float ty, float tz, out float x, out float y, out float z)
        {
            int a = i * 3; float lx = p[a], ly = p[a + 1], lz = p[a + 2];
            x = r00 * lx + r01 * ly + r02 * lz + tx; y = r10 * lx + r11 * ly + r12 * lz + ty; z = r20 * lx + r21 * ly + r22 * lz + tz;
        }
    }
}
