using System;

namespace StudioSoftBody
{
    // Whether anything is close to a piece of tissue: its points in 8 cm blocks, then one by one.
    internal sealed class C2Nearness
    {
        readonly int[] group; readonly float[] boxes; float[] refs;
        // points: in any one pose, only to sort them into blocks.
        internal C2Nearness(float[] points)
        {
            group = new int[points.Length / 3]; var at = new System.Collections.Generic.Dictionary<long, int>();
            for (int i = 0; i < group.Length; ++i)
            {
                long key = (long)Math.Floor(points[i * 3] / .08f) * 1000003 + (long)Math.Floor(points[i * 3 + 1] / .08f) * 1009 + (long)Math.Floor(points[i * 3 + 2] / .08f);
                if (!at.TryGetValue(key, out group[i])) at[key] = group[i] = at.Count;
            }
            boxes = new float[at.Count * 6];
        }

        // Whether any shape comes within reach of the points as posed.
        internal bool Near(C2FastColliders c, float[] points, float reach)
        {
            refs = points; if (c.SphereCount + c.CapsuleCount + c.SdfCount + c.TriangleCount == 0) return false;
            float[] b = boxes, x = refs; for (int i = 0; i < b.Length; i += 6) { b[i] = b[i + 1] = b[i + 2] = float.MaxValue; b[i + 3] = b[i + 4] = b[i + 5] = float.MinValue; }
            for (int i = 0; i < group.Length; ++i)
                for (int k = 0, g = group[i] * 6; k < 3; ++k) { float v = x[i * 3 + k]; if (v < b[g + k]) b[g + k] = v; if (v > b[g + k + 3]) b[g + k + 3] = v; }
            for (int i = 0; i < c.SdfCount; ++i) { float[] s = c.SdfBounds; int o = i * 6; if (Meets(s[o], s[o + 1], s[o + 2], s[o + 3], s[o + 4], s[o + 5], reach)) return true; }
            for (int i = 0; i < c.SphereCount; ++i) { float[] s = c.Spheres; int o = i * 4; if (Touches(s[o], s[o + 1], s[o + 2], s[o], s[o + 1], s[o + 2], s[o + 3] + reach)) return true; }
            for (int i = 0; i < c.CapsuleCount; ++i)
            {
                float[] s = c.Capsules; int o = i * 7; float r = Math.Max(s[o + 6], c.CapsuleEnds[i]) + Math.Max(Math.Abs(c.Wide[i * 5 + 3]), Math.Abs(c.Wide[i * 5 + 4]));
                if (Touches(s[o], s[o + 1], s[o + 2], s[o + 3], s[o + 4], s[o + 5], r + reach)) return true;
            }
            for (int i = 0; i < c.TriangleCount; ++i)
            {
                float[] v = c.Vertices; int p = c.Triangles[i * 3] * 3, q = c.Triangles[i * 3 + 1] * 3, r = c.Triangles[i * 3 + 2] * 3;
                if (Meets(Math.Min(v[p], Math.Min(v[q], v[r])), Math.Min(v[p + 1], Math.Min(v[q + 1], v[r + 1])), Math.Min(v[p + 2], Math.Min(v[q + 2], v[r + 2])),
                    Math.Max(v[p], Math.Max(v[q], v[r])), Math.Max(v[p + 1], Math.Max(v[q + 1], v[r + 1])), Math.Max(v[p + 2], Math.Max(v[q + 2], v[r + 2])), reach)) return true;
            }
            return false;
        }
        bool Meets(float x0, float y0, float z0, float x1, float y1, float z1, float reach)
        {
            float[] b = boxes;
            for (int i = 0; i < b.Length; i += 6)
                if (b[i] - reach <= x1 && b[i + 3] + reach >= x0 && b[i + 1] - reach <= y1 && b[i + 4] + reach >= y0 && b[i + 2] - reach <= z1 && b[i + 5] + reach >= z0) return true;
            return false;
        }
        // A point within r of the line from a to b.
        bool Touches(float ax, float ay, float az, float bx, float by, float bz, float r)
        {
            if (!Meets(Math.Min(ax, bx), Math.Min(ay, by), Math.Min(az, bz), Math.Max(ax, bx), Math.Max(ay, by), Math.Max(az, bz), r)) return false;
            float dx = bx - ax, dy = by - ay, dz = bz - az, l = dx * dx + dy * dy + dz * dz; float[] x = refs;
            for (int i = 0; i < x.Length; i += 3)
            {
                float px = x[i] - ax, py = x[i + 1] - ay, pz = x[i + 2] - az, t = l > 1e-12f ? Math.Max(0f, Math.Min(1f, (px * dx + py * dy + pz * dz) / l)) : 0f;
                px -= t * dx; py -= t * dy; pz -= t * dz; if (px * px + py * py + pz * pz < r * r) return true;
            }
            return false;
        }
    }
}
