using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using StudioSoftBody;

// The skirt as cloth over a copied dance (softbody-video/skirt2, butt/skirt_pack.py). Skirt.exe pack.bin [out.f32] [setting=value ...]
// What it looks like: skin through the cloth, how far off the skin, stretch, folds and jolts.
sealed class Look
{
    readonly int n; readonly int[] t, skin; readonly float[] normal; int frames, bad, fold60, fold100; double through, most, off, close, count, stretch, over, worst, jolt, jolts, far; float[] a, b; readonly System.Collections.Generic.Dictionary<long, int> pair = new System.Collections.Generic.Dictionary<long, int>(); System.Text.StringBuilder where = new System.Text.StringBuilder();
    internal Look(int points, int[] tri, int full, int[] drawn) { n = points; t = tri; skin = drawn; normal = new float[full * 3]; }
    internal void Move(float[] x, float[] cut, bool[] held)
    {   // as seen from the hips' cut
        float[] c = new float[n * 3]; for (int i = 0; i < c.Length; i++) c[i] = x[i] - cut[i]; if (a != null) for (int i = 0; i < n; i++) if (!held[i]) { double d = 0; for (int k = 0; k < 3; k++) { double e = c[i * 3 + k] - 2 * b[i * 3 + k] + a[i * 3 + k]; d += e * e; } d = Math.Sqrt(d) * 1000; jolt += d; jolts++; far = Math.Max(far, d); } a = b; b = c;
    }
    internal void At(float[] x, float[] p, bool[] held, float[] rest, int k)
    {
        frames++; Array.Clear(normal, 0, normal.Length); float[] f = new float[t.Length]; int here = 0; double deep = 0; int spot = 0;
        for (int i = 0; i < skin.Length; i += 3) { int q = skin[i] * 3, e = skin[i + 1] * 3, w = skin[i + 2] * 3; float ux = p[e] - p[q], uy = p[e + 1] - p[q + 1], uz = p[e + 2] - p[q + 2], vx = p[w] - p[q], vy = p[w + 1] - p[q + 1], vz = p[w + 2] - p[q + 2]; float cx = uy * vz - uz * vy, cy = uz * vx - ux * vz, cz = ux * vy - uy * vx; foreach (int g in new int[] { q, e, w }) { normal[g] += cx; normal[g + 1] += cy; normal[g + 2] += cz; } }
        for (int i = 0; i < t.Length; i += 3) { int q = t[i] * 3, e = t[i + 1] * 3, w = t[i + 2] * 3; float ux = x[e] - x[q], uy = x[e + 1] - x[q + 1], uz = x[e + 2] - x[q + 2], vx = x[w] - x[q], vy = x[w + 1] - x[q + 1], vz = x[w + 2] - x[q + 2]; f[i] = uy * vz - uz * vy; f[i + 1] = uz * vx - ux * vz; f[i + 2] = ux * vy - uy * vx; }
        for (int v = 0; v < p.Length; v += 3)
        {
            double l = Math.Sqrt(normal[v] * normal[v] + normal[v + 1] * normal[v + 1] + normal[v + 2] * normal[v + 2]); if (l < 1e-12) continue; float nx = (float)(normal[v] / l), ny = (float)(normal[v + 1] / l), nz = (float)(normal[v + 2] / l), best = .04f; bool hit = false;
            for (int i = 0; i < t.Length; i += 3)
            {   // cloth behind the skin, facing the way it does
                int q = t[i] * 3; float ax = x[q] - p[v], ay = x[q + 1] - p[v + 1], az = x[q + 2] - p[v + 2]; if (ax * ax + ay * ay + az * az > .0081f) continue; float cos = f[i] * nx + f[i + 1] * ny + f[i + 2] * nz; if (cos <= 0f) continue; float d = -(ax * f[i] + ay * f[i + 1] + az * f[i + 2]) / cos; if (d <= 0f || d >= best) continue;
                int e = t[i + 1] * 3, w = t[i + 2] * 3; float hx = p[v] - nx * d, hy = p[v + 1] - ny * d, hz = p[v + 2] - nz * d; if (Side(x, q, e, hx, hy, hz, f, i) < 0f || Side(x, e, w, hx, hy, hz, f, i) < 0f || Side(x, w, q, hx, hy, hz, f, i) < 0f) continue; best = d; hit = true;
            }
            if (hit && best > 3e-4f) { here++; if (best > deep) { deep = best; spot = v / 3; } }
        }
        through += here; if (here > 0) { bad++; if (deep * 1000 > 1.5) where.AppendFormat(" {0}:{1}/{2:F1}mm", k, here, deep * 1000); } most = Math.Max(most, deep * 1000);
        for (int i = 0; i < n; i++) if (!held[i]) { float best = 1f; for (int v = 0; v < p.Length; v += 3) { float dx = p[v] - x[i * 3], dy = p[v + 1] - x[i * 3 + 1], dz = p[v + 2] - x[i * 3 + 2], d = dx * dx + dy * dy + dz * dz; if (d < best) best = d; } best = (float)Math.Sqrt(best) * 1000; off += best; count++; if (best < 5f) close++; }
        pair.Clear(); for (int i = 0; i < t.Length; i += 3) for (int e = 0; e < 3; e++)
        {
            int q = t[i + e], w = t[i + (e + 1) % 3]; if (held[q] && held[w]) continue; long key = q < w ? ((long)q << 32) | (uint)w : ((long)w << 32) | (uint)q; int o; if (!pair.TryGetValue(key, out o)) { pair.Add(key, i); double r0 = Len(rest, q, w); if (r0 > .008) { double s = Len(x, q, w) / r0; stretch++; if (s > 1.1) over++; worst = Math.Max(worst, s); } continue; }
            double la = f[i] * f[i] + f[i + 1] * f[i + 1] + f[i + 2] * f[i + 2], lb = f[o] * f[o] + f[o + 1] * f[o + 1] + f[o + 2] * f[o + 2]; if (la < 6e-9 || lb < 6e-9) continue; double c = (f[i] * f[o] + f[i + 1] * f[o + 1] + f[i + 2] * f[o + 2]) / Math.Sqrt(la * lb); if (c < .5) fold60++; if (c < -.174) fold100++;
        }
    }
    static float Side(float[] x, int a, int b, float hx, float hy, float hz, float[] f, int i) { float ex = x[b] - x[a], ey = x[b + 1] - x[a + 1], ez = x[b + 2] - x[a + 2], px = hx - x[a], py = hy - x[a + 1], pz = hz - x[a + 2]; return (ey * pz - ez * py) * f[i] + (ez * px - ex * pz) * f[i + 1] + (ex * py - ey * px) * f[i + 2]; }
    static double Len(float[] x, int a, int b) { double dx = x[a * 3] - x[b * 3], dy = x[a * 3 + 1] - x[b * 3 + 1], dz = x[a * 3 + 2] - x[b * 3 + 2]; return Math.Sqrt(dx * dx + dy * dy + dz * dz); }
    internal void Say() { Console.WriteLine("skin through {0:F2} points a frame, in {1} of {2} frames, deepest {3:F1} mm | off the skin {4:F0} mm, on it {5:F0}% | stretched over 10%: {6:F1}%, most {7:F2} | folds >60: {8:F0} >100: {9:F1} | jolts mean {10:F1} most {11:F0} mm |{12}", through / frames, bad, frames, most, off / count, 100 * close / count, 100 * over / stretch, worst, (double)fold60 / frames, (double)fold100 / frames, jolt / jolts, far, where.Length > 200 ? where.ToString(0, 200) : where.ToString()); }
}
static class SkirtHarness
{
    static float[] F(BinaryReader r, int n) { byte[] b = r.ReadBytes(n * 4); float[] f = new float[n]; Buffer.BlockCopy(b, 0, f, 0, b.Length); return f; }
    static int[] I(BinaryReader r, int n) { byte[] b = r.ReadBytes(n * 4); int[] f = new int[n]; Buffer.BlockCopy(b, 0, f, 0, b.Length); return f; }
    static string Parts(C2SkirtCloth c, int frames) { string s = ""; string[] n = { "start", "fall", "touch", "find", "clear" }; for (int i = 0; i < 5; i++) s += n[i] + " " + (c.Part[i] * 1000.0 / Stopwatch.Frequency / frames).ToString("F3") + "  "; return s; }
    static float[] Shift(float[] p, float x, float y, float z, bool over) { float[] q = (float[])p.Clone(); for (int k = 0; k < q.Length; k += 3) { if (over) { q[k + 1] = 2f - q[k + 1]; q[k + 2] = -q[k + 2]; } q[k] += x; q[k + 1] += y; q[k + 2] += z; } return q; }
    static double Off(float[] a, float[] b) { double s = 0; for (int k = 0; k < a.Length; k++) s = Math.Max(s, Math.Abs(a[k] - b[k])); return s * 1000; }
    // Standing still, put elsewhere in one frame, turned over in one frame.
    static void More(C2SkirtCloth c, float[] now, float[] cut)
    {
        float[] all = new float[now.Length];
        int rest = -1; for (int k = 0; k < 600; k++) { c.Frame(now, cut, .0238f); c.Shown(now, all, null, null); if (rest < 0 && c.Moved() < 1.5e-4f) rest = k; } float[] x = (float[])c.X.Clone(), skin = (float[])c.Skin.Clone(); c.Frame(now, cut, .0238f);
        Console.WriteLine("standing still: moves under 0.15 mm a frame after {0} frames, after 600 {1:F3} mm, last frame moved {2:F4} mm", rest, c.Moved() * 1000, Off(x, c.X));
        Array.Copy(Shift(skin, 3f, 0f, 1f, false), c.Skin, skin.Length); c.Frame(Shift(now, 3f, 0f, 1f, false), Shift(cut, 3f, 0f, 1f, false), .0238f); Console.WriteLine("put 3 m away in one frame: off by {0:F1} mm, {1:F1} mm", Off(Shift(x, 3f, 0f, 1f, false), c.X), c.Moved() * 1000);
        float[] n2 = Shift(now, 0f, 0f, 0f, true), c2 = Shift(cut, 0f, 0f, 0f, true); Array.Copy(Shift(skin, 0f, 0f, 0f, true), c.Skin, skin.Length); int back = -1; Console.Write("upside down, mm a frame: "); for (int k = 0; k < 480; k++) { c.Frame(n2, c2, .0238f); c.Shown(n2, all, null, null); if (k % 80 == 79) Console.Write("{0:F2} ", c.Moved() * 1000); if (back < 0 && c.Moved() < 1.5e-4f) back = k; }  Console.WriteLine("turned over in one frame: at rest after {0} frames, {1:F0} mm from its cut at most", back, Largest(c, c2));
    }
    static C2FastSdf Rod(float half, float rad)
    {
        const int N = 32, M = 12; float[] v = new float[(N * (M + 1) + 2) * 3]; int[] t = new int[N * M * 6 + N * 6]; int q = 0; for (int j = 0; j <= M; j++) for (int i = 0; i < N; i++) { double w = i * 2 * Math.PI / N; int o = (j * N + i) * 3; v[o] = -half + 2 * half * j / M; v[o + 1] = rad * (float)Math.Cos(w); v[o + 2] = rad * (float)Math.Sin(w); }
        int e0 = N * (M + 1), e1 = e0 + 1; v[e0 * 3] = -half; v[e1 * 3] = half; for (int j = 0; j < M; j++) for (int i = 0; i < N; i++) { int a = j * N + i, b = j * N + (i + 1) % N; t[q++] = a; t[q++] = b; t[q++] = a + N; t[q++] = b; t[q++] = b + N; t[q++] = a + N; } for (int i = 0; i < N; i++) { int b = (i + 1) % N; t[q++] = e0; t[q++] = b; t[q++] = i; t[q++] = e1; t[q++] = M * N + i; t[q++] = M * N + b; } return C2FastSdf.Build(v, t);
    }
    static void Take(C2SkirtCloth c, C2FastColliders s) { c.Gather = delegate(float far) { c.Others.Take(s); }; c.Meet(); }
    // An arm (or a finger) goes at the skirt from each side and from below, stays pressed on it, and leaves.
    static void Hand(C2SkirtCloth c, float[] now, float[] cut, float[] body, bool[] h, float[] rest, Func<Look> look)
    {
        float[] all = new float[now.Length]; for (int k = 0; k < 200; k++) c.Frame(now, cut, .0238f); float[] x = c.X, still = (float[])x.Clone(), old = (float[])x.Clone(); float[] lo = { 9e9f, 9e9f, 9e9f }, hi = { -9e9f, -9e9f, -9e9f };
        for (int i = 0; i < x.Length; i++) if (!c.Held[i / 3]) { lo[i % 3] = Math.Min(lo[i % 3], x[i]); hi[i % 3] = Math.Max(hi[i % 3], x[i]); } float mx = (lo[0] + hi[0]) / 2, my = (lo[1] + hi[1]) / 2, mz = (lo[2] + hi[2]) / 2;
        string[] names = { "from +x", "from -x", "from +z", "from -z", "from below", "finger from +z", "finger from below", "quick from +z", "item from +z", "item from below" }; C2FastSdf rod = Rod(.15f, .035f);
        for (int t = 0; t < names.Length; t++)
        {
            bool finger = names[t].StartsWith("finger"), item = names[t].StartsWith("item"), low = names[t].EndsWith("below"), quick = names[t].StartsWith("quick"); float rad = finger ? .008f : .035f, half = finger ? .03f : .15f; float[] pose0 = null; int go = quick ? 4 : 30; c.Reset(now, cut); for (int k = 0; k < 150; k++) c.Frame(now, cut, .0238f); Array.Copy(x, still, x.Length);
            C2FastColliders s = new C2FastColliders(); Look l = look(); double deep = 0, trem = 0, ms = 0; int inside = 0, frames = go * 2 + 60, near = 0; Stopwatch sw = new Stopwatch(); double push = 0, free = 0;
            for (int k = 0; k < frames; k++)
            {
                float w = k < go ? (k + 1f) / go : k < go + 60 ? 1f : 1f - (k - go - 59f) / go, px = mx, py = my - .03f, pz = mz, ax = 0, ay = 0, az = 0; float far = .35f - w * .35f, wide = t == 0 || t == 1 ? hi[0] - mx : hi[2] - mz; wide -= finger ? .06f : .02f;
                if (low) { py = lo[1] - .12f + .2f * w; pz = hi[2] - .06f; ax = half; } else if (t < 2) { px = mx + (t == 0 ? 1 : -1) * (wide + far); az = half; } else { pz = mz + (names[t].EndsWith("+z") ? 1 : -1) * (wide + far); if (finger) ay = half; else ax = half; }
                s.Clear(); if (!item) s.AddCapsule(px - ax, py - ay, pz - az, px + ax, py + ay, pz + az, rad); else { float q = .3f, co = (float)Math.Cos(q), si = (float)Math.Sin(q); float[] turn = { co, 0, si, 0, 1, 0, -si, 0, co }; s.AddSdf(rod, turn, px, py, pz, pose0); pose0 = new float[12]; Array.Copy(s.SdfPose, pose0, 12); ax = half * co; ay = 0; az = -half * si; } Array.Copy(x, old, x.Length); sw.Reset(); sw.Start(); Take(c, s); c.Frame(now, cut, .033f); c.Shown(now, all, null, null); ms += sw.Elapsed.TotalMilliseconds; near = Math.Max(near, c.Others.Near);
                for (int i = 0; i < x.Length; i += 3)
                {
                    if (c.Held[i / 3]) continue; float dx = x[i] - px, dy = x[i + 1] - py, dz = x[i + 2] - pz, u = (dx * ax + dy * ay + dz * az) / (half * half); u = Math.Max(-1f, Math.Min(1f, u)); dx -= ax * u; dy -= ay * u; dz -= az * u; double d = rad - Math.Sqrt(dx * dx + dy * dy + dz * dz); if (d > 0) { inside++; deep = Math.Max(deep, d); }
                    dx = x[i] - old[i]; dy = x[i + 1] - old[i + 1]; dz = x[i + 2] - old[i + 2]; d = Math.Sqrt(dx * dx + dy * dy + dz * dz); if (k >= go + 30 && k < go + 60) trem = Math.Max(trem, d); if (k == go + 59) { dx = x[i] - still[i]; dy = x[i + 1] - still[i + 1]; dz = x[i + 2] - still[i + 2]; push = Math.Max(push, Math.Sqrt(dx * dx + dy * dy + dz * dz)); }
                }
                l.Move(all, cut, h); if (k % 6 == 0) l.At(all, body, h, rest, k);
            }
            for (int k = 0; k < 60; k++) c.Frame(now, cut, .033f); for (int i = 0; i < x.Length; i += 3) free = Math.Max(free, Math.Abs(x[i] - still[i]) + Math.Abs(x[i + 1] - still[i + 1]) + Math.Abs(x[i + 2] - still[i + 2]));
            Console.Write("HAND {0}: pushes the cloth {1:F0} mm, points in it {2:F1} a frame, deepest {3:F1} mm; pressed and still it moves {4:F2} mm a frame at most; after it left {5:F0} mm from before; {6:F2} ms, {7} pairs; ", names[t], push * 1000, inside / (double)frames, deep * 1000, trem * 1000, free * 1000, ms / frames, near); l.Say();
        }
    }
    static double Largest(C2SkirtCloth c, float[] cut) { double m = 0; for (int i = 0; i < c.Seed.Length; i++) { double d = 0; for (int k = 0; k < 3; k++) { double e = c.X[i * 3 + k] - cut[c.Seed[i] * 3 + k]; d += e * e; } m = Math.Max(m, d); } return Math.Sqrt(m) * 1000; }
    // The state a skirt had in the game: every simulated point from the nearest one there of its own layer, moved on by what is between them in the cut.
    static void From(string path, C2SkirtCloth c, float[] cut, int[] layer)
    {
        using (BinaryReader r = new BinaryReader(File.OpenRead(path)))
        {
            int n = r.ReadInt32(); int[] at = new int[n]; float[] p = new float[n * 6]; for (int i = 0; i < n; i++) { at[i] = r.ReadInt32(); for (int e = 0; e < 6; e++) p[i * 6 + e] = r.ReadSingle(); } int same = 0;
            for (int i = 0; i < c.Seed.Length; i++)
            {
                int k = c.Seed[i] * 3, best = -1; float least = 9f;
                for (int j = 0; j < n; j++) { if (layer != null && layer[at[j]] != layer[c.Seed[i]]) continue; float x = p[j * 6] - cut[k], y = p[j * 6 + 1] - cut[k + 1], z = p[j * 6 + 2] - cut[k + 2], l = x * x + y * y + z * z; if (l < least) { least = l; best = j; } }
                if (least < 1e-8f) same++; for (int e = 0; e < 3; e++) c.X[i * 3 + e] = p[best * 6 + 3 + e] + cut[k + e] - p[best * 6 + e];
            }
            Console.WriteLine("started from the game: {0} of {1} points are the same", same, c.Seed.Length);
        }
    }
    static float[] All(string file, int count) { using (BinaryReader u = new BinaryReader(File.OpenRead(file))) return F(u, count); }
    static int Main(string[] a)
    {
        bool paused = false; float slid = 0; int resumed = -1; float[] cutWas = null, pausedX = null;
        CultureInfo ci = CultureInfo.InvariantCulture; string to = null, top = null, start = null; bool puton = false, asis = false, jump = false, more = false, hand = false, hold = false, evenly = false, frozen = false; float[] now0 = null, cut0 = null, skin0 = null; System.Text.StringBuilder held1 = new System.Text.StringBuilder(); float[] lastBody = null, lastNow = null, lastCut = null; float small = 9f, big = 0f;
        for (int i = 1; i < a.Length; i++)
        {
            if (a[i] == "pause") { paused = true; continue; } if (a[i] == "more") { more = true; continue; } if (a[i] == "hand") { hand = true; continue; } if (a[i] == "evenly") { evenly = true; continue; } if (a[i] == "frozen") { frozen = true; continue; } if (a[i] == "hold") { hold = true; continue; } if (a[i] == "puton") { puton = true; continue; } if (a[i] == "asis") { asis = true; continue; } if (a[i] == "jump") { jump = true; continue; } if (a[i].StartsWith("start=")) { start = a[i].Substring(6); continue; } if (a[i].StartsWith("top=")) { top = a[i].Substring(4); continue; } string[] kv = a[i].Split('='); if (kv.Length != 2) { to = a[i]; continue; }
            FieldInfo f = null; foreach (Type y in new Type[] { typeof(C2SkirtCloth), typeof(C2SkirtRide), typeof(C2SkirtTouch), typeof(C2SkirtLayers) }) if (f == null) f = y.GetField(kv[0], BindingFlags.Static | BindingFlags.NonPublic); if (f == null) throw new Exception("no setting " + kv[0]); f.SetValue(null, f.FieldType == typeof(int) ? (object)int.Parse(kv[1]) : float.Parse(kv[1], ci));
        }
        using (BinaryReader r = new BinaryReader(File.OpenRead(a[0])))
        {
            int K = r.ReadInt32(), n = r.ReadInt32(), nt = r.ReadInt32(), m = r.ReadInt32(), mt = r.ReadInt32(), full = r.ReadInt32();
            int[] tri = I(r, nt * 3), held = I(r, n), skin = I(r, mt * 3); float[] times = F(r, K), rest = F(r, n * 3); int[] drawn = I(r, r.ReadInt32() * 3); Look look = new Look(n, tri, full, drawn); bool[] h = new bool[n]; for (int i = 0; i < n; i++) h[i] = held[i] != 0;
            Stopwatch made = Stopwatch.StartNew(); C2SkirtLayers.Split(rest, tri); double split0 = made.Elapsed.TotalMilliseconds;
            C2SkirtCloth c = new C2SkirtCloth(rest, null, null, tri, h, m, skin); Console.WriteLine("cloth made in {0:F0} ms, of that telling the layers apart {1:F0}", made.Elapsed.TotalMilliseconds - split0, split0); FileStream o = to == null ? null : File.Create(to); Stopwatch sw = new Stopwatch(); float mostLeap = 0f; string onAt = ""; int again = 0; double worst = 0, sum = 0; int frames = 0; long hash = 17; double hit = 0; float[] all = new float[n * 3]; Console.WriteLine("simulated points {0}, edges and bends {1}", c.Seed.Length, c.Links); int[] split = C2SkirtLayers.Split(rest, tri); if (split != null) { var had = new System.Collections.Generic.SortedDictionary<int, int>(); foreach (int l in split) { int q; had.TryGetValue(l, out q); had[l] = q + 1; } Console.Write("layers"); foreach (var l in had) Console.Write(" {0}:{1}", l.Key, l.Value); Console.WriteLine(", pairs {0} cloth, {1} drawn", c.Pairs[0], c.Pairs[1]); }
            BinaryReader r2 = top == null ? null : new BinaryReader(File.OpenRead(top)); int n2 = 0; bool[] h2 = null; int[] tri2 = null; float[] rest2 = null, all2 = null; C2SkirtRide c2 = null; float[] hang2 = null; Look look2 = null; FileStream o2 = null; double sum2 = 0;
            if (r2 != null) { n2 = r2.ReadInt32(); int f2 = r2.ReadInt32(); tri2 = I(r2, f2 * 3); float[] hangs = F(r2, n2); h2 = new bool[n2]; for (int i = 0; i < n2; i++) h2[i] = hangs[i] < .5f; rest2 = F(r2, n2 * 3); all2 = new float[n2 * 3]; hang2 = hangs; look2 = new Look(n2, tri2, n, tri); if (to != null) o2 = File.Create(to.Replace("out.", "out_top.")); Console.WriteLine("second layer: {0} points ride", n2); }
            float[] legs = null, waist = null, stand = null; string from1 = Path.GetDirectoryName(a[0]); if (File.Exists(Path.Combine(from1, "legs.f32"))) { legs = All(Path.Combine(from1, "legs.f32"), K * 18); waist = All(Path.Combine(from1, "waist.f32"), K * 12); stand = All(Path.Combine(from1, "stand.f32"), m * 3); }
            float[] was1 = c.X, was2 = c.X; double[] shake = null; double shaken = 0;
            for (int k = 0; k < K; k++)
            {
                float[] now = F(r, n * 3), cut = F(r, n * 3), hers = F(r, m * 3); if (frozen) { if (k == 0) { now0 = now; cut0 = cut; skin0 = hers; } now = now0; cut = cut0; hers = skin0; } if (evenly) times[k] = k * .033f; Array.Copy(hers, c.Skin, m * 3); if (legs != null) { int k0 = frozen ? 0 : k; c.Legs = new float[18]; Array.Copy(legs, k0 * 18, c.Legs, 0, 18); c.Stand = delegate(float[] to1) { int w = k0 * 12; for (int i = 0; i < to1.Length; i += 3) for (int e = 0; e < 3; e++) to1[i + e] = waist[w + e * 4] * stand[i] + waist[w + e * 4 + 1] * stand[i + 1] + waist[w + e * 4 + 2] * stand[i + 2] + waist[w + e * 4 + 3]; }; } float[] body = F(r, full * 3); lastBody = body; lastNow = now; lastCut = cut; float size = c.Size(cut); small = Math.Min(small, size); big = Math.Max(big, size);
                if (k == 0) { if (asis) c.Reset(cut, cut); else if (!puton && !jump) c.Reset(now, cut); else { float[] up; using (BinaryReader u = new BinaryReader(File.OpenRead(Path.Combine(Path.GetDirectoryName(a[0]), "upright.bin")))) up = F(u, m * 3); c.Stand = delegate(float[] to1) { Array.Copy(up, to1, to1.Length); }; if (jump) { Array.Copy(up, c.Skin, m * 3); c.Reset(cut, cut); for (int w = 0; w < 60; w++) c.Frame(now, cut, .03f); Array.Copy(hers, c.Skin, m * 3); } Stopwatch on = Stopwatch.StartNew(); if (jump) c.Frame(now, cut, .03f); else c.PutOn(now, cut); Console.WriteLine("put on in {0:F0} ms, leapt {1:F3}", on.Elapsed.TotalMilliseconds, c.Leapt); } if (start != null) From(start, c, cut, C2SkirtLayers.Split(rest, tri)); for (int w = 0; w < 90; w++) { c.Frame(now, cut, .02f); c.Shown(now, all, null, null); } }
                else if (paused && k >= K / 3 && k < K / 2)
                {   // Inspection's pause: it hangs as it did and goes along with the hips
                    float[] hung = new float[c.X.Length]; for (int i = 0; i < hung.Length; i++) hung[i] = c.X[i] - cutWas[c.Seed[i / 3] * 3 + i % 3]; c.Carry(now, cut); c.Shown(now, all, null, null);
                    for (int i = 0; i < hung.Length; i++) if (!c.Held[i / 3]) slid = Math.Max(slid, Math.Abs(c.X[i] - cut[c.Seed[i / 3] * 3 + i % 3] - hung[i])); else slid = Math.Max(slid, Math.Abs(c.X[i] - now[c.Seed[i / 3] * 3 + i % 3])); pausedX = (float[])c.X.Clone();
                }
                else { if (pausedX != null) { Console.WriteLine("PAUSED for {0} frames: slid on her {1:F4} mm", K / 2 - K / 3, slid * 1000); pausedX = null; resumed = k; } sw.Reset(); sw.Start(); c.Frame(now, cut, Math.Min(.1f, times[k] - times[k - 1])); if (resumed == k) { float jump1 = 0; for (int i = 0; i < c.V.Length; i++) jump1 = Math.Max(jump1, Math.Abs(c.V[i])); Console.WriteLine("going on: fastest point {0:F2} m/s", jump1); } c.Shown(now, all, null, null); double ms = sw.Elapsed.TotalMilliseconds; mostLeap = Math.Max(mostLeap, c.Leapt); if (c.Rehung != again) { again = c.Rehung; onAt += string.Format("{0} ({1:F0} ms) ", k, ms); } if (k > 5) { sum += ms; frames++; worst = Math.Max(worst, ms); } }
                cutWas = cut; if (k == K / 3) { shake = new double[c.X.Length / 3]; } if (shake != null) for (int i = 0; i < shake.Length; i++) { double d = 0; for (int e = 0; e < 3; e++) { double y = c.X[i * 3 + e] - 2 * was1[i * 3 + e] + was2[i * 3 + e]; d += y * y; } d = Math.Sqrt(d) * 1000; shake[i] += d; shaken = Math.Max(shaken, d); } was2 = was1; was1 = (float[])c.X.Clone();
                hit += c.Contacts; foreach (float x in c.X) hash = hash * 31 + BitConverter.ToInt32(BitConverter.GetBytes(x), 0);
                c.Shown(now, all, null, null);
                if (r2 != null)
                {
                    float[] nowT = F(r2, n2 * 3), cutT = F(r2, n2 * 3); if (c2 == null) { Stopwatch mk = Stopwatch.StartNew(); c2 = new C2SkirtRide(c, cut, tri, cutT, tri2, hang2); Console.WriteLine("riding made in {0:F1} ms", mk.Elapsed.TotalMilliseconds); } Array.Copy(cutT, all2, all2.Length); sw.Reset(); sw.Start(); c2.Place(all, all2, null, null); sum2 += sw.Elapsed.TotalMilliseconds;
                    look2.Move(all2, cutT, h2); if (k % 6 == 0 && k > 0) look2.At(all2, all, h2, rest2, k); if (o2 != null) { byte[] b = new byte[n2 * 12]; Buffer.BlockCopy(all2, 0, b, 0, b.Length); o2.Write(b, 0, b.Length); }
                }
                if (hold && k % 24 == 12) { for (int w = 0; w < 160; w++) { c.Frame(now, cut, .0238f); c.Shown(now, all, null, null); } held1.AppendFormat(" {0}:{1:F2}", k, c.Moved() * 1000); }
                look.Move(all, cut, h); if (k % 6 == 0 && k > 0) look.At(all, body, h, rest, k);
                if (o != null) { byte[] b = new byte[n * 12]; Buffer.BlockCopy(all, 0, b, 0, b.Length); o.Write(b, 0, b.Length); }
            }
            if (hold) Console.WriteLine("held still for 160 frames, mm a frame then, skirt:{0}", held1);
            { int[] id = new int[shake.Length]; double all1 = 0; for (int i = 0; i < id.Length; i++) { id[i] = i; shake[i] /= K - K / 3; all1 += shake[i]; } Array.Sort(shake, id); string l = ""; for (int i = 1; i < 9; i++) l += " " + id[id.Length - i] + ":" + shake[id.Length - i].ToString("F2"); Console.WriteLine("shake, change of its step a frame: mean {0:F3} mm, most {1:F2}; points{2}", all1 / id.Length, shaken, l); }
            if (o != null) o.Close(); look.Say(); if (look2 != null) { if (o2 != null) o2.Close(); Console.Write("SECOND LAYER over the skirt, {0:F2} ms a frame: ", sum2 / (K - 1)); look2.Say(); } if (more) Console.WriteLine("size of its cut over the dance {0:F4} to {1:F4}", small, big); if (more) More(c, lastNow, lastCut); if (hand) Hand(c, lastNow, lastCut, lastBody, h, rest, delegate { return new Look(n, tri, full, drawn); }); Console.WriteLine("put on again {0} times: {1}", c.Rehung, onAt); Console.WriteLine("legs went at most {0:F3} m a frame against the hips", mostLeap); Console.WriteLine("parts ms: " + Parts(c, frames + 6) + "\nframe mean {0:F2} ms, worst {1:F2}; contacts a step {2:F0}; result {3:x8}", sum / frames, worst, hit / K, (uint)hash);
        }
        return 0;
    }
}
