using System;
using System.Collections.Generic;

namespace StudioSoftBody
{
    // One-time render subdivision of the simulated breast skin. Every new vertex is an
    // edge midpoint, so UVs, colours, bone weights and shape deltas interpolate exactly as
    // the GPU already interpolated them across the face: at rest the body looks the same,
    // and clothes built on its topology fit as before. The extra vertices give a pressing
    // finger enough rows to draw its own outline. Faces next to the refined area are split
    // in two so no edge has a T-junction (C2RefinementValidation checks it).
    internal static class C2BreastSubdivision
    {
        internal const int MaxRenderVertices = 65535; // Unity 5 meshes use 16-bit indices

        // selectedVertices: source vertices whose faces are refined (all three corners in it).
        // halve: positions of the source vertices; each face is split in two instead of four
        // (levels must be 1), see Strips. Call Straighten once it is validated.
        // lower: other vertices (butt and thighs, away from the breasts) whose faces are split in four, lowerLevels times.
        internal static C2RefinedRenderLayout Build(int sourceCount, int[] sourceTriangles, bool[] selectedVertices,
            int levels, string sourceGeometryHash, float[] halve = null, bool[] lower = null, int lowerLevels = 0)
        {
            if (halve != null && (levels != 1 || halve.Length != sourceCount * 3)) throw new ArgumentException("Halving is one level and needs every position");
            if (levels < 0 || levels > 3 || lowerLevels < 0 || lowerLevels > 3 || levels + lowerLevels < 1) throw new ArgumentException("Subdivision levels must be 1 to 3");
            if (lowerLevels > 0 && (lower == null || lower.Length != sourceCount)) throw new ArgumentException("Invalid lower body selection");
            if (sourceTriangles == null || sourceTriangles.Length % 3 != 0 || selectedVertices == null || selectedVertices.Length != sourceCount)
                throw new ArgumentException("Invalid subdivision source");
            int faceCount = sourceTriangles.Length / 3;
            var faces = new List<int>(sourceTriangles.Length);
            var parents = new List<int>(faceCount);
            var selected = new List<bool>(faceCount);
            for (int f = 0; f < faceCount; ++f)
            {
                int a = sourceTriangles[f * 3], b = sourceTriangles[f * 3 + 1], c = sourceTriangles[f * 3 + 2];
                faces.Add(a); faces.Add(b); faces.Add(c); parents.Add(f);
                selected.Add(selectedVertices[a] && selectedVertices[b] && selectedVertices[c]);
            }
            HashSet<long> diagonals = null; int[] at = null; // halving: split edges go by place, so both sides of a UV seam split
            var rows = new List<int>(); var bary = new List<float>(); // appended rows: source triple + weights
            for (int level = 0; level < levels + lowerLevels; ++level)
            {
                if (level == levels)
                {
                    at = null;
                    for (int f = 0; f < selected.Count; ++f) { int p = parents[f] * 3; selected[f] = lower[sourceTriangles[p]] && lower[sourceTriangles[p + 1]] && lower[sourceTriangles[p + 2]]; }
                }
                // Edges of refined faces split; a face with two split edges is refined too, so
                // the transition ring only ever needs a single split.
                var split = new HashSet<long>();
                int n = parents.Count;
                if (halve != null && level < levels)
                {
                    at = Places(halve); diagonals = Strips(split, faces, selected, halve, at);
                    for (int f = 0; f < n; ++f) selected[f] = false; // bisected below
                }
                for (int f = 0; f < n; ++f) if (selected[f]) AddEdges(split, faces, f, at);
                for (bool changed = true; changed; )
                {
                    changed = false;
                    for (int f = 0; f < n; ++f)
                    {
                        if (selected[f]) continue;
                        int k = SplitCount(split, faces, f, at);
                        if (k >= 2) { selected[f] = true; AddEdges(split, faces, f, at); changed = true; }
                    }
                }
                var mids = new Dictionary<long, int>();
                var nextFaces = new List<int>(faces.Count * 2); var nextParents = new List<int>(n * 2); var nextSelected = new List<bool>(n * 2);
                for (int f = 0; f < n; ++f)
                {
                    int a = faces[f * 3], b = faces[f * 3 + 1], c = faces[f * 3 + 2], p = parents[f];
                    if (selected[f])
                    {
                        int ab = Mid(mids, rows, bary, sourceTriangles, sourceCount, p, a, b);
                        int bc = Mid(mids, rows, bary, sourceTriangles, sourceCount, p, b, c);
                        int ca = Mid(mids, rows, bary, sourceTriangles, sourceCount, p, c, a);
                        Add(nextFaces, nextParents, nextSelected, a, ab, ca, p, true);
                        Add(nextFaces, nextParents, nextSelected, ab, b, bc, p, true);
                        Add(nextFaces, nextParents, nextSelected, ca, bc, c, p, true);
                        Add(nextFaces, nextParents, nextSelected, ab, bc, ca, p, true);
                        continue;
                    }
                    // At most one split edge here: bisect toward the opposite corner.
                    if (split.Contains(Place(at, a, b))) { int m = Mid(mids, rows, bary, sourceTriangles, sourceCount, p, a, b); Add(nextFaces, nextParents, nextSelected, a, m, c, p, false); Add(nextFaces, nextParents, nextSelected, m, b, c, p, false); }
                    else if (split.Contains(Place(at, b, c))) { int m = Mid(mids, rows, bary, sourceTriangles, sourceCount, p, b, c); Add(nextFaces, nextParents, nextSelected, b, m, a, p, false); Add(nextFaces, nextParents, nextSelected, m, c, a, p, false); }
                    else if (split.Contains(Place(at, c, a))) { int m = Mid(mids, rows, bary, sourceTriangles, sourceCount, p, c, a); Add(nextFaces, nextParents, nextSelected, c, m, b, p, false); Add(nextFaces, nextParents, nextSelected, m, a, b, p, false); }
                    else Add(nextFaces, nextParents, nextSelected, a, b, c, p, false);
                }
                faces = nextFaces; parents = nextParents; selected = nextSelected;
                if (sourceCount + rows.Count / 3 > MaxRenderVertices) throw new ArgumentException("Subdivision exceeds the 65535-vertex mesh limit");
            }
            return new C2RefinedRenderLayout(sourceCount, rows.ToArray(), bary.ToArray(), faces.ToArray(), parents.ToArray(), sourceGeometryHash) { Diagonals = diagonals };
        }

