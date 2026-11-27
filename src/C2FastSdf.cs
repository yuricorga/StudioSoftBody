using System;

namespace StudioSoftBody
{
    // Signed distance grid of a rigid collision mesh in its own rigid frame.
    // Negative inside. Built once per mesh on a background thread, then sampled
    // in O(1) per node: depth and push direction are exact enough for skin
    // contact, independent of triangle count, and correct for skin that starts
    // inside the object.
    internal sealed class C2FastSdf
    {
        internal readonly float X0, Y0, Z0, H;
        internal readonly int Nx, Ny, Nz;
        internal readonly float[] D;
        internal readonly float MinX, MinY, MinZ, MaxX, MaxY, MaxZ; // sampling box (local)

        C2FastSdf(float x0, float y0, float z0, float h, int nx, int ny, int nz, float[] d)
        {
            X0 = x0; Y0 = y0; Z0 = z0; H = h; Nx = nx; Ny = ny; Nz = nz; D = d;
            MinX = x0; MinY = y0; MinZ = z0; MaxX = x0 + (nx - 1) * h; MaxY = y0 + (ny - 1) * h; MaxZ = z0 + (nz - 1) * h;
        }

        internal const float Pad = .03f;
        internal const int MaxCells = 44;
        internal static bool OuterOnly = true; // false: measure to every face (pre-0.3.1 behaviour, for tests)

        // vertices: xyz triples in the rigid frame; triangles: index triples.
        internal static C2FastSdf Build(float[] v, int[] tris)
        {
            int vc = v.Length / 3;
            float bx0 = float.MaxValue, by0 = float.MaxValue, bz0 = float.MaxValue, bx1 = float.MinValue, by1 = float.MinValue, bz1 = float.MinValue;
            for (int i = 0; i < vc; ++i)
            {
                bx0 = Math.Min(bx0, v[i * 3]); bx1 = Math.Max(bx1, v[i * 3]);
                by0 = Math.Min(by0, v[i * 3 + 1]); by1 = Math.Max(by1, v[i * 3 + 1]);
                bz0 = Math.Min(bz0, v[i * 3 + 2]); bz1 = Math.Max(bz1, v[i * 3 + 2]);
            }
            bx0 -= Pad; by0 -= Pad; bz0 -= Pad; bx1 += Pad; by1 += Pad; bz1 += Pad;
            float extent = Math.Max(bx1 - bx0, Math.Max(by1 - by0, bz1 - bz0));
            float h = Math.Max(.003f, extent / (MaxCells - 1));
            int nx = Math.Max(2, (int)Math.Ceiling((bx1 - bx0) / h) + 1);
            int ny = Math.Max(2, (int)Math.Ceiling((by1 - by0) / h) + 1);
            int nz = Math.Max(2, (int)Math.Ceiling((bz1 - bz0) / h) + 1);
            int tc = tris.Length / 3;
            // Precompute triangle data.
            float[] tv = new float[tc * 9];
            int valid = 0;
            for (int t = 0; t < tc; ++t)
            {
                int a = tris[t * 3], b = tris[t * 3 + 1], c = tris[t * 3 + 2];
                if (a < 0 || b < 0 || c < 0 || a >= vc || b >= vc || c >= vc) continue;
                Array.Copy(v, a * 3, tv, valid * 9, 3); Array.Copy(v, b * 3, tv, valid * 9 + 3, 3); Array.Copy(v, c * 3, tv, valid * 9 + 6, 3);
                ++valid;
            }
            // Game props are often several closed parts that overlap (a handle pushed into a
            // shaft, a ring around a bottle). Their faces inside the other part are not on
            // the outer surface: measuring to them makes the middle of the object look a few
            // millimetres deep and points the push sideways, so skin that gets in stays in.
            // Keep only faces with the inside of the union on one side and the outside on
            // the other; the sign still uses every face (the union's winding number).
            float[] sv = OuterOnly ? OuterSurface(tv, valid, extent) : tv;
            if (!OuterOnly && sv.Length != valid * 9) { sv = new float[valid * 9]; Array.Copy(tv, sv, valid * 9); }
            int surf = sv.Length / 9;
            float[] d = new float[nx * ny * nz];
            for (int k = 0; k < nz; ++k)
                for (int j = 0; j < ny; ++j)
                {
                    bool prevInside = false; float prevDist = -1;
                    for (int i = 0; i < nx; ++i)
                    {
                        float px = bx0 + i * h, py = by0 + j * h, pz = bz0 + k * h;
                        float best = float.MaxValue;
                        for (int t = 0; t < surf; ++t)
                        {
                            int o = t * 9;
                            float qx, qy, qz;
                            Closest(sv, o, px, py, pz, out qx, out qy, out qz);
                            float dx = px - qx, dy = py - qy, dz = pz - qz, d2 = dx * dx + dy * dy + dz * dz;
                            if (d2 < best) best = d2;
                        }
                        float dist = (float)Math.Sqrt(best);
                        bool inside;
                        // Inside-ness of the union only changes across the outer surface, which
                        // cannot lie between two neighbours whose distances sum past the spacing,
                        // so the sign carries over without another winding sum.
                        if (prevDist >= 0 && prevDist + dist > h * 1.001f) inside = prevInside;
                        else inside = Inside(Winding(tv, valid, px, py, pz));
                        prevInside = inside; prevDist = dist;
                        d[(k * ny + j) * nx + i] = inside ? -dist : dist;
                    }
                }
            return new C2FastSdf(bx0, by0, bz0, h, nx, ny, nz, d);
        }

