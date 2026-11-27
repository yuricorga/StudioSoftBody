using System;
using System.Globalization;
using System.IO;
using StudioSoftBody;

// How far the real Vibrating Dildo can push the left breast from outside before it goes in.
// Live settings from the user's config (spring 1.8 Hz, settling .55, tissue support .25,
// internal .5, elasticity .35, damping 4, gravity .67, limit 2 x 46.8 mm, whole-breast .92).
// Cases: side (shaft upright, from the middle of the chest pushing outward), up (shaft across
// under the breast), down (across the top), front (shaft aimed at the nipple). The prop moves
// D over 2 s, holds 1.5 s. Reported at the end of the hold: breast moved along the push (nipple
// node and largest node), deepest node inside the prop, inside-marked nodes.
// Usage: PushHarness.exe <bank.bin> <source-native-rest.f32> <prop-mesh.txt> [D=0.08]
// Env: ONESIDED=0, MAXDEV, BULK, FREQ, SUPPORT, ELAST.
static class PushHarness
{
    static float Env(string n, float d) { string v = Environment.GetEnvironmentVariable(n); return v == null ? d : float.Parse(v, CultureInfo.InvariantCulture); }
    static int Main(string[] args)
    {
        CultureInfo ci = CultureInfo.InvariantCulture;
        if (Environment.GetEnvironmentVariable("ONESIDED") == "0") C2FastSoftSolver.OneSided = false;
        if (Environment.GetEnvironmentVariable("PROPFRIC") == "0") C2FastSoftSolver.PropFriction = false;
        C2FastSoftSolver.PropGrip = Env("GRIP", C2FastSoftSolver.PropGrip); C2FastSoftSolver.GripFrom = Env("GFROM", C2FastSoftSolver.GripFrom); C2FastSoftSolver.GripFull = Env("GFULL", C2FastSoftSolver.GripFull); C2FastSoftSolver.PressedDeviation = Env("PRESSDEV", C2FastSoftSolver.PressedDeviation);
        var bank = C2PreparedNativeBank.Load(Path.GetFullPath(args[0]));
        byte[] raw = File.ReadAllBytes(args[1]);
        float[] rest = new float[raw.Length / 4]; Buffer.BlockCopy(raw, 0, rest, 0, raw.Length);
        string[] lines = File.ReadAllLines(args[2]);
        float[] pv = Array.ConvertAll(lines[1].Split(' '), s => float.Parse(s, ci));
        int[] pt = Array.ConvertAll(lines[2].Split(' '), s => int.Parse(s, ci));
        float D = args.Length > 3 ? float.Parse(args[3], ci) : .08f, pushT = Env("PUSHT", 2f);
        var sdf = C2FastSdf.Build(pv, pt);
        float tipLocal = 0;
        for (float ly = 0; ly < .4f; ly += .002f) { float d0, a0, b0, c0; if (sdf.Sample(0, ly, 0, out d0, out a0, out b0, out c0) && d0 < 0) tipLocal = ly; }

        var regions = bank.SolverRegions(); var left = regions[0];
        float[] refs = new float[bank.NodeCount * 3], output = new float[rest.Length];
        int[] domain = bank.SimulatedSourceVertexIds();
        bank.TryBindNodesInto(rest, refs);
        int tip = 0; float best = float.MinValue;
        for (int i = 0; i < left.NodeCount; ++i) { float z = refs[(left.Offset + i) * 3 + 2]; if (z > best) { best = z; tip = left.Offset + i; } }
        float TX = refs[tip * 3], TY = refs[tip * 3 + 1], TZ = refs[tip * 3 + 2];
        float az = TZ - .04f, under = 9, top = -9, medial = -9;
        for (int i = 0; i < left.NodeCount; ++i)
        {
            int a = (left.Offset + i) * 3; float x = refs[a], y = refs[a + 1], z = refs[a + 2];
            if (Math.Abs(x - TX) < .015f && Math.Abs(z - az) < .015f) { under = Math.Min(under, y); top = Math.Max(top, y); }
            if (Math.Abs(z - az) < .015f && Math.Abs(y - TY) < .03f) medial = Math.Max(medial, x);
        }
        var p = new C2FastSoftParams { GoalFrequency = Env("FREQ", 1.8f), GoalDampingRatio = .55f, Support = Env("SUPPORT", .25f), CoreSupport = .5f,
            Elasticity = Env("ELAST", .35f), DampingRate = 4f, GravityScale = .67f, MaxDeviation = Env("MAXDEV", .0935f), BulkFreedom = Env("BULK", .92f) };
        p.DeformationOnly = Environment.GetEnvironmentVariable("DEFONLY") == "1";
        Console.WriteLine(string.Format(ci, "one-sided {0} limit {1:F0}mm bulk {2} freq {3} | push {4:F0}mm; nipple ({5:F3},{6:F3},{7:F3}) under {8:F3} top {9:F3} medial {10:F3}",
            C2FastSoftSolver.OneSided, p.MaxDeviation * 1000, p.BulkFreedom, p.GoalFrequency, D * 1000, TX, TY, TZ, under, top, medial));
        float[] up = { 1, 0, 0, 0, 1, 0, 0, 0, 1 };              // shaft along +y
        float[] across = { 0, -1, 0, 1, 0, 0, 0, 0, 1 };         // shaft along -x
        float[] aim = { 1, 0, 0, 0, 0, 1, 0, -1, 0 };            // shaft along -z
        string[] names = (Environment.GetEnvironmentVariable("CASES") ?? "side,up,down,front,rub").Split(',');
        foreach (string cs in names)
        {
            float[] R; float bx, by, bz, dx = 0, dy = 0, dz = 0;
            // Every case starts 2 cm clear of the breast along its whole length; D counts from first touch.
            float barZ = TZ - .05f, lo = 9, hi = -9, med = -9;
            for (int i = 0; i < left.NodeCount; ++i)
            {
                int a = (left.Offset + i) * 3; float x = refs[a], y = refs[a + 1], z = refs[a + 2];
                if (Math.Abs(z - barZ) < .025f && x < TX + .12f && x > TX + .12f - tipLocal) { lo = Math.Min(lo, y); hi = Math.Max(hi, y); }
                if (Math.Abs(z - az) < .025f && y > under - .06f && y < under - .06f + tipLocal) med = Math.Max(med, x);
            }
            const float gap = .02f, r = .022f;
            bool rub = cs == "rub";
            if (cs == "side" || rub) { R = up; bx = med + r + gap; by = under - .06f; bz = az; dx = -1; }
            else if (cs == "up") { R = across; bx = TX + .12f; by = lo - r - gap; bz = barZ; dy = 1; }
            else if (cs == "down") { R = across; bx = TX + .12f; by = hi + r + gap; bz = barZ; dy = -1; }
            else { R = aim; bx = TX; by = TY; bz = TZ + tipLocal + gap; dz = -1; }
            var solver = new C2FastSoftSolver(regions, bank.NodeCount, true);
            var colliders = new C2FastColliders();
            const float dt = 1f / 60f; float total = 4f;
            double nip = 0, most = 0, pen = 0, rubDrag = 0; float[] rubBase = null;
            for (int frame = 0; frame < (int)(total * 60); ++frame)
            {
                float t = frame * dt;
                float s = (D + .02f) * S((t - .5f) / pushT), s0 = (D + .02f) * S((t - dt - .5f) / pushT);
                // rub: pressed 4 cm in from the middle, then slid 8 cm up along the breast (1-3 s... 2.5-3.5 s).
                float ry = 0, ry0 = 0;
                if (rub) { s = .06f * S((t - .5f) / 1.5f); s0 = .06f * S((t - dt - .5f) / 1.5f); ry = .08f * S(t - 2.2f); ry0 = .08f * S(t - dt - 2.2f); }
                colliders.Clear();
                colliders.AddSdf(sdf, R, bx + dx * s, by + dy * s + ry, bz + dz * s, frame == 0 ? null : new float[] { R[0], R[1], R[2], R[3], R[4], R[5], R[6], R[7], R[8], bx + dx * s0, by + dy * s0 + ry0, bz + dz * s0 });
                if (rub && frame == (int)(2.2f * 60)) rubBase = (float[])solver.Positions.Clone();
                solver.Step(refs, dt, p, colliders, false);
                float[] x = solver.Positions;
                if (rub && rubBase != null && t <= 3.3f)
                    for (int i = 0; i < left.NodeCount; ++i) { int a = (left.Offset + i) * 3; rubDrag = Math.Max(rubDrag, x[a + 1] - rubBase[a + 1]); }
                if (frame != (int)(total * 60) - 1) continue;
                bank.TryTransferInto(rest, refs, x, output);
                double skin = 0; int skinIn = 0;
                foreach (int v in domain)
                {
                    double dd = Depth(sdf, R, bx + dx * s, by + dy * s, bz + dz * s, output[v * 3], output[v * 3 + 1], output[v * 3 + 2]);
                    if (dd > skin) skin = dd; if (dd > .003) ++skinIn;
                }
                nip = (x[tip * 3] - refs[tip * 3]) * dx + (x[tip * 3 + 1] - refs[tip * 3 + 1]) * dy + (x[tip * 3 + 2] - refs[tip * 3 + 2]) * dz;
                for (int i = 0; i < left.NodeCount; ++i)
                {
                    int a = (left.Offset + i) * 3;
                    most = Math.Max(most, (x[a] - refs[a]) * dx + (x[a + 1] - refs[a + 1]) * dy + (x[a + 2] - refs[a + 2]) * dz);
                    pen = Math.Max(pen, Depth(sdf, R, bx + dx * s, by + dy * s, bz + dz * s, x[a], x[a + 1], x[a + 2]));
                }
                if (rub) Console.WriteLine(string.Format(ci, "  rub   pressed 4cm then slid 8cm up: skin dragged up by {0,5:F1}mm (of 80) | prop inside: skin {1,5:F1}mm", rubDrag * 1000, 0));
                else Console.WriteLine(string.Format(ci, "  {0,-5} breast moved: nipple {1,5:F1}mm, most {2,5:F1}mm | prop inside: nodes {3,5:F1}mm, skin {4,5:F1}mm ({5} verts >3mm) | {6}",
                    cs, nip * 1000, most * 1000, pen * 1000, skin * 1000, skinIn, solver.ContactStates()));
            }
            solver.Dispose();
        }
        return 0;
    }

    static double Depth(C2FastSdf sdf, float[] R, float tx, float ty, float tz, float px, float py, float pz)
    {
        float rx = px - tx, ry = py - ty, rz = pz - tz;
        float lx = R[0] * rx + R[3] * ry + R[6] * rz, ly = R[1] * rx + R[4] * ry + R[7] * rz, lz = R[2] * rx + R[5] * ry + R[8] * rz;
        float d, gx, gy, gz;
        if (!sdf.Sample(lx, ly, lz, out d, out gx, out gy, out gz)) return 0;
        return Math.Max(0, -d);
    }

    static float S(float u) { u = Math.Max(0f, Math.Min(1f, u)); return u * u * (3 - 2 * u); }
}
