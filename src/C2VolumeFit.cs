using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;

namespace StudioSoftBody
{
    // The volume for small breasts. The first volume was prepared on very large breasts and
    // keeps its inner points a fixed distance behind the skin; in a small breast they cross
    // each other. This one has fewer points, and only those on the skin are bound to it. The
    // chest wall is laid from the edge of the breast skin, and the inner points are placed
    // between skin and wall, so the cells keep their shape on any small breast.
    internal sealed class C2VolumeFit
    {
        int[] faces, rim;                       // body rows: breast skin triangles and its edge
        int[] wall, wallSkin; float[] wallBary, wallPush, wallRim; // wall points: the skin in front, how deep, share of each edge vertex
        int[] inner, start, from; float[] weight; // inner points: wall and skin points and their weights
        float depth;
        internal bool[] Placed;                 // points placed here, not bound to the skin

        internal static C2VolumeFit Read(BinaryReader r, int nodes, int rows)
        {
            C2VolumeFit f = new C2VolumeFit();
            int nf = r.ReadInt32(), nr = r.ReadInt32(), nw = r.ReadInt32(), ni = r.ReadInt32(), nk = r.ReadInt32(); r.ReadInt32(); f.depth = r.ReadSingle();
            if (nf < 1 || nf > 20000 || nr < 3 || nr > 1000 || nw < 1 || nw > nodes || ni < 0 || ni > nodes || nk < 0 || nk > 1000000 || !(f.depth >= 0f && f.depth < 1f)) throw new IOException("Volume rules outside limits");
            f.faces = Ids(r, nf * 3, rows); f.rim = Ids(r, nr, rows); f.wall = Ids(r, nw, nodes); f.wallSkin = Ids(r, nw * 3, rows);
            f.wallBary = Floats(r, nw * 3); f.wallPush = Floats(r, nw); f.wallRim = Floats(r, nw * nr);
            f.inner = Ids(r, ni, nodes); f.start = Ids(r, ni + 1, nk + 1); f.from = Ids(r, nk, nodes); f.weight = Floats(r, nk);
            for (int i = 0; i < ni; ++i) if (f.start[i] > f.start[i + 1]) throw new IOException("Volume rules out of order");
            f.Placed = new bool[nodes]; foreach (int i in f.wall) f.Placed[i] = true; foreach (int i in f.inner) f.Placed[i] = true;
            return f;
        }
        static int[] Ids(BinaryReader r, int count, int limit)
        { int[] a = new int[count]; for (int i = 0; i < count; ++i) { a[i] = r.ReadInt32(); if (a[i] < 0 || a[i] >= limit) throw new IOException("Volume index outside limits"); } return a; }
        static float[] Floats(BinaryReader r, int count)
        { float[] a = new float[count]; for (int i = 0; i < count; ++i) { a[i] = r.ReadSingle(); if (float.IsNaN(a[i]) || float.IsInfinity(a[i])) throw new IOException("Nonfinite volume number"); } return a; }

        // The same rules on another body mesh (C2BodyRemap); null when a vertex is missing there.
        internal C2VolumeFit Remap(Dictionary<int, int[]> match)
        {
            C2VolumeFit f = (C2VolumeFit)MemberwiseClone();
            f.faces = Map(faces, match); f.rim = Map(rim, match); f.wallSkin = Map(wallSkin, match);
            return f.faces == null || f.rim == null || f.wallSkin == null ? null : f;
        }
        static int[] Map(int[] a, Dictionary<int, int[]> match)
        { int[] b = new int[a.Length]; for (int i = 0; i < a.Length; ++i) { int[] ids; if (!match.TryGetValue(a[i], out ids)) return null; b[i] = ids[0]; } return b; }

