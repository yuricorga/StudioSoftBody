using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using StudioSoftBody;

// A skirt over a copied scene (softbody-video/<scene>/pack.bin) with a floor, boxes and walls that weren't there. Ground.exe <scene> [out.f32]
// floor=y | tiles=size | box=x0,y0,z0,x1,y1,z1 | wall=z (faces +z) | appear=frame | up=speed (the floor rises, m/s) | tilt=slope (up towards +z) | none | Setting=value
static class GroundHarness
{
    static float[] F(BinaryReader r, int n) { byte[] b = r.ReadBytes(n * 4); float[] f = new float[n]; Buffer.BlockCopy(b, 0, f, 0, b.Length); return f; }
    static int[] I(BinaryReader r, int n) { byte[] b = r.ReadBytes(n * 4); int[] f = new int[n]; Buffer.BlockCopy(b, 0, f, 0, b.Length); return f; }
    static float[] All(string p) { byte[] b = File.ReadAllBytes(p); float[] f = new float[b.Length / 4]; Buffer.BlockCopy(b, 0, f, 0, b.Length); return f; }
    static void Quad(C2FastColliders c, float[] a, float[] b, float[] d, float[] e)
    { int i = c.AddVertex(a[0], a[1], a[2]), j = c.AddVertex(b[0], b[1], b[2]), k = c.AddVertex(d[0], d[1], d[2]), l = c.AddVertex(e[0], e[1], e[2]); c.AddTriangle(i, j, k); c.AddTriangle(i, k, l); }
    static float[] P(float x, float y, float z) { return new float[] { x, y, z }; }
    static void Box(C2FastColliders c, float[] b)
    {
        float x0 = b[0], y0 = b[1], z0 = b[2], x1 = b[3], y1 = b[4], z1 = b[5];
        Quad(c, P(x0, y1, z0), P(x0, y1, z1), P(x1, y1, z1), P(x1, y1, z0)); Quad(c, P(x0, y0, z0), P(x1, y0, z0), P(x1, y0, z1), P(x0, y0, z1));
        Quad(c, P(x0, y0, z1), P(x1, y0, z1), P(x1, y1, z1), P(x0, y1, z1)); Quad(c, P(x0, y0, z0), P(x0, y1, z0), P(x1, y1, z0), P(x1, y0, z0));
        Quad(c, P(x1, y0, z0), P(x1, y1, z0), P(x1, y1, z1), P(x1, y0, z1)); Quad(c, P(x0, y0, z0), P(x0, y0, z1), P(x0, y1, z1), P(x0, y1, z0));
    }
    static float[] Mix(float[] a, float[] b, float t) { float[] c = new float[a.Length]; for (int i = 0; i < c.Length; i++) c[i] = a[i] + (b[i] - a[i]) * t; return c; }
    static int Main(string[] a)
    {
        CultureInfo ci = CultureInfo.InvariantCulture; string outTo = null; float floor = float.NaN, tiles = 0f, wall = float.NaN, up = 0f, tilt = 0f; int appear = -1; List<float[]> boxes = new List<float[]>();
        for (int i = 1; i < a.Length; i++)
        {
            string[] kv = a[i].Split('='); if (kv.Length == 1) { if (a[i] != "none") outTo = a[i]; continue; } float v; float.TryParse(kv[1], NumberStyles.Float, ci, out v);
            if (kv[0] == "floor") floor = v; else if (kv[0] == "tiles") tiles = v; else if (kv[0] == "wall") wall = v; else if (kv[0] == "up") up = v; else if (kv[0] == "tilt") tilt = v; else if (kv[0] == "appear") appear = (int)v; else if (kv[0] == "box") { string[] s = kv[1].Split(','); float[] b = new float[6]; for (int k = 0; k < 6; k++) b[k] = float.Parse(s[k], ci); boxes.Add(b); }
            else { FieldInfo f = null; foreach (Type y in new Type[] { typeof(C2SkirtCloth), typeof(C2SkirtTouch), typeof(C2SkirtGround) }) if (f == null) f = y.GetField(kv[0], BindingFlags.Static | BindingFlags.NonPublic); f.SetValue(null, Convert.ChangeType(v, f.FieldType)); }
        }
        string d = a[0]; int K, n, m; int[] tri, held, skin; float[] times, rest; List<float[]> nows = new List<float[]>(), cuts = new List<float[]>(), skins = new List<float[]>();
        using (BinaryReader r = new BinaryReader(File.OpenRead(Path.Combine(d, "pack.bin"))))
        {
            K = r.ReadInt32(); n = r.ReadInt32(); int nt = r.ReadInt32(); m = r.ReadInt32(); int mt = r.ReadInt32(), full = r.ReadInt32(); tri = I(r, nt * 3); held = I(r, n); skin = I(r, mt * 3); times = F(r, K); rest = F(r, n * 3); I(r, r.ReadInt32() * 3);
            for (int k = 0; k < K; k++) { nows.Add(F(r, n * 3)); cuts.Add(F(r, n * 3)); skins.Add(F(r, m * 3)); F(r, full * 3); }
        }
        float[] legs = All(Path.Combine(d, "legs.f32")), waist = All(Path.Combine(d, "waist.f32")), stand = All(Path.Combine(d, "stand.f32")); bool[] h = new bool[n]; for (int i = 0; i < n; i++) h[i] = held[i] != 0;
        C2SkirtCloth c = new C2SkirtCloth(rest, null, null, tri, h, m, skin); C2FastColliders g = new C2FastColliders { Cell = .06f }; float[] all = new float[n * 3], waistNow = null; float rise = 0f; int frame = 0;
        c.Stand = delegate(float[] to) { float[] w = waistNow; for (int i = 0; i < to.Length; i += 3) for (int e = 0; e < 3; e++) to[i + e] = w[e * 4] * stand[i] + w[e * 4 + 1] * stand[i + 1] + w[e * 4 + 2] * stand[i + 2] + w[e * 4 + 3]; };
        Stopwatch look = new Stopwatch(); Action<float> gather = delegate(float pad)
        {
            bool timed = look.IsRunning; look.Stop(); g.Clear(); float[] lo = P(9e9f, 9e9f, 9e9f), hi = P(-9e9f, -9e9f, -9e9f); for (int k = 0; k < c.X.Length; k++) { lo[k % 3] = Math.Min(lo[k % 3], c.X[k] - pad); hi[k % 3] = Math.Max(hi[k % 3], c.X[k] + pad); } c.Others.Take(g); if (frame < appear) { if (timed) look.Start(); return; }
            C2FastColliders q = new C2FastColliders(); float y = floor + rise;
            if (!float.IsNaN(floor)) { if (tiles == 0f) Quad(q, P(-20f, y - 20f * tilt, -20f), P(-20f, y + 20f * tilt, 20f), P(20f, y + 20f * tilt, 20f), P(20f, y - 20f * tilt, -20f)); else for (float x = -1.5f; x < 1.5f; x += tiles) for (float z = -1.5f; z < 1.5f; z += tiles) Quad(q, P(x, y, z), P(x, y, z + tiles), P(x + tiles, y, z + tiles), P(x + tiles, y, z)); }
            if (!float.IsNaN(wall)) Quad(q, P(-3f, -1f, wall), P(3f, -1f, wall), P(3f, 3f, wall), P(-3f, 3f, wall)); foreach (float[] b in boxes) Box(q, b);
            for (int t = 0; t < q.TriangleCount; t++)
            {   // as C2ColliderBuilder: only those whose box meets the cloth's
                bool by = true; for (int e = 0; e < 3; e++) { float l = 9e9f, u = -9e9f; for (int s = 0; s < 3; s++) { float w = q.Vertices[q.Triangles[t * 3 + s] * 3 + e]; l = Math.Min(l, w); u = Math.Max(u, w); } if (l > hi[e] || u < lo[e]) by = false; } if (!by) continue;
                int[] v = new int[3]; for (int s = 0; s < 3; s++) { int o = q.Triangles[t * 3 + s] * 3; v[s] = g.AddVertex(q.Vertices[o], q.Vertices[o + 1], q.Vertices[o + 2]); } g.AddTriangle(v[0], v[1], v[2]);
            }
            g.BuildGrid(lo[0], lo[1], lo[2], hi[0], hi[1], hi[2]); c.Others.Take(g); near = g.TriangleCount; if (timed) look.Start();
        }; c.Gather = gather;
        Func<float, float, float, double> under = delegate(float x, float y, float z)
        {   // how deep in the floor, a box or behind the wall
            double deep = float.IsNaN(floor) || frame < appear ? 0 : (floor + rise + z * tilt - y) / Math.Sqrt(1 + tilt * tilt); if (!float.IsNaN(wall)) deep = Math.Max(deep, wall - z);
            foreach (float[] b in boxes) { double q = Math.Min(Math.Min(x - b[0], b[3] - x), Math.Min(Math.Min(y - b[1], b[4] - y), Math.Min(z - b[2], b[5] - z))); deep = Math.Max(deep, q); } return deep;
        };
        FileStream file = outTo == null ? null : File.Create(outTo); Stopwatch go = new Stopwatch(); int frames = 0, on = 0; double worst = 0, sum = 0, deepest = 0, longest = 0, mostMs = 0; string log = "";
        Action<float> one = delegate(float dt)
        {
            look.Start(); c.Meet(); look.Stop(); Stopwatch t = Stopwatch.StartNew(); go.Start(); c.Frame(cutNow0, cutNow1, dt); c.Shown(cutNow0, all, null, null); go.Stop(); mostMs = Math.Max(mostMs, t.Elapsed.TotalMilliseconds); frames++; frame++;
            int bad = 0; double deep = 0; for (int i = 0; i < n; i++) if (!h[i]) { double e = under(all[i * 3], all[i * 3 + 1], all[i * 3 + 2]); if (e > .0005) bad++; if (e > deep) deep = e; } sum += bad; if (bad > worst) worst = bad; deepest = Math.Max(deepest, deep); lastBad = bad; lastDeep = deep; rise += up * dt;
            if (file != null) { byte[] b = new byte[n * 12]; Buffer.BlockCopy(all, 0, b, 0, b.Length); file.Write(b, 0, b.Length); }
        };
        for (int k = 0; k < K; k++)
        {
            waistNow = new float[12]; Array.Copy(waist, k * 12, waistNow, 0, 12); float[] l1 = new float[18]; Array.Copy(legs, k * 18, l1, 0, 18);
            if (k == 0) { cutNow0 = nows[0]; cutNow1 = cuts[0]; Array.Copy(skins[0], c.Skin, m * 3); c.Legs = l1;  Stopwatch p = Stopwatch.StartNew(); c.PutOn(nows[0], cuts[0]); look.Reset(); Console.Write("put on in {0:F0} ms; ", p.Elapsed.TotalMilliseconds); for (int w = 0; w < 30; w++) one(.033f); log += string.Format("after 1 s: {0} under, {1:F1} mm; ", lastBad, lastDeep * 1000); continue; }
            double far = 0; for (int i = 0; i < m * 3; i++) { double e = skins[k][i] - skins[k - 1][i]; far += e * e; } far = Math.Sqrt(far / m); int parts = far > .12 ? 1 : Math.Max(1, (int)Math.Round((times[k] - times[k - 1]) / .033f)); float[] l0 = new float[18]; Array.Copy(legs, (k - 1) * 18, l0, 0, 18);
            for (int w = 1; w <= parts; w++) { float t = w / (float)parts; cutNow0 = Mix(nows[k - 1], nows[k], t); cutNow1 = Mix(cuts[k - 1], cuts[k], t); Array.Copy(Mix(skins[k - 1], skins[k], t), c.Skin, m * 3); c.Legs = Mix(l0, l1, t); one(.033f); }
            if (far > .12) log += string.Format("switch at {0}: {1} under, {2:F1} mm; ", k, lastBad, lastDeep * 1000);
        }
        up = 0f; int asleep = -1, still = 0; double creep = 0; for (int w = 0; w < 240; w++) { if (c.Meet()) still = 0; c.Frame(cutNow0, cutNow1, .033f); c.Shown(cutNow0, all, null, null); frame++; still = c.Moved() < 1.5e-4f ? still + 1 : 0; if (asleep < 0 && still >= 20) asleep = w; if (w >= 200) creep = Math.Max(creep, c.Moved()); }
        if (file != null) { byte[] b = new byte[n * 12]; Buffer.BlockCopy(all, 0, b, 0, b.Length); file.Write(b, 0, b.Length); file.Close(); }
        int end = 0, lying = 0; double endDeep = 0; for (int i = 0; i < n; i++) if (!h[i]) { double e = under(all[i * 3], all[i * 3 + 1], all[i * 3 + 2]); if (e > .0005) end++; if (e > endDeep) endDeep = e; if (e > -.012) lying++; }
        for (int t = 0; t < tri.Length; t += 3) for (int e = 0; e < 3; e++) { int i = tri[t + e], j = tri[t + (e + 1) % 3]; if (h[i] && h[j]) continue; double r0 = Math.Sqrt(C2SkirtCloth.Far(rest, i, j)); if (r0 < .008) continue; double s = Math.Sqrt(C2SkirtCloth.Far(all, i, j)) / r0; longest = Math.Max(longest, s); if (s > 1.15) on++; }
        Console.WriteLine("under it {0:F1} drawn points a frame, most {1}, deepest {2:F1} mm | {3}held still: {4} under, {5:F1} mm, {6} lie on it, asleep after {7} frames, creeps {8:F3} mm | stretched {9} edges, most {10:F2} | look {11:F3} ms ({15} triangles near), step {12:F2} ms a frame, most {13:F0} | put on again {14}", sum / frames, worst, deepest * 1000, log, end, endDeep * 1000, lying, asleep, creep * 1000, on, longest, look.Elapsed.TotalMilliseconds / frames, go.Elapsed.TotalMilliseconds / frames, mostMs, c.Rehung, near);
        return 0;
    }
    static float[] cutNow0, cutNow1; static int lastBad, near; static double lastDeep;
}
