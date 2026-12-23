// The cloth loops in the game's Mono: the ones with Unity's vectors (as they were) against C2ClothMath. sh tests/cloth.sh
using System; using System.Diagnostics; using UnityEngine;
namespace StudioSoftBody
{
    static class C2Vectors { internal static bool On; internal static void Start() { On = (Mono.Simd.SimdRuntime.AccelMode & Mono.Simd.AccelMode.SSE2) != 0; } }
    static class ClothHarness
    {
        const int N = 20331, M = 13000, B = 40; static System.Random r = new System.Random(5);
        static float R(float a) { return (float)(r.NextDouble() * 2 - 1) * a; }
        static Vector3 V(float a) { return new Vector3(R(a), R(a), R(a)); }
        static Vector3[] D = new Vector3[N], BO = new Vector3[N], BL = new Vector3[N], N0 = new Vector3[N], N1 = new Vector3[N], W = new Vector3[N], X = new Vector3[N], Y = new Vector3[N], Z = new Vector3[N];
        static int[] ids = new int[M], near = new int[M * 4]; static float[] share = new float[M * 4], gap0 = new float[M], gap0m = new float[M]; static bool[] direct = new bool[M];
        static Vector3[] GO = new Vector3[M], GN = new Vector3[M], place = new Vector3[M], off = new Vector3[M], tf = new Vector3[M], tt = new Vector3[M], vo = new Vector3[M], no = new Vector3[M];
        static BoneWeight[] bw = new BoneWeight[M]; static Matrix4x4[] mats = new Matrix4x4[B]; static Matrix4x4 to, back; static float scale = .95f;
        static Matrix4x4 Turn(Vector3 axis, float a, float s, Vector3 t)
        {
            axis = axis.normalized; float c = (float)Math.Cos(a), q = (float)Math.Sin(a), x = axis.x, y = axis.y, z = axis.z, i = 1 - c; Matrix4x4 m = Matrix4x4.identity;
            m.m00 = (c + x * x * i) * s; m.m01 = (x * y * i - z * q) * s; m.m02 = (x * z * i + y * q) * s; m.m10 = (y * x * i + z * q) * s; m.m11 = (c + y * y * i) * s; m.m12 = (y * z * i - x * q) * s;
            m.m20 = (z * x * i - y * q) * s; m.m21 = (z * y * i + x * q) * s; m.m22 = (c + z * z * i) * s; m.m03 = t.x; m.m13 = t.y; m.m23 = t.z; return m;
        }
        static Vector3 Forward(int i, Vector3 l) { Vector3 x = X[i], y = Y[i], z = Z[i]; return new Vector3(x.x * l.x + y.x * l.y + z.x * l.z, x.y * l.x + y.y * l.y + z.y * l.z, x.z * l.x + y.z * l.y + z.z * l.z); }
        static Matrix4x4 Weighted(BoneWeight w) { Matrix4x4 v = new Matrix4x4(); Add(ref v, w.boneIndex0, w.weight0); Add(ref v, w.boneIndex1, w.weight1); Add(ref v, w.boneIndex2, w.weight2); Add(ref v, w.boneIndex3, w.weight3); return v; }
        static void Add(ref Matrix4x4 v, int index, float w)
        {
            if (w <= 0f) return; Matrix4x4 m = mats[index]; v.m00 += m.m00 * w; v.m01 += m.m01 * w; v.m02 += m.m02 * w; v.m03 += m.m03 * w; v.m10 += m.m10 * w; v.m11 += m.m11 * w; v.m12 += m.m12 * w; v.m13 += m.m13 * w;
            v.m20 += m.m20 * w; v.m21 += m.m21 * w; v.m22 += m.m22 * w; v.m23 += m.m23 * w; v.m33 += w;
        }
        static float SkinGap(int k, Vector3 p, out Vector3 normal)
        {
            float gap = 0f, sum = 0f; normal = Vector3.zero; int o = k * 4;
            for (int j = 0; j < 4; j++)
            {
                float s = share[o + j]; if (s <= 0f) continue; int b = near[o + j]; Vector3 skin = W[b]; skin += Forward(b, D[b]);
                Vector3 n = Forward(b, N1[b]); float len = n.magnitude; if (len < 1e-8f) continue; n /= len; gap += s * Vector3.Dot(p - skin, n); normal += s * n; sum += s;
            }
            if (sum <= 0f) return 0f; normal = normal.sqrMagnitude > 1e-12f ? normal.normalized : Vector3.zero; return gap / sum;
        }
        static bool Inverse(Matrix4x4 map, Vector3 w, out Vector3 local)
        {
            Vector3 x = new Vector3(map.m00, map.m10, map.m20), y = new Vector3(map.m01, map.m11, map.m21), z = new Vector3(map.m02, map.m12, map.m22), c = Vector3.Cross(y, z); float d = Vector3.Dot(x, c);
            local = new Vector3(Vector3.Dot(w, c) / d, Vector3.Dot(w, Vector3.Cross(z, x)) / d, Vector3.Dot(w, Vector3.Cross(x, y)) / d); return true;
        }
        static bool OldFull(int k, out Vector3 w, out Matrix4x4 map)
        {
            w = Vector3.zero; map = new Matrix4x4(); Vector3 n; for (int j = 0; j < 4; j++) { float s = share[k * 4 + j]; int b = near[k * 4 + j]; if (s > 0f) w += Forward(b, D[b]) * s; }
            if (!(w.sqrMagnitude > 1e-12f)) return false;
            map = Weighted(bw[k]); float g0 = gap0[k], need = g0 > -.001f ? Mathf.Max(g0, 0f) + .0006f : g0; float g1 = SkinGap(k, map.MultiplyPoint3x4(GO[k]) + w, out n);
            if (g1 < need && n != Vector3.zero) w += n * Mathf.Min(need - g1, .03f); return true;
        }
        static void OldDirect(int start, int end)
        {
            float tiny = 1e-6f / scale, most = .2f / scale, clear = .0006f / scale, inside = .001f / scale, step = .03f / scale;
            for (int k = start; k < end; k++)
            {
                int o = k * 4; Vector3 off_ = Vector3.zero, from = Vector3.zero, t = Vector3.zero, local = Vector3.zero;
                for (int j = 0; j < 4; j++) { float s = share[o + j]; if (s <= 0f) continue; int b = near[o + j]; off_ += D[b] * s; from += N0[b] * s; t += N1[b] * s; }
                tf[k] = back.MultiplyVector(from); tt[k] = back.MultiplyVector(t);
                if (off_.sqrMagnitude > tiny * tiny && off_.sqrMagnitude < most * most)
                {
                    if (!direct[k]) { Vector3 w; Matrix4x4 m; if (OldFull(k, out w, out m)) Inverse(m, w, out local); }
                    else
                    {
                        Vector3 p = place[k] + off_, normal = Vector3.zero; float gap = 0f, sum = 0f;
                        for (int j = 0; j < 4; j++) { float s = share[o + j]; if (s <= 0f) continue; int b = near[o + j]; Vector3 nb = N1[b]; float l = nb.magnitude; if (l < 1e-8f) continue; nb /= l; gap += s * Vector3.Dot(p - BO[b] - BL[b] - D[b], nb); normal += nb * s; sum += s; }
                        if (sum > 0f) { gap /= sum; float g0 = gap0m[k], need = g0 > -inside ? Mathf.Max(g0, 0f) + clear : g0; if (gap < need && normal.sqrMagnitude > 1e-12f) off_ += normal.normalized * Mathf.Min(need - gap, step); }
                        local = back.MultiplyVector(off_);
                    }
                }
                off[k] = local;
            }
        }
        static Vector3 RotateFromTo(Vector3 from, Vector3 t, Vector3 n)
        {
            from = from.normalized; t = t.normalized; n = n.normalized; float c = Vector3.Dot(from, t); Vector3 v = Vector3.Cross(from, t); return n * c + Vector3.Cross(v, n) + v * (Vector3.Dot(v, n) / (1f + c));
        }
        static void OldWeld() { for (int v = 0; v < M; v++) { vo[v] = GO[v] + off[v]; no[v] = RotateFromTo(tf[v], tt[v], GN[v]) * GN[v].magnitude; } }
        // C2ClothLanes against the plain loops.
        static void Lanes(C2ClothMath q, Vector3[] fn)
        {
            C2Vectors.Start(); Console.WriteLine("vectors " + (C2Vectors.On ? "on" : "OFF")); if (!C2Vectors.On) return;
            BoneWeight[] sw = new BoneWeight[N]; int[] rev = new int[B], frame = new int[N], seen = new int[N], mrev = new int[N]; bool[] ok = new bool[N]; Vector3[] w = new Vector3[N], ax = new Vector3[N], ay = new Vector3[N], az = new Vector3[N]; for (int i = 0; i < B; ++i) rev[i] = 3;
            for (int i = 0; i < N; ++i) { BoneWeight a = new BoneWeight(); a.boneIndex0 = r.Next(B); a.boneIndex1 = r.Next(B); a.boneIndex2 = r.Next(B); a.boneIndex3 = r.Next(B); a.weight0 = .4f; a.weight1 = i % 3 == 0 ? 0f : .3f; a.weight2 = i % 3 == 0 ? .6f : .2f; a.weight3 = i % 3 == 0 ? 0f : .1f; sw[i] = a; }
            bool good = true; double t = Time(delegate { for (int i = 0; i < N; ++i) seen[i] = frame[i] = mrev[i] = -1; good &= C2ClothLanes.Skin(mats, rev, 2, 5, sw, BO, BL, frame, seen, mrev, ok, w, ax, ay, az, 0, N); }); float far = 0f;
            for (int i = 0; i < N; ++i) { Matrix4x4 m = Weighted(sw[i]); far = Math.Max(far, (m.MultiplyPoint3x4(BO[i] + BL[i]) - w[i]).magnitude); far = Math.Max(far, (new Vector3(m.m00, m.m10, m.m20) - ax[i]).magnitude + (new Vector3(m.m01, m.m11, m.m21) - ay[i]).magnitude + (new Vector3(m.m02, m.m12, m.m22) - az[i]).magnitude); if (frame[i] != 3 || seen[i] != 5 || mrev[i] != 3 || !ok[i]) far = 9f; }
            {   // the detailed skin: 11283 rows cut from faces of the first 9048
                int F = 9048, A = N - F; int[] corner = new int[A * 3]; float[] near3 = new float[A * 3]; for (int i = 0; i < A; ++i) { int at = r.Next(F - 3); float u = (float)r.NextDouble() * .5f, v = (float)r.NextDouble() * .5f; for (int k = 0; k < 3; ++k) corner[i * 3 + k] = at + k; near3[i * 3] = u; near3[i * 3 + 1] = v; near3[i * 3 + 2] = 1f - u - v; }
                Vector3[] w1 = (Vector3[])w.Clone(), w2 = (Vector3[])w.Clone(), base1 = new Vector3[N], base2 = new Vector3[N]; float[] cor = new float[N * 3], tr = new float[N * 3]; float drift = 0f, d2 = 0f, off_ = 0f, off2 = 0f; bool ok1 = true, ok2 = true;
                double t2 = Time(delegate { ok1 &= C2ClothLanes.Refined(mats, rev, 2, 5, sw, BO, BL, F, corner, near3, frame, seen, mrev, ok, w1, ax, ay, az, cor, tr, 0, A, out drift); }), t3 = Time(delegate { ok2 &= C2ClothLanes.Rebase(cor, tr, BL, base1, w1, ax, ay, az, F, 0, A); });
                for (int i = 0; i < A; ++i)
                {
                    int v = F + i; Matrix4x4 m = Weighted(sw[v]); Vector3 pos = m.MultiplyPoint3x4(BO[v] + BL[v]), goal = w2[corner[i * 3]] * near3[i * 3] + w2[corner[i * 3 + 1]] * near3[i * 3 + 1] + w2[corner[i * 3 + 2]] * near3[i * 3 + 2], fix; Inverse(m, goal - pos, out fix); Vector3 b = BO[v] + fix;
                    d2 = Math.Max(d2, Math.Max(Math.Abs(fix.x), Math.Max(Math.Abs(fix.y), Math.Abs(fix.z)))); off_ = Math.Max(off_, (b - base1[v]).magnitude); off2 = Math.Max(off2, (m.MultiplyPoint3x4(b + BL[v]) - w1[v]).magnitude);
                }
                Console.WriteLine("VECTORS detailed skin of {0} rows: {1:F2} + {2:F2} ms, good {3}; place at rest apart {4:F5} mm, posed {5:F5} mm, drift {6:F5} for {7:F5}", A, t2, t3, ok1 && ok2, off_ * 1000, off2 * 1000, drift, d2);
            }
            Vector3 keep = w[77]; w[77] = Vector3.one * 5f; frame[78] = -1; seen[77] = 4; C2ClothLanes.Skin(mats, rev, 2, 5, sw, BO, BL, frame, seen, mrev, ok, w, ax, ay, az, 0, N); bool cached = w[77] == Vector3.one * 5f; w[77] = keep;
            Matrix4x4 was = mats[9]; for (int i = 0; i < N; ++i) seen[i] = frame[i] = mrev[i] = -1;
            for (int i = 0; i < N; ++i) if (sw[i].weight1 == 0f) { sw[i].boneIndex2 = sw[i].boneIndex0; } Matrix4x4 was4 = mats[4]; mats[4] = new Matrix4x4(); bool zero = C2ClothLanes.Skin(mats, rev, 2, 7, sw, BO, BL, frame, seen, mrev, ok, w, ax, ay, az, 0, N);
            mats[4] = was4; mats[9].m01 = float.NaN; for (int i = 0; i < N; ++i) seen[i] = frame[i] = mrev[i] = -1; bool nan = C2ClothLanes.Skin(mats, rev, 2, 8, sw, BO, BL, frame, seen, mrev, ok, w, ax, ay, az, 0, N); mats[9] = was;
            Console.WriteLine("VECTORS skin of {0} rows: {1:F2} ms, good {2}; apart at most {3:F6} mm; unmoved rows kept {4}; a flat bone found {5}, not a number found {6}", N, t, good, far * 1000, cached, !zero, !nan);
        }
        static double Time(Action a) { var l = new System.Collections.Generic.List<double>(); for (int i = 0; i < 40; ++i) { Stopwatch s = Stopwatch.StartNew(); a(); l.Add(s.Elapsed.TotalMilliseconds); } l.Sort(); return l[10]; }
        static float Worst(Vector3[] a, Vector3[] b) { float w = 0f; for (int i = 0; i < a.Length; ++i) { float d = (a[i] - b[i]).magnitude; if (!(d <= w)) w = d; } return w; }
        static int Main(string[] args)
        {
            for (int i = 0; i < B; ++i) mats[i] = Turn(V(1f) + Vector3.up * .1f, R(.6f), scale, V(.3f) + new Vector3(0f, 1f, 0f));
            for (int i = 0; i < N; ++i)
            {
                BO[i] = V(.5f); BL[i] = V(.005f); D[i] = i % 9 == 0 ? Vector3.zero : V(.012f); N0[i] = (V(1f) + Vector3.up * 2f).normalized; N1[i] = (N0[i] + V(.15f)).normalized * (i % 5 == 0 ? 1.01f : 1f);
                Matrix4x4 m = mats[i * B / N]; X[i] = new Vector3(m.m00, m.m10, m.m20); Y[i] = new Vector3(m.m01, m.m11, m.m21); Z[i] = new Vector3(m.m02, m.m12, m.m22); W[i] = m.MultiplyPoint3x4(BO[i] + BL[i]);
            }
            to = Turn(new Vector3(1f, 0f, 0f), 1.5707963f, 1f, new Vector3(0f, 1f, 0f)); back = Turn(new Vector3(1f, 0f, 0f), -1.5707963f, 1f, Vector3.zero);
            for (int k = 0; k < M; ++k)
            {
                ids[k] = k; int c = (int)((long)k * (N - 12) / M); float all = 0f; for (int j = 0; j < 4; ++j) { near[k * 4 + j] = c + r.Next(12); all += share[k * 4 + j] = (float)r.NextDouble() + .05f; } for (int j = 0; j < 4; ++j) share[k * 4 + j] /= all;
                direct[k] = r.NextDouble() < .78; gap0[k] = R(.003f); gap0m[k] = R(.003f); int b = near[k * 4]; place[k] = BO[b] + BL[b] + N0[b] * .002f; GO[k] = back.MultiplyVector(place[k] - new Vector3(0f, 1f, 0f)); GN[k] = V(1f).normalized;
                BoneWeight w = new BoneWeight(); w.boneIndex0 = c * B / N; w.boneIndex1 = r.Next(B); w.weight0 = .7f; w.weight1 = .3f; bw[k] = w;
            }
            C2ClothMath q = new C2ClothMath { Delta = D, Rest = BO, Blend = BL, Normal0 = N0, Normal1 = N1, World = W, AxisX = X, AxisY = Y, AxisZ = Z, Ids = ids, Body = near, Share = share, Gap0 = gap0, Gap0m = gap0m, Direct = direct, Original = GO, Place = place, FromSkin = C2ClothMath.Of(back), ToSkin = C2ClothMath.Of(to), Scale = scale, Most = .2f, Clearance = .0006f, Offset = new Vector3[M], TurnFrom = new Vector3[M], TurnTo = new Vector3[M] };
            q.SetWeights(bw, B); for (int i = 0; i < B; ++i) q.SetBone(i, mats[i]); int[] heads = C2ClothMath.HeadsOf(ids, ids); Vector3[] vn = new Vector3[M], nn = new Vector3[M];
            double a0 = Time(delegate { OldDirect(0, M); }), a1 = Time(delegate { q.DirectRows(0, M); }), b0 = Time(OldWeld), b1 = Time(delegate { C2ClothMath.WeldRows(heads, q.Offset, q.TurnFrom, q.TurnTo, GO, GN, vn, nn, 0, M); });
            Console.WriteLine("FOLLOW {0} points, 22% the full way, one thread: {1:F2} ms -> {2:F2} ms; apart at most {3:F6} mm", M, a0, a1, Worst(off, q.Offset) * 1000);
            Console.WriteLine("WELD and turn: {0:F2} ms -> {1:F2} ms; apart at most {2:F6} mm, normals {3:F6}", b0, b1, Worst(vo, vn) * 1000, Worst(no, nn));
            Vector3[] fo = new Vector3[M], fn = new Vector3[M];
            double f0 = Time(delegate { for (int k = 0; k < M; ++k) { Vector3 w; Matrix4x4 m; OldFull(k, out w, out m); fo[k] = w; } }), f1 = Time(delegate { for (int k = 0; k < M; ++k) { C2ClothMath.Map m; float x, y, z; q.Full(k, out m, out x, out y, out z); fn[k] = new Vector3(x, y, z); } });
            Console.WriteLine("FULL WAY all points: {0:F2} ms -> {1:F2} ms; apart at most {2:F6} mm", f0, f1, Worst(fo, fn) * 1000);
            Lanes(q, fn);
            double p = Time(delegate { for (int i = 0; i < 20; ++i) C2HostParallel.For(1600, 4, delegate (int s, int e, int c) { }); }) / 20; Console.WriteLine("an empty handover to the workers: {0:F4} ms", p);
            return 0;
        }
    }
}