        // body: world rows. nodes: the skin points are already there; offset: first point of this breast.
        internal bool Place(float[] body, float[] nodes, int offset)
        {
            double nx = 0, ny = 0, nz = 0, area = 0;
            for (int t = 0; t < faces.Length; t += 3)
            {
                int a = faces[t] * 3, b = faces[t + 1] * 3, c = faces[t + 2] * 3;
                float ux = body[b] - body[a], uy = body[b + 1] - body[a + 1], uz = body[b + 2] - body[a + 2], vx = body[c] - body[a], vy = body[c + 1] - body[a + 1], vz = body[c + 2] - body[a + 2];
                float x = uy * vz - uz * vy, y = uz * vx - ux * vz, z = ux * vy - uy * vx;
                nx += x; ny += y; nz += z; area += Math.Sqrt(x * x + y * y + z * z);
            }
            double l = Math.Sqrt(nx * nx + ny * ny + nz * nz); if (!(l > 1e-12) || double.IsInfinity(l)) return false;
            float ox = (float)(nx / l), oy = (float)(ny / l), oz = (float)(nz / l), deep = depth * (float)Math.Sqrt(area * .5);
            int m = rim.Length;
            for (int i = 0, k = 0; i < wall.Length; ++i)
            {
                float x = 0, y = 0, z = 0;
                for (int j = 0; j < m; ++j, ++k) { float w = wallRim[k]; int a = rim[j] * 3; x += w * body[a]; y += w * body[a + 1]; z += w * body[a + 2]; }
                float sx = 0, sy = 0, sz = 0;
                for (int j = 0; j < 3; ++j) { float w = wallBary[i * 3 + j]; int a = wallSkin[i * 3 + j] * 3; sx += w * body[a]; sy += w * body[a + 1]; sz += w * body[a + 2]; }
                // Behind the flat base, and behind the skin itself where that lies lower.
                float back = wallPush[i] * deep, front = (sx - x) * ox + (sy - y) * oy + (sz - z) * oz;
                if (front < 0f) back -= front;
                int o = (offset + wall[i]) * 3; nodes[o] = x - ox * back; nodes[o + 1] = y - oy * back; nodes[o + 2] = z - oz * back;
            }
            for (int i = 0; i < inner.Length; ++i)
            {
                float x = 0, y = 0, z = 0;
                for (int k = start[i], e = start[i + 1]; k < e; ++k) { float w = weight[k]; int a = (offset + from[k]) * 3; x += w * nodes[a]; y += w * nodes[a + 1]; z += w * nodes[a + 2]; }
                int o = (offset + inner[i]) * 3; nodes[o] = x; nodes[o + 1] = y; nodes[o + 2] = z;
            }
            return true;
        }
    }

    internal sealed partial class C2PreparedNativeBank
    {
        internal const string SmallResource = "StudioSoftBody.small-breast-volume.bin";
        // Breast size, one side, in litres: below SmallBelow a body gets the small volume; it goes
        // back to the large one only above LargeAbove.
        internal static float SmallBelow = 1.1f, LargeAbove = 1.25f;

        internal static C2PreparedNativeBank LoadSmall(byte[] data)
        {
            if (data == null || data.Length < 200 || data.Length > 2 * MaxBankBytes) throw new IOException("Small volume size outside limits");
            int payload = data.Length - 32; byte[] digest;
            using (SHA256 sha = new SHA256Managed()) digest = sha.ComputeHash(data, 0, payload);
            for (int i = 0; i < 32; ++i) if (digest[i] != data[payload + i]) throw new IOException("Small volume checksum mismatch");
            using (BinaryReader r = new BinaryReader(new MemoryStream(data, 0, payload, false)))
            {
                if (System.Text.Encoding.ASCII.GetString(r.ReadBytes(8)) != "C2VOL001") throw new IOException("Unknown small volume");
                int size = r.ReadInt32(); if (size < 1 || size > payload) throw new IOException("Small volume size");
                C2PreparedNativeBank bank = Load(r.ReadBytes(size));
                foreach (Region g in bank.regions) g.Fit = C2VolumeFit.Read(r, g.NodeCount, bank.SourceVertexCount);
                if (r.BaseStream.Position != payload) throw new IOException("Small volume trailing bytes");
                return bank;
            }
        }

        // Litres of one breast (mean of both) in the given pose.
        internal float Litres(float[] nodes)
        {
            double v = 0;
            foreach (Region g in regions)
            {
                double s = 0;
                for (int t = 0; t < g.Tets.Length; t += 4)
                {
                    int a = (g.Offset + g.Tets[t]) * 3, b = (g.Offset + g.Tets[t + 1]) * 3, c = (g.Offset + g.Tets[t + 2]) * 3, d = (g.Offset + g.Tets[t + 3]) * 3;
                    double ux = nodes[b] - nodes[a], uy = nodes[b + 1] - nodes[a + 1], uz = nodes[b + 2] - nodes[a + 2], vx = nodes[c] - nodes[a], vy = nodes[c + 1] - nodes[a + 1], vz = nodes[c + 2] - nodes[a + 2],
                        wx = nodes[d] - nodes[a], wy = nodes[d + 1] - nodes[a + 1], wz = nodes[d + 2] - nodes[a + 2];
                    s += ux * (vy * wz - vz * wy) + uy * (vz * wx - vx * wz) + uz * (vx * wy - vy * wx);
                }
                v += Math.Abs(s) / 6;
            }
            return (float)(v / regions.Length * 1000);
        }

        // For each point of this volume (in this pose) the nearest point of the other.
        internal int[] Nearest(float[] mine, C2PreparedNativeBank other, float[] theirs)
        {
            int[] result = new int[NodeCount];
            for (int r = 0; r < regions.Length; ++r)
                for (int i = regions[r].Offset, e = i + regions[r].NodeCount; i < e; ++i)
                {
                    float best = float.MaxValue; int at = other.regions[r].Offset;
                    for (int j = at, f = j + other.regions[r].NodeCount; j < f; ++j)
                    {
                        float x = mine[i * 3] - theirs[j * 3], y = mine[i * 3 + 1] - theirs[j * 3 + 1], z = mine[i * 3 + 2] - theirs[j * 3 + 2], d = x * x + y * y + z * z;
                        if (d < best) { best = d; at = j; }
                    }
                    result[i] = at;
                }
            return result;
        }
    }
}
