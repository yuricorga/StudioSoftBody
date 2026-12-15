using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;
using UnityEngine;

namespace StudioSoftBody
{
    // Main-thread presentation only. This component neither owns simulation nor
    // changes a Transform, Mesh, Collider, camera or input state. The host can
    // keep it on one stable GameObject outside character/render-clone hierarchies.
    public sealed class C2DeformationOverlay : MonoBehaviour, IDisposable
    {
        private const int MaxMeshLines = 8000, MaxPinLines = 1200, MaxColliderLines = 2800, MaxSolverLines = 4000;
        private const int MaxTriangleInspections = 48000;
        private int CircleSteps = 32, HemisphereSteps = 16;
        private const float PinHalfSize = 0.005f;
        private static readonly Color SimulatedColor = new Color(0.1f, 0.9f, 1f, 0.9f);
        private static readonly Color NativeColor = new Color(1f, 0.6f, 0.1f, 0.9f);
        private static readonly Color PinColor = new Color(1f, 0.95f, 0.1f, 1f);
        private static readonly Color NativeColliderColor = new Color(0.3f, 1f, 0.45f, 0.8f);
        // The solver's own shapes: other characters' bodies, mouths, props.
        private static readonly Color SolverColor = new Color(1f, 0.3f, 0.85f, 0.85f);
        private static readonly Color MouthColor = new Color(1f, 0.15f, 0.15f, 1f);
        private static readonly Color FingerColor = new Color(0.25f, 1f, 0.35f, 0.9f);
        private const int MaxFingerLines = 9000;
        private Color ColliderColor = NativeColliderColor;
        // Lines behind something in the scene (or on the far side of the breast) are not drawn. The solved mesh lies
        // about 1 mm under the visible skin, in places 5-10: every line is tested that much nearer to the camera
        // (the same place on the screen). Finger and face meshes are the visible surface itself.
        internal static bool HideBehind;
        private const float Nearer = .01f, NearerSurface = .003f;
        // The exporter uses this fixed vertex order for its affine-baked boxes.
        private static readonly int[] BoxEdges =
        { 0,1, 1,2, 2,3, 3,0, 4,5, 5,6, 6,7, 7,4, 0,4, 1,5, 2,6, 3,7 };

        private struct Line
        {
            internal Vector3 A, B;
            internal Color Color; internal bool Surface;
            internal Line(Vector3 a, Vector3 b, Color color) { A = a; B = b; Color = color; Surface = color == FingerColor || color == NativeColliderColor; }
        }

        private readonly List<Line> lines = new List<Line>(MaxMeshLines + MaxPinLines + MaxColliderLines);
        private readonly HashSet<ulong> edges = new HashSet<ulong>();
        private readonly HashSet<int> pins = new HashSet<int>();
        private Material material;
        private C2DeformationDebugFrame lastFrame;
        private bool meshVisible, pinsVisible, collidersVisible, disposed;
        private int mainThreadId, meshLines, pinLines, colliderLines, solverLines, invalid, unsupported, triangleInspections;
        private bool meshTruncated, pinsTruncated, collidersTruncated;
        private string summary = "Deformation overlay: no frame";
        private string renderIssue = "";

        // The host may supply Studio's actual main camera explicitly. A missing
        // override follows Camera.main on each render, including camera changes.
        internal Camera RenderCamera { get; set; }
        internal string Summary { get { return summary + renderIssue; } }
        internal string VisibilityIssue { get { return !String.IsNullOrEmpty(renderIssue)?renderIssue.Trim():
            meshTruncated||pinsTruncated||collidersTruncated?"Overlay line limit reached; some outlines omitted.":""; } }

        private void Awake() { mainThreadId = Thread.CurrentThread.ManagedThreadId; }
        private bool OnMainThread { get { return mainThreadId != 0 && Thread.CurrentThread.ManagedThreadId == mainThreadId; } }

        internal void SetFrame(C2DeformationDebugFrame frame, bool showMesh, bool showPins, bool showColliders)
        { SetFrame(frame, null, showMesh, showPins, showColliders); }

