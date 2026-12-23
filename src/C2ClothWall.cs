using System;
using System.Collections.Generic;
using UnityEngine;

namespace StudioSoftBody
{
    // Cloth as a wall, for the picture only (the physics never knows it): cloth gives with the skin,
    // is pulled tight between the places a hand pushes in, and the skin shown never comes out through
    // it. Each skin point looks back into the body along its own normal: cloth there, facing the way the
    // skin does, is cloth it has come out through, and it goes back under it. Where the cloth is now counts,
    // not where it was at rest (skin of the cleavage comes out through a panel that never lay on it). Skin with
    // no cloth behind it (a neckline, a hole) is left alone, and so is skin worn over the cloth at rest.
    internal sealed partial class C2ClothWall
    {
        internal const float Clear = .001f;    // the skin is kept this far under the cloth
        const float Over = .035f, Inside = .004f; // at rest: cloth this far above, or this little below, covers the skin
        const float MostPush = .06f, Facing = .3f, PointMost = .01f;

        readonly bool[] over; readonly float[] already, gap; // already: how far it stood out of the cloth at rest; gap: a cloth point's height over the skin at rest, Clear at most
        //                         // by sheet point, on top of this cloth at rest
        readonly int[] tri; readonly sbyte[] outward; // cloth faces (three points each), and which way is out of the body
        int[] point, sa, sb, sc; float[] su, sv; sbyte[] sideSkin; // cloth point -> the skin face it lies on at rest
        readonly Sheet sheet; readonly Vector3[] restSkin, restNormal, restFace; // rest: by sheet point, by face corner
        internal int Faces3 { get { return outward.Length; } }
#if TESTVER
        internal int Rows { get { return over.Length; } } internal int Points { get { return point.Length; } }
#endif

