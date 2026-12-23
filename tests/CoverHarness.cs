// The skin between a garment's points (C2ClothCover) on skin and clothes copied from Studio (softbody-video/knee2, knee_dump2.py): sh tests/cover.sh
// Writes each garment as the plugin makes it, without and with it, for softbody-video/butt/cover_check.py.
using System; using System.Collections.Generic; using System.Diagnostics; using System.IO; using System.Linq; using UnityEngine;
namespace StudioSoftBody
{
    static class CoverHarness
    {
        static string D; static float[] F(string n) { byte[] b = File.ReadAllBytes(D + n); float[] f = new float[b.Length / 4]; Buffer.BlockCopy(b, 0, f, 0, b.Length); return f; }
        static int[] I(string n) { byte[] b = File.ReadAllBytes(D + n); int[] f = new int[b.Length / 4]; Buffer.BlockCopy(b, 0, f, 0, b.Length); return f; }
        static Vector3[] V(string n) { float[] f = F(n); Vector3[] v = new Vector3[f.Length / 3]; for (int i = 0; i < v.Length; i++) v[i] = new Vector3(f[i * 3], f[i * 3 + 1], f[i * 3 + 2]); return v; }
        static void Out(string n, Vector3[] v) { float[] f = new float[v.Length * 3]; for (int i = 0; i < v.Length; i++) { f[i * 3] = v[i].x; f[i * 3 + 1] = v[i].y; f[i * 3 + 2] = v[i].z; } byte[] b = new byte[f.Length * 4]; Buffer.BlockCopy(f, 0, b, 0, b.Length); File.WriteAllBytes(D + n, b); }
        static Matrix4x4 M(float[] f, int i) { i *= 12; Matrix4x4 m = Matrix4x4.identity; m.m00 = f[i]; m.m01 = f[i + 1]; m.m02 = f[i + 2]; m.m03 = f[i + 3]; m.m10 = f[i + 4]; m.m11 = f[i + 5]; m.m12 = f[i + 6]; m.m13 = f[i + 7]; m.m20 = f[i + 8]; m.m21 = f[i + 9]; m.m22 = f[i + 10]; m.m23 = f[i + 11]; return m; }
        sealed class G { public int Q; public string Name; public Vector3[] P, N, To, From, Vs, Ns; public int[] Tri, Weld, Head, Af; public C2ClothMath L; public C2ClothCover C; public List<double> Old = new List<double>(), New = new List<double>(); }
        static int Main(string[] a)
        {
            D = a[0] + "/"; string[] info = File.ReadAllText(D + "info.txt").Split('\n'); int frames = int.Parse(info.Last().Split(' ')[1]); float stress = a.Length > 1 ? float.Parse(a[1], System.Globalization.CultureInfo.InvariantCulture) : 1f;
            Vector3[] bn = V("b_OriginalNormals"), bo = V("b_OriginalVertices"); int[] reg = I("b_Region"), sparse = I("b_SparseRows"); List<G> gs = new List<G>(); List<double> all = new List<double>(), allOld = new List<double>();
            Vector3[] blend0 = V("f00_BlendOffset"); int n = bo.Length;
            foreach (string line in info)
            {
                string[] w = line.Split(' '); int q; if (!int.TryParse(w[0], out q) || !File.Exists(D + "g" + q + "_Place")) continue; string p = "g" + q + "_"; Matrix4x4 to = M(F(p + "ToSkin"), 0), from = M(F(p + "FromSkin"), 0);
                G g = new G { Q = q, Name = w[1], P = V(p + "OriginalVertices"), N = V(p + "OriginalNormals"), Tri = I(p + "Triangles"), Weld = I(p + "Weld") }; int[] ids = I(p + "Ids"), ba = I(p + "BoneAt"); float[] bs = F(p + "BoneShare"); int bound = ids.Length;
                BoneWeight[] bw = new BoneWeight[g.P.Length]; for (int i = 0; i < bw.Length; i++) { bw[i].boneIndex0 = ba[i * 4]; bw[i].boneIndex1 = ba[i * 4 + 1]; bw[i].boneIndex2 = ba[i * 4 + 2]; bw[i].boneIndex3 = ba[i * 4 + 3]; bw[i].weight0 = bs[i * 4]; bw[i].weight1 = bs[i * 4 + 1]; bw[i].weight2 = bs[i * 4 + 2]; bw[i].weight3 = bs[i * 4 + 3]; }
                g.L = new C2ClothMath { Ids = ids, Body = I(p + "Body"), Share = F(p + "Weight"), Gap0m = F(p + "Gap0m"), Place = V(p + "Place"), Direct = I(p + "Direct").Select(x => x > 0).ToArray(), Original = g.P, Offset = new Vector3[bound], TurnFrom = new Vector3[bound], TurnTo = new Vector3[bound], ToSkin = C2ClothMath.Of(to), FromSkin = C2ClothMath.Of(from), Most = .2f, Clearance = .0006f };
                g.L.Gap0 = (float[])g.L.Gap0m.Clone(); foreach (string s in new[] { "scale" }) g.L.Scale = float.Parse(w[Array.IndexOf(w, s) + 1], System.Globalization.CultureInfo.InvariantCulture);
                g.L.SetWeights(bw, F("f00_g" + q + "_Bones").Length / 12); g.Head = C2ClothMath.HeadsOf(ids, g.Weld); g.Vs = new Vector3[g.P.Length]; g.Ns = new Vector3[g.P.Length]; g.To = g.L.TurnTo; g.From = g.L.TurnFrom;
                List<int> af = new List<int>(); for (int t = 0; t < g.Tri.Length; t += 3) if (g.Head[g.Tri[t]] >= 0 || g.Head[g.Tri[t + 1]] >= 0 || g.Head[g.Tri[t + 2]] >= 0) af.Add(t); g.Af = af.ToArray();
                Vector3[] skin = new Vector3[n], cloth = new Vector3[g.P.Length]; List<int> rows = new List<int>(); for (int r = 0; r < n; r++) if (reg[r] != 1 && reg[r] != 5 && reg[r] != 6) { skin[r] = bo[r] + blend0[r]; rows.Add(r); }
                for (int v = 0; v < cloth.Length; v++) cloth[v] = to.MultiplyPoint3x4(g.P[v]); Stopwatch sw = Stopwatch.StartNew(); g.C = C2ClothCover.Build(skin, bn, rows, cloth, g.Tri, g.Af, g.Head, bound);
                Console.WriteLine("{0,-14} holds {1,5} skin points (looked at {2}), tied in {3:F0} ms", g.Name, g.C == null ? 0 : g.C.Row.Length, rows.Count, sw.Elapsed.TotalMilliseconds); gs.Add(g);
            }
            for (int f = 0; f < frames; f++)
            {
                string p = "f" + f.ToString("00") + "_"; Vector3[] d = V(p + "DisplayedDelta"), n1 = V(p + "UploadedNormals"), rest = V(p + "BodyMesh"), bl = V(p + "BlendOffset"), W = V(p + "World"), X = V(p + "AxisX"), Y = V(p + "AxisY"), Z = V(p + "AxisZ");
                for (int i = 0; i < n; i++) { rest[i] -= d[i]; d[i] *= stress; }
                foreach (G g in gs) { float[] bones = F(p + "g" + g.Q + "_Bones"); C2ClothMath L = g.L; for (int i = 0; i < bones.Length / 12; i++) L.SetBone(i, M(bones, i)); L.Delta = d; L.Rest = rest; L.Blend = bl; L.Normal0 = bn; L.Normal1 = n1; L.World = W; L.AxisX = X; L.AxisY = Y; L.AxisZ = Z; }
                for (int round = 0; round < 12; round++)
                {
                    double told = 0, tnew = 0;
                    foreach (G g in gs)
                    {
                        C2ClothMath L = g.L; int m = L.Ids.Length; Stopwatch sw = Stopwatch.StartNew(); C2HostParallel.For(m, C2HostParallel.ChunkCount(m * 4), (x, y, c) => L.DirectRows(x, y)); double t0 = sw.Elapsed.TotalMilliseconds;
                        if (round == 0) { C2ClothMath.WeldRows(g.Head, L.Offset, g.From, g.To, g.P, g.N, g.Vs, g.Ns, 0, g.P.Length); Out(p + "g" + g.Q + "_old", g.Vs); }
                        sw = Stopwatch.StartNew(); C2ClothCover cv = g.C;
                        if (cv != null) { bool[] any = new bool[C2HostParallel.MaxChunks]; C2HostParallel.For(cv.Row.Length, C2HostParallel.ChunkCount(cv.Row.Length), (x, y, c) => any[c] = cv.LackRows(L, x, y)); if (any.Any(x => x)) C2HostParallel.For(m, C2HostParallel.ChunkCount(m), (x, y, c) => cv.LiftRows(L, x, y)); }
                        double t1 = sw.Elapsed.TotalMilliseconds; told += t0; tnew += t1; if (round > 2) { g.Old.Add(t0); g.New.Add(t1); }
                        if (round == 0) { C2ClothMath.WeldRows(g.Head, L.Offset, g.From, g.To, g.P, g.N, g.Vs, g.Ns, 0, g.P.Length); Out(p + "g" + g.Q + "_new", g.Vs); }
                    }
                    if (round > 2) { allOld.Add(told); all.Add(tnew); }
                }
            }
            foreach (G g in gs) { g.Old.Sort(); g.New.Sort(); Console.WriteLine("{0,-14} follow {1:F3} ms, skin between its points {2:F3} ms", g.Name, g.Old[g.Old.Count / 2], g.New[g.New.Count / 2]); }
            all.Sort(); allOld.Sort(); Console.WriteLine("all clothes: follow {0:F2} ms, skin between {1:F2} ms a frame (medians)", allOld[allOld.Count / 2], all[all.Count / 2]); return 0;
        }
    }
}
