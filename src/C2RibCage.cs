using System;
using System.Collections.Generic;

namespace StudioSoftBody
{
    // The rib cage behind a breast: the chest as it would be without it. A smooth sheet (thin plate)
    // through the body skin around the breast, laid anew when that skin changes shape, so it follows
    // the pose and the body sliders. Nothing the breast is pressed with can push it past the sheet.
    // Kept as heights on a grid over the breast's base, which both the tissue and the skin look up.
    internal sealed class C2RibCage
    {
        internal static int Rings = 3, Samples = 56;       // rows of vertices around the breast it is fitted to, and how many of them
        internal static float Loosely = 2e-4f;             // how far it may miss them (folds and creases in the skin are not ribs)
        internal static float Cell = .01f, Beyond = .01f;  // grid step; how far past the samples it still holds
        internal static float Refit = .0003f;              // laid anew when a sample moved this much within the chest (metres)

        sealed class Side
        {
            internal int From, To;                 // solver nodes
            internal int[] Faces, At;              // breast skin faces (its base's direction), sampled body rows
            internal float Cx, Cy, Cz, Ox, Oy, Oz, Ux, Uy, Uz, Wx, Wy, Wz; // frame: middle, outward, two directions along the chest
            internal float[] Fitted; internal bool Ready;
            internal float U0, W0, U1, W1; internal int Nu, Nw; internal float[] H = new float[0]; internal float[] Now;
        }
        Side[] sides;

        // rowNodes: solver node of each body row (-1: not breast skin). offsets: first node of each breast, and the end.
        internal static C2RibCage Build(float[] bind, int[] triangles, int[] rowNodes, int[] offsets)
        {
            int n = bind.Length / 3; int[] at = new int[n]; var heads = new Dictionary<string, int>();
            for (int v = 0; v < n; ++v)
            {
                string k = (int)Math.Round(bind[v * 3] * 5e4) + "," + (int)Math.Round(bind[v * 3 + 1] * 5e4) + "," + (int)Math.Round(bind[v * 3 + 2] * 5e4); int h;
                if (!heads.TryGetValue(k, out h)) { h = v; heads.Add(k, v); } at[v] = h;
            }
            bool[] skin = new bool[n]; for (int v = 0; v < n; ++v) if (rowNodes[v] >= 0) skin[at[v]] = true;
            float[] nrm = new float[n * 3];
            for (int t = 0; t < triangles.Length; t += 3)
            {
                float x, y, z; Area(bind, triangles, t, out x, out y, out z);
                for (int c = 0; c < 3; ++c) { int a = at[triangles[t + c]] * 3; nrm[a] += x; nrm[a + 1] += y; nrm[a + 2] += z; }
            }
            var result = new Side[offsets.Length - 1];
            for (int s = 0; s < result.Length; ++s)
            {
                var g = new Side { From = offsets[s], To = offsets[s + 1] }; var faces = new List<int>(); bool[] known = new bool[n]; float ox = 0, oy = 0, oz = 0;
                for (int v = 0; v < n; ++v) if (rowNodes[v] >= g.From && rowNodes[v] < g.To) known[at[v]] = true;
                for (int t = 0; t < triangles.Length; t += 3)
                {
                    if (!known[at[triangles[t]]] || !known[at[triangles[t + 1]]] || !known[at[triangles[t + 2]]]) continue;
                    faces.Add(triangles[t]); faces.Add(triangles[t + 1]); faces.Add(triangles[t + 2]);
                    float x, y, z; Area(bind, triangles, t, out x, out y, out z); ox += x; oy += y; oz += z;
                }
                float l = (float)Math.Sqrt(ox * ox + oy * oy + oz * oz); if (!(l > 1e-9f)) return null;
                ox /= l; oy /= l; oz /= l;
                var around = new List<int>();
                for (int ring = 0; ring < Rings; ++ring)
                {
                    var next = new List<int>(); bool[] add = new bool[n];
                    for (int t = 0; t < triangles.Length; t += 3)
                    {
                        int a = at[triangles[t]], b = at[triangles[t + 1]], c = at[triangles[t + 2]]; if (!known[a] && !known[b] && !known[c]) continue;
                        for (int k = 0; k < 3; ++k) { int v = k == 0 ? a : k == 1 ? b : c; if (!known[v] && !skin[v] && !add[v]) { add[v] = true; next.Add(v); } }
                    }
                    foreach (int v in next) { known[v] = true; around.Add(v); }
                }
                // Not the skin that faces away from the breast's base (the side of the arm, the back).
                var usable = new List<int>();
                foreach (int v in around)
                {
                    float x = nrm[v * 3], y = nrm[v * 3 + 1], z = nrm[v * 3 + 2], m = (float)Math.Sqrt(x * x + y * y + z * z);
                    if (m > 0f && x * ox + y * oy + z * oz > .15f * m) usable.Add(v);
                }
                if (usable.Count < 12) return null;
                // Spread evenly: each next one is the farthest from those taken.
                var taken = new List<int>(); float[] far = new float[usable.Count]; for (int i = 0; i < far.Length; ++i) far[i] = float.MaxValue;
                for (int pick = 0; taken.Count < Math.Min(Samples, usable.Count); )
                {
                    taken.Add(usable[pick]); int p = usable[pick] * 3; float best = -1f; int b = 0;
                    for (int i = 0; i < far.Length; ++i)
                    {
                        int q = usable[i] * 3; float x = bind[q] - bind[p], y = bind[q + 1] - bind[p + 1], z = bind[q + 2] - bind[p + 2];
                        far[i] = Math.Min(far[i], x * x + y * y + z * z); if (far[i] > best) { best = far[i]; b = i; }
                    }
                    pick = b; if (best <= 0f) break;
                }
                g.Faces = faces.ToArray(); g.At = taken.ToArray(); result[s] = g;
            }
            return new C2RibCage { sides = result };
        }
        static void Area(float[] p, int[] t, int f, out float x, out float y, out float z)
        {
            int a = t[f] * 3, b = t[f + 1] * 3, c = t[f + 2] * 3;
            float ux = p[b] - p[a], uy = p[b + 1] - p[a + 1], uz = p[b + 2] - p[a + 2], vx = p[c] - p[a], vy = p[c + 1] - p[a + 1], vz = p[c + 2] - p[a + 2];
            x = uy * vz - uz * vy; y = uz * vx - ux * vz; z = ux * vy - uy * vx;
        }