        // The skin as one sheet: rows at the same place (a seam) are one point, and how deep a point is pushed
        // in changes only gradually to its neighbours, so a push never tears or folds it.
        internal sealed partial class Sheet
        {
            const float Same = 3e-5f; internal static float Slope = .7f; internal static int Even = 8;
            internal readonly int[] Rows, PointOf, Head; internal readonly int[] Start, Next; internal readonly float[] Way; readonly float[] most; // most: by the way to skin that stays
            internal readonly float[] Depth; internal readonly Vector3[] Skin; internal Vector3[] Normal; internal readonly int[] Triangles; readonly int[] pointOfRow;
            internal Sheet(Vector3[] skin, int[] tri, bool[] may)
            {
                pointOfRow = new int[skin.Length]; for (int i = 0; i < skin.Length; i++) pointOfRow[i] = -1;
                List<int> rows = new List<int>(), at = new List<int>(), head = new List<int>(), faces = new List<int>(); Dictionary<long, List<int>> cells = new Dictionary<long, List<int>>(); const float cell = 1e-3f;
                for (int t = 0; t + 2 < tri.Length; t += 3)
                {
                    if (!may[tri[t]] && !may[tri[t + 1]] && !may[tri[t + 2]]) continue;
                    for (int k = 0; k < 3; k++)
                    {
                        int r = tri[t + k]; faces.Add(r); if (pointOfRow[r] >= 0) continue; Vector3 p = skin[r]; int found = -1;
                        int x = (int)Math.Floor(p.x / cell), y = (int)Math.Floor(p.y / cell), z = (int)Math.Floor(p.z / cell); List<int> l;
                        for (int a = -1; a <= 1 && found < 0; a++) for (int b = -1; b <= 1 && found < 0; b++) for (int c = -1; c <= 1 && found < 0; c++)
                            if (cells.TryGetValue(Faces.Key(x + a, y + b, z + c), out l)) foreach (int q in l) if ((skin[head[q]] - p).sqrMagnitude < Same * Same) { found = q; break; }
                        if (found < 0) { found = head.Count; head.Add(r); long key = Faces.Key(x, y, z); if (!cells.TryGetValue(key, out l)) cells.Add(key, l = new List<int>()); l.Add(found); }
                        pointOfRow[r] = found; rows.Add(r); at.Add(found);
                    }
                }
                Rows = rows.ToArray(); PointOf = at.ToArray(); Head = head.ToArray(); int n = Head.Length; Triangles = new int[faces.Count]; for (int i = 0; i < Triangles.Length; i++) Triangles[i] = pointOfRow[faces[i]];
                HashSet<int>[] next = new HashSet<int>[n]; for (int i = 0; i < n; i++) next[i] = new HashSet<int>();
                for (int t = 0; t < Triangles.Length; t += 3) for (int k = 0; k < 3; k++) { int a = Triangles[t + k], b = Triangles[t + (k + 1) % 3]; if (a != b) { next[a].Add(b); next[b].Add(a); } }
                List<int> all = new List<int>(); List<float> way = new List<float>(); Start = new int[n + 1];
                for (int i = 0; i < n; i++) { foreach (int j in next[i]) { all.Add(j); way.Add((skin[Head[i]] - skin[Head[j]]).magnitude * Slope); } Start[i + 1] = all.Count; }
                Next = all.ToArray(); Way = way.ToArray(); Depth = new float[n]; Skin = new Vector3[n]; Normal = new Vector3[n]; other = new Vector3[n]; queue = new int[n]; queued = new bool[n]; most = new float[n];
                for (int i = 0; i < n; i++) most[i] = MostPush; for (int i = 0; i < Rows.Length; i++) if (!may[Rows[i]]) most[PointOf[i]] = 0f;
                for (bool more = true; more;) { more = false; for (int i = 0; i < n; i++) for (int k = Start[i]; k < Start[i + 1]; k++) if (most[i] > most[Next[k]] + Way[k] * 1.5f + 1e-7f) { most[i] = most[Next[k]] + Way[k] * 1.5f; more = true; } }
            }
            // The skin now: world positions and normals by row.
            internal void Set(Vector3[] skin, Vector3[] normal)
            {
                Array.Clear(Normal, 0, Normal.Length); Array.Clear(Depth, 0, Depth.Length);
                for (int i = 0; i < Rows.Length; i++) Normal[PointOf[i]] += normal[Rows[i]];
                for (int i = 0; i < Head.Length; i++) { Skin[i] = skin[Head[i]]; Normal[i].Normalize(); }
                // A crumpled skin's normals cross each other: pushed along those, neighbours would pass through each other.
                if (evenBody == null) evenBody = EvenRows; int chunks = C2HostParallel.ChunkCount(Head.Length);
                for (int round = 0; round < Even; round++) { C2HostParallel.For(Head.Length, chunks, evenBody); Vector3[] o = Normal; Normal = other; other = o; }
            }
            Vector3[] other; C2WorkerPool.Body evenBody; int[] queue = new int[0]; bool[] queued;
            void EvenRows(int start, int end, int chunk)
            {
                Vector3[] from = Normal, to = other; int[] at = Start, next = Next;
                for (int i = start; i < end; i++)
                {
                    Vector3 own = from[i]; float x = own.x, y = own.y, z = own.z;
                    for (int k = at[i]; k < at[i + 1]; k++) { int j = next[k]; x += from[j].x; y += from[j].y; z += from[j].z; }
                    float l = x * x + y * y + z * z; if (l > 1e-8f) { l = 1f / Mathf.Sqrt(l); own.x = x * l; own.y = y * l; own.z = z * l; } to[i] = own;
                }
            }
            internal void Need(int i, float d) { if (d > most[i]) d = most[i]; if (d > Depth[i]) Depth[i] = d; }
            // Deepens what lies around a push until it runs out evenly.
            internal void Spread()
            {
                // Outward from the pushed points only (a ring of points still to pass on).
                int n = Depth.Length, read = 0, count = 0; for (int i = 0; i < n; i++) { queued[i] = Depth[i] > 0f; if (queued[i]) queue[count++] = i; }
                if (count == 0) return;
                for (int steps = 0; count > 0 && steps < n * 20; steps++)
                {
                    int i = queue[read]; if (++read == n) read = 0; count--; queued[i] = false; float d = Depth[i];
                    for (int k = Start[i]; k < Start[i + 1]; k++)
                    {
                        int j = Next[k]; float o = d - Way[k]; if (o > most[j]) o = most[j]; if (o <= Depth[j] + 1e-6f) continue;
                        Depth[j] = o; if (!queued[j]) { queued[j] = true; int w = read + count; queue[w >= n ? w - n : w] = j; count++; }
                    }
                }
                for (int round = 0; round < 3; round++) for (int i = 0; i < n; i++) // rounds the foot of the slope
                {
                    int m = Start[i + 1] - Start[i]; if (m == 0) continue; float s = 0f; for (int k = Start[i]; k < Start[i + 1]; k++) s += Depth[Next[k]];
                    if (s == 0f) continue; s = s / m; if (s > most[i]) s = most[i]; if (s > Depth[i]) Depth[i] = s;
                }
            }
            internal Vector3 Push(int i) { return Normal[i] * -Depth[i]; }
        }

