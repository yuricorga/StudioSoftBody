using System;
using System.Collections.Generic;

namespace StudioSoftBody
{
    // A skirt as cloth on her own skin. The game hangs skirts on eight bone chains that keep off big capsules, so they
    // float around the body and still cut into a raised thigh. Here every point of the cloth has weight, the cloth does
    // not stretch, keeps a little of its cut, and lies on the skin that is drawn. All in world space, metres; the
    // waistband (held points) goes with the bones: its rim may be meant to end inside her. What is worn over it rides
    // on it (C2SkirtRide); hands, arms and things push it, and it lies on the ground (C2SkirtTouch).
    internal sealed class C2SkirtCloth
    {
        internal static float Gap = .005f, Weight = 9.8f, Shape = .8f, Calm = .45f, Air = 1.5f, Rub = .45f, Bend = .25f, Bow = .024f; // Bow: the tightest curve it takes, whatever its mesh
        internal static float Step = .0045f, Reach = .05f, Even = .012f, Thick = .008f, Soft = .0003f; // Even: closest two simulated points; Thick: the most its own layers count for; Soft: how much faster than the skin a push out may leave it, a step
        const float Long = .022f, Wide = .03f; // edges and faces this big also touch with their middle
        internal static int MostSteps = 12, Most = 700;
        const int Parts = 4; // the sheet in wedges round the body: what lies within one is worked out on its own thread, what crosses comes after

        // The simulated sheet: points spread evenly over the garment (its layers and trims in one), each with the points of the garment round it.
        internal readonly int[] Seed; readonly int n; internal readonly bool[] Held; // held: goes with the bones
        internal readonly float[] X, V; readonly float[] old, from; // from: where all were a frame ago
        readonly int[] ea, eb; readonly float[] el, wa, wb, least; readonly int[] pointEnd, edgeEnd, bendEnd; // edges, then the pairs two edges apart in a line (bending); each by part, crossing ones last
        readonly float[] shape, shapeFrom, shapeV; // its cut, carried by the hips
        // What touches: points, then the middles of long edges and of wide faces (cc: the third corner, or -1). Each twice: from `samples` on is
        // the side it touched before, kept while it matters (in a fold it lies against two; with one it would go to and fro).
        readonly int[] ca, cb, cc; readonly int samples, all2, single; readonly int[] singleEnd, middleEnd; readonly int[] ta, tb, tc; readonly float[] tu, tv, q0, qs, nn, gap; readonly bool[] on;
        internal readonly float[] Skin; readonly float[] before; // what it lies on, now and a frame ago
        readonly int m; readonly int[] tri, ringStart, ring, besidesStart, besides; readonly float[] normal;
        internal readonly int[] Faces; // of the sheet, all facing out
        // How a garment point goes along: with up to four simulated points round it, turned with the sheet there.
        internal readonly float[] Outside, Room; // how far the garment's own folds and trims stand out of the sheet; the room a layer under it needs
        const int Ties = 4; readonly int points; readonly bool[] heldPoint; readonly int[] tie, beside, besideStart; readonly float[] tieShare, tieAt, tieNormal, tieTangent, alongA, alongB, frame, frame0;

