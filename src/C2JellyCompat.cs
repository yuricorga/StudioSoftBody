using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace StudioSoftBody
{
    // IsvratEverythingJellyPhysic shows a working copy of the body and clothes ("<mesh>_SbOwn")
    // and writes its jiggle into that copy's vertices.
    //
    // Always: a character we take starts from the game's mesh, not from that working copy, so
    // none of its jiggle is frozen into her rest shape (its finer contact copy also has other
    // vertices, which the breast bank does not fit). We put the game's mesh back when we let go.
    //
    // Layer off: it stops on a character while we hold her (its own behaviour).
    // Layer on: it keeps running on her, its breast physics off (as if its Breasts switch were
    // off, the saved setting untouched), and only its jiggle of the rest of her body is used. Each time it would write
    // her body or a garment we show, we keep its displacement instead, and our display adds
    // it on top of our deformation (fading out where our skin is pressed). Its own breast
    // contact is off for her meanwhile, so hands dent her breasts once, by us. When it rebuilds
    // her it is handed the game's mesh to measure, never ours.
    internal static class C2JellyCompat
    {
        const string Name = "IsvratEverythingJellyPhysic", Suffix = "_SbOwn";
        const BindingFlags All = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        const float Fresh = .3f; // seconds a recorded jiggle stays in use without a new one
        static IDictionary originals; // SkinnedMeshRenderer -> its record of the game's mesh
        static FieldInfo fOriginal, fBase, fNormals, fHasNormals, fMune;
        static PropertyInfo pBulkSettings;
        static Type charaType;
        static Harmony harmony;
        internal static bool Present { get { return originals != null; } }
        internal static bool CanLayer { get { return harmony != null; } }
        internal static bool Layer; // the panel switch; only acts when CanLayer

        internal sealed class Jiggle { internal Vector3[] Offset, Normal; internal bool HasNormal; internal float At; }
        static readonly Dictionary<int, Jiggle> jiggles = new Dictionary<int, Jiggle>();
        static readonly HashSet<object> heldMunes = new HashSet<object>();

        internal static void Install(BepInEx.Logging.ManualLogSource logger)
        {
            BepInEx.PluginInfo info = null;
            foreach (BepInEx.PluginInfo each in BepInEx.Bootstrap.Chainloader.PluginInfos.Values) // its GUID changed in 1.1
                if (each != null && each.Instance != null && each.Metadata != null && each.Metadata.Name == Name) info = each;
            if (originals != null || info == null) return;
            Assembly a = info.Instance.GetType().Assembly;
            try
            {
                Type soft = a.GetType("HS2Studio.SoftBody.SbSoft", true);
                FieldInfo table = soft.GetField("_originals", All);
                IDictionary value = table != null ? table.GetValue(null) as IDictionary : null;
                Type record = value != null && table.FieldType.IsGenericType ? table.FieldType.GetGenericArguments()[1] : null;
                FieldInfo mesh = record != null ? record.GetField("SharedOriginalRef", All) : null;
                if (value == null || mesh == null || mesh.FieldType != typeof(Mesh)) throw new MissingFieldException("SbSoft", "_originals");
                fBase = Field(record, "BaseVertices"); fNormals = Field(record, "Normals"); fHasNormals = Field(record, "HasNormals");
                originals = value; fOriginal = mesh;
            }
            catch (Exception error)
            {
                originals = null; fOriginal = null;
                logger.LogWarning("IsvratEverythingJellyPhysic " + info.Metadata.Version + " is not fully supported by this version (" + error.GetBaseException().Message +
                    "): a character switched on while its jiggle is moving can keep a little of that shape.");
                return;
            }
            try
            {
                Type soft = a.GetType("HS2Studio.SoftBody.SbSoft", true), studio = a.GetType("HS2Studio.SoftBody.SbStudioSoftBody", true),
                    mask = a.GetType("HS2Studio.SoftBody.SbContactMask", true), volume = a.GetType("HS2Studio.SoftBody.SbVolume", true);
                charaType = a.GetType("HS2Studio.SoftBody.SbChara", true);
                fMune = Field(charaType, "Mune");
                MethodInfo holds = Method(studio, "Holds"), apply = Method(soft, "ApplyVerticesNormalsTangents"), capture = Method(soft, "BeginCapture"),
                    breastOn = Method(mask, "BreastOn"), bits = Method(volume, "ContactBitsFor"), add = Method(charaType, "AddContactBits");
                PropertyInfo groupActive = a.GetType("HS2Studio.SoftBody.SbGroupSettings", true).GetProperty("Active", All);
                if (groupActive == null || groupActive.GetGetMethod(true) == null) throw new MissingMemberException("SbGroupSettings", "Active");
                Type bulk = bits.GetParameters()[0].ParameterType;
                pBulkSettings = bulk.GetProperty("Settings", All); if (pBulkSettings == null) throw new MissingMemberException(bulk.Name, "Settings");
                Harmony h = new Harmony(SBBuild.Patch + ".isvratjelly");
                try
                {
                    h.Patch(holds, postfix: Patch("HoldsPostfix"));
                    h.Patch(apply, prefix: Patch("ApplyPrefix"));
                    h.Patch(capture, prefix: Patch("CapturePrefix"), postfix: Patch("CapturePostfix"));
                    h.Patch(breastOn, postfix: Patch("BreastOnPostfix"));
                    h.Patch(bits, postfix: Patch("BitsPostfix"));
                    h.Patch(add, prefix: Patch("AddBitsPrefix"));
                    h.Patch(groupActive.GetGetMethod(true), postfix: Patch("ActivePostfix"));
                }
                catch { h.UnpatchSelf(); throw; }
                harmony = h;
                logger.LogInfo("IsvratEverythingJellyPhysic " + info.Metadata.Version + " found: a character starts from the game's mesh, and its jiggle can play under the soft body (Tools tab).");
            }
            catch (Exception error)
            {
                harmony = null;
                logger.LogWarning("IsvratEverythingJellyPhysic " + info.Metadata.Version + ": its jiggle cannot play under the soft body in this version (" +
                    error.GetBaseException().Message + "); it pauses on a character while the soft body holds her.");
            }
        }
        internal static void Dispose()
        {
            Harmony previous = harmony; harmony = null;
            if (previous != null) previous.UnpatchSelf();
            originals = null; fOriginal = null; jiggles.Clear(); heldMunes.Clear();
        }
        static FieldInfo Field(Type t, string name) { FieldInfo f = t.GetField(name, All); if (f == null) throw new MissingFieldException(t.Name, name); return f; }
        static MethodInfo Method(Type t, string name) { MethodInfo m = t.GetMethod(name, All); if (m == null) throw new MissingMethodException(t.Name, name); return m; }
        static HarmonyMethod Patch(string name) { return new HarmonyMethod(typeof(C2JellyCompat).GetMethod(name, All)); }
        static bool Layering { get { return Layer && harmony != null; } }

        // The mesh to start from and to put back: the game's mesh while the renderer shows the
        // jelly plugin's working copy of it, otherwise what the renderer shows.
        internal static Mesh Source(SkinnedMeshRenderer skin)
        {
            Mesh shown = skin != null ? skin.sharedMesh : null;
            if (originals == null || shown == null) return shown;
            string name = shown.name;
            if (name == null || !name.EndsWith(Suffix, StringComparison.Ordinal)) return shown;
            try
            {
                object record = originals.Contains(skin) ? originals[skin] : null;
                Mesh game = record != null ? fOriginal.GetValue(record) as Mesh : null;
                // A third party may have added blend shapes to the working copy only: keep that one then.
                if (game != null && !ReferenceEquals(game, shown) && game.isReadable && game.blendShapeCount == shown.blendShapeCount) return game;
            }
            catch (Exception) { }
            return shown;
        }

        // Its latest displacement for a renderer we show (bind space, per vertex of the game's
        // mesh), or null when layering is off or it has stopped writing her.
        internal static Jiggle For(SkinnedMeshRenderer skin)
        {
            Jiggle j;
            if (!Layering || skin == null || !jiggles.TryGetValue(skin.GetInstanceID(), out j)) return null;
            return Time.unscaledTime - j.At <= Fresh ? j : null;
        }

        // The characters the soft body holds, every frame: their breast contact is ours alone.
        internal static void Track(IList<Transform> roots)
        {
            if (harmony == null) return;
            heldMunes.Clear();
            if (!Layer || roots == null) return;
            for (int i = 0; i < roots.Count; i++)
            {
                Transform root = roots[i]; if (root == null) continue;
                Component chara = root.GetComponent(charaType);
                object mune = chara != null ? fMune.GetValue(chara) : null;
                if (mune != null) heldMunes.Add(mune);
            }
        }

        static void HoldsPostfix(ref bool __result) { if (Layering) __result = false; }

        static bool ApplyPrefix(SkinnedMeshRenderer smr, object orig, Vector3[] vertices, Vector3[] normals, ref bool __result)
        {
            try
            {
                C2MeshOwnership.Entry entry;
                if (!Layering || smr == null || orig == null || !C2MeshOwnership.Showing(smr, out entry)) return true;
                Vector3[] b = fBase.GetValue(orig) as Vector3[];
                if (vertices != null && b != null && b.Length == vertices.Length)
                {
                    Jiggle j; int id = smr.GetInstanceID();
                    if (!jiggles.TryGetValue(id, out j) || j.Offset.Length != b.Length)
                    { j = new Jiggle { Offset = new Vector3[b.Length], Normal = new Vector3[b.Length] }; jiggles[id] = j; }
                    for (int v = 0; v < b.Length; v++) j.Offset[v] = vertices[v] - b[v];
                    Vector3[] n = fNormals.GetValue(orig) as Vector3[];
                    j.HasNormal = normals != null && n != null && n.Length == b.Length && normals.Length == b.Length && (bool)fHasNormals.GetValue(orig);
                    if (j.HasNormal) for (int v = 0; v < b.Length; v++) j.Normal[v] = normals[v] - n[v];
                    j.At = Time.unscaledTime;
                }
                __result = true; return false; // our mesh is shown: it never writes it
            }
            catch (Exception) { return true; }
        }

        // It measures her from what the renderer shows: let it see the game's mesh, not ours.
        static void CapturePrefix(SkinnedMeshRenderer smr, out Mesh __state)
        {
            __state = null; C2MeshOwnership.Entry entry;
            if (Layering && smr != null && C2MeshOwnership.Showing(smr, out entry))
            { __state = entry.Clone; C2MeshOwnership.Swap(smr, entry.Original); }
        }
        static void CapturePostfix(SkinnedMeshRenderer smr, Mesh __state)
        {
            if (__state != null && smr != null) C2MeshOwnership.Swap(smr, __state);
        }

        static bool HeldMune(object mune) { return mune != null && heldMunes.Count > 0 && heldMunes.Contains(mune); }
        static void BreastOnPostfix(object mune, ref bool __result) { if (__result && Layering && HeldMune(mune)) __result = false; }
        static void BitsPostfix(object bulk, ref int __result)
        {
            if (__result != 0 && Layering && bulk != null && HeldMune(pBulkSettings.GetValue(bulk, null))) __result = 0;
        }
        static bool AddBitsPrefix(object g) { return !(Layering && HeldMune(g)); }
        // Its own Breasts switch reads this every frame and turns its breast physics off and
        // on by itself when it changes: the breasts are ours while we hold her.
        static void ActivePostfix(object __instance, ref bool __result) { if (__result && Layering && HeldMune(__instance)) __result = false; }
    }
}
