using System;

namespace StudioSoftBody
{
    // A press shows as a soft dip, not a stamp. The tissue's points are about as far apart as a
    // fingertip is wide, so a light touch between them moves no point: only the drawn skin is
    // pushed out of the finger, a sharp imprint on an unmoved breast. Real skin is a stretched
    // sheet over tissue that keeps its volume: what one spot is pushed in, the sheet around it
    // follows less and less with distance. Here every row a finger pushed (the drawn skin against
    // the tissue's own result) pulls the rows around it along: a share of its push, fading to
    // nothing over a reach that grows with the push. Each row takes the strongest pull it gets,
    // never the sum (a palm is not a pile of fingers), and only what it is not pushed that way
    // already. Runs before "Smooth dents", which rounds it off. Numbers: tests/DentHarness.cs.
    internal sealed class C2DentSpread
    {
        internal static float Share = 1f;                        // of a row's push, at the row next to it, at full spread
        internal static float ReachMin = .018f, ReachMax = .035f, ReachPerDepth = 3f; // reach: min + push x this, at most max (metres)
        // Detailed fingers push fewer rows than finger capsules: each reaches farther, so the dent is as wide.
        internal static float FingerReachMin = .028f, FingerReachMax = .045f, FingerReachFrom = .003f; // fully from this depth on
        internal static float FromPush = .0002f;                // rows pushed less than this pull nothing

        readonly int[] rows;           // rows that may be pulled
        int[] src = new int[256]; float[] push = new float[256 * 4], far = new float[256]; int srcCount;
        int[] cellStart = new int[1], cellItems = new int[1], fill = new int[1]; float minX, minY, minZ, cell; int nx, ny, nz;

        internal C2DentSpread(int[] movable) { rows = movable; }
        internal int[] Rows { get { return rows; } }

