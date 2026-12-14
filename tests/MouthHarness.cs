using System;
using System.Globalization;
using System.IO;
using StudioSoftBody;

// Does a mouth still draw the tissue in? Open lips a little in front of the foremost tissue, suction off and on.
// Usage: MouthHarness.exe <bank.bin> <dump dir with 0.refs.f32>   (no face mesh: only the pull itself)
static class MouthHarness
{
    static int Main(string[] a)
    {
        byte[] raw = File.ReadAllBytes(Path.Combine(a[1], "0.refs.f32")); float[] refs = new float[raw.Length / 4]; Buffer.BlockCopy(raw, 0, refs, 0, raw.Length);
        var bank = a[0].Contains("small") ? C2PreparedNativeBank.LoadSmall(File.ReadAllBytes(a[0])) : C2PreparedNativeBank.Load(Path.GetFullPath(a[0]));
        foreach (float gap in new[] { .003f, .01f, .02f }) foreach (float s in new[] { 0f, .5f, 1f })
        {
            var p = new C2FastSoftParams { GoalFrequency = 1.8f, GoalDampingRatio = .55f, Support = .25f, CoreSupport = .5f, Elasticity = 1f, DampingRate = 3.1f, GravityScale = .51f, MaxDeviation = .16f, BulkFreedom = .95f, DeformationOnly = true };
            var solver = new C2FastSoftSolver(bank.SolverRegions(), bank.NodeCount, true); var c = new C2FastColliders();
            int tip = 0; for (int i = 0; i < refs.Length; i += 3) if (refs[i + 2] > refs[tip + 2]) tip = i;
            float x = refs[tip], y = refs[tip + 1], z = refs[tip + 2] + gap; float calm = 0, was = 0;
            for (int f = 0; f < 240; ++f)
            {
                c.Clear(); c.SetMouths(new[] { x, y, z, x, y, z + .024f, .035f }, 1, s);
                solver.Step(refs, 1f / 60f, p, c, false); calm = Math.Abs(solver.Positions[tip + 2] - was); was = solver.Positions[tip + 2];
            }
            float most = 0; for (int i = 0; i < refs.Length; i += 3) most = Math.Max(most, solver.Positions[i + 2] - refs[i + 2]);
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "gap {0:F0} mm, suction {1:F1}: tip drawn out {2:F1} mm, most {3:F1} mm, still moving {4:F2} mm", gap * 1000, s, (was - refs[tip + 2]) * 1000, most * 1000, calm * 1000));
        }
        return 0;
    }
}