        // rest: every point of the garment in its own cut, at world size and upright, with its shading directions (or null). held: goes with
        // the bones. skinFaces: her skin's faces by skin point.
        internal C2SkirtCloth(float[] rest, float[] normals, float[] tangents, int[] faces, bool[] heldPoint, int skinPoints, int[] skinFaces)
        {
            points = rest.Length / 3; this.heldPoint = heldPoint; int[] layer = C2SkirtLayers.Split(rest, faces); float apart = Even; int[] owner; List<int> seed;
            while (true) { owner = Spread(rest, faces, heldPoint, apart, layer, out seed); if (seed.Count <= Most) break; apart *= 1.15f; }
            Wedges(rest, seed, owner, out pointEnd); Seed = seed.ToArray(); n = Seed.Length; Held = new bool[n]; for (int i = 0; i < n; i++) Held[i] = heldPoint[Seed[i]];
            float[] r = new float[n * 3]; for (int i = 0; i < n * 3; i++) r[i] = rest[Seed[i / 3] * 3 + i % 3]; int[] part = new int[n]; for (int i = 0, q = 0; i < n; i++) { while (i >= pointEnd[q]) q++; part[i] = q; }
            X = new float[n * 3]; V = new float[n * 3]; old = new float[n * 3]; from = new float[n * 3]; shape = new float[n * 3]; shapeFrom = new float[n * 3]; shapeV = new float[n * 3];

            HashSet<int>[] next = new HashSet<int>[n]; for (int i = 0; i < n; i++) next[i] = new HashSet<int>(); List<int>[] pa = Lists(), pb = Lists(), ba = Lists(), bb = Lists(); 
            for (int t = 0; t + 2 < faces.Length; t += 3) for (int k = 0; k < 3; k++)
            {
                int i = owner[faces[t + k]], j = owner[faces[t + (k + 1) % 3]]; if (i < 0 || j < 0 || i == j || !next[i].Add(j)) continue; next[j].Add(i); if (Held[i] && Held[j]) continue;
                int q = part[i] == part[j] ? part[i] : Parts; pa[q].Add(i); pb[q].Add(j);
            }
            HashSet<long> had = new HashSet<long>();
            for (int i = 0; i < n; i++) foreach (int j in next[i]) foreach (int k in next[i])
            {
                if (j >= k || Held[j] && Held[k] || next[j].Contains(k) || had.Contains(Key(j, k))) continue; float jx = r[j * 3] - r[i * 3], jy = r[j * 3 + 1] - r[i * 3 + 1], jz = r[j * 3 + 2] - r[i * 3 + 2], kx = r[k * 3] - r[i * 3], ky = r[k * 3 + 1] - r[i * 3 + 1], kz = r[k * 3 + 2] - r[i * 3 + 2];
                if ((jx * kx + jy * ky + jz * kz) > -.8f * Math.Sqrt((jx * jx + jy * jy + jz * jz) * (kx * kx + ky * ky + kz * kz))) continue; had.Add(Key(j, k)); int q = part[j] == part[k] ? part[j] : Parts; ba[q].Add(j); bb[q].Add(k);
            }
            edgeEnd = Ends(pa, 0); bendEnd = Ends(ba, edgeEnd[Parts]); ea = Joined(pa, ba); eb = Joined(pb, bb);
            el = new float[ea.Length]; wa = new float[ea.Length]; wb = new float[ea.Length]; least = new float[ea.Length];
            for (int e = 0; e < ea.Length; e++) { el[e] = (float)Math.Sqrt(Far(r, ea[e], eb[e])); bool one = Held[ea[e]], two = Held[eb[e]]; wa[e] = one ? 0f : two ? 1f : .5f; wb[e] = two ? 0f : one ? 1f : .5f; least[e] = el[e] * (float)Math.Cos(Math.Min(2.2f, el[e] * .5f / Bow) * .5f); }

            Faces = Outward(faces, owner, r); List<int> sa = new List<int>(), sb = new List<int>(), sc = new List<int>(); singleEnd = new int[Parts]; middleEnd = new int[Parts + 1];
            for (int q = 0, i = 0; q < Parts; q++) { for (; i < pointEnd[q]; i++) { sa.Add(i); sb.Add(i); sc.Add(-1); } singleEnd[q] = sa.Count; } single = sa.Count;
            for (int q = 0, e = 0; q <= Parts; q++)
            {
                for (; e < edgeEnd[q]; e++) if (el[e] > Long) { sa.Add(ea[e]); sb.Add(eb[e]); sc.Add(-1); }
                for (int t = 0; t < Faces.Length; t += 3) { int i = Faces[t], j = Faces[t + 1], k = Faces[t + 2]; if ((part[i] == part[j] && part[j] == part[k] ? part[i] : Parts) != q || Held[i] && Held[j] && Held[k] || Math.Max(Far(r, i, j), Math.Max(Far(r, j, k), Far(r, k, i))) < Wide * Wide) continue; sa.Add(i); sb.Add(j); sc.Add(k); }
                middleEnd[q] = sa.Count;
            }
            ca = sa.ToArray(); cb = sb.ToArray(); cc = sc.ToArray(); samples = ca.Length; all2 = samples * 2; ca = Twice(ca); cb = Twice(cb); cc = Twice(cc); ta = new int[all2]; tb = new int[all2]; tc = new int[all2]; tu = new float[all2]; tv = new float[all2];
            q0 = new float[all2 * 3]; qs = new float[all2 * 3]; nn = new float[all2 * 3]; gap = new float[all2]; on = new bool[all2];

            m = skinPoints; tri = skinFaces; List<int> all = new List<int>();
            Skin = new float[m * 3]; before = new float[m * 3]; normal = new float[m * 3]; normalAt = new int[m]; off2 = new float[n]; near = new int[n]; loose = new bool[n]; longest = new float[n]; hooked = new float[n]; for (int i = 0; i < n; i++) near[i] = -1;
            ringStart = new int[m + 1]; for (int i = 0; i < tri.Length; i++) ringStart[tri[i] + 1]++; for (int i = 0; i < m; i++) ringStart[i + 1] += ringStart[i];
            ring = new int[tri.Length]; int[] w = (int[])ringStart.Clone(); for (int i = 0; i < tri.Length; i++) ring[w[tri[i]]++] = i - i % 3;
            besidesStart = new int[m + 1]; List<int> round = new List<int>();
            for (int i = 0; i < m; i++) { round.Clear(); for (int k = ringStart[i]; k < ringStart[i + 1]; k++) for (int e = 0; e < 3; e++) { int q = tri[ring[k] + e]; if (q != i && !round.Contains(q)) round.Add(q); } all.AddRange(round); besidesStart[i + 1] = all.Count; } besides = all.ToArray();

            // How the sheet is turned at each point: two ways along it, as sums of the ways to its neighbours.
            besideStart = new int[n + 1]; all.Clear(); List<float> fa = new List<float>(), fb = new List<float>(); frame0 = new float[n * 9]; frame = new float[n * 9]; float[] face = new float[n * 3];
            for (int t = 0; t < Faces.Length; t += 3)
            {
                float x, y, z; Cross(r, Faces[t], Faces[t + 1], Faces[t + 2], out x, out y, out z); for (int e = 0; e < 3; e++) { int q = Faces[t + e] * 3; face[q] += x; face[q + 1] += y; face[q + 2] += z; }
            }
            for (int i = 0; i < n; i++)
            {
                float nx = face[i * 3], ny = face[i * 3 + 1], nz = face[i * 3 + 2], l = (float)Math.Sqrt(nx * nx + ny * ny + nz * nz); if (l < 1e-12f) { nx = 1f; ny = nz = 0f; } else { nx /= l; ny /= l; nz /= l; }
                float ax = 0f, ay = 0f, az = 0f; if (Math.Abs(ny) < .8f) ay = 1f; else ax = 1f; float d = ax * nx + ay * ny + az * nz; ax -= d * nx; ay -= d * ny; az -= d * nz; l = 1f / (float)Math.Sqrt(ax * ax + ay * ay + az * az); ax *= l; ay *= l; az *= l; float bx = ny * az - nz * ay, by = nz * ax - nx * az, bz = nx * ay - ny * ax;
                float saa = 1e-9f, sab = 0f, sbb = 1e-9f; foreach (int j in next[i]) { float dx = r[j * 3] - r[i * 3], dy = r[j * 3 + 1] - r[i * 3 + 1], dz = r[j * 3 + 2] - r[i * 3 + 2], u = dx * ax + dy * ay + dz * az, v = dx * bx + dy * by + dz * bz; saa += u * u; sab += u * v; sbb += v * v; }
                float det = saa * sbb - sab * sab; bool flat = !(det > 1e-4f * saa * sbb);
                foreach (int j in next[i]) { float dx = r[j * 3] - r[i * 3], dy = r[j * 3 + 1] - r[i * 3 + 1], dz = r[j * 3 + 2] - r[i * 3 + 2], u = dx * ax + dy * ay + dz * az, v = dx * bx + dy * by + dz * bz; all.Add(j); fa.Add(flat ? 0f : (sbb * u - sab * v) / det); fb.Add(flat ? 0f : (saa * v - sab * u) / det); }
                besideStart[i + 1] = all.Count;
            }
            beside = all.ToArray(); alongA = fa.ToArray(); alongB = fb.ToArray(); Turn(r, frame0, 0, n);
            tie = new int[points * Ties]; tieShare = new float[points * Ties]; tieAt = new float[points * Ties * 3]; if (normals != null) tieNormal = new float[points * Ties * 3]; if (tangents != null) tieTangent = new float[points * Ties * 3];
            Tie(rest, normals, tangents, faces, r, owner, apart * 1.4f, next, layer); Outside = new float[n]; Room = new float[n];
            for (int i = 0; i < points; i++)
            {
                float off = 0f; for (int k = i * Ties; k < (i + 1) * Ties; k++) off += tieShare[k] * tieAt[k * 3 + 2]; off = Math.Max(-Thick, Math.Min(Thick, off));
                for (int k = i * Ties; k < (i + 1) * Ties; k++) if (tieShare[k] > .2f) { int j = tie[k]; Outside[j] = Math.Max(Outside[j], off); }
            }
            if (layer != null)
            {
                int[] mine = new int[n]; float[] way = new float[n * 3], ways = new float[points * 3]; for (int i = 0; i < n; i++) { mine[i] = layer[Seed[i]]; Array.Copy(frame0, i * 9 + 6, way, i * 3, 3); } for (int i = 0; i < points; i++) if (owner[i] >= 0) Array.Copy(way, owner[i] * 3, ways, i * 3, 3);
                layers = new C2SkirtLayers(r, Faces, mine, way, Held, C2SkirtLayers.Between, false); layers.Room(Room); layers.Hang(this, r, way, mine); drawnLayers = new C2SkirtLayers(rest, faces, layer, ways, heldPoint, C2SkirtLayers.Tucked, true);
            }
            Lining(rest, faces, owner); fall = FallPart; touch = TouchPart; look = LookRows; show = ShowRows; turn = TurnRows;
        }
        readonly C2SkirtLayers layers, drawnLayers; // null: it has one
#if TESTVER
        internal int[] Pairs { get { return layers == null ? new int[2] : new int[] { layers.Count, drawnLayers.Count }; } }
#endif
        static int[] Twice(int[] a) { int[] b = new int[a.Length * 2]; a.CopyTo(b, 0); a.CopyTo(b, a.Length); return b; }
        static List<int>[] Lists() { List<int>[] l = new List<int>[Parts + 1]; for (int i = 0; i <= Parts; i++) l[i] = new List<int>(); return l; }
        static int[] Ends(List<int>[] l, int at) { int[] end = new int[Parts + 1]; for (int i = 0; i <= Parts; i++) end[i] = at += l[i].Count; return end; }
        static int[] Joined(List<int>[] a, List<int>[] b) { List<int> l = new List<int>(); foreach (List<int> x in a) l.AddRange(x); foreach (List<int> x in b) l.AddRange(x); return l.ToArray(); }
        // The simulated points in order round the middle, cut into parts of the same size.
        static void Wedges(float[] p, List<int> seed, int[] owner, out int[] end)
        {
            int count = seed.Count; double x = 0, z = 0; foreach (int i in seed) { x += p[i * 3]; z += p[i * 3 + 2]; } x /= count; z /= count;
            double[] angle = new double[count]; int[] order = new int[count], to = new int[count]; for (int i = 0; i < count; i++) { order[i] = i; angle[i] = Math.Atan2(p[seed[i] * 3] - x, p[seed[i] * 3 + 2] - z); }
            Array.Sort(angle, order); int[] was = seed.ToArray(); for (int i = 0; i < count; i++) { seed[i] = was[order[i]]; to[order[i]] = i; } for (int i = 0; i < owner.Length; i++) if (owner[i] >= 0) owner[i] = to[owner[i]];
            end = new int[Parts]; for (int i = 0; i < Parts; i++) end[i] = (int)((long)count * (i + 1) / Parts);
        }
        // The sheet's faces once each (a hem folded inside lies on its own outside), all turned the way that faces away from her.
        internal static int[] Outward(int[] faces, int[] owner, float[] r)
        {
            HashSet<string> had = new HashSet<string>(); List<int[]> all = new List<int[]>(); Dictionary<long, List<int>> by = new Dictionary<long, List<int>>();
            for (int t = 0; t + 2 < faces.Length; t += 3)
            {
                int i = owner[faces[t]], j = owner[faces[t + 1]], k = owner[faces[t + 2]]; if (i < 0 || j < 0 || k < 0 || i == j || j == k || i == k) continue; int lo = Math.Min(i, Math.Min(j, k)), hi = Math.Max(i, Math.Max(j, k)); if (!had.Add(lo + "," + (i + j + k - lo - hi) + "," + hi)) continue;
                foreach (long e in new long[] { Key(i, j), Key(j, k), Key(k, i) }) { List<int> l; if (!by.TryGetValue(e, out l)) by.Add(e, l = new List<int>()); l.Add(all.Count); } all.Add(new int[] { i, j, k });
            }
            // Each by itself: away from the line through her middle, or up. One that stands across that way goes by its neighbours.
            float mx = 0f, mz = 0f; for (int k = 0; k < r.Length; k += 3) { mx += r[k]; mz += r[k + 2]; } mx /= r.Length / 3; mz /= r.Length / 3; bool[] done = new bool[all.Count]; List<int> known = new List<int>(), to = new List<int>(); int at = 0;
            for (int pass = 0; pass < 2; pass++)
            {
                for (int o = 0; o < all.Count; o++)
                {
                    if (done[o]) continue; int[] f = all[o]; float x, y, z; Cross(r, f[0], f[1], f[2], out x, out y, out z); float ox = (r[f[0] * 3] + r[f[1] * 3] + r[f[2] * 3]) / 3f - mx, oz = (r[f[0] * 3 + 2] + r[f[1] * 3 + 2] + r[f[2] * 3 + 2]) / 3f - mz, l = (float)Math.Sqrt(ox * ox + oz * oz) + 1e-9f, way = (x * ox + z * oz) / l + .5f * y;
                    if (pass == 0 && Math.Abs(way) < .25f * Math.Sqrt(x * x + y * y + z * z)) continue; if (way < 0f) { int c = f[1]; f[1] = f[2]; f[2] = c; } done[o] = true; known.Add(o); if (pass == 1) Neighbours(all, by, done, known, ref at);
                }
                if (pass == 0) Neighbours(all, by, done, known, ref at);
            }
            foreach (int[] f in all) to.AddRange(f); return to.ToArray();
        }
        static void Neighbours(List<int[]> all, Dictionary<long, List<int>> by, bool[] done, List<int> known, ref int at)
        {
            for (; at < known.Count; at++) for (int e = 0; e < 3; e++)
            {
                int a = all[known[at]][e], b = all[known[at]][(e + 1) % 3]; foreach (int q in by[Key(a, b)]) { if (done[q]) continue; int[] g = all[q]; done[q] = true; known.Add(q); for (int k = 0; k < 3; k++) if (g[k] == a && g[(k + 1) % 3] == b) { int c = g[0]; g[0] = g[1]; g[1] = c; break; } }
            }
        }
        internal static void Cross(float[] p, int i, int j, int k, out float x, out float y, out float z)
        {
            i *= 3; j *= 3; k *= 3; float ax = p[i], ay = p[i + 1], az = p[i + 2], ux = p[j] - ax, uy = p[j + 1] - ay, uz = p[j + 2] - az, vx = p[k] - ax, vy = p[k + 1] - ay, vz = p[k + 2] - az; x = uy * vz - uz * vy; y = uz * vx - ux * vz; z = ux * vy - uy * vx;
        }
        // Points at least `apart` from each other; every point belongs to the nearest of them. Held ones first: what lies on the waistband stays
        // with it. Then those where layers are sewn together, which both have; other layers have nothing to do with each other (layer null: there is one).
        static bool Same(int[] layer, int i, int seed) { return layer == null || layer[seed] < 0 || layer[seed] == layer[i]; }
        internal static int[] Spread(float[] p, int[] faces, bool[] held, float apart, int[] layer, out List<int> seed)
        {
            int count = p.Length / 3; bool[] used = new bool[count]; foreach (int i in faces) used[i] = true; seed = new List<int>(); int[] own = new int[count]; Dictionary<long, List<int>> cells = new Dictionary<long, List<int>>(); float d2 = apart * apart;
            for (int pass = 0; pass < 3; pass++) for (int i = 0; i < count; i++)
            {
                if (!used[i] || pass != (held[i] ? 0 : layer != null && layer[i] < 0 ? 1 : 2)) continue; int x = (int)Math.Floor(p[i * 3] / apart), y = (int)Math.Floor(p[i * 3 + 1] / apart), z = (int)Math.Floor(p[i * 3 + 2] / apart); bool close = false; List<int> l;
                for (int c = 0; c < 27 && !close; c++) if (cells.TryGetValue(CellKey(x + c % 3 - 1, y + c / 3 % 3 - 1, z + c / 9 - 1), out l)) foreach (int q in l) if (Far(p, i, seed[q]) < d2 && Same(layer, i, seed[q])) { close = true; break; }
                if (close) continue; long key = CellKey(x, y, z); if (!cells.TryGetValue(key, out l)) cells.Add(key, l = new List<int>()); l.Add(seed.Count); seed.Add(i);
            }
            for (int i = 0; i < count; i++)
            {
                own[i] = -1; if (!used[i]) continue; int x = (int)Math.Floor(p[i * 3] / apart), y = (int)Math.Floor(p[i * 3 + 1] / apart), z = (int)Math.Floor(p[i * 3 + 2] / apart); float best = float.MaxValue; List<int> l;
                for (int c = 0; c < 27; c++) if (cells.TryGetValue(CellKey(x + c % 3 - 1, y + c / 3 % 3 - 1, z + c / 9 - 1), out l)) foreach (int q in l) { float d = Far(p, i, seed[q]); if (d < best && Same(layer, i, seed[q])) { best = d; own[i] = q; } }
            }
            return own;
        }
        static long CellKey(int x, int y, int z) { return ((long)(uint)(x & 0x1FFFFF) << 42) | ((long)(uint)(y & 0x1FFFFF) << 21) | (long)(uint)(z & 0x1FFFFF); }
        internal static float Far(float[] p, int i, int j) { float x = p[i * 3] - p[j * 3], y = p[i * 3 + 1] - p[j * 3 + 1], z = p[i * 3 + 2] - p[j * 3 + 2]; return x * x + y * y + z * z; }
        internal static long Key(int i, int j) { return i < j ? ((long)i << 32) | (uint)j : ((long)j << 32) | (uint)i; }
        void Tie(float[] rest, float[] normals, float[] tangents, int[] faces, float[] r, int[] owner, float reach, HashSet<int>[] next, int[] layer)
        {
            // What lies within a few millimetres (the two sides of a folded hem) goes along in exactly the same way.
            HashSet<int> near = new HashSet<int>(); List<int> close = new List<int>(), first; int[] with = Spread(rest, faces, heldPoint, .004f, layer, out first);
            for (int i = 0; i < points; i++)
            {
                for (int k = 0; k < Ties; k++) tie[i * Ties + k] = owner[i] < 0 ? 0 : owner[i]; if (owner[i] < 0) continue; int at = i * Ties, used = 0, o = first[with[i]]; float sum = 0f; bool still = heldPoint[i]; if (heldPoint[o] != still) o = i; near.Clear(); near.Add(owner[o]); foreach (int j in next[owner[o]]) { near.Add(j); foreach (int k in next[j]) near.Add(k); } close.Clear(); foreach (int j in near) if ((!still || Held[j]) && (layer == null || layer[i] < 0 || Same(layer, i, Seed[j]))) close.Add(j); if (close.Count == 0) { tieShare[at] = 0f; continue; }
                float px = rest[i * 3], py = rest[i * 3 + 1], pz = rest[i * 3 + 2]; float[] d = new float[close.Count]; for (int q = 0; q < d.Length; q++) { int j = close[q] * 3; float x = rest[o * 3] - r[j], y = rest[o * 3 + 1] - r[j + 1], z = rest[o * 3 + 2] - r[j + 2]; d[q] = (float)Math.Sqrt(x * x + y * y + z * z); }
                float[] sorted = (float[])d.Clone(); Array.Sort(sorted); float to4 = Math.Max(sorted.Length > Ties ? Math.Min(reach, sorted[Ties]) : reach, sorted[0] * 1.01f + 1e-5f);
                while (used < Ties) { int best = -1; for (int q = 0; q < d.Length; q++) if (d[q] < to4 && (best < 0 || d[q] < d[best])) best = q; if (best < 0) break; float s = 1f - d[best] / to4; s *= s; tie[at + used] = close[best]; tieShare[at + used] = s; sum += s; d[best] = float.MaxValue; used++; }
                for (int k = 0; k < Ties; k++)
                {
                    tieShare[at + k] /= sum; int j = tie[at + k], f = j * 9, to = (at + k) * 3; Along(f, px - r[j * 3], py - r[j * 3 + 1], pz - r[j * 3 + 2], tieAt, to); // in the sheet's own ways there
                    if (normals != null) Along(f, normals[i * 3], normals[i * 3 + 1], normals[i * 3 + 2], tieNormal, to); if (tangents != null) Along(f, tangents[i * 3], tangents[i * 3 + 1], tangents[i * 3 + 2], tieTangent, to);
                }
            }
        }
        // A lining a millimetre or two inside, with its faces parted the other way, would come through its own outside wherever
        // the sheet bends: nobody sees it there, so it goes deeper, by four times as much as it is inside already and Deep at most.
        internal static float Deep = .005f, Deeper = 4f;
        void Lining(float[] rest, int[] faces, int[] owner)
        {
            float[] way = new float[points], size = new float[points];
            for (int t = 0; t + 2 < faces.Length; t += 3)
            {
                float x, y, z; Cross(rest, faces[t], faces[t + 1], faces[t + 2], out x, out y, out z); float l = (float)Math.Sqrt(x * x + y * y + z * z);
                for (int e = 0; e < 3; e++) { int i = faces[t + e], f = owner[i] * 9 + 6; if (f < 0) continue; way[i] += x * frame0[f] + y * frame0[f + 1] + z * frame0[f + 2]; size[i] += l; }
            }
            for (int i = 0; i < points; i++)
            {
                if (heldPoint[i] || !(way[i] < -.5f * size[i])) continue; float off = -Outside[owner[i]]; for (int k = i * Ties; k < (i + 1) * Ties; k++) off += tieShare[k] * tieAt[k * 3 + 2];
                if (off < 0f) for (int k = i * Ties; k < (i + 1) * Ties; k++) tieAt[k * 3 + 2] += Math.Max(-Deep, off * Deeper);
            }
        }
        void Along(int f, float x, float y, float z, float[] to, int at) { for (int c = 0; c < 3; c++) to[at + c] = x * frame0[f + c * 3] + y * frame0[f + c * 3 + 1] + z * frame0[f + c * 3 + 2]; }
        void Turn(float[] x, float[] f, int first, int last)
        {
            for (int i = first; i < last; i++)
            {
                float ax = 0f, ay = 0f, az = 0f, bx = 0f, by = 0f, bz = 0f, px = x[i * 3], py = x[i * 3 + 1], pz = x[i * 3 + 2];
                for (int k = besideStart[i]; k < besideStart[i + 1]; k++) { int j = beside[k] * 3; float dx = x[j] - px, dy = x[j + 1] - py, dz = x[j + 2] - pz, a = alongA[k], b = alongB[k]; ax += dx * a; ay += dy * a; az += dz * a; bx += dx * b; by += dy * b; bz += dz * b; }
                float nx = ay * bz - az * by, ny = az * bx - ax * bz, nz = ax * by - ay * bx, l = nx * nx + ny * ny + nz * nz, m2 = ax * ax + ay * ay + az * az; int q = i * 9; if (!(l > 1e-14f) || !(m2 > 1e-10f)) { if (f[q] == 0f && f[q + 1] == 0f && f[q + 2] == 0f) { f[q] = f[q + 4] = f[q + 8] = 1f; } continue; }
                l = 1f / (float)Math.Sqrt(l); nx *= l; ny *= l; nz *= l; l = 1f / (float)Math.Sqrt(m2); ax *= l; ay *= l; az *= l; f[q] = ax; f[q + 1] = ay; f[q + 2] = az; f[q + 3] = ny * az - nz * ay; f[q + 4] = nz * ax - nx * az; f[q + 5] = nx * ay - ny * ax; f[q + 6] = nx; f[q + 7] = ny; f[q + 8] = nz;
            }
        }
        // Where every point of the garment is now, and the shading directions of the free ones (or null). now: as in Frame.
        float[] showNow, showAt, showNormal, showTangent; readonly C2WorkerPool.Body fall, touch, look, show, turn;
        internal void Shown(float[] now, float[] at, float[] normals, float[] tangents)
        {
            C2HostParallel.For(n, C2HostParallel.ChunkCount(n * 4), turn); showNow = now; showAt = at; showNormal = normals; showTangent = tangents;
            try { C2HostParallel.For(points, C2HostParallel.ChunkCount(points * 2), show); } finally { showNow = showAt = showNormal = showTangent = null; } if (drawnLayers != null) drawnLayers.Tuck(at, heldPoint, this);
            if (Others.Ground.Any) for (int i = 0; i < points; i++) if (!heldPoint[i]) Others.Ground.Lift(at, i, tie[i * Ties]);
        }
        // A point of the garment that is about to go somewhere: it ends no closer to her skin than Bare, by what the simulated point it hangs on most touches.
        internal static float Bare = .006f;
        internal void Spare(int point, float[] at, float[] go)
        {
            for (int s = tie[point * Ties], round = 0; round < 2; round++, s += samples)
            {
                if (!on[s]) continue; int k = s * 3, i = point * 3, a = ta[s] * 3, b = tb[s] * 3, c = tc[s] * 3; float u = tu[s], v = tv[s], w = 1f - u - v, nx = nn[k], ny = nn[k + 1], nz = nn[k + 2], into = -(go[i] * nx + go[i + 1] * ny + go[i + 2] * nz);
                float over = (at[i] - Skin[a] * w - Skin[b] * u - Skin[c] * v) * nx + (at[i + 1] - Skin[a + 1] * w - Skin[b + 1] * u - Skin[c + 1] * v) * ny + (at[i + 2] - Skin[a + 2] * w - Skin[b + 2] * u - Skin[c + 2] * v) * nz - Bare; float back = into - over; if (back > 0f) { go[i] += nx * back; go[i + 1] += ny * back; go[i + 2] += nz * back; }
            }
        }
        // How the sheet of its cut is turned at each point now.
        internal void CutTurns(float[] f) { Turn(shape, f, 0, n); }
        // The first nine of twelve numbers a point, evened out with those round it; the points wanted only.
        internal void Evened(float[] a, float[] to, bool[] wanted)
        {
            int[] list = beside, start = besideStart;
            for (int i = 0; i < n; i++)
            {
                int o = i * 12, first = start[i], end = start[i + 1]; if (!wanted[i] || end == first) { Array.Copy(a, o, to, o, 9); continue; }
                float s0 = 0f, s1 = 0f, s2 = 0f, s3 = 0f, s4 = 0f, s5 = 0f, s6 = 0f, s7 = 0f, s8 = 0f, share = .5f / (end - first);
                for (int k = first; k < end; k++) { int q = list[k] * 12; s0 += a[q]; s1 += a[q + 1]; s2 += a[q + 2]; s3 += a[q + 3]; s4 += a[q + 4]; s5 += a[q + 5]; s6 += a[q + 6]; s7 += a[q + 7]; s8 += a[q + 8]; }
                to[o] = a[o] * .5f + s0 * share; to[o + 1] = a[o + 1] * .5f + s1 * share; to[o + 2] = a[o + 2] * .5f + s2 * share; to[o + 3] = a[o + 3] * .5f + s3 * share; to[o + 4] = a[o + 4] * .5f + s4 * share; to[o + 5] = a[o + 5] * .5f + s5 * share; to[o + 6] = a[o + 6] * .5f + s6 * share; to[o + 7] = a[o + 7] * .5f + s7 * share; to[o + 8] = a[o + 8] * .5f + s8 * share;
            }
        }
        internal float[] CutNow { get { return shape; } } internal float[] Turns { get { return frame; } }
        void TurnRows(int first, int last, int chunk) { Turn(X, frame, first, last); }
        void ShowRows(int first, int last, int chunk) { Blend(tieAt, showAt, true, first, last); if (showNormal != null) Blend(tieNormal, showNormal, false, first, last); if (showTangent != null) Blend(tieTangent, showTangent, false, first, last); }
        void Blend(float[] at, float[] to, bool place, int first, int last)
        {
            float[] x = X, f = frame;
            for (int i = first; i < last; i++)
            {
                float px = 0f, py = 0f, pz = 0f;
                if (heldPoint[i])
                {   // where the bones have it
                    if (place) { to[i * 3] = showNow[i * 3]; to[i * 3 + 1] = showNow[i * 3 + 1]; to[i * 3 + 2] = showNow[i * 3 + 2]; } continue;
                }
                for (int k = i * Ties, end = k + Ties; k < end; k++)
                {
                    float s = tieShare[k]; if (s == 0f) break; int j = tie[k], q = j * 9, c = k * 3; float a = at[c], b = at[c + 1], d = at[c + 2]; if (place) { px += s * x[j * 3]; py += s * x[j * 3 + 1]; pz += s * x[j * 3 + 2]; }
                    px += s * (a * f[q] + b * f[q + 3] + d * f[q + 6]); py += s * (a * f[q + 1] + b * f[q + 4] + d * f[q + 7]); pz += s * (a * f[q + 2] + b * f[q + 5] + d * f[q + 8]);
                }
                to[i * 3] = px; to[i * 3 + 1] = py; to[i * 3 + 2] = pz;
            }
        }

