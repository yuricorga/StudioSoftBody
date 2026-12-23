using System;
using System.Collections.Generic;
using System.IO;
using StudioSoftBody;

// Surface node spacing of the bank on its source body: lengths of the outer tetrahedron
// faces' edges. A finger thinner than this can sit between surface nodes.
// Usage: SpacingHarness.exe <bank.bin> <reference.mesh>
static class SpacingHarness
{
    static int Main(string[] args)
    {
        C2PreparedNativeBank bank = C2PreparedNativeBank.Load(Path.GetFullPath(args[0]));
        float[] bind;
        using (BinaryReader r = new BinaryReader(File.OpenRead(args[1])))
        { int n = r.ReadInt32(); r.ReadInt32(); bind = new float[n * 3]; for (int i = 0; i < n * 3; ++i) bind[i] = r.ReadSingle(); }
        float[] x = new float[bank.NodeCount * 3];
        if (!bank.TryBindNodesInto(bind, x)) { Console.WriteLine("bind failed"); return 1; }
        foreach (var g in bank.SolverRegions())
        {
            var faces = new Dictionary<long, int[]>();
            int[] t = g.Tets;
            int[][] fi = { new[] { 0, 1, 2 }, new[] { 0, 1, 3 }, new[] { 0, 2, 3 }, new[] { 1, 2, 3 } };
            for (int q = 0; q < t.Length; q += 4)
                foreach (int[] f in fi)
                {
                    int[] v = { t[q + f[0]], t[q + f[1]], t[q + f[2]] }; Array.Sort(v);
                    long key = ((long)v[0] * 100000 + v[1]) * 100000 + v[2];
                    if (faces.ContainsKey(key)) faces.Remove(key); else faces[key] = v;
                }
            var len = new List<float>();
            var seen = new HashSet<long>();
            foreach (int[] v in faces.Values)
                for (int e = 0; e < 3; ++e)
                {
                    int a = Math.Min(v[e], v[(e + 1) % 3]), b = Math.Max(v[e], v[(e + 1) % 3]);
                    if (!seen.Add((long)a * 100000 + b)) continue;
                    int pa = (g.Offset + a) * 3, pb = (g.Offset + b) * 3;
                    float dx = x[pa] - x[pb], dy = x[pa + 1] - x[pb + 1], dz = x[pa + 2] - x[pb + 2];
                    len.Add((float)Math.Sqrt(dx * dx + dy * dy + dz * dz));
                }
            len.Sort();
            Func<float, float> Q = p => len[(int)(p * (len.Count - 1))] * 1000f;
            Console.WriteLine(string.Format("{0}: nodes {1}, outer faces {2}, surface edges {3}; edge mm p10 {4:F1} p50 {5:F1} p90 {6:F1} max {7:F1}",
                "nodes from " + g.Offset, g.NodeCount, faces.Count, len.Count, Q(.1f), Q(.5f), Q(.9f), Q(1f)));
        }
        return 0;
    }
}
