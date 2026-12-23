using System;
using System.Collections.Generic;

namespace StudioSoftBody
{
    // What is worn over a skirt and hangs on the same bones (a jacket's hem), or under it (a petticoat), goes with the skirt: every point keeps
    // its place in the cut to the skirt round it, moved and turned as that is now. Nothing of its own swings, so it costs
    // next to nothing and cannot come loose. Then its faces are pushed off whatever of the skirt still
    // stands out of them; under it, they are kept between the skirt and her skin.
    internal sealed class C2SkirtRide
    {
        internal static int Smooth = 4; internal static float Round = .045f, Clear = .004f, Beneath = .004f, Upon = .003f, Thick = .003f, Over = .001f; // how far round a point the skirt counts, past the nearest of it; how far the skirt stays under it; Smooth: how often the skirt's turns are evened out over it.
        // Under a skirt, how far it stays inside of that, how much room it takes there, and how far off her skin it stays.
        internal const float High = .06f; const int Ties = 8, Rounds = 3; const float Shift = .03f, Wide = .2f; // the furthest over the skirt that still lies on it; the most a face is pushed; a corner further off than this belongs to no face over it
        internal readonly C2SkirtCloth On; readonly int points, seeds; readonly int[] tie; readonly float[] tieShare, share, cutTurn; float[] turn; // turn: per skirt point, its own turn and way since the cut, 12 numbers
        internal readonly bool Inside; readonly int[] under, corner; readonly float[] spot, need, push; readonly int[] with; float[] even; readonly bool[] tied; // each skirt point with a face over it, where on it, and how far off it stays. with: the first point of those that lie together (a seam, a lining and its outside), pushed as one

        // rest: its points in the cut, where that is now (as the skirt has its own); share: how much of each hangs on the skirt bones.
        // onRest, onFaces: the skirt itself, every point of it.
        internal C2SkirtRide(C2SkirtCloth on, float[] onRest, int[] onFaces, float[] rest, int[] faces, float[] share)
        {
            On = on; this.share = new float[share.Length]; points = share.Length; seeds = on.Seed.Length; tie = new int[points * Ties]; tieShare = new float[points * Ties]; turn = new float[seeds * 12]; cutTurn = new float[seeds * 9]; tied = new bool[seeds];
            float[] r = on.CutNow, d = new float[seeds];
            for (int i = 0; i < points; i++)
            {
                float s = Math.Min(1f, share[i] * 1.25f); this.share[i] = s * s * (3f - 2f * s); float least = float.MaxValue, sum = 0f; for (int j = 0; j < seeds; j++) { float x = rest[i * 3] - r[j * 3], y = rest[i * 3 + 1] - r[j * 3 + 1], z = rest[i * 3 + 2] - r[j * 3 + 2]; d[j] = (float)Math.Sqrt(x * x + y * y + z * z); least = Math.Min(least, d[j]); }
                for (int k = 0; k < Ties; k++)
                {
                    int best = 0; for (int j = 1; j < seeds; j++) if (d[j] < d[best]) best = j; float w = 1f - (d[best] - least) / Round; if (w <= 0f) break; w *= w; tie[i * Ties + k] = best; tieShare[i * Ties + k] = w; sum += w; d[best] = float.MaxValue;
                }
                for (int k = 0; k < Ties; k++) { tieShare[i * Ties + k] /= sum; if (tieShare[i * Ties + k] > 0f && this.share[i] > 0f) tied[tie[i * Ties + k]] = true; }
            }
            with = new int[points]; push = new float[points * 3]; even = new float[seeds * 12]; const float Together = .005f;
            for (int i = 0; i < points; i++) { with[i] = i; for (int j = 0; j < i; j++) { float x = rest[i * 3] - rest[j * 3], y = rest[i * 3 + 1] - rest[j * 3 + 1], z = rest[i * 3 + 2] - rest[j * 3 + 2]; if (with[j] == j && x * x + y * y + z * z < Together * Together) { with[i] = j; break; } } }
            // The faces over each skirt point (or under it): straight out from it in the cut, its lining and its outside.
            List<int> u = new List<int>(), c = new List<int>(); List<float> at = new List<float>(), n = new List<float>(); float[] f = cutTurn; on.CutTurns(f); List<float> far = new List<float>();
            for (int j = 0; j < seeds; j++)
            {
                float px = r[j * 3], py = r[j * 3 + 1], pz = r[j * 3 + 2], nx = f[j * 9 + 6], ny = f[j * 9 + 7], nz = f[j * 9 + 8];
                for (int t = 0; t + 2 < faces.Length; t += 3)
                {
                    if (this.share[faces[t]] + this.share[faces[t + 1]] + this.share[faces[t + 2]] <= 0f) continue; float U, W, off; if (!Ray(rest, faces[t] * 3, faces[t + 1] * 3, faces[t + 2] * 3, px, py, pz, nx, ny, nz, out U, out W, out off)) continue;
                    if (Math.Abs(off) > High) continue; u.Add(j); c.Add(faces[t]); c.Add(faces[t + 1]); c.Add(faces[t + 2]); at.Add(1f - U - W); at.Add(U); at.Add(W); far.Add(off);
                }
            }
            int below = 0; for (int q = 0; q < far.Count; q++) if (far[q] < 0f) below++; Inside = below * 2 > far.Count;
            for (int q = 0; q < far.Count; q++)
            {
                float off = far[q]; int j = u[q]; if (Inside ? off > .002f : off < -.002f) { n.Add(0f); continue; } // the far side of a fold
                if (Inside) { n.Add(-Math.Min(Math.Max(-off, .001f), Beneath)); on.Room[j] = Math.Max(on.Room[j], Thick); } else n.Add(Math.Min(Math.Max(off, .001f), Clear + on.Outside[j]));
            }
            Covered(onRest, onFaces, rest);
            under = u.ToArray(); corner = c.ToArray(); spot = at.ToArray(); need = n.ToArray();
        }

