using System;
using System.Collections.Generic;
using StudioSoftBody;

// A nipple under a finger (C2NippleShape). A synthetic nipple about the body's own (255 vertices,
// 4.5 mm radius, 5 mm tall) on a flat areola, pressed by a finger capsule (7 mm radius): straight
// down, with the fingertip, off-centre, and from the side, at growing depth. Compared with the
// 0.4.10 way (each vertex pushed out of the finger along the breast's normal, then 60% of that
// kept and at least 30% of its height). Reports per case: height kept (of the tip over the
// base), how far the base sank, the largest fold (bump along the nipple's profile, mm), and the
// deepest point left inside the finger (mm).
// Build: csc /out:NippleHarness.exe tests\NippleHarness.cs src\C2NippleShape.cs
static class NippleHarness
{
    const int Rings = 15, Around = 17;
    const float Margin = .00125f, Radius = .007f;
    static float[] rest;

    static int Main()
    {
        rest = MakeNipple();
        Console.WriteLine("{0} vertices", rest.Length / 3);
        string[] cases = { "down", "tip", "offset", "side" };
        foreach (string c in cases)
        {
            Console.WriteLine();
            Console.WriteLine("== {0} ==   depth: method -> height kept %, sink mm, fold mm, inside finger mm", c);
            foreach (float depth in new[] { .001f, .003f, .005f, .008f })
            {
                float[] cap = Finger(c, depth);
                string line = string.Format("{0,4:F0} mm:", depth * 1000);
                line += Report("old", Old(cap), cap, 0);
                foreach (float h in new[] { 0f, .5f, 1f })
                {
                    var shape = new C2NippleShape(); float[] o = new float[rest.Length];
                    C2NippleShape.Probe probe = delegate(float x, float y, float z, out float px, out float py, out float pz) { return Push(cap, x, y, z, out px, out py, out pz); };
                    shape.Solve(rest, rest.Length / 3, 0, 0, 0, 0, 0, 1, h, probe, o);
                    float[] shown = (float[])o.Clone();
                    for (int i = 0; i < shown.Length; i += 3) { shown[i] += shape.Dx; shown[i + 1] += shape.Dy; shown[i + 2] += shape.Dz; }
                    line += Report("h" + h.ToString("F1"), shown, cap, -shape.Dz) + string.Format(" c{0:F2} b{1:F0}", shape.Compression, shape.Bend * 57.3f);
                }
                Console.WriteLine(line);
            }
        }
        return 0;
    }

    // Rings from the base (z = 0) to the tip: a straight side, then a rounded cap.
    static float[] MakeNipple()
    {
        var v = new List<float>();
        for (int r = 0; r < Rings; ++r)
        {
            float t = r / (float)(Rings - 1), rad, z;
            if (t < .5f) { rad = .0045f - .0005f * (t / .5f); z = .0035f * (t / .5f); }
            else { float a = (t - .5f) / .5f * (float)Math.PI / 2; rad = .004f * (float)Math.Cos(a); z = .0035f + .0015f * (float)Math.Sin(a); }
            int n = r == Rings - 1 ? 1 : Around;
            for (int k = 0; k < n; ++k) { double a = 2 * Math.PI * k / Around; v.Add(rad * (float)Math.Cos(a)); v.Add(rad * (float)Math.Sin(a)); v.Add(z); }
        }
        // 14 rings of 17 and the tip: 239; fill to the body's 255 with a ring on the areola.
        for (int k = 0; k < 16; ++k) { double a = 2 * Math.PI * (k + .5) / 16; v.Add(.0047f * (float)Math.Cos(a)); v.Add(.0047f * (float)Math.Sin(a)); v.Add(0); }
        return v.ToArray();
    }

    // Capsule a, b, radius for each case; depth: how far the finger reaches below the tip (5 mm).
    static float[] Finger(string c, float d)
    {
        float r = Radius, low = .005f - d; // lowest point of the finger
        switch (c)
        {
            case "down": return new[] { -.03f, 0, low + r, .03f, 0, low + r, r };
            case "tip": return new[] { 0, 0, low + r, 0, 0, low + r + .04f, r };
            case "offset": return new[] { -.03f, .004f, low + r, .03f, .004f, low + r, r };
            default: return new[] { .0045f + r - d, 0, -.01f, .0045f + r - d, 0, .04f, r }; // side: d is how far in from the nipple's side
        }
    }

    static bool Push(float[] c, float x, float y, float z, out float px, out float py, out float pz)
    {
        px = py = pz = 0;
        float abx = c[3] - c[0], aby = c[4] - c[1], abz = c[5] - c[2], ab2 = abx * abx + aby * aby + abz * abz;
        float t = ((x - c[0]) * abx + (y - c[1]) * aby + (z - c[2]) * abz) / ab2; t = t < 0 ? 0 : t > 1 ? 1 : t;
        float dx = x - c[0] - abx * t, dy = y - c[1] - aby * t, dz = z - c[2] - abz * t, d = (float)Math.Sqrt(dx * dx + dy * dy + dz * dz), r = c[6] + Margin;
        if (d >= r || d < 1e-7f) return false;
        float s = (r - d) / d; px = dx * s; py = dy * s; pz = dz * s; return true;
    }

    // 0.4.10: each vertex moved down the breast's normal (z) out of the finger, 60% of that
    // kept, and at least 30% of its height.
    static float[] Old(float[] cap)
    {
        float[] o = (float[])rest.Clone();
        for (int i = 0; i < o.Length; i += 3)
        {
            float z = o[i + 2];
            for (int s = 0; s < 400; ++s) { float a, b, c; if (!Push(cap, o[i], o[i + 1], z, out a, out b, out c)) break; z -= .00005f; }
            float moved = z - rest[i + 2];
            z = rest[i + 2] + .6f * moved;
            if (rest[i + 2] > 0 && z < .3f * rest[i + 2]) z = .3f * rest[i + 2];
            o[i + 2] = z;
        }
        return o;
    }

    static string Report(string name, float[] o, float[] cap, float sink)
    {
        // Height: the tip ring's height over the base level (which moved down by sink).
        float top = float.MinValue; for (int i = 0; i < o.Length; i += 3) top = Math.Max(top, o[i + 2]);
        float kept = (top + sink) / .005f * 100;
        // Fold: along each line from base to tip, the largest bump (second difference).
        float fold = 0;
        for (int k = 0; k < Around; ++k)
            for (int r = 1; r < Rings - 2; ++r)
            {
                int a = (r - 1) * Around + k, b = r * Around + k, c = (r + 1) * Around + k;
                for (int e = 0; e < 3; ++e) fold = Math.Max(fold, Math.Abs(o[a * 3 + e] - 2 * o[b * 3 + e] + o[c * 3 + e]) - Math.Abs(rest[a * 3 + e] - 2 * rest[b * 3 + e] + rest[c * 3 + e]));
            }
        float inside = 0;
        for (int i = 0; i < o.Length; i += 3)
        {
            float px, py, pz; if (Push(cap, o[i], o[i + 1], o[i + 2], out px, out py, out pz)) inside = Math.Max(inside, (float)Math.Sqrt(px * px + py * py + pz * pz) - Margin);
        }
        return string.Format("  {0} {1,3:F0}% {2,4:F1} {3,4:F2} {4,4:F1}", name, kept, sink * 1000, fold * 1000, Math.Max(0, inside) * 1000);
    }
}