        // At rest as the bones have it: that lies over her thighs, where its own cut would be cut by them.
        internal void Reset(float[] now, float[] cut)
        {
            quiet = 0f; Array.Clear(loose, 0, n); Array.Clear(hooked, 0, n); freed = 0; if (layers != null) layers.Free(); Pick(now, X); Array.Clear(V, 0, V.Length); Array.Copy(X, from, X.Length); Pick(cut, shape); Pick(cut, shapeFrom); for (int i = 0; i < n; i++) near[i] = -1; Turn(X, frame, 0, n); Array.Copy(Skin, before, Skin.Length); Find();
        }
        // Put on in whatever pose she has: hanging in its own cut round legs that stand straight, and from there they go to where they are (Skin).
        // The game's own skirt may have them through it already, and what is through it stays through it. What of it hangs below the ground is lifted onto that meanwhile.
        internal static int Led = 20, Settled = 10; const float LedStep = .03f;
        internal Action<float[]> Stand; // writes her skin as if she stood straight, where her hips are now
        internal void PutOn(float[] now, float[] cut)
        {
            if (Stand == null) { Reset(now, cut); return; } float[] goal = (float[])Skin.Clone(); Stand(Skin); Reset(cut, cut); float[] first = (float[])Skin.Clone(); if (Gather != null) Gather(Round); See(true);
            for (int i = 1; i <= Led + Settled; i++) { Between(first, goal, Ease(i / (float)Led)); Go(now, cut, LedStep); if (Others.Ground.Any) See(false); }
            rise = false;
        }
        static float Ease(float t) { return t >= 1f ? 1f : t * t * (3f - 2f * t); }
        void Between(float[] a, float[] b, float t) { for (int k = 0; k < a.Length; k++) Skin[k] = a[k] + (b[k] - a[k]) * t; }
        // Another pose from one frame to the next: her legs go there a bit at a time, or they would be on the other side of the cloth.
        internal static float Leap = .1f; const float LeapPart = .05f; const int MostParts = 20; float[] leapFrom, leapTo;
        internal float Leapt; // how far her skin went against the hips
        internal void Frame(float[] now, float[] cut, float dt) { if (!(dt > 1e-4f)) return; Lead(now, cut, dt); if (rise && Others.Ground.Sunk > TooDeep) PutOn(now, cut); rise = false; if (Legs != null && Stand != null && LookEvery > 0) MindLegs(now, cut); }
        // A leg can end up beside the skirt all the same, when the hem gets under a foot in the pose between two others. Nothing would bring it back:
        // so when the cloth goes across the inside of a leg, she puts it on again. Where that does not help, the next try waits until her legs have gone further.
        internal float[] Legs; // hip, knee and ankle of either leg, where they are now
        internal static int LookEvery = 8; internal int Rehung; int sinceLook, across; float patience, gone;
        void MindLegs(float[] now, float[] cut)
        {
            gone += Leapt; if (Leapt > Leap) { across = 1; return; } // not in between
            if (across == 0 && ++sinceLook < LookEvery) return; sinceLook = 0; if (!Across()) { across = 0; patience = 0f; return; }
            if (++across < 2 || gone < patience) return; Rehung++; PutOn(now, cut); across = 0; gone = 0f; patience = Across() ? Math.Min(8f, Math.Max(.5f, patience * 2f)) : 0f;
        }
        bool Across()
        {
            float[] l = Legs, p = X;
            for (int t = 0; t < Faces.Length; t += 3)
            {
                int i = Faces[t], j = Faces[t + 1], k = Faces[t + 2]; if (Held[i] && Held[j] && Held[k]) continue; int a = i * 3, b = j * 3, c = k * 3;
                float ax = p[a], ay = p[a + 1], az = p[a + 2], ux = p[b] - ax, uy = p[b + 1] - ay, uz = p[b + 2] - az, vx = p[c] - ax, vy = p[c + 1] - ay, vz = p[c + 2] - az, nx = uy * vz - uz * vy, ny = uz * vx - ux * vz, nz = ux * vy - uy * vx;
                for (int s = 0; s < 4; s++)
                {
                    int q = (s + s / 2) * 3; float ox = l[q] - ax, oy = l[q + 1] - ay, oz = l[q + 2] - az, dx = l[q + 3] - l[q], dy = l[q + 4] - l[q + 1], dz = l[q + 5] - l[q + 2], h = nx * ox + ny * oy + nz * oz, d = nx * dx + ny * dy + nz * dz;
                    if (d == 0f) continue; float w = -h / d; if (!(w >= 0f && w <= 1f)) continue; ox += dx * w; oy += dy * w; oz += dz * w; float n2 = nx * nx + ny * ny + nz * nz; // where it meets the face's plane
                    float e = (nx * (uy * oz - uz * oy) + ny * (uz * ox - ux * oz) + nz * (ux * oy - uy * ox)) / n2, f = (nx * (oy * vz - oz * vy) + ny * (oz * vx - ox * vz) + nz * (ox * vy - oy * vx)) / n2; if (e >= 0f && f >= 0f && e + f <= 1f) return true;
                }
            }
            return false;
        }
        void Lead(float[] now, float[] cut, float dt)
        {
            float x = 0f, y = 0f, z = 0f, far = 0f; for (int i = 0; i < n; i++) { int k = i * 3, c = Seed[i] * 3; x += cut[c] - shape[k]; y += cut[c + 1] - shape[k + 1]; z += cut[c + 2] - shape[k + 2]; } x /= n; y /= n; z /= n; int rows = 0;
            for (int k = 0; k < Skin.Length; k += 12, rows++) { float a = Skin[k] - before[k] - x, b = Skin[k + 1] - before[k + 1] - y, c = Skin[k + 2] - before[k + 2] - z; far += a * a + b * b + c * c; }
            Leapt = (float)Math.Sqrt(far / Math.Max(1, rows)); if (!(Leapt > Leap)) { Go(now, cut, dt); return; }
            if (leapTo == null) { leapTo = new float[Skin.Length]; leapFrom = new float[Skin.Length]; } Array.Copy(Skin, leapTo, Skin.Length); Array.Copy(before, leapFrom, Skin.Length); Along(leapFrom, x, y, z);
            int parts = Math.Min(MostParts, (int)Math.Ceiling(Leapt / LeapPart)); for (int i = 1; i <= parts; i++) { Between(leapFrom, leapTo, Ease(i / (float)parts)); Go(now, cut, Math.Max(dt / parts, LedStep)); if (Others.Ground.Any) { See(false); rise = true; } }
        }
        void Pick(float[] all, float[] to) { for (int i = 0; i < n; i++) { int k = Seed[i] * 3; to[i * 3] = all[k]; to[i * 3 + 1] = all[k + 1]; to[i * 3 + 2] = all[k + 2]; } }

