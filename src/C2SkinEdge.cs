using System;
using System.Collections.Generic;

namespace StudioSoftBody
{
    // The edge of the simulated breast skin. The solver holds the breast's rim still and the body
    // skin past it only follows the bones, so a breast moving up or down left a ledge there: all
    // of the movement ended at one ring of vertices. Here a band on both sides of that edge takes
    // the smoothest shape between the moving breast and the still body (least bending), so the
    // skin around the breast is drawn along a little and the movement fades out.
    // The shape depends linearly on the breast's own movement: its weights are computed once.
    internal sealed class C2SkinEdge
    {
        // Width of the band, along the skin of the body's bind shape: into the breast and past its edge.
        internal static float Inside = .022f, Outside = .045f;

        // The band takes a point at most about this far from where the breast and the body would have it.
        // Without it a breast lifted 15 cm drew the belly up 7 cm, as a cone under the hand.
        internal static float Most = .012f;

        internal readonly int[] OuterRows;  // body rows past the simulated skin that now move, ascending
        readonly int count;                 // points of the band (seam copies are one point)
        readonly int[] rowStart, rows;      // body rows of each band point
        readonly int[] start, from; readonly float[] weight; // each band point: driving points and their weights
        readonly int[] driver;              // a body row of each driving point
        readonly float[] moved;             // movement of the driving points

        C2SkinEdge(int count, int[] rowStart, int[] rows, int[] start, int[] from, float[] weight, int[] driver, int[] outer)
        { this.count = count; this.rowStart = rowStart; this.rows = rows; this.start = start; this.from = from; this.weight = weight; this.driver = driver; OuterRows = outer; moved = new float[driver.Length * 3]; }

        // output: world rows of the body, simulated ones moved, the others as animated (native).
        internal void Apply(float[] native, float[] output)
        {
            for (int k = 0; k < driver.Length; ++k)
            {
                int a = driver[k] * 3, o = k * 3;
                moved[o] = output[a] - native[a]; moved[o + 1] = output[a + 1] - native[a + 1]; moved[o + 2] = output[a + 2] - native[a + 2];
            }
            for (int b = 0; b < count; ++b)
            {
                float x = 0, y = 0, z = 0;
                for (int i = start[b], e = start[b + 1]; i < e; ++i)
                { float w = weight[i]; int o = from[i]; x += w * moved[o]; y += w * moved[o + 1]; z += w * moved[o + 2]; }
                {
                    int a = rows[rowStart[b]] * 3; float ox = output[a] - native[a], oy = output[a + 1] - native[a + 1], oz = output[a + 2] - native[a + 2];
                    x -= ox; y -= oy; z -= oz; float s = Most / (float)Math.Sqrt(Most * Most + x * x + y * y + z * z); x = ox + x * s; y = oy + y * s; z = oz + z * s;
                }
                for (int i = rowStart[b], e = rowStart[b + 1]; i < e; ++i)
                { int a = rows[i] * 3; output[a] = native[a] + x; output[a + 1] = native[a + 1] + y; output[a + 2] = native[a + 2] + z; }
            }
        }

