using System;
using Mono.Simd;

namespace StudioSoftBody
{
    // The substeps of C2FastSoftSolver.SolveRegion for one region, four points, springs or volumes at a time.
    // The game's Mono works every float out as a double, one by one; its vector instructions (Mono.Simd, see
    // C2Vectors) do the same sums in about a tenth of the processor time. The physics is the solver's: only the
    // order of the springs and volumes differs a little, because the four of a batch must not share a point.
    internal sealed unsafe class C2SoftLanes
    {
        readonly int n, blocks, offset, springs, volumes; readonly float[] mass; readonly bool[] pin;
        // Per point four values, place and 1 / mass (0: held). After the points four spare ones for unused lanes.
        readonly float[] place, before, rest;
        // Per four points: 4 x, 4 y, 4 z (12 values), or one value each (4 values).
        readonly float[] speed, from, to, motion;
        readonly float[] slow, still, pull, whole, weight, share, easeLimit, limit, easing; // still: slow for the absolute damping
        // In batches of four. Springs: 8 places in 'place'; volumes: 16.
        readonly int[] springAt, springOf, volumeAt; readonly float[] springMass, springFirm, springLength, springPart, volumeRest, volumeSize, volumeGive;
        internal const float Far = 1e9f; // no limit
        float midX, midY, midZ; // near the middle of the tissue: sums are taken from here

        internal C2SoftLanes(int count, int offset, int[] edges, int[] tets, bool[] pin, float[] mass, float[] sizes)
        {
            n = count; this.offset = offset; this.pin = pin; this.mass = mass; blocks = (n + 3) / 4; int all = blocks * 4;
            place = new float[(all + 4) * 4]; before = new float[(all + 4) * 4]; rest = new float[(all + 4) * 4];
            for (int i = 0; i < n; ++i) place[i * 4 + 3] = mass[i];
            speed = new float[blocks * 12]; from = new float[blocks * 12]; to = new float[blocks * 12]; motion = new float[blocks * 12];
            slow = new float[all]; still = new float[all]; pull = new float[all]; whole = new float[all]; weight = new float[all]; share = new float[all]; easeLimit = new float[all]; limit = new float[all]; easing = new float[all]; for (int i = n; i < all; ++i) limit[i] = Far;
            springOf = Batches(edges, 2, out springs); springAt = new int[springs * 8]; springMass = new float[springs * 4]; springFirm = new float[springs * 4]; springLength = new float[springs * 4]; springPart = new float[springs * 4];
            for (int k = 0; k < springOf.Length; ++k)
            {
                int b = k / 4 * 8 + k % 4, e = springOf[k]; if (e < 0) { springAt[b] = (all + k % 4) * 4; springAt[b + 4] = (all + k % 4) * 4; continue; }
                springAt[b] = edges[e * 2] * 4; springAt[b + 4] = edges[e * 2 + 1] * 4; springMass[k] = mass[edges[e * 2]] + mass[edges[e * 2 + 1]];
            }
            int[] of = Batches(tets, 4, out volumes); volumeAt = new int[volumes * 16]; volumeRest = new float[volumes * 4]; volumeSize = new float[volumes * 4]; volumeGive = new float[volumes * 4];
            for (int k = 0; k < of.Length; ++k)
            {
                int b = k / 4 * 16 + k % 4, t = of[k]; volumeSize[k] = 1e24f; float w = 0f;
                for (int c = 0; c < 4; ++c) { volumeAt[b + c * 4] = t < 0 ? (all + c) * 4 : tets[t * 4 + c] * 4; if (t >= 0) w += mass[tets[t * 4 + c]]; }
                if (t >= 0 && w > 0f && sizes[t] > 1e-12f) volumeSize[k] = sizes[t];
            }
        }
        // Which element goes where: in their own order, each into the first open batch it shares no point with. -1: none.
        static int[] Batches(int[] list, int size, out int batches)
        {
            const int Open = 48; int count = list.Length / size; var made = new System.Collections.Generic.List<int[]>(); var open = new System.Collections.Generic.List<int[]>(); var filled = new System.Collections.Generic.List<int>();
            for (int e = 0; e < count; ++e)
            {
                int at = -1;
                for (int b = 0; b < open.Count && at < 0; ++b)
                {
                    bool free = true;
                    for (int f = 0; f < filled[b] && free; ++f) for (int c = 0; c < size && free; ++c) for (int d = 0; d < size; ++d) if (list[e * size + c] == list[open[b][f] * size + d]) { free = false; break; }
                    if (free) at = b;
                }
                if (at < 0) { if (open.Count == Open) { made.Add(open[0]); open.RemoveAt(0); filled.RemoveAt(0); } open.Add(new int[] { -1, -1, -1, -1 }); filled.Add(0); at = open.Count - 1; }
                open[at][filled[at]] = e; if (++filled[at] == 4) { made.Add(open[at]); open.RemoveAt(at); filled.RemoveAt(at); }
            }
            made.AddRange(open); batches = made.Count; int[] r = new int[batches * 4]; for (int b = 0; b < batches; ++b) Array.Copy(made[b], 0, r, b * 4, 4); return r;
        }