        // nodes: positions to draw (re-anchored to the current pose), or null for the frame's own.
        internal void SetFrame(C2DeformationDebugFrame frame, float[] nodes, bool showMesh, bool showPins, bool showColliders)
        {
            // Awake and every caller must run on Unity's main thread. In
            // particular, a worker must never cause even a Shader/Camera call.
            if (!OnMainThread || disposed) return;
            if (frame == null) { Clear(); return; }
            if (nodes == null) nodes = frame.WorldNodes;
            if (ReferenceEquals(lastFrame, frame) && ReferenceEquals(nodes, frame.WorldNodes) && meshVisible == showMesh &&
                pinsVisible == showPins && collidersVisible == showColliders) return;
            ResetLines();
            lastFrame = frame;
            meshVisible = showMesh; pinsVisible = showPins; collidersVisible = showColliders;
            if (showMesh)
                AddTriangles(nodes, frame.Triangles, Vector3.zero, Quaternion.identity,
                    false, frame.Simulated ? SimulatedColor : NativeColor, MaxMeshLines, ref meshTruncated);
            meshLines = lines.Count;
            if (showPins) AddPins(nodes, frame.Pins);
            pinLines = lines.Count - meshLines;
            if (showColliders) AddColliders(frame.Collisions);
            colliderLines = lines.Count - meshLines - pinLines;
            if (showColliders) { AddSolverShapes(frame); AddFingers(frame); }
            solverLines = lines.Count - meshLines - pinLines - colliderLines;
            BuildSummary(frame);
        }

        internal void Clear()
        {
            if (!OnMainThread) return;
            ResetLines(); lastFrame = null;
            summary = "Deformation overlay: no frame";
        }

        private void ResetLines()
        {
            lines.Clear(); edges.Clear(); pins.Clear();
            meshLines = pinLines = colliderLines = solverLines = invalid = unsupported = triangleInspections = 0;
            meshTruncated = pinsTruncated = collidersTruncated = false;
            renderIssue = "";
        }

        private void AddPins(float[] nodes, int[] indices)
        {
            if (nodes == null || nodes.Length % 3 != 0 || indices == null) { ++invalid; return; }
            int start = lines.Count;
            // Also bound malformed/duplicate input scans, which may emit no lines.
            int inspected = Math.Min(indices.Length, MaxPinLines * 4);
            for (int i = 0; i < inspected; ++i)
            {
                if (lines.Count - start + 3 > MaxPinLines) { pinsTruncated = true; return; }
                int index = indices[i];
                if (!pins.Add(index)) continue;
                Vector3 point;
                if (!TryPoint(nodes, index, out point)) { ++invalid; continue; }
                AddLine(point - Vector3.right * PinHalfSize, point + Vector3.right * PinHalfSize, PinColor);
                AddLine(point - Vector3.up * PinHalfSize, point + Vector3.up * PinHalfSize, PinColor);
                AddLine(point - Vector3.forward * PinHalfSize, point + Vector3.forward * PinHalfSize, PinColor);
            }
            if (inspected < indices.Length) pinsTruncated = true;
        }

        private void AddTriangles(float[] vertices, int[] triangles, Vector3 position, Quaternion rotation,
            bool applyRigidPose, Color color, int budget, ref bool truncated)
        {
            if (vertices == null || vertices.Length % 3 != 0 || triangles == null || triangles.Length % 3 != 0)
            { ++invalid; return; }
            edges.Clear();
            int start = lines.Count;
            int inspected = Math.Min(triangles.Length / 3,
                Math.Min(Math.Max(256, budget * 4), MaxTriangleInspections - triangleInspections));
            for (int i = 0; i < inspected; ++i)
            {
                if (lines.Count - start >= budget) { truncated = true; return; }
                ++triangleInspections;
                int offset = i * 3;
                int ia = triangles[offset], ib = triangles[offset + 1], ic = triangles[offset + 2];
                Vector3 a, b, c;
                if (!TryPoint(vertices, ia, out a) || !TryPoint(vertices, ib, out b) || !TryPoint(vertices, ic, out c))
                { ++invalid; continue; }
                if (applyRigidPose)
                {
                    a = position + rotation * a; b = position + rotation * b; c = position + rotation * c;
                    if (!Finite(a) || !Finite(b) || !Finite(c)) { ++invalid; continue; }
                }
                if (!AddEdge(ia, ib, a, b, color, start, budget) ||
                    !AddEdge(ib, ic, b, c, color, start, budget) ||
                    !AddEdge(ic, ia, c, a, color, start, budget)) { truncated = true; return; }
            }
            if (inspected < triangles.Length / 3) truncated = true;
        }

