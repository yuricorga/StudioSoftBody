using System;
using System.Collections.Generic;
using UnityEngine;

namespace StudioSoftBody
{
    // 0.3.6 rev 10: her own clothes follow the simulated skin. Each garment vertex near the breasts is
    // tied once to its nearest body skin vertices (in the native pose); whenever the body shows a new
    // deformation, the garment vertex takes the same world offset (fading out for cloth farther from
    // the skin) and is written back into a private copy of the garment mesh. Garments stay native
    // while the body is native (rest mode, reset, disabled). Cloth is pulled tight over narrow dents,
    // and the skin shown never comes out through it (C2ClothWall).
    internal sealed partial class C2SoftMeshContact
    {
        bool GarmentsFollow { get { return Settings.On(SB.Garments); } }
        // Cloth within Full of the skin follows it completely; the share fades to zero at Reach.
        internal static float GarmentFull = .015f, GarmentReach = .035f;
        const int MaxGarments = 64, MaxGarmentVertices = 65535, GarmentNeighbours = C2ClothMath.Near;

        sealed class Garment
        {
            internal int[] Under; // the skin its bound points follow
            internal SkinnedMeshRenderer Skin; internal Transform Accessory; // the accessory it belongs to, null for clothes
            internal Mesh Original, Clone, Found; // Found: what the renderer showed when taken (see C2JellyCompat)
            internal Vector3[] OriginalVertices, OriginalNormals, Vertices, Normals;
            internal BoneWeight[] Weights;
            internal Matrix4x4[] Bind;
            internal Transform[] Bones;
            internal Matrix4x4[] Matrices; internal int[] Used; // the bones some point hangs on
            internal Vector3[] Shape, Unshaped; internal float[] ShapeWeights, ShapeSeen; // ShapeKeys
            internal int[] Triangles;
            internal bool Tried, Uploaded, JiggleShown;
            internal int Slot, Written; internal Hang Hanging; // C2SkirtFollow: its clothes slot, how often its mesh was written, what of it hangs on the skirt bones
            internal Vector3[] JiggleV, JiggleN; // C2JellyLayer
            // Binding: Ids[k] is the garment vertex; Body[k*4+j], Weight[k*4+j] its skin neighbours.
            internal int[] Ids, Body; internal float[] Weight;
            internal int[] Weld;           // garment vertex -> weld head (same bind position)
            internal int[] Shade;          // the same, but the two sides of double-sided cloth apart (their faces cancel out)
            internal int[] AffectedTris;   // triangles touching a bound vertex
            internal float[] Gap0;            // native clearance above the skin per bound vertex
            internal Vector3[] Offset; internal int[] HeadOf; // bind-space offset per bound vertex; for every vertex the bound one at its weld head, or -1
            internal C2ClothMath Loops; // the per-point loops
            internal C2ClothPass Pass; internal Lease PassBody; internal C2ClothShade Turning; // all of them at once (null without C2Vectors); how its normals turn when it goes the full way
            internal bool Moves, Failed; // this frame's follow: something moved; it threw
            // Following in the skin's mesh space (FollowDirect): the cloth hangs on the skin's bones, only its mesh is saved in
            // another place (ToSkin, the same for every bone), so each point takes its skin's own soft offset with no bone maps.
            // DirectState 0 not looked at yet, 1 on, -1 the full way.
            internal int DirectState; internal Lease DirectBody; internal bool[] Direct; internal float[] Gap0m; internal float MeshScale; internal Matrix4x4 ToSkin, FromSkin; internal Vector3[] Place;
            internal Vector3[] TurnFrom, TurnTo;
            internal C2ClothCover Cover; internal Lease CoverBody; // the skin between its points (null: none to hold)
            internal bool OnBreasts; // some bound point lies over the breasts: only there is cloth pulled tight over narrow dents
            internal long BodySequence = -1; internal int BodyPose; internal Lease BodyLease; internal Vector3[] BodyDelta;
            internal C2ClothPass.Tight Tight; internal Vector3[] World, In; internal C2ClothMath.Map[] Map; internal Matrix4x4[] Maps;
            internal C2ClothWall Wall; internal C2ClothWall.Sheet WallSheet;
        }

        readonly List<Garment> garments = new List<Garment>();
        float nextGarmentRefresh;
        int wornBefore;

        // What follows: her top and her bra, and accessories worn on the body's own chest bones (an
        // accessory bra, a harness). Gloves, socks and the rest never do, however near a hand comes.
        const int TopSlot = 0, BottomSlot = 1, BraSlot = 2, ShortsSlot = 3, PantyhoseSlot = 5, SocksSlot = 6; // ChaFileDefine.ClothesKind
        bool OwnGarment(SkinnedMeshRenderer skin, out Transform accessory, out int slot)
        {
            accessory = null; slot = -1; if (actor == null || actor.charInfo == null) return false;
            GameObject[] clothes = actor.charInfo.objClothes, slots = actor.charInfo.objAccessory;
            if (clothes != null)
                for (int i = 0; i < clothes.Length; i++)
                    if (clothes[i] != null && skin.transform.IsChildOf(clothes[i].transform)) { slot = i; return i == TopSlot || i == BraSlot || i == BottomSlot || i == ShortsSlot || i == PantyhoseSlot || i == SocksSlot; } // the butt and thighs move too
            if (slots == null) return false;
            for (int i = 0; i < slots.Length; i++)
            {
                if (slots[i] == null || !skin.transform.IsChildOf(slots[i].transform)) continue;
                Transform[] bones = skin.bones; if (bones == null) return false;
                for (int b = 0; b < bones.Length; b++)
                    if (ChestBone(bones[b], slots[i].transform)) { accessory = slots[i].transform; return true; }
                return false; // its own rig, or worn elsewhere
            }
            return false;
        }
        // A spine or breast bone of the body (not one the accessory brought).
        static bool ChestBone(Transform bone, Transform accessory)
        {
            if (bone == null || bone.IsChildOf(accessory)) return false; string n = bone.name;
            return n.StartsWith("cf_", StringComparison.Ordinal) && (n.Contains("_bust0") || n.Contains("_bnip") || n.Contains("_spine0") ||
                n.Contains("_waist") || n.Contains("_hips") || n.Contains("_siri") || n.Contains("_thigh")); // or worn on the hips, butt or thighs
        }
        // Bones of the arms and legs: what they carry (a sleeve, the hand itself) is near the breasts only
        // in some pose, and is never tied to them.
        static readonly string[] LimbNames = { "arm", "elbo", "wrist", "hand", "thumb", "index", "middle", "ring", "little", "thigh", "knee", "leg", "foot", "toes", "_sk_" };
        // On the butt and thighs her legs are what the cloth lies on: there only arms, hands and skirts are left out.
        static readonly string[] ArmNames = { "arm", "elbo", "wrist", "hand", "thumb", "index", "middle", "ring", "little", "_sk_" };
        static bool LowerSkin(C2TissueProfiles.Region r) { return r == C2TissueProfiles.Region.Buttocks || r == C2TissueProfiles.Region.Thigh; }
        static bool[] LimbBones(Transform[] bones) { return LimbBones(bones, LimbNames); }
        static bool[] LimbBones(Transform[] bones, string[] names)
        {
            bool[] limb = new bool[bones.Length];
            for (int b = 0; b < bones.Length; b++)
            {
                string n = bones[b] != null ? bones[b].name.ToLowerInvariant() : ""; if (!n.StartsWith("cf_", StringComparison.Ordinal) && !n.StartsWith("cm_", StringComparison.Ordinal)) continue;
                for (int k = 0; k < names.Length && !limb[b]; k++) limb[b] = n.IndexOf(names[k], StringComparison.Ordinal) >= 0;
            }
            return limb;
        }
        static float On(bool[] bones, BoneWeight w)
        {
            return (w.weight0 > 0f && bones[w.boneIndex0] ? w.weight0 : 0f) + (w.weight1 > 0f && bones[w.boneIndex1] ? w.weight1 : 0f) +
                (w.weight2 > 0f && bones[w.boneIndex2] ? w.weight2 : 0f) + (w.weight3 > 0f && bones[w.boneIndex3] ? w.weight3 : 0f);
        }
        static float On(bool[] bones, C2TissueProfiles.VertexProfile at)
        {
            return (at.Weight0 > 0f && bones[at.Bone0] ? at.Weight0 : 0f) + (at.Weight1 > 0f && bones[at.Bone1] ? at.Weight1 : 0f) +
                (at.Weight2 > 0f && bones[at.Bone2] ? at.Weight2 : 0f) + (at.Weight3 > 0f && bones[at.Bone3] ? at.Weight3 : 0f);
        }
        // Cloth less than this on a limb follows in full, more than the second not at all.
        const float LimbFrom = .2f, LimbTo = .6f;