        // The skirt's face over each point (under it, for what is worn over the skirt), the first one straight from there, and how far off that it stays.
        int[] point = new int[0], over; float[] part, room;
        void Covered(float[] skirt, int[] f, float[] rest)
        {
            List<int> p = new List<int>(), o = new List<int>(); List<float> at = new List<float>(), n = new List<float>();
            for (int i = 0; i < points; i++)
            {
                if (share[i] <= 0f) continue; int k = tie[i * Ties] * 9 + 6; float px = rest[i * 3], py = rest[i * 3 + 1], pz = rest[i * 3 + 2], way = Inside ? 1f : -1f, nx = cutTurn[k] * way, ny = cutTurn[k + 1] * way, nz = cutTurn[k + 2] * way, best = High, bu = 0f, bw = 0f; int hit = -1;
                for (int t = 0; t + 2 < f.Length; t += 3) { float u, w, off; if (Ray(skirt, f[t] * 3, f[t + 1] * 3, f[t + 2] * 3, px, py, pz, nx, ny, nz, out u, out w, out off) && off > -.002f && off < best) { best = off; hit = t; bu = u; bw = w; } }
                if (hit < 0) continue; int a = f[hit] * 3, b = f[hit + 1] * 3, c = f[hit + 2] * 3; float x, y, z; Face(skirt, a, b, c, out x, out y, out z); bool out1 = x * nx + y * ny + z * nz > 0f; p.Add(i); o.Add(a); o.Add(out1 ? b : c); o.Add(out1 ? c : b); at.Add(1f - bu - bw); at.Add(out1 ? bu : bw); at.Add(out1 ? bw : bu); n.Add(Math.Min(Math.Max(best, .001f), Inside ? Beneath : Upon));
            }
            point = p.ToArray(); over = o.ToArray(); part = at.ToArray(); room = n.ToArray();
        }
        static void Face(float[] p, int a, int b, int c, out float x, out float y, out float z)
        {
            float ux = p[b] - p[a], uy = p[b + 1] - p[a + 1], uz = p[b + 2] - p[a + 2], vx = p[c] - p[a], vy = p[c + 1] - p[a + 1], vz = p[c + 2] - p[a + 2]; x = uy * vz - uz * vy; y = uz * vx - ux * vz; z = ux * vy - uy * vx;
        }
        // From a point straight along n: where it meets a face, and how far on (behind: less than nothing).
        internal static bool Ray(float[] f, int a, int b, int c, float px, float py, float pz, float nx, float ny, float nz, out float u, out float w, out float off)
        {
            u = w = off = 0f; float ox = px - f[a], oy = py - f[a + 1], oz = pz - f[a + 2]; if (ox * ox + oy * oy + oz * oz > Wide * Wide) return false; float ux = f[b] - f[a], uy = f[b + 1] - f[a + 1], uz = f[b + 2] - f[a + 2], vx = f[c] - f[a], vy = f[c + 1] - f[a + 1], vz = f[c + 2] - f[a + 2], hx = ny * vz - nz * vy, hy = nz * vx - nx * vz, hz = nx * vy - ny * vx, det = ux * hx + uy * hy + uz * hz; if (Math.Abs(det) < 1e-9f) return false;
            u = (ox * hx + oy * hy + oz * hz) / det; if (u < 0f || u > 1f) return false; float qx = oy * uz - oz * uy, qy = oz * ux - ox * uz, qz = ox * uy - oy * ux; w = (nx * qx + ny * qy + nz * qz) / det; if (w < 0f || u + w > 1f) return false;
            off = (vx * qx + vy * qy + vz * qz) / det; return true;
        }

