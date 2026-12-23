using System;
using UnityEngine;

namespace StudioSoftBody
{
    // The tutorial: a card at the foot of the panel with a few short steps. Each turns to the tab it
    // is about and frames what it means; the panel works as always meanwhile. It opens by itself at
    // the first start of a version that has a new one (TourOf), and from the Tools tab at any time.
    internal sealed partial class SBPanel
    {
        internal const string TourOf = "0.4.13"; // the version these steps are for: a new one is shown once to everybody

        enum Spot { None, Who, Parts, Touch, Again }
        sealed class Step
        {
            internal readonly string Title, Text; internal readonly int Tab; internal readonly Spot Spot; internal readonly SB Row;
            // tab -1: whichever is open. row: a switch to frame (SB.Count: none).
            internal Step(string title, string text, int tab, Spot spot, SB row) { Title = title; Text = text; Tab = tab; Spot = spot; Row = row; }
        }
        static readonly Step[] Steps = {
            new Step("Welcome to Soft Body " + TourOf, "A short tour of this panel and what is new. {key} or the button on Studio's left toolbar shows and hides the panel.", -1, Spot.None, SB.Count),
            new Step("Turn it on", "Select a character in Studio. This card then shows that character, with the Soft body switch. What you change is for that character only; Global is for everyone.", -1, Spot.Who, SB.Count),
            new Step("Choose what is soft", "New: breasts, butt and thighs each have a tab with their own switch at the top. Butt and thighs start off. Turn on only what you want: less is faster.", 0, Spot.Parts, SB.Breasts),
            new Step("Skirts", "New: skirts can hang like cloth and lie on the body, the ground and furniture. They start off: this switch turns them on.", 4, Spot.None, SB.Skirts),
            new Step("What may touch", "Bodies, hands, and items with the ground. Switch one off and it passes through the soft skin and the skirt.", 3, Spot.Touch, SB.Count),
            new Step("That's all", "Point at a setting's name to read what it does, or click ? at the top to show every explanation. This button starts the tutorial again.", 7, Spot.Again, SB.Count)
        };
        int tour = -1; bool toured; // the step shown (-1: none), and whether this start already had its look

        // Every frame once Studio has loaded.
        void StartTour()
        {
            if (tour >= 0 && !owner.Visible) Toured(); // closed instead of skipped: it waits for the panel, but not for the next start
            if (toured) return;
            toured = true;
            if (owner.tutorialSeen.Value != TourOf) { owner.Visible = true; tour = 0; }
        }
        void Toured() { if (owner.tutorialSeen.Value != TourOf) owner.tutorialSeen.Value = TourOf; }
        // Past the last step it is over and the first tab opens; -1 skips it where it is.
        void GoTour(int to)
        {
            if (to >= 0 && to < Steps.Length) { tour = to; if (Steps[to].Tab >= 0) Turn(Steps[to].Tab); }
            else { tour = -1; Toured(); if (to > 0) Turn(0); }
            GUIUtility.ExitGUI();
        }

        void DrawTour()
        {
            if (tour < 0) return;
            Step s = Steps[tour]; bool last = tour == Steps.Length - 1;
            GUILayout.Space(8f);
            Open(null);
            Rect r = Line(24f); SBStyle.Fill(new Rect(r.x, r.y + 4f, 3f, r.height - 8f), SBStyle.Accent, 1);
            SBStyle.Write(new Rect(r.x + 8f, r.y, r.width - 60f, r.height), s.Title, SBStyle.Bold, SBStyle.Text);
            SBStyle.Write(new Rect(r.xMax - 40f, r.y, 36f, r.height), tour + 1 + " / " + Steps.Length, SBStyle.Small, SBStyle.Dim);
            string text = s.Text.Replace("{key}", owner.ShortcutLabel);
            r = GUILayoutUtility.GetRect(Content(text, null), SBStyle.Lesson, GUILayout.ExpandWidth(true)); SBStyle.Write(r, text, SBStyle.Lesson, SBStyle.Text);
            Rect b = Inset(Line(26f)); int go = tour;
            if (!last && Chip(Part(b, 0, 3), "Skip tutorial", "Tools > Show tutorial shows it again.", false)) go = -1;
            if (tour > 0 && Chip(Part(b, 1, 3), "Back", null, true)) go = tour - 1;
            Rect next = Part(b, 2, 3); SBStyle.Fill(next, Pointed(next) ? Color.Lerp(SBStyle.Accent, Color.white, .2f) : SBStyle.Accent, 5);
            SBStyle.Write(next, tour == 0 ? "Start" : last ? "Done" : "Next", SBStyle.Center, SBStyle.OnAccent);
            if (GUI.Button(next, GUIContent.none, GUIStyle.none)) go = tour + 1;
            Close();
            if (go != tour) GoTour(go);
        }

        // Frames what the step is about, right after it was drawn.
        void Point(Spot spot) { if (tour >= 0 && Steps[tour].Spot == spot && Event.current.type == EventType.Repaint) Frame(GUILayoutUtility.GetLastRect()); }
        void Point(Spot spot, Rect r) { if (tour >= 0 && Steps[tour].Spot == spot) Frame(r); }
        void Point(SB row, Rect r) { if (tour >= 0 && row != SB.Count && Steps[tour].Row == row) Frame(r); }
        static void Frame(Rect r)
        {
            Color c = SBStyle.Accent; c.a = .7f + .3f * Mathf.Sin(Time.unscaledTime * 4f);
            SBStyle.Fill(new Rect(r.x, r.y, r.width, 2f), c, 0); SBStyle.Fill(new Rect(r.x, r.yMax - 2f, r.width, 2f), c, 0);
            SBStyle.Fill(new Rect(r.x, r.y + 2f, 2f, r.height - 4f), c, 0); SBStyle.Fill(new Rect(r.xMax - 2f, r.y + 2f, 2f, r.height - 4f), c, 0);
        }
    }
}