        // Null when the body has no such edge, or one too large to prepare.
        internal static C2SkinEdge Build(float[] bind, int[] triangles, int[] simulated)
        {
            int n = bind.Length / 3; bool[] sim = new bool[n];
            foreach (int id in simulated) if (id >= 0 && id < n) sim[id] = true;
            // Seam copies share a position.
            int[] group = new int[n]; var heads = new Dictionary<Point, int>(); var gp = new List<int>();
            for (int v = 0; v < n; ++v)
            {
                Point p = new Point { X = Round(bind[v * 3]), Y = Round(bind[v * 3 + 1]), Z = Round(bind[v * 3 + 2]) }; int g;
                if (!heads.TryGetValue(p, out g)) { g = gp.Count; gp.Add(v); heads.Add(p, g); }
                group[v] = g;
            }
            int m = gp.Count; bool[] gs = new bool[m]; for (int v = 0; v < n; ++v) if (sim[v]) gs[group[v]] = true;
            // Stiffness (cotangent weights, kept positive) and area of every point.
            var edge = new Dictionary<int, double>[m]; double[] area = new double[m];
            for (int t = 0; t + 2 < triangles.Length; t += 3)
            {
                int a = group[triangles[t]], b = group[triangles[t + 1]], c = group[triangles[t + 2]];
                if (a == b || b == c || a == c) continue;
                double s = Area(bind, gp[a], gp[b], gp[c]); if (!(s > 1e-12)) s = 1e-12;
                area[a] += s / 3; area[b] += s / 3; area[c] += s / 3;
                Add(edge, b, c, Cot(bind, gp[a], gp[b], gp[c], s)); Add(edge, c, a, Cot(bind, gp[b], gp[c], gp[a], s)); Add(edge, a, b, Cot(bind, gp[c], gp[a], gp[b], s));
            }
            // Distance along the skin from the edge (the still points next to simulated ones).
            float[] dist = new float[m]; for (int g = 0; g < m; ++g) dist[g] = float.MaxValue;
            var open = new List<int>(); float reach = Math.Max(Inside, Outside);
            for (int g = 0; g < m; ++g)
            {
                if (gs[g] || edge[g] == null) continue;
                foreach (int h in edge[g].Keys) if (gs[h]) { dist[g] = 0; open.Add(g); break; }
            }
            if (open.Count == 0) return null;
            for (int at = 0; at < open.Count; ++at)
            {
                int g = open[at];
                foreach (int h in edge[g].Keys)
                {
                    float d = dist[g] + Length(bind, gp[g], gp[h]);
                    if (d < dist[h] - 1e-7f && d <= reach) { dist[h] = d; open.Add(h); }
                }
            }
            int[] band = new int[m]; var bandList = new List<int>();
            for (int g = 0; g < m; ++g)
            {
                band[g] = -1; if (edge[g] == null || !(dist[g] <= (gs[g] ? Inside : Outside))) continue;
                band[g] = bandList.Count; bandList.Add(g);
            }
            int nb = bandList.Count; if (nb == 0 || nb > 3000) return null;
            // Least bending: the Laplacian of the movement, weighted by area, is smallest. Points
            // whose own Laplacian sees the band take part; the points outside it are given.
            var known = new Dictionary<int, int>(); var knownList = new List<int>();
            var term = new List<int>(); bool[] seen = new bool[m];
            foreach (int g in bandList) { if (!seen[g]) { seen[g] = true; term.Add(g); } foreach (int h in edge[g].Keys) if (!seen[h]) { seen[h] = true; term.Add(h); } }
            double[] A = new double[nb * nb]; var rhs = new List<double[]>();
            foreach (int g in term)
            {
                var ids = new List<int>(); var w = new List<double>(); double sum = 0;
                foreach (var e in edge[g]) { ids.Add(e.Key); w.Add(e.Value); sum += e.Value; }
                ids.Add(g); w.Add(-sum); double inv = 1 / Math.Max(area[g], 1e-9);
                for (int i = 0; i < ids.Count; ++i)
                {
                    int bi = band[ids[i]]; if (bi < 0) continue;
                    for (int j = 0; j < ids.Count; ++j)
                    {
                        double v = inv * w[i] * w[j]; int bj = band[ids[j]];
                        if (bj >= 0) { A[bi * nb + bj] += v; continue; }
                        if (!gs[ids[j]]) continue; // still skin: no movement
                        int k; if (!known.TryGetValue(ids[j], out k)) { k = knownList.Count; known.Add(ids[j], k); knownList.Add(ids[j]); rhs.Add(new double[nb]); }
                        rhs[k][bi] -= v;
                    }
                }
            }
            if (knownList.Count == 0 || !Factor(A, nb)) return null;
            for (int k = 0; k < rhs.Count; ++k) Solve(A, nb, rhs[k]);

            var outer = new List<int>(); var rowLists = new List<int>[nb];
            for (int v = 0; v < n; ++v)
            {
                int b = band[group[v]]; if (b < 0) continue;
                if (rowLists[b] == null) rowLists[b] = new List<int>(); rowLists[b].Add(v);
                if (!sim[v]) outer.Add(v);
            }
            int[] rowStart = new int[nb + 1], start = new int[nb + 1]; var rows = new List<int>(); var from = new List<int>(); var weight = new List<float>();
            for (int b = 0; b < nb; ++b)
            {
                rows.AddRange(rowLists[b]); rowStart[b + 1] = rows.Count;
                for (int k = 0; k < rhs.Count; ++k) { double w = rhs[k][b]; if (double.IsNaN(w) || double.IsInfinity(w)) return null; if (Math.Abs(w) > 2e-4) { from.Add(k * 3); weight.Add((float)w); } }
                start[b + 1] = from.Count;
            }
            int[] driver = new int[knownList.Count]; int[] simRow = new int[m]; for (int g = 0; g < m; ++g) simRow[g] = -1;
            for (int v = 0; v < n; ++v) if (sim[v] && simRow[group[v]] < 0) simRow[group[v]] = v;
            for (int k = 0; k < driver.Length; ++k) driver[k] = simRow[knownList[k]];
            return new C2SkinEdge(nb, rowStart, rows.ToArray(), start, from.ToArray(), weight.ToArray(), driver, outer.ToArray());
        }

