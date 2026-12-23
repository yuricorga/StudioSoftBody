using System;
using UnityEngine;

namespace StudioSoftBody
{
    // The loops that carry clothes with the skin, in plain numbers: the game's Mono copies every Vector3 and Matrix4x4
    // temporary, and that was most of their time. The same sums as Forward/SkinGap/InverseDisplacement (tests/cloth.sh).
    internal sealed class C2ClothMath
    {
        internal const int Near = 4; // skin points a cloth point follows
        internal struct Map { internal float xx, xy, xz, yx, yy, yz, zx, zy, zz, tx, ty, tz; } // the columns of a 3x4 matrix
        // The skin, this frame.
        internal Vector3[] Delta, Rest, Blend, Normal0, Normal1, World, AxisX, AxisY, AxisZ;
        // The garment: bound points (Ids), their skin points and shares, bones (4 a bound point) and gaps at rest.
        internal int[] Ids, Body, BoneAt; internal float[] Share, BoneShare, Gap0, Gap0m; internal bool[] Direct;
        internal Vector3[] Original, Place; internal float[] Bones; // 16 a bone, by columns
        internal Map ToSkin, FromSkin; internal float Scale = 1f, Most, Clearance, MidX, MidY, MidZ; // Mid: a place on the skin (C2ClothLanes)
        // Out.
        internal Vector3[] Offset, TurnFrom, TurnTo;

        internal static Map Of(Matrix4x4 m)
        {
            Map r; r.xx = m.m00; r.xy = m.m10; r.xz = m.m20; r.yx = m.m01; r.yy = m.m11; r.yz = m.m21; r.zx = m.m02; r.zy = m.m12; r.zz = m.m22; r.tx = m.m03; r.ty = m.m13; r.tz = m.m23; return r;
        }
        internal void SetBone(int i, Matrix4x4 m)
        {
            int o = i * 16; float[] b = Bones; b[o] = m.m00; b[o + 1] = m.m10; b[o + 2] = m.m20; b[o + 4] = m.m01; b[o + 5] = m.m11; b[o + 6] = m.m21;
            b[o + 8] = m.m02; b[o + 9] = m.m12; b[o + 10] = m.m22; b[o + 12] = m.m03; b[o + 13] = m.m13; b[o + 14] = m.m23;
        }
        internal void SetWeights(BoneWeight[] w, int bones)
        {
            BoneAt = new int[Ids.Length * 4]; BoneShare = new float[Ids.Length * 4]; Bones = new float[bones * 16];
            for (int k = 0; k < Ids.Length; k++)
            {
                BoneWeight a = w[Ids[k]]; int o = k * 4;
                BoneAt[o] = a.boneIndex0; BoneAt[o + 1] = a.boneIndex1; BoneAt[o + 2] = a.boneIndex2; BoneAt[o + 3] = a.boneIndex3;
                BoneShare[o] = a.weight0; BoneShare[o + 1] = a.weight1; BoneShare[o + 2] = a.weight2; BoneShare[o + 3] = a.weight3;
                for (int j = o; j < o + 4; j++) if (!(BoneShare[j] > 0f) || float.IsInfinity(BoneShare[j]) || BoneAt[j] < 0 || BoneAt[j] >= bones) { BoneShare[j] = 0f; BoneAt[j] = 0; }
            }
        }

