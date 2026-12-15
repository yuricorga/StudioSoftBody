using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Rendering;

namespace StudioSoftBody
{
    // The paint brush: finds the spot under the mouse, changes the map there and colours the breast
    // skin by it. Edits numbers only: no mesh, bone, collider or pose of the character. The colour is
    // a second skin of its own, on the character's bones, a hair above the real one.
    public sealed class C2MaterialBrush : MonoBehaviour
    {
        sealed class Maps { internal float[] Elastic, Damping; } // a character's own maps (null: the shared one is used), or the shared ones
        sealed class Change { internal SBCharacter Own; internal Maps Before, After; }
        const int MostChanges = 60; const float Lift = .00025f;
        static readonly Color Low = new Color(.10f, .38f, 1f), Middle = new Color(.80f, .84f, .86f), High = new Color(1f, .16f, .10f);

        internal bool Elastic = true, Mirror = true, Deep = true, ThroughClothes;
        internal C2PaintTool Tool = C2PaintTool.Softer;
        internal float Radius = .04f, Strength = .4f, Value = 1f;
        internal string Status = "Paint is off.";

        SBCharacter own; C2PaintSurface surface; readonly List<Change> changes = new List<Change>(); int done; // changes[done..]: undone
        bool active, hasHit, stroke; int decided = -1; Maps before;
        Camera view; Vector3 hit, normal, hitNative, normalNative, lastMouse; int hitSide; float hitValue; readonly int[] hitRow = new int[3]; Vector3 hitShare;
        float[] nodes, cover, map; GameObject skinObject; Mesh skinMesh; Material skinMaterial, lineMaterial; C2PaintSurface skinOf;
        Vector3[] lifted; Color32[] colours; float[] shownMap; bool shownElastic;
        readonly List<RaycastResult> under = new List<RaycastResult>();

        // The left button belongs to the brush from a press on the breast until it is let go. A press
        // beside the breast, and the other buttons, stay the camera's.
        internal bool Holds { get { Decide(); return active && stroke; } }
        // Keys, set in the mod settings ("Paint keys"). A left key also takes its right twin.
        internal static KeyCode SizeKey = KeyCode.LeftControl, StrengthKey = KeyCode.LeftShift, SwapKey = KeyCode.LeftAlt;
        internal static BepInEx.Configuration.KeyboardShortcut UndoKeys = new BepInEx.Configuration.KeyboardShortcut(KeyCode.Z, KeyCode.LeftControl),
            RedoKeys = new BepInEx.Configuration.KeyboardShortcut(KeyCode.Y, KeyCode.LeftControl);
        static KeyCode Twin(KeyCode k)
        {
            switch (k)
            {
                case KeyCode.LeftControl: return KeyCode.RightControl; case KeyCode.RightControl: return KeyCode.LeftControl;
                case KeyCode.LeftShift: return KeyCode.RightShift; case KeyCode.RightShift: return KeyCode.LeftShift;
                case KeyCode.LeftAlt: return KeyCode.RightAlt; case KeyCode.RightAlt: return KeyCode.LeftAlt;
                case KeyCode.LeftCommand: return KeyCode.RightCommand; case KeyCode.RightCommand: return KeyCode.LeftCommand;
                default: return k;
            }
        }
        internal static bool Held(KeyCode k) { return k != KeyCode.None && (Input.GetKey(k) || Input.GetKey(Twin(k))); }
        static bool Pressed(BepInEx.Configuration.KeyboardShortcut s)
        {
            if (s.MainKey == KeyCode.None || !Input.GetKeyDown(s.MainKey)) return false;
            foreach (KeyCode m in s.Modifiers) if (!Held(m)) return false;
            return true;
        }
        internal static string Name(KeyCode k)
        {
            switch (k)
            {
                case KeyCode.LeftControl: case KeyCode.RightControl: return "Ctrl";
                case KeyCode.LeftShift: case KeyCode.RightShift: return "Shift";
                case KeyCode.LeftAlt: case KeyCode.RightAlt: return "Alt";
                case KeyCode.None: return "(none)";
                default: return k.ToString();
            }
        }
        internal static string Name(BepInEx.Configuration.KeyboardShortcut s)
        {
            if (s.MainKey == KeyCode.None) return "(none)";
            string t = ""; foreach (KeyCode m in s.Modifiers) t += Name(m) + "+"; return t + Name(s.MainKey);
        }
        static bool Ctrl { get { return Held(SizeKey); } }
        static bool Shift { get { return Held(StrengthKey); } }
        internal static bool WheelKeys { get { return Ctrl || Shift; } }
        void Decide()
        {
            if (decided == Time.frameCount) return; decided = Time.frameCount;
            if (!active || !Input.GetMouseButton(0)) { if (stroke) EndStroke(); return; }
            if (stroke || !Input.GetMouseButtonDown(0) || Input.GetMouseButton(1) || Input.GetMouseButton(2) || blocked || OverInterface() || GUIUtility.hotControl != 0) return;
            if (!Find(Input.mousePosition)) return;
            stroke = true; before = Now(own); lastMouse = Input.mousePosition;
        }
        bool blocked; // the mouse was over the panel