        private bool AddEdge(int ia, int ib, Vector3 a, Vector3 b, Color color, int start, int budget)
        {
            if (ia == ib) return true;
            int low = Math.Min(ia, ib), high = Math.Max(ia, ib);
            ulong key = ((ulong)(uint)low << 32) | (uint)high;
            if (edges.Contains(key)) return true;
            if (lines.Count - start >= budget) return false;
            edges.Add(key); AddLine(a, b, color); return true;
        }

        private void AddColliders(C2NativeCollisionSnapshot snapshot)
        {
            if (snapshot == null || snapshot.Colliders == null) return;
            int start = lines.Count;
            // The exporter admits at most 256. Do not trust a malformed external
            // frame to keep this main-thread presentation pass bounded.
            int inspected = Math.Min(snapshot.Colliders.Length, 256);
            // Faces first: they come last in the list, and the line budget could run out before them.
            for (int n = 0; n < inspected * 2; ++n)
            {
                int i = n % inspected;
                C2NativeCollisionFrame frame = snapshot.Colliders[i];
                C2NativeCollisionGeometry shape = frame == null ? null : frame.Geometry;
                if ((shape != null && shape.DeformingMesh) != n < inspected) continue;
                if (shape == null) { ++invalid; continue; }
                // Her own finger shapes: the ones in use are drawn with the solver's shapes.
                if (shape.Provenance == C2NativeCollisionGeometry.OwnFingerProvenance) continue;
                // Unsupported raw native geometry is retained for inspection by
                // the exporter, but must not become a claimed physical outline.
                if (!shape.RigidDefinitionSupported) { ++unsupported; continue; }
                Vector3 position; Quaternion rotation;
                if (!TryPose(frame.RigidPose, out position, out rotation)) { ++invalid; continue; }
                int remaining = MaxColliderLines - (lines.Count - start);
                if (remaining <= 0) { collidersTruncated = true; return; }
                if (shape.Kind == "mesh")
                {
                    float[] meshVertices = shape.DeformingMesh ? frame.DeformingVertices : shape.RigidVertices;
                    if (meshVertices == null || shape.RigidVertices == null || meshVertices.Length != shape.RigidVertices.Length)
                    { ++invalid; continue; }
                    AddTriangles(meshVertices, shape.RigidTriangles, position, rotation,
                        true, ColliderColor, remaining, ref collidersTruncated);
                    if (collidersTruncated) return;
                }
                else if (shape.Kind == "box")
                {
                    if (shape.RigidVertices == null || shape.RigidVertices.Length != 24) { ++invalid; continue; }
                    Vector3[] corners = new Vector3[8]; bool valid = true;
                    for (int j = 0; j < corners.Length; ++j)
                    {
                        Vector3 corner;
                        if (!TryPoint(shape.RigidVertices, j, out corner)) { valid = false; break; }
                        corners[j] = position + rotation * corner;
                        if (!Finite(corners[j])) { valid = false; break; }
                    }
                    if (!valid) { ++invalid; continue; }
                    if (remaining < BoxEdges.Length / 2) { collidersTruncated = true; return; }
                    for (int j = 0; j < BoxEdges.Length; j += 2)
                        AddLine(corners[BoxEdges[j]], corners[BoxEdges[j + 1]], ColliderColor);
                }
                else if (shape.Kind == "sphere" || shape.Kind == "capsule")
                {
                    Vector3 center;
                    if (shape.RigidCenter == null || shape.RigidCenter.Length != 3 ||
                        !TryPoint(shape.RigidCenter, 0, out center) || !Finite(shape.RigidRadius) || shape.RigidRadius <= 0f)
                    { ++invalid; continue; }
                    center = position + rotation * center;
                    if (!Finite(center)) { ++invalid; continue; }
                    if (shape.Kind == "sphere")
                    {
                        if (remaining < CircleSteps * 3) { collidersTruncated = true; return; }
                        AddSphere(center, rotation, shape.RigidRadius);
                    }
                    else
                    {
                        Vector3 axis;
                        if (shape.RigidCapsuleAxis == null || shape.RigidCapsuleAxis.Length != 3 ||
                            !TryPoint(shape.RigidCapsuleAxis, 0, out axis) || axis.sqrMagnitude < 1e-12f ||
                            !Finite(axis.sqrMagnitude) || !Finite(shape.RigidHeight) ||
                            shape.RigidHeight < 2f * shape.RigidRadius)
                        { ++invalid; continue; }
                        axis = rotation * (axis / Mathf.Sqrt(axis.sqrMagnitude));
                        float half = shape.RigidHeight * 0.5f - shape.RigidRadius;
                        int needed = half == 0f ? CircleSteps * 3 : CircleSteps * 2 + HemisphereSteps * 4 + 4;
                        if (remaining < needed) { collidersTruncated = true; return; }
                        if (half == 0f) AddSphere(center, rotation, shape.RigidRadius);
                        else AddCapsule(center, axis, half, shape.RigidRadius);
                    }
                }
                else ++unsupported;
            }
            if (inspected < snapshot.Colliders.Length) collidersTruncated = true;
        }

