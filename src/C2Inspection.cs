using System;
using System.Text;
using UnityEngine;

namespace StudioSoftBody
{
    // Inspection: all of her that is simulated (breasts, butt and thighs, skirt), the points that hold it to the body, and every shape
    // it can touch, as they are this frame. It only reads. The breasts and the butt and thighs come from the solver's own points
    // (C2DeformationDebugFrame), the rest is known here.
    internal sealed partial class C2SoftMeshContact
    {
        static readonly Color SoftColor = new Color(.1f, .9f, 1f, .9f), SkirtColor = new Color(.45f, .6f, 1f, .95f), PausedColor = new Color(1f, .6f, .1f, .9f), PinColor = new Color(1f, .95f, .1f, 1f),
            ThingColor = new Color(.3f, 1f, .45f, .8f), BodyColor = new Color(1f, .3f, .85f, .85f), FarColor = new Color(1f, .3f, .85f, .3f), MouthColor = new Color(1f, .15f, .15f, 1f);
        const float PinSize = .004f;
        // Pairs of a box's corners, in the order the snapshot has them.
        static readonly int[] BoxEdges = { 0, 1, 1, 2, 2, 3, 3, 0, 4, 5, 5, 6, 6, 7, 7, 4, 0, 4, 1, 5, 2, 6, 3, 7 };

        bool diagnosticMode, diagnosticPaused, diagnosticMesh, diagnosticPins, diagnosticColliders; int diagnosticStep, regionsNow; C2DeformationOverlay overlay;
        string diagnosticStatus = "Nothing inspected."; float nextDiagnosticStatus; readonly StringBuilder inspected = new StringBuilder();
        internal string DiagnosticLine { get { return diagnosticStatus; } }
        internal void SetDiagnosticOptions(bool enabled, bool paused, int stepRequest, bool showMesh, bool showPins, bool showColliders)
        {
            diagnosticPaused = enabled && paused; diagnosticStep = stepRequest; diagnosticMesh = enabled && showMesh; diagnosticPins = enabled && showPins; diagnosticColliders = enabled && showColliders;
            diagnosticMode = diagnosticPaused || diagnosticMesh || diagnosticPins || diagnosticColliders;
        }

