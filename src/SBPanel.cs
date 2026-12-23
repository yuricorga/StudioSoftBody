using System;
using System.Collections.Generic;
using System.Globalization;
using KKAPI.Utilities;
using Studio;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

// CustomToolbarButtons is marked obsolete in KKAPI 1.4x, but the overloads it points to are not
// in the KKAPI that ships with current repacks; it still works there.
#pragma warning disable 618

namespace StudioSoftBody
{
    // The Studio Soft Body window, drawn with Unity's immediate GUI (SBStyle is its look). It shows
    // either the global settings or one character's; selecting a character in Studio's workspace
    // turns the window to it, so changes go to that character alone. It floats over Studio, can be moved by its title and resized by its edges,
    // and takes the mouse and keyboard only while the pointer is over it or one of its number
    // boxes is being typed in. A button on Studio's left toolbar and the shortcut show and hide it.
    internal sealed partial class SBPanel : MonoBehaviour, IDisposable
    {
        const int WindowId = SBBuild.WindowId;
        const string FieldPrefix = "sb_";
        static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
        static readonly string[] TabNames = { "Breasts", "Butt", "Thighs", "Contact", "Look", "Paint", "Capsules", "Tools" };

        SBPlugin owner;
        Rect windowRect;
        Vector2 scroll;
        int tab;
        bool ownerEnabled = true, disposed, pointerCapture, typing, shown, placed;
        int closeFrame = -1;

        // Whose settings are shown and changed; null is Global.
        OCIChar scope, lastSelected;
        readonly List<OCIChar> people = new List<OCIChar>();
        bool menu; // the "more" buttons of the card at the top
        string notice;

        KKAPI.Studio.UI.ToolbarToggle toolbar;
        bool toolbarTried;
        Texture2D icon;

        internal static SBPanel Create(SBPlugin plugin)
        {
            GameObject go = new GameObject("Studio Soft Body interface");
            DontDestroyOnLoad(go);
            SBPanel result = go.AddComponent<SBPanel>(); result.owner = plugin;
            return result;
        }

        // Typing in one of the panel's number boxes, or in any Studio text field.
        internal bool TextEntryActive
        {
            get
            {
                if (typing && Shown) return true;
                if (Studio.Studio.IsInstance() && Studio.Studio.Instance.isInputNow) return true;
                EventSystem events = EventSystem.current;
                GameObject focused = events == null ? null : events.currentSelectedGameObject;
                InputField field = focused == null ? null : focused.GetComponent<InputField>();
                return field != null && field.isFocused;
            }
        }

        // The pointer is over the window, or a press that began on it is still held.
        internal bool PointerBlocked
        {
            get
            {
                if (disposed || owner == null || !owner.isActiveAndEnabled) { pointerCapture = false; return false; }
                bool held = Input.GetMouseButton(0) || Input.GetMouseButton(1) || Input.GetMouseButton(2);
                if (!held) pointerCapture = false;
                if (closeFrame == Time.frameCount) return true;
                if (!Shown) return pointerCapture;
                Vector2 mouse = new Vector2(Input.mousePosition.x, Screen.height - Input.mousePosition.y);
                bool over = windowRect.Contains(mouse);
                if (over && (Input.GetMouseButtonDown(0) || Input.GetMouseButtonDown(1) || Input.GetMouseButtonDown(2))) pointerCapture = true;
                return over || pointerCapture;
            }
        }

        internal bool KeyboardBlocked
        {
            get
            {
                if (disposed || owner == null || !owner.isActiveAndEnabled) return false;
                return TextEntryActive || PointerBlocked;
            }
        }

        bool Shown { get { return shown && ownerEnabled && !disposed; } }

        internal void BlockClosingFrame() { closeFrame = Time.frameCount; }
        internal void SetOwnerEnabled(bool value) { ownerEnabled = value; if (!value) { pointerCapture = false; typing = false; } }

        internal void Tick()
        {
            if (disposed || owner == null) return;
            // The shown state is saved; wait for Studio itself before drawing over its loading screen.
            if (KKAPI.Studio.StudioAPI.StudioLoaded) StartTour();
            shown = owner.Visible && KKAPI.Studio.StudioAPI.StudioLoaded;
            if (armed != null && Time.unscaledTime > armedUntil) armed = null;
            if (shown) FollowSelection(); else { typing = false; editId = null; lastSelected = null; people.Clear(); }
            owner.PaintFor = scope;
            if (!toolbarTried && KKAPI.Studio.StudioAPI.InsideStudio) AddToolbarButton();
            if (toolbar != null && toolbar.Value != owner.Visible)
                try { toolbar.SetValue(owner.Visible, false); } catch (Exception e) { Debug.LogWarning("[Studio Soft Body] toolbar: " + e.Message); }
        }