        void RefreshGarments()
        {
            nextGarmentRefresh = Time.realtimeSinceStartup + 1f;
            for (int i = garments.Count - 1; i >= 0; i--)
            {
                Garment g = garments[i];
                if (g.Skin == null || g.Clone == null || g.Skin.sharedMesh != g.Clone || Reshaped(g)) { ReleaseGarment(g); garments.RemoveAt(i); }
                else if (g.Ids == null) g.Tried = false; // only its hanging part so far: something else of it may have come near the skin
            }
            if (!GarmentsFollow || root == null) return;
            SkinnedMeshRenderer[] skins = root.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            for (int s = 0; s < skins.Length && garments.Count < MaxGarments; s++)
            {
                SkinnedMeshRenderer skin = skins[s];
                if (skin == null || !skin.enabled || !skin.gameObject.activeInHierarchy || skin.sharedMesh == null) continue;
                Transform accessory; int slot; if (!OwnGarment(skin, out accessory, out slot)) continue;
                bool known = false;
                for (int i = 0; i < garments.Count; i++) if (garments[i].Skin == skin) { known = true; break; }
                if (known || C2MeshOwnership.Held(skin)) continue;
                C2MeshOwnership.Repair(skin);
                Mesh source = C2JellyCompat.Source(skin);
                if (source.vertexCount < 3 || source.vertexCount > MaxGarmentVertices) continue;
                garments.Add(new Garment { Skin = skin, Original = source, Found = skin.sharedMesh, Accessory = accessory, Slot = slot });
            }
        }

        // Its arrays, as the game made it, and what of it hangs on the skirt bones.
        static bool Take(Garment g)
        {
            if (g.OriginalVertices != null) return true; Mesh source = g.Original; Transform[] bones = g.Skin.bones;
            Vector3[] vertices = source.vertices; Vector3[] normals = source.normals;
            BoneWeight[] weights = source.boneWeights; Matrix4x4[] bind = source.bindposes;
            if (bones == null || bones.Length == 0 || weights.Length != vertices.Length || bind.Length != bones.Length ||
                normals.Length != vertices.Length) return false;
            // Some list her whole skeleton with a few bones the game leaves out: that matters only where a point hangs on one.
            bool[] used = new bool[bones.Length]; for (int v = 0; v < weights.Length; v++) { BoneWeight w = weights[v]; used[w.boneIndex0] |= w.weight0 > 0f; used[w.boneIndex1] |= w.weight1 > 0f; used[w.boneIndex2] |= w.weight2 > 0f; used[w.boneIndex3] |= w.weight3 > 0f; }
            for (int b = 0; b < bones.Length; b++) if (used[b] && bones[b] == null) return false;
            g.Shape = ShapeKeys(g.Skin, source, out g.ShapeWeights); if (g.Shape != null) for (int v = 0; v < vertices.Length; v++) vertices[v] += g.Shape[v];
            g.Bones = bones; g.Bind = bind; g.Weights = weights; g.OriginalVertices = vertices; g.OriginalNormals = normals; g.Triangles = source.triangles;
            g.Matrices = new Matrix4x4[bones.Length]; g.Hanging = g.Accessory == null ? FindHang(g) : null; if (g.Hanging != null) used[g.Hanging.Carrier] = true;
            List<int> list = new List<int>(); for (int b = 0; b < used.Length; b++) if (used[b]) list.Add(b); g.Used = list.ToArray(); return true;
        }
        // What the shape keys in use add to its points (null: none are). The mesh that is shown adds them by itself, so they are taken off again there (Put).
        static Vector3[] ShapeKeys(SkinnedMeshRenderer skin, Mesh mesh, out float[] weights)
        {
            weights = null; int n = mesh.blendShapeCount; if (n == 0) return null; weights = new float[n]; Vector3[] sum = null, delta = null;
            for (int i = 0; i < n; i++)
            {
                float w = weights[i] = skin.GetBlendShapeWeight(i); int last = mesh.GetBlendShapeFrameCount(i) - 1; if (Mathf.Abs(w) < .01f || last < 0) continue; float full = mesh.GetBlendShapeFrameWeight(i, last); if (Mathf.Abs(full) < .01f) continue;
                if (sum == null) { sum = new Vector3[mesh.vertexCount]; delta = new Vector3[mesh.vertexCount]; } mesh.GetBlendShapeFrameVertices(i, last, delta, null, null); w /= full; for (int v = 0; v < sum.Length; v++) sum[v] += delta[v] * w;
            }
            return sum;
        }
        // They were set to something else and stand still again (while they move it is left as it was taken).
        static bool Reshaped(Garment g)
        {
            if (g.ShapeWeights == null || g.Skin == null) return false; if (g.ShapeSeen == null) g.ShapeSeen = (float[])g.ShapeWeights.Clone(); bool other = false, still = true;
            for (int i = 0; i < g.ShapeSeen.Length; i++) { float w = g.Skin.GetBlendShapeWeight(i); other |= Mathf.Abs(w - g.ShapeWeights[i]) > .5f; still &= Mathf.Abs(w - g.ShapeSeen[i]) < .05f; g.ShapeSeen[i] = w; }
            return other && still;
        }
        // The private copy of its mesh that is shown.
        static bool Copy(Garment g)
        {
            if (g.Clone != null) return true; g.Clone = UnityEngine.Object.Instantiate(g.Original) as Mesh; if (g.Clone == null) return false;
            g.Clone.name = g.Original.name + " [soft body garment follow]"; g.Clone.hideFlags = HideFlags.DontSave; g.Clone.MarkDynamic();
            g.Vertices = (Vector3[])g.OriginalVertices.Clone(); g.Normals = (Vector3[])g.OriginalNormals.Clone();
            C2MeshOwnership.Show(g.Skin, g.Clone, g.Original); return true;
        }
        static void Put(Garment g, Vector3[] vertices, Vector3[] normals)
        {
            if (g.Shape != null) { if (g.Unshaped == null) g.Unshaped = new Vector3[vertices.Length]; Vector3[] to = g.Unshaped, key = g.Shape; for (int v = 0; v < to.Length; v++) { to[v].x = vertices[v].x - key[v].x; to[v].y = vertices[v].y - key[v].y; to[v].z = vertices[v].z - key[v].z; } vertices = to; }
            g.Clone.vertices = vertices; g.Clone.normals = normals; g.Written++;
        }

