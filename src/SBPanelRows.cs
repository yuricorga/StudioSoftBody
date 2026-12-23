using System;
using System.Globalization;
using Studio;
using UnityEngine;

namespace StudioSoftBody
{
    // The panel's building blocks: one row per setting, and the buttons and cards around them.
    internal sealed partial class SBPanel
    {
        // How a setting is shown: its name, help, decimals, unit, and shown value per stored value.
        sealed class Row
        {
            internal readonly string Title, Help, Unit; internal readonly int Decimals; internal readonly float Scale;
            internal Row(string title, string help, int decimals, string unit, float scale) { Title = title; Help = help; Decimals = decimals; Unit = unit; Scale = scale; }
        }
        static readonly Row[] Rows = MakeRows();
        static Row[] MakeRows()
        {
            Row[] rows = new Row[(int)SB.Count];
            rows[(int)SB.Elasticity] = new Row("Elasticity", "How firm the skin is. Low: soft, deep dents that recover slowly. High: firm skin that springs back quickly.", 2, "x", 1f);
            rows[(int)SB.Support] = new Row("Tissue support", "How strongly the tissue keeps its shape. Higher: the breast sags and dents less.", 2, "x", 1f);
            rows[(int)SB.Core] = new Row("Internal support", "Support deep inside the breast that carries its weight, so a heavy breast does not fold under itself. 0: none.", 2, "x", 1f);
            rows[(int)SB.Limit] = new Row("Deepest dent", "The farthest any point of the skin may move from its normal shape. Lower keeps extreme dents and stretching in check.", 0, "mm", 1000f);
            rows[(int)SB.Frequency] = new Row("Spring return", "How fast the breast springs back, in bounces per second. Low: slow and heavy. High: quick jiggle. With \"Only when touched\" it sets how a dent springs back.", 2, "Hz", 1f);
            rows[(int)SB.Settling] = new Row("Settling", "How quickly the bounce stops. Under 1 it overshoots and wobbles a few times; from 1 it settles without wobbling.", 2, "", 1f);
            rows[(int)SB.Bulk] = new Row("Breast freedom", "How freely each breast moves as one piece on the chest. 0 holds every point to its pose; 0.95 is loose.", 2, "", 1f);
            rows[(int)SB.OnePiece] = new Row("Lift as one piece", "A breast lifted or pulled by a hand comes along whole. 0: normal. 1: twice as strong, it keeps its round shape more and dents less. Breasts that use the small volume are not affected.", 2, "", 1f);
            rows[(int)SB.Damping] = new Row("Damping", "How fast movement dies out. Low: the breasts keep moving after a push or a pose change. High: they settle almost at once.", 1, "/s", 1f);
            rows[(int)SB.Gravity] = new Row("Gravity", "How heavy the tissue is. 1 is normal gravity, 0 is weightless, 2 is twice as heavy.", 2, "g", 1f);
            rows[(int)SB.Breasts] = new Row("Soft breasts", "The breasts are soft: hands, bodies and items press into them. Off: they keep the shape and movement the game and other plugins give them, and cost almost nothing. Butt, thighs and skirts can still be on.", 0, "", 1f);
            rows[(int)SB.ContactOnly] = new Row("Simulate", "Only when touched: the breasts are simulated only while something touches them, and then only deform. Costs the least. Always: they also have weight, sway and bounce of their own.", 0, "", 1f);
            rows[(int)SB.Separation] = new Row("Press against each other", "Left and right breast do not overlap: where their shapes overlap they flatten against each other, and where something presses them together they meet.", 0, "", 1f);
            rows[(int)SB.SeparationGap] = new Row("Spacing", "A small space kept between the two breasts where they meet.", 1, "mm", 1000f);
            rows[(int)SB.SeparationStrength] = new Row("Strength", "How much of their own overlap is taken out: 0 none, 0.5 and above all of it.", 2, "", 1f);
            rows[(int)SB.OwnArms] = new Row("Own arms touch", "The character's own forearms and upper arms press the breasts like the hands do. Off: only hands and fingers.", 0, "", 1f);
            rows[(int)SB.HandsReach] = new Row("Hands reach the breasts", "Takes hand and arm colliders of other plugins off the breast bones, so hands are not pushed away before they touch the skin. Put back when the soft body is turned off.", 0, "", 1f);
            rows[(int)SB.SuctionOn] = new Row("Mouth suction", "A mouth on this breast gently draws the skin in front of the lips into it. Off: the mouth only touches.", 0, "", 1f);
            rows[(int)SB.Suction] = new Row("Suction strength", "How strongly a mouth draws the skin in.", 2, "", 1f);
            rows[(int)SB.PropGrip] = new Row("Item grip", "How strongly firmly pressed skin sticks to a Studio item. Higher: a hard push carries the breast along instead of slipping, but rubbing drags the skin more.", 2, "", 1f);
            rows[(int)SB.Garments] = new Row("Clothes follow the skin", "Clothes over the breasts, and over the butt and thighs while they are soft, move with the skin and stay over it. So do accessories worn on the chest. Gloves and sleeves do not. Cloth more than 3.5 cm away is left as it is.", 0, "", 1f);
            rows[(int)SB.Skirts] = new Row("Skirts lie on her", "Skirts hang like cloth, lie on her hips and legs, and hands, arms, bodies, items, the ground and furniture hold them off; a jacket's hem over one and a petticoat under it go along. Off: the game's own skirt, which floats around her and lets the thighs through. Needs Clothes follow the skin. A skirt posed by hand (FK) is left alone.", 0, "", 1f);
            rows[(int)SB.SmoothDents] = new Row("Smooth dents", "Evens out the skin around a pressing hand, so it wraps each finger in a rounded dent instead of spikes and sharp ridges.", 0, "", 1f);
            rows[(int)SB.SmallVolume] = new Row("Small breast volume", "Breasts under about 1.1 litres each use a lighter volume made for that size: they keep their shape better and cost less. Large breasts are not affected.", 0, "", 1f);
            rows[(int)SB.SkinDetail] = new Row("Skin detail", "Splits the breast skin into smaller triangles so fingers leave their own shape. Body mesh is the normal look. x2 and x4 give sharper finger edges and cost more. Changing it restarts the soft body.", 0, "", 1f);
            rows[(int)SB.NippleHardness] = new Row("Nipple hardness", "How firm the nipples are under a finger. 0: they flatten to about 60% of their height. 1: they hardly flatten and press into the breast instead. The areola stays as soft as the breast. Studio's own Nipple Stiffness still sets how erect they are.", 2, "", 1f);
            rows[(int)SB.BodyContact] = new Row("Body collisions", "Other characters' bodies touch this character's soft skin and skirt: torso, arms, legs, head, face and mouth, penis and breasts. Also her own arms. Off: they pass through.", 0, "", 1f);
            rows[(int)SB.HandContact] = new Row("Hand collisions", "Hands and fingers touch this character's soft skin and skirt: her own and other characters'. Off: they pass through.", 0, "", 1f);
            rows[(int)SB.EnvironmentContact] = new Row("Environment collisions", "Studio items, the ground and scenery touch this character's soft skin and skirt. Off: they pass through.", 0, "", 1f);
            rows[(int)SB.DetailedFingers] = new Row("Detailed fingers", "Fingers touch with their real mesh shape instead of simple capsules, and the skin comes up between and around them. Works on the plain body mesh; Skin detail x2 or x4 makes the edges sharper. Other characters' hands only; palms stay simple. Costs more.", 0, "", 1f);
            rows[(int)SB.DentSpread] = new Row("Dent spread", "How far the skin around a press is pulled in with it. 0: only what the finger touches sinks, a sharp mark. Higher: a soft dip around every finger, wider the deeper it presses.", 2, "", 1f);
            rows[(int)SB.NipplePull] = new Row("Nipple pull", "How much of the skin around a nipple goes in with it when it is pushed into the breast. Low: the nipple sinks in on its own. 1: the areola and the skin around go along, as before 0.4.12.", 2, "", 1f);
            PartRows(rows, SB.Butt, "Soft butt", "butt", "cheek"); PartRows(rows, SB.Thighs, "Soft thighs", "thighs", "thigh");
            rows[(int)SB.ThighsReach] = new Row("Jiggle reach", "How far down the thighs the jiggle and its ripple go. 0: only the upper thigh, below the butt. 1: almost down to the knee. It always fades out before the knee.", 2, "", 1f);
            return rows;
        }

