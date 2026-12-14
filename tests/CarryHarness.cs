using System;
using System.Globalization;
using System.IO;
using StudioSoftBody;

// A hanging breast lifted high by the captured hand (softbody-video/lift_dump.py): the hand starts below it and
// rises to where it was captured. Does the whole breast come along, or is part of it left on the ribs?
// Usage: CarryHarness.exe <bank.bin> <dump dir> <out.f32> [Solver static or param=value;...]
// Env: LIFT (m, .28), SIDE (m, 0), FRAMES (more frames of holding still), TIPS=1 (writes nodes next to out)
static class CarryHarness
{
    static string dir; static CultureInfo ci = CultureInfo.InvariantCulture;
    static float Env(string n, float d) { string s = Environment.GetEnvironmentVariable(n); return s == null ? d : float.Parse(s, ci); }
    static float[] F(string n) { byte[] b = File.ReadAllBytes(Path.Combine(dir, n)); float[] f = new float[b.Length / 4]; Buffer.BlockCopy(b, 0, f, 0, b.Length); return f; }
    static int[] I(string n) { byte[] b = File.ReadAllBytes(Path.Combine(dir, n)); int[] f = new int[b.Length / 4]; Buffer.BlockCopy(b, 0, f, 0, b.Length); return f; }
    static void Save(string n, float[] o) { byte[] b = new byte[o.Length * 4]; Buffer.BlockCopy(o, 0, b, 0, b.Length); File.WriteAllBytes(n, b); }
    static int Main(string[] a)
    {
        dir = a[1]; float lift = Env("LIFT", .28f), side = Env("SIDE", 0f);
        var bank = a[0].Contains("small") ? C2PreparedNativeBank.LoadSmall(File.ReadAllBytes(a[0])) : C2PreparedNativeBank.Load(Path.GetFullPath(a[0])); float[] refs = F("0.refs.f32"), pose = F("0.pose.f32"), caps = F("0.caps.f32"), native = F("0.native.f32");
        int rows = F("0.src.f32").Length; Array.Resize(ref native, rows);
        var p = new C2FastSoftParams { GoalFrequency = 1.8f, GoalDampingRatio = .55f, Support = .25f, CoreSupport = .5f, Elasticity = .35f, DampingRate = 3.1f, GravityScale = .51f, MaxDeviation = .16f, BulkFreedom = .95f, PropGrip = .1f, DeformationOnly = true, Separation = false };
        if (a.Length > 3) foreach (string q in a[3].Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string[] kv = q.Split('='); var fl = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var f = typeof(C2FastSoftParams).GetField(kv[0], fl); object on = p; if (f == null) { f = typeof(C2FastSoftSolver).GetField(kv[0], fl); on = null; }
            f.SetValue(on, f.FieldType == typeof(bool) ? (object)(kv[1] == "1") : f.FieldType == typeof(int) ? (object)int.Parse(kv[1]) : float.Parse(kv[1], ci));
        }
        int segs = (int)Env("SEGS", 15f); var sdf = new C2FastSdf[segs]; for (int k = 0; k < segs; ++k) sdf[k] = C2FastSdf.Build(F("0.seg" + k + ".v.f32"), I("0.seg" + k + ".t.i32"), .006f, .0012f, false);
        { float oz = Env("OUTZ", 0f), ox2 = Env("OUTX", 0f); for (int k = 0; k < pose.Length / 12; ++k) { pose[k * 12 + 11] += oz; pose[k * 12 + 9] += ox2; } for (int k = 0; k < 29; ++k) { caps[k * 7 + 2] += oz; caps[k * 7 + 5] += oz; caps[k * 7] += ox2; caps[k * 7 + 3] += ox2; } }
        float hx = 0, hy = 0, hz = 0; for (int k = 0; k < segs; ++k) { hx += pose[k * 12 + 9] / segs; hy += pose[k * 12 + 10] / segs; hz += pose[k * 12 + 11] / segs; }
        var solver = new C2FastSoftSolver(bank.SolverRegions(), bank.NodeCount, true); var c = new C2FastColliders();
        int[] rn = new int[rows / 3]; for (int i = 0; i < rn.Length; ++i) rn[i] = -1; int[] ids = bank.SimulatedSourceVertexIds(), idn = bank.SimulatedSourceVertexNodes(ids); for (int i = 0; i < ids.Length; ++i) rn[ids[i]] = idn[i];
        var ribs = C2RibCage.Build(F("0.bind.f32"), I("0.tris.i32"), rn, bank.RegionOffsets()); ribs.Follow(native); if (Env("RIBS", 1f) > 0) solver.Ribs = ribs;
        float pu = -lift, ps = side; float[] last = null; float fwd = Env("FWD", 0f); int inn = fwd > 0f ? 60 : 0; float pw = fwd; int up = 180 + inn, more = (int)Env("FRAMES", 150f); double ms = 0;
        for (int f = 0; f < up + more; ++f)
        {
            float t = Math.Max(0f, Math.Min(1f, (f + 1f - inn) / (up - inn))), w2 = inn > 0 ? fwd * Math.Max(0f, 1f - (f + 1f) / inn) : 0f, u = -lift * (1 - t), s = side * (1 - t);
            c.Clear();
            for (int k = 0; k < 29; ++k)
            {
                int b = k * 7; float mx = .5f * (caps[b] + caps[b + 3]) - hx, my = .5f * (caps[b + 1] + caps[b + 4]) - hy, mz = .5f * (caps[b + 2] + caps[b + 5]) - hz; if (mx * mx + my * my + mz * mz > .16f * .16f) continue;
                c.AddCapsule(caps[b] + s, caps[b + 1] + u, caps[b + 2] + w2, caps[b + 3] + s, caps[b + 4] + u, caps[b + 5] + w2, caps[b + 6]);
            }
            for (int k = 0; k < segs; ++k)
            {
                float[] R = new float[9], st = new float[12]; Array.Copy(pose, k * 12, R, 0, 9); Array.Copy(R, st, 9); float x = pose[k * 12 + 9], y = pose[k * 12 + 10], z = pose[k * 12 + 11];
                st[9] = x + ps; st[10] = y + pu; st[11] = z + pw; c.AddSdf(sdf[k], R, x + s, y + u, z + w2, st, true);
            }
            ps = s; pu = u; pw = w2; var w = System.Diagnostics.Stopwatch.StartNew(); solver.Step(refs, 1f / 60f, p, c, false); ms += w.Elapsed.TotalMilliseconds;
            // INIT=1: from the captured, already lifted tissue (LIFT=0), does it get into shape?
            if (f == 0 && Env("INIT", 0f) > 0f) { float[] x0 = F("0.nodes.f32"); Array.Copy(x0, solver.Positions, x0.Length); }
            if (f == up + more - 2) last = (float[])solver.Positions.Clone();
        }
        float[] X = solver.Positions; float calm = 0; for (int i = 0; i < X.Length; ++i) calm = Math.Max(calm, Math.Abs(X[i] - last[i]));
        C2PreparedNativeBank.SolverRegion g = null; float best = 9;
        foreach (var r in bank.SolverRegions()) { float mx = 0; for (int i = 0; i < r.NodeCount; ++i) mx += refs[(r.Offset + i) * 3]; mx = Math.Abs(mx / r.NodeCount - hx); if (mx < best) { best = mx; g = r; } }
        float lo = 9, hi = -9; for (int i = 0; i < g.NodeCount; ++i) { float y = refs[(g.Offset + i) * 3 + 1]; lo = Math.Min(lo, y); hi = Math.Max(hi, y); }
        double[] sum = new double[6]; int[] n = new int[6]; for (int i = 0; i < g.NodeCount; ++i) { int b = (g.Offset + i) * 3; int bin = Math.Min(5, (int)(6 * (refs[b + 1] - lo) / (hi - lo))); sum[bin] += X[b + 1] - refs[b + 1]; ++n[bin]; }
        Console.Write("rise (mm) bottom to top:"); for (int k = 0; k < 6; ++k) Console.Write(" " + (sum[k] / Math.Max(1, n[k]) * 1000).ToString("F0", ci)); Console.WriteLine(", still moving " + (calm * 1000).ToString("F2", ci) + " mm/frame, " + (ms / (up + more)).ToString("F1", ci) + " ms/step, pins " + g.Pins.Length + " of " + g.NodeCount);
        if (Env("OUTZ", 0f) == 0f) { float[] jig = (float[])native.Clone(); long fa = 0, fb = 0; var w = System.Diagnostics.Stopwatch.StartNew(); for (int k = 0; k < 40; ++k) ribs.Follow(native); fa = w.ElapsedTicks; for (int k = 0; k < 40; ++k) { for (int i = 0; i < jig.Length; i += 3) jig[i] = native[i] * (1f + .02f * (k % 2)); w = System.Diagnostics.Stopwatch.StartNew(); ribs.Follow(jig); fb += w.ElapsedTicks; } ribs.Follow(native); Console.WriteLine("rib sheet ms: same shape " + (fa * 25.0 / System.Diagnostics.Stopwatch.Frequency).ToString("F2") + ", new shape " + (fb * 25.0 / System.Diagnostics.Stopwatch.Frequency).ToString("F2")); }
        float[] o = new float[native.Length]; bank.TryTransferInto(native, refs, X, o); var edge = Env("EDGE", 1f) > 0 ? C2SkinEdge.Build(F("0.bind.f32"), I("0.tris.i32"), bank.SimulatedSourceVertexIds()) : null; if (edge != null) edge.Apply(native, o);
        solver.ProjectSkinOnSdfs(o, ids, idn, c, .00125f, ids.Length); solver.ProjectSkinOnCapsules(o, ids, idn, c, .00125f);
        if (Env("SMOOTH", 1f) > 0)
        {
            bool[] sk = new bool[rn.Length]; for (int i = 0; i < sk.Length; ++i) sk[i] = rn[i] >= 0; var sm = new C2SkinSmooth(rn.Length, I("0.tris.i32"), sk, F("0.bind.f32"));
            C2SkinSmooth.Projector push = delegate(float[] oo, int[] pi, int[] pn, int pc) { solver.ProjectSkinOnSdfs(oo, pi, pn, c, .00125f, pc); solver.ProjectSkinOnCapsules(oo, pi, pn, c, .00125f, pc); };
            if (a[0].Contains("small")) sm.ApplyWide(o, native, rn, push, (int)Env("PASSES", 12f)); else sm.Apply(o, native, rn, push);
        }
        int held = solver.Ribs != null ? ribs.Hold(o, native, ids, rn) : 0; float worst = 0; foreach (int r in ids) { float d, d0, nx, ny, nz; if (ribs.Above(ribs.SideOf(rn[r]), o[r * 3], o[r * 3 + 1], o[r * 3 + 2], out d, out nx, out ny, out nz)) { ribs.Above(ribs.SideOf(rn[r]), native[r * 3], native[r * 3 + 1], native[r * 3 + 2], out d0, out nx, out ny, out nz); worst = Math.Min(worst, d - Math.Min(0f, d0)); } }
        Console.WriteLine("skin deepest past the ribs " + (-worst * 1000).ToString("F1", ci) + " mm, rows held " + held);
        Save(a[2], o); Save(a[2] + ".nodes", (float[])X.Clone()); solver.Dispose(); return 0;
    }
}
