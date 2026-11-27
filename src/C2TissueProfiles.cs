using System;
using System.Collections.Generic;
using UnityEngine;

namespace StudioSoftBody
{
    // Native branch classification only. No tissue coefficients or numerical solver.
    internal static class C2TissueProfiles
    {
        internal enum Region { Firm, Breast, Buttocks, Thigh, Abdomen, UpperArm, Cheek }
        internal struct BoneProfile { internal Region Region; internal Transform Start, End; }
        internal struct VertexProfile
        {
            internal Region Region;
            internal int Bone0, Bone1, Bone2, Bone3;
            internal float Weight0, Weight1, Weight2, Weight3;
        }
        internal static BoneProfile[] Build(Transform[] bones, Transform root)
        {
            if (bones == null) return new BoneProfile[0];
            Dictionary<string, Transform> named = new Dictionary<string, Transform>(StringComparer.OrdinalIgnoreCase);
            // Prefer the renderer's actual skin bones if an outfit duplicates names.
            for (int i = 0; i < bones.Length; i++) AddName(named, bones[i]);
            if (root != null)
            {
                Transform[] all = root.GetComponentsInChildren<Transform>(true);
                for (int i = 0; i < all.Length; i++) AddName(named, all[i]);
            }
            BoneProfile[] result = new BoneProfile[bones.Length];
            for (int i = 0; i < result.Length; i++)
            {
                Transform bone = bones[i], anatomy = bone;
                Region region = Region.Firm;
                // Deformation/shape bones inherit their nearest anatomical branch.
                // A foreign/unrecognized rig retains the firm classification.
                if (bone != null && NativeName(bone.name))
                    for (Transform cursor = bone; cursor != null && cursor != root; cursor = cursor.parent)
                        if (TryRegion(cursor.name, out region)) { anatomy = cursor; break; }
                BoneProfile profile = new BoneProfile(); profile.Region = region;
                Endpoints(named, bone, anatomy, region, out profile.Start, out profile.End);
                result[i] = profile;
            }
            return result;
        }
        internal static VertexProfile Sample(BoneWeight weights, BoneProfile[] bones)
        {
            VertexProfile value = new VertexProfile();
            value.Bone0=weights.boneIndex0; value.Bone1=weights.boneIndex1;
            value.Bone2=weights.boneIndex2; value.Bone3=weights.boneIndex3;
            value.Weight0=ValidWeight(value.Bone0,weights.weight0,bones);
            value.Weight1=ValidWeight(value.Bone1,weights.weight1,bones);
            value.Weight2=ValidWeight(value.Bone2,weights.weight2,bones);
            value.Weight3=ValidWeight(value.Bone3,weights.weight3,bones);
            float sum=value.Weight0+value.Weight1+value.Weight2+value.Weight3;
            if(sum<=.000001f) { value.Bone0=value.Bone1=value.Bone2=value.Bone3=-1; return value; }
            float inverse=1f/sum;
            value.Weight0*=inverse; value.Weight1*=inverse; value.Weight2*=inverse; value.Weight3*=inverse;
            float largest=-1f;
            Dominant(ref value.Region,ref largest,value.Bone0,value.Weight0,bones);
            Dominant(ref value.Region,ref largest,value.Bone1,value.Weight1,bones);
            Dominant(ref value.Region,ref largest,value.Bone2,value.Weight2,bones);
            Dominant(ref value.Region,ref largest,value.Bone3,value.Weight3,bones);
            return value;
        }
        static float ValidWeight(int index, float weight, BoneProfile[] bones)
        {
            return bones != null && index >= 0 && index < bones.Length &&
                !float.IsNaN(weight) && !float.IsInfinity(weight) && weight > 0f ? weight : 0f;
        }

        static void Dominant(ref Region region, ref float largest, int bone, float weight, BoneProfile[] bones)
        { if (weight > largest && weight > 0f) { largest = weight; region = bones[bone].Region; } }

        static void AddName(Dictionary<string, Transform> named, Transform bone)
        {
            if (bone == null || string.IsNullOrEmpty(bone.name) || named.ContainsKey(bone.name)) return;
            named.Add(bone.name, bone);
        }