        // skin, cloth: world positions with no soft motion. clothOut: the skin's normal near each cloth point (zero: none near). may: skin rows that can move. clothFaces: starts in clothTri.
        internal C2ClothWall(Sheet skinSheet, Vector3[] cloth, int[] clothTri, int[] clothFaces, int[] clothPoints, Vector3[] clothOut)
        {
            List<int> r = new List<int>(), f = new List<int>(); List<Vector2> uv = new List<Vector2>(); List<sbyte> sd = new List<sbyte>();
            sheet = skinSheet; clothFaces = OneSide(cloth, clothTri, clothFaces); Vector3[] skin = sheet.Skin, skinNormal = sheet.Normal; int[] skinTri = sheet.Triangles; // as set, with no soft motion
            restSkin = (Vector3[])skin.Clone(); restNormal = (Vector3[])skinNormal.Clone(); Faces grid = new Faces(cloth, clothTri, clothFaces); bool[] held = new bool[skin.Length];
            int[] parts = new int[skinTri.Length / 3]; for (int t = 0; t < parts.Length; t++) parts[t] = t * 3;
            int face; Vector2 at; float h; bool same;
            foreach (int t in clothFaces)
            {
                int i0 = clothTri[t], i1 = clothTri[t + 1], i2 = clothTri[t + 2]; Vector3 n = Vector3.Cross(cloth[i1] - cloth[i0], cloth[i2] - cloth[i0]), o = clothOut[i0] + clothOut[i1] + clothOut[i2];
                if (o == Vector3.zero || n.sqrMagnitude < 1e-20f) continue;
                r.Add(i0); r.Add(i1); r.Add(i2); sd.Add((sbyte)(Vector3.Dot(n, o) >= 0f ? 1 : -1));
            }
            tri = r.ToArray(); outward = sd.ToArray(); r.Clear(); sd.Clear(); Make(); restFace = new Vector3[tri.Length]; for (int i = 0; i < tri.Length; i++) restFace[i] = cloth[tri[i]];
            for (int i = 0; i < skin.Length; i++) held[i] = grid.Hit(skin[i], skinNormal[i], Inside, Over, out face, out at, out h, out same);
            over = new bool[skin.Length]; already = new float[skin.Length]; Pose(cloth);
            for (int i = 0; i < over.Length; i++) { already[i] = Out(-1, skin[i], skinNormal[i]); over[i] = already[i] > Inside; }
            // Each garment looks only at the skin it covers (with its neighbours): every garment over all of it was most of the time.
            { bool[] look = new bool[skin.Length]; for (int i = 0; i < skin.Length; i++) if (held[i] && !over[i]) { look[i] = true; for (int k = skinSheet.Start[i]; k < skinSheet.Start[i + 1]; k++) look[skinSheet.Next[k]] = true; }
              List<int> l = new List<int>(); for (int i = 0; i < skin.Length; i++) if (look[i] && !over[i]) l.Add(i); covered = l.ToArray(); }

            // Cloth points over a skin face: skin faces are often larger than the cloth's.
            Vector3[] clothNormal = Normals(cloth, clothTri, clothFaces, clothOut); Faces under = new Faces(skin, skinTri, parts); r.Clear(); f.Clear(); uv.Clear(); sd.Clear();
            foreach (int p in clothPoints)
            {
                Vector3 n = clothNormal[p]; if (n == Vector3.zero) continue;
                // Looking inward: the skin is Over below at most, or Inside above.
                bool hit = under.Hit(cloth[p], -n, Inside, Over, out face, out at, out h, out same), other = false;
                if (!hit || same) { other = under.Hit(cloth[p], n, Inside, Over, out face, out at, out h, out same); if (!other || same) continue; }
                int t0 = skinTri[face], t1 = skinTri[face + 1], t2 = skinTri[face + 2]; if (!held[t0] && !held[t1] && !held[t2]) continue;
                r.Add(p); f.Add(face); uv.Add(at); sd.Add(1);
            }
            point = r.ToArray(); Put(skinTri, f, uv, out sa, out sb, out sc, out su, out sv);
            sideSkin = new sbyte[point.Length]; gap = new float[point.Length];
            for (int i = 0; i < point.Length; i++)
            {
                Vector3 fn = Vector3.Cross(skin[sb[i]] - skin[sa[i]], skin[sc[i]] - skin[sa[i]]);
                sideSkin[i] = (sbyte)(Vector3.Dot(fn, skinNormal[sa[i]] + skinNormal[sb[i]] + skinNormal[sc[i]]) >= 0f ? 1 : -1);
                gap[i] = Mathf.Min(Clear, Vector3.Dot(cloth[point[i]] - skin[sa[i]], fn.normalized) * sideSkin[i]);
            }
        }
        static void Put(int[] tri, List<int> f, List<Vector2> uv, out int[] a, out int[] b, out int[] c, out float[] u, out float[] v)
        {
            int n = f.Count; a = new int[n]; b = new int[n]; c = new int[n]; u = new float[n]; v = new float[n];
            for (int i = 0; i < n; i++) { a[i] = tri[f[i]]; b[i] = tri[f[i] + 1]; c[i] = tri[f[i] + 2]; u[i] = uv[i].x; v[i] = uv[i].y; }
        }
        // The cloth's faces as they are now, in a grid.
        const float Grow = .0003f; internal static float Side = .015f; const int MostCells = 60000;
        float ox, oy, oz; int gx, gy, gz; int[] cellStart = new int[1], cellFace = new int[0]; int[] lo, hi; Face[] fc; bool posed;
        struct Face { internal float NX, NY, NZ, D, UX, UY, UZ, UD, VX, VY, VZ, VD; } // plane, and the two edge coordinates as planes
        void Make() { int n = outward.Length; lo = new int[n * 3]; hi = new int[n * 3]; fc = new Face[n]; many = new int[n]; }
        int[] many; readonly int[][] cellsOf = new int[C2HostParallel.MaxChunks][]; Vector3[] poseCloth; C2WorkerPool.Body poseRows; // the cells each face passes through, in face order
        // spread: over several threads (never from inside another such loop); the same grid.
        internal void Pose(Vector3[] cloth, bool spread = false)
        {
            posed = false; float x0 = float.MaxValue, y0 = x0, z0 = x0, x1 = -x0, y1 = x1, z1 = x1; int n = outward.Length;
            for (int i = 0; i < sheet.Skin.Length; i++)
            { Vector3 p = sheet.Skin[i]; if (p.x < x0) x0 = p.x; if (p.x > x1) x1 = p.x; if (p.y < y0) y0 = p.y; if (p.y > y1) y1 = p.y; if (p.z < z0) z0 = p.z; if (p.z > z1) z1 = p.z; }
            if (!(x1 - x0 < 2f && y1 - y0 < 2f && z1 - z0 < 2f)) return;
            ox = x0 - Grow; oy = y0 - Grow; oz = z0 - Grow; gx = (int)((x1 + Grow - ox) / Side) + 1; gy = (int)((y1 + Grow - oy) / Side) + 1; gz = (int)((z1 + Grow - oz) / Side) + 1;
            int cells = gx * gy * gz; if (cells > MostCells) return;
            if (cellStart.Length < cells + 1) cellStart = new int[cells + 1]; else Array.Clear(cellStart, 0, cells + 1);
            if (poseRows == null) poseRows = PoseRows; int chunks = spread ? C2HostParallel.ChunkCount(n) : 1;
            poseCloth = cloth; try { C2HostParallel.For(n, chunks, poseRows); } finally { poseCloth = null; }
            for (int k = 0; k < chunks; k++)
            { int[] list = cellsOf[k]; int end = 0; for (int f = (int)((long)n * k / chunks), last = (int)((long)n * (k + 1) / chunks); f < last; f++) end += many[f]; for (int i = 0; i < end; i++) cellStart[list[i]]++; }
            int sum = 0; for (int c = 0; c <= cells; c++) { int m = cellStart[c]; cellStart[c] = sum; sum += m; }
            if (cellFace.Length < sum) cellFace = new int[sum + sum / 4];
            for (int k = 0; k < chunks; k++)
            { int[] list = cellsOf[k]; int i = 0; for (int f = (int)((long)n * k / chunks), last = (int)((long)n * (k + 1) / chunks); f < last; f++) for (int end = i + many[f]; i < end; i++) cellFace[cellStart[list[i]]++] = f; }
            for (int c = cells; c > 0; c--) cellStart[c] = cellStart[c - 1]; cellStart[0] = 0; posed = true;
        }
        void PoseRows(int start, int end, int chunk)
        {
            Vector3[] cloth = poseCloth; int[] list = cellsOf[chunk]; int used = 0; if (list == null) cellsOf[chunk] = list = new int[4096]; float half = Side * .5f + Grow;
            for (int f = start; f < end; f++)
            {
                int q = f * 3, a = tri[q], b = tri[q + 1], c = tri[q + 2]; many[f] = 0;
                float ax = cloth[a].x, ay = cloth[a].y, az = cloth[a].z, bx = cloth[b].x, by = cloth[b].y, bz = cloth[b].z, cx = cloth[c].x, cy = cloth[c].y, cz = cloth[c].z;
                float e1x = bx - ax, e1y = by - ay, e1z = bz - az, e2x = cx - ax, e2y = cy - ay, e2z = cz - az;
                float nx = e1y * e2z - e1z * e2y, ny = e1z * e2x - e1x * e2z, nz = e1x * e2y - e1y * e2x, l = nx * nx + ny * ny + nz * nz;
                if (!(l > 1e-20f)) { lo[q] = 1; hi[q] = 0; continue; }
                Span1(ax, bx, cx, ox, gx, out lo[q], out hi[q]); Span1(ay, by, cy, oy, gy, out lo[q + 1], out hi[q + 1]); Span1(az, bz, cz, oz, gz, out lo[q + 2], out hi[q + 2]);
                int x0 = lo[q], x1 = hi[q], y0 = lo[q + 1], y1 = hi[q + 1], z0 = lo[q + 2], z1 = hi[q + 2]; if (x0 > x1 || y0 > y1 || z0 > z1) continue; // off the grid: no point looks at it
                float k = outward[f] / (float)Math.Sqrt(l), NX = nx * k, NY = ny * k, NZ = nz * k, D = NX * ax + NY * ay + NZ * az; fc[f].NX = NX; fc[f].NY = NY; fc[f].NZ = NZ; fc[f].D = D; k = 1f / l;
                float ux = (e2y * nz - e2z * ny) * k, uy = (e2z * nx - e2x * nz) * k, uz = (e2x * ny - e2y * nx) * k; fc[f].UX = ux; fc[f].UY = uy; fc[f].UZ = uz; fc[f].UD = ux * ax + uy * ay + uz * az;
                ux = (ny * e1z - nz * e1y) * k; uy = (nz * e1x - nx * e1z) * k; uz = (nx * e1y - ny * e1x) * k; fc[f].VX = ux; fc[f].VY = uy; fc[f].VZ = uz; fc[f].VD = ux * ax + uy * ay + uz * az;
                // The cells it passes through (its plane within half a cell's diagonal).
                int room = used + (x1 - x0 + 1) * (y1 - y0 + 1) * (z1 - z0 + 1); if (room > list.Length) { Array.Resize(ref list, room * 2); cellsOf[chunk] = list; }
                float reach = ((NX < 0f ? -NX : NX) + (NY < 0f ? -NY : NY) + (NZ < 0f ? -NZ : NZ)) * half; int first = used;
                for (int z = z0; z <= z1; z++) for (int y = y0; y <= y1; y++)
                {
                    float d = (oy + (y + .5f) * Side) * NY + (oz + (z + .5f) * Side) * NZ - D;
                    for (int x = x0; x <= x1; x++) { float e = d + (ox + (x + .5f) * Side) * NX; if (e <= reach && e >= -reach) list[used++] = (z * gy + y) * gx + x; }
                }
                many[f] = used - first;
            }
        }
        static void Span1(float a, float b, float c, float o, int cells, out int lo, out int hi)
        {
            float l = a < b ? a : b, h = a < b ? b : a; if (c < l) l = c; if (c > h) h = c; l = (l - Grow - o) / Side; h = (h + Grow - o) / Side;
            if (h < 0f || l >= cells) { lo = 1; hi = 0; return; } lo = l < 0f ? 0 : (int)l; hi = h >= cells ? cells - 1 : (int)h;
        }
        static bool Clip(float p, float d, float size, ref float from, ref float to)
        {
            if (d > -1e-9f && d < 1e-9f) return p >= 0f && p <= size;
            float a = -p / d, b = (size - p) / d; if (a > b) { float t = a; a = b; b = t; }
            if (a > from) from = a; if (b < to) to = b; return from <= to;
        }
        // How far behind p (against its normal n) it left the cloth; 0 when it has not.
        // i: the sheet point, whose cloth must have lain outside it at rest (-1: any).
        float Out(int i, Vector3 p, Vector3 n)
        {
            if (!posed) return 0f; float look = MostPush; float best = look, dx = -n.x, dy = -n.y, dz = -n.z, px = p.x - ox, py = p.y - oy, pz = p.z - oz, from = 0f, to = look; bool hit = false;
            float wx = p.x, wy = p.y, wz = p.z, nx = n.x, ny = n.y, nz = n.z; Face[] faces = fc; int[] start = cellStart, list = cellFace;
            if (!Clip(px, dx, gx * Side, ref from, ref to) || !Clip(py, dy, gy * Side, ref from, ref to) || !Clip(pz, dz, gz * Side, ref from, ref to)) return 0f;
            int x = Math.Min(gx - 1, Math.Max(0, (int)((px + dx * from) / Side))), y = Math.Min(gy - 1, Math.Max(0, (int)((py + dy * from) / Side))), z = Math.Min(gz - 1, Math.Max(0, (int)((pz + dz * from) / Side)));
            float stepX = dx != 0f ? Side / Math.Abs(dx) : 1e9f, stepY = dy != 0f ? Side / Math.Abs(dy) : 1e9f, stepZ = dz != 0f ? Side / Math.Abs(dz) : 1e9f;
            float nextX = dx > 0f ? ((x + 1) * Side - px) / dx : dx < 0f ? (x * Side - px) / dx : 1e9f, nextY = dy > 0f ? ((y + 1) * Side - py) / dy : dy < 0f ? (y * Side - py) / dy : 1e9f, nextZ = dz > 0f ? ((z + 1) * Side - pz) / dz : dz < 0f ? (z * Side - pz) / dz : 1e9f;
            while (true)
            {
                int c = (z * gy + y) * gx + x;
                for (int k = start[c], last = start[c + 1]; k < last; k++)
                {
                    int f = list[k]; float NX = faces[f].NX, NY = faces[f].NY, NZ = faces[f].NZ, above = wx * NX + wy * NY + wz * NZ - faces[f].D; if (above <= 0f || above >= best) continue;
                    float cos = nx * NX + ny * NY + nz * NZ; if (cos < Facing || above >= best * cos) continue; float d = above / cos, hx = wx - nx * d, hy = wy - ny * d, hz = wz - nz * d;
                    float u = hx * faces[f].UX + hy * faces[f].UY + hz * faces[f].UZ - faces[f].UD; if (u < -1e-3f) continue; float v = hx * faces[f].VX + hy * faces[f].VY + hz * faces[f].VZ - faces[f].VD; if (v < -1e-3f || u + v > 1.001f) continue;
                    if (i >= 0)
                    {   // it must have lain outside this point at rest
                        int q = f * 3; float w = 1f - u - v;
                        if ((restFace[q].x * w + restFace[q + 1].x * u + restFace[q + 2].x * v - restSkin[i].x) * restNormal[i].x + (restFace[q].y * w + restFace[q + 1].y * u + restFace[q + 2].y * v - restSkin[i].y) * restNormal[i].y +
                            (restFace[q].z * w + restFace[q + 1].z * u + restFace[q + 2].z * v - restSkin[i].z) * restNormal[i].z < -Inside) continue;
                    }
                    best = d; hit = true;
                }
                float at;
                if (nextX <= nextY && nextX <= nextZ) { at = nextX; nextX += stepX; x += dx > 0f ? 1 : -1; if (x < 0 || x >= gx) break; }
                else if (nextY <= nextZ) { at = nextY; nextY += stepY; y += dy > 0f ? 1 : -1; if (y < 0 || y >= gy) break; }
                else { at = nextZ; nextZ += stepZ; z += dz > 0f ? 1 : -1; if (z < 0 || z >= gz) break; }
                if (at > best || at > to) break;
            }
            return hit ? best : 0f;
        }

