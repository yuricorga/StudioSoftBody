using System;
using System.IO;
using System.Diagnostics;
using StudioSoftBody;

// The fine finger skin on a pose captured from Studio (softbody-video/hand_dump.py): the body's rows
// after the solve, the hands' real finger segments and their poses. Writes the resulting skin.
// Usage: HandReplayHarness.exe <dump dir> <0: body mesh | 1: subdivided> <out.f32> [fill share]
static class HandReplayHarness
{
    static string dir;
    static float[] F(string n) { byte[] b = File.ReadAllBytes(Path.Combine(dir, n)); float[] f = new float[b.Length / 4]; Buffer.BlockCopy(b, 0, f, 0, b.Length); return f; }
    static int[] I(string n) { byte[] b = File.ReadAllBytes(Path.Combine(dir, n)); int[] f = new int[b.Length / 4]; Buffer.BlockCopy(b, 0, f, 0, b.Length); return f; }
    static float[] Grow(float[] src, int[] lt, float[] lb)
    {
        float[] r = new float[src.Length + lt.Length]; Array.Copy(src, r, src.Length);
        for (int k = 0; k < lt.Length; k += 3) for (int c = 0; c < 3; ++c) { float a = 0; for (int j = 0; j < 3; ++j) a += lb[k + j] * src[lt[k + j] * 3 + c]; r[src.Length + k + c] = a; }
        return r;
    }
    static int Main(string[] a)
    {
        var ci = System.Globalization.CultureInfo.InvariantCulture;
        dir = a[0]; bool fine = a[1] == "1"; if (a.Length > 3) C2FingerSkin.Fill = float.Parse(a[3], ci); if (a.Length > 4) C2FingerSkin.SinkMax = float.Parse(a[4], ci); if (a.Length > 5) C2FingerSkin.FillMax = float.Parse(a[5], ci);
        float[] src = F("0.src.f32"), bind = F("0.bind.f32"), native = F("0.native.f32"), pose = F("0.pose.f32"); int[] nodes = I("0.rowNodes.i32"), tris = fine ? I("0.rtris.i32") : I("0.tris.i32");
        int[] lt = I("0.ltri.i32"); float[] lb = F("0.lbary.f32");
        if (fine) { src = Grow(src, lt, lb); bind = Grow(bind, lt, lb); } else Array.Resize(ref native, src.Length);
        int rows = src.Length / 3; bool[] sim = new bool[rows]; for (int i = 0; i < rows; ++i) sim[i] = nodes[i] >= 0;
        // Outward: the animated surface's normals.
        float[] nn = new float[rows * 3];
        for (int t = 0; t < tris.Length; t += 3)
        {
            int p = tris[t] * 3, q = tris[t + 1] * 3, r = tris[t + 2] * 3;
            float ux = native[q] - native[p], uy = native[q + 1] - native[p + 1], uz = native[q + 2] - native[p + 2], vx = native[r] - native[p], vy = native[r + 1] - native[p + 1], vz = native[r + 2] - native[p + 2];
            float x = uy * vz - uz * vy, y = uz * vx - ux * vz, z = ux * vy - uy * vx;
            foreach (int k in new[] { p, q, r }) { nn[k] += x; nn[k + 1] += y; nn[k + 2] += z; }
        }
        C2FingerSkin.Outward outward = delegate(int row, out float x, out float y, out float z)
        { x = nn[row * 3]; y = nn[row * 3 + 1]; z = nn[row * 3 + 2]; float l = (float)Math.Sqrt(x * x + y * y + z * z); if (!(l > 0)) return false; x /= l; y /= l; z /= l; return true; };
        var s = new C2FingerSkin.Shapes();
        for (int k = 0; k < pose.Length / 12; ++k) s.Add(C2FastSdf.Build(F("0.seg" + k + ".v.f32"), I("0.seg" + k + ".t.i32"), .006f, .0012f, false), pose, k * 12);
        foreach (string set in (Environment.GetEnvironmentVariable("SET") ?? "").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)) // SET=Name=value;...
        { string[] kv = set.Split('='); var f = typeof(C2FingerSkin).GetField(kv[0], System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic); f.SetValue(null, f.FieldType == typeof(int) ? (object)int.Parse(kv[1]) : float.Parse(kv[1], ci)); }
        string es = Environment.GetEnvironmentVariable("EDGESINK"); if (es != null) C2FingerSkin.EdgeSink = float.Parse(es, ci);
        string e = Environment.GetEnvironmentVariable("EASE"); if (e != null) C2FingerSkin.Ease = float.Parse(e, ci);
        var skin = new C2FingerSkin(rows, tris, sim, bind); var smooth = new C2SkinSmooth(rows, tris, sim, bind);
        float[] o = null; double ms = 0; const int Frames = 40;
        for (int f = 0; f < Frames; ++f)
        {
            o = (float[])src.Clone(); smooth.Apply(o, native, nodes, delegate(float[] v, int[] i, int[] n, int c) { });
            var w = Stopwatch.StartNew(); skin.Apply(o, native, s, outward, .00125f); if (f >= 10) ms += w.Elapsed.TotalMilliseconds;
        }
        // Still hand: how much the skin still moves per frame. Then the hand slides 0.3 mm per frame
        // over the (frozen) tissue, across and into it: the largest and the p99 jump of a row.
        float[] lastShown = null;
        foreach (int axis in new[] { -1, 1, 2 })
        {
            float[] last = lastShown ?? o; var jumps = new System.Collections.Generic.List<float>();
            for (int f = 0; f < 30; ++f)
            {
                if (axis >= 0) for (int k = 0; k < s.Count; ++k) { s.Pose[k * 12 + 9 + axis] += .0003f; s.Box[k * 6 + axis] += .0003f; s.Box[k * 6 + 3 + axis] += .0003f; }
                float[] n = (float[])src.Clone(); smooth.Apply(n, native, nodes, delegate(float[] v, int[] i, int[] q, int c) { }); skin.Apply(n, native, s, outward, .00125f);
                for (int r = 0; r < rows; ++r) { float x = n[r * 3] - last[r * 3], y = n[r * 3 + 1] - last[r * 3 + 1], z = n[r * 3 + 2] - last[r * 3 + 2], d = (float)Math.Sqrt(x * x + y * y + z * z); if (d > 1e-5f) jumps.Add(d * 1000); }
                last = lastShown = n;
            }
            jumps.Sort(); Console.WriteLine("{0}: {1} moving rows, p99 {2:F2} mm, max {3:F2} mm per frame", axis < 0 ? "still" : "slide " + "xyz"[axis], jumps.Count / 30, jumps.Count > 0 ? jumps[(int)(jumps.Count * .99)] : 0, jumps.Count > 0 ? jumps[jumps.Count - 1] : 0);
        }
        byte[] b = new byte[o.Length * 4]; Buffer.BlockCopy(o, 0, b, 0, b.Length); File.WriteAllBytes(a[2], b);
        Console.WriteLine("{0} rows, {1} touching, rise {2:F1} mm, {3:F2} ms", skin.LastZone, skin.LastContacts, skin.LastBulge * 1000, ms / (Frames - 10)); return 0;
    }
}