        // Once a frame, when everything is as it will be drawn.
        void Inspect()
        {
            try { InspectAll(); }
            catch (Exception error) { if (overlay != null) overlay.Clear(); diagnosticStatus = "Inspection failed: " + error.Message; }
        }
        void InspectAll()
        {
            Lease body = null; for (int i = 0; i < meshes.Count; i++) if (meshes[i].Body && meshes[i].CapturedNow) { body = meshes[i]; break; }
            if (!(diagnosticMesh || diagnosticPins || diagnosticColliders) || body == null) { if (overlay != null) overlay.Clear(); diagnosticStatus = diagnosticPaused ? "Paused." : "Nothing inspected."; return; }
            if (overlay == null) overlay = new GameObject("C2.SimulationInspection").AddComponent<C2DeformationOverlay>();
            Camera camera = Studio.Studio.IsInstance() && Studio.Studio.Instance.cameraCtrl != null ? Studio.Studio.Instance.cameraCtrl.GetComponent<Camera>() : null;
            Bounds near = new Bounds(root.position, Vector3.zero); for (int i = 0; i < regionsNow; i++) if (i == 0) near = collisionRegions[0]; else near.Encapsulate(collisionRegions[i]);
            overlay.Begin(camera, near.center); inspected.Length = 0; inspected.Append(diagnosticPaused ? "Paused. " : "").Append("Shown:");
            if (diagnosticMesh || diagnosticPins) InspectSoft(body); if (diagnosticColliders) InspectContacts(near); overlay.End();
            if (Time.unscaledTime < nextDiagnosticStatus) return; nextDiagnosticStatus = Time.unscaledTime + .5f; inspected.Append('.'); string text = inspected.ToString(); diagnosticStatus = overlay.Problem + (text.EndsWith("Shown:.", StringComparison.Ordinal) ? "Nothing is simulated." : text);
        }
        void InspectSoft(Lease body)
        {
            IC2DeformationDiagnostics source = body.Backend as IC2DeformationDiagnostics; C2DeformationDebugFrame f = source != null ? source.DebugFrame : null;
            if (f != null)
            {
                float[] at = source.BreastsNow(f, body.World); if (at != null) Soft("breasts", at, f.BreastFaces, f.BreastPins, f.Paused ? PausedColor : SoftColor);
                if (f.Lower != null && body.Matrices != null)
                {
                    float[] bones = PackMatrices(body, body.Matrices); at = source.LowerNow(f, bones); body.FreeBones.Push(bones);
                    if (at != null) Soft(!Settings.On(SB.Thighs) ? "butt" : !Settings.On(SB.Butt) ? "thighs" : "butt and thighs", at, f.LowerFaces, f.LowerPins, f.Paused ? PausedColor : SoftColor);
                }
            }
            if (!SkirtWorn || skirt.Cloth == null) return; C2SkirtCloth c = skirt.Cloth; Soft("skirt", c.X, c.Faces, null, diagnosticPaused ? PausedColor : SkirtColor);
            if (diagnosticPins) for (int i = 0; i < c.Held.Length; i++) if (c.Held[i]) overlay.Point(c.X, i, PinSize, PinColor);
        }
        void Soft(string name, float[] at, int[] faces, int[] pins, Color color)
        {
            inspected.Append(inspected[inspected.Length - 1] == ':' ? " " : ", ").Append(name); if (diagnosticMesh) overlay.Edges(faces, at, faces, null, Matrix4x4.identity, color, false, true);
            if (diagnosticPins && pins != null) for (int i = 0; i < pins.Length; i++) overlay.Point(at, pins[i], PinSize, PinColor);
        }

