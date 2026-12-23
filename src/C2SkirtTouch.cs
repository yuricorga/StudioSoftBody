using System;

namespace StudioSoftBody
{
    // What pushes a skirt besides her own skin: hands, arms and bodies as capsules, items as distance grids, and the surfaces of
    // the ground, rooms and furniture (C2SkirtGround): the shapes the butt and thighs meet (C2ColliderBuilder). Each goes from where it was a frame ago to where it is now, step by step,
    // so a quick hand doesn't jump past the cloth. Pressed against her, the skin wins: the cloth stays on it.
    internal sealed class C2SkirtTouch
    {
        internal static float Off = .004f, Grip = .35f, Small = .011f; // how far off a shape the cloth lies, and how much it goes along with it; thinner than this it would slip between two points
        const float Most = .004f, Thin = .004f, Jump = .15f, Moving = 5e-5f; // the most it is pushed in a step; how near her skin a push into it wears off; further in one frame is a placement; what counts as moving
        int count, was, solids, pairs; float[] at = new float[0], last = new float[0], shape = new float[0], lastShape = new float[0]; // capsules: both ends; thickness at both, side direction, half widths
        float[] go = new float[0]; C2FastColliders set; readonly int[] end; int[] point = new int[256], with = new int[256];
        internal bool Moved; internal int Near { get { return pairs; } } internal readonly C2SkirtGround Ground = new C2SkirtGround();
        internal C2SkirtTouch(int parts) { end = new int[parts]; }

        // This frame's shapes; `last` keeps the frame before.
        internal void Take(C2FastColliders c)
        {
            float[] t = last; last = at; at = t; t = lastShape; lastShape = shape; shape = t; was = count; count = c.CapsuleCount + c.SphereCount; set = c; solids = c.SdfCount;
            if (at.Length < count * 6) { at = new float[count * 12]; shape = new float[count * 14]; } if (go.Length < count * 6) go = new float[count * 12];
            for (int i = 0; i < count; i++)
            {
                int a = i * 6, s = i * 7;
                if (i < c.CapsuleCount) { Array.Copy(c.Capsules, i * 7, at, a, 6); shape[s] = Math.Max(Small, c.Capsules[i * 7 + 6]); shape[s + 1] = Math.Max(Small, c.CapsuleEnds[i]); Array.Copy(c.Wide, i * 5, shape, s + 2, 5); }
                else { int o = (i - c.CapsuleCount) * 4; for (int e = 0; e < 3; e++) at[a + e] = at[a + 3 + e] = c.Spheres[o + e]; shape[s] = shape[s + 1] = Math.Max(Small, c.Spheres[o + 3]); Array.Clear(shape, s + 2, 5); }
                // The same one a frame ago: as thick, and the nearest of those.
                int from = -1; float best = Jump * Jump; for (int j = 0; j < was; j++) if (Math.Abs(lastShape[j * 7] - shape[s]) < 1e-4f && Math.Abs(lastShape[j * 7 + 1] - shape[s + 1]) < 1e-4f) { float d = Math.Max(Apart(j * 6, a), Apart(j * 6 + 3, a + 3)); if (d < best) { best = d; from = j; } }
                for (int e = 0; e < 6; e++) go[a + e] = from < 0 ? 0f : at[a + e] - last[from * 6 + e];
            }
        }
        float Apart(int j, int a) { float x = last[j] - at[a], y = last[j + 1] - at[a + 1], z = last[j + 2] - at[a + 2]; return x * x + y * y + z * z; }