        // What the solver itself collides with (magenta): other characters' body capsules and
        // spheres, prop bounds; mouths in red (seal circle and the way into the mouth).
        private void AddSolverShapes(C2DeformationDebugFrame frame)
        {
            int start = lines.Count; Color keep = ColliderColor; int cs = CircleSteps, hs = HemisphereSteps;
            CircleSteps = 12; HemisphereSteps = 6; ColliderColor = SolverColor;
            try
            {
                float[] c = frame.SolverCapsules;
                for (int i = 0; c != null && i < frame.SolverCapsuleCount && (i + 1) * 7 <= c.Length; ++i)
                {
                    if (lines.Count - start + 60 > MaxSolverLines) { collidersTruncated = true; return; }
                    int b = i * 7; Vector3 a = new Vector3(c[b], c[b + 1], c[b + 2]), e = new Vector3(c[b + 3], c[b + 4], c[b + 5]); float r = c[b + 6];
                    if (!Finite(a) || !Finite(e) || !(r > 0f)) { ++invalid; continue; }
                    Vector3 d = e - a; float len = d.magnitude;
                    if (len < 1e-5f) AddSphere(a, Quaternion.identity, r);
                    else
                    {
                        float[] ends = frame.SolverCapsuleEnds, w = frame.SolverCapsuleWide; float end = ends != null && i < ends.Length ? ends[i] : r;
                        // A flat one: its two edges, and lines across.
                        if (w == null || i * 5 + 4 >= w.Length || w[i * 5 + 3] == 0f) { AddCapsule((a + e) * .5f, d / len, len * .5f, r, end); continue; }
                        Vector3 side = new Vector3(w[i * 5], w[i * 5 + 1], w[i * 5 + 2]), face = Vector3.Cross(d / len, side).normalized;
                        for (int t = -1; t <= 1; t += 2)
                        {
                            Vector3 a1 = a + side * w[i * 5 + 3] * t, e1 = e + side * w[i * 5 + 4] * t, d1 = e1 - a1; AddCapsule((a1 + e1) * .5f, d1.normalized, d1.magnitude * .5f, r, end);
                            AddLine(a - side * w[i * 5 + 3] + face * r * t, a + side * w[i * 5 + 3] + face * r * t, ColliderColor); AddLine(e - side * w[i * 5 + 4] + face * end * t, e + side * w[i * 5 + 4] + face * end * t, ColliderColor);
                        }
                    }
                }
                float[] s = frame.SolverSpheres;
                for (int i = 0; s != null && i < frame.SolverSphereCount && (i + 1) * 4 <= s.Length; ++i)
                {
                    if (lines.Count - start + 40 > MaxSolverLines) { collidersTruncated = true; return; }
                    int b = i * 4; if (!(s[b + 3] > 0f)) { ++invalid; continue; }
                    AddSphere(new Vector3(s[b], s[b + 1], s[b + 2]), Quaternion.identity, s[b + 3]);
                }
                float[] bb = frame.SolverBounds;
                for (int i = 0; bb != null && i < frame.SolverBoundsCount && (i + 1) * 6 <= bb.Length; ++i)
                {
                    // A finger with its real mesh: that is drawn (AddFingers), its box would only hide it.
                    if (frame.SolverBoundsFinger != null && frame.SolverBoundsFinger[i]) continue;
                    int b = i * 6; Vector3 lo = new Vector3(bb[b], bb[b + 1], bb[b + 2]), hi = new Vector3(bb[b + 3], bb[b + 4], bb[b + 5]);
                    Vector3[] k = new Vector3[8];
                    for (int j = 0; j < 8; ++j) k[j] = new Vector3((j & 1) == 0 ? lo.x : hi.x, (j & 2) == 0 ? lo.y : hi.y, (j & 4) == 0 ? lo.z : hi.z);
                    int[] E = { 0,1, 2,3, 4,5, 6,7, 0,2, 1,3, 4,6, 5,7, 0,4, 1,5, 2,6, 3,7 };
                    for (int j = 0; j < E.Length; j += 2) AddLine(k[E[j]], k[E[j + 1]], SolverColor);
                }
                float[] m = frame.SolverMouths; ColliderColor = MouthColor; CircleSteps = 24;
                for (int i = 0; m != null && i < frame.SolverMouthCount && (i + 1) * 7 <= m.Length; ++i)
                {
                    int b = i * 7; Vector3 lips = new Vector3(m[b], m[b + 1], m[b + 2]), cav = new Vector3(m[b + 3], m[b + 4], m[b + 5]);
                    Vector3 ax = cav - lips; if (!(ax.sqrMagnitude > 1e-10f) || !Finite(lips)) { ++invalid; continue; }
                    ax.Normalize();
                    Vector3 helper = Mathf.Abs(Vector3.Dot(ax, Vector3.up)) < 0.9f ? Vector3.up : Vector3.right;
                    Vector3 u = Vector3.Cross(ax, helper).normalized, v = Vector3.Cross(ax, u).normalized;
                    AddCircle(lips, u, v, m[b + 6] * C2FastSoftSolver.MouthSeal);
                    AddLine(lips, cav, MouthColor);
                }
            }
            finally { ColliderColor = keep; CircleSteps = cs; HemisphereSteps = hs; }
        }