        C2WorkerPool.Body rows; int[] covered;
#if TESTVER
        internal int Covered { get { return covered.Length; } }
#endif
        void HoldRows(int start, int end, int chunk)
        {
            for (int c = start; c < end; c++)
            {
                int i = covered[c]; Vector3 n = sheet.Normal[i], p = sheet.Skin[i]; float at = Clear - sheet.Depth[i]; p.x += n.x * at; p.y += n.y * at; p.z += n.z * at;
                float d = Out(i, p, n); if (already[i] > 0f) d -= already[i] + Clear; if (d > 0f) sheet.Need(i, sheet.Depth[i] + d);
            }
        }
        // After Sheet.Set and Pose: how deep the skin has to go to lie under this cloth as it is shown now.
        internal void Hold(Vector3[] cloth)
        {
            if (!posed) return; if (rows == null) rows = HoldRows;
            C2HostParallel.For(covered.Length, C2HostParallel.ChunkCount(covered.Length), rows);
            Vector3[] skin = sheet.Skin, normal = sheet.Normal; float[] depth = sheet.Depth;
            for (int i = 0; i < point.Length; i++)
            {
                int ia = sa[i], ib = sb[i], ic = sc[i]; Vector3 A = skin[ia] - normal[ia] * depth[ia], B = skin[ib] - normal[ib] * depth[ib], C = skin[ic] - normal[ic] * depth[ic], p = cloth[point[i]];
                float e1x = B.x - A.x, e1y = B.y - A.y, e1z = B.z - A.z, e2x = C.x - A.x, e2y = C.y - A.y, e2z = C.z - A.z;
                float nx = e1y * e2z - e1z * e2y, ny = e1z * e2x - e1x * e2z, nz = e1x * e2y - e1y * e2x, l2 = nx * nx + ny * ny + nz * nz;
                if (l2 < 1e-20f) continue;
                float s = sideSkin[i] / Mathf.Sqrt(l2), U = su[i], V = sv[i];
                float h = gap[i] - ((p.x - A.x - U * e1x - V * e2x) * nx + (p.y - A.y - U * e1y - V * e2y) * ny + (p.z - A.z - U * e1z - V * e2z) * nz) * s;
                if (!(h > 0f) || h > PointMost) continue;
                sheet.Need(ia, depth[ia] + h); sheet.Need(ib, depth[ib] + h); sheet.Need(ic, depth[ic] + h);
            }
        }