        // Bound point k's way with the skin in the world, kept off the skin as it sat at rest; m: its bone map. False: it stays.
        internal bool Full(int k, out Map m, out float ox, out float oy, out float oz)
        {
            int o = k * Near, first = Body[o]; float[] share = Share; int[] body = Body; Vector3[] delta = Delta; int rows = delta.Length;
            ox = oy = oz = 0f; m = new Map(); if (first >= rows) first = 0;
            float cx = World[first].x, cy = World[first].y, cz = World[first].z, nx = 0f, ny = 0f, nz = 0f, held = 0f, sum = 0f, wx = 0f, wy = 0f, wz = 0f;
            bool moves = false;
            for (int j = o; j < o + Near; j++) { int b = body[j]; if (share[j] > 0f && b < rows && (delta[b].x != 0f || delta[b].y != 0f || delta[b].z != 0f)) { moves = true; break; } }
            if (!moves) return false;
            for (int j = o; j < o + Near; j++)
            {
                float s = share[j]; if (s <= 0f) continue; int b = body[j]; if (b >= rows) continue;
                float xx = AxisX[b].x, xy = AxisX[b].y, xz = AxisX[b].z, yx = AxisY[b].x, yy = AxisY[b].y, yz = AxisY[b].z, zx = AxisZ[b].x, zy = AxisZ[b].y, zz = AxisZ[b].z;
                float dx = delta[b].x, dy = delta[b].y, dz = delta[b].z, gx = xx * dx + yx * dy + zx * dz, gy = xy * dx + yy * dy + zy * dz, gz = xz * dx + yz * dy + zz * dz;
                wx += gx * s; wy += gy * s; wz += gz * s;
                dx = Normal1[b].x; dy = Normal1[b].y; dz = Normal1[b].z;
                float ux = xx * dx + yx * dy + zx * dz, uy = xy * dx + yy * dy + zy * dz, uz = xz * dx + yz * dy + zz * dz, l = ux * ux + uy * uy + uz * uz;
                if (l < 1e-16f) continue;
                l = s / (float)Math.Sqrt(l); ux *= l; uy *= l; uz *= l; nx += ux; ny += uy; nz += uz; sum += s;
                held += ux * (World[b].x - cx + gx) + uy * (World[b].y - cy + gy) + uz * (World[b].z - cz + gz);
            }
            float far = wx * wx + wy * wy + wz * wz; if (!(far > 1e-12f && far < Most * Most)) return false;
            float[] bones = Bones;
            for (int j = k * 4; j < k * 4 + 4; j++)
            {
                float s = BoneShare[j]; if (s <= 0f) continue; int i = BoneAt[j] * 16;
                m.xx += bones[i] * s; m.xy += bones[i + 1] * s; m.xz += bones[i + 2] * s; m.yx += bones[i + 4] * s; m.yy += bones[i + 5] * s; m.yz += bones[i + 6] * s;
                m.zx += bones[i + 8] * s; m.zy += bones[i + 9] * s; m.zz += bones[i + 10] * s; m.tx += bones[i + 12] * s; m.ty += bones[i + 13] * s; m.tz += bones[i + 14] * s;
            }
            float t = nx * nx + ny * ny + nz * nz;
            if (sum > 0f && t > 1e-12f)
            {
                int v = Ids[k]; float x = Original[v].x, y = Original[v].y, z = Original[v].z;
                float px = m.xx * x + m.yx * y + m.zx * z + m.tx - cx + wx, py = m.xy * x + m.yy * y + m.zy * z + m.ty - cy + wy, pz = m.xz * x + m.yz * y + m.zz * z + m.tz - cz + wz;
                float gap = (px * nx + py * ny + pz * nz - held) / sum, rest = Gap0[k], need = rest > -.001f ? (rest > 0f ? rest : 0f) + Clearance : rest;
                if (gap < need) { float push = need - gap; if (push > .03f) push = .03f; push /= (float)Math.Sqrt(t); wx += nx * push; wy += ny * push; wz += nz * push; }
            }
            ox = wx; oy = wy; oz = wz; return true;
        }

        // InverseDisplacement: a way in the world back into the bind pose.
        internal static bool Back(ref Map m, float wx, float wy, float wz, out float x, out float y, out float z)
        {
            float xx = m.xx, xy = m.xy, xz = m.xz, yx = m.yx, yy = m.yy, yz = m.yz, zx = m.zx, zy = m.zy, zz = m.zz;
            float cx = yy * zz - yz * zy, cy = yz * zx - yx * zz, cz = yx * zy - yy * zx, det = xx * cx + xy * cy + xz * cz; x = y = z = 0f;
            double size = (double)(xx * xx + xy * xy + xz * xz) * (yx * yx + yy * yy + yz * yz) * (zx * zx + zy * zy + zz * zz);
            if (!(size >= 1e-40) || size > 1e300 || !((double)det * det >= 1e-12 * size)) return false;
            det = 1f / det;
            x = (wx * cx + wy * cy + wz * cz) * det; y = (wx * (zy * xz - zz * xy) + wy * (zz * xx - zx * xz) + wz * (zx * xy - zy * xx)) * det;
            z = (wx * (xy * yz - xz * yy) + wy * (xz * yx - xx * yz) + wz * (xx * yy - xy * yx)) * det;
            float all = x + y + z; return !float.IsNaN(all) && !float.IsInfinity(all);
        }

