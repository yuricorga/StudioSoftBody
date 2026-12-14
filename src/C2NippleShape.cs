using System;

namespace StudioSoftBody
{
    // How one nipple gives way to what presses it, as one piece. A real nipple is firm: under a
    // finger it gets a little shorter (and a little wider), bends over from its base, and what
    // it cannot take that way it passes on to the breast under it (it sinks into the areola, or
    // slides with it). Three numbers per nipple describe that: compression, bend and the base's
    // shift. Every vertex follows those numbers by its height on the nipple, so the shape stays
    // smooth however many vertices it has (the body's nipple has about 255): pushing vertices
    // one by one crumpled the tip into small folds.
    // No Unity types: the backend and the offline harness (tests/NippleHarness.cs) both use it.
    internal sealed class C2NippleShape
    {
        // Pushes a point out of everything that touches it; false: nothing there.
        internal delegate bool Probe(float x, float y, float z, out float px, out float py, out float pz);

        // Hardness 0 .. 1 maps between these. Even 0 is firmer than 0.4.10 and before, which let a
        // press flatten the nipple to 30% of its height.
        internal static float MaxCompressionSoft = .4f, MaxCompressionHard = .1f;   // share of the height it can lose
        internal static float CompressShareSoft = .7f, CompressShareHard = .25f;    // share of a push taken by compression; the rest sinks into the breast
        internal static float MaxBendSoft = .9f, MaxBendHard = .5f;                 // radians, at the tip
        internal static float BendShare = .7f;                                     // share of a sideways push taken by bending; the rest slides the base
        internal static float MaxSink = .02f, MaxSlide = .008f;                    // metres
        internal static float Bulge = .5f;                                         // widening per compression (about constant volume)
        internal static int Iterations = 10;

        // Results of the last Solve, besides the positions: the base's shift (world).
        internal float Compression, Bend, Dx, Dy, Dz;
        internal int Pressed; // rows touched in the last pass

        float[] u = new float[0], q = new float[0];

        // p: count rows (xyz) of the nipple in its unpressed shape (world). c: the middle of its
        // base ring, n: its axis (unit, outward). Writes the pressed shape into o, without the
        // base's shift (Dx, Dy, Dz), which the caller spreads over the skin around it.
        internal void Solve(float[] p, int count, float cx, float cy, float cz, float nx, float ny, float nz, float hardness, Probe probe, float[] o)
        {
            Compression = Bend = Dx = Dy = Dz = 0; Pressed = 0;
            if (count <= 0) return;
            if (u.Length < count) { u = new float[count]; q = new float[count * 3]; }
            float h = Math.Max(0f, Math.Min(1f, hardness));
            float maxComp = MaxCompressionSoft + (MaxCompressionHard - MaxCompressionSoft) * h;
            float share = CompressShareSoft + (CompressShareHard - CompressShareSoft) * h;
            float maxBend = MaxBendSoft + (MaxBendHard - MaxBendSoft) * h;
            // Heights along the axis: the base level is the lowest row, the span up to the tip.
            float lo = float.MaxValue, hi = float.MinValue;
            for (int i = 0; i < count; ++i)
            {
                float a = (p[i * 3] - cx) * nx + (p[i * 3 + 1] - cy) * ny + (p[i * 3 + 2] - cz) * nz;
                u[i] = a; if (a < lo) lo = a; if (a > hi) hi = a;
            }
            float span = Math.Max(1e-4f, hi - lo);
            for (int i = 0; i < count; ++i) u[i] = (u[i] - lo) / span;
            float comp = 0, bx = 0, by = 0, bz = 0, dx = 0, dy = 0, dz = 0; // bend: axis times angle at the tip
            for (int it = 0; it < Math.Max(1, Iterations); ++it)
            {
                Build(p, count, cx, cy, cz, nx, ny, nz, lo, span, comp, bx, by, bz, dx, dy, dz, q);
                // Deepest push down the axis, and the sideways push, over all rows touched.
                float down = 0, downU = 1, lx = 0, ly = 0, lz = 0, lw = 0, latSum = 0, latMax = 0, latU = 1; int pressed = 0;
                for (int i = 0; i < count; ++i)
                {
                    float px, py, pz;
                    if (probe == null || !probe(q[i * 3], q[i * 3 + 1], q[i * 3 + 2], out px, out py, out pz)) continue;
                    float len = (float)Math.Sqrt(px * px + py * py + pz * pz); if (!(len > 1e-7f)) continue;
                    float along = px * nx + py * ny + pz * nz;
                    // Pushed outward: the thing is under the nipple (inside the breast), not on it.
                    if (along > .5f * len) continue;
                    pressed++;
                    if (-along > down) { down = -along; downU = u[i]; }
                    float sx = px - along * nx, sy = py - along * ny, sz = pz - along * nz, s = (float)Math.Sqrt(sx * sx + sy * sy + sz * sz);
                    if (s > 1e-7f) { lx += sx * len; ly += sy * len; lz += sz * len; lw += len; latSum += s * len; if (s > latMax) { latMax = s; latU = u[i]; } }
                }
                Pressed = pressed;
                if (pressed == 0 || down < 1e-5f && latMax < 1e-5f) break;
                // Down the axis: part shortens the nipple (as far as it can), the rest sinks it.
                if (down > 0)
                {
                    float lever = Math.Max(.15f, downU) * span;
                    float dc = Math.Min(share * down / lever, Math.Max(0f, maxComp - comp));
                    comp += dc;
                    float sink = down - dc * lever;
                    float now = -(dx * nx + dy * ny + dz * nz), more = Math.Max(0f, Math.Min(sink, MaxSink - now));
                    dx -= nx * more; dy -= ny * more; dz -= nz * more;
                }
                // Sideways: it bends over from its base, the rest slides the base along.
                if (latMax > 0 && lw > 0)
                {
                    float l = (float)Math.Sqrt(lx * lx + ly * ly + lz * lz);
                    // Pushes from both sides cancel (a finger straight across squeezes, it does
                    // not bend): only the share that agrees bends or slides it.
                    latMax *= Math.Min(1f, l / Math.Max(1e-9f, latSum));
                    if (l > 1e-9f && latMax > 1e-6f)
                    {
                        lx /= l; ly /= l; lz /= l;
                        // A push high on the nipple bends it; one at its base only shifts it
                        // with the areola.
                        float lever = Math.Max(.05f, latU) * span;
                        float want = BendShare * latU * latMax / lever;
                        // Bend axis n x L: it turns the tip toward L.
                        float kx = ny * lz - nz * ly, ky = nz * lx - nx * lz, kz = nx * ly - ny * lx;
                        float nbx = bx + kx * want, nby = by + ky * want, nbz = bz + kz * want;
                        float b = (float)Math.Sqrt(nbx * nbx + nby * nby + nbz * nbz);
                        if (b > maxBend) { float f = maxBend / b; nbx *= f; nby *= f; nbz *= f; }
                        float got = (float)Math.Sqrt((nbx - bx) * (nbx - bx) + (nby - by) * (nby - by) + (nbz - bz) * (nbz - bz));
                        bx = nbx; by = nby; bz = nbz;
                        float rest = Math.Max(0f, latMax - got * lever);
                        float sx = dx - (dx * nx + dy * ny + dz * nz) * nx, sy = dy - (dx * nx + dy * ny + dz * nz) * ny, sz = dz - (dx * nx + dy * ny + dz * nz) * nz;
                        float ax = sx + lx * rest, ay = sy + ly * rest, az = sz + lz * rest, am = (float)Math.Sqrt(ax * ax + ay * ay + az * az);
                        if (am > MaxSlide) { float f = MaxSlide / am; ax *= f; ay *= f; az *= f; }
                        dx += ax - sx; dy += ay - sy; dz += az - sz;
                    }
                }
            }
            Build(p, count, cx, cy, cz, nx, ny, nz, lo, span, comp, bx, by, bz, 0, 0, 0, o);
            Compression = comp; Bend = (float)Math.Sqrt(bx * bx + by * by + bz * bz); Dx = dx; Dy = dy; Dz = dz;
        }