        // Three values a point (all points of the solver) to blocks of four points.
        void Take(float[] source, float[] blocksOf)
        {
            fixed (float* s0 = &source[offset * 3], d0 = blocksOf)
            {
                float* s = s0, d = d0;
                for (int q = blocks - 1; q > 0; --q, s += 12, d += 12)
                {
                    Vector4f a = *(Vector4f*)s, b = *(Vector4f*)(s + 3), c = *(Vector4f*)(s + 6), e = *(Vector4f*)(s + 9);
                    Vector4f l0 = a.InterleaveLow(c), l1 = b.InterleaveLow(e), h0 = a.InterleaveHigh(c), h1 = b.InterleaveHigh(e);
                    *(Vector4f*)d = l0.InterleaveLow(l1); *(Vector4f*)(d + 4) = l0.InterleaveHigh(l1); *(Vector4f*)(d + 8) = h0.InterleaveLow(h1);
                }
                for (int i = (blocks - 1) * 4; i < n; ++i) for (int c = 0; c < 3; ++c) d0[i / 4 * 12 + c * 4 + i % 4] = s0[i * 3 + c];
            }
        }
        // 'shown': the solver's own arrays hold the points as they are here. Its other functions work on those.
        bool shown, shownBefore;
        internal void In(float[] x) { In(x, place, mass); shown = true; }
        void In(float[] x, float[] four, float[] last)
        {
            fixed (float* s0 = &x[offset * 3], d0 = four, w0 = last)
            {
                float* s = s0, d = d0, w = w0; int full = (n - 1) / 4;
                for (int q = full; q > 0; --q, s += 12, d += 16, w += 4)
                {
                    Vector4f a = *(Vector4f*)s, b = *(Vector4f*)(s + 3), c = *(Vector4f*)(s + 6), e = *(Vector4f*)(s + 9);
                    Vector4f l0 = a.InterleaveLow(c), l1 = b.InterleaveLow(e), h0 = a.InterleaveHigh(c), h1 = b.InterleaveHigh(e);
                    Vector4f X = l0.InterleaveLow(l1), Y = l0.InterleaveHigh(l1), Z = h0.InterleaveLow(h1), W = *(Vector4f*)w;
                    l0 = X.InterleaveLow(Z); l1 = Y.InterleaveLow(W); h0 = X.InterleaveHigh(Z); h1 = Y.InterleaveHigh(W);
                    *(Vector4f*)d = l0.InterleaveLow(l1); *(Vector4f*)(d + 4) = l0.InterleaveHigh(l1); *(Vector4f*)(d + 8) = h0.InterleaveLow(h1); *(Vector4f*)(d + 12) = h0.InterleaveHigh(h1);
                }
                for (int i = full * 4; i < n; ++i) { d0[i * 4] = s0[i * 3]; d0[i * 4 + 1] = s0[i * 3 + 1]; d0[i * 4 + 2] = s0[i * 3 + 2]; d0[i * 4 + 3] = w0[i]; }
            }
        }
        internal void Out(float[] x) { if (!shown) Out(place, x); shown = true; }
        internal void OutBefore(float[] x) { if (!shownBefore) Out(before, x); shownBefore = true; }
        // Each point's fourth value falls on the next point's first, which is written after it.
        void Out(float[] four, float[] x)
        {
            fixed (float* s0 = four, d0 = &x[offset * 3])
            {
                float* s = s0, d = d0; for (int i = n - 1; i > 0; --i, s += 4, d += 3) *(Vector4f*)d = *(Vector4f*)s;
                d[0] = s[0]; d[1] = s[1]; d[2] = s[2];
            }
        }
        internal void OutSpeed(float[] v)
        {
            fixed (float* s = speed, d = &v[offset * 3]) { int* si = (int*)s, di = (int*)d; for (int i = 0; i < n; ++i) { if (pin[i]) continue; int b = (i >> 2) * 12 + (i & 3), a = i * 3; di[a] = si[b]; di[a + 1] = si[b + 4]; di[a + 2] = si[b + 8]; } }
        }

        // Start of a step: the points, their speeds, their animated places at the last frame and now, and the speeds of those.
        internal void Begin(float[] x, float[] v, float[] last, float[] now, float[] own)
        { In(x); Take(v, speed); Take(last, from); Take(now, to); Take(own, motion); In(now, rest, mass); shownBefore = false; midX = rest[0]; midY = rest[1]; midZ = rest[2]; }
        internal void Point(int i, float slowTo, float slowAll, float toPlace, float carried)
        { if (pin[i]) { slow[i] = 0f; still[i] = pull[i] = 1f; whole[i] = 0f; } else { slow[i] = slowTo; still[i] = slowAll; pull[i] = toPlace; whole[i] = carried; } }
        internal void Weights(float[] m) { Array.Copy(m, weight, n); }
        // What may happen to a point depends on what touches it: its share in HoldTogether, the free way of EaseBack, its limit.
        internal void State(int i, float held, float freeWay, float most, bool closesIn) { share[i] = held; easeLimit[i] = freeWay; limit[i] = most; easing[i] = closesIn ? 1f : 0f; }