        // A newly selected character becomes the one the window is about.
        void FollowSelection()
        {
            if (Time.frameCount % 5 != 0 && people.Count > 0) return;
            OCIChar selected = SBPlugin.Selected();
            if (selected != null && !ReferenceEquals(selected, lastSelected)) Show(selected);
            lastSelected = selected;
            owner.PanelCharacters(selected, scope, people);
            if (scope != null && !people.Contains(scope)) Show(null);
        }
        internal bool Everyone { get { return scope == null; } } // the Global tab
        void Show(OCIChar character)
        {
            if (ReferenceEquals(scope, character)) return;
            if (editId != null) CommitEdit();
            owner.PaintMode = false; scope = character; menu = false; notice = armed = null;
            if (character != null) owner.FocusCharacter(character);
        }

        void AddToolbarButton()
        {
            toolbarTried = true;
            try
            {
                icon = MakeIcon();
                toolbar = KKAPI.Studio.UI.CustomToolbarButtons.AddLeftToolbarToggle(icon, owner.Visible, delegate (bool on) { if (owner != null && owner.Visible != on) owner.Visible = on; });
            }
            catch (Exception e) { toolbar = null; Debug.LogWarning("[Studio Soft Body] Could not add the toolbar button: " + e.Message); }
        }

        void OnGUI()
        {
            if (!Shown) return;
            GUISkin previous = GUI.skin;
            try
            {
                if (SBStyle.Skin == null) { GUI.skin = IMGUIUtils.SolidBackgroundGuiSkin; SBStyle.Make(); }
                GUI.skin = SBStyle.Skin;
                if (!placed)
                {
                    placed = true;
                    float h = Mathf.Min(660f, Screen.height - 140f);
                    // Left of Studio's workspace list, which sits at the right edge.
                    windowRect = new Rect(Mathf.Max(80f, Screen.width - 890f - (SBBuild.Test ? 420f : 0f)), 90f, 410f, Mathf.Max(340f, h));
                }
                windowRect = GUILayout.Window(WindowId, windowRect, DrawWindow, GUIContent.none, SBStyle.WindowStyle);
                // Keep at least the title on screen.
                windowRect.width = Mathf.Clamp(windowRect.width, 360f, Mathf.Max(360f, Screen.width));
                windowRect.height = Mathf.Clamp(windowRect.height, 300f, Mathf.Max(300f, Screen.height));
                windowRect.x = Mathf.Clamp(windowRect.x, 60f - windowRect.width, Screen.width - 60f);
                windowRect.y = Mathf.Clamp(windowRect.y, 0f, Screen.height - 30f);
            }
            finally { GUI.skin = previous; }
        }

        void DrawWindow(int id)
        {
            // See-through: only the backgrounds take the opacity; text and controls stay solid.
            SBStyle.Fill(new Rect(0f, 0f, windowRect.width, windowRect.height), Clear(SBStyle.Window), 8);
            // A number box left by clicking elsewhere keeps what was typed.
            string focused = GUI.GetNameOfFocusedControl();
            if (editId != null && focused != FieldPrefix + editId) CommitEdit();
            typing = !String.IsNullOrEmpty(focused) && focused.StartsWith(FieldPrefix, StringComparison.Ordinal);

            DrawTitle();
            DrawScopes();
            DrawWho(); Point(Spot.Who);
            DrawTabs();
            scroll = GUILayout.BeginScrollView(scroll, false, false);
            GUILayout.BeginVertical(SBStyle.Page);
            switch (tab)
            {
                case 0: DrawFeel(); break;
                case 1: DrawPart(SB.Butt); break;
                case 2: DrawPart(SB.Thighs); break;
                case 3: DrawContact(); break;
                case 4: DrawLook(); break;
                case 5: DrawPaint(); break;
                case 6: DrawCapsules(); break;
                default: DrawTools(); break;
            }
            GUILayout.EndVertical();
            GUILayout.EndScrollView();
            DrawTour();

            DrawTip();
            windowRect = IMGUIUtils.DragResizeEatWindow(id, windowRect);
        }