        internal void Tick(C2SkinContact contact, bool on, bool overPanel, bool typing, SBCharacter character)
        {
            blocked = overPanel;
            if (!ReferenceEquals(own, character)) { if (stroke) EndStroke(); own = character; }
            if (active != on) { if (stroke) EndStroke(); active = on; }
            hasHit = false;
            if (!on || contact == null || !C2MaterialProfile.Ready) { surface = null; Hide(); Status = on ? "Waiting for the simulation." : "Paint is off."; return; }
            view = Camera.main;
            if (Studio.Studio.IsInstance() && Studio.Studio.Instance.cameraCtrl != null) { Camera c = Studio.Studio.Instance.cameraCtrl.GetComponent<Camera>(); if (c != null) view = c; }
            surface = contact.PaintSurface(surface, stroke || Input.GetMouseButton(0));
            if (surface == null || view == null) { Hide(); Status = "Waiting for the breast skin."; return; }
            if (!typing) Keys();
            Decide();
            if (stroke || !blocked && !OverInterface()) hasHit = Find(Input.mousePosition);
            if (stroke && surface.Body != null) Stroke();
            map = Current(); if (map == null || map.Length != surface.Map.Count) { hasHit = false; Hide(); Status = "The painted map does not fit this volume."; return; }
            if (hasHit) hitValue = ValueAt(hitRow[0]) * hitShare.x + ValueAt(hitRow[1]) * hitShare.y + ValueAt(hitRow[2]) * hitShare.z;
            Show();
            Status = stroke ? "Painting" + (own != null ? " this character." : " the shared map.") : hasHit ? "Hold the left button to paint." : "Point at the breast.";
        }
        void Keys()
        {
            // Redo first: its keys may be Undo's with one more modifier.
            if (Pressed(RedoKeys)) Redo(); else if (Pressed(UndoKeys)) Undo();
            float wheel = blocked ? 0f : Input.GetAxis("Mouse ScrollWheel"); if (wheel == 0f) return;
            if (Ctrl) Radius = Mathf.Clamp(Radius * (wheel > 0f ? 1.12f : 1f / 1.12f), .01f, .15f); else if (Shift) Strength = Mathf.Clamp(Strength + (wheel > 0f ? .05f : -.05f), .05f, 1f);
        }
        // The swap key (Alt) turns Softer and Firmer round while it is held.
        C2PaintTool Using
        {
            get
            {
                if (!Held(SwapKey)) return Tool;
                return Tool == C2PaintTool.Softer ? C2PaintTool.Firmer : Tool == C2PaintTool.Firmer ? C2PaintTool.Softer : Tool;
            }
        }

        // Studio's handles also count as "over a game object": only its windows and buttons keep the brush away.
        bool OverInterface()
        {
            EventSystem events = EventSystem.current; if (events == null || !events.IsPointerOverGameObject()) return false;
            under.Clear(); events.RaycastAll(new PointerEventData(events) { position = Input.mousePosition }, under);
            foreach (RaycastResult r in under) if (r.module is UnityEngine.UI.GraphicRaycaster) return true;
            return false;
        }