        // Each bound point of a garment on the skin's own bones (Direct): its skin's soft offset in the skin's mesh space, kept
        // off the skin as it sat at rest, and how its skin's normal turned. The others take the full way. True: something moved.
        internal bool DirectRows(int start, int end)
        {
            bool any = false; Vector3[] delta = Delta, n0 = Normal0, n1 = Normal1, rest = Rest, blend = Blend; float[] share = Share; int[] body = Body; int rows = delta.Length;
            float tiny = 1e-6f / Scale, most = Most / Scale, clear = Clearance / Scale, inside = -.001f / Scale, step = .03f / Scale; tiny *= tiny; most *= most; Map f = FromSkin;
            for (int k = start; k < end; k++)
            {
                float ox = 0f, oy = 0f, oz = 0f, ax = 0f, ay = 0f, az = 0f, nx = 0f, ny = 0f, nz = 0f, held = 0f, sum = 0f;
                for (int j = k * Near; j < k * Near + Near; j++)
                {
                    float s = share[j]; if (s <= 0f) continue; int b = body[j]; if (b >= rows) continue;
                    float dx = delta[b].x, dy = delta[b].y, dz = delta[b].z; ox += dx * s; oy += dy * s; oz += dz * s;
                    ax += n0[b].x * s; ay += n0[b].y * s; az += n0[b].z * s;
                    float ux = n1[b].x, uy = n1[b].y, uz = n1[b].z, l = ux * ux + uy * uy + uz * uz; if (l < 1e-16f) continue;
                    sum += s; if (l > 1.0001f || l < .9999f) s /= (float)Math.Sqrt(l); ux *= s; uy *= s; uz *= s; nx += ux; ny += uy; nz += uz;
                    held += ux * (rest[b].x + blend[b].x + dx) + uy * (rest[b].y + blend[b].y + dy) + uz * (rest[b].z + blend[b].z + dz);
                }
                TurnFrom[k].x = f.xx * ax + f.yx * ay + f.zx * az; TurnFrom[k].y = f.xy * ax + f.yy * ay + f.zy * az; TurnFrom[k].z = f.xz * ax + f.yz * ay + f.zz * az;
                TurnTo[k].x = f.xx * nx + f.yx * ny + f.zx * nz; TurnTo[k].y = f.xy * nx + f.yy * ny + f.zy * nz; TurnTo[k].z = f.xz * nx + f.yz * ny + f.zz * nz;
                float far = ox * ox + oy * oy + oz * oz, x = 0f, y = 0f, z = 0f;
                if (far > tiny && far < most)
                {
                    if (!Direct[k]) { Map m; if (Full(k, out m, out ox, out oy, out oz) && Back(ref m, ox, oy, oz, out x, out y, out z)) any = true; else x = y = z = 0f; }
                    else
                    {
                        float t = nx * nx + ny * ny + nz * nz;
                        if (sum > 0f && t > 1e-12f)
                        {
                            float gap = ((Place[k].x + ox) * nx + (Place[k].y + oy) * ny + (Place[k].z + oz) * nz - held) / sum, g0 = Gap0m[k], need = g0 > inside ? (g0 > 0f ? g0 : 0f) + clear : g0;
                            if (gap < need) { float push = need - gap; if (push > step) push = step; push /= (float)Math.Sqrt(t); ox += nx * push; oy += ny * push; oz += nz * push; }
                        }
                        x = f.xx * ox + f.yx * oy + f.zx * oz; y = f.xy * ox + f.yy * oy + f.zy * oz; z = f.xz * ox + f.yz * oy + f.zz * oz; any = true;
                    }
                }
                Offset[k].x = x; Offset[k].y = y; Offset[k].z = z;
            }
            return any;
        }