        void DrawTitle()
        {
            Rect r = Line(24f);
            SBStyle.Write(new Rect(r.x + 2f, r.y, 90f, r.height), SBBuild.Title, SBStyle.Title, SBStyle.Text);
            SBStyle.Write(new Rect(r.x + 84f, r.y + 2f, 60f, r.height), SBPlugin.Version, SBStyle.Small, SBStyle.Dim);
            if (Chip(new Rect(r.xMax - 54f, r.y, 24f, 22f), "?", "Show or hide the explanation under every setting. Pointing at a setting's name shows it too.", ShowDescriptions)) owner.panelDescriptions.Value = !ShowDescriptions;
            if (Chip(new Rect(r.xMax - 26f, r.y, 24f, 22f), "×", "Hide the panel (" + owner.ShortcutLabel + " or the toolbar button shows it again).", false)) owner.Visible = false;
            GUILayout.Space(6f);
        }

        // Global, then the characters: who the settings below belong to.
        void DrawScopes()
        {
            float width = windowRect.width - 22f, x = 0f; int lines = 1;
            for (int i = -1; i < people.Count; ++i) { float w = ScopeWidth(i, width); if (x > 0f && x + w > width) { x = 0f; lines++; } x += w + 6f; }
            Rect area = Line(lines * 30f - 4f); x = 0f; float y = area.y;
            OCIChar pick = scope;
            for (int i = -1; i < people.Count; ++i)
            {
                float w = ScopeWidth(i, width); if (x > 0f && x + w > width) { x = 0f; y += 30f; }
                OCIChar who = i < 0 ? null : people[i]; bool on = ReferenceEquals(who, scope), active = who != null && owner.IsCharacterActive(who);
                Rect r = new Rect(area.x + x, y, w, 26f); x += w + 6f;
                SBStyle.Fill(r, on ? SBStyle.Accent : Pointed(r) ? SBStyle.Hover : SBStyle.Control, 12);
                if (active) SBStyle.Fill(new Rect(r.x + 11f, r.y + 9f, 8f, 8f), on ? SBStyle.OnAccent : SBStyle.Accent, 4);
                SBStyle.Write(new Rect(r.x + (active ? 12f : 0f), r.y, r.width - (active ? 12f : 0f), r.height), ScopeName(i), SBStyle.Center, on ? SBStyle.OnAccent : SBStyle.Text);
                if (GUI.Button(r, Content("", who == null ? "Settings every character uses, unless one was changed on the character." : active ? "Soft body is on. Changes here are for this character only." : "Soft body is off. Changes here are for this character only."), GUIStyle.none)) pick = who;
            }
            if (!ReferenceEquals(pick, scope)) { Show(pick); GUIUtility.ExitGUI(); }
            GUILayout.Space(8f);
        }
        string ScopeName(int i) { return i < 0 ? "Global" : Short(SBPlugin.Name(people[i]), 20); }
        float ScopeWidth(int i, float most)
        { return Mathf.Min(most, SBStyle.Center.CalcSize(Content(ScopeName(i), null)).x + 26f + (i >= 0 && owner.IsCharacterActive(people[i]) ? 12f : 0f)); }

