using System;
using Mono.Simd;

namespace StudioSoftBody
{
    // The butt's and thighs' skin in every step with the processor's vector instructions (see C2ClothPass), on one thread: the same
    // sums as the plain loops beside them, several times faster (VEC=0 tests/lower.sh runs those). Rows of four floats: x, y, z and one more.
    // Only made while C2Vectors.On.
    internal sealed unsafe class C2SkinLanes
    {
        static void Swap(Vector4f* r)
        {
            Vector4f l0 = r[0].InterleaveLow(r[2]), l1 = r[1].InterleaveLow(r[3]), h0 = r[0].InterleaveHigh(r[2]), h1 = r[1].InterleaveHigh(r[3]);
            r[0] = l0.InterleaveLow(l1); r[1] = l0.InterleaveHigh(l1); r[2] = h0.InterleaveLow(h1); r[3] = h0.InterleaveHigh(h1);
        }
        static void Put(Vector4f v, float* to) { float* r = stackalloc float[4]; *(Vector4f*)r = v; *(long*)to = *(long*)r; to[2] = r[2]; }
        static Vector4f Get(float* from, bool room) { return room ? *(Vector4f*)from : new Vector4f(from[0], from[1], from[2], 0f); }

        // C2SkinSmooth: one place per weld group. near: its neighbours (itself when it has none), over: one over how many.
        readonly int n; readonly int[] rows, start, near; readonly int[][] all; readonly float[] over; float[] from, into, older; readonly bool[] alone;
        internal C2SkinLanes(int[] rows, int[][] all, int[] start0, int[] near0)
        {
            this.rows = rows; this.all = all; n = rows.Length; start = new int[n + 1]; over = new float[n * 4]; from = new float[n * 4]; into = new float[n * 4]; older = new float[n * 4]; alone = new bool[n]; mark = new int[n]; calmMark = new int[n]; list = new int[n]; found = new int[n]; picked = new int[n]; Rows = new int[n]; Nodes = new int[n];
            var l = new System.Collections.Generic.List<int>();
            for (int g = 0; g < n; ++g)
            {
                int c = start0[g + 1] - start0[g]; alone[g] = c == 0; for (int k = start0[g]; k < start0[g + 1]; ++k) l.Add(near0[k]); if (c == 0) { l.Add(g); c = 1; }
                start[g + 1] = l.Count; for (int k = 0; k < 4; ++k) over[g * 4 + k] = 1f / c;
            }
            near = l.ToArray();
        }

        // The places being smoothed: the first Picked of picked. Smoothing changes nothing where the skin is even already, and that is
        // nine tenths of it: only what is uneven by more than Uneven, and the skin round it as far as the smoothing carries.
        // Rows, Nodes: the picked ones a finger may push (the first Pushed).
        internal const float Uneven = .00001f; internal int Picked, Pushed; internal readonly int[] Rows, Nodes; int[] picked; int edgeFrom, ringsNow;
        internal void PickAll() { for (int g = 0; g < n; ++g) picked[g] = g; Picked = n; edgeFrom = 0; ringsNow = int.MaxValue; }
        // How many rings of neighbours smoothing by amount (passes times strength) reaches.
        internal static int Rings(float amount) { return (int)Math.Ceiling(3.5f * Math.Sqrt(amount * .5f)); }
        internal void Pick(int rings)
        {
            Picked = 0; ringsNow = 0; ++stamp; float limit = Uneven * Uneven; float* r = stackalloc float[16]; Vector4f* c = (Vector4f*)r; Vector4f zero = new Vector4f(0f);
            fixed (float* f = from, o = over) fixed (int* s0 = start, n0 = near, p0 = picked, m0 = mark)
            {
                int* k = n0;
                for (int g = 0; g < n; g += 4)
                {
                    for (int j = 0; j < 4; ++j)
                    {
                        if (g + j >= n) { c[j] = zero; continue; } Vector4f sum = zero; for (int* end = n0 + s0[g + j + 1]; k < end; ++k) sum += ((Vector4f*)f)[*k];
                        c[j] = sum * ((Vector4f*)o)[g + j] - ((Vector4f*)f)[g + j];
                    }
                    Swap(c); *(Vector4f*)r = c[0] * c[0] + c[1] * c[1] + c[2] * c[2]; for (int j = 0; j < 4; ++j) if (!(r[j] < limit) && g + j < n) { m0[g + j] = stamp; p0[Picked++] = g + j; }
                }
            }
            edgeFrom = 0; Widen(rings);
        }
        // Out to so many rings (it only grows).
        internal void Widen(int rings)
        {
            for (; ringsNow < rings && edgeFrom < Picked; ++ringsNow)
            { int end = Picked; for (; edgeFrom < end; ++edgeFrom) { int g = picked[edgeFrom]; for (int k = start[g]; k < start[g + 1]; ++k) { int h = near[k]; if (mark[h] != stamp) { mark[h] = stamp; picked[Picked++] = h; } } } }
        }
        internal void Pushable(int[] rowNodes) { Pushed = 0; for (int i = 0; i < Picked; ++i) { int r = rows[picked[i]]; if (rowNodes[r] < 0) continue; Rows[Pushed] = r; Nodes[Pushed++] = rowNodes[r]; } }