        // Which points each may meet this frame, in the order of the cloth's parts. legs, placed: as in C2SkirtGround.
        internal void Look(float[] x, bool[] held, int[] pointEnd, float[] legs, bool placed)
        {
            pairs = 0; Ground.Look(set, x, held, legs, placed); Moved = Ground.Moved; if (count + solids == 0 && !Ground.Any) { Array.Clear(end, 0, end.Length); return; }
            float x0 = float.MaxValue, y0 = x0, z0 = x0, x1 = -x0, y1 = x1, z1 = x1;
            for (int k = 0; k < x.Length; k += 3) { float px = x[k], py = x[k + 1], pz = x[k + 2]; if (px < x0) x0 = px; if (px > x1) x1 = px; if (py < y0) y0 = py; if (py > y1) y1 = py; if (pz < z0) z0 = pz; if (pz > z1) z1 = pz; }
            // The box each reaches in, and only those that meet the cloth's own: an arm held up is not measured point by point.
            if (near.Length < count + solids) { near = new int[(count + solids) * 2]; box = new float[near.Length * 6]; reach = new float[near.Length]; } int some = 0; const float Room = .02f, Slack = 1e-4f;
            for (int i = 0; i < count + solids; i++)
            {
                int o = some * 6, a = i * 6;
                if (i < count) { float r = reach[some] = Reach(i) + Room; r += Slack; for (int e = 0; e < 3; e++) { float p = at[a + e], q = at[a + 3 + e]; box[o + e] = (p < q ? p : q) - r; box[o + 3 + e] = (p < q ? q : p) + r; } }
                else for (int e = 0; e < 3; e++) { box[o + e] = set.SdfBounds[a - count * 6 + e] - Room; box[o + 3 + e] = set.SdfBounds[a - count * 6 + 3 + e] + Room; }
                if (box[o] < x1 && box[o + 3] > x0 && box[o + 1] < y1 && box[o + 4] > y0 && box[o + 2] < z1 && box[o + 5] > z0) near[some++] = i;
            }
            if (some == 0 && !Ground.Any) { Array.Clear(end, 0, end.Length); return; } int[] flat = Ground.Any ? Ground.Count : null;
            for (int p = 0, i = 0; p < end.Length; p++)
            {
                for (; i < pointEnd[p]; i++)
                {
                    if (held[i]) continue; float px = x[i * 3], py = x[i * 3 + 1], pz = x[i * 3 + 2];
                    for (int w = 0, o = 0; w < some; w++, o += 6)
                    {
                        if (px < box[o] || px > box[o + 3] || py < box[o + 1] || py > box[o + 4] || pz < box[o + 2] || pz > box[o + 5]) continue; int s = near[w]; if (s < count && From(s, px, py, pz) > reach[w]) continue;
                        Pair(i, s); if (!Moved) Moved = Went(s);
                    }
                    if (flat != null) for (int w = 0; w < flat[i]; w++) Pair(i, count + solids + i * C2SkirtGround.Most + w);
                }
                end[p] = pairs;
            }
        }
        void Pair(int i, int s) { if (pairs == point.Length) { Array.Resize(ref point, pairs * 2); Array.Resize(ref with, pairs * 2); } point[pairs] = i; with[pairs++] = s; }
        int[] near = new int[8]; float[] box = new float[48], reach = new float[8];
        float Reach(int i) { int s = i * 7, a = i * 6; float gx = go[a], gy = go[a + 1], gz = go[a + 2], hx = go[a + 3], hy = go[a + 4], hz = go[a + 5]; return Math.Max(shape[s], shape[s + 1]) + Math.Max(shape[s + 5], shape[s + 6]) + (float)Math.Sqrt(Math.Max(gx * gx + gy * gy + gz * gz, hx * hx + hy * hy + hz * hz)); }
        float From(int i, float px, float py, float pz)
        {
            int a = i * 6; float ax = at[a], ay = at[a + 1], az = at[a + 2], bx = at[a + 3] - ax, by = at[a + 4] - ay, bz = at[a + 5] - az, l = bx * bx + by * by + bz * bz, u = l > 1e-12f ? ((px - ax) * bx + (py - ay) * by + (pz - az) * bz) / l : 0f; u = u < 0f ? 0f : u > 1f ? 1f : u;
            ax += bx * u - px; ay += by * u - py; az += bz * u - pz; return (float)Math.Sqrt(ax * ax + ay * ay + az * az);
        }
        bool Went(int s)
        {
            if (s < count) { for (int e = 0; e < 6; e++) if (Math.Abs(go[s * 6 + e]) > Moving) return true; return false; }
            int o = (s - count) * 12; for (int e = 0; e < 12; e++) if (Math.Abs(set.SdfPose[o + e] - set.SdfPose0[o + e]) > Moving) return true; return false;
        }