        // Binds a garment against the body's current native pose. A garment with nothing near the breasts
        // keeps its original mesh and is never written.
        bool BindGarment(Garment g, Lease body)
        {
            g.Tried = true; if (!Take(g)) return false; UpdateGarmentMatrices(g);
            Transform[] bones = g.Bones; Vector3[] vertices = g.OriginalVertices; BoneWeight[] weights = g.Weights;

            // Candidate skin: breast vertices and their surroundings (their offsets are zero where unsimulated).
            // Her own arms and legs are left out: a hand on the breast is nearer to the cloth than the skin under it.
            bool[] limb = LimbBones(bones), skinLimb = LimbBones(body.Bones), arm = LimbBones(bones, ArmNames), skinArm = LimbBones(body.Bones, ArmNames), brought = null;
            if (g.Accessory != null) { brought = new bool[bones.Length]; for (int b = 0; b < bones.Length; b++) brought[b] = bones[b] != null && bones[b].IsChildOf(g.Accessory); }
            Vector3[] w = body.World; Bounds box = new Bounds(); bool any = false;
            for (int v = 0; v < w.Length; v++)
            {
                if (body.Profiles[v].Region != C2TissueProfiles.Region.Breast && !LowerSkin(body.Profiles[v].Region)) continue;
                if (!any) { box = new Bounds(w[v], Vector3.zero); any = true; } else box.Encapsulate(w[v]);
            }
            if (!any) return false;
            box.Expand(2f * GarmentReach + .02f);
            float cell = GarmentReach; Dictionary<long, List<int>> grid = new Dictionary<long, List<int>>();
            for (int v = 0; v < w.Length; v++)
            {
                if (!box.Contains(w[v])) continue;
                C2TissueProfiles.VertexProfile at = body.Profiles[v]; bool[] off = LowerSkin(at.Region) ? skinArm : skinLimb;
                if (On(off, at) > .5f) continue;
                long key = CellKey(w[v], cell); List<int> list;
                if (!grid.TryGetValue(key, out list)) { list = new List<int>(); grid.Add(key, list); }
                list.Add(v);
            }
            List<int> ids = new List<int>(); List<int> near = new List<int>(); List<float> share = new List<float>();
            int[] bi = new int[GarmentNeighbours]; float[] bd = new float[GarmentNeighbours];
            float reach2 = GarmentReach * GarmentReach;
            for (int v = 0; v < vertices.Length; v++)
            {
                float held = On(limb, weights[v]), heldArm = On(arm, weights[v]); if (heldArm >= LimbTo || brought != null && On(brought, weights[v]) > .5f) continue;
                Vector3 p = Weighted(g.Matrices, weights[v]).MultiplyPoint3x4(vertices[v]);
                if (!Finite(p) || !box.Contains(p)) continue;
                for (int j = 0; j < GarmentNeighbours; j++) { bi[j] = -1; bd[j] = float.MaxValue; }
                int cx = Mathf.FloorToInt(p.x / cell), cy = Mathf.FloorToInt(p.y / cell), cz = Mathf.FloorToInt(p.z / cell);
                for (int dx = -1; dx <= 1; dx++) for (int dy = -1; dy <= 1; dy++) for (int dz = -1; dz <= 1; dz++)
                {
                    List<int> list;
                    if (!grid.TryGetValue(Key(cx + dx, cy + dy, cz + dz), out list)) continue;
                    for (int n = 0; n < list.Count; n++)
                    {
                        int k = list[n]; float d2 = (w[k] - p).sqrMagnitude;
                        if (d2 >= reach2 || d2 >= bd[GarmentNeighbours - 1]) continue;
                        int at = GarmentNeighbours - 1;
                        while (at > 0 && bd[at - 1] > d2) { bd[at] = bd[at - 1]; bi[at] = bi[at - 1]; at--; }
                        bd[at] = d2; bi[at] = k;
                    }
                }
                if (bi[0] < 0) continue;
                if (LowerSkin(body.Profiles[bi[0]].Region)) held = heldArm;
                else
                {   // what counts is a limb that the skin under it is not on: the hips are carried by the legs too
                    held = Mathf.Max(heldArm, held - On(skinLimb, body.Profiles[bi[0]])); if (held >= LimbTo) continue; if (body.Profiles[bi[0]].Region == C2TissueProfiles.Region.Breast) g.OnBreasts = true;
                } // over the butt or thighs, cloth on her legs follows too
                float d0 = Mathf.Sqrt(bd[0]);
                float fade = d0 <= GarmentFull ? 1f : 1f - Mathf.SmoothStep(0f, 1f, (d0 - GarmentFull) / (GarmentReach - GarmentFull));
                if (held > LimbFrom) fade *= 1f - Mathf.SmoothStep(0f, 1f, (held - LimbFrom) / (LimbTo - LimbFrom));
                if (fade <= .001f) continue;
                // Inverse-distance blend of the nearest skin vertices, so cloth over a seam or the cleavage
                // takes a smooth mix rather than jumping between breasts.
                float sum = 0f; float[] wt = new float[GarmentNeighbours];
                for (int j = 0; j < GarmentNeighbours; j++)
                    if (bi[j] >= 0) { wt[j] = 1f / (bd[j] + .002f * .002f); sum += wt[j]; }
                ids.Add(v);
                for (int j = 0; j < GarmentNeighbours; j++)
                { near.Add(bi[j] < 0 ? 0 : bi[j]); share.Add(bi[j] < 0 ? 0f : fade * wt[j] / sum); }
            }
            if (ids.Count == 0) return false;
            g.Ids = ids.ToArray(); g.Body = near.ToArray(); g.Weight = share.ToArray(); g.Offset = new Vector3[g.Ids.Length];
            g.Gap0 = new float[g.Ids.Length];
            for (int k = 0; k < g.Ids.Length; k++)
            {
                int v = g.Ids[k]; Vector3 p = Weighted(g.Matrices, weights[v]).MultiplyPoint3x4(vertices[v]);
                Vector3 nrm; g.Gap0[k] = SkinGap(g, k, body, p, false, out nrm);
            }
            BuildGarmentWeld(g); BuildGarmentSpan(g); return Copy(g);
        }

        static long Key(int x, int y, int z) { return ((long)(x & 0x1FFFFF) << 42) | ((long)(y & 0x1FFFFF) << 21) | (long)(z & 0x1FFFFF); }
        static long CellKey(Vector3 p, float cell) { return Key(Mathf.FloorToInt(p.x / cell), Mathf.FloorToInt(p.y / cell), Mathf.FloorToInt(p.z / cell)); }

