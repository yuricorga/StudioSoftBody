using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine.EventSystems;

namespace StudioSoftBody
{
    // Guard Studio raw handlers and BepInEx shortcut queries without patching
    // UnityEngine.Input. Soft Body controls and normal UI events still work.
    internal static class SBInputGuard
    {
        private const string PatchId = SBBuild.Patch + ".input";
        private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        private static Harmony harmony;
        private static Func<bool> pointerBlocked, keyboardBlocked, exclusivePointer, cameraBlocked, wheelBlocked;
        private static readonly HashSet<BaseInputModule> suspendedModules=new HashSet<BaseInputModule>();
        private static FieldInfo cameraDragging;
        private static ManualLogSource logger;
        private static bool callbackFailureLogged;
        internal static bool Ready { get; private set; }
        internal static string Status { get; private set; }

        internal static void Install(Func<bool> pointerOwner, Func<bool> keyboardOwner, ManualLogSource log, Func<bool> exclusiveOwner=null, Func<bool> cameraOwner=null, Func<bool> wheelOwner=null)
        {
            Dispose();
            logger = log;
            try
            {
                if (pointerOwner == null || keyboardOwner == null) throw new ArgumentNullException("input ownership");
                Assembly assembly = typeof(Studio.CameraControl).Assembly;
                cameraDragging = typeof(Studio.CameraControl).GetField("dragging", All);
                if (cameraDragging == null || cameraDragging.FieldType != typeof(bool))
                    throw new MissingFieldException("Studio.CameraControl.dragging");

                // Validate every signature before mutating Harmony. A bool result
                // uses a different prefix from void, including on alternate builds.
                List<KeyValuePair<MethodInfo, string>> targets = new List<KeyValuePair<MethodInfo, string>>();
                Add(targets, assembly, "Studio.CameraControl", "InputMouseWheelZoomProc", typeof(bool), Type.EmptyTypes, "WheelPrefix");
                Add(targets, assembly, "Studio.CameraControl", "InputMouseProc", typeof(bool), Type.EmptyTypes, "CameraMousePrefix");
                Add(targets, assembly, "Studio.CameraControl", "InputKeyProc", typeof(bool), Type.EmptyTypes, "KeyboardResultPrefix");
                Add(targets, assembly, "Studio.ShortcutKeyCtrl", "Update", typeof(void), Type.EmptyTypes, "KeyboardPrefix");
                Add(targets, assembly, "Studio.ShortcutMenuScene", "Update", typeof(void), Type.EmptyTypes, "MixedPrefix");
                Add(targets, assembly, "Studio.GuideInput", "ChangeTarget", typeof(void), Type.EmptyTypes, "KeyboardPrefix");
                Add(targets, assembly, "Studio.ChangeFocus", "ChangeTarget", typeof(void), Type.EmptyTypes, "KeyboardPrefix");
                Add(targets, assembly, "StudioScene", "ChangeScale", typeof(void), Type.EmptyTypes, "PointerPrefix");
                Add(targets, assembly, "Studio.GuideSelect", "OnPointerClick", typeof(void), new[] { typeof(PointerEventData) }, "PointerPrefix");
                foreach (string name in new[] { "Studio.GuideMove", "Studio.GuideRotation", "Studio.GuideScale" })
                {
                    Add(targets, assembly, name, "OnPointerDown", typeof(void), new[] { typeof(PointerEventData) }, "PointerPrefix");
                    Add(targets, assembly, name, "OnInitializePotentialDrag", typeof(void), new[] { typeof(PointerEventData) }, "PointerPrefix");
                    Add(targets, assembly, name, "OnDrag", typeof(void), new[] { typeof(PointerEventData) }, "PointerPrefix");
                }
                foreach (string name in new[] { "Studio.MapCtrl", "Studio.ObjectCtrl" })
                    foreach (string method in new[] { "OnDragTransXZ", "OnDragTransY", "OnDragRotX", "OnDragRotY", "OnDragRotZ" })
                        Add(targets, assembly, name, method, typeof(void), Type.EmptyTypes, "PointerPrefix");
                Add(targets,typeof(StandaloneInputModule).Assembly,typeof(StandaloneInputModule).FullName,
                    "Process",typeof(void),Type.EmptyTypes,"ExclusivePointerPrefix");

                // The installed BlendShapeEditor.ShapePaintOverlay.Update reads
                // KeyStudioToggle.Value.IsDown() (Shift+S by default). Suppress
                // the shared shortcut query while Soft Body or text editing owns keys,
                // retaining the editor's renderer refresh and deferred actions.
                // This also covers plugins using these BepInEx methods; plugins
                // polling Unity Input directly are outside this coverage.
                Type shortcut = typeof(BepInEx.Configuration.KeyboardShortcut);
                foreach (string method in new[] { "IsDown", "IsPressed", "IsUp" })
                    Add(targets, shortcut.Assembly, shortcut.FullName, method, typeof(bool), Type.EmptyTypes, "KeyboardResultPrefix");

                pointerBlocked = pointerOwner;
                keyboardBlocked = keyboardOwner;
                exclusivePointer = exclusiveOwner;
                cameraBlocked = cameraOwner ?? pointerOwner; wheelBlocked = wheelOwner ?? pointerOwner; // who keeps the mouse from Studio's camera
                harmony = new Harmony(PatchId);
                foreach (KeyValuePair<MethodInfo, string> target in targets)
                    harmony.Patch(target.Key, prefix: new HarmonyMethod(typeof(SBInputGuard).GetMethod(target.Value, All)) { priority = Priority.First });
                Ready = true;
                Status = "Studio input isolated (" + (targets.Count - 3) + " native handlers and 3 BepInEx shortcut queries).";
                if (logger != null) logger.LogInfo(Status);
            }
            catch (Exception error)
            {
                Dispose();
                Status = "Input isolation unavailable: " + error.GetBaseException().Message;
                if (log != null) log.LogError(Status);
            }
        }

