// The builder's passing over of far parts of large meshes: the same triangles, in the same order, as looking at every one (OldBuilder: a copy from before).
// Looking at every one also takes some whose own box meets the tissue's though they pass by it: those may be left out, so each one missing is cut to the tissue's box to see that nothing of it is inside.
using System; using System.Collections.Generic; using System.Diagnostics; using StudioSoftBody;
static class RoomHarness
{
    static bool Inside(float[] v, int[] t, int at, float[] lo, float[] hi)
    {
        var poly = new List<double[]>(); for (int c = 0; c < 3; ++c) { int k = t[at + c] * 3; poly.Add(new double[] { v[k], v[k + 1], v[k + 2] }); }
        for (int plane = 0; plane < 6; ++plane)
        {
            int k = plane / 2; double sign = plane % 2 == 0 ? 1 : -1, limit = plane % 2 == 0 ? hi[k] : -lo[k]; var next = new List<double[]>();
            for (int i = 0; i < poly.Count; ++i)
            {
                double[] p = poly[i], q = poly[(i + 1) % poly.Count]; double dp = sign * p[k] - limit, dq = sign * q[k] - limit; if (dp <= 0) next.Add(p);
                if (dp <= 0 != dq <= 0) { double f = dp / (dp - dq); next.Add(new[] { p[0] + (q[0] - p[0]) * f, p[1] + (q[1] - p[1]) * f, p[2] + (q[2] - p[2]) * f }); }
            }
            poly = next;
        }
        return poly.Count > 0;
    }
    static bool SameTriangle(C2FastColliders a, int i, C2FastColliders b, int j)
    { for (int c = 0; c < 3; ++c) for (int k = 0; k < 3; ++k) if (a.Vertices[a.Triangles[i * 3 + c] * 3 + k] != b.Vertices[b.Triangles[j * 3 + c] * 3 + k]) return false; return true; }
    static int Main()
    {
        var rnd = new Random(5); int n = 180, bad = 0, missing = 0; long kept = 0; double was = 0, now = 0;
        SBSettings settings = new SBSettings((float[])SBStore.DefaultValues().Clone(), null, null); var made = new C2ColliderBuilder(); var old = new OldBuilder(); var a = new C2FastColliders(); var b = new C2FastColliders();
        for (int shape = 0; shape < 4; ++shape)
        {
            float size = shape == 0 ? 2f : shape == 1 ? 12f : 40f; float[] v = new float[n * n * 6]; int[] t = new int[(n - 1) * (n - 1) * 12]; int at = 0;
            for (int s = 0; s < 2; ++s) for (int i = 0; i < n; ++i) for (int j = 0; j < n; ++j) { int k = (s * n * n + i * n + j) * 3; float x = (i / (n - 1f) - .5f) * size, y = (j / (n - 1f) - .5f) * size, h = (float)(Math.Sin(x * 3) * Math.Cos(y * 2) * .1 + rnd.NextDouble() * .02); v[k] = x; v[k + 1] = s == 0 ? h : y; v[k + 2] = s == 0 ? y : h; }
            for (int s = 0; s < 2; ++s) for (int i = 0; i + 1 < n; ++i) for (int j = 0; j + 1 < n; ++j) { int k = s * n * n + i * n + j; t[at++] = k; t[at++] = k + 1; t[at++] = k + n; t[at++] = k + 1; t[at++] = k + n + 1; t[at++] = k + n; }
            if (shape == 3) for (int i = t.Length / 3 - 1; i > 0; --i) { int j = rnd.Next(i + 1); for (int c = 0; c < 3; ++c) { int q = t[i * 3 + c]; t[i * 3 + c] = t[j * 3 + c]; t[j * 3 + c] = q; } } // the worst order there is
            var g = new C2NativeCollisionGeometry(1, 1, "mesh", "scene", "room", false, false, false, false, false, false, "", v, t, new float[0], v, t, new float[0], new float[0], 0, 0);
            for (int pose = 0; pose < 60; ++pose)
            {
                float[] p = new float[7]; for (int k = 0; k < 3; ++k) p[k] = (float)(rnd.NextDouble() - .5) * (pose % 3 == 0 ? .2f : size); for (int k = 3; k < 7; ++k) p[k] = (float)rnd.NextDouble() - .5f; if (pose % 3 == 1) { p[3] = p[4] = p[5] = 0; p[6] = 1; }
                float[] refs = new float[60]; for (int k = 0; k < 60; ++k) refs[k] = (float)(rnd.NextDouble() - .5) * .4f + (k % 3 == 1 ? .3f : 0); var snap = new C2NativeCollisionSnapshot(new[] { new C2NativeCollisionFrame(g, p, .001f, new float[0]) }, "");
                var w = Stopwatch.StartNew(); old.Build(a, settings, refs, .05f, snap, null, null, null, 0); was += w.Elapsed.TotalMilliseconds; w = Stopwatch.StartNew(); made.Build(b, settings, refs, .05f, snap, null, null, null, 0); if (pose > 0) now += w.Elapsed.TotalMilliseconds;
                float[] lo = { 9e9f, 9e9f, 9e9f }, hi = { -9e9f, -9e9f, -9e9f }; for (int k = 0; k < 60; ++k) { lo[k % 3] = Math.Min(lo[k % 3], refs[k] - .05f); hi[k % 3] = Math.Max(hi[k % 3], refs[k] + .05f); }
                bool same = true; int next = 0; for (int k = 0; k < a.TriangleCount; ++k) { if (next < b.TriangleCount && SameTriangle(a, k, b, next)) { ++next; continue; } ++missing; if (Inside(a.Vertices, a.Triangles, k * 3, lo, hi)) same = false; } if (next != b.TriangleCount) same = false;
                if (!same) ++bad; kept += a.TriangleCount;
            }
            Console.WriteLine("shape {0}: {1} triangles, every one {2:F2} ms, now {3:F2} ms", shape, t.Length / 3, was / 60, now / 59); was = now = 0;
        }
        Console.WriteLine("{0} of 240 poses wrong; {1} triangles taken in all, {2} left out that pass by the tissue's box", bad, kept, missing); return bad;
    }
}
namespace BepInEx { internal static class Paths { internal static string GameRootPath = System.IO.Path.GetTempPath() + "sb-room"; } }
namespace StudioSoftBody { internal static class SBPlugin { internal static void LogInfo(string s) { } internal static void LogQuiet(string s) { LogInfo(s); } internal static void LogWarning(string s) { Console.WriteLine("warning: " + s); } } }