        // Weighted signed clearance of a garment point above its skin neighbours (native or displayed skin).
        static float SkinGap(Garment g, int k, Lease body, Vector3 p, bool displayed, out Vector3 normal)
        {
            float gap = 0f, sum = 0f; normal = Vector3.zero; int o = k * GarmentNeighbours;
            Vector3[] delta = displayed ? body.DisplayedDelta : null;
            Vector3[] normals = displayed && body.UploadedNormals != null ? body.UploadedNormals : body.OriginalNormals;
            for (int j = 0; j < GarmentNeighbours; j++)
            {
                float s = g.Weight[o + j]; if (s <= 0f) continue;
                int b = g.Body[o + j];
                Vector3 skin = body.World[b]; if (delta != null && b < delta.Length) skin += Forward(body, b, delta[b]);
                Vector3 n = Forward(body, b, normals[b]); float len = n.magnitude; if (len < 1e-8f) continue; n /= len;
                gap += s * Vector3.Dot(p - skin, n); normal += s * n; sum += s;
            }
            if (sum <= 0f) return 0f;
            normal = normal.sqrMagnitude > 1e-12f ? normal.normalized : Vector3.zero;
            return gap / sum;
        }

        internal static float GarmentClearance = .0006f; // kept above the skin where the cloth already sat outside it

        static void BuildGarmentWeld(Garment g)
        {
            Vector3[] v = g.OriginalVertices; g.Weld = new int[v.Length];
            Dictionary<Vector3, int> first = new Dictionary<Vector3, int>();
            for (int i = 0; i < v.Length; i++)
            {
                int head;
                if (!first.TryGetValue(v[i], out head)) { head = i; first.Add(v[i], i); }
                g.Weld[i] = head;
            }
            g.Shade = new int[v.Length]; Vector3[] nrm = g.OriginalNormals; Dictionary<int, List<int>> sides = new Dictionary<int, List<int>>();
            for (int i = 0; i < v.Length; i++)
            {
                List<int> heads; if (!sides.TryGetValue(g.Weld[i], out heads)) sides.Add(g.Weld[i], heads = new List<int>());
                int h = -1; for (int k = 0; k < heads.Count && h < 0; k++) if (Vector3.Dot(nrm[heads[k]], nrm[i]) > 0f) h = heads[k];
                if (h < 0) { h = i; heads.Add(i); } g.Shade[i] = h;
            }
            bool[] bound = new bool[v.Length]; for (int k = 0; k < g.Ids.Length; k++) bound[g.Weld[g.Ids[k]]] = true;
            List<int> tris = new List<int>();
            for (int t = 0; t + 2 < g.Triangles.Length; t += 3)
                if (bound[g.Weld[g.Triangles[t]]] || bound[g.Weld[g.Triangles[t + 1]]] || bound[g.Weld[g.Triangles[t + 2]]]) tris.Add(t);
            g.AffectedTris = tris.ToArray();
        }

        // Which bound points pull on which: along the cloth's own edges.
        static void BuildGarmentSpan(Garment g)
        {
            int n = g.Ids.Length; Dictionary<int, int> node = new Dictionary<int, int>(); List<int> first = new List<int>(); C2ClothPass.Tight t0 = g.Tight = new C2ClothPass.Tight(); t0.Node = new int[n];
            for (int k = 0; k < n; k++) { int h = g.Weld[g.Ids[k]], i; if (!node.TryGetValue(h, out i)) { i = first.Count; node.Add(h, i); first.Add(k); } t0.Node[k] = i; }
            List<int>[] next = new List<int>[first.Count]; for (int i = 0; i < next.Length; i++) next[i] = new List<int>(); double sum = 0; int count = 0;
            for (int a = 0; a < g.AffectedTris.Length; a++) for (int q = 0; q < 3; q++)
            {
                int t = g.AffectedTris[a], x = g.Triangles[t + q], y = g.Triangles[t + (q + 1) % 3], i, j; if (!node.TryGetValue(g.Weld[x], out i) || !node.TryGetValue(g.Weld[y], out j) || i == j) continue;
                float d = (Weighted(g.Matrices, g.Weights[x]).MultiplyPoint3x4(g.OriginalVertices[x]) - Weighted(g.Matrices, g.Weights[y]).MultiplyPoint3x4(g.OriginalVertices[y])).magnitude; if (!(d <= C2ClothWall.Reach)) continue;
                if (!next[i].Contains(j)) next[i].Add(j); if (!next[j].Contains(i)) next[j].Add(i); sum += d; count++;
            }
            List<int> all = new List<int>(); t0.NextStart = new int[next.Length + 1]; for (int i = 0; i < next.Length; i++) { all.AddRange(next[i]); t0.NextStart[i + 1] = all.Count; }
            t0.Next = all.ToArray(); t0.First = first.ToArray(); t0.Edge = count > 0 ? (float)(sum / count) : .01f;
            t0.Way = new float[next.Length]; t0.Work = new float[next.Length]; t0.Pull = new float[next.Length];
        }

        static void UpdateGarmentMatrices(Garment g)
        {
            for (int i = 0; i < g.Used.Length; i++) { int b = g.Used[i]; g.Matrices[b] = g.Bones[b] == null ? Matrix4x4.identity : g.Bones[b].localToWorldMatrix * g.Bind[b]; }
        }

        // Call after the body's display for this frame is final.
        void ApplyGarments()
        {
            if (!GarmentsFollow) { if (garments.Count > 0) ReleaseGarments(); ClearWalls(); return; }
            if (Time.realtimeSinceStartup >= nextGarmentRefresh) RefreshGarments();
            if (garments.Count == 0) { ClearWalls(); return; }
            Lease body = null;
            for (int i = 0; i < meshes.Count; i++) if (meshes[i].Body && meshes[i].CapturedNow) { body = meshes[i]; break; }
            if (body == null) return;
            bool showing = body.Uploaded && body.DisplayedDelta != null && body.Skin != null && body.Skin.sharedMesh == body.Clone;
            bool moved = false, removed = false; following.Clear();
            for (int i = garments.Count - 1; i >= 0; i--)
            {
                Garment g = garments[i];
                if (g.Skin == null || (g.Clone != null && g.Skin.sharedMesh != g.Clone) || (g.Clone == null && g.Skin.sharedMesh != g.Original && g.Skin.sharedMesh != g.Found))
                { ReleaseGarment(g); garments.RemoveAt(i); removed = true; continue; }
                if (!g.Skin.enabled || !g.Skin.gameObject.activeInHierarchy) continue;
                if (!showing) { RestoreGarment(g); continue; }
                if (g.Ids == null)
                {
                    if (g.Tried) continue;
                    bool ok = false;
                    try { ok = BindGarment(g, body); } catch { ok = false; }
                    if (!ok && g.Hanging != null) try { Copy(g); } catch { } // nothing of it near the soft skin, but it hangs over her
                    if (!ok) { if (g.Clone != null && g.Hanging == null) { UnityEngine.Object.Destroy(g.Clone); g.Clone = null; } g.Ids = null; continue; }
                }
                // Settled: a newer result that showed nothing new, in the same pose, changes no cloth either.
                if ((g.BodySequence == body.DisplayedSequence || g.BodySequence >= 0 && g.BodyPose == body.PoseRevision) && ReferenceEquals(g.BodyLease, body) && ReferenceEquals(g.BodyDelta, body.DisplayedDelta)) continue;
                // The skin under it lies on its pose and so does it: only the butt or thighs moved.
                if (!g.Uploaded && Still(g, body.DisplayedDelta)) { g.BodySequence = body.DisplayedSequence; g.BodyLease = body; g.BodyDelta = body.DisplayedDelta; g.BodyPose = body.PoseRevision; continue; }
                try { ReadyFollow(g, body); following.Add(g); } catch { RestoreGarment(g); }
            }
            if (following.Count > 0)
            {
                moved = true; FollowAll();
                for (int i = 0; i < following.Count; i++) { Garment g = following[i]; try { if (g.Failed) RestoreGarment(g); else ShowFollow(g, body); } catch { RestoreGarment(g); } } following.Clear();
            }
            int worn = 0; for (int i = 0; i < garments.Count; i++) if (Worn(garments[i])) worn++;
            if (worn != wornBefore) { wornBefore = worn; removed = true; } // taken off or put on
            if (!showing) ClearWalls(); else if (moved || removed) try { HoldSkin(body); } catch { ClearWalls(); }
        }