        // Paused: it goes along with her hips as it hangs.
        internal void Carry(float[] now, float[] cut)
        {
            Array.Copy(shape, shapeFrom, shape.Length); Pick(cut, shape); Array.Copy(Skin, before, Skin.Length);
            for (int k = 0; k < X.Length; k++) from[k] = old[k] = X[k] = Held[k / 3] ? now[Seed[k / 3] * 3 + k % 3] : X[k] + shape[k] - shapeFrom[k];
        }

        // One part of a frame, mostly all of it. now: where the bones put every point (used for the held ones), cut: its own shape carried by the hips. Skin is set before.
        float[] bonesNow; float due, h, inverse, pull, drag, air; int steps, step; bool speed;
        void Go(float[] now, float[] cut, float dt)
        {
            Lap(-1);
            // Every step is as long as any other: how it lies depends a little on that, and with the frames' own uneven times it would never be still.
            due = Math.Min(due + dt, MostSteps * Step + Step); steps = Math.Max(1, Math.Min(MostSteps, (int)(due / Step))); due = Math.Max(-Step, due - steps * Step); h = Step; inverse = 1f / h;
            float omega = 2f * 3.14159265f * Shape; pull = omega * omega; drag = 2f * Calm * omega; air = Math.Max(0f, 1f - Air * h);
            Array.Copy(shape, shapeFrom, shape.Length); Pick(cut, shape); if (Far(now, cut)) return;
            for (int i = 0; i < X.Length; i++) { from[i] = X[i]; shapeV[i] = (shape[i] - shapeFrom[i]) / (h * steps); }
            // Where each contact's spot on the skin starts; it goes to where the same spot is now.
            for (int s = 0; s < all2; s++) if (on[s]) { int k = s * 3, a = ta[s] * 3, b = tb[s] * 3, c = tc[s] * 3; float u = tu[s], v = tv[s], w = 1f - u - v; for (int d = 0; d < 3; d++) { q0[k + d] = before[a + d] * w + before[b + d] * u + before[c + d] * v; qs[k + d] = (Skin[a + d] * w + Skin[b + d] * u + Skin[c + d] * v - q0[k + d]) / steps; } }
            if (layers != null) layers.Look(this, dt, !still); Lap(0); bonesNow = now; speed = false; int chunks = Math.Min(Parts, C2HostParallel.ChunkCount(n * 8));
            for (step = 1; step <= steps; step++)
            {
                C2HostParallel.For(Parts, chunks, fall); Stretch(edgeEnd[Parts - 1], edgeEnd[Parts], 1f); Bends(bendEnd[Parts - 1], bendEnd[Parts]); if (layers != null) { layers.Apart(X, Held); layers.Hold(X); } Lap(1);
                C2HostParallel.For(Parts, chunks, touch); Out(middleEnd[Parts - 1], samples); Out(samples + middleEnd[Parts - 1], all2); speed = true; Lap(2);
            }
            for (int i = 0; i < V.Length; i++) V[i] = (X[i] - old[i]) * inverse; bonesNow = null;
            still = Unmoved(); bool rest = still && freed == 0 && (layers == null || !layers.Busy) && !(Others.Near > 0 && Others.Moved); Array.Copy(Skin, before, Skin.Length); Hooks(dt); Find(); Lap(3);
            for (int round = 0; round < 3 && Clear() > 0; round++) { }
            quiet = rest ? quiet + dt : 0f; if (quiet > .5f) { float go = Math.Max(0f, 1f - (quiet - .5f) * 1.25f); for (int k = 0; k < X.Length; k++) { X[k] = from[k] + (X[k] - from[k]) * go; V[k] *= go; } } Lap(4);
        }
        // Nothing that carries it has moved: after a while it stays as it lies, whatever still pulls it to and fro.
        float quiet; bool still; // quiet: seconds
        bool Unmoved()
        {
            const float least = 5e-5f; for (int k = 0; k < shape.Length; k++) if (Math.Abs(shape[k] - shapeFrom[k]) > least) return false;
            for (int s = 0; s < samples; s++) if (on[s]) { int a = ta[s] * 3; for (int e = 0; e < 3; e++) if (Math.Abs(Skin[a + e] - before[a + e]) > least) return false; } return true;
        }
        // Put somewhere else in one frame (further than any dash): it goes along as it is. Turned over or grown on top of that, it is put on again.
        const float Dash = .15f, Lost = .3f;
        bool Far(float[] now, float[] cut)
        {
            float x = 0f, y = 0f, z = 0f, off = 0f; for (int k = 0; k < shape.Length; k += 3) { x += shape[k] - shapeFrom[k]; y += shape[k + 1] - shapeFrom[k + 1]; z += shape[k + 2] - shapeFrom[k + 2]; } x /= n; y /= n; z /= n;
            float l = (float)Math.Sqrt(x * x + y * y + z * z); if (l > Dash) { Along(X, x, y, z); Along(shapeFrom, x, y, z); Along(before, x, y, z); if (Gather != null) Gather(Close); See(true); rise = true; }
            for (int k = 0; k < shape.Length; k++) { float d = shape[k] - shapeFrom[k]; off += d * d; } if (off < Lost * Lost * n) return false;
            PutOn(now, cut); return true;
        }
        static void Along(float[] p, float x, float y, float z) { for (int k = 0; k < p.Length; k += 3) { p[k] += x; p[k + 1] += y; p[k + 2] += z; } }
        // How far this frame took the point that went furthest.
        internal float Moved() { float most = 0f; for (int k = 0; k < X.Length; k += 3) { float x = X[k] - from[k], y = X[k + 1] - from[k + 1], z = X[k + 2] - from[k + 2]; most = Math.Max(most, x * x + y * y + z * z); } return (float)Math.Sqrt(most); }
        // How big its cut is now against the one it was made from (1: the same), by some of its free edges.
        internal float Size(float[] cut) { double now = 0, was = 0; for (int e = 0; e < edgeEnd[Parts]; e += 5) if (wa[e] == .5f) { now += Math.Sqrt(Far(cut, Seed[ea[e]], Seed[eb[e]])); was += el[e]; } return was > 0 ? (float)(now / was) : 1f; }
        // Weight, the pull to its cut and the way it had; then its lengths within the part.
        void FallPart(int first, int last, int chunk)
        {
            float t = (float)step / steps;
            for (int q = first; q < last; q++)
            {
                float[] x = X, v = V, o = old, sf = shapeFrom, sh = shape, sv = shapeV; int start = q == 0 ? 0 : pointEnd[q - 1];
                for (int i = start; i < pointEnd[q]; i++)
                {
                    int k = i * 3; float px = x[k], py = x[k + 1], pz = x[k + 2];
                    if (Held[i]) { o[k] = px; o[k + 1] = py; o[k + 2] = pz; int b = Seed[i] * 3; x[k] = from[k] + (bonesNow[b] - from[k]) * t; x[k + 1] = from[k + 1] + (bonesNow[b + 1] - from[k + 1]) * t; x[k + 2] = from[k + 2] + (bonesNow[b + 2] - from[k + 2]) * t; continue; }
                    float vx, vy, vz; if (speed) { vx = (px - o[k]) * inverse; vy = (py - o[k + 1]) * inverse; vz = (pz - o[k + 2]) * inverse; } else { vx = v[k]; vy = v[k + 1]; vz = v[k + 2]; } o[k] = px; o[k + 1] = py; o[k + 2] = pz;
                    float cx = sv[k], cy = sv[k + 1], cz = sv[k + 2]; vx += (pull * (sf[k] + (sh[k] - sf[k]) * t - px) + drag * (cx - vx)) * h; vy += (pull * (sf[k + 1] + (sh[k + 1] - sf[k + 1]) * t - py) + drag * (cy - vy) - Weight) * h; vz += (pull * (sf[k + 2] + (sh[k + 2] - sf[k + 2]) * t - pz) + drag * (cz - vz)) * h;
                    x[k] = px + (cx + (vx - cx) * air) * h; x[k + 1] = py + (cy + (vy - cy) * air) * h; x[k + 2] = pz + (cz + (vz - cz) * air) * h;
                }
                Stretch(q == 0 ? 0 : edgeEnd[q - 1], edgeEnd[q], 1f); Bends(q == 0 ? edgeEnd[Parts] : bendEnd[q - 1], bendEnd[q]);
            }
        }
        void Stretch(int first, int last, float share)
        {
            float[] x = X, len = el, ga = wa, gb = wb; int[] one = ea, two = eb;
            for (int e = first; e < last; e++)
            {
                int i = one[e] * 3, j = two[e] * 3; float xi = x[i], yi = x[i + 1], zi = x[i + 2], xj = x[j], yj = x[j + 1], zj = x[j + 2], dx = xi - xj, dy = yi - yj, dz = zi - zj, l2 = dx * dx + dy * dy + dz * dz; if (l2 < 1e-12f) continue;
                float c = (1f - len[e] / (float)Math.Sqrt(l2)) * share, p = c * ga[e], q = c * gb[e]; x[i] = xi - dx * p; x[i + 1] = yi - dy * p; x[i + 2] = zi - dz * p; x[j] = xj + dx * q; x[j + 1] = yj + dy * q; x[j + 2] = zj + dz * q;
            }
        }
        void Bends(int first, int last)
        {
            float[] x = X, len = el, ga = wa, gb = wb; float[] low = least; int[] one = ea, two = eb; float bend = Bend;
            for (int e = first; e < last; e++)
            {
                int i = one[e] * 3, j = two[e] * 3; float xi = x[i], yi = x[i + 1], zi = x[i + 2], xj = x[j], yj = x[j + 1], zj = x[j + 2], dx = xi - xj, dy = yi - yj, dz = zi - zj, l2 = dx * dx + dy * dy + dz * dz; if (l2 < 1e-12f) continue;
                float l = (float)Math.Sqrt(l2), r = len[e], m = low[e], c = (l < m ? l - m + (m - r) * bend : (l - r) * bend) / l, p = c * ga[e], q = c * gb[e]; x[i] = xi - dx * p; x[i + 1] = yi - dy * p; x[i + 2] = zi - dz * p; x[j] = xj + dx * q; x[j + 1] = yj + dy * q; x[j + 2] = zj + dz * q;
            }
        }
        // Keeps what touches out of the skin as the skin moves, with friction.
        void TouchPart(int first, int last, int chunk) { for (int q = first; q < last; q++) { if (Others.Near > 0) Others.Push(this, q, step, steps); Out(q == 0 ? 0 : singleEnd[q - 1], singleEnd[q]); Out(q == 0 ? single : middleEnd[q - 1], middleEnd[q]); Out(samples + (q == 0 ? 0 : singleEnd[q - 1]), samples + singleEnd[q]); Out(samples + (q == 0 ? single : middleEnd[q - 1]), samples + middleEnd[q]); } }
        // The skin a point lies near at this step: the way out of it, and how far off its place there. False: none near.
        internal bool SkinAt(int i, int step, out float x, out float y, out float z, out float off)
        {
            int k = i * 3; x = nn[k]; y = nn[k + 1]; z = nn[k + 2]; off = 0f; if (!on[i]) return false; off = (X[k] - q0[k] - qs[k] * step) * x + (X[k + 1] - q0[k + 1] - qs[k + 1] * step) * y + (X[k + 2] - q0[k + 2] - qs[k + 2] * step) * z - gap[i]; return true;
        }
        // Her skin under a point as it lies now: the way out of it, and how far off the point is. False: none near.
        internal bool Floor(int i, out float x, out float y, out float z, out float up)
        {
            int k = i * 3, a = ta[i] * 3, b = tb[i] * 3, c = tc[i] * 3; x = nn[k]; y = nn[k + 1]; z = nn[k + 2]; up = 0f; if (!on[i]) return false; float u = tu[i], v = tv[i], w = 1f - u - v; float[] p = Skin;
            up = (X[k] - p[a] * w - p[b] * u - p[c] * v) * x + (X[k + 1] - p[a + 1] * w - p[b + 1] * u - p[c + 1] * v) * y + (X[k + 2] - p[a + 2] * w - p[b + 2] * u - p[c + 2] * v) * z; return true;
        }
        internal float[] Old { get { return old; } } internal readonly C2SkirtTouch Others = new C2SkirtTouch(Parts);
        // What pushes it this frame, before Frame. True: some of it moves next to the cloth.
        internal bool Meet() { bool had = Others.Ground.Any; Gather(Close); See(false); if (!had && Others.Ground.Any) rise = true; return Others.Moved; }
        internal Action<float> Gather; // gives Others what there is so far round the cloth
        const float Close = .06f, Round = .4f; // round it in a frame; and while she puts it on, when it may come to lie much wider than it hangs
        void See(bool placed) { Others.Look(X, Held, pointEnd, Legs, placed); }
        const float TooDeep = .03f; bool rise; // the ground, or another place, has just come: where that has it deep in something, she puts it on again there
        void Out(int first, int last)
        {
            float[] x = X;
            for (int s = first; s < last; s++)
            {
                if (!on[s]) continue; int i = ca[s] * 3, j = cb[s] * 3, l3 = cc[s] * 3, k = s * 3; float qx = q0[k] + qs[k] * step, qy = q0[k + 1] + qs[k + 1] * step, qz = q0[k + 2] + qs[k + 2] * step, nx = nn[k], ny = nn[k + 1], nz = nn[k + 2];
                float px, py, pz; Middle(x, i, j, l3, out px, out py, out pz); float d = gap[s] - ((px - qx) * nx + (py - qy) * ny + (pz - qz) * nz); if (d <= 0f) continue;
                float mx, my, mz; Middle(old, i, j, l3, out mx, out my, out mz); mx = px - mx - qs[k]; my = py - my - qs[k + 1]; mz = pz - mz - qs[k + 2]; float mn = mx * nx + my * ny + mz * nz;
                mx -= mn * nx; my -= mn * ny; mz -= mn * nz; float l = (float)Math.Sqrt(mx * mx + my * my + mz * mz), r = l > 1e-9f && !Held[ca[s]] ? Math.Min(1f, Rub * d / l) : 0f;
                Move(x, i, j, l3, nx * d - mx * r, ny * d - my * r, nz * d - mz * r);
                // Coming out of the skin is no speed of its own: it leaves with the skin's, or it would be shot off.
                float shot = mn + d - Soft; if (shot > 0f) Move(old, i, j, l3, nx * shot, ny * shot, nz * shot);
            }
        }
        static void Middle(float[] p, int i, int j, int k, out float x, out float y, out float z)
        {
            if (k < 0) { x = (p[i] + p[j]) * .5f; y = (p[i + 1] + p[j + 1]) * .5f; z = (p[i + 2] + p[j + 2]) * .5f; }
            else { const float third = 1f / 3f; x = (p[i] + p[j] + p[k]) * third; y = (p[i + 1] + p[j + 1] + p[k + 1]) * third; z = (p[i + 2] + p[j + 2] + p[k + 2]) * third; }
        }
        // The middle by as much; where some of its corners are held, the free ones do it all.
        void Move(float[] x, int i, int j, int k, float dx, float dy, float dz)
        {
            if (i == j) { x[i] += dx; x[i + 1] += dy; x[i + 2] += dz; return; }
            bool a = !Held[i / 3], b = !Held[j / 3], c = k >= 0 && !Held[k / 3]; int free = (a ? 1 : 0) + (b ? 1 : 0) + (c ? 1 : 0), all = k < 0 ? 2 : 3; if (free < all) { float s = (float)all / free; dx *= s; dy *= s; dz *= s; }
            if (a) { x[i] += dx; x[i + 1] += dy; x[i + 2] += dz; } if (b) { x[j] += dx; x[j + 1] += dy; x[j + 2] += dz; } if (c) { x[k] += dx; x[k + 1] += dy; x[k + 2] += dz; }
        }
        // After Find: out of the skin as it is drawn now.
        int Clear()
        {
            float[] x = X, f = Skin; int moved = 0;
            for (int s = 0; s < all2; s++)
            {
                if (!on[s]) continue; int i = ca[s] * 3, j = cb[s] * 3, l3 = cc[s] * 3, k = s * 3, a = ta[s] * 3, b = tb[s] * 3, c = tc[s] * 3; float u = tu[s], v = tv[s], w = 1f - u - v, nx = nn[k], ny = nn[k + 1], nz = nn[k + 2];
                float px, py, pz; Middle(x, i, j, l3, out px, out py, out pz); float d = gap[s] - ((px - f[a] * w - f[b] * u - f[c] * v) * nx + (py - f[a + 1] * w - f[b + 1] * u - f[c + 1] * v) * ny + (pz - f[a + 2] * w - f[b + 2] * u - f[c + 2] * v) * nz);
                if (d <= 1e-5f) continue; if (d > 1e-4f) moved++; Move(x, i, j, l3, nx * d, ny * d, nz * d);
            }
            Count(moved); return moved;
        }