        // The card about whoever the settings belong to.
        void DrawWho()
        {
            Open(null);
            Rect r = Line(24f);
            if (scope == null)
            {
                SBStyle.Write(new Rect(r.x + 8f, r.y, r.width - 50f, r.height), "Global settings", SBStyle.Bold, SBStyle.Text);
                if (Chip(new Rect(r.xMax - 34f, r.y + 1f, 30f, 22f), "•••", "More", menu)) { menu = !menu; GUIUtility.ExitGUI(); }
                int own = 0; foreach (OCIChar c in people) if (owner.Store.Find(c).OwnCount > 0) own++;
                Say(own == 0 ? "Every character uses these. Select a character to change only that one." : "Every character uses these, except for what " + (own == 1 ? "one character has" : own + " characters have") + " changed.", SBStyle.Dim);
                if (menu)
                {
                    Rect b = Inset(Line(26f)); bool did = false;
                    if (Act(Part(b, 0, 2), "Reset to defaults", "Put every global setting back to its default. Characters keep what was changed on them.", true))
                    { for (int i = 0; i < (int)SB.Count; ++i) owner.Set(null, (SB)i, SBField.All[i].Default); did = true; }
                    GUI.enabled = owner.IsActive;
                    if (Act(Part(b, 1, 2), "Turn all off", "Turn the soft body off for every character and show their original meshes.", false)) { owner.DisableCharacter("Disabled all characters; original meshes restored."); did = true; }
                    GUI.enabled = true; GUILayout.Space(4f);
                    if (did) { menu = false; GUIUtility.ExitGUI(); }
                }
            }
            else
            {
                bool on = owner.IsCharacterActive(scope); int count = owner.Store.Find(scope).OwnCount;
                SBStyle.Write(new Rect(r.x + 8f, r.y, r.width - 134f, r.height), SBPlugin.Name(scope), SBStyle.Bold, SBStyle.Text);
                SBStyle.Write(new Rect(r.xMax - 104f, r.y, 58f, r.height), "Soft body", SBStyle.Small, SBStyle.Dim);
                GUI.enabled = SBInputGuard.Ready;
                Pill(new Rect(r.xMax - 42f, r.y + 2f, 38f, 20f), on);
                if (GUI.Button(new Rect(r.xMax - 108f, r.y, 108f, r.height), Content("", "Turn the soft body on or off for this character. Two characters can be on at once."), GUIStyle.none))
                {
                    notice = null;
                    if (on) owner.DisableCharacter(scope); else if (!owner.EnableCharacter(scope)) notice = owner.StatusLine;
                    GUIUtility.ExitGUI();
                }
                GUI.enabled = true;
                Rect line = Line(18f); SBStyle.Write(new Rect(line.x + 8f, line.y, line.width - 8f, line.height), owner.BodyLine(scope), SBStyle.Small, SBStyle.Dim);
                Say(Compact(SBInputGuard.Ready ? notice : SBInputGuard.Status), SBStyle.Warn);
                Rect t = Line(24f);
                if (count > 0) SBStyle.Fill(new Rect(t.x + 8f, t.y + 9f, 6f, 6f), SBStyle.Accent, 3);
                SBStyle.Write(new Rect(t.x + (count > 0 ? 20f : 8f), t.y, t.width - 60f, t.height), count == 0 ? "Uses the global settings" : count == 1 ? "1 own setting, the rest are global" : count + " own settings, the rest are global", SBStyle.Small, count > 0 ? SBStyle.Text : SBStyle.Dim);
                if (Chip(new Rect(t.xMax - 34f, t.y + 1f, 30f, 22f), "•••", "More", menu)) { menu = !menu; GUIUtility.ExitGUI(); }
                if (menu)
                {
                    bool did = false; GUILayout.Space(4f);
                    Rect b = Inset(Line(26f)); GUI.enabled = count > 0;
                    if (Act(Part(b, 0, 2), "Use global for all", "Forget everything changed on this character, their painted map too.", true)) { owner.Store.Remove(scope); did = true; }
                    if (Act(Part(b, 1, 2), "Make these global", "Every character gets what was changed on this one, unless they have their own. A painted map stays with this character.", true)) { MakeGlobal(); did = true; }
                    GUI.enabled = true;
                    foreach (OCIChar other in people)
                        if (!ReferenceEquals(other, scope) && owner.Store.Find(other).OwnCount > 0)
                        {
                            GUILayout.Space(4f);
                            if (Act(Inset(Line(26f)), "Copy from " + Short(SBPlugin.Name(other), 30), "Give this character the same own settings and painted map.", true)) { owner.Store.Edit(scope).CopyFrom(owner.Store.Find(other)); did = true; }
                        }
                    GUILayout.Space(4f);
                    if (did) { menu = false; GUIUtility.ExitGUI(); }
                }
            }
            Close();
        }
        void MakeGlobal()
        {
            SBCharacter mine = owner.Store.Edit(scope);
            for (int i = 0; i < (int)SB.Count; ++i) if (mine.Own((SB)i)) { owner.Set(null, (SB)i, mine.Value((SB)i)); mine.UseGlobal((SB)i); }
        }

