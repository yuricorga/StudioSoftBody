using System;
using System.Collections.Generic;
using UnityEngine;

namespace StudioSoftBody
{
    // Draws what Inspection shows: meshes by their edges, and single lines (capsules, balls, points). Main thread only. It owns
    // nothing of the scene and changes nothing in it; what there is to draw comes new every frame from C2SoftMeshContact.Inspect,
    // between Begin and End.
    public sealed class C2DeformationOverlay : MonoBehaviour
    {
        // Lines behind something in the scene are not drawn. The solved points lie a little under the visible skin, in places 5 to
        // 10 mm: all is tested that much nearer to the camera (the same place on the screen). What is itself a visible surface needs less.
        internal static bool HideBehind;
        const float Nearer = .01f, NearerSurface = .003f;
        const int MostPoints = 65000;       // of one Unity mesh
        const float Whole = 1.5f;           // a mesh larger than this (a room) is drawn only where it is near her
        const float Margin = .3f;           // cut out that much larger, so it is not cut again at every step she takes
        const int Round = 12;               // lines round a capsule

        sealed class Wire
        {
            internal Mesh Mesh; internal Vector3[] At; internal Color Color; internal int Seen;
            internal bool Big, Short; internal Bounds Cut; // cut out of a big one, and where; not all of it fitted
        }
        struct Placed { internal Wire Wire; internal Matrix4x4 At; internal bool Surface; }
        struct Line { internal Vector3 A, B; internal Color Color; }

        readonly Dictionary<object, Wire> wires = new Dictionary<object, Wire>(); // by the array or shape it is made from
        readonly List<object> gone = new List<object>(); readonly List<Placed> placed = new List<Placed>(); readonly List<Line> lines = new List<Line>();
        Material material; Camera view; Vector3 middle; int pass; bool shaderMissing;

        // What could not be drawn, for the panel; empty when all of it is there.
        internal string Problem
        {
            get
            {
                if (shaderMissing) return "Inspection cannot draw: the game's line shader is missing. ";
                for (int i = 0; i < placed.Count; i++) if (placed[i].Wire.Short) return "One mesh is too fine to draw whole. "; return "";
            }
        }

        // camera: the one it is seen through. centre: about where she is.
        internal void Begin(Camera camera, Vector3 centre) { view = camera; middle = centre; pass++; placed.Clear(); lines.Clear(); }
        internal void End()
        {
            gone.Clear(); foreach (KeyValuePair<object, Wire> w in wires) if (w.Value.Seen != pass) gone.Add(w.Key);
            for (int i = 0; i < gone.Count; i++) { Destroy(wires[gone[i]].Mesh); wires.Remove(gone[i]); }
        }
        internal void Clear() { if (wires.Count == 0 && lines.Count == 0) return; Begin(null, Vector3.zero); End(); }

        // A mesh by its edges: those of its faces, or the pairs given. key: what it is made from. points: in the space `at` puts in the
        // world; with moves they are new every time, otherwise the same array never changes.
        internal void Edges(object key, float[] points, int[] faces, int[] pairs, Matrix4x4 at, Color color, bool surface, bool moves)
        {
            int n = points.Length / 3; Wire w; bool made = !wires.TryGetValue(key, out w); if (made) wires.Add(key, w = New());
            if (n > MostPoints) w.Short = true;
            else
            {
                if (w.At == null || w.At.Length != n) { Copy(points, w.At = new Vector3[n]); Fill(w, pairs ?? Pairs(faces, n), color); }
                else if (moves) { Copy(points, w.At); w.Mesh.vertices = w.At; }
            }
            Place(w, at, color, surface);
        }
        // A rigid thing as it is, or as much of it as is near her when it is a big one.
        internal void Thing(object key, float[] points, int[] faces, Matrix4x4 at, Bounds near, Color color)
        {
            Wire w;
            if (!wires.TryGetValue(key, out w))
            {
                Vector3 lo = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue), hi = -lo; for (int i = 0; i + 2 < points.Length; i += 3) { Vector3 p = new Vector3(points[i], points[i + 1], points[i + 2]); lo = Vector3.Min(lo, p); hi = Vector3.Max(hi, p); }
                Vector3 size = hi - lo; wires.Add(key, w = New()); w.Big = Mathf.Max(size.x, Mathf.Max(size.y, size.z)) > Whole;
            }
            if (!w.Big) { Edges(key, points, faces, null, at, color, true, false); return; }
            Bounds here = Seen(at.inverse, near); if (w.At == null || !w.Cut.Contains(here.min) || !w.Cut.Contains(here.max)) { here.Expand(Margin * 2f); CutOut(w, points, faces, here, color); }
            Place(w, at, color, true);
        }
        Wire New() { Wire w = new Wire { Mesh = new Mesh() }; w.Mesh.name = "C2.Inspection"; w.Mesh.hideFlags = HideFlags.HideAndDontSave; w.Mesh.MarkDynamic(); return w; }
        void Place(Wire w, Matrix4x4 at, Color color, bool surface)
        {
            w.Seen = pass; if (w.At != null && w.At.Length > 0 && w.Color != color) Paint(w, color); placed.Add(new Placed { Wire = w, At = at, Surface = surface });
        }
        static void Copy(float[] from, Vector3[] to) { for (int i = 0, k = 0; i < to.Length; i++, k += 3) { to[i].x = from[k]; to[i].y = from[k + 1]; to[i].z = from[k + 2]; } }
        static void Fill(Wire w, int[] pairs, Color color)
        {
            w.Mesh.Clear(); if (w.At.Length == 0) return; w.Mesh.vertices = w.At; Paint(w, color); w.Mesh.SetIndices(pairs, MeshTopology.Lines, 0);
        }
        static void Paint(Wire w, Color color) { Color[] c = new Color[w.At.Length]; for (int i = 0; i < c.Length; i++) c[i] = color; w.Mesh.colors = c; w.Color = color; }