        // body: the animated body's rows (world). Once per frame, before anything is looked up.
        internal void Follow(float[] body) { foreach (Side s in sides) Follow(s, body); }
        static void Follow(Side s, float[] body)
        {
            float ox = 0, oy = 0, oz = 0;
            for (int f = 0; f < s.Faces.Length; f += 3) { float x, y, z; Area(body, s.Faces, f, out x, out y, out z); ox += x; oy += y; oz += z; }
            float l = (float)Math.Sqrt(ox * ox + oy * oy + oz * oz); if (!(l > 1e-9f) || float.IsInfinity(l)) { s.Ready = false; return; }
            s.Ox = ox / l; s.Oy = oy / l; s.Oz = oz / l; int n = s.At.Length; float cx = 0, cy = 0, cz = 0;
            for (int i = 0; i < n; ++i) { int a = s.At[i] * 3; cx += body[a]; cy += body[a + 1]; cz += body[a + 2]; }
            s.Cx = cx / n; s.Cy = cy / n; s.Cz = cz / n;
            // Along the chest: toward the first sample, so the frame turns with the body.
            { int a = s.At[0] * 3; float x = body[a] - s.Cx, y = body[a + 1] - s.Cy, z = body[a + 2] - s.Cz, d = x * s.Ox + y * s.Oy + z * s.Oz; x -= d * s.Ox; y -= d * s.Oy; z -= d * s.Oz;
              float m = (float)Math.Sqrt(x * x + y * y + z * z); if (!(m > 1e-5f)) { s.Ready = false; return; } s.Ux = x / m; s.Uy = y / m; s.Uz = z / m; }
            s.Wx = s.Oy * s.Uz - s.Oz * s.Uy; s.Wy = s.Oz * s.Ux - s.Ox * s.Uz; s.Wz = s.Ox * s.Uy - s.Oy * s.Ux;
            float[] q = s.Now == null || s.Now.Length != n * 3 ? s.Now = new float[n * 3] : s.Now; float change = s.Fitted == null || !s.Ready ? float.MaxValue : 0f;
            for (int i = 0; i < n; ++i)
            {
                int a = s.At[i] * 3; float x = body[a] - s.Cx, y = body[a + 1] - s.Cy, z = body[a + 2] - s.Cz;
                q[i * 3] = x * s.Ux + y * s.Uy + z * s.Uz; q[i * 3 + 1] = x * s.Wx + y * s.Wy + z * s.Wz; q[i * 3 + 2] = x * s.Ox + y * s.Oy + z * s.Oz;
                if (change < float.MaxValue) for (int k = 0; k < 3; ++k) change = Math.Max(change, Math.Abs(q[i * 3 + k] - s.Fitted[i * 3 + k]));
            }
            if (change <= Refit) return;
            s.Ready = Lay(s, q); s.Now = s.Fitted; s.Fitted = q;
        }