        // The cloth's way out at each point: its faces, all turned the way the skin faces there (double-sided
        // cloth has the same face twice, once each way, and would add up to nothing).
        static Vector3[] Normals(Vector3[] p, int[] tri, int[] faces, Vector3[] way)
        {
            Vector3[] n = new Vector3[p.Length]; Dictionary<Vector3, Vector3> weld = new Dictionary<Vector3, Vector3>();
            foreach (int t in faces)
            {
                int a = tri[t], b = tri[t + 1], c = tri[t + 2]; Vector3 f = Vector3.Cross(p[b] - p[a], p[c] - p[a]); if (Vector3.Dot(f, way[a] + way[b] + way[c]) < 0f) f = -f;
                for (int k = 0; k < 3; k++) { Vector3 s; weld.TryGetValue(p[tri[t + k]], out s); weld[p[tri[t + k]]] = s + f; }
            }
            for (int i = 0; i < p.Length; i++) { Vector3 s; if (weld.TryGetValue(p[i], out s)) n[i] = s.normalized; }
            return n;
        }
        // Each face once: the other side of double-sided cloth is the same wall.
        static int[] OneSide(Vector3[] p, int[] tri, int[] faces)
        {
            Dictionary<Vector3, int> place = new Dictionary<Vector3, int>(); HashSet<long> seen = new HashSet<long>(); List<int> kept = new List<int>(); int[] q = new int[3];
            foreach (int t in faces)
            {
                for (int k = 0; k < 3; k++) if (!place.TryGetValue(p[tri[t + k]], out q[k])) { q[k] = place.Count; place.Add(p[tri[t + k]], q[k]); }
                Array.Sort(q); if (seen.Add(((long)q[0] << 42) | ((long)q[1] << 21) | (long)(uint)q[2])) kept.Add(t);
            }
            return kept.ToArray();
        }

