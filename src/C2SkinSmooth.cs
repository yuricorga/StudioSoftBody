using System;
using System.Collections.Generic;

namespace StudioSoftBody
{
    // Evens out the dent around a pressing hand. Each skin row is moved by its own amount
    // (the tissue under it, then pushed out of the fingers or carried under a finger it lies
    // over), so neighbours can disagree by millimetres and the dent shows spikes and facets.
    // Here the displacement of rows in contact is relaxed toward the mean of their neighbours a
    // few times, and the fingers push the rows out again after each pass: the skin then wraps
    // each finger in a rounded channel. Rows that share a position (UV seams) are welded, so a
    // seam never opens. Only the displacement is smoothed, never the body's own shape.
    internal sealed class C2SkinSmooth
    {
        internal static int Passes = 3;
        internal static float Strength = .5f;           // share of the neighbour mean taken per pass
        internal static float ActiveDelta = .0003f;     // rows displaced less than this stay as they are (with their neighbours' help)

        readonly int[] rows;            // smoothed render rows (simulated skin), one per weld group: the first row
        readonly int[][] groupRows;     // all rows of each weld group
        readonly int[] adjStart, adj;   // welded neighbour groups (CSR)
        readonly int[] groupOfRow;      // render row -> group, or -1
        readonly float[] delta, next;
        readonly bool[] active;
        readonly int[] activeList; int activeCount;

        // rowCount: render rows; triangles: render faces; simulated: rows that are breast skin;
        // bind: bind positions of every render row (welding key).
        internal C2SkinSmooth(int rowCount, int[] triangles, bool[] simulated, float[] bind)
        {
            groupOfRow = new int[rowCount]; for (int i = 0; i < rowCount; ++i) groupOfRow[i] = -1;
            var key = new Dictionary<long, int>(); var groups = new List<List<int>>();
            for (int r = 0; r < rowCount; ++r)
            {
                if (!simulated[r]) continue;
                long k = Quant(bind[r * 3]) * 73856093L ^ Quant(bind[r * 3 + 1]) * 19349663L ^ Quant(bind[r * 3 + 2]) * 83492791L;
                int g;
                if (!key.TryGetValue(k, out g)) g = -1;
                else
                {
                    int first = groups[g][0];
                    float dx = bind[first * 3] - bind[r * 3], dy = bind[first * 3 + 1] - bind[r * 3 + 1], dz = bind[first * 3 + 2] - bind[r * 3 + 2];
                    if (dx * dx + dy * dy + dz * dz > 1e-12f) g = -1;
                }
                if (g < 0) { g = groups.Count; groups.Add(new List<int>()); if (!key.ContainsKey(k)) key[k] = g; }
                groups[g].Add(r); groupOfRow[r] = g;
            }
            int n = groups.Count; rows = new int[n]; groupRows = new int[n][];
            for (int g = 0; g < n; ++g) { groupRows[g] = groups[g].ToArray(); rows[g] = groupRows[g][0]; }
            var neighbours = new HashSet<long>();
            for (int t = 0; t + 2 < triangles.Length; t += 3)
                for (int j = 0; j < 3; ++j)
                {
                    int a = groupOfRow[triangles[t + j]], b = groupOfRow[triangles[t + (j + 1) % 3]];
                    if (a < 0 || b < 0 || a == b) continue;
                    neighbours.Add(((long)a << 32) | (uint)b); neighbours.Add(((long)b << 32) | (uint)a);
                }
            int[] degree = new int[n + 1]; foreach (long e in neighbours) ++degree[(int)(e >> 32)];
            adjStart = new int[n + 1]; for (int g = 0; g < n; ++g) adjStart[g + 1] = adjStart[g] + degree[g];
            adj = new int[neighbours.Count]; int[] fill = new int[n];
            foreach (long e in neighbours) { int a = (int)(e >> 32), b = (int)(e & 0xffffffff); adj[adjStart[a] + fill[a]++] = b; }
            delta = new float[n * 3]; next = new float[n * 3]; active = new bool[n]; activeList = new int[n];
        }
        static long Quant(float x) { return (long)Math.Round(x * 1e5); }


