using System;
using System.IO;
using StudioSoftBody;

// Paizuri-style squeeze: two "hands" (spheres r 6 cm) press each breast 6 cm toward the middle while
// a vertical shaft (capsule r 2 cm) lies in the cleavage. Reports, at the end of the hold: how deep the
// breasts overlap each other, how deep breast nodes sit inside the shaft, and how far apart the two
// breasts' inner surfaces are at the shaft (it should hold them at least a shaft-width apart).
// Usage: SqueezeHarness.exe <bank.bin> <source-native-rest.f32> [sep=1]
static class SqueezeHarness
{
    static int Main(string[] args)
    {
        { string osr = Environment.GetEnvironmentVariable("ONESIDEDR"); if (osr != null) C2FastSoftSolver.OneSidedMaxRadius = float.Parse(osr, System.Globalization.CultureInfo.InvariantCulture); }
        var bank = C2PreparedNativeBank.Load(Path.GetFullPath(args[0]));
        byte[] raw = File.ReadAllBytes(args[1]);
        float[] rest = new float[raw.Length / 4]; Buffer.BlockCopy(raw, 0, rest, 0, raw.Length);
        bool sep = !(args.Length > 2 && args[2] == "0");
        { string sh = Environment.GetEnvironmentVariable("SHARE"); if (sh != null) C2FastSoftSolver.SeparationShare = float.Parse(sh, System.Globalization.CultureInfo.InvariantCulture); }
        var regions = bank.SolverRegions();
        float[] refs = new float[bank.NodeCount * 3];
        bank.TryBindNodesInto(rest, refs);
        // Tips and a centre line between the breasts.
        int[] tip = new int[2];
        for (int r = 0; r < 2; ++r)
        {
            float best = float.MinValue;
            for (int i = 0; i < regions[r].NodeCount; ++i) { int n = regions[r].Offset + i; if (refs[n * 3 + 2] > best) { best = refs[n * 3 + 2]; tip[r] = n; } }
        }
        float cx = .5f * (refs[tip[0] * 3] + refs[tip[1] * 3]), cy = .5f * (refs[tip[0] * 3 + 1] + refs[tip[1] * 3 + 1]), cz = .5f * (refs[tip[0] * 3 + 2] + refs[tip[1] * 3 + 2]) - .03f;
        float half = Math.Abs(refs[tip[1] * 3] - refs[tip[0] * 3]) * .5f;
        Console.WriteLine(string.Format("separation {0}; tips {1:F3} / {2:F3}, centre x {3:F3}", sep, refs[tip[0] * 3], refs[tip[1] * 3], cx));
        var p = new C2FastSoftParams { GoalFrequency = 1.8f, GoalDampingRatio = .55f, Support = .25f, CoreSupport = .5f, Elasticity = .35f,
            DampingRate = 4f, GravityScale = .67f, MaxDeviation = .0935f, BulkFreedom = .92f, DeformationOnly = true, Separation = sep, SeparationGap = .0025f,
            SeparationStrength = Environment.GetEnvironmentVariable("SEPSTR") != null ? float.Parse(Environment.GetEnvironmentVariable("SEPSTR"), System.Globalization.CultureInfo.InvariantCulture) : 1f };
        var solver = new C2FastSoftSolver(regions, bank.NodeCount, true);
        var c = new C2FastColliders();
        const float dt = 1f / 60f; var sw = System.Diagnostics.Stopwatch.StartNew(); int frames = 0;
        for (int frame = 0; frame < 240; ++frame)
        {
            float t = frame * dt, squeeze = Math.Min(1f, t / 1.5f) * .06f;
            c.Clear();
            if (Environment.GetEnvironmentVariable("REST") == null)
            for (int s = -1; s <= 1; s += 2)
                c.AddSphere(cx + s * (half + .06f + .065f - squeeze), cy, cz, .06f);
            if (Environment.GetEnvironmentVariable("REST") == null) c.AddCapsule(cx, cy - .12f, cz, cx, cy + .08f, cz, .02f);
            if (frame == 60) { sw.Restart(); frames = 0; }
            solver.Step(refs, dt, p, c, false); frames++;
        }
        double ms = sw.Elapsed.TotalMilliseconds / frames;
        float[] x = solver.Positions;
        // Shaft penetration, and inner-surface gap at shaft height.
        double shaft = 0; float innerL = float.MinValue, innerR = float.MaxValue;
        for (int r = 0; r < 2; ++r)
            for (int i = 0; i < regions[r].NodeCount; ++i)
            {
                int n = (regions[r].Offset + i) * 3; float px = x[n], py = x[n + 1], pz = x[n + 2];
                float u = Math.Max(0f, Math.Min(1f, (py - (cy - .12f)) / .2f)), ay = cy - .12f + .2f * u;
                double d = Math.Sqrt((px - cx) * (px - cx) + (py - ay) * (py - ay) + (pz - cz) * (pz - cz));
                shaft = Math.Max(shaft, .02 - d);
                if (Math.Abs(py - cy) < .02f && Math.Abs(pz - cz) < .02f) { if (r == 0) innerL = Math.Max(innerL, px); else innerR = Math.Min(innerR, px); }
            }
        // Overlap of the two breasts: nodes of one beyond the other's innermost surface at the same height (crude, along x).
        double overlap = Math.Max(0, innerL - innerR);
        Console.WriteLine(string.Format("  shaft: deepest node inside {0:F1} mm | inner surfaces at the shaft: left x {1:F3}, right x {2:F3} -> {3} {4:F1} mm | step {5:F2} ms",
            shaft * 1000, innerL, innerR, innerL > innerR ? "OVERLAP" : "gap", Math.Abs(innerL - innerR) * 1000, ms));
        // General left/right interpenetration: right-region nodes on the left of the left breast's innermost node at their height band.
        int crossed = 0; double deepest = 0;
        for (int i = 0; i < regions[1].NodeCount; ++i)
        {
            int n = (regions[1].Offset + i) * 3; float px = x[n], py = x[n + 1], pz = x[n + 2];
            float lmax = float.MinValue;
            for (int j = 0; j < regions[0].NodeCount; ++j)
            {
                int m = (regions[0].Offset + j) * 3;
                if (Math.Abs(x[m + 1] - py) < .01f && Math.Abs(x[m + 2] - pz) < .01f && x[m] > lmax) lmax = x[m];
            }
            if (lmax > float.MinValue && px < lmax) { crossed++; deepest = Math.Max(deepest, lmax - px); }
        }
        Console.WriteLine("  " + solver.PartnerOverlap() + "| " + solver.NativeSeparationState());
        { float dev, spd; solver.Settledness(out dev, out spd); Console.WriteLine(string.Format("  settledness: deviation {0:F1} mm, relative speed {1:F4} m/s, contacts {2}", dev * 1000, spd, solver.LastContacts)); }
        Console.WriteLine(string.Format("  breasts: {0} right-breast nodes past the left breast's inner surface, deepest {1:F1} mm", crossed, deepest * 1000));
        solver.Dispose();
        return 0;
    }
}
