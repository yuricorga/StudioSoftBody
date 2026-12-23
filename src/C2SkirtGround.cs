using System;

namespace StudioSoftBody
{
    // The ground, rooms and big furniture a skirt lies on: the triangles the breasts meet too (C2FastColliders). A surface holds
    // what is in front of it and nothing else, so a wall seen from behind draws no cloth through. A point that was pressed through one
    // keeps to that one until it is out again. Where nobody knows how it got there (put on, another place, a room that has just
    // come), it belongs on the side her leg is on.
    internal sealed class C2SkirtGround
    {
        internal static float Off = .005f, Round = .045f, Least = .018f; // how far off a surface the cloth lies; how near one counts in a frame at most, and for a point at rest
        internal const int Most = 3; // surfaces a point meets at once: two walls and the floor
        const float Alike = .9f, Flat = .96f, Still = 1e-4f, Edge = .001f, Gone = .02f, Skim = .0015f, Lifted = .012f;

        internal bool Any, Moved; internal float Sunk; // surfaces near; one of them moved; how deep the deepest point is that has to come out
        internal float[] Plane = new float[0]; internal int[] Count = new int[0]; // by point: the way off each surface it meets, and how far along that the surface is
        float[] was, kept, spot, far = new float[256]; bool[] keeps, near; // where it was, the surface it went through, the spot it was next to, how far along its own way each triangle is
        C2FastColliders set; int[] seen = new int[256]; int stamp; bool there; readonly float[] off = new float[Most];
        float qx, qy, qz; // the last closest spot

        // Which surfaces each free point meets this frame. legs: hip, knee and ankle of both, or null. placed: nobody knows on which side the points are.
        internal void Look(C2FastColliders shapes, float[] x, bool[] held, float[] legs, bool placed)
        {
            int n = held.Length; set = shapes; Moved = false; Sunk = 0f; Any = shapes != null && shapes.TriangleCount > 0 && shapes.Nx > 0;
            if (Count.Length != n) { Count = new int[n]; Plane = new float[n * Most * 4]; was = new float[n * 3]; kept = new float[n * 4]; spot = new float[n * 3]; keeps = new bool[n]; near = new bool[n]; there = false; }
            if (!Any) { if (there) { Array.Clear(Count, 0, n); Array.Clear(keeps, 0, n); Array.Clear(near, 0, n); Moved = true; } there = false; return; }
            if (!there) placed = Moved = true; there = true; if (seen.Length < shapes.TriangleCount) { seen = new int[shapes.TriangleCount * 2]; far = new float[seen.Length]; stamp = 0; }
            for (int t = 0; t < shapes.TriangleCount; t++) { int f = t * 3, v = shapes.Triangles[f] * 3; far[t] = shapes.Vertices[v] * shapes.Normals[f] + shapes.Vertices[v + 1] * shapes.Normals[f + 1] + shapes.Vertices[v + 2] * shapes.Normals[f + 2]; }
            for (int i = 0; i < n; i++) if (!held[i]) { Meets(i, x, legs, placed); Array.Copy(x, i * 3, was, i * 3, 3); }
        }

