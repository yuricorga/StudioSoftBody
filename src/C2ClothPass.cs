using System;
using Mono.Simd;
using UnityEngine;

namespace StudioSoftBody
{
    // All a garment does in a frame to follow the skin, with the processor's vector instructions and on one thread: the same sums as
    // C2ClothMath, C2ClothCover, C2ClothWall.Tighten and C2ClothShade, a few times faster (tests/cloth.sh). Spread over threads loop by loop, the
    // helpers' waking up and going to sleep cost more than the sums; now each takes whole garments (C2SoftMeshContact.FollowAll).
    // Only made while C2Vectors.On. Rows of four floats: x, y, z and one more. A number is spread over a vector by interleaving a row with
    // itself: new Vector4f(number) goes through memory in the game's Mono and costs as much as ten sums.
    internal sealed unsafe class C2ClothPass
    {
        const float Huge = 1e20f;
        readonly C2ClothMath q; readonly int[] under, near, moving; readonly float[] shift, outward, off;
        // Direct (on the skin's own bones): how the skin's normal under each bound point lies at rest and now.
        readonly float[] from, to;
        // The full way, over its own bones: the bound points that go it, and the skin under them in the world.
        readonly int[] full; readonly float[] worldShift, worldOut, side, way, inward, map; readonly int[] stamp; int pass; readonly BoneWeight[] weights;
        readonly C2ClothShade shade; readonly float[] posed, shown, faceBefore, faceAfter, before, after;
        internal float[] Shown { get { return shown; } } // where it is shown in the world, by vertex (the full way)

        // shade: null for a garment that goes direct. moves: skin rows it follows, each once.
        internal C2ClothPass(C2ClothMath loops, int[] moves, int[] headOf, C2ClothShade shade, BoneWeight[] weights)
        {
            q = loops; under = moves; this.shade = shade; this.weights = weights; int n = q.Ids.Length, vn = headOf.Length, top = 0, some = 0;
            foreach (int b in under) if (b > top) top = b; int[] at = new int[top + 1]; for (int i = 0; i < under.Length; i++) at[under[i]] = i * 4;
            near = new int[n * 4]; for (int j = 0; j < near.Length; j++) near[j] = q.Share[j] > 0f ? at[q.Body[j]] : 0;
            int room = Math.Max(1, under.Length) * 4; shift = new float[room]; outward = new float[room]; off = new float[n * 4];
            for (int v = 0; v < vn; v++) if (headOf[v] >= 0) some++; moving = new int[some * 2]; some = 0; for (int v = 0; v < vn; v++) if (headOf[v] >= 0) { moving[some++] = v; moving[some++] = headOf[v] * 4; }
            some = 0; for (int k = 0; k < n; k++) if (shade != null || !q.Direct[k]) some++; full = new int[some]; some = 0; for (int k = 0; k < n; k++) if (shade != null || !q.Direct[k]) full[some++] = k;
            if (some > 0) { worldShift = new float[room]; worldOut = new float[room]; side = new float[room]; way = new float[n * 4]; map = new float[vn * 16]; stamp = new int[vn]; }
            if (shade == null) { from = new float[n * 4]; to = new float[n * 4]; Rest(); return; }
            inward = new float[n * 4]; posed = new float[vn * 4]; shown = new float[vn * 4];
            faceBefore = new float[shade.Corner.Length / 3 * 4]; faceAfter = new float[faceBefore.Length]; before = new float[(shade.Start.Length - 1) * 4]; after = new float[before.Length];
        }
        // The skin's normal under each bound point at rest, in the garment's mesh space.
        void Rest()
        {
            C2ClothMath.Map f = q.FromSkin;
            for (int k = 0; k < q.Ids.Length; k++)
            {
                float x = 0f, y = 0f, z = 0f; for (int j = k * 4; j < k * 4 + 4; j++) { float s = q.Share[j]; int b = q.Body[j]; if (s > 0f && b < q.Normal0.Length) { x += q.Normal0[b].x * s; y += q.Normal0[b].y * s; z += q.Normal0[b].z * s; } }
                from[k * 4] = f.xx * x + f.yx * y + f.zx * z; from[k * 4 + 1] = f.xy * x + f.yy * y + f.zy * z; from[k * 4 + 2] = f.xz * x + f.yz * y + f.zz * z;
            }
        }

        // Three floats of a vector, nothing beside them.
        static void Put(float* from, Vector3* to) { *(long*)to = *(long*)from; ((int*)to)[2] = ((int*)from)[2]; }
        // Four rows into columns, and back.
        static void Swap(Vector4f* r)
        {
            Vector4f l0 = r[0].InterleaveLow(r[2]), l1 = r[1].InterleaveLow(r[3]), h0 = r[0].InterleaveHigh(r[2]), h1 = r[1].InterleaveHigh(r[3]);
            r[0] = l0.InterleaveLow(l1); r[1] = l0.InterleaveHigh(l1); r[2] = h0.InterleaveLow(h1); r[3] = h0.InterleaveHigh(h1);
        }
        static Vector4f Column(float x, float y, float z) { return new Vector4f(x, y, z, 0f); }
        static float Most(Vector4f a) { return Math.Max(Math.Max(a.X, a.Y), Math.Max(a.Z, a.W)); }

