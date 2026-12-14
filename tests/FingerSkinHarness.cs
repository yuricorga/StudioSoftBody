using System;
using System.Diagnostics;
using StudioSoftBody;

// Fine finger contact (C2FingerSkin) on a flat patch of skin (2.5 mm rows, 12 x 12 cm, outward +y)
// with a finger segment (8 mm radius, 4 cm long, along x) pressed into it. The tissue's result
// stays flat, so everything here is C2FingerSkin's own work. Reports: deepest point left inside
// the finger, dent, rise around it, roughness; a whole hand; then the finger taken away at once.
// Build: csc /out:tests\FingerSkinHarness.exe tests\FingerSkinHarness.cs src\C2FingerSkin.cs src\C2FastSdf.cs
static class FingerSkinHarness
{
    const int N = 48; const float H = .0025f, R = .008f, L = .04f, Margin = .00125f;

    static float[] native; // the unpressed skin: 30 mm above, as under a gripping hand
    static int Main()
    {
        int rows = N * N; float[] bind = new float[rows * 3]; bool[] sim = new bool[rows];
        for (int j = 0; j < N; ++j) for (int i = 0; i < N; ++i) { int r = j * N + i; bind[r * 3] = (i - N / 2) * H; bind[r * 3 + 2] = (j - N / 2) * H; sim[r] = true; }
        native = (float[])bind.Clone(); for (int r = 0; r < rows; ++r) native[r * 3 + 1] += .03f;
        int[] tris = new int[(N - 1) * (N - 1) * 6]; int t = 0;
        for (int j = 0; j + 1 < N; ++j) for (int i = 0; i + 1 < N; ++i)
        { int a = j * N + i, b = a + 1, c = a + N, d = c + 1; tris[t++] = a; tris[t++] = c; tris[t++] = b; tris[t++] = b; tris[t++] = c; tris[t++] = d; }
        float[] fv; int[] ft; Capsule(out fv, out ft);
        C2FastSdf sdf = C2FastSdf.Build(fv, ft, .006f, .0012f, false);
        Console.WriteLine("finger grid {0}x{1}x{2}, cell {3:F2} mm", sdf.Nx, sdf.Ny, sdf.Nz, sdf.H * 1000);
        var skin = new C2FingerSkin(rows, tris, sim, bind);
        C2FingerSkin.Outward up = delegate(int row, out float x, out float y, out float z) { x = 0; y = 1; z = 0; return true; };
        foreach (float press in new[] { .002f, .005f, .008f })
        {
            skin.Reset();
            float[] o = null; double ms = 0;
            for (int frame = 0; frame < 20; ++frame) { o = (float[])bind.Clone(); ms = Run(skin, o, sdf, 0f, R - press, up); }
            Report("press " + press * 1000 + " mm", o, sdf, 0f, R - press, ms, skin);
            if (press == .005f) { var sb = new System.Text.StringBuilder("  profile across (mm, every 2.5 mm from the middle):"); for (int j = N / 2; j < N - 4; ++j) sb.AppendFormat(" {0:F2}", o[(j * N + N / 2) * 3 + 1] * 1000); Console.WriteLine(sb); }
        }
        // A hand: 4 fingers of 3 segments each, 18 mm apart, pressed 5 mm; and hovering 2 cm above.
        var hand = new C2FastSdf[12]; for (int k = 0; k < 12; ++k) hand[k] = C2FastSdf.Build(fv, ft, .006f, .0012f, false);
        foreach (float lift in new[] { -.005f, .02f })
        {
            skin.Reset(); double total = 0; float[] o = null; const int Frames = 40;
            for (int frame = 0; frame < Frames + 10; ++frame)
            {
                o = (float[])bind.Clone(); var s = new C2FingerSkin.Shapes();
                for (int k = 0; k < 12; ++k) s.Add(hand[k], new float[] { 1, 0, 0, 0, 1, 0, 0, 0, 1, (k / 4 - 1) * .03f, R + lift, (k % 4 - 1.5f) * .018f }, 0);
                var w = Stopwatch.StartNew(); skin.Apply(o, native, s, up, Margin); if (frame >= 10) total += w.Elapsed.TotalMilliseconds;
            }
            float inside = 0; for (int r = 0; r < rows; ++r) for (int k = 0; k < 12; ++k) { float d, gx, gy, gz; if (sdf.Sample(o[r * 3] - (k / 4 - 1) * .03f, o[r * 3 + 1] - R - lift, o[r * 3 + 2] - (k % 4 - 1.5f) * .018f, out d, out gx, out gy, out gz)) inside = Math.Max(inside, -d); }
            Console.WriteLine("hand {0} mm: {1} rows, {2} touching, inside {3:F2} mm, dent {4:F2}, bulge {5:F2}, {6:F2} ms", lift * 1000, skin.LastZone, skin.LastContacts, inside * 1000, skin.LastDepth * 1000, skin.LastBulge * 1000, total / Frames);
        }
        // The finger leaves at once: the skin glides back, no pop.
        skin.Reset(); float[] p = null; for (int f = 0; f < 20; ++f) { p = (float[])bind.Clone(); Run(skin, p, sdf, 0f, R - .005f, up); }
        float jump = 0; int frames = 0;
        for (int f = 0; f < 60; ++f)
        {
            float[] q = (float[])bind.Clone(); if (skin.Apply(q, native, new C2FingerSkin.Shapes(), up, Margin) > 0) ++frames;
            for (int r = 0; r < rows * 3; ++r) jump = Math.Max(jump, Math.Abs(q[r] - p[r])); p = q;
        }
        Console.WriteLine("release: largest step {0:F2} mm, back on the tissue after {1} frames", jump * 1000, frames);
        return 0;
    }