        static bool Still(Garment g, Vector3[] delta)
        {
            if (g.Under == null)
            {
                HashSet<int> under = new HashSet<int>(); for (int i = 0; i < g.Body.Length; i++) if (g.Weight[i] > 0f) under.Add(g.Body[i]);
                g.Under = new int[under.Count]; under.CopyTo(g.Under);
            }
            foreach (int b in g.Under) if (b < delta.Length) { Vector3 d = delta[b]; if (d.x != 0f || d.y != 0f || d.z != 0f) return false; }
            return true;
        }
        internal static bool Spread = true; // the loops below over several threads (the same results)
        readonly bool[] followAny = new bool[C2HostParallel.MaxChunks];
        static int GarmentChunks(int rows) { return Spread ? C2HostParallel.ChunkCount(rows) : 1; }
        C2WorkerPool.Body wallSkin, wallBack; Lease holdMesh;

        // Everything of a garment's step that only the main thread can do: bones, and what is worked out once for this skin.
        void ReadyFollow(Garment g, Lease body)
        {
            UpdateGarmentMatrices(g); C2ClothMath q = g.Loops;
            if (DirectFollow && !g.OnBreasts)
            {
                if (!ReferenceEquals(g.DirectBody, body)) { g.DirectBody = body; g.DirectState = 0; } // a new skin (another layout): look again
                if (g.DirectState == 0) { try { PrepareDirect(g, body); } catch { g.DirectState = -1; } }
            }
            bool direct = g.DirectState > 0;
            if (q == null || !ReferenceEquals(q.Ids, g.Ids))
            {
                q = new C2ClothMath { Ids = g.Ids, Body = g.Body, Share = g.Weight, Gap0 = g.Gap0, Original = g.OriginalVertices, Offset = g.Offset };
                q.SetWeights(g.Weights, g.Bones.Length); g.HeadOf = C2ClothMath.HeadsOf(g.Ids, g.Weld); g.Loops = q; g.CoverBody = g.PassBody = null;
            }
            // The loops' view of this frame: the skin's arrays (they swap) and the garment's bones.
            q.Delta = body.DisplayedDelta; q.Rest = body.OriginalVertices; q.Blend = body.BlendOffset; q.Normal0 = body.OriginalNormals; q.World = body.World; q.AxisX = body.AxisX; q.AxisY = body.AxisY; q.AxisZ = body.AxisZ;
            q.Normal1 = body.UploadedNormals != null && body.UploadedNormals.Length == body.OriginalNormals.Length ? body.UploadedNormals : body.OriginalNormals;
            q.Most = MaximumWorldDelta; q.Clearance = GarmentClearance; for (int i = 0; i < g.Used.Length; i++) q.SetBone(g.Used[i], g.Matrices[g.Used[i]]);
            if (direct) { q.Place = g.Place; q.Gap0m = g.Gap0m; q.Direct = g.Direct; q.Scale = g.MeshScale; q.TurnFrom = g.TurnFrom; q.TurnTo = g.TurnTo; }
            else if (g.Turning == null) g.Turning = new C2ClothShade(g.Triangles, g.AffectedTris, g.Shade);
            if (HoldBetween && !ReferenceEquals(g.CoverBody, body)) { g.CoverBody = body; g.Cover = null; try { PrepareCover(g, body); } catch (Exception) { g.Cover = null; } }
            if (direct || g.Cover != null) { q.ToSkin = C2ClothMath.Of(g.ToSkin); q.FromSkin = C2ClothMath.Of(g.FromSkin); }
            Vector3 mid = q.World[g.Under[0] < q.World.Length ? g.Under[0] : 0]; q.MidX = mid.x; q.MidY = mid.y; q.MidZ = mid.z;
            if (C2Vectors.On && !ReferenceEquals(g.PassBody, body)) { g.Pass = new C2ClothPass(q, g.Under, g.HeadOf, direct ? null : g.Turning, g.Weights); g.PassBody = body; }
        }

