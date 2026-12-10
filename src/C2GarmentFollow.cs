using System;
using System.Collections.Generic;
using UnityEngine;

namespace StudioSoftBody
{
    // 0.3.6 rev 10: her own clothes follow the simulated skin. Each garment vertex near the breasts is
    // tied once to its nearest body skin vertices (in the native pose); whenever the body shows a new
    // deformation, the garment vertex takes the same world offset (fading out for cloth farther from
    // the skin) and is written back into a private copy of the garment mesh. Garments stay native
    // while the body is native (rest mode, reset, disabled).
    internal sealed partial class C2SoftMeshContact
    {
        bool GarmentsFollow { get { return Settings.On(SB.Garments); } }
        // Cloth within Full of the skin follows it completely; the share fades to zero at Reach.
        internal static float GarmentFull = .015f, GarmentReach = .035f;
        const int MaxGarments = 12, MaxGarmentVertices = 65535, GarmentNeighbours = 4;

        sealed class Garment
        {
            internal SkinnedMeshRenderer Skin;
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
            internal int[] AffectedTris;   // triangles touching a bound vertex
            internal float[] Gap0;            // native clearance above the skin per bound vertex
            internal Vector3[] Offset, HeadOffset; // bind-space offset per bound vertex / per weld head (work)
            internal long BodySequence = -1; internal Lease BodyLease; internal Vector3[] BodyDelta;
            internal Vector3[] Before, After;
        }

        readonly List<Garment> garments = new List<Garment>();
        float nextGarmentRefresh;
        int garmentVerticesBound, garmentUploads;

        bool OwnGarment(SkinnedMeshRenderer skin)
        {
            if (actor == null || actor.charInfo == null || actor.charInfo.objClothes == null) return false;
            foreach (GameObject item in actor.charInfo.objClothes)
                if (item != null && skin.transform.IsChildOf(item.transform)) return true;
            return false;
        }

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
                if (!OwnGarment(skin)) continue;
                bool known = false;
                for (int i = 0; i < garments.Count; i++) if (garments[i].Skin == skin) { known = true; break; }
                if (known || C2MeshOwnership.Held(skin)) continue;
                Mesh source = C2JellyCompat.Source(skin);
                if (source.vertexCount < 3 || source.vertexCount > MaxGarmentVertices) continue;
                garments.Add(new Garment { Skin = skin, Original = source, Found = skin.sharedMesh });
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
                long key = CellKey(w[v], cell); List<int> list;
                if (!grid.TryGetValue(key, out list)) { list = new List<int>(); grid.Add(key, list); }
                list.Add(v);
            }
            List<int> ids = new List<int>(); List<int> near = new List<int>(); List<float> share = new List<float>();
            int[] bi = new int[GarmentNeighbours]; float[] bd = new float[GarmentNeighbours];
            float reach2 = GarmentReach * GarmentReach;
            for (int v = 0; v < vertices.Length; v++)
            {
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
            BuildGarmentWeld(g);
            g.Clone = UnityEngine.Object.Instantiate(source) as Mesh;
            if (g.Clone == null) return false;
            g.Clone.name = source.name + " [soft body garment follow]"; g.Clone.hideFlags = HideFlags.DontSave; g.Clone.MarkDynamic();
            g.Vertices = (Vector3[])vertices.Clone(); g.Normals = (Vector3[])normals.Clone();
            C2MeshOwnership.Show(g.Skin, g.Clone, source);
            garmentVerticesBound += g.Ids.Length;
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
            bool[] bound = new bool[v.Length]; for (int k = 0; k < g.Ids.Length; k++) bound[g.Weld[g.Ids[k]]] = true;
            List<int> tris = new List<int>();
            for (int t = 0; t + 2 < g.Triangles.Length; t += 3)
                if (bound[g.Weld[g.Triangles[t]]] || bound[g.Weld[g.Triangles[t + 1]]] || bound[g.Weld[g.Triangles[t + 2]]]) tris.Add(t);
            g.AffectedTris = tris.ToArray();
        }

        static void UpdateGarmentMatrices(Garment g)
        {
            for (int b = 0; b < g.Bones.Length; b++)
                g.Matrices[b] = g.Bones[b] == null ? Matrix4x4.identity : g.Bones[b].localToWorldMatrix * g.Bind[b];
        }

        // Call after the body's display for this frame is final.
        void ApplyGarments()
        {
            if (!GarmentsFollow) { if (garments.Count > 0) ReleaseGarments(); return; }
            if (Time.realtimeSinceStartup >= nextGarmentRefresh) RefreshGarments();
            if (garments.Count == 0) return;
            Lease body = null;
            for (int i = 0; i < meshes.Count; i++) if (meshes[i].Body && meshes[i].CapturedNow) { body = meshes[i]; break; }
            if (body == null) return;
            bool showing = body.Uploaded && body.DisplayedDelta != null && body.Skin != null && body.Skin.sharedMesh == body.Clone;
            for (int i = garments.Count - 1; i >= 0; i--)
            {
                Garment g = garments[i];
                if (g.Skin == null || (g.Clone != null && g.Skin.sharedMesh != g.Clone) || (g.Clone == null && g.Skin.sharedMesh != g.Original && g.Skin.sharedMesh != g.Found))
                { ReleaseGarment(g); garments.RemoveAt(i); continue; }
                if (!g.Skin.enabled || !g.Skin.gameObject.activeInHierarchy) continue;
                if (!showing) { RestoreGarment(g); continue; }
                if (g.Clone == null)
                {
                    if (g.Tried) continue;
                    bool ok = false;
                    try { ok = BindGarment(g, body); } catch { ok = false; }
                    if (!ok) { if (g.Clone != null) { UnityEngine.Object.Destroy(g.Clone); g.Clone = null; } g.Ids = null; continue; }
                }
                if (g.BodySequence == body.DisplayedSequence && ReferenceEquals(g.BodyLease, body) && ReferenceEquals(g.BodyDelta, body.DisplayedDelta)) continue;
                try { FollowBody(g, body); }
                catch { RestoreGarment(g); }
            }
        }

