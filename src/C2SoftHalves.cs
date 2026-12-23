using System;

namespace StudioSoftBody
{
    // The tissue's springs and volumes for the butt and thighs, as in C2FastSoftSolver.SolveRegion, solved in parts side by side, each region (left, right) with a pool of its own:
    // the body is cut across its width so that the parts share no point; the few elements over a cut come after them, alone.
    // The result does not depend on how many threads there are. What stays the same within a step is worked out once.
    internal sealed class C2SoftHalves : IDisposable
    {
        internal const int Parts = 2;
        // With the skin drawn beside the next solve a thread more only slows down the game: every core is busy then.
        internal static int Helpers = C2LowerBody.Overlap ? 0 : 1;
        readonly int count, offset; readonly bool[] pin; readonly float[] mass; readonly C2WorkerPool pool; readonly C2WorkerPool.Body predict, parts;
        readonly int[] edges, tets, edgeAt, tetAt, edgeStart, tetStart; readonly float[] edgePart, edgeLength, tetGive, tetVolume;
        internal readonly float[] Pull, Slow, Whole; float[] bulk; float[] x, v, before, from, to, motion, push; float h, alpha;

        internal C2SoftHalves(int count, int offset, int[] edges, int[] tets, bool[] pin, float[] mass, float[] pose)
        {
            this.count = count; this.offset = offset; this.pin = pin; this.mass = mass; pool = new C2WorkerPool(Math.Min(Helpers, C2WorkerPool.Threads), "Soft body lower half "); predict = PredictRows; parts = SolveParts; Pull = new float[count]; Slow = new float[count]; Whole = new float[count];
            // Cut where the fewest elements lie across, in the middle of them, along the axis that gives the fewest.
            int[] best = null; int least = int.MaxValue;
            for (int axis = 0; axis < 3; ++axis)
            {
                float[] key = new float[count]; int[] order = new int[count]; for (int i = 0; i < count; ++i) { key[i] = pose[(offset + i) * 3 + axis]; order[i] = i; }
                Array.Sort(key, order); int[] part = new int[count]; for (int i = 0; i < count; ++i) part[order[i]] = i * Parts / count;
                int across = 0; for (int t = 0; t < tets.Length; t += 4) if (Of(part, tets, t, 4) == Parts) ++across; if (across < least) { least = across; best = part; }
            }
            this.edges = Sorted(edges, 2, best, out edgeAt, out edgeStart); this.tets = Sorted(tets, 4, best, out tetAt, out tetStart);
            edgePart = new float[edgeAt.Length]; edgeLength = new float[edgeAt.Length]; tetGive = new float[tetAt.Length]; tetVolume = new float[tetAt.Length];
        }
        public void Dispose() { pool.Dispose(); }
        static int Of(int[] part, int[] list, int at, int size) { int p = part[list[at]]; for (int k = 1; k < size; ++k) if (part[list[at + k]] != p) return Parts; return p; }
        // The elements by part, the ones across a cut last; at: where each went.
        static int[] Sorted(int[] list, int size, int[] part, out int[] at, out int[] start)
        {
            int n = list.Length / size; int[] to = new int[list.Length]; at = new int[n]; start = new int[Parts + 2]; int next = 0;
            for (int p = 0; p <= Parts; ++p) { start[p] = next; for (int e = 0; e < n; ++e) if (Of(part, list, e * size, size) == p) { Array.Copy(list, e * size, to, next * size, size); at[e] = next++; } }
            start[Parts + 1] = next; return to;
        }
        internal void SetEdge(int e, float part, float length) { e = edgeAt[e]; edgePart[e] = part; edgeLength[e] = length; }
        internal void SetTet(int t, float give, float volume) { t = tetAt[t]; tetGive[t] = give; tetVolume[t] = volume; }
        internal void Begin(float[] x, float[] v, float[] before, float[] from, float[] to, float[] motion, float[] push, float h)
        { this.x = x; this.v = v; this.before = before; this.from = from; this.to = to; this.motion = motion; this.push = push; this.h = h; }
        internal void Predict(float alpha, float[] bulk) { this.bulk = bulk; this.alpha = alpha; pool.For(count, 512, predict); }
        void PredictRows(int begin, int end, int chunk)
        {
            float[] sx = x, sv = v, sp = before, tp = from, tc = to, tv = motion; float[] B = bulk; float step = h, al = alpha, be = 1f - alpha;
            for (int i = begin; i < end; ++i)
            {
                int a = (offset + i) * 3; sp[a] = sx[a]; sp[a + 1] = sx[a + 1]; sp[a + 2] = sx[a + 2]; push[i] = 0f;
                float gx = be * tp[a] + al * tc[a], gy = be * tp[a + 1] + al * tc[a + 1], gz = be * tp[a + 2] + al * tc[a + 2];
                if (pin[i]) { sx[a] = gx; sx[a + 1] = gy; sx[a + 2] = gz; continue; }
                if (B != null) { float w = Whole[i], tx = gx, ty = gy, tz = gz; gx += w * (B[0] * tx + B[1] * ty + B[2] * tz + B[9] - tx); gy += w * (B[3] * tx + B[4] * ty + B[5] * tz + B[10] - ty); gz += w * (B[6] * tx + B[7] * ty + B[8] * tz + B[11] - tz); }
                float slow = Slow[i], pull = Pull[i], vx = tv[a] + (sv[a] - tv[a]) * slow, vy = tv[a + 1] + (sv[a + 1] - tv[a + 1]) * slow, vz = tv[a + 2] + (sv[a + 2] - tv[a + 2]) * slow;
                sv[a] = vx; sv[a + 1] = vy; sv[a + 2] = vz; float px = sx[a] + vx * step, py = sx[a + 1] + vy * step, pz = sx[a + 2] + vz * step;
                sx[a] = px + (gx - px) * pull; sx[a + 1] = py + (gy - py) * pull; sx[a + 2] = pz + (gz - pz) * pull;
            }
        }
        // Springs, then volumes. A part may go on to its volumes while another is at its springs; the springs across a cut come before the volumes across it.
        internal void Elements() { pool.Run(Parts, Parts, parts); Edges(edgeStart[Parts], edgeStart[Parts + 1]); Tets(tetStart[Parts], tetStart[Parts + 1]); }
        void SolveParts(int begin, int end, int chunk) { for (int p = begin; p < end; ++p) { Edges(edgeStart[p], edgeStart[p + 1]); Tets(tetStart[p], tetStart[p + 1]); } }
        void Edges(int begin, int end)
        {
            float[] sx = x, inv = mass; int[] list = edges; int o = offset;
            for (int e = begin, k = begin * 2; e < end; ++e, k += 2)
            {
                float part = edgePart[e]; if (part == 0f) continue; int i = list[k], j = list[k + 1], a = (o + i) * 3, b = (o + j) * 3;
                float dx = sx[a] - sx[b], dy = sx[a + 1] - sx[b + 1], dz = sx[a + 2] - sx[b + 2], len = (float)Math.Sqrt(dx * dx + dy * dy + dz * dz); if (len < 1e-9f) continue;
                float dl = (edgeLength[e] - len) * part / len, wi = inv[i] * dl, wj = inv[j] * dl;
                sx[a] += wi * dx; sx[a + 1] += wi * dy; sx[a + 2] += wi * dz; sx[b] -= wj * dx; sx[b + 1] -= wj * dy; sx[b + 2] -= wj * dz;
            }
        }
        void Tets(int begin, int end)
        {
            float[] sx = x, inv = mass; int[] list = tets; int o = offset; const float sixth = 1f / 6f;
            for (int t = begin, k = begin * 4; t < end; ++t, k += 4)
            {
                float give = tetGive[t]; if (give < 0f) continue; int i0 = list[k], i1 = list[k + 1], i2 = list[k + 2], i3 = list[k + 3]; float w0 = inv[i0], w1 = inv[i1], w2 = inv[i2], w3 = inv[i3]; if (w0 + w1 + w2 + w3 <= 0f) continue;
                int a0 = (o + i0) * 3, a1 = (o + i1) * 3, a2 = (o + i2) * 3, a3 = (o + i3) * 3; float x0 = sx[a0], y0 = sx[a0 + 1], z0 = sx[a0 + 2];
                float e1x = sx[a1] - x0, e1y = sx[a1 + 1] - y0, e1z = sx[a1 + 2] - z0, e2x = sx[a2] - x0, e2y = sx[a2 + 1] - y0, e2z = sx[a2 + 2] - z0, e3x = sx[a3] - x0, e3y = sx[a3 + 1] - y0, e3z = sx[a3 + 2] - z0;
                float g1x = (e2y * e3z - e2z * e3y) * sixth, g1y = (e2z * e3x - e2x * e3z) * sixth, g1z = (e2x * e3y - e2y * e3x) * sixth;
                float g2x = (e3y * e1z - e3z * e1y) * sixth, g2y = (e3z * e1x - e3x * e1z) * sixth, g2z = (e3x * e1y - e3y * e1x) * sixth;
                float g3x = (e1y * e2z - e1z * e2y) * sixth, g3y = (e1z * e2x - e1x * e2z) * sixth, g3z = (e1x * e2y - e1y * e2x) * sixth;
                float g0x = -g1x - g2x - g3x, g0y = -g1y - g2y - g3y, g0z = -g1z - g2z - g3z;
                float denom = w0 * (g0x * g0x + g0y * g0y + g0z * g0z) + w1 * (g1x * g1x + g1y * g1y + g1z * g1z) + w2 * (g2x * g2x + g2y * g2y + g2z * g2z) + w3 * (g3x * g3x + g3y * g3y + g3z * g3z) + give; if (!(denom > 1e-30f)) continue;
                float dl = (tetVolume[t] - (e1x * g1x + e1y * g1y + e1z * g1z)) / denom; w0 *= dl; w1 *= dl; w2 *= dl; w3 *= dl;
                sx[a0] = x0 + w0 * g0x; sx[a0 + 1] = y0 + w0 * g0y; sx[a0 + 2] = z0 + w0 * g0z;
                sx[a1] += w1 * g1x; sx[a1 + 1] += w1 * g1y; sx[a1 + 2] += w1 * g1z; sx[a2] += w2 * g2x; sx[a2 + 1] += w2 * g2y; sx[a2 + 2] += w2 * g2z; sx[a3] += w3 * g3x; sx[a3 + 1] += w3 * g3y; sx[a3 + 2] += w3 * g3z;
            }
        }
    }
}
