using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using StudioSoftBody;
// Skin and cloth copied from Studio (softbody-video/wall_dump.py): how much skin comes out through the cloth, before and after.
static class WallHarness
{
    static string D; static float[] F(string n) { byte[] b = File.ReadAllBytes(D + n); float[] f = new float[b.Length / 4]; Buffer.BlockCopy(b, 0, f, 0, b.Length); return f; }
    static int[] I(string n) { byte[] b = File.ReadAllBytes(D + n); int[] f = new int[b.Length / 4]; Buffer.BlockCopy(b, 0, f, 0, b.Length); return f; }
    static Vector3[] V(string n) { float[] f = F(n); Vector3[] v = new Vector3[f.Length / 3]; for (int i = 0; i < v.Length; i++) v[i] = new Vector3(f[i * 3], f[i * 3 + 1], f[i * 3 + 2]); return v; }
    static Vector3[] X, Y, Z; static Vector3 Fw(int i, Vector3 d) { return X[i] * d.x + Y[i] * d.y + Z[i] * d.z; }
    sealed class G { public Vector3[] P, S, T; public int[] Tri, Af, Ids, Body, Weld; public float[] W; public C2ClothWall Wall; }
    static void Out(string n, Vector3[] v) { byte[] b = new byte[v.Length * 12]; Buffer.BlockCopy(v.SelectMany(p => new[] { p.x, p.y, p.z }).ToArray(), 0, b, 0, b.Length); File.WriteAllBytes(D + "out_" + n, b); }
    static int Main(string[] a)
    {
        D = a[0] + "/b0_"; { string side = Environment.GetEnvironmentVariable("SIDE"); if (side != null) C2ClothWall.Side = int.Parse(side) * .001f; } string e = Environment.GetEnvironmentVariable("EVEN"); if (e != null) C2ClothWall.Sheet.Even = int.Parse(e); e = Environment.GetEnvironmentVariable("SLOPE"); if (e != null) C2ClothWall.Sheet.Slope = int.Parse(e) * .01f; X = V("AxisX"); Y = V("AxisY"); Z = V("AxisZ"); Vector3[] W = V("World"), del = V("DisplayedDelta"), on = V("OriginalNormals"), un = V("UploadedNormals");
        int[] tri = I("Triangles"), rows = I("SparseRows"); int n = W.Length; Vector3[] N = new Vector3[n], M = new Vector3[n], S = new Vector3[n]; bool[] may = new bool[n]; foreach (int r in rows) may[r] = true;
        for (int i = 0; i < n; i++) { N[i] = Fw(i, on[i]).normalized; M[i] = Fw(i, un[i]).normalized; S[i] = W[i] + Fw(i, del[i]); }
        Console.WriteLine("largest skin motion {0:F1} mm", rows.Max(r => (S[r] - W[r]).magnitude) * 1000);
        List<int> parts = new List<int>(); for (int t = 0; t < tri.Length; t += 3) if (may[tri[t]] && may[tri[t + 1]] && may[tri[t + 2]]) parts.Add(t);
        var gs = new List<G>(); var sheet = new C2ClothWall.Sheet(W, tri, may);
        for (int k = 0; File.Exists(D + "g" + k + "_Posed"); k++)
        {
            string p = "g" + k + "_"; G g = new G { P = V(p + "Posed"), S = V(p + "Shown"), Tri = I(p + "Triangles"), Af = I(p + "AffectedTris"), Ids = I(p + "Ids"), Body = I(p + "Body"), Weld = I(p + "Weld"), W = F(p + "Weight") };
            var sw = System.Diagnostics.Stopwatch.StartNew(); sheet.Set(W, N); Vector3[] co = new Vector3[g.P.Length]; for (int q = 0; q < g.Ids.Length; q++) for (int j = 0; j < 4; j++) co[g.Ids[q]] += N[g.Body[q * 4 + j]] * g.W[q * 4 + j];
            g.Wall = new C2ClothWall(sheet, g.P, g.Tri, g.Af, g.Ids, co);
            Console.WriteLine("garment {0}: tied in {1:F1} ms, {2} skin rows, {4} faces, {3} cloth points over skin", k, sw.Elapsed.TotalMilliseconds, g.Wall.Rows, g.Wall.Points, g.Wall.Faces3); gs.Add(g);
            // tight cloth
            var node = new Dictionary<int, int>(); foreach (int id in g.Ids) if (!node.ContainsKey(g.Weld[id])) node.Add(g.Weld[id], node.Count);
            var adj = Enumerable.Range(0, node.Count).Select(_ => new HashSet<int>()).ToArray(); double len = 0; int ln = 0;
            foreach (int t in g.Af) for (int q = 0; q < 3; q++) { int i, j, x = g.Tri[t + q], y = g.Tri[t + (q + 1) % 3]; if (node.TryGetValue(g.Weld[x], out i) && node.TryGetValue(g.Weld[y], out j) && i != j && (g.P[x] - g.P[y]).magnitude <= C2ClothWall.Reach) { adj[i].Add(j); adj[j].Add(i); len += (g.P[x] - g.P[y]).magnitude; ln++; } }
            int[] st = new int[node.Count + 1]; var nx = new List<int>(); for (int i = 0; i < adj.Length; i++) { nx.AddRange(adj[i]); st[i + 1] = nx.Count; }
            float[] way = new float[node.Count], wk = new float[way.Length], pull = new float[way.Length]; Vector3[] nrm = new Vector3[way.Length];
            for (int q = 0; q < g.Ids.Length; q++) { int i = node[g.Weld[g.Ids[q]]]; Vector3 m = Vector3.zero; for (int j = 0; j < 4; j++) m += N[g.Body[q * 4 + j]] * g.W[q * 4 + j]; nrm[i] = m.normalized; way[i] = Vector3.Dot(g.S[g.Ids[q]] - g.P[g.Ids[q]], nrm[i]); }
            sw = System.Diagnostics.Stopwatch.StartNew(); for (int q = 0; q < 50; q++) C2ClothWall.Tighten(way, st, nx.ToArray(), (float)(len / ln), wk, pull);
            Console.WriteLine("   edge {0:F1} mm; tighten {1:F2} ms; pulled over 1 mm: {2}, most {3:F1} mm", len / ln * 1000, sw.Elapsed.TotalMilliseconds / 50, pull.Count(x => x > .001f), pull.Max() * 1000);
            g.T = (Vector3[])g.S.Clone(); for (int i = 0; i < g.T.Length; i++) { int j; if (node.TryGetValue(g.Weld[i], out j)) g.T[i] -= nrm[j] * pull[j]; }
        }
        foreach (bool tight in new[] { false, true }) foreach (int rounds in new[] { 1, 2 })
        {
            Vector3[] H = null; var t = new List<double>(); var part = new[] { new List<double>(), new List<double>(), new List<double>() };
            for (int rep = 0; rep < 60; rep++)
            {
                H = (Vector3[])S.Clone(); var sw = System.Diagnostics.Stopwatch.StartNew(); sheet.Set(S, M); part[0].Add(sw.Elapsed.TotalMilliseconds);
                if (Environment.GetEnvironmentVariable("SPREAD") != null) foreach (G g in gs) g.Wall.Pose(tight ? g.T : g.S, true); else C2HostParallel.For(gs.Count, gs.Count, (x, y, c) => { for (int k = x; k < y; k++) gs[k].Wall.Pose(tight ? gs[k].T : gs[k].S); }); part[1].Add(sw.Elapsed.TotalMilliseconds);
                for (int q = 0; q < rounds; q++) foreach (G g in gs) g.Wall.Hold(tight ? g.T : g.S); part[2].Add(sw.Elapsed.TotalMilliseconds);
                sheet.Spread(); for (int q = 0; q < sheet.Rows.Length; q++) H[sheet.Rows[q]] += sheet.Push(sheet.PointOf[q]); t.Add(sw.Elapsed.TotalMilliseconds);
            }
            if (rounds == 1) { ulong hash = 14695981039346656037UL; foreach (Vector3 h in H) foreach (float f in new[] { h.x, h.y, h.z }) hash = (hash ^ (uint)BitConverter.ToInt32(BitConverter.GetBytes(f), 0)) * 1099511628211UL; foreach (var l in part) l.Sort(); Console.WriteLine("   set {0:F2}, with pose {1:F2}, with hold {2:F2} ms (medians); result {3:x8}", part[0][30], part[1][30], part[2][30], (uint)(hash ^ hash >> 32)); }
            t.Sort(); float[] mv = rows.Select(r => (H[r] - S[r]).magnitude * 1000).OrderBy(x => x).ToArray();
            Console.WriteLine("wall x{0}{1}: {2:F2} ms (worst {6:F2}), skin moved median {3:F2} 95% {4:F2} most {5:F1} mm", rounds, tight ? " tight" : "", t[30], mv[mv.Length / 2], mv[mv.Length * 95 / 100], mv.Last(), t.Last());
            Out("H" + (tight ? "t" : "") + rounds, H); if (tight) for (int k = 0; k < gs.Count; k++) Out("T" + k, gs[k].T);
        }
        // The same with vector instructions, on one thread and on several.
        var pool = new C2WorkerPool(2, "test "); float[] alone = null; foreach (bool tight in new[] { false, true }) foreach (bool threads in new[] { false, true })
        {
            Vector3[] H = (Vector3[])S.Clone(); sheet.Set(S, M); foreach (G g in gs) g.Wall.Pose(tight ? g.T : g.S); foreach (G g in gs) g.Wall.Hold(tight ? g.T : g.S); sheet.Spread(); for (int q = 0; q < sheet.Rows.Length; q++) H[sheet.Rows[q]] += sheet.Push(sheet.PointOf[q]); float[] deep = (float[])sheet.Depth.Clone();
            float[][] cloth = gs.Select(g => (tight ? g.T : g.S).SelectMany(v => new[] { v.x, v.y, v.z, 0f }).ToArray()).ToArray(); var part = new[] { new List<double>(), new List<double>(), new List<double>(), new List<double>() }; float[] flat = null;
            Vector3[] back = new Vector3[n]; bool moves = false;
            for (int rep = 0; rep < 60; rep++)
            {
                var sw = System.Diagnostics.Stopwatch.StartNew(); sheet.SetFast(W, X, Y, Z, del, un); part[0].Add(sw.Elapsed.TotalMilliseconds); if (threads) { int next = 0; C2HostParallel.For(gs.Count, gs.Count, (x, y, c) => { for (int k; (k = System.Threading.Interlocked.Increment(ref next) - 1) < gs.Count; ) gs[k].Wall.PoseFast(cloth[k]); }); } else for (int k = 0; k < gs.Count; k++) gs[k].Wall.PoseFast(cloth[k]); part[1].Add(sw.Elapsed.TotalMilliseconds);
                for (int k = 0; k < gs.Count; k++) gs[k].Wall.HoldFast(cloth[k], threads ? pool : null); part[2].Add(sw.Elapsed.TotalMilliseconds); sheet.SpreadFast(); moves = sheet.BackFast(X, Y, Z, back); part[3].Add(sw.Elapsed.TotalMilliseconds);
            }
            double far = 0, dd = 0; int over = 0; flat = sheet.Normal4; for (int q = 0; q < sheet.Rows.Length; q++) { int i = sheet.PointOf[q]; Vector3 f = S[sheet.Rows[q]] + new Vector3(flat[i * 4], flat[i * 4 + 1], flat[i * 4 + 2]) * -sheet.Depth[i]; double gone = Math.Max((f - H[sheet.Rows[q]]).magnitude, (S[sheet.Rows[q]] + Fw(sheet.Rows[q], back[sheet.Rows[q]]) - H[sheet.Rows[q]]).magnitude) * 1000; far = Math.Max(far, gone); if (!(gone < .1)) over++; dd = Math.Max(dd, Math.Abs(sheet.Depth[i] - deep[i]) * 1000); }
            if (Environment.GetEnvironmentVariable("PARTS") != null) for (int k = 0; k < gs.Count; k++)
            {
                sheet.SetFast(W, X, Y, Z, del, un); gs[k].Wall.PoseFast(cloth[k]); int rays, cells, fours; gs[k].Wall.Count(out rays, out cells, out fours); double best = 9e9, all = 9e9;
                for (int rep = 0; rep < 40; rep++) { Array.Clear(sheet.Depth, 0, sheet.Depth.Length); var sw = System.Diagnostics.Stopwatch.StartNew(); gs[k].Wall.PoseFast(cloth[k]); all = Math.Min(all, sw.Elapsed.TotalMilliseconds); sw = System.Diagnostics.Stopwatch.StartNew(); gs[k].Wall.HoldFast(cloth[k]); best = Math.Min(best, sw.Elapsed.TotalMilliseconds); }
                Console.WriteLine("garment {0}: pose {1:F2} hold {2:F2} ms; {3} rays, {4:F1} cells and {5:F1} fours each; {6} points", k, all, best, rays, (double)cells / rays, (double)fours / rays, gs[k].Wall.Points);
            }
            if (!threads) alone = back.SelectMany(v => new[] { v.x, v.y, v.z }).ToArray(); else { float[] now = back.SelectMany(v => new[] { v.x, v.y, v.z }).ToArray(); int off = 0; for (int q = 0; q < now.Length; q++) if (now[q] != alone[q]) off++; Console.WriteLine("several threads: " + off + " numbers differ from one thread's"); }
            foreach (var l in part) l.Sort(); Console.WriteLine((threads ? "THREADS " : "") + "VECTORS{0}: set {1:F2}, with pose {2:F2}, with hold {3:F2}, with spread {4:F2} ms; apart at most {5:F4} mm, depth {6:F4} mm, over .1 mm: {7}", tight ? " tight" : "", part[0][30], part[1][30], part[2][30], part[3][30], far, dd, over);
        }
        return 0;
    }
}
