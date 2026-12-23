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
        float s = time < .6 ? .06f * (1f - (float)(time / .6)) : .004f * (float)Math.Sin((time - .6) * 8), b = .02f * (float)Math.Sin(time * 3);
        if (cpu == "still") { b = 0f; if (time >= .6) s = 0f; } if (cpu == "sway") s = .5f;
        float[] w = (float[])native.Clone(), r = render == null ? null : (float[])render.Clone();
        for (int i = 0; i < w.Length; i += 3) w[i] += b; if (r != null) for (int i = 0; i < r.Length; i += 3) r[i] += b;
        var input = new C2DeformationInput(1, 1, seq, time, dt, w, null, r); input.Settings = settings;
        float[] c = new float[29 * 7];
        for (int k = 0; k < 29; ++k) { for (int e = 0; e < 2; ++e) { c[k * 7 + e * 3] = caps[k * 7 + e * 3] + ox * s + b; c[k * 7 + e * 3 + 1] = caps[k * 7 + e * 3 + 1] + oy * s; c[k * 7 + e * 3 + 2] = caps[k * 7 + e * 3 + 2] + oz * s; } c[k * 7 + 6] = Math.Max(.001f, caps[k * 7 + 6]); }
        input.Capsules = c; input.CapsuleCount = 29;
#if NEW
        string tp = Environment.GetEnvironmentVariable("TAPER"); // the far end thinner by this share (negative: thicker)
        if (tp != null) { float t = float.Parse(tp, System.Globalization.CultureInfo.InvariantCulture); input.CapsuleEnds = new float[29]; for (int k = 0; k < 29; ++k) input.CapsuleEnds[k] = c[k * 7 + 6] * (c[k * 7 + 6] > .02f ? 1f - t : 1f); }
#endif
#if NEW
        // FLAT=1: the two palms (capsules 12 and 18) as the flat ones fitted to his skin, turned by the knuckles of the
        // captured hand; FLAT=0.001: their middle and ends as before, only told to be (next to nothing) wide.
        string flat = Environment.GetEnvironmentVariable("FLAT");
        if (flat != null)
        {
            if (input.CapsuleEnds == null) { input.CapsuleEnds = new float[29]; for (int k = 0; k < 29; ++k) input.CapsuleEnds[k] = c[k * 7 + 6]; } input.CapsuleWide = new float[29 * 5];
            for (int hand = 0; hand < 2; ++hand)
            {
                int k = hand == 0 ? 12 : 18, o = k * 7, i0 = (hand * 15 + 3) * 12 + 9, l0 = (hand * 15 + 12) * 12 + 9; double[] d = new double[3], sd = new double[3]; double n = 0, dot = 0;
                for (int j = 0; j < 3; ++j) { d[j] = c[o + 3 + j] - c[o + j]; n += d[j] * d[j]; } n = Math.Sqrt(n); for (int j = 0; j < 3; ++j) { d[j] /= n; sd[j] = pose[l0 + j] - pose[i0 + j]; dot += sd[j] * d[j]; }
                n = 0; for (int j = 0; j < 3; ++j) { sd[j] -= dot * d[j]; n += sd[j] * sd[j]; } n = Math.Sqrt(n); for (int j = 0; j < 3; ++j) { sd[j] /= n; input.CapsuleWide[k * 5 + j] = (float)sd[j]; }
                if (flat != "1") { input.CapsuleWide[k * 5 + 3] = input.CapsuleWide[k * 5 + 4] = float.Parse(flat, System.Globalization.CultureInfo.InvariantCulture); continue; }
                double g = hand == 0 ? 1 : -1; double[] dp = { g * (d[1] * sd[2] - d[2] * sd[1]), g * (d[2] * sd[0] - d[0] * sd[2]), g * (d[0] * sd[1] - d[1] * sd[0]) };
                for (int j = 0; j < 3; ++j) { float e = c[o + 3 + j]; c[o + j] = (float)(e - .061 * d[j] - .003 * sd[j] + .0063 * dp[j]); c[o + 3 + j] = (float)(e - .0042 * d[j] + .0048 * sd[j] + .0064 * dp[j]); }
                c[o + 6] = .0151f; input.CapsuleEnds[k] = .0093f; input.CapsuleWide[k * 5 + 3] = .0138f; input.CapsuleWide[k * 5 + 4] = .0251f;
            }
        }