        // One part of the cloth out of what it meets, at step `step` of `steps`.
        internal void Push(C2SkirtCloth c, int part, int step, int steps)
        {
            float[] x = c.X, old = c.Old; float back = 1f - (float)step / steps, one = 1f / steps;
            for (int k = part == 0 ? 0 : end[part - 1]; k < end[part]; k++)
            {
                int i = point[k], s = with[k], p = i * 3; float px = x[p], py = x[p + 1], pz = x[p + 2], nx, ny, nz, d, gx, gy, gz;
                if (s < count)
                {
                    int a = s * 6, o = s * 7; float ax = at[a] - go[a] * back, ay = at[a + 1] - go[a + 1] * back, az = at[a + 2] - go[a + 2] * back, bx = at[a + 3] - go[a + 3] * back, by = at[a + 4] - go[a + 4] * back, bz = at[a + 5] - go[a + 5] * back;
                    if (shape[o + 5] > 0f || shape[o + 6] > 0f)
                    {
                        float sx = shape[o + 2], sy = shape[o + 3], sz = shape[o + 4], wa = shape[o + 5], wb = shape[o + 6], t = C2FastColliders.Lane(bx - ax, by - ay, bz - az, px - ax, py - ay, pz - az, sx, sy, sz, wa, wb), ta = t * wa, tb = t * wb;
                        ax += sx * ta; ay += sy * ta; az += sz * ta; bx += sx * tb; by += sy * tb; bz += sz * tb;
                    }
                    bx -= ax; by -= ay; bz -= az; float u, r = C2FastColliders.Taper(bx, by, bz, px - ax, py - ay, pz - az, shape[o], shape[o + 1], out u); nx = px - ax - bx * u; ny = py - ay - by * u; nz = pz - az - bz * u;
                    float l = (float)Math.Sqrt(nx * nx + ny * ny + nz * nz); if (l > r + Off) continue; if (l < 1e-6f) { nx = 0f; ny = 1f; nz = 0f; } else { nx /= l; ny /= l; nz /= l; } d = r + Off - l;
                    gx = (go[a] + (go[a + 3] - go[a]) * u) * one; gy = (go[a + 1] + (go[a + 4] - go[a + 1]) * u) * one; gz = (go[a + 2] + (go[a + 5] - go[a + 2]) * u) * one;
                }
                else if (s >= count + solids)
                {
                    int o = (s - count - solids) * 4; float[] q = Ground.Plane; nx = q[o]; ny = q[o + 1]; nz = q[o + 2]; d = C2SkirtGround.Off + q[o + 3] - px * nx - py * ny - pz * nz; if (d <= 0f) continue; gx = gy = gz = 0f;
                }
                else
                {
                    int o = (s - count) * 12; float[] q = set.SdfPose, w = set.SdfPose0; for (int e = 0; e < 12; e++) pose[part * 12 + e] = q[o + e] + (w[o + e] - q[o + e]) * back; o = part * 12; float[] m = pose;
                    float lx = px - m[o + 9], ly = py - m[o + 10], lz = pz - m[o + 11], qx = m[o] * lx + m[o + 3] * ly + m[o + 6] * lz, qy = m[o + 1] * lx + m[o + 4] * ly + m[o + 7] * lz, qz = m[o + 2] * lx + m[o + 5] * ly + m[o + 8] * lz, ux, uy, uz;
                    if (!set.Sdfs[s - count].Sample(qx, qy, qz, out d, out ux, out uy, out uz) || d > Off) continue; d = Off - d; nx = m[o] * ux + m[o + 1] * uy + m[o + 2] * uz; ny = m[o + 3] * ux + m[o + 4] * uy + m[o + 5] * uz; nz = m[o + 6] * ux + m[o + 7] * uy + m[o + 8] * uz;
                    int f = (s - count) * 12; gx = ((q[f] - w[f]) * qx + (q[f + 1] - w[f + 1]) * qy + (q[f + 2] - w[f + 2]) * qz + q[f + 9] - w[f + 9]) * one; gy = ((q[f + 3] - w[f + 3]) * qx + (q[f + 4] - w[f + 4]) * qy + (q[f + 5] - w[f + 5]) * qz + q[f + 10] - w[f + 10]) * one; gz = ((q[f + 6] - w[f + 6]) * qx + (q[f + 7] - w[f + 7]) * qy + (q[f + 8] - w[f + 8]) * qz + q[f + 11] - w[f + 11]) * one;
                }
                if (d > Most) d = Most; float dx = nx * d, dy = ny * d, dz = nz * d, hx, hy, hz, off;
                if (c.SkinAt(i, step, out hx, out hy, out hz, out off)) { float into = dx * hx + dy * hy + dz * hz; if (into < 0f && off < Thin) { into *= 1f - Math.Max(0f, off) / Thin; dx -= hx * into; dy -= hy * into; dz -= hz * into; } }
                float vx = px - old[p] - gx, vy = py - old[p + 1] - gy, vz = pz - old[p + 2] - gz, vn = vx * nx + vy * ny + vz * nz; vx -= vn * nx; vy -= vn * ny; vz -= vn * nz; float g = (float)Math.Sqrt(vx * vx + vy * vy + vz * vz), rub = g > 1e-9f ? Math.Min(1f, Grip * d / g) : 0f;
                x[p] = px + dx - vx * rub; x[p + 1] = py + dy - vy * rub; x[p + 2] = pz + dz - vz * rub;
                float shot = vn + d - C2SkirtCloth.Soft; if (shot > 0f) { old[p] += nx * shot; old[p + 1] += ny * shot; old[p + 2] += nz * shot; }
            }
        }
        readonly float[] pose = new float[12 * 8];
    }
}