        // Re-applies the finger push to the first `count` rows of ids (nodes: their solver node).
        internal delegate void Projector(float[] output, int[] ids, int[] nodes, int count);
        int[] projIds = new int[0], projNodes = new int[0];

        // output/native: render-layout world positions. rowNodes: solver node of each render row.
        // project runs after every pass, on the smoothed rows only. Returns the rows it smoothed.
        // Many passes over the whole skin (small volume): the fingers push back only after every
        // few passes, and not at all when nothing is near.
        internal static int PushEvery = 4;
        internal int ApplyWide(float[] output, float[] native, int[] rowNodes, Projector project, int passes)
        {
            if (C2Vectors.On)
            {
                C2SkinLanes l = Lanes; l.PickAll(); l.Take(output, native); if (l.Most() < ActiveDelta) return 0; l.Pushable(rowNodes);
                for (int done = 0; done < passes; )
                {
                    int some = project == null ? passes : Math.Min(PushEvery, passes - done); l.Mean(Strength, some); done += some; if (project == null) break;
                    l.Give(output, native, false); project(output, l.Rows, l.Nodes, l.Pushed); l.Take(output, native);
                }
                l.Give(output, native, true); return l.Picked;
            }
            int n = rows.Length; bool moved = false; float[] d = delta, to = next; float lim = ActiveDelta * ActiveDelta;
            for (int g = 0; g < n; ++g)
            {
                int o = rows[g] * 3, q = g * 3;
                float dx = output[o] - native[o], dy = output[o + 1] - native[o + 1], dz = output[o + 2] - native[o + 2];
                d[q] = dx; d[q + 1] = dy; d[q + 2] = dz; moved |= dx * dx + dy * dy + dz * dz >= lim;
            }
            if (!moved) return 0;
            int pc = 0;
            if (project != null)
            {
                if (projIds.Length < n) { projIds = new int[n]; projNodes = new int[n]; }
                for (int g = 0; g < n; ++g) { int r = rows[g]; if (rowNodes[r] < 0) continue; projIds[pc] = r; projNodes[pc] = rowNodes[r]; ++pc; }
            }
            int[] start = adjStart, near = adj; float keep = 1f - Strength;
            for (int pass = 1; pass <= passes; ++pass)
            {
                for (int g = 0, k = 0; g < n; ++g)
                {
                    int e = start[g + 1], c = e - k, q = g * 3;
                    if (c == 0) { to[q] = d[q]; to[q + 1] = d[q + 1]; to[q + 2] = d[q + 2]; continue; }
                    float mx = 0, my = 0, mz = 0;
                    for (; k < e; ++k) { int h = near[k] * 3; mx += d[h]; my += d[h + 1]; mz += d[h + 2]; }
                    float w = Strength / c;
                    to[q] = keep * d[q] + w * mx; to[q + 1] = keep * d[q + 1] + w * my; to[q + 2] = keep * d[q + 2] + w * mz;
                }
                { float[] t = d; d = to; to = t; }
                if (project == null ? pass < passes : pass % PushEvery != 0 && pass < passes) continue;
                if (project != null)
                {
                    for (int g = 0; g < n; ++g) { int o = rows[g] * 3, q = g * 3; output[o] = native[o] + d[q]; output[o + 1] = native[o + 1] + d[q + 1]; output[o + 2] = native[o + 2] + d[q + 2]; }
                    project(output, projIds, projNodes, pc);
                    for (int g = 0; g < n; ++g) { int o = rows[g] * 3, q = g * 3; d[q] = output[o] - native[o]; d[q + 1] = output[o + 1] - native[o + 1]; d[q + 2] = output[o + 2] - native[o + 2]; }
                }
            }
            for (int g = 0; g < n; ++g)
            {
                int q = g * 3; float dx = d[q], dy = d[q + 1], dz = d[q + 2];
                foreach (int r in groupRows[g]) { int o = r * 3; output[o] = native[o] + dx; output[o + 1] = native[o + 1] + dy; output[o + 2] = native[o + 2] + dz; }
            }
            return n;
        }

