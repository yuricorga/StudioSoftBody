using System;
using System.Globalization;
using KKAPI.Utilities;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

// CustomToolbarButtons is marked obsolete in KKAPI 1.4x, but the overloads it points to are not
// in the KKAPI that ships with current repacks; it still works there.
#pragma warning disable 618

namespace StudioSoftBody
{
    // The Studio Soft Body window, drawn with Unity's immediate GUI in the KKAPI skin like other
    // Studio plugins. It floats over Studio, can be moved by its title and resized by its edges,
    // and takes the mouse and keyboard only while the pointer is over it or one of its number
    // boxes is being typed in. A button on Studio's left toolbar and the shortcut show and hide it.
    internal sealed class SBPanel : MonoBehaviour, IDisposable
    {
        const int WindowId = 0x5B0D7;
        const string FieldPrefix = "sb_";
        static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
        static readonly string[] TabNames = { "Contact", "Response", "Weight", "Bounce", "Separation", "Paint", "Inspect" };

        SBPlugin owner;
        Rect windowRect;
        Vector2 scroll;
        int tab;
        bool ownerEnabled = true, disposed, pointerCapture, typing, shown, placed;
        int closeFrame = -1;

        // The number box being typed in: its id, text, and where the value goes when it is accepted.
        string editId, editText;
        float editMin, editMax, editScale = 1f;
        Action<float> editApply;

        GUIStyle description, status, heading, unitStyle;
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
            shown = owner.Visible && KKAPI.Studio.StudioAPI.StudioLoaded;
            if (!shown) { typing = false; editId = null; }
            if (!toolbarTried && KKAPI.Studio.StudioAPI.InsideStudio) AddToolbarButton();
            if (toolbar != null && toolbar.Value != owner.Visible)
                try { toolbar.SetValue(owner.Visible, false); } catch (Exception e) { Debug.LogWarning("[Studio Soft Body] toolbar: " + e.Message); }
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
            GUI.skin = IMGUIUtils.SolidBackgroundGuiSkin;
            try
            {
                if (!placed)
                {
                    placed = true;
                    float h = Mathf.Min(620f, Screen.height - 140f);
                    // Left of Studio's workspace list, which sits at the right edge.
                    windowRect = new Rect(Mathf.Max(80f, Screen.width - 920f), 90f, 440f, Mathf.Max(320f, h));
                }
                MakeStyles();
                // See-through: the window's and its controls' backgrounds take the opacity; text stays solid.
                Color previousBackground = GUI.backgroundColor;
                GUI.backgroundColor = new Color(1f, 1f, 1f, Opacity);
                windowRect = GUILayout.Window(WindowId, windowRect, DrawWindow, "Studio Soft Body " + SBPlugin.Version);
                GUI.backgroundColor = previousBackground;
                // Keep at least the title on screen.
                windowRect.width = Mathf.Clamp(windowRect.width, 360f, Mathf.Max(360f, Screen.width));
                windowRect.height = Mathf.Clamp(windowRect.height, 260f, Mathf.Max(260f, Screen.height));
                windowRect.x = Mathf.Clamp(windowRect.x, 60f - windowRect.width, Screen.width - 60f);
                windowRect.y = Mathf.Clamp(windowRect.y, 0f, Screen.height - 30f);
            }
            finally { GUI.skin = previous; }
        }