        // The garments of this frame, each on one thread: the dearest first, and whoever is free takes the next.
        static readonly List<Garment> following = new List<Garment>(); static int nextFollow;
        static readonly Comparison<Garment> dearest = delegate (Garment a, Garment b) { return Cost(b).CompareTo(Cost(a)); };
        static int Cost(Garment g) { return g.DirectState > 0 ? g.Ids.Length + (g.Cover != null ? g.Cover.Row.Length : 0) : g.Ids.Length * 4; }
        const int CostPerThread = 6000; // less is not worth waking one up for
        static readonly C2WorkerPool.Body followSome = delegate (int start, int end, int chunk) { for (int i; (i = System.Threading.Interlocked.Increment(ref nextFollow) - 1) < following.Count; ) FollowWhole(following[i]); };
        static void FollowAll()
        {
            long lap = 0; Clock(ref lap); following.Sort(dearest); int cost = 0; for (int i = 0; i < following.Count; i++) cost += Cost(following[i]);
            int threads = Spread ? Math.Min(C2HostParallel.ChunkCount(int.MaxValue), Math.Min(following.Count, 1 + cost / CostPerThread)) : 1;
            nextFollow = 0; C2HostParallel.For(threads, threads, followSome); Lap(ref lap, 5);
        }
        static void FollowWhole(Garment g)
        {
            g.Failed = false;
            try
            {
                bool direct = g.DirectState > 0;
                if (g.Pass == null) g.Moves = FollowPlain(g);
                else g.Moves = direct ? g.Pass.Direct(g.Cover, g.OriginalVertices, g.OriginalNormals, g.Vertices, g.Normals) : g.Pass.Full(g.OnBreasts ? g.Tight : null, g.Cover, g.Matrices, g.OriginalVertices, g.OriginalNormals, g.Vertices, g.Normals);
            }
            catch { g.Failed = true; }
        }
        // The same point by point, where the processor's vector instructions cannot be had.
        static bool FollowPlain(Garment g)
        {
            C2ClothMath q = g.Loops; int n = g.Ids.Length, vn = g.OriginalVertices.Length; bool any = false;
            if (g.DirectState > 0)
            {
                if (!q.DirectRows(0, n)) return false; if (g.Cover != null && g.Cover.LackRows(q, 0, g.Cover.Row.Length)) g.Cover.LiftRows(q, 0, n);
                C2ClothMath.WeldRows(g.HeadOf, g.Offset, g.TurnFrom, g.TurnTo, g.OriginalVertices, g.OriginalNormals, g.Vertices, g.Normals, 0, vn); return true;
            }
            if (g.World == null) { g.World = new Vector3[n]; g.Map = new C2ClothMath.Map[n]; g.In = new Vector3[g.Tight.First.Length]; g.Maps = new Matrix4x4[vn]; }
            // Where each bound point goes with the skin. Never closer to the deformed skin than it sat on the native skin: the cloth
            // only interpolates the skin between its neighbours, and tight cloth sits under 1 mm above it.
            for (int k = 0; k < n; k++) any |= q.Full(k, out g.Map[k], out g.World[k].x, out g.World[k].y, out g.World[k].z); if (!any) return false;
            C2ClothPass.Tight t = g.Tight; if (g.OnBreasts) { q.Ways(g.World, t.First, g.In, t.Way); C2ClothWall.Tighten(t.Way, t.NextStart, t.Next, t.Edge, t.Work, t.Pull); }
            if (!q.Backs(g.World, g.Map, t.Node, g.In, g.OnBreasts ? t.Pull : null)) return false; if (g.Cover != null && g.Cover.LackRows(q, 0, g.Cover.Row.Length)) g.Cover.LiftRows(q, 0, n);
            for (int v = 0; v < vn; v++) { int k = g.HeadOf[v]; g.Vertices[v] = k < 0 ? g.OriginalVertices[v] : g.OriginalVertices[v] + g.Offset[k]; }
            foreach (int v in g.Turning.Touched) g.Maps[v] = Weighted(g.Matrices, g.Weights[v]);
            g.Turning.Turn(g.Maps, g.OriginalVertices, g.OriginalNormals, g.Vertices, g.Normals); return true;
        }
        void ShowFollow(Garment g, Lease body)
        {
            g.BodySequence = body.DisplayedSequence; g.BodyLease = body; g.BodyDelta = body.DisplayedDelta; g.BodyPose = body.PoseRevision; if (!g.Moves && !g.Uploaded) return;
            if (!g.Moves) { Array.Copy(g.OriginalVertices, g.Vertices, g.Vertices.Length); Array.Copy(g.OriginalNormals, g.Normals, g.Normals.Length); }
            long lap = 0; Clock(ref lap); Put(g, g.Vertices, g.Normals); Lap(ref lap, 6); g.Uploaded = g.Moves;
        }

        internal static bool DirectFollow = true; internal static float DirectWeights = .2f; // how far a point's bone weights may be from its skin's
        // Where the garment's mesh lies in the skin's: from the bind poses of the bone that carries most of it.
        static bool SkinSpace(Garment g, Lease body)
        {
            if (body.Bones == null || body.Bind == null || g.Bones == null || g.Bind == null) return false;
            Dictionary<Transform, int> at = new Dictionary<Transform, int>(); for (int i = 0; i < body.Bones.Length; i++) if (body.Bones[i] != null) at[body.Bones[i]] = i;
            float[] use = new float[g.Bones.Length]; int best = -1;
            for (int k = 0; k < g.Ids.Length; k++) { BoneWeight w = g.Weights[g.Ids[k]]; if (w.boneIndex0 >= 0 && w.boneIndex0 < use.Length) use[w.boneIndex0] += w.weight0; }
            for (int i = 0; i < use.Length; i++) if (use[i] > 0f && g.Bones[i] != null && at.ContainsKey(g.Bones[i]) && (best < 0 || use[i] > use[best])) best = i;
            if (best < 0) return false;
            g.ToSkin = body.Bind[at[g.Bones[best]]].inverse * g.Bind[best]; g.FromSkin = g.ToSkin.inverse;
            for (int i = 0; i < use.Length; i++)
            {   // every other bone must say the same
                if (i == best || use[i] <= 0f || g.Bones[i] == null || !at.ContainsKey(g.Bones[i])) continue;
                Matrix4x4 other = body.Bind[at[g.Bones[i]]].inverse * g.Bind[i]; int step = Math.Max(1, g.Ids.Length / 32);
                for (int k = 0; k < g.Ids.Length; k += step) { Vector3 p = g.OriginalVertices[g.Ids[k]]; if ((other.MultiplyPoint3x4(p) - g.ToSkin.MultiplyPoint3x4(p)).sqrMagnitude > .0005f * .0005f) return false; }
            }
            // Turned, mirrored or scaled evenly: anything else would bend directions.
            float x = g.ToSkin.MultiplyVector(Vector3.right).magnitude, y = g.ToSkin.MultiplyVector(Vector3.up).magnitude, z = g.ToSkin.MultiplyVector(Vector3.forward).magnitude;
            return x > 1e-6f && Mathf.Abs(y - x) < .01f * x && Mathf.Abs(z - x) < .01f * x;
        }
        // Does it lie in the skin's mesh space, on the same bones? Each point is checked in the pose she has now: its bone
        // map against its nearest skin point's, where its rest place lands, and its bone weights against the skin's.
        void PrepareDirect(Garment g, Lease body)
        {
            g.DirectState = -1;
            int n = body.World.Length; Vector3[] bo = body.OriginalVertices, n0 = body.OriginalNormals;
            if (bo == null || n0 == null || bo.Length < n || n0.Length < n || body.AxisX == null || body.AxisX.Length < n || body.DisplayedDelta == null || !SkinSpace(g, body)) return;
            Vector3[] blend = body.BlendOffset; if (blend == null || blend.Length < n) return; Vector3[] place = new Vector3[g.Ids.Length];
            Transform[] bb = body.Bones; BoneWeight[] bw = body.Weights; bool weigh = bb != null && bw != null && bw.Length >= n && g.Bones != null;
            int m = g.Ids.Length, scaled = 0; double scale = 0; g.Direct = new bool[m]; g.Gap0m = new float[m];
            Dictionary<string, float> wg = new Dictionary<string, float>(), wb = new Dictionary<string, float>();
            for (int k = 0; k < m; k++)
            {
                int v = g.Ids[k], o = k * GarmentNeighbours, b0 = -1; float best = 0f, sum = 0f, gap = 0f, all = 0f; Vector3 at = place[k] = g.ToSkin.MultiplyPoint3x4(g.OriginalVertices[v]);
                for (int j = 0; j < GarmentNeighbours; j++)
                {
                    float s = g.Weight[o + j]; int b = g.Body[o + j]; if (s <= 0f || b >= n) continue; all += s;
                    if (s > best) { best = s; b0 = b; }
                    float l = n0[b].magnitude; if (l < 1e-8f) continue; gap += s * Vector3.Dot(at - bo[b] - blend[b], n0[b] / l); sum += s;
                }
                if (b0 < 0) continue; g.Gap0m[k] = sum > 0f ? gap / sum : 0f;
                Matrix4x4 whole = Weighted(g.Matrices, g.Weights[v]), map = whole * g.FromSkin;
                Vector3 mx = new Vector3(map.m00, map.m10, map.m20), my = new Vector3(map.m01, map.m11, map.m21), mz = new Vector3(map.m02, map.m12, map.m22);
                Vector3 ax = body.AxisX[b0], ay = body.AxisY[b0], az = body.AxisZ[b0]; float size = ax.magnitude + ay.magnitude + az.magnitude; if (!(size > 1e-8f)) continue;
                float turn = ((mx - ax).magnitude + (my - ay).magnitude + (mz - az).magnitude) / size;
                Vector3 there = whole.MultiplyPoint3x4(g.OriginalVertices[v]) - body.World[b0], here = Forward(body, b0, at - bo[b0] - blend[b0]);
                bool same = turn < .03f && (there - here).magnitude < .001f;
                if (same && weigh)
                {
                    wg.Clear(); wb.Clear(); AddWeights(wg, g.Bones, g.Weights[v], 1f);
                    for (int j = 0; j < GarmentNeighbours; j++) { float s = g.Weight[o + j]; int b = g.Body[o + j]; if (s > 0f && b < n) AddWeights(wb, bb, bw[b], s / all); }
                    float diff = 0f; float w;
                    foreach (KeyValuePair<string, float> e in wg) diff += Mathf.Abs(e.Value - (wb.TryGetValue(e.Key, out w) ? w : 0f));
                    foreach (KeyValuePair<string, float> e in wb) if (!wg.ContainsKey(e.Key)) diff += e.Value;
                    same = diff < DirectWeights;
                }
                g.Direct[k] = same; scale += size / 3f; scaled++;
            }
            if (scaled == 0) return;
            g.MeshScale = (float)(scale / scaled); g.Place = place; int vn = g.OriginalVertices.Length;
            g.TurnFrom = new Vector3[m]; g.TurnTo = new Vector3[m]; g.DirectState = 1;
        }
        static void AddWeights(Dictionary<string, float> to, Transform[] bones, BoneWeight w, float scale)
        {
            AddWeight(to, bones, w.boneIndex0, w.weight0 * scale); AddWeight(to, bones, w.boneIndex1, w.weight1 * scale);
            AddWeight(to, bones, w.boneIndex2, w.weight2 * scale); AddWeight(to, bones, w.boneIndex3, w.weight3 * scale);
        }
        static void AddWeight(Dictionary<string, float> to, Transform[] bones, int i, float w)
        {
            if (w <= 0f || i < 0 || i >= bones.Length || bones[i] == null) return; string key = bones[i].name; float had; to[key] = (to.TryGetValue(key, out had) ? had : 0f) + w;
        }
        internal static bool HoldBetween = true;
        // The skin between the garment's points stays under it as at rest (C2ClothCover).
        // Only where the garment's mesh lies in the skin's space. Over the breasts cloth is pulled tight and the wall holds the skin:
        // a garment that lies there too (a bodysuit) holds the butt and thighs only.
        static void PrepareCover(Garment g, Lease body)
        {
            int n = body.World.Length; Vector3[] at = body.OriginalVertices, blend = body.BlendOffset, normal = body.OriginalNormals; if (at == null || blend == null || normal == null || at.Length < n || blend.Length < n || normal.Length < n || !SkinSpace(g, body)) return;
            List<int> rows = new List<int>(); Vector3[] skin = new Vector3[n];
            for (int r = 0; r < n; r++)
            {   // also skin that never moves: the cloth over it may, next to where the soft part ends
                C2TissueProfiles.Region on = body.Profiles[r].Region;
                if (g.OnBreasts ? !LowerSkin(on) : on == C2TissueProfiles.Region.Breast || on == C2TissueProfiles.Region.UpperArm || on == C2TissueProfiles.Region.Cheek) continue;
                skin[r] = at[r] + blend[r]; rows.Add(r);
            }
            Vector3[] cloth = new Vector3[g.OriginalVertices.Length]; for (int v = 0; v < cloth.Length; v++) cloth[v] = g.ToSkin.MultiplyPoint3x4(g.OriginalVertices[v]);
            g.Cover = C2ClothCover.Build(skin, normal, rows, cloth, g.Triangles, g.AffectedTris, g.HeadOf, g.Ids.Length);
        }