        void FollowBody(Garment g, Lease body)
        {
            Vector3[] delta = body.DisplayedDelta; if (delta == null) return;
            UpdateGarmentMatrices(g);
            bool any = false;
            for (int k = 0; k < g.Ids.Length; k++)
            {
                Vector3 off = Vector3.zero; int o = k * GarmentNeighbours;
                for (int j = 0; j < GarmentNeighbours; j++)
                {
                    float s = g.Weight[o + j]; if (s <= 0f) continue;
                    int b = g.Body[o + j]; if (b >= delta.Length) continue;
                    Vector3 d = delta[b]; if (d.x == 0f && d.y == 0f && d.z == 0f) continue;
                    off += Forward(body, b, d) * s;
                }
                int v = g.Ids[k]; Vector3 local = Vector3.zero;
                if (off.sqrMagnitude > 1e-12f && off.sqrMagnitude < MaximumWorldDelta * MaximumWorldDelta)
                {
                    // Never closer to the deformed skin than it sat on the native skin: the cloth only
                    // interpolates the skin between its neighbours, and tight cloth sits under 1 mm above it.
                    Matrix4x4 map = Weighted(g.Matrices, g.Weights[v]);
                    Vector3 p = map.MultiplyPoint3x4(g.OriginalVertices[v]) + off, n;
                    float g0 = g.Gap0[k], need = g0 > -.001f ? Mathf.Max(g0, 0f) + GarmentClearance : g0;
                    float g1 = SkinGap(g, k, body, p, true, out n);
                    if (g1 < need && n != Vector3.zero) off += n * Mathf.Min(need - g1, .03f);
                    if (InverseDisplacement(map, off, out local)) any = true; else local = Vector3.zero;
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
            g.Uploaded = any; g.BodySequence = body.DisplayedSequence; g.BodyLease = body; g.BodyDelta = delta; garmentUploads++;
        }

        // Turns each moved vertex's own normal by how its surrounding faces turned on the posed cloth
        // (see C2SurfaceNormals), so its custom shading is kept and dents shade like dents.
        static void RotateGarmentNormals(Garment g)
        {
            int n = g.OriginalVertices.Length;
            if (g.Before == null || g.Before.Length != n)
            { g.Before = new Vector3[n]; g.After = new Vector3[n]; g.Posed = new Vector3[n]; g.Shown = new Vector3[n]; g.Maps = new Matrix4x4[n]; g.PosedPass = new int[n]; g.Pass = 0; }
            Vector3[] before = g.Before, after = g.After; Array.Clear(before, 0, n); Array.Clear(after, 0, n); g.Pass++;
            int[] t = g.Triangles;
            for (int a = 0; a < g.AffectedTris.Length; a++)
            {
                int i = g.AffectedTris[a]; int i0 = t[i], i1 = t[i + 1], i2 = t[i + 2];
                PoseGarment(g, i0); PoseGarment(g, i1); PoseGarment(g, i2);
                Vector3 fb = Vector3.Cross(g.Posed[i1] - g.Posed[i0], g.Posed[i2] - g.Posed[i0]);
                Vector3 fa = Vector3.Cross(g.Shown[i1] - g.Shown[i0], g.Shown[i2] - g.Shown[i0]);
                int h0 = g.Weld[i0], h1 = g.Weld[i1], h2 = g.Weld[i2];
                before[h0] += fb; before[h1] += fb; before[h2] += fb; after[h0] += fa; after[h1] += fa; after[h2] += fa;
            }
            Array.Copy(g.OriginalNormals, g.Normals, n);
            for (int v = 0; v < n; v++)
            {
                int h = g.Weld[v]; Vector3 b = before[h], a = after[h];
                if (g.PosedPass[v] != g.Pass || b.sqrMagnitude < 1e-24f || a.sqrMagnitude < 1e-24f || g.Vertices[v] == g.OriginalVertices[v]) continue;
                Vector3 shown = g.Maps[v].MultiplyVector(g.OriginalNormals[v]), r; float length = shown.magnitude;
                if (length > 1e-10f && InverseDisplacement(g.Maps[v], RotateFromTo(b, a, shown) * length, out r)) g.Normals[v] = r;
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

        void RestoreGarments() { for (int i = 0; i < garments.Count; i++) RestoreGarment(garments[i]); }

        static void ReleaseGarment(Garment g)
        {
            C2MeshOwnership.Release(g.Skin, g.Clone, g.Original);
            if (g.Clone != null) UnityEngine.Object.Destroy(g.Clone);
            g.Clone = null; g.Uploaded = false;
        }

        void ReleaseGarments() { for (int i = 0; i < garments.Count; i++) ReleaseGarment(garments[i]); garments.Clear(); garmentVerticesBound = 0; }

        internal string GarmentStatus()
        {
            int bound = 0, shown = 0;
            for (int i = 0; i < garments.Count; i++) { if (garments[i].Clone != null) bound++; if (garments[i].Uploaded) shown++; }
            return "garments " + garments.Count + " seen / " + bound + " following / " + shown + " deformed; " + garmentVerticesBound + " vertices bound; " + garmentUploads + " uploads";
        }
    }
}