        // This frame's rib cage for a thread that reads it while Follow moves on (Above and Hold only). into: an earlier copy, or null.
        internal C2RibCage CopyInto(C2RibCage into)
        {
            if (into == null || into.sides.Length != sides.Length) { into = new C2RibCage { sides = new Side[sides.Length] }; for (int i = 0; i < sides.Length; ++i) into.sides[i] = new Side(); }
            for (int i = 0; i < sides.Length; ++i)
            {
                Side a = sides[i], b = into.sides[i]; b.From = a.From; b.To = a.To; b.Ready = a.Ready;
                b.Cx = a.Cx; b.Cy = a.Cy; b.Cz = a.Cz; b.Ox = a.Ox; b.Oy = a.Oy; b.Oz = a.Oz; b.Ux = a.Ux; b.Uy = a.Uy; b.Uz = a.Uz; b.Wx = a.Wx; b.Wy = a.Wy; b.Wz = a.Wz;
                b.U0 = a.U0; b.W0 = a.W0; b.U1 = a.U1; b.W1 = a.W1; b.Nu = a.Nu; b.Nw = a.Nw;
                int n = Math.Min(a.H.Length, a.Nu * a.Nw); if (b.H.Length < n) b.H = new float[a.H.Length]; Array.Copy(a.H, b.H, n);
            }
            return into;
        }

        static double Bend(double r2) { return r2 > 1e-16 ? .5 * r2 * Math.Log(r2) : 0; }
        static bool Lay(Side s, float[] q)
        {
            int n = q.Length / 3, m = n + 3; double[][] a = new double[m][]; float u0 = float.MaxValue, w0 = float.MaxValue, u1 = float.MinValue, w1 = float.MinValue;
            for (int i = 0; i < m; ++i) a[i] = new double[m + 1];
            for (int i = 0; i < n; ++i)
            {
                double x = q[i * 3], y = q[i * 3 + 1]; u0 = Math.Min(u0, (float)x); u1 = Math.Max(u1, (float)x); w0 = Math.Min(w0, (float)y); w1 = Math.Max(w1, (float)y);
                for (int j = 0; j < i; ++j) { double dx = x - q[j * 3], dy = y - q[j * 3 + 1]; a[i][j] = a[j][i] = Bend(dx * dx + dy * dy); }
                a[i][i] = Loosely; a[i][n] = a[n][i] = 1; a[i][n + 1] = a[n + 1][i] = x; a[i][n + 2] = a[n + 2][i] = y; a[i][m] = q[i * 3 + 2];
            }
            for (int c = 0; c < m; ++c)
            {
                int p = c; for (int r = c + 1; r < m; ++r) if (Math.Abs(a[r][c]) > Math.Abs(a[p][c])) p = r;
                if (!(Math.Abs(a[p][c]) > 1e-14)) return false;
                double[] t = a[p]; a[p] = a[c]; a[c] = t;
                for (int r = c + 1; r < m; ++r) { double[] b = a[r]; double f = b[c] / t[c]; if (f != 0) for (int k = c; k <= m; ++k) b[k] -= f * t[k]; }
            }
            double[] w = new double[m];
            for (int r = m - 1; r >= 0; --r) { double v = a[r][m]; for (int k = r + 1; k < m; ++k) v -= a[r][k] * w[k]; w[r] = v / a[r][r]; if (double.IsNaN(w[r]) || double.IsInfinity(w[r])) return false; }
            s.U0 = u0 - Beyond; s.W0 = w0 - Beyond; s.U1 = u1 + Beyond; s.W1 = w1 + Beyond;
            s.Nu = (int)Math.Ceiling((s.U1 - s.U0) / Cell) + 1; s.Nw = (int)Math.Ceiling((s.W1 - s.W0) / Cell) + 1; if (s.Nu > 100 || s.Nw > 100) return false;
            if (s.H.Length < s.Nu * s.Nw) s.H = new float[s.Nu * s.Nw];
            for (int j = 0; j < s.Nw; ++j)
                for (int i = 0; i < s.Nu; ++i)
                {
                    double x = s.U0 + i * Cell, y = s.W0 + j * Cell, h = w[n] + w[n + 1] * x + w[n + 2] * y;
                    for (int k = 0; k < n; ++k) { double dx = x - q[k * 3], dy = y - q[k * 3 + 1]; h += w[k] * Bend(dx * dx + dy * dy); }
                    s.H[j * s.Nu + i] = (float)h;
                }
            return true;
        }

