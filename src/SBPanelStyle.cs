using System.Collections.Generic;
using UnityEngine;

namespace StudioSoftBody
{
    // How the panel looks: its colours, text styles and the few shapes it is drawn with. All
    // shapes are white textures made once and tinted when drawn.
    internal static class SBStyle
    {
        internal static readonly Color Window = new Color(.075f, .086f, .105f), Card = new Color(.122f, .137f, .163f), Control = new Color(.205f, .228f, .266f),
            Hover = new Color(.27f, .30f, .345f), Accent = SBBuild.Test ? new Color(.98f, .60f, .22f) : new Color(.25f, .76f, .72f), Text = new Color(.91f, .93f, .95f), Dim = new Color(.60f, .65f, .70f),
            Warn = new Color(.95f, .75f, .42f), OnAccent = new Color(.04f, .13f, .13f), Knob = new Color(.95f, .97f, .98f);

        internal static GUISkin Skin;
        internal static GUIStyle Label, Bold, Title, Small, Note, Caption, Center, Field, Page, Section, SliderTrack, SliderKnob, WindowStyle, Tip, Lesson;
        internal static Texture2D Reset;
        static readonly Dictionary<int, GUIStyle> round = new Dictionary<int, GUIStyle>();

        // Called inside OnGUI, with the skin to take the font from.
        internal static void Make()
        {
            if (Skin != null) return;
            Skin = Object.Instantiate(GUI.skin); Skin.hideFlags = HideFlags.HideAndDontSave;
            Label = Words(13, TextAnchor.MiddleLeft);
            Bold = Words(14, TextAnchor.MiddleLeft); Bold.fontStyle = FontStyle.Bold;
            Title = Words(15, TextAnchor.MiddleLeft); Title.fontStyle = FontStyle.Bold;
            Small = Words(11, TextAnchor.MiddleLeft);
            Note = Words(11, TextAnchor.UpperLeft); Note.wordWrap = true; Note.padding = new RectOffset(8, 8, 1, 5);
            Caption = Words(10, TextAnchor.MiddleLeft); Caption.fontStyle = FontStyle.Bold;
            Center = Words(12, TextAnchor.MiddleCenter);
            Tip = new GUIStyle(Note) { padding = new RectOffset(9, 9, 7, 8) };
            Lesson = new GUIStyle(Note) { fontSize = 12, padding = new RectOffset(8, 8, 2, 8) };
            Field = Words(12, TextAnchor.MiddleRight); Field.padding = new RectOffset(4, 5, 0, 0); Field.border = new RectOffset(4, 4, 4, 4);
            Field.normal.background = Field.hover.background = Field.focused.background = Field.active.background = Shape(4, Color.white);
            Field.normal.textColor = Field.hover.textColor = Field.focused.textColor = Field.active.textColor = Text;
            Page = new GUIStyle { padding = new RectOffset(0, 6, 0, 6) };
            Section = new GUIStyle { padding = new RectOffset(6, 6, 6, 6), margin = new RectOffset(0, 0, 0, 8), border = new RectOffset(7, 7, 7, 7) };
            Section.normal.background = Shape(7, Color.white);
            WindowStyle = new GUIStyle { padding = new RectOffset(12, 8, 10, 12) };
            // The slider's own drawing is replaced; these only give it its size.
            SliderTrack = new GUIStyle { fixedHeight = 20f }; SliderKnob = new GUIStyle { fixedWidth = 12f, fixedHeight = 20f };
            GUIStyle thumb = new GUIStyle { fixedWidth = 6f, border = new RectOffset(3, 3, 3, 3), name = "verticalscrollbarthumb" };
            thumb.normal.background = thumb.hover.background = thumb.active.background = Shape(3, new Color(.36f, .40f, .45f));
            Skin.verticalScrollbar = new GUIStyle { fixedWidth = 6f, margin = new RectOffset(2, 0, 0, 0), name = "verticalscrollbar" };
            Skin.verticalScrollbarThumb = thumb;
            Skin.verticalScrollbarUpButton = new GUIStyle { name = "verticalscrollbarupbutton" };
            Skin.verticalScrollbarDownButton = new GUIStyle { name = "verticalscrollbardownbutton" };
            Skin.scrollView = new GUIStyle { name = "scrollview" };
            Skin.settings.cursorColor = Accent; Skin.settings.selectionColor = new Color(Accent.r, Accent.g, Accent.b, .35f);
            Reset = MakeReset();
        }

        static GUIStyle Words(int size, TextAnchor anchor)
        { return new GUIStyle { font = GUI.skin.font, fontSize = size, alignment = anchor, clipping = TextClipping.Clip, richText = false }; }

        // A filled rectangle with round corners (radius 0: square).
        internal static void Fill(Rect r, Color color, int radius)
        {
            if (Event.current.type != EventType.Repaint) return;
            GUIStyle s;
            if (!round.TryGetValue(radius, out s))
            { s = new GUIStyle { border = new RectOffset(radius, radius, radius, radius) }; s.normal.background = Shape(radius, Color.white); round[radius] = s; }
            Color was = GUI.backgroundColor; GUI.backgroundColor = color; s.Draw(r, false, false, false, false); GUI.backgroundColor = was;
        }
        internal static void Write(Rect r, string text, GUIStyle style, Color color)
        {
            if (Event.current.type != EventType.Repaint) return;
            style.normal.textColor = color; style.Draw(r, text, false, false, false, false);
        }
        internal static void Picture(Rect r, Texture2D texture, Color color)
        { Color was = GUI.color; GUI.color = color; GUI.DrawTexture(r, texture); GUI.color = was; }

        static Texture2D Shape(int radius, Color color)
        {
            int size = radius * 2 + 2; Texture2D t = Blank(size);
            for (int y = 0; y < size; ++y)
                for (int x = 0; x < size; ++x)
                {
                    float px = x + .5f, py = y + .5f;
                    float dx = Mathf.Max(radius - px, px - (size - radius), 0f), dy = Mathf.Max(radius - py, py - (size - radius), 0f);
                    color.a = radius == 0 ? 1f : Mathf.Clamp01(radius - Mathf.Sqrt(dx * dx + dy * dy) + .5f); t.SetPixel(x, y, color);
                }
            t.Apply(); return t;
        }
        // Kept when Studio unloads what a scene no longer uses.
        static Texture2D Blank(int size)
        { return new Texture2D(size, size, TextureFormat.ARGB32, false) { hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp }; }

        // An arrow going back round: an open ring with a head at its top.
        static Texture2D MakeReset()
        {
            const int size = 14, fine = 4; Texture2D t = Blank(size);
            for (int y = 0; y < size; ++y)
                for (int x = 0; x < size; ++x)
                {
                    int hits = 0;
                    for (int i = 0; i < fine * fine; ++i)
                    {
                        float px = x + (i % fine + .5f) / fine - 7f, py = y + (i / fine + .5f) / fine - 6.5f;
                        float r = Mathf.Sqrt(px * px + py * py), angle = Mathf.Atan2(py, px) * Mathf.Rad2Deg;
                        bool ring = r > 4.1f && r < 5.6f && !(angle > 95f && angle < 165f);
                        float along = px + 3.6f; bool head = along > 0f && along < 4.2f && Mathf.Abs(py - 4.85f) < along * .7f;
                        if (ring || head) hits++;
                    }
                    t.SetPixel(x, y, new Color(1f, 1f, 1f, hits / (float)(fine * fine)));
                }
            t.Apply(); return t;
        }
    }
}
