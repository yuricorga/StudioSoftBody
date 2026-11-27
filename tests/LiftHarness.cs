using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using StudioSoftBody;

// Offline lift test: a real Studio prop mesh (exported in its rigid frame) lies under the
// left breast as a horizontal bar and lifts it. Measures how deep skin vertices and solver
// nodes end up inside the prop, how far the breast rises, and the solve time.
// Usage: LiftHarness.exe <bank.bin> <source-native-rest.f32> <prop-mesh.txt> [old] [lift_m] [friction]
static class LiftHarness
{
    static int Main(string[] args)
    {
        CultureInfo ci = CultureInfo.InvariantCulture;
        if (Environment.GetEnvironmentVariable("ONESIDED") == "0") C2FastSoftSolver.OneSided = false;
        var bank = C2PreparedNativeBank.Load(Path.GetFullPath(args[0]));
        byte[] raw = File.ReadAllBytes(args[1]);
        float[] rest = new float[raw.Length / 4]; Buffer.BlockCopy(raw, 0, rest, 0, raw.Length);
        string[] lines = File.ReadAllLines(args[2]);
        float[] pv = Array.ConvertAll(lines[1].Split(' '), s => float.Parse(s, ci));
        int[] pt = Array.ConvertAll(lines[2].Split(' '), s => int.Parse(s, ci));
        if (args.Length > 3 && args[3] == "old") C2FastSdf.OuterOnly = false;
        float L = args.Length > 4 ? float.Parse(args[4], ci) : .055f;
        float friction = args.Length > 5 ? float.Parse(args[5], ci) : .35f;

        var sw = Stopwatch.StartNew(); var sdf = C2FastSdf.Build(pv, pt); sw.Stop();
        Console.WriteLine("prop " + pv.Length / 3 + " verts " + pt.Length / 3 + " tris, grid " + sdf.Nx + "x" + sdf.Ny + "x" + sdf.Nz +
            " h=" + (sdf.H * 1000).ToString("F1") + "mm, built in " + sw.ElapsedMilliseconds + " ms (" + (C2FastSdf.OuterOnly ? "outer surface" : "all faces") + ")");
        // Probe along the shaft (local y) through the axis (local x = vertical after the 90 deg roll).
        foreach (float ly in new[] { .016f, .041f, .066f, .091f, .116f, .186f })
        {
            float dmin = float.MaxValue; string line = "";
            for (int k = -28; k <= 28; k += 4)
            {
                float d, gx, gy, gz;
                bool ok = sdf.Sample(k * .001f, ly, 0, out d, out gx, out gy, out gz);
                if (ok) dmin = Math.Min(dmin, d);
                line += ok ? (d * 1000).ToString("F0", ci) + " " : "x ";
            }
            Console.WriteLine("  shaft " + (ly * 1000).ToString("F0") + "mm from base, deepest " + (dmin * 1000).ToString("F1") + "mm: " + line);
        }

        var regions = bank.SolverRegions();
        var solver = new C2FastSoftSolver(regions, bank.NodeCount, true);
        var p = new C2FastSoftParams { GoalFrequency = 3.22f, GoalDampingRatio = .85f, Support = 1.43f, CoreSupport = 1.05f,
            Elasticity = .976f, DampingRate = 8.14f, GravityScale = .67f, MaxDeviation = .0935f, Friction = friction };
        float[] refs = new float[bank.NodeCount * 3], output = new float[rest.Length];
        bank.TryBindNodesInto(rest, refs);
        var left = regions[0];
        int tip = 0; float best = float.MinValue;
        for (int i = 0; i < left.NodeCount; ++i) { float z = refs[(left.Offset + i) * 3 + 2]; if (z > best) { best = z; tip = left.Offset + i; } }
        float tipX = refs[tip * 3], tipY = refs[tip * 3 + 1], tipZ = refs[tip * 3 + 2];
        // Bar placed like the live test: axis 5 cm behind the tip, 8 mm below the underside there.
        float barZ = tipZ - .05f, under = float.MaxValue;
        for (int i = 0; i < left.NodeCount; ++i)
        {
            int a = (left.Offset + i) * 3;
            if (Math.Abs(refs[a] - tipX) < .02f && Math.Abs(refs[a + 2] - barZ) < .012f) under = Math.Min(under, refs[a + 1]);
        }
        float y0 = under - .022f - .008f, baseX = tipX + .07f;
        Console.WriteLine("left tip (" + tipX.ToString("F3") + "," + tipY.ToString("F3") + "," + tipZ.ToString("F3") + "), underside " + under.ToString("F3") + ", bar axis y0 " + y0.ToString("F3") + ", lift " + (L * 1000).ToString("F0") + "mm, friction " + friction);

        int[] domain = bank.SimulatedSourceVertexIds();
        float[] R = { 0, -1, 0, 1, 0, 0, 0, 0, 1 }; // roll 90 deg: local y -> world -x
        var colliders = new C2FastColliders();
        const float dt = 1f / 60f;
        string[] names = { "rest", "slow lift", "hold", "lower", "quick lift+hold", "dropped", "bounce 1.5Hz", "dropped" };
        float[] ends = { 1f, 4f, 8f, 10.5f, 11.8f, 13.5f, 17f, 19f };
        double[] skinPen = new double[ends.Length], nodePen = new double[ends.Length], tipLift = new double[ends.Length], tipLow = new double[ends.Length];
        int[] skinInside = new int[ends.Length];
        var times = new List<double>();
        for (int ph = 0; ph < ends.Length; ++ph) { tipLow[ph] = double.MaxValue; tipLift[ph] = double.MinValue; }
        for (int frame = 0; frame < (int)(ends[ends.Length - 1] * 60); ++frame)
        {
            float t = frame * dt, y = Lift(t, L);
            int phase = 0; while (phase < ends.Length - 1 && t >= ends[phase]) ++phase;
            colliders.Clear();
            colliders.AddSdf(sdf, R, baseX, y0 + y, barZ);
            var step = Stopwatch.StartNew();
            // One 0.29 s frame (a loading hitch) while the bar is held high.
            solver.Step(refs, frame == 360 ? .29f : dt, p, colliders, false);
            bank.TryTransferInto(rest, refs, solver.Positions, output);
            step.Stop(); if (frame > 30) times.Add(step.Elapsed.TotalMilliseconds);
            float[] x = solver.Positions;
            double tl = x[tip * 3 + 1] - refs[tip * 3 + 1];
            tipLift[phase] = Math.Max(tipLift[phase], tl); tipLow[phase] = Math.Min(tipLow[phase], tl);
            // Penetration measured against the prop's own grid (one cell of tolerance is the grid accuracy).
            int inside = 0;
            foreach (int v in domain)
            {
                double d = Depth(sdf, R, baseX, y0 + y, barZ, output[v * 3], output[v * 3 + 1], output[v * 3 + 2]);
                if (d > skinPen[phase]) skinPen[phase] = d;
                if (d > .001) ++inside;
            }
            skinInside[phase] = Math.Max(skinInside[phase], inside);
            for (int i = 0; i < left.NodeCount; ++i)
            {
                int a = (left.Offset + i) * 3;
                double d = Depth(sdf, R, baseX, y0 + y, barZ, x[a], x[a + 1], x[a + 2]);
                if (d > nodePen[phase]) nodePen[phase] = d;
            }
        }
        for (int ph = 0; ph < ends.Length; ++ph)
            Console.WriteLine(string.Format(ci, "  {0,-16} skin inside max {1,5:F1}mm ({2,3} verts >1mm)  nodes {3,5:F1}mm  tip rise {4,5:F1}..{5,5:F1}mm",
                names[ph], skinPen[ph] * 1000, skinInside[ph], nodePen[ph] * 1000, tipLow[ph] * 1000, tipLift[ph] * 1000));
        times.Sort();
        Console.WriteLine("step+transfer ms: median " + times[times.Count / 2].ToString("F2") + " p95 " + times[(int)(times.Count * .95)].ToString("F2") + " max " + times[times.Count - 1].ToString("F2"));
        solver.Dispose();
        return 0;
    }