        // Every edge once.
        internal static int[] Pairs(int[] faces, int points)
        {
            HashSet<long> had = new HashSet<long>(); List<int> to = new List<int>();
            for (int t = 0; t + 2 < faces.Length; t += 3)
            {
                int a = faces[t], b = faces[t + 1], c = faces[t + 2]; if (a < 0 || b < 0 || c < 0 || a >= points || b >= points || c >= points) continue;
                Pair(had, to, a, b); Pair(had, to, b, c); Pair(had, to, c, a);
            }
            return to.ToArray();
        }
        static void Pair(HashSet<long> had, List<int> to, int a, int b) { if (a != b && had.Add(a < b ? (long)a << 32 | (uint)b : (long)b << 32 | (uint)a)) { to.Add(a); to.Add(b); } }

        // The faces of a big mesh that reach into a box in its own space.
        static void CutOut(Wire w, float[] points, int[] faces, Bounds box, Color color)
        {
            List<Vector3> at = new List<Vector3>(); List<int> pairs; w.Short = !Within(points, faces, box.min, box.max, at, out pairs); w.Cut = box; w.At = at.ToArray(); Fill(w, pairs.ToArray(), color);
        }
        internal static bool Within(float[] p, int[] faces, Vector3 lo, Vector3 hi, List<Vector3> at, out List<int> pairs)
        {
            int n = p.Length / 3; int[] row = new int[n]; HashSet<long> had = new HashSet<long>(); pairs = new List<int>();
            for (int t = 0; t + 2 < faces.Length; t += 3)
            {
                int a = faces[t], b = faces[t + 1], c = faces[t + 2]; if (a < 0 || b < 0 || c < 0 || a >= n || b >= n || c >= n) continue; int i = a * 3, j = b * 3, k = c * 3;
                if (Math.Max(p[i], Math.Max(p[j], p[k])) < lo.x || Math.Min(p[i], Math.Min(p[j], p[k])) > hi.x || Math.Max(p[i + 1], Math.Max(p[j + 1], p[k + 1])) < lo.y || Math.Min(p[i + 1], Math.Min(p[j + 1], p[k + 1])) > hi.y ||
                    Math.Max(p[i + 2], Math.Max(p[j + 2], p[k + 2])) < lo.z || Math.Min(p[i + 2], Math.Min(p[j + 2], p[k + 2])) > hi.z) continue;
                if (at.Count + 3 > MostPoints) return false; a = Row(p, a, row, at); b = Row(p, b, row, at); c = Row(p, c, row, at); Pair(had, pairs, a, b); Pair(had, pairs, b, c); Pair(had, pairs, c, a);
            }
            return true;
        }
        static int Row(float[] p, int v, int[] row, List<Vector3> at) { if (row[v] == 0) { at.Add(new Vector3(p[v * 3], p[v * 3 + 1], p[v * 3 + 2])); row[v] = at.Count; } return row[v] - 1; }
        // The box round a box of the world, in the space m takes the world to.
        internal static Bounds Seen(Matrix4x4 m, Bounds b)
        {
            Vector3 e = b.extents, c = b.center; return new Bounds(new Vector3(m.m00 * c.x + m.m01 * c.y + m.m02 * c.z + m.m03, m.m10 * c.x + m.m11 * c.y + m.m12 * c.z + m.m13, m.m20 * c.x + m.m21 * c.y + m.m22 * c.z + m.m23),
                2f * new Vector3(Math.Abs(m.m00) * e.x + Math.Abs(m.m01) * e.y + Math.Abs(m.m02) * e.z, Math.Abs(m.m10) * e.x + Math.Abs(m.m11) * e.y + Math.Abs(m.m12) * e.z, Math.Abs(m.m20) * e.x + Math.Abs(m.m21) * e.y + Math.Abs(m.m22) * e.z));
        }