        // On the skin's own bones: each point takes its skin's soft offset in the mesh's space, kept off the skin as it sat at rest,
        // and turns as the skin's normal did. False: nothing moved, nothing was written.
        internal bool Direct(C2ClothCover cover, Vector3[] original, Vector3[] normals0, Vector3[] vertices, Vector3[] normals)
        {
            UnderMesh(); bool any = DirectRows(); if (full.Length > 0) { UnderWorld(); if (Follow()) any |= Back(); } if (!any) return false; if (cover != null) Cover(cover); Weld(original, normals0, vertices, normals); return true;
        }
        // The skin under it. shift: its way (1 when it has a normal); outward: its normal now (how far along it the skin lies).
        internal void UnderMesh()
        {
            int count = under.Length, most = q.Delta.Length; float* r = stackalloc float[4 * 16]; Vector4f* c = (Vector4f*)r; Vector4f zero = new Vector4f(0f), one = new Vector4f(1f), tiny = new Vector4f(1e-16f), huge = new Vector4f(Huge);
            fixed (int* row0 = under) fixed (float* s0 = shift, u0 = outward) fixed (Vector3* d0 = q.Delta, n0 = q.Normal1, p0 = q.Rest, b0 = q.Blend)
                for (int i = 0; i < count; i += 4)
                {
                    for (int k = 0; k < 4; k++)
                    {
                        int b = row0[i + k < count ? i + k : count - 1];
                        if (b < most - 1) { c[k] = *(Vector4f*)(d0 + b); c[4 + k] = *(Vector4f*)(n0 + b); c[8 + k] = *(Vector4f*)(p0 + b) + *(Vector4f*)(b0 + b); }
                        else if (b < most) { c[k] = Column(d0[b].x, d0[b].y, d0[b].z); c[4 + k] = Column(n0[b].x, n0[b].y, n0[b].z); c[8 + k] = Column(p0[b].x + b0[b].x, p0[b].y + b0[b].y, p0[b].z + b0[b].z); }
                        else c[k] = c[4 + k] = c[8 + k] = zero;
                    }
                    Swap(c); Swap(c + 4); Swap(c + 8); Vector4f nx = c[4], ny = c[5], nz = c[6], l = nx * nx + ny * ny + nz * nz, has = ((l - tiny) * huge).Max(zero).Min(one), part = has / l.Max(tiny).Sqrt();
                    nx *= part; ny *= part; nz *= part; c[7] = nx * (c[8] + c[0]) + ny * (c[9] + c[1]) + nz * (c[10] + c[2]); c[3] = has; c[4] = nx; c[5] = ny; c[6] = nz; Swap(c); Swap(c + 4);
                    for (int k = 0; k < 4 && i + k < count; k++) { ((Vector4f*)s0)[i + k] = c[k]; ((Vector4f*)u0)[i + k] = c[4 + k]; }
                }
        }
        internal bool DirectRows()
        {
            bool any = false; int n = q.Ids.Length; C2ClothMath.Map f = q.FromSkin; Vector4f fx = Column(f.xx, f.xy, f.xz), fy = Column(f.yx, f.yy, f.yz), fz = Column(f.zx, f.zy, f.zz), zero = new Vector4f(0f), one = new Vector4f(1f); float* w = stackalloc float[4], u = stackalloc float[4];
            float tiny = 1e-6f / q.Scale, most = q.Most / q.Scale, clear = q.Clearance / q.Scale, inside = -.001f / q.Scale, step = .03f / q.Scale; tiny *= tiny; most *= most;
            fixed (int* near0 = near) fixed (float* share0 = q.Share, s0 = shift, u0 = outward, off0 = off, to0 = to, gap0 = q.Gap0m) fixed (Vector3* place = q.Place) fixed (bool* direct = q.Direct)
                for (int k = 0; k < n; k++)
                {
                    int* b = near0 + k * 4; Vector4f a = ((Vector4f*)share0)[k], l = a.InterleaveLow(a), h = a.InterleaveHigh(a), p0 = l.InterleaveLow(l), p1 = l.InterleaveHigh(l), p2 = h.InterleaveLow(h), p3 = h.InterleaveHigh(h);
                    Vector4f go = *(Vector4f*)(s0 + b[0]) * p0 + *(Vector4f*)(s0 + b[1]) * p1 + *(Vector4f*)(s0 + b[2]) * p2 + *(Vector4f*)(s0 + b[3]) * p3;
                    Vector4f nn = *(Vector4f*)(u0 + b[0]) * p0 + *(Vector4f*)(u0 + b[1]) * p1 + *(Vector4f*)(u0 + b[2]) * p2 + *(Vector4f*)(u0 + b[3]) * p3;
                    l = nn.InterleaveLow(nn); h = nn.InterleaveHigh(nn); Vector4f nw = fx * l.InterleaveLow(l) + fy * l.InterleaveHigh(l) + fz * h.InterleaveLow(h); ((Vector4f*)to0)[k] = nw;
                    *(Vector4f*)w = go; float x = w[0], y = w[1], z = w[2], sum = w[3], far = x * x + y * y + z * z; if (!(far > tiny && far < most)) { ((Vector4f*)off0)[k] = zero; continue; }
                    if (!direct[k]) { ((Vector4f*)off0)[k] = one; continue; } // one that moves: Follow takes it from here
                    l = go.InterleaveLow(go); h = go.InterleaveHigh(go); go = fx * l.InterleaveLow(l) + fy * l.InterleaveHigh(l) + fz * h.InterleaveLow(h); any = true;
                    if (sum > 0f)
                    {
                        *(Vector4f*)u = nn; float nx = u[0], ny = u[1], nz = u[2], gap = ((place[k].x + x) * nx + (place[k].y + y) * ny + (place[k].z + z) * nz - u[3]) / sum, g0 = gap0[k], need = g0 > inside ? (g0 > 0f ? g0 : 0f) + clear : g0;
                        if (gap < need) { float t = nx * nx + ny * ny + nz * nz; if (t > 1e-12f) { float push = need - gap; if (push > step) push = step; go += nw * new Vector4f(push / (float)Math.Sqrt(t)); } }
                    }
                    ((Vector4f*)off0)[k] = go;
                }
            return any;
        }
        // Every copy of a point goes and turns with its bound one.
        internal void Weld(Vector3[] original, Vector3[] normals0, Vector3[] vertices, Vector3[] normals)
        {
            float* r = stackalloc float[4 * 16]; Vector4f* c = (Vector4f*)r; int count = moving.Length / 2, last = original.Length - 1; Vector4f zero = new Vector4f(0f), one = new Vector4f(1f), tiny = new Vector4f(1e-12f), huge = new Vector4f(Huge), least = new Vector4f(.999f), little = new Vector4f(.001f);
            fixed (int* m0 = moving) fixed (float* from0 = from, to0 = to, off0 = off) fixed (Vector3* o0 = original, n0 = normals0, v0 = vertices, w0 = normals)
                for (int i = 0; i < count; i += 4)
                {
                    int* m = m0 + i * 2; int some = Math.Min(4, count - i);
                    for (int k = 0; k < 4; k++)
                    {
                        int e = k < some ? k * 2 : 0, v = m[e], h = m[e + 1]; c[k] = *(Vector4f*)(from0 + h); c[4 + k] = *(Vector4f*)(to0 + h); Vector4f at = *(Vector4f*)(off0 + h);
                        if (v < last) { c[8 + k] = *(Vector4f*)(n0 + v); at += *(Vector4f*)(o0 + v); } else { c[8 + k] = Column(n0[v].x, n0[v].y, n0[v].z); at += Column(o0[v].x, o0[v].y, o0[v].z); }
                        c[12 + k] = at;
                    }
                    for (int k = 0; k < some; k++) Put(r + (12 + k) * 4, v0 + m[k * 2]);
                    Swap(c); Swap(c + 4); Swap(c + 8); Vector4f ax = c[0], ay = c[1], az = c[2], bx = c[4], by = c[5], bz = c[6], nx = c[8], ny = c[9], nz = c[10], al = ax * ax + ay * ay + az * az, bl = bx * bx + by * by + bz * bz;
                    Vector4f sure = ((al.Min(bl) - tiny) * huge).Max(zero).Min(one); al = one / al.Max(tiny).Sqrt(); bl = one / bl.Max(tiny).Sqrt(); ax *= al; ay *= al; az *= al; bx *= bl; by *= bl; bz *= bl;
                    Vector4f co = ax * bx + ay * by + az * bz, vx = ay * bz - az * by, vy = az * bx - ax * bz, vz = ax * by - ay * bx, t = (vx * nx + vy * ny + vz * nz) / (one + co).Max(little); sure *= ((co + least) * huge).Max(zero).Min(one);
                    c[0] = nx + (nx * co + (vy * nz - vz * ny) + vx * t - nx) * sure; c[1] = ny + (ny * co + (vz * nx - vx * nz) + vy * t - ny) * sure; c[2] = nz + (nz * co + (vx * ny - vy * nx) + vz * t - nz) * sure; c[3] = zero; Swap(c);
                    for (int k = 0; k < some; k++) Put(r + k * 4, w0 + m[k * 2]);
                }
        }

