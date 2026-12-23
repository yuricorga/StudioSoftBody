using System;
using System.Collections.Generic;

namespace StudioSoftBody
{
    // The outward direction of single skin rows in the pose of this step, worked out when first asked for: only the few rows
    // near a hand are. At the edge of the butt's and thighs' volume the nearest point of it can face the other way (its cut
    // side): skin in the groin was carried out over the fingers instead of in under them, and stood up in spikes.
    internal sealed class C2SkinNormals
    {
        readonly int[] start, side; readonly float[] made; readonly int[] madeAt; float[] pose; int now; // side: the two other corners of each face at the row
        internal static bool Use = true;

        // Rows at one place (seams) share their faces.
        internal C2SkinNormals(int rowCount, int[] triangles, int[] rows, float[] bind)
        {
            var place = new Dictionary<string, int>(); int[] at = new int[rowCount]; var faces = new List<List<int>>();
            for (int r = 0; r < rowCount; ++r)
            {
                string k = Math.Round(bind[r * 3], 5) + " " + Math.Round(bind[r * 3 + 1], 5) + " " + Math.Round(bind[r * 3 + 2], 5);
                if (!place.TryGetValue(k, out at[r])) { place.Add(k, at[r] = faces.Count); faces.Add(new List<int>()); }
            }
            for (int t = 0; t + 2 < triangles.Length; t += 3) for (int j = 0; j < 3; ++j)
            { List<int> l = faces[at[triangles[t + j]]]; l.Add(triangles[t + (j + 1) % 3]); l.Add(triangles[t + (j + 2) % 3]); }
            start = new int[rowCount + 1]; bool[] mine = new bool[rowCount]; foreach (int r in rows) mine[r] = true;
            for (int r = 0; r < rowCount; ++r) start[r + 1] = start[r] + (mine[r] ? faces[at[r]].Count : 0);
            side = new int[start[rowCount]]; for (int r = 0; r < rowCount; ++r) if (mine[r]) faces[at[r]].CopyTo(side, start[r]);
            made = new float[rowCount * 3]; madeAt = new int[rowCount];
        }
        internal void Begin(float[] skin) { pose = skin; ++now; }
        // One thread per row.
        internal void At(int row, out float x, out float y, out float z)
        {
            int o = row * 3;
            if (madeAt[row] != now)
            {
                float[] p = pose; float ax = p[o], ay = p[o + 1], az = p[o + 2], sx = 0f, sy = 0f, sz = 0f;
                for (int k = start[row]; k < start[row + 1]; k += 2)
                {
                    int b = side[k] * 3, c = side[k + 1] * 3; float ux = p[b] - ax, uy = p[b + 1] - ay, uz = p[b + 2] - az, vx = p[c] - ax, vy = p[c + 1] - ay, vz = p[c + 2] - az;
                    sx += uy * vz - uz * vy; sy += uz * vx - ux * vz; sz += ux * vy - uy * vx;
                }
                float l = (float)Math.Sqrt(sx * sx + sy * sy + sz * sz); l = l > 1e-12f ? 1f / l : 0f; made[o] = sx * l; made[o + 1] = sy * l; made[o + 2] = sz * l; madeAt[row] = now;
            }
            x = made[o]; y = made[o + 1]; z = made[o + 2];
        }
    }
}
