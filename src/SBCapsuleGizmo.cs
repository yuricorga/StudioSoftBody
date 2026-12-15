using UnityEngine;

namespace StudioSoftBody
{
    // Draws the capsules of the character open in the Capsules tab, through everything: the chosen
    // one bright, with its move directions (red X, green Y, blue Z).
    internal sealed class SBCapsuleGizmo : MonoBehaviour
    {
        internal static C2BoneCapsules.View View;
        internal static int Selected = -1, End; // End: what the sliders change, 0 both ends, 1 start, 2 end
        internal static bool Show; internal static float SeenAt = -10f; // the tab drew it this recently
        static readonly Color Other = new Color(1f, .3f, .85f, .55f), Chosen = new Color(1f, .95f, .1f, 1f), OffColor = new Color(.6f, .6f, .6f, .35f);
        Material material;

        void OnRenderObject()
        {
            C2BoneCapsules.View view = View;
            if (!Show || view == null || !view.Ready || Time.unscaledTime - SeenAt > .5f) return;
            Camera current = Camera.current; if (current == null || current != Camera.main) return;
            if (material == null)
            {
                Shader shader = Shader.Find("Hidden/Internal-Colored"); if (shader == null) return;
                material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
                material.SetInt("_SrcBlend", 5); material.SetInt("_DstBlend", 10); material.SetInt("_Cull", 0); material.SetInt("_ZWrite", 0); material.SetInt("_ZTest", 8);
            }
            if (!material.SetPass(0)) return;
            GL.PushMatrix(); GL.MultMatrix(Matrix4x4.identity); GL.Begin(GL.LINES);
            try
            {
                for (int i = 0; i < view.Count; ++i)
                {
                    if (i == Selected) continue;
                    C2BoneCapsules.Shape o; if (view.World(i, out o)) Flat(o, Other, 12);
                }
                if (Selected >= 0 && Selected < view.Count)
                {
                    C2BoneCapsules.Shape s; bool on = view.World(Selected, out s);
                    if (!on && view.Alive(Selected))
                    {
                        // Turned off: drawn grey where it was measured.
                        SBCapsuleEdits.Edit e = SBCapsuleEdits.Find(view.Who, view.Key(Selected));
                        if (e != null) { e.Off = false; view.World(Selected, out s); e.Off = true; Flat(s, OffColor, 16); }
                    }
                    else if (on)
                    {
                        Flat(s, Chosen, 24); Vector3 a = s.A, b = s.B; float ra = s.RA, rb = s.RB;
                        // The move directions stand on the end that moves (both: the middle).
                        Quaternion q = view.Frame(Selected); Vector3 m = End == 1 ? a : End == 2 ? b : (a + b) * .5f; float l = Mathf.Max(.02f, (End == 1 ? ra : End == 2 ? rb : Mathf.Max(ra, rb)) * 1.6f);
                        Segment(m, m + q * Vector3.right * l, Color.red); Segment(m, m + q * Vector3.up * l, Color.green); Segment(m, m + q * Vector3.forward * l, new Color(.3f, .5f, 1f));
                    }
                }
            }
            finally { GL.End(); GL.PopMatrix(); }
        }

        static void Segment(Vector3 a, Vector3 b, Color c) { GL.Color(c); GL.Vertex(a); GL.Vertex(b); }

        // A flat one is a box with round edges: the capsules along its two edges, and the flat sides between.
        static void Flat(C2BoneCapsules.Shape s, Color c, int steps)
        {
            if (!(s.WA + s.WB > 0f)) { Capsule(s.A, s.B, s.RA, s.RB, c, steps); return; }
            Capsule(s.A - s.Side * s.WA, s.B - s.Side * s.WB, s.RA, s.RB, c, steps); Capsule(s.A + s.Side * s.WA, s.B + s.Side * s.WB, s.RA, s.RB, c, steps);
            Vector3 face = Vector3.Cross((s.B - s.A).normalized, s.Side).normalized;
            for (int t = -1; t <= 1; t += 2)
            {
                Vector3 up = face * s.RA * t, far = face * s.RB * t;
                Segment(s.A - s.Side * s.WA + up, s.A + s.Side * s.WA + up, c); Segment(s.B - s.Side * s.WB + far, s.B + s.Side * s.WB + far, c); Segment(s.A + up, s.B + far, c);
            }
        }

        // ra at a, rb at b: the outline of the same shape the skin is pushed out of.
        static void Capsule(Vector3 a, Vector3 b, float ra, float rb, Color c, int steps)
        {
            Vector3 axis = b - a; float len = axis.magnitude;
            if (len <= Mathf.Abs(ra - rb)) { a = b = ra > rb ? a : b; ra = rb = Mathf.Max(ra, rb); len = 0f; } // one end inside the other: a ball
            Vector3 d = len > 1e-5f ? axis / len : Vector3.up;
            Vector3 u = Vector3.Cross(d, Mathf.Abs(d.y) < .9f ? Vector3.up : Vector3.right).normalized, v = Vector3.Cross(d, u);
            // Where the straight side meets the round ends (a quarter turn when both are as thick).
            float lean = len > 1e-5f ? Mathf.Asin(Mathf.Clamp((ra - rb) / len, -1f, 1f)) : 0f, cos = Mathf.Cos(lean), sin = Mathf.Sin(lean);
            Vector3 ca = a + d * ra * sin, cb = b + d * rb * sin; float wa = ra * cos, wb = rb * cos;
            GL.Color(c);
            for (int k = 0; k < steps; ++k)
            {
                float t0 = Mathf.PI * 2f * k / steps, t1 = Mathf.PI * 2f * (k + 1) / steps;
                Vector3 p0 = u * Mathf.Cos(t0) + v * Mathf.Sin(t0), p1 = u * Mathf.Cos(t1) + v * Mathf.Sin(t1);
                GL.Vertex(ca + p0 * wa); GL.Vertex(ca + p1 * wa); GL.Vertex(cb + p0 * wb); GL.Vertex(cb + p1 * wb);
            }
            int half = steps / 4;
            for (int k = 0; k < 4; ++k)
            {
                Vector3 side = k == 0 ? u : k == 1 ? v : k == 2 ? -u : -v;
                GL.Vertex(ca + side * wa); GL.Vertex(cb + side * wb);
                for (int j = 0; j < half; ++j) // rounded ends
                {
                    float b0 = Mathf.Lerp(lean, Mathf.PI * .5f, (float)j / half), b1 = Mathf.Lerp(lean, Mathf.PI * .5f, (float)(j + 1) / half);
                    float a0 = Mathf.Lerp(lean, -Mathf.PI * .5f, (float)j / half), a1 = Mathf.Lerp(lean, -Mathf.PI * .5f, (float)(j + 1) / half);
                    GL.Vertex(b + (side * Mathf.Cos(b0) + d * Mathf.Sin(b0)) * rb); GL.Vertex(b + (side * Mathf.Cos(b1) + d * Mathf.Sin(b1)) * rb);
                    GL.Vertex(a + (side * Mathf.Cos(a0) + d * Mathf.Sin(a0)) * ra); GL.Vertex(a + (side * Mathf.Cos(a1) + d * Mathf.Sin(a1)) * ra);
                }
            }
        }
    }
}
