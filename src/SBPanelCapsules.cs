using System;
using System.Collections.Generic;
using Studio;
using UnityEngine;

namespace StudioSoftBody
{
    // The Capsules tab: move, resize and lengthen the shapes a character touches the breasts with.
    internal sealed partial class SBPanel
    {
        static readonly string[] CapEnds = { "Both ends", "Start", "End" };
        static readonly string[] CapParts = { "Left hand", "Right hand", "Arms", "Body" };
        C2BoneCapsules.View capView; int capPart, capSel = -1, capEnd; int capStamp; bool capShow = true;
        string capName = "", capNote; string[] capFiles; float capFilesAt;
        readonly List<int> capRows = new List<int>();

        int PartOf(int i)
        {
            string l = capView.Label(i);
            if (capView.Kind(i) != C2BoneCapsules.KindBody) return l.StartsWith("Right", StringComparison.Ordinal) ? 1 : 0;
            return l.Contains("arm") || l.Contains("shoulder") ? 2 : 3;
        }

        void DrawCapsules()
        {
            OCIChar who = scope;
            SBCapsuleGizmo.Show = false;
            Open("CHARACTER");
            if (who == null) { Say("Pick a character at the top to change their capsules.", SBStyle.Dim); Close(); return; }
            if (capView == null || !ReferenceEquals(capView.Actor, who)) { capView = new C2BoneCapsules.View(who); capSel = -1; capStamp = SBCapsuleEdits.Stamp; }
            // Reset or loaded: a part kept in an older shape for its changes may go back to the one that follows the skin.
            if (capStamp != SBCapsuleEdits.Stamp && Event.current.type == EventType.Layout)
            {
                string was = capSel >= 0 && capSel < capView.Count ? capView.Label(capSel) : null; capStamp = SBCapsuleEdits.Stamp; capView = new C2BoneCapsules.View(who); capSel = -1;
                for (int i = 0; was != null && i < capView.Count; ++i) if (capView.Label(i) == was) { capSel = i; break; }
            }
            SBCapsuleGizmo.View = capView; SBCapsuleGizmo.Show = capShow; SBCapsuleGizmo.Selected = capSel; SBCapsuleGizmo.End = capSel >= 0 && capSel < capView.Count && capView.Ball(capSel) ? 0 : capEnd; SBCapsuleGizmo.SeenAt = Time.unscaledTime;
            string name = SBPlugin.Name(who);
            Say("The shapes " + name + " touches the breasts with. Changes are kept for " + name + " in every scene.", SBStyle.Dim);
            if (!capView.Ready) Say("No capsules could be measured on " + name + (capView.Problem != null ? ": " + capView.Problem : "."), SBStyle.Warn);
            if (Flip("Show capsules", "Draw this character's capsules, through everything. The chosen one is yellow, with the directions it moves in: red X, green Y, blue Z.", capShow)) capShow = !capShow;
            if (owner.Get(null, SB.DetailedFingers) > .5f || owner.Get(who, SB.DetailedFingers) > .5f)
                Say("Detailed fingers is on (Contact tab): it replaces the finger capsules on the breast. Turn it off to use the finger capsules.", SBStyle.Dim);
            Rect b = Inset(Line(26f));
            if (Act(Part(b, 0, 2), "Measure again", "Measure the capsules from the body again, for another outfit or body shape. Your changes stay.", false)) { capView = new C2BoneCapsules.View(who); capSel = -1; }
            GUI.enabled = SBCapsuleEdits.Any(name);
            if (Act(Part(b, 1, 2), "Reset all", "Put every capsule of " + name + " back as measured.", true)) { SBCapsuleEdits.ResetAll(name); capNote = "All capsules of " + name + " are as measured again."; }
            GUI.enabled = true; GUILayout.Space(4f);
            Close();
            if (!capView.Ready) return;

            Open("CAPSULES");
            Rect parts = Inset(Line(26f));
            for (int i = 0; i < CapParts.Length; ++i) if (Chip(Part(parts, i, CapParts.Length), CapParts[i], "Show the capsules of the " + CapParts[i].ToLowerInvariant() + ".", capPart == i)) capPart = i;
            GUILayout.Space(4f);
            capRows.Clear(); for (int i = 0; i < capView.Count; ++i) if (PartOf(i) == capPart) capRows.Add(i);
            if (capRows.Count == 0) Say("None here.", SBStyle.Dim);
            foreach (int i in capRows)
            {
                Rect q = Line(24f); bool chosen = i == capSel; SBCapsuleEdits.Edit e = SBCapsuleEdits.Find(name, capView.Key(i));
                SBStyle.Fill(q, chosen ? SBStyle.Accent : Pointed(q) ? SBStyle.Hover : new Color(0, 0, 0, 0), 4);
                SBStyle.Write(new Rect(q.x + 8f, q.y, q.width - 90f, q.height), capView.Label(i), SBStyle.Label, chosen ? SBStyle.OnAccent : SBStyle.Text);
                string state = e == null || e.Plain ? "" : e.Off ? "off" : "changed";
                SBStyle.Write(new Rect(q.xMax - 84f, q.y, 76f, q.height), state, SBStyle.Small, chosen ? SBStyle.OnAccent : SBStyle.Dim);
                if (GUI.Button(q, Content("", "Choose this capsule to change it."), GUIStyle.none)) { capSel = chosen ? -1 : i; SBCapsuleGizmo.Selected = capSel; }
            }
            Close();

            if (capSel >= 0 && capSel < capView.Count && PartOf(capSel) == capPart) DrawCapsuleEdit(name, capSel);
            DrawCapsuleFiles(name);
        }