        // Lengths and sizes of the animated shape, and how far each gives way in a substep of h seconds.
        internal void Rest(int[] edges, float[] firm, float[] map, float young, float lambda, float h2)
        {
            fixed (float* f = firm, m = map, sf = springFirm) fixed (int* e = edges, of = springOf)
                for (int k = springs * 4 - 1; k >= 0; --k) { int s = of[k]; if (s >= 0) sf[k] = m == null ? f[s] : f[s] * .5f * (m[offset + e[s * 2]] + m[offset + e[s * 2 + 1]]); }
            fixed (float* p = rest, l0 = springLength, part0 = springPart, firm0 = springFirm, mass0 = springMass) fixed (int* at0 = springAt)
            {
                float* l = l0, part = part0, fm = firm0, ms = mass0; int* at = at0; Vector4f one = new Vector4f(1f), stiff = new Vector4f(young * h2);
                for (int q = springs; q > 0; --q, at += 8, l += 4, part += 4, fm += 4, ms += 4)
                {
                    Vector4f d0 = *(Vector4f*)(p + at[0]) - *(Vector4f*)(p + at[4]), d1 = *(Vector4f*)(p + at[1]) - *(Vector4f*)(p + at[5]), d2 = *(Vector4f*)(p + at[2]) - *(Vector4f*)(p + at[6]), d3 = *(Vector4f*)(p + at[3]) - *(Vector4f*)(p + at[7]);
                    Vector4f a = d0.InterleaveLow(d2), b = d1.InterleaveLow(d3), X = a.InterleaveLow(b), Y = a.InterleaveHigh(b), Z = d0.InterleaveHigh(d2).InterleaveLow(d1.InterleaveHigh(d3));
                    *(Vector4f*)l = (X * X + Y * Y + Z * Z).Sqrt(); *(Vector4f*)part = one / (*(Vector4f*)ms + one / (stiff * *(Vector4f*)fm));
                }
            }
            fixed (float* p = rest, r0 = volumeRest, g0 = volumeGive, s0 = volumeSize) fixed (int* at0 = volumeAt)
            {
                float* r = r0, g = g0, s = s0; int* at = at0; Vector4f soft = new Vector4f(36f / (lambda * h2));
                for (int q = volumes; q > 0; --q, at += 16, r += 4, g += 4, s += 4)
                {
                    Vector4f o0 = *(Vector4f*)(p + at[0]), o1 = *(Vector4f*)(p + at[1]), o2 = *(Vector4f*)(p + at[2]), o3 = *(Vector4f*)(p + at[3]);
                    Vector4f d0 = *(Vector4f*)(p + at[4]) - o0, d1 = *(Vector4f*)(p + at[5]) - o1, d2 = *(Vector4f*)(p + at[6]) - o2, d3 = *(Vector4f*)(p + at[7]) - o3;
                    Vector4f a = d0.InterleaveLow(d2), b = d1.InterleaveLow(d3), x1 = a.InterleaveLow(b), y1 = a.InterleaveHigh(b), z1 = d0.InterleaveHigh(d2).InterleaveLow(d1.InterleaveHigh(d3));
                    d0 = *(Vector4f*)(p + at[8]) - o0; d1 = *(Vector4f*)(p + at[9]) - o1; d2 = *(Vector4f*)(p + at[10]) - o2; d3 = *(Vector4f*)(p + at[11]) - o3;
                    a = d0.InterleaveLow(d2); b = d1.InterleaveLow(d3); Vector4f x2 = a.InterleaveLow(b), y2 = a.InterleaveHigh(b), z2 = d0.InterleaveHigh(d2).InterleaveLow(d1.InterleaveHigh(d3));
                    d0 = *(Vector4f*)(p + at[12]) - o0; d1 = *(Vector4f*)(p + at[13]) - o1; d2 = *(Vector4f*)(p + at[14]) - o2; d3 = *(Vector4f*)(p + at[15]) - o3;
                    a = d0.InterleaveLow(d2); b = d1.InterleaveLow(d3); Vector4f x3 = a.InterleaveLow(b), y3 = a.InterleaveHigh(b), z3 = d0.InterleaveHigh(d2).InterleaveLow(d1.InterleaveHigh(d3));
                    *(Vector4f*)r = x1 * (y2 * z3 - z2 * y3) + y1 * (z2 * x3 - x2 * z3) + z1 * (x2 * y3 - y2 * x3); // six times the volume
                    *(Vector4f*)g = *(Vector4f*)s * soft;
                }
            }
        }

