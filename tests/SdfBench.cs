using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using StudioSoftBody;

// Build time and accuracy of C2FastSdf for spheres of growing triangle count, and for any
// prop meshes given as text files (line 2: vertices, line 3: triangle indices, as InsideHarness).
// With REF=1 also builds with the brute-force reference and reports the largest difference.
// Usage: SdfBench.exe [prop-mesh.txt...]
static class SdfBench
{
    static int Main(string[] args)
    {
        var ci = CultureInfo.InvariantCulture;
        var meshes = new List<KeyValuePair<string, float[][]>>();
        foreach (int n in new[] { 12, 24, 48, 96 }) meshes.Add(new KeyValuePair<string, float[][]>("sphere r5cm " + n, Sphere(.05f, n, n * 2 / 3)));
        foreach (string a in args)
        {
            string[] l = File.ReadAllLines(a);
            float[] v = Array.ConvertAll(l[1].Split(' '), s => float.Parse(s, ci));
            float[] t = Array.ConvertAll(l[2].Split(' '), s => (float)int.Parse(s, ci));
            meshes.Add(new KeyValuePair<string, float[][]>(Path.GetFileName(a), new[] { v, t }));
        }
        bool reference = Environment.GetEnvironmentVariable("REF") == "1";
        int fails = 0;
        foreach (var m in meshes)
        {
            float[] v = m.Value[0]; int[] t = Array.ConvertAll(m.Value[1], x => (int)x);
            Stopwatch w = Stopwatch.StartNew();
            C2FastSdf s = C2FastSdf.Build(v, t);
            double ms = w.Elapsed.TotalMilliseconds;
            double outerMs = C2FastSdf.LastOuterTicks * 1000.0 / Stopwatch.Frequency; int winds = C2FastSdf.LastWindingCalls;
            string extra = "";
            if (reference)
            {
                C2FastSdf.BruteForce = true; w = Stopwatch.StartNew();
                C2FastSdf r = C2FastSdf.Build(v, t);
                double rms = w.Elapsed.TotalMilliseconds; C2FastSdf.BruteForce = false;
                float worst = 0; int signs = 0;
                for (int i = 0; i < s.D.Length; ++i) { worst = Math.Max(worst, Math.Abs(Math.Abs(s.D[i]) - Math.Abs(r.D[i]))); if ((s.D[i] < 0) != (r.D[i] < 0)) ++signs; }
                int newRight = 0, refRight = 0;
                if (signs > 0)
                {
                    var wm = typeof(C2FastSdf).GetMethod("Winding", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
                    int vc = v.Length / 3; float[] tv = new float[t.Length * 3]; int valid = t.Length / 3;
                    for (int q = 0; q < valid; ++q) for (int c = 0; c < 3; ++c) Array.Copy(v, t[q * 3 + c] * 3, tv, q * 9 + c * 3, 3);
                    for (int i = 0; i < s.D.Length; ++i)
                    {
                        if ((s.D[i] < 0) == (r.D[i] < 0)) continue;
                        int xi = i % s.Nx, yj = (i / s.Nx) % s.Ny, zk = i / (s.Nx * s.Ny);
                        double wn = (double)wm.Invoke(null, new object[] { tv, valid, (double)(s.X0 + xi * s.H), (double)(s.Y0 + yj * s.H), (double)(s.Z0 + zk * s.H) });
                        bool inside = Math.Abs(wn) > .5;
                        if ((s.D[i] < 0) == inside) ++newRight; else ++refRight;
                    }
                    extra += string.Format(ci, " [at differing cells, exact winding agrees with: new {0}, reference {1}]", newRight, refRight);
                }
                bool ok = s.D.Length == r.D.Length && worst < 1e-5f && refRight == 0;
                if (!ok) ++fails;
                extra += string.Format(ci, " | brute force {0,8:F0} ms, largest difference {1:F6} mm, sign differences {2} -> {3}", rms, worst * 1000, signs, ok ? "ok" : "WORSE");
            }
            Console.WriteLine(string.Format(ci, "{0,-24} {1,6} triangles, {2}x{3}x{4} cells: {5,8:F0} ms (outer surface {7:F0} ms, {8} winding sums){6}", m.Key, t.Length / 3, s.Nx, s.Ny, s.Nz, ms, extra, outerMs, winds));
        }
        return fails;
    }

    static float[][] Sphere(float r, int nu, int nv)
    {
        var v = new List<float>(); var t = new List<float>();
        for (int j = 0; j <= nv; ++j)
            for (int i = 0; i < nu; ++i)
            {
                double th = Math.PI * j / nv, ph = 2 * Math.PI * i / nu;
                v.Add((float)(r * Math.Sin(th) * Math.Cos(ph))); v.Add((float)(r * Math.Cos(th))); v.Add((float)(r * Math.Sin(th) * Math.Sin(ph)));
            }
        for (int j = 0; j < nv; ++j)
            for (int i = 0; i < nu; ++i)
            {
                int a = j * nu + i, b = j * nu + (i + 1) % nu, c = (j + 1) * nu + i, d = (j + 1) * nu + (i + 1) % nu;
                if (j > 0) { t.Add(a); t.Add(c); t.Add(b); }
                if (j < nv - 1) { t.Add(b); t.Add(c); t.Add(d); }
            }
        return new[] { v.ToArray(), t.ToArray() };
    }
}

