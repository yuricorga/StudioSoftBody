using System;
using System.IO;
using System.Diagnostics;
using StudioSoftBody;

// Speed of a step with two hands of detailed fingers, on the pose captured from Studio
// (softbody-video/hand_dump.py), and a checksum of the results: an optimisation must not change it.
// Run it in the game's own Mono (tests/mono/MonoHost.cs): .NET is several times faster and hides costs.
// Usage: SpeedHarness.exe <bank.bin> <dump dir> [x4: 1]
static class SpeedHarness
{
    static string dir;
    static float[] F(string n) { byte[] b = File.ReadAllBytes(Path.Combine(dir, n)); float[] f = new float[b.Length / 4]; Buffer.BlockCopy(b, 0, f, 0, b.Length); return f; }
    static int[] I(string n) { byte[] b = File.ReadAllBytes(Path.Combine(dir, n)); int[] f = new int[b.Length / 4]; Buffer.BlockCopy(b, 0, f, 0, b.Length); return f; }
    static uint Hash(float[] v) { byte[] b = new byte[v.Length * 4]; Buffer.BlockCopy(v, 0, b, 0, b.Length); uint h = 2166136261; foreach (byte x in b) h = (h ^ x) * 16777619; return h; }
    static double Ms(long t) { return (Stopwatch.GetTimestamp() - t) * 1000.0 / Stopwatch.Frequency; }
    static float[] Grow(float[] src, int[] lt, float[] lb)
    {
        float[] r = new float[src.Length + lt.Length]; Array.Copy(src, r, src.Length);
        for (int k = 0; k < lt.Length; k += 3) for (int c = 0; c < 3; ++c) { float a = 0; for (int j = 0; j < 3; ++j) a += lb[k + j] * src[lt[k + j] * 3 + c]; r[src.Length + k + c] = a; }
        return r;
    }
    static int Main(string[] a)
    {
        dir = a[1]; bool fine = a.Length > 2 && a[2] == "1";
        var bank = C2PreparedNativeBank.Load(Path.GetFullPath(a[0]));
        float[] refs = F("0.refs.f32"), pose = F("0.pose.f32"), caps = F("0.caps.f32");
        int segs = pose.Length / 12; var sdf = new C2FastSdf[segs];
        for (int k = 0; k < segs; ++k) sdf[k] = C2FastSdf.Build(F("0.seg" + k + ".v.f32"), I("0.seg" + k + ".t.i32"), .006f, .0012f, false);
        int useSegs = Environment.GetEnvironmentVariable("SEGS") != null ? 0 : segs, useCaps = Environment.GetEnvironmentVariable("CAPS") != null ? 0 : 29; // what each part costs
        { string e = Environment.GetEnvironmentVariable("SETS"); if (e != null) foreach (string q in e.Split(';')) { string[] kv = q.Split('='); var fi = typeof(C2FastSoftSolver).GetField(kv[0], System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic); fi.SetValue(null, fi.FieldType == typeof(bool) ? (object)(kv[1] == "1") : fi.FieldType == typeof(int) ? (object)int.Parse(kv[1]) : float.Parse(kv[1], System.Globalization.CultureInfo.InvariantCulture)); } }
        var p = new C2FastSoftParams { GoalFrequency = 1.8f, GoalDampingRatio = .55f, Support = .25f, CoreSupport = .5f, Elasticity = .35f, DampingRate = 4f, MaxDeviation = .0935f, BulkFreedom = .92f };
        var solver = new C2FastSoftSolver(bank.SolverRegions(), bank.NodeCount, true); var c = new C2FastColliders();
        // Both hands come in from 6 cm in front of the breasts (mean outward), then keep kneading 4 mm.
        float ox = 0, oy = 0, oz = 0; { float[] x0 = F("0.nodes.f32"); for (int i = 0; i < refs.Length; i += 3) { ox += refs[i] - x0[i]; oy += refs[i + 1] - x0[i + 1]; oz += refs[i + 2] - x0[i + 2]; } float l = (float)Math.Sqrt(ox * ox + oy * oy + oz * oz); ox /= l; oy /= l; oz /= l; }
        double solve = 0; int timed = 0; float prev = .06f; uint sum = 0; const int In = 40, Frames = 100;
        for (int f = 0; f < Frames; ++f)
        {
            float s = f < In ? .06f * (1f - (f + 1) / (float)In) : .004f * (float)Math.Sin((f - In) * .4f);
            c.Clear();
            for (int k = 0; k < useCaps; ++k) c.AddCapsule(caps[k * 7] + ox * s, caps[k * 7 + 1] + oy * s, caps[k * 7 + 2] + oz * s, caps[k * 7 + 3] + ox * s, caps[k * 7 + 4] + oy * s, caps[k * 7 + 5] + oz * s, caps[k * 7 + 6] > .012f ? caps[k * 7 + 6] : .001f);
            for (int k = 0; k < useSegs; ++k)
            {
                float[] R = new float[9]; Array.Copy(pose, k * 12, R, 0, 9); float x = pose[k * 12 + 9], y = pose[k * 12 + 10], z = pose[k * 12 + 11];
                float[] start = new float[12]; Array.Copy(R, start, 9); start[9] = x + ox * prev; start[10] = y + oy * prev; start[11] = z + oz * prev;
                c.AddSdf(sdf[k], R, x + ox * s, y + oy * s, z + oz * s, start, true);
            }
            prev = s; long t = Stopwatch.GetTimestamp(); solver.Step(refs, .05f, p, c, false); if (f >= In) { solve += Ms(t); ++timed; }
            sum = sum * 31 + Hash(solver.Positions);
        }
        Console.WriteLine("solve {0:F2} ms ({1} substeps, {2} contacts), checksum {3:x8}", solve / timed, solver.LastSubsteps, solver.LastContacts, sum);

        float[] src = F("0.src.f32"), bind = F("0.bind.f32"), native = F("0.native.f32"); int[] nodes = I("0.rowNodes.i32"), tris = fine ? I("0.rtris.i32") : I("0.tris.i32");
        if (fine) { int[] lt = I("0.ltri.i32"); float[] lb = F("0.lbary.f32"); src = Grow(src, lt, lb); bind = Grow(bind, lt, lb); } else Array.Resize(ref native, src.Length);
        int rows = src.Length / 3; bool[] sim = new bool[rows]; for (int i = 0; i < rows; ++i) sim[i] = nodes[i] >= 0;
        C2FingerSkin.Outward outward = delegate(int row, out float x, out float y, out float z) { uint inside; x = y = z = 0; return nodes[row] >= 0 && solver.OneSidedAt(nodes[row], out x, out y, out z, out inside); };
        var skin = new C2FingerSkin(rows, tris, sim, bind); var pool = new C2WorkerPool(); if (Environment.GetEnvironmentVariable("SERIAL") == null) skin.Pool = pool; var shapes = new C2FingerSkin.Shapes();
        double ms = 0; int n = 0; uint h = 0; float[] o = new float[src.Length];
        for (int f = 0; f < 60; ++f)
        {
            Array.Copy(src, o, o.Length); shapes.Clear(); float s = .004f * (float)Math.Sin(f * .4f); float[] q = (float[])pose.Clone();
            for (int k = 0; k < segs; ++k) { q[k * 12 + 9] += ox * s; q[k * 12 + 10] += oy * s; q[k * 12 + 11] += oz * s; shapes.Add(sdf[k], q, k * 12); }
            long t = Stopwatch.GetTimestamp(); skin.Apply(o, native, shapes, outward, .00125f); if (f >= 10) { ms += Ms(t); ++n; }
            h = h * 31 + Hash(o);
        }
        Console.WriteLine("finger skin {0:F2} ms ({1} rows, {2}), checksum {3:x8}", ms / n, skin.LastZone, fine ? "x4" : "body mesh", h);
        // The rest of the skin after the solve: out of fingers and capsules, dents smoothed (as C2FastSoftBackend.FinishSkin).
        c.Clear(); for (int k = 0; k < 29; ++k) c.AddCapsule(caps[k * 7], caps[k * 7 + 1], caps[k * 7 + 2], caps[k * 7 + 3], caps[k * 7 + 4], caps[k * 7 + 5], caps[k * 7 + 6]);
        for (int k = 0; k < segs; ++k) { float[] R = new float[9]; Array.Copy(pose, k * 12, R, 0, 9); c.AddSdf(sdf[k], R, pose[k * 12 + 9], pose[k * 12 + 10], pose[k * 12 + 11], null, true); }
        if (Environment.GetEnvironmentVariable("SERIAL") == null) solver.Pool = pool;
        var smooth = new C2SkinSmooth(rows, tris, sim, bind); double[] part = new double[3]; h = 0; long at = 0;
        var ids = new System.Collections.Generic.List<int>(); var idn = new System.Collections.Generic.List<int>(); for (int i = 0; i < rows; ++i) if (sim[i]) { ids.Add(i); idn.Add(nodes[i]); }
        int[] ida = ids.ToArray(), na = idn.ToArray();
        C2SkinSmooth.Projector push = delegate(float[] v, int[] pi, int[] pn, int pc) { long t0 = Stopwatch.GetTimestamp(); solver.ProjectSkinOnSdfs(v, pi, pn, c, .00125f, pc); part[1] += Ms(t0); t0 = Stopwatch.GetTimestamp(); solver.ProjectSkinOnCapsules(v, pi, pn, c, .00125f, pc); part[2] += Ms(t0); };
        for (int f = 0; f < 60; ++f)
        {
            if (f == 10) { part[0] = part[1] = part[2] = 0; } Array.Copy(src, o, o.Length);
            at = Stopwatch.GetTimestamp(); push(o, ida, na, ida.Length); smooth.Apply(o, native, nodes, push); part[0] += Ms(at); h = h * 31 + Hash(o);
        }
        Console.WriteLine("rest of the skin {0:F2} ms (fingers {1:F2}, capsules {2:F2}), checksum {3:x8}", part[0] / 50, part[1] / 50, part[2] / 50, h);
        pool.Dispose(); solver.Dispose(); return 0;
    }
}