        internal int SideOf(int node) { for (int i = 0; i < sides.Length; ++i) if (node >= sides[i].From && node < sides[i].To) return i; return -1; }

        // Distance from the rib cage (negative: in it) and its outward direction there. False: not over this breast's base.
        internal bool Above(int side, float x, float y, float z, out float d, out float nx, out float ny, out float nz)
        {
            d = nx = ny = nz = 0; Side s = sides[side]; if (!s.Ready) return false;
            x -= s.Cx; y -= s.Cy; z -= s.Cz; float u = x * s.Ux + y * s.Uy + z * s.Uz, w = x * s.Wx + y * s.Wy + z * s.Wz;
            if (!(u >= s.U0 && u <= s.U1 && w >= s.W0 && w <= s.W1)) return false;
            float fu = (u - s.U0) / Cell, fw = (w - s.W0) / Cell; int i = Math.Min(s.Nu - 2, (int)fu), j = Math.Min(s.Nw - 2, (int)fw); fu -= i; fw -= j;
            int at = j * s.Nu + i; float a = s.H[at], b = s.H[at + 1], c = s.H[at + s.Nu], e = s.H[at + s.Nu + 1];
            float h = (1f - fw) * (a + fu * (b - a)) + fw * (c + fu * (e - c)), hu = ((1f - fw) * (b - a) + fw * (e - c)) / Cell, hw = ((1f - fu) * (c - a) + fu * (e - b)) / Cell;
            float k = 1f / (float)Math.Sqrt(1f + hu * hu + hw * hw); d = k * (x * s.Ox + y * s.Oy + z * s.Oz - h);
            nx = k * (s.Ox - hu * s.Ux - hw * s.Wx); ny = k * (s.Oy - hu * s.Uy - hw * s.Wy); nz = k * (s.Oz - hu * s.Uz - hw * s.Wz); return true;
        }

        // The flesh over the ribs gives this much; skin that lies lower by itself may go Give under where it lies.
        internal static float Give = .003f, Soft = .003f;

        // The drawn skin, after the fingers: soft over Soft, so there is no crease where it meets the ribs.
        // rows and their solver nodes; native: the animated rows. Skin that has not moved stays.
        internal int Hold(float[] output, float[] native, int[] rows, int[] rowNodes)
        {
            int held = 0;
            for (int q = 0; q < rows.Length; ++q)
            {
                int r = rows[q], a = r * 3, side = SideOf(rowNodes[r]); if (side < 0) continue;
                float x = output[a] - native[a], y = output[a + 1] - native[a + 1], z = output[a + 2] - native[a + 2]; if (x * x + y * y + z * z < 1e-8f) continue;
                float d, d0, nx, ny, nz, mx, my, mz;
                if (!Above(side, output[a], output[a + 1], output[a + 2], out d, out nx, out ny, out nz) || d > Soft) continue;
                float low = 0f; if (Above(side, native[a], native[a + 1], native[a + 2], out d0, out mx, out my, out mz)) low = Math.Min(0f, d0);
                d -= low - Give; if (d >= Soft) continue;
                float to = d <= -Soft ? 0f : (d + Soft) * (d + Soft) / (4f * Soft), push = to - d;
                output[a] += nx * push; output[a + 1] += ny * push; output[a + 2] += nz * push; ++held;
            }
            return held;
        }
    }
}
