using System;
using System.Collections.Generic;
using UnityEngine;

namespace StudioSoftBody
{
    // Turns each moved vertex's own normal by how its surrounding faces turned on the posed cloth (see C2SurfaceNormals), so
    // its custom shading is kept and dents shade like dents. For cloth that goes the full way (over the breasts); what lies on the skin's
    // own bones turns with the skin's normal instead (C2ClothMath.WeldRows). C2ClothPass does the same with vector instructions.
    internal sealed class C2ClothShade
    {
        internal readonly int[] Corner;            // the faces that touch a bound vertex, three vertices each
        internal readonly int[] Touched, HeadOf;   // their vertices, and each one's head: vertices at its place that face the same way
        internal readonly int[] Start, Faces;      // each head's faces, in face order
        internal readonly Vector3[] Posed, Shown;  // by vertex, in the world: without and with soft motion
        readonly Vector3[] before, after, faceBefore, faceAfter; readonly float[] area, faceArea;

        // shade: vertex -> the first one at its place that faces the same way.
        internal C2ClothShade(int[] triangles, int[] affected, int[] shade)
        {
            int n = shade.Length, fn = affected.Length; Corner = new int[fn * 3]; for (int a = 0; a < fn; a++) for (int q = 0; q < 3; q++) Corner[a * 3 + q] = triangles[affected[a] + q];
            int[] head = new int[n]; bool[] seen = new bool[n]; for (int i = 0; i < n; i++) head[i] = -1; List<int> touched = new List<int>(), count = new List<int>();
            foreach (int v in Corner)
            {
                if (!seen[v]) { seen[v] = true; touched.Add(v); }
                int h = shade[v]; if (head[h] < 0) { head[h] = count.Count; count.Add(0); } count[head[h]]++;
            }
            Touched = touched.ToArray(); HeadOf = new int[Touched.Length]; for (int i = 0; i < Touched.Length; i++) HeadOf[i] = head[shade[Touched[i]]];
            int heads = count.Count; Start = new int[heads + 1]; for (int i = 0; i < heads; i++) Start[i + 1] = Start[i] + count[i];
            int[] at = new int[heads]; Array.Copy(Start, at, heads); Faces = new int[Corner.Length]; for (int c = 0; c < Corner.Length; c++) Faces[at[head[shade[Corner[c]]]]++] = c / 3;
            Posed = new Vector3[n]; Shown = new Vector3[n]; before = new Vector3[heads]; after = new Vector3[heads]; area = new float[heads]; faceBefore = new Vector3[fn]; faceAfter = new Vector3[fn]; faceArea = new float[fn];
        }

        // maps: every touched vertex's bone map.
        internal void Turn(Matrix4x4[] maps, Vector3[] original, Vector3[] normals0, Vector3[] vertices, Vector3[] normals)
        {
            foreach (int v in Touched) { Posed[v] = maps[v].MultiplyPoint3x4(original[v]); Shown[v] = Posed[v] + maps[v].MultiplyVector(vertices[v] - original[v]); }
            for (int f = 0; f < faceArea.Length; f++)
            {
                int a = Corner[f * 3], b = Corner[f * 3 + 1], c = Corner[f * 3 + 2]; Vector3 n = Vector3.Cross(Posed[b] - Posed[a], Posed[c] - Posed[a]);
                faceBefore[f] = n; faceArea[f] = n.magnitude; faceAfter[f] = Vector3.Cross(Shown[b] - Shown[a], Shown[c] - Shown[a]);
            }
            for (int h = 0; h < before.Length; h++)
            {
                Vector3 b = Vector3.zero, a = Vector3.zero; float sum = 0f; for (int k = Start[h]; k < Start[h + 1]; k++) { int f = Faces[k]; b += faceBefore[f]; a += faceAfter[f]; sum += faceArea[f]; }
                before[h] = b; after[h] = a; area[h] = sum;
            }
            for (int i = 0; i < Touched.Length; i++)
            {
                int v = Touched[i], h = HeadOf[i]; normals[v] = normals0[v]; if (vertices[v] == original[v]) continue; Vector3 b = before[h], a = after[h]; float sum = area[h];
                float sure = sum > 0f ? Mathf.Clamp01((Mathf.Sqrt(Mathf.Min(b.sqrMagnitude, a.sqrMagnitude)) / sum - .15f) * 4f) : 0f; // faces that cancel out say nothing about how it turned
                if (sure > 0f) sure *= Mathf.Clamp01(2f * Vector3.Dot(b, a) / (b.magnitude * a.magnitude)); // nor does a sliver that flips over
                if (!(sure > 0f)) continue; Vector3 shown = maps[v].MultiplyVector(normals0[v]); float length = shown.magnitude; if (!(length > 1e-10f)) continue; shown /= length;
                b /= b.magnitude; a /= a.magnitude; float c = Vector3.Dot(b, a); Vector3 way = Vector3.Cross(b, a), turned = shown * c + Vector3.Cross(way, shown) + way * (Vector3.Dot(way, shown) / (1f + c)); // c > 0: sure
                turned = shown * (1f - sure) + turned * sure; if (turned.sqrMagnitude < .01f) continue; turned = turned.normalized * length;
                C2ClothMath.Map m = C2ClothMath.Of(maps[v]); float x, y, z; if (C2ClothMath.Back(ref m, turned.x, turned.y, turned.z, out x, out y, out z)) normals[v] = new Vector3(x, y, z);
            }
        }
    }
}
