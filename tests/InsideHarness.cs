using System;
using System.Globalization;
using System.IO;
using StudioSoftBody;

// Offline "prop inside the breast" test with the real Vibrating Dildo mesh, standing upright
// under the left breast, 3 cm behind the nipple.
//  push : rises 16 cm from 2 cm below the underside (past the 9 cm deviation limit, so it ends up inside)
//  place: appears with its tip 3 cm inside the breast and stays still
// then both pull straight down out of the breast. Exterior contact can only push tissue up,
// so any node dragged DOWN below its animated position was pulled from inside.
// Usage: InsideHarness.exe <bank.bin> <source-native-rest.f32> <prop-mesh.txt> [old]
static class InsideHarness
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
        C2FastSoftSolver.OneSided = !(args.Length > 3 && args[3] == "old");
        var sdf = C2FastSdf.Build(pv, pt);
        // Tip of the shaft: highest local y with the axis inside the prop.
        float tipLocal = 0;
        for (float ly = 0; ly < .4f; ly += .002f) { float d, gx, gy, gz; if (sdf.Sample(0, ly, 0, out d, out gx, out gy, out gz) && d < 0) tipLocal = ly; }
        Console.WriteLine("one-sided " + C2FastSoftSolver.OneSided + ", shaft tip at local y " + (tipLocal * 1000).ToString("F0") + "mm");

        var regions = bank.SolverRegions(); var left = regions[0];
        float[] refs = new float[bank.NodeCount * 3];
        bank.TryBindNodesInto(rest, refs);
        int tip = 0; float best = float.MinValue;
        for (int i = 0; i < left.NodeCount; ++i) { float z = refs[(left.Offset + i) * 3 + 2]; if (z > best) { best = z; tip = left.Offset + i; } }
        float tipX = refs[tip * 3], tipY = refs[tip * 3 + 1], tipZ = refs[tip * 3 + 2];
        float axZ = tipZ - .03f, under = float.MaxValue;
        for (int i = 0; i < left.NodeCount; ++i)
        {
            int a = (left.Offset + i) * 3;
            if (Math.Abs(refs[a] - tipX) < .012f && Math.Abs(refs[a + 2] - axZ) < .012f) under = Math.Min(under, refs[a + 1]);
        }
        Console.WriteLine("nipple node y " + tipY.ToString("F3") + ", underside at the axis " + under.ToString("F3"));
        float[] I = { 1, 0, 0, 0, 1, 0, 0, 0, 1 };
        int fails = 0;
        // Each case: the prop appears with its tip 3 cm above the underside (inside the breast),
        // holds 1 s, then moves 8 cm along (mx,my,mz) over 1 s, holds, and drops away.
        // "through+..." cases: the prop starts 2 cm below the underside, rises 14 cm in 2 s (past the
        // deviation limit, so it goes through), holds, then makes the second move; measured from 3.5 s.
        string[] names = { "forward", "down+forward", "sideways", "down", "through", "through+side", "through+down", "in+side", "in+down", "in+forward" };
        float[][] dirs = { new float[] { 0, 0, 1 }, new float[] { 0, -.707f, .707f }, new float[] { 1, 0, 0 }, new float[] { 0, -1, 0 }, new float[] { 0, 1, 0 }, new float[] { 1, 0, 0 }, new float[] { 0, -1, 0 }, new float[] { 1, 0, 0 }, new float[] { 0, -1, 0 }, new float[] { 0, 0, 1 } };
        for (int cs = 0; cs < names.Length; ++cs)
        {
            var solver = new C2FastSoftSolver(regions, bank.NodeCount, true);
            var p = new C2FastSoftParams { GoalFrequency = 3.22f, GoalDampingRatio = .85f, Support = 1.43f, CoreSupport = 1.05f,
                Elasticity = .976f, DampingRate = 8.14f, GravityScale = .67f, MaxDeviation = .0935f, BulkFreedom = .92f };
            var colliders = new C2FastColliders();
            const float dt = 1f / 60f;
            float[] d = dirs[cs]; bool push = names[cs].StartsWith("through") || names[cs].StartsWith("in+"), second = names[cs].Contains("+") && push;
            float rise = names[cs].StartsWith("in+") ? .07f : .14f;
            Func<float, float> along = t => push ? (t < 1 ? 0 : rise * S((t - 1) / 2)) : (t < 1 ? 0 : .08f * S(t - 1));
            Func<float, float> second8 = t => second ? .08f * S(t - 3.5f) : 0f;
            float start = push ? -.02f : .03f, total = second ? 5.5f : push ? 4.5f : 3.5f, from = second ? 3.5f : 1f;
            double pull = 0, pullNipple = 0, after = 0;
            float[] baseX = null;
            for (int frame = 0; frame < (int)(total * 60); ++frame)
            {
                float t = frame * dt;
                if (second && baseX == null && t >= from) baseX = (float[])solver.Positions.Clone();
                Func<float, float[]> pose = tt =>
                {
                    float a = along(tt), b = second8(tt);
                    float[] r = { 1, 0, 0, 0, 1, 0, 0, 0, 1, tipX, under + start - tipLocal + a, axZ };
                    if (!push) { r[9] += d[0] * a; r[10] += d[1] * a - a; r[11] += d[2] * a; }
                    else { r[9] += d[0] * b; r[10] += d[1] * b; r[11] += d[2] * b; }
                    return r;
                };
                float[] now = pose(t), before = pose(Math.Max(0, t - dt));
                colliders.Clear();
                colliders.AddSdf(sdf, I, now[9], now[10], now[11], frame == 0 ? null : before);
                solver.Step(refs, dt, p, colliders, false);
                float[] x = solver.Positions;
                if (Environment.GetEnvironmentVariable("INS_DBG") == names[cs] && frame % 15 == 0) Console.WriteLine("    t " + t.ToString("F2") + " " + solver.ContactStates() + " contacts " + solver.LastContacts);
                // Tissue displacement along the prop's motion: exterior contact cannot move the
                // tissue that way when the prop moves away from or along inside it.
                for (int i = 0; i < left.NodeCount; ++i)
                {
                    int a = (left.Offset + i) * 3;
                    float[] o = refs;
                    double m = (x[a] - o[a]) * d[0] + (x[a + 1] - o[a + 1]) * d[1] + (x[a + 2] - o[a + 2]) * d[2];
                    if (t >= from) pull = Math.Max(pull, m);
                    if (t >= total - .5f) after = Math.Max(after, Math.Abs((x[a] - refs[a]) * d[0] + (x[a + 1] - refs[a + 1]) * d[1] + (x[a + 2] - refs[a + 2]) * d[2]));
                }
                float[] on = refs;
                if (t >= from) pullNipple = Math.Max(pullNipple, (x[tip * 3] - on[tip * 3]) * d[0] + (x[tip * 3 + 1] - on[tip * 3 + 1]) * d[1] + (x[tip * 3 + 2] - on[tip * 3 + 2]) * d[2]);
            }
            Console.WriteLine(string.Format(ci, "  {0,-13} tissue dragged along the motion: max node {1,5:F1}mm, nipple {2,5:F1}mm | last 0.5 s |shift| {3,5:F1}mm",
                names[cs], pull * 1000, pullNipple * 1000, after * 1000));
            solver.Dispose();
        }
        return fails;
    }

    static float S(float u) { u = Math.Max(0f, Math.Min(1f, u)); return u * u * (3 - 2 * u); }
}
