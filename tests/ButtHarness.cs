using System;
using System.IO;
using System.Diagnostics;
using StudioSoftBody;

// The butt and upper thigh volume in the solver: bending, a seat, a pressing hand, a squeezed thigh.
// Usage: ButtHarness.exe <dump dir (softbody-video/butt/export.py)> <breast bank, for its time>
static class ButtHarness
{
    static string dir;
    static float[] F(string n) { byte[] b = File.ReadAllBytes(dir + "/" + n); float[] f = new float[b.Length / 4]; Buffer.BlockCopy(b, 0, f, 0, b.Length); return f; }
    static int[] I(string n) { byte[] b = File.ReadAllBytes(dir + "/" + n); int[] f = new int[b.Length / 4]; Buffer.BlockCopy(b, 0, f, 0, b.Length); return f; }
    static C2PreparedNativeBank.SolverRegion[] regs; static int nodes; static bool[] skin;
    static C2FastSoftParams P() { if (made != null) return made; made = new C2FastSoftParams { GoalFrequency = 2.2f, GoalDampingRatio = .6f, Support = .6f, CoreSupport = .7f, Elasticity = .35f, DampingRate = 5f, MaxDeviation = .0935f, BulkFreedom = .5f }; string e = Environment.GetEnvironmentVariable("SET"); if (e != null) foreach (string q in e.Split(';')) { string[] kv = q.Split('='); var f = typeof(C2FastSoftParams).GetField(kv[0], System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic); f.SetValue(made, f.FieldType == typeof(bool) ? (object)(kv[1] == "1") : float.Parse(kv[1], System.Globalization.CultureInfo.InvariantCulture)); } return made; }
    static C2FastSoftParams made;
    static double Vol(float[] x, int o, int[] t, int k)
    {
        int a = (o + t[k]) * 3, b = (o + t[k + 1]) * 3, c = (o + t[k + 2]) * 3, d = (o + t[k + 3]) * 3;
        double ux = x[b] - x[a], uy = x[b + 1] - x[a + 1], uz = x[b + 2] - x[a + 2], vx = x[c] - x[a], vy = x[c + 1] - x[a + 1], vz = x[c + 2] - x[a + 2], wx = x[d] - x[a], wy = x[d + 1] - x[a + 1], wz = x[d + 2] - x[a + 2];
        return (ux * (vy * wz - vz * wy) + uy * (vz * wx - vx * wz) + uz * (vx * wy - vy * wx)) / 6;
    }
    static string State(C2FastSoftSolver s, float[] want, float[] before, C2FastColliders c)
    {
        float[] x = s.Positions; double v0 = 0, v1 = 0, most = 0, jump = 0, deep = 0; int flip = 0, bad = 0, small = 0, covered = 0;
        foreach (var r in regs) for (int k = 0; k < r.Tets.Length; k += 4) { double a = Vol(want, r.Offset, r.Tets, k), b = Vol(x, r.Offset, r.Tets, k); v0 += a; v1 += b; if (a > 0 && b <= 0) ++flip; }
        for (int i = 0; i < nodes; ++i)
        {
            double m = 0, j = 0; for (int q = 0; q < 3; ++q) { double e = x[i * 3 + q] - want[i * 3 + q]; m += e * e; e = x[i * 3 + q] - before[i * 3 + q]; j += e * e; }
            if (!(m < 100)) ++bad; most = Math.Max(most, Math.Sqrt(m)); jump = Math.Max(jump, Math.Sqrt(j));
            if (c != null && skin[i]) for (int k = 0; k < c.CapsuleCount; ++k)
            {
                float ax, ay, az, bx, by, bz; c.Meet(k, x[i * 3], x[i * 3 + 1], x[i * 3 + 2], out ax, out ay, out az, out bx, out by, out bz);
                double dx = bx - ax, dy = by - ay, dz = bz - az, l = dx * dx + dy * dy + dz * dz, t = l > 0 ? ((x[i * 3] - ax) * dx + (x[i * 3 + 1] - ay) * dy + (x[i * 3 + 2] - az) * dz) / l : 0; t = Math.Max(0, Math.Min(1, t));
                double ex = x[i * 3] - ax - t * dx, ey = x[i * 3 + 1] - ay - t * dy, ez = x[i * 3 + 2] - az - t * dz; double inside = c.Capsules[k * 7 + 6] - Math.Sqrt(ex * ex + ey * ey + ez * ez); if (inside > .0005) ++covered; deep = Math.Max(deep, inside);
            }
        }
        return string.Format("volume {0:F3}  newly flipped cells {1}  moved most {2:F1} mm  still moving {3:F2} mm/frame  points inside {4} (deepest {5:F1} mm){6}", v1 / v0, flip, most * 1000, jump * 1000, covered, Math.Max(0, deep) * 1000, bad > 0 ? "  NOT FINITE " + bad : "");
    }
    static double run; static int ran; static float seat = float.Parse(Environment.GetEnvironmentVariable("SEAT") ?? ".03", System.Globalization.CultureInfo.InvariantCulture);
    static string Run(C2FastSoftSolver s, float[] want, C2FastColliders c, int frames, Action<float> set)
    {
        float[] before = new float[nodes * 3]; if (set == null) c.Clear();
        for (int f = 0; f < frames; ++f) { if (set != null) { c.Clear(); set(Math.Min(1f, (f + 1) / (frames * .5f))); } Array.Copy(s.Positions, before, before.Length); long t = Stopwatch.GetTimestamp(); s.Step(want, 1f / 30f, P(), c, false); run += (Stopwatch.GetTimestamp() - t) * 1000.0 / Stopwatch.Frequency; ++ran; }
        return State(s, want, before, set != null ? c : null);
    }
    static void Save(string n, float[] x) { byte[] b = new byte[nodes * 12]; Buffer.BlockCopy(x, 0, b, 0, b.Length); File.WriteAllBytes(dir + "/out_" + Environment.GetEnvironmentVariable("TAG") + n + ".f32", b); }
    static int Main(string[] a)
    {
        dir = a[0]; regs = new C2PreparedNativeBank.SolverRegion[2]; float mu = 0, la = 0, de = 0;
        var bank = C2PreparedNativeBank.Load(Path.GetFullPath(a[1])); foreach (var r in bank.SolverRegions()) { mu = r.Mu; la = r.Lambda; de = r.Density; }
        string[] side = { "L", "R" }; for (int r = 0; r < 2; ++r) { var g = new C2PreparedNativeBank.SolverRegion { Offset = nodes, Density = de, Mu = mu, Lambda = la, Rest = F(side[r] + ".rest.f32"), Tets = I(side[r] + ".tets.i32"), Pins = I(side[r] + ".pins.i32") }; g.NodeCount = g.Rest.Length / 3; nodes += g.NodeCount; regs[r] = g; }
        skin = new bool[nodes]; for (int r = 0; r < 2; ++r) foreach (int i in I(side[r] + ".skin.i32")) skin[regs[r].Offset + i] = true;
        var c = new C2FastColliders(); float[] before = new float[nodes * 3];
        foreach (string p in new[] { "stand", "step", "sit", "sit_apart", "leg_raised", "deep_squat", "on_all_fours", "legs_spread" })
        { var s = new C2FastSoftSolver(regs, nodes, true); float[] w = F(p + ".f32"); Console.WriteLine("at rest, {0,-13} {1}", p, Run(s, w, c, 90, null)); s.Dispose(); }
        foreach (string p in new[] { "to_sit", "to_squat" })
        {
            var s = new C2FastSoftSolver(regs, nodes, true); float[] all = F(p + ".f32"), w = new float[nodes * 3]; double v = 0; string mid = "";
            for (int f = 0; f < 41; ++f) { Array.Copy(all, f * w.Length, w, 0, w.Length); if (f == 0) Run(s, w, c, 20, null); string z = Run(s, w, c, 1, null); if (f == 20) mid = z; }
            Console.WriteLine("moving, {0} halfway: {1}", p, mid); Console.WriteLine("   1 second after the end: {0}", Run(s, w, c, 30, null)); s.Dispose();
        }
        {   // a seat that comes up 30 mm into the lowest skin
            var s = new C2FastSoftSolver(regs, nodes, true); float[] w = F("sit.f32"); Run(s, w, c, 40, null); float low = 9, zmid = 0; int at = 0; for (int i = 0; i < nodes; ++i) if (skin[i] && w[i * 3 + 1] < low) { low = w[i * 3 + 1]; at = i; } zmid = w[at * 3 + 2];
            run = 0; ran = 0; string z = Run(s, w, c, 120, delegate(float t) { float y = low - .06f + seat * t; c.AddCapsule(0, y, zmid - .25f, 0, y, zmid + .35f, .06f); c.Widen(1, 0, 0, .3f, .3f); });
            Console.WriteLine("seat " + seat * 1000 + " mm in: {0}   {1:F1} ms a step", z, run / ran); Save("seat", s.Positions); Console.WriteLine("   2 seconds after it left: {0}", Run(s, w, c, 60, null)); s.Dispose();
        }
        {   // four fingers side by side pressed 30 mm into the left cheek from behind
            var s = new C2FastSoftSolver(regs, nodes, true); float[] w = F("stand.f32"); Run(s, w, c, 40, null); int at = 0; for (int i = 0; i < regs[0].NodeCount; ++i) if (skin[i] && w[i * 3 + 2] < w[at * 3 + 2]) at = i; float X = w[at * 3], Y = w[at * 3 + 1], Z = w[at * 3 + 2];
            run = 0; ran = 0; string z = Run(s, w, c, 120, delegate(float t) { for (int k = 0; k < 4; ++k) { float y = Y + (k - 1.5f) * .021f, zz = Z - .008f + .03f * t; c.AddCapsule(X - .035f, y, zz, X + .035f, y, zz, .008f); } });
            Console.WriteLine("four fingers 30 mm into the cheek: {0}   {1:F1} ms a step", z, run / ran); Save("fingers", s.Positions); Console.WriteLine("   2 seconds after they left: {0}", Run(s, w, c, 60, null)); s.Dispose();
        }
        {   // a hand closing round the thigh: fingers outside, thumb inside, 25 mm each
            var s = new C2FastSoftSolver(regs, nodes, true); float[] w = F("stand.f32"); Run(s, w, c, 40, null); float lo = 9, hi = -9, zz = 0; int n = 0; for (int i = 0; i < regs[0].NodeCount; ++i) if (skin[i] && Math.Abs(w[i * 3 + 1] - .78f) < .02f) { lo = Math.Min(lo, w[i * 3]); hi = Math.Max(hi, w[i * 3]); zz += w[i * 3 + 2]; ++n; } zz /= n;
            run = 0; ran = 0; string z = Run(s, w, c, 120, delegate(float t) { for (int k = 0; k < 4; ++k) { float y = .78f + (k - 1.5f) * .021f, x = lo - .008f + .025f * t; c.AddCapsule(x, y, zz - .035f, x, y, zz + .035f, .008f); } float q = hi + .01f - .025f * t; c.AddCapsule(q, .76f, zz - .02f, q, .80f, zz + .01f, .010f); });
            Console.WriteLine("hand round the thigh, 25 mm each side: {0}   {1:F1} ms a step", z, run / ran); Save("thigh", s.Positions); Console.WriteLine("   2 seconds after it left: {0}", Run(s, w, c, 60, null)); s.Dispose();
        }
        {   // the breasts, same frame time and four fingers, for comparison
            var br = bank.SolverRegions(); var s = new C2FastSoftSolver(br, bank.NodeCount, true); float[] w = new float[bank.NodeCount * 3]; foreach (var r in br) Array.Copy(r.Rest, 0, w, r.Offset * 3, r.NodeCount * 3); int at = 0; for (int i = 0; i < br[0].NodeCount; ++i) if (w[i * 3 + 2] > w[at * 3 + 2]) at = i;
            regs = br; nodes = bank.NodeCount; skin = new bool[nodes]; foreach (var r in br) { var pin = new System.Collections.Generic.HashSet<int>(r.Pins); for (int i = 0; i < r.NodeCount; ++i) skin[r.Offset + i] = !pin.Contains(i); }
            run = 0; ran = 0; string z = Run(s, w, c, 120, delegate(float t) { for (int k = 0; k < 4; ++k) { float y = w[at * 3 + 1] + (k - 1.5f) * .021f, zz = w[at * 3 + 2] + .008f - .03f * t; c.AddCapsule(w[at * 3] - .035f, y, zz, w[at * 3] + .035f, y, zz, .008f); } });
            Console.WriteLine("breasts with four fingers, for comparison: {0}   {1:F1} ms a step ({2} points)", z, run / ran, bank.NodeCount); Save("breast", s.Positions); s.Dispose();
        }
        return 0;
    }
}
