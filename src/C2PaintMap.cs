using System;
using System.Collections.Generic;

namespace StudioSoftBody
{
    internal enum C2PaintTool { Softer, Firmer, Smooth, Erase, Value }
    internal enum C2PaintPreset { Even, SoftTip, FirmBase, FirmCore }

    internal sealed partial class C2PreparedNativeBank
    {
        // Every drawn skin vertex the volume carries: its id, its three points (full layout) and their shares.
        internal void SkinOfNodes(out int[] ids, out int[] nodes, out float[] shares)
        {
            int n = 0; foreach (Region r in regions) n += r.FineCount;
            ids = new int[n]; nodes = new int[n * 3]; shares = new float[n * 3]; int at = 0;
            foreach (Region r in regions)
                for (int i = 0; i < r.FineCount; ++i, ++at)
                {
                    ids[at] = r.FineIds[i];
                    for (int k = 0; k < 3; ++k) { nodes[at * 3 + k] = r.Offset + r.FineTriangles[i * 3 + k]; shares[at * 3 + k] = r.FineBary[i * 3 + k]; }
                }
        }
    }

    // The points a painted map has a value for (those of the large volume, also for small breasts):
    // where they are, which lie next to each other, which is whose counterpart in the other breast,
    // and what the brush does to their values. Numbers only. Built once per body mesh on the solver's
    // thread and not changed after, except for the scratch buffers, which are the main thread's.
    internal sealed class C2PaintMap
    {
        internal readonly int Count;
        internal readonly int[] SkinIds, SkinNodes; internal readonly float[] SkinShares;
        internal readonly int[] Side, Mirror;   // breast of each point; its counterpart in the other one
        readonly bool[] surface; readonly float[] out01, core01; // 0 at the chest .. 1 at the tip; 0 at the skin .. 1 deepest
        readonly int[] first, links, faces; readonly C2PreparedNativeBank bank;
        readonly float[] normals; float[] smoothed;