        // What the skin moved off native: everywhere, or at the picked places; and that put back on it there (every: seam copies too).
        internal void TakeAll(float[] output, float[] native)
        {
            int last = output.Length / 3 - 1; fixed (float* o = output, b = native, f = from) fixed (int* r = rows) for (int g = 0; g < n; ++g) { int i = r[g] * 3; if (r[g] < last) ((Vector4f*)f)[g] = *(Vector4f*)(o + i) - *(Vector4f*)(b + i); else ((Vector4f*)f)[g] = Get(o + i, false) - Get(b + i, false); }
        }
        internal void Take(float[] output, float[] native)
        {
            int last = output.Length / 3 - 1; fixed (float* o = output, b = native, f = from) fixed (int* r = rows, p = picked) for (int q = 0; q < Picked; ++q) { int g = p[q], i = r[g] * 3; if (r[g] < last) ((Vector4f*)f)[g] = *(Vector4f*)(o + i) - *(Vector4f*)(b + i); else ((Vector4f*)f)[g] = Get(o + i, false) - Get(b + i, false); }
        }
        internal void Give(float[] output, float[] native, bool every)
        {
            int last = output.Length / 3 - 1; float* t = stackalloc float[4];
            fixed (float* o = output, b = native, f = from) fixed (int* r = rows, p = picked)
                for (int q = 0; q < Picked; ++q)
                {
                    int g = p[q], i = r[g] * 3; if (r[g] < last) *(Vector4f*)t = *(Vector4f*)(b + i) + ((Vector4f*)f)[g]; else *(Vector4f*)t = Get(b + i, false) + ((Vector4f*)f)[g]; *(long*)(o + i) = *(long*)t; o[i + 2] = t[2];
                    if (every) { int[] rs = all[g]; for (int k = 1; k < rs.Length; ++k) { i = rs[k] * 3; Put(Get(b + i, rs[k] < last) + ((Vector4f*)f)[g], o + i); } }
                }
        }
        // The largest move among the picked places.
        internal float Most()
        {
            Vector4f most = new Vector4f(0f); float* r = stackalloc float[16]; Vector4f* c = (Vector4f*)r;
            fixed (float* f = from) fixed (int* p = picked) for (int q = 0; q < Picked; q += 4) { for (int k = 0; k < 4; ++k) c[k] = ((Vector4f*)f)[p[q + k < Picked ? q + k : q]]; Swap(c); most = most.Max(c[0] * c[0] + c[1] * c[1] + c[2] * c[2]); }
            *(Vector4f*)r = most; return (float)Math.Sqrt(Math.Max(Math.Max(r[0], r[1]), Math.Max(r[2], r[3])));
        }
        // Around the picked places the skin stays as it is: the same in every copy of it.
        void Still() { Array.Copy(from, into, from.Length); Array.Copy(from, older, from.Length); }
        void Turn() { float[] t = from; from = into; into = t; }
        // C2SkinSmooth.MeanRows, passes times; Begin once after the last Take before.
        internal void Begin() { if (Picked < n) Still(); }
        internal void Mean(float strength, int passes)
        {
            Vector4f keep = new Vector4f(1f - strength), take = new Vector4f(strength), zero = new Vector4f(0f);
            for (; passes > 0; --passes, Turn())
                fixed (float* f = from, t = into, o = over) fixed (int* s0 = start, n0 = near, p = picked)
                {
                    for (int q = 0; q < Picked; ++q)
                    { int g = p[q]; Vector4f sum = zero; for (int* k = n0 + s0[g], end = n0 + s0[g + 1]; k < end; ++k) sum += ((Vector4f*)f)[*k]; ((Vector4f*)t)[g] = keep * ((Vector4f*)f)[g] + take * ((Vector4f*)o)[g] * sum; }
                }
        }
        // C2SkinSmooth.Spread.
        internal void Spread(float amount)
        {
            if (!(amount > 0f)) return; int stages = Math.Max(1, (int)Math.Ceiling((Math.Sqrt(1f + 8f * amount) - 1f) * .5f)); float one = 2f * amount / (stages * stages + stages);
            for (int j = 1; j <= stages; ++j)
            {
                float A = j == 1 ? 1f : (2f * j - 1f) / j, B = j == 1 ? 0f : (1f - j) / j, C = A * one; Vector4f a = new Vector4f(A - C), b = new Vector4f(B), c = new Vector4f(C), zero = new Vector4f(0f);
                fixed (float* f = from, t = into, w = older, o = over) fixed (int* s0 = start, n0 = near, p = picked)
                {
                    for (int q = 0; q < Picked; ++q)
                    { int g = p[q]; Vector4f sum = zero; for (int* k = n0 + s0[g], end = n0 + s0[g + 1]; k < end; ++k) sum += ((Vector4f*)f)[*k]; ((Vector4f*)t)[g] = a * ((Vector4f*)f)[g] + b * ((Vector4f*)w)[g] + c * ((Vector4f*)o)[g] * sum; }
                }
                float[] x = older; older = from; from = into; into = x;
            }
        }
        // C2SkinSmooth.Calm, over the picked places (what stands out is uneven); the places it relaxes join them. False: nothing stood out.
        int[] list, found; readonly int[] mark, calmMark; int stamp, calmStamp;
        internal bool Calm(float standOut, int passes)
        {
            float limit = standOut * standOut; float* r = stackalloc float[16]; Vector4f* c = (Vector4f*)r; Vector4f zero = new Vector4f(0f), keep = new Vector4f(.4f), take = new Vector4f(.6f); int looked = 0;
            for (int pass = 0; pass < passes; ++pass)
            {
                int count = 0, stamp = ++calmStamp;
                fixed (float* f = from, t = into, o = over) fixed (int* s0 = start, n0 = near, l0 = pass == 0 ? picked : list, f0 = found, m0 = calmMark)
                {
                    int all = pass == 0 ? Picked : looked;
                    for (int i = 0; i < all; i += 4)
                    {
                        for (int j = 0; j < 4; ++j)
                        {
                            int g = l0[i + j < all ? i + j : i]; Vector4f sum = zero; for (int* k = n0 + s0[g], end = n0 + s0[g + 1]; k < end; ++k) sum += ((Vector4f*)f)[*k];
                            c[j] = sum * ((Vector4f*)o)[g] - ((Vector4f*)f)[g];
                        }
                        Swap(c); *(Vector4f*)r = c[0] * c[0] + c[1] * c[1] + c[2] * c[2];
                        for (int j = 0; j < 4 && i + j < all; ++j)
                        {
                            if (r[j] < limit) continue; int g = l0[i + j]; if (alone[g]) continue; if (m0[g] != stamp) { m0[g] = stamp; f0[count++] = g; }
                            for (int* k = n0 + s0[g], end = n0 + s0[g + 1]; k < end; ++k) { int h = *k; if (m0[h] != stamp) { m0[h] = stamp; f0[count++] = h; } for (int* p = n0 + s0[h], stop = n0 + s0[h + 1]; p < stop; ++p) if (m0[*p] != stamp) { m0[*p] = stamp; f0[count++] = *p; } }
                        }
                    }
                    if (count == 0) return pass > 0;
                    for (int i = 0; i < count; ++i) { int g = f0[i]; Vector4f sum = zero; for (int* k = n0 + s0[g], end = n0 + s0[g + 1]; k < end; ++k) sum += ((Vector4f*)f)[*k]; ((Vector4f*)t)[g] = keep * ((Vector4f*)f)[g] + take * ((Vector4f*)o)[g] * sum; }
                    for (int i = 0; i < count; ++i) { int g = f0[i]; ((Vector4f*)f)[g] = ((Vector4f*)t)[g]; if (Picked < n && mark[g] != this.stamp) { mark[g] = this.stamp; picked[Picked++] = g; } }
                }
                int[] x = list; list = found; found = x; looked = count;
            }
            return true;
        }

