using System;
using Studio;
using UnityEngine;

namespace StudioSoftBody
{
    // The Paint tab.
    internal sealed partial class SBPanel
    {
        static readonly string[] ToolNames = { "Softer", "Firmer", "Smooth", "Erase", "Set value" }, DampingTools = { "Less", "More", "Smooth", "Erase", "Set value" };
        static readonly string[] ToolHelp = { "Lowers the value under the brush, more the longer you hold. Hold {swap} to raise it instead.", "Raises the value under the brush, more the longer you hold. Hold {swap} to lower it instead.",
            "Evens out what is under the brush.", "Puts what is under the brush back to plain: as if never painted.", "Moves what is under the brush toward the value below." };
        static string Help(int tool) { return ToolHelp[tool].Replace("{swap}", C2MaterialBrush.Name(C2MaterialBrush.SwapKey)); }
        string paintName = "", paintNote; string[] paintFiles; float paintFilesAt;

        void DrawPaint()
        {
            OCIChar on = scope ?? owner.ActiveCharacter; bool soft = on == null || owner.Get(on, SB.Breasts) > .5f, ready = soft && on != null && owner.IsCharacterActive(on); C2MaterialBrush brush = owner.Brush; if (brush == null) return;
            // Damping acts only on a breast that moves by itself.
            bool touched = on == null || owner.Get(on, SB.ContactOnly) > .5f; if (touched) brush.Elastic = true;
            if (!soft) owner.PaintMode = false;
            Open("BRUSH");
            Say(!soft ? "Turn on Soft breasts (Breasts tab) to paint them." : !ready ? "Turn the soft body on for a character to paint." : scope != null ? "Only for this character, saved with the scene." :
                "For every character without a map of their own" + (owner.Store.Find(on).HasMaps ? ". " + SBPlugin.Name(on) + " has one: select them to change it." : "."), SBStyle.Dim);
            GUI.enabled = ready;
            if (Flip("Paint", "Colours the breast and makes the left mouse button the brush while it points at the breast. Beside the breast, and with the right and middle button, the mouse still moves the camera.", owner.PaintMode)) owner.PaintMode = !owner.PaintMode;
            GUI.enabled = true;
            if (!touched)
            {
                int what = Segments(Inset(Line(28f)), brush.Elastic ? 0 : 1, "Softness", "Damping", null, "Softness: how easily the skin gives. Damping: how soon it stops moving."); if (what >= 0) brush.Elastic = what == 0;
                GUILayout.Space(4f);
            }
            Rect tools = Inset(Line(28f)); string[] names = brush.Elastic ? ToolNames : DampingTools;
            for (int i = 0; i < names.Length; ++i)
            {
                Rect t = Part(tools, i, names.Length); bool chosen = (int)brush.Tool == i;
                SBStyle.Fill(t, chosen ? SBStyle.Accent : Pointed(t) ? SBStyle.Hover : SBStyle.Control, 5); SBStyle.Write(t, names[i], SBStyle.Center, chosen ? SBStyle.OnAccent : SBStyle.Text);
                if (GUI.Button(t, Content("", Help(i)), GUIStyle.none)) brush.Tool = (C2PaintTool)i;
            }
            Describe(Help((int)brush.Tool)); GUILayout.Space(4f);
            Slide("pradius", "Size", "Size of the brush. " + C2MaterialBrush.Name(C2MaterialBrush.SizeKey) + " and the mouse wheel change it too.", brush.Radius * 100f, 1f, 15f, 1, "cm", 4f);
            Slide("pstrength", "Strength", "How fast the brush works. " + C2MaterialBrush.Name(C2MaterialBrush.StrengthKey) + " and the mouse wheel change it too.", brush.Strength * 100f, 5f, 100f, 0, "%", 40f);
            // Always there, so the controls below keep their place while a slider is held.
            GUI.enabled = brush.Tool == C2PaintTool.Value;
            if (brush.Elastic) Slide("ptarget", "Value", "For Set value. 1 is the Elasticity slider's own, below 1 softer, above 1 firmer.", brush.Value, .1f, 2f, 2, "x", 1f);
            else Slide("ptarget", "Value", "For Set value. From 0 (keeps moving) to 1 (settles at once).", Mathf.Min(1f, brush.Value), 0f, 1f, 2, "", .25f);
            GUI.enabled = true;
            if (Flip("Both breasts", "Paint the same spot on the other breast too.", brush.Mirror)) brush.Mirror = !brush.Mirror;
            if (Flip("All the way through", "The brush also reaches the tissue under the skin, down to the chest, which changes the feel the most. Off: the outer layer only.", brush.Deep)) brush.Deep = !brush.Deep;
            if (Flip("Show through clothes", "Draw the colours over what covers the breast.", brush.ThroughClothes)) brush.ThroughClothes = !brush.ThroughClothes;
            GUILayout.Space(4f); Scale(brush.Elastic); GUILayout.Space(6f);
            Rect b = Inset(Line(26f));
            GUI.enabled = ready && owner.PaintMode && brush.CanUndo; if (Act(Part(b, 0, 3), "Undo", C2MaterialBrush.Name(C2MaterialBrush.UndoKeys) + " while painting.", false)) brush.Undo();
            GUI.enabled = ready && owner.PaintMode && brush.CanRedo; if (Act(Part(b, 1, 3), "Redo", C2MaterialBrush.Name(C2MaterialBrush.RedoKeys) + " while painting.", false)) brush.Redo();
            GUI.enabled = ready && owner.PaintMode && brush.Tool == C2PaintTool.Value; if (Act(Part(b, 2, 3), "Fill", "Put the value above on both breasts, everywhere.", false)) brush.Fill(brush.Value);
            GUI.enabled = true; GUILayout.Space(6f);
            Say(brush.Status, SBStyle.Dim);
            if (owner.PaintMode && touched) Say("What you paint is felt once something touches the breast.", SBStyle.Dim);
            Close();

            Open("SOFTNESS PRESETS");
            Say(owner.PaintMode ? "They replace the painted softness. Undo brings it back." : "Turn Paint on to use them.", SBStyle.Dim);
            bool can = GUI.enabled = ready && owner.PaintMode; Rect p = Inset(Line(26f));
            if (Act(Part(p, 0, 2), "Even", "The same everywhere: exactly the Elasticity slider.", false)) brush.Preset(C2PaintPreset.Even);
            if (Act(Part(p, 1, 2), "Soft tip", "Much softer toward the nipple.", false)) brush.Preset(C2PaintPreset.SoftTip);
            GUILayout.Space(4f); p = Inset(Line(26f));
            if (Act(Part(p, 0, 2), "Firm base", "Firmer toward the chest.", false)) brush.Preset(C2PaintPreset.FirmBase);
            if (Act(Part(p, 1, 2), "Firm core", "Soft under the skin, firmer inside.", false)) brush.Preset(C2PaintPreset.FirmCore);
            GUILayout.Space(4f); p = Inset(Line(26f));
            if (Act(Part(p, 0, 2), "Original", "The map that comes with the plugin.", false)) brush.Shipped();
            GUI.enabled = can && scope != null && owner.Store.Find(scope).HasMaps; if (scope != null && Act(Part(p, 1, 2), "Use the shared map", "Drop this character's own map.", false)) brush.UseShared();
            GUI.enabled = true; GUILayout.Space(4f); Close();

            DrawPaintFiles(brush, can);
        }

