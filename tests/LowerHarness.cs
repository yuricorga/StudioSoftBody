using UnityEngine;
using System;
using System.Collections.Generic;
using System.IO;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using StudioSoftBody;

// The butt and upper thighs in the whole backend (C2LowerBody beside the breasts), in the game's own Mono:
// the breasts come out the same with and without them, a hand pressing a cheek, sitting down, coming to rest.
// Usage: LowerHarness.exe <softbody-video/butt/plugin (pack.py)> <breast parts: 0, 2 or 4>. See tests/lower.sh.
namespace BepInEx { internal static class Paths { internal static string GameRootPath = System.IO.Path.GetTempPath() + "sb-overlap"; } }
namespace StudioSoftBody
{
    internal static class SBPlugin
    {
        internal static void LogInfo(string s) { if (s.StartsWith("Skin detail")) Console.WriteLine(s); }
        internal static void LogQuiet(string s) { LogInfo(s); } internal static void LogWarning(string s) { Console.WriteLine("warning: " + s); }
    }
}
static class LowerHarness
{
    static string dir; static int parts;
    static float[] F(string n) { byte[] b = File.ReadAllBytes(Path.Combine(dir, n)); float[] f = new float[b.Length / 4]; Buffer.BlockCopy(b, 0, f, 0, b.Length); return f; }
    static int[] I(string n) { byte[] b = File.ReadAllBytes(Path.Combine(dir, n)); int[] f = new int[b.Length / 4]; Buffer.BlockCopy(b, 0, f, 0, b.Length); return f; }
    static float[] bind, weights; static int[] tris, bones; static string[] names; static C2RefinedRenderLayout layout; static SBSettings settings;
    static C2DeformationDefinition Def(C2RefinedRenderLayout l) { var d = new C2DeformationDefinition(1, 1, true, "test body", bind, tris, bones, weights, l); d.BoneNames = names; return d; }
    static float[] Skin(float[] m)
    {
        float[] o = new float[bind.Length];
        for (int i = 0; i < bind.Length / 3; ++i) for (int j = i * 4; j < i * 4 + 4; ++j)
        {
            float w = weights[j]; int q = bones[j] * 12; float x = bind[i * 3], y = bind[i * 3 + 1], z = bind[i * 3 + 2];
            for (int r = 0; r < 3; ++r) o[i * 3 + r] += w * (m[q + r * 4] * x + m[q + r * 4 + 1] * y + m[q + r * 4 + 2] * z + m[q + r * 4 + 3]);
        }
        return o;
    }
    static C2FastSoftBackend Start(bool lower)
    {
        var f = new C2FastSoftRefinedFactory(C2NativeRuntime.EmbeddedBankName, parts, lower); layout = f.PrepareRenderLayout(Def(null)); var b = (C2FastSoftBackend)f.Create(Def(layout));
        var fail = typeof(C2FastSoftBackend).GetField("failure", BindingFlags.Instance | BindingFlags.NonPublic); var w = Stopwatch.StartNew();
        while (b.GetSimulatedSourceVertices().Length == 0) { Thread.Sleep(5); if (w.ElapsedMilliseconds > 30000 || ((string)fail.GetValue(b) ?? "").Contains(":")) { Console.WriteLine("did not start: " + fail.GetValue(b)); Environment.Exit(1); } }
        return b;
    }
    static float deep = float.Parse(Environment.GetEnvironmentVariable("DEEP") ?? "30") * .001f; static long seq; static double clock; static C2DeformationOutput last; static float[] render;
    static void Step(C2FastSoftBackend b, float[] m, float[] caps, bool breastCaps)
    {
        float[] w = Skin(m); render = w; if (layout != null) { render = new float[layout.RenderCount * 3]; layout.Interpolate(w, 3, render); }
        clock += 1 / 30.0; var input = new C2DeformationInput(1, 1, ++seq, clock, 1 / 30f, w, null, layout == null ? null : render); input.Settings = settings; input.BoneMatrices = m;
        if (caps != null) { input.LowerCapsules = caps; input.LowerCapsuleCount = caps.Length / 7; if (breastCaps) { input.Capsules = caps; input.CapsuleCount = caps.Length / 7; } }
        b.Submit(input); while (!b.TryConsume(out last)) Thread.Sleep(0); if (!last.Supported || last.Status.Contains("failed")) { Console.WriteLine("failed: " + last.Status); Environment.Exit(1); }
    }
    static void StepHand(C2FastSoftBackend b, float[] m, int fps, float[] caps)
    {
        float[] w = Skin(m); render = w; if (layout != null) { render = new float[layout.RenderCount * 3]; layout.Interpolate(w, 3, render); }
        clock += 1.0 / fps; var input = new C2DeformationInput(1, 1, ++seq, clock, 1f / fps, w, null, layout == null ? null : render); input.Settings = settings; input.BoneMatrices = m;
        if (caps != null) { input.LowerCapsules = caps; input.LowerCapsuleCount = caps.Length / 7; }
        b.Submit(input); while (!b.TryConsume(out last)) Thread.Sleep(0); if (!last.Supported || last.Status.Contains("failed")) { Console.WriteLine("failed: " + last.Status); Environment.Exit(1); }
    }
    // A hand held 25 mm in: how wide the dent is and how fast it goes. Then a slap (2 m/s in and out): what runs through the flesh round it.
    static void Slap(C2FastSoftBackend b, float[] stand, float down, string name)
    { int fps = int.Parse(Environment.GetEnvironmentVariable("FPS") ?? "60");
        for (int i = 0; i < 120; ++i) StepHand(b, stand, fps, null); float[] p = render; int at = -1; float Y0 = .92f + down;
        foreach (int r in b.Lower.Rows) if (Math.Abs(p[r * 3 + 1] - Y0) < .012f && p[r * 3] < -.05f && p[r * 3] > -.13f && (at < 0 || p[r * 3 + 2] < p[at * 3 + 2])) at = r;
        float X = p[at * 3], Y = p[at * 3 + 1], Z = p[at * 3 + 2]; float[] ring = { 0, .03f, .05f, .07f, .09f, .12f, .15f, .19f }; int rings = ring.Length - 1;
        Func<float, float[]> hand = d => { var c = new float[28]; for (int k = 0; k < 4; ++k) { float y = Y + (k - 1.5f) * .021f, z = Z - .008f + d; new[] { X - .035f, y, z, X + .035f, y, z, .008f }.CopyTo(c, k * 7); } return c; };
        int[] where = new int[p.Length / 3]; int[] many = new int[rings]; for (int i = 0; i < where.Length; ++i) where[i] = -1;
        foreach (int r in b.Lower.Rows) { float dx = p[r * 3] - X, dy = p[r * 3 + 1] - Y, dz = p[r * 3 + 2] - Z, d = (float)Math.Sqrt(dx * dx + dy * dy + dz * dz); if (p[r * 3] > 0) continue; for (int q = 0; q < rings; ++q) if (d >= ring[q] && d < ring[q + 1]) { where[r] = q; many[q]++; } }
        Func<bool, float[]> now = most => { float[] o = new float[rings]; foreach (int r in b.Lower.Rows) { int q = where[r]; if (q < 0) continue; float z = (last.Values[r * 3 + 2] - render[r * 3 + 2]) * 1000; if (most) o[q] = Math.Max(o[q], Math.Abs(z)); else o[q] += z / many[q]; } return o; };
        for (int i = 0; i < fps * 3 / 2; ++i) StepHand(b, stand, fps, hand(Math.Min(1f, i * 2f / fps) * .025f)); float[] held = now(false), before = null; float shake = 0; for (int i = 0; i < 40; ++i) { before = (float[])last.Values.Clone(); StepHand(b, stand, fps, hand(.025f)); shake = Math.Max(shake, Most(before, last.Values, r => true)); }
        double half = -1, tenth = -1; for (int i = 1; i < 4 * fps; ++i) { StepHand(b, stand, fps, null); float left = Math.Abs(now(false)[0]) / Math.Abs(held[0]); if (half < 0 && left < .5f) half = i / (double)fps; if (left > .1f) tenth = (i + 1) / (double)fps; }
        Console.WriteLine("SLAP {0}: held 25 mm, mean inward by distance 0-3-5-7-9-12-15-19 cm: {1}; shakes {2:F2} mm; let go: half after {3:F2} s, a tenth after {4:F2} s", name, string.Join(" ", Array.ConvertAll(held, v => v.ToString("F1"))), shake, half, tenth);
        float[] top = new float[rings], peak = new float[rings]; int[] turns = new int[rings]; float[] was = new float[rings]; float quiet = 0, widest = 0; double ms = 0; var trace = new System.Text.StringBuilder();
        for (int i = 0; i < 3 * fps; ++i)
        {
            float t = i / (float)fps, d = -.04f + 2f * Math.Min(t, .0325f); if (t > .05f) d = .025f - 2f * (t - .05f); StepHand(b, stand, fps, d > -.1f ? hand(d) : null); ms += last.SolverMilliseconds; float[] v = now(false), all = now(true);
            for (int q = 0; q < rings; ++q) { if (t > .11f && Math.Abs(v[q]) > top[q]) { top[q] = Math.Abs(v[q]); peak[q] = t; } if (was[q] * v[q] < 0 && Math.Abs(v[q]) > .15f) turns[q]++; if (Math.Abs(v[q]) > .15f) was[q] = v[q]; if (all[q] > 1f) quiet = t; }
            if (i < fps * .75f && i % (fps / 30) == 0) trace.Append("\n     " + (t * 1000).ToString("F0").PadLeft(4) + " ms " + string.Join(" ", Array.ConvertAll(v, x => x.ToString("F1").PadLeft(6))));
        }
        Console.WriteLine("SLAP {0}: after it, most mean movement by distance, mm: {1}; at ms {2}; turns {3}; over 1 mm for {4:F2} s; {5:F1} ms a step{6}", name, string.Join(" ", Array.ConvertAll(top, v => v.ToString("F1"))), string.Join(" ", Array.ConvertAll(peak, v => (v * 1000).ToString("F0"))), string.Join(" ", Array.ConvertAll(turns, v => v.ToString())), quiet, ms / (3 * fps), Environment.GetEnvironmentVariable("TRACE") != null ? trace.ToString() : "");
    }
    // A hand of four fingers held in: a cut down through the fingers (y, inward mm), and one across them. Fingers 2.1 cm apart, 8 mm thick.
    static void Profile(C2FastSoftBackend b, float[] stand, float down, string name, float depth)
    { int fps = 60; for (int i = 0; i < 120; ++i) StepHand(b, stand, fps, null); float[] p = (float[])render.Clone(); int at = -1; float Y0 = .92f + down;
        foreach (int r in b.Lower.Rows) if (Math.Abs(p[r * 3 + 1] - Y0) < .012f && p[r * 3] < -.05f && p[r * 3] > -.13f && (at < 0 || p[r * 3 + 2] < p[at * 3 + 2])) at = r;
        float X = p[at * 3], Y = p[at * 3 + 1], Z = p[at * 3 + 2];
        bool palm = Environment.GetEnvironmentVariable("PALM") != null; // the side of a palm (2 cm thick, 7 cm long) pressing, as in the game, instead of four fingers
        Func<float, float[]> hand = d => { if (palm) return new[] { X - .035f, Y, Z - .02f + d, X + .035f, Y, Z - .02f + d, .02f }; var c = new float[28]; for (int k = 0; k < 4; ++k) { float y = Y + (k - 1.5f) * .021f, z = Z - .008f + d; new[] { X - .035f, y, z, X + .035f, y, z, .008f }.CopyTo(c, k * 7); } return c; };
        if (Environment.GetEnvironmentVariable("TIP") != null)
        {   // as tests/DentHarness.cs tip mode on the breast: one fingertip (8 mm round) pressed 2, 5, 10 mm in; sink by distance from its axis, less the sink 4-5 cm off
            float[] edges = { 0, 3, 6, 9, 12, 16, 20, 25, 30, 40, 50 }; var inv2 = System.Globalization.CultureInfo.InvariantCulture; float was = 0f;
            Console.WriteLine("TIP {0}: one fingertip (8 mm) pressed in | sink by distance from its axis (mm): 0-3 3-6 6-9 9-12 12-16 16-20 20-25 25-30 30-40", name);
            foreach (float dep in new[] { .002f, .005f, .010f })
            {
                for (int i = 0; i < fps * 3 / 2; ++i) { float d = was + (dep - was) * Math.Min(1f, i * 2f / fps); StepHand(b, stand, fps, new[] { X - .001f, Y, Z - .008f + d, X + .001f, Y, Z - .008f + d, .008f }); }
                was = dep; double[] sum = new double[edges.Length]; int[] cnt = new int[edges.Length]; double tipFar = 0; int fc = 0;
                foreach (int r in b.Lower.Rows)
                {
                    float dx = p[r * 3] - X, dy = p[r * 3 + 1] - Y; if (Math.Abs(p[r * 3 + 2] - Z) > .03f) continue; float e = (float)Math.Sqrt(dx * dx + dy * dy) * 1000, d = last.Values[r * 3 + 2] - p[r * 3 + 2];
                    if (e >= 40 && e < 50) { tipFar += d; ++fc; continue; }
                    for (int k = 0; k + 1 < edges.Length; ++k) if (e >= edges[k] && e < edges[k + 1]) { sum[k] += d; ++cnt[k]; break; }
                }
                tipFar = fc > 0 ? tipFar / fc : 0; string line = string.Format(inv2, "   {0,4:F0} mm |", dep * 1000);
                for (int k = 0; k + 2 < edges.Length; ++k) line += string.Format(inv2, " {0,5:F1}", cnt[k] > 0 ? (sum[k] / cnt[k] - tipFar) * 1000 : double.NaN);
                float inside = 0f; foreach (int r in b.Lower.Rows) { float cz = Z - .008f + dep, ex = last.Values[r * 3] - X, ey = last.Values[r * 3 + 1] - Y, ez = last.Values[r * 3 + 2] - cz; ex = Math.Max(0f, Math.Abs(ex) - .001f); inside = Math.Max(inside, .008f - (float)Math.Sqrt(ex * ex + ey * ey + ez * ez)); }
                Console.WriteLine(line + string.Format(inv2, "   (far {0:F1}; skin inside the tip by {1:F1})", tipFar * 1000, inside * 1000));
            }
            return;
        }
        float outMost = 0, outAt = 0; int outRow = -1;
        for (int i = 0; i < fps * 2; ++i)
        {
            StepHand(b, stand, fps, hand(Math.Min(1f, i * 2f / fps) * depth)); // most outward (off the back, -z) of any skin within 15 cm, over the whole press
            foreach (int r in b.Lower.Rows) { float dx = p[r * 3] - X, dy = p[r * 3 + 1] - Y; if (dx * dx + dy * dy > .15f * .15f) continue; float o = p[r * 3 + 2] - last.Values[r * 3 + 2]; if (o > outMost) { outMost = o; outAt = i / (float)fps; outRow = r; } }
        }
        Console.WriteLine(string.Format(System.Globalization.CultureInfo.InvariantCulture, "  most outward during the press: {0:F1} mm at {1:F2} s, {2:F1} cm from the hand", outMost * 1000, outAt, outRow < 0 ? 0 : Math.Sqrt((p[outRow * 3] - X) * (p[outRow * 3] - X) + (p[outRow * 3 + 1] - Y) * (p[outRow * 3 + 1] - Y)) * 100));
        var inv = System.Globalization.CultureInfo.InvariantCulture; var down_ = new System.Collections.Generic.List<int>(); var across = new System.Collections.Generic.List<int>();
        foreach (int r in b.Lower.Rows) { if (p[r * 3 + 2] > Z + .04f) continue; if (Math.Abs(p[r * 3] - X) < .005f && Math.Abs(p[r * 3 + 1] - Y) < .09f) down_.Add(r); if (Math.Abs(p[r * 3 + 1] - Y - .0105f) < .004f && Math.Abs(p[r * 3] - X) < .11f) across.Add(r); }
        down_.Sort((u, v) => p[u * 3 + 1].CompareTo(p[v * 3 + 1])); across.Sort((u, v) => p[u * 3].CompareTo(p[v * 3]));
        Console.WriteLine("PROFILE {0} depth {1} mm, fingers at y {2}", name, depth * 1000, string.Join(" ", Array.ConvertAll(new[] { -1.5f, -.5f, .5f, 1.5f }, k => ((k * .021f) * 100).ToString("F1", inv))));
        Console.Write("  down (cm from centre: mm in):"); foreach (int r in down_) Console.Write(string.Format(inv, " {0:F1}:{1:F1}", (p[r * 3 + 1] - Y) * 100, (last.Values[r * 3 + 2] - p[r * 3 + 2]) * 1000)); Console.WriteLine();
        Console.Write("  across (cm from centre: mm in):"); foreach (int r in across) Console.Write(string.Format(inv, " {0:F1}:{1:F1}", (p[r * 3] - X) * 100, (last.Values[r * 3 + 2] - p[r * 3 + 2]) * 1000)); Console.WriteLine();
        float far = 0; foreach (int r in b.Lower.Rows) { float dx = p[r * 3] - X, dy = p[r * 3 + 1] - Y; if (p[r * 3] < 0 && dx * dx + dy * dy > .2f * .2f) far = Math.Max(far, Math.Abs(last.Values[r * 3 + 2] - p[r * 3 + 2])); }
        { float most = 0; foreach (int r in b.Lower.Rows) { float dx = last.Values[r * 3] - p[r * 3], dy = last.Values[r * 3 + 1] - p[r * 3 + 1], dz = last.Values[r * 3 + 2] - p[r * 3 + 2]; most = Math.Max(most, (float)Math.Sqrt(dx * dx + dy * dy + dz * dz)); } Console.WriteLine("  most any skin point moved: {0:F1} mm", most * 1000); }
        Console.WriteLine("  most movement farther than 20 cm: {0:F2} mm", far * 1000);
        if (Environment.GetEnvironmentVariable("RELEASE") != null)
        {   // let go: how far skin 6 cm and more from the hand swells out (off the back, -z) or moves at all, over 1.5 s
            float swell = 0, moved = 0; int render0 = 0;
            for (int i = 0; i < fps * 3 / 2; ++i)
            {
                StepHand(b, stand, fps, null);
                foreach (int r in b.Lower.Rows) { float dx = p[r * 3] - X, dy = p[r * 3 + 1] - Y; if (dx * dx + dy * dy < .06f * .06f || dx * dx + dy * dy > .25f * .25f) continue; float o = p[r * 3 + 2] - last.Values[r * 3 + 2]; swell = Math.Max(swell, o); float mx = last.Values[r * 3] - p[r * 3], my = last.Values[r * 3 + 1] - p[r * 3 + 1], mz = last.Values[r * 3 + 2] - p[r * 3 + 2]; moved = Math.Max(moved, (float)Math.Sqrt(mx * mx + my * my + mz * mz)); }
            }
            Console.WriteLine(string.Format(System.Globalization.CultureInfo.InvariantCulture, "  after letting go, 6-25 cm from the hand: out at most {0:F1} mm, moved at most {1:F1} mm", swell * 1000, moved * 1000));
        }
    }
    static void ProfileBreast(C2FastSoftBackend b, float[] stand, float depth)
    { int fps = 60; for (int i = 0; i < 120; ++i) StepHand(b, stand, fps, null); float[] p = (float[])render.Clone(); int at = -1; string name = "breast";
        for (int r = 0; r < p.Length / 3; ++r) if (p[r * 3 + 1] > 1.1f && p[r * 3 + 1] < 1.35f && p[r * 3] < -.03f && p[r * 3] > -.15f && (at < 0 || p[r * 3 + 2] > p[at * 3 + 2])) at = r; // the breast tip: front, +z
        float X = p[at * 3], Y = p[at * 3 + 1], Z = p[at * 3 + 2];
        bool palm = Environment.GetEnvironmentVariable("PALM") != null; // the side of a palm (2 cm thick, 7 cm long) pressing, as in the game, instead of four fingers
        Func<float, float[]> hand = d => { if (palm) return new[] { X - .035f, Y, Z + .02f - d, X + .035f, Y, Z + .02f - d, .02f }; var c = new float[28]; for (int k = 0; k < 4; ++k) { float y = Y + (k - 1.5f) * .021f, z = Z + .008f - d; new[] { X - .035f, y, z, X + .035f, y, z, .008f }.CopyTo(c, k * 7); } return c; };
        for (int i = 0; i < fps * 2; ++i) StepHand(b, stand, fps, hand(Math.Min(1f, i * 2f / fps) * depth));
        var inv = System.Globalization.CultureInfo.InvariantCulture; var down_ = new System.Collections.Generic.List<int>(); var across = new System.Collections.Generic.List<int>();
        for (int r = 0; r < p.Length / 3; ++r) { if (p[r * 3 + 2] < Z - .04f) continue; if (Math.Abs(p[r * 3] - X) < .005f && Math.Abs(p[r * 3 + 1] - Y) < .09f) down_.Add(r); if (Math.Abs(p[r * 3 + 1] - Y - .0105f) < .004f && Math.Abs(p[r * 3] - X) < .11f) across.Add(r); }
        down_.Sort((u, v) => p[u * 3 + 1].CompareTo(p[v * 3 + 1])); across.Sort((u, v) => p[u * 3].CompareTo(p[v * 3]));
        Console.WriteLine("PROFILE {0} depth {1} mm, fingers at y {2}", name, depth * 1000, string.Join(" ", Array.ConvertAll(new[] { -1.5f, -.5f, .5f, 1.5f }, k => ((k * .021f) * 100).ToString("F1", inv))));
        Console.Write("  down (cm from centre: mm in):"); foreach (int r in down_) Console.Write(string.Format(inv, " {0:F1}:{1:F1}", (p[r * 3 + 1] - Y) * 100, (p[r * 3 + 2] - last.Values[r * 3 + 2]) * 1000)); Console.WriteLine();
        Console.Write("  across (cm from centre: mm in):"); foreach (int r in across) Console.Write(string.Format(inv, " {0:F1}:{1:F1}", (p[r * 3] - X) * 100, (p[r * 3 + 2] - last.Values[r * 3 + 2]) * 1000)); Console.WriteLine();
        float far = 0; for (int r = 0; r < p.Length / 3; ++r) { if (p[r * 3 + 1] < 1.05f) continue; float dx = p[r * 3] - X, dy = p[r * 3 + 1] - Y; if (p[r * 3] < 0 && dx * dx + dy * dy > .2f * .2f) far = Math.Max(far, Math.Abs(last.Values[r * 3 + 2] - p[r * 3 + 2])); }
        { float most = 0; for (int r = 0; r < p.Length / 3; ++r) { if (p[r * 3 + 1] < 1.05f) continue; float dx = last.Values[r * 3] - p[r * 3], dy = last.Values[r * 3 + 1] - p[r * 3 + 1], dz = last.Values[r * 3 + 2] - p[r * 3 + 2]; most = Math.Max(most, (float)Math.Sqrt(dx * dx + dy * dy + dz * dz)); } Console.WriteLine("  most any skin point moved: {0:F1} mm", most * 1000); }
        Console.WriteLine("  most movement farther than 20 cm: {0:F2} mm", far * 1000);
    }
    // A flat block (30 x 13 cm) slaps both cheeks at once, 2 m/s in and out. CSV: side, distance ring, ms, mean inward mm, block's depth mm.
    static void Block(C2FastSoftBackend b, float[] stand)
    {
        int fps = 120; for (int i = 0; i < 2 * fps; ++i) StepHand(b, stand, fps, null); float[] p = render; float[] ring = { 0, .03f, .05f, .07f, .09f, .12f, .15f }; int rings = ring.Length - 1; int[] at = { -1, -1 };
        foreach (int r in b.Lower.Rows) { int s = p[r * 3] < 0 ? 0 : 1; float x = Math.Abs(p[r * 3]); if (Math.Abs(p[r * 3 + 1] - .92f) < .012f && x > .05f && x < .13f && (at[s] < 0 || p[r * 3 + 2] < p[at[s] * 3 + 2])) at[s] = r; }
        float Z = Math.Min(p[at[0] * 3 + 2], p[at[1] * 3 + 2]), Y = p[at[0] * 3 + 1]; var many = new int[2 * rings]; var where = new System.Collections.Generic.Dictionary<int, int>();
        foreach (int r in b.Lower.Rows) { int s = p[r * 3] < 0 ? 0 : 1, c = at[s] * 3; float dx = p[r * 3] - p[c], dy = p[r * 3 + 1] - p[c + 1], dz = p[r * 3 + 2] - p[c + 2], d = (float)Math.Sqrt(dx * dx + dy * dy + dz * dz); for (int q = 0; q < rings; ++q) if (d >= ring[q] && d < ring[q + 1]) { where[r] = s * rings + q; many[s * rings + q]++; } }
        for (int i = 0; i < 2 * fps; ++i)
        {
            float t = i / (float)fps, d = t < .0325f ? -.04f + 2f * t : t < .05f ? .025f : .025f - 2f * (t - .05f); float[] caps = null;
            if (d > -.1f) { caps = new float[49]; for (int k = 0; k < 7; ++k) new[] { -.14f, Y + (k - 3) * .02f, Z - .01f + d, .14f, Y + (k - 3) * .02f, Z - .01f + d, .01f }.CopyTo(caps, k * 7); }
            StepHand(b, stand, fps, caps); var o = new float[2 * rings]; foreach (var w in where) o[w.Value] += (last.Values[w.Key * 3 + 2] - render[w.Key * 3 + 2]) * 1000 / many[w.Value];
            for (int q = 0; q < o.Length; ++q) Console.WriteLine(string.Format(System.Globalization.CultureInfo.InvariantCulture, "BLOCK,{0},{1},{2:F1},{3:F3},{4:F1}", q / rings == 0 ? "A" : "B", q % rings, t * 1000, o[q], d * 1000));
        }
    }
    // A block (14 x 10 cm) slaps the back of one thigh, 2 m/s. CSV of two cuts through it: across at the block's height, and lengthwise.
    static void ThighBlock(C2FastSoftBackend b, float[] stand)
    {
        int fps = int.Parse(Environment.GetEnvironmentVariable("FPS") ?? "120"); for (int i = 0; i < 2 * fps; ++i) StepHand(b, stand, fps, null); float[] p = (float[])render.Clone(); float Y = .70f, x0 = 0, x1 = -1, Z = 1; var inv = System.Globalization.CultureInfo.InvariantCulture;
        foreach (int r in b.Lower.Rows) if (p[r * 3] < -.005f && Math.Abs(p[r * 3 + 1] - Y) < .01f) { x0 = Math.Min(x0, p[r * 3]); x1 = Math.Max(x1, p[r * 3]); }
        float X = (x0 + x1) * .5f; foreach (int r in b.Lower.Rows) if (Math.Abs(p[r * 3] - X) < .02f && Math.Abs(p[r * 3 + 1] - Y) < .01f) Z = Math.Min(Z, p[r * 3 + 2]);
        Console.WriteLine(string.Format(inv, "CENTRE,{0:F4},{1:F4},{2:F4}", X, Y, Z)); var cut = new System.Collections.Generic.List<int>(); var side = new System.Collections.Generic.List<int>();
        for (int r = 0; r < p.Length / 3; ++r) { if (p[r * 3] > -.002f) continue; if (Math.Abs(p[r * 3 + 1] - Y) < .012f) cut.Add(r); if (Math.Abs(p[r * 3] - X) < .0035f && p[r * 3 + 1] > .5f && p[r * 3 + 1] < .85f) side.Add(r); }
        for (int i = 0; i < fps; ++i)
        {
            float t = i / (float)fps, d = t < .0325f ? -.04f + 2f * t : t < .05f ? .025f : .025f - 2f * (t - .05f); float[] caps = null;
            if (d > -.1f) { caps = new float[35]; for (int k = 0; k < 5; ++k) new[] { X - .06f, Y + (k - 2) * .02f, Z - .01f + d, X + .06f, Y + (k - 2) * .02f, Z - .01f + d, .01f }.CopyTo(caps, k * 7); }
            StepHand(b, stand, fps, caps); Console.WriteLine(string.Format(inv, "FRAME,{0:F2},{1:F4}", t * 1000, d));
            foreach (int r in cut) Console.WriteLine(string.Format(inv, "CUT,{0:F5},{1:F5},{2:F5},{3:F5}", p[r * 3], p[r * 3 + 2], last.Values[r * 3], last.Values[r * 3 + 2]));
            foreach (int r in side) Console.WriteLine(string.Format(inv, "SIDE,{0:F5},{1:F5},{2:F5},{3:F5}", p[r * 3 + 1], p[r * 3 + 2], last.Values[r * 3 + 1], last.Values[r * 3 + 2]));
        }
    }
    // How smooth the skin stays: the fold between neighbouring faces against the same fold at rest, degrees, and how far
    // a point stands out from the ones around it, mm. Worst of every frame; the mean of the 20 worst edges besides the very worst.
    static int[] edgeA, edgeB, edgeC, edgeD; static int[][] round;
    static void Edges(C2FastSoftBackend b)
    {
        int[] tri = layout.RefinedTriangles; var bindR = new float[layout.RenderCount * 3]; layout.Interpolate(bind, 3, bindR); var weld = new System.Collections.Generic.Dictionary<string, int>(); int[] to = new int[layout.RenderCount];
        for (int r = 0; r < to.Length; ++r) { string k = Math.Round(bindR[r * 3] * 1e5) + "," + Math.Round(bindR[r * 3 + 1] * 1e5) + "," + Math.Round(bindR[r * 3 + 2] * 1e5); if (!weld.TryGetValue(k, out to[r])) weld[k] = to[r] = r; }
        var own = new bool[to.Length]; foreach (int r in b.Lower.Rows) own[to[r]] = true; var first = new System.Collections.Generic.Dictionary<long, int>(); var A = new System.Collections.Generic.List<int>(); var B = new System.Collections.Generic.List<int>(); var C = new System.Collections.Generic.List<int>(); var D = new System.Collections.Generic.List<int>();
        var ring = new System.Collections.Generic.Dictionary<int, System.Collections.Generic.List<int>>();
        for (int t = 0; t < tri.Length; t += 3) for (int k = 0; k < 3; ++k)
        {
            int x = to[tri[t + k]], y = to[tri[t + (k + 1) % 3]], z = to[tri[t + (k + 2) % 3]]; if (!own[x] || !own[y] || !own[z] || x == y || y == z || x == z) continue;
            if (!ring.ContainsKey(x)) ring[x] = new System.Collections.Generic.List<int>(); ring[x].Add(y); ring[x].Add(z); int other; if (first.TryGetValue(((long)y << 32) | (uint)x, out other)) { A.Add(x); B.Add(y); C.Add(z); D.Add(other); } else first[((long)x << 32) | (uint)y] = z;
        }
        edgeA = A.ToArray(); edgeB = B.ToArray(); edgeC = C.ToArray(); edgeD = D.ToArray(); var l = new System.Collections.Generic.List<int[]>(); foreach (var q in ring) { q.Value.Insert(0, q.Key); l.Add(q.Value.ToArray()); } round = l.ToArray();
    }
    static float[] Norm(float[] p, int a, int b, int c) { a *= 3; b *= 3; c *= 3; float ux = p[b] - p[a], uy = p[b + 1] - p[a + 1], uz = p[b + 2] - p[a + 2], vx = p[c] - p[a], vy = p[c + 1] - p[a + 1], vz = p[c + 2] - p[a + 2], x = uy * vz - uz * vy, y = uz * vx - ux * vz, z = ux * vy - uy * vx, n = (float)Math.Sqrt(x * x + y * y + z * z) + 1e-20f; return new[] { x / n, y / n, z / n }; }
    static double[] Creases(float[] p)
    {
        var o = new double[edgeA.Length]; for (int i = 0; i < o.Length; ++i) { float[] m = Norm(p, edgeA[i], edgeB[i], edgeC[i]), n = Norm(p, edgeB[i], edgeA[i], edgeD[i]); o[i] = Math.Acos(Math.Max(-1, Math.Min(1, m[0] * n[0] + m[1] * n[1] + m[2] * n[2]))) * 57.29578; int c = edgeD[i] * 3, a = edgeA[i] * 3; if ((p[c] - p[a]) * m[0] + (p[c + 1] - p[a + 1]) * m[1] + (p[c + 2] - p[a + 2]) * m[2] > 0) o[i] = -o[i]; } return o;
    }
    // Objects that do not give way, as a Studio item reaches the solver: how deep they may go until the skin no longer keeps out of them.
    sealed class Thing { internal string Name; internal float R, X, Y, Z; internal C2NativeCollisionGeometry Shape;
        internal float Depth(float x, float y, float z) { x = Math.Abs(x); y = Math.Abs(y); z = Math.Abs(z); if (R > 0 && X > 0) return Math.Min(X - x, R - (float)Math.Sqrt(y * y + z * z)); if (R > 0) return R - (float)Math.Sqrt(x * x + y * y + z * z); return Math.Min(X - x, Math.Min(Y - y, Z - z)); } }
    static Thing Make(string name, float r, float hx, float hy, float hz)
    {
        var v = new System.Collections.Generic.List<float>(); var t = new System.Collections.Generic.List<int>();
        if (r > 0 && hx == 0) { int A = 40, B = 20; for (int j = 0; j <= B; ++j) for (int i = 0; i < A; ++i) { double p = Math.PI * j / B, q = 2 * Math.PI * i / A; v.Add(r * (float)(Math.Sin(p) * Math.Cos(q))); v.Add(r * (float)Math.Cos(p)); v.Add(r * (float)(Math.Sin(p) * Math.Sin(q))); }
            for (int j = 0; j < B; ++j) for (int i = 0; i < A; ++i) { int k = (i + 1) % A; t.AddRange(new[] { j * A + i, j * A + k, j * A + A + i, j * A + k, j * A + A + k, j * A + A + i }); } }
        else if (r > 0) { int A = 40; foreach (float x in new[] { -hx, hx }) { for (int i = 0; i < A; ++i) { double q = 2 * Math.PI * i / A; v.Add(x); v.Add(r * (float)Math.Cos(q)); v.Add(r * (float)Math.Sin(q)); } v.Add(x); v.Add(0); v.Add(0); }
            for (int i = 0; i < A; ++i) { int k = (i + 1) % A, C = A + 1; t.AddRange(new[] { i, k, C + i, k, C + k, C + i, A, k, i, C + A, C + i, C + k }); } }
        else { for (int i = 0; i < 8; ++i) { v.Add((i & 1) == 0 ? -hx : hx); v.Add((i & 2) == 0 ? -hy : hy); v.Add((i & 4) == 0 ? -hz : hz); } t.AddRange(new[] { 0, 2, 1, 1, 2, 3, 4, 5, 6, 5, 7, 6, 0, 1, 4, 1, 5, 4, 2, 6, 3, 3, 6, 7, 0, 4, 2, 2, 4, 6, 1, 3, 5, 3, 7, 5 }); }
        // faces outward
        float[] w = v.ToArray(); int[] f = t.ToArray(); for (int i = 0; i < f.Length; i += 3) { int a = f[i] * 3, b = f[i + 1] * 3, c = f[i + 2] * 3; float ux = w[b] - w[a], uy = w[b + 1] - w[a + 1], uz = w[b + 2] - w[a + 2], vx = w[c] - w[a], vy = w[c + 1] - w[a + 1], vz = w[c + 2] - w[a + 2], cx = w[a] + w[b] + w[c], cy = w[a + 1] + w[b + 1] + w[c + 1], cz = w[a + 2] + w[b + 2] + w[c + 2];
            if ((uy * vz - uz * vy) * cx + (uz * vx - ux * vz) * cy + (ux * vy - uy * vx) * cz < 0) { int q = f[i + 1]; f[i + 1] = f[i + 2]; f[i + 2] = q; } }
        return new Thing { Name = name, R = r, X = hx, Y = hy, Z = hz, Shape = new C2NativeCollisionGeometry(1, 1, "mesh", "studio-item", "item", false, false, false, false, false, false, "", w, f, null, w, f, new float[3], null, 0, 0) };
    }
    static float[][] before = new float[2][];
    static void StepThing(C2FastSoftBackend b, float[] m, int fps, Thing o, float x, float y, float z)
    {
        float[] w = Skin(m); render = w; if (layout != null) { render = new float[layout.RenderCount * 3]; layout.Interpolate(w, 3, render); }
        clock += 1.0 / fps; var input = new C2DeformationInput(1, 1, ++seq, clock, 1f / fps, w, o == null ? null : new C2NativeCollisionSnapshot(new[] { new C2NativeCollisionFrame(o.Shape, new[] { x, y, z, 0f, 0f, 0f, 1f }, 0f, null) }, ""), layout == null ? null : render); input.Settings = settings; input.BoneMatrices = m;
        b.Submit(input); while (!b.TryConsume(out last)) Thread.Sleep(0); if (!last.Supported || last.Status.Contains("failed")) { Console.WriteLine("failed: " + last.Status); Environment.Exit(1); }
    }
    // rigid: how deep the unpushed skin would lie in it; left: how deep the drawn skin still does; cut: share of the skin it meets that lies over 2 mm inside.
    static void Look(C2FastSoftBackend b, Thing o, float x, float y, float z, out float rigid, out float left, out float cut, out float moved, out float stands)
    {
        rigid = left = moved = stands = 0; int met = 0, inside = 0; float[] v = last.Values;
        foreach (int r in b.Lower.Rows) { int i = r * 3; float d = o.Depth(render[i] - x, render[i + 1] - y, render[i + 2] - z), e = o.Depth(v[i] - x, v[i + 1] - y, v[i + 2] - z); if (d > 0) ++met; if (e > .002f) ++inside; rigid = Math.Max(rigid, d); left = Math.Max(left, e); float dx = v[i] - render[i], dy = v[i + 1] - render[i + 1], dz = v[i + 2] - render[i + 2]; moved = Math.Max(moved, (float)Math.Sqrt(dx * dx + dy * dy + dz * dz)); }
        foreach (int[] q in round) { double px = 0, py = 0, pz = 0; for (int k = 1; k < q.Length; ++k) { int j = q[k] * 3; px += v[j] - render[j]; py += v[j + 1] - render[j + 1]; pz += v[j + 2] - render[j + 2]; } int a = q[0] * 3; double n = q.Length - 1; px = px / n - v[a] + render[a]; py = py / n - v[a + 1] + render[a + 1]; pz = pz / n - v[a + 2] + render[a + 2]; stands = Math.Max(stands, (float)Math.Sqrt(px * px + py * py + pz * pz)); }
        cut = met == 0 ? 0 : 100f * inside / met; rigid *= 1000; left *= 1000; moved *= 1000; stands *= 1000;
    }
    static void Limits(C2FastSoftBackend b, float[] stand)
    {
        Edges(b); int fps = 35; for (int i = 0; i < 60; ++i) StepThing(b, stand, fps, null, 0, 0, 0); float X = 0, n = 0, Y = .76f, F = -9, B = 9; foreach (int r in b.Lower.Rows) if (render[r * 3] < -.01f && Math.Abs(render[r * 3 + 1] - Y) < .02f) { X += render[r * 3]; ++n; } X /= n;
        foreach (int r in b.Lower.Rows) if (Math.Abs(render[r * 3] - X) < .025f && Math.Abs(render[r * 3 + 1] - Y) < .02f) { F = Math.Max(F, render[r * 3 + 2]); B = Math.Min(B, render[r * 3 + 2]); } Console.WriteLine("LIMIT thigh {0:F0} mm front to back", (F - B) * 1000);
        var things = new[] { Make("small ball 3 cm", .015f, 0, 0, 0), Make("ball 10 cm", .05f, 0, 0, 0), Make("ball 20 cm", .1f, 0, 0, 0), Make("pole 4 cm", .02f, .2f, 0, 0), Make("board edge 2 cm", 0, .2f, .01f, .06f), Make("block 20 cm", 0, .1f, .1f, .1f) };
        float rigid, left, cut, moved, stands;
        if (Environment.GetEnvironmentVariable("POP") != null)
        {   // put down inside the thigh from one frame to the next, as when it is placed or shown there; held a second
            foreach (Thing o in things) foreach (int mm in new[] { 5, 15, 30, 40, 60, 80 })
            {
                for (int i = 0; i < 70; ++i) { StepThing(b, stand, fps, o, 0, .76f, 1.5f); if (i < 10) Thread.Sleep(50); } float h = o.R > 0 ? o.R : o.Z, most = 0, at = F + h - mm * .001f; rigid = left = cut = moved = 0;
                for (int i = 0; i < fps; ++i) { StepThing(b, stand, fps, o, X, Y, at); Look(b, o, X, Y, at, out rigid, out left, out cut, out moved, out stands); most = Math.Max(most, stands); }
                Console.WriteLine("LIMIT pop|{0}|{1}|{2:F1}|{3:F1}|{4:F0}|{5:F1}|{6:F2}|contacts {7}", o.Name, mm, rigid, left, cut, moved, most, b.Lower.Solver.LastContacts);
            }
            return;
        }
        foreach (Thing o in things) { for (int i = 0; i < 20; ++i) { StepThing(b, stand, fps, o, 0, .76f, 1.5f); Thread.Sleep(30); }
            float half = o.R > 0 ? o.R : o.Z;
            bool comes = Environment.GetEnvironmentVariable("PLACED") == null; if (comes) for (int i = 0; i < 30; ++i) StepThing(b, stand, fps, o, X, Y, F + half + .07f - .002f * i); // from outside; else it appears there
            foreach (int mm in new[] { 5, 10, 15, 20, 25, 30, 40, 50, 60, 70, 80, 90, 100, 120, 140 })
            {
                float jump = 0, was = 0, deep = 0; for (int i = 0; i < fps * 5 / 4; ++i) { float at = Math.Min(1f, i / (fps * .5f)); StepThing(b, stand, fps, o, X, Y, F + half - (mm - (mm <= 30 ? 5 : mm <= 100 ? 10 : 20) * (1 - at)) * .001f); if (i > fps) { float[] v = last.Values; Look(b, o, X, Y, F + half - mm * .001f, out rigid, out left, out cut, out moved, out stands); if (was > 0) jump = Math.Max(jump, Math.Abs(moved - was)); was = moved; deep = left; } }
                Look(b, o, X, Y, F + half - mm * .001f, out rigid, out left, out cut, out moved, out stands); Console.WriteLine("LIMIT push|{0}|{1}|{2:F1}|{3:F1}|{4:F0}|{5:F1}|{6:F2}|{7:F2}", o.Name, mm, rigid, left, cut, moved, stands, jump);
            }
            int k = 0; for (; k < fps * 4; ++k) { StepThing(b, stand, fps, o, 0, .76f, 1.5f); float m = 0; foreach (int r in b.Lower.Rows) for (int c = 0; c < 3; ++c) m = Math.Max(m, Math.Abs(last.Values[r * 3 + c] - render[r * 3 + c])); if (m < .001f) break; } Console.WriteLine("LIMIT back|{0}|{1:F2} s", o.Name, k / (float)fps);
        }
        // The leg swings into it and back, as in a walk: at its fastest it goes speed; it stops depth past the first touch.
        foreach (Thing o in new[] { things[1], things[3], things[5] }) foreach (float speed in new[] { .5f, 1f, 2f, 3f, 5f }) foreach (int mm in new[] { 20, 40, 60, 80, 120 })
        {
            float half = o.R > 0 ? o.R : o.Z, far = .16f, R = 0, L = 0, C = 0, M = 0, T = 0, end = 0; double w = speed / (far / 2); int still = 0; for (int i = 0; i < 12; ++i) StepThing(b, stand, fps, o, 0, .76f, 1.5f);
            int frames = Math.Max(fps * 2, (int)(2 * fps * 2 * Math.PI / w)); float over = 0; for (int i = 0; i < frames; ++i)
            {
                float z = far / 2 * (1 - (float)Math.Cos(w * i / fps)) ; float[] m = (float[])stand.Clone(); for (int k = 11; k < m.Length; k += 12) m[k] += z; float at = F + far + half - mm * .001f; StepThing(b, m, fps, o, X, Y, at); Look(b, o, X, Y, at, out rigid, out left, out cut, out moved, out stands);
                R = Math.Max(R, rigid); if (left > L) L = left; C = Math.Max(C, cut); M = Math.Max(M, moved); T = Math.Max(T, stands); if (rigid <= 0 && left > 2) ++still;
            }
            Console.WriteLine("LIMIT walk|{0}|{1}|{2}|{3:F1}|{4:F1}|{5:F0}|{6:F1}|{7:F2}|{8}", o.Name, speed, mm, R, L, C, M, T, still);
        }
    }
    // Steps one after another and steps begun while the skin of the one before is still drawn: the same skin, sooner.
    static void Pipe(C2FastSoftBackend b, float[] stand)
    {
        StepHand(b, stand, 30, null); int frames = 150; var inputs = new C2DeformationInput[frames]; float F = -1; foreach (int r in b.Lower.Rows) if (Math.Abs(render[r * 3 + 1] - .76f) < .03f) F = Math.Max(F, render[r * 3 + 2]); double at = clock + 10;
        for (int i = 0; i < frames; ++i)
        {
            float t = i / 30f, press = i > 110 ? -.1f : .014f + .011f * (float)Math.Sin(t * 6.283f), slide = .03f * (float)Math.Sin(t * 3.9f); float[] caps = new float[56], m = (float[])stand.Clone(); for (int k = 7; k < m.Length; k += 12) m[k] += .02f * (float)Math.Sin(t * 10f);
            for (int k = 0; k < 8; ++k) { float side = k < 4 ? 1 : -1, y = .76f + slide + (k % 4 - 1.5f) * .021f; new[] { side * .06f, y, F + .008f - press, side * .13f, y, F + .008f - press, .008f }.CopyTo(caps, k * 7); }
            float[] w = Skin(m), rw = w; if (layout != null) { rw = new float[layout.RenderCount * 3]; layout.Interpolate(w, 3, rw); }
            inputs[i] = new C2DeformationInput(1, 1, 100000 + i, at + i / 30.0, 1f / 30, w, null, layout == null ? null : rw); inputs[i].Settings = settings; inputs[i].BoneMatrices = m; inputs[i].LowerCapsules = caps; inputs[i].LowerCapsuleCount = 8;
        }
        float[][] one = new float[frames][];
        for (int way = -2; way < 4; ++way) // two to get to the same start
        {
            var jobs = new[] { new C2LowerBody.Job(), new C2LowerBody.Job() }; bool ahead = (way & 1) == 1; int wrong = 0; float most = 0; double solve = 0, all = 0; var sw = System.Diagnostics.Stopwatch.StartNew(); double pressed = 0;
            Action<int> take = k => { var j = jobs[k % 2]; C2LowerBody.Wait(j); if (j.Failure != null) { Console.WriteLine("FAILED " + j.Failure); Environment.Exit(1); } solve += j.SolveMs; all += j.Milliseconds; if (way <= 0) { one[k] = (float[])j.Skin.Clone(); return; } bool off = false; foreach (int r in b.Lower.Rows) for (int c = 0; c < 3; ++c) { float d = Math.Abs(j.Skin[r * 3 + c] - one[k][r * 3 + c]); if (d > 0) off = true; most = Math.Max(most, d); } if (off) ++wrong; };
            for (int i = 0; i < frames; ++i)
            {
                if (ahead && i >= 2) take(i - 2); var j = jobs[i % 2]; j.Input = inputs[i]; j.Reset = i == 0; b.Lower.Begin(j); if (!ahead) take(i); if (i == 110) pressed = sw.Elapsed.TotalMilliseconds;
            }
            if (ahead) { take(frames - 2); take(frames - 1); }
            if (way >= 0) Console.WriteLine("PIPE {0}: {1:F1} ms between skins while pressed (solve {2:F1}, with the skin {3:F1}); frames that differ {4}, by {5:F5} mm", ahead ? "overlapped" : "one by one", pressed / 110, solve / frames, all / frames, wrong, most * 1000);
        }
    }
    static void Save(string to, float[] v) { byte[] x = new byte[v.Length * 4]; Buffer.BlockCopy(v, 0, x, 0, x.Length); File.WriteAllBytes(to, x); }
    static void Rough(C2FastSoftBackend b, float[] stand)
    {
        Edges(b); int fps = int.Parse(Environment.GetEnvironmentVariable("FPS") ?? "30"); string[] names = { "hips thrusting", "block slap", "two fingers", "landing", "hands on both thighs", "a hand on the front of the left hip", "the same on the right hip", "a hand behind the left knee", "a hand behind the right knee" };
        string only = Environment.GetEnvironmentVariable("ONLY"); for (int test = 0; test < names.Length; ++test) if (only == null || Array.IndexOf(only.Split(','), test.ToString()) >= 0)
        {
            for (int i = 0; i < fps * 3; ++i) StepHand(b, stand, fps, null); double[] rest = Creases(render); int standAt = 0; var stands3 = new System.Collections.Generic.Dictionary<int, int>(); double worst = 0, twenty = 0, stand1 = 0, over = 0, ms = 0, inside = 0; int at = 0; int frames = fps * 2;
            float Z = 1; foreach (int r in b.Lower.Rows) if (Math.Abs(render[r * 3 + 1] - .92f) < .03f) Z = Math.Min(Z, render[r * 3 + 2]);
            for (int i = 0; i < frames; ++i)
            {
                float t = i / (float)fps, d = 0; float[] caps = null, m = stand;
                if (test == 0) { { float far = float.Parse(Environment.GetEnvironmentVariable("THRUST") ?? "30", System.Globalization.CultureInfo.InvariantCulture) * .001f; d = -.03f + (far + .03f) * .5f * (1 - (float)Math.Cos(t * 2 * Math.PI * 2)); } caps = new float[21]; new[] { -.09f, .93f, Z - .09f + d, .09f, .93f, Z - .09f + d, .09f }.CopyTo(caps, 0); new[] { -.085f, .86f, Z - .075f + d, -.085f, .5f, Z - .075f + d, .07f }.CopyTo(caps, 7); new[] { .085f, .86f, Z - .075f + d, .085f, .5f, Z - .075f + d, .07f }.CopyTo(caps, 14); }
                if (test == 1) { d = t < .0325f ? -.04f + 2f * t : t < .05f ? .025f : .025f - 2f * (t - .05f); if (d > -.1f) { caps = new float[49]; for (int k = 0; k < 7; ++k) new[] { -.14f, .92f + (k - 3) * .02f, Z - .01f + d, .14f, .92f + (k - 3) * .02f, Z - .01f + d, .01f }.CopyTo(caps, k * 7); } }
                if (test == 2) { d = Math.Min(.025f, t * .05f); caps = new float[14]; for (int k = 0; k < 2; ++k) new[] { -.1f, .90f + k * .025f, Z - .008f + d, -.06f, .90f + k * .025f, Z - .008f + d, .008f }.CopyTo(caps, k * 7); }
                if (test == 3) { m = (float[])stand.Clone(); float y = t < .25f ? -.12f * t / .25f : -.12f; for (int k = 7; k < m.Length; k += 12) m[k] += y; }
                if (test == 4)
                {   // four fingers across the front of each thigh, pressing 3 to 25 mm and sliding up and down
                    float F = -1; foreach (int r in b.Lower.Rows) if (Math.Abs(render[r * 3 + 1] - .76f) < .03f) F = Math.Max(F, render[r * 3 + 2]); caps = new float[56]; float press = .014f + .011f * (float)Math.Sin(t * 6.283f), slide = .03f * (float)Math.Sin(t * 3.9f);
                    for (int k = 0; k < 8; ++k) { float side = k < 4 ? 1 : -1, y = .76f + slide + (k % 4 - 1.5f) * .021f; new[] { side * .06f, y, F + .008f - press, side * .13f, y, F + .008f - press, .008f }.CopyTo(caps, k * 7); }
                }
                if (test >= 7)
                {   // four fingers across the back of the leg just over the knee, pressing 2 to 26 mm, sliding up and down
                    float side = test == 7 ? -1 : 1, B = 1, xx = 0; int nn = 0; foreach (int r in b.Lower.Rows) if (Math.Abs(render[r * 3 + 1] - .58f) < .02f && render[r * 3] * side > 0) { B = Math.Min(B, render[r * 3 + 2]); xx += render[r * 3]; ++nn; }
                    xx /= Math.Max(1, nn); caps = new float[28]; float press = .014f + .012f * (float)Math.Sin(t * 6.283f), slide = .03f * (float)Math.Sin(t * 3.9f);
                    for (int k = 0; k < 4; ++k) { float y = .57f + slide + (k - 1.5f) * .021f; new[] { xx - .035f, y, B - .008f + press, xx + .035f, y, B - .008f + press, .008f }.CopyTo(caps, k * 7); }
                }
                else if (test >= 5)
                {   // four fingers across the front of the hip, pressing 2 to 22 mm
                    float side = test == 5 ? -1 : 1, F = -1; foreach (int r in b.Lower.Rows) if (Math.Abs(render[r * 3 + 1] - .93f) < .03f && Math.Abs(render[r * 3] - side * .1f) < .03f) F = Math.Max(F, render[r * 3 + 2]);
                    caps = new float[28]; float press = .012f + .010f * (float)Math.Sin(t * 6.283f); for (int k = 0; k < 4; ++k) { float y = .905f + (k - 1.5f) * .021f; new[] { side * .07f, y, F + .008f - press, side * .13f, y, F + .008f - press, .008f }.CopyTo(caps, k * 7); }
                }
                StepHand(b, m, fps, caps); ms += last.SolverMilliseconds; double[] now = Creases(last.Values); var diff = new double[now.Length]; for (int k = 0; k < diff.Length; ++k) diff[k] = -Math.Abs(now[k] - rest[k]);
                for (int k = 0; k < diff.Length; ++k) if (diff[k] < -25) over++; int top = 0; for (int k = 1; k < diff.Length; ++k) if (diff[k] < diff[top]) top = k; if (-diff[top] > worst) { worst = -diff[top]; at = edgeA[top]; } if (Environment.GetEnvironmentVariable("TRACE") != null) for (int k = 0; k < diff.Length; ++k) if (diff[k] < -35) Console.WriteLine("SHARP {0} x {1:F0} y {2:F0} z {3:F0} mm, fold {4:F0} from {5:F0}, thrust {6:F0} mm", i, render[edgeA[k] * 3] * 1000, render[edgeA[k] * 3 + 1] * 1000, render[edgeA[k] * 3 + 2] * 1000, now[k], rest[k], d * 1000); Array.Sort(diff); double s = 0; for (int k = 0; k < 20; ++k) s -= diff[k] / 20; twenty = Math.Max(twenty, s);
                foreach (int[] q in round) { double x = 0, y = 0, z = 0; for (int k = 1; k < q.Length; ++k) { int j = q[k] * 3; x += last.Values[j] - render[j]; y += last.Values[j + 1] - render[j + 1]; z += last.Values[j + 2] - render[j + 2]; } int a = q[0] * 3; double n = q.Length - 1; x = last.Values[a] - render[a] - x / n; y = last.Values[a + 1] - render[a + 1] - y / n; z = last.Values[a + 2] - render[a + 2] - z / n; double off = Math.Sqrt(x * x + y * y + z * z) * 1000; if (off > stand1) { stand1 = off; standAt = q[0]; string dump = Environment.GetEnvironmentVariable("DUMP"); if (dump != null) { Save(dump + test + "_at.f32", render); Save(dump + test + "_now.f32", last.Values); Save(dump + test + "_caps.f32", caps ?? new float[0]); var lr = new float[b.Lower.Rows.Length]; for (int k = 0; k < lr.Length; ++k) lr[k] = b.Lower.Rows[k]; Save(dump + test + "_rows.f32", lr); } } if (off > 3) { int old; stands3.TryGetValue(q[0], out old); stands3[q[0]] = old + 1; } }
                if (caps != null) foreach (int r in b.Lower.Rows) for (int k = 0; k < caps.Length; k += 7) { float ax = caps[k], ay = caps[k + 1], az = caps[k + 2], bx = caps[k + 3] - ax, by = caps[k + 4] - ay, bz = caps[k + 5] - az, px = last.Values[r * 3] - ax, py = last.Values[r * 3 + 1] - ay, pz = last.Values[r * 3 + 2] - az, u = Math.Max(0, Math.Min(1, (px * bx + py * by + pz * bz) / (bx * bx + by * by + bz * bz))); px -= u * bx; py -= u * by; pz -= u * bz; inside = Math.Max(inside, (caps[k + 6] - Math.Sqrt(px * px + py * py + pz * pz)) * 1000); }
            }
            Console.WriteLine("ROUGH {0}: fold changes most {1:F0} deg at height {2:F2}, 20 worst {3:F0} deg, {4:F0} edges a frame over 25 deg; a point stands out {5:F2} mm; skin inside by {6:F1} mm; {7:F1} ms a step", names[test], worst, render[at * 3 + 1], twenty, over / frames, stand1, inside, ms / frames);
            if (Environment.GetEnvironmentVariable("WHERE") != null) { var mine = new System.Collections.Generic.HashSet<int>(b.Lower.Rows); Console.WriteLine("   most at row {0} carried {1}; points over 3 mm: {2}", standAt, mine.Contains(standAt), stands3.Count); foreach (var kv in stands3) Console.WriteLine("   row {0} at {1:F3} {2:F3} {3:F3} carried {4}, {5} frames", kv.Key, render[kv.Key * 3], render[kv.Key * 3 + 1], render[kv.Key * 3 + 2], mine.Contains(kv.Key), kv.Value); }
        }
    }
    // A contact copied from a scene (softbody-video/butt/spike_dump.py): the hand slides in, holds, and is then put at other places round there.
    // How badly the skin tears: neighbours that went different ways, skin that turned over, and how far the hand shows through.
    static void Replay(string from)
    {
        string home = dir; dir = from; var log = File.ReadAllLines(Path.Combine(from, "log.txt")); float[] v = SBStore.DefaultValues(); foreach (string q in log[0].Substring(9).Split(' ')) { var kv = q.Split('='); v[(int)(SB)Enum.Parse(typeof(SB), kv[0])] = float.Parse(kv[1], System.Globalization.CultureInfo.InvariantCulture); } settings = new SBSettings(v, null, null);
        float[] m = F("m05.f32"), cap = F("cap05.f32"), ends = F("ends05.f32"), wide = File.Exists(Path.Combine(from, "wide05.f32")) ? F("wide05.f32") : null, live = F("skin05.f32"); dir = home; int first = int.Parse(Environment.GetEnvironmentVariable("HAND0") ?? "13"), end = int.Parse(Environment.GetEnvironmentVariable("HAND1") ?? "31");
        var b = Start(true); int[] tri = layout.RefinedTriangles; var bindR = new float[layout.RenderCount * 3]; layout.Interpolate(bind, 3, bindR); var weld = new System.Collections.Generic.Dictionary<string, int>(); int[] to = new int[layout.RenderCount];
        for (int r = 0; r < to.Length; ++r) { string k = Math.Round(bindR[r * 3] * 1e5) + "," + Math.Round(bindR[r * 3 + 1] * 1e5) + "," + Math.Round(bindR[r * 3 + 2] * 1e5); if (!weld.TryGetValue(k, out to[r])) weld[k] = to[r] = r; }
        var seen = new System.Collections.Generic.HashSet<long>(); var A = new System.Collections.Generic.List<int>(); var B = new System.Collections.Generic.List<int>(); for (int t = 0; t < tri.Length; t += 3) for (int k = 0; k < 3; ++k) { int x = tri[t + k], y = tri[t + (k + 1) % 3]; if (to[x] != to[y] && seen.Add(((long)Math.Min(to[x], to[y]) << 32) | (uint)Math.Max(to[x], to[y]))) { A.Add(x); B.Add(y); } }
        var own = new bool[to.Length]; foreach (int r in b.Lower.Rows) own[r] = true; string save = Environment.GetEnvironmentVariable("SAVE"); if (save != null) { byte[] x = new byte[tri.Length * 4]; Buffer.BlockCopy(tri, 0, x, 0, x.Length); File.WriteAllBytes(Path.Combine(save, "tri.i32"), x); }
        string only = Environment.GetEnvironmentVariable("ONLY"); double[] sum = new double[6]; int places = 0; double ms = 0; int steps = 0;
        float[][] at = new float[31][]; at[0] = new[] { 0f, 0f, 0f }; { int k = 1; foreach (float up in new[] { -.08f, -.05f, -.025f, .02f, .04f, .06f }) foreach (float deep2 in new[] { -.04f, -.03f, -.02f, -.01f, .01f }) at[k++] = new[] { 0f, up, deep2 }; }
        for (int place = 0; place < at.Length; ++place)
        {
            if (only != null && Array.IndexOf(only.Split(','), place.ToString()) < 0) continue; double jump = 0, flip = 0, shake = 0, tear = 0, through = 0; int over = 0, turned = 0; float[] was = null;
            for (int i = 0; i < 70; ++i)
            {
                float left = Math.Max(0f, 1f - i / 35f), X = at[place][0], Y = at[place][1], Z = at[place][2] + left * .12f; var c = (float[])cap.Clone(); for (int k = first; k < end; ++k) for (int e = 0; e < 2; ++e) { c[k * 7 + e * 3] += X; c[k * 7 + e * 3 + 1] += Y; c[k * 7 + e * 3 + 2] += Z; }
                float[] w = Skin(m); render = new float[layout.RenderCount * 3]; layout.Interpolate(w, 3, render); clock += 1 / 40.0; var input = new C2DeformationInput(1, 1, ++seq, clock, 1f / 40, w, null, render); input.Settings = settings; input.BoneMatrices = m; input.LowerCapsules = c; input.LowerCapsuleEnds = ends; input.LowerCapsuleWide = wide; input.LowerCapsuleCount = c.Length / 7;
                b.Submit(input); while (!b.TryConsume(out last)) Thread.Sleep(0); if (!last.Supported || last.Status.Contains("failed")) { Console.WriteLine("failed: " + last.Status); Environment.Exit(1); } float[] o = last.Values; ms += last.SolverMilliseconds; ++steps;
                if (i >= 60 && was != null) for (int r = 0; r < o.Length; ++r) shake = Math.Max(shake, Math.Abs(o[r] - was[r])); was = (float[])o.Clone(); if (i < 20 || i % 5 != 4) continue;
                int nOver = 0, nTurned = 0;
                for (int k = 0; k < A.Count; ++k)
                { int x = A[k] * 3, y = B[k] * 3; double dx = (o[x] - render[x]) - (o[y] - render[y]), dy = (o[x + 1] - render[x + 1]) - (o[y + 1] - render[y + 1]), dz = (o[x + 2] - render[x + 2]) - (o[y + 2] - render[y + 2]), d = Math.Sqrt(dx * dx + dy * dy + dz * dz); double lx = render[x] - render[y], ly = render[x + 1] - render[y + 1], lz = render[x + 2] - render[y + 2], l = Math.Sqrt(lx * lx + ly * ly + lz * lz); jump = Math.Max(jump, d); tear = Math.Max(tear, d / Math.Max(l, .002)); if (d > .006 && d > l) nOver++; }
                for (int t = 0; t < tri.Length; t += 3) { float[] p = Norm(render, tri[t], tri[t + 1], tri[t + 2]), q = Norm(o, tri[t], tri[t + 1], tri[t + 2]); if (p[0] * q[0] + p[1] * q[1] + p[2] * q[2] < -.2f) ++nTurned; } over = Math.Max(over, nOver); turned = Math.Max(turned, nTurned);
            }
            foreach (int r in b.Lower.Rows)
            {   // what shows of the hand: skin that was outside every capsule in her pose and is now over 1 mm inside one
                double best = 1; for (int k = first; k < end; ++k) { float X = at[place][0], Y = at[place][1], Z = at[place][2], ax = cap[k * 7] + X, ay = cap[k * 7 + 1] + Y, az = cap[k * 7 + 2] + Z, bx = cap[k * 7 + 3] + X - ax, by = cap[k * 7 + 4] + Y - ay, bz = cap[k * 7 + 5] + Z - az, px = was[r * 3] - ax, py = was[r * 3 + 1] - ay, pz = was[r * 3 + 2] - az, u = Math.Max(0, Math.Min(1, (px * bx + py * by + pz * bz) / (bx * bx + by * by + bz * bz + 1e-12f))), rad = cap[k * 7 + 6] + (ends[k] > 0 ? u * (ends[k] - cap[k * 7 + 6]) : 0); px -= u * bx; py -= u * by; pz -= u * bz; best = Math.Min(best, Math.Sqrt(px * px + py * py + pz * pz) - rad); } if (best < 0) through = Math.Max(through, -best);
            }
            Console.WriteLine("PLACE {0,2} up {1,4:F0} toward her front {2,3:F0} mm: neighbours apart by up to {3,5:F1} mm ({4,5:F1} x their distance), {5,3} edges torn, {6,3} faces turned over; skin inside the hand {7,4:F1} mm; shakes {8:F2} mm", place, at[place][1] * 1000, at[place][2] * 1000, jump * 1000, tear, over, turned, through * 1000, shake * 1000);
            sum[0] = Math.Max(sum[0], jump); sum[1] += jump; sum[2] += over; sum[3] += turned; sum[4] += through; sum[5] += shake; ++places;
            if (place == 0) { double far = 0; int beyond = 0; foreach (int r in b.Lower.Rows) { double d = 0; for (int k = 0; k < 3; ++k) d += Math.Pow(was[r * 3 + k] - live[r * 3 + k], 2); d = Math.Sqrt(d); far = Math.Max(far, d); if (d > .003) ++beyond; } Console.WriteLine("   the scene's own skin and this one: apart by up to {0:F1} mm, {1} points over 3 mm", far * 1000, beyond); }
            if (save != null) { Save(Path.Combine(save, "p" + place + "_now.f32"), was); Save(Path.Combine(save, "p" + place + "_pose.f32"), render); }
        }
        Console.WriteLine("ALL {0} places: neighbours apart at most {1:F1}, on average {2:F1} mm; {3:F1} edges torn and {4:F1} faces turned a place; skin inside the hand {5:F1} mm; shakes {6:F2} mm; {7:F1} ms a step", places, sum[0] * 1000, sum[1] / places * 1000, sum[2] / places, sum[3] / places, sum[4] / places * 1000, sum[5] / places * 1000, ms / steps); b.Dispose();
    }
    static float[] bindAll; static System.Collections.Generic.Dictionary<string, int> worst = new System.Collections.Generic.Dictionary<string, int>();
    static float[] touchCaps;
    // Tight cloth (shorts or pantyhose, GAP mm over the skin, default 1.5) over the hips, butt and upper thighs, following the skin as the
    // game's garment follow does (C2GarmentFollow: 4 nearest skin rows within 3.5 cm, inverse distance, kept its gap clear); then the breasts'
    // C2ClothWall holding the drawn skin under it. How far skin comes out through the cloth, without and with the wall, and what it costs.
    static void Cloth(C2FastSoftBackend b, float[] stand)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture; float gap = float.Parse(Environment.GetEnvironmentVariable("GAP") ?? "1.5", inv) * .001f; int fps = 60; bool follow = Environment.GetEnvironmentVariable("FOLLOW") != "0";
        for (int i = 0; i < 90; ++i) StepAt(b, stand, fps, 0f);
        { string ev = Environment.GetEnvironmentVariable("EVEN"); if (ev != null) C2ClothWall.Sheet.Even = int.Parse(ev); }
        int n = render.Length / 3; int[] tri = layout.RefinedTriangles; bool[] under = new bool[n];
        foreach (int r in b.Lower.Rows) if (render[r * 3 + 1] > .62f && render[r * 3 + 1] < 1.0f) under[r] = true;
        Func<float[], Vector3[]> normals = w => { var nr = new Vector3[n]; for (int t = 0; t + 2 < tri.Length; t += 3) { int i = tri[t], j = tri[t + 1], k = tri[t + 2]; Vector3 a = new Vector3(w[i * 3], w[i * 3 + 1], w[i * 3 + 2]), bb = new Vector3(w[j * 3], w[j * 3 + 1], w[j * 3 + 2]), c = new Vector3(w[k * 3], w[k * 3 + 1], w[k * 3 + 2]); Vector3 f = Vector3.Cross(bb - a, c - a); nr[i] += f; nr[j] += f; nr[k] += f; } for (int i = 0; i < n; ++i) nr[i] = nr[i].normalized; return nr; };
        // the cloth: a point over every covered row (welded seams apart), the body's own faces between them
        float cellCloth = float.Parse(Environment.GetEnvironmentVariable("CELL") ?? "0", inv) * .001f; var clusterOf = new System.Collections.Generic.Dictionary<long, int>();
        var clothOf = new int[n]; var rowOf = new System.Collections.Generic.List<int>(); for (int r = 0; r < n; ++r) { clothOf[r] = -1; if (!under[r]) continue;
            if (cellCloth > 0f) { long kk = ((long)Mathf.FloorToInt(render[r * 3] / cellCloth) & 0x1FFFFF) << 42 | ((long)Mathf.FloorToInt(render[r * 3 + 1] / cellCloth) & 0x1FFFFF) << 21 | ((long)Mathf.FloorToInt(render[r * 3 + 2] / cellCloth) & 0x1FFFFF); int c; if (clusterOf.TryGetValue(kk, out c)) { clothOf[r] = c; continue; } clusterOf[kk] = rowOf.Count; }
            clothOf[r] = rowOf.Count; rowOf.Add(r); }
        var ct = new System.Collections.Generic.List<int>(); for (int t = 0; t + 2 < tri.Length; t += 3) if (under[tri[t]] && under[tri[t + 1]] && under[tri[t + 2]] && clothOf[tri[t]] != clothOf[tri[t + 1]] && clothOf[tri[t + 1]] != clothOf[tri[t + 2]] && clothOf[tri[t]] != clothOf[tri[t + 2]]) { ct.Add(clothOf[tri[t]]); ct.Add(clothOf[tri[t + 1]]); ct.Add(clothOf[tri[t + 2]]); }
        int cn = rowOf.Count; int[] cTri = ct.ToArray(); int[] faces = new int[cTri.Length / 3]; for (int f = 0; f < faces.Length; ++f) faces[f] = f * 3; int[] ids = new int[cn]; for (int k = 0; k < cn; ++k) ids[k] = k;
        Vector3[] N0 = normals(render); Vector3[] rest = new Vector3[n]; for (int r = 0; r < n; ++r) rest[r] = new Vector3(render[r * 3], render[r * 3 + 1], render[r * 3 + 2]);
        // bind: 4 nearest covered rows at rest (the cloth point's own row is one of them)
        int[] body = new int[cn * 4]; float[] wt = new float[cn * 4]; float[] g0 = new float[cn];
        { var grid = new System.Collections.Generic.Dictionary<long, System.Collections.Generic.List<int>>(); const float cell = .02f; Func<Vector3, long> key = q => ((long)Mathf.FloorToInt(q.x / cell) & 0x1FFFFF) << 42 | ((long)Mathf.FloorToInt(q.y / cell) & 0x1FFFFF) << 21 | ((long)Mathf.FloorToInt(q.z / cell) & 0x1FFFFF);
          foreach (int r in rowOf) { long kk = key(rest[r]); if (!grid.ContainsKey(kk)) grid[kk] = new System.Collections.Generic.List<int>(); grid[kk].Add(r); }
          for (int k = 0; k < cn; ++k) { Vector3 p = rest[rowOf[k]] + N0[rowOf[k]] * gap; int[] bi = { -1, -1, -1, -1 }; float[] bd = { 1e9f, 1e9f, 1e9f, 1e9f }; int cx = Mathf.FloorToInt(p.x / cell), cy = Mathf.FloorToInt(p.y / cell), cz = Mathf.FloorToInt(p.z / cell);
            for (int dx = -1; dx <= 1; ++dx) for (int dy = -1; dy <= 1; ++dy) for (int dz = -1; dz <= 1; ++dz) { System.Collections.Generic.List<int> l; if (!grid.TryGetValue(((long)(cx + dx) & 0x1FFFFF) << 42 | ((long)(cy + dy) & 0x1FFFFF) << 21 | ((long)(cz + dz) & 0x1FFFFF), out l)) continue;
              foreach (int r in l) { float d2 = (rest[r] - p).sqrMagnitude; if (d2 >= bd[3]) continue; int at = 3; while (at > 0 && bd[at - 1] > d2) { bd[at] = bd[at - 1]; bi[at] = bi[at - 1]; at--; } bd[at] = d2; bi[at] = r; } }
            float sum = 0; for (int j = 0; j < 4; ++j) if (bi[j] >= 0) sum += 1f / (bd[j] + 4e-6f); float gg = 0;
            for (int j = 0; j < 4; ++j) { body[k * 4 + j] = Math.Max(0, bi[j]); wt[k * 4 + j] = bi[j] < 0 ? 0 : 1f / (bd[j] + 4e-6f) / sum; if (bi[j] >= 0) gg += wt[k * 4 + j] * Vector3.Dot(p - rest[bi[j]], N0[bi[j]]); } g0[k] = gg; } }
        Vector3[] clothRest = new Vector3[cn]; Vector3[] outward = new Vector3[cn]; for (int k = 0; k < cn; ++k) { clothRest[k] = rest[rowOf[k]] + N0[rowOf[k]] * gap; outward[k] = N0[rowOf[k]]; }
        var sheet = new C2ClothWall.Sheet(rest, tri, under); sheet.Set(rest, N0); var sw0 = System.Diagnostics.Stopwatch.StartNew(); var wall = new C2ClothWall(sheet, clothRest, cTri, faces, ids, outward);
        Console.WriteLine("CLOTH {0} covered rows, {1} cloth faces, gap {2:F1} mm; wall built in {3:F0} ms over {4} rows, looks at {5}", cn, faces.Length, gap * 1000, sw0.Elapsed.TotalMilliseconds, wall.Rows, wall.Covered);
        float X = 0, Y = .92f, Z = 1f; foreach (int r in b.Lower.Rows) if (Math.Abs(render[r * 3 + 1] - .92f) < .012f && render[r * 3] < -.05f && render[r * 3] > -.13f && render[r * 3 + 2] < Z) { Z = render[r * 3 + 2]; X = render[r * 3]; }
        string[] names = { "landing", "palm on the butt", "slap" };
        for (int test = 0; test < names.Length; ++test)
        {
            for (int i = 0; i < 60; ++i) StepAt(b, stand, fps, 0f);
            double before = 0, after = 0, moved = 0, ms = 0, msMost = 0, tSet = 0, tPose = 0, tHold = 0, tSpread = 0, wallNeed = 0, wallOver = 0; int over1 = 0, over1After = 0, frames = fps * 2;
            for (int i = 0; i < frames; ++i)
            {
                float t = i / (float)fps; float[] caps = null; float y = 0f;
                if (test == 0) y = t < .2f ? -.12f * t / .2f : -.12f;
                if (test == 1) { float d = Math.Min(1f, t * 2f) * .025f; caps = new[] { X - .035f, Y, Z - .02f + d, X + .035f, Y, Z - .02f + d, .02f }; }
                if (test == 2) { float d = t < .0325f ? -.04f + 2f * t : t < .05f ? .025f : .025f - 2f * (t - .05f); if (d > -.1f) caps = new[] { X - .035f, Y, Z - .02f + d, X + .035f, Y, Z - .02f + d, .02f }; }
                if (caps != null) { float[] q = (float[])stand.Clone(); StepHand(b, q, fps, caps); } else StepAt(b, stand, fps, y);
                Vector3[] nat = new Vector3[n], shown = new Vector3[n]; for (int r = 0; r < n; ++r) { nat[r] = new Vector3(render[r * 3], render[r * 3 + 1], render[r * 3 + 2]); shown[r] = new Vector3(last.Values[r * 3], last.Values[r * 3 + 1], last.Values[r * 3 + 2]); }
                Vector3[] Nn = normals(render); Vector3[] cloth = new Vector3[cn];
                for (int k = 0; k < cn; ++k)
                {   // C2GarmentFollow.FollowRows
                    Vector3 off = Vector3.zero; for (int j = 0; j < 4; ++j) { int r = body[k * 4 + j]; off += (shown[r] - nat[r]) * wt[k * 4 + j]; } if (!follow) off = Vector3.zero;
                    Vector3 p = nat[rowOf[k]] + Nn[rowOf[k]] * gap + off; float g1 = 0; Vector3 nn = Vector3.zero; for (int j = 0; j < 4; ++j) { int r = body[k * 4 + j]; g1 += wt[k * 4 + j] * Vector3.Dot(p - shown[r], Nn[r]); nn += Nn[r] * wt[k * 4 + j]; }
                    float need = Math.Max(g0[k], 0f) + .0006f; if (follow && g1 < need) p += nn.normalized * Math.Min(need - g1, .03f); cloth[k] = p;
                }
                // out through the cloth: a covered row against the cloth point over it
                float mb = 0; for (int k = 0; k < cn; ++k) { int r = rowOf[k]; float o = Vector3.Dot(shown[r] - cloth[k], Nn[r]); if (o > mb) mb = o; if (o > .001f) over1++; }
                var sw = System.Diagnostics.Stopwatch.StartNew(); sheet.Set(shown, Nn); tSet += sw.Elapsed.TotalMilliseconds; wall.Pose(cloth); tPose += sw.Elapsed.TotalMilliseconds; wall.Hold(cloth); tHold += sw.Elapsed.TotalMilliseconds; float wneed = 0; int needOver = 0; for (int q = 0; q < sheet.Depth.Length; ++q) { wneed = Math.Max(wneed, sheet.Depth[q]); if (sheet.Depth[q] > .001f) needOver++; } wallNeed = Math.Max(wallNeed, wneed); wallOver += needOver; sheet.Spread(); tSpread += sw.Elapsed.TotalMilliseconds;
                Vector3[] held = (Vector3[])shown.Clone(); for (int q = 0; q < sheet.Rows.Length; ++q) held[sheet.Rows[q]] += sheet.Push(sheet.PointOf[q]); double el = sw.Elapsed.TotalMilliseconds; ms += el; msMost = Math.Max(msMost, el);
                float ma = 0; for (int k = 0; k < cn; ++k) { int r = rowOf[k]; float o = Vector3.Dot(held[r] - cloth[k], Nn[r]); if (o > ma) ma = o; if (o > .001f) over1After++; moved = Math.Max(moved, (held[r] - shown[r]).magnitude); }
                before = Math.Max(before, mb); after = Math.Max(after, ma);
            }
            Console.WriteLine(string.Format(inv, "CLOTH {0}: skin out through the cloth at most {1:F1} mm ({2:F0} rows a frame over 1 mm); with the wall {3:F1} mm ({4:F1} rows over 1 mm), skin held in at most {5:F1} mm; wall {6:F2} ms a frame (worst {7:F1})",
                names[test], before * 1000, over1 / (double)frames, after * 1000, over1After / (double)frames, moved * 1000, ms / frames, msMost));
            Console.WriteLine(string.Format(inv, "   through the cloth faces (the wall's own test): at most {0:F1} mm, {1:F1} points a frame over 1 mm", wallNeed * 1000, wallOver / frames));
            Console.WriteLine(string.Format(inv, "   set {0:F2} pose {1:F2} hold {2:F2} spread {3:F2} ms (cumulative)", tSet / frames, tPose / frames, tHold / frames, tSpread / frames));
        }
    }
    static void StepAt(C2FastSoftBackend b, float[] m, int fps, float y)
    {
        float[] q = (float[])m.Clone(); for (int i = 7; i < q.Length; i += 12) q[i] += y;
        if (bindAll == null) { bindAll = bind; if (layout != null) { bindAll = new float[layout.RenderCount * 3]; layout.Interpolate(bind, 3, bindAll); } }
        float[] w = Skin(q); render = w; if (layout != null) { render = new float[layout.RenderCount * 3]; layout.Interpolate(w, 3, render); }
        clock += 1.0 / fps; var input = new C2DeformationInput(1, 1, ++seq, clock, 1f / fps, w, null, layout == null ? null : render); input.Settings = settings; input.BoneMatrices = q;
        string touchAt = Environment.GetEnvironmentVariable("TOUCH"); // a hand resting this many mm into the back of the thigh (or the butt: TOUCHY=.92), moving with her
        if (touchAt != null)
        {
            if (touchCaps == null)
            {
                float Y0 = float.Parse(Environment.GetEnvironmentVariable("TOUCHY") ?? ".70", System.Globalization.CultureInfo.InvariantCulture) + y; int at = -1;
                foreach (int r in b.Lower.Rows) if (Math.Abs(render[r * 3 + 1] - Y0) < .012f && render[r * 3] < -.05f && render[r * 3] > -.13f && (at < 0 || render[r * 3 + 2] < render[at * 3 + 2])) at = r;
                float X = render[at * 3], Yh = render[at * 3 + 1] - y, Z = render[at * 3 + 2] + float.Parse(touchAt, System.Globalization.CultureInfo.InvariantCulture) * .001f; touchCaps = new float[28];
                for (int k = 0; k < 4; ++k) { float yy = Yh + (k - 1.5f) * .021f, z = Z - .008f; new[] { X - .035f, yy, z, X + .035f, yy, z, .008f }.CopyTo(touchCaps, k * 7); }
            }
            float[] c = (float[])touchCaps.Clone(); for (int k = 0; k < 4; ++k) { c[k * 7 + 1] += y; c[k * 7 + 4] += y; } input.LowerCapsules = c; input.LowerCapsuleCount = 4;
        }
        b.Submit(input); while (!b.TryConsume(out last)) Thread.Sleep(0); if (!last.Supported || last.Status.Contains("failed")) { Console.WriteLine("failed: " + last.Status); Environment.Exit(1); }
    }
    // The drawn skin near the hand: how much of it lies inside a finger, and how deep.
    static string Inside(float[] caps, float X, float Y, float Z)
    {
        int[] t = layout == null ? tris : layout.RefinedTriangles; float[] v = last.Values; int all = 0, inside = 0, over = 0; double deep = 0, most = 0; const int k = 6;
        for (int f = 0; f < t.Length; f += 3)
        {
            int a = t[f] * 3, b = t[f + 1] * 3, c = t[f + 2] * 3; if (Math.Abs(v[a] - X) > .15 || Math.Abs(v[a + 1] - Y) > .15 || Math.Abs(v[a + 2] - Z) > .15) continue;
            for (int i = 0; i <= k; ++i) for (int j = 0; j <= k - i; ++j)
            {
                float u = i / (float)k, w = j / (float)k, s = 1 - u - w, x = s * v[a] + u * v[b] + w * v[c], y = s * v[a + 1] + u * v[b + 1] + w * v[c + 1], z = s * v[a + 2] + u * v[b + 2] + w * v[c + 2];
                if ((x - X) * (x - X) + (y - Y) * (y - Y) + (z - Z) * (z - Z) > .0036f) continue; ++all; double d = -1; bool cover = false;
                for (int q = 0; q < caps.Length; q += 7)
                {
                    double l = Math.Max(0, Math.Min(1, (x - caps[q]) / (caps[q + 3] - caps[q]))), ex = x - caps[q] - l * (caps[q + 3] - caps[q]), ey = y - caps[q + 1], ez = z - caps[q + 2]; d = Math.Max(d, caps[q + 6] - Math.Sqrt(ex * ex + ey * ey + ez * ez));
                    if (Math.Abs(ey) < .005 && ex == 0 && -ez > caps[q + 6] + .001) { cover = true; most = Math.Max(most, -ez); }
                }
                if (d > .0007) ++inside; if (cover) ++over; deep = Math.Max(deep, d);
            }
        }
        return string.Format("skin inside a finger {0:F1}% of the pressed spot, deepest {1:F1} mm; over a finger {2:F1}%, most {3:F1} mm", 100.0 * inside / Math.Max(1, all), Math.Max(0, deep) * 1000, 100.0 * over / Math.Max(1, all), most * 1000);
    }
    // How far the drawn points of a part lie from the skin that is shown, and how far the deepest is pressed in.
    static string Lies(string name, float[] at, int[] faces, int[] pins, float[] moved, float[] skin)
    {
        if (at == null) return name + ": none"; var seen = new HashSet<int>(faces); double sum = 0, worst = 0, most = 0;
        foreach (int i in seen)
        {
            double near = 1e9; for (int k = 0; k < skin.Length; k += 3) { double dx = skin[k] - at[i * 3], dy = skin[k + 1] - at[i * 3 + 1], dz = skin[k + 2] - at[i * 3 + 2]; near = Math.Min(near, dx * dx + dy * dy + dz * dz); }
            near = Math.Sqrt(near); sum += near; worst = Math.Max(worst, near); most = Math.Max(most, Math.Sqrt(moved[i * 3] * moved[i * 3] + moved[i * 3 + 1] * moved[i * 3 + 1] + moved[i * 3 + 2] * moved[i * 3 + 2]));
        }
        return string.Format("{0}: {1} faces, {2} pins, points {3:F1} mm from the skin (worst {4:F1}), pressed in {5:F1} mm", name, faces.Length / 3, pins.Length, sum / seen.Count * 1000, worst * 1000, most * 1000);
    }
    // The drawing's own sums, without a screen: every edge once, a cut-out of a big mesh, a box seen from a turned space, and the push towards the camera.
    static void Wires(int[] faces, float[] at)
    {
        int points = at.Length / 3; var plain = new HashSet<string>(); for (int t = 0; t < faces.Length; t += 3) for (int k = 0; k < 3; ++k) { int a = faces[t + k], b = faces[t + (k + 1) % 3]; if (a != b) plain.Add(Math.Min(a, b) + "-" + Math.Max(a, b)); }
        int[] pairs = C2DeformationOverlay.Pairs(faces, points); var drawn = new HashSet<string>(); for (int i = 0; i < pairs.Length; i += 2) drawn.Add(Math.Min(pairs[i], pairs[i + 1]) + "-" + Math.Max(pairs[i], pairs[i + 1]));
        // a floor of 300 x 300 squares, 60 m wide: only what is near is drawn, and all of that
        int s = 301; var floor = new float[s * s * 3]; for (int y = 0; y < s; ++y) for (int x = 0; x < s; ++x) { int k = (y * s + x) * 3; floor[k] = (x - 150) * .2f; floor[k + 2] = (y - 150) * .2f; }
        var tiles = new List<int>(); for (int y = 0; y + 1 < s; ++y) for (int x = 0; x + 1 < s; ++x) { int a = y * s + x; tiles.AddRange(new[] { a, a + s, a + 1, a + 1, a + s, a + s + 1 }); }
        var got = new List<UnityEngine.Vector3>(); List<int> lines; var w = Stopwatch.StartNew(); bool whole = C2DeformationOverlay.Within(floor, tiles.ToArray(), new UnityEngine.Vector3(-.5f, -.5f, -.5f), new UnityEngine.Vector3(.5f, .5f, .5f), got, out lines); double ms = w.Elapsed.TotalMilliseconds;
        double far = 0; foreach (var q in got) far = Math.Max(far, Math.Max(Math.Abs(q.x), Math.Abs(q.z)));
        bool tooFine = !C2DeformationOverlay.Within(floor, tiles.ToArray(), new UnityEngine.Vector3(-99, -99, -99), new UnityEngine.Vector3(99, 99, 99), new List<UnityEngine.Vector3>(), out lines); int kept = lines.Count / 2;
        var turned = UnityEngine.Matrix4x4.identity; turned.m00 = 0; turned.m02 = 1; turned.m20 = -1; turned.m22 = 0; turned.m03 = 5; var box = C2DeformationOverlay.Seen(turned, new UnityEngine.Bounds(new UnityEngine.Vector3(1, 2, 3), new UnityEngine.Vector3(2, 4, 6)));
        var eye = new UnityEngine.Vector3(1, 1, -2); var m = C2DeformationOverlay.Shrunk(eye, .99f); var there = new UnityEngine.Vector3(.3f, .8f, .1f); var put = new UnityEngine.Vector3(m.m00 * there.x + m.m03, m.m11 * there.y + m.m13, m.m22 * there.z + m.m23);
        var one = there - eye; var two = put - eye; double off = Math.Abs(one.x / one.z - two.x / two.z) + Math.Abs(one.y / one.z - two.y / two.z);
        Console.WriteLine("INSPECT lines: {0} edges of {1} the body has, each once {2}; floor of {3} faces cut to {4} points up to {5:F2} m away, whole {6}, {7:F1} ms; too fine told {8} (kept {9} lines); box {10} {11}; pushed {12:F1} mm nearer, on the screen {13:E1} off", drawn.Count, plain.Count, drawn.Count == pairs.Length / 2 && drawn.SetEquals(plain),
            tiles.Count / 3, got.Count, far, whole, ms, tooFine, kept, box.center.x + "," + box.center.y + "," + box.center.z, box.size.x + "," + box.size.y + "," + box.size.z, (one.magnitude - two.magnitude) * 1000, off);
    }
    static float Most(float[] a, float[] b, Predicate<int> row) { float m = 0; for (int i = 0; i < a.Length; ++i) if (row(i / 3)) m = Math.Max(m, Math.Abs(a[i] - b[i])); return m * 1000; }
    static int Main(string[] a)
    {
        C2Vectors.Start(); if (Environment.GetEnvironmentVariable("VEC") == "0") C2Vectors.On = false; Console.WriteLine("vectors " + (C2Vectors.On ? "on" : "off"));
        dir = a[0]; parts = int.Parse(a[1]); bind = F("bind.f32"); weights = F("weights.f32"); tris = I("tris.i32"); bones = I("bones.i32"); names = File.ReadAllText(Path.Combine(dir, "names.txt")).Split('\n'); for (int i = 0; i < names.Length; ++i) names[i] = names[i].Trim();
        var set = Environment.GetEnvironmentVariable("SET"); if (!string.IsNullOrEmpty(set)) foreach (string one in set.Split(';')) { var kv = one.Split('='); var f = typeof(C2LowerBody).GetField(kv[0], BindingFlags.Static | BindingFlags.NonPublic) ?? typeof(C2LowerVolume).GetField(kv[0], BindingFlags.Static | BindingFlags.NonPublic) ?? typeof(C2LowerJiggle).GetField(kv[0], BindingFlags.Static | BindingFlags.NonPublic) ?? typeof(C2LowerWaves).GetField(kv[0], BindingFlags.Static | BindingFlags.NonPublic) ?? typeof(C2SkinSmooth).GetField(kv[0], BindingFlags.Static | BindingFlags.NonPublic) ?? typeof(C2SkinNormals).GetField(kv[0], BindingFlags.Static | BindingFlags.NonPublic); f.SetValue(null, Convert.ChangeType(kv[1], f.FieldType, System.Globalization.CultureInfo.InvariantCulture)); }
        { float[] v = SBStore.DefaultValues(); v[(int)SB.Butt] = v[(int)SB.Thighs] = 1f; string own = Environment.GetEnvironmentVariable("OWN"); if (!string.IsNullOrEmpty(own)) foreach (string one in own.Split(';')) { var kv = one.Split('='); v[SBField.Find(kv[0])] = float.Parse(kv[1], System.Globalization.CultureInfo.InvariantCulture); } settings = new SBSettings(v, null, null); } if (Environment.GetEnvironmentVariable("REPLAY") != null) { Replay(Environment.GetEnvironmentVariable("REPLAY")); return 0; } float[] stand = F("stand.m.f32"), sit = F("sit.m.f32"), p = Skin(stand); int n = p.Length / 3;
        int at = -1; for (int i = 0; i < n; ++i) if (p[i * 3 + 1] > .8f && p[i * 3 + 1] < 1.02f && p[i * 3] < -.03f && p[i * 3] > -.2f && (at < 0 || p[i * 3 + 2] < p[at * 3 + 2])) at = i;
        int tip = -1; for (int i = 0; i < n; ++i) if (p[i * 3 + 1] > 1.1f && p[i * 3 + 1] < 1.3f && p[i * 3] < 0 && p[i * 3] > -.15f && (tip < 0 || p[i * 3 + 2] > p[tip * 3 + 2])) tip = i;
        float X = p[at * 3], Y = p[at * 3 + 1], Z = p[at * 3 + 2]; Console.WriteLine("cheek pressed at height {0:F2}", Y);
        Func<float, float[]> hand = d => { var c = new float[28]; for (int k = 0; k < 4; ++k) { float y = Y + (k - 1.5f) * .021f, z = Z - .008f + d; new[] { X - .035f, y, z, X + .035f, y, z, .008f }.CopyTo(c, k * 7); } return c; };
        Func<float, float[]> chest = d => { float x = p[tip * 3], y = p[tip * 3 + 1], z = p[tip * 3 + 2] + .008f - d; return new[] { x - .035f, y, z, x + .035f, y, z, .008f }; };
        {   // the breasts with and without
            float[][] seen = new float[2][]; int[] ids = null;
            for (int w = 0; w < 2; ++w) { seq = 0; clock = 0; var b = Start(w == 1); ids = b.GetSimulatedSourceVertices(); for (int i = 0; i < 40; ++i) Step(b, stand, chest(Math.Min(1f, i / 20f) * .04f), true); seen[w] = (float[])last.Values.Clone(); b.Dispose(); }
            bool[] breast = new bool[n]; foreach (int i in ids) breast[i] = true; Array.Resize(ref seen[0], n * 3); Array.Resize(ref seen[1], n * 3); float[] still = Skin(stand);
            Console.WriteLine("a finger on a breast moves it {0:F1} mm; with butt and thighs on it differs by {1} mm, the rest of the body by {2} mm", Most(seen[0], still, i => breast[i]), Most(seen[0], seen[1], i => breast[i]), Most(seen[0], seen[1], i => !breast[i]));
        }
        {   // Inspection: what it is handed for every mix of switches, that it lies on the skin that is drawn, and that looking changes nothing
            SBSettings was = settings; float[][] skins = new float[2][];
            foreach (int mix in new[] { 7, 6, 5, 3, 4, 2, 1 })
            {
                float[] v = SBStore.DefaultValues(); v[(int)SB.Breasts] = mix & 1; v[(int)SB.Butt] = mix >> 1 & 1; v[(int)SB.Thighs] = mix >> 2 & 1; settings = new SBSettings(v, null, null); C2DeformationDebugFrame f = null; float[] up = null, low = null; bool lower = mix > 1;
                for (int look = 0; look < 2; ++look)
                {
                    seq = 0; clock = 0; var b = Start(lower); b.SetDiagnosticMode(look == 1, false, 0); float[] both = new float[35]; int front = -1; foreach (int i in b.GetSimulatedSourceVertices()) if (p[i * 3] < 0 && (front < 0 || p[i * 3 + 2] > p[front * 3 + 2])) front = i;
                    for (int i = 0; i < 40; ++i) { float d = Math.Min(1f, i / 20f) * .015f; hand(d).CopyTo(both, 0); new[] { p[front * 3] - .035f, p[front * 3 + 1], p[front * 3 + 2] + .008f - d, p[front * 3] + .035f, p[front * 3 + 1], p[front * 3 + 2] + .008f - d, .008f }.CopyTo(both, 28); Step(b, stand, both, true); }
                    skins[look] = (float[])last.Values.Clone();
                    if (look == 1)
                    {
                        f = b.DebugFrame; float[] m = Skin(stand); var native = new UnityEngine.Vector3[n]; for (int i = 0; i < n; ++i) native[i] = new UnityEngine.Vector3(m[i * 3], m[i * 3 + 1], m[i * 3 + 2]);
                        up = b.BreastsNow(f, native); low = b.LowerNow(f, stand);
                        Console.WriteLine("INSPECT breasts {0} butt {1} thighs {2}: looking changes the skin by {3} mm; {4}; {5}", mix & 1, mix >> 1 & 1, mix >> 2 & 1, Most(skins[0], skins[1], i => true), Lies("breasts", up, f.BreastFaces, f.BreastPins, f.Breasts, last.Values), Lies("lower", low, f.LowerFaces, f.LowerPins, f.Lower, last.Values));
                    }
                    b.Dispose();
                }
            }
            {   // paused: nothing moves on, then one step
                settings = was; seq = 0; clock = 0; var b = Start(true); b.SetDiagnosticMode(true, false, 0); for (int i = 0; i < 20; ++i) Step(b, stand, hand(.03f), false); b.SetDiagnosticMode(true, true, 0); Step(b, stand, hand(.03f), false); Step(b, stand, hand(0f), false);
                float[] a1 = (float[])b.LowerNow(b.DebugFrame, stand).Clone(); bool said = b.DebugFrame.Paused; for (int i = 0; i < 5; ++i) Step(b, stand, hand(0f), false); float[] a2 = (float[])b.LowerNow(b.DebugFrame, stand).Clone(); b.SetDiagnosticMode(true, true, 1); Step(b, stand, hand(0f), false); float[] a3 = (float[])b.LowerNow(b.DebugFrame, stand).Clone(); Step(b, stand, hand(0f), false);
                Console.WriteLine("INSPECT paused ({0}): five frames move it {1:F4} mm, one step {2:F2} mm, then {3:F4} mm", said, Most(a1, a2, i => true), Most(a2, a3, i => true), Most(a3, b.LowerNow(b.DebugFrame, stand), i => true)); b.Dispose();
            }
            settings = was; Wires(tris, p);
        }
        {   // the breasts switched off: a finger on them moves nothing, a hand on the butt does what it did; on and off again while running
            SBSettings on = settings; float[] v = SBStore.DefaultValues(); v[(int)SB.Butt] = v[(int)SB.Thighs] = 1f; v[(int)SB.Breasts] = 0f; SBSettings off = new SBSettings(v, null, null);
            foreach (bool low in new[] { true, false })
            {
                seq = 0; clock = 0; settings = off; var b = Start(low); double ms = 0; for (int i = 0; i < 40; ++i) { Step(b, stand, chest(Math.Min(1f, i / 20f) * .04f), true); if (i > 9) ms += last.SolverMilliseconds / 30; }
                float without = Most(last.Values, render, i => true); bool rests = b.Resting; settings = on; for (int i = 0; i < 40; ++i) Step(b, stand, chest(.04f), true);
                float with = Most(last.Values, render, i => true); settings = off; Step(b, stand, chest(.04f), true); Step(b, stand, chest(.04f), true);
                Console.WriteLine("breasts off, {0}: a finger 4 cm in moves the skin {1:F4} mm, resting {2}, {3:F2} ms a step; switched on {4:F1} mm, off again {5:F4} mm", low ? "butt and thighs on" : "alone", without, rests, ms, with, Most(last.Values, render, i => true)); b.Dispose();
            }
            float[][] seen = new float[2][]; for (int w = 0; w < 2; ++w) { seq = 0; clock = 0; settings = w == 0 ? on : off; var b = Start(true); for (int i = 0; i < 40; ++i) Step(b, stand, hand(Math.Min(1f, i / 20f) * .03f), false); seen[w] = (float[])last.Values.Clone(); b.Dispose(); }
            Console.WriteLine("a hand on the butt moves it {0:F1} mm; without the breasts it differs by {1} mm", Most(seen[0], render, i => true), Most(seen[0], seen[1], i => true)); settings = on;
        }
        {
            seq = 0; clock = 0; var b = Start(true); for (int i = 0; i < 10; ++i) Step(b, stand, null, false);
            Console.WriteLine("untouched: drawn skin off its pose by {0:F4} mm, resting {1}", Most(last.Values, render, i => true), b.Resting);
            if (Environment.GetEnvironmentVariable("SHAPE") != null)
            {
                var vol = C2LowerVolume.Get(); float[] rs = vol.Rest;
                for (int side = 0; side < 2; ++side) for (float y = .60f; y < 1.06f; y += .04f)
                {
                    float x0 = 9, x1 = -9, z0 = 9, z1 = -9, cx = 0, cz = 0, px0 = 9, px1 = -9, pz0 = 9, pz1 = -9; int nn = 0, pn = 0;
                    for (int i = 0; i < vol.NodeCount; ++i) { if (rs[i * 3 + 1] < y || rs[i * 3 + 1] >= y + .04f || (rs[i * 3] > 0) != (side == 0)) continue; float x = rs[i * 3], z = rs[i * 3 + 2]; ++nn; cx += x; cz += z; x0 = Math.Min(x0, x); x1 = Math.Max(x1, x); z0 = Math.Min(z0, z); z1 = Math.Max(z1, z); if (vol.Pinned[i]) { ++pn; px0 = Math.Min(px0, x); px1 = Math.Max(px1, x); pz0 = Math.Min(pz0, z); pz1 = Math.Max(pz1, z); } }
                    if (nn > 0) Console.WriteLine("SHAPE y {0:F2}: {1} points, centre x {2:F3} z {3:F3}, x {4:F3}..{5:F3}, z {6:F3}..{7:F3}; pinned {8}: x {9:F3}..{10:F3}, z {11:F3}..{12:F3}", y, nn, cx / nn, cz / nn, x0, x1, z0, z1, pn, px0, px1, pz0, pz1);
                }
                return 0;
            }
            if (Environment.GetEnvironmentVariable("SIDE") != null)
            {
                // Her hips go 6 cm back and forth and 3 cm up and down, 1.2 s a round, seen from the side: how far the front and the back of the thigh leave their pose, front to back, per 4 cm of height.
                double[] front = new double[12], rear = new double[12];
                for (int i = 0; i < 150; ++i)
                {
                    float[] q = (float[])stand.Clone(); double t = i / 36.0 * 2 * Math.PI; for (int k = 11; k < q.Length; k += 12) q[k] += (float)(.06 * Math.Sin(t)); StepAt(b, q, 30, (float)(.03 * Math.Sin(2 * t))); if (i < 40) continue;
                    foreach (int r in b.Lower.Rows)
                    {
                        int band = (int)((bindAll[r * 3 + 1] - .52f) / .04f); if (band < 0 || band >= 12) continue; float z = bindAll[r * 3 + 2] + .034f; if (Math.Abs(z) < .05f) continue; double[] to = z > 0 ? front : rear;
                        to[band] = Math.Max(to[band], Math.Abs(last.Values[r * 3 + 2] - render[r * 3 + 2]) * 1000);
                    }
                }
                Console.WriteLine("SIDE 60..108 cm, mm: front " + string.Join(" ", Array.ConvertAll(front, d => d.ToString("F1"))) + " | back " + string.Join(" ", Array.ConvertAll(rear, d => d.ToString("F1")))); return 0;
            }
            if (Environment.GetEnvironmentVariable("WALK") != null)
            {
                // She sways 4 cm side to side and 2 cm up and down, with nothing near: what the breasts do and cost.
                for (int i = 0; i < 40; ++i) Step(b, stand, chest(Math.Min(1f, i / 20f) * .04f), true); // after a finger on a breast
                for (int i = 0; i < 30; ++i) Step(b, stand, hand(.02f), false); // and on a cheek
                double all = 0; float off = 0; int idle = 0, lower = 0; for (int i = 0; i < 180; ++i)
                {
                    float[] q = (float[])stand.Clone(); double t = i / 30.0 * 2 * Math.PI; for (int k = 3; k < q.Length; k += 12) q[k] += (float)(.04 * Math.Sin(t)); StepAt(b, q, 30, (float)(.02 * Math.Sin(2 * t)));
                    all += last.SolverMilliseconds; if (last.SolverMilliseconds < 6) ++idle; if (b.Lower.Solver.LastSubsteps == 0) ++lower; foreach (int r in b.GetSimulatedSourceVertices()) for (int k = 0; k < 3; ++k) off = Math.Max(off, Math.Abs(last.Values[r * 3 + k] - render[r * 3 + k]) * 1000);
                }
                Console.WriteLine("WALK {0:F1} ms a step, {1} of 180 without a breast step, breasts off their pose by at most {2:F2} mm; {3} of 180 without a butt and thigh step", all / 180, idle, off, lower); return 0;
            }
            if (Environment.GetEnvironmentVariable("JIGGLE") != null)
            {
                // She drops 12 cm in 0.2 s and lands: how far each part swings, how often, for how long, at 30, 60 and 144 fps.
                foreach (int fps in new[] { 30, 60, 144 })
                {
                    for (int i = 0; i < 60; ++i) StepAt(b, stand, fps, 0f);
                    double spent = 0; double[] bands = new double[14]; int steps = 0; float longest = 1, shortest = 1; bool[] low = new bool[render.Length / 3]; foreach (int r in b.Lower.Rows) low[r] = true; int[] tr = layout.RefinedTriangles; float breasts = 0; float[] top = new float[2], quiet = new float[2], was = new float[2]; int[] turns = new int[2];
                    for (int i = 0; i < fps * 4; ++i)
                    {
                        float t = i / (float)fps, y = t < .2f ? -.12f * t / .2f : -.12f; StepAt(b, stand, fps, y); spent += last.SolverMilliseconds; ++steps; for (int f = 0; f < tr.Length; ++f) { int e0 = tr[f], e1 = tr[f % 3 == 2 ? f - 2 : f + 1]; if (!low[e0] && !low[e1]) continue; double l0 = 0, l1 = 0; for (int k = 0; k < 3; ++k) { double u = render[e0 * 3 + k] - render[e1 * 3 + k], v = last.Values[e0 * 3 + k] - last.Values[e1 * 3 + k]; l0 += u * u; l1 += v * v; } if (l0 < 4e-6) continue; float ratio = (float)Math.Sqrt(l1 / l0); longest = Math.Max(longest, ratio); shortest = Math.Min(shortest, ratio); if (ratio > 1.5f || ratio < .6f) { string spot = string.Format("y {0:F2} z {1:F2} x {2:F2}", Math.Round(bindAll[e0 * 3 + 1] / .04) * .04, Math.Round(bindAll[e0 * 3 + 2] / .04) * .04, Math.Round(Math.Abs(bindAll[e0 * 3]) / .04) * .04); int had; worst.TryGetValue(spot, out had); worst[spot] = had + 1; } }
                        foreach (int r in b.Lower.Rows) { int band = (int)((bindAll[r * 3 + 1] - .52f) / .04f); if (band < 0 || band >= bands.Length) continue; double dx = last.Values[r * 3] - render[r * 3], dy = last.Values[r * 3 + 1] - render[r * 3 + 1], dz = last.Values[r * 3 + 2] - render[r * 3 + 2]; bands[band] = Math.Max(bands[band], Math.Sqrt(dx * dx + dy * dy + dz * dz) * 1000); }
                        for (int part = 0; part < 2; ++part)
                        {
                            float most = 0; foreach (int r in b.Lower.Rows) { if ((part == 0) != (bindAll[r * 3 + 1] > .9f)) continue; float d = (last.Values[r * 3 + 1] - render[r * 3 + 1]) * 1000; if (Math.Abs(d) > Math.Abs(most)) most = d; }
                            top[part] = Math.Max(top[part], Math.Abs(most)); if (Math.Abs(most) > 1f) quiet[part] = t; if (t > .22f && was[part] * most < 0 && Math.Abs(most) > .5f) turns[part]++; was[part] = most;
                        }
                        foreach (int r in b.GetSimulatedSourceVertices()) for (int k = 0; k < 3; ++k) breasts = Math.Max(breasts, Math.Abs(last.Values[r * 3 + k] - render[r * 3 + k]) * 1000);
                    }
                    if (fps == 60) Console.WriteLine("JIGGLE BANDS 52..108 cm, mm: " + string.Join(" ", Array.ConvertAll(bands, d => d.ToString("F0"))));
                    Console.WriteLine("JIGGLE {0} fps: butt {1:F1} mm, {2} turns, over 1 mm for {3:F2} s; thighs {4:F1} mm, {5} turns, {6:F2} s; breasts {7:F3} mm; resting {8}; {9:F1} ms a step, {10}", fps, top[0], turns[0], quiet[0], top[1], turns[1], quiet[1], breasts, b.Resting, spent / steps, string.Format("an edge at most {0:F2} and at least {1:F2} of its length, ", longest, shortest) + last.Status.Substring(last.Status.IndexOf("butt and")));
                }
                foreach (var w in worst) if (Environment.GetEnvironmentVariable("WHERE") != null) Console.WriteLine("WHERE {0} {1}", w.Value, w.Key);
                return 0;
            }
            if (Environment.GetEnvironmentVariable("LIMIT") != null) { Limits(b, stand); return 0; }
            if (Environment.GetEnvironmentVariable("PIPE") != null) { Pipe(b, stand); return 0; }
            if (Environment.GetEnvironmentVariable("TIGHTEN") != null)
            {   // C2ClothWall.Tighten on a grid of cloth points as many as Kashima's clothes (about 20000, 6 neighbours), edge 5 mm
                int side = 141, nn = side * side; var st = new int[nn + 1]; var nx = new System.Collections.Generic.List<int>();
                for (int i = 0; i < nn; ++i) { int x = i % side, y = i / side; foreach (int[] d in new[] { new[] { 1, 0 }, new[] { -1, 0 }, new[] { 0, 1 }, new[] { 0, -1 }, new[] { 1, 1 }, new[] { -1, -1 } }) { int gX = x + d[0], gY = y + d[1]; if (gX >= 0 && gX < side && gY >= 0 && gY < side) nx.Add(gY * side + gX); } st[i + 1] = nx.Count; }
                var rnd = new System.Random(1); float[] way = new float[nn], wk = new float[nn], pull = new float[nn]; for (int i = 0; i < nn; ++i) way[i] = Environment.GetEnvironmentVariable("SMOOTH") != null ? .01f * (float)Math.Sin((i % side) * .05) * (float)Math.Cos((i / side) * .04) : (float)(rnd.NextDouble() * .01); int[] nxa = nx.ToArray();
                foreach (float edge in new[] { .005f, .01f, .02f }) { var sw = System.Diagnostics.Stopwatch.StartNew(); for (int q = 0; q < 20; ++q) C2ClothWall.Tighten(way, st, nxa, edge, wk, pull); Console.WriteLine("TIGHTEN {0} points, edge {1} mm: {2:F2} ms", nn, edge * 1000, sw.Elapsed.TotalMilliseconds / 20); }
                return 0;
            }
            if (Environment.GetEnvironmentVariable("CLOTH") != null) { Cloth(b, stand); return 0; }
            if (Environment.GetEnvironmentVariable("ROUGH") != null) { Rough(b, stand); return 0; }
            if (Environment.GetEnvironmentVariable("BLOCK") == "thigh") { ThighBlock(b, stand); return 0; }
            if (Environment.GetEnvironmentVariable("BLOCK") != null) { Block(b, stand); return 0; }
            if (Environment.GetEnvironmentVariable("PROFILE") != null) { float dd = float.Parse(Environment.GetEnvironmentVariable("PROFILE"), System.Globalization.CultureInfo.InvariantCulture) / 1000f; Profile(b, stand, 0f, "butt", dd); Profile(b, stand, -.22f, "thigh", dd); if (Environment.GetEnvironmentVariable("BREAST") != null) ProfileBreast(b, stand, dd); return 0; }
            if (Environment.GetEnvironmentVariable("SLAP") != null) { Slap(b, stand, 0f, "butt"); Slap(b, stand, -.22f, "thigh"); return 0; }
            if (Environment.GetEnvironmentVariable("SCAN") != null)
            {
                for (int mm = 8; mm <= 36; mm += 2)
                {
                    for (int i = 0; i < 30; ++i) Step(b, stand, null, false); float early = 0, late = 0, node = 0; int rows = 0, where = 0; float[] xs = null;
                    for (int i = 0; i < 150; ++i)
                    {
                        float[] keep = last == null ? null : (float[])last.Values.Clone(); Step(b, stand, hand(Math.Min(1f, i / 40f) * mm * .001f), false); float[] x = (float[])b.Lower.Solver.Positions.Clone();
                        if (i > 60) { float s = Most(keep, last.Values, q => true); if (i < 100) early = Math.Max(early, s); else { late = Math.Max(late, s); node = Math.Max(node, Most(xs, x, q => true)); int c2 = 0; for (int q = 0; q < keep.Length; q += 3) if (Math.Abs(keep[q] - last.Values[q]) + Math.Abs(keep[q + 1] - last.Values[q + 1]) + Math.Abs(keep[q + 2] - last.Values[q + 2]) > .0003f) ++c2; rows = Math.Max(rows, c2); } }
                        xs = x;
                    }
                    Console.WriteLine("SCAN {0} mm deep: shakes {1:F2} mm, after 2 s {2:F2} mm on {3} rows; the volume itself {4:F2} mm", mm, early, late, rows, node);
                }
                return 0;
            }
            bool[] can = new bool[render.Length / 3]; foreach (int r in last.MovableRows) can[r] = true; float[] prev = null; double ms = 0; int c = 0; float shake = 0;
            for (int i = 0; i < 120; ++i) { prev = last.Values; float[] keep = (float[])prev.Clone(); Step(b, stand, hand(Math.Min(1f, i / 40f) * deep), false); if (i > 60) { shake = Math.Max(shake, Most(keep, last.Values, q => true)); ms += last.SolverMilliseconds; ++c; } }
            Console.WriteLine("four fingers " + deep * 1000 + " mm into a cheek: moved most {0:F1} mm, shakes {1:F2} mm a frame, {2}", Most(last.Values, render, i => true), shake, Inside(hand(deep), X, Y, Z + deep * .5f));
            float stray = Most(last.Values, render, i => !can[i]); Console.WriteLine("   rows said not to move moved {0} mm; whole step {1:F1} ms: {2}", stray, ms / c, last.Status);
            int rest = 0; while (!b.Resting && rest < 200) { Step(b, stand, null, false); ++rest; } Console.WriteLine("   hand gone: at rest after {0:F1} s, off its pose by {1:F2} mm", rest / 30f, Most(last.Values, render, i => true));
            float sway = 0; { var idle = Stopwatch.StartNew(); for (int i = 0; i < 60; ++i) Step(b, stand, null, false); Console.WriteLine("untouched step {0:F1} ms: {1}", idle.Elapsed.TotalMilliseconds / 60, last.Status); }
            for (int i = 1; i <= 30; ++i) { float[] m = new float[stand.Length]; for (int k = 0; k < m.Length; ++k) m[k] = stand[k] + (sit[k] - stand[k]) * i / 30f; Step(b, m, null, false); sway = Math.Max(sway, Most(last.Values, render, i2 => true)); }
            Console.WriteLine("while sitting down: off its pose by at most {0:F2} mm", sway);
            for (int i = 0; i < 30; ++i) Step(b, sit, null, false); Console.WriteLine("sat down: off its pose by {0:F2} mm, resting {1}", Most(last.Values, render, i => true), b.Resting);
            b.Dispose();
        }
        return 0;
    }
}
