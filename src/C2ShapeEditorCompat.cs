using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace StudioSoftBody
{
    // Which renderers show one of our private clones (body or garment), and the mesh each
    // clone stands in for. Another plugin that edits the mesh can ask for it back (Yield);
    // the owner sees that its clone is no longer shown, releases it and takes the edited
    // mesh again once nothing holds the renderer.
    internal static class C2MeshOwnership
    {
        internal sealed class Entry { internal Mesh Clone, Original; }
        static readonly Dictionary<int, Entry> shown = new Dictionary<int, Entry>();
        static readonly Dictionary<int, float> heldUntil = new Dictionary<int, float>();
        internal static Func<SkinnedMeshRenderer, bool> EditedElsewhere;

        internal static void Show(SkinnedMeshRenderer skin, Mesh clone, Mesh original)
        {
            int id = skin.GetInstanceID(); gone.Clear();
            foreach (KeyValuePair<int, Made> each in made) if (each.Value.Skin == null) gone.Add(each.Key);
            foreach (int old in gone) made.Remove(old);
            made[id] = new Made { Skin = skin, Name = clone.name, Original = original };
            shown[id] = new Entry { Clone = clone, Original = original };
            SetMesh(skin, clone);
        }
        // Puts the original back if the clone is still shown, and forgets the clone.
        internal static void Release(SkinnedMeshRenderer skin, Mesh clone, Mesh original)
        {
            if (ReferenceEquals(skin, null) || ReferenceEquals(clone, null)) return;
            Entry e; int id = skin.GetInstanceID();
            if (shown.TryGetValue(id, out e) && ReferenceEquals(e.Clone, clone)) shown.Remove(id);
            if (skin != null && clone != null && skin.sharedMesh == clone) SetMesh(skin, original);
            else Repair(skin);
        }
        // PregnancyPlus (every time it adds its shape) and Material Editor (normals) replace the shown
        // mesh with a copy of it. Taken while our clone is shown, that copy has our dents for a rest
        // shape, and the body is not recognised again. It gets the original's shape back; what they
        // added to it stays.
        sealed class Made { internal SkinnedMeshRenderer Skin; internal string Name; internal Mesh Original; }
        static readonly Dictionary<int, Made> made = new Dictionary<int, Made>(); static readonly List<int> gone = new List<int>();
        internal static void Repair(SkinnedMeshRenderer skin)
        {
            Made m; Mesh copy = skin != null ? skin.sharedMesh : null;
            if (copy == null || !made.TryGetValue(skin.GetInstanceID(), out m) || m.Original == null || copy == m.Original ||
                !copy.name.StartsWith(m.Name + "(Clone)", StringComparison.Ordinal)) return;
            if (!copy.isReadable || !m.Original.isReadable || copy.vertexCount < m.Original.vertexCount) { SetMesh(skin, m.Original); return; }
            if (copy.vertexCount > m.Original.vertexCount) { Coarse(skin, copy, m.Original); return; }
            copy.vertices = m.Original.vertices; copy.normals = m.Original.normals; copy.tangents = m.Original.tangents;
            copy.bounds = m.Original.bounds; copy.name = m.Original.name;
        }
        // A copy with finer skin: the original, with the shapes others added to the copy. The finer mesh
        // keeps the original's vertices first. PregnancyPlus writes the vertex count into the name of
        // its shape: the finer one is the same belly made anew, so it takes the place of the old one
        // (side by side they would both show).
        static void Coarse(SkinnedMeshRenderer skin, Mesh copy, Mesh original)
        {
            int n = original.vertexCount, all = copy.vertexCount; string there = "_" + all + "_", here = "_" + n + "_";
            Dictionary<string, int> added = new Dictionary<string, int>(); Dictionary<string, float> weights = new Dictionary<string, float>();
            for (int i = 0; i < copy.blendShapeCount; i++)
            {
                string name = copy.GetBlendShapeName(i), fits = name.Replace(there, here); float w = skin.GetBlendShapeWeight(i);
                if (fits != name || original.GetBlendShapeIndex(name) < 0) { added[fits] = i; weights[fits] = w; }
                else if (!added.ContainsKey(name)) weights[name] = w;
            }
            Mesh mesh = original;
            if (added.Count > 0)
            {
                mesh = UnityEngine.Object.Instantiate(original) as Mesh; mesh.name = original.name; mesh.ClearBlendShapes();
                for (int i = 0; i < original.blendShapeCount; i++)
                { string name = original.GetBlendShapeName(i); int at; if (added.TryGetValue(name, out at)) { Frames(mesh, copy, at, name); added.Remove(name); } else Frames(mesh, original, i, name); }
                foreach (KeyValuePair<string, int> each in added) Frames(mesh, copy, each.Value, each.Key);
            }
            skin.sharedMesh = mesh;
            for (int i = 0; i < mesh.blendShapeCount; i++) { float w; if (weights.TryGetValue(mesh.GetBlendShapeName(i), out w)) skin.SetBlendShapeWeight(i, w); }
        }
        static void Frames(Mesh to, Mesh from, int shape, string name)
        {
            int n = to.vertexCount, all = from.vertexCount; Vector3[] v = new Vector3[all], u = new Vector3[all], t = new Vector3[all];
            for (int f = 0; f < from.GetBlendShapeFrameCount(shape); f++)
            {
                from.GetBlendShapeFrameVertices(shape, f, v, u, t);
                Vector3[] a = v, b = u, c = t; if (all != n) { a = new Vector3[n]; b = new Vector3[n]; c = new Vector3[n]; Array.Copy(v, a, n); Array.Copy(u, b, n); Array.Copy(t, c, n); }
                to.AddBlendShapeFrame(name, from.GetBlendShapeFrameWeight(shape, f), a, b, c);
            }
        }
        internal static bool Showing(SkinnedMeshRenderer skin, out Entry entry)
        {
            entry = null;
            return skin != null && shown.TryGetValue(skin.GetInstanceID(), out entry) &&
                entry.Clone != null && entry.Original != null && skin.sharedMesh == entry.Clone;
        }
        internal static void Yield(SkinnedMeshRenderer skin, float seconds)
        {
            Entry e;
            if (Showing(skin, out e)) SetMesh(skin, e.Original);
            if (skin != null) heldUntil[skin.GetInstanceID()] = Time.unscaledTime + seconds;
        }
        internal static bool Held(SkinnedMeshRenderer skin)
        {
            float until; int id = skin.GetInstanceID();
            if (heldUntil.TryGetValue(id, out until))
            {
                if (Time.unscaledTime < until) return true;
                heldUntil.Remove(id);
            }
            return EditedElsewhere != null && EditedElsewhere(skin);
        }
        internal static void Swap(SkinnedMeshRenderer skin, Mesh mesh) { SetMesh(skin, mesh); }
        // The clone carries the original's blend shapes in the same order: keep their weights.
        static void SetMesh(SkinnedMeshRenderer skin, Mesh mesh)
        {
            Mesh old = skin.sharedMesh; int count = old != null && mesh != null ? Math.Min(old.blendShapeCount, mesh.blendShapeCount) : 0;
            float[] weights = new float[count];
            for (int i = 0; i < count; i++) weights[i] = skin.GetBlendShapeWeight(i);
            skin.sharedMesh = mesh;
            for (int i = 0; i < count; i++) if (skin.GetBlendShapeWeight(i) != weights[i]) skin.SetBlendShapeWeight(i, weights[i]);
        }
    }

    // KKShapeEditor (com.ghostendsky.kkshapeeditor) keeps its layers as "kkse_" blend shapes
    // on the mesh its renderer shows. When that mesh changes it adopts the new one and strips
    // its shapes from the old one: our clone was adopted and our source lost its shapes
    // ("Blend shape index out of range"), and with breast skin detail the layers no longer
    // fitted ("delta length mismatch"). While a clone of ours is shown, KKShapeEditor now
    // stays on the original. A layer weight goes straight to the renderer; every other edit
    // gets the original mesh back first, and the soft body returns with the new shape.
    internal static class C2ShapeEditorCompat
    {
        const string Guid = "com.ghostendsky.kkshapeeditor", Prefix = "kkse_";
        const float EditHold = .4f; // seconds without an edit before the soft body takes the mesh again
        const float SameDelta = 2e-5f; // Unity drops blend shape deltas below about 1e-5
        const BindingFlags All = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        static Harmony harmony;
        static BepInEx.Logging.ManualLogSource log;
        static Type deformerType;
        static FieldInfo fSkin, fMesh, fForce, fProduced, fCount, fEdit, fTarget;
        static PropertyInfo pData, pLayers, pFacesDirty, pId, pDeltas, pWeight, pDirty;
        static readonly List<KeyValuePair<Component, SkinnedMeshRenderer>> faceOverlays = new List<KeyValuePair<Component, SkinnedMeshRenderer>>();
        static Vector3[] scratch;
        static bool failed;

        internal static void Install(BepInEx.Logging.ManualLogSource logger)
        {
            BepInEx.PluginInfo info;
            if (harmony != null || !BepInEx.Bootstrap.Chainloader.PluginInfos.TryGetValue(Guid, out info) || info.Instance == null) return;
            log = logger;
            try
            {
                Assembly a = info.Instance.GetType().Assembly;
                deformerType = Need(a, "ShapeDeformer"); Type data = Need(a, "DeformData"), layer = Need(a, "DeformLayer"),
                    helper = Need(a, "MeshHelper"), faces = Need(a, "FaceSelectOverlay");
                fSkin = Field(deformerType, "_smr"); fMesh = Field(deformerType, "_clonedSharedMesh"); fForce = Field(deformerType, "_forceSyncOnce");
                fProduced = Field(deformerType, "_hasProducedDisplayMesh"); fCount = Field(deformerType, "_lastInPlaceVertCount");
                fEdit = Field(deformerType, "_editMode"); fTarget = Field(faces, "_targetRenderer");
                pData = Property(deformerType, "DeformData"); pLayers = Property(data, "Layers"); pFacesDirty = Property(data, "DeletedFacesDirty");
                pId = Property(layer, "Id"); pDeltas = Property(layer, "Deltas"); pWeight = Property(layer, "Weight"); pDirty = Property(layer, "Dirty");
                Type[] skin = { typeof(SkinnedMeshRenderer) };
                MethodInfo late = Method(deformerType, "LateUpdate", Type.EmptyTypes), init = Method(deformerType, "Init", skin),
                    clone = Method(helper, "CloneMeshIfShared", skin), restore = Method(helper, "RestoreOriginal", skin),
                    get = Method(helper, "GetMesh", new[] { typeof(Renderer) }), setup = Method(faces, "Setup", Type.EmptyTypes);
                harmony = new Harmony(SBBuild.Patch + ".kkshapeeditor");
                harmony.Patch(late, prefix: Patch("LateUpdatePrefix"));
                harmony.Patch(init, prefix: Patch("YieldPrefix"));
                harmony.Patch(clone, prefix: Patch("YieldPrefix"));
                harmony.Patch(restore, prefix: Patch("YieldPrefix"));
                harmony.Patch(get, postfix: Patch("GetMeshPostfix"));
                harmony.Patch(setup, postfix: Patch("FaceSetupPostfix"));
                C2MeshOwnership.EditedElsewhere = Editing;
                log.LogInfo("KKShapeEditor " + info.Metadata.Version + " found: its edits stay on the original mesh.");
            }
            catch (Exception error)
            {
                Dispose();
                logger.LogWarning("KKShapeEditor " + info.Metadata.Version + " is not supported by this version: " + error.GetBaseException().Message);
            }
        }
        internal static void Dispose()
        {
            C2MeshOwnership.EditedElsewhere = null; faceOverlays.Clear();
            Harmony previous = harmony; harmony = null;
            if (previous != null) previous.UnpatchSelf();
        }
        static HarmonyMethod Patch(string name) { return new HarmonyMethod(typeof(C2ShapeEditorCompat).GetMethod(name, All)); }
        static Type Need(Assembly a, string name) { return a.GetType("KKShapeEditor." + name, true); }
        static FieldInfo Field(Type t, string name) { FieldInfo f = t.GetField(name, All); if (f == null) throw new MissingFieldException(t.Name, name); return f; }
        static PropertyInfo Property(Type t, string name) { PropertyInfo p = t.GetProperty(name, All); if (p == null) throw new MissingMemberException(t.Name, name); return p; }
        static MethodInfo Method(Type t, string name, Type[] arguments)
        { MethodInfo m = t.GetMethod(name, All, null, arguments, null); if (m == null) throw new MissingMethodException(t.Name, name); return m; }

        // Sculpting or selecting faces on this renderer: the editor needs the plain mesh.
        static bool Editing(SkinnedMeshRenderer skin)
        {
            for (int i = faceOverlays.Count - 1; i >= 0; i--)
            {
                if (faceOverlays[i].Key == null) { faceOverlays.RemoveAt(i); continue; }
                if (faceOverlays[i].Value == skin) return true;
            }
            Component deformer = skin.GetComponent(deformerType);
            return deformer != null && (bool)fEdit.GetValue(deformer);
        }
        static void FaceSetupPostfix(Component __instance)
        {
            SkinnedMeshRenderer skin = fTarget.GetValue(__instance) as SkinnedMeshRenderer;
            if (skin != null) faceOverlays.Add(new KeyValuePair<Component, SkinnedMeshRenderer>(__instance, skin));
        }
        static void YieldPrefix(SkinnedMeshRenderer __0)
        {
            C2MeshOwnership.Entry e;
            if (C2MeshOwnership.Showing(__0, out e)) C2MeshOwnership.Yield(__0, EditHold);
        }
        static void GetMeshPostfix(Renderer __0, ref Mesh __result)
        {
            C2MeshOwnership.Entry e;
            if (C2MeshOwnership.Showing(__0 as SkinnedMeshRenderer, out e)) __result = e.Original;
        }
        static bool LateUpdatePrefix(Component __instance)
        {
            SkinnedMeshRenderer skin = null;
            try
            {
                skin = fSkin.GetValue(__instance) as SkinnedMeshRenderer;
                C2MeshOwnership.Entry e;
                if (!C2MeshOwnership.Showing(skin, out e)) return true;
                object data = pData.GetValue(__instance, null);
                IList layers = data != null ? (IList)pLayers.GetValue(data, null) : null;
                bool any = layers != null && layers.Count > 0, dirty = false;
                for (int i = 0; any && i < layers.Count; i++) if ((bool)pDirty.GetValue(layers[i], null)) { dirty = true; break; }
                bool edit = (Mesh)fMesh.GetValue(__instance) != e.Original || (bool)fEdit.GetValue(__instance) || (bool)fForce.GetValue(__instance) ||
                    any != (bool)fProduced.GetValue(__instance) || e.Original.vertexCount != (int)fCount.GetValue(__instance) ||
                    (data != null && (bool)pFacesDirty.GetValue(data, null));
                if (!edit && !dirty) return false;
                if (!edit && ApplyWeights(skin, e, layers)) return false;
            }
            catch (Exception error)
            {
                if (!failed) { failed = true; log.LogWarning("KKShapeEditor update: " + error.GetBaseException().Message); }
            }
            C2MeshOwnership.Yield(skin, EditHold);
            return true;
        }
        // True when only layer weights changed: the shapes on the mesh already match the layers.
        static bool ApplyWeights(SkinnedMeshRenderer skin, C2MeshOwnership.Entry e, IList layers)
        {
            Mesh mesh = e.Original; int own = 0, count = mesh.vertexCount;
            if (mesh.blendShapeCount != e.Clone.blendShapeCount) return false;
            for (int s = 0; s < mesh.blendShapeCount; s++) if (mesh.GetBlendShapeName(s).StartsWith(Prefix, StringComparison.Ordinal)) own++;
            if (own != layers.Count) return false;
            int[] shape = new int[layers.Count];
            for (int i = 0; i < shape.Length; i++)
            {
                shape[i] = mesh.GetBlendShapeIndex(Prefix + (string)pId.GetValue(layers[i], null));
                if (shape[i] < 0) return false;
                if (!(bool)pDirty.GetValue(layers[i], null)) continue;
                Vector3[] deltas = (Vector3[])pDeltas.GetValue(layers[i], null);
                if (deltas == null || deltas.Length != count) return false;
                if (scratch == null || scratch.Length != count) scratch = new Vector3[count];
                mesh.GetBlendShapeFrameVertices(shape[i], 0, scratch, null, null);
                for (int v = 0; v < count; v++)
                {
                    float x = deltas[v].x - scratch[v].x, y = deltas[v].y - scratch[v].y, z = deltas[v].z - scratch[v].z;
                    if (!(x * x + y * y + z * z <= SameDelta * SameDelta)) return false;
                }
            }
            for (int i = 0; i < shape.Length; i++)
            {
                skin.SetBlendShapeWeight(shape[i], (float)pWeight.GetValue(layers[i], null) * 100f);
                pDirty.SetValue(layers[i], false, null);
            }
            return true;
        }
    }
}