        void DrawTabs()
        {
            Rect r = Line(28f);
            SBStyle.Fill(new Rect(r.x, r.yMax - 1f, r.width, 1f), SBStyle.Control, 0);
            float words = 0f; foreach (string name in TabNames) words += SBStyle.Center.CalcSize(new GUIContent(name)).x;
            float room = (r.width - words) / TabNames.Length, at = r.x; // as wide as their names need
            for (int i = 0; i < TabNames.Length; ++i)
            {
                Rect t = new Rect(at, r.y, SBStyle.Center.CalcSize(new GUIContent(TabNames[i])).x + room, r.height); at = t.xMax;
                SBStyle.Write(t, TabNames[i], SBStyle.Center, i == tab || Pointed(t) ? SBStyle.Text : SBStyle.Dim);
                if (i == tab) SBStyle.Fill(new Rect(t.x + 4f, t.yMax - 3f, t.width - 8f, 3f), SBStyle.Accent, 1);
                if (GUI.Button(t, GUIContent.none, GUIStyle.none) && tab != i) { Turn(i); GUIUtility.ExitGUI(); }
                if (i == 2) Point(Spot.Parts, new Rect(r.x, r.y, at - r.x, r.height)); // breasts, butt, thighs
            }
            GUILayout.Space(8f);
        }

        void Turn(int to)
        { if (editId != null) CommitEdit(); tab = to; scroll = Vector2.zero; if (to != 5) owner.PaintMode = false; }

        void DrawFeel()
        {
            bool contact = owner.Get(scope, SB.ContactOnly) > .5f, on = Breasts;
            Open("SIMULATE"); Switch(SB.Breasts);
            GUI.enabled = on; int picked = Choice(SB.ContactOnly, contact ? 0 : 1, "Only when touched", "Always", null);
            if (picked >= 0) owner.Set(scope, SB.ContactOnly, picked == 0 ? 1f : 0f);
            Close();
            Open("SKIN"); Slide(SB.Elasticity); Slide(SB.Support); Slide(SB.Core); Slide(SB.Limit); Slide(SB.DentSpread); Close();
            Open("NIPPLES"); Slide(SB.NippleHardness); Slide(SB.NipplePull); Close();
            Open("MOVEMENT"); Slide(SB.Frequency); Slide(SB.Settling); Slide(SB.Bulk); Slide(SB.OnePiece); Close();
            Open("WEIGHT");
            if (contact) Say("Gravity and damping act only with Simulate: Always.", SBStyle.Dim);
            GUI.enabled = on && !contact; Slide(SB.Gravity); Slide(SB.Damping); GUI.enabled = true;
            Close();
        }
        // Whether the breasts are simulated at all: what only they use is grey without them.
        bool Breasts { get { return owner.Get(scope, SB.Breasts) > .5f; } }

        // Butt or thighs: the same settings for both (SB).
        void DrawPart(SB first)
        {
            int f = (int)first; bool on = owner.Get(scope, first) > .5f;
            Open("SIMULATE"); Switch(first); Close();
            GUI.enabled = on;
            Open("SKIN"); Slide((SB)(f + 1)); Slide((SB)(f + 2)); Slide((SB)(f + 8)); Close();
            Open("JIGGLE"); Slide((SB)(f + 3)); if (first == SB.Thighs) Slide(SB.ThighsReach); for (int i = 4; i < 8; ++i) Slide((SB)(f + i)); Close();
            GUI.enabled = true;
            Say("What may touch is on the Contact tab, the same as for the breasts.", SBStyle.Dim);
        }