        void DrawCapsuleEdit(string name, int i)
        {
            string key = capView.Key(i); SBCapsuleEdits.Edit e = SBCapsuleEdits.Find(name, key) ?? new SBCapsuleEdits.Edit();
            bool ball = capView.Ball(i); int at = ball ? 0 : capEnd;
            float start = capView.Radius(i, 0) * 1000f, finish = capView.Radius(i, 1) * 1000f;
            float measured = at == 1 ? start : at == 2 ? finish : ball ? start : (start + finish) * .5f;
            float thick = at == 1 || ball ? start * e.Scale : at == 2 ? finish * e.ScaleEnd : (start * e.Scale + finish * e.ScaleEnd) * .5f;
            Vector3 off = (at == 1 || ball ? e.Offset : at == 2 ? e.OffsetEnd : (e.Offset + e.OffsetEnd) * .5f) * 1000f;
            Open(capView.Label(i).ToUpperInvariant());
            if (Flip("On", "Off: this capsule touches nothing.", !e.Off)) { SBCapsuleEdits.Get(name, key).Off = !e.Off; SBCapsuleEdits.Changed(name); }
            GUI.enabled = !e.Off;
            if (capView.Straight(i)) Say("Changed in an earlier version, so it keeps its older, simple shape. Reset this capsule to get the one that follows the skin.", SBStyle.Dim);
            if (!ball)
            {
                Rect ends = Inset(Line(26f));
                string[] tips = { "The sliders below move and thicken the whole capsule.", "Only the end nearer the body moves and changes thickness.", "Only the end farther from the body moves and changes thickness." };
                for (int k = 0; k < CapEnds.Length; ++k) if (Chip(Part(ends, k, CapEnds.Length), CapEnds[k], tips[k], capEnd == k)) capEnd = k;
                GUILayout.Space(4f);
            }
            string what = at == 1 ? "the start of the capsule" : at == 2 ? "the end of the capsule" : "the capsule";
            Slide("cap.x", "Move X", "Moves " + what + " along the red line.", off.x, -40f, 40f, 1, "mm", 0f);
            Slide("cap.y", "Move Y", "Moves " + what + " along the green line.", off.y, -40f, 40f, 1, "mm", 0f);
            Slide("cap.z", "Move Z", "Moves " + what + " along the blue line.", off.z, -40f, 40f, 1, "mm", 0f);
            Slide("cap.r", "Thickness", (at == 0 && !ball ? "Radius, the average of both ends. Measured: " : "Radius here. Measured: ") + measured.ToString("F1") + " mm.", thick, Mathf.Max(1f, measured * .25f), Mathf.Max(5f, measured * 3f), 1, "mm", measured);
            if (!ball)
            {
                float half = (at == 1 ? capView.Half(i, 0) : at == 2 ? capView.Half(i, 1) : (capView.Half(i, 0) + capView.Half(i, 1)) * .5f) * 2000f;
                float flat = (at == 1 ? Wide(i, e, 0) : at == 2 ? Wide(i, e, 1) : (Wide(i, e, 0) + Wide(i, e, 1)) * .5f) * 2000f;
                Slide("cap.w", "Flat width", "0: round. More: a box with round edges, this much wider than it is thick. Measured: " + half.ToString("F1") + " mm.", flat, 0f, Mathf.Max(120f, half * 2f), 1, "mm", half);
                if (flat > .5f || e.Turn != 0f) Slide("cap.t", "Turn", "Turns the flat side around the length of the capsule.", e.Turn, -90f, 90f, 0, "°", 0f);
                Slide("cap.s", "Longer at start", "Adds length at the end nearer the body (negative: shorter).", e.Start * 1000f, -40f, 40f, 1, "mm", 0f);
                Slide("cap.e", "Longer at end", "Adds length at the end farther from the body (negative: shorter).", e.End * 1000f, -40f, 40f, 1, "mm", 0f);
            }
            GUI.enabled = true; GUILayout.Space(4f);
            Rect b = Inset(Line(26f));
            GUI.enabled = !e.Plain; if (Act(b, "Reset this capsule", "Put this capsule back as measured.", false)) SBCapsuleEdits.Reset(name, key);
            GUI.enabled = true; GUILayout.Space(4f);
            Close();
        }

