using System;
using System.Collections.Generic;
using UnityEngine;

namespace StudioSoftBody
{
    // The game's breast bones (DynamicBone_Ver02 rooted at cf_d_bust01_L/R) can carry
    // extra colliders on hands and arms (for example from KK_Colliders). Those push the
    // breast bones away before a hand reaches the skin, so the soft body never sees the
    // contact. Studio items have no such collider: they reach the skin and the soft body
    // handles them. While a character is enabled, hand and arm colliders (hers or anyone
    // else's) are taken off her breast bones so hands are handled the same way. Other
    // colliders, such as the floor, stay. Everything removed is put back on Restore.
    internal sealed class C2BustColliderFilter
    {
        internal static bool Enabled = true;
        static readonly string[] LimbBones = {
            "cf_j_hand_", "cf_j_forearm01_", "cf_j_arm00_", "cf_d_arm", "cf_d_forearm", "cf_s_hand_", "cf_s_arm", "cf_s_forearm",
            "cf_j_thumb", "cf_j_index", "cf_j_middle", "cf_j_ring", "cf_j_little" };
        const int MaxDepth = 6;

        readonly Transform root;
        readonly List<DynamicBone_Ver02> bones = new List<DynamicBone_Ver02>(2);
        readonly List<KeyValuePair<DynamicBone_Ver02, DynamicBoneCollider>> removed = new List<KeyValuePair<DynamicBone_Ver02, DynamicBoneCollider>>();
        readonly Dictionary<int, bool> limbCache = new Dictionary<int, bool>();
        float nextScan;

        internal int RemovedCount { get { return removed.Count; } }

        internal C2BustColliderFilter(Transform characterRoot) { root = characterRoot; }

        // Cheap per frame: a few list entries per breast. Re-applies if another plugin
        // rebuilds the list (character reload, outfit change).
        internal void Tick()
        {
            if (!Enabled) { Restore(); return; }
            if (root == null) return;
            if (bones.Count == 0 || Time.unscaledTime >= nextScan) { Scan(); nextScan = Time.unscaledTime + 2f; }
            for (int b = 0; b < bones.Count; b++)
            {
                DynamicBone_Ver02 bone = bones[b];
                if (bone == null || bone.Colliders == null) continue;
                List<DynamicBoneCollider> list = bone.Colliders;
                for (int i = list.Count - 1; i >= 0; i--)
                {
                    DynamicBoneCollider collider = list[i];
                    if (collider == null || !IsLimb(collider)) continue;
                    list.RemoveAt(i);
                    removed.Add(new KeyValuePair<DynamicBone_Ver02, DynamicBoneCollider>(bone, collider));
                }
            }
        }

        internal void Restore()
        {
            for (int i = 0; i < removed.Count; i++)
            {
                DynamicBone_Ver02 bone = removed[i].Key; DynamicBoneCollider collider = removed[i].Value;
                if (bone == null || collider == null || bone.Colliders == null) continue;
                if (!bone.Colliders.Contains(collider)) bone.Colliders.Add(collider);
            }
            removed.Clear();
        }

        void Scan()
        {
            bones.Clear();
            foreach (DynamicBone_Ver02 bone in root.GetComponentsInChildren<DynamicBone_Ver02>(true))
                if (bone != null && bone.Root != null && bone.Root.name.StartsWith("cf_d_bust01_", StringComparison.Ordinal)) bones.Add(bone);
        }

        bool IsLimb(DynamicBoneCollider collider)
        {
            int id = collider.GetInstanceID(); bool limb;
            if (limbCache.TryGetValue(id, out limb)) return limb;
            limb = false;
            Transform t = collider.transform;
            for (int depth = 0; t != null && depth < MaxDepth && !limb; depth++, t = t.parent)
                foreach (string prefix in LimbBones)
                    if (t.name.StartsWith(prefix, StringComparison.Ordinal)) { limb = true; break; }
            limbCache[id] = limb;
            return limb;
        }
    }
}