        // The first vertex at each vertex's position.
        static int[] Places(float[] p)
        {
            int n = p.Length / 3; int[] at = new int[n]; var heads = new Dictionary<string, int>();
            for (int v = 0; v < n; ++v)
            {
                string k = (int)Math.Round(p[v * 3] * 1e5) + "," + (int)Math.Round(p[v * 3 + 1] * 1e5) + "," + (int)Math.Round(p[v * 3 + 2] * 1e5); int h;
                if (!heads.TryGetValue(k, out h)) { h = v; heads.Add(k, v); } at[v] = h;
            }
            return at;
        }

        // Pairs neighbouring faces over their longest shared edges into the quads the body was modelled
        // in, and marks the edges of every other strip of quads: a split runs straight across a whole
        // strip, so a ridge along it stays whole (split over the diagonals, it comes out as teeth).
        // Of the two ways to split, the one that cuts the lines from the chest to the nipple (the edges
        // with the most depth) is taken: the fingers of a hand that holds a breast lie around it, along the
        // rings, and so each has rows enough for a dent of its own.
        // Returns the quads' diagonals.
        static HashSet<long> Strips(HashSet<long> split, List<int> faces, List<bool> selected, float[] p, int[] at)
        {
            var sides = new Dictionary<long, List<int>>(); // face * 3 + corner the edge starts at
            for (int f = 0; f < selected.Count; ++f)
                for (int c = 0; c < 3; ++c)
                {
                    int a = at[faces[f * 3 + c]], b = at[faces[f * 3 + (c + 1) % 3]]; if (a == b) continue;
                    long k = Key(a, b); List<int> l; if (!sides.TryGetValue(k, out l)) sides.Add(k, l = new List<int>(2)); l.Add(f * 3 + c);
                }
            var keys = new List<long>(); var length = new Dictionary<long, float>();
            foreach (var e in sides)
            {
                if (e.Value.Count != 2 || !selected[e.Value[0] / 3] || !selected[e.Value[1] / 3]) continue;
                int a = (int)(e.Key >> 32) * 3, b = (int)(e.Key & 0xffffffffL) * 3; float x = p[a] - p[b], y = p[a + 1] - p[b + 1], z = p[a + 2] - p[b + 2];
                keys.Add(e.Key); length.Add(e.Key, x * x + y * y + z * z);
            }
            keys.Sort(delegate(long a, long b) { int c = length[b].CompareTo(length[a]); return c != 0 ? c : a.CompareTo(b); });
            bool[] used = new bool[selected.Count]; var strip = new Dictionary<long, long>(); var diagonals = new HashSet<long>(); var quads = new List<long>(); // two edges that meet
            foreach (long k in keys)
            {
                int s = sides[k][0], t = sides[k][1]; if (used[s / 3] || used[t / 3]) continue;
                used[s / 3] = used[t / 3] = true; diagonals.Add(Key(faces[s], faces[s / 3 * 3 + (s + 1) % 3]));
                int a = at[faces[s]], c = at[faces[s / 3 * 3 + (s + 1) % 3]], b = at[faces[s / 3 * 3 + (s + 2) % 3]], d = at[faces[t / 3 * 3 + (t + 2) % 3]];
                Join(strip, Key(a, b), Key(c, d)); Join(strip, Key(b, c), Key(d, a)); quads.Add(Key(a, b)); quads.Add(Key(b, c));
            }
            // Strips that cross take different colours (where they cannot, at a pole, the quad splits both ways or neither).
            var cross = new Dictionary<long, List<long>>(); var order = new List<long>();
            for (int q = 0; q < quads.Count; ++q)
            {
                long a = Root(strip, quads[q]), b = Root(strip, quads[q ^ 1]); List<long> l;
                if (!cross.TryGetValue(a, out l)) { cross.Add(a, l = new List<long>()); order.Add(a); } l.Add(b);
            }
            var colours = new Dictionary<long, int>(); var patch = new Dictionary<long, int>(); var next = new Queue<long>(); int patches = 0;
            foreach (long first in order)
            {
                if (colours.ContainsKey(first)) continue;
                colours.Add(first, 0); patch.Add(first, patches); next.Enqueue(first);
                while (next.Count > 0) { long u = next.Dequeue(); foreach (long v in cross[u]) if (!colours.ContainsKey(v)) { colours.Add(v, 1 - colours[u]); patch.Add(v, patches); next.Enqueue(v); } }
                ++patches;
            }
            float[] deep = new float[patches * 2], all = new float[patches * 2]; var edges = new List<long>(strip.Keys);
            foreach (long k in edges)
            {
                int a = (int)(k >> 32) * 3, b = (int)(k & 0xffffffffL) * 3; float x = p[a] - p[b], y = p[a + 1] - p[b + 1], z = p[a + 2] - p[b + 2];
                long root = Root(strip, k); int c = patch[root] * 2 + colours[root]; deep[c] += Math.Abs(z); all[c] += (float)Math.Sqrt(x * x + y * y + z * z);
            }
            foreach (long k in edges)
            {
                long root = Root(strip, k); int c = patch[root] * 2 + colours[root];
                if (deep[c] * all[c ^ 1] > deep[c ^ 1] * all[c] || (deep[c] * all[c ^ 1] == deep[c ^ 1] * all[c] && (c & 1) == 0)) split.Add(k);
            }
            return diagonals;
        }
        static long Root(Dictionary<long, long> strip, long k)
        {
            long up; if (!strip.TryGetValue(k, out up)) { strip.Add(k, k); return k; }
            while (up != k) { k = up; up = strip[k]; } return k;
        }
        static void Join(Dictionary<long, long> strip, long a, long b) { a = Root(strip, a); b = Root(strip, b); if (a != b) strip[a] = b; }