        // The sums BulkFrame needs: weight, both centres and the products of the offsets from them (row-major).
        internal double Sums(float alpha, double[] centre, double[] products)
        {
            Vector4f mx = new Vector4f(midX), my = new Vector4f(midY), mz = new Vector4f(midZ), al = new Vector4f(alpha), be = new Vector4f(1f - alpha), none = new Vector4f(0f);
            Vector4f m = none, cx = none, cy = none, cz = none, ux = none, uy = none, uz = none, a0 = none, a1 = none, a2 = none, a3 = none, a4 = none, a5 = none, a6 = none, a7 = none, a8 = none;
            fixed (float* p0 = place, f0 = from, t0 = to, w0 = weight)
            {
                float* p = p0, f = f0, t = t0, w = w0;
                for (int q = blocks; q > 0; --q, p += 16, f += 12, t += 12, w += 4)
                {
                    Vector4f a = *(Vector4f*)p, b = *(Vector4f*)(p + 4), c = *(Vector4f*)(p + 8), d = *(Vector4f*)(p + 12), W = *(Vector4f*)w;
                    Vector4f l0 = a.InterleaveLow(c), l1 = b.InterleaveLow(d), X = l0.InterleaveLow(l1) - mx, Y = l0.InterleaveHigh(l1) - my, Z = a.InterleaveHigh(c).InterleaveLow(b.InterleaveHigh(d)) - mz;
                    Vector4f U = be * *(Vector4f*)f + al * *(Vector4f*)t - mx, V = be * *(Vector4f*)(f + 4) + al * *(Vector4f*)(t + 4) - my, T = be * *(Vector4f*)(f + 8) + al * *(Vector4f*)(t + 8) - mz;
                    m = m + W; X = X * W; Y = Y * W; Z = Z * W; cx = cx + X; cy = cy + Y; cz = cz + Z; ux = ux + U * W; uy = uy + V * W; uz = uz + T * W;
                    a0 = a0 + X * U; a1 = a1 + X * V; a2 = a2 + X * T; a3 = a3 + Y * U; a4 = a4 + Y * V; a5 = a5 + Y * T; a6 = a6 + Z * U; a7 = a7 + Z * V; a8 = a8 + Z * T;
                }
            }
            double total = Sum(m); if (!(total > 0)) return 0;
            double x = Sum(cx) / total, y = Sum(cy) / total, z = Sum(cz) / total, u = Sum(ux) / total, v = Sum(uy) / total, s = Sum(uz) / total; double[] A = products;
            A[0] = Sum(a0) - total * x * u; A[1] = Sum(a1) - total * x * v; A[2] = Sum(a2) - total * x * s; A[3] = Sum(a3) - total * y * u; A[4] = Sum(a4) - total * y * v; A[5] = Sum(a5) - total * y * s; A[6] = Sum(a6) - total * z * u; A[7] = Sum(a7) - total * z * v; A[8] = Sum(a8) - total * z * s;
            centre[0] = x + midX; centre[1] = y + midY; centre[2] = z + midZ; centre[3] = u + midX; centre[4] = v + midY; centre[5] = s + midZ; return total;
        }
        static double Sum(Vector4f v) { return (double)v.X + v.Y + v.Z + v.W; }