        // The last word on the butt's and thighs' skin: rounds of pushing it out of what touches it and smoothing,
        // and smoothing at the end. It may then lie a little inside what presses it, which that hides; a push at
        // the end would leave every row where it happened to be pushed, and the skin in spikes.
        internal void Settle(float[] output, float[] native, int[] rowNodes, Projector project, int rounds, int passes, int last, C2WorkerPool pool)
        {
            int n = rows.Length, pc = 0; if (projIds.Length < n) { projIds = new int[n]; projNodes = new int[n]; }
            for (int g = 0; g < n; ++g) { int r = rows[g]; if (rowNodes[r] < 0) continue; projIds[pc] = r; projNodes[pc] = rowNodes[r]; ++pc; }
            if (C2Vectors.On)
            {
                C2SkinLanes l = Lanes; project(output, projIds, projNodes, pc); l.TakeAll(output, native); l.Pick(C2SkinLanes.Rings((2 * passes + last + EndPasses) * Strength)); l.Pushable(rowNodes); l.Begin();
                for (int round = 0; round < rounds; ++round)
                {
                    if (round > 0) { project(output, l.Rows, l.Nodes, l.Pushed); l.Take(output, native); }
                    if (round + 1 < rounds) { l.Mean(Strength, passes); l.Give(output, native, false); continue; }
                    float amount = (last + Math.Min(DeepMost, Math.Max(0f, l.Most() - DeepFrom) * DeepPasses)) * Strength; l.Widen(C2SkinLanes.Rings(amount + (2 * passes + EndPasses) * Strength)); l.Spread(amount); l.Mean(Strength, EndPasses);
                }
                l.Calm(StandOut, CalmPasses); l.Give(output, native, true); return;
            }
            if (meanBody == null) { meanBody = MeanRows; from = delta; into = next; }
            for (int round = 0; round < rounds; ++round)
            {
                project(output, projIds, projNodes, pc);
                for (int g = 0; g < n; ++g) { int o = rows[g] * 3, q = g * 3; from[q] = output[o] - native[o]; from[q + 1] = output[o + 1] - native[o + 1]; from[q + 2] = output[o + 2] - native[o + 2]; }
                bool end = round + 1 == rounds; if (end)
                { float most = 0f; for (int g = 0; g < n; ++g) { int q = g * 3; most = Math.Max(most, from[q] * from[q] + from[q + 1] * from[q + 1] + from[q + 2] * from[q + 2]); } Spread(n, (last + Math.Min(DeepMost, Math.Max(0f, (float)Math.Sqrt(most) - DeepFrom) * DeepPasses)) * Strength, pool); }
                for (int pass = end ? EndPasses : passes; pass > 0; --pass) { if (pool != null) pool.For(n, 512, meanBody); else meanBody(0, n, 0); float[] t = from; from = into; into = t; }
                for (int g = 0; g < n; ++g) { int o = rows[g] * 3, q = g * 3; output[o] = native[o] + from[q]; output[o + 1] = native[o + 1] + from[q + 1]; output[o + 2] = native[o + 2] + from[q + 2]; }
            }
            Calm(n); for (int g = 0; g < n; ++g) { int o = rows[g] * 3, q = g * 3; output[o] = native[o] + from[q]; output[o + 1] = native[o + 1] + from[q + 1]; output[o + 2] = native[o + 2] + from[q + 2]; }
            for (int g = 0; g < n; ++g) { int[] rs = groupRows[g]; int q = g * 3; for (int i = 1; i < rs.Length; ++i) { int o = rs[i] * 3; output[o] = native[o] + from[q]; output[o + 1] = native[o + 1] + from[q + 1]; output[o + 2] = native[o + 2] + from[q + 2]; } }
        }
        // The same without anything touching: only what stands out.
        internal void Limit(float[] output, float[] native)
        {
            if (C2Vectors.On) { C2SkinLanes l = Lanes; l.TakeAll(output, native); l.Pick(0); if (l.Calm(StandOut, CalmPasses)) l.Give(output, native, true); return; }
            int n = rows.Length; if (meanBody == null) { meanBody = MeanRows; from = delta; into = next; }
            for (int g = 0; g < n; ++g) { int o = rows[g] * 3, q = g * 3; from[q] = output[o] - native[o]; from[q + 1] = output[o + 1] - native[o + 1]; from[q + 2] = output[o + 2] - native[o + 2]; }
            if (!Calm(n)) return;
            for (int g = 0; g < n; ++g) { int q = g * 3; foreach (int r in groupRows[g]) { int o = r * 3; output[o] = native[o] + from[q]; output[o + 1] = native[o + 1] + from[q + 1]; output[o + 2] = native[o + 2] + from[q + 2]; } }
        }
        C2SkinLanes lanes; C2SkinLanes Lanes { get { return lanes ?? (lanes = new C2SkinLanes(rows, groupRows, adjStart, adj)); } } // the same with vector instructions
        // Where a point still stands out from the ones around it by more than StandOut, it and they are relaxed on, and nothing else.
        internal static float StandOut = .0004f; internal static int CalmPasses = 100; int[] mark = new int[0]; int stamp;
        bool Calm(int n)
        {
            if (mark.Length < n) { mark = new int[n]; stamp = 0; } float[] d = from, to = into; int[] start = adjStart, near = adj, list = activeList; float limit = StandOut * StandOut; int count = -1;
            for (int pass = 0; pass < CalmPasses; ++pass)
            {
                int found = 0, looked = count < 0 ? n : count; ++stamp; int[] next = calmList; if (next.Length < n) calmList = next = new int[n];
                for (int i = 0; i < looked; ++i)
                {
                    int g = count < 0 ? i : list[i], s = start[g], e = start[g + 1], q = g * 3; if (e == s) continue; float mx = 0, my = 0, mz = 0, w = 1f / (e - s);
                    for (int k = s; k < e; ++k) { int h = near[k] * 3; mx += d[h]; my += d[h + 1]; mz += d[h + 2]; }
                    mx = mx * w - d[q]; my = my * w - d[q + 1]; mz = mz * w - d[q + 2]; if (mx * mx + my * my + mz * mz < limit) continue;
                    if (mark[g] != stamp) { mark[g] = stamp; next[found++] = g; }
                    for (int k = s; k < e; ++k) { int h = near[k]; if (mark[h] != stamp) { mark[h] = stamp; next[found++] = h; } for (int j = start[h]; j < start[h + 1]; ++j) { int f = near[j]; if (mark[f] != stamp) { mark[f] = stamp; next[found++] = f; } } }
                }
                if (found == 0) return pass > 0; calmList = list; list = next; count = found;
                for (int i = 0; i < found; ++i)
                {
                    int g = list[i], s = start[g], e = start[g + 1], q = g * 3; float mx = 0, my = 0, mz = 0, w = .6f / Math.Max(1, e - s); if (e == s) { to[q] = d[q]; to[q + 1] = d[q + 1]; to[q + 2] = d[q + 2]; continue; }
                    for (int k = s; k < e; ++k) { int h = near[k] * 3; mx += d[h]; my += d[h + 1]; mz += d[h + 2]; }
                    to[q] = .4f * d[q] + w * mx; to[q + 1] = .4f * d[q + 1] + w * my; to[q + 2] = .4f * d[q + 2] + w * mz;
                }
                for (int i = 0; i < found; ++i) { int q = list[i] * 3; d[q] = to[q]; d[q + 1] = to[q + 1]; d[q + 2] = to[q + 2]; }
            }
            return true;
        }
        int[] calmList = new int[0];
        // A deep dent takes wider smoothing: passes per metre over DeepFrom.
        internal static float DeepFrom = .03f, DeepPasses = 2500f, DeepMost = 80f;
        // Smooths `from` as far as amount / Strength passes of MeanRows would, in about the root of as many: a stabilized
        // long step (Runge-Kutta-Legendre). What is left of the finest ripples is for the few plain passes after it.
        internal static int EndPasses = 4; C2WorkerPool.Body longBody; float[] older; float longA, longB, longC;
        void Spread(int n, float amount, C2WorkerPool pool)
        {
            if (!(amount > 0f)) return; int stages = Math.Max(1, (int)Math.Ceiling((Math.Sqrt(1f + 8f * amount) - 1f) * .5f)); float one = 2f * amount / (stages * stages + stages);
            if (longBody == null) { longBody = LongRows; older = new float[delta.Length]; }
            for (int j = 1; j <= stages; ++j)
            {
                longA = j == 1 ? 1f : (2f * j - 1f) / j; longB = j == 1 ? 0f : (1f - j) / j; longC = longA * one;
                if (pool != null) pool.For(n, 512, longBody); else longBody(0, n, 0);
                float[] t = older; older = from; from = into; into = t;
            }
        }
        void LongRows(int begin, int end, int chunk)
        {
            float[] d = from, to = into, was = older; int[] start = adjStart, near = adj; float a = longA - longC, b = longB;
            for (int g = begin, k = adjStart[begin]; g < end; ++g)
            {
                int e = start[g + 1], c = e - k, q = g * 3; if (c == 0) { to[q] = d[q]; to[q + 1] = d[q + 1]; to[q + 2] = d[q + 2]; continue; }
                float mx = 0, my = 0, mz = 0; for (; k < e; ++k) { int h = near[k] * 3; mx += d[h]; my += d[h + 1]; mz += d[h + 2]; }
                float w = longC / c; to[q] = a * d[q] + b * was[q] + w * mx; to[q + 1] = a * d[q + 1] + b * was[q + 1] + w * my; to[q + 2] = a * d[q + 2] + b * was[q + 2] + w * mz;
            }
        }
        C2WorkerPool.Body meanBody; float[] from, into;
        void MeanRows(int begin, int end, int chunk)
        {
            float[] d = from, to = into; int[] start = adjStart, near = adj; float keep = 1f - Strength;
            for (int g = begin, k = adjStart[begin]; g < end; ++g)
            {
                int e = start[g + 1], c = e - k, q = g * 3; if (c == 0) { to[q] = d[q]; to[q + 1] = d[q + 1]; to[q + 2] = d[q + 2]; continue; }
                float mx = 0, my = 0, mz = 0; for (; k < e; ++k) { int h = near[k] * 3; mx += d[h]; my += d[h + 1]; mz += d[h + 2]; }
                float w = Strength / c; to[q] = keep * d[q] + w * mx; to[q + 1] = keep * d[q + 1] + w * my; to[q + 2] = keep * d[q + 2] + w * mz;
            }
        }

