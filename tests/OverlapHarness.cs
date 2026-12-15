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
        internal static void LogWarning(string s) { Console.WriteLine("warning: " + s); }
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
        while (b.GetSimulatedSourceVertices().Length == 0) { Thread.Sleep(5); if (w.ElapsedMilliseconds > 30000 || fail.GetValue(b) as string != null && ((string)fail.GetValue(b)).Contains(":")) { Console.WriteLine("did not start: " + fail.GetValue(b)); Environment.Exit(2); } } Thread.Sleep(50); while (b.TryConsume(out o)) { } return b;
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
    static int Main(string[] a)
    {
        dir = a[0]; int parts = int.Parse(a[1]); fingers = a[2] == "1"; bind = F("0.bind.f32"); native = F("0.native.f32"); Array.Resize(ref native, bind.Length); caps = F("0.caps.f32"); pose = F("0.pose.f32"); segs = pose.Length / 12;
        sdf = new object[segs]; for (int k = 0; k < segs; ++k) sdf[k] = C2FastSdf.Build(F("0.seg" + k + ".v.f32"), I("0.seg" + k + ".t.i32"), .006f, .0012f, false);
        { float[] refs = F("0.refs.f32"), x0 = F("0.nodes.f32"); for (int i = 0; i < refs.Length; i += 3) { ox += refs[i] - x0[i]; oy += refs[i + 1] - x0[i + 1]; oz += refs[i + 2] - x0[i + 2]; } float l = (float)Math.Sqrt(ox * ox + oy * oy + oz * oz); ox /= l; oy /= l; oz /= l; }
        float[] v = (float[])SBStore.DefaultValues().Clone(); v[(int)SB.DetailedFingers] = fingers ? 1 : 0; settings = new SBSettings(v, null, null);
        int[] bones = new int[bind.Length / 3 * 4]; float[] weights = new float[bones.Length]; for (int i = 0; i < weights.Length; i += 4) weights[i] = 1;
        def = new C2DeformationDefinition(1, 1, true, "test", bind, I("0.tris.i32"), bones, weights, null); C2RefinedRenderLayout layout = parts == 0 ? null : new C2FastSoftRefinedFactory(C2NativeRuntime.EmbeddedBankName, parts).PrepareRenderLayout(def);
        if (parts != 0 && layout == null) { Console.WriteLine("no layout"); return 1; }
        if (layout != null)
        {
            def = new C2DeformationDefinition(1, 1, true, "test", bind, def.Triangles, bones, weights, null, layout); render = new float[layout.RenderCount * 3]; Array.Copy(native, render, native.Length);
            for (int r = bind.Length / 3, k = 0; r < layout.RenderCount; ++r, k += 3) for (int c = 0; c < 3; ++c) for (int j = 0; j < 3; ++j) render[r * 3 + c] += layout.SourceBarycentric[k + j] * native[layout.SourceTriangles[k + j] * 3 + c];
        }
        string last; uint[] one = Run(false, 150, out last), two = Run(true, 150, out last); int differ = 0, failed = 0; for (int i = 0; i < one.Length; ++i) { if (one[i] != two[i]) ++differ; if (one[i] == 0) ++failed; }
        Console.WriteLine("x{0}{1}: {2} of {3} results differ, {4} failed. {5}", parts, fingers ? " + fingers" : "", differ, one.Length, failed, last);
        Live(false, 7); Live(true, 7); Console.WriteLine("  " + SBPlugin.Last); return differ + failed;
    }
}