        void DrawContact()
        {
            Open("COLLIDE WITH"); Switch(SB.BodyContact); Switch(SB.HandContact); Switch(SB.EnvironmentContact); Close(); Point(Spot.Touch);
            bool on = Breasts;
            Open("HANDS AND ITEMS"); Switch(SB.OwnArms); GUI.enabled = on; Switch(SB.HandsReach); GUI.enabled = false; Switch(SB.DetailedFingers); GUI.enabled = true;
            Say("Under maintenance: it comes back in a later update.", SBStyle.Warn); Slide(SB.PropGrip); Close();
            Open("MOUTH"); GUI.enabled = on;
            if (on && !owner.mouthContact.Value)
            {
                Say("Suction does nothing now: it needs Mouth shapes, which is off for the whole scene.", SBStyle.Warn);
                if (Act(Inset(Line(26f)), "Turn on Mouth shapes", "Lips and open mouths of other characters touch with their real shape, in the whole scene.", false)) owner.mouthContact.Value = true;
                GUILayout.Space(4f);
            }
            Switch(SB.SuctionOn); Slide(SB.Suction);
            Close();
            Open("LEFT AND RIGHT BREAST");
            Switch(SB.Separation);
            if (on && owner.SimulatedCharacters >= 2 && owner.Get(scope, SB.Separation) > .5f)
            {
                Say(owner.multiBreastCollision ? "In use with two characters: it costs performance and can make the breasts shake where the two touch." :
                    "Paused while two characters are on: it would cost performance and can make the breasts shake where the two touch.", SBStyle.Warn);
                Rect b = Inset(Line(26f));
                if (Act(Part(b, 0, 2), owner.multiBreastCollision ? "Pause it" : "Use it anyway", "For as long as both characters are on.", false)) owner.multiBreastCollision = !owner.multiBreastCollision;
                GUILayout.Space(4f);
            }
            Slide(SB.SeparationGap); Slide(SB.SeparationStrength); GUI.enabled = true;
            Close();
            if (scope != null) return;
            Open("WHOLE SCENE");
            Option(owner.mouthContact, "Mouth shapes", "Another character's lips and open mouth touch with their real shape, following every expression. Off: the whole head is one round shape.");
            Option(owner.characterCapsules, "Characters as simple shapes", "Other characters touch as simple shapes along their bones, at almost no cost. Off: their exact meshes are used, which is slow and can make the soft body lag.");
            Close();
        }

        void DrawLook()
        {
            bool on = Breasts;
            Open("SKIN DETAIL"); GUI.enabled = on;
            int picked = Choice(SB.SkinDetail, SBPlugin.Parts(owner.Get(scope, SB.SkinDetail)) / 2, "Body mesh", "x2", "x4");
            if (picked >= 0) owner.Set(scope, SB.SkinDetail, picked * 2f);
            GUI.enabled = true; Close();
            Open("SHAPE"); Switch(SB.SmoothDents); Switch(SB.Garments); Switch(SB.Skirts); GUI.enabled = on; Switch(SB.SmallVolume); GUI.enabled = true; Close();
        }

        void DrawTools()
        {
            Open("PANEL");
            Slide("opacity", "Background", "How solid the panel's background is. Lower lets the scene show through; text stays readable.", Opacity * 100f, 20f, 100f, 0, "%", 100f);
            GUILayout.Space(4f); Rect again = Inset(Line(26f)); bool tutorial = Act(again, "Show tutorial", "The short tour of this panel, as at the first start of this version.", false); Point(Spot.Again); GUILayout.Space(4f);
            Close();
            if (tutorial) GoTour(0);
            Open("INSPECTION");
            if (Flip("Inspection", "Lets you pause and step the soft body and see what it works with. On the Global tab: every character with the soft body on; on a character's tab: only that one. Animation, FK and IK keep working.", owner.DiagnosticMode)) owner.DiagnosticMode = !owner.DiagnosticMode;
            GUI.enabled = owner.DiagnosticMode;
            if (Flip("Wireframe", "Draw everything that is simulated: breasts, butt, thighs and skirt, each while it is switched on.", owner.DiagnosticShowMesh)) owner.DiagnosticShowMesh = !owner.DiagnosticShowMesh;
            if (Flip("Pins", "Draw the points that hold the breasts, butt, thighs and skirt to the body.", owner.DiagnosticShowPins)) owner.DiagnosticShowPins = !owner.DiagnosticShowPins;
            if (Flip("Contact shapes", "Draw everything they can touch: hands, arms, bodies, items, floors and rooms. What is switched off on the Contact tab is not there.", owner.DiagnosticShowColliders)) owner.DiagnosticShowColliders = !owner.DiagnosticShowColliders;
            if (Flip("Hide what is behind", "Draw only the lines you could see: not those behind the body, a hand or an item, or on the far side of a breast. Off: they show through everything.", owner.DiagnosticHideBehind)) owner.DiagnosticHideBehind = !owner.DiagnosticHideBehind;
            if (owner.DiagnosticMode) Say("Cyan: breasts, butt, thighs. Blue: skirt. Yellow: pins. Pink: hands and bodies, pale while too far away to touch. Green: items and rooms. Red: mouths. Orange: paused.", SBStyle.Dim);
            GUILayout.Space(4f);
            Rect b = Inset(Line(26f));
            GUI.enabled = owner.BodyDeformation && owner.DiagnosticMode;
            if (Act(Part(b, 0, 3), owner.DiagnosticPaused ? "Run" : "Pause", "Freezes the soft body, not Studio.", false)) owner.DiagnosticPaused = !owner.DiagnosticPaused;
            GUI.enabled = owner.BodyDeformation && owner.DiagnosticMode && owner.DiagnosticPaused;
            if (Act(Part(b, 1, 3), "One step", "Move the paused soft body on by one frame.", false)) owner.DiagnosticStep();
            GUI.enabled = owner.IsActive;
            if (Act(Part(b, 2, 3), "Restart", "Start the active characters again from their current pose.", false)) owner.RestartInspection();
            GUI.enabled = true; GUILayout.Space(4f);
            Close();
            if (C2JellyCompat.Present)
            {
                Open("OTHER PLUGINS");
                GUI.enabled = C2JellyCompat.CanLayer;
                if (Flip("Jelly jiggle underneath", "IsvratEverythingJellyPhysic keeps jiggling a character (butt, thighs, belly...) while the soft body is on for her, and the soft body's deformation goes on top. Her breasts are the soft body's alone: its breast physics turns off for her and comes back when the soft body lets her go (its saved Breasts setting is not changed). Off: it pauses on her completely until the soft body lets her go.", owner.JellyLayer)) owner.JellyLayer = !owner.JellyLayer;
                GUI.enabled = true;
                Close();
            }
            Open("BANK FILE");
            Say("The shared painted map, with a copy of the global settings.", SBStyle.Dim);
            Rect f = Inset(Line(26f));
            if (Act(Part(f, 0, 2), "Save", "Write the shared map to its file now.", false)) owner.SavePaint();
            if (Act(Part(f, 1, 2), "Load", "Read the map and a custom bank from disk and restart the active characters.", true)) owner.ReloadBakedMesh();
            GUILayout.Space(6f); Say(Compact(owner.MaterialLine), SBStyle.Dim);
            Close();
            Open("STATUS");
            Say(Compact(SBInputGuard.Ready ? owner.StatusLine : SBInputGuard.Status), SBStyle.Text);
            Say(Compact(owner.CohortLine), SBStyle.Dim); Say(Compact(owner.DiagnosticLine), SBStyle.Dim); Say(Compact(owner.SkinSummary), SBStyle.Dim);
            Close();
        }

