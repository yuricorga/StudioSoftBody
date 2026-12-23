using System;
using System.Collections.Generic;

namespace StudioSoftBody
{
    // Skirts of several layers in one mesh (an underskirt sewn in halfway down, an overskirt, tiers). Taken as one sheet they
    // would be drawn through each other: here they are told apart, so that each hangs by itself (C2SkirtCloth), and kept in
    // their order: what lay inside another in the cut stays inside it.
    internal sealed class C2SkirtLayers
    {
        internal static float Facing = .15f, Between = .01f, Tucked = .003f; // how far apart two layers may lie and still be over each other; how far apart they are kept, as cloth and as drawn
        internal static float Flared = .15f; const float Closest = .004f, Seam = .0008f; // an overskirt may stand this far off the one under it; nearer than the second everywhere it is a lining, not a layer; nearer than the last they are sewn together there

        // The layer of each point: 0 the biggest, then those that lie over or under it; -1 where they are sewn together. Null: it has one.
        internal static int[] Split(float[] rest, int[] faces)
        {
            int count = rest.Length / 3; List<int> first; int[] at = C2SkirtCloth.Spread(rest, faces, new bool[count], .0003f, null, out first); float[] p = new float[first.Count * 3]; for (int i = 0; i < p.Length; i++) p[i] = rest[first[i / 3] * 3 + i % 3];
            int[] f = C2SkirtCloth.Outward(faces, at, p); int all = f.Length / 3; Dictionary<long, List<int>> edges = new Dictionary<long, List<int>>();
            for (int t = 0; t < f.Length; t++) { long e = C2SkirtCloth.Key(f[t], f[t - t % 3 + (t + 1) % 3]); List<int> l; if (!edges.TryGetValue(e, out l)) edges.Add(e, l = new List<int>()); l.Add(t / 3); }
            // Pieces: over every edge between two faces; where a third is sewn on they end.
            int[] up = new int[all]; for (int i = 0; i < all; i++) up[i] = i; foreach (List<int> l in edges.Values) if (l.Count == 2) up[Top(up, l[0])] = Top(up, l[1]);
            Dictionary<int, List<int>> by = new Dictionary<int, List<int>>(); for (int i = 0; i < all; i++) { int o = Top(up, i); List<int> l; if (!by.TryGetValue(o, out l)) by.Add(o, l = new List<int>()); l.Add(i); }
            if (by.Count < 2) return null; List<List<int>> pieces = new List<List<int>>(by.Values); float[] area = new float[pieces.Count], normal = new float[p.Length]; int[] order = new int[pieces.Count];
            for (int q = 0; q < order.Length; q++) { order[q] = q; foreach (int t in pieces[q]) { float x, y, z; C2SkirtCloth.Cross(p, f[t * 3], f[t * 3 + 1], f[t * 3 + 2], out x, out y, out z); area[q] -= (float)Math.Sqrt(x * x + y * y + z * z); } } Array.Sort(area, order); // the biggest first
            int[] face = new int[all]; for (int i = 0; i < all; i++) face[i] = -1; int layers = 0;
            for (int o = 0; o < order.Length; o++)
            {
                List<int> piece = pieces[order[o]]; List<int> points = Points(piece, f, p, normal); int into = o == 0 ? 0 : -1;
                if (o > 0 && area[o] < .1f * area[0] && Tall(points, p) > .05f && Over(points, p, normal, f, face)) into = layers; if (into < 0) into = Nearest(points, p, f, face);
                foreach (int t in piece) face[t] = into; layers = Math.Max(layers, into + 1);
            }
            if (layers < 2) return null; int[] own = new int[first.Count], to = new int[count]; for (int i = 0; i < own.Length; i++) own[i] = -2;
            for (int t = 0; t < f.Length; t++) own[f[t]] = own[f[t]] == -2 || own[f[t]] == face[t / 3] ? face[t / 3] : -1; for (int i = 0; i < count; i++) to[i] = at[i] < 0 ? 0 : Math.Max(-1, own[at[i]]); return to;
        }
        static int Top(int[] up, int i) { while (up[i] != i) i = up[i] = up[up[i]]; return i; }
        static List<int> Points(List<int> piece, int[] f, float[] p, float[] normal)
        {
            HashSet<int> had = new HashSet<int>(); foreach (int t in piece) for (int e = 0; e < 3; e++) { int i = f[t * 3 + e]; if (had.Add(i)) normal[i * 3] = normal[i * 3 + 1] = normal[i * 3 + 2] = 0f; }
            foreach (int t in piece) { float x, y, z; C2SkirtCloth.Cross(p, f[t * 3], f[t * 3 + 1], f[t * 3 + 2], out x, out y, out z); for (int e = 0; e < 3; e++) { int k = f[t * 3 + e] * 3; normal[k] += x; normal[k + 1] += y; normal[k + 2] += z; } } return new List<int>(had);
        }
        static float Tall(List<int> points, float[] p) { float lo = float.MaxValue, hi = -lo; foreach (int i in points) { lo = Math.Min(lo, p[i * 3 + 1]); hi = Math.Max(hi, p[i * 3 + 1]); } return hi - lo; }
        // A good part of it lies over or under what is there already, and well apart from it.
        static bool Over(List<int> points, float[] p, float[] normal, int[] f, int[] face)
        {
            List<float> off = new List<float>(); int step = Math.Max(1, points.Count / 150), seen = 0;
            for (int q = 0; q < points.Count; q += step)
            {
                int k = points[q] * 3; float nx = normal[k], ny = normal[k + 1], nz = normal[k + 2], l = (float)Math.Sqrt(nx * nx + ny * ny + nz * nz), best = Flared, u, w, far; seen++; if (l < 1e-12f) continue; nx /= l; ny /= l; nz /= l;
                for (int t = 0; t < face.Length; t++) if (face[t] >= 0 && C2SkirtRide.Ray(p, f[t * 3] * 3, f[t * 3 + 1] * 3, f[t * 3 + 2] * 3, p[k], p[k + 1], p[k + 2], nx, ny, nz, out u, out w, out far) && Math.Abs(far) < best) best = Math.Abs(far);
                if (best < Flared) off.Add(best);
            }
            off.Sort(); return off.Count * 4 > seen && off[off.Count / 2] > Closest;
        }
        static int Nearest(List<int> points, float[] p, int[] f, int[] face)
        {
            Dictionary<int, double> sum = new Dictionary<int, double>(); int step = Math.Max(1, points.Count / 30); Dictionary<int, float> least = new Dictionary<int, float>();
            for (int q = 0; q < points.Count; q += step)
            {
                least.Clear(); for (int t = 0; t < f.Length; t++) if (face[t / 3] >= 0) { float d = C2SkirtCloth.Far(p, points[q], f[t]), was; if (!least.TryGetValue(face[t / 3], out was) || d < was) least[face[t / 3]] = d; }
                foreach (KeyValuePair<int, float> l in least) { double s; sum.TryGetValue(l.Key, out s); sum[l.Key] = s + Math.Sqrt(l.Value); }
            }
            int best = 0; foreach (KeyValuePair<int, double> s in sum) if (!sum.ContainsKey(best) || s.Value < sum[best]) best = s.Key; return best;
        }