        // Detailed fingers (green): the edges of each finger segment's own mesh, where the skin
        // was fitted to it this step.
        private void AddFingers(C2DeformationDebugFrame frame)
        {
            if (frame.FingerSegments == null || frame.FingerPoses == null) return;
            int start = lines.Count;
            for (int k = 0; k < frame.FingerCount && k < frame.FingerSegments.Length && (k + 1) * 12 <= frame.FingerPoses.Length; ++k)
            {
                C2FingerMesh.Segment s = frame.FingerSegments[k] as C2FingerMesh.Segment;
                if (s == null || s.Edges == null || s.Local == null) continue;
                float[] q = frame.FingerPoses; int at = k * 12; float[] v = s.Local; int[] e = s.Edges;
                for (int i = 0; i + 1 < e.Length; i += 2)
                {
                    if (lines.Count - start >= MaxFingerLines) { collidersTruncated = true; return; }
                    int a = e[i] * 3, b = e[i + 1] * 3;
                    AddLine(new Vector3(q[at] * v[a] + q[at + 1] * v[a + 1] + q[at + 2] * v[a + 2] + q[at + 9], q[at + 3] * v[a] + q[at + 4] * v[a + 1] + q[at + 5] * v[a + 2] + q[at + 10], q[at + 6] * v[a] + q[at + 7] * v[a + 1] + q[at + 8] * v[a + 2] + q[at + 11]),
                        new Vector3(q[at] * v[b] + q[at + 1] * v[b + 1] + q[at + 2] * v[b + 2] + q[at + 9], q[at + 3] * v[b] + q[at + 4] * v[b + 1] + q[at + 5] * v[b + 2] + q[at + 10], q[at + 6] * v[b] + q[at + 7] * v[b + 1] + q[at + 8] * v[b + 2] + q[at + 11]), FingerColor);
                }
            }
        }

        private void AddSphere(Vector3 center, Quaternion rotation, float radius)
        {
            Vector3 x = rotation * Vector3.right, y = rotation * Vector3.up, z = rotation * Vector3.forward;
            AddCircle(center, x, y, radius); AddCircle(center, x, z, radius); AddCircle(center, y, z, radius);
        }