        // Faces in a grid, for the one search when cloth is tied.
        internal sealed class Faces
        {
            const float Cell = .012f; readonly Dictionary<long, List<int>> cells = new Dictionary<long, List<int>>(); readonly Vector3[] p; readonly int[] tri;
            internal static long Key(int x, int y, int z) { return ((long)(uint)(x & 0x1FFFFF) << 42) | ((long)(uint)(y & 0x1FFFFF) << 21) | (long)(uint)(z & 0x1FFFFF); }
            static int At(float x) { return (int)Math.Floor(x / Cell); }
            internal Faces(Vector3[] p, int[] tri, int[] faces)
            {
                this.p = p; this.tri = tri;
                foreach (int t in faces)
                {
                    Vector3 lo = Vector3.Min(p[tri[t]], Vector3.Min(p[tri[t + 1]], p[tri[t + 2]])), hi = Vector3.Max(p[tri[t]], Vector3.Max(p[tri[t + 1]], p[tri[t + 2]]));
                    if (!((hi - lo).sqrMagnitude < .04f)) continue;
                    for (int x = At(lo.x); x <= At(hi.x); x++) for (int y = At(lo.y); y <= At(hi.y); y++) for (int z = At(lo.z); z <= At(hi.z); z++)
                    { List<int> l; long k = Key(x, y, z); if (!cells.TryGetValue(k, out l)) cells.Add(k, l = new List<int>()); l.Add(t); }
                }
            }
            // The first face along n from behind o to over in front (h: how far). same: it faces the way n goes.
            internal bool Hit(Vector3 o, Vector3 n, float behind, float over, out int face, out Vector2 at, out float h, out bool same)
            {
                face = -1; at = Vector2.zero; h = float.MaxValue; same = false; float m = n.magnitude; if (!(m > 1e-8f)) return false; n /= m;
                long last = long.MinValue;
                for (float s = -behind; s <= over + Cell * .25f; s += Cell * .25f)
                {
                    if (face >= 0 && h < s - Cell * .25f) break;
                    Vector3 q = o + n * s; long k = Key(At(q.x), At(q.y), At(q.z)); if (k == last) continue; last = k; List<int> l; if (!cells.TryGetValue(k, out l)) continue;
                    for (int i = 0; i < l.Count; i++)
                    {
                        int t = l[i]; Vector3 A = p[tri[t]], e1 = p[tri[t + 1]] - A, e2 = p[tri[t + 2]] - A, pv = Vector3.Cross(n, e2); float det = Vector3.Dot(e1, pv), area = Vector3.Cross(e1, e2).magnitude;
                        if (Math.Abs(det) < .2f * area || area < 1e-12f) continue; // edge on
                        Vector3 tv = o - A, qv = Vector3.Cross(tv, e1); float U = Vector3.Dot(tv, pv) / det, V = Vector3.Dot(n, qv) / det, d = Vector3.Dot(e2, qv) / det;
                        if (U < -1e-4f || V < -1e-4f || U + V > 1.0001f || d < -behind || d > over || d >= h) continue;
                        h = d; face = t; at = new Vector2(U, V); same = det < 0f;
                    }
                }
                return face >= 0;
            }
        }