        // How far each point of tight cloth (first: its bound point) moved along the skin's normal at rest there. world: the bound points' ways.
        internal void Ways(Vector3[] world, int[] first, Vector3[] inward, float[] way)
        {
            Vector3[] n0 = Normal0, ax = AxisX, ay = AxisY, az = AxisZ; int[] near = Body; float[] share = Share;
            for (int i = 0; i < first.Length; i++)
            {
                int k = first[i]; float ox = world[k].x, oy = world[k].y, oz = world[k].z, x = 0f, y = 0f, z = 0f, far = 0f;
                if (ox != 0f || oy != 0f || oz != 0f)
                {
                    for (int j = k * Near; j < (k + 1) * Near; j++)
                    {
                        float s = share[j]; int b = near[j]; if (s <= 0f || b >= n0.Length) continue; float nx = n0[b].x * s, ny = n0[b].y * s, nz = n0[b].z * s;
                        x += ax[b].x * nx + ay[b].x * ny + az[b].x * nz; y += ax[b].y * nx + ay[b].y * ny + az[b].y * nz; z += ax[b].z * nx + ay[b].z * ny + az[b].z * nz;
                    }
                    float l = (float)Math.Sqrt(x * x + y * y + z * z); if (l > 1e-5f) { x /= l; y /= l; z /= l; } else x = y = z = 0f;
                    far = ox * x + oy * y + oz * z;
                }
                inward[i].x = x; inward[i].y = y; inward[i].z = z; way[i] = far;
            }
        }
        // Each bound point's way back into the bind pose (Offset), pulled in by its node's pull (null: not). True: something moved.
        internal bool Backs(Vector3[] world, Map[] map, int[] node, Vector3[] inward, float[] pull)
        {
            bool any = false;
            for (int k = 0; k < Ids.Length; k++)
            {
                float wx = world[k].x, wy = world[k].y, wz = world[k].z, x = 0f, y = 0f, z = 0f;
                if (wx != 0f || wy != 0f || wz != 0f)
                {
                    if (pull != null) { int i = node[k]; float p = pull[i]; wx -= inward[i].x * p; wy -= inward[i].y * p; wz -= inward[i].z * p; }
                    if (Back(ref map[k], wx, wy, wz, out x, out y, out z)) any = true; else x = y = z = 0f;
                }
                Offset[k].x = x; Offset[k].y = y; Offset[k].z = z;
            }
            return any;
        }

        // Every copy of a point goes and turns with its bound one (HeadOf: the bound point, or -1). RotateFromTo, in place.
        internal static void WeldRows(int[] headOf, Vector3[] offset, Vector3[] from, Vector3[] to, Vector3[] original, Vector3[] normals0, Vector3[] vertices, Vector3[] normals, int start, int end)
        {
            for (int v = start; v < end; v++)
            {
                int k = headOf[v]; if (k < 0) { vertices[v] = original[v]; normals[v] = normals0[v]; continue; }
                vertices[v].x = original[v].x + offset[k].x; vertices[v].y = original[v].y + offset[k].y; vertices[v].z = original[v].z + offset[k].z;
                float ax = from[k].x, ay = from[k].y, az = from[k].z, bx = to[k].x, by = to[k].y, bz = to[k].z, nx = normals0[v].x, ny = normals0[v].y, nz = normals0[v].z;
                float al = ax * ax + ay * ay + az * az, bl = bx * bx + by * by + bz * bz;
                if (al > 1e-12f && bl > 1e-12f)
                {
                    al = 1f / (float)Math.Sqrt(al); bl = 1f / (float)Math.Sqrt(bl); ax *= al; ay *= al; az *= al; bx *= bl; by *= bl; bz *= bl;
                    float c = ax * bx + ay * by + az * bz;
                    if (c > -.999f)
                    {
                        float vx = ay * bz - az * by, vy = az * bx - ax * bz, vz = ax * by - ay * bx, q = (vx * nx + vy * ny + vz * nz) / (1f + c);
                        float rx = nx * c + (vy * nz - vz * ny) + vx * q, ry = ny * c + (vz * nx - vx * nz) + vy * q, rz = nz * c + (vx * ny - vy * nx) + vz * q; nx = rx; ny = ry; nz = rz;
                    }
                }
                normals[v].x = nx; normals[v].y = ny; normals[v].z = nz;
            }
        }
        internal static int[] HeadsOf(int[] ids, int[] weld)
        {
            int[] at = new int[weld.Length], r = new int[weld.Length]; for (int i = 0; i < at.Length; i++) at[i] = -1;
            for (int k = 0; k < ids.Length; k++) at[weld[ids[k]]] = k; for (int v = 0; v < r.Length; v++) r[v] = at[weld[v]]; return r;
        }
    }
}