        // 1. Predict: speed damped toward the body's motion, gravity, and the spring to its own place, which rides partly along with the bulk frame.
        internal void Predict(float alpha, float h, float gx, float gy, float gz, float[] B)
        {
            shown = shownBefore = false;
            Vector4f al = new Vector4f(alpha), be = new Vector4f(1f - alpha), step = new Vector4f(h), fx = new Vector4f(gx * h), fy = new Vector4f(gy * h), fz = new Vector4f(gz * h);
            Vector4f b0 = new Vector4f(B[0]), b1 = new Vector4f(B[1]), b2 = new Vector4f(B[2]), b3 = new Vector4f(B[3]), b4 = new Vector4f(B[4]), b5 = new Vector4f(B[5]), b6 = new Vector4f(B[6]), b7 = new Vector4f(B[7]), b8 = new Vector4f(B[8]), b9 = new Vector4f(B[9]), bA = new Vector4f(B[10]), bB = new Vector4f(B[11]);
            fixed (float* p0 = place, o0 = before, v0 = speed, f0 = from, t0 = to, m0 = motion, s0 = slow, a0 = still, k0 = pull, w0 = whole)
            {
                float* p = p0, o = o0, v = v0, f = f0, t = t0, m = m0; Vector4f* sl = (Vector4f*)s0, st = (Vector4f*)a0, pl = (Vector4f*)k0, wh = (Vector4f*)w0;
                for (int q = blocks; q > 0; --q, p += 16, o += 16, v += 12, f += 12, t += 12, m += 12, ++sl, ++st, ++pl, ++wh)
                {
                    Vector4f a = *(Vector4f*)p, b = *(Vector4f*)(p + 4), c = *(Vector4f*)(p + 8), d = *(Vector4f*)(p + 12);
                    *(Vector4f*)o = a; *(Vector4f*)(o + 4) = b; *(Vector4f*)(o + 8) = c; *(Vector4f*)(o + 12) = d;
                    Vector4f l0 = a.InterleaveLow(c), l1 = b.InterleaveLow(d), h0 = a.InterleaveHigh(c), h1 = b.InterleaveHigh(d), X = l0.InterleaveLow(l1), Y = l0.InterleaveHigh(l1), Z = h0.InterleaveLow(h1), W = h0.InterleaveHigh(h1);
                    Vector4f mx = *(Vector4f*)m, my = *(Vector4f*)(m + 4), mz = *(Vector4f*)(m + 8), s = *sl, r = *st;
                    a = (mx + (*(Vector4f*)v + fx - mx) * s) * r; b = (my + (*(Vector4f*)(v + 4) + fy - my) * s) * r; c = (mz + (*(Vector4f*)(v + 8) + fz - mz) * s) * r;
                    *(Vector4f*)v = a; *(Vector4f*)(v + 4) = b; *(Vector4f*)(v + 8) = c; X = X + a * step; Y = Y + b * step; Z = Z + c * step;
                    Vector4f tx = be * *(Vector4f*)f + al * *(Vector4f*)t, ty = be * *(Vector4f*)(f + 4) + al * *(Vector4f*)(t + 4), tz = be * *(Vector4f*)(f + 8) + al * *(Vector4f*)(t + 8); s = *wh; r = *pl;
                    a = tx + s * (b0 * tx + b1 * ty + b2 * tz + b9 - tx); b = ty + s * (b3 * tx + b4 * ty + b5 * tz + bA - ty); c = tz + s * (b6 * tx + b7 * ty + b8 * tz + bB - tz);
                    X = X + (a - X) * r; Y = Y + (b - Y) * r; Z = Z + (c - Z) * r;
                    l0 = X.InterleaveLow(Z); l1 = Y.InterleaveLow(W); h0 = X.InterleaveHigh(Z); h1 = Y.InterleaveHigh(W);
                    *(Vector4f*)p = l0.InterleaveLow(l1); *(Vector4f*)(p + 4) = l0.InterleaveHigh(l1); *(Vector4f*)(p + 8) = h0.InterleaveLow(h1); *(Vector4f*)(p + 12) = h0.InterleaveHigh(h1);
                }
            }
        }
        // HoldTogether: drawn to where the breast, moved as one body, would have it, from 'free' metres on.
        internal void Hold(float alpha, float[] B, float free, float strength)
        {
            shown = false;
            Vector4f al = new Vector4f(alpha), be = new Vector4f(1f - alpha), one = new Vector4f(1f), none = new Vector4f(0f), tiny = new Vector4f(1e-20f), fr = new Vector4f(free), st = new Vector4f(strength);
            Vector4f b0 = new Vector4f(B[0]), b1 = new Vector4f(B[1]), b2 = new Vector4f(B[2]), b3 = new Vector4f(B[3]), b4 = new Vector4f(B[4]), b5 = new Vector4f(B[5]), b6 = new Vector4f(B[6]), b7 = new Vector4f(B[7]), b8 = new Vector4f(B[8]), b9 = new Vector4f(B[9]), bA = new Vector4f(B[10]), bB = new Vector4f(B[11]);
            fixed (float* p0 = place, f0 = from, t0 = to, s0 = share)
            {
                float* p = p0, f = f0, t = t0, s = s0;
                for (int q = blocks; q > 0; --q, p += 16, f += 12, t += 12, s += 4)
                {
                    Vector4f a = *(Vector4f*)p, b = *(Vector4f*)(p + 4), c = *(Vector4f*)(p + 8), d = *(Vector4f*)(p + 12);
                    Vector4f l0 = a.InterleaveLow(c), l1 = b.InterleaveLow(d), h0 = a.InterleaveHigh(c), h1 = b.InterleaveHigh(d), X = l0.InterleaveLow(l1), Y = l0.InterleaveHigh(l1), Z = h0.InterleaveLow(h1), W = h0.InterleaveHigh(h1);
                    Vector4f tx = be * *(Vector4f*)f + al * *(Vector4f*)t, ty = be * *(Vector4f*)(f + 4) + al * *(Vector4f*)(t + 4), tz = be * *(Vector4f*)(f + 8) + al * *(Vector4f*)(t + 8);
                    a = b0 * tx + b1 * ty + b2 * tz + b9 - X; b = b3 * tx + b4 * ty + b5 * tz + bA - Y; c = b6 * tx + b7 * ty + b8 * tz + bB - Z;
                    d = st * *(Vector4f*)s * (one - fr / (a * a + b * b + c * c + tiny).Sqrt()).Max(none); X = X + a * d; Y = Y + b * d; Z = Z + c * d;
                    l0 = X.InterleaveLow(Z); l1 = Y.InterleaveLow(W); h0 = X.InterleaveHigh(Z); h1 = Y.InterleaveHigh(W);
                    *(Vector4f*)p = l0.InterleaveLow(l1); *(Vector4f*)(p + 4) = l0.InterleaveHigh(l1); *(Vector4f*)(p + 8) = h0.InterleaveLow(h1); *(Vector4f*)(p + 12) = h0.InterleaveHigh(h1);
                }
            }
        }