        void MakeStyles()
        {
            if (description != null) return;
            description = new GUIStyle(GUI.skin.label) { wordWrap = true, fontSize = 11 };
            description.normal.textColor = new Color(.72f, .78f, .82f);
            status = new GUIStyle(GUI.skin.label) { wordWrap = true, fontSize = 11 };
            status.normal.textColor = new Color(.80f, .86f, .70f);
            heading = new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold };
            unitStyle = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleLeft };
        }

        void DrawWindow(int id)
        {
            // A number box left by clicking elsewhere keeps what was typed.
            string focused = GUI.GetNameOfFocusedControl();
            if (editId != null && focused != FieldPrefix + editId) CommitEdit();
            typing = !String.IsNullOrEmpty(focused) && focused.StartsWith(FieldPrefix, StringComparison.Ordinal);

            if (GUI.Button(new Rect(windowRect.width - 24f, 2f, 20f, 16f), new GUIContent("X", "Hide the panel (" + owner.ShortcutLabel + " or the toolbar button shows it again).")))
                owner.Visible = false;

            DrawCharacters();
            GUILayout.Space(4);
            tab = GUILayout.SelectionGrid(tab, TabNames, 4);
            GUILayout.Space(2);
            scroll = GUILayout.BeginScrollView(scroll, false, false);
            switch (tab)
            {
                case 0: DrawContact(); break;
                case 1: DrawResponse(); break;
                case 2: DrawWeight(); break;
                case 3: DrawBounce(); break;
                case 4: DrawSeparation(); break;
                case 5: DrawPaint(); break;
                default: DrawInspect(); break;
            }
            GUILayout.EndScrollView();
            Slider("opacity", "See-through", "How solid the panel's background is. 100% is solid; lower lets the scene show through the panel. Text stays readable.",
                20f, 100f, 100f, 0, "%", delegate { return Opacity * 100f; }, delegate (float v) { if (owner.panelOpacity != null) owner.panelOpacity.Value = Mathf.Clamp(v * .01f, .2f, 1f); });
            GUILayout.BeginHorizontal();
            bool showDescriptions = ShowDescriptions;
            showDescriptions = Check(showDescriptions, new GUIContent("Show descriptions", "Plain-language help under every setting. Hover a setting's name for the same help as a tooltip."));
            if (showDescriptions != ShowDescriptions) owner.panelDescriptions.Value = showDescriptions;
            GUILayout.FlexibleSpace();
            GUILayout.Label(owner.ShortcutLabel + " shows / hides", description);
            GUILayout.EndHorizontal();

            IMGUIUtils.DrawTooltip(windowRect, (int)Mathf.Min(360f, windowRect.width - 30f));
            windowRect = IMGUIUtils.DragResizeEatWindow(id, windowRect);
        }

        void DrawCharacters()
        {
            GUILayout.BeginVertical(GUI.skin.box);
            GUILayout.Label("Selected: " + Short(owner.SelectedName, 48));
            GUILayout.Label("Active " + owner.ActiveCount + "/2: " + Short(owner.ActiveNames, 46) + "    Focus: " + Short(owner.ActiveName, 24));
            GUILayout.BeginHorizontal();
            GUI.enabled = SBInputGuard.Ready;
            if (GUILayout.Button(new GUIContent("Enable selected", "Turn the soft body on for the character selected in Studio's workspace. Two characters can be active at once."))) owner.EnableSelected();
            GUI.enabled = owner.IsActive;
            if (GUILayout.Button(new GUIContent("Disable focused", "Turn it off for the focused character and restore its original mesh."))) owner.DisableFocused();
            GUI.enabled = true;
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(new GUIContent("Focus selected", "Make the selected active character the one the Inspect and Paint tabs work on."))) owner.FocusSelected();
            if (GUILayout.Button(new GUIContent("Disable all", "Turn the soft body off for every character and restore their original meshes."))) owner.DisableCharacter("Disabled all characters; original meshes restored.");
            GUILayout.EndHorizontal();
            GUILayout.Label(Compact(SBInputGuard.Ready ? owner.StatusLine : SBInputGuard.Status), status);
            string cohort = Compact(owner.CohortLine);
            if (cohort.Length > 0) GUILayout.Label(cohort, description);
            GUILayout.EndVertical();
        }

        void DrawContact()
        {
            Heading("What touches the breasts");
            Option(owner.contactOnly, "Simulate only on contact");
            Option(owner.ownArms, "Her own arms touch her breasts");
            Option(owner.handsReachBreasts, "Hands reach the breasts");
            Option(owner.characterCapsules, "Other characters as simple capsules");
            DrawBreastCollision();
            Option(owner.mouthContact, "Mouths (lips, open mouth)");
            Option(owner.mouthSuctionOn, "Mouth suction");
            if (owner.mouthSuctionOn.Value)
                Slider("suction", "Suction strength", owner.mouthSuction.Description.Description, 0f, 1f, (float)owner.mouthSuction.DefaultValue, 2, "",
                    delegate { return owner.mouthSuction.Value; }, delegate (float v) { owner.mouthSuction.Value = v; });
            Option(owner.garmentsFollow, "Clothes follow the skin");
            Option(owner.smoothDents, "Smooth dents");
            Slider("propGrip", "Prop grip", owner.propGrip.Description.Description, 0f, 1f, (float)owner.propGrip.DefaultValue, 2, "",
                delegate { return owner.propGrip.Value; }, delegate (float v) { owner.propGrip.Value = v; });
            Heading("Skin detail");
            int detail = Mathf.Clamp(owner.skinDetail.Value, 0, 2);
            int picked = GUILayout.Toolbar(detail, new[] {
                new GUIContent("Body mesh", "0: the body's own breast mesh."),
                new GUIContent("x4 (default)", "1: each breast triangle split in four."),
                new GUIContent("x16", "2: split in sixteen. Sharpest, costs about 15 ms more per frame.") });
            if (picked != detail) owner.skinDetail.Value = picked;
            Describe(owner.skinDetail.Description.Description);
        }

        // "Simulate only on contact" decides which of the motion settings can act: in it the
        // tissue only deforms where something touches it (no weight, no sway, no damping of
        // its own movement). Shown on each tab it affects; returns true when it is on.
        bool ContactOnlyRow()
        {
            bool on = Check(owner.ContactOnly, new GUIContent("Simulate only on contact", "On: the breasts are simulated only while something touches them, and then only deform: no weight, sway or bounce of their own. Off: always simulated, with weight, sway and bounce (costs more)."));
            if (on != owner.ContactOnly) owner.ContactOnly = on;
            if (on) GUILayout.Label("Only on contact is on: settings shown greyed out have no effect. Turn it off to use them.", status);
            return on;
        }

        void DrawResponse()
        {
            Heading("Skin response (shared by active characters)");
            bool contact = ContactOnlyRow();
            bool was = GUI.enabled; GUI.enabled = was && !contact;
            Slider("damping", "Damping", "How fast movement dies out. Low: the breasts keep moving after a push or a pose change. High: they settle almost at once.",
                0f, 40f, 4f, 1, "/s", delegate { return owner.LiveDamping; }, delegate (float v) { owner.LiveDamping = v; });
            GUI.enabled = was;
            Slider("elasticity", "Elasticity", "How firm the skin is. Low: soft, deep dents that recover slowly. High: firm skin that springs back quickly.",
                .1f, 2f, .35f, 2, "x", delegate { return owner.LiveElasticity; }, delegate (float v) { owner.LiveElasticity = v; });
            SaveRow(owner.MaterialLine);
        }

        void DrawWeight()
        {
            Heading("Weight and support (shared by active characters)");
            bool contact = ContactOnlyRow();
            bool was = GUI.enabled; GUI.enabled = was && !contact;
            Slider("gravity", "Gravity", "How heavy the tissue is. 1 is normal gravity, 0 is weightless, 2 is twice as heavy.",
                0f, 2f, 1f, 2, "g", delegate { return owner.LiveGravity; }, delegate (float v) { owner.LiveGravity = v; });
            GUI.enabled = was;
            Slider("support", "Tissue support", "How strongly the tissue keeps its shape against gravity and presses. Higher: the breast sags and dents less.",
                .25f, 4f, .25f, 2, "x", delegate { return owner.LiveSupport; }, delegate (float v) { owner.LiveSupport = v; });
            Slider("core", "Internal support", "Support deep inside the breast that carries its weight, so a heavy breast does not fold under itself. 0: none.",
                0f, 3f, .5f, 2, "x", delegate { return owner.LiveCoreSupport; }, delegate (float v) { owner.LiveCoreSupport = v; });
            Slider("bulk", "Whole-breast freedom", "How freely each breast moves as one piece on the chest. 0 holds every point to its pose; 0.95 is loose.",
                0f, .95f, .95f, 2, "", delegate { return owner.LiveBulkFreedom; }, delegate (float v) { owner.LiveBulkFreedom = v; });
            SaveRow(owner.MaterialLine);
        }

        void DrawBounce()
        {
            Heading("Bounce of the whole breast (shared)");
            if (ContactOnlyRow()) GUILayout.Label("With only on contact, the breast does not sway or bounce: these two only set how a dent springs back.", status);
            Slider("wfreq", "Spring return", "How fast the breast springs back after the body moves, in bounces per second. Low: slow, heavy sway. High: quick jiggle.",
                1f, 8f, 1.8f, 2, "Hz", delegate { return owner.LiveWiggleFrequency; }, delegate (float v) { owner.LiveWiggleFrequency = v; });
            Slider("wdamp", "Settling", "How quickly the bounce stops. Under 1 it overshoots and wobbles a few times; 1 and above it settles without wobbling.",
                .25f, 2f, .55f, 2, "", delegate { return owner.LiveWiggleDamping; }, delegate (float v) { owner.LiveWiggleDamping = v; });
            Slider("wlimit", "Surface deformation", "The farthest any point of the skin may move from its normal shape. Lower keeps extreme dents and stretching in check.",
                5f, 80f, 80f, 1, "mm", delegate { return owner.LiveDeformationLimit; }, delegate (float v) { owner.LiveDeformationLimit = v; });
            SaveRow(null);
        }

        void DrawSeparation()
        {
            Heading("Left and right breast");
            bool sep = Check(owner.GentleSeparation, new GUIContent("Gentle breast separation", "Left and right breast do not overlap: where their shapes overlap they flatten against each other, and where something presses them together they meet."));
            if (sep != owner.GentleSeparation) owner.GentleSeparation = sep;
            Describe("Left and right breast do not overlap: where their shapes overlap they flatten against each other, and where something presses them together they meet.");
            Slider("sgap", "Spacing", "A small space kept between the two breasts where they meet.",
                .5f, 5f, 5f, 1, "mm", delegate { return owner.SeparationGap; }, delegate (float v) { owner.SeparationGap = v; });
            Slider("sstr", "Strength", "How much of their own overlap is taken out: 0 none, 0.5 and above all of it.",
                0f, 1f, 1f, 2, "", delegate { return owner.SeparationStrength; }, delegate (float v) { owner.SeparationStrength = v; });
            SaveRow(null);
        }

        void DrawPaint()
        {
            Heading("Paint a value onto the skin");
            Describe("Click and drag on the focused character's breast to paint. Studio's camera and selection ignore the mouse while painting is on. The map is shared by all characters; Save writes it to the bank file.");
            bool paint = Check(owner.PaintMode, new GUIContent("Paint on the focused character", "Needs an enabled character. Turns on the wireframe so you can see the brush."));
            if (paint != owner.PaintMode) owner.PaintMode = paint;
            GUILayout.BeginHorizontal();
            GUILayout.Label(new GUIContent("Paint", "Which value the brush writes."), GUILayout.Width(130));
            int what = GUILayout.Toolbar(owner.PaintElasticity ? 1 : 0, new[] { new GUIContent("Damping", "How fast movement dies out at that spot."), new GUIContent("Elasticity", "How firm the skin is at that spot.") });
            if ((what == 1) != owner.PaintElasticity) owner.PaintElasticity = what == 1;
            GUILayout.EndHorizontal();
            Slider("pradius", "Brush radius", "Size of the brush on the skin.",
                .5f, 15f, 4f, 1, "cm", delegate { return owner.PaintRadius * 100f; }, delegate (float v) { owner.PaintRadius = v * .01f; });
            if (owner.PaintElasticity)
                Slider("ptarget_e", "Elasticity value", "Elasticity painted under the brush, relative to the shared value: 1 leaves it as it is, below 1 softer, above 1 firmer.",
                    .1f, 2f, 1f, 2, "x", delegate { return owner.PaintTarget; }, delegate (float v) { owner.PaintTarget = v; });
            else
                Slider("ptarget_d", "Damping value", "Damping painted under the brush, from 0 (keeps moving) to 1 (settles at once).",
                    0f, 1f, .5f, 2, "", delegate { return owner.PaintTarget; }, delegate (float v) { owner.PaintTarget = v; });
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(new GUIContent("Fill", "Paint the value over the whole breast of the focused character."))) owner.FillPaint();
            if (GUILayout.Button(new GUIContent("Save", "Write the painted map and the shared settings to the bank file."))) owner.SavePaint();
            if (GUILayout.Button(new GUIContent("Load custom bank", "Reload the baked bank file from disk and restart the active characters."))) owner.ReloadBakedMesh();
            GUILayout.EndHorizontal();
            GUILayout.Label(Compact(owner.PaintLine), status);
        }

        void DrawInspect()
        {
            Heading("Look inside the simulation");
            bool diag = Check(owner.DiagnosticMode, new GUIContent("Inspection mode", "Lets you pause and step the simulation and draw its geometry. Animation, FK and IK keep working."));
            if (diag != owner.DiagnosticMode) owner.DiagnosticMode = diag;
            Describe("Pause freezes the soft body (not Studio); One step advances it by one frame. Restart rebuilds the active characters from their current pose.");
            GUILayout.BeginHorizontal();
            GUI.enabled = owner.BodyDeformation && owner.DiagnosticMode;
            if (GUILayout.Button(owner.DiagnosticPaused ? "Run" : "Pause")) owner.DiagnosticPaused = !owner.DiagnosticPaused;
            GUI.enabled = owner.BodyDeformation && owner.DiagnosticMode && owner.DiagnosticPaused;
            if (GUILayout.Button("One step")) owner.DiagnosticStep();
            GUI.enabled = owner.IsActive;
            if (GUILayout.Button("Restart")) owner.RestartInspection();
            GUI.enabled = true;
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            bool mesh = Check(owner.DiagnosticShowMesh, new GUIContent("Wireframe", "Draw the solved skin over the native mesh."));
            if (mesh != owner.DiagnosticShowMesh) owner.DiagnosticShowMesh = mesh;
            bool pins = Check(owner.DiagnosticShowPins, new GUIContent("Pins", "Draw the points that hold the skin to the body."));
            if (pins != owner.DiagnosticShowPins) owner.DiagnosticShowPins = pins;
            bool col = Check(owner.DiagnosticShowColliders, new GUIContent("Contact shapes", "Draw the hands, arms, bodies and items the skin collides with."));
            if (col != owner.DiagnosticShowColliders) owner.DiagnosticShowColliders = col;
            GUILayout.EndHorizontal();
            GUILayout.Label(Compact(owner.DiagnosticLine), status);
            GUILayout.Label(Compact(owner.SkinSummary), description);
        }

        // A checkbox whose state reads at a glance: an ON / OFF switch, then its name. Both toggle it.
        bool Check(bool value, GUIContent content)
        {
            GUILayout.BeginHorizontal();
            Color previous = GUI.backgroundColor;
            GUI.backgroundColor = value ? new Color(.35f, .95f, .55f, previous.a) : new Color(.75f, .75f, .75f, previous.a);
            if (GUILayout.Button(new GUIContent(value ? "ON" : "OFF", content.tooltip), GUILayout.Width(42))) value = !value;
            GUI.backgroundColor = previous;
            if (GUILayout.Button(content, GUI.skin.label)) value = !value;
            GUILayout.EndHorizontal();
            return value;
        }

        void SaveRow(string line)
        {
            GUILayout.Space(4);
            if (GUILayout.Button(new GUIContent("Save to bank file", "Settings here are kept in the plugin's config at once. Save also writes them, with the painted map, into the shared bank file."))) owner.SavePaint();
            if (!String.IsNullOrEmpty(line)) GUILayout.Label(Compact(line), description);
        }

        void Heading(string text) { GUILayout.Space(2); GUILayout.Label(text, heading); }
        float Opacity { get { return owner.panelOpacity == null ? 1f : Mathf.Clamp(owner.panelOpacity.Value, .2f, 1f); } }
        bool ShowDescriptions { get { return owner.panelDescriptions != null && owner.panelDescriptions.Value; } }
        void Describe(string text) { if (ShowDescriptions && !String.IsNullOrEmpty(text)) GUILayout.Label(text, description); }

        // With two simulated characters the option is off by itself; turning it on there asks first.
        bool breastCollisionWarning;
        void DrawBreastCollision()
        {
            var entry = owner.breastCollision; if (entry == null) return;
            string help = entry.Description.Description;
            bool multi = owner.SimulatedCharacters >= 2, shown = owner.BreastCollisionOn;
            bool value = Check(shown, new GUIContent("Breasts collide with each other", help));
            if (value != shown)
            {
                if (!multi) entry.Value = value;
                else if (value) breastCollisionWarning = true;
                else { owner.multiBreastCollision = false; breastCollisionWarning = false; }
            }
            if (!multi || owner.multiBreastCollision) breastCollisionWarning = false;
            if (breastCollisionWarning)
            {
                GUILayout.Label("Two characters are simulated. With both, this costs performance and makes the breasts lag and shake where the two characters' breasts touch or slide over each other. Turn it on anyway?", status);
                GUILayout.BeginHorizontal();
                if (GUILayout.Button(new GUIContent("OK", "Keep it on while both characters are simulated."))) { owner.multiBreastCollision = true; breastCollisionWarning = false; }
                if (GUILayout.Button(new GUIContent("Off", "Leave it off."))) breastCollisionWarning = false;
                GUILayout.EndHorizontal();
            }
            else if (multi && !shown) GUILayout.Label("Off by itself while two characters are simulated.", description);
            Describe(help);
        }

        void Option(BepInEx.Configuration.ConfigEntry<bool> entry, string title)
        {
            if (entry == null) return;
            string help = entry.Description.Description;
            bool value = Check(entry.Value, new GUIContent(title, help));
            if (value != entry.Value) entry.Value = value;
            Describe(help);
        }

        // One setting: name (hover for help), slider, a box to type the exact value, its unit and a reset button.
        void Slider(string id, string title, string help, float min, float max, float defaultValue, int decimals, string unit, Func<float> read, Action<float> write)
        {
            float value = read();
            string format = "F" + decimals;
            GUILayout.BeginHorizontal();
            GUILayout.Label(new GUIContent(title, help), GUILayout.Width(130));
            GUILayout.BeginVertical();
            GUILayout.Space(7);
            // The slider clamps what it is given: compare with the clamped value, so a value outside
            // the range (set in the config file, or not loaded yet) is only changed by the user.
            float onSlider = Mathf.Clamp(value, min, max);
            float slid = GUILayout.HorizontalSlider(onSlider, min, max, GUILayout.MinWidth(60));
            GUILayout.EndVertical();
            if (Mathf.Abs(slid - onSlider) > 1e-6f) { value = (float)Math.Round(slid, decimals); write(value); if (editId == id) editId = null; }

            string name = FieldPrefix + id;
            bool editing = editId == id;
            Event e = Event.current;
            if (editing && e.type == EventType.KeyDown && GUI.GetNameOfFocusedControl() == name)
            {
                if (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter) { CommitEdit(); GUI.FocusControl(null); e.Use(); editing = false; }
                else if (e.keyCode == KeyCode.Escape) { editId = null; GUI.FocusControl(null); e.Use(); editing = false; }
            }
            string shown = editing ? editText : value.ToString(format, Invariant);
            GUI.SetNextControlName(name);
            string typed = GUILayout.TextField(shown, GUILayout.Width(54));
            if (typed != shown)
            {
                editId = id; editText = typed; editMin = min; editMax = max; editApply = write; editScale = 1f;
            }
            GUILayout.Label(new GUIContent(unit, "Range " + min.ToString(format, Invariant) + " to " + max.ToString(format, Invariant) + (unit.Length > 0 ? " " + unit : "")), unitStyle, GUILayout.Width(30));
            if (GUILayout.Button(new GUIContent("Reset", "Back to the default, " + defaultValue.ToString(format, Invariant) + (unit.Length > 0 ? " " + unit : "") + "."), GUILayout.Width(48)))
            { write(defaultValue); if (editId == id) editId = null; }
            GUILayout.EndHorizontal();
            Describe(help);
        }

        void CommitEdit()
        {
            string text = editText; Action<float> apply = editApply;
            float min = editMin, max = editMax, scale = editScale;
            editId = null; editApply = null;
            if (apply == null || text == null) return;
            float value;
            if (!float.TryParse(text.Trim().Replace(',', '.'), NumberStyles.Float, Invariant, out value)) return;
            apply(Mathf.Clamp(value * scale, min, max));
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
            Color clear = new Color(0, 0, 0, 0), body = new Color(.30f, .78f, .76f), shade = new Color(.12f, .42f, .44f), light = new Color(.85f, .97f, .95f);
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