        // What it can touch: by the same rules as the solvers (C2ColliderBuilder), and without the line where it is too far away to matter.
        void InspectContacts(Bounds near)
        {
            if (globalCollisions == null) return; bool capsules = C2BoneCapsules.Enabled, breasts = Settings.On(SB.Breasts); C2BoneCapsules b = boneCapsules; int bodies = 0, close = 0, hands = 0, things = 0;
            for (int k = 0; capsules && k < b.Count; k++)
            {
                int o = k * 7, w = k * 5; float[] d = b.Data, e = b.Wide; Vector3 from = new Vector3(d[o], d[o + 1], d[o + 2]), to = new Vector3(d[o + 3], d[o + 4], d[o + 5]), side = new Vector3(e[w], e[w + 1], e[w + 2]);
                bodies++; if (b.Parts[k] != 0) close++; Color color = b.Parts[k] != 0 ? BodyColor : FarColor; float ra = d[o + 6], rb = b.Ends[k]; if (e[w + 3] == 0f && e[w + 4] == 0f) { overlay.Capsule(from, to, ra, rb, color); continue; }
                // A flat one: its two edges, and lines across.
                Vector3 face = Vector3.Cross((to - from).normalized, side).normalized;
                for (int s = -1; s <= 1; s += 2)
                {
                    overlay.Capsule(from + side * e[w + 3] * s, to + side * e[w + 4] * s, ra, rb, color);
                    overlay.Segment(from - side * e[w + 3] + face * ra * s, from + side * e[w + 3] + face * ra * s, color); overlay.Segment(to - side * e[w + 4] + face * rb * s, to + side * e[w + 4] + face * rb * s, color);
                }
            }
            for (int k = 0; breasts && k < b.FingerCount; k++) if (b.FingerSegments[k] != null) { overlay.Edges(b.FingerSegments[k], b.FingerSegments[k].Local, null, b.FingerSegments[k].Edges, PoseOf(b.FingerPoses, k * 12), BodyColor, true, false); hands++; }
            for (int k = 0; breasts && k < b.MouthCount; k++)
            {
                float[] m = b.Mouths; int o = k * 7; Vector3 lips = new Vector3(m[o], m[o + 1], m[o + 2]), inside = new Vector3(m[o + 3], m[o + 4], m[o + 5]), u, v; if ((inside - lips).sqrMagnitude < 1e-10f) continue;
                C2DeformationOverlay.Across((inside - lips).normalized, out u, out v); overlay.Circle(lips, u, v, m[o + 6] * C2FastSoftSolver.MouthSeal, 12, MouthColor); overlay.Segment(lips, inside, MouthColor);
            }
            if (breasts && peerVertices != null && Settings.On(SB.BodyContact)) { overlay.Edges(peerTriangles, peerVertices, peerTriangles, null, Matrix4x4.identity, BodyColor, true, true); bodies++; close++; }
            for (int i = 0; i < globalCollisions.Colliders.Length; i++)
            {
                C2NativeCollisionFrame frame = globalCollisions.Colliders[i]; C2NativeCollisionGeometry g = frame == null ? null : frame.Geometry; bool person; float[] p = frame == null ? null : frame.RigidPose;
                if (g == null || !g.RigidDefinitionSupported || p == null || p.Length != 7 || !C2ColliderBuilder.Counts(g, Settings, capsules, out person)) continue;
                Quaternion turn = new Quaternion(p[3], p[4], p[5], p[6]); Vector3 place = new Vector3(p[0], p[1], p[2]); Color color = person ? BodyColor : ThingColor;
                if (g.Kind == "sphere" || g.Kind == "capsule")
                {
                    float[] c = g.RigidCenter, x = g.RigidCapsuleAxis; if (c == null || c.Length != 3) continue; Vector3 centre = place + turn * new Vector3(c[0], c[1], c[2]), half = Vector3.zero;
                    if (g.Kind == "capsule") { if (x == null || x.Length != 3) continue; half = turn * new Vector3(x[0], x[1], x[2]).normalized * Mathf.Max(0f, .5f * g.RigidHeight - g.RigidRadius); }
                    overlay.Capsule(centre - half, centre + half, g.RigidRadius, g.RigidRadius, color); if (person) { bodies++; close++; } else if (g.Provenance == C2NativeCollisionGeometry.OwnFingerProvenance || g.Provenance == C2NativeCollisionGeometry.OwnHandProvenance) hands++; else things++; continue;
                }
                float[] points = g.DeformingMesh && frame.DeformingVertices != null ? frame.DeformingVertices : g.RigidVertices; if (points == null || points.Length < 9 || g.RigidTriangles == null) continue;
                Matrix4x4 at = Matrix4x4.TRS(place, turn, Vector3.one); if (person) { bodies++; close++; } else things++;
                if (g.Kind == "box" && points.Length == 24) overlay.Edges(g, points, null, BoxEdges, at, color, true, false);
                else if (g.DeformingMesh) overlay.Edges(g, points, g.RigidTriangles, null, at, color, true, true);
                else overlay.Thing(points, points, g.RigidTriangles, at, near, color);
            }
            inspected.Append(inspected[inspected.Length - 1] == ':' ? " " : "; ").Append("may touch: ").Append(bodies).Append(" body shapes (").Append(close).Append(" near), ").Append(hands).Append(" of hands, ").Append(things).Append(" items or rooms");
        }
        // Twelve numbers: the turn row by row, then the place.
        static Matrix4x4 PoseOf(float[] q, int at)
        {
            Matrix4x4 m = Matrix4x4.identity; m.m00 = q[at]; m.m01 = q[at + 1]; m.m02 = q[at + 2]; m.m10 = q[at + 3]; m.m11 = q[at + 4]; m.m12 = q[at + 5]; m.m20 = q[at + 6]; m.m21 = q[at + 7]; m.m22 = q[at + 8]; m.m03 = q[at + 9]; m.m13 = q[at + 10]; m.m23 = q[at + 11]; return m;
        }
    }
}