        // After a halving (and its validation, which looks at one source face at a time): a quad split
        // across still has its old diagonal between the two new points. Turns it to join them.
        internal static int Straighten(C2RefinedRenderLayout layout)
        {
            if (layout.Diagonals == null) return 0;
            int[] t = layout.RefinedTriangles; int s = layout.SourceCount, turned = 0; var open = new Dictionary<long, int>();
            for (int f = 0; f < t.Length / 3; ++f)
                for (int c = 0; c < 3; ++c)
                {
                    // One new point in the face, and the edge across from it joins two source points.
                    int a = t[f * 3 + c], b = t[f * 3 + (c + 1) % 3], m = t[f * 3 + (c + 2) % 3]; if (a >= s || b >= s || m < s || !layout.Diagonals.Contains(Key(a, b))) continue;
                    int o; if (!open.TryGetValue(Key(a, b), out o)) { open.Add(Key(a, b), f * 3 + c); continue; }
                    int g = o / 3, m2 = t[g * 3 + (o + 2) % 3]; if (layout.ParentFaces[g] == layout.ParentFaces[f] || t[o] != b) continue;
                    t[f * 3] = a; t[f * 3 + 1] = m2; t[f * 3 + 2] = m; t[g * 3] = m2; t[g * 3 + 1] = b; t[g * 3 + 2] = m; ++turned; break;
                }
            layout.Diagonals = null; layout.Turned = true; return turned;
        }