        // Skin normals, worked out only where something lies near (two threads may do the same one: they get the same).
        readonly int[] normalAt; int pass;
        void Normal(int i)
        {
            if (normalAt[i] == pass) return; float x = 0f, y = 0f, z = 0f, ax, ay, az;
            for (int r = ringStart[i], end = ringStart[i + 1]; r < end; r++) { int t = ring[r]; Cross(Skin, tri[t], tri[t + 1], tri[t + 2], out ax, out ay, out az); x += ax; y += ay; z += az; }
            float l = x * x + y * y + z * z; l = l > 1e-20f ? 1f / (float)Math.Sqrt(l) : 0f; normal[i * 3] = x * l; normal[i * 3 + 1] = y * l; normal[i * 3 + 2] = z * l; System.Threading.Thread.VolatileWrite(ref normalAt[i], pass);
        }

        // Skin points in a grid, and the nearest spot of the skin for everything that can touch.
        const float Cell = .04f; int[] start = new int[1], item, cellOf; int gx, gy, gz; float ox, oy, oz; readonly int[] near; readonly float[] off2; // near: the skin point each simulated point is next to
        void Find()
        {
            float x0 = float.MaxValue, y0 = x0, z0 = x0, x1 = -x0, y1 = x1, z1 = x1; float[] p = Skin, x = X;
            for (int i = 0; i < x.Length; i += 3) { if (x[i] < x0) x0 = x[i]; if (x[i] > x1) x1 = x[i]; if (x[i + 1] < y0) y0 = x[i + 1]; if (x[i + 1] > y1) y1 = x[i + 1]; if (x[i + 2] < z0) z0 = x[i + 2]; if (x[i + 2] > z1) z1 = x[i + 2]; }
            if (!(x1 - x0 < 4f && y1 - y0 < 4f && z1 - z0 < 4f)) { Array.Clear(on, 0, all2); return; }
            ox = x0 - Reach; oy = y0 - Reach; oz = z0 - Reach; gx = (int)((x1 - x0 + 2f * Reach) / Cell) + 1; gy = (int)((y1 - y0 + 2f * Reach) / Cell) + 1; gz = (int)((z1 - z0 + 2f * Reach) / Cell) + 1; int cells = gx * gy * gz;
            if (start.Length < cells + 2) start = new int[cells + 2]; else Array.Clear(start, 0, cells + 2); if (item == null) { item = new int[m]; cellOf = new int[m]; } const float per = 1f / Cell;
            for (int i = 0; i < m; i++) { int k = i * 3; float fx = (p[k] - ox) * per, fy = (p[k + 1] - oy) * per, fz = (p[k + 2] - oz) * per; int c = fx < 0f || fy < 0f || fz < 0f || fx >= gx || fy >= gy || fz >= gz ? -1 : ((int)fz * gy + (int)fy) * gx + (int)fx; cellOf[i] = c; if (c >= 0) start[c + 2]++; }
            for (int c = 2; c < cells + 2; c++) start[c] += start[c - 1]; for (int i = 0; i < m; i++) if (cellOf[i] >= 0) item[start[cellOf[i] + 1]++] = i;
            pass++; lookFrom = 0; C2HostParallel.For(single, C2HostParallel.ChunkCount(single * 6), look); lookFrom = single; C2HostParallel.For(samples - single, C2HostParallel.ChunkCount((samples - single) * 6), look);
        }
        int lookFrom;
        void LookRows(int first, int last, int chunk) { for (int s = lookFrom + first; s < lookFrom + last; s++) Look(s); }
        // Hooked on the wrong side of a leg it would stay there, pulled long: after a moment that part lets go of the skin, until it is back with the rest.
        internal static float Pulled = 2.4f, Rejoined = 1.5f; bool[] loose; float[] longest, hooked; int freed;
        void Hooks(float dt)
        {
            float[] x = X; Array.Clear(longest, 0, n);
            for (int e = 0, end = edgeEnd[Parts]; e < end; e++)
            {
                int a = ea[e], b = eb[e], i = a * 3, j = b * 3; float dx = x[i] - x[j], dy = x[i + 1] - x[j + 1], dz = x[i + 2] - x[j + 2], l = (dx * dx + dy * dy + dz * dz) / (el[e] * el[e]); if (l > longest[a]) longest[a] = l; if (l > longest[b]) longest[b] = l;
            }
            freed = 0;
            for (int i = 0; i < n; i++)
            {
                if (hooked[i] < 0f) { if (longest[i] < Rejoined * Rejoined) hooked[i] = 0f; continue; } // letting go did not help (something holds it): not again until it hangs freely
                if (loose[i]) { hooked[i] += dt; bool back = longest[i] < Rejoined * Rejoined; if (back || hooked[i] > 1.5f) { loose[i] = false; hooked[i] = back ? 0f : -1f; } else freed++; }
                else if (longest[i] > Pulled * Pulled && !Held[i]) { hooked[i] += dt; if (hooked[i] > .1f) { loose[i] = true; hooked[i] = 0f; freed++; } } else hooked[i] = 0f;
            }
        }
        void Look(int s)
        {
            float[] p = Skin, x = X; int pa = ca[s], pb = cb[s], pc = cc[s], best; float px, py, pz, b1; bool held = false; if (loose[pa] || loose[pb] || pc >= 0 && loose[pc]) { on[s] = on[samples + s] = false; if (pa == pb) { near[pa] = -1; off2[pa] = float.MaxValue; } return; } Middle(x, pa * 3, pb * 3, pc * 3, out px, out py, out pz); bool had = on[s]; on[s] = false; Again(samples + s, px, py, pz);
            if (pa == pb)
            {   // from last frame's place along the skin; now and then also whatever else is nearer
                if (Held[pa]) held = true; best = near[pa]; b1 = float.MaxValue; if (best >= 0) best = Walk(best, px, py, pz, out b1);
                if (best < 0 || (s + pass) % 3 == 0)
                {
                    if (b1 > Reach * Reach) b1 = Reach * Reach; float r = (float)Math.Sqrt(b1);
                    int cx0 = Math.Max(0, (int)((px - ox - r) / Cell)), cx1 = Math.Min(gx - 1, (int)((px - ox + r) / Cell)), cy0 = Math.Max(0, (int)((py - oy - r) / Cell)), cy1 = Math.Min(gy - 1, (int)((py - oy + r) / Cell)), cz0 = Math.Max(0, (int)((pz - oz - r) / Cell)), cz1 = Math.Min(gz - 1, (int)((pz - oz + r) / Cell));
                    for (int cz = cz0; cz <= cz1; cz++) for (int cy = cy0; cy <= cy1; cy++) for (int q = start[(cz * gy + cy) * gx + cx0], end = start[(cz * gy + cy) * gx + cx1 + 1]; q < end; q++)
                    { int v = item[q], k = v * 3; float dx = p[k] - px, dy = p[k + 1] - py, dz = p[k + 2] - pz, d = dx * dx + dy * dy + dz * dz; if (d < b1) { b1 = d; best = v; } }
                }
                near[pa] = best; off2[pa] = best < 0 ? float.MaxValue : b1; if (best < 0) return;
            }
            else
            {   // between points: from the skin next to the nearest of them
                best = near[pa]; b1 = off2[pa]; if (off2[pb] < b1) { b1 = off2[pb]; best = near[pb]; } if (pc >= 0 && off2[pc] < b1) best = near[pc]; if (best < 0) return; best = Walk(best, px, py, pz, out b1);
            }
            if (b1 > Reach * Reach) return; float most = float.MaxValue; int ia = 0, ib = 0, ic = 0; float U = 0f, W = 0f; int[] f = tri;
            for (int r = ringStart[best], end = ringStart[best + 1]; r < end; r++)
            {
                int t = ring[r], a = f[t], b = f[t + 1], c = f[t + 2]; float u, w, d = Closest(px, py, pz, p, a * 3, b * 3, c * 3, out u, out w); if (d < most) { most = d; ia = a; ib = b; ic = c; U = u; W = w; }
            }
            // On the rim of what lies round it: the next ring may be nearer.
            float rest = 1f - U - W;
            if ((ia == best ? rest : ib == best ? U : W) < .02f)
            {
                int second = ia != best && rest >= .4f ? ia : ib != best && U >= .4f ? ib : ic != best && W >= .4f ? ic : -1;
                if (second >= 0) for (int r = ringStart[second], end = ringStart[second + 1]; r < end; r++) { int t = ring[r], a = f[t], b = f[t + 1], c = f[t + 2]; if (a == best || b == best || c == best) continue; float u, w, d = Closest(px, py, pz, p, a * 3, b * 3, c * 3, out u, out w); if (d < most) { most = d; ia = a; ib = b; ic = c; U = u; W = w; } }
            }
            if (!(most < Reach * Reach) || held) return; int to = samples + s, oa = ta[s], ob = tb[s], oc = tc[s]; Touch(s, ia, ib, ic, U, W); if (!on[s]) return; float off = Off(s, px, py, pz);
            if (had && (oa != ia || ob != ib || oc != ic) && !(on[to] && ta[to] == oa && tb[to] == ob))
            {   // the one of last frame stays if it is the tighter of the two
                int a2 = ta[to], b2 = tb[to], c2 = tc[to]; float was = on[to] ? Off(to, px, py, pz) : float.MaxValue; bool kept = on[to]; ta[to] = oa; tb[to] = ob; tc[to] = oc; on[to] = true; Again(to, px, py, pz);
                if (kept && !(on[to] && Off(to, px, py, pz) < was)) { ta[to] = a2; tb[to] = b2; tc[to] = c2; on[to] = true; Again(to, px, py, pz); }
            }
            if (on[to] && (ta[to] == ia && tb[to] == ib && tc[to] == ic || Off(to, px, py, pz) > off && nn[s * 3] * nn[to * 3] + nn[s * 3 + 1] * nn[to * 3 + 1] + nn[s * 3 + 2] * nn[to * 3 + 2] > .9f)) on[to] = false;
        }
        // How far out of its spot's skin it is.
        float Off(int s, float px, float py, float pz)
        {
            float[] p = Skin; float u = tu[s], v = tv[s], w = 1f - u - v; int k = s * 3, a = ta[s] * 3, b = tb[s] * 3, c = tc[s] * 3;
            return (px - p[a] * w - p[b] * u - p[c] * v) * nn[k] + (py - p[a + 1] * w - p[b + 1] * u - p[c + 1] * v) * nn[k + 1] + (pz - p[a + 2] * w - p[b + 2] * u - p[c + 2] * v) * nn[k + 2] - gap[s];
        }
        // The side it touched before: as long as it is close to it.
        void Again(int s, float px, float py, float pz)
        {
            if (!on[s]) return; on[s] = false; float u, v; int a = ta[s], b = tb[s], c = tc[s]; if (Closest(px, py, pz, Skin, a * 3, b * 3, c * 3, out u, out v) > .03f * .03f) return; Touch(s, a, b, c, u, v); if (!on[s]) return;
            if (Off(s, px, py, pz) > .008f) on[s] = false;
        }
        void Touch(int s, int ia, int ib, int ic, float U, float W)
        {
            float[] o = normal; Normal(ia); Normal(ib); Normal(ic);
            {
                int a = ia * 3, b = ib * 3, c = ic * 3, k = s * 3; float w = 1f - U - W, nx = o[a] * w + o[b] * U + o[c] * W, ny = o[a + 1] * w + o[b + 1] * U + o[c + 1] * W, nz = o[a + 2] * w + o[b + 2] * U + o[c + 2] * W, l = nx * nx + ny * ny + nz * nz; if (l < 1e-10f) return;
                l = 1f / (float)Math.Sqrt(l); nx *= l; ny *= l; nz *= l;
                nn[k] = nx; nn[k + 1] = ny; nn[k + 2] = nz; ta[s] = ia; tb[s] = ib; tc[s] = ic; tu[s] = U; tv[s] = W; gap[s] = Gap + Math.Max(Room[ca[s]], Room[cb[s]]); on[s] = true;
            }
        }
        // Along the skin to its nearest point, as far as it gets nearer.
        int Walk(int v, float px, float py, float pz, out float d2)
        {
            float[] p = Skin; float x = p[v * 3] - px, y = p[v * 3 + 1] - py, z = p[v * 3 + 2] - pz, best = x * x + y * y + z * z;
            for (int count = 0; count < 24; count++)
            {
                int to = -1; for (int r = besidesStart[v], end = besidesStart[v + 1]; r < end; r++) { int q = besides[r], k = q * 3; x = p[k] - px; y = p[k + 1] - py; z = p[k + 2] - pz; float d = x * x + y * y + z * z; if (d < best) { best = d; to = q; } }
                if (to < 0) break; v = to;
            }
            d2 = best; return v;
        }
#if TESTVER
        internal readonly long[] Part = new long[5]; long mark; void Lap(int part) { long t = System.Diagnostics.Stopwatch.GetTimestamp(); if (part >= 0) Part[part] += t - mark; mark = t; }
        internal int Links { get { return ea.Length; } } internal int Contacts; void Count(int moved) { Contacts = moved; }
#else
        void Lap(int part) { }
        void Count(int moved) { }
#endif
        // The nearest spot of a face: how far (squared), and where on it.
        static float Closest(float px, float py, float pz, float[] p, int a, int b, int c, out float u, out float v)
        {
            float abx = p[b] - p[a], aby = p[b + 1] - p[a + 1], abz = p[b + 2] - p[a + 2], acx = p[c] - p[a], acy = p[c + 1] - p[a + 1], acz = p[c + 2] - p[a + 2], apx = px - p[a], apy = py - p[a + 1], apz = pz - p[a + 2];
            float d1 = abx * apx + aby * apy + abz * apz, d2 = acx * apx + acy * apy + acz * apz, d00 = abx * abx + aby * aby + abz * abz, d01 = abx * acx + aby * acy + abz * acz, d11 = acx * acx + acy * acy + acz * acz;
            float d3 = d1 - d00, d4 = d2 - d01, d5 = d1 - d01, d6 = d2 - d11, vc = d1 * d4 - d3 * d2, vb = d5 * d2 - d1 * d6, va = d3 * d6 - d5 * d4;
            if (d1 <= 0f && d2 <= 0f) { u = 0f; v = 0f; }
            else if (d3 >= 0f && d4 <= d3) { u = 1f; v = 0f; }
            else if (vc <= 0f && d1 >= 0f && d3 <= 0f) { u = d1 / (d1 - d3); v = 0f; }
            else if (d6 >= 0f && d5 <= d6) { u = 0f; v = 1f; }
            else if (vb <= 0f && d2 >= 0f && d6 <= 0f) { u = 0f; v = d2 / (d2 - d6); }
            else if (va <= 0f && d4 - d3 >= 0f && d5 - d6 >= 0f) { v = (d4 - d3) / (d4 - d3 + (d5 - d6)); u = 1f - v; }
            else { float k = 1f / (va + vb + vc); u = vb * k; v = vc * k; }
            float dx = apx - abx * u - acx * v, dy = apy - aby * u - acy * v, dz = apz - abz * u - acz * v; return dx * dx + dy * dy + dz * dz;
        }
    }
}