        // C2SkinSmooth.Blend's sums for entry q: value (rows of four floats, by point) times part, over start[q]..start[q + 1].
        static Vector4f Sum(int from, int to, int* point, float* part, Vector4f* value, int last)
        {
            Vector4f sum = new Vector4f(0f);
            for (; from < to; from += 4)
            {
                Vector4f w = from + 3 <= last ? *(Vector4f*)(part + from) : new Vector4f(part[from], from + 1 <= last ? part[from + 1] : 0f, from + 2 <= last ? part[from + 2] : 0f, 0f), l = w.InterleaveLow(w), h = w.InterleaveHigh(w); int some = to - from;
                sum += value[point[from]] * l.InterleaveLow(l); if (some > 1) sum += value[point[from + 1]] * l.InterleaveHigh(l); if (some > 2) sum += value[point[from + 2]] * h.InterleaveLow(h); if (some > 3) sum += value[point[from + 3]] * h.InterleaveHigh(h);
            }
            return sum;
        }
        // Rows in blocks, and the points each block's blends use: where none of them moves, the block has nothing to add.
        internal sealed class Blocks
        {
            internal const int Size = 32; internal const float Least = .00001f; internal readonly int[] Start, Points;
            internal Blocks(int rows, int[] start, int[] point)
            {
                int n = (rows + Size - 1) / Size; Start = new int[n + 1]; var all = new System.Collections.Generic.List<int>(); var seen = new System.Collections.Generic.HashSet<int>();
                for (int k = 0; k < n; ++k) { seen.Clear(); for (int i = start[k * Size], end = start[Math.Min(rows, (k + 1) * Size)]; i < end; ++i) if (seen.Add(point[i])) all.Add(point[i]); Start[k + 1] = all.Count; } Points = all.ToArray();
            }
            internal bool Still(int block, float* size) { fixed (int* p = Points) for (int k = Start[block], end = Start[block + 1]; k < end; ++k) if (size[p[k]] > Least * Least) return false; return true; }
        }
        // to[row] = base[row] + on * the blend of (now - rest) by point; on: share[q], times more[row] when there is one. Rows with none keep what they have (keep) or get base.
        internal static void Blend(int[] rows, int[] start, int[] point, float[] part, float[] now, float[] rest, float[] share, float[] more, float[] under, float[] to, bool keep, Blocks blocks, ref float[] room)
        {
            int points = now.Length / 3; if (room == null || room.Length != points * 5) room = new float[points * 5]; float* t = stackalloc float[4]; int last = part.Length - 1, end = to.Length / 3 - 1;
            fixed (float* v = room, a = now, b = rest) for (int i = 0; i < points; ++i) { Vector4f x = Get(a + i * 3, i < points - 1); if (b != null) x -= Get(b + i * 3, i < points - 1); ((Vector4f*)v)[i] = x; *(Vector4f*)t = x * x; v[points * 4 + i] = t[0] + t[1] + t[2]; }
            fixed (float* v = room, w = part, u = under, o = to) fixed (int* r = rows, s = start, p = point)
                for (int q = 0; q < rows.Length; ++q)
                {
                    if ((q & Blocks.Size - 1) == 0 && blocks.Still(q / Blocks.Size, v + points * 4))
                    { int stop = Math.Min(rows.Length, q + Blocks.Size); if (!keep) for (; q < stop; ++q) { int at = r[q] * 3; *(long*)(o + at) = *(long*)(u + at); o[at + 2] = u[at + 2]; } q = stop - 1; continue; }
                    int row = r[q], i = row * 3; float on = share[q]; if (more != null) on *= more[row]; if (keep && on <= 0f) continue;
                    *(Vector4f*)t = Get(u + i, row < end) + Sum(s[q], s[q + 1], p, w, (Vector4f*)v, last) * new Vector4f(on); *(long*)(o + i) = *(long*)t; o[i + 2] = t[2];
                }
        }
        // C2LowerWaves.ShowRows. value: each point's normal, and its depth.
        internal static void Show(int[] rows, int[] start, int[] point, float[] part, float[] value, float[] depth2, float[] take, float[] skin, float[] soft, float meet, Blocks blocks)
        {
            int last = part.Length - 1, end = skin.Length / 3 - 1, count = rows.Length; float* r = stackalloc float[4 * 8]; Vector4f* c = (Vector4f*)r; Vector4f zero = new Vector4f(0f), one = new Vector4f(1f), two = new Vector4f(2f), three = new Vector4f(3f), half = new Vector4f(.5f), tiny = new Vector4f(1e-6f), huge = new Vector4f(1e30f), M = new Vector4f(meet);
            fixed (float* v = value, w = part, take0 = take, o = skin, u = soft, size = depth2) fixed (int* row0 = rows, s = start, p = point)
                for (int q = 0; q < count; q += 4)
                {
                    if ((q & Blocks.Size - 1) == 0 && blocks.Still(q / Blocks.Size, size)) { q += Blocks.Size - 4; continue; }
                    int some = Math.Min(4, count - q);
                    for (int k = 0; k < 4; ++k)
                    {
                        if (k >= some) { c[k] = c[4 + k] = zero; continue; } int row = row0[q + k], i = row * 3; c[k] = Sum(s[q + k], s[q + k + 1], p, w, (Vector4f*)v, last);
                        if (row < end) c[4 + k] = *(Vector4f*)(o + i) - *(Vector4f*)(u + i); else c[4 + k] = Get(o + i, false) - Get(u + i, false);
                    }
                    Swap(c); Swap(c + 4); Vector4f x = c[0], y = c[1], z = c[2], l = x * x + y * y + z * z, part4 = ((l - tiny) * huge).Max(zero).Min(one) / l.Max(tiny).Sqrt(), d = c[3] * (some == 4 ? *(Vector4f*)(take0 + q) : new Vector4f(take0[q], some > 1 ? take0[q + 1] : 0f, some > 2 ? take0[q + 2] : 0f, 0f));
                    x *= part4; y *= part4; z *= part4; Vector4f own = (zero - (c[4] * x + c[5] * y + c[6] * z)).Max(zero), f = (own / M).Min(one), a = own - d, e = M * f; f = f * f * (three - two * f); d = (one - f) * d + f * half * ((a * a + e * e).Sqrt() - a);
                    c[0] = x * d; c[1] = y * d; c[2] = z * d; c[3] = zero; Swap(c); for (int k = 0; k < some; ++k) { float* at = o + row0[q + k] * 3, by = r + k * 4; at[0] -= by[0]; at[1] -= by[1]; at[2] -= by[2]; }
                }
        }
        // How far in each row lies along its point's normal (value, as above): summed by point.
        internal static void Dents(int[] rows, int[] node, float[] value, float[] skin, float[] soft, float[] sum, int[] many)
        {
            int end = skin.Length / 3 - 1, count = rows.Length; float* r = stackalloc float[4 * 8]; Vector4f* c = (Vector4f*)r;
            fixed (float* v = value, o = skin, u = soft) fixed (int* row0 = rows, node0 = node)
                for (int q = 0; q < count; q += 4)
                {
                    int some = Math.Min(4, count - q);
                    for (int k = 0; k < 4; ++k) { int at = q + (k < some ? k : 0), row = row0[at], i = row * 3; if (row < end) c[k] = *(Vector4f*)(o + i) - *(Vector4f*)(u + i); else c[k] = Get(o + i, false) - Get(u + i, false); c[4 + k] = ((Vector4f*)v)[node0[at]]; }
                    Swap(c); Swap(c + 4); *(Vector4f*)r = c[0] * c[4] + c[1] * c[5] + c[2] * c[6]; for (int k = 0; k < some; ++k) { int n = node0[q + k]; sum[n] -= r[k]; many[n]++; }
                }
        }