        static void PartRows(Row[] rows, SB first, string on, string part, string one)
        {
            int f = (int)first;
            rows[f] = new Row(on, "The " + part + " are soft: hands, bodies and items press into them, and they jiggle when the body moves. Butt and upper thighs share one simulation beside the breasts. Clothes and stockings move with it. Turning on the first of the two, or turning off the last, restarts the soft body.".Replace("The butt are soft: hands, bodies and items press into them, and they jiggle", "The butt is soft: hands, bodies and items press into it, and it jiggles"), 0, "", 1f);
            rows[f + 1] = new Row("Firmness", "How firm the flesh is to the touch. Low: a finger leaves its own soft dent. High: tight flesh, the skin around is pushed in with it, springs back fast, and it all jiggles less.", 2, "x", 1f);
            rows[f + 2] = new Row("Shape hold", "How strongly the flesh keeps its own shape and goes back to it after a press. High: it comes back at once and jiggles less. Low: it comes back slowly and swings farther.", 2, "x", 1f);
            rows[f + 3] = new Row("Jiggle", "How far the " + part + " swing when the body moves, stops or lands. 0: no jiggle. 1: normal. 3: very exaggerated. Low Firmness and Shape hold make it swing farther.", 2, "x", 1f);
            rows[f + 4] = new Row("Speed", "Bounces per second. Low: slow and heavy. High: quick and tight.", 2, "Hz", 1f);
            rows[f + 5] = new Row("Settling", "How quickly the jiggle stops. Low: it keeps wobbling, at 0.1 and under for seconds. 1: it swings back once without wobbling.", 2, "", 1f);
            rows[f + 6] = new Row("Ripple", "0: each " + one + " swings as one piece. Higher: the bottom swings slower than the top, so the motion runs through it as a wave.", 2, "", 1f);
            rows[f + 7] = new Row("Jiggle from touch", "How much a press, a slap or a hand letting go sets it swinging. A slap also sends waves through the flesh, the stronger the faster and deeper it lands; the butt makes bigger ones than the thighs. 0: no slap waves, only the body's own movement makes it swing.", 2, "x", 1f);
            rows[f + 8] = new Row("Dent spread", "How far the skin around a press is pulled in with it, much wider than on the breasts. 0: only close to the finger. 1: a wide, soft dip. Higher Firmness makes it wider still. Waves run faster the higher it is.", 2, "", 1f);
        }

