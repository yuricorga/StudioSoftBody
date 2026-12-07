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

        internal int GroupCount { get { return rows.Length; } }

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

        internal int Apply(float[] output, float[] native, int[] rowNodes, Projector project)
        {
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
            for (int pass = 0; pass < Passes; ++pass)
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