        // How tight cloth spans: what it copies from dents narrower than about Span is evened out, inward only
        // (it can be pulled in between two fingers, never pushed out through one). Wider shapes it just follows.
        internal static float Span = .012f, Slack = .001f, MostPull = .006f;
        // Only edges up to Reach count: a long one is a panel that spans from one shape to another already.
        internal const float Reach = .018f;
        // in: each point's way out along its normal, as it follows the skin. out: how far it is pulled in (>= 0).
        internal static void Tighten(float[] way, int[] start, int[] next, float edge, float[] work, float[] pull)
        {
            int n = way.Length; float r = Span / Mathf.Max(edge, .001f), mix = 4f * r * r / (1f + 4f * r * r); int rounds = Mathf.Clamp((int)(2f * r * r) + 3, 4, 20);
            Array.Copy(way, work, n);
            for (int k = 0; k < rounds; k++)
                for (int q = 0; q < n; q++)
                {
                    int i = (k & 1) == 0 ? q : n - 1 - q, m = start[i + 1] - start[i]; if (m == 0) continue; float s = 0f;
                    for (int j = start[i]; j < start[i + 1]; j++) s += work[next[j]];
                    float t = way[i] + (s / m - way[i]) * mix; work[i] = t < way[i] ? t : way[i];
                }
            for (int i = 0; i < n; i++) { float d = way[i] - work[i]; d = d * d / (d + Slack + 1e-9f); pull[i] = d * MostPull / (d + MostPull); } // a little is let go
        }
    }
}