        // The number box being typed in: its row, whose setting it is, and its text.
        string editId, editText;
        OCIChar editScope;
        // A button that asks for a second click, and until when.
        string armed; float armedUntil;
        string tip; float tipSince;

        // A character's own value carries the accent mark; its arrow goes back to the global one.
        // On Global the arrow goes back to the default.
        bool CanReset(SB s) { return !SBField.All[(int)s].Locked && (scope != null ? owner.Store.Own(scope, s) : Math.Abs(owner.Get(null, s) - SBField.All[(int)s].Default) > 1e-5f); }
        void ResetRow(SB s) { if (scope != null) owner.Store.Edit(scope).UseGlobal(s); else owner.Set(null, s, SBField.All[(int)s].Default); }
        string ResetTip(SB s)
        {
            float v = scope != null ? owner.Get(null, s) : SBField.All[(int)s].Default; Row row = Rows[(int)s];
            string value;
            if (s == SB.ContactOnly) value = v > .5f ? "only when touched" : "always";
            else if (s == SB.SkinDetail) { int parts = SBPlugin.Parts(v); value = parts == 0 ? "body mesh" : "x" + parts; }
            else if (s == SB.Separation || s == SB.OwnArms || s == SB.HandsReach || s == SB.SuctionOn || s == SB.Garments || s == SB.Skirts || s == SB.SmoothDents || s == SB.SmallVolume || s == SB.BodyContact || s == SB.HandContact || s == SB.EnvironmentContact || s == SB.Breasts || s == SB.Butt || s == SB.Thighs) value = v > .5f ? "on" : "off";
            else value = (v * row.Scale).ToString("F" + row.Decimals, Invariant) + (row.Unit.Length > 0 ? " " + row.Unit : "");
            return (scope != null ? "Use the global setting (" : "Back to the default (") + value + ").";
        }

        void Switch(SB s)
        {
            Row row = Rows[(int)s]; bool value = owner.Get(scope, s) > .5f, can = CanReset(s);
            int hit = Toggle(row.Title, row.Help, value, scope != null && can, can, s);
            if (hit == 1) owner.Set(scope, s, value ? 0f : 1f); else if (hit == 2) ResetRow(s);
        }
        void Option(BepInEx.Configuration.ConfigEntry<bool> entry, string title, string help)
        { if (Flip(title, help, entry.Value)) entry.Value = !entry.Value; }
        // A switch that is not a setting of a character.
        bool Flip(string title, string help, bool value) { return Toggle(title, help, value, false, false, SB.Count) == 1; }