        bool Find(Vector3 mouse)
        {
            if (view == null || surface == null) return false;
            Ray ray = view.ScreenPointToRay(mouse); Vector3 o = ray.origin, d = ray.direction; Vector3[] p = surface.World; int[] t = surface.Triangles; float nearest = float.PositiveInfinity; int face = -1;
            for (int i = 0; i < t.Length; i += 3)
            {
                Vector3 a = p[t[i]], b = p[t[i + 1]], c = p[t[i + 2]];
                float ex = b.x - a.x, ey = b.y - a.y, ez = b.z - a.z, fx = c.x - a.x, fy = c.y - a.y, fz = c.z - a.z;
                float px = d.y * fz - d.z * fy, py = d.z * fx - d.x * fz, pz = d.x * fy - d.y * fx, det = ex * px + ey * py + ez * pz;
                if (det < 1e-12f) continue; // seen from behind
                float gx = o.x - a.x, gy = o.y - a.y, gz = o.z - a.z, u = gx * px + gy * py + gz * pz; if (u < 0f || u > det) continue;
                float qx = gy * ez - gz * ey, qy = gz * ex - gx * ez, qz = gx * ey - gy * ex, v = d.x * qx + d.y * qy + d.z * qz; if (v < 0f || u + v > det) continue;
                float far = (fx * qx + fy * qy + fz * qz) / det; if (far < 0f || far >= nearest) continue;
                nearest = far; face = i; hitShare = new Vector3(1f - (u + v) / det, u / det, v / det);
            }
            if (face < 0) return false;
            for (int k = 0; k < 3; ++k) hitRow[k] = t[face + k];
            Vector3[] n = surface.Native; hit = ray.GetPoint(nearest);
            normal = Vector3.Cross(p[hitRow[1]] - p[hitRow[0]], p[hitRow[2]] - p[hitRow[0]]).normalized;
            hitNative = n[hitRow[0]] * hitShare.x + n[hitRow[1]] * hitShare.y + n[hitRow[2]] * hitShare.z;
            normalNative = Vector3.Cross(n[hitRow[1]] - n[hitRow[0]], n[hitRow[2]] - n[hitRow[0]]).normalized;
            hitSide = surface.Map.Side[surface.Nodes[hitRow[0] * 3]]; return true;
        }

        void Stroke()
        {
            C2PaintMap points = surface.Map; float[] work = Current(); if (work == null || work.Length != points.Count) return;
            if (nodes == null || nodes.Length != points.Count * 3) { nodes = new float[points.Count * 3]; cover = new float[points.Count]; }
            if (!points.Place(surface.Body, nodes)) return;
            // A fast stroke covers everything the mouse passed since the last frame.
            Vector3 from = lastMouse, to = Input.mousePosition; lastMouse = to; int steps = 1;
            if (hasHit)
            {
                float across = (view.WorldToScreenPoint(hit + view.transform.right * Radius) - view.WorldToScreenPoint(hit)).magnitude;
                steps = Mathf.Clamp(Mathf.CeilToInt((to - from).magnitude / Mathf.Max(4f, across * .5f)), 1, 6);
            }
            float[] next = (float[])work.Clone(); bool changed = false; float power = Strength * 6f * Mathf.Min(Time.unscaledDeltaTime, .05f) / steps;
            for (int i = 1; i <= steps; ++i)
            {
                if (!Find(Vector3.Lerp(from, to, i / (float)steps))) continue;
                if (!points.Cover(nodes, hitNative.x, hitNative.y, hitNative.z, normalNative.x, normalNative.y, normalNative.z, Radius, hitSide, Deep, Mirror, cover)) continue;
                changed |= points.Apply(Using, next, cover, power, Value, Elastic);
            }
            hasHit = Find(to);
            if (!changed) return;
            if (own != null) own.SetMap(Elastic, next); else C2MaterialProfile.Replace(Elastic, next);
        }
        void EndStroke() { stroke = false; Maps was = before; before = null; if (was != null) Remember(was); }