        void DrawPaintFiles(C2MaterialBrush brush, bool can)
        {
            if (Event.current.type == EventType.Layout && (paintFiles == null || Time.unscaledTime > paintFilesAt))
            { paintFilesAt = Time.unscaledTime + 5f; try { paintFiles = SBPaintFiles.Names(); } catch (Exception e) { paintFiles = new string[0]; paintNote = e.Message; } }
            Open("MY MAPS");
            Rect r = Inset(Line(26f)); Color was = GUI.backgroundColor; GUI.backgroundColor = SBStyle.Control; GUI.SetNextControlName(FieldPrefix + "pname");
            TextAnchor side = SBStyle.Field.alignment; SBStyle.Field.alignment = TextAnchor.MiddleLeft;
            paintName = GUI.TextField(new Rect(r.x, r.y + 2f, r.width - 92f, 22f), paintName, 40, SBStyle.Field); SBStyle.Field.alignment = side; GUI.backgroundColor = was;
            string name = SBPaintFiles.Clean(paintName); bool there = name.Length > 0 && paintFiles != null && Array.Exists(paintFiles, delegate (string n) { return String.Equals(n, name, StringComparison.OrdinalIgnoreCase); });
            GUI.enabled = name.Length > 0 && C2MaterialProfile.Ready;
            if (Act(new Rect(r.xMax - 86f, r.y, 86f, 26f), there ? "Replace" : "Save", "Keep the painted map now in use under this name, for other characters and scenes.", there))
                Try(delegate
                {
                    SBCharacter mine = owner.Store.Find(scope);
                    SBPaintFiles.Save(name, mine.Map(true) ?? C2MaterialProfile.CopyWeights(true), mine.Map(false) ?? C2MaterialProfile.CopyWeights(false)); paintNote = "Saved " + name + "."; GUI.FocusControl(null);
                });
            GUI.enabled = true; GUILayout.Space(4f);
            if (paintFiles == null || paintFiles.Length == 0) Say("Type a name to save the map you painted.", SBStyle.Dim);
            for (int i = 0; paintFiles != null && i < paintFiles.Length; ++i)
            {
                string file = paintFiles[i]; Rect q = Line(28f); Over(q); SBStyle.Write(new Rect(q.x + 8f, q.y, q.width - 166f, q.height), file, SBStyle.Label, SBStyle.Text);
                GUI.enabled = can;
                if (Act(new Rect(q.xMax - 152f, q.y + 2f, 66f, 24f), "Use", can ? "Put " + file + " on " + (scope != null ? "this character." : "the shared map.") : "Turn Paint on to use it.", false))
                    Try(delegate
                    {
                        SBCharacter saved = SBPaintFiles.Load(file); int n = C2MaterialProfile.NodeCount; float[] e = saved.Map(true), d = saved.Map(false);
                        if (e == null || e.Length != n || d != null && d.Length != n) { paintNote = file + " was made for another breast volume."; return; }
                        brush.Lay(e, d); paintNote = "Using " + file + ".";
                    });
                GUI.enabled = true;
                Rect x = new Rect(q.xMax - 80f, q.y + 2f, 72f, 24f); bool ask = armed == "delete " + file;
                SBStyle.Fill(x, ask ? SBStyle.Warn : Pointed(x) ? SBStyle.Hover : SBStyle.Control, 5); SBStyle.Write(x, ask ? "Click again" : "Delete", SBStyle.Center, ask ? SBStyle.OnAccent : SBStyle.Text);
                if (!GUI.Button(x, Content("", "Delete the saved map " + file + ". Characters that use it keep it."), GUIStyle.none)) continue;
                if (!ask) { armed = "delete " + file; armedUntil = Time.unscaledTime + 3f; } else { armed = null; Try(delegate { SBPaintFiles.Delete(file); paintNote = "Deleted " + file + "."; }); }
            }
            if (!String.IsNullOrEmpty(paintNote)) Say(paintNote, SBStyle.Dim);
            Close();
        }
        void Try(Action act) { try { act(); } catch (Exception e) { paintNote = "That did not work: " + e.Message; } paintFilesAt = 0f; }

        // What the colours mean.
        static void Scale(bool elastic)
        {
            Rect r = Inset(Line(28f)); const int steps = 40; float lo = C2PaintMap.Least(elastic), hi = C2PaintMap.Most(elastic), w = r.width / steps;
            for (int i = 0; i < steps; ++i) { Color c = C2MaterialBrush.Colour(Mathf.Lerp(lo, hi, (i + .5f) / steps), elastic); c.a = 1f; SBStyle.Fill(new Rect(r.x + w * i, r.y, w + .5f, 10f), c, 0); }
            Rect t = new Rect(r.x, r.y + 11f, r.width, 16f); SBStyle.Write(t, elastic ? "softer  0.1x" : "0  keeps moving", SBStyle.Small, SBStyle.Dim);
            if (elastic) SBStyle.Write(new Rect(r.x + r.width * (1f - lo) / (hi - lo) - 20f, t.y, 40f, 16f), "1x", SBStyle.Center, SBStyle.Dim);
            string last = elastic ? "2x  firmer" : "1  settles"; float end = SBStyle.Small.CalcSize(Content(last, null)).x; SBStyle.Write(new Rect(r.xMax - end, t.y, end, 16f), last, SBStyle.Small, SBStyle.Dim);
        }
    }
}