        // C2LowerWaves' steps. state: depth and speed of each point (rows of four, the rest 0), near: as above; the others by point,
        // padded to fours. over: one over how many neighbours, 0 without.
        internal static void Waves(int count, int[] start, int[] near, float[] over, float[] spring, float[] c2, float[] w2, float[] drag, float[] dent, float[] depth, float[] speed, float viscous, float deepest, float h, int steps, ref float[] state, ref float[] after)
        {
            int padded = (count + 3) & ~3; if (state == null) { state = new float[padded * 4]; after = new float[padded * 4]; } float* r = stackalloc float[16]; Vector4f* c = (Vector4f*)r;
            Vector4f zero = new Vector4f(0f), one = new Vector4f(1f), huge = new Vector4f(1e30f), H = new Vector4f(h), visc = new Vector4f(viscous), most = new Vector4f(deepest), least = new Vector4f(-deepest);
            for (int i = 0; i < count; ++i) { state[i * 4] = depth[i]; state[i * 4 + 1] = speed[i]; }
            for (int s = 0; s < steps; ++s)
            {
                fixed (float* now = state, next = after, o0 = over, k0 = spring, c0 = c2, w0 = w2, d0 = drag, dent0 = dent) fixed (int* s0 = start, n0 = near)
                {
                    int* k = n0;
                    for (int i = 0; i < count; i += 4)
                    {
                        for (int j = 0; j < 4; ++j) { Vector4f sum = zero; if (i + j < count) for (int* end = n0 + s0[i + j + 1]; k < end; ++k) sum += ((Vector4f*)now)[*k]; c[j] = sum; }
                        Vector4f l = c[0].InterleaveLow(c[2]), m = c[1].InterleaveLow(c[3]), sumD = l.InterleaveLow(m), sumV = l.InterleaveHigh(m); Vector4f* own = (Vector4f*)now + i; l = own[0].InterleaveLow(own[2]); m = own[1].InterleaveLow(own[3]); Vector4f d = l.InterleaveLow(m), v = l.InterleaveHigh(m), part = *(Vector4f*)(o0 + i), dug = *(Vector4f*)(dent0 + i);
                        v = (v + H * (*(Vector4f*)(k0 + i) * (*(Vector4f*)(c0 + i) * (sumD * part - d) + visc * (sumV * part - v)) - *(Vector4f*)(w0 + i) * d)) / (one + *(Vector4f*)(d0 + i) * H); d += v * H;
                        Vector4f held = ((dug - d) * huge).Max(zero).Min(one) * (dug * huge).Min(one); d += held * (dug - d); v += held * (v.Max(zero) - v); // at least as deep as the dent
                        Vector4f top = most.Max(dug), past = ((d - top) * huge).Max(zero).Min(one); d = d.Min(top); v += past * (v.Min(zero) - v); past = ((least - d) * huge).Max(zero).Min(one); d = d.Max(least); v += past * (v.Max(zero) - v);
                        l = d.InterleaveLow(v); m = d.InterleaveHigh(v); *(Vector4f*)r = l; *(Vector4f*)(r + 4) = m; float* to = next + i * 4; to[0] = r[0]; to[1] = r[1]; to[4] = r[2]; to[5] = r[3]; to[8] = r[4]; to[9] = r[5]; to[12] = r[6]; to[13] = r[7];
                    }
                }
                float[] t = state; state = after; after = t;
            }
            for (int i = 0; i < count; ++i) { depth[i] = state[i * 4]; speed[i] = state[i * 4 + 1]; }
        }

