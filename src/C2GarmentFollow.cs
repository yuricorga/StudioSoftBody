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
        const int MaxGarments = 64, MaxGarmentVertices = 65535, GarmentNeighbours = 4;

        sealed class Garment
        {
            internal SkinnedMeshRenderer Skin; internal Transform Accessory; // the accessory it belongs to, null for clothes
            internal Mesh Original, Clone, Found; // Found: what the renderer showed when taken (see C2JellyCompat)
            internal Vector3[] OriginalVertices, OriginalNormals, Vertices, Normals, Posed, Shown;
            internal Matrix4x4[] Maps; internal int[] PosedPass; internal int Pass;
            internal BoneWeight[] Weights;
            internal Matrix4x4[] Bind;
            internal Transform[] Bones;
            internal Matrix4x4[] Matrices;
            internal int[] Triangles;
            internal bool Tried, Uploaded, JiggleShown;
            internal Vector3[] JiggleV, JiggleN; // C2JellyLayer
            // Binding: Ids[k] is the garment vertex; Body[k*4+j], Weight[k*4+j] its skin neighbours.
            internal int[] Ids, Body; internal float[] Weight;
            internal int[] Weld;           // garment vertex -> weld head (same bind position)
            internal int[] Shade;          // the same, but the two sides of double-sided cloth apart (their faces cancel out)
            internal float[] ShadeArea;    // what the faces at each shade head add up to, whichever way they point
            internal int[] AffectedTris;   // triangles touching a bound vertex
            internal float[] Gap0;            // native clearance above the skin per bound vertex
            internal Vector3[] Offset, HeadOffset; // bind-space offset per bound vertex / per weld head (work)
            internal long BodySequence = -1; internal int BodyPose; internal Lease BodyLease; internal Vector3[] BodyDelta;
            internal Vector3[] Before, After;
            // Tight cloth (C2ClothWall.Tighten): Node[k] of a bound vertex, one per weld head; First its bound vertex.
            internal int[] Node, First, NextStart, Next; internal float Edge; internal float[] Way, Work, Pull; internal Vector3[] World, In; internal Matrix4x4[] Map;
            internal C2ClothWall Wall; internal C2ClothWall.Sheet WallSheet;
        }

        readonly List<Garment> garments = new List<Garment>();
        float nextGarmentRefresh;
        int wornBefore;

        // What follows: her top and her bra, and accessories worn on the body's own chest bones (an
        // accessory bra, a harness). Gloves, socks and the rest never do, however near a hand comes.
        const int TopSlot = 0, BraSlot = 2;
        bool OwnGarment(SkinnedMeshRenderer skin, out Transform accessory)
        {
            accessory = null; if (actor == null || actor.charInfo == null) return false;
            GameObject[] clothes = actor.charInfo.objClothes, slots = actor.charInfo.objAccessory;
            if (clothes != null)
                for (int i = 0; i < clothes.Length; i++)
                    if (clothes[i] != null && skin.transform.IsChildOf(clothes[i].transform)) return i == TopSlot || i == BraSlot;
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
            return n.StartsWith("cf_", StringComparison.Ordinal) && (n.Contains("_bust0") || n.Contains("_bnip") || n.Contains("_spine0"));
        }
        // Bones of the arms and legs: what they carry (a sleeve, the hand itself) is near the breasts only
        // in some pose, and is never tied to them.
        static readonly string[] LimbNames = { "arm", "elbo", "wrist", "hand", "thumb", "index", "middle", "ring", "little", "thigh", "knee", "leg", "foot", "toes", "_sk_" };
        static bool[] LimbBones(Transform[] bones)
        {
            bool[] limb = new bool[bones.Length];
            for (int b = 0; b < bones.Length; b++)
            {
                string n = bones[b] != null ? bones[b].name.ToLowerInvariant() : ""; if (!n.StartsWith("cf_", StringComparison.Ordinal) && !n.StartsWith("cm_", StringComparison.Ordinal)) continue;
                for (int k = 0; k < LimbNames.Length && !limb[b]; k++) limb[b] = n.IndexOf(LimbNames[k], StringComparison.Ordinal) >= 0;
            }
            return limb;
        }
        static float On(bool[] bones, BoneWeight w)
        {
            return (w.weight0 > 0f && bones[w.boneIndex0] ? w.weight0 : 0f) + (w.weight1 > 0f && bones[w.boneIndex1] ? w.weight1 : 0f) +
                (w.weight2 > 0f && bones[w.boneIndex2] ? w.weight2 : 0f) + (w.weight3 > 0f && bones[w.boneIndex3] ? w.weight3 : 0f);
        }
        // Cloth less than this on a limb follows in full, more than the second not at all.
        const float LimbFrom = .2f, LimbTo = .6f;

        void RefreshGarments()
        {
            nextGarmentRefresh = Time.realtimeSinceStartup + 1f;
            for (int i = garments.Count - 1; i >= 0; i--)
            {
                Garment g = garments[i];
                if (g.Skin == null || g.Clone == null || g.Skin.sharedMesh != g.Clone) { ReleaseGarment(g); garments.RemoveAt(i); }
            }
            if (!GarmentsFollow || root == null) return;
            SkinnedMeshRenderer[] skins = root.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            for (int s = 0; s < skins.Length && garments.Count < MaxGarments; s++)
            {
                SkinnedMeshRenderer skin = skins[s];
                if (skin == null || !skin.enabled || !skin.gameObject.activeInHierarchy || skin.sharedMesh == null) continue;
                Transform accessory; if (!OwnGarment(skin, out accessory)) continue;
                bool known = false;
                for (int i = 0; i < garments.Count; i++) if (garments[i].Skin == skin) { known = true; break; }
                if (known || C2MeshOwnership.Held(skin)) continue;
                Mesh source = C2JellyCompat.Source(skin);
                if (source.vertexCount < 3 || source.vertexCount > MaxGarmentVertices) continue;
                garments.Add(new Garment { Skin = skin, Original = source, Found = skin.sharedMesh, Accessory = accessory });
            }
        }

        // Binds a garment against the body's current native pose. A garment with nothing near the breasts
        // keeps its original mesh and is never written.
        bool BindGarment(Garment g, Lease body)
        {
            g.Tried = true;
            Mesh source = g.Original; Transform[] bones = g.Skin.bones;
            Vector3[] vertices = source.vertices; Vector3[] normals = source.normals;
            BoneWeight[] weights = source.boneWeights; Matrix4x4[] bind = source.bindposes;
            if (bones == null || bones.Length == 0 || weights.Length != vertices.Length || bind.Length != bones.Length ||
                normals.Length != vertices.Length) return false;
            for (int b = 0; b < bones.Length; b++) if (bones[b] == null) return false;
            g.Bones = bones; g.Bind = bind; g.Weights = weights; g.OriginalVertices = vertices; g.OriginalNormals = normals;
            g.Matrices = new Matrix4x4[bones.Length]; UpdateGarmentMatrices(g);

            // Candidate skin: breast vertices and their surroundings (their offsets are zero where unsimulated).
            // Her own arms and legs are left out: a hand on the breast is nearer to the cloth than the skin under it.
            bool[] limb = LimbBones(bones), skinLimb = LimbBones(body.Bones), brought = null;
            if (g.Accessory != null) { brought = new bool[bones.Length]; for (int b = 0; b < bones.Length; b++) brought[b] = bones[b].IsChildOf(g.Accessory); }
            Vector3[] w = body.World; Bounds box = new Bounds(); bool any = false;
            for (int v = 0; v < w.Length; v++)
            {
                if (body.Profiles[v].Region != C2TissueProfiles.Region.Breast) continue;
                if (!any) { box = new Bounds(w[v], Vector3.zero); any = true; } else box.Encapsulate(w[v]);
            }
            if (!any) return false;
            box.Expand(2f * GarmentReach + .02f);
            float cell = GarmentReach; Dictionary<long, List<int>> grid = new Dictionary<long, List<int>>();
            for (int v = 0; v < w.Length; v++)
            {
                if (!box.Contains(w[v])) continue;
                C2TissueProfiles.VertexProfile at = body.Profiles[v];
                if ((at.Weight0 > 0f && skinLimb[at.Bone0] ? at.Weight0 : 0f) + (at.Weight1 > 0f && skinLimb[at.Bone1] ? at.Weight1 : 0f) +
                    (at.Weight2 > 0f && skinLimb[at.Bone2] ? at.Weight2 : 0f) + (at.Weight3 > 0f && skinLimb[at.Bone3] ? at.Weight3 : 0f) > .5f) continue;
                long key = CellKey(w[v], cell); List<int> list;
                if (!grid.TryGetValue(key, out list)) { list = new List<int>(); grid.Add(key, list); }
                list.Add(v);
            }
            List<int> ids = new List<int>(); List<int> near = new List<int>(); List<float> share = new List<float>();
            int[] bi = new int[GarmentNeighbours]; float[] bd = new float[GarmentNeighbours];
            float reach2 = GarmentReach * GarmentReach;
            for (int v = 0; v < vertices.Length; v++)
            {
                float held = On(limb, weights[v]); if (held >= LimbTo || brought != null && On(brought, weights[v]) > .5f) continue;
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
            g.Ids = ids.ToArray(); g.Body = near.ToArray(); g.Weight = share.ToArray(); g.Offset = new Vector3[g.Ids.Length]; g.HeadOffset = new Vector3[vertices.Length];
            g.Gap0 = new float[g.Ids.Length];
            for (int k = 0; k < g.Ids.Length; k++)
            {
                int v = g.Ids[k]; Vector3 p = Weighted(g.Matrices, weights[v]).MultiplyPoint3x4(vertices[v]);
                Vector3 nrm; g.Gap0[k] = SkinGap(g, k, body, p, false, out nrm);
            }
            g.Triangles = source.triangles;
            BuildGarmentWeld(g); BuildGarmentSpan(g);
            g.Clone = UnityEngine.Object.Instantiate(source) as Mesh;
            if (g.Clone == null) return false;
            g.Clone.name = source.name + " [soft body garment follow]"; g.Clone.hideFlags = HideFlags.DontSave; g.Clone.MarkDynamic();
            g.Vertices = (Vector3[])vertices.Clone(); g.Normals = (Vector3[])normals.Clone();
            C2MeshOwnership.Show(g.Skin, g.Clone, source);
            return true;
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
            int n = g.Ids.Length; Dictionary<int, int> node = new Dictionary<int, int>(); List<int> first = new List<int>(); g.Node = new int[n];
            for (int k = 0; k < n; k++) { int h = g.Weld[g.Ids[k]], i; if (!node.TryGetValue(h, out i)) { i = first.Count; node.Add(h, i); first.Add(k); } g.Node[k] = i; }
            List<int>[] next = new List<int>[first.Count]; for (int i = 0; i < next.Length; i++) next[i] = new List<int>(); double sum = 0; int count = 0;
            for (int a = 0; a < g.AffectedTris.Length; a++) for (int q = 0; q < 3; q++)
            {
                int t = g.AffectedTris[a], x = g.Triangles[t + q], y = g.Triangles[t + (q + 1) % 3], i, j; if (!node.TryGetValue(g.Weld[x], out i) || !node.TryGetValue(g.Weld[y], out j) || i == j) continue;
                float d = (Weighted(g.Matrices, g.Weights[x]).MultiplyPoint3x4(g.OriginalVertices[x]) - Weighted(g.Matrices, g.Weights[y]).MultiplyPoint3x4(g.OriginalVertices[y])).magnitude; if (!(d <= C2ClothWall.Reach)) continue;
                if (!next[i].Contains(j)) next[i].Add(j); if (!next[j].Contains(i)) next[j].Add(i); sum += d; count++;
            }
            List<int> all = new List<int>(); g.NextStart = new int[next.Length + 1]; for (int i = 0; i < next.Length; i++) { all.AddRange(next[i]); g.NextStart[i + 1] = all.Count; }
            g.Next = all.ToArray(); g.First = first.ToArray(); g.Edge = count > 0 ? (float)(sum / count) : .01f;
            g.Way = new float[next.Length]; g.Work = new float[next.Length]; g.Pull = new float[next.Length]; g.In = new Vector3[next.Length]; g.World = new Vector3[n]; g.Map = new Matrix4x4[n];
        }

        static void UpdateGarmentMatrices(Garment g)
        {
            for (int b = 0; b < g.Bones.Length; b++)
                g.Matrices[b] = g.Bones[b] == null ? Matrix4x4.identity : g.Bones[b].localToWorldMatrix * g.Bind[b];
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
            bool moved = false, removed = false;
            for (int i = garments.Count - 1; i >= 0; i--)
            {
                Garment g = garments[i];
                if (g.Skin == null || (g.Clone != null && g.Skin.sharedMesh != g.Clone) || (g.Clone == null && g.Skin.sharedMesh != g.Original && g.Skin.sharedMesh != g.Found))
                { ReleaseGarment(g); garments.RemoveAt(i); removed = true; continue; }
                if (!g.Skin.enabled || !g.Skin.gameObject.activeInHierarchy) continue;
                if (!showing) { RestoreGarment(g); continue; }
                if (g.Clone == null)
                {
                    if (g.Tried) continue;
                    bool ok = false;
                    try { ok = BindGarment(g, body); } catch { ok = false; }
                    if (!ok) { if (g.Clone != null) { UnityEngine.Object.Destroy(g.Clone); g.Clone = null; } g.Ids = null; continue; }
                }
                // Settled: a newer result that showed nothing new, in the same pose, changes no cloth either.
                if ((g.BodySequence == body.DisplayedSequence || g.BodySequence >= 0 && g.BodyPose == body.PoseRevision) && ReferenceEquals(g.BodyLease, body) && ReferenceEquals(g.BodyDelta, body.DisplayedDelta)) continue;
                try { FollowBody(g, body); g.BodyPose = body.PoseRevision; moved = true; }
                catch { RestoreGarment(g); }
            }
            int worn = 0; for (int i = 0; i < garments.Count; i++) if (Worn(garments[i])) worn++;
            if (worn != wornBefore) { wornBefore = worn; removed = true; } // taken off or put on
            if (!showing) ClearWalls(); else if (moved || removed) try { HoldSkin(body); } catch { ClearWalls(); }
        }

        Garment followGarment; Lease followBody; C2WorkerPool.Body followRows; readonly bool[] followAny = new bool[C2HostParallel.MaxChunks];
        // Where each bound point goes with the skin (every point on its own).
        void FollowRows(int start, int end, int chunk)
        {
            Garment g = followGarment; Lease body = followBody; Vector3[] delta = body.DisplayedDelta; bool any = false;
            for (int k = start; k < end; k++)
            {
                Vector3 off = Vector3.zero; int o = k * GarmentNeighbours;
                for (int j = 0; j < GarmentNeighbours; j++)
                {
                    float s = g.Weight[o + j]; if (s <= 0f) continue;
                    int b = g.Body[o + j]; if (b >= delta.Length) continue;
                    Vector3 d = delta[b]; if (d.x == 0f && d.y == 0f && d.z == 0f) continue;
                    off += Forward(body, b, d) * s;
                }
                int v = g.Ids[k]; g.World[k] = Vector3.zero;
                if (off.sqrMagnitude > 1e-12f && off.sqrMagnitude < MaximumWorldDelta * MaximumWorldDelta)
                {
                    // Never closer to the deformed skin than it sat on the native skin: the cloth only
                    // interpolates the skin between its neighbours, and tight cloth sits under 1 mm above it.
                    Matrix4x4 map = Weighted(g.Matrices, g.Weights[v]); g.Map[k] = map;
                    Vector3 p = map.MultiplyPoint3x4(g.OriginalVertices[v]) + off, n;
                    float g0 = g.Gap0[k], need = g0 > -.001f ? Mathf.Max(g0, 0f) + GarmentClearance : g0;
                    float g1 = SkinGap(g, k, body, p, true, out n);
                    if (g1 < need && n != Vector3.zero) off += n * Mathf.Min(need - g1, .03f);
                    g.World[k] = off; any = true;
                }
            }
            followAny[chunk] = any;
        }

        void FollowBody(Garment g, Lease body)
        {
            Vector3[] delta = body.DisplayedDelta; if (delta == null) return;
            UpdateGarmentMatrices(g);
            bool any = false; int chunks = C2HostParallel.ChunkCount(g.Ids.Length * 2); Array.Clear(followAny, 0, followAny.Length);
            followGarment = g; followBody = body; if (followRows == null) followRows = FollowRows;
            try { C2HostParallel.For(g.Ids.Length, chunks, followRows); } finally { followGarment = null; followBody = null; }
            for (int c = 0; c < followAny.Length; c++) any |= followAny[c];
            if (any)
            {
                for (int i = 0; i < g.First.Length; i++)
                {
                    int k = g.First[i]; Vector3 n = Vector3.zero, off = g.World[k]; g.In[i] = n; g.Way[i] = 0f; if (off == Vector3.zero) continue;
                    for (int j = k * GarmentNeighbours; j < (k + 1) * GarmentNeighbours; j++) if (g.Weight[j] > 0f && g.Body[j] < body.OriginalNormals.Length) n += Forward(body, g.Body[j], body.OriginalNormals[g.Body[j]]) * g.Weight[j];
                    n.Normalize(); g.In[i] = n; g.Way[i] = Vector3.Dot(off, n);
                }
                C2ClothWall.Tighten(g.Way, g.NextStart, g.Next, g.Edge, g.Work, g.Pull); any = false;
            }
            for (int k = 0; k < g.Ids.Length; k++)
            {
                int v = g.Ids[k]; Vector3 local = Vector3.zero, off = g.World[k];
                if (off != Vector3.zero)
                {
                    off -= g.In[g.Node[k]] * g.Pull[g.Node[k]];
                    if (InverseDisplacement(g.Map[k], off, out local)) any = true; else local = Vector3.zero;
                }
                g.Offset[k] = local;
                g.Vertices[v] = g.OriginalVertices[v] + local;
            }
            // Weld: every copy of a seam vertex moves with the bound copy at its position.
            if (any)
            {
                Vector3[] head = g.HeadOffset; Array.Clear(head, 0, head.Length);
                for (int k = 0; k < g.Ids.Length; k++) head[g.Weld[g.Ids[k]]] = g.Offset[k];
                for (int v = 0; v < g.Vertices.Length; v++) g.Vertices[v] = g.OriginalVertices[v] + head[g.Weld[v]];
                RotateGarmentNormals(g);
            }
            else if (!g.Uploaded) { g.BodySequence = body.DisplayedSequence; g.BodyLease = body; g.BodyDelta = delta; return; }
            else { Array.Copy(g.OriginalVertices, g.Vertices, g.Vertices.Length); Array.Copy(g.OriginalNormals, g.Normals, g.Normals.Length); }
            g.Clone.vertices = g.Vertices; g.Clone.normals = g.Normals;
            g.Uploaded = any; g.BodySequence = body.DisplayedSequence; g.BodyLease = body; g.BodyDelta = delta;
        }

        // Turns each moved vertex's own normal by how its surrounding faces turned on the posed cloth
        // (see C2SurfaceNormals), so its custom shading is kept and dents shade like dents.
        static void RotateGarmentNormals(Garment g)
        {
            int n = g.OriginalVertices.Length;
            if (g.Before == null || g.Before.Length != n)
            { g.Before = new Vector3[n]; g.After = new Vector3[n]; g.Posed = new Vector3[n]; g.Shown = new Vector3[n]; g.Maps = new Matrix4x4[n]; g.PosedPass = new int[n]; g.Pass = 0; g.ShadeArea = new float[n]; }
            Vector3[] before = g.Before, after = g.After; Array.Clear(before, 0, n); Array.Clear(after, 0, n); Array.Clear(g.ShadeArea, 0, n); g.Pass++;
            int[] t = g.Triangles;
            for (int a = 0; a < g.AffectedTris.Length; a++)
            {
                int i = g.AffectedTris[a]; int i0 = t[i], i1 = t[i + 1], i2 = t[i + 2];
                PoseGarment(g, i0); PoseGarment(g, i1); PoseGarment(g, i2);
                Vector3 fb = Vector3.Cross(g.Posed[i1] - g.Posed[i0], g.Posed[i2] - g.Posed[i0]);
                Vector3 fa = Vector3.Cross(g.Shown[i1] - g.Shown[i0], g.Shown[i2] - g.Shown[i0]);
                int h0 = g.Shade[i0], h1 = g.Shade[i1], h2 = g.Shade[i2]; float area = fb.magnitude; g.ShadeArea[h0] += area; g.ShadeArea[h1] += area; g.ShadeArea[h2] += area;
                before[h0] += fb; before[h1] += fb; before[h2] += fb; after[h0] += fa; after[h1] += fa; after[h2] += fa;
            }
            Array.Copy(g.OriginalNormals, g.Normals, n);
            for (int v = 0; v < n; v++)
            {
                int h = g.Shade[v]; Vector3 b = before[h], a = after[h]; float sum = g.ShadeArea[h], sure = sum > 0f ? Mathf.Clamp01((Mathf.Sqrt(Mathf.Min(b.sqrMagnitude, a.sqrMagnitude)) / sum - .15f) * 4f) : 0f; // faces that cancel out say nothing about how it turned
                if (sure > 0f) sure *= Mathf.Clamp01(2f * Vector3.Dot(b, a) / Mathf.Sqrt(b.sqrMagnitude * a.sqrMagnitude)); // nor does a sliver that flips over
                if (g.PosedPass[v] != g.Pass || !(sure > 0f) || g.Vertices[v] == g.OriginalVertices[v]) continue;
                Vector3 shown = g.Maps[v].MultiplyVector(g.OriginalNormals[v]), r; float length = shown.magnitude;
                if (!(length > 1e-10f)) continue;
                Vector3 turned = RotateFromTo(b, a, shown); if (sure < 1f) { turned = shown / length * (1f - sure) + turned.normalized * sure; if (turned.sqrMagnitude < .01f) continue; turned.Normalize(); }
                if (InverseDisplacement(g.Maps[v], turned * length, out r)) g.Normals[v] = r;
            }
        }
        static void PoseGarment(Garment g, int v)
        {
            if (g.PosedPass[v] == g.Pass) return;
            g.PosedPass[v] = g.Pass; Matrix4x4 m = Weighted(g.Matrices, g.Weights[v]);
            g.Maps[v] = m; g.Posed[v] = m.MultiplyPoint3x4(g.OriginalVertices[v]); g.Shown[v] = g.Posed[v] + m.MultiplyVector(g.Vertices[v] - g.OriginalVertices[v]);
        }

        void RestoreGarment(Garment g)
        {
            g.BodySequence = -1; g.BodyLease = null; g.BodyDelta = null;
            if (!g.Uploaded || g.Clone == null || g.Skin == null || g.Skin.sharedMesh != g.Clone) { g.Uploaded = false; return; }
            Array.Copy(g.OriginalVertices, g.Vertices, g.Vertices.Length); Array.Copy(g.OriginalNormals, g.Normals, g.Normals.Length);
            g.Clone.vertices = g.Vertices; g.Clone.normals = g.Normals; g.Uploaded = false;
        }

        void RestoreGarments() { for (int i = 0; i < garments.Count; i++) RestoreGarment(garments[i]); ClearWalls(); }

        // The skin as it is shown, held under the clothes as they are shown (C2ClothWall). The physics and
        // everything that asks for the skin keep the real one; only the picture gets this (LayerJiggle).
        void ClearWalls() { for (int i = 0; i < meshes.Count; i++) meshes[i].WallOn = false; }
        static bool Worn(Garment g) { return g.Skin != null && g.Clone != null && g.Uploaded && g.Skin.enabled && g.Skin.gameObject.activeInHierarchy && g.Shown != null; }
        static readonly List<Garment> poseWorn = new List<Garment>();
        static readonly C2WorkerPool.Body PoseWalls = delegate (int start, int end, int chunk) { for (int i = start; i < end; i++) poseWorn[i].Wall.Pose(poseWorn[i].Shown); };
        void HoldSkin(Lease mesh)
        {
            int n = mesh.World.Length; poseWorn.Clear(); for (int i = 0; i < garments.Count; i++) if (Worn(garments[i])) poseWorn.Add(garments[i]);
            if (poseWorn.Count == 0 || mesh.UploadedNormals == null || mesh.UploadedNormals.Length != n || mesh.DisplayedDelta.Length != n) { mesh.WallOn = false; return; }
            if (mesh.WallPush == null || mesh.WallPush.Length != n || !ReferenceEquals(mesh.WallTriangles, mesh.Triangles))
            {
                bool[] may = new bool[n]; int[] sparse = mesh.SparseRows;
                if (sparse != null) for (int i = 0; i < sparse.Length; i++) may[sparse[i]] = true;
                else for (int v = 0; v < n; v++) may[v] = mesh.Profiles[v].Region == C2TissueProfiles.Region.Breast;
                mesh.WallSheet = new C2ClothWall.Sheet(mesh.World, mesh.Triangles, may); mesh.WallRows = mesh.WallSheet.Rows; mesh.WallTriangles = mesh.Triangles;
                mesh.WallPush = new Vector3[n]; mesh.WallSkin = new Vector3[n]; mesh.WallNormal = new Vector3[n];
            }
            C2ClothWall.Sheet sheet = mesh.WallSheet; Vector3[] skin = mesh.WallSkin, normal = mesh.WallNormal; int[] all = mesh.WallRows;
            for (int i = 0; i < poseWorn.Count; i++)
                if (poseWorn[i].Wall == null || !ReferenceEquals(poseWorn[i].WallSheet, sheet)) BuildWall(poseWorn[i], mesh);
            for (int i = 0; i < all.Length; i++)
            {
                int v = all[i]; Vector3 m = Forward(mesh, v, mesh.UploadedNormals[v]); float l = m.magnitude; normal[v] = l > 1e-8f ? m / l : Vector3.zero;
                skin[v] = mesh.World[v] + Forward(mesh, v, mesh.DisplayedDelta[v]);
            }
            sheet.Set(skin, normal);
            C2HostParallel.For(poseWorn.Count, Math.Min(C2HostParallel.ChunkCount(int.MaxValue), poseWorn.Count), PoseWalls);
            for (int i = 0; i < poseWorn.Count; i++) poseWorn[i].Wall.Hold(poseWorn[i].Shown);
            sheet.Spread(); bool any = false;
            for (int i = 0; i < all.Length; i++)
            {
                int v = all[i]; Vector3 d = sheet.Push(sheet.PointOf[i]), local = Vector3.zero;
                if (d != Vector3.zero) { if (InverseDisplacement(mesh.AxisX[v], mesh.AxisY[v], mesh.AxisZ[v], d, out local)) any = true; else local = Vector3.zero; }
                mesh.WallPush[v] = local;
            }
            mesh.WallOn = any; mesh.WallNew = true;
        }
        // What lies over what, from the shapes without soft motion in the pose she has now.
        static void BuildWall(Garment g, Lease mesh)
        {
            int n = mesh.World.Length; Vector3[] normal = new Vector3[n], outward = new Vector3[g.OriginalVertices.Length];
            for (int i = 0; i < n; i++) normal[i] = Forward(mesh, i, mesh.OriginalNormals[i]).normalized;
            for (int k = 0; k < g.Ids.Length; k++) for (int j = k * GarmentNeighbours; j < (k + 1) * GarmentNeighbours; j++) if (g.Weight[j] > 0f && g.Body[j] < n) outward[g.Ids[k]] += normal[g.Body[j]] * g.Weight[j];
            mesh.WallSheet.Set(mesh.World, normal);
            g.Wall = new C2ClothWall(mesh.WallSheet, g.Posed, g.Triangles, g.AffectedTris, g.Ids, outward);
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