        // tissue: the drawn skin before anything pushed it out of fingers; output: after. strength 0..1.
        // fingers: how deep detailed fingers lie in each row (C2FastSoftSolver.FingerDepth), or null.
        internal void Apply(float[] tissue, float[] output, float strength, float[] fingers)
        {
            if (!(strength > 0f) || rows == null) return;
            srcCount = 0; float x0 = float.MaxValue, y0 = float.MaxValue, z0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue, z1 = float.MinValue, widest = 0f;
            for (int w = 0; w < rows.Length; ++w)
            {
                int r = rows[w], i = r * 3; float dx = output[i] - tissue[i], dy = output[i + 1] - tissue[i + 1], dz = output[i + 2] - tissue[i + 2], d2 = dx * dx + dy * dy + dz * dz;
                // A detailed finger skips skin it is already in: there its depth stands for the push.
                if (fingers != null && fingers[w * 4 + 3] * fingers[w * 4 + 3] > d2) { float f = fingers[w * 4 + 3]; dx = fingers[w * 4] * f; dy = fingers[w * 4 + 1] * f; dz = fingers[w * 4 + 2] * f; d2 = dx * dx + dy * dy + dz * dz; }
                if (d2 < FromPush * FromPush) continue;
                if (srcCount == src.Length) { Array.Resize(ref src, srcCount * 2); Array.Resize(ref push, srcCount * 8); Array.Resize(ref far, srcCount * 2); }
                float d = (float)Math.Sqrt(d2);
                src[srcCount] = r; int k = srcCount * 4; push[k] = dx; push[k + 1] = dy; push[k + 2] = dz; push[k + 3] = d;
                float finger = fingers == null ? 0f : Math.Min(1f, fingers[w * 4 + 3] / FingerReachFrom);
                far[srcCount] = Math.Min(ReachMax + finger * (FingerReachMax - ReachMax), ReachMin + finger * (FingerReachMin - ReachMin) + d * ReachPerDepth); widest = Math.Max(widest, far[srcCount]); ++srcCount;
                x0 = Math.Min(x0, tissue[i]); y0 = Math.Min(y0, tissue[i + 1]); z0 = Math.Min(z0, tissue[i + 2]); x1 = Math.Max(x1, tissue[i]); y1 = Math.Max(y1, tissue[i + 1]); z1 = Math.Max(z1, tissue[i + 2]);
            }
            if (srcCount == 0) return;
            float share = Share * Math.Min(1f, strength);
            cell = widest;
            minX = x0 - cell; minY = y0 - cell; minZ = z0 - cell;
            nx = Math.Min(48, (int)((x1 - minX + cell) / cell) + 1); ny = Math.Min(48, (int)((y1 - minY + cell) / cell) + 1); nz = Math.Min(48, (int)((z1 - minZ + cell) / cell) + 1);
            int cells = nx * ny * nz;
            if (cellStart.Length < cells + 1) { cellStart = new int[cells + 1]; fill = new int[cells]; } else { Array.Clear(cellStart, 0, cells + 1); Array.Clear(fill, 0, cells); }
            if (cellItems.Length < srcCount) cellItems = new int[src.Length];
            for (int k = 0; k < srcCount; ++k) cellStart[Cell(tissue, src[k]) + 1]++;
            for (int c = 0; c < cells; ++c) cellStart[c + 1] += cellStart[c];
            if (order.Length < srcCount) { order = new int[src.Length]; keys = new float[src.Length]; }
            for (int k = 0; k < srcCount; ++k) { order[k] = k; keys[k] = -push[k * 4 + 3]; }
            Sort(keys, order, 0, srcCount - 1);
            for (int o = 0; o < srcCount; ++o) { int k = order[o], c = Cell(tissue, src[k]); cellItems[cellStart[c] + fill[c]++] = k; }

            this.tissue = tissue; this.output = output; this.share = share;
            if (pullBody == null) pullBody = PullRows;
            if (Pool != null) Pool.For(rows.Length, 256, pullBody); else pullBody(0, rows.Length, 0);
        }
        // Array.Sort wraps every number it compares in an object in the game's Mono: 20 KB a step.
        static void Sort(float[] key, int[] item, int from, int to)
        {
            while (from < to)
            {
                float pivot = key[(from + to) >> 1]; int i = from, j = to;
                while (i <= j)
                {
                    while (key[i] < pivot) ++i; while (key[j] > pivot) --j; if (i > j) break;
                    float k = key[i]; key[i] = key[j]; key[j] = k; int n = item[i]; item[i++] = item[j]; item[j--] = n;
                }
                if (j - from < to - i) { Sort(key, item, from, j); from = i; } else { Sort(key, item, i, to); to = j; }
            }
        }
        internal C2WorkerPool Pool; C2WorkerPool.Body pullBody; float[] tissue, output; float share; int[] order = new int[0]; float[] keys = new float[0];
        // Each row writes only itself and reads its sources' pushes, taken before: any split gives the same.
        void PullRows(int from, int to, int chunk)
        {
            float[] tissue = this.tissue, output = this.output; float share = this.share;
            for (int w = from; w < to; ++w)
            {
                int i = rows[w] * 3; float px = tissue[i], py = tissue[i + 1], pz = tissue[i + 2];
                int cx = (int)Math.Floor((px - minX) / cell), cy = (int)Math.Floor((py - minY) / cell), cz = (int)Math.Floor((pz - minZ) / cell);
                if (cx < -1 || cy < -1 || cz < -1 || cx > nx || cy > ny || cz > nz) continue;
                float bx = 0, by = 0, bz = 0, best = 0f;
                for (int gx = Math.Max(0, cx - 1); gx <= Math.Min(nx - 1, cx + 1); ++gx)
                    for (int gy = Math.Max(0, cy - 1); gy <= Math.Min(ny - 1, cy + 1); ++gy)
                        for (int gz = Math.Max(0, cz - 1); gz <= Math.Min(nz - 1, cz + 1); ++gz)
                        {
                            int c = (gx * ny + gy) * nz + gz;
                            for (int q = cellStart[c]; q < cellStart[c + 1]; ++q)
                            {
                                int k = cellItems[q], s = src[k] * 3;
                                float v = push[k * 4 + 3]; if (share * v <= best) break; // a cell has its strongest first
                                float ex = px - tissue[s], ey = py - tissue[s + 1], ez = pz - tissue[s + 2], reach = far[k], e2 = ex * ex + ey * ey + ez * ez;
                                if (s == i || e2 >= reach * reach) continue;
                                float u = e2 / (reach * reach), f = (1f - u) * (1f - u), m = share * v * f;
                                if (m <= best) continue;
                                best = m; float iv = m / v; bx = push[k * 4] * iv; by = push[k * 4 + 1] * iv; bz = push[k * 4 + 2] * iv;
                            }
                        }
                if (best <= 0f) continue;
                // only what the row is not pushed that way already
                float have = ((output[i] - px) * bx + (output[i + 1] - py) * by + (output[i + 2] - pz) * bz) / best;
                if (have >= best) continue;
                float add = (best - Math.Max(0f, have)) / best;
                output[i] += bx * add; output[i + 1] += by * add; output[i + 2] += bz * add;
            }
        }

        int Cell(float[] p, int r)
        {
            int i = r * 3, cx = Math.Max(0, Math.Min(nx - 1, (int)((p[i] - minX) / cell))), cy = Math.Max(0, Math.Min(ny - 1, (int)((p[i + 1] - minY) / cell))), cz = Math.Max(0, Math.Min(nz - 1, (int)((p[i + 2] - minZ) / cell)));
            return (cx * ny + cy) * nz + cz;
        }
    }
}