        // Pairs of a point and the face of another layer straight out from it, or straight in: need is how far outside that face it stays (less than nothing: inside).
        readonly int[] who, fa, fb, fc; readonly float[] pa, pb, pc, need; readonly int[] with; readonly float[] go; // with, go: as drawn, the first of the points that lie together, and how far those go
#if TESTVER
        internal int Count { get { return who.Length; } }
#endif

        // p: the points in the cut, way: out of the sheet at each. held: goes with the bones. most: how far apart they are kept. drawn: the garment's own points and faces.
        internal C2SkirtLayers(float[] p, int[] faces, int[] layer, float[] way, bool[] held, float most, bool drawn)
        {
            int n = p.Length / 3; List<int> w = new List<int>(), a = new List<int>(), b = new List<int>(), c = new List<int>(); List<float> ua = new List<float>(), ub = new List<float>(), uc = new List<float>(), far = new List<float>();
            if (drawn) { List<int> first; with = C2SkirtCloth.Spread(p, faces, new bool[n], .0003f, layer, out first); for (int i = 0; i < n; i++) with[i] = with[i] < 0 ? i : first[with[i]]; go = new float[n * 3]; }
            // The faces once each (cloth is drawn from both sides), by layer, with their middle and how far round that they reach.
            bool[] used = new bool[n]; foreach (int i in faces) used[i] = true; HashSet<long> had = new HashSet<long>(); List<int> list = new List<int>(), of = new List<int>(); List<float> ball = new List<float>();
            for (int t = 0; t + 2 < faces.Length; t += 3)
            {
                int l = Math.Max(layer[faces[t]], Math.Max(layer[faces[t + 1]], layer[faces[t + 2]])); if (l < 0) continue; int i = drawn ? with[faces[t]] : faces[t], j = drawn ? with[faces[t + 1]] : faces[t + 1], k = drawn ? with[faces[t + 2]] : faces[t + 2]; if (i == j || j == k || i == k) continue;
                long lo = Math.Min(i, Math.Min(j, k)), hi = Math.Max(i, Math.Max(j, k)); if (!had.Add((lo << 42) | ((i + j + k - lo - hi) << 21) | hi)) continue; list.Add(t); of.Add(l); float reach = 0f;
                for (int e = 0; e < 3; e++) ball.Add((p[i * 3 + e] + p[j * 3 + e] + p[k * 3 + e]) / 3f); int m = ball.Count - 3; foreach (int v in new int[] { i, j, k }) { float x = p[v * 3] - ball[m], y = p[v * 3 + 1] - ball[m + 1], z = p[v * 3 + 2] - ball[m + 2]; reach = Math.Max(reach, x * x + y * y + z * z); } ball.Add((float)Math.Sqrt(reach) + Facing);
            }
            int[] each = list.ToArray(), its = of.ToArray(); float[] near = ball.ToArray();
            for (int i = 0; i < n; i++)
            {
                if (!used[i] || layer[i] < 0 || held[i] || drawn && with[i] != i) continue; int k = i * 3; float nx = way[k], ny = way[k + 1], nz = way[k + 2], outer = Facing, inner = Facing, ou = 0f, ow = 0f, iu = 0f, iw = 0f; int over = -1, under = -1;
                for (int q = 0; q < each.Length; q++)
                {
                    int t = each[q], o = q * 4; if (its[q] == layer[i]) continue; float x = p[k] - near[o], y = p[k + 1] - near[o + 1], z = p[k + 2] - near[o + 2], u, v, off; if (x * x + y * y + z * z > near[o + 3] * near[o + 3] || !C2SkirtRide.Ray(p, faces[t] * 3, faces[t + 1] * 3, faces[t + 2] * 3, p[k], p[k + 1], p[k + 2], nx, ny, nz, out u, out v, out off)) continue;
                    if (off >= 0f && off < outer) { outer = off; over = t; ou = u; ow = v; } else if (off < 0f && -off < inner) { inner = -off; under = t; iu = u; iw = v; }
                }
                for (int side = 0; side < 2; side++)
                {
                    int t = side == 0 ? over : under; float off = side == 0 ? outer : inner, u = side == 0 ? ou : iu, v = side == 0 ? ow : iw, x, y, z; if (t < 0 || off < Seam) continue; C2SkirtCloth.Cross(p, faces[t], faces[t + 1], faces[t + 2], out x, out y, out z); bool turned = x * nx + y * ny + z * nz < 0f;
                    w.Add(i); a.Add(faces[t]); b.Add(faces[turned ? t + 2 : t + 1]); c.Add(faces[turned ? t + 1 : t + 2]); ua.Add(1f - u - v); ub.Add(turned ? v : u); uc.Add(turned ? u : v); far.Add(side == 0 ? -Math.Min(off, most) : Math.Min(off, most));
                }
            }
            who = w.ToArray(); fa = a.ToArray(); fb = b.ToArray(); fc = c.ToArray(); pa = ua.ToArray(); pb = ub.ToArray(); pc = uc.ToArray(); need = far.ToArray();
        }
        // What lies over another layer keeps off the skin by as much more.
        internal void Room(float[] room) { for (int q = 0; q < who.Length; q++) if (need[q] > 0f) room[who[q]] = Math.Max(room[who[q]], need[q]); }