        // 2. Springs. 3. Volumes.
        internal void Elements()
        {
            shown = false;
            fixed (float* p = place, l0 = springLength, part0 = springPart) fixed (int* at0 = springAt)
            {
                float* l = l0, part = part0; int* at = at0; Vector4f tiny = new Vector4f(1e-18f);
                for (int q = springs; q > 0; --q, at += 8, l += 4, part += 4)
                {
                    float* pa = p + at[0], pb = p + at[1], pc = p + at[2], pd = p + at[3], pe = p + at[4], pf = p + at[5], pg = p + at[6], ph = p + at[7];
                    Vector4f a0 = *(Vector4f*)pa, a1 = *(Vector4f*)pb, a2 = *(Vector4f*)pc, a3 = *(Vector4f*)pd, b0 = *(Vector4f*)pe, b1 = *(Vector4f*)pf, b2 = *(Vector4f*)pg, b3 = *(Vector4f*)ph;
                    Vector4f u = a0.InterleaveLow(a2), v = a1.InterleaveLow(a3), w = a0.InterleaveHigh(a2), z = a1.InterleaveHigh(a3), ax = u.InterleaveLow(v), ay = u.InterleaveHigh(v), az = w.InterleaveLow(z), aw = w.InterleaveHigh(z);
                    u = b0.InterleaveLow(b2); v = b1.InterleaveLow(b3); w = b0.InterleaveHigh(b2); z = b1.InterleaveHigh(b3); Vector4f bx = u.InterleaveLow(v), by = u.InterleaveHigh(v), bz = w.InterleaveLow(z), bw = w.InterleaveHigh(z);
                    Vector4f dx = ax - bx, dy = ay - by, dz = az - bz, len = (dx * dx + dy * dy + dz * dz + tiny).Sqrt(), dl = (*(Vector4f*)l - len) * *(Vector4f*)part / len;
                    u = aw * dl; ax = ax + u * dx; ay = ay + u * dy; az = az + u * dz; v = bw * dl; bx = bx - v * dx; by = by - v * dy; bz = bz - v * dz;
                    u = ax.InterleaveLow(az); v = ay.InterleaveLow(aw); w = ax.InterleaveHigh(az); z = ay.InterleaveHigh(aw);
                    *(Vector4f*)pa = u.InterleaveLow(v); *(Vector4f*)pb = u.InterleaveHigh(v); *(Vector4f*)pc = w.InterleaveLow(z); *(Vector4f*)pd = w.InterleaveHigh(z);
                    u = bx.InterleaveLow(bz); v = by.InterleaveLow(bw); w = bx.InterleaveHigh(bz); z = by.InterleaveHigh(bw);
                    *(Vector4f*)pe = u.InterleaveLow(v); *(Vector4f*)pf = u.InterleaveHigh(v); *(Vector4f*)pg = w.InterleaveLow(z); *(Vector4f*)ph = w.InterleaveHigh(z);
                }
            }
            fixed (float* p = place, r0 = volumeRest, g0 = volumeGive) fixed (int* at0 = volumeAt)
            {
                float* r = r0, give = g0; int* at = at0;
                for (int q = volumes; q > 0; --q, at += 16, r += 4, give += 4)
                {
                    Vector4f a = *(Vector4f*)(p + at[0]), b = *(Vector4f*)(p + at[1]), c = *(Vector4f*)(p + at[2]), d = *(Vector4f*)(p + at[3]);
                    Vector4f u = a.InterleaveLow(c), v = b.InterleaveLow(d), w = a.InterleaveHigh(c), z = b.InterleaveHigh(d), x0 = u.InterleaveLow(v), y0 = u.InterleaveHigh(v), z0 = w.InterleaveLow(z), w0 = w.InterleaveHigh(z);
                    a = *(Vector4f*)(p + at[4]); b = *(Vector4f*)(p + at[5]); c = *(Vector4f*)(p + at[6]); d = *(Vector4f*)(p + at[7]);
                    u = a.InterleaveLow(c); v = b.InterleaveLow(d); w = a.InterleaveHigh(c); z = b.InterleaveHigh(d); Vector4f x1 = u.InterleaveLow(v), y1 = u.InterleaveHigh(v), z1 = w.InterleaveLow(z), w1 = w.InterleaveHigh(z);
                    a = *(Vector4f*)(p + at[8]); b = *(Vector4f*)(p + at[9]); c = *(Vector4f*)(p + at[10]); d = *(Vector4f*)(p + at[11]);
                    u = a.InterleaveLow(c); v = b.InterleaveLow(d); w = a.InterleaveHigh(c); z = b.InterleaveHigh(d); Vector4f x2 = u.InterleaveLow(v), y2 = u.InterleaveHigh(v), z2 = w.InterleaveLow(z), w2 = w.InterleaveHigh(z);
                    a = *(Vector4f*)(p + at[12]); b = *(Vector4f*)(p + at[13]); c = *(Vector4f*)(p + at[14]); d = *(Vector4f*)(p + at[15]);
                    u = a.InterleaveLow(c); v = b.InterleaveLow(d); w = a.InterleaveHigh(c); z = b.InterleaveHigh(d); Vector4f x3 = u.InterleaveLow(v), y3 = u.InterleaveHigh(v), z3 = w.InterleaveLow(z), w3 = w.InterleaveHigh(z);
                    Vector4f ax = x1 - x0, ay = y1 - y0, az = z1 - z0, bx = x2 - x0, by = y2 - y0, bz = z2 - z0, cx = x3 - x0, cy = y3 - y0, cz = z3 - z0;
                    Vector4f g1x = by * cz - bz * cy, g1y = bz * cx - bx * cz, g1z = bx * cy - by * cx, g2x = cy * az - cz * ay, g2y = cz * ax - cx * az, g2z = cx * ay - cy * ax, g3x = ay * bz - az * by, g3y = az * bx - ax * bz, g3z = ax * by - ay * bx;
                    Vector4f g0x = g1x + g2x + g3x, g0y = g1y + g2y + g3y, g0z = g1z + g2z + g3z; // the other way round
                    Vector4f dl = (*(Vector4f*)r - (ax * g1x + ay * g1y + az * g1z)) / (w0 * (g0x * g0x + g0y * g0y + g0z * g0z) + w1 * (g1x * g1x + g1y * g1y + g1z * g1z) + w2 * (g2x * g2x + g2y * g2y + g2z * g2z) + w3 * (g3x * g3x + g3y * g3y + g3z * g3z) + *(Vector4f*)give);
                    a = w0 * dl; x0 = x0 - a * g0x; y0 = y0 - a * g0y; z0 = z0 - a * g0z; a = w1 * dl; x1 = x1 + a * g1x; y1 = y1 + a * g1y; z1 = z1 + a * g1z;
                    a = w2 * dl; x2 = x2 + a * g2x; y2 = y2 + a * g2y; z2 = z2 + a * g2z; a = w3 * dl; x3 = x3 + a * g3x; y3 = y3 + a * g3y; z3 = z3 + a * g3z;
                    u = x0.InterleaveLow(z0); v = y0.InterleaveLow(w0); w = x0.InterleaveHigh(z0); z = y0.InterleaveHigh(w0);
                    *(Vector4f*)(p + at[0]) = u.InterleaveLow(v); *(Vector4f*)(p + at[1]) = u.InterleaveHigh(v); *(Vector4f*)(p + at[2]) = w.InterleaveLow(z); *(Vector4f*)(p + at[3]) = w.InterleaveHigh(z);
                    u = x1.InterleaveLow(z1); v = y1.InterleaveLow(w1); w = x1.InterleaveHigh(z1); z = y1.InterleaveHigh(w1);
                    *(Vector4f*)(p + at[4]) = u.InterleaveLow(v); *(Vector4f*)(p + at[5]) = u.InterleaveHigh(v); *(Vector4f*)(p + at[6]) = w.InterleaveLow(z); *(Vector4f*)(p + at[7]) = w.InterleaveHigh(z);
                    u = x2.InterleaveLow(z2); v = y2.InterleaveLow(w2); w = x2.InterleaveHigh(z2); z = y2.InterleaveHigh(w2);
                    *(Vector4f*)(p + at[8]) = u.InterleaveLow(v); *(Vector4f*)(p + at[9]) = u.InterleaveHigh(v); *(Vector4f*)(p + at[10]) = w.InterleaveLow(z); *(Vector4f*)(p + at[11]) = w.InterleaveHigh(z);
                    u = x3.InterleaveLow(z3); v = y3.InterleaveLow(w3); w = x3.InterleaveHigh(z3); z = y3.InterleaveHigh(w3);
                    *(Vector4f*)(p + at[12]) = u.InterleaveLow(v); *(Vector4f*)(p + at[13]) = u.InterleaveHigh(v); *(Vector4f*)(p + at[14]) = w.InterleaveLow(z); *(Vector4f*)(p + at[15]) = w.InterleaveHigh(z);
                }
            }
        }