        // Half the flat width at an end (0 start, 1 end) with the player's change.
        float Wide(int i, SBCapsuleEdits.Edit e, int end) { return Mathf.Max(0f, capView.Half(i, end) + (end == 0 ? e.Wide : e.WideEnd)); }

        // A value from the capsule sliders.
        void PutCapsule(string id, float value)
        {
            if (capView == null || capSel < 0 || capSel >= capView.Count || capView.Who == null) return;
            SBCapsuleEdits.Edit e = SBCapsuleEdits.Get(capView.Who, capView.Key(capSel)); float m = value * .001f;
            switch (id)
            {
                case "cap.x": PutOffset(e, 0, m); break;
                case "cap.y": PutOffset(e, 1, m); break;
                case "cap.z": PutOffset(e, 2, m); break;
                case "cap.r":
                    float ra = capView.Radius(capSel, 0), rb = capView.Radius(capSel, 1); int at = capView.Ball(capSel) ? 0 : capEnd;
                    if (!(ra > 1e-5f && rb > 1e-5f)) break;
                    if (at == 1) e.Scale = Mathf.Clamp(m / ra, .1f, 10f);
                    else if (at == 2) e.ScaleEnd = Mathf.Clamp(m / rb, .1f, 10f);
                    else if (capView.Ball(capSel)) e.Scale = e.ScaleEnd = Mathf.Clamp(m / ra, .1f, 10f);
                    else
                    {   // Both ends grow alike: the taper stays.
                        float now = (ra * e.Scale + rb * e.ScaleEnd) * .5f, k = m / Mathf.Max(1e-5f, now);
                        e.Scale = Mathf.Clamp(e.Scale * k, .1f, 10f); e.ScaleEnd = Mathf.Clamp(e.ScaleEnd * k, .1f, 10f);
                    }
                    break;
                case "cap.w":
                    if (capView.Ball(capSel)) break;
                    float wa = Wide(capSel, e, 0), wb = Wide(capSel, e, 1), by = m * .5f - (wa + wb) * .5f, half = Mathf.Max(0f, m * .5f);
                    if (capEnd == 1) wa = half; else if (capEnd == 2) wb = half;
                    else if (by < 0f && wa + wb > 1e-5f) { float less = half / ((wa + wb) * .5f); wa *= less; wb *= less; } // narrower: both alike, the taper stays
                    else { wa += by; wb += by; }
                    e.Wide = wa - capView.Half(capSel, 0); e.WideEnd = wb - capView.Half(capSel, 1); break;
                case "cap.t": e.Turn = Mathf.Clamp(value, -90f, 90f); break;
                case "cap.s": e.Start = Mathf.Clamp(m, -.1f, .1f); break;
                case "cap.e": e.End = Mathf.Clamp(m, -.1f, .1f); break;
            }
            SBCapsuleEdits.Changed(capView.Who);
        }