        void Meets(int i, float[] x, float[] legs, bool placed)
        {
            int a = i * 3; float px = x[a], py = x[a + 1], pz = x[a + 2], ox = placed ? px : was[a], oy = placed ? py : was[a + 1], oz = placed ? pz : was[a + 2], r = placed ? Round : Math.Min(Round, Least + 2f * (float)Math.Sqrt((px - ox) * (px - ox) + (py - oy) * (py - oy) + (pz - oz) * (pz - oz))), r2 = r * r;
            if (placed) keeps[i] = Between(i, legs, px, py, pz); else if (keeps[i]) keeps[i] = Holds(i, px, py, pz);
            C2FastColliders c = set; int[] cells = c.CellStart, items = c.CellItems; float[] normal = c.Normals; bool watch = near[i] && !placed, found = false; int count = 0, first = -1; float best = 0f, square = 0f, side = 0f, bx = 0f, by = 0f, bz = 0f; near[i] = false;
            int i0 = From(px, ox, r, c.MinX, c.Cell), i1 = To(px, ox, r, c.MinX, c.Cell, c.Nx), j0 = From(py, oy, r, c.MinY, c.Cell), j1 = To(py, oy, r, c.MinY, c.Cell, c.Ny), k0 = From(pz, oz, r, c.MinZ, c.Cell), k1 = To(pz, oz, r, c.MinZ, c.Cell, c.Nz); if (++stamp == int.MaxValue) { Array.Clear(seen, 0, seen.Length); stamp = 1; }
            float fx = 0f, fy = 0f, fz = 0f, near1 = r; // the way the nearest so far faces, and how near it is
            if (i0 <= i1) for (int k = k0; k <= k1; k++) for (int j = j0; j <= j1; j++) for (int row = (k * c.Ny + j) * c.Nx, q = cells[row + i0], end = cells[row + i1 + 1]; q < end; q++)
            {
                int t = items[q], f = t * 3; if (seen[t] == stamp) continue; seen[t] = stamp; float nx = normal[f], ny = normal[f + 1], nz = normal[f + 2], h = px * nx + py * ny + pz * nz - far[t], u;
                if (watch && !found) { float e = spot[a] * nx + spot[a + 1] * ny + spot[a + 2] * nz - far[t]; if (e < Still && e > -Still) found = Beside(t, spot[a], spot[a + 1], spot[a + 2]) < Still * Still; }
                if (h < 0f && !placed && !keeps[i] && Through(t, ox, oy, oz, px, py, pz, out u)) Keep(i, t);
                float over = h < 0f ? -h : h; if (over > r || over >= near1 - 1e-6f && nx * fx + ny * fy + nz * fz > .999f) continue; // too far, or the rest of a floor it is over already
                c.Closest(t, px, py, pz, out qx, out qy, out qz); float cx = qx, cy = qy, cz = qz, dx = px - cx, dy = py - cy, dz = pz - cz, d2 = dx * dx + dy * dy + dz * dz; if (d2 > r2) continue;
                if (first < 0 || d2 < best - 1e-10f || d2 < best + 1e-10f && over > square) { first = t; best = d2; square = over; side = h; bx = cx; by = cy; bz = cz; fx = nx; fy = ny; fz = nz; near1 = (float)Math.Sqrt(d2); } // on an edge both faces are as near: the one it lies over more squarely
                if (h > 0f && h * h > Flat * d2) count = Add(i, count, nx, ny, nz, far[t], h);
            }
            if (watch && !found) Moved = true;
            if (!keeps[i] && first >= 0 && side < 0f && legs != null) { float lx, ly, lz; Leg(legs, false, px, py, pz, out lx, out ly, out lz); int f = first * 3; if ((lx - bx) * normal[f] + (ly - by) * normal[f + 1] + (lz - bz) * normal[f + 2] > 0f) Keep(i, first); }
            if (keeps[i]) { int o = i * 4; Array.Copy(kept, o, Plane, o * Most, 4); Count[i] = 1; float deep = kept[o + 3] - px * kept[o] - py * kept[o + 1] - pz * kept[o + 2]; if (deep > Sunk) Sunk = deep; return; }
            if (first >= 0 && side >= 0f)
            {
                near[i] = true; spot[a] = bx; spot[a + 1] = by; spot[a + 2] = bz; float d = (float)Math.Sqrt(best), nx, ny, nz;
                if (d > Edge && side * side <= Flat * best) { nx = (px - bx) / d; ny = (py - by) / d; nz = (pz - bz) / d; } else { int f = first * 3; nx = normal[f]; ny = normal[f + 1]; nz = normal[f + 2]; d = side; } // off an edge or a corner it goes round that
                count = Add(i, count, nx, ny, nz, bx * nx + by * ny + bz * nz, d);
            }
            Count[i] = count;
        }
        static int From(float p, float o, float r, float min, float cell) { return Math.Max(0, (int)(((p < o ? p : o) - r - min) / cell)); }
        static int To(float p, float o, float r, float min, float cell, int cells) { float at = (p < o ? o : p) + r - min; return at < 0f ? -1 : Math.Min(cells - 1, (int)(at / cell)); }
        float Beside(int t, float x, float y, float z) { set.Closest(t, x, y, z, out qx, out qy, out qz); x -= qx; y -= qy; z -= qz; return x * x + y * y + z * z; }
        // One more surface for a point, d off it: of those that face the same way the nearest, and three at most.
        int Add(int i, int count, float nx, float ny, float nz, float at1, float d)
        {
            float[] p = Plane; int at = i * Most * 4, to = -1;
            for (int k = 0; k < count && to < 0; k++) if (p[at + k * 4] * nx + p[at + k * 4 + 1] * ny + p[at + k * 4 + 2] * nz > Alike) to = k;
            if (to < 0 && count < Most) to = count++; else { if (to < 0) { to = 0; for (int k = 1; k < Most; k++) if (off[k] > off[to]) to = k; } if (off[to] <= d) return count; }
            off[to] = d; at += to * 4; p[at] = nx; p[at + 1] = ny; p[at + 2] = nz; p[at + 3] = at1; return count;
        }
        void Keep(int i, int t) { int o = i * 4; keeps[i] = true; Array.Copy(set.Normals, t * 3, kept, o, 3); kept[o + 3] = far[t]; }
        // Is it still behind the surface it went through? That may have moved a little, or end before here.
        bool Holds(int i, float px, float py, float pz)
        {
            int o = i * 4; float nx = kept[o], ny = kept[o + 1], nz = kept[o + 2], d = kept[o + 3] - px * nx - py * ny - pz * nz; if (d <= 0f) return false; px += nx * d; py += ny * d; pz += nz * d;
            C2FastColliders c = set; int x = (int)Math.Floor((px - c.MinX) / c.Cell), y = (int)Math.Floor((py - c.MinY) / c.Cell), z = (int)Math.Floor((pz - c.MinZ) / c.Cell), best = -1; if (x < 0 || y < 0 || z < 0 || x >= c.Nx || y >= c.Ny || z >= c.Nz) return false; float least = Gone * Gone; x += (z * c.Ny + y) * c.Nx;
            for (int q = c.CellStart[x]; q < c.CellStart[x + 1]; q++) { int t = c.CellItems[q], f = t * 3; if (c.Normals[f] * nx + c.Normals[f + 1] * ny + c.Normals[f + 2] * nz < Alike) continue; float e = Beside(t, px, py, pz); if (e < least) { least = e; best = t; } }
            if (best < 0) return false; px -= nx * d; py -= ny * d; pz -= nz * d; Keep(i, best); return px * kept[o] + py * kept[o + 1] + pz * kept[o + 2] < kept[o + 3];
        }
        // Which surface it has to come out of. Lower than what carries her there (the seat under her thigh, the floor she kneels on): that one, straight up.
        // Else the first between her leg and it, entered from the front.
        bool Between(int i, float[] legs, float px, float py, float pz)
        {
            if (legs == null) return false; float lx, ly, lz, u = 0f, v; Leg(legs, true, px, py, pz, out lx, out ly, out lz);
            int best = ly > py ? First(lx, ly, lz, lx, ly - Below, lz, out u, true) : -1; if (best >= 0) { float seat = Below * u; best = First(px, ly, pz, px, py, pz, out v, true); if (best >= 0 && Math.Abs((ly - py) * v - seat) > Level) best = -1; }
            if (best < 0) { Leg(legs, false, px, py, pz, out lx, out ly, out lz); best = First(lx, ly, lz, px, py, pz, out u, false); } if (best < 0) return false; Keep(i, best); return true;
        }
        const float Below = 1.5f, Level = .12f;
        int First(float ax, float ay, float az, float bx, float by, float bz, out float at, bool floors)
        {
            C2FastColliders c = set; int best = -1; at = 2f; float x1 = c.MinX + c.Nx * c.Cell, z1 = c.MinZ + c.Nz * c.Cell;
            if (c.TriangleCount < 64 || ax < c.MinX || bx < c.MinX || az < c.MinZ || bz < c.MinZ || ax > x1 || bx > x1 || az > z1 || bz > z1) { for (int t = 0; t < c.TriangleCount; t++) Sooner(t, ax, ay, az, bx, by, bz, floors, ref at, ref best); return best; }
            int i0 = From(ax, bx, Edge, c.MinX, c.Cell), i1 = To(ax, bx, Edge, c.MinX, c.Cell, c.Nx), j0 = From(ay, by, Edge, c.MinY, c.Cell), j1 = To(ay, by, Edge, c.MinY, c.Cell, c.Ny), k0 = From(az, bz, Edge, c.MinZ, c.Cell), k1 = To(az, bz, Edge, c.MinZ, c.Cell, c.Nz);
            if (i0 <= i1) for (int k = k0; k <= k1; k++) for (int j = j0; j <= j1; j++) for (int row = (k * c.Ny + j) * c.Nx, q = c.CellStart[row + i0], end = c.CellStart[row + i1 + 1]; q < end; q++) Sooner(c.CellItems[q], ax, ay, az, bx, by, bz, floors, ref at, ref best);
            return best;
        }
        void Sooner(int t, float ax, float ay, float az, float bx, float by, float bz, bool floors, ref float at, ref int best) { float u; if ((!floors || set.Normals[t * 3 + 1] > .5f) && Through(t, ax, ay, az, bx, by, bz, out u) && u < at) { at = u; best = t; } }
        // Does the way from a to b go in through the front of a triangle? u: how far along.
        bool Through(int t, float ax, float ay, float az, float bx, float by, float bz, out float u)
        {
            float[] n = set.Normals; int f = t * 3; float nx = n[f], ny = n[f + 1], nz = n[f + 2], a = ax * nx + ay * ny + az * nz - far[t], b = bx * nx + by * ny + bz * nz - far[t]; u = 0f;
            if (a < 0f || b >= 0f) return false; u = a / (a - b); return Beside(t, ax + (bx - ax) * u, ay + (by - ay) * u, az + (bz - az) * u) < Edge * Edge;
        }
        // The nearest place on her leg bones; flat: as seen from above.
        static void Leg(float[] legs, bool flat, float px, float py, float pz, out float x, out float y, out float z)
        {
            float least = float.MaxValue, h = flat ? 0f : 1f; x = y = z = 0f;
            for (int s = 0; s < 4; s++)
            {
                int q = (s + s / 2) * 3; float ax = legs[q], ay = legs[q + 1], az = legs[q + 2], bx = legs[q + 3] - ax, by = legs[q + 4] - ay, bz = legs[q + 5] - az, l = bx * bx + by * by * h + bz * bz, u = l > 1e-12f ? ((px - ax) * bx + (py - ay) * by * h + (pz - az) * bz) / l : 0f; u = u < 0f ? 0f : u > 1f ? 1f : u;
                ax += bx * u; ay += by * u; az += bz * u; float d = (px - ax) * (px - ax) + (py - ay) * (py - ay) * h + (pz - az) * (pz - az); if (d < least) { least = d; x = ax; y = ay; z = az; }
            }
        }

        // The garment as drawn: what hangs lower than the point it goes with (a fold, a hem) is lifted out of what that lies on.
        internal void Lift(float[] at, int v, int i)
        {
            if (keeps[i]) return; float[] p = Plane; v *= 3;
            for (int o = i * Most * 4, end = o + Count[i] * 4; o < end; o += 4) { float d = Skim + p[o + 3] - at[v] * p[o] - at[v + 1] * p[o + 1] - at[v + 2] * p[o + 2]; if (d <= 0f) continue; if (d > Lifted) d = Lifted; at[v] += p[o] * d; at[v + 1] += p[o + 1] * d; at[v + 2] += p[o + 2] * d; }
        }
    }
}