    static double Depth(C2FastSdf sdf, float[] R, float tx, float ty, float tz, float px, float py, float pz)
    {
        float rx = px - tx, ry = py - ty, rz = pz - tz;
        float lx = R[0] * rx + R[3] * ry + R[6] * rz, ly = R[1] * rx + R[4] * ry + R[7] * rz, lz = R[2] * rx + R[5] * ry + R[8] * rz;
        float d, gx, gy, gz;
        if (!sdf.Sample(lx, ly, lz, out d, out gx, out gy, out gz)) return 0;
        return -d;
    }

    static float S(float u) { u = Math.Max(0f, Math.Min(1f, u)); return u * u * (3 - 2 * u); }
    static float Lift(float t, float L)
    {
        if (t < 1f) return 0;
        if (t < 4f) return L * S((t - 1f) / 3f);
        if (t < 8f) return L;
        if (t < 10.5f) return L * (1 - S((t - 8f) / 2.5f));
        if (t < 11f) return L * S((t - 10.5f) / .5f);
        if (t < 11.8f) return L;
        if (t < 13f) return -.12f;
        if (t < 13.5f) return -.12f + .12f * S((t - 13f) / .5f);
        if (t < 17f) return .5f * L * (1 - (float)Math.Cos(2 * Math.PI * 1.5 * (t - 13.5f)));
        return -.12f;
    }
}