        // Which points of a coarse surface each skin row follows, and how much: every row's own three shares, averaged over the
        // skin within reach (along the skin, nearer counts more). A row that follows one flat triangle shows its edges as cracks.
        // corner, share: three per entry of ids. Out: for entry i, start[i]..start[i + 1] of points and parts.
        internal void Blend(int[] ids, int[] corner, float[] share, int points, float[] bind, int[] triangles, float reach, out int[] start, out int[] point, out float[] part)
        {
            int n = rows.Length; int[] entry = new int[n]; for (int g = 0; g < n; ++g) entry[g] = -1; for (int i = 0; i < ids.Length; ++i) if (entry[groupOfRow[ids[i]]] < 0) entry[groupOfRow[ids[i]]] = i;
            float[] area = new float[n];
            for (int t = 0; t + 2 < triangles.Length; t += 3)
            {
                int a = triangles[t] * 3, b = triangles[t + 1] * 3, c = triangles[t + 2] * 3; float ux = bind[b] - bind[a], uy = bind[b + 1] - bind[a + 1], uz = bind[b + 2] - bind[a + 2], vx = bind[c] - bind[a], vy = bind[c + 1] - bind[a + 1], vz = bind[c + 2] - bind[a + 2], x = uy * vz - uz * vy, y = uz * vx - ux * vz, z = ux * vy - uy * vx, size = (float)Math.Sqrt(x * x + y * y + z * z);
                for (int j = 0; j < 3; ++j) { int g = groupOfRow[triangles[t + j]]; if (g >= 0) area[g] += size; }
            }
            int[] seen = new int[n]; float[] sum = new float[points]; var used = new List<int>(); var queue = new List<int>(); int[][] listP = new int[n][]; float[][] listW = new float[n][]; int total = 0;
            for (int g = 0; g < n; ++g)
            {
                queue.Clear(); used.Clear(); queue.Add(g); seen[g] = g + 1; int o = rows[g] * 3; float all = 0f;
                for (int head = 0; head < queue.Count; ++head)
                {
                    int h = queue[head], p = rows[h] * 3; float x = bind[p] - bind[o], y = bind[p + 1] - bind[o + 1], z = bind[p + 2] - bind[o + 2], far = (x * x + y * y + z * z) / (reach * reach); if (far >= 1f) continue;
                    int i = entry[h]; float w = (1f - far) * (1f - far) * (area[h] + 1e-9f);
                    if (i >= 0) for (int c = 0; c < 3; ++c) { float s = w * share[i * 3 + c]; if (s <= 0f) continue; int q = corner[i * 3 + c]; if (sum[q] == 0f) used.Add(q); sum[q] += s; all += s; }
                    for (int k = adjStart[h]; k < adjStart[h + 1]; ++k) if (seen[adj[k]] != g + 1) { seen[adj[k]] = g + 1; queue.Add(adj[k]); }
                }
                var lp = new List<int>(); var lw = new List<float>(); float kept = 0f; foreach (int q in used) { if (sum[q] > .002f * all) { lp.Add(q); lw.Add(sum[q]); kept += sum[q]; } sum[q] = 0f; }
                listP[g] = lp.ToArray(); listW[g] = lw.ToArray(); for (int k = 0; k < lw.Count; ++k) listW[g][k] /= kept;
            }
            start = new int[ids.Length + 1]; for (int i = 0; i < ids.Length; ++i) start[i + 1] = total += listP[groupOfRow[ids[i]]].Length;
            point = new int[total]; part = new float[total]; for (int i = 0; i < ids.Length; ++i) { int g = groupOfRow[ids[i]]; listP[g].CopyTo(point, start[i]); listW[g].CopyTo(part, start[i]); }
        }