        internal C2PaintMap(C2PreparedNativeBank source, float[] bindVertices)
        {
            bank = source; Count = source.NodeCount; faces = source.DiagnosticTriangles; source.SkinOfNodes(out SkinIds, out SkinNodes, out SkinShares);
            Side = new int[Count]; Mirror = new int[Count]; surface = new bool[Count]; out01 = new float[Count]; core01 = new float[Count]; normals = new float[Count * 3];
            float[] x = new float[Count * 3]; if (!source.TryBindNodesInto(bindVertices, x)) throw new InvalidOperationException("paint points");
            foreach (int i in faces) surface[i] = true;
            C2PreparedNativeBank.SolverRegion[] regions = source.SolverRegions(); HashSet<int>[] near = new HashSet<int>[Count];
            float[] middle = new float[regions.Length];
            for (int r = 0; r < regions.Length; ++r)
            {
                C2PreparedNativeBank.SolverRegion g = regions[r]; float[] c = new float[3], p = new float[3];
                for (int i = 0; i < g.NodeCount; ++i) { int a = g.Offset + i; Side[a] = r; near[a] = new HashSet<int>(); for (int k = 0; k < 3; ++k) c[k] += x[a * 3 + k] / g.NodeCount; }
                middle[r] = c[0];
                foreach (int i in g.Pins) for (int k = 0; k < 3; ++k) p[k] += x[(g.Offset + i) * 3 + k] / g.Pins.Length;
                for (int t = 0; t < g.Tets.Length; t += 4)
                    for (int i = 0; i < 4; ++i) for (int j = 0; j < 4; ++j) if (i != j) near[g.Offset + g.Tets[t + i]].Add(g.Offset + g.Tets[t + j]);
                // From the chest wall through the middle: the way the breast points.
                float dx = c[0] - p[0], dy = c[1] - p[1], dz = c[2] - p[2], lo = float.MaxValue, hi = float.MinValue, deep = 1e-6f;
                for (int i = 0; i < g.NodeCount; ++i)
                {
                    int a = g.Offset + i; float q = x[a * 3] * dx + x[a * 3 + 1] * dy + x[a * 3 + 2] * dz; out01[a] = q; if (q < lo) lo = q; if (q > hi) hi = q;
                    if (surface[a]) continue;
                    float best = float.MaxValue;
                    for (int j = 0; j < g.NodeCount; ++j) if (surface[g.Offset + j]) best = Math.Min(best, Apart(x, a, g.Offset + j));
                    core01[a] = (float)Math.Sqrt(best); deep = Math.Max(deep, core01[a]);
                }
                for (int i = 0; i < g.NodeCount; ++i) { int a = g.Offset + i; out01[a] = hi > lo ? (out01[a] - lo) / (hi - lo) : 0f; core01[a] /= deep; }
            }
            float plane = 0f; foreach (float m in middle) plane += m / middle.Length;
            for (int a = 0; a < Count; ++a)
            {
                int best = a; float least = float.MaxValue, mx = 2f * plane - x[a * 3];
                for (int b = 0; b < Count; ++b)
                {
                    if (Side[b] == Side[a] || surface[b] != surface[a]) continue;
                    float dx = x[b * 3] - mx, dy = x[b * 3 + 1] - x[a * 3 + 1], dz = x[b * 3 + 2] - x[a * 3 + 2], d = dx * dx + dy * dy + dz * dz;
                    if (d < least) { least = d; best = b; }
                }
                Mirror[a] = best;
            }
            first = new int[Count + 1]; for (int a = 0; a < Count; ++a) first[a + 1] = first[a] + near[a].Count;
            links = new int[first[Count]]; for (int a = 0; a < Count; ++a) near[a].CopyTo(links, first[a]);
        }
        static float Apart(float[] x, int a, int b)
        { float dx = x[a * 3] - x[b * 3], dy = x[a * 3 + 1] - x[b * 3 + 1], dz = x[a * 3 + 2] - x[b * 3 + 2]; return dx * dx + dy * dy + dz * dz; }

        // Where the points are in a pose (world), without what the soft body does to them.
        internal bool Place(float[] body, float[] nodes) { return bank.TryBindNodesInto(body, nodes); }

        // How much the brush covers each point, 0 to 1. deep: straight through the breast to the chest,
        // but not the skin on its far side. A brush finer than the points still takes the nearest one.
        internal bool Cover(float[] nodes, float hx, float hy, float hz, float nx, float ny, float nz, float radius, int side, bool deep, bool both, float[] cover)
        {
            Array.Clear(cover, 0, Count); if (deep) Normals(nodes);
            float nearest = float.MaxValue;
            for (int a = 0; a < Count; ++a)
            { if (Side[a] != side || !surface[a]) continue; float dx = nodes[a * 3] - hx, dy = nodes[a * 3 + 1] - hy, dz = nodes[a * 3 + 2] - hz; nearest = Math.Min(nearest, dx * dx + dy * dy + dz * dz); }
            float r = Math.Max(radius, 1.2f * (float)Math.Sqrt(nearest)); bool any = false;
            for (int a = 0; a < Count; ++a)
            {
                if (Side[a] != side) continue;
                float dx = nodes[a * 3] - hx, dy = nodes[a * 3 + 1] - hy, dz = nodes[a * 3 + 2] - hz, along = dx * nx + dy * ny + dz * nz, d2 = dx * dx + dy * dy + dz * dz;
                if (deep)
                {
                    if (along > r || surface[a] && normals[a * 3] * nx + normals[a * 3 + 1] * ny + normals[a * 3 + 2] * nz < -.1f) continue;
                    d2 = Math.Max(0f, d2 - along * along);
                }
                else if (!surface[a] || along < -.35f * r) continue;
                if (d2 >= r * r) continue;
                float f = 1f - (float)Math.Sqrt(d2) / r; cover[a] = f * f * (3f - 2f * f); any = true;
            }
            if (both && any) for (int a = 0; a < Count; ++a) if (Side[a] != side) cover[a] = cover[Mirror[a]];
            return any;
        }
        void Normals(float[] x)
        {
            Array.Clear(normals, 0, normals.Length);
            for (int t = 0; t < faces.Length; t += 3)
            {
                int a = faces[t] * 3, b = faces[t + 1] * 3, c = faces[t + 2] * 3;
                float ux = x[b] - x[a], uy = x[b + 1] - x[a + 1], uz = x[b + 2] - x[a + 2], vx = x[c] - x[a], vy = x[c + 1] - x[a + 1], vz = x[c + 2] - x[a + 2];
                float nx = uy * vz - uz * vy, ny = uz * vx - ux * vz, nz = ux * vy - uy * vx;
                for (int k = 0; k < 3; ++k) { int i = faces[t + k] * 3; normals[i] += nx; normals[i + 1] += ny; normals[i + 2] += nz; }
            }
            for (int i = 0; i < normals.Length; i += 3)
            {
                float l = (float)Math.Sqrt(normals[i] * normals[i] + normals[i + 1] * normals[i + 1] + normals[i + 2] * normals[i + 2]); if (!(l > 0f)) continue;
                normals[i] /= l; normals[i + 1] /= l; normals[i + 2] /= l;
            }
        }