        // Generalized winding number (either triangle winding): about 1 inside one closed
        // part, 2 inside two overlapping parts, 0 outside.
        static double Winding(float[] tv, int count, double px, double py, double pz)
        {
            double wind = 0;
            for (int t = 0; t < count; ++t) wind += SolidAngle(tv, t * 9, px, py, pz);
            return wind / (4 * Math.PI);
        }

        static bool Inside(double winding) { return Math.Abs(winding) > .5; }

        // Faces of the outer surface: just in front of and just behind the face centre,
        // one point is inside the union and the other is not. Faces of open sheets (both
        // sides near one half) are kept, so open meshes behave as before.
        internal static float[] OuterSurface(float[] tv, int count, float extent)
        {
            float eps = Math.Max(1e-4f, extent * 1e-3f);
            float[] keep = new float[count * 9];
            int kept = 0;
            for (int t = 0; t < count; ++t)
            {
                int o = t * 9;
                double ax = tv[o], ay = tv[o + 1], az = tv[o + 2];
                double ux = tv[o + 3] - ax, uy = tv[o + 4] - ay, uz = tv[o + 5] - az;
                double vx = tv[o + 6] - ax, vy = tv[o + 7] - ay, vz = tv[o + 8] - az;
                double nx = uy * vz - uz * vy, ny = uz * vx - ux * vz, nz = ux * vy - uy * vx;
                double nl = Math.Sqrt(nx * nx + ny * ny + nz * nz);
                if (!(nl > 1e-14)) continue; // degenerate: no area, nothing to measure to
                nx /= nl; ny /= nl; nz /= nl;
                double cx = ax + (ux + vx) / 3, cy = ay + (uy + vy) / 3, cz = az + (uz + vz) / 3;
                double front = Winding(tv, count, cx + nx * eps, cy + ny * eps, cz + nz * eps);
                double back = Winding(tv, count, cx - nx * eps, cy - ny * eps, cz - nz * eps);
                bool open = Math.Abs(Math.Abs(front) - .5) < .25 && Math.Abs(Math.Abs(back) - .5) < .25;
                if (Inside(front) == Inside(back) && !open) continue;
                Array.Copy(tv, o, keep, kept * 9, 9); ++kept;
            }
            // Nothing classified (should not happen for real meshes): measure to every face.
            if (kept == 0) { kept = count; Array.Copy(tv, keep, count * 9); }
            float[] result = new float[kept * 9];
            Array.Copy(keep, result, kept * 9);
            return result;
        }

        // Trilinear distance and gradient at a local point. False outside the grid.
        internal bool Sample(float px, float py, float pz, out float dist, out float gx, out float gy, out float gz)
        {
            dist = gx = gy = gz = 0;
            float fx = (px - X0) / H, fy = (py - Y0) / H, fz = (pz - Z0) / H;
            if (!(fx >= 0 && fy >= 0 && fz >= 0 && fx < Nx - 1 && fy < Ny - 1 && fz < Nz - 1)) return false;
            int i = (int)fx, j = (int)fy, k = (int)fz;
            float u = fx - i, w = fy - j, s = fz - k;
            int sx = 1, sy = Nx, sz = Nx * Ny, b = (k * Ny + j) * Nx + i;
            float c000 = D[b], c100 = D[b + sx], c010 = D[b + sy], c110 = D[b + sx + sy];
            float c001 = D[b + sz], c101 = D[b + sx + sz], c011 = D[b + sy + sz], c111 = D[b + sx + sy + sz];
            float c00 = c000 + (c100 - c000) * u, c10 = c010 + (c110 - c010) * u, c01 = c001 + (c101 - c001) * u, c11 = c011 + (c111 - c011) * u;
            float c0 = c00 + (c10 - c00) * w, c1 = c01 + (c11 - c01) * w;
            dist = c0 + (c1 - c0) * s;
            // Analytic gradient of the trilinear interpolant.
            float dxa = (1 - w) * (1 - s) * (c100 - c000) + w * (1 - s) * (c110 - c010) + (1 - w) * s * (c101 - c001) + w * s * (c111 - c011);
            float dya = (1 - u) * (1 - s) * (c010 - c000) + u * (1 - s) * (c110 - c100) + (1 - u) * s * (c011 - c001) + u * s * (c111 - c101);
            float dza = (1 - u) * (1 - w) * (c001 - c000) + u * (1 - w) * (c101 - c100) + (1 - u) * w * (c011 - c010) + u * w * (c111 - c110);
            float len = (float)Math.Sqrt(dxa * dxa + dya * dya + dza * dza);
            if (!(len > 1e-9f)) return false;
            gx = dxa / len; gy = dya / len; gz = dza / len;
            return true;
        }