        static bool NativeName(string name)
        {
            return !string.IsNullOrEmpty(name) && (name.StartsWith("cf_", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("cm_", StringComparison.OrdinalIgnoreCase));
        }

        static bool TryRegion(string name, out Region region)
        {
            region = Region.Firm;
            if (!NativeName(name)) return false;
            string n = name.ToLowerInvariant();
            if (n.IndexOf("bust", StringComparison.Ordinal) >= 0) { region = Region.Breast; return true; }
            if (n.IndexOf("siri", StringComparison.Ordinal) >= 0) { region = Region.Buttocks; return true; }
            if (n.IndexOf("cheek", StringComparison.Ordinal) >= 0 || n.IndexOf("hoho", StringComparison.Ordinal) >= 0)
            { region = Region.Cheek; return true; }
            // Explicit joint/detail branches stop ancestry from turning an elbow,
            // shoulder, knee, skull, fingers or shin into a soft parent region.
            if (Has(n, "shoulder") || Has(n, "forearm") || Has(n, "elbo") || Has(n, "knee") ||
                Has(n, "leg") || Has(n, "hand") || Has(n, "wrist") || Has(n, "thumb") ||
                Has(n, "index") || Has(n, "middle") || Has(n, "ring") || Has(n, "little") ||
                Has(n, "foot") || Has(n, "toe") || Has(n, "neck") || Has(n, "head") ||
                Has(n, "face") || Has(n, "spine03") || Has(n, "hips")) return true;
            if (Has(n, "thigh")) { region = Region.Thigh; return true; }
            if (Has(n, "arm")) { region = Region.UpperArm; return true; }
            if (Has(n, "waist") || Has(n, "spine01") || Has(n, "spine02"))
            { region = Region.Abdomen; return true; }
            return false;
        }

        static bool Has(string name, string token) { return name.IndexOf(token, StringComparison.Ordinal) >= 0; }

        static void Endpoints(Dictionary<string, Transform> named, Transform bone, Transform anatomy, Region region,
            out Transform start, out Transform end)
        {
            string name = anatomy == null ? "" : (anatomy.name ?? "").ToLowerInvariant();
            string side = Side(bone);
            start = end = null;
            switch (region)
            {
                case Region.Breast:
                    start = Find(named, "cf_j_bust01" + side, "cf_j_bust00" + side);
                    if (start == null) start = BranchRoot(bone, "bust");
                    end = start; break;
                case Region.Buttocks:
                    start = Find(named, "cf_j_siri" + side + "_01", "cf_j_siri" + side);
                    if (start == null) start = BranchRoot(bone, "siri");
                    // Attachment sits inside the branch rather than casting from
                    // a deformation-tip bone that may lie on the visible skin.
                    if (start != null && start.parent != null && Has(start.parent.name.ToLowerInvariant(), "siri"))
                        start = start.parent;
                    end = start; break;
                case Region.Thigh:
                    start = Find(named, "cf_j_thigh00" + side, "cf_j_thigh01" + side);
                    end = Find(named, "cf_j_leg01" + side, "cf_j_knee" + side); break;
                case Region.UpperArm:
                    start = Find(named, "cf_j_arm00" + side, "cf_j_arm01" + side);
                    end = Find(named, "cf_j_forearm01" + side, "cf_j_forearm00" + side); break;
                case Region.Cheek:
                    start = end = Find(named, "cf_j_head", "cm_j_head"); break;
                case Region.Abdomen:
                    start = Find(named, "cf_j_spine01", "cf_j_waist01");
                    end = Find(named, "cf_j_spine02", "cf_j_spine03"); break;
                default:
                    if (Has(name, "forearm") || Has(name, "elbo"))
                    {
                        start = Find(named, "cf_j_forearm01" + side, "cf_j_forearm00" + side);
                        end = Find(named, "cf_j_hand" + side, "cm_j_hand" + side);
                    }
                    else if (Has(name, "leg") || Has(name, "knee"))
                    {
                        start = Find(named, "cf_j_leg01" + side, "cf_j_leg02" + side);
                        end = Find(named, "cf_j_leg03" + side, "cf_j_foot" + side);
                    }
                    else if (Has(name, "foot") || Has(name, "toe"))
                    {
                        start = Find(named, "cf_j_leg03" + side, "cf_j_foot" + side);
                        end = Find(named, "cf_j_toes" + side, "cf_j_toe" + side);
                    }
                    else if (Has(name, "shoulder"))
                    {
                        start = Find(named, "cf_j_shoulder" + side, "cf_j_spine03");
                        end = Find(named, "cf_j_arm00" + side, "cf_j_arm01" + side);
                    }
                    else if (Has(name, "neck"))
                    { start = Find(named, "cf_j_neck", "cm_j_neck"); end = Find(named, "cf_j_head", "cm_j_head"); }
                    else if (Has(name, "head") || Has(name, "face"))
                        start = end = Find(named, "cf_j_head", "cm_j_head");
                    else if (Has(name, "spine03"))
                    { start = Find(named, "cf_j_spine02", "cf_j_spine03"); end = Find(named, "cf_j_neck", "cf_j_head"); }
                    else if (Has(name, "hips"))
                    { start = Find(named, "cf_j_hips", "cf_j_waist01"); end = Find(named, "cf_j_spine01", "cf_j_spine02"); }
                    break;
            }
            if (start == null) start = NearestJoint(anatomy == null ? bone : anatomy);
            if (end == null && start != null)
            {
                // Unknown branches retain their own nearest segment. A limb is
                // never sent to a single global pelvis/guide origin.
                Transform parent = NearestJoint(start.parent);
                end = parent == null ? start : parent;
            }
        }

        static string Side(Transform bone)
        {
            for (Transform cursor = bone; cursor != null; cursor = cursor.parent)
            {
                string n = (cursor.name ?? "").ToLowerInvariant();
                if (n.EndsWith("_l", StringComparison.Ordinal) || Has(n, "_l_")) return "_L";
                if (n.EndsWith("_r", StringComparison.Ordinal) || Has(n, "_r_")) return "_R";
            }
            return "";
        }

        static Transform Find(Dictionary<string, Transform> named, string preferred, string alternate)
        {
            Transform result;
            if (named.TryGetValue(preferred, out result)) return result;
            return named.TryGetValue(alternate, out result) ? result : null;
        }

        static Transform BranchRoot(Transform bone, string token)
        {
            Transform result = null;
            for (Transform cursor = bone; cursor != null; cursor = cursor.parent)
                if (Has((cursor.name ?? "").ToLowerInvariant(), token)) result = cursor;
            return result;
        }

        static Transform NearestJoint(Transform bone)
        {
            Transform first = bone;
            for (Transform cursor = bone; cursor != null; cursor = cursor.parent)
            {
                string name = cursor.name ?? "";
                if (name.StartsWith("cf_j_", StringComparison.OrdinalIgnoreCase) ||
                    name.StartsWith("cm_j_", StringComparison.OrdinalIgnoreCase)) return cursor;
            }
            return first;
        }

    }
}