        // 1: switched, 2: reset.
        int Toggle(string title, string help, bool value, bool own, bool reset, SB s)
        {
            int result = 0; Rect r = Line(28f);
            Over(r); Mark(r, own);
            SBStyle.Write(new Rect(r.x + 8f, r.y, r.width - 76f, r.height), title, SBStyle.Label, Shade(SBStyle.Text));
            Pill(new Rect(r.xMax - 64f, r.y + 4f, 38f, 20f), value); Point(s, r);
            if (GUI.Button(new Rect(r.x, r.y, r.width - 24f, r.height), Content("", help), GUIStyle.none)) result = 1;
            if (ResetButton(r, reset, s)) result = 2;
            Describe(help); return result;
        }

        // The choice clicked, or -1.
        int Choice(SB s, int value, string a, string b, string c)
        {
            Row row = Rows[(int)s]; Rect r = Line(32f); bool can = CanReset(s);
            Mark(r, scope != null && can);
            int picked = Segments(new Rect(r.x + 8f, r.y + 2f, r.width - 34f, 28f), value, a, b, c, row.Help);
            if (ResetButton(r, can, s)) ResetRow(s);
            Describe(row.Help); return picked;
        }

        void Slide(SB s)
        {
            Row row = Rows[(int)s]; SBField f = SBField.All[(int)s]; bool can = CanReset(s);
            Slide(f.Key, row.Title, row.Help, owner.Get(scope, s) * row.Scale, f.Min * row.Scale, f.Max * row.Scale, row.Decimals, row.Unit, f.Default * row.Scale, scope != null && can, can, s);
        }
        void Slide(string id, string title, string help, float value, float min, float max, int decimals, string unit, float normal)
        { Slide(id, title, help, value, min, max, decimals, unit, normal, false, Math.Abs(value - normal) > 1e-3f, SB.Count); }

        // Name (point at it for help), slider, a box to type the exact value, unit, reset arrow.
        void Slide(string id, string title, string help, float value, float min, float max, int decimals, string unit, float normal, bool own, bool reset, SB s)
        {
            Rect r = Line(28f); Over(r); Mark(r, own);
            float names = Mathf.Clamp(r.width * .34f, 118f, 170f);
            Rect label = new Rect(r.x + 8f, r.y, names - 8f, r.height);
            SBStyle.Write(label, title, SBStyle.Label, Shade(SBStyle.Text)); GUI.Label(label, Content("", help), GUIStyle.none);

            Rect track = new Rect(r.x + names + 4f, r.y + 4f, r.width - names - 4f - 106f, 20f);
            // The slider clamps what it is given: compare with the clamped value, so a value outside
            // the range (set in the config file) is only changed by the user.
            float held = Mathf.Clamp(value, min, max), at = track.x + 6f + (track.width - 12f) * (held - min) / (max - min);
            SBStyle.Fill(new Rect(track.x, track.y + 8f, track.width, 4f), SBStyle.Control, 2);
            // A value that only comes from Global is drawn grey on a character.
            SBStyle.Fill(new Rect(track.x, track.y + 8f, Mathf.Max(4f, at - track.x), 4f), own || scope == null || s == SB.Count ? SBStyle.Accent : SBStyle.Dim, 2);
            SBStyle.Fill(new Rect(at - 6f, track.y + 4f, 12f, 12f), SBStyle.Knob, 6);
            float slid = GUI.HorizontalSlider(track, held, min, max, SBStyle.SliderTrack, SBStyle.SliderKnob);
            if (Mathf.Abs(slid - held) > 1e-6f) { value = (float)Math.Round(slid, decimals); Put(id, scope, value); if (editId == id) editId = null; }

            string name = FieldPrefix + id; bool editing = editId == id; Event e = Event.current;
            if (editing && e.type == EventType.KeyDown && GUI.GetNameOfFocusedControl() == name)
            {
                if (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter) { CommitEdit(); GUI.FocusControl(null); e.Use(); editing = false; }
                else if (e.keyCode == KeyCode.Escape) { editId = null; GUI.FocusControl(null); e.Use(); editing = false; }
            }
            string text = editing ? editText : value.ToString(decimals == 0 ? "F0" : decimals == 1 ? "F1" : "F2", Invariant);
            GUI.SetNextControlName(name);
            Color was = GUI.backgroundColor; GUI.backgroundColor = SBStyle.Control;
            string typed = GUI.TextField(new Rect(r.xMax - 98f, r.y + 4f, 46f, 20f), text, SBStyle.Field);
            GUI.backgroundColor = was;
            if (typed != text) { editId = id; editText = typed; editScope = scope; }
            SBStyle.Write(new Rect(r.xMax - 48f, r.y, 24f, r.height), unit, SBStyle.Small, SBStyle.Dim);
            if (ResetButton(r, reset, s)) { if (editId == id) editId = null; if (s != SB.Count) ResetRow(s); else Put(id, scope, normal); }
            Describe(help);
        }