        // C2LowerJiggle: every point with the ones around it. value, room: rows of four floats by point.
        internal static void Rows4(float[] v, float[] to, int count) { fixed (float* a = v, b = to) for (int i = 0; i < count; ++i) ((Vector4f*)b)[i] = Get(a + i * 3, i < count - 1); }
        internal static void Rows3(float[] v, float[] to, int count) { fixed (float* a = v, b = to) for (int i = 0; i < count; ++i) { *(long*)(b + i * 3) = *(long*)(a + i * 4); b[i * 3 + 2] = a[i * 4 + 2]; } }
        // Each toward the mean of its neighbours by share. part: each point's weight in that; over: one over its neighbours' weights (0: it keeps still); on: 1, or 0 for one that keeps still. By four.
        internal static void Toward(float[] value, float[] room, int count, int[] start, int[] near, float[] part, float[] over, float[] on, float share)
        {
            Vector4f zero = new Vector4f(0f), take = new Vector4f(share);
            fixed (float* v = value, w = room, p = part, o = over, u = on) fixed (int* s = start, n = near)
            {
                for (int i = 0; i < count; ++i) ((Vector4f*)w)[i] = ((Vector4f*)v)[i] * ((Vector4f*)p)[i];
                int* k = n; for (int i = 0; i < count; ++i) { int* end = n + s[i + 1]; Vector4f sum = zero; for (; k < end; ++k) sum += ((Vector4f*)w)[*k]; Vector4f own = ((Vector4f*)v)[i]; ((Vector4f*)v)[i] = own + take * (sum * ((Vector4f*)o)[i] - own * ((Vector4f*)u)[i]); }
            }
        }
        // Each the mean of itself and its neighbours, passes times (even). over: one over how many that is, by four.
        internal static void Means(float[] value, float[] room, int count, int[] start, int[] near, float[] over, int passes)
        {
            fixed (float* v = value, w = room, o = over) fixed (int* s = start, n = near)
            {
                float* from = v, to = w; for (int pass = 0; pass < passes; ++pass)
                { int* k = n; for (int i = 0; i < count; ++i) { int* end = n + s[i + 1]; Vector4f sum = ((Vector4f*)from)[i]; for (; k < end; ++k) sum += ((Vector4f*)from)[*k]; ((Vector4f*)to)[i] = sum * ((Vector4f*)o)[i]; } float* t = from; from = to; to = t; }
                if (from != v) for (int i = 0; i < count; ++i) ((Vector4f*)v)[i] = ((Vector4f*)w)[i];
            }
        }
        // C2LowerJiggle.Hold: does any two of ends (pairs) stand farther out of step than limit2 of their distance, squared?
        internal static bool Strained(int[] ends, float[] shift, float[] pose, float limit2)
        {
            int last = shift.Length / 3 - 1, count = ends.Length / 2; float* r = stackalloc float[4 * 8]; Vector4f* c = (Vector4f*)r; Vector4f small = new Vector4f(1e-8f), limit = new Vector4f(limit2), most = new Vector4f(-1f);
            fixed (int* e = ends) fixed (float* s = shift, p = pose)
                for (int q = 0; q < count; q += 4)
                {
                    for (int k = 0; k < 4; ++k)
                    { int* at = e + (q + k < count ? q + k : q) * 2; int a = at[0] * 3, b = at[1] * 3; if (at[0] < last && at[1] < last) { c[k] = *(Vector4f*)(s + a) - *(Vector4f*)(s + b); c[4 + k] = *(Vector4f*)(p + a) - *(Vector4f*)(p + b); } else { c[k] = Get(s + a, false) - Get(s + b, false); c[4 + k] = Get(p + a, false) - Get(p + b, false); } }
                    Swap(c); Swap(c + 4); Vector4f d = c[0] * c[0] + c[1] * c[1] + c[2] * c[2]; most = most.Max((d - small).Min(d - limit * (c[4] * c[4] + c[5] * c[5] + c[6] * c[6])));
                }
            *(Vector4f*)r = most; return r[0] > 0f || r[1] > 0f || r[2] > 0f || r[3] > 0f;
        }

