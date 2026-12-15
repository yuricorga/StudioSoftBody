using System;
using System.Collections.Generic;
using ExtensibleSaveFormat;
using KKAPI.Studio.SaveLoad;
using KKAPI.Utilities;
using Studio;

namespace StudioSoftBody
{
    // Each character's own settings travel in the Studio scene file. Global settings do not:
    // they are the plugin's config, the same in every scene.
    public sealed class SBSceneData : SceneCustomFunctionController
    {
        const string Prefix = "character_";

        protected override void OnSceneSave()
        {
            SBPlugin owner = SBPlugin.Instance; if (owner == null) return;
            PluginData data = new PluginData { version = 1 };
            foreach (KeyValuePair<int, ObjectCtrlInfo> row in global::Studio.Studio.Instance.dicObjectCtrl)
            {
                OCIChar actor = row.Value as OCIChar; if (actor == null) continue;
                SBCharacter c = owner.Store.Find(actor);
                if (c.OwnCount > 0) data.data[Prefix + row.Key] = c.Write();
            }
            SetExtendedData(data.data.Count == 0 ? null : data);
        }

        // loadedItems: by the number the object had in the saved scene.
        protected override void OnSceneLoad(SceneOperationKind operation, ReadOnlyDictionary<int, ObjectCtrlInfo> loadedItems)
        {
            SBPlugin owner = SBPlugin.Instance; if (owner == null) return;
            if (operation != SceneOperationKind.Import) { owner.Store.Clear(); if (owner.Brush != null) owner.Brush.Forget(); }
            if (operation == SceneOperationKind.Clear || loadedItems == null) return;
            PluginData data = GetExtendedData();
            if (data == null && SBBuild.Test) data = ExtendedSave.GetSceneExtendedDataById(SBBuild.ReleasedGuid);
            if (data == null || data.data == null) return;
            foreach (KeyValuePair<int, ObjectCtrlInfo> row in loadedItems)
            {
                object text; OCIChar actor = row.Value as OCIChar;
                if (actor != null && data.data.TryGetValue(Prefix + row.Key, out text) && text is string) owner.Store.Put(actor, SBCharacter.Read((string)text));
            }
        }

        protected override void OnObjectDeleted(ObjectCtrlInfo objectCtrlInfo)
        { SBPlugin owner = SBPlugin.Instance; if (owner != null) owner.Store.Remove(objectCtrlInfo); }

        // copiedItems: the copy, by the number of the object it was made from.
        protected override void OnObjectsCopied(ReadOnlyDictionary<int, ObjectCtrlInfo> copiedItems)
        {
            SBPlugin owner = SBPlugin.Instance; if (owner == null || copiedItems == null) return;
            foreach (KeyValuePair<int, ObjectCtrlInfo> row in copiedItems)
            {
                ObjectCtrlInfo from; OCIChar actor = row.Value as OCIChar;
                if (actor == null || !global::Studio.Studio.Instance.dicObjectCtrl.TryGetValue(row.Key, out from)) continue;
                SBCharacter source = owner.Store.Find(from);
                if (source.OwnCount > 0) owner.Store.Edit(actor).CopyFrom(source);
            }
        }
    }
}