        // A value as the panel shows it goes to its setting.
        void Put(string id, OCIChar who, float value)
        {
            if (id.StartsWith("cap.", StringComparison.Ordinal)) { PutCapsule(id, value); return; }
            if (id == "opacity") { owner.panelOpacity.Value = Mathf.Clamp(value * .01f, .2f, 1f); return; }
            if (id == "pradius") { owner.Brush.Radius = Mathf.Clamp(value * .01f, .01f, .15f); return; }
            if (id == "pstrength") { owner.Brush.Strength = Mathf.Clamp(value * .01f, .05f, 1f); return; }
            if (id == "ptarget") { owner.Brush.Value = Mathf.Clamp(value, C2PaintMap.Least(owner.Brush.Elastic), C2PaintMap.Most(owner.Brush.Elastic)); return; }
            int f = SBField.Find(id); if (f >= 0) owner.Set(who, (SB)f, value / Rows[f].Scale);
        }
        void CommitEdit()
        {
            string id = editId, text = editText; editId = editText = null; float value;
            if (id == null || text == null || !float.TryParse(text.Trim().Replace(',', '.'), NumberStyles.Float, Invariant, out value)) return;
            Put(id, editScope, value);
        }

        static readonly GUIContent content = new GUIContent();
        static GUIContent Content(string text, string tooltip) { content.text = text; content.tooltip = tooltip ?? ""; return content; }
        static Rect Line(float height) { return GUILayoutUtility.GetRect(10f, height, GUILayout.ExpandWidth(true)); }
        static Rect Inset(Rect r) { return new Rect(r.x + 8f, r.y, r.width - 16f, r.height); }
        static Rect Part(Rect r, int i, int count) { float w = (r.width - 6f * (count - 1)) / count; return new Rect(r.x + (w + 6f) * i, r.y, w, r.height); }
        static Color Shade(Color c) { if (!GUI.enabled) c.a *= .45f; return c; }
        Color Clear(Color c) { c.a = Opacity; return c; }
        float Opacity { get { return owner.panelOpacity == null ? 1f : Mathf.Clamp(owner.panelOpacity.Value, .2f, 1f); } }
        bool ShowDescriptions { get { return owner.panelDescriptions != null && owner.panelDescriptions.Value; } }
        static bool Pointed(Rect r) { return GUI.enabled && r.Contains(Event.current.mousePosition); }

        // A card: what is drawn until Close sits on its own background.
        void Open(string caption)
        {
            Color was = GUI.backgroundColor; GUI.backgroundColor = Clear(SBStyle.Card); GUILayout.BeginVertical(SBStyle.Section); GUI.backgroundColor = was;
            if (caption == null) return;
            Rect c = Line(20f); SBStyle.Write(new Rect(c.x + 8f, c.y - 1f, c.width, c.height), caption, SBStyle.Caption, SBStyle.Dim);
        }
        static void Close() { GUILayout.EndVertical(); }