        // The map the colours and the brush are about: the character's own, else the shared one.
        float[] shared; long sharedMutation = -1; bool sharedElastic;
        float[] Current()
        {
            float[] mine = own == null ? null : own.Map(Elastic); if (mine != null) return mine;
            long now = C2MaterialProfile.Mutation;
            if (shared == null || now != sharedMutation || sharedElastic != Elastic) { shared = C2MaterialProfile.CopyWeights(Elastic); sharedMutation = now; sharedElastic = Elastic; }
            return shared;
        }
        static Maps Now(SBCharacter who)
        {
            return who != null ? new Maps { Elastic = who.Map(true), Damping = who.Map(false) } : new Maps { Elastic = C2MaterialProfile.CopyWeights(true), Damping = C2MaterialProfile.CopyWeights(false) };
        }
        static void Set(SBCharacter who, Maps maps)
        {
            if (who != null) { who.SetMap(true, maps.Elastic); who.SetMap(false, maps.Damping); return; }
            C2MaterialProfile.Replace(true, (float[])maps.Elastic.Clone()); C2MaterialProfile.Replace(false, (float[])maps.Damping.Clone());
        }
        static bool Same(float[] a, float[] b)
        {
            if (ReferenceEquals(a, b)) return true; if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; ++i) if (a[i] != b[i]) return false;
            return true;
        }
        void Remember(Maps was)
        {
            Maps now = Now(own); if (Same(was.Elastic, now.Elastic) && Same(was.Damping, now.Damping)) return;
            if (done < changes.Count) changes.RemoveRange(done, changes.Count - done);
            changes.Add(new Change { Own = own, Before = was, After = now }); if (changes.Count > MostChanges) changes.RemoveAt(0); done = changes.Count;
        }
        // Only what was last done to the map now shown.
        internal bool CanUndo { get { return !stroke && done > 0 && ReferenceEquals(changes[done - 1].Own, own); } }
        internal bool CanRedo { get { return !stroke && done < changes.Count && ReferenceEquals(changes[done].Own, own); } }
        internal void Undo() { if (CanUndo) { Change c = changes[--done]; Set(c.Own, c.Before); } }
        internal void Redo() { if (CanRedo) { Change c = changes[done++]; Set(c.Own, c.After); } }
        internal void Forget() { changes.Clear(); done = 0; before = null; stroke = false; }

        // Whole maps at once (presets, files, the shared map again); each can be undone.
        internal void Lay(float[] elastic, float[] damping)
        {
            int count = C2MaterialProfile.NodeCount; if (!C2MaterialProfile.Ready) return; if (stroke) EndStroke();
            Maps was = Now(own); Set(own, new Maps { Elastic = elastic != null && elastic.Length == count ? elastic : was.Elastic, Damping = damping != null && damping.Length == count ? damping : was.Damping }); Remember(was);
        }
        internal void Preset(C2PaintPreset preset) { if (surface != null) Lay(surface.Map.Preset(preset), null); }
        internal void Fill(float value)
        {
            value = Mathf.Clamp(value, C2PaintMap.Least(Elastic), C2PaintMap.Most(Elastic));
            float[] m = new float[C2MaterialProfile.NodeCount]; for (int i = 0; i < m.Length; ++i) m[i] = value; Lay(Elastic ? m : null, Elastic ? null : m);
        }
        internal void Shipped() { Lay(C2MaterialProfile.Shipped(true), C2MaterialProfile.Shipped(false)); }
        internal void UseShared() { if (own == null) return; if (stroke) EndStroke(); Maps was = Now(own); own.SetMap(true, null); own.SetMap(false, null); Remember(was); }

        float ValueAt(int row) { float v = 0f; for (int k = row * 3; k < row * 3 + 3; ++k) v += surface.Shares[k] * map[surface.Nodes[k]]; return v; }
        internal static Color Colour(float value, bool elastic)
        {
            float plain = elastic ? 1f : .5f, most = C2PaintMap.Most(elastic), least = C2PaintMap.Least(elastic);
            float t = Mathf.Clamp01(value < plain ? (plain - value) / (plain - least) : (value - plain) / (most - plain));
            Color c = Color.Lerp(Middle, value < plain ? Low : High, Mathf.Sqrt(t)); c.a = Mathf.Lerp(.30f, .72f, t); return c;
        }