        internal void Segment(Vector3 a, Vector3 b, Color color) { lines.Add(new Line { A = a, B = b, Color = color }); }
        internal void Point(float[] at, int point, float size, Color color)
        {
            Vector3 p = new Vector3(at[point * 3], at[point * 3 + 1], at[point * 3 + 2]); Segment(p - Vector3.right * size, p + Vector3.right * size, color); Segment(p - Vector3.up * size, p + Vector3.up * size, color); Segment(p - Vector3.forward * size, p + Vector3.forward * size, color);
        }
        // Thick ra at a and rb at b; both ends at one place: a ball.
        internal void Capsule(Vector3 a, Vector3 b, float ra, float rb, Color color)
        {
            Vector3 d = b - a, u, v; float l = d.magnitude; if (l < 1e-5f) { Circle(a, Vector3.right, Vector3.up, ra, Round, color); Circle(a, Vector3.right, Vector3.forward, ra, Round, color); Circle(a, Vector3.up, Vector3.forward, ra, Round, color); return; }
            d /= l; Across(d, out u, out v); Circle(a, u, v, ra, Round, color); Circle(b, u, v, rb, Round, color);
            for (int s = -1; s <= 1; s += 2) { Segment(a + u * ra * s, b + u * rb * s, color); Segment(a + v * ra * s, b + v * rb * s, color); }
            Circle(a, u, -d, ra, Round / 2, color); Circle(a, v, -d, ra, Round / 2, color); Circle(b, u, d, rb, Round / 2, color); Circle(b, v, d, rb, Round / 2, color);
        }
        // Two ways across a direction.
        internal static void Across(Vector3 d, out Vector3 u, out Vector3 v) { u = Vector3.Cross(d, Mathf.Abs(d.y) < .9f ? Vector3.up : Vector3.right).normalized; v = Vector3.Cross(d, u).normalized; }
        // The first `steps` twelfths of a circle, from u towards v.
        internal void Circle(Vector3 centre, Vector3 u, Vector3 v, float radius, int steps, Color color)
        {
            Vector3 last = centre + u * radius; for (int i = 1; i <= steps; i++) { float t = 2f * Mathf.PI * i / Round; Vector3 next = centre + (u * Mathf.Cos(t) + v * Mathf.Sin(t)) * radius; Segment(last, next, color); last = next; }
        }

        void OnRenderObject()
        {
            Camera now = Camera.current, mine = view != null ? view : Camera.main; if (now == null || now != mine || placed.Count + lines.Count == 0 || !Ready()) return;
            material.SetInt("_ZTest", HideBehind ? 4 : 8); if (!material.SetPass(0)) return; // nearer or as near, or always
            Vector3 eye = now.transform.position; GL.PushMatrix();
            try
            {
                for (int i = 0; i < placed.Count; i++)
                {
                    Placed p = placed[i]; if (p.Wire.At != null && p.Wire.At.Length > 0) Graphics.DrawMeshNow(p.Wire.Mesh, HideBehind ? Towards(eye, p.Surface ? NearerSurface : Nearer) * p.At : p.At);
                }
            }
            finally { GL.PopMatrix(); }
            if (lines.Count == 0 || !material.SetPass(0)) return; GL.PushMatrix();
            try
            {
                GL.MultMatrix(HideBehind ? Towards(eye, Nearer) : Matrix4x4.identity); GL.Begin(GL.LINES);
                try { for (int i = 0; i < lines.Count; i++) { Line l = lines[i]; GL.Color(l.Color); GL.Vertex(l.A); GL.Vertex(l.B); } } finally { GL.End(); }
            }
            finally { GL.PopMatrix(); }
        }
        // All of it a little smaller, seen from the eye: the same on the screen, and nearer by that much where she is.
        Matrix4x4 Towards(Vector3 eye, float by) { return Shrunk(eye, 1f - Mathf.Min(.5f, by / Mathf.Max(1e-3f, (eye - middle).magnitude))); }
        internal static Matrix4x4 Shrunk(Vector3 eye, float size) { Matrix4x4 m = Matrix4x4.identity; m.m00 = m.m11 = m.m22 = size; m.m03 = eye.x * (1f - size); m.m13 = eye.y * (1f - size); m.m23 = eye.z * (1f - size); return m; }

        bool Ready()
        {
            if (material != null) return true; Shader shader = Shader.Find("Hidden/Internal-Colored"); shaderMissing = shader == null; if (shaderMissing) return false;
            material = new Material(shader); material.hideFlags = HideFlags.HideAndDontSave; material.SetInt("_SrcBlend", 5); material.SetInt("_DstBlend", 10); material.SetInt("_Cull", 0); material.SetInt("_ZWrite", 0); return true; // by its alpha
        }
        void OnDestroy() { Clear(); if (material != null) Destroy(material); }
    }
}
