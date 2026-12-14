using System;
using System.Collections.Generic;
using System.IO;
using StudioSoftBody;

// Skin detail x2 on the captured body: builds the halved layout, checks it (no cracks, also across UV seams) and
// writes a dump dir with it for SpeedHarness / HandReplayHarness. Usage: HalveHarness.exe <bank.bin> <dump dir> <new dump dir>
static class HalveHarness
{
    static string dir, to;
    static float[] F(string n) { byte[] b = File.ReadAllBytes(Path.Combine(dir, n)); float[] f = new float[b.Length / 4]; Buffer.BlockCopy(b, 0, f, 0, b.Length); return f; }
    static int[] I(string n) { byte[] b = File.ReadAllBytes(Path.Combine(dir, n)); int[] f = new int[b.Length / 4]; Buffer.BlockCopy(b, 0, f, 0, b.Length); return f; }
    static void W(string n, Array a) { byte[] b = new byte[a.Length * 4]; Buffer.BlockCopy(a, 0, b, 0, b.Length); File.WriteAllBytes(Path.Combine(to, n), b); }
    static int Main(string[] a)
    {
        dir = a[1]; to = a[2]; Directory.CreateDirectory(to); foreach (string f in Directory.GetFiles(dir, "0.*")) File.Copy(f, Path.Combine(to, Path.GetFileName(f)), true);
        float[] bind = F("0.bind.f32"); int[] tris = I("0.tris.i32"), nodes = I("0.rowNodes.i32"); int n = bind.Length / 3;
        bool[] sel = new bool[n]; int skin = 0; for (int i = 0; i < n; ++i) if (nodes[i] >= 0) { sel[i] = true; }
        for (int f = 0; f < tris.Length; f += 3) if (sel[tris[f]] && sel[tris[f + 1]] && sel[tris[f + 2]]) ++skin;
        int[] bi = new int[n * 4]; float[] bw = new float[n * 4]; for (int i = 0; i < n; ++i) bw[i * 4] = 1;
        var def = new C2DeformationDefinition { Body = true, BindVertices = bind, Triangles = tris, BoneIndices = bi, BoneWeights = bw }; string hash = C2RefinementValidation.SourceIdentity(def);
        var w = System.Diagnostics.Stopwatch.StartNew(); var L = C2BreastSubdivision.Build(n, tris, sel, 1, hash, bind); double ms = w.Elapsed.TotalMilliseconds;
        C2RefinementValidation.Validate(L, def); int turned = C2BreastSubdivision.Straighten(L); var X4 = C2BreastSubdivision.Build(n, tris, sel, 1, hash);
        // Cracks over UV seams: an edge split on one side must be split at the same place on the other.
        float[] pos = new float[L.RenderCount * 3]; L.Interpolate(bind, 3, pos);
        Func<int[], int, int> open = delegate(int[] t, int rows)
        {
            var at = new Dictionary<string, int>(); int[] g = new int[rows]; for (int v = 0; v < rows; ++v) { string k = Math.Round(pos[v * 3] * 1e5) + "," + Math.Round(pos[v * 3 + 1] * 1e5) + "," + Math.Round(pos[v * 3 + 2] * 1e5); int h; if (!at.TryGetValue(k, out h)) at.Add(k, h = v); g[v] = h; }
            var e = new Dictionary<long, int>(); for (int f = 0; f < t.Length; f += 3) for (int c = 0; c < 3; ++c) { int p = g[t[f + c]], q = g[t[f + (c + 1) % 3]]; if (p == q) continue; long k = ((long)Math.Min(p, q) << 32) | (uint)Math.Max(p, q); int m; e.TryGetValue(k, out m); e[k] = m + 1; }
            int o = 0; foreach (int m in e.Values) if (m == 1) ++o; return o;
        };
        Console.WriteLine("breast faces " + skin + "; x2 adds " + (L.ParentFaces.Length - tris.Length / 3) + " faces, " + (L.RenderCount - n) + " rows; x4 adds " + (X4.ParentFaces.Length - tris.Length / 3) + " faces, " + (X4.RenderCount - n) + " rows; built in " + ms.ToString("F0") + " ms; valid; turned " + turned + "; open edges before " + open(tris, n) + ", after " + open(L.RefinedTriangles, L.RenderCount));
        W("0.ltri.i32", L.SourceTriangles); W("0.lbary.f32", L.SourceBarycentric); W("0.rtris.i32", L.RefinedTriangles);
        float[] nat = F("0.native.f32"), src = new float[n * 3]; Array.Copy(nat, src, n * 3); float[] big = new float[L.RenderCount * 3]; L.Interpolate(src, 3, big); W("0.native.f32", big);
        int[] dom = C2BreastSubdivision.DominantCorners(L), rn = new int[L.RenderCount]; for (int i = 0; i < n; ++i) rn[i] = nodes[i]; for (int i = n; i < rn.Length; ++i) rn[i] = nodes[dom[i - n]]; W("0.rowNodes.i32", rn); return 0;
    }
}