        static string Compact(string value)
        {
            if (String.IsNullOrEmpty(value)) return "";
            return value.Replace('\r', ' ').Replace('\n', ' ').Trim();
        }
        static string Short(string value, int maximum)
        { return value == null ? "" : value.Length <= maximum ? value : value.Substring(0, maximum - 3) + "..."; }

        // A soft ball with a dent, in Studio's toolbar size.
        static Texture2D MakeIcon()
        {
            const int size = 32;
            Texture2D t = new Texture2D(size, size, TextureFormat.ARGB32, false);
            Color clear = new Color(0, 0, 0, 0), body = SBBuild.Test ? new Color(.98f, .60f, .22f) : new Color(.30f, .78f, .76f), shade = SBBuild.Test ? new Color(.55f, .27f, .08f) : new Color(.12f, .42f, .44f), light = new Color(.85f, .97f, .95f);
            for (int y = 0; y < size; ++y)
                for (int x = 0; x < size; ++x)
                {
                    float px = x + .5f, py = y + .5f;
                    float dx = px - 16f, dy = py - 14.5f;
                    float r = Mathf.Sqrt(dx * dx + dy * dy);
                    // A finger pressing in from the upper right.
                    float fx = px - 25f, fy = py - 24f;
                    bool dent = Mathf.Sqrt(fx * fx + fy * fy) < 7.5f;
                    Color c = clear;
                    if (r < 12.5f && !dent)
                    {
                        float k = Mathf.Clamp01((dx * -.5f + dy * .6f) / 12.5f * .5f + .5f);
                        c = Color.Lerp(shade, body, k);
                        if (Mathf.Sqrt((px - 11.5f) * (px - 11.5f) + (py - 19.5f) * (py - 19.5f)) < 3f) c = light;
                        c.a = Mathf.Clamp01(12.5f - r);
                    }
                    t.SetPixel(x, y, c);
                }
            t.Apply();
            return t;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true; pointerCapture = false; typing = false;
            if (toolbar != null) try { toolbar.Dispose(); } catch { }
            toolbar = null;
            Destroy(gameObject);
        }
    }
}
