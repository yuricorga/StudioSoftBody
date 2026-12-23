using System;
using System.IO;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using StudioSoftBody;

// Dents: the captured two hands held still at several depths (finger capsules, or detailed fingers),
// how deep and how wide the drawn skin sinks. Usage: DentHarness.exe <dump> <parts> <fingers 0/1>. See tests/dent.sh.
// 1. The same frames, one after the other, with the skin drawn while the next step is solved and
//    without: every result must be the same, bit for bit, and come out in order.
// 2. Frames at 72 a second as in Studio: how many steps a second come out.
// Usage: OverlapHarness.exe <dump dir> <parts: 0, 2 or 4> <detailed fingers: 0 or 1>. See tests/overlap.sh.
namespace BepInEx { internal static class Paths { internal static string GameRootPath = System.IO.Path.GetTempPath() + "sb-dent"; } }
namespace StudioSoftBody
{
    internal static class SBPlugin
    {
        internal static void LogInfo(string s) { if (s.StartsWith("Soft body timing")) Last = s; }
        internal static string Last = "";
        internal static void LogQuiet(string s) { LogInfo(s); } internal static void LogWarning(string s) { Console.WriteLine("warning: " + s); }
    }
}
static class DentHarness
{
    static string dir;
    static float[] F(string n) { byte[] b = File.ReadAllBytes(Path.Combine(dir, n)); float[] f = new float[b.Length / 4]; Buffer.BlockCopy(b, 0, f, 0, b.Length); return f; }
    static int[] I(string n) { byte[] b = File.ReadAllBytes(Path.Combine(dir, n)); int[] f = new int[b.Length / 4]; Buffer.BlockCopy(b, 0, f, 0, b.Length); return f; }
    static uint Hash(float[] v) { byte[] b = new byte[v.Length * 4]; Buffer.BlockCopy(v, 0, b, 0, b.Length); uint h = 2166136261; foreach (byte x in b) h = (h ^ x) * 16777619; return h; }
    static float[] bind, native, render, caps, pose; static int segs; static object[] sdf; static C2DeformationDefinition def; static SBSettings settings; static bool fingers; static float ox, oy, oz, hold; static bool capsFingers, tip; static float tipShift = 0, tipDepth, px, py, pz, nx, ny, nz; static float[] nrm; static float[][] segPts; static float[] fitted;
    static C2DeformationInput Input(long seq, double time, float dt)
    {
        // The hands come in from 6 cm, then knead 4 mm; the body sways 2 cm, so nothing is the same twice.
        float s = hold, b = 0;
        float[] w = (float[])native.Clone(), r = render == null ? null : (float[])render.Clone();
        for (int i = 0; i < w.Length; i += 3) w[i] += b; if (r != null) for (int i = 0; i < r.Length; i += 3) r[i] += b;
        var input = new C2DeformationInput(1, 1, seq, time, dt, w, null, r); input.Settings = settings;
        float[] c = new float[29 * 7];
        for (int k = 0; k < 29; ++k) { for (int e = 0; e < 2; ++e) { c[k * 7 + e * 3] = caps[k * 7 + e * 3] + ox * s + b; c[k * 7 + e * 3 + 1] = caps[k * 7 + e * 3 + 1] + oy * s; c[k * 7 + e * 3 + 2] = caps[k * 7 + e * 3 + 2] + oz * s; } c[k * 7 + 6] = Math.Max(.001f, caps[k * 7 + 6]); }
        if (capsFingers) { Array.Resize(ref c, (29 + segs) * 7); for (int k = 0; k < segs; ++k) { for (int e = 0; e < 2; ++e) { c[(29 + k) * 7 + e * 3] = fitted[k * 7 + e * 3] + ox * s; c[(29 + k) * 7 + e * 3 + 1] = fitted[k * 7 + e * 3 + 1] + oy * s; c[(29 + k) * 7 + e * 3 + 2] = fitted[k * 7 + e * 3 + 2] + oz * s; } c[(29 + k) * 7 + 6] = fitted[k * 7 + 6]; } }
        input.Capsules = c; input.CapsuleCount = capsFingers ? 29 + segs : 29;
        if (tip) { float rt = .008f, ramp = Math.Max(0f, Math.Min(1f, 1f - hold / .08f)), g = rt - (-.01f + (tipDepth + .01f) * ramp); input.Capsules = new[] { px + nx * g, py + ny * g, pz + nz * g, px + nx * (g + .04f), py + ny * (g + .04f), pz + nz * (g + .04f), rt }; input.CapsuleCount = hold > .09f ? 0 : 1; input.FingerCount = 0; }
        if (fingers)
        {
            float[] q = (float[])pose.Clone(); for (int k = 0; k < segs; ++k) { q[k * 12 + 9] += ox * s + b; q[k * 12 + 10] += oy * s; q[k * 12 + 11] += oz * s; }
            input.FingerSdfs = sdf; input.FingerSegments = new object[segs]; input.FingerPoses = q; input.FingerCount = segs;
        }
        return input;
    }