        void RestoreGarment(Garment g)
        {
            g.BodySequence = -1; g.BodyLease = null; g.BodyDelta = null;
            if (!g.Uploaded || g.Clone == null || g.Skin == null || g.Skin.sharedMesh != g.Clone) { g.Uploaded = false; return; }
            Array.Copy(g.OriginalVertices, g.Vertices, g.Vertices.Length); Array.Copy(g.OriginalNormals, g.Normals, g.Normals.Length);
            Put(g, g.Vertices, g.Normals); g.Uploaded = false;
        }

        void RestoreGarments() { for (int i = 0; i < garments.Count; i++) RestoreGarment(garments[i]); ClearWalls(); }

        // The skin as it is shown, held under the clothes as they are shown (C2ClothWall). The physics and
        // everything that asks for the skin keep the real one; only the picture gets this (LayerJiggle).
        void ClearWalls() { EndWall(); for (int i = 0; i < meshes.Count; i++) meshes[i].WallOn = false; }
        static bool Worn(Garment g) { return g.Skin != null && g.Clone != null && g.Uploaded && g.Skin.enabled && g.Skin.gameObject.activeInHierarchy && g.Turning != null; }
        static readonly List<Garment> poseWorn = new List<Garment>();
        static readonly C2WorkerPool.Body PoseWalls = delegate (int start, int end, int chunk) { for (int i = start; i < end; i++) poseWorn[i].Wall.Pose(poseWorn[i].Turning.Shown); };
        // With vector instructions all of it runs beside the main thread, that has the skirt and the uploads to do meanwhile (LayerJiggle, which
        // waits for it: nothing of it is a frame late). The garments' grids as in FollowAll, the dearest first; the garments hold the skin in
        // their own order, each goes on from the last.
        static readonly List<Garment> poseOrder = new List<Garment>(); static readonly Comparison<Garment> mostFaces = delegate (Garment a, Garment b) { return b.Wall.Faces3.CompareTo(a.Wall.Faces3); };
        static readonly C2WorkerPool wallMaster = new C2WorkerPool(Math.Min(1, C2WorkerPool.Threads), "Soft body wall "), wallPool = new C2WorkerPool(Math.Min(2, C2WorkerPool.Threads), "Soft body wall helper "); static Lease wallRuns; static int nextPose; static bool wallAny;
        static readonly C2WorkerPool.Body poseSome = delegate (int start, int end, int chunk) { for (int i; (i = System.Threading.Interlocked.Increment(ref nextPose) - 1) < poseOrder.Count; ) { Garment g = poseOrder[i]; g.Wall.PoseFast(g.Pass.Shown); } };
        static readonly C2WorkerPool.Body wallWork = delegate (int start, int end, int chunk)
        {
            Lease mesh = wallRuns; C2ClothWall.Sheet sheet = mesh.WallSheet; C2WorkerPool pool = Spread ? wallPool : null; long lap = 0; Clock(ref lap); wallAny = false;
            sheet.SetFast(mesh.World, mesh.AxisX, mesh.AxisY, mesh.AxisZ, mesh.DisplayedDelta, mesh.UploadedNormals); Lap(ref lap, 7);
            nextPose = 0; if (pool != null) pool.For(poseOrder.Count, 1, poseSome); else poseSome(0, 0, 0); Lap(ref lap, 9);
            for (int i = 0; i < poseWorn.Count; i++) poseWorn[i].Wall.HoldFast(poseWorn[i].Pass.Shown, pool); Lap(ref lap, 8);
            sheet.SpreadFast(); wallAny = sheet.BackFast(mesh.AxisX, mesh.AxisY, mesh.AxisZ, mesh.WallPush); Lap(ref lap, 10);
        };
        // Waits for the wall, if one is being worked out: before anything it reads changes, and before its result is shown.
        static void EndWall()
        {
            Lease mesh = wallRuns; if (mesh == null) return; wallRuns = null; mesh.WallOn = false; if (Spread) try { wallMaster.Join(wallPool); } catch { return; } mesh.WallOn = wallAny; mesh.WallNew = true;
        }
        void HoldSkin(Lease mesh)
        {
            EndWall(); if (!Settings.On(SB.Breasts)) { mesh.WallOn = false; return; } int n = mesh.World.Length; poseWorn.Clear(); for (int i = 0; i < garments.Count; i++) if (garments[i].OnBreasts && Worn(garments[i])) poseWorn.Add(garments[i]); // the sheet is the breasts only
            if (poseWorn.Count == 0 || mesh.UploadedNormals == null || mesh.UploadedNormals.Length != n || mesh.DisplayedDelta.Length != n) { mesh.WallOn = false; return; }
            if (mesh.WallPush == null || mesh.WallPush.Length != n || !ReferenceEquals(mesh.WallTriangles, mesh.Triangles))
            {
                bool[] may = new bool[n]; int[] sparse = mesh.SparseRows;
                if (sparse != null) for (int i = 0; i < sparse.Length; i++) may[sparse[i]] = true;
                else for (int v = 0; v < n; v++) may[v] = mesh.Profiles[v].Region == C2TissueProfiles.Region.Breast;
                // Cloth holds the breasts only: on the butt and thighs (five times as many points, under several layers) it cost
                // most of a frame; there the cloth following the skin is enough.
                C2FastSoftBackend backend = mesh.Backend as C2FastSoftBackend; C2LowerBody lower = sparse == null || backend == null ? null : backend.Lower;
                if (lower != null) foreach (int r in lower.Rows) if (r < n && mesh.Profiles[r].Region != C2TissueProfiles.Region.Breast) may[r] = false;
                mesh.WallSheet = new C2ClothWall.Sheet(mesh.World, mesh.Triangles, may); mesh.WallRows = mesh.WallSheet.Rows; mesh.WallTriangles = mesh.Triangles;
                mesh.WallPush = new Vector3[n]; mesh.WallSkin = new Vector3[n]; mesh.WallNormal = new Vector3[n];
            }
            C2ClothWall.Sheet sheet = mesh.WallSheet; Vector3[] skin = mesh.WallSkin, normal = mesh.WallNormal; int[] all = mesh.WallRows;
            for (int i = 0; i < poseWorn.Count; i++)
                if (poseWorn[i].Wall == null || !ReferenceEquals(poseWorn[i].WallSheet, sheet)) BuildWall(poseWorn[i], mesh);
            long lap = 0; Clock(ref lap); bool fast = C2Vectors.On; for (int i = 0; i < poseWorn.Count; i++) if (poseWorn[i].Pass == null || poseWorn[i].Pass.Shown == null) fast = false;
            if (fast)
            {
                poseOrder.Clear(); poseOrder.AddRange(poseWorn); poseOrder.Sort(mostFaces); wallRuns = mesh; if (Spread) wallMaster.Begin(wallWork); else { wallWork(0, 1, 0); EndWall(); } return;
            }
            if (wallSkin == null) { wallSkin = WallSkinRows; wallBack = WallBackRows; }
            holdMesh = mesh; try { C2HostParallel.For(all.Length, GarmentChunks(all.Length), wallSkin); } finally { holdMesh = null; }
            sheet.Set(skin, normal); Lap(ref lap, 7);
            if (poseWorn.Count == 1) poseWorn[0].Wall.Pose(poseWorn[0].Turning.Shown, Spread);
            else C2HostParallel.For(poseWorn.Count, Math.Min(C2HostParallel.ChunkCount(int.MaxValue), poseWorn.Count), PoseWalls);
            Lap(ref lap, 9);
            for (int i = 0; i < poseWorn.Count; i++) poseWorn[i].Wall.Hold(poseWorn[i].Turning.Shown);
            Lap(ref lap, 8); sheet.Spread(); bool any = false; Array.Clear(followAny, 0, followAny.Length);
            holdMesh = mesh; try { C2HostParallel.For(all.Length, GarmentChunks(all.Length), wallBack); } finally { holdMesh = null; }
            for (int c = 0; c < followAny.Length; c++) any |= followAny[c];
            mesh.WallOn = any; mesh.WallNew = true; Lap(ref lap, 10);
        }
        void WallSkinRows(int start, int end, int chunk)
        {
            Lease mesh = holdMesh; int[] all = mesh.WallRows; Vector3[] skin = mesh.WallSkin, normal = mesh.WallNormal;
            for (int i = start; i < end; i++)
            {
                int v = all[i]; Vector3 m = Forward(mesh, v, mesh.UploadedNormals[v]); float l = m.magnitude; normal[v] = l > 1e-8f ? m / l : Vector3.zero;
                skin[v] = mesh.World[v] + Forward(mesh, v, mesh.DisplayedDelta[v]);
            }
        }
        void WallBackRows(int start, int end, int chunk)
        {
            Lease mesh = holdMesh; int[] all = mesh.WallRows; C2ClothWall.Sheet sheet = mesh.WallSheet; bool any = false;
            for (int i = start; i < end; i++)
            {
                int v = all[i]; Vector3 d = sheet.Push(sheet.PointOf[i]), local = Vector3.zero;
                if (d != Vector3.zero) { if (InverseDisplacement(mesh.AxisX[v], mesh.AxisY[v], mesh.AxisZ[v], d, out local)) any = true; else local = Vector3.zero; }
                mesh.WallPush[v] = local;
            }
            followAny[chunk] = any;
        }
        // What lies over what, from the shapes without soft motion in the pose she has now.
        static void BuildWall(Garment g, Lease mesh)
        {
            int n = mesh.World.Length; Vector3[] normal = new Vector3[n], outward = new Vector3[g.OriginalVertices.Length];
            for (int i = 0; i < n; i++) normal[i] = Forward(mesh, i, mesh.OriginalNormals[i]).normalized;
            for (int k = 0; k < g.Ids.Length; k++) for (int j = k * GarmentNeighbours; j < (k + 1) * GarmentNeighbours; j++) if (g.Weight[j] > 0f && g.Body[j] < n) outward[g.Ids[k]] += normal[g.Body[j]] * g.Weight[j];
            mesh.WallSheet.Set(mesh.World, normal);
            g.Wall = new C2ClothWall(mesh.WallSheet, g.Turning.Posed, g.Triangles, g.AffectedTris, g.Ids, outward);
            g.WallSheet = mesh.WallSheet;
        }

        static void ReleaseGarment(Garment g)
        {
            C2MeshOwnership.Release(g.Skin, g.Clone, g.Original);
            if (g.Clone != null) UnityEngine.Object.Destroy(g.Clone);
            g.Clone = null; g.Uploaded = false;
        }

        void ReleaseGarments() { for (int i = 0; i < garments.Count; i++) ReleaseGarment(garments[i]); garments.Clear(); }

    }
}