    static double Run(C2FingerSkin skin, float[] o, C2FastSdf sdf, float dz, float cy, C2FingerSkin.Outward up)
    {
        var s = new C2FingerSkin.Shapes(); float[] pose = { 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, cy, dz }; s.Add(sdf, pose, 0);
        var w = Stopwatch.StartNew(); skin.Apply(o, native, s, up, Margin); return w.Elapsed.TotalMilliseconds;
    }

    static void Report(string name, float[] o, C2FastSdf sdf, float dz, float cy, double ms, C2FingerSkin skin)
    {
        float inside = 0, low = 0, high = 0, rough = 0;
        for (int r = 0; r < o.Length / 3; ++r)
        {
            float d, gx, gy, gz;
            if (sdf.Sample(o[r * 3], o[r * 3 + 1] - cy, o[r * 3 + 2] - dz, out d, out gx, out gy, out gz)) inside = Math.Max(inside, -d);
            low = Math.Min(low, o[r * 3 + 1]); high = Math.Max(high, o[r * 3 + 1]);
        }
        for (int j = 1; j + 1 < N; ++j) for (int i = 1; i + 1 < N; ++i)
        {
            int r = j * N + i; float lap = o[(r - 1) * 3 + 1] + o[(r + 1) * 3 + 1] + o[(r - N) * 3 + 1] + o[(r + N) * 3 + 1] - 4 * o[r * 3 + 1];
            rough = Math.Max(rough, Math.Abs(lap));
        }
        Console.WriteLine("{0}: inside finger {1:F2} mm, dent {2:F2} mm, bulge {3:F2} mm, roughness {4:F2} mm, sheet {5} rows, {6} touching, {7:F2} ms",
            name, inside * 1000, -low * 1000, high * 1000, rough * 1000, skin.LastZone, skin.LastContacts, ms);
    }

    // Closed capsule mesh along x, centred at the origin.
    static void Capsule(out float[] v, out int[] t)
    {
        int around = 24, along = 16, cap = 8;
        var pts = new System.Collections.Generic.List<float>(); var tri = new System.Collections.Generic.List<int>();
        // Rings: hemisphere at -x, cylinder, hemisphere at +x.
        var ringsX = new System.Collections.Generic.List<float>(); var ringsR = new System.Collections.Generic.List<float>();
        for (int k = 1; k <= cap; ++k) { double a = Math.PI / 2 * (1 - (double)k / cap); ringsX.Add(-L / 2 - R * (float)Math.Sin(a)); ringsR.Add(R * (float)Math.Cos(a)); }
        for (int k = 1; k < along; ++k) { ringsX.Add(-L / 2 + L * k / along); ringsR.Add(R); }
        for (int k = 0; k < cap; ++k) { double a = Math.PI / 2 * ((double)k / cap); ringsX.Add(L / 2 + R * (float)Math.Sin(a)); ringsR.Add(R * (float)Math.Cos(a)); }
        pts.Add(-L / 2 - R); pts.Add(0); pts.Add(0);
        for (int k = 0; k < ringsX.Count; ++k) for (int a = 0; a < around; ++a) { double ang = 2 * Math.PI * a / around; pts.Add(ringsX[k]); pts.Add(ringsR[k] * (float)Math.Cos(ang)); pts.Add(ringsR[k] * (float)Math.Sin(ang)); }
        pts.Add(L / 2 + R); pts.Add(0); pts.Add(0);
        int last = pts.Count / 3 - 1;
        for (int a = 0; a < around; ++a) { tri.Add(0); tri.Add(1 + (a + 1) % around); tri.Add(1 + a); }
        for (int k = 0; k + 1 < ringsX.Count; ++k) for (int a = 0; a < around; ++a)
        {
            int p0 = 1 + k * around + a, p1 = 1 + k * around + (a + 1) % around, q0 = p0 + around, q1 = p1 + around;
            tri.Add(p0); tri.Add(p1); tri.Add(q0); tri.Add(p1); tri.Add(q1); tri.Add(q0);
        }
        int lr = 1 + (ringsX.Count - 1) * around;
        for (int a = 0; a < around; ++a) { tri.Add(last); tri.Add(lr + a); tri.Add(lr + (a + 1) % around); }
        v = pts.ToArray(); t = tri.ToArray();
    }
}