    static C2FastSoftBackend Start()
    {
        C2FastSoftBackend.Overlap = false; var b = new C2FastSoftBackend(def, C2NativeRuntime.EmbeddedBankName); C2DeformationOutput o; var w = Stopwatch.StartNew();
        while (b.GetSimulatedSourceVertices().Length == 0) { Thread.Sleep(5); if (w.ElapsedMilliseconds > 30000) { Console.WriteLine("did not start"); Environment.Exit(2); } }
        Thread.Sleep(50); while (b.TryConsume(out o)) { } return b;
    }
    // The drawn skin after the hands came in to `at` and held there (1.5 s at 50 frames a second).
    static float[] Settle(float at)
    {
        var b = Start(); float[] last = null; int frames = 110; double amp = double.Parse(Environment.GetEnvironmentVariable("MOTION") ?? "0", System.Globalization.CultureInfo.InvariantCulture); bool shake = Environment.GetEnvironmentVariable("MOTION") != null; if (shake) frames = 190; float[] p1 = null, p2 = null; double jump = 0, turn = 0; long rough = 0, moved = 0;
        for (int f = 0; f < frames; ++f)
        {
            hold = f < 40 ? .08f + (at - .08f) * f / 40f : at + (float)(amp * Math.Sin(Math.Max(0, f - 60) * .12));
            b.Submit(Input(f + 1, f * .02, .02f)); C2DeformationOutput o; var w = Stopwatch.StartNew();
            while (!b.TryConsume(out o)) { Thread.Sleep(0); if (w.ElapsedMilliseconds > 20000) { Console.WriteLine("no result"); Environment.Exit(3); } }
            if (o.Supported) last = (float[])o.Values.Clone();
            if (shake && f >= 90)
            {
                if (p2 != null) for (int i = 0; i < last.Length; i += 3)
                {
                    double ax = last[i] - p1[i], ay = last[i + 1] - p1[i + 1], az = last[i + 2] - p1[i + 2], s1 = Math.Sqrt(ax * ax + ay * ay + az * az), bx = ax - p1[i] + p2[i], by2 = ay - p1[i + 1] + p2[i + 1], bz = az - p1[i + 2] + p2[i + 2], s2 = Math.Sqrt(bx * bx + by2 * by2 + bz * bz);
                    jump = Math.Max(jump, s1); turn = Math.Max(turn, s2); if (s2 > .0005) ++rough; if (s1 > .0005) ++moved;
                }
                p2 = p1; p1 = last; if (f == frames - 1) Console.WriteLine("   shake at {0:F3}, hand moving {1:F0} mm: biggest step {2:F2} mm, steps over 0.5 mm {3}, biggest jerk {4:F2} mm, jerks over 0.5 mm {5}", at, amp * 1000, jump * 1000, moved, turn * 1000, rough);
            }
        }
        { string dump = Environment.GetEnvironmentVariable("DUMP"); if (dump != null) { // the skin, and what the spread had to work with
            object ds = typeof(C2FastSoftBackend).GetField("dentSpread", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(b); BindingFlags bf = BindingFlags.Instance | BindingFlags.NonPublic;
            int c = (int)ds.GetType().GetField("srcCount", bf).GetValue(ds); float[] pu = (float[])ds.GetType().GetField("push", bf).GetValue(ds); double su = 0, mx = 0; int big = 0; for (int i = 0; i < c; ++i) { su += pu[i * 4 + 3]; mx = Math.Max(mx, pu[i * 4 + 3]); if (pu[i * 4 + 3] > .002f) ++big; }
            Console.WriteLine("   at {0:F3}: pushed rows {1}, over 2 mm {4}, mean {2:F2} mm, most {3:F2} mm", at, c, c > 0 ? su / c * 1000 : 0, mx * 1000, big);
            byte[] by = new byte[last.Length * 4]; Buffer.BlockCopy(last, 0, by, 0, by.Length); File.WriteAllBytes(dump + "-" + (int)Math.Round(at * 1000) + ".f32", by); } }
        b.Dispose(); return last;
    }
    // a point is inside a finger when it is nearer the finger's middle line than its own vertices around it
    static bool InsideOrNot(float[] w, float x, float y, float z)
    {
        double mx = 0, my = 0, mz = 0; int n = w.Length / 3; for (int i = 0; i < w.Length; i += 3) { mx += w[i]; my += w[i + 1]; mz += w[i + 2]; } mx /= n; my /= n; mz /= n;
        double dx = x - mx, dy = y - my, dz = z - mz, d = Math.Sqrt(dx * dx + dy * dy + dz * dz); int beyond = 0, close = 0;
        for (int i = 0; i < w.Length; i += 3) { double ex = w[i] - mx, ey = w[i + 1] - my, ez = w[i + 2] - mz, el = Math.Sqrt(ex * ex + ey * ey + ez * ez); if (d < 1e-6 || el < 1e-6) continue; if ((ex * dx + ey * dy + ez * dz) / (el * d) > .97) { ++close; if (el > d) ++beyond; } }
        return close > 0 && beyond * 2 > close;
    }
    static int Main(string[] a)
    {
        for (int i = 3; i < a.Length; ++i)
        {
            string[] kv = a[i].Split('='); int dot = kv[0].LastIndexOf('.'); Type t = typeof(C2FastSoftBackend).Assembly.GetType("StudioSoftBody." + kv[0].Substring(0, dot));
            FieldInfo f = t.GetField(kv[0].Substring(dot + 1), BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            f.SetValue(null, f.FieldType == typeof(int) ? (object)int.Parse(kv[1]) : f.FieldType == typeof(bool) ? (object)bool.Parse(kv[1]) : (object)float.Parse(kv[1], System.Globalization.CultureInfo.InvariantCulture));
            Console.WriteLine("  " + a[i]);
        }
        dir = a[0]; int parts = int.Parse(a[1]); fingers = a[2] == "1"; capsFingers = a[2] == "2"; tip = a[2] == "3"; bind = F("0.bind.f32"); native = F("0.native.f32"); Array.Resize(ref native, bind.Length); caps = F("0.caps.f32"); pose = F("0.pose.f32"); segs = pose.Length / 12;
        sdf = new object[segs]; for (int k = 0; k < segs; ++k) sdf[k] = C2FastSdf.Build(F("0.seg" + k + ".v.f32"), I("0.seg" + k + ".t.i32"), .006f, .0012f, false);
        { float[] refs = F("0.refs.f32"), x0 = F("0.nodes.f32"); for (int i = 0; i < refs.Length; i += 3) { ox += refs[i] - x0[i]; oy += refs[i + 1] - x0[i + 1]; oz += refs[i + 2] - x0[i + 2]; } float l = (float)Math.Sqrt(ox * ox + oy * oy + oz * oz); ox /= l; oy /= l; oz /= l; }
        segPts = new float[segs][]; fitted = new float[segs * 7];
        for (int k = 0; k < segs; ++k)
        {
            float[] lv = F("0.seg" + k + ".v.f32"), w = new float[lv.Length]; int q = k * 12;
            for (int i = 0; i < lv.Length; i += 3) for (int c = 0; c < 3; ++c) w[i + c] = pose[q + c * 3] * lv[i] + pose[q + c * 3 + 1] * lv[i + 1] + pose[q + c * 3 + 2] * lv[i + 2] + pose[q + 9 + c];
            segPts[k] = w; double mx = 0, my = 0, mz = 0; int n = w.Length / 3; for (int i = 0; i < w.Length; i += 3) { mx += w[i]; my += w[i + 1]; mz += w[i + 2]; } mx /= n; my /= n; mz /= n;
            double ax = 1, ay = 0, az = 0; for (int it = 0; it < 30; ++it) { double bx = 0, by = 0, bz = 0; for (int i = 0; i < w.Length; i += 3) { double dx = w[i] - mx, dy = w[i + 1] - my, dz = w[i + 2] - mz, t = dx * ax + dy * ay + dz * az; bx += dx * t; by += dy * t; bz += dz * t; } double l = Math.Sqrt(bx * bx + by * by + bz * bz); ax = bx / l; ay = by / l; az = bz / l; }
            double lo = 1e9, hi = -1e9, rr = 0; for (int i = 0; i < w.Length; i += 3) { double dx = w[i] - mx, dy = w[i + 1] - my, dz = w[i + 2] - mz, t = dx * ax + dy * ay + dz * az; lo = Math.Min(lo, t); hi = Math.Max(hi, t); rr += Math.Sqrt(Math.Max(0, dx * dx + dy * dy + dz * dz - t * t)); }
            float r = (float)(rr / n); lo += r; hi -= r; if (hi < lo) hi = lo = (lo + hi) / 2;
            fitted[k * 7] = (float)(mx + ax * lo); fitted[k * 7 + 1] = (float)(my + ay * lo); fitted[k * 7 + 2] = (float)(mz + az * lo); fitted[k * 7 + 3] = (float)(mx + ax * hi); fitted[k * 7 + 4] = (float)(my + ay * hi); fitted[k * 7 + 5] = (float)(mz + az * hi); fitted[k * 7 + 6] = r;
        }
        float[] v = (float[])SBStore.DefaultValues().Clone(); v[(int)SB.DetailedFingers] = fingers ? 1 : 0; if (Environment.GetEnvironmentVariable("YURI") != null) { v[(int)SB.Elasticity] = .1f; v[(int)SB.Core] = 0; v[(int)SB.NippleHardness] = 1; v[(int)SB.NipplePull] = 0; } { string e = Environment.GetEnvironmentVariable("SPREAD"); if (e != null) v[(int)SB.DentSpread] = float.Parse(e, System.Globalization.CultureInfo.InvariantCulture); Console.WriteLine("dent spread " + v[(int)SB.DentSpread]); } settings = new SBSettings(v, null, null);
        int[] bones = new int[bind.Length / 3 * 4]; float[] weights = new float[bones.Length]; for (int i = 0; i < weights.Length; i += 4) weights[i] = 1;
        def = new C2DeformationDefinition(1, 1, true, "test", bind, I("0.tris.i32"), bones, weights); C2RefinedRenderLayout layout = parts == 0 ? null : new C2FastSoftRefinedFactory(C2NativeRuntime.EmbeddedBankName, parts).PrepareRenderLayout(def);
        int[] tris = def.Triangles;
        if (layout != null)
        {
            def = new C2DeformationDefinition(1, 1, true, "test", bind, def.Triangles, bones, weights, layout); render = new float[layout.RenderCount * 3]; Array.Copy(native, render, native.Length);
            for (int r = bind.Length / 3, k = 0; r < layout.RenderCount; ++r, k += 3) for (int c = 0; c < 3; ++c) for (int j = 0; j < 3; ++j) render[r * 3 + c] += layout.SourceBarycentric[k + j] * native[layout.SourceTriangles[k + j] * 3 + c];
            tris = layout.RefinedTriangles;
        }
        float[] rest = Settle(.12f); float[] edges = { 0, 3, 6, 9, 12, 16, 20, 25, 30, 40, 50 };
        if (tip)
        {
            // the spot: 4 cm from the breast's front-most row (along the push), on the side away from the middle
            int[] sim = (int[])typeof(C2FastSoftBackend).GetField("simulatedSourceVertexIds", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(Start());
            nrm = new float[rest.Length];
            for (int t = 0; t + 2 < tris.Length; t += 3)
            {
                int i = tris[t] * 3, j = tris[t + 1] * 3, k = tris[t + 2] * 3; if (i >= rest.Length || j >= rest.Length || k >= rest.Length) continue;
                float ux = rest[j] - rest[i], uy = rest[j + 1] - rest[i + 1], uz = rest[j + 2] - rest[i + 2], wx = rest[k] - rest[i], wy = rest[k + 1] - rest[i + 1], wz = rest[k + 2] - rest[i + 2];
                float cx = uy * wz - uz * wy, cy = uz * wx - ux * wz, cz = ux * wy - uy * wx; foreach (int q in new[] { i, j, k }) { nrm[q] += cx; nrm[q + 1] += cy; nrm[q + 2] += cz; }
            }
            for (int i = 0; i < nrm.Length; i += 3) { float l = (float)Math.Sqrt(nrm[i] * nrm[i] + nrm[i + 1] * nrm[i + 1] + nrm[i + 2] * nrm[i + 2]); if (l > 0) { nrm[i] /= l; nrm[i + 1] /= l; nrm[i + 2] /= l; } }
            float mx = 0, my = 0, mz = 0; foreach (int r in sim) { mx += nrm[r * 3]; my += nrm[r * 3 + 1]; mz += nrm[r * 3 + 2]; }
            { float l = (float)Math.Sqrt(mx * mx + my * my + mz * mz); mx /= l; my /= l; mz /= l; }
            int front = 0; float best = -1e9f; foreach (int r in sim) { float t = rest[r * 3] * mx + rest[r * 3 + 1] * my + rest[r * 3 + 2] * mz; if (t > best) { best = t; front = r; } }
            int spot = front; best = 1e9f;
            foreach (int r in sim) { float dx = rest[r * 3] - rest[front * 3], dy = rest[r * 3 + 1] - rest[front * 3 + 1], dz = rest[r * 3 + 2] - rest[front * 3 + 2]; float dd = Math.Abs((float)Math.Sqrt(dx * dx + dy * dy + dz * dz) - .04f) - dy; if (dd < best) { best = dd; spot = r; } }
            px = rest[spot * 3]; py = rest[spot * 3 + 1]; pz = rest[spot * 3 + 2];
            { string e = Environment.GetEnvironmentVariable("TIPSHIFT"); if (e != null) tipShift = float.Parse(e, System.Globalization.CultureInfo.InvariantCulture); }
            nx = ny = nz = 0; foreach (int r in sim) { float dx = rest[r * 3] - px, dy = rest[r * 3 + 1] - py, dz = rest[r * 3 + 2] - pz; if (dx * dx + dy * dy + dz * dz < .012f * .012f) { nx += nrm[r * 3]; ny += nrm[r * 3 + 1]; nz += nrm[r * 3 + 2]; } }
            { float l = (float)Math.Sqrt(nx * nx + ny * ny + nz * nz); nx /= l; ny /= l; nz /= l; if (nx * mx + ny * my + nz * mz < 0) { nx = -nx; ny = -ny; nz = -nz; } }
            { float tx = 1, ty = 0, tz = 0; float dd = tx * nx; tx -= dd * nx; ty -= dd * ny; tz -= dd * nz; float l = (float)Math.Sqrt(tx * tx + ty * ty + tz * tz); px += tx / l * tipShift; py += ty / l * tipShift; pz += tz / l * tipShift; }
            Console.WriteLine("shift {6} mm; spot normal {0:F2} {1:F2} {2:F2}, mean {3:F2} {4:F2} {5:F2}", nx, ny, nz, mx, my, mz, tipShift * 1000);
            Console.WriteLine("x{0} one fingertip (8 mm) pressed in | sink below the skin 4-5 cm away, by distance from the fingertip's axis (mm): 0-3 3-6 6-9 9-12 12-16 16-20 20-25 25-30 30-40", parts);
            foreach (float depth in new[] { .002f, .005f, .010f })
            {
                tipDepth = depth; float[] p = Settle(0); int n = Math.Min(p.Length, rest.Length) / 3; double[] sum = new double[edges.Length]; int[] cnt = new int[edges.Length]; double far = 0; int fc = 0;
                for (int r = 0; r < n; ++r)
                {
                    float dx = rest[r * 3] - px, dy = rest[r * 3 + 1] - py, dz = rest[r * 3 + 2] - pz, al = dx * nx + dy * ny + dz * nz; if (Math.Abs(al) > .03f) continue;
                    float e = (float)Math.Sqrt(Math.Max(0, dx * dx + dy * dy + dz * dz - al * al)) * 1000;
                    float sx = nrm[r * 3], sy = nrm[r * 3 + 1], sz = nrm[r * 3 + 2]; if (sx * nx + sy * ny + sz * nz < 0) { sx = -sx; sy = -sy; sz = -sz; }
                    float d = -((p[r * 3] - rest[r * 3]) * sx + (p[r * 3 + 1] - rest[r * 3 + 1]) * sy + (p[r * 3 + 2] - rest[r * 3 + 2]) * sz);
                    if (e >= 40 && e < 50) { far += d; ++fc; continue; }
                    for (int b = 0; b + 1 < edges.Length; ++b) if (e >= edges[b] && e < edges[b + 1]) { sum[b] += d; ++cnt[b]; break; }
                }
                { int q = 0; float bb = 1e9f; for (int r = 0; r < n; ++r) { float dx = rest[r * 3] - px, dy = rest[r * 3 + 1] - py, dz = rest[r * 3 + 2] - pz, dd = dx * dx + dy * dy + dz * dz; if (dd < bb) { bb = dd; q = r; } }
                  float g = .008f - tipDepth; Console.WriteLine("  row {0}: rest {1:F4} {2:F4} {3:F4} now {4:F4} {5:F4} {6:F4}; tip centre {7:F4} {8:F4} {9:F4} n {10:F2} {11:F2} {12:F2}", q, rest[q*3], rest[q*3+1], rest[q*3+2], p[q*3], p[q*3+1], p[q*3+2], px + nx * g, py + ny * g, pz + nz * g, nx, ny, nz); }
                far = fc > 0 ? far / fc : 0; string line = string.Format("   {0,4:F0} mm |", depth * 1000);
                for (int b = 0; b + 2 < edges.Length; ++b) line += string.Format(" {0,5:F1}", cnt[b] > 0 ? (sum[b] / cnt[b] - far) * 1000 : double.NaN);
                Console.WriteLine(line + string.Format("   (far {0:F1})", far * 1000));
            }
            return 0;
        }
        Console.WriteLine("x{0}{1}  hand out mm | fingers touching | sink below the skin 3-4.5 cm away, by distance from the finger (mm): {2}", parts, fingers ? " + fingers" : capsFingers ? " + finger capsules" : "", "0-2 2-4 4-7 7-10 10-14 14-19 19-25 25-30");
        float[] ats = { .031f, .029f, .027f, .024f, .018f, .010f };
        { string e = Environment.GetEnvironmentVariable("DEPTHS"); if (e != null) ats = Array.ConvertAll(e.Split(','), t => float.Parse(t, System.Globalization.CultureInfo.InvariantCulture)); }
        foreach (float at in ats)
        {
            float[] p = Settle(at); int n = Math.Min(p.Length, rest.Length) / 3; float[] d = new float[n];
            // drawn skin inside the finger meshes (their distance fields), at the hand's pose
            int insideRows = 0; float deepest = 0;
            if (fingers) for (int r = 0; r < n; ++r)
            {
                float worst = 0;
                for (int k = 0; k < segs; ++k)
                {
                    int pa = k * 12; float rx = p[r * 3] - (pose[pa + 9] + ox * at), ry = p[r * 3 + 1] - (pose[pa + 10] + oy * at), rz = p[r * 3 + 2] - (pose[pa + 11] + oz * at);
                    float lx = pose[pa] * rx + pose[pa + 3] * ry + pose[pa + 6] * rz, ly = pose[pa + 1] * rx + pose[pa + 4] * ry + pose[pa + 7] * rz, lz = pose[pa + 2] * rx + pose[pa + 5] * ry + pose[pa + 8] * rz;
                    float dist, gx, gy, gz; if (((C2FastSdf)sdf[k]).Sample(lx, ly, lz, out dist, out gx, out gy, out gz) && dist < worst) worst = dist;
                }
                if (worst < -.001f) ++insideRows; deepest = Math.Min(deepest, worst);
            }
            for (int r = 0; r < n; ++r) { float dx = p[r * 3] - rest[r * 3], dy = p[r * 3 + 1] - rest[r * 3 + 1], dz = p[r * 3 + 2] - rest[r * 3 + 2]; d[r] = -(dx * ox + dy * oy + dz * oz); }
            double[] sum = new double[edges.Length]; int[] cnt = new int[edges.Length]; int touching = 0;
            for (int k = 0; k < segs; ++k)
            {
                float[] w = segPts[k]; float[] dist = new float[n]; float nearest = 1;
                for (int r = 0; r < n; ++r)
                {
                    float best = 1e9f, rx = rest[r * 3] - ox * at, ry = rest[r * 3 + 1] - oy * at, rz = rest[r * 3 + 2] - oz * at;
                    for (int i = 0; i < w.Length; i += 3) { float dx = w[i] - rx, dy = w[i + 1] - ry, dz = w[i + 2] - rz, dd = dx * dx + dy * dy + dz * dz; if (dd < best) best = dd; }
                    dist[r] = (float)Math.Sqrt(best);
                    // inside the finger: below its surface along the push
                    float tx = 0, ty = 0, tz = 0; dist[r] = InsideOrNot(w, rx, ry, rz) ? -dist[r] : dist[r]; nearest = Math.Min(nearest, dist[r]);
                }
                if (nearest > 0) continue; ++touching; // the finger reaches into the unpressed skin
                double far = 0; int fc = 0; double[] s1 = new double[edges.Length]; int[] c1 = new int[edges.Length];
                for (int r = 0; r < n; ++r)
                {
                    float e = Math.Max(0, dist[r]) * 1000; if (dist[r] < -.02f) continue;
                    if (e >= 30 && e < 45) { far += d[r]; ++fc; continue; }
                    for (int b = 0; b + 1 < edges.Length; ++b) if (e >= edges[b] && e < edges[b + 1]) { s1[b] += d[r]; ++c1[b]; break; }
                }
                if (fc == 0) continue; far /= fc;
                for (int b = 0; b < edges.Length; ++b) if (c1[b] > 0) { sum[b] += s1[b] / c1[b] - far; ++cnt[b]; }
            }
            string line = string.Format("   {0,5:F0} | {1,2} | inside >1mm {2,4} rows, deepest {3,5:F1} mm |", at * 1000, touching, insideRows, -deepest * 1000);
            for (int b = 0; b + 2 < edges.Length; ++b) line += string.Format(" {0,5:F1}", cnt[b] > 0 ? sum[b] / cnt[b] * 1000 : double.NaN);
            Console.WriteLine(line);
        }
        return 0;
    }
}