        struct Point : IEquatable<Point>
        {
            internal int X, Y, Z;
            public bool Equals(Point o) { return X == o.X && Y == o.Y && Z == o.Z; }
            public override bool Equals(object o) { return o is Point && Equals((Point)o); }
            public override int GetHashCode() { return unchecked((X * 73856093) ^ (Y * 19349663) ^ (Z * 83492791)); }
        }
        static int Round(float v) { return (int)Math.Round(v * 1e5); }
        static float Length(float[] p, int a, int b)
        { a *= 3; b *= 3; float x = p[a] - p[b], y = p[a + 1] - p[b + 1], z = p[a + 2] - p[b + 2]; return (float)Math.Sqrt(x * x + y * y + z * z); }
        static double Area(float[] p, int a, int b, int c)
        {
            a *= 3; b *= 3; c *= 3; double ux = p[b] - p[a], uy = p[b + 1] - p[a + 1], uz = p[b + 2] - p[a + 2], vx = p[c] - p[a], vy = p[c + 1] - p[a + 1], vz = p[c + 2] - p[a + 2];
            double x = uy * vz - uz * vy, y = uz * vx - ux * vz, z = ux * vy - uy * vx; return .5 * Math.Sqrt(x * x + y * y + z * z);
        }
        // Half the cotangent of the angle at a, for the edge b-c.
        static double Cot(float[] p, int a, int b, int c, double area)
        {
            a *= 3; b *= 3; c *= 3; double d = 0; for (int k = 0; k < 3; ++k) d += ((double)p[b + k] - p[a + k]) * ((double)p[c + k] - p[a + k]);
            return Math.Max(.025, Math.Min(5, d / (4 * area)));
        }
        static void Add(Dictionary<int, double>[] edge, int a, int b, double w)
        {
            if (edge[a] == null) edge[a] = new Dictionary<int, double>(); if (edge[b] == null) edge[b] = new Dictionary<int, double>();
            double v; edge[a].TryGetValue(b, out v); edge[a][b] = v + w; edge[b].TryGetValue(a, out v); edge[b][a] = v + w;
        }
        // Cholesky, lower triangle in place.
        static bool Factor(double[] A, int n)
        {
            for (int i = 0; i < n; ++i)
            {
                int ri = i * n;
                for (int j = 0; j <= i; ++j)
                {
                    int rj = j * n; double s = A[ri + j]; for (int k = 0; k < j; ++k) s -= A[ri + k] * A[rj + k];
                    if (i == j) { if (!(s > 0)) return false; A[ri + i] = Math.Sqrt(s); } else A[ri + j] = s / A[rj + j];
                }
            }
            return true;
        }
        static void Solve(double[] L, int n, double[] x)
        {
            for (int i = 0; i < n; ++i) { double s = x[i]; for (int k = 0; k < i; ++k) s -= L[i * n + k] * x[k]; x[i] = s / L[i * n + i]; }
            for (int i = n - 1; i >= 0; --i) { double s = x[i] / L[i * n + i]; x[i] = s; for (int k = 0; k < i; ++k) x[k] -= L[i * n + k] * s; }
        }
    }
}