        // How far point q has to go along the face's own way (x, y, z) to be on its side. 0: it is.
        float Off(float[] p, int q, out float x, out float y, out float z)
        {
            int i = who[q] * 3, a = fa[q] * 3, b = fb[q] * 3, c = fc[q] * 3; float ax = p[a], ay = p[a + 1], az = p[a + 2], bx = p[b], by = p[b + 1], bz = p[b + 2], cx = p[c], cy = p[c + 1], cz = p[c + 2], sa = pa[q], sb = pb[q], sc = pc[q];
            float ux = bx - ax, uy = by - ay, uz = bz - az, vx = cx - ax, vy = cy - ay, vz = cz - az; x = uy * vz - uz * vy; y = uz * vx - ux * vz; z = ux * vy - uy * vx; float dx = p[i] - ax * sa - bx * sb - cx * sc, dy = p[i + 1] - ay * sa - by * sb - cy * sc, dz = p[i + 2] - az * sa - bz * sb - cz * sc, s = dx * x + dy * y + dz * z, l = x * x + y * y + z * z, d = need[q];
            if (d > 0f ? s > 0f && s * s >= d * d * l : s < 0f && s * s >= d * d * l) return 0f; if (l < 1e-16f) return 0f; l = 1f / (float)Math.Sqrt(l); x *= l; y *= l; z *= l; return d - s * l;
        }
        // The hem of a layer under a skirt hangs below the skirt's, where no face says which side is in: once flipped up over that it would stay there.
        // So every point of it knows its place under the skirt, moved and turned as the skirt round it is now. A strip that hangs turned over is brought back to there and let go again.
        internal static float Turned = -.3f, Right = .5f, Lead = .004f, Near = .035f, Within = .005f, After = .15f; internal static int Even = 4; const int Ties = 6, Every = 3; const float Round = .045f, Least = .2f, Longest = 1.5f, Calm = 2f; const int Tries = 2;
        int[] hung = new int[0], tie; float[] tieShare, turn, even, cutTurn, off; bool[] wanted, back; float[] since; int[] tried; int[] beside, besideStart; int frames; float passed; internal bool Busy { get; private set; } // back: being brought to its place; since: for how long, or how long turned over (less than nothing: how long it has hung right); tried: how often that was done, until it hangs right for a while as she moves; off: from the first of its ties to its place, and the way out there
        internal void Hang(C2SkirtCloth on, float[] r, float[] way, int[] layer)
        {
            // The outermost: its points have most of the others under them.
            Dictionary<int, int> over = new Dictionary<int, int>(); for (int q = 0; q < who.Length; q++) { int l = layer[who[q]], had; if (l < 0) continue; over.TryGetValue(l, out had); over[l] = had + (need[q] > 0f ? 1 : -1); }
            int top = -1; foreach (KeyValuePair<int, int> l in over) if (top < 0 || l.Value > over[top]) top = l.Key; if (top < 0) return;
            int n = layer.Length; List<int> h = new List<int>(), t = new List<int>(); List<float> w = new List<float>(); float[] d = new float[n]; wanted = new bool[n];
            for (int i = 0; i < n; i++)
            {
                if (layer[i] < 0 || layer[i] == top || on.Held[i]) continue; float least = float.MaxValue, sum = 0f; for (int j = 0; j < n; j++) { d[j] = layer[j] == top && !on.Held[j] ? (float)Math.Sqrt(C2SkirtCloth.Far(r, i, j)) : float.MaxValue; least = Math.Min(least, d[j]); }
                int first = w.Count; for (int k = 0; k < Ties; k++)
                {
                    int best = 0; for (int j = 1; j < n; j++) if (d[j] < d[best]) best = j; float u = 1f - (d[best] - least) / Round; if (u <= 0f) { t.Add(t[first]); w.Add(0f); continue; } u *= u; t.Add(best); w.Add(u); sum += u; wanted[best] = true; d[best] = float.MaxValue;
                }
                for (int k = first; k < w.Count; k++) w[k] /= sum; h.Add(i);
            }
            tie = t.ToArray(); tieShare = w.ToArray(); turn = new float[n * 12]; even = new float[n * 12]; cutTurn = new float[n * 9]; off = new float[h.Count * 6]; back = new bool[h.Count]; since = new float[h.Count]; tried = new int[h.Count]; hung = h.ToArray();
            besideStart = new int[h.Count + 1]; t.Clear(); for (int i = 0; i < h.Count; i++) { for (int j = 0; j < h.Count; j++) if (C2SkirtCloth.Far(r, h[i], h[j]) < Near * Near) t.Add(j); besideStart[i + 1] = t.Count; } beside = t.ToArray();
        }
        internal void Free() { Busy = false; if (back != null) { Array.Clear(back, 0, back.Length); Array.Clear(since, 0, since.Length); Array.Clear(tried, 0, tried.Length); } }
        // Once a frame, before its steps: what hangs turned over, and where the places of those are.
        internal void Look(C2SkirtCloth on, float dt, bool moves)
        {
            passed += dt; if (hung.Length == 0 || !Busy && ++frames % Every != 0) return; dt = passed; passed = 0f; C2SkirtRide.Ways(on, cutTurn, ref turn, ref even, wanted, Even); float[] m = turn, c = on.CutNow, x = on.X, g = cutTurn, now = on.Turns; Busy = false;
            for (int q = 0; q < hung.Length; q++)
            {
                int i = hung[q] * 3, o = q * 6, v = hung[q] * 9 + 6; float px = c[i], py = c[i + 1], pz = c[i + 2], gx = g[v], gy = g[v + 1], gz = g[v + 2], nx = 0f, ny = 0f, nz = 0f; off[o] = off[o + 1] = off[o + 2] = 0f;
                for (int k = q * Ties, end = k + Ties; k < end; k++)
                {
                    float w = tieShare[k]; if (w == 0f) break; int j = tie[k] * 12; for (int e = 0; e < 3; e++) off[o + e] += w * (m[j + e * 3] * px + m[j + e * 3 + 1] * py + m[j + e * 3 + 2] * pz + m[j + 9 + e]);
                    nx += w * (m[j] * gx + m[j + 1] * gy + m[j + 2] * gz); ny += w * (m[j + 3] * gx + m[j + 4] * gy + m[j + 5] * gz); nz += w * (m[j + 6] * gx + m[j + 7] * gy + m[j + 8] * gz);
                }
                int a = tie[q * Ties] * 3; for (int e = 0; e < 3; e++) off[o + e] -= x[a + e]; float same = nx * now[v] + ny * now[v + 1] + nz * now[v + 2], l = nx * nx + ny * ny + nz * nz; bool over = same < 0f && same * same > Turned * Turned * l, right = same > 0f && same * same > Right * Right * l;
                if (back[q]) { since[q] += dt; if (right && since[q] > Least || since[q] > Longest) { back[q] = false; since[q] = 0f; } else Busy = true; }
                else if (over) { if (tried[q] < Tries) since[q] = Math.Max(0f, since[q]) + dt; } else { since[q] = Math.Min(0f, since[q]); if (moves) since[q] -= dt; if (since[q] < -Calm) { since[q] = 0f; tried[q] = 0; } }
            }
            for (int q = 0; q < hung.Length; q++) if (!back[q] && since[q] > After) { since[q] = 0f; for (int k = besideStart[q]; k < besideStart[q + 1]; k++) { int j = beside[k]; if (back[j]) continue; back[j] = Busy = true; if (j == q) tried[q]++; since[j] = 0f; } }
        }
        // Each step: a strip on its way back goes no further than Lead.
        internal void Hold(float[] p)
        {
            if (!Busy) return;
            for (int q = 0; q < hung.Length; q++)
            {
                if (!back[q]) continue; int i = hung[q] * 3, a = tie[q * Ties] * 3, o = q * 6; float x = p[a] + off[o] - p[i], y = p[a + 1] + off[o + 1] - p[i + 1], z = p[a + 2] + off[o + 2] - p[i + 2], l = (float)Math.Sqrt(x * x + y * y + z * z); if (l < Within) continue;
                l = Math.Min(l - Within, Lead) / l; p[i] += x * l; p[i + 1] += y * l; p[i + 2] += z * l;
            }
        }
        // As cloth: both give way.
        const float Most = .002f; // a step
        internal void Apart(float[] p, bool[] held)
        {
            for (int q = 0; q < who.Length; q++)
            {
                float x, y, z, d = Off(p, q, out x, out y, out z); if (d == 0f) continue; d = Math.Max(-Most, Math.Min(Most, d)); int i = who[q], a = fa[q], b = fb[q], c = fc[q]; float wi = held[i] ? 0f : 1f, wa = held[a] ? 0f : pa[q], wb = held[b] ? 0f : pb[q], wc = held[c] ? 0f : pc[q], sum = wi + wa * pa[q] + wb * pb[q] + wc * pc[q]; if (sum < .05f) continue; d /= sum; x *= d; y *= d; z *= d;
                i *= 3; a *= 3; b *= 3; c *= 3; p[i] += x * wi; p[i + 1] += y * wi; p[i + 2] += z * wi; p[a] -= x * wa; p[a + 1] -= y * wa; p[a + 2] -= z * wa; p[b] -= x * wb; p[b + 1] -= y * wb; p[b + 2] -= z * wb; p[c] -= x * wc; p[c + 1] -= y * wc; p[c + 2] -= z * wc;
            }
        }
        // As drawn: whatever of the inner one still shows goes in, as far as her skin lets it; over what is left the outer one lifts.
        internal void Tuck(float[] p, bool[] held, C2SkirtCloth on)
        {
            for (int round = 0; round < 2; round++)
            {
                bool lift = round == 1, any = false; Array.Clear(go, 0, go.Length);
                for (int q = 0; q < who.Length; q++)
                {
                    float x, y, z, d = Off(p, q, out x, out y, out z); if (d == 0f || Math.Abs(d) > .03f) continue; any = true; if (need[q] < 0f != lift) { Go(who[q], x * d, y * d, z * d); continue; }
                    float sa = pa[q], sb = pb[q], sc = pc[q], share = -d / (sa * sa + sb * sb + sc * sc); x *= share; y *= share; z *= share; Go(with[fa[q]], x * sa, y * sa, z * sa); Go(with[fb[q]], x * sb, y * sb, z * sb); Go(with[fc[q]], x * sc, y * sc, z * sc);
                }
                if (!any) break; for (int i = 0; i < with.Length; i++) if (!lift && with[i] == i && !held[i]) on.Spare(i, p, go); Moved(p, held);
            }
            // The points between the simulated ones are only blended from those: over a round thigh that can be in it.
            Array.Clear(go, 0, go.Length); for (int i = 0; i < with.Length; i++) if (with[i] == i && !held[i]) on.Spare(i, p, go); Moved(p, held);
        }
        void Moved(float[] p, bool[] held)
        {
            for (int i = 0; i < with.Length; i++) { if (held[i]) continue; int k = with[i] * 3, j = i * 3; p[j] += go[k]; p[j + 1] += go[k + 1]; p[j + 2] += go[k + 2]; }
        }
        // The furthest any of them asks for, not all together.
        void Go(int i, float x, float y, float z) { i *= 3; if (x * x + y * y + z * z > go[i] * go[i] + go[i + 1] * go[i + 1] + go[i + 2] * go[i + 2]) { go[i] = x; go[i + 1] = y; go[i + 2] = z; } }
    }
}