        // For every skirt point its turn and way since the cut, 12 numbers, evened out over the sheet; for the points wanted.
        internal static void Ways(C2SkirtCloth on, float[] g, ref float[] turn, ref float[] even, bool[] wanted, int smooth)
        {
            float[] x = on.X, c = on.CutNow, f = on.Turns, m = turn; int seeds = on.Seed.Length; on.CutTurns(g);
            for (int j = 0; j < seeds; j++)
            {
                int o = j * 12, k = j * 9; if (on.Held[j]) { Array.Clear(m, o, 9); m[o] = m[o + 4] = m[o + 8] = 1f; }
                else for (int a = 0; a < 3; a++) for (int b = 0; b < 3; b++) m[o + a * 3 + b] = f[k + a] * g[k + b] + f[k + 3 + a] * g[k + 3 + b] + f[k + 6 + a] * g[k + 6 + b];
            }
            for (int pass = 0; pass < smooth; pass++) { on.Evened(m, even, wanted); float[] t = m; m = even; even = t; } turn = m;
            for (int j = 0; j < seeds; j++)
            {
                int o = j * 12, p = j * 3; for (int a = 0; a < 3; a++) m[o + 9 + a] = x[p + a] - m[o + a * 3] * c[p] - m[o + a * 3 + 1] * c[p + 1] - m[o + a * 3 + 2] * c[p + 2];
            }
        }
        // worn: the skirt's points now. cut: where its points would be with the skirt bones straight, as they shade there (and lean, or null). Changed to where they are.
        internal void Place(float[] worn, float[] cut, float[] normals, float[] tangents)
        {
            Ways(On, cutTurn, ref turn, ref even, tied, Smooth); float[] m = turn, x = On.X, f = On.Turns;
            for (int i = 0; i < points; i++)
            {
                float s = share[i]; if (s <= 0f) continue; float a0 = 0f, a1 = 0f, a2 = 0f, a3 = 0f, a4 = 0f, a5 = 0f, a6 = 0f, a7 = 0f, a8 = 0f, a9 = 0f, a10 = 0f, a11 = 0f;
                for (int k = i * Ties, end = k + Ties; k < end; k++)
                {
                    float w = tieShare[k]; if (w == 0f) break; int o = tie[k] * 12; a0 += w * m[o]; a1 += w * m[o + 1]; a2 += w * m[o + 2]; a3 += w * m[o + 3]; a4 += w * m[o + 4]; a5 += w * m[o + 5]; a6 += w * m[o + 6]; a7 += w * m[o + 7]; a8 += w * m[o + 8]; a9 += w * m[o + 9]; a10 += w * m[o + 10]; a11 += w * m[o + 11];
                }
                int p = i * 3; float px = cut[p], py = cut[p + 1], pz = cut[p + 2]; cut[p] = px + s * (a0 * px + a1 * py + a2 * pz + a9 - px); cut[p + 1] = py + s * (a3 * px + a4 * py + a5 * pz + a10 - py); cut[p + 2] = pz + s * (a6 * px + a7 * py + a8 * pz + a11 - pz);
                for (int e = 0; e < 2; e++) { float[] d = e == 0 ? normals : tangents; if (d == null) continue; px = d[p]; py = d[p + 1]; pz = d[p + 2]; d[p] = px + s * (a0 * px + a1 * py + a2 * pz - px); d[p + 1] = py + s * (a3 * px + a4 * py + a5 * pz - py); d[p + 2] = pz + s * (a6 * px + a7 * py + a8 * pz - pz); }
            }
            Array.Clear(push, 0, push.Length); float[] h = push;
            for (int round = 0; round < Rounds; round++)
            {
                bool any = false;
                for (int e = Inside ? 0 : 1; e < 2; e++) for (int q = 0; q < under.Length; q++) // off her skin, then inside the skirt: that is what is seen
                {
                    float keep = need[q]; if (keep == 0f) continue;
                    int j = under[q] * 3, i0 = corner[q * 3], i1 = corner[q * 3 + 1], i2 = corner[q * 3 + 2], a = i0 * 3, b = i1 * 3, c0 = i2 * 3, k = under[q] * 9 + 6, w0 = with[i0] * 3, w1 = with[i1] * 3, w2 = with[i2] * 3; float u = spot[q * 3], v = spot[q * 3 + 1], w = spot[q * 3 + 2], nx = f[k], ny = f[k + 1], nz = f[k + 2], up;
                    if (e == 0) { if (!On.Floor(under[q], out nx, out ny, out nz, out up)) continue; keep = Over - up; }
                    float d = keep - (((cut[a] + h[w0]) * u + (cut[b] + h[w1]) * v + (cut[c0] + h[w2]) * w - x[j]) * nx + ((cut[a + 1] + h[w0 + 1]) * u + (cut[b + 1] + h[w1 + 1]) * v + (cut[c0 + 1] + h[w2 + 1]) * w - x[j + 1]) * ny + ((cut[a + 2] + h[w0 + 2]) * u + (cut[b + 2] + h[w1 + 2]) * v + (cut[c0 + 2] + h[w2 + 2]) * w - x[j + 2]) * nz); if (e == 1 && Inside) { d = -d; nx = -nx; ny = -ny; nz = -nz; } if (d <= 1e-4f || d > Shift) continue; // further: folded away
                    float sa = Math.Min(1f, share[i0] * 2f), sb = Math.Min(1f, share[i1] * 2f), sc = Math.Min(1f, share[i2] * 2f), all = u * u * sa + v * v * sb + w * w * sc; if (all < 1e-3f) continue; d = Math.Min(Shift, d / all); any = true; Go(h, w0, nx, ny, nz, d * u * sa); Go(h, w1, nx, ny, nz, d * v * sb); Go(h, w2, nx, ny, nz, d * w * sc);
                }
                for (int q = 0; q < point.Length; q++)
                {
                    int p = point[q] * 3, w = with[point[q]] * 3, a = over[q * 3], b = over[q * 3 + 1], c0 = over[q * 3 + 2]; float nx, ny, nz; Face(worn, a, b, c0, out nx, out ny, out nz); float l = (float)Math.Sqrt(nx * nx + ny * ny + nz * nz); if (l < 1e-9f) continue; l = 1f / l; nx *= l; ny *= l; nz *= l; float sa = part[q * 3], sb = part[q * 3 + 1], sc = part[q * 3 + 2];
                    float d = room[q] - ((worn[a] * sa + worn[b] * sb + worn[c0] * sc - cut[p] - h[w]) * nx + (worn[a + 1] * sa + worn[b + 1] * sb + worn[c0 + 1] * sc - cut[p + 1] - h[w + 1]) * ny + (worn[a + 2] * sa + worn[b + 2] * sb + worn[c0 + 2] * sc - cut[p + 2] - h[w + 2]) * nz); if (d <= 1e-4f || d > Shift) continue; any = true; Go(h, w, -nx, -ny, -nz, d);
                }
                if (!any) break;
            }
            for (int i = 0; i < points; i++) { int a = i * 3, b = with[i] * 3; cut[a] += h[b]; cut[a + 1] += h[b + 1]; cut[a + 2] += h[b + 2]; }
        }
        static void Go(float[] p, int i, float x, float y, float z, float d) { p[i] += x * d; p[i + 1] += y * d; p[i + 2] += z * d; }
    }
}