        // C2ClothCover: the skin between its points stays under it as at rest.
        internal void Cover(C2ClothCover cover)
        {
            float[] lack = cover.Lack; int count = cover.Row.Length, most = q.Delta.Length; float* r = stackalloc float[4 * 24]; Vector4f* c = (Vector4f*)r; C2ClothMath.Map m = q.ToSkin; Vector4f top = new Vector4f(0f), zero = top, one = new Vector4f(1f), tiny = new Vector4f(1e-16f), huge = new Vector4f(Huge);
            Vector4f xx = new Vector4f(m.xx), xy = new Vector4f(m.xy), xz = new Vector4f(m.xz), yx = new Vector4f(m.yx), yy = new Vector4f(m.yy), yz = new Vector4f(m.yz), zx = new Vector4f(m.zx), zy = new Vector4f(m.zy), zz = new Vector4f(m.zz);
            Vector4f more = new Vector4f(C2ClothCover.More - 1f), slip = new Vector4f(C2ClothCover.SlipFrom), part = new Vector4f(C2ClothCover.SlipPart), slipMost = new Vector4f(C2ClothCover.SlipMost), far = new Vector4f(C2ClothCover.Most); float* o = stackalloc float[4];
            fixed (int* row0 = cover.Row, point0 = cover.Point) fixed (float* share0 = cover.Share, off0 = off, lack0 = lack) fixed (Vector3* d0 = q.Delta, n0 = q.Normal1)
                for (int i = 0; i < count; i += 4)
                {
                    for (int k = 0; k < 4; k++)
                    {
                        int at = i + k < count ? i + k : count - 1, b = row0[at]; if (b >= most) { for (int j = k; j < 24; j += 4) c[j] = zero; continue; } int* p = point0 + at * 3; float* s = share0 + at * 3;
                        if (b < most - 1) { c[k] = *(Vector4f*)(d0 + b); c[4 + k] = *(Vector4f*)(n0 + b); } else { c[k] = Column(d0[b].x, d0[b].y, d0[b].z); c[4 + k] = Column(n0[b].x, n0[b].y, n0[b].z); }
                        c[8 + k] = ((Vector4f*)off0)[p[0]]; c[12 + k] = ((Vector4f*)off0)[p[1]]; c[16 + k] = ((Vector4f*)off0)[p[2]]; if (at < count - 1) c[20 + k] = *(Vector4f*)s; else c[20 + k] = Column(s[0], s[1], s[2]);
                    }
                    for (int j = 0; j < 24; j += 4) Swap(c + j); Vector4f sa = c[20], sb = c[21], sc = c[22], ox = c[8] * sa + c[12] * sb + c[16] * sc, oy = c[9] * sa + c[13] * sb + c[17] * sc, oz = c[10] * sa + c[14] * sb + c[18] * sc;
                    Vector4f x = c[0] - xx * ox - yx * oy - zx * oz, y = c[1] - xy * ox - yy * oy - zy * oz, z = c[2] - xz * ox - yz * oy - zz * oz, nx = c[4], ny = c[5], nz = c[6], l = nx * nx + ny * ny + nz * nz, has = ((l - tiny) * huge).Max(zero).Min(one);
                    Vector4f way = (x * nx + y * ny + z * nz) / l.Max(tiny).Sqrt(), along = (x * x + y * y + z * z - way * way).Max(zero).Sqrt();
                    way = (way + way.Max(zero) * more + ((along - slip) * part).Max(zero).Min(slipMost)).Max(zero).Min(far) * has; top = top.Max(way);
                    if (i + 4 <= count) *(Vector4f*)(lack0 + i) = way; else { *(Vector4f*)o = way; for (int k = i; k < count; k++) lack0[k] = o[k - i]; }
                }
            if (!(Most(top) > 0f)) return;
            // The corners go out along the skin's normal there, as far as the neediest point asks.
            C2ClothMath.Map f = q.FromSkin; float[] share = q.Share; int[] body = q.Body; Vector3[] normal = q.Normal1;
            fixed (int* start0 = cover.Starts, at0 = cover.At) fixed (float* lack0 = lack, part0 = cover.Part, off0 = off)
                for (int k = 0, i = 0; k < q.Ids.Length; k++)
                {
                    float need = 1e-6f; for (int end = start0[k + 1]; i < end; i++) { float s = lack0[at0[i]] * part0[i]; if (s > need) need = s; } if (!(need > 1e-6f)) continue; float nx = 0f, ny = 0f, nz = 0f;
                    for (int j = k * 4; j < k * 4 + 4; j++) { float s = share[j]; int b = body[j]; if (s > 0f && b < normal.Length) { nx += normal[b].x * s; ny += normal[b].y * s; nz += normal[b].z * s; } }
                    float l = nx * nx + ny * ny + nz * nz; if (!(l > 1e-12f)) continue; need /= (float)Math.Sqrt(l); nx *= need; ny *= need; nz *= need; float* to = off0 + k * 4;
                    to[0] += f.xx * nx + f.yx * ny + f.zx * nz; to[1] += f.xy * nx + f.yy * ny + f.zy * nz; to[2] += f.xz * nx + f.yz * ny + f.zz * nz;
                }
        }