        static long Key(int a, int b) { return ((long)Math.Min(a, b) << 32) | (uint)Math.Max(a, b); }
        static long Place(int[] at, int a, int b) { return at == null ? Key(a, b) : Key(at[a], at[b]); }
        static void AddEdges(HashSet<long> split, List<int> faces, int f, int[] at)
        { int a = faces[f * 3], b = faces[f * 3 + 1], c = faces[f * 3 + 2]; split.Add(Place(at, a, b)); split.Add(Place(at, b, c)); split.Add(Place(at, c, a)); }
        static int SplitCount(HashSet<long> split, List<int> faces, int f, int[] at)
        {
            int a = faces[f * 3], b = faces[f * 3 + 1], c = faces[f * 3 + 2];
            return (split.Contains(Place(at, a, b)) ? 1 : 0) + (split.Contains(Place(at, b, c)) ? 1 : 0) + (split.Contains(Place(at, c, a)) ? 1 : 0);
        }
        static void Add(List<int> faces, List<int> parents, List<bool> selected, int a, int b, int c, int p, bool s)
        { faces.Add(a); faces.Add(b); faces.Add(c); parents.Add(p); selected.Add(s); }

        // The midpoint of render vertices u and v, written over the corners of source face p.
        // Shared by every face that uses the same edge (same row ids), so nothing cracks.
        static int Mid(Dictionary<long, int> mids, List<int> rows, List<float> bary, int[] src, int sourceCount, int p, int u, int v)
        {
            long key = Key(u, v); int row;
            if (mids.TryGetValue(key, out row)) return row;
            float u0, u1, u2, v0, v1, v2;
            Corners(rows, bary, src, sourceCount, p, u, out u0, out u1, out u2);
            Corners(rows, bary, src, sourceCount, p, v, out v0, out v1, out v2);
            rows.Add(src[p * 3]); rows.Add(src[p * 3 + 1]); rows.Add(src[p * 3 + 2]);
            bary.Add(.5f * (u0 + v0)); bary.Add(.5f * (u1 + v1)); bary.Add(.5f * (u2 + v2));
            row = sourceCount + rows.Count / 3 - 1;
            mids.Add(key, row); return row;
        }
        static void Corners(List<int> rows, List<float> bary, int[] src, int sourceCount, int p, int vertex, out float w0, out float w1, out float w2)
        {
            w0 = w1 = w2 = 0;
            if (vertex < sourceCount)
            {
                if (src[p * 3] == vertex) w0 = 1; else if (src[p * 3 + 1] == vertex) w1 = 1; else if (src[p * 3 + 2] == vertex) w2 = 1;
                else throw new ArgumentException("Subdivision corner outside its source face");
                return;
            }
            int at = (vertex - sourceCount) * 3;
            for (int k = 0; k < 3; ++k)
            {
                float w = bary[at + k]; if (w == 0) continue;
                int id = rows[at + k];
                if (src[p * 3] == id) w0 += w; else if (src[p * 3 + 1] == id) w1 += w; else if (src[p * 3 + 2] == id) w2 += w;
                else throw new ArgumentException("Subdivision row crosses its source face");
            }
        }

        // Per frame: appended rows of `output` (world positions, render layout) carry the
        // barycentric blend of their corners' deformation, on top of their own native pose.
        // Source rows are already final. Fingers then press each new row on its own.
        internal static void Expand(C2RefinedRenderLayout layout, float[] renderNative, float[] output)
        {
            int s = layout.SourceCount, n = layout.RenderCount; int[] t = layout.SourceTriangles; float[] w = layout.SourceBarycentric;
            for (int r = s; r < n; ++r)
            {
                int at = (r - s) * 3, o = r * 3;
                float dx = 0, dy = 0, dz = 0;
                for (int k = 0; k < 3; ++k)
                {
                    float wk = w[at + k]; if (wk == 0) continue;
                    int c = t[at + k] * 3;
                    dx += wk * (output[c] - renderNative[c]); dy += wk * (output[c + 1] - renderNative[c + 1]); dz += wk * (output[c + 2] - renderNative[c + 2]);
                }
                output[o] = renderNative[o] + dx; output[o + 1] = renderNative[o + 1] + dy; output[o + 2] = renderNative[o + 2] + dz;
            }
        }

        // For each appended row: the source corner with the largest weight (its node and outward
        // direction stand in for the row's own in the skin passes).
        internal static int[] DominantCorners(C2RefinedRenderLayout layout)
        {
            int added = layout.RenderCount - layout.SourceCount; int[] result = new int[added];
            for (int r = 0; r < added; ++r)
            {
                int at = r * 3, best = 0;
                for (int k = 1; k < 3; ++k) if (layout.SourceBarycentric[at + k] > layout.SourceBarycentric[at + best]) best = k;
                result[r] = layout.SourceTriangles[at + best];
            }
            return result;
        }
    }
}