        private static void Add(List<KeyValuePair<MethodInfo, string>> targets, Assembly assembly, string typeName,
            string methodName, Type returnType, Type[] arguments, string prefix)
        {
            Type type = assembly.GetType(typeName, false);
            MethodInfo method = type == null ? null : type.GetMethod(methodName, All, null, arguments, null);
            if (method == null || method.ReturnType != returnType || method.IsStatic || method.IsAbstract || method.GetMethodBody() == null)
                throw new MissingMethodException(typeName + "." + methodName + " (" + returnType.Name + ")");
            targets.Add(new KeyValuePair<MethodInfo, string>(method, prefix));
        }

        internal static void Dispose()
        {
            Ready = false;
            pointerBlocked = keyboardBlocked = exclusivePointer = cameraBlocked = wheelBlocked = null;
            suspendedModules.Clear();
            cameraDragging = null;
            callbackFailureLogged = false;
            Harmony previous = harmony;
            harmony = null;
            if (previous != null) previous.UnpatchSelf();
            logger = null;
            Status = "Input isolation is not installed.";
        }

        private static bool Owned(Func<bool> owner)
        {
            if (!Ready || owner == null) return false;
            try { return owner(); }
            catch (Exception error)
            {
                if (!callbackFailureLogged && logger != null)
                    logger.LogError("Input ownership failed; Studio input held until release: " + error.GetBaseException().Message);
                callbackFailureLogged = true;
                return true;
            }
        }
        private static bool PointerPrefix() { return !Owned(pointerBlocked); }
        private static bool ExclusivePointerPrefix(StandaloneInputModule __instance)
        {
            if(!Owned(exclusivePointer)){suspendedModules.Remove(__instance);return true;}
            // A locked center pointer must not press buttons on other Studio
            // canvases. Clear a pre-capture pointer drag once, then leave all
            // UI processing available again immediately after Tab/release.
            if(suspendedModules.Add(__instance))__instance.DeactivateModule();
            return false;
        }
        private static bool KeyboardPrefix() { return !Owned(keyboardBlocked); }
        private static bool MixedPrefix() { return !Owned(pointerBlocked) && !Owned(keyboardBlocked); }
        private static bool WheelPrefix(ref bool __result)
        {
            if (!Owned(wheelBlocked)) return true;
            __result = false;
            return false;
        }
        private static bool KeyboardResultPrefix(ref bool __result)
        {
            if (!Owned(keyboardBlocked)) return true;
            __result = false;
            return false;
        }
        private static bool CameraMousePrefix(object __instance, ref bool __result)
        {
            if (!Owned(cameraBlocked)) return true;
            // Cancel a native drag that crossed the new panel; otherwise Studio
            // can resume that old drag as soon as the pointer leaves the panel.
            if (cameraDragging != null) cameraDragging.SetValue(__instance, false);
            __result = false;
            return false;
        }
    }
}