        // Both ends: the whole capsule moves by the difference, a tilt stays.
        void PutOffset(SBCapsuleEdits.Edit e, int axis, float m)
        {
            int at = capView.Ball(capSel) ? 0 : capEnd; m = Mathf.Clamp(m, -.1f, .1f);
            if (capView.Ball(capSel)) { e.Offset[axis] = e.OffsetEnd[axis] = m; return; }
            if (at == 1) e.Offset[axis] = m;
            else if (at == 2) e.OffsetEnd[axis] = m;
            else { float by = m - (e.Offset[axis] + e.OffsetEnd[axis]) * .5f; e.Offset[axis] += by; e.OffsetEnd[axis] += by; }
        }

        void DrawCapsuleFiles(string who)
        {
            if (Event.current.type == EventType.Layout && (capFiles == null || Time.unscaledTime > capFilesAt))
            { capFilesAt = Time.unscaledTime + 5f; try { capFiles = SBCapsuleEdits.Names(); } catch (Exception e) { capFiles = new string[0]; capNote = e.Message; } }
            Open("SAVED CAPSULE SETS");
            Rect r = Inset(Line(26f)); Color was = GUI.backgroundColor; GUI.backgroundColor = SBStyle.Control; GUI.SetNextControlName(FieldPrefix + "cname");
            TextAnchor side = SBStyle.Field.alignment; SBStyle.Field.alignment = TextAnchor.MiddleLeft;
            capName = GUI.TextField(new Rect(r.x, r.y + 2f, r.width - 92f, 22f), capName, 40, SBStyle.Field); SBStyle.Field.alignment = side; GUI.backgroundColor = was;
            string name = SBCapsuleEdits.Clean(capName); bool there = name.Length > 0 && capFiles != null && Array.Exists(capFiles, delegate (string n) { return String.Equals(n, name, StringComparison.OrdinalIgnoreCase); });
            GUI.enabled = name.Length > 0;
            if (Act(new Rect(r.xMax - 86f, r.y, 86f, 26f), there ? "Replace" : "Save", "Keep " + who + "'s capsule changes under this name, to load on any character.", there))
                CapTry(delegate { SBCapsuleEdits.Save(name, who); capNote = "Saved " + name + "."; GUI.FocusControl(null); });
            GUI.enabled = true; GUILayout.Space(4f);
            if (capFiles == null || capFiles.Length == 0) Say("Type a name to save " + who + "'s capsule changes.", SBStyle.Dim);
            for (int i = 0; capFiles != null && i < capFiles.Length; ++i)
            {
                string file = capFiles[i]; Rect q = Line(28f); Over(q); SBStyle.Write(new Rect(q.x + 8f, q.y, q.width - 166f, q.height), file, SBStyle.Label, SBStyle.Text);
                if (Act(new Rect(q.xMax - 152f, q.y + 2f, 66f, 24f), "Load", "Replace " + who + "'s capsule changes with " + file + ".", false))
                    CapTry(delegate { int n = SBCapsuleEdits.Load(file, who); capNote = "Loaded " + file + " on " + who + " (" + n + " capsules changed)."; });
                Rect x = new Rect(q.xMax - 80f, q.y + 2f, 72f, 24f); bool ask = armed == "cdelete " + file;
                SBStyle.Fill(x, ask ? SBStyle.Warn : Pointed(x) ? SBStyle.Hover : SBStyle.Control, 5); SBStyle.Write(x, ask ? "Click again" : "Delete", SBStyle.Center, ask ? SBStyle.OnAccent : SBStyle.Text);
                if (!GUI.Button(x, Content("", "Delete the saved set " + file + ". Characters that loaded it keep their capsules."), GUIStyle.none)) continue;
                if (!ask) { armed = "cdelete " + file; armedUntil = Time.unscaledTime + 3f; } else { armed = null; CapTry(delegate { SBCapsuleEdits.Delete(file); capNote = "Deleted " + file + "."; }); }
            }
            if (!String.IsNullOrEmpty(capNote)) Say(capNote, SBStyle.Dim);
            if (!String.IsNullOrEmpty(SBCapsuleEdits.Problem)) Say(SBCapsuleEdits.Problem, SBStyle.Warn);
            Close();
        }
        void CapTry(Action act) { try { act(); } catch (Exception e) { capNote = "That did not work: " + e.Message; } capFilesAt = 0f; }
    }
}
