using System;
using Mono.Simd;
using UnityEngine;

namespace StudioSoftBody
{
    // The wall's work in every frame with the processor's vector instructions (see C2ClothPass): the same as Sheet.Set,
    // Pose, Hold and Sheet.Spread, a few times faster (tests/wall.sh). Rows of four floats: x, y, z and one more.
    internal sealed unsafe partial class C2ClothWall
    {
        static void Swap(Vector4f* r)
        {
            Vector4f l0 = r[0].InterleaveLow(r[2]), l1 = r[1].InterleaveLow(r[3]), h0 = r[0].InterleaveHigh(r[2]), h1 = r[1].InterleaveHigh(r[3]);
            r[0] = l0.InterleaveLow(l1); r[1] = l0.InterleaveHigh(l1); r[2] = h0.InterleaveLow(h1); r[3] = h0.InterleaveHigh(h1);
        }

        internal sealed partial class Sheet
        {
            internal float[] Skin4, Normal4, Inner4; float[] other4; bool[] beside; // Inner: the skin as deep as it has to go so far
            // The skin now, from its pose: how it moved and its normals, both in the mesh's space.
            internal void SetFast(Vector3[] world, Vector3[] axisX, Vector3[] axisY, Vector3[] axisZ, Vector3[] delta, Vector3[] normals)
            {
                int n = Head.Length, count = Rows.Length, last = world.Length - 1; if (Skin4 == null) { Skin4 = new float[n * 4]; Normal4 = new float[n * 4]; Inner4 = new float[n * 4]; other4 = new float[n * 4]; beside = new bool[n]; }
                Array.Clear(Normal4, 0, Normal4.Length); Array.Clear(Depth, 0, n); float* r = stackalloc float[4 * 4]; Vector4f* c = (Vector4f*)r; Vector4f zero = new Vector4f(0f), one = new Vector4f(1f), huge = new Vector4f(1e20f), least = new Vector4f(1e-16f), small = new Vector4f(1e-8f);
                fixed (int* rows = Rows, pointOf = PointOf, head = Head, start = Start, next = Next) fixed (Vector3* w0 = world, x0 = axisX, y0 = axisY, z0 = axisZ, d0 = delta, n0 = normals) fixed (float* skin = Skin4, normal = Normal4, inner = Inner4, other = other4)
                {
                    for (int i = 0; i < count; i += 4)
                    {
                        int some = Math.Min(4, count - i);
                        for (int k = 0; k < 4; k++)
                        {
                            if (k >= some) { c[k] = zero; continue; } int v = rows[i + k], p = pointOf[i + k]; Vector4f x, y, z, d, m, w; if (v < last) { x = *(Vector4f*)(x0 + v); y = *(Vector4f*)(y0 + v); z = *(Vector4f*)(z0 + v); m = *(Vector4f*)(n0 + v); }
                            else { x = new Vector4f(x0[v].x, x0[v].y, x0[v].z, 0f); y = new Vector4f(y0[v].x, y0[v].y, y0[v].z, 0f); z = new Vector4f(z0[v].x, z0[v].y, z0[v].z, 0f); m = new Vector4f(n0[v].x, n0[v].y, n0[v].z, 0f); }
                            Vector4f l = m.InterleaveLow(m), h = m.InterleaveHigh(m); c[k] = x * l.InterleaveLow(l) + y * l.InterleaveHigh(l) + z * h.InterleaveLow(h); if (head[p] != v) continue;
                            if (v < last) { d = *(Vector4f*)(d0 + v); w = *(Vector4f*)(w0 + v); } else { d = new Vector4f(d0[v].x, d0[v].y, d0[v].z, 0f); w = new Vector4f(w0[v].x, w0[v].y, w0[v].z, 0f); }
                            l = d.InterleaveLow(d); h = d.InterleaveHigh(d); ((Vector4f*)skin)[p] = ((Vector4f*)inner)[p] = w + x * l.InterleaveLow(l) + y * l.InterleaveHigh(l) + z * h.InterleaveLow(h);
                        }
                        Swap(c); Vector4f size = c[0] * c[0] + c[1] * c[1] + c[2] * c[2], part = ((size - least) * huge).Max(zero).Min(one) / size.Max(least).Sqrt(); c[0] *= part; c[1] *= part; c[2] *= part; c[3] = zero; Swap(c);
                        for (int k = 0; k < some; k++) ((Vector4f*)normal)[pointOf[i + k]] += c[k];
                    }
                    // Round 0 only gives them their length; the others even them out, as in Set.
                    Vector4f* from = (Vector4f*)normal, to = (Vector4f*)other;
                    for (int round = 0; round <= Even; round++)
                    {
                        for (int i = 0; i < n; i += 4)
                        {
                            int some = Math.Min(4, n - i);
                            for (int k = 0; k < 4; k++) { if (k >= some) { c[k] = zero; continue; } Vector4f sum = from[i + k]; if (round > 0) for (int* j = next + start[i + k], end = next + start[i + k + 1]; j < end; j++) sum += from[*j]; c[k] = sum; }
                            Swap(c); Vector4f size = c[0] * c[0] + c[1] * c[1] + c[2] * c[2], has = ((size - small) * huge).Max(zero).Min(one), part = has / size.Max(small).Sqrt(); c[0] *= part; c[1] *= part; c[2] *= part; c[3] = zero; Swap(c); *(Vector4f*)(r) = c[0];
                            if (some == 4 && has.X + has.Y + has.Z + has.W == 4f) { to[i] = c[0]; to[i + 1] = c[1]; to[i + 2] = c[2]; to[i + 3] = c[3]; continue; }
                            for (int k = 0; k < some; k++) { bool good = (k == 0 ? has.X : k == 1 ? has.Y : k == 2 ? has.Z : has.W) > 0f; to[i + k] = good ? c[k] : from[i + k]; }
                        }
                        Vector4f* t = from; from = to; to = t;
                    }
                    if (from != (Vector4f*)normal) for (int i = 0; i < n; i++) ((Vector4f*)normal)[i] = from[i];
                }
            }
            void NeedFast(int i, float d, float* inner, float* skin, float* normal)
            {
                if (d > most[i]) d = most[i]; if (!(d > Depth[i])) return; Depth[i] = d; float* a = inner + i * 4, p = skin + i * 4, n = normal + i * 4; a[0] = p[0] - n[0] * d; a[1] = p[1] - n[1] * d; a[2] = p[2] - n[2] * d;
            }
            internal void NeedFast(int i, float d) { fixed (float* inner = Inner4, skin = Skin4, normal = Normal4) NeedFast(i, d, inner, skin, normal); }
            // As Spread, but what lies nowhere near a push is not looked at again.
            internal void SpreadFast()
            {
                int n = Depth.Length, read = 0, count = 0;
                fixed (float* depth = Depth, way = Way, top = most) fixed (int* start = Start, next = Next, ring = queue) fixed (bool* waits = queued, near = beside)
                {
                    for (int i = 0; i < n; i++) { near[i] = false; waits[i] = depth[i] > 0f; if (waits[i]) ring[count++] = i; } if (count == 0) return;
                    for (int steps = 0; count > 0 && steps < n * 20; steps++)
                    {
                        int i = ring[read]; if (++read == n) read = 0; count--; waits[i] = false; float d = depth[i];
                        for (int k = start[i], end = start[i + 1]; k < end; k++)
                        {
                            int j = next[k]; near[j] = true; float o = d - way[k]; if (o > top[j]) o = top[j]; if (o <= depth[j] + 1e-6f) continue;
                            depth[j] = o; if (!waits[j]) { waits[j] = true; int w = read + count; ring[w >= n ? w - n : w] = j; count++; }
                        }
                    }
                    for (int round = 0; round < 3; round++) for (int i = 0; i < n; i++) // rounds the foot of the slope
                    {
                        if (!near[i]) continue; int from = start[i], end = start[i + 1]; float s = 0f; for (int k = from; k < end; k++) s += depth[next[k]]; if (s == 0f) continue;
                        s /= end - from; if (s > top[i]) s = top[i]; if (!(s > depth[i])) continue; if (depth[i] == 0f) for (int k = from; k < end; k++) near[next[k]] = true; depth[i] = s;
                    }
                }
            }