        // C2FastSoftSolver.PreparePrimitiveCandidates: which of the capsules (close, of the first closeCount) come within reach of each of
        // count points from x[first] on. flags: by point (rounded up to four) times closeCount, above 0 where one does. reaches: by entry of close.
        internal static void Near(float[] x, int first, int count, float[] capsules, int[] close, float[] reaches, int closeCount, float[] flags)
        {
            int last = x.Length / 3 - 1; float* r = stackalloc float[16]; Vector4f* c = (Vector4f*)r; Vector4f zero = new Vector4f(0f), one = new Vector4f(1f); float* room = stackalloc float[closeCount * 32]; Vector4f* m = (Vector4f*)room;
            for (int w = 0; w < closeCount; ++w)
            {
                int b = close[w] * 7; float X = capsules[b + 3] - capsules[b], Y = capsules[b + 4] - capsules[b + 1], Z = capsules[b + 5] - capsules[b + 2], l = X * X + Y * Y + Z * Z; Vector4f* k = m + w * 8;
                k[0] = new Vector4f(capsules[b]); k[1] = new Vector4f(capsules[b + 1]); k[2] = new Vector4f(capsules[b + 2]); k[3] = new Vector4f(X); k[4] = new Vector4f(Y); k[5] = new Vector4f(Z); k[6] = new Vector4f(l > 1e-12f ? 1f / l : 0f); k[7] = new Vector4f(reaches[w] * reaches[w]);
            }
            fixed (float* p = x, f = flags)
                for (int i = 0; i < count; i += 4)
                {
                    for (int k = 0; k < 4; ++k) { int at = first + (i + k < count ? i + k : i); c[k] = Get(p + at * 3, at < last); } Swap(c); Vector4f px = c[0], py = c[1], pz = c[2];
                    for (int w = 0; w < closeCount; ++w)
                    {
                        Vector4f* k = m + w * 8; Vector4f ax = px - k[0], ay = py - k[1], az = pz - k[2], u = ((ax * k[3] + ay * k[4] + az * k[5]) * k[6]).Max(zero).Min(one); ax -= k[3] * u; ay -= k[4] * u; az -= k[5] * u;
                        *(Vector4f*)(f + i * closeCount + w * 4) = k[7] - (ax * ax + ay * ay + az * az);
                    }
                }
        }
    }
}