        // EaseBack: against the body, a point moves at most its free way in a substep.
        internal void Ease(float h)
        {
            shown = false;
            Vector4f step = new Vector4f(h), one = new Vector4f(1f), tiny = new Vector4f(1e-20f);
            fixed (float* p0 = place, o0 = before, m0 = motion, l0 = easeLimit)
            {
                float* p = p0, o = o0, m = m0, l = l0;
                for (int q = blocks; q > 0; --q, p += 16, o += 16, m += 12, l += 4)
                {
                    Vector4f a = *(Vector4f*)p, b = *(Vector4f*)(p + 4), c = *(Vector4f*)(p + 8), d = *(Vector4f*)(p + 12), e = a - *(Vector4f*)o, f = b - *(Vector4f*)(o + 4), g = c - *(Vector4f*)(o + 8), k = d - *(Vector4f*)(o + 12);
                    Vector4f l0_ = e.InterleaveLow(g), l1 = f.InterleaveLow(k), X = l0_.InterleaveLow(l1) - *(Vector4f*)m * step, Y = l0_.InterleaveHigh(l1) - *(Vector4f*)(m + 4) * step, Z = e.InterleaveHigh(g).InterleaveLow(f.InterleaveHigh(k)) - *(Vector4f*)(m + 8) * step;
                    Vector4f back = one - (*(Vector4f*)l / (X * X + Y * Y + Z * Z + tiny).Sqrt()).Min(one), W = tiny - tiny; X = X * back; Y = Y * back; Z = Z * back;
                    e = X.InterleaveLow(Z); f = Y.InterleaveLow(W); g = X.InterleaveHigh(Z); k = Y.InterleaveHigh(W);
                    *(Vector4f*)p = a - e.InterleaveLow(f); *(Vector4f*)(p + 4) = b - e.InterleaveHigh(f); *(Vector4f*)(p + 8) = c - g.InterleaveLow(k); *(Vector4f*)(p + 12) = d - g.InterleaveHigh(k);
                }
            }
        }
        // 5. No farther from its own place than its limit; one that closes in ('easing') may be as far as it was, less 'closing', up to 'most'. Whether any was.
        internal bool Clamp(float alpha, float closing, float most)
        {
            Vector4f al = new Vector4f(alpha), be = new Vector4f(1f - alpha), one = new Vector4f(1f), tiny = new Vector4f(1e-20f), cl = new Vector4f(closing), mo = new Vector4f(most), least = one;
            fixed (float* p0 = place, o0 = before, f0 = from, t0 = to, l0 = limit, e0 = easing)
            {
                float* p = p0, o = o0, f = f0, t = t0, l = l0, ea = e0;
                for (int q = blocks; q > 0; --q, p += 16, o += 16, f += 12, t += 12, l += 4, ea += 4)
                {
                    Vector4f a = *(Vector4f*)p, b = *(Vector4f*)(p + 4), c = *(Vector4f*)(p + 8), d = *(Vector4f*)(p + 12), tx = be * *(Vector4f*)f + al * *(Vector4f*)t, ty = be * *(Vector4f*)(f + 4) + al * *(Vector4f*)(t + 4), tz = be * *(Vector4f*)(f + 8) + al * *(Vector4f*)(t + 8);
                    Vector4f u = a.InterleaveLow(c), v = b.InterleaveLow(d), X = u.InterleaveLow(v) - tx, Y = u.InterleaveHigh(v) - ty, Z = a.InterleaveHigh(c).InterleaveLow(b.InterleaveHigh(d)) - tz;
                    Vector4f g = *(Vector4f*)o, h = *(Vector4f*)(o + 4), i = *(Vector4f*)(o + 8), j = *(Vector4f*)(o + 12); u = g.InterleaveLow(i); v = h.InterleaveLow(j);
                    tx = u.InterleaveLow(v) - tx; ty = u.InterleaveHigh(v) - ty; tz = g.InterleaveHigh(i).InterleaveLow(h.InterleaveHigh(j)) - tz;
                    Vector4f most4 = (((tx * tx + ty * ty + tz * tz).Sqrt() - cl).Min(mo) * *(Vector4f*)ea).Max(*(Vector4f*)l), scale = (most4 / (X * X + Y * Y + Z * Z + tiny).Sqrt()).Min(one), W = tiny - tiny;
                    least = least.Min(scale); scale = one - scale; X = X * scale; Y = Y * scale; Z = Z * scale;
                    g = X.InterleaveLow(Z); h = Y.InterleaveLow(W); i = X.InterleaveHigh(Z); j = Y.InterleaveHigh(W);
                    *(Vector4f*)p = a - g.InterleaveLow(h); *(Vector4f*)(p + 4) = b - g.InterleaveHigh(h); *(Vector4f*)(p + 8) = c - i.InterleaveLow(j); *(Vector4f*)(p + 12) = d - i.InterleaveHigh(j);
                }
            }
            bool any = least.X < 1f || least.Y < 1f || least.Z < 1f || least.W < 1f; if (any) shown = false; return any;
        }
        // 6. Speeds, from the way made in a substep.
        internal void Speeds(float perSecond)
        {
            Vector4f r = new Vector4f(perSecond);
            fixed (float* p0 = place, o0 = before, v0 = speed)
            {
                float* p = p0, o = o0, v = v0;
                for (int q = blocks; q > 0; --q, p += 16, o += 16, v += 12)
                {
                    Vector4f a = (*(Vector4f*)p - *(Vector4f*)o) * r, b = (*(Vector4f*)(p + 4) - *(Vector4f*)(o + 4)) * r, c = (*(Vector4f*)(p + 8) - *(Vector4f*)(o + 8)) * r, d = (*(Vector4f*)(p + 12) - *(Vector4f*)(o + 12)) * r;
                    Vector4f l0 = a.InterleaveLow(c), l1 = b.InterleaveLow(d);
                    *(Vector4f*)v = l0.InterleaveLow(l1); *(Vector4f*)(v + 4) = l0.InterleaveHigh(l1); *(Vector4f*)(v + 8) = a.InterleaveHigh(c).InterleaveLow(b.InterleaveHigh(d));
                }
            }
        }
    }
}