        private void AddCapsule(Vector3 center, Vector3 axis, float half, float radius) { AddCapsule(center, axis, half, radius, radius); }
        // radius at the bottom (against the axis), end at the top.
        private void AddCapsule(Vector3 center, Vector3 axis, float half, float radius, float end)
        {
            Vector3 helper = Mathf.Abs(Vector3.Dot(axis, Vector3.up)) < 0.9f ? Vector3.up : Vector3.right;
            Vector3 u = Vector3.Cross(axis, helper).normalized, v = Vector3.Cross(axis, u).normalized;
            Vector3 top = center + axis * half, bottom = center - axis * half;
            AddCircle(top, u, v, end); AddCircle(bottom, u, v, radius);
            AddLine(top + u * end, bottom + u * radius, ColliderColor);
            AddLine(top - u * end, bottom - u * radius, ColliderColor);
            AddLine(top + v * end, bottom + v * radius, ColliderColor);
            AddLine(top - v * end, bottom - v * radius, ColliderColor);
            AddHemisphere(top, u, axis, end); AddHemisphere(top, v, axis, end);
            AddHemisphere(bottom, u, -axis, radius); AddHemisphere(bottom, v, -axis, radius);
        }

        private void AddCircle(Vector3 center, Vector3 u, Vector3 v, float radius)
        {
            Vector3 previous = center + u * radius;
            for (int i = 1; i <= CircleSteps; ++i)
            {
                float angle = 2f * Mathf.PI * i / CircleSteps;
                Vector3 next = center + (u * Mathf.Cos(angle) + v * Mathf.Sin(angle)) * radius;
                AddLine(previous, next, ColliderColor); previous = next;
            }
        }

        private void AddHemisphere(Vector3 center, Vector3 radial, Vector3 outward, float radius)
        {
            Vector3 previous = center + radial * radius;
            for (int i = 1; i <= HemisphereSteps; ++i)
            {
                float angle = Mathf.PI * i / HemisphereSteps;
                Vector3 next = center + (radial * Mathf.Cos(angle) + outward * Mathf.Sin(angle)) * radius;
                AddLine(previous, next, ColliderColor); previous = next;
            }
        }

        private void AddLine(Vector3 a, Vector3 b, Color color)
        {
            if (!Finite(a) || !Finite(b)) { ++invalid; return; }
            lines.Add(new Line(a, b, color));
        }

        private void BuildSummary(C2DeformationDebugFrame frame)
        {
            StringBuilder text = new StringBuilder();
            text.Append(frame.Simulated ? "SIMULATED (cyan)" : "UNSIMULATED (amber)");
            text.Append("; sequence ").Append(frame.Sequence);
            text.Append("; simulation ").Append(frame.SimulationSeconds.ToString("0.000", CultureInfo.InvariantCulture));
            text.Append("s; lag ").Append(frame.LagSeconds.ToString("0.000", CultureInfo.InvariantCulture)).Append("s");
            text.Append("\nOverlay lines: mesh ").Append(meshLines).Append("; pins ").Append(pinLines);
            text.Append("; colliders ").Append(colliderLines).Append("; solver shapes ").Append(solverLines);
            if (frame.SolverCapsuleCount + frame.SolverSphereCount + frame.SolverMouthCount + frame.SolverBoundsCount + frame.SolverTriangleCount + frame.SolverPeerVertices > 0)
                text.Append("\nSolver contact (magenta): ").Append(frame.SolverCapsuleCount).Append(" body capsules, ").Append(frame.SolverSphereCount)
                    .Append(" spheres, ").Append(frame.SolverBoundsCount).Append(" props, ").Append(frame.SolverMouthCount).Append(" mouths (red), ")
                    .Append(frame.SolverTriangleCount).Append(" face/skin triangles and ").Append(frame.SolverPeerVertices).Append(" peer skin vertices (not drawn)");
            if (frame.FingerCount > 0) text.Append("\nDetailed fingers (green): ").Append(frame.FingerCount).Append(" finger segments of real mesh; the skin is fitted to them");
            text.Append("; skipped invalid ").Append(invalid).Append("; unsupported shapes ").Append(unsupported);
            if (meshTruncated || pinsTruncated || collidersTruncated)
            {
                text.Append("\nOverlay truncated (line/inspection limit):");
                if (meshTruncated) text.Append(" mesh (8000 lines)");
                if (pinsTruncated) text.Append(" pins (1200 lines)");
                if (collidersTruncated) text.Append(" colliders (2800 lines)");
                text.Append("; maximum 12000 lines; omitted geometry is not shown");
            }
            if (collidersVisible)
            {
                C2NativeCollisionSnapshot snapshot = frame.Collisions;
                text.Append("\nCollision snapshot: ");
                if (snapshot == null) text.Append("unavailable");
                else text.Append(snapshot.Status);
            }
            if (!String.IsNullOrEmpty(frame.Status)) text.Append("\n").Append(frame.Status);
            summary = text.ToString();
        }