        void Show()
        {
            if (!ReferenceEquals(skinOf, surface) || skinObject == null) MakeSkin();
            if (skinObject == null) return;
            int count = surface.Rows.Length;
            for (int i = 0; i < count; ++i) lifted[i] = surface.Local[i] + surface.Normals[i] * Lift;
            skinMesh.vertices = lifted;
            if (!ReferenceEquals(shownMap, map) || shownElastic != Elastic)
            {
                for (int i = 0; i < count; ++i) { Color c = Colour(ValueAt(i), Elastic); c.a *= surface.Edge[i]; colours[i] = c; }
                skinMesh.colors32 = colours; shownMap = map; shownElastic = Elastic;
            }
            skinMaterial.SetInt("_ZTest", (int)(ThroughClothes ? CompareFunction.Always : CompareFunction.LessEqual));
            if (!skinObject.activeSelf) skinObject.SetActive(true);
        }
        void MakeSkin()
        {
            Drop(); Shader shader = Shader.Find("Hidden/Internal-Colored"); if (shader == null || surface.Skin == null) return;
            skinMaterial = new Material(shader) { hideFlags = HideFlags.HideAndDontSave, renderQueue = 2990 };
            skinMaterial.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha); skinMaterial.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha); skinMaterial.SetInt("_Cull", (int)CullMode.Back); skinMaterial.SetInt("_ZWrite", 0); skinMaterial.SetFloat("_ZBias", -1f);
            int count = surface.Rows.Length; lifted = new Vector3[count]; colours = new Color32[count];
            skinMesh = new Mesh { name = "Soft body paint", hideFlags = HideFlags.HideAndDontSave }; skinMesh.MarkDynamic();
            skinMesh.vertices = surface.Local; skinMesh.triangles = surface.Triangles; skinMesh.boneWeights = surface.Weights; skinMesh.bindposes = surface.Bind;
            skinObject = new GameObject("Soft body paint") { hideFlags = HideFlags.HideAndDontSave, layer = surface.Skin.gameObject.layer };
            SkinnedMeshRenderer r = skinObject.AddComponent<SkinnedMeshRenderer>(); r.sharedMesh = skinMesh; r.bones = surface.Bones; r.sharedMaterial = skinMaterial; r.quality = surface.Skin.quality;
            r.updateWhenOffscreen = true; r.shadowCastingMode = ShadowCastingMode.Off; r.receiveShadows = false; r.lightProbeUsage = LightProbeUsage.Off;
            skinOf = surface; shownMap = null;
        }
        void Hide() { if (!active) Drop(); else if (skinObject != null && skinObject.activeSelf) skinObject.SetActive(false); }
        void Drop()
        {
            if (skinObject != null) Destroy(skinObject); if (skinMesh != null) Destroy(skinMesh); if (skinMaterial != null) Destroy(skinMaterial);
            skinObject = null; skinMesh = null; skinMaterial = null; skinOf = null; shownMap = null;
        }

        // The brush's outline.
        void OnRenderObject()
        {
            if (!active || !hasHit || view == null || Camera.current != view) return;
            if (lineMaterial == null)
            {
                Shader shader = Shader.Find("Hidden/Internal-Colored"); if (shader == null) return;
                lineMaterial = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
                lineMaterial.SetInt("_SrcBlend", 5); lineMaterial.SetInt("_DstBlend", 10); lineMaterial.SetInt("_Cull", 0); lineMaterial.SetInt("_ZWrite", 0); lineMaterial.SetInt("_ZTest", 8);
            }
            if (!lineMaterial.SetPass(0)) return;
            Vector3 x = Vector3.Cross(normal, Mathf.Abs(normal.y) < .9f ? Vector3.up : Vector3.right).normalized, y = Vector3.Cross(normal, x);
            GL.PushMatrix(); GL.MultMatrix(Matrix4x4.identity); GL.Begin(GL.LINES);
            for (int ring = 0; ring < 2; ++ring)
            {
                float r = ring == 0 ? Radius : Radius * .5f; GL.Color(new Color(1f, 1f, 1f, ring == 0 ? .95f : .35f)); Vector3 last = hit + x * r;
                for (int i = 1; i <= 48; ++i) { float a = i * Mathf.PI * 2f / 48f; Vector3 next = hit + (x * Mathf.Cos(a) + y * Mathf.Sin(a)) * r; GL.Vertex(last); GL.Vertex(next); last = next; }
            }
            GL.End(); GL.PopMatrix();
        }
        // The value under the brush, beside it.
        void OnGUI()
        {
            if (!active || !hasHit || SBStyle.Skin == null || Event.current.type != EventType.Repaint) return;
            Rect r = new Rect(Input.mousePosition.x + 18f, Screen.height - Input.mousePosition.y + 12f, 62f, 20f);
            SBStyle.Fill(r, new Color(SBStyle.Window.r, SBStyle.Window.g, SBStyle.Window.b, .85f), 4);
            Color c = Colour(hitValue, Elastic); c.a = 1f; SBStyle.Fill(new Rect(r.x + 5f, r.y + 5f, 10f, 10f), c, 5);
            SBStyle.Write(new Rect(r.x + 20f, r.y, 40f, r.height), hitValue.ToString("F2", CultureInfo.InvariantCulture) + (Elastic ? "x" : ""), SBStyle.Small, SBStyle.Text);
        }
        void OnDestroy() { Drop(); if (lineMaterial != null) Destroy(lineMaterial); }
    }
}