        internal static float Least(bool elastic) { return elastic ? .1f : 0f; }
        internal static float Most(bool elastic) { return elastic ? 2f : 1f; }
        // Where a value counts as the slider's own: elasticity is a factor on it, damping a share of it.
        internal static float Plain(bool elastic) { return elastic ? 1f : .25f; }

        // power: strength times seconds. Softness goes by factors (as far from 1 to 0.5 as from 1 to 2).
        internal bool Apply(C2PaintTool tool, float[] map, float[] cover, float power, float value, bool elastic)
        {
            if (map == null || map.Length != Count) return false;
            if (tool == C2PaintTool.Smooth)
            {
                if (smoothed == null) smoothed = new float[Count];
                for (int a = 0; a < Count; ++a)
                { if (!(cover[a] > 0f)) continue; float sum = 0f; int n = first[a + 1] - first[a]; for (int k = first[a]; k < first[a + 1]; ++k) sum += map[links[k]]; smoothed[a] = n > 0 ? sum / n : map[a]; }
            }
            float lo = Least(elastic), hi = Most(elastic); bool changed = false;
            for (int a = 0; a < Count; ++a)
            {
                float w = cover[a] * power; if (!(w > 0f)) continue;
                float v = map[a];
                if (tool == C2PaintTool.Softer || tool == C2PaintTool.Firmer)
                { float s = tool == C2PaintTool.Softer ? -1f : 1f; v = elastic ? v * (float)Math.Exp(s * .35f * w) : v + s * .2f * w; }
                else { float goal = tool == C2PaintTool.Smooth ? smoothed[a] : tool == C2PaintTool.Erase ? Plain(elastic) : value; v += (goal - v) * (1f - (float)Math.Exp(-w)); }
                v = Math.Max(lo, Math.Min(hi, v)); if (v == map[a]) continue;
                map[a] = v; changed = true;
            }
            return changed;
        }

        // Softness laid over the whole breast.
        internal float[] Preset(C2PaintPreset preset)
        {
            float[] map = new float[Count];
            for (int a = 0; a < Count; ++a)
                map[a] = preset == C2PaintPreset.SoftTip ? Blend(1.1f, .4f, (out01[a] - .35f) / .5f) : preset == C2PaintPreset.FirmBase ? Blend(1.8f, 1f, out01[a] / .8f) :
                    preset == C2PaintPreset.FirmCore ? Blend(.85f, 1.8f, core01[a] / .3f) : 1f;
            return map;
        }
        static float Blend(float a, float b, float t) { t = Math.Max(0f, Math.Min(1f, t)); return a + (b - a) * t * t * (3f - 2f * t); }
    }
}