        internal int Apply(float[] output, float[] native, int[] rowNodes, Projector project) { return Apply(output, native, rowNodes, project, Passes); }
        internal int Apply(float[] output, float[] native, int[] rowNodes, Projector project, int passes)
        {
            if (C2Vectors.On)
            {
                // Where nothing is displaced nothing is smoothed (as below, by what is uneven instead of by how far it moved).
                C2SkinLanes l = Lanes; l.TakeAll(output, native); l.Pick(passes + 1); if (l.Picked == 0) return 0; l.Pushable(rowNodes); l.Begin();
                for (int pass = 0; pass < passes; ++pass) { l.Mean(Strength, 1); l.Give(output, native, true); project(output, l.Rows, l.Nodes, l.Pushed); l.Take(output, native); }
                l.Give(output, native, true); return l.Picked;
            }
            int n = rows.Length; activeCount = 0;
            for (int g = 0; g < n; ++g)
            {
                int o = rows[g] * 3;
                float dx = output[o] - native[o], dy = output[o + 1] - native[o + 1], dz = output[o + 2] - native[o + 2];
                delta[g * 3] = dx; delta[g * 3 + 1] = dy; delta[g * 3 + 2] = dz;
                active[g] = false;
            }
            // Rows in contact and their neighbours (two rings), so the dent's rim is smoothed too.
            for (int g = 0; g < n; ++g)
            {
                float dx = delta[g * 3], dy = delta[g * 3 + 1], dz = delta[g * 3 + 2];
                if (dx * dx + dy * dy + dz * dz < ActiveDelta * ActiveDelta) continue;
                Mark(g);
                for (int e = adjStart[g]; e < adjStart[g + 1]; ++e) { int h = adj[e]; Mark(h); for (int f = adjStart[h]; f < adjStart[h + 1]; ++f) Mark(adj[f]); }
            }
            if (activeCount == 0) return 0;
            if (projIds.Length < activeCount) { projIds = new int[activeCount * 2]; projNodes = new int[activeCount * 2]; }
            int pc = 0;
            for (int q = 0; q < activeCount; ++q)
            { int r = rows[activeList[q]]; if (rowNodes[r] < 0) continue; projIds[pc] = r; projNodes[pc] = rowNodes[r]; ++pc; }
            for (int pass = 0; pass < passes; ++pass)
            {
                for (int q = 0; q < activeCount; ++q)
                {
                    int g = activeList[q], s = adjStart[g], e = adjStart[g + 1];
                    if (e == s) { next[g * 3] = delta[g * 3]; next[g * 3 + 1] = delta[g * 3 + 1]; next[g * 3 + 2] = delta[g * 3 + 2]; continue; }
                    float mx = 0, my = 0, mz = 0;
                    for (int k = s; k < e; ++k) { int h = adj[k]; mx += delta[h * 3]; my += delta[h * 3 + 1]; mz += delta[h * 3 + 2]; }
                    float inv = 1f / (e - s);
                    next[g * 3] = delta[g * 3] + Strength * (mx * inv - delta[g * 3]);
                    next[g * 3 + 1] = delta[g * 3 + 1] + Strength * (my * inv - delta[g * 3 + 1]);
                    next[g * 3 + 2] = delta[g * 3 + 2] + Strength * (mz * inv - delta[g * 3 + 2]);
                }
                for (int q = 0; q < activeCount; ++q)
                {
                    int g = activeList[q];
                    foreach (int r in groupRows[g])
                    {
                        int o = r * 3;
                        output[o] = native[o] + next[g * 3]; output[o + 1] = native[o + 1] + next[g * 3 + 1]; output[o + 2] = native[o + 2] + next[g * 3 + 2];
                    }
                }
                project(output, projIds, projNodes, pc);
                // Read back what the fingers left, for the next pass; seam copies follow their first row.
                for (int q = 0; q < activeCount; ++q)
                {
                    int g = activeList[q], o0 = rows[g] * 3;
                    delta[g * 3] = output[o0] - native[o0]; delta[g * 3 + 1] = output[o0 + 1] - native[o0 + 1]; delta[g * 3 + 2] = output[o0 + 2] - native[o0 + 2];
                    int[] rs = groupRows[g];
                    for (int i = 1; i < rs.Length; ++i)
                    { int o = rs[i] * 3; output[o] = native[o] + delta[g * 3]; output[o + 1] = native[o + 1] + delta[g * 3 + 1]; output[o + 2] = native[o + 2] + delta[g * 3 + 2]; }
                }
            }
            return activeCount;
        }
        void Mark(int g) { if (!active[g]) { active[g] = true; activeList[activeCount++] = g; } }
    }
}