        // Every other garment: over its own bones. tight: pulled tight over dents (C2ClothWall.Tighten), else null. False: as Direct.
        internal bool Full(Tight tight, C2ClothCover cover, Matrix4x4[] bones, Vector3[] original, Vector3[] normals0, Vector3[] vertices, Vector3[] normals)
        {
            UnderWorld(); if (!Follow()) return false; if (tight != null) Pull(tight); if (!Back()) return false; if (cover != null) Cover(cover); Turn(bones, original, normals0, vertices, normals); return true;
        }
        // As UnderMesh, in the world and from Mid; side: its normal at rest there.
        internal void UnderWorld()
        {
            int count = under.Length, most = q.Delta.Length; float* r = stackalloc float[4 * 28]; Vector4f* c = (Vector4f*)r; Vector4f zero = new Vector4f(0f), one = new Vector4f(1f), tiny = new Vector4f(1e-16f), huge = new Vector4f(Huge), mid = Column(q.MidX, q.MidY, q.MidZ);
            fixed (int* row0 = under) fixed (float* s0 = worldShift, u0 = worldOut, r0 = side) fixed (Vector3* d0 = q.Delta, n1 = q.Normal1, n0 = q.Normal0, w0 = q.World, x0 = q.AxisX, y0 = q.AxisY, z0 = q.AxisZ)
                for (int i = 0; i < count; i += 4)
                {
                    for (int k = 0; k < 4; k++)
                    {
                        int b = row0[i + k < count ? i + k : count - 1];
                        if (b < most - 1)
                        { c[k] = *(Vector4f*)(d0 + b); c[4 + k] = *(Vector4f*)(n1 + b); c[8 + k] = *(Vector4f*)(w0 + b) - mid; c[12 + k] = *(Vector4f*)(x0 + b); c[16 + k] = *(Vector4f*)(y0 + b); c[20 + k] = *(Vector4f*)(z0 + b); c[24 + k] = *(Vector4f*)(n0 + b); }
                        else if (b < most)
                        {
                            c[k] = Column(d0[b].x, d0[b].y, d0[b].z); c[4 + k] = Column(n1[b].x, n1[b].y, n1[b].z); c[8 + k] = Column(w0[b].x, w0[b].y, w0[b].z) - mid; c[24 + k] = Column(n0[b].x, n0[b].y, n0[b].z);
                            c[12 + k] = Column(x0[b].x, x0[b].y, x0[b].z); c[16 + k] = Column(y0[b].x, y0[b].y, y0[b].z); c[20 + k] = Column(z0[b].x, z0[b].y, z0[b].z);
                        }
                        else for (int j = k; j < 28; j += 4) c[j] = zero;
                    }
                    for (int j = 0; j < 28; j += 4) Swap(c + j); Vector4f xx = c[12], xy = c[13], xz = c[14], yx = c[16], yy = c[17], yz = c[18], zx = c[20], zy = c[21], zz = c[22], dx = c[0], dy = c[1], dz = c[2], nx = c[4], ny = c[5], nz = c[6];
                    Vector4f gx = xx * dx + yx * dy + zx * dz, gy = xy * dx + yy * dy + zy * dz, gz = xz * dx + yz * dy + zz * dz, ux = xx * nx + yx * ny + zx * nz, uy = xy * nx + yy * ny + zy * nz, uz = xz * nx + yz * ny + zz * nz;
                    Vector4f length = ux * ux + uy * uy + uz * uz, has = ((length - tiny) * huge).Max(zero).Min(one), part = has / length.Max(tiny).Sqrt(); ux *= part; uy *= part; uz *= part;
                    c[0] = gx; c[1] = gy; c[2] = gz; c[3] = has; c[4] = ux; c[5] = uy; c[6] = uz; c[7] = ux * (c[8] + gx) + uy * (c[9] + gy) + uz * (c[10] + gz);
                    nx = c[24]; ny = c[25]; nz = c[26]; c[24] = xx * nx + yx * ny + zx * nz; c[25] = xy * nx + yy * ny + zy * nz; c[26] = xz * nx + yz * ny + zz * nz; c[27] = zero; Swap(c); Swap(c + 4); Swap(c + 24);
                    for (int k = 0; k < 4 && i + k < count; k++) { ((Vector4f*)s0)[i + k] = c[k]; ((Vector4f*)u0)[i + k] = c[4 + k]; ((Vector4f*)r0)[i + k] = c[24 + k]; }
                }
        }
        // C2ClothMath.Full: each bound point's way in the world, and its bone map.
        internal bool Follow()
        {
            bool any = false; int n = full.Length, now = ++pass, last = q.Original.Length - 1; float most = q.Most * q.Most, clear = q.Clearance; float* w = stackalloc float[4], u = stackalloc float[4], p = stackalloc float[4]; Vector4f mid = Column(q.MidX, q.MidY, q.MidZ), zero = new Vector4f(0f);
            fixed (int* near0 = near, bone0 = q.BoneAt, ids = q.Ids, stamp0 = stamp, full0 = full) fixed (float* share0 = q.Share, s0 = worldShift, u0 = worldOut, part0 = q.BoneShare, bones = q.Bones, gap0 = q.Gap0, way0 = way, map0 = map, off0 = off) fixed (Vector3* original = q.Original)
                for (int i = 0; i < n; i++)
                {
                    int k = full0[i]; if (shade == null && off0[k * 4] == 0f) { ((Vector4f*)way0)[k] = zero; continue; } int* b = near0 + k * 4; Vector4f a = ((Vector4f*)share0)[k], l = a.InterleaveLow(a), h = a.InterleaveHigh(a), p0 = l.InterleaveLow(l), p1 = l.InterleaveHigh(l), p2 = h.InterleaveLow(h), p3 = h.InterleaveHigh(h);
                    Vector4f sw = *(Vector4f*)(s0 + b[0]) * p0 + *(Vector4f*)(s0 + b[1]) * p1 + *(Vector4f*)(s0 + b[2]) * p2 + *(Vector4f*)(s0 + b[3]) * p3;
                    *(Vector4f*)w = sw; float x = w[0], y = w[1], z = w[2], far = x * x + y * y + z * z; if (!(far > 1e-12f && far < most)) { ((Vector4f*)way0)[k] = zero; continue; }
                    Vector4f nn = *(Vector4f*)(u0 + b[0]) * p0 + *(Vector4f*)(u0 + b[1]) * p1 + *(Vector4f*)(u0 + b[2]) * p2 + *(Vector4f*)(u0 + b[3]) * p3;
                    a = ((Vector4f*)part0)[k]; l = a.InterleaveLow(a); h = a.InterleaveHigh(a); int* bone = bone0 + k * 4; p0 = l.InterleaveLow(l); Vector4f* m = (Vector4f*)(bones + bone[0] * 16); Vector4f c0 = m[0] * p0, c1 = m[1] * p0, c2 = m[2] * p0, c3 = m[3] * p0; // a bone it does not have: number 0, share 0
                    if (part0[k * 4 + 1] > 0f) { p1 = l.InterleaveHigh(l); m = (Vector4f*)(bones + bone[1] * 16); c0 += m[0] * p1; c1 += m[1] * p1; c2 += m[2] * p1; c3 += m[3] * p1; }
                    if (part0[k * 4 + 2] > 0f) { p2 = h.InterleaveLow(h); m = (Vector4f*)(bones + bone[2] * 16); c0 += m[0] * p2; c1 += m[1] * p2; c2 += m[2] * p2; c3 += m[3] * p2; }
                    if (part0[k * 4 + 3] > 0f) { p3 = h.InterleaveHigh(h); m = (Vector4f*)(bones + bone[3] * 16); c0 += m[0] * p3; c1 += m[1] * p3; c2 += m[2] * p3; c3 += m[3] * p3; }
                    int v = ids[k]; Vector4f* to = (Vector4f*)(map0 + v * 16); to[0] = c0; to[1] = c1; to[2] = c2; to[3] = c3; stamp0[v] = now; any = true; float sum = w[3];
                    if (sum > 0f)
                    {
                        if (v < last) a = *(Vector4f*)(original + v); else a = Column(original[v].x, original[v].y, original[v].z); l = a.InterleaveLow(a); h = a.InterleaveHigh(a);
                        *(Vector4f*)p = c0 * l.InterleaveLow(l) + c1 * l.InterleaveHigh(l) + c2 * h.InterleaveLow(h) + c3 - mid + sw; *(Vector4f*)u = nn;
                        float gap = (p[0] * u[0] + p[1] * u[1] + p[2] * u[2] - u[3]) / sum, rest = gap0[k], need = rest > -.001f ? (rest > 0f ? rest : 0f) + clear : rest;
                        if (gap < need) { float t = u[0] * u[0] + u[1] * u[1] + u[2] * u[2]; if (t > 1e-12f) { float push = need - gap; if (push > .03f) push = .03f; sw += nn * new Vector4f(push / (float)Math.Sqrt(t)); } }
                    }
                    ((Vector4f*)way0)[k] = sw;
                }
            return any;
        }
        // Tight cloth (C2ClothWall.Tighten): Node of each bound point, one for all at the same place; First its bound point.
        internal sealed class Tight { internal int[] Node, First, NextStart, Next; internal float Edge; internal float[] Way, Work, Pull; }
        // Its nodes in fours that do not touch each other, so that a round takes four at once: place[node] where one lies, beside[from[g]..] the
        // neighbours of the four at g (four nodes, then their next ones; the last place, always 0, for one with fewer), part: one over how many each has.
        int[] place, beside, from4; float[] part4, along, evened;
        void Fours(Tight g)
        {
            int nodes = g.First.Length; int[] colour = new int[nodes]; int colours = 0; bool[] taken = new bool[64]; for (int i = 0; i < nodes; i++) colour[i] = -1;
            for (int i = 0; i < nodes; i++)
            {
                Array.Clear(taken, 0, 64); for (int j = g.NextStart[i]; j < g.NextStart[i + 1]; j++) { int c = colour[g.Next[j]]; if (c >= 0) taken[c] = true; }
                int own = 0; while (own < 63 && taken[own]) own++; colour[i] = own; colours = Math.Max(colours, own + 1);
            }
            System.Collections.Generic.List<int> order = new System.Collections.Generic.List<int>(); for (int c = 0; c < colours; c++) { for (int i = 0; i < nodes; i++) if (colour[i] == c) order.Add(i); while ((order.Count & 3) != 0) order.Add(-1); }
            int places = order.Count; place = new int[nodes]; for (int p = 0; p < places; p++) if (order[p] >= 0) place[order[p]] = p;
            System.Collections.Generic.List<int> all = new System.Collections.Generic.List<int>(); from4 = new int[places / 4 + 1]; part4 = new float[places]; along = new float[places]; evened = new float[places + 8];
            for (int p = 0; p < places; p += 4)
            {
                int deep = 0; for (int k = 0; k < 4; k++) { int i = order[p + k], m = i < 0 ? 0 : g.NextStart[i + 1] - g.NextStart[i]; deep = Math.Max(deep, m); part4[p + k] = m > 0 ? 1f / m : 0f; }
                for (int d = 0; d < deep; d++) for (int k = 0; k < 4; k++) { int i = order[p + k]; all.Add(i >= 0 && g.NextStart[i] + d < g.NextStart[i + 1] ? place[g.Next[g.NextStart[i] + d]] : places); } from4[p / 4 + 1] = all.Count;
            }
            beside = all.ToArray();
        }
        internal void Pull(Tight g)
        {
            if (place == null) Fours(g); int nodes = g.First.Length, fours = from4.Length - 1; float* u = stackalloc float[4], w = stackalloc float[4]; float span = C2ClothWall.Span / Math.Max(g.Edge, .001f), blend = 4f * span * span / (1f + 4f * span * span); int rounds = Math.Max(4, Math.Min(20, (int)(2f * span * span) + 3));
            Vector4f zero = new Vector4f(0f), huge = new Vector4f(Huge), one = new Vector4f(1f), slack = new Vector4f(C2ClothWall.Slack + 1e-9f), most = new Vector4f(C2ClothWall.MostPull), mix = new Vector4f(blend);
            fixed (int* first0 = g.First, near0 = near, node0 = g.Node, place0 = place, beside0 = beside, start0 = from4) fixed (float* share0 = q.Share, r0 = side, way0 = way, in0 = inward, along0 = along, part0 = part4, e0 = evened)
            {
                for (int i = 0; i < nodes; i++)
                {
                    int k = first0[i]; Vector4f go = ((Vector4f*)way0)[k]; *(Vector4f*)w = go; if (w[0] == 0f && w[1] == 0f && w[2] == 0f) { along0[place0[i]] = 0f; ((Vector4f*)in0)[i] = zero; continue; }
                    int* b = near0 + k * 4; Vector4f a = ((Vector4f*)share0)[k], l = a.InterleaveLow(a), h = a.InterleaveHigh(a); Vector4f n = *(Vector4f*)(r0 + b[0]) * l.InterleaveLow(l) + *(Vector4f*)(r0 + b[1]) * l.InterleaveHigh(l) + *(Vector4f*)(r0 + b[2]) * h.InterleaveLow(h) + *(Vector4f*)(r0 + b[3]) * h.InterleaveHigh(h);
                    *(Vector4f*)u = n * n; float s = u[0] + u[1] + u[2]; if (!(s > 1e-10f)) { along0[place0[i]] = 0f; ((Vector4f*)in0)[i] = zero; continue; }
                    n = n * new Vector4f(1f / (float)Math.Sqrt(s)); ((Vector4f*)in0)[i] = n; *(Vector4f*)u = n * go; along0[place0[i]] = u[0] + u[1] + u[2];
                }
                for (int f = 0; f < fours; f++) ((Vector4f*)e0)[f] = ((Vector4f*)along0)[f]; ((Vector4f*)e0)[fours] = zero;
                for (int round = 0; round < rounds; round++)
                    for (int q4 = 0; q4 < fours; q4++)
                    {
                        int f = (round & 1) == 0 ? q4 : fours - 1 - q4; Vector4f s = zero, own = ((Vector4f*)along0)[f], part = ((Vector4f*)part0)[f];
                        for (int* j = beside0 + start0[f], end = beside0 + start0[f + 1]; j < end; j += 4) s += (*(Vector4f*)(e0 + j[0])).InterleaveLow(*(Vector4f*)(e0 + j[2])).InterleaveLow((*(Vector4f*)(e0 + j[1])).InterleaveLow(*(Vector4f*)(e0 + j[3])));
                        ((Vector4f*)e0)[f] = own.Min(own + (s * part - own) * (mix * (part * huge).Min(one)));
                    }
                for (int f = 0; f < fours; f++) { Vector4f d = ((Vector4f*)along0)[f] - ((Vector4f*)e0)[f]; d = d * d / (d + slack); ((Vector4f*)e0)[f] = d * most / (d + most); } // a little is let go
                for (int k = 0; k < q.Ids.Length; k++) { int i = node0[k]; float by = e0[place0[i]]; if (!(by > 0f)) continue; Vector4f* at = (Vector4f*)way0 + k; *(Vector4f*)w = *at; if (w[0] != 0f || w[1] != 0f || w[2] != 0f) *at -= ((Vector4f*)in0)[i] * new Vector4f(by); }
            }
        }
        // C2ClothMath.Back: each way back into the bind pose.
        internal bool Back()
        {
            int n = full.Length; float* r = stackalloc float[4 * 16]; Vector4f* c = (Vector4f*)r; Vector4f zero = new Vector4f(0f), one = new Vector4f(1f), little = new Vector4f(1e-12f), huge = new Vector4f(Huge), far = new Vector4f(9f), near9 = new Vector4f(-9f), top = zero;
            fixed (int* ids = q.Ids, full0 = full) fixed (float* way0 = way, map0 = map, off0 = off)
                for (int i = 0; i < n; i += 4)
                {
                    int some = Math.Min(4, n - i); for (int k = 0; k < 4; k++) { int e = full0[i + (k < some ? k : 0)]; Vector4f* m = (Vector4f*)(map0 + ids[e] * 16); c[k] = ((Vector4f*)way0)[e]; c[4 + k] = m[0]; c[8 + k] = m[1]; c[12 + k] = m[2]; }
                    Swap(c); Swap(c + 4); Swap(c + 8); Swap(c + 12); Vector4f wx = c[0], wy = c[1], wz = c[2], xx = c[4], xy = c[5], xz = c[6], yx = c[8], yy = c[9], yz = c[10], zx = c[12], zy = c[13], zz = c[14];
                    Vector4f cx = yy * zz - yz * zy, cy = yz * zx - yx * zz, cz = yx * zy - yy * zx, det = xx * cx + xy * cy + xz * cz, size = (xx * xx + xy * xy + xz * xz) * (yx * yx + yy * yy + yz * yz) * (zx * zx + zy * zy + zz * zz);
                    Vector4f good = ((det * det - size * little) * huge).Max(zero).Min(one), part = good / (det * good + (one - good));
                    c[0] = ((wx * cx + wy * cy + wz * cz) * part).Max(near9).Min(far) * good; c[1] = ((wx * (zy * xz - zz * xy) + wy * (zz * xx - zx * xz) + wz * (zx * xy - zy * xx)) * part).Max(near9).Min(far) * good;
                    c[2] = ((wx * (xy * yz - xz * yy) + wy * (xz * yx - xx * yz) + wz * (xx * yy - xy * yx)) * part).Max(near9).Min(far) * good; c[3] = zero; top = top.Max(c[0] * c[0] + c[1] * c[1] + c[2] * c[2]); Swap(c);
                    for (int k = 0; k < some; k++) ((Vector4f*)off0)[full0[i + k]] = c[k];
                }
            return Most(top) > 0f;
        }
        // Every copy of a point goes with its bound one, and every normal turns with its faces (C2ClothShade.Turn).
        internal void Turn(Matrix4x4[] bones, Vector3[] original, Vector3[] normals0, Vector3[] vertices, Vector3[] normals)
        {
            float* r = stackalloc float[4 * 24]; Vector4f* c = (Vector4f*)r; int last = original.Length - 1, now = pass, bonesN = bones.Length, touched = shade.Touched.Length, faces = shade.Corner.Length / 3, heads = shade.Start.Length - 1;
            Vector4f zero = new Vector4f(0f), one = new Vector4f(1f), huge = new Vector4f(Huge), tiny = new Vector4f(1e-20f);
            fixed (Matrix4x4* matrix0 = bones) fixed (BoneWeight* weight0 = weights) fixed (Vector3* o0 = original, n0 = normals0, v0 = vertices, w0 = normals, posed3 = shade.Posed, shown3 = shade.Shown) fixed (float* off0 = off, map0 = map, p0 = posed, s0 = shown, fb = faceBefore, fa = faceAfter, b0 = before, a0 = after)
            fixed (int* m0 = moving, touched0 = shade.Touched, corner0 = shade.Corner, start0 = shade.Start, faces0 = shade.Faces, head0 = shade.HeadOf, stamp0 = stamp)
            {
                for (int i = 0; i < moving.Length; i += 2) { int v = m0[i]; Vector4f at = *(Vector4f*)(off0 + m0[i + 1]); if (v < last) at += *(Vector4f*)(o0 + v); else at += Column(o0[v].x, o0[v].y, o0[v].z); *c = at; Put(r, v0 + v); }
                for (int i = 0; i < touched; i++)
                {
                    int v = touched0[i]; Vector4f* m = (Vector4f*)(map0 + v * 16);
                    if (stamp0[v] != now)
                    {
                        float* share = (float*)(weight0 + v); int* bone = (int*)(share + 4); Vector4f a = *(Vector4f*)share, lo = a.InterleaveLow(a), hi = a.InterleaveHigh(a), c0 = zero, c1 = zero, c2 = zero, c3 = zero, s; Vector4f* b;
                        if (share[0] > 0f && (uint)bone[0] < (uint)bonesN) { s = lo.InterleaveLow(lo); b = (Vector4f*)(matrix0 + bone[0]); c0 += b[0] * s; c1 += b[1] * s; c2 += b[2] * s; c3 += b[3] * s; }
                        if (share[1] > 0f && (uint)bone[1] < (uint)bonesN) { s = lo.InterleaveHigh(lo); b = (Vector4f*)(matrix0 + bone[1]); c0 += b[0] * s; c1 += b[1] * s; c2 += b[2] * s; c3 += b[3] * s; }
                        if (share[2] > 0f && (uint)bone[2] < (uint)bonesN) { s = hi.InterleaveLow(hi); b = (Vector4f*)(matrix0 + bone[2]); c0 += b[0] * s; c1 += b[1] * s; c2 += b[2] * s; c3 += b[3] * s; }
                        if (share[3] > 0f && (uint)bone[3] < (uint)bonesN) { s = hi.InterleaveHigh(hi); b = (Vector4f*)(matrix0 + bone[3]); c0 += b[0] * s; c1 += b[1] * s; c2 += b[2] * s; c3 += b[3] * s; }
                        m[0] = c0; m[1] = c1; m[2] = c2; m[3] = c3;
                    }
                    Vector4f o, d; if (v < last) { o = *(Vector4f*)(o0 + v); d = *(Vector4f*)(v0 + v) - o; } else { o = Column(o0[v].x, o0[v].y, o0[v].z); d = Column(v0[v].x, v0[v].y, v0[v].z) - o; }
                    Vector4f l = o.InterleaveLow(o), h = o.InterleaveHigh(o), at = m[0] * l.InterleaveLow(l) + m[1] * l.InterleaveHigh(l) + m[2] * h.InterleaveLow(h) + m[3]; l = d.InterleaveLow(d); h = d.InterleaveHigh(d); Vector4f go = at + m[0] * l.InterleaveLow(l) + m[1] * l.InterleaveHigh(l) + m[2] * h.InterleaveLow(h);
                    ((Vector4f*)p0)[v] = at; ((Vector4f*)s0)[v] = go; Put(p0 + v * 4, posed3 + v); Put(s0 + v * 4, shown3 + v); *c = d * d; s0[v * 4 + 3] = r[0] + r[1] + r[2] >= 1e-10f ? 1f : 0f;
                }
                for (int f = 0; f < faces; f += 4)
                {
                    int some = Math.Min(4, faces - f);
                    for (int k = 0; k < 4; k++)
                    {
                        int* at = corner0 + (f + (k < some ? k : 0)) * 3; Vector4f p = ((Vector4f*)p0)[at[0]], s = ((Vector4f*)s0)[at[0]];
                        c[k] = ((Vector4f*)p0)[at[1]] - p; c[4 + k] = ((Vector4f*)p0)[at[2]] - p; c[8 + k] = ((Vector4f*)s0)[at[1]] - s; c[12 + k] = ((Vector4f*)s0)[at[2]] - s;
                    }
                    Swap(c); Swap(c + 4); Swap(c + 8); Swap(c + 12); Vector4f x = c[1] * c[6] - c[2] * c[5], y = c[2] * c[4] - c[0] * c[6], z = c[0] * c[5] - c[1] * c[4];
                    c[0] = x; c[1] = y; c[2] = z; c[3] = (x * x + y * y + z * z).Sqrt(); x = c[9] * c[14] - c[10] * c[13]; y = c[10] * c[12] - c[8] * c[14]; z = c[8] * c[13] - c[9] * c[12]; c[4] = x; c[5] = y; c[6] = z; c[7] = zero; Swap(c); Swap(c + 4);
                    for (int k = 0; k < some; k++) { ((Vector4f*)fb)[f + k] = c[k]; ((Vector4f*)fa)[f + k] = c[4 + k]; }
                }
                for (int h = 0, k = 0; h < heads; h++) { Vector4f b = zero, a = zero; for (int end = start0[h + 1]; k < end; k++) { int f = faces0[k]; b += ((Vector4f*)fb)[f]; a += ((Vector4f*)fa)[f]; } ((Vector4f*)b0)[h] = b; ((Vector4f*)a0)[h] = a; }
                Vector4f fifth = new Vector4f(.15f), four = new Vector4f(4f), two = new Vector4f(2f), cent = new Vector4f(.01f), little = new Vector4f(1e-12f), least = new Vector4f(1e-10f), far = new Vector4f(9f), near9 = new Vector4f(-9f);
                for (int i = 0; i < touched; i += 4)
                {
                    int some = Math.Min(4, touched - i);
                    for (int k = 0; k < 4; k++)
                    {
                        int e = i + (k < some ? k : 0), v = touched0[e], h = head0[e]; Vector4f* m = (Vector4f*)(map0 + v * 16); c[k] = ((Vector4f*)b0)[h]; c[4 + k] = ((Vector4f*)a0)[h]; c[8 + k] = m[0]; c[12 + k] = m[1]; c[16 + k] = m[2];
                        c[20 + k] = new Vector4f(n0[v].x, n0[v].y, n0[v].z, s0[v * 4 + 3]);
                    }
                    for (int j = 0; j < 24; j += 4) Swap(c + j); Vector4f bx = c[0], by = c[1], bz = c[2], sum = c[3], ax = c[4], ay = c[5], az = c[6], nx = c[20], ny = c[21], nz = c[22], moved = c[23];
                    Vector4f xx = c[8], xy = c[9], xz = c[10], yx = c[12], yy = c[13], yz = c[14], zx = c[16], zy = c[17], zz = c[18];
                    Vector4f bl = (bx * bx + by * by + bz * bz).Sqrt(), al = (ax * ax + ay * ay + az * az).Sqrt(), sure = ((bl.Min(al) / sum.Max(tiny) - fifth) * four).Max(zero).Min(one); bl = one / bl.Max(tiny); al = one / al.Max(tiny);
                    bx *= bl; by *= bl; bz *= bl; ax *= al; ay *= al; az *= al; Vector4f co = bx * ax + by * ay + bz * az; sure *= (two * co).Max(zero).Min(one);
                    Vector4f sx = xx * nx + yx * ny + zx * nz, sy = xy * nx + yy * ny + zy * nz, sz = xz * nx + yz * ny + zz * nz, length = (sx * sx + sy * sy + sz * sz).Sqrt(), part = one / length.Max(least); sx *= part; sy *= part; sz *= part;
                    Vector4f vx = by * az - bz * ay, vy = bz * ax - bx * az, vz = bx * ay - by * ax, t = (vx * sx + vy * sy + vz * sz) / (one + co).Max(cent), rest = one - sure;
                    Vector4f tx = sx * rest + (sx * co + (vy * sz - vz * sy) + vx * t) * sure, ty = sy * rest + (sy * co + (vz * sx - vx * sz) + vy * t) * sure, tz = sz * rest + (sz * co + (vx * sy - vy * sx) + vz * t) * sure, tl = tx * tx + ty * ty + tz * tz;
                    Vector4f ok = moved * (sure * huge).Max(zero).Min(one) * ((length - least) * huge).Max(zero).Min(one) * ((tl - cent) * huge).Max(zero).Min(one); t = length / tl.Max(cent).Sqrt(); tx *= t; ty *= t; tz *= t;
                    Vector4f cx = yy * zz - yz * zy, cy = yz * zx - yx * zz, cz = yx * zy - yy * zx, det = xx * cx + xy * cy + xz * cz, size = (xx * xx + xy * xy + xz * xz) * (yx * yx + yy * yy + yz * yz) * (zx * zx + zy * zy + zz * zz), good = ((det * det - size * little) * huge).Max(zero).Min(one);
                    part = good / (det * good + (one - good)); ok *= good;
                    c[0] = nx + (((tx * cx + ty * cy + tz * cz) * part).Max(near9).Min(far) - nx) * ok; c[1] = ny + (((tx * (zy * xz - zz * xy) + ty * (zz * xx - zx * xz) + tz * (zx * xy - zy * xx)) * part).Max(near9).Min(far) - ny) * ok;
                    c[2] = nz + (((tx * (xy * yz - xz * yy) + ty * (xz * yx - xx * yz) + tz * (xx * yy - xy * yx)) * part).Max(near9).Min(far) - nz) * ok; c[3] = zero; Swap(c);
                    for (int k = 0; k < some; k++) Put(r + k * 4, w0 + touched0[i + k]);
                }
            }
        }
    }
}
