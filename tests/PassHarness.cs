// Clothes following with vector instructions (C2ClothPass) against the plain loops, on skin and clothes copied from Studio: sh tests/pass.sh
using System; using System.Collections.Generic; using System.Diagnostics; using System.IO; using System.Linq; using UnityEngine;
namespace StudioSoftBody
{
    static class C2Vectors { internal static bool On; internal static void Start() { On = (Mono.Simd.SimdRuntime.AccelMode & Mono.Simd.AccelMode.SSE2) != 0; } }
    static class PassHarness
    {
        static string D; static float[] F(string n) { byte[] b = File.ReadAllBytes(D + n); float[] f = new float[b.Length / 4]; Buffer.BlockCopy(b, 0, f, 0, b.Length); return f; }
        static int[] I(string n) { byte[] b = File.ReadAllBytes(D + n); int[] f = new int[b.Length / 4]; Buffer.BlockCopy(b, 0, f, 0, b.Length); return f; }
        static Vector3[] V(string n) { float[] f = F(n); Vector3[] v = new Vector3[f.Length / 3]; for (int i = 0; i < v.Length; i++) v[i] = new Vector3(f[i * 3], f[i * 3 + 1], f[i * 3 + 2]); return v; }
        static Matrix4x4 M(float[] f, int i) { i *= 12; Matrix4x4 m = Matrix4x4.identity; m.m00 = f[i]; m.m01 = f[i + 1]; m.m02 = f[i + 2]; m.m03 = f[i + 3]; m.m10 = f[i + 4]; m.m11 = f[i + 5]; m.m12 = f[i + 6]; m.m13 = f[i + 7]; m.m20 = f[i + 8]; m.m21 = f[i + 9]; m.m22 = f[i + 10]; m.m23 = f[i + 11]; return m; }
        static Matrix4x4 Weighted(Matrix4x4[] mats, BoneWeight w) { Matrix4x4 v = new Matrix4x4(); Add(mats, ref v, w.boneIndex0, w.weight0); Add(mats, ref v, w.boneIndex1, w.weight1); Add(mats, ref v, w.boneIndex2, w.weight2); Add(mats, ref v, w.boneIndex3, w.weight3); return v; }
        static void Add(Matrix4x4[] mats, ref Matrix4x4 v, int index, float w) { if (w <= 0f) return; Matrix4x4 m = mats[index]; for (int i = 0; i < 16; i++) v[i] += m[i] * w; }
        sealed class G
        {
            public int Q; public string Name; public bool Goes, Breasts; public Vector3[] P, N, V0, N0, V1, N1, World, In; public int[] Tri, Weld, Head, Af; public C2ClothMath L; public C2ClothCover C; public C2ClothPass Pass, Whole; public C2ClothShade Shade, Shade2; public C2ClothPass.Tight T; public BoneWeight[] W; public Matrix4x4[] Bones, Maps; public C2ClothMath.Map[] Map;
            public double Old, New; public float Far, Turn; public int Bad;
        }
        static C2ClothPass.Tight Span(G g)
        {   // as BuildGarmentSpan
            int n = g.L.Ids.Length; Dictionary<int, int> node = new Dictionary<int, int>(); List<int> first = new List<int>(); C2ClothPass.Tight t = new C2ClothPass.Tight { Node = new int[n] };
            for (int k = 0; k < n; k++) { int h = g.Weld[g.L.Ids[k]], i; if (!node.TryGetValue(h, out i)) { i = first.Count; node.Add(h, i); first.Add(k); } t.Node[k] = i; }
            List<int>[] next = first.Select(x => new List<int>()).ToArray(); double sum = 0; int count = 0;
            foreach (int f in g.Af) for (int q = 0; q < 3; q++) { int x = g.Tri[f + q], y = g.Tri[f + (q + 1) % 3], i, j; if (!node.TryGetValue(g.Weld[x], out i) || !node.TryGetValue(g.Weld[y], out j) || i == j) continue; float d = (g.P[x] - g.P[y]).magnitude; if (!(d <= C2ClothWall.Reach)) continue; if (!next[i].Contains(j)) next[i].Add(j); if (!next[j].Contains(i)) next[j].Add(i); sum += d; count++; }
            List<int> all = new List<int>(); t.NextStart = new int[next.Length + 1]; for (int i = 0; i < next.Length; i++) { all.AddRange(next[i]); t.NextStart[i + 1] = all.Count; } t.Next = all.ToArray(); t.First = first.ToArray(); t.Edge = count > 0 ? (float)(sum / count) : .01f; t.Way = new float[next.Length]; t.Work = new float[next.Length]; t.Pull = new float[next.Length]; return t;
        }
        static bool Plain(G g, bool direct, Vector3[] vo, Vector3[] no)
        {
            C2ClothMath q = g.L; int n = q.Ids.Length; bool any = false;
            if (direct) { if (!q.DirectRows(0, n)) return false; if (g.C != null && g.C.LackRows(q, 0, g.C.Row.Length)) g.C.LiftRows(q, 0, n); C2ClothMath.WeldRows(g.Head, q.Offset, q.TurnFrom, q.TurnTo, g.P, g.N, vo, no, 0, g.P.Length); return true; }
            for (int k = 0; k < n; k++) any |= q.Full(k, out g.Map[k], out g.World[k].x, out g.World[k].y, out g.World[k].z); if (!any) return false;
            if (g.Breasts) { q.Ways(g.World, g.T.First, g.In, g.T.Way); C2ClothWall.Tighten(g.T.Way, g.T.NextStart, g.T.Next, g.T.Edge, g.T.Work, g.T.Pull); }
            if (!q.Backs(g.World, g.Map, g.T.Node, g.In, g.Breasts ? g.T.Pull : null)) return false; if (g.C != null && g.C.LackRows(q, 0, g.C.Row.Length)) g.C.LiftRows(q, 0, n);
            for (int v = 0; v < g.P.Length; v++) { int k = g.Head[v]; vo[v] = k < 0 ? g.P[v] : g.P[v] + q.Offset[k]; }
            foreach (int v in g.Shade.Touched) g.Maps[v] = Weighted(g.Bones, g.W[v]); g.Shade.Turn(g.Maps, g.P, g.N, vo, no); return true;
        }
        static bool Fast(G g, bool direct) { return direct ? g.Pass.Direct(g.C, g.P, g.N, g.V1, g.N1) : g.Whole.Full(g.Breasts ? g.T : null, g.C, g.Bones, g.P, g.N, g.V1, g.N1); }
        static int Main(string[] a)
        {
            C2Vectors.Start(); D = a[0] + "/"; string[] info = File.ReadAllText(D + "info.txt").Split('\n'); int frames = Math.Min(int.Parse(info.Last().Split(' ')[1]), a.Length > 2 ? int.Parse(a[2]) : 99); float stress = a.Length > 1 ? float.Parse(a[1], System.Globalization.CultureInfo.InvariantCulture) : 1f;
            Vector3[] bn = V("b_OriginalNormals"), bo = V("b_OriginalVertices"), blend0 = V("f00_BlendOffset"); int[] reg = I("b_Region"); int n = bo.Length; List<G> gs = new List<G>();
            foreach (string line in info)
            {
                string[] w = line.Split(' '); int q; if (!int.TryParse(w[0], out q) || !File.Exists(D + "g" + q + "_Ids")) continue; string p = "g" + q + "_"; bool goes = File.Exists(D + p + "Place");
                G g = new G { Q = q, Name = w[1], Goes = goes, Breasts = line.Contains("breasts True"), P = V(p + "OriginalVertices"), N = V(p + "OriginalNormals"), Tri = I(p + "Triangles"), Weld = I(p + "Weld") }; int[] ids = I(p + "Ids"), ba = I(p + "BoneAt"); float[] bs = F(p + "BoneShare"); int bound = ids.Length, vn = g.P.Length;
                g.W = new BoneWeight[vn]; for (int i = 0; i < vn; i++) { g.W[i].boneIndex0 = ba[i * 4]; g.W[i].boneIndex1 = ba[i * 4 + 1]; g.W[i].boneIndex2 = ba[i * 4 + 2]; g.W[i].boneIndex3 = ba[i * 4 + 3]; g.W[i].weight0 = bs[i * 4]; g.W[i].weight1 = bs[i * 4 + 1]; g.W[i].weight2 = bs[i * 4 + 2]; g.W[i].weight3 = bs[i * 4 + 3]; }
                Matrix4x4 to = goes ? M(F(p + "ToSkin"), 0) : Matrix4x4.identity, from = goes ? M(F(p + "FromSkin"), 0) : Matrix4x4.identity; float[] rest = new float[bound]; for (int k = 0; k < bound; k++) rest[k] = (k % 5 - 1) * .0007f;
                g.L = new C2ClothMath { Ids = ids, Body = I(p + "Body"), Share = F(p + "Weight"), Original = g.P, Offset = new Vector3[bound], TurnFrom = new Vector3[bound], TurnTo = new Vector3[bound], ToSkin = C2ClothMath.Of(to), FromSkin = C2ClothMath.Of(from), Most = .2f, Clearance = .0006f, Gap0 = rest };
                if (goes) { g.L.Gap0m = F(p + "Gap0m"); g.L.Place = V(p + "Place"); g.L.Direct = I(p + "Direct").Select(x => x > 0).ToArray(); g.L.Scale = float.Parse(w[Array.IndexOf(w, "scale") + 1], System.Globalization.CultureInfo.InvariantCulture); }
                int bones = F("f00_g" + q + "_Bones").Length / 12; g.L.SetWeights(g.W, bones); g.Bones = new Matrix4x4[bones]; g.Head = C2ClothMath.HeadsOf(ids, g.Weld); g.V0 = (Vector3[])g.P.Clone(); g.N0 = (Vector3[])g.N.Clone(); g.V1 = (Vector3[])g.P.Clone(); g.N1 = (Vector3[])g.N.Clone(); g.World = new Vector3[bound]; g.Map = new C2ClothMath.Map[bound]; g.Maps = new Matrix4x4[vn];
                List<int> af = new List<int>(); for (int t = 0; t < g.Tri.Length; t += 3) if (g.Head[g.Tri[t]] >= 0 || g.Head[g.Tri[t + 1]] >= 0 || g.Head[g.Tri[t + 2]] >= 0) af.Add(t); g.Af = af.ToArray();
                if (goes) { Vector3[] skin = new Vector3[n], cloth = new Vector3[vn]; List<int> rows = new List<int>(); for (int r = 0; r < n; r++) if (reg[r] != 1 && reg[r] != 5 && reg[r] != 6) { skin[r] = bo[r] + blend0[r]; rows.Add(r); } for (int v = 0; v < vn; v++) cloth[v] = to.MultiplyPoint3x4(g.P[v]); g.C = C2ClothCover.Build(skin, bn, rows, cloth, g.Tri, g.Af, g.Head, bound); }
                Dictionary<int, List<int>> sides = new Dictionary<int, List<int>>(); int[] sh = new int[vn]; for (int i = 0; i < vn; i++) { List<int> l; if (!sides.TryGetValue(g.Weld[i], out l)) sides.Add(g.Weld[i], l = new List<int>()); int h = -1; foreach (int k in l) if (h < 0 && Vector3.Dot(g.N[k], g.N[i]) > 0f) h = k; if (h < 0) { h = i; l.Add(i); } sh[i] = h; }
                g.T = Span(g); g.In = new Vector3[g.T.First.Length]; g.Shade = new C2ClothShade(g.Tri, g.Af, sh); g.Shade2 = new C2ClothShade(g.Tri, g.Af, sh); gs.Add(g);
            }
            double old = 0, now = 0; int rounds = 6;
            for (int f = 0; f < frames; f++)
            {
                string p = "f" + f.ToString("00") + "_"; Vector3[] d = V(p + "DisplayedDelta"), n1 = V(p + "UploadedNormals"), rest = V(p + "BodyMesh"), bl = V(p + "BlendOffset"), W = V(p + "World"), X = V(p + "AxisX"), Y = V(p + "AxisY"), Z = V(p + "AxisZ"); for (int i = 0; i < n; i++) { rest[i] -= d[i]; d[i] *= stress; }
                foreach (G g in gs)
                {
                    float[] bones = F(p + "g" + g.Q + "_Bones"); C2ClothMath L = g.L; for (int i = 0; i < g.Bones.Length; i++) L.SetBone(i, g.Bones[i] = M(bones, i)); L.Delta = d; L.Rest = rest; L.Blend = bl; L.Normal0 = bn; L.Normal1 = n1; L.World = W; L.AxisX = X; L.AxisY = Y; L.AxisZ = Z;
                    if (f == 0) for (int k = 0; k < L.Ids.Length; k++)
                    {   // SkinGap: how far over the skin it lies without soft motion
                        Vector3 at = Weighted(g.Bones, g.W[L.Ids[k]]).MultiplyPoint3x4(g.P[L.Ids[k]]); float gap = 0f, sum = 0f;
                        for (int j = k * 4; j < k * 4 + 4; j++) { float s = L.Share[j]; if (s <= 0f) continue; int b = L.Body[j]; Vector3 u = (X[b] * bn[b].x + Y[b] * bn[b].y + Z[b] * bn[b].z).normalized; gap += s * Vector3.Dot(at - W[b], u); sum += s; } L.Gap0[k] = sum > 0f ? gap / sum : 0f;
                    }
                    if (g.Whole == null) { int[] under = Enumerable.Range(0, L.Body.Length).Where(j => L.Share[j] > 0f).Select(j => L.Body[j]).Distinct().ToArray(); L.MidX = W[under[0]].x; L.MidY = W[under[0]].y; L.MidZ = W[under[0]].z; g.Pass = g.Goes ? new C2ClothPass(L, under, g.Head, null, g.W) : null; g.Whole = new C2ClothPass(L, under, g.Head, g.Shade2, g.W); }
                    for (int way = g.Goes ? 0 : 1; way < 2; way++)
                    {
                        bool went = false, goes = false; double t0 = 9e9, t1 = 9e9; if (way == 1) { Array.Copy(g.N, g.N0, g.N.Length); Array.Copy(g.N, g.N1, g.N.Length); }
                        for (int r = 0; r < rounds; r++) { Stopwatch s = Stopwatch.StartNew(); went = Plain(g, way == 0, g.V0, g.N0); t0 = Math.Min(t0, s.Elapsed.TotalMilliseconds); s = Stopwatch.StartNew(); goes = Fast(g, way == 0); t1 = Math.Min(t1, s.Elapsed.TotalMilliseconds); }
                        if (went != goes) g.Bad += 100000; if (!went) continue; if ((way == 0) == g.Goes) { g.Old += t0; g.New += t1; old += t0; now += t1; }
                        for (int v = 0; v < g.P.Length; v++) { float e = (g.V0[v] - g.V1[v]).magnitude, u = (g.N0[v] - g.N1[v]).magnitude; if ((way == 0) == g.Goes) { if (!(e <= g.Far)) g.Far = e; if (!(u <= g.Turn)) g.Turn = u; } if ((way == 0) == g.Goes && !(u < .01f) || !(e < 1e-5f)) { g.Bad++; if (Environment.GetEnvironmentVariable("SHOW") == g.Name && g.Bad < 14) Console.WriteLine("{0} way {1} v {2}: at rest {3} plain {4} fast {5}; moved {6:F4} mm, apart {7:F4} mm, bound {8} direct {9} seen by cover {10} at {11}", f, way, v, g.N[v].ToString("F3"), g.N0[v].ToString("F3"), g.N1[v].ToString("F3"), (g.V0[v] - g.P[v]).magnitude * 1000, e * 1000, g.Head[v], g.L.Direct != null && g.L.Direct[g.Head[v]], g.C != null ? g.C.Starts[g.Head[v] + 1] - g.C.Starts[g.Head[v]] : 0, (g.V1[v] - g.P[v]).ToString("F5") + (g.V0[v] - g.P[v]).ToString("F5")); } }
                        if (way == 1) foreach (int v in g.Shade.Touched) { float e = (g.Shade.Shown[v] - g.Shade2.Shown[v]).magnitude; if (!(e < 1e-5f)) g.Bad++; }
                    }
                }
            }
            foreach (G g in gs) Console.WriteLine("{0,-18} {1,5} points, {2,-6} {3:F3} -> {4:F3} ms a frame; apart at most {5:F5} mm, normals {6:F5}; beyond: {7}", g.Name, g.L.Ids.Length, g.Goes ? "direct" : "full", g.Old / frames, g.New / frames, g.Far * 1000, g.Turn, g.Bad);
            if (Environment.GetEnvironmentVariable("PARTS") != null) foreach (G g in gs)
            {
                string line = g.Name + " cover rows " + (g.C == null ? 0 : g.C.Row.Length) + " touched " + g.Shade.Touched.Length + " faces " + g.Af.Length + " nodes " + g.T.First.Length + " edge " + g.T.Edge.ToString("F4") + ":";
                Action<string, Action> time = (name, act) => { double best = 9e9; for (int r = 0; r < 30; r++) { Stopwatch s = Stopwatch.StartNew(); act(); best = Math.Min(best, s.Elapsed.TotalMilliseconds); } line += string.Format(" {0} {1:F3}", name, best); };
                if (g.Goes) { time("under", g.Pass.UnderMesh); time("rows", () => g.Pass.DirectRows()); if (g.C != null) { time("cover", () => { g.Pass.DirectRows(); g.Pass.Cover(g.C); }); C2ClothMath q = g.L; time("plaincover", () => { q.DirectRows(0, q.Ids.Length); }); time("+", () => { q.DirectRows(0, q.Ids.Length); if (g.C.LackRows(q, 0, g.C.Row.Length)) g.C.LiftRows(q, 0, q.Ids.Length); }); } time("weld", () => g.Pass.Weld(g.P, g.N, g.V1, g.N1)); }
                else { time("under", g.Whole.UnderWorld); time("follow", () => g.Whole.Follow()); time("pull", () => g.Whole.Pull(g.T)); time("tighten", () => C2ClothWall.Tighten(g.T.Way, g.T.NextStart, g.T.Next, g.T.Edge, g.T.Work, g.T.Pull)); time("back", () => g.Whole.Back()); time("turn", () => g.Whole.Turn(g.Bones, g.P, g.N, g.V1, g.N1)); }
                Console.WriteLine(line + " | direct " + (g.L.Direct == null ? 0 : g.L.Direct.Count(x => x)));
            }
            Console.WriteLine("all clothes on one thread: {0:F2} -> {1:F2} ms a frame, vectors {2}", old / frames, now / frames, C2Vectors.On); return 0;
        }
    }
}