        private void OnRenderObject()
        {
            if (!OnMainThread || disposed || lines.Count == 0) return;
            Camera current = Camera.current;
            Camera target = RenderCamera != null ? RenderCamera : Camera.main;
            if (current == null || target == null || current != target) return;
            if (!EnsureMaterial()) return;
            bool hide = HideBehind; Vector3 eye = current.transform.position;
            material.SetInt("_ZTest", hide ? 4 : 8); // LessEqual, or Always: visible through the scene
            if (!material.SetPass(0)) { renderIssue = "\nOverlay shader pass unavailable"; return; }
            renderIssue = "";
            GL.PushMatrix();
            try
            {
                // Vertices already are world-space. Do not apply the overlay
                // GameObject matrix or a second copy of collision ShapeAffine.
                GL.MultMatrix(Matrix4x4.identity);
                GL.Begin(GL.LINES);
                try
                {
                    for (int i = 0; i < lines.Count; ++i)
                    {
                        Line line = lines[i];
                        GL.Color(line.Color);
                        if (!hide) { GL.Vertex(line.A); GL.Vertex(line.B); continue; }
                        float by = line.Surface ? NearerSurface : Nearer;
                        GL.Vertex(Toward(line.A, eye, by)); GL.Vertex(Toward(line.B, eye, by));
                    }
                }
                finally { GL.End(); }
            }
            finally { GL.PopMatrix(); }
        }

        private static Vector3 Toward(Vector3 p, Vector3 eye, float by)
        {
            Vector3 d = eye - p; float far = d.magnitude;
            return far > 1e-4f ? p + d * Mathf.Min(.5f, by / far) : p;
        }

        private bool EnsureMaterial()
        {
            if (material != null) return true;
            Shader shader = Shader.Find("Hidden/Internal-Colored");
            if (shader == null) { renderIssue = "\nOverlay shader Hidden/Internal-Colored unavailable"; return false; }
            material = new Material(shader);
            material.hideFlags = HideFlags.HideAndDontSave;
            material.SetInt("_SrcBlend", 5);  // SrcAlpha
            material.SetInt("_DstBlend", 10); // OneMinusSrcAlpha
            material.SetInt("_Cull", 0);
            material.SetInt("_ZWrite", 0);
            return true;
        }

        private static bool TryPoint(float[] values, int index, out Vector3 point)
        {
            point = Vector3.zero;
            if (values == null || index < 0 || index >= values.Length / 3) return false;
            int offset = index * 3;
            point = new Vector3(values[offset], values[offset + 1], values[offset + 2]);
            return Finite(point);
        }

        private static bool TryPose(float[] values, out Vector3 position, out Quaternion rotation)
        {
            position = Vector3.zero; rotation = Quaternion.identity;
            if (values == null || values.Length != 7) return false;
            for (int i = 0; i < values.Length; ++i) if (!Finite(values[i])) return false;
            double length = Math.Sqrt((double)values[3]*values[3] + (double)values[4]*values[4] +
                (double)values[5]*values[5] + (double)values[6]*values[6]);
            if (Double.IsNaN(length) || Double.IsInfinity(length) || length < 1e-12) return false;
            position = new Vector3(values[0], values[1], values[2]);
            rotation = new Quaternion((float)(values[3]/length), (float)(values[4]/length),
                (float)(values[5]/length), (float)(values[6]/length));
            return true;
        }

        private static bool Finite(float value) { return !Single.IsNaN(value) && !Single.IsInfinity(value); }
        private static bool Finite(Vector3 value) { return Finite(value.x) && Finite(value.y) && Finite(value.z); }
        private void OnDisable() { Clear(); }
        private void OnDestroy() { Dispose(); }
        public void Dispose()
        {
            if (!OnMainThread || disposed) return;
            Clear(); disposed = true; RenderCamera = null;
            if (material != null) { Destroy(material); material = null; }
            summary = "Deformation overlay: disposed";
        }
    }
}