        internal static float SegmentDistance2(float px, float py, float pz, float ax, float ay, float az, float bx, float by, float bz)
        {
            float abx = bx - ax, aby = by - ay, abz = bz - az, ab2 = abx * abx + aby * aby + abz * abz;
            float t = ab2 > 1e-12f ? ((px - ax) * abx + (py - ay) * aby + (pz - az) * abz) / ab2 : 0f; t = t < 0 ? 0 : t > 1 ? 1 : t;
            float dx = px - ax - abx * t, dy = py - ay - aby * t, dz = pz - az - abz * t;
            return dx * dx + dy * dy + dz * dz;
        }

        // The pressed shape: shorter by comp (of the span), wider by Bulge * comp, bent by the
        // vector b (radians at the tip, less toward the base), shifted by d.
        void Build(float[] p, int count, float cx, float cy, float cz, float nx, float ny, float nz, float lo, float span,
            float comp, float bx, float by, float bz, float dx, float dy, float dz, float[] o)
        {
            float b = (float)Math.Sqrt(bx * bx + by * by + bz * bz), kx = 0, ky = 0, kz = 0;
            if (b > 1e-6f) { kx = bx / b; ky = by / b; kz = bz / b; }
            // Pivot: the axis at the base level.
            float ox = cx + nx * lo, oy = cy + ny * lo, oz = cz + nz * lo;
            for (int i = 0; i < count; ++i)
            {
                int a = i * 3;
                float vx = p[a] - ox, vy = p[a + 1] - oy, vz = p[a + 2] - oz;
                float al = vx * nx + vy * ny + vz * nz;
                float rx = vx - al * nx, ry = vy - al * ny, rz = vz - al * nz;
                float w = 1f + Bulge * comp * Math.Min(1f, 2f * u[i]);
                al *= 1f - comp;
                vx = rx * w + al * nx; vy = ry * w + al * ny; vz = rz * w + al * nz;
                float ang = b * u[i];
                if (ang > 1e-6f)
                {
                    float cs = (float)Math.Cos(ang), sn = (float)Math.Sin(ang), kv = kx * vx + ky * vy + kz * vz;
                    float tx = vx * cs + (ky * vz - kz * vy) * sn + kx * kv * (1f - cs);
                    float ty = vy * cs + (kz * vx - kx * vz) * sn + ky * kv * (1f - cs);
                    float tz = vz * cs + (kx * vy - ky * vx) * sn + kz * kv * (1f - cs);
                    vx = tx; vy = ty; vz = tz;
                }
                o[a] = ox + vx + dx; o[a + 1] = oy + vy + dy; o[a + 2] = oz + vz + dz;
            }
        }
    }
}
