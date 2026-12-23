using System;
using System.Collections.Generic;
using UnityEngine;

namespace StudioSoftBody
{
    // Cloth goes with the skin at its own points only. Stockings lie .4 mm over the skin and their faces can be 45 mm wide:
    // when the skin between the corners bulges, the flat face cuts through it (the back of the thigh, over the knee).
    // So each skin point that lies under a face at rest keeps its height under it: where it would come nearer, the face's
    // corners go out, just far enough. Works in the skin's mesh space (C2ClothMath.ToSkin); outward only, dents are spanned.
    internal sealed class C2ClothCover
    {
        internal const float High = .006f, Low = .001f; // cloth this far over the skin, or this little under it, at rest
        internal const float Most = .02f, More = 1.1f;           // corners go out along their own normals, not quite the skin point's
        // Cloth that slid sideways off its place lies over other skin than at rest: a little more room there (a hand at the knee).
        internal static float SlipPart = .35f, SlipFrom = .0005f, SlipMost = .0012f;
        internal int[] Row, Point; internal float[] Share;   // skin row; its face's three bound points (share 0: not bound) and where between them
        internal int[] Starts, At; internal float[] Part;                        // by bound point: the rows it is a corner for, and how far out it goes for them
        internal float[] Lack;

        // skin, normal: the skin at rest; rows: the ones to look at; cloth: the garment at rest, in the skin's space;
        // faces: the first index of each face to look at; headOf: garment point -> bound point or -1. Null: nothing to hold.
        internal static C2ClothCover Build(Vector3[] skin, Vector3[] normal, List<int> rows, Vector3[] cloth, int[] tri, int[] faces, int[] headOf, int bound)
        {
            if (faces == null || faces.Length == 0 || rows.Count == 0) return null;
            Vector3 lo = cloth[tri[faces[0]]], hi = lo; for (int i = 0; i < faces.Length; i++) for (int j = 0; j < 3; j++) { Vector3 c0 = cloth[tri[faces[i] + j]]; lo = Vector3.Min(lo, c0); hi = Vector3.Max(hi, c0); }
            lo -= Vector3.one * High; hi += Vector3.one * High; C2ClothWall.Faces look = new C2ClothWall.Faces(cloth, tri, faces); List<int> row = new List<int>(), point = new List<int>(); List<float> share = new List<float>(); float[] s = new float[3]; int[] p = new int[3];
            foreach (int r in rows)
            {
                int f; Vector2 uv; float h; bool same; Vector3 o = skin[r]; if (!(o.x >= lo.x && o.y >= lo.y && o.z >= lo.z && o.x <= hi.x && o.y <= hi.y && o.z <= hi.z) || !look.Hit(o, normal[r], Low, High, out f, out uv, out h, out same)) continue;
                s[0] = 1f - uv.x - uv.y; s[1] = uv.x; s[2] = uv.y; float sum = 0f;
                for (int j = 0; j < 3; j++) { p[j] = headOf[tri[f + j]]; if (p[j] < 0 || !(s[j] > 0f)) { p[j] = Math.Max(p[j], 0); s[j] = 0f; } sum += s[j]; }
                if (sum < .3f) continue; row.Add(r); for (int j = 0; j < 3; j++) { point.Add(p[j]); share.Add(s[j]); }
            }
            if (row.Count == 0) return null;
            C2ClothCover c = new C2ClothCover { Row = row.ToArray(), Point = point.ToArray(), Share = share.ToArray() }; int n = c.Row.Length; c.Lack = new float[n];
            c.Starts = new int[bound + 1]; for (int i = 0; i < c.Point.Length; i++) if (c.Share[i] > 0f) c.Starts[c.Point[i] + 1]++;
            for (int k = 0; k < bound; k++) c.Starts[k + 1] += c.Starts[k];
            int[] next = new int[bound]; Array.Copy(c.Starts, next, bound); c.At = new int[c.Starts[bound]]; c.Part = new float[c.At.Length];
            for (int i = 0; i < n; i++)
            {
                float a = c.Share[i * 3], b = c.Share[i * 3 + 1], d = c.Share[i * 3 + 2], q = a * a + b * b + d * d;
                for (int j = i * 3; j < i * 3 + 3; j++) if (c.Share[j] > 0f) { int to = next[c.Point[j]]++; c.At[to] = i; c.Part[to] = c.Share[j] / q; }
            }
            return c;
        }

        // How much nearer each skin point would come to its face than it lies at rest.
        internal bool LackRows(C2ClothMath q, int start, int end)
        {
            Vector3[] delta = q.Delta, normal = q.Normal1, offset = q.Offset; int[] row = Row, point = Point; float[] share = Share, lack = Lack; C2ClothMath.Map t = q.ToSkin; bool any = false;
            for (int i = start; i < end; i++)
            {
                int r = row[i], j = i * 3; lack[i] = 0f; if (r >= delta.Length) continue; int a = point[j], b = point[j + 1], c = point[j + 2]; float sa = share[j], sb = share[j + 1], sc = share[j + 2];
                float ox = offset[a].x * sa + offset[b].x * sb + offset[c].x * sc, oy = offset[a].y * sa + offset[b].y * sb + offset[c].y * sc, oz = offset[a].z * sa + offset[b].z * sb + offset[c].z * sc;
                float nx = normal[r].x, ny = normal[r].y, nz = normal[r].z;
                float x = delta[r].x - t.xx * ox - t.yx * oy - t.zx * oz, y = delta[r].y - t.xy * ox - t.yy * oy - t.zy * oz, z = delta[r].z - t.xz * ox - t.yz * oy - t.zz * oz;
                float way = x * nx + y * ny + z * nz, l = nx * nx + ny * ny + nz * nz; if (l < 1e-16f) continue; if (l > 1.0001f || l < .9999f) way /= (float)Math.Sqrt(l);
                float side = x * x + y * y + z * z - way * way; if (way > 0f) way *= More;
                if (side > SlipFrom * SlipFrom) { side = SlipPart * ((float)Math.Sqrt(side) - SlipFrom); way += side < SlipMost ? side : SlipMost; }
                if (!(way > 0f)) continue; lack[i] = way < Most ? way : Most; any = true;
            }
            return any;
        }
        // The corners go out along the skin's normal there, as far as the neediest point asks.
        internal bool LiftRows(C2ClothMath q, int from, int to)
        {
            Vector3[] offset = q.Offset, normal = q.Normal1; float[] share = q.Share; int[] body = q.Body; C2ClothMath.Map f = q.FromSkin; bool any = false;
            for (int k = from; k < to; k++)
            {
                float far = 0f; for (int i = Starts[k]; i < Starts[k + 1]; i++) { float s = Lack[At[i]] * Part[i]; if (s > far) far = s; }
                if (!(far > 1e-6f)) continue; float nx = 0f, ny = 0f, nz = 0f;
                for (int j = k * C2ClothMath.Near; j < k * C2ClothMath.Near + C2ClothMath.Near; j++) { float s = share[j]; int b = body[j]; if (s > 0f && b < normal.Length) { nx += normal[b].x * s; ny += normal[b].y * s; nz += normal[b].z * s; } }
                float l = nx * nx + ny * ny + nz * nz; if (!(l > 1e-12f)) continue; far /= (float)Math.Sqrt(l); nx *= far; ny *= far; nz *= far;
                offset[k].x += f.xx * nx + f.yx * ny + f.zx * nz; offset[k].y += f.xy * nx + f.yy * ny + f.zy * nz; offset[k].z += f.xz * nx + f.yz * ny + f.zz * nz; any = true;
            }
            return any;
        }
    }
}