        static double SolidAngle(float[] t, int o, double px, double py, double pz)
        {
            double ax = t[o] - px, ay = t[o + 1] - py, az = t[o + 2] - pz;
            double bx = t[o + 3] - px, by = t[o + 4] - py, bz = t[o + 5] - pz;
            double cx = t[o + 6] - px, cy = t[o + 7] - py, cz = t[o + 8] - pz;
            double la = Math.Sqrt(ax * ax + ay * ay + az * az), lb = Math.Sqrt(bx * bx + by * by + bz * bz), lc = Math.Sqrt(cx * cx + cy * cy + cz * cz);
            double det = ax * (by * cz - bz * cy) - ay * (bx * cz - bz * cx) + az * (bx * cy - by * cx);
            double div = la * lb * lc + (ax * bx + ay * by + az * bz) * lc + (bx * cx + by * cy + bz * cz) * la + (cx * ax + cy * ay + cz * az) * lb;
            return 2 * Math.Atan2(det, div);
        }

        static void Closest(float[] t, int o, float px, float py, float pz, out float rx, out float ry, out float rz)
        {
            float ax = t[o], ay = t[o + 1], az = t[o + 2];
            float abx = t[o + 3] - ax, aby = t[o + 4] - ay, abz = t[o + 5] - az;
            float acx = t[o + 6] - ax, acy = t[o + 7] - ay, acz = t[o + 8] - az;
            float apx = px - ax, apy = py - ay, apz = pz - az;
            float d1 = abx * apx + aby * apy + abz * apz, d2 = acx * apx + acy * apy + acz * apz;
            if (d1 <= 0 && d2 <= 0) { rx = ax; ry = ay; rz = az; return; }
            float bpx = px - t[o + 3], bpy = py - t[o + 4], bpz = pz - t[o + 5];
            float d3 = abx * bpx + aby * bpy + abz * bpz, d4 = acx * bpx + acy * bpy + acz * bpz;
            if (d3 >= 0 && d4 <= d3) { rx = t[o + 3]; ry = t[o + 4]; rz = t[o + 5]; return; }
            float vc = d1 * d4 - d3 * d2;
            if (vc <= 0 && d1 >= 0 && d3 <= 0) { float q = d1 / (d1 - d3); rx = ax + q * abx; ry = ay + q * aby; rz = az + q * abz; return; }
            float cpx = px - t[o + 6], cpy = py - t[o + 7], cpz = pz - t[o + 8];
            float d5 = abx * cpx + aby * cpy + abz * cpz, d6 = acx * cpx + acy * cpy + acz * cpz;
            if (d6 >= 0 && d5 <= d6) { rx = t[o + 6]; ry = t[o + 7]; rz = t[o + 8]; return; }
            float vb = d5 * d2 - d1 * d6;
            if (vb <= 0 && d2 >= 0 && d6 <= 0) { float q = d2 / (d2 - d6); rx = ax + q * acx; ry = ay + q * acy; rz = az + q * acz; return; }
            float va = d3 * d6 - d5 * d4;
            if (va <= 0 && (d4 - d3) >= 0 && (d5 - d6) >= 0)
            {
                float q = (d4 - d3) / ((d4 - d3) + (d5 - d6));
                rx = t[o + 3] + q * (t[o + 6] - t[o + 3]); ry = t[o + 4] + q * (t[o + 7] - t[o + 4]); rz = t[o + 5] + q * (t[o + 8] - t[o + 5]); return;
            }
            float den = 1f / (va + vb + vc), vv = vb * den, ww = vc * den;
            rx = ax + abx * vv + acx * ww; ry = ay + aby * vv + acy * ww; rz = az + abz * vv + acz * ww;
        }
    }
}
