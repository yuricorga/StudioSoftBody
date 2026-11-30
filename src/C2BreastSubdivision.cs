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
        internal static C2RefinedRenderLayout Build(int sourceCount, int[] sourceTriangles, bool[] selectedVertices,
            int levels, string sourceGeometryHash)
        {
            if (levels < 1 || levels > 3) throw new ArgumentException("Subdivision levels must be 1 to 3");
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
            var rows = new List<int>(); var bary = new List<float>(); // appended rows: source triple + weights
            for (int level = 0; level < levels; ++level)
            {
                // Edges of refined faces split; a face with two split edges is refined too, so
                // the transition ring only ever needs a single split.
                var split = new HashSet<long>();
                int n = parents.Count;
                for (int f = 0; f < n; ++f) if (selected[f]) AddEdges(split, faces, f);
                for (bool changed = true; changed; )
                {
                    changed = false;
                    for (int f = 0; f < n; ++f)
                    {
                        if (selected[f]) continue;
                        int k = SplitCount(split, faces, f);
                        if (k >= 2) { selected[f] = true; AddEdges(split, faces, f); changed = true; }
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
                    if (split.Contains(Key(a, b))) { int m = Mid(mids, rows, bary, sourceTriangles, sourceCount, p, a, b); Add(nextFaces, nextParents, nextSelected, a, m, c, p, false); Add(nextFaces, nextParents, nextSelected, m, b, c, p, false); }
                    else if (split.Contains(Key(b, c))) { int m = Mid(mids, rows, bary, sourceTriangles, sourceCount, p, b, c); Add(nextFaces, nextParents, nextSelected, b, m, a, p, false); Add(nextFaces, nextParents, nextSelected, m, c, a, p, false); }
                    else if (split.Contains(Key(c, a))) { int m = Mid(mids, rows, bary, sourceTriangles, sourceCount, p, c, a); Add(nextFaces, nextParents, nextSelected, c, m, b, p, false); Add(nextFaces, nextParents, nextSelected, m, a, b, p, false); }
                    else Add(nextFaces, nextParents, nextSelected, a, b, c, p, false);
                }
                faces = nextFaces; parents = nextParents; selected = nextSelected;
                if (sourceCount + rows.Count / 3 > MaxRenderVertices) throw new ArgumentException("Subdivision exceeds the 65535-vertex mesh limit");
            }
            return new C2RefinedRenderLayout(sourceCount, rows.ToArray(), bary.ToArray(), faces.ToArray(), parents.ToArray(), sourceGeometryHash);
        }

        static long Key(int a, int b) { return ((long)Math.Min(a, b) << 32) | (uint)Math.Max(a, b); }
        static void AddEdges(HashSet<long> split, List<int> faces, int f)
        { int a = faces[f * 3], b = faces[f * 3 + 1], c = faces[f * 3 + 2]; split.Add(Key(a, b)); split.Add(Key(b, c)); split.Add(Key(c, a)); }
        static int SplitCount(HashSet<long> split, List<int> faces, int f)
        {
            int a = faces[f * 3], b = faces[f * 3 + 1], c = faces[f * 3 + 2];
            return (split.Contains(Key(a, b)) ? 1 : 0) + (split.Contains(Key(b, c)) ? 1 : 0) + (split.Contains(Key(c, a)) ? 1 : 0);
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