            // Where each row goes in the mesh's space at rest (InverseDisplacement of its push). False: nowhere.
            internal bool BackFast(Vector3[] axisX, Vector3[] axisY, Vector3[] axisZ, Vector3[] push)
            {
                bool any = false; int count = Rows.Length, last = push.Length - 1, some = 0; float* r = stackalloc float[4 * 16]; Vector4f* c = (Vector4f*)r; int* row = stackalloc int[4]; Vector4f zero = new Vector4f(0f), one = new Vector4f(1f), little = new Vector4f(4e-12f), least = new Vector4f(1e-30f), huge = new Vector4f(1e30f);
                fixed (int* rows = Rows, pointOf = PointOf) fixed (float* normal = Normal4, depth = Depth) fixed (Vector3* x0 = axisX, y0 = axisY, z0 = axisZ, to = push)
                    for (int i = 0; i <= count; i++)
                    {
                        if (i < count)
                        {
                            int v = rows[i], p = pointOf[i]; if (!(depth[p] > 0f)) { to[v].x = 0f; to[v].y = 0f; to[v].z = 0f; continue; }
                            float d = -depth[p]; row[some] = v; float* n = normal + p * 4; c[12 + some] = new Vector4f(n[0] * d, n[1] * d, n[2] * d, 0f);
                            if (v < last) { c[some] = *(Vector4f*)(x0 + v); c[4 + some] = *(Vector4f*)(y0 + v); c[8 + some] = *(Vector4f*)(z0 + v); }
                            else { c[some] = new Vector4f(x0[v].x, x0[v].y, x0[v].z, 0f); c[4 + some] = new Vector4f(y0[v].x, y0[v].y, y0[v].z, 0f); c[8 + some] = new Vector4f(z0[v].x, z0[v].y, z0[v].z, 0f); }
                            if (++some < 4) continue;
                        }
                        if (some == 0) break; for (int k = some; k < 4; k++) { c[k] = c[4 + k] = c[8 + k] = c[12 + k] = zero; }
                        Swap(c); Swap(c + 4); Swap(c + 8); Swap(c + 12); Vector4f xx = c[0], xy = c[1], xz = c[2], yx = c[4], yy = c[5], yz = c[6], zx = c[8], zy = c[9], zz = c[10], wx = c[12], wy = c[13], wz = c[14];
                        Vector4f cx = yy * zz - yz * zy, cy = yz * zx - yx * zz, cz = yx * zy - yy * zx, det = xx * cx + xy * cy + xz * cz;
                        Vector4f room = det * det - (xx * xx + xy * xy + xz * xz) * (yx * yx + yy * yy + yz * yz) * (zx * zx + zy * zy + zz * zz) * little, good = (room * huge).Max(zero).Min(one), over = det / (det * det).Max(least) * good;
                        c[0] = (wx * cx + wy * cy + wz * cz) * over; c[1] = (wx * (zy * xz - zz * xy) + wy * (zz * xx - zx * xz) + wz * (zx * xy - zy * xx)) * over; c[2] = (wx * (xy * yz - xz * yy) + wy * (xz * yx - xx * yz) + wz * (xx * yy - xy * yx)) * over; c[3] = zero; Swap(c);
                        for (int k = 0; k < some; k++) { float* from = r + k * 4; Vector3* v = to + row[k]; *(long*)v = *(long*)from; v->z = from[2]; any |= from[0] != 0f || from[1] != 0f || from[2] != 0f; } some = 0;
                    }
                return any;
            }
        }