        static void Say(string text, Color color)
        {
            if (String.IsNullOrEmpty(text)) return;
            Rect r = GUILayoutUtility.GetRect(Content(text, null), SBStyle.Note, GUILayout.ExpandWidth(true)); SBStyle.Write(r, text, SBStyle.Note, color);
        }
        void Describe(string text) { if (ShowDescriptions) Say(text, SBStyle.Dim); }
        static void Over(Rect r) { if (Pointed(r)) SBStyle.Fill(r, new Color(1f, 1f, 1f, .04f), 4); }
        static void Mark(Rect r, bool own) { if (own) SBStyle.Fill(new Rect(r.x, r.y + 6f, 3f, r.height - 12f), SBStyle.Accent, 1); }
        static void Pill(Rect r, bool on)
        {
            SBStyle.Fill(r, Shade(on ? SBStyle.Accent : SBStyle.Control), 9);
            SBStyle.Fill(new Rect(on ? r.xMax - 17f : r.x + 3f, r.y + 3f, 14f, 14f), Shade(on ? SBStyle.Knob : SBStyle.Dim), 7);
        }
        bool ResetButton(Rect row, bool show, SB s)
        {
            Rect r = new Rect(row.xMax - 22f, row.y + (row.height - 20f) * .5f, 20f, 20f);
            if (show && Event.current.type == EventType.Repaint) SBStyle.Picture(new Rect(r.x + 3f, r.y + 3f, 14f, 14f), SBStyle.Reset, Pointed(r) ? SBStyle.Text : SBStyle.Dim);
            // Always a control, so the others keep their numbers while a value is being dragged.
            string help = !show || !Pointed(r) ? null : s == SB.Count ? "Back to the default." : ResetTip(s);
            return GUI.Button(show ? r : new Rect(-50f, -50f, 1f, 1f), Content("", help), GUIStyle.none) && show;
        }
        static bool Chip(Rect r, string text, string tooltip, bool on)
        {
            bool over = Pointed(r);
            if (on || over) SBStyle.Fill(r, over ? SBStyle.Hover : SBStyle.Control, 5);
            SBStyle.Write(r, text, SBStyle.Center, on || over ? SBStyle.Text : SBStyle.Dim);
            return GUI.Button(r, Content("", tooltip), GUIStyle.none);
        }
        // confirm: what it throws away cannot be brought back, so it takes a second click.
        bool Act(Rect r, string text, string tooltip, bool confirm)
        {
            bool ask = confirm && armed == text;
            SBStyle.Fill(r, Shade(ask ? SBStyle.Warn : Pointed(r) ? SBStyle.Hover : SBStyle.Control), 5);
            SBStyle.Write(r, ask ? "Click again" : text, SBStyle.Center, Shade(ask ? SBStyle.OnAccent : SBStyle.Text));
            if (!GUI.Button(r, Content("", tooltip), GUIStyle.none)) return false;
            if (confirm && !ask) { armed = text; armedUntil = Time.unscaledTime + 3f; return false; }
            armed = null; return true;
        }
        static int Segments(Rect r, int value, string a, string b, string c, string help)
        {
            int count = c == null ? 2 : 3, picked = -1; SBStyle.Fill(r, SBStyle.Window, 6);
            for (int i = 0; i < count; ++i)
            {
                Rect t = new Rect(r.x + 3f + (r.width - 6f) / count * i, r.y + 3f, (r.width - 6f) / count, r.height - 6f);
                if (i == value) SBStyle.Fill(t, Shade(SBStyle.Accent), 4);
                SBStyle.Write(t, i == 0 ? a : i == 1 ? b : c, SBStyle.Center, i == value ? SBStyle.OnAccent : Shade(Pointed(t) ? SBStyle.Text : SBStyle.Dim));
                if (GUI.Button(t, Content("", help), GUIStyle.none) && i != value) picked = i;
            }
            return picked;
        }

        // Help for what the pointer rests on, inside the window.
        void DrawTip()
        {
            if (Event.current.type != EventType.Repaint) return;
            string now = GUI.tooltip;
            if (now != tip) { tip = now; tipSince = Time.unscaledTime; }
            if (String.IsNullOrEmpty(tip) || Time.unscaledTime - tipSince < .45f || Input.GetMouseButton(0)) return;
            float width = Mathf.Min(Mathf.Min(300f, windowRect.width - 24f), SBStyle.Small.CalcSize(Content(tip, null)).x + 22f);
            float height = SBStyle.Tip.CalcHeight(Content(tip, null), width); Vector2 m = Event.current.mousePosition;
            Rect r = new Rect(Mathf.Clamp(m.x + 12f, 8f, windowRect.width - width - 8f), m.y + 20f, width, height);
            if (r.yMax > windowRect.height - 6f) r.y = m.y - height - 8f;
            SBStyle.Fill(new Rect(r.x - 1f, r.y - 1f, r.width + 2f, r.height + 2f), SBStyle.Hover, 6); SBStyle.Fill(r, SBStyle.Window, 6);
            SBStyle.Write(r, tip, SBStyle.Tip, SBStyle.Text);
        }
    }
}
