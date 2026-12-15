using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using StudioSoftBody;

// The captured hand (softbody-video/hand_dump.py) holds the breast as captured, then goes up. How far
// does the rest of the breast come along, and does its underside keep a round shape or fold into an S?
// Reports the rise of the skin by height (bottom to top) and by distance from the chest wall; writes the body rows.
// Usage: HandLiftHarness.exe <bank.bin> <dump dir> <out.f32> [lift m = .06] [Solver static or param=value;...]
static class HandLiftHarness
{
    static string dir; static CultureInfo ci = CultureInfo.InvariantCulture;
    static float[] F(string n) { byte[] b = File.ReadAllBytes(Path.Combine(dir, n)); float[] f = new float[b.Length / 4]; Buffer.BlockCopy(b, 0, f, 0, b.Length); return f; }
    static int[] I(string n) { byte[] b = File.ReadAllBytes(Path.Combine(dir, n)); int[] f = new int[b.Length / 4]; Buffer.BlockCopy(b, 0, f, 0, b.Length); return f; }
    static double Vol(float[] p, int o, int[] t, int i) { int a = (o + t[i]) * 3, b = (o + t[i + 1]) * 3, c = (o + t[i + 2]) * 3, d = (o + t[i + 3]) * 3; double x1 = p[b] - p[a], y1 = p[b + 1] - p[a + 1], z1 = p[b + 2] - p[a + 2], x2 = p[c] - p[a], y2 = p[c + 1] - p[a + 1], z2 = p[c + 2] - p[a + 2], x3 = p[d] - p[a], y3 = p[d + 1] - p[a + 1], z3 = p[d + 2] - p[a + 2]; return x1 * (y2 * z3 - z2 * y3) + y1 * (z2 * x3 - x2 * z3) + z1 * (x2 * y3 - y2 * x3); }
    static int Main(string[] a)
    {
        dir = a[1]; float lift = a.Length > 3 ? float.Parse(a[3], ci) : .06f;
        var bank = C2PreparedNativeBank.Load(Path.GetFullPath(a[0])); float[] refs = F("0.refs.f32"), pose = F("0.pose.f32"), caps = F("0.caps.f32"), native = F("0.native.f32");
        Array.Resize(ref native, F("0.src.f32").Length);
        // The user's settings on 2026-12-14 (contact only, separation off).
        var p = new C2FastSoftParams { GoalFrequency = 1.8f, GoalDampingRatio = .55f, Support = .25f, CoreSupport = .5f, Elasticity = .35f, DampingRate = 3.1f, GravityScale = .51f, MaxDeviation = .16f, BulkFreedom = .95f, PropGrip = .1f, DeformationOnly = true, Separation = false };
        if (a.Length > 4) foreach (string q in a[4].Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string[] kv = q.Split('='); var fl = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var f = typeof(C2FastSoftParams).GetField(kv[0], fl); object on = p; if (f == null) { f = typeof(C2FastSoftSolver).GetField(kv[0], fl); on = null; }
            f.SetValue(on, f.FieldType == typeof(bool) ? (object)(kv[1] == "1") : f.FieldType == typeof(int) ? (object)int.Parse(kv[1]) : float.Parse(kv[1], ci));
        }
        float down = float.Parse(Environment.GetEnvironmentVariable("DOWN") ?? "0", ci); // start lower
        for (int k = 0; k < caps.Length / 7; ++k) { caps[k * 7 + 1] -= down; caps[k * 7 + 4] -= down; } for (int k = 0; k < pose.Length / 12; ++k) pose[k * 12 + 10] -= down;
        int segs = 15; var sdf = new C2FastSdf[segs]; for (int k = 0; k < segs; ++k) sdf[k] = C2FastSdf.Build(F("0.seg" + k + ".v.f32"), I("0.seg" + k + ".t.i32"), .006f, .0012f, false);
        // The capsules that belong to this hand: palm, hand and forearm next to the finger segments.
        float hx = 0, hy = 0, hz = 0; for (int k = 0; k < segs; ++k) { hx += pose[k * 12 + 9] / segs; hy += pose[k * 12 + 10] / segs; hz += pose[k * 12 + 11] / segs; }
        var solver = new C2FastSoftSolver(bank.SolverRegions(), bank.NodeCount, true); var c = new C2FastColliders();
        float[] x0 = F("0.nodes.f32"); float ox = 0, oy = 0, oz = 0; for (int i = 0; i < refs.Length; i += 3) { ox += refs[i] - x0[i]; oy += refs[i + 1] - x0[i + 1]; oz += refs[i + 2] - x0[i + 2]; }
        float ol = (float)Math.Sqrt(ox * ox + oy * oy + oz * oz); ox /= ol; oy /= ol; oz /= ol;
        float ps = .06f, pu = 0; float[] held = null, last = null; float calm = 0;
        float fps = float.Parse(Environment.GetEnvironmentVariable("FPS") ?? "60", ci), step = 60f / fps; int frames = (int)(420 / step), hold = (int)(100 / step) - 1; // the same movement in other steps
        for (int fi = 0; fi < frames; ++fi)
        {
            float f = (fi + 1) * step - 1, s = f < 59 ? .06f * (1 - (f + 1) / 60f) : 0f, u = f < 99 ? 0f : lift * Math.Min(1f, (f - 99) / 120f);
            c.Clear();
            for (int k = 0; k < 29; ++k)
            {
                int b = k * 7; float mx = .5f * (caps[b] + caps[b + 3]) - hx, my = .5f * (caps[b + 1] + caps[b + 4]) - hy, mz = .5f * (caps[b + 2] + caps[b + 5]) - hz; if (mx * mx + my * my + mz * mz > .14f * .14f) continue;
                c.AddCapsule(caps[b] + ox * s, caps[b + 1] + oy * s + u, caps[b + 2] + oz * s, caps[b + 3] + ox * s, caps[b + 4] + oy * s + u, caps[b + 5] + oz * s, caps[b + 6]);
            }
            for (int k = 0; k < segs; ++k)
            {
                float[] R = new float[9], st = new float[12]; Array.Copy(pose, k * 12, R, 0, 9); Array.Copy(R, st, 9); float x = pose[k * 12 + 9], y = pose[k * 12 + 10], z = pose[k * 12 + 11];
                st[9] = x + ox * ps; st[10] = y + oy * ps + pu; st[11] = z + oz * ps; c.AddSdf(sdf[k], R, x + ox * s, y + oy * s + u, z + oz * s, st, true);
            }
            ps = s; pu = u; solver.Step(refs, 1f / fps, p, c, false);
            if (fi == hold) held = (float[])solver.Positions.Clone();
            if (fi == frames - 2) last = (float[])solver.Positions.Clone();
        }
        float[] X = solver.Positions; for (int i = 0; i < X.Length; ++i) calm = Math.Max(calm, Math.Abs(X[i] - last[i]));
        // The held breast: region whose middle is nearest the hand.
        C2PreparedNativeBank.SolverRegion g = null; float best = 9;
        foreach (var r in bank.SolverRegions()) { float mx = 0, my = 0, mz = 0; for (int i = 0; i < r.NodeCount; ++i) { int b = (r.Offset + i) * 3; mx += refs[b]; my += refs[b + 1]; mz += refs[b + 2]; } mx = mx / r.NodeCount - hx; my = my / r.NodeCount - hy; mz = mz / r.NodeCount - hz; float d = mx * mx + my * my + mz * mz; if (d < best) { best = d; g = r; } }
        float lo = 9, hi = -9; for (int i = 0; i < g.NodeCount; ++i) { float y = held[(g.Offset + i) * 3 + 1]; lo = Math.Min(lo, y); hi = Math.Max(hi, y); }
        double[] sum = new double[6]; int[] n = new int[6]; for (int i = 0; i < g.NodeCount; ++i) { int b = (g.Offset + i) * 3; int bin = Math.Min(5, (int)(6 * (held[b + 1] - lo) / (hi - lo))); sum[bin] += X[b + 1] - held[b + 1]; ++n[bin]; }
        Console.Write("rise (mm) bottom to top:"); for (int k = 0; k < 6; ++k) Console.Write(" " + (sum[k] / Math.Max(1, n[k]) * 1000).ToString("F0", ci)); Console.Write("  of " + lift * 1000 + ", still moving " + (calm * 1000).ToString("F2", ci) + " mm/frame, height " + ((hi - lo) * 1000).ToString("F0", ci));
        int[] tt = g.Tets; double v0 = 0, v1 = 0; int flat = 0, inside = 0; for (int t = 0; t < tt.Length; t += 4) { double q0 = Vol(refs, g.Offset, tt, t), q1 = Vol(X, g.Offset, tt, t); v0 += q0; v1 += q1; if (q1 / q0 < .3) ++flat; if (q1 / q0 < 0) ++inside; }
        Console.WriteLine(", volume " + (v1 / v0 * 100).ToString("F1", ci) + " %, squashed tets " + flat + ", inside out " + inside + " of " + tt.Length / 4);
        float[] o = new float[native.Length]; bank.TryTransferInto(native, refs, X, o); byte[] bytes = new byte[o.Length * 4]; Buffer.BlockCopy(o, 0, bytes, 0, bytes.Length); File.WriteAllBytes(a[2], bytes); solver.Dispose(); return 0;
    }
}
