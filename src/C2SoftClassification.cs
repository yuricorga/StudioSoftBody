using System;
using UnityEngine;

namespace StudioSoftBody
{
    // Classification only, extracted from the rejected backend without its solver.
    internal sealed partial class C2SoftMeshContact
    {
        int MeshKind(SkinnedMeshRenderer skin)
        {
            if (actor != null && actor.charInfo != null && actor.charInfo.objClothes != null)
                foreach (GameObject item in actor.charInfo.objClothes)
                    if (item != null && skin.transform.IsChildOf(item.transform)) return 1;
            Transform cursor = skin.transform;
            while (cursor != null && cursor != root)
            {
                string name = (cursor.name ?? "").ToLowerInvariant();
                if (name.IndexOf("hair") >= 0 || name.IndexOf("accessor") >= 0 || name.IndexOf("ca_slot") >= 0 ||
                    name.StartsWith("acs_") || name.StartsWith("ca_")) return -1;
                cursor = cursor.parent;
            }
            string value = (skin.name ?? "").ToLowerInvariant();
            if (value.IndexOf("body") >= 0 || value.IndexOf("face") >= 0 || value.IndexOf("hand") >= 0 ||
                value.IndexOf("foot") >= 0 || value.IndexOf("feet") >= 0 || value.IndexOf("head") >= 0 ||
                value.IndexOf("eye") >= 0 || value.IndexOf("tang") >= 0 || value.IndexOf("tooth") >= 0 ||
                value.IndexOf("teeth") >= 0 || value.IndexOf("sita") >= 0 || value.StartsWith("cf_o_")) return 0;
            // Unknown anatomical skin names still qualify when attached to the
            // native skeleton; no region or skin vertices are discarded.
            Transform[] bones = skin.bones;
            for (int b = 0; b < bones.Length; b++)
                if (bones[b] != null && bones[b].IsChildOf(root))
                {
                    string name = (bones[b].name ?? "").ToLowerInvariant();
                    if (name.IndexOf("cf_j_") >= 0 && name.IndexOf("hair") < 0) return 0;
                }
            return -1;
        }

        static bool SoftBranch(Lease mesh, int vertex, out int identity, out int region, out float share, out Transform attachment)
        {
            C2TissueProfiles.VertexProfile p = mesh.Profiles[vertex];
            int best = -1; float largest = 0f;
            PickSoftBone(mesh, p.Bone0, p.Weight0, ref best, ref largest);
            PickSoftBone(mesh, p.Bone1, p.Weight1, ref best, ref largest);
            PickSoftBone(mesh, p.Bone2, p.Weight2, ref best, ref largest);
            PickSoftBone(mesh, p.Bone3, p.Weight3, ref best, ref largest);
            attachment = best >= 0 ? mesh.BoneProfiles[best].Start : null;
            identity = attachment == null ? 0 : attachment.GetInstanceID();
            region = best < 0 ? 0 : (int)mesh.BoneProfiles[best].Region;
            share = 0f;
            if (identity == 0) return false;
            share += BranchWeight(mesh, p.Bone0, p.Weight0, identity, region);
            share += BranchWeight(mesh, p.Bone1, p.Weight1, identity, region);
            share += BranchWeight(mesh, p.Bone2, p.Weight2, identity, region);
            share += BranchWeight(mesh, p.Bone3, p.Weight3, identity, region);
            return share > .001f;
        }

        static void PickSoftBone(Lease mesh, int bone, float weight, ref int best, ref float largest)
        {
            if (bone < 0 || bone >= mesh.BoneProfiles.Length || weight <= largest) return;
            int region = (int)mesh.BoneProfiles[bone].Region;
            if (region < 1 || region > 3 || mesh.BoneProfiles[bone].Start == null) return;
            best = bone; largest = weight;
        }

        static float BranchWeight(Lease mesh, int bone, float weight, int identity, int region)
        {
            if (bone < 0 || bone >= mesh.BoneProfiles.Length || weight <= 0f) return 0f;
            C2TissueProfiles.BoneProfile p = mesh.BoneProfiles[bone];
            return (int)p.Region == region && p.Start != null && p.Start.GetInstanceID() == identity ? weight : 0f;
        }

    }
}
