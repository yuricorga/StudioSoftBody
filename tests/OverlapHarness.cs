using System;
using System.IO;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using StudioSoftBody;

// The whole backend (C2FastSoftBackend) on the captured two-hand pose, in the game's own Mono.
// 1. The same frames, one after the other, with the skin drawn while the next step is solved and
//    without: every result must be the same, bit for bit, and come out in order.
// 2. Frames at 72 a second as in Studio: how many steps a second come out.
// Usage: OverlapHarness.exe <dump dir> <parts: 0, 2 or 4> <detailed fingers: 0 or 1>. See tests/overlap.sh.
namespace BepInEx { internal static class Paths { internal static string GameRootPath = System.IO.Path.GetTempPath() + "sb-overlap"; } }
namespace StudioSoftBody
{
    internal static class SBPlugin
    {
        internal static void LogInfo(string s) { if (s.StartsWith("Soft body timing")) Last = s; }
        internal static string Last = "";
        internal static void LogQuiet(string s) { LogInfo(s); } internal static void LogWarning(string s) { Console.WriteLine("warning: " + s); }
    }
}
static class OverlapHarness
{
    static string dir;
    static float[] F(string n) { byte[] b = File.ReadAllBytes(Path.Combine(dir, n)); float[] f = new float[b.Length / 4]; Buffer.BlockCopy(b, 0, f, 0, b.Length); return f; }
    static int[] I(string n) { byte[] b = File.ReadAllBytes(Path.Combine(dir, n)); int[] f = new int[b.Length / 4]; Buffer.BlockCopy(b, 0, f, 0, b.Length); return f; }
    static uint Hash(float[] v) { byte[] b = new byte[v.Length * 4]; Buffer.BlockCopy(v, 0, b, 0, b.Length); uint h = 2166136261; foreach (byte x in b) h = (h ^ x) * 16777619; return h; }
    static float[] bind, native, render, caps, pose; static int segs; static object[] sdf; static C2DeformationDefinition def; static SBSettings settings; static bool fingers; static float ox, oy, oz;
    static C2DeformationInput Input(long seq, double time, float dt)
    {
        // The hands come in from 6 cm, then knead 4 mm; the body sways 2 cm, so nothing is the same twice.
        float s = scene != 2 && scene >= 0 && scene < 3 ? .5f : time < .6 ? comes * (1f - (float)(time / .6)) : .004f * (float)Math.Sin((time - .6) * 8), b = scene == 0 || scene >= 3 ? 0f : .02f * (float)Math.Sin(time * 3); if (scene >= 3) s = time < .6 ? comes * (1f - (float)(time / .6)) : scene == 4 && time > 3 ? comes * (float)Math.Min(1, time - 3) : 0f; s += nudge; // 4: they rest, then leave
        float[] w = (float[])native.Clone(), r = render == null ? null : (float[])render.Clone();
        for (int i = 0; i < w.Length; i += 3) w[i] += b; if (r != null) for (int i = 0; i < r.Length; i += 3) r[i] += b;
        var input = new C2DeformationInput(1, 1, seq, time, dt, w, null, r); input.Settings = settings;
        float[] c = new float[29 * 7];
        for (int k = 0; k < 29; ++k) { for (int e = 0; e < 2; ++e) { c[k * 7 + e * 3] = caps[k * 7 + e * 3] + ox * s + b; c[k * 7 + e * 3 + 1] = caps[k * 7 + e * 3 + 1] + oy * s; c[k * 7 + e * 3 + 2] = caps[k * 7 + e * 3 + 2] + oz * s; } c[k * 7 + 6] = Math.Max(.001f, caps[k * 7 + 6]); }
        input.Capsules = c; input.CapsuleCount = 29;
        if (fingers)
        {
            float[] q = (float[])pose.Clone(); for (int k = 0; k < segs; ++k) { q[k * 12 + 9] += ox * s + b; q[k * 12 + 10] += oy * s; q[k * 12 + 11] += oz * s; }
            input.FingerSdfs = sdf; input.FingerSegments = new object[segs]; input.FingerPoses = q; input.FingerCount = segs;
        }
        return input;
    }
    static C2FastSoftBackend Start(bool overlap)
    {
        C2FastSoftBackend.Overlap = overlap; var b = new C2FastSoftBackend(def, C2NativeRuntime.EmbeddedBankName); C2DeformationOutput o;
        var fail = typeof(C2FastSoftBackend).GetField("failure", BindingFlags.Instance | BindingFlags.NonPublic); var w = Stopwatch.StartNew();
        if (Environment.GetEnvironmentVariable("DIAG") != null) b.SetDiagnosticMode(true, false, 0);
        while (b.GetSimulatedSourceVertices().Length == 0) { Thread.Sleep(5); if (w.ElapsedMilliseconds > 30000 || fail.GetValue(b) as string != null && ((string)fail.GetValue(b)).Contains(":")) { Console.WriteLine("did not start: " + fail.GetValue(b)); Environment.Exit(2); } } Thread.Sleep(50); while (b.TryConsume(out o)) { } return b;
    }
    // The skin of the same frames, solved the old way and with vectors: how far apart, and how far from the animated skin.
    static float[][] Skins(int frames)
    {
        var b = Start(false); float[][] r = new float[frames][]; int got = 0, sent = 0; var w = Stopwatch.StartNew(); C2DeformationOutput o;
        while (got < frames && w.ElapsedMilliseconds < 50000)
        { if (sent == got) { b.Submit(Input(sent + 1, sent / 35.0, 1 / 35f)); ++sent; } if (!b.TryConsume(out o)) { Thread.Sleep(0); continue; } if (!o.Supported) { Console.WriteLine("failed: " + o.Status); r[got++] = new float[0]; continue; } r[got++] = (float[])o.Values.Clone(); }
        b.Dispose(); return r;
    }
    static void Differ(string name, int frames)
    {
        string far = Environment.GetEnvironmentVariable("NUDGE"); bool hold = Environment.GetEnvironmentVariable("HOLD") != null; int steps = C2FastSoftBackend.StillSteps; C2Vectors.On = hold; if (hold) C2FastSoftBackend.StillSteps = int.MaxValue; float[][] a = Skins(frames); C2FastSoftBackend.StillSteps = steps; C2Vectors.On = far == null; // HOLD: a solver that never holds a still pose against one that does
        nudge = far == null ? 0f : float.Parse(far, System.Globalization.CultureInfo.InvariantCulture); float[][] b = Skins(frames); nudge = 0f; double most = 0, sum = 0, dent = 0, jump = 0, jumpOld = 0; long count = 0; int at = 0; var all = new System.Collections.Generic.List<float>();
        for (int f = 0; f < frames; ++f)
        {
            C2DeformationInput input = Input(f + 1, f / 35.0, 1 / 35f); float[] own = input.RenderNativeWorldPositions ?? input.NativeWorldPositions; if (a[f].Length != b[f].Length) { Console.WriteLine("frame " + f + " failed"); continue; }
            for (int i = 0; i < own.Length; i += 3)
            {
                double x = a[f][i] - own[i], y = a[f][i + 1] - own[i + 1], z = a[f][i + 2] - own[i + 2], d = Math.Sqrt(x * x + y * y + z * z); dent = Math.Max(dent, d); if (d < 1e-6) continue;
                x = a[f][i] - b[f][i]; y = a[f][i + 1] - b[f][i + 1]; z = a[f][i + 2] - b[f][i + 2]; d = Math.Sqrt(x * x + y * y + z * z); all.Add((float)d); sum += d; ++count; if (d > most) { most = d; at = f; }
            }
        }
        var line = new System.Text.StringBuilder(); if (Environment.GetEnvironmentVariable("FRAMES") != null) for (int f = 0; f < frames; f += 6) { double m = 0; for (int i = 0; i < a[f].Length; i += 3) { double x = a[f][i] - b[f][i], y = a[f][i + 1] - b[f][i + 1], z = a[f][i + 2] - b[f][i + 2]; m = Math.Max(m, x * x + y * y + z * z); } line.Append((Math.Sqrt(m) * 1000).ToString("F1") + " "); }
        if (line.Length > 0) Console.WriteLine("  most, every 6th frame: " + line);
        all.Sort(); Console.WriteLine("SKIN {0}: moved from the pose by up to {1:F1} mm; old and new differ by {2:F3} mm on average, 99% below {3:F3}, most {4:F2} mm (frame {5})", name, dent * 1000, sum / Math.Max(1, count) * 1000, all.Count == 0 ? 0 : all[(int)(all.Count * .99)] * 1000, most * 1000, at);
    }
    static uint[] Run(bool overlap, int frames, out string last)
    {
        var b = Start(overlap); var pending = typeof(C2FastSoftBackend).GetField("pending", BindingFlags.Instance | BindingFlags.NonPublic);
        uint[] h = new uint[frames]; int got = 0, sent = 0; last = ""; var w = Stopwatch.StartNew();
        while (got < frames && w.ElapsedMilliseconds < 120000)
        {
            // The next frame as soon as the last was taken, but never two results unread.
            if (sent < frames && sent - got < 2 && pending.GetValue(b) == null) { b.Submit(Input(sent + 1, sent * .02, .02f)); ++sent; }
            C2DeformationOutput o; if (!b.TryConsume(out o)) { Thread.Sleep(0); continue; }
            if (o.SourceSequence != got + 1) Console.WriteLine("out of order: " + o.SourceSequence + " after " + got);
            h[got++] = o.Supported ? Hash(o.Values) : 0; last = o.Status;
        }
        b.Dispose(); return h;
    }
    static void Live(bool overlap, double seconds)
    {
        var b = Start(overlap); var w = Stopwatch.StartNew(); double next = 0, prev = 0; long seq = 0; int outs = 0; double age = 0, from = 1.5; C2DeformationOutput o; var at = new double[(int)(seconds * 100) + 100];
        while (w.Elapsed.TotalSeconds < seconds)
        {
            double now = w.Elapsed.TotalSeconds; if (now < next) { Thread.SpinWait(50); continue; } next = now + 1 / 72.0;
            while (b.TryConsume(out o)) if (now > from) { ++outs; age += now - at[o.SourceSequence]; }
            ++seq; at[seq] = now; b.Submit(Input(seq, now, (float)(now - prev))); prev = now;
        }
        b.Dispose(); Console.WriteLine("  {0}: {1:F0} steps a second, shown {2:F0} ms after its frame", overlap ? "overlapped" : "one by one", outs / (seconds - from), age / outs * 1000);
    }
    static int scene = -1; static float nudge, comes = float.Parse(Environment.GetEnvironmentVariable("COMES") ?? ".06", System.Globalization.CultureInfo.InvariantCulture); // nudge: the hands this much farther away, to see how much a hair's breadth changes
    [System.Runtime.InteropServices.DllImport("kernel32")] static extern IntPtr GetCurrentProcess();
    [System.Runtime.InteropServices.DllImport("kernel32")] static extern IntPtr GetCurrentThread();
    [System.Runtime.InteropServices.DllImport("kernel32")] static extern bool QueryProcessCycleTime(IntPtr p, out ulong c);
    [System.Runtime.InteropServices.DllImport("kernel32")] static extern bool QueryThreadCycleTime(IntPtr p, out ulong c);
    [System.Runtime.InteropServices.DllImport("winmm")] static extern uint timeBeginPeriod(uint ms);
    static double perMs;
    static double Cpu() { ulong p, t; QueryProcessCycleTime(GetCurrentProcess(), out p); QueryThreadCycleTime(GetCurrentThread(), out t); return p - (double)t; }
    // CPU of everything but this thread, frames at a fixed rate.
    static void Cost(string name, double fps, double seconds)
    {
        var b = Start(true); var w = Stopwatch.StartNew(); double next = 0, prev = 0, from = 2.5, c0 = 0, t0 = 0; long seq = 0; int outs = 0; bool on = false; C2DeformationOutput o; string status = "";
        while (w.Elapsed.TotalSeconds < seconds)
        {
            double now = w.Elapsed.TotalSeconds; if (now < next) { Thread.Sleep(1); continue; } next = Math.Max(next + 1 / fps, now);
            if (!on && now > from) { on = true; c0 = Cpu(); t0 = now; }
            while (b.TryConsume(out o)) { if (on) ++outs; status = o.Status; }
            ++seq; b.Submit(Input(seq, now, (float)(now - prev))); prev = now;
        }
        double c = (Cpu() - c0) / perMs, el = (w.Elapsed.TotalSeconds - t0) * 1000; b.Dispose();
        Console.WriteLine("CPU {0} @{1:F0}: {2:F2} threads busy, {3:F1} ms CPU a step, {4:F0} steps/s | {5}", name, fps, c / el, c / Math.Max(1, outs), outs / el * 1000, SBPlugin.Last.Length > 0 ? SBPlugin.Last.Substring(18) : status);
    }
    static int Main(string[] a)
    {
        C2Vectors.On = Environment.GetEnvironmentVariable("VEC") != "0"; dir = a[0]; int parts = int.Parse(a[1]); fingers = a[2] == "1"; bind = F("0.bind.f32"); native = F("0.native.f32"); Array.Resize(ref native, bind.Length); caps = F("0.caps.f32"); pose = F("0.pose.f32"); segs = pose.Length / 12;
        sdf = new object[segs]; for (int k = 0; k < segs; ++k) sdf[k] = C2FastSdf.Build(F("0.seg" + k + ".v.f32"), I("0.seg" + k + ".t.i32"), .006f, .0012f, false);
        { float[] refs = F("0.refs.f32"), x0 = F("0.nodes.f32"); for (int i = 0; i < refs.Length; i += 3) { ox += refs[i] - x0[i]; oy += refs[i + 1] - x0[i + 1]; oz += refs[i + 2] - x0[i + 2]; } float l = (float)Math.Sqrt(ox * ox + oy * oy + oz * oz); ox /= l; oy /= l; oz /= l; }
        float[] v = (float[])SBStore.DefaultValues().Clone(); v[(int)SB.DetailedFingers] = fingers ? 1 : 0; { string set = Environment.GetEnvironmentVariable("SET"); if (set != null) foreach (string q in set.Split(' ')) { string[] kv = q.Split('='); v[(int)Enum.Parse(typeof(SB), kv[0])] = float.Parse(kv[1], System.Globalization.CultureInfo.InvariantCulture); } } settings = new SBSettings(v, null, null);
        int[] bones = new int[bind.Length / 3 * 4]; float[] weights = new float[bones.Length]; for (int i = 0; i < weights.Length; i += 4) weights[i] = 1;
        def = new C2DeformationDefinition(1, 1, true, "test", bind, I("0.tris.i32"), bones, weights); C2RefinedRenderLayout layout = parts == 0 ? null : new C2FastSoftRefinedFactory(C2NativeRuntime.EmbeddedBankName, parts).PrepareRenderLayout(def);
        if (parts != 0 && layout == null) { Console.WriteLine("no layout"); return 1; }
        if (layout != null)
        {
            def = new C2DeformationDefinition(1, 1, true, "test", bind, def.Triangles, bones, weights, layout); render = new float[layout.RenderCount * 3]; Array.Copy(native, render, native.Length);
            for (int r = bind.Length / 3, k = 0; r < layout.RenderCount; ++r, k += 3) for (int c = 0; c < 3; ++c) for (int j = 0; j < 3; ++j) render[r * 3 + c] += layout.SourceBarycentric[k + j] * native[layout.SourceTriangles[k + j] * 3 + c];
        }
        string cpu = Environment.GetEnvironmentVariable("CPU");
        if (cpu != null)
        {
            timeBeginPeriod(1); ulong c0, c1; QueryThreadCycleTime(GetCurrentThread(), out c0); var k = Stopwatch.StartNew(); while (k.ElapsedMilliseconds < 300) Thread.SpinWait(50); QueryThreadCycleTime(GetCurrentThread(), out c1); perMs = (c1 - c0) / k.Elapsed.TotalMilliseconds;
            string sets = Environment.GetEnvironmentVariable("SETS");
            if (sets != null) foreach (string q in sets.Split(';'))
            {
                string[] kv = q.Split('=', '.'); string[] nv = q.Split('='); Type ty = typeof(C2FastSoftBackend).Assembly.GetType("StudioSoftBody." + kv[0]); var fi = ty.GetField(kv[1], BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                fi.SetValue(null, Convert.ChangeType(nv[1], fi.FieldType, System.Globalization.CultureInfo.InvariantCulture));
            }
            string dif = Environment.GetEnvironmentVariable("DIFF"); string[] names2 = { "still", "sway", "hands moving", "hands resting", "hands resting, then leaving" }; if (dif != null) { foreach (string q in dif.Split(' ')) { scene = int.Parse(q); Differ(names2[scene], scene == 4 ? 150 : 140); } return 0; }
            string dump = Environment.GetEnvironmentVariable("DUMP"); if (dump != null) { foreach (string q in cpu.Split(' ')) { scene = int.Parse(q); using (var w = new BinaryWriter(File.Create(dump + q + ".f32"))) foreach (float[] row in Skins(140)) foreach (float x in row) w.Write(x); } return 0; } // the skins, to compare builds
            string[] names = { "still", "sway", "hands moving", "hands resting", "hands resting, then leaving" };
            foreach (string q in cpu.Split(' ')) { string[] sf = q.Split('@'); scene = int.Parse(sf[0]); Cost(names[scene], double.Parse(sf[1]), 9); }
            return 0;
        }
        string last; uint[] one = Run(false, 150, out last), two = Run(true, 150, out last); int differ = 0, failed = 0; for (int i = 0; i < one.Length; ++i) { if (one[i] != two[i]) ++differ; if (one[i] == 0) ++failed; }
        uint all = 2166136261; foreach (uint h in one) all = (all ^ h) * 16777619; Console.WriteLine("  all results together: {0:x8}", all); // compare between builds
        Console.WriteLine("x{0}{1}: {2} of {3} results differ, {4} failed. {5}", parts, fingers ? " + fingers" : "", differ, one.Length, failed, last);
        Live(false, 7); Live(true, 7); Console.WriteLine("  " + SBPlugin.Last); return differ + failed;
    }
}