        float[] plane; // of each face, as Face
        // cloth: rows of four floats by vertex.
        internal void PoseFast(float[] cloth)
        {
            posed = false; int n = outward.Length, points = sheet.Head.Length; if (plane == null) { plane = new float[n * 12]; if (cellsOf[0] == null) cellsOf[0] = new int[4096]; }
            float* r = stackalloc float[4 * 20]; Vector4f* c = (Vector4f*)r; Vector4f zero = new Vector4f(0f), one = new Vector4f(1f), tiny = new Vector4f(1e-20f), huge = new Vector4f(1e30f), side = new Vector4f(1f / Side), grow = new Vector4f(Grow);
            fixed (float* skin = sheet.Skin4, cloth0 = cloth, plane0 = plane) fixed (int* tri0 = tri) fixed (sbyte* out0 = outward)
            {
                Vector4f lo4 = ((Vector4f*)skin)[0], hi4 = lo4; for (int i = 1; i < points; i++) { Vector4f p = ((Vector4f*)skin)[i]; lo4 = lo4.Min(p); hi4 = hi4.Max(p); }
                float x0 = lo4.X, y0 = lo4.Y, z0 = lo4.Z, x1 = hi4.X, y1 = hi4.Y, z1 = hi4.Z; if (!(x1 - x0 < 2f && y1 - y0 < 2f && z1 - z0 < 2f)) return;
                ox = x0 - Grow; oy = y0 - Grow; oz = z0 - Grow; gx = (int)((x1 + Grow - ox) / Side) + 1; gy = (int)((y1 + Grow - oy) / Side) + 1; gz = (int)((z1 + Grow - oz) / Side) + 1;
                int cells = gx * gy * gz; if (cells > MostCells) return; if (cellStart.Length < cells + 1) cellStart = new int[cells + 1]; else Array.Clear(cellStart, 0, cells + 1);
                int[] list = cellsOf[0]; int used = 0; float half = Side * .5f + Grow; Vector4f corner = new Vector4f(ox, oy, oz, 0f);
                for (int f = 0; f < n; f += 4)
                {
                    int some = Math.Min(4, n - f);
                    for (int k = 0; k < 4; k++)
                    {
                        int* t = tri0 + (f + (k < some ? k : 0)) * 3; Vector4f a = ((Vector4f*)cloth0)[t[0]], b = ((Vector4f*)cloth0)[t[1]], e = ((Vector4f*)cloth0)[t[2]]; c[k] = a; c[4 + k] = b - a; c[8 + k] = e - a;
                        c[12 + k] = (a.Min(b).Min(e) - grow - corner) * side; c[16 + k] = (a.Max(b).Max(e) + grow - corner) * side;
                    }
                    Swap(c); Swap(c + 4); Swap(c + 8); Vector4f ax = c[0], ay = c[1], az = c[2], e1x = c[4], e1y = c[5], e1z = c[6], e2x = c[8], e2y = c[9], e2z = c[10];
                    Vector4f nx = e1y * e2z - e1z * e2y, ny = e1z * e2x - e1x * e2z, nz = e1x * e2y - e1y * e2x, l = nx * nx + ny * ny + nz * nz, over1 = one / l.Max(tiny), turn = new Vector4f(out0[f], out0[some > 1 ? f + 1 : f], out0[some > 2 ? f + 2 : f], out0[some > 3 ? f + 3 : f]) * over1.Sqrt();
                    Vector4f good = ((l - tiny) * huge).Max(zero).Min(one), x = nx * turn, y = ny * turn, z = nz * turn; c[0] = x; c[1] = y; c[2] = z; c[3] = x * ax + y * ay + z * az;
                    x = (e2y * nz - e2z * ny) * over1; y = (e2z * nx - e2x * nz) * over1; z = (e2x * ny - e2y * nx) * over1; c[4] = x; c[5] = y; c[6] = z; c[7] = x * ax + y * ay + z * az;
                    x = (ny * e1z - nz * e1y) * over1; y = (nz * e1x - nx * e1z) * over1; z = (nx * e1y - ny * e1x) * over1; c[8] = x; c[9] = y; c[10] = z; c[11] = x * ax + y * ay + z * az; Swap(c); Swap(c + 4); Swap(c + 8);
                    for (int k = 0; k < some; k++)
                    {
                        many[f + k] = 0; float* lo = r + (12 + k) * 4, hi = r + (16 + k) * 4; if (hi[0] < 0f || hi[1] < 0f || hi[2] < 0f || lo[0] >= gx || lo[1] >= gy || lo[2] >= gz || !((k == 0 ? good.X : k == 1 ? good.Y : k == 2 ? good.Z : good.W) > 0f)) continue; // off the grid: no point looks at it
                        int fx = lo[0] < 0f ? 0 : (int)lo[0], fy = lo[1] < 0f ? 0 : (int)lo[1], fz = lo[2] < 0f ? 0 : (int)lo[2], tx = hi[0] >= gx ? gx - 1 : (int)hi[0], ty = hi[1] >= gy ? gy - 1 : (int)hi[1], tz = hi[2] >= gz ? gz - 1 : (int)hi[2];
                        Vector4f* to = (Vector4f*)(plane0 + (f + k) * 12); to[0] = c[k]; to[1] = c[4 + k]; to[2] = c[8 + k]; float NX = r[k * 4], NY = r[k * 4 + 1], NZ = r[k * 4 + 2], D = r[k * 4 + 3];
                        int room = used + (tx - fx + 1) * (ty - fy + 1) * (tz - fz + 1); if (room > list.Length) { Array.Resize(ref list, room * 2); cellsOf[0] = list; } int first = used;
                        if (fx == tx && fy == ty && fz == tz) list[used++] = (fz * gy + fy) * gx + fx;
                        else
                        {   // the cells it passes through (its plane within half a cell's diagonal)
                            float reach = ((NX < 0f ? -NX : NX) + (NY < 0f ? -NY : NY) + (NZ < 0f ? -NZ : NZ)) * half;
                            for (int cz = fz; cz <= tz; cz++) for (int cy = fy; cy <= ty; cy++)
                            {
                                float d = (oy + (cy + .5f) * Side) * NY + (oz + (cz + .5f) * Side) * NZ - D;
                                for (int cx = fx; cx <= tx; cx++) { float e = d + (ox + (cx + .5f) * Side) * NX; if (e <= reach && e >= -reach) list[used++] = (cz * gy + cy) * gx + cx; }
                            }
                        }
                        many[f + k] = used - first;
                    }
                }
                if (cellFace.Length < used) cellFace = new int[used + used / 4 + 4];
                fixed (int* start = cellStart, at = list, faces = cellFace, many0 = many)
                {
                    for (int i = 0; i < used; i++) start[at[i]]++; int sum = 0; for (int i = 0; i <= cells; i++) { int m = start[i]; start[i] = sum; sum += m; }
                    for (int f = 0, i = 0; f < n; f++) for (int end = i + many0[f]; i < end; i++) faces[start[at[i]]++] = f;
                    for (int i = cells; i > 0; i--) start[i] = start[i - 1]; start[0] = 0;
                }
            }
            posed = true;
        }

#if TESTVER
        int walked, looked;
        internal void Count(out int rays, out int cells, out int fours)
        {
            walked = looked = 0; float* r = stackalloc float[4 * 16]; fixed (float* skin = sheet.Skin4, normal = sheet.Normal4, plane0 = plane) fixed (int* start = cellStart, list = cellFace)
                foreach (int i in covered) { float* s = skin + i * 4, m = normal + i * 4; OutFast(i, s[0] + m[0] * Clear, s[1] + m[1] * Clear, s[2] + m[2] * Clear, m[0], m[1], m[2], start, list, plane0, r); }
            rays = covered.Length; cells = walked; fours = looked;
        }
#endif
        // Out for sheet point i, looking from p against its normal.
        float OutFast(int i, float wx, float wy, float wz, float nx, float ny, float nz, int* start, int* list, float* plane0, float* four)
        {
            float look = MostPush, best = look, dx = -nx, dy = -ny, dz = -nz, px = wx - ox, py = wy - oy, pz = wz - oz, from = 0f, to = look; bool hit = false;
            if (!Clip(px, dx, gx * Side, ref from, ref to) || !Clip(py, dy, gy * Side, ref from, ref to) || !Clip(pz, dz, gz * Side, ref from, ref to)) return 0f;
            int x = Math.Min(gx - 1, Math.Max(0, (int)((px + dx * from) / Side))), y = Math.Min(gy - 1, Math.Max(0, (int)((py + dy * from) / Side))), z = Math.Min(gz - 1, Math.Max(0, (int)((pz + dz * from) / Side)));
            float stepX = dx != 0f ? Side / Math.Abs(dx) : 1e9f, stepY = dy != 0f ? Side / Math.Abs(dy) : 1e9f, stepZ = dz != 0f ? Side / Math.Abs(dz) : 1e9f;
            float nextX = dx > 0f ? ((x + 1) * Side - px) / dx : dx < 0f ? (x * Side - px) / dx : 1e9f, nextY = dy > 0f ? ((y + 1) * Side - py) / dy : dy < 0f ? (y * Side - py) / dy : 1e9f, nextZ = dz > 0f ? ((z + 1) * Side - pz) / dz : dz < 0f ? (z * Side - pz) / dz : 1e9f;
            Vector4f* c = (Vector4f*)four; float* pass = four + 16; bool ready = false; Vector4f wx4 = new Vector4f(0f), wy4 = wx4, wz4 = wx4, nx4 = wx4, ny4 = wx4, nz4 = wx4, facing = wx4, zero = wx4;
            while (true)
            {
                int cell = (z * gy + y) * gx + x, k = start[cell], last = start[cell + 1];
#if TESTVER
                walked++; looked += (last - k + 3) / 4;
#endif
                if (k < last)
                {
                    if (!ready) { ready = true; Vector4f a = new Vector4f(wx, wy, wz, Facing - 1e-6f), l = a.InterleaveLow(a), h = a.InterleaveHigh(a); wx4 = l.InterleaveLow(l); wy4 = l.InterleaveHigh(l); wz4 = h.InterleaveLow(h); facing = h.InterleaveHigh(h); a = new Vector4f(nx, ny, nz, 0f); l = a.InterleaveLow(a); h = a.InterleaveHigh(a); nx4 = l.InterleaveLow(l); ny4 = l.InterleaveHigh(l); nz4 = h.InterleaveLow(h); }
                    for (; k < last; k += 4)
                    {
                        // Four faces at once: is the point on the far side of one that faces its way, near enough? Few are.
                        int f0 = list[k], f1 = k + 1 < last ? list[k + 1] : f0, f2 = k + 2 < last ? list[k + 2] : f0, f3 = k + 3 < last ? list[k + 3] : f0; Vector4f r0 = *(Vector4f*)(plane0 + f0 * 12), r1 = *(Vector4f*)(plane0 + f1 * 12), r2 = *(Vector4f*)(plane0 + f2 * 12), r3 = *(Vector4f*)(plane0 + f3 * 12);
                        Vector4f l0 = r0.InterleaveLow(r2), l1 = r1.InterleaveLow(r3), h0 = r0.InterleaveHigh(r2), h1 = r1.InterleaveHigh(r3), px4 = l0.InterleaveLow(l1), py4 = l0.InterleaveHigh(l1), pz4 = h0.InterleaveLow(h1);
                        Vector4f above4 = wx4 * px4 + wy4 * py4 + wz4 * pz4 - h0.InterleaveHigh(h1), test = above4.Min(nx4 * px4 + ny4 * py4 + nz4 * pz4 - facing); *(Vector4f*)pass = test; if (!(pass[0] > 0f || pass[1] > 0f || pass[2] > 0f || pass[3] > 0f)) continue;
                        for (int j = 0; j < 4 && k + j < last; j++)
                        {
                            if (!(pass[j] > 0f)) continue; int f = list[k + j]; float* q = plane0 + f * 12; float above = wx * q[0] + wy * q[1] + wz * q[2] - q[3]; if (above <= 0f || above >= best) continue;
                            float cos = nx * q[0] + ny * q[1] + nz * q[2]; if (cos < Facing || above >= best * cos) continue; float d = above / cos, hx = wx - nx * d, hy = wy - ny * d, hz = wz - nz * d;
                            float u = hx * q[4] + hy * q[5] + hz * q[6] - q[7]; if (u < -1e-3f) continue; float v = hx * q[8] + hy * q[9] + hz * q[10] - q[11]; if (v < -1e-3f || u + v > 1.001f) continue;
                            int t = f * 3; float w = 1f - u - v; // it must have lain outside this point at rest
                            if ((restFace[t].x * w + restFace[t + 1].x * u + restFace[t + 2].x * v - restSkin[i].x) * restNormal[i].x + (restFace[t].y * w + restFace[t + 1].y * u + restFace[t + 2].y * v - restSkin[i].y) * restNormal[i].y +
                                (restFace[t].z * w + restFace[t + 1].z * u + restFace[t + 2].z * v - restSkin[i].z) * restNormal[i].z < -Inside) continue;
                            best = d; hit = true;
                        }
                    }
                }
                float at;
                if (nextX <= nextY && nextX <= nextZ) { at = nextX; nextX += stepX; x += dx > 0f ? 1 : -1; if (x < 0 || x >= gx) break; }
                else if (nextY <= nextZ) { at = nextY; nextY += stepY; y += dy > 0f ? 1 : -1; if (y < 0 || y >= gy) break; }
                else { at = nextZ; nextZ += stepZ; z += dz > 0f ? 1 : -1; if (z < 0 || z >= gz) break; }
                if (at > best || at > to) break;
            }
            return hit ? best : 0f;
        }