#endif
        if (fingers)
        {
            float[] q = (float[])pose.Clone(); for (int k = 0; k < segs; ++k) { q[k * 12 + 9] += ox * s + b; q[k * 12 + 10] += oy * s; q[k * 12 + 11] += oz * s; }
            input.FingerSdfs = sdf; input.FingerSegments = new object[segs]; input.FingerPoses = q; input.FingerCount = segs;
        }
        return input;
    }
    static C2FastSoftBackend Start(bool overlap)
    {
         var b = new C2FastSoftBackend(def, C2NativeRuntime.EmbeddedBankName); C2DeformationOutput o;
        var fail = typeof(C2FastSoftBackend).GetField("failure", BindingFlags.Instance | BindingFlags.NonPublic); var w = Stopwatch.StartNew();
        while (b.GetSimulatedSourceVertices().Length == 0) { Thread.Sleep(5); if (w.ElapsedMilliseconds > 30000 || fail.GetValue(b) as string != null && ((string)fail.GetValue(b)).Contains(":")) { Console.WriteLine("did not start: " + fail.GetValue(b)); Environment.Exit(2); } } Thread.Sleep(50); while (b.TryConsume(out o)) { } return b;
    }
    static double total, solve;
    // CPU=still, sway or hands: processor time of the whole process for one frame at 40 a second, all threads together.
    static string cpu = Environment.GetEnvironmentVariable("CPU");
    static void Cpu()
    {
        var b = Start(true); var w = Stopwatch.StartNew(); double next = 0, prev = 0, from = 3.5, at = 0; long seq = 0; int sent = 0; TimeSpan first = TimeSpan.Zero; C2DeformationOutput o;
        while (w.Elapsed.TotalSeconds < from + 4)
        {
            double now = w.Elapsed.TotalSeconds; if (now < next) { Thread.Sleep(1); continue; } next = now + 1 / 40.0;
            while (b.TryConsume(out o)) { }
            if (at == 0 && now > from) { at = now; first = Process.GetCurrentProcess().TotalProcessorTime; } if (at > 0) ++sent;
            b.Submit(Input(++seq, now, (float)(now - prev))); prev = now;
        }
        double used = (Process.GetCurrentProcess().TotalProcessorTime - first).TotalMilliseconds; Console.WriteLine("{0}: {1:F1} ms of processor time a frame, {2:F2} threads busy", cpu, used / sent, used / 1000 / (w.Elapsed.TotalSeconds - at)); b.Dispose();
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
            if (got >= 90) { string ms = o.Status.Substring(12, o.Status.IndexOf(" ms") - 12); total += double.Parse(ms, System.Globalization.CultureInfo.InvariantCulture); ms = o.Status.Substring(o.Status.IndexOf("(") + 1); solve += double.Parse(ms.Substring(0, ms.IndexOf(" ")), System.Globalization.CultureInfo.InvariantCulture); byte[] by = new byte[o.Values.Length * 4]; Buffer.BlockCopy(o.Values, 0, by, 0, by.Length); using (var fs = new FileStream(Environment.GetEnvironmentVariable("DUMP"), got == 90 ? FileMode.Create : FileMode.Append)) fs.Write(by, 0, by.Length); } h[got++] = o.Supported ? 1u : 0; last = o.Status;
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
    static int Main(string[] a)
    {
        { string e = Environment.GetEnvironmentVariable("ONESIDED"); if (e != null) C2FastSoftSolver.OneSidedMaxRadius = float.Parse(e, System.Globalization.CultureInfo.InvariantCulture); }
        dir = a[0]; int parts = int.Parse(a[1]); fingers = a[2] == "1"; bind = F("0.bind.f32"); native = F("0.native.f32"); Array.Resize(ref native, bind.Length); caps = F("0.caps.f32"); pose = F("0.pose.f32"); segs = pose.Length / 12;
        sdf = new object[segs]; for (int k = 0; k < segs; ++k) { float[] lv = F("0.seg" + k + ".v.f32"); int[] lt = I("0.seg" + k + ".t.i32");
            sdf[k] = C2FastSdf.Build(lv, lt, .006f, .0012f, false); }
        { float[] refs = F("0.refs.f32"), x0 = F("0.nodes.f32"); for (int i = 0; i < refs.Length; i += 3) { ox += refs[i] - x0[i]; oy += refs[i + 1] - x0[i + 1]; oz += refs[i + 2] - x0[i + 2]; } float l = (float)Math.Sqrt(ox * ox + oy * oy + oz * oz); ox /= l; oy /= l; oz /= l; }
        float[] v = (float[])SBStore.DefaultValues().Clone(); v[(int)SB.DetailedFingers] = fingers ? 1 : 0; foreach (string e in (Environment.GetEnvironmentVariable("SET") ?? "").Split(',')) if (e != "") { string[] kv = e.Split('='); if (Enum.IsDefined(typeof(SB), kv[0])) v[(int)(SB)Enum.Parse(typeof(SB), kv[0])] = float.Parse(kv[1], System.Globalization.CultureInfo.InvariantCulture); } settings = new SBSettings(v, null, null);
        int[] bones = new int[bind.Length / 3 * 4]; float[] weights = new float[bones.Length]; for (int i = 0; i < weights.Length; i += 4) weights[i] = 1;
        def = new C2DeformationDefinition(1, 1, true, "test", bind, I("0.tris.i32"), bones, weights, null); C2RefinedRenderLayout layout = parts == 0 ? null : new C2FastSoftRefinedFactory(C2NativeRuntime.EmbeddedBankName, parts).PrepareRenderLayout(def);
        if (parts != 0 && layout == null) { Console.WriteLine("no layout"); return 1; }
        if (layout != null)
        {
#if NEW
            def = new C2DeformationDefinition(1, 1, true, "test", bind, def.Triangles, bones, weights, layout);
#else
            def = new C2DeformationDefinition(1, 1, true, "test", bind, def.Triangles, bones, weights, null, layout);
#endif
            render = new float[layout.RenderCount * 3]; Array.Copy(native, render, native.Length);
            for (int r = bind.Length / 3, k = 0; r < layout.RenderCount; ++r, k += 3) for (int c = 0; c < 3; ++c) for (int j = 0; j < 3; ++j) render[r * 3 + c] += layout.SourceBarycentric[k + j] * native[layout.SourceTriangles[k + j] * 3 + c];
        }
#if NEW
        C2Vectors.Start(); if (Environment.GetEnvironmentVariable("VEC") == "0") C2Vectors.On = false; Console.WriteLine("vectors " + (C2Vectors.On ? "on" : "off")); // as the plugin does
#endif
        if (cpu != null) { Cpu(); return 0; }
        string last; Run(false, 130, out last); Console.WriteLine("average of 40 frames: {0:F1} ms, physics {1:F1}, skin {2:F1}", total / 40, solve / 40, (total - solve) / 40); return 0;
    }
}