        // Each covered point looks out on its own and only its own depth changes: any split gives the same.
        C2WorkerPool.Body rays; const int RaysPerThread = 250;
        void Rays(int from, int to, int chunk)
        {
            float* r = stackalloc float[4 * 16]; float[] depth = sheet.Depth;
            fixed (float* skin = sheet.Skin4, normal = sheet.Normal4, plane0 = plane) fixed (int* start = cellStart, list = cellFace)
                for (int k = from; k < to; k++)
                {
                    int i = covered[k]; float* s = skin + i * 4, m = normal + i * 4; float at = Clear - depth[i], nx = m[0], ny = m[1], nz = m[2], d = OutFast(i, s[0] + nx * at, s[1] + ny * at, s[2] + nz * at, nx, ny, nz, start, list, plane0, r);
                    if (d > 0f && already[i] > 0f) d -= already[i] + Clear; if (d > 0f) sheet.NeedFast(i, depth[i] + d);
                }
        }
        // After SetFast and PoseFast: how deep the skin has to go to lie under this cloth as it is shown now.
        internal void HoldFast(float[] cloth, C2WorkerPool pool = null)
        {
            if (!posed) return; float* r = stackalloc float[4 * 16]; Vector4f* c = (Vector4f*)r; float[] depth = sheet.Depth; int n = point.Length;
            if (rays == null) rays = Rays; if (pool != null) pool.For(covered.Length, RaysPerThread, rays); else Rays(0, covered.Length, 0);
            fixed (float* skin = sheet.Skin4, normal = sheet.Normal4, inner = sheet.Inner4, cloth0 = cloth)
            {
                // The cloth's own points: four at once say whether any is in need, and that one is looked at again as the skin is by then.
                Vector4f tiny = new Vector4f(1e-20f);
                for (int i = 0; i < n; i += 4)
                {
                    int some = Math.Min(4, n - i);
                    for (int k = 0; k < 4; k++) { int e = i + (k < some ? k : 0); Vector4f a = ((Vector4f*)inner)[sa[e]]; c[k] = ((Vector4f*)inner)[sb[e]] - a; c[4 + k] = ((Vector4f*)inner)[sc[e]] - a; c[8 + k] = ((Vector4f*)cloth0)[point[e]] - a; }
                    Swap(c); Swap(c + 4); Swap(c + 8); Vector4f e1x = c[0], e1y = c[1], e1z = c[2], e2x = c[4], e2y = c[5], e2z = c[6], nx = e1y * e2z - e1z * e2y, ny = e1z * e2x - e1x * e2z, nz = e1x * e2y - e1y * e2x, l = (nx * nx + ny * ny + nz * nz).Max(tiny).Sqrt();
                    // It lies in the face's plane wherever it is over the face: how far over it needs no place on it.
                    Vector4f h = (c[8] * nx + c[9] * ny + c[10] * nz) / l; *(Vector4f*)(r + 48) = h;
                    for (int k = 0; k < some; k++) { int e = i + k; if (gap[e] - r[48 + k] * sideSkin[e] > 0f) Hold(e, cloth0 + point[e] * 4, inner, skin, normal, depth); }
                }
            }
        }
        void Hold(int i, float* p, float* inner, float* skin, float* normal, float[] depth)
        {
            int ia = sa[i], ib = sb[i], ic = sc[i]; float* A = inner + ia * 4, B = inner + ib * 4, C = inner + ic * 4; float e1x = B[0] - A[0], e1y = B[1] - A[1], e1z = B[2] - A[2], e2x = C[0] - A[0], e2y = C[1] - A[1], e2z = C[2] - A[2];
            float nx = e1y * e2z - e1z * e2y, ny = e1z * e2x - e1x * e2z, nz = e1x * e2y - e1y * e2x, l2 = nx * nx + ny * ny + nz * nz; if (l2 < 1e-20f) return;
            float h = gap[i] - ((p[0] - A[0]) * nx + (p[1] - A[1]) * ny + (p[2] - A[2]) * nz) * sideSkin[i] / (float)Math.Sqrt(l2); if (!(h > 0f) || h > PointMost) return;
            sheet.NeedFast(ia, depth[ia] + h); sheet.NeedFast(ib, depth[ib] + h); sheet.NeedFast(ic, depth[ic] + h);
        }
    }
}
