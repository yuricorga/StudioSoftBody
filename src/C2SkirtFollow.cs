using System;
using System.Collections.Generic;
using UnityEngine;

namespace StudioSoftBody
{
    // Skirts as cloth on the skin that is drawn (C2SkirtCloth). The game's own skirt bones keep running, but nothing is
    // drawn with them: the points they carry are put where the cloth is, tied to one hip bone. The garment that hangs
    // longest on those bones is the skirt; what else hangs on them (a jacket's hem over it, a petticoat under it) rides on it (C2SkirtRide), and
    // keeps the game's own motion without one. Posed by hand (FK on the skirt) the game's skirt is left alone.
    internal sealed partial class C2SoftMeshContact
    {
        const int SkirtGroup = 6; // Studio.FKCtrl.parts
        bool SkirtsLie
        {
            get
            {
                if (!GarmentsFollow || !Settings.On(SB.Skirts)) return false; Studio.OICharInfo info = actor != null ? actor.oiCharInfo : null;
                return info == null || !info.enableFK || info.activeFK == null || info.activeFK.Length <= SkirtGroup || !info.activeFK[SkirtGroup];
            }
        }

        // The hanging part of one garment.
        sealed class Hang
        {
            internal int[] At; internal bool[] Held; // the garment's vertices the skirt bones have a part in, with those next to them; and which of them the waist carries
            internal float[] Share; internal float Length; // how much of each hangs on the skirt bones; how far the garment hangs down from their tops, metres at her usual size
            internal float Round; internal bool Closed;    // the same as a mean all round her; does it hang on every side, or is it open somewhere (a cardigan, a coat, slits)
            internal int[] Faces;                          // over At
            internal int[] Root; internal Transform[] Above; // each bone's chain: its top bone, and what that hangs from
            internal C2SkirtRide Ride; internal float[] World, Normal, Tangent; internal Matrix4x4[] Seen; // riding on a skirt; the bones it was last placed with
            internal int[] Parent, Order; internal Matrix4x4[] FromParent, Bones;
            internal int Carrier, First; internal bool Laid; internal int Written;
            internal BoneWeight[] Weights; internal Vector4[] Tangents0, Tangents; internal Vector3[] V, N;
        }
        // The cloth of one clothes slot.
        sealed class Skirt
        {
            internal int Slot, Still; internal readonly List<Garment> Parts = new List<Garment>(), All = new List<Garment>(); // All: with the layers of the same clothes that ride on it
            internal C2SkirtCloth Cloth; internal LegSkin On;
            internal float[] Now, Cut, World, Normal, Tangent; internal int[] Needed, Faces; internal bool Moved, Failed; internal float SizeSeen, NextSize;
        }
        // Her skin from the chest down without the arms, one point per place.
        sealed class LegSkin { internal Lease Of; internal int[] Rows, Faces; internal float[] At; internal bool Moved; internal Transform[] Hip; internal int[][] Round; internal float[] Joints; } // Hip, Round: see LegJoints

        Skirt skirt; readonly List<Garment> skirtParts = new List<Garment>(); readonly C2FastColliders skirtShapes = new C2FastColliders { Cell = .06f }; readonly C2ColliderBuilder skirtNear = new C2ColliderBuilder(); readonly float[] skirtBox = new float[6]; float[] skirtCaps = new float[0], skirtEnds = new float[0], skirtWide = new float[0]; LegSkin legSkin; float nextSkirtNote;
        const float Shortest = .17f; // what hangs shorter than this is a hem, not a skirt
        static readonly string[] NotUnderSkirts = { "arm", "elbo", "wrist", "hand", "thumb", "index", "middle", "ring", "little", "shoulder", "neck", "head", "face", "bust", "bnip", "spine03" };

        // Once a frame, when the skin and the garments are as they will be drawn.
        void LaySkirts()
        {
            if (skirt == null && garments.Count == 0) return; Lease body = null;
            for (int i = 0; i < meshes.Count; i++) if (meshes[i].Body && meshes[i].CapturedNow) { body = meshes[i]; break; }
            bool lie = SkirtsLie && body != null; Garment sheet = lie ? Sheet(garments, true) : null; int slot = sheet != null ? sheet.Slot : -1;
            skirtParts.Clear(); for (int i = 0; i < garments.Count; i++) if (garments[i].Hanging != null) { if (slot < 0 || !Hangs(garments[i])) PutBack(garments[i]); else if (garments[i].Slot == slot) skirtParts.Add(garments[i]); }
            if (slot < 0) { skirt = null; return; }
            bool same = skirt != null && skirt.Slot == slot && skirt.All.Count == skirtParts.Count; for (int i = 0; same && i < skirtParts.Count; i++) same = ReferenceEquals(skirt.All[i], skirtParts[i]);
            if (!same) { skirt = new Skirt { Slot = slot }; skirt.All.AddRange(skirtParts); }
            if (!skirt.Failed)
                try { if (skirt.Parts.Count == 0) Pieces(skirt); ReadLegSkin(body); Lay(skirt); for (int i = 0; i < garments.Count; i++) if (Hangs(garments[i]) && !skirt.Parts.Contains(garments[i])) RideOn(skirt, garments[i]); return; }
                catch (Exception e)
                {
                    skirt.Failed = true; if (Time.unscaledTime >= nextSkirtNote) { nextSkirtNote = Time.unscaledTime + 10f; Debug.LogWarning("Studio Soft Body: a skirt keeps the game's own motion: " + e); }
                }
            for (int i = 0; i < garments.Count; i++) PutBack(garments[i]);
        }
        // The one of them that is the skirt: the longest that hangs on every side. What is open in front, over a skirt that is not much
        // shorter, only rides on that: the other way round nothing would keep the skirt off her legs there.
        const float NotMuch = .34f;
        static Garment Sheet(List<Garment> of, bool worn)
        {
            float most = 0f; Garment best = null; bool closed = false; for (int i = 0; i < of.Count; i++) if (!worn || Worth(of[i])) most = Math.Max(most, of[i].Hanging.Round);
            for (int i = 0; i < of.Count; i++)
            {
                if (worn && !Worth(of[i])) continue; Hang h = of[i].Hanging; bool c = h.Closed && h.Round > most * NotMuch;
                if (best == null || (c != closed ? c : h.Round > best.Hanging.Round)) { best = of[i]; closed = c; }
            }
            return best;
        }
        static bool Worth(Garment g) { return Hangs(g) && g.Hanging.Length > Shortest; }
        static bool Hangs(Garment g) { return g.Hanging != null && g.Clone != null && g.Skin != null && g.Skin.sharedMesh == g.Clone && g.Skin.enabled && g.Skin.gameObject.activeInHierarchy; }
        bool SkirtWorn { get { return skirt != null && !skirt.Failed; } }
        // A long skirt hangs out of the room round her thighs.
        void SkirtRoom(ref Bounds box) { float[] b = skirtBox; if (skirt.Cloth == null || !(b[3] > b[0])) return; box.Encapsulate(new Vector3(b[0], b[1], b[2])); box.Encapsulate(new Vector3(b[3], b[4], b[5])); }

        // One mesh is the skirt (Sheet), with what belongs to the same sheet (its other half, a frill sewn on below). A petticoat or
        // an overskirt lies over or under that nearly everywhere: a layer of its own, that rides on it.
        static void Pieces(Skirt k)
        {
            Garment sheet = Sheet(k.All, false); for (int i = 0; i < k.All.Count; i++) if (ReferenceEquals(k.All[i], sheet) || !Layered(sheet, k.All[i])) k.Parts.Add(k.All[i]);
        }
        static bool Layered(Garment skirt, Garment g)
        {
            Hang s = skirt.Hanging, h = g.Hanging; CutBones(skirt); CutBones(g); PlaceRide(skirt, true); PlaceRide(g, true); int seen = 0, over = 0; float[] w = h.World, n = h.Normal; int[] f = s.Faces;
            for (int i = 0; i < h.At.Length; i += 3)
            {
                if (h.Held[i]) continue; seen++; int a = i * 3; bool hit = false; float u, v, off; for (int t = 0; t + 2 < f.Length && !hit; t += 3) hit = C2SkirtRide.Ray(s.World, f[t] * 3, f[t + 1] * 3, f[t + 2] * 3, w[a], w[a + 1], w[a + 2], n[a], n[a + 1], n[a + 2], out u, out v, out off) && Math.Abs(off) < C2SkirtRide.High; if (hit) over++;
            }
            return over * 2 > seen;
        }

        // What hangs on the skirt bones over (or under) the skirt itself.
        void RideOn(Skirt k, Garment g)
        {
            Hang h = g.Hanging; CutBones(g); int nb = g.Matrices.Length; bool still = h.Laid && h.Written == g.Written && !k.Moved && h.Ride != null && ReferenceEquals(h.Ride.On, k.Cloth); if (h.Seen == null) h.Seen = new Matrix4x4[nb];
            for (int b = 0; b < nb; b++) if (g.Matrices[b] != h.Seen[b]) { still = false; h.Seen[b] = g.Matrices[b]; } if (still) return; // her back or arms may move alone
            bool make = h.Ride == null || !ReferenceEquals(h.Ride.On, k.Cloth); if (make) { PlaceRide(g, true); int[] all = new int[k.Now.Length / 3]; for (int i = 0; i < all.Length; i++) all[i] = i; PlaceCut(k, all); h.Ride = new C2SkirtRide(k.Cloth, k.Cut, k.Faces, h.World, h.Faces, h.Share); }
            PlaceRide(g, false); h.Ride.Place(k.World, h.World, h.Normal, h.Tangent); ShowHang(g, h.World, h.Normal, h.Tangent, 0, true);
        }
        // Where its points are with the skirt bones straight; what the skirt carries leaves the soft skin's motion to it.
        static void PlaceRide(Garment g, bool plain)
        {
            Hang h = g.Hanging; Vector3[] v = plain ? g.OriginalVertices : g.JiggleShown ? g.JiggleV : g.Vertices, n = plain ? g.OriginalNormals : g.JiggleShown ? g.JiggleN : g.Normals;
            if (h.World == null) { int all = h.At.Length * 3; h.World = new float[all]; h.Normal = new float[all]; if (h.Tangents0 != null) h.Tangent = new float[all]; }
            for (int i = 0; i < h.At.Length; i++)
            {
                int at = h.At[i], a = i * 3; W12 m; Weighted12(h.Bones, g.Weights[at], out m); Vector3 q = g.OriginalVertices[at], p = v[at]; float s = 1f - h.Share[i]; q.x += (p.x - q.x) * s; q.y += (p.y - q.y) * s; q.z += (p.z - q.z) * s;
                h.World[a] = m.m00 * q.x + m.m01 * q.y + m.m02 * q.z + m.m03; h.World[a + 1] = m.m10 * q.x + m.m11 * q.y + m.m12 * q.z + m.m13; h.World[a + 2] = m.m20 * q.x + m.m21 * q.y + m.m22 * q.z + m.m23;
                q = Along(ref m, n[at]); h.Normal[a] = q.x; h.Normal[a + 1] = q.y; h.Normal[a + 2] = q.z; if (h.Tangent == null) continue; q = Along(ref m, h.Tangents0[at]); h.Tangent[a] = q.x; h.Tangent[a + 1] = q.y; h.Tangent[a + 2] = q.z;
            }
        }

        // The hands, arms, bodies, items and rooms so far round the skirt, as the butt and thighs meet them.
        void MeetShapes(C2SkirtCloth c, float far)
        {
            float[] b = skirtBox, x = c.X; b[0] = b[1] = b[2] = float.MaxValue; b[3] = b[4] = b[5] = float.MinValue; for (int k = 0; k < x.Length; k += 3) for (int e = 0; e < 3; e++) { if (x[k + e] < b[e]) b[e] = x[k + e]; if (x[k + e] > b[e + 3]) b[e + 3] = x[k + e]; }
            int n = 0, count = C2BoneCapsules.Enabled && globalCollisions != null ? boneCapsules.Count : 0; if (skirtEnds.Length < count) { skirtCaps = new float[count * 14]; skirtEnds = new float[count * 2]; skirtWide = new float[count * 10]; }
            for (int k = 0; k < count; k++) { if ((boneCapsules.Parts[k] & 2) == 0) continue; Array.Copy(boneCapsules.Data, k * 7, skirtCaps, n * 7, 7); skirtEnds[n] = boneCapsules.Ends[k]; Array.Copy(boneCapsules.Wide, k * 5, skirtWide, n * 5, 5); n++; }
            skirtNear.Build(skirtShapes, Settings, b, far, globalCollisions, skirtCaps, skirtEnds, skirtWide, n); c.Others.Take(skirtShapes);
        }

        // The game's own skirt again.
        static void PutBack(Garment g)
        {
            Hang h = g.Hanging; if (h == null || !h.Laid) return; h.Laid = false; if (g.Clone == null) return;
            g.Clone.boneWeights = g.Weights; Put(g, g.JiggleShown ? g.JiggleV : g.Vertices, g.JiggleShown ? g.JiggleN : g.Normals); if (h.Tangents0 != null) g.Clone.tangents = h.Tangents0;
        }

        // What of a garment hangs on the skirt bones; null: nothing. Needs its arrays (Take).
        static Hang FindHang(Garment g)
        {
            int nb = g.Bones.Length; Hang h = new Hang { Root = new int[nb], Above = new Transform[nb], Parent = new int[nb] }; bool any = false; bool[] chain = new bool[nb]; Dictionary<Transform, int> at = new Dictionary<Transform, int>();
            for (int b = 0; b < nb; b++) { h.Root[b] = h.Parent[b] = -1; if (g.Bones[b] != null) at[g.Bones[b]] = b; }
            for (int b = 0; b < nb; b++)
            {
                if (!SkirtBone(g.Bones[b])) continue; Transform top = g.Bones[b]; while (top.parent != null && SkirtBone(top.parent)) top = top.parent;
                int root, parent; if (top.parent == null || !at.TryGetValue(top, out root)) return null; h.Root[b] = root; h.Above[b] = top.parent; chain[b] = any = true; if (at.TryGetValue(g.Bones[b].parent, out parent) && SkirtBone(g.Bones[parent])) h.Parent[b] = parent;
            }
            if (!any) return null; int n = g.OriginalVertices.Length; float[] on = new float[n]; int[] t = g.Triangles; List<int> faces = new List<int>(); bool some = false; bool[] take = new bool[n];
            for (int v = 0; v < n; v++) { on[v] = On(chain, g.Weights[v]); some |= on[v] >= .5f; } if (!some) return null; Hanging(g, h, on);
            for (int i = 0; i + 2 < t.Length; i += 3) if (on[t[i]] > .001f || on[t[i + 1]] > .001f || on[t[i + 2]] > .001f) take[t[i]] = take[t[i + 1]] = take[t[i + 2]] = true;
            for (int i = 0; i + 2 < t.Length; i += 3) if (take[t[i]] && take[t[i + 1]] && take[t[i + 2]]) for (int k = 0; k < 3; k++) faces.Add(t[i + k]);
            List<int> rows = new List<int>(); int[] row = new int[n]; float[] carried = new float[nb];
            for (int v = 0; v < n; v++)
            {
                if (!take[v]) continue; row[v] = rows.Count; rows.Add(v);
                BoneWeight w = g.Weights[v]; carried[w.boneIndex0] += w.weight0; carried[w.boneIndex1] += w.weight1; carried[w.boneIndex2] += w.weight2; carried[w.boneIndex3] += w.weight3;
            }
            h.Carrier = -1; for (int b = 0; b < nb; b++) if (!chain[b] && g.Bones[b] != null && (h.Carrier < 0 || carried[b] > carried[h.Carrier])) h.Carrier = b; if (h.Carrier < 0) return null;
            if (!(carried[h.Carrier] > 0f)) for (int b = 0; b < nb; b++) if (!chain[b] && g.Bones[b] != null && (g.Bones[b].name.Contains("waist") || g.Bones[b].name.Contains("hips"))) h.Carrier = b; // nothing but skirt bones: any bone of the hips
            h.At = rows.ToArray(); h.Held = new bool[h.At.Length]; h.Share = new float[h.At.Length]; for (int i = 0; i < h.At.Length; i++) { h.Share[i] = on[h.At[i]]; h.Held[i] = h.Share[i] < .5f; } h.Faces = faces.ToArray(); for (int i = 0; i < h.Faces.Length; i++) h.Faces[i] = row[h.Faces[i]];

            // How each bone stands on the one before it in the cut: from the bind poses.
            h.FromParent = new Matrix4x4[nb]; h.Bones = new Matrix4x4[nb]; List<int> order = new List<int>(); bool[] done = new bool[nb];
            for (int pass = 0; pass < nb; pass++) for (int b = 0; b < nb; b++) if (chain[b] && !done[b] && (h.Parent[b] < 0 || done[h.Parent[b]])) { done[b] = true; order.Add(b); if (h.Parent[b] >= 0) h.FromParent[b] = g.Bind[h.Parent[b]] * g.Bind[b].inverse; }
            h.Order = order.ToArray(); h.Weights = (BoneWeight[])g.Weights.Clone(); for (int i = 0; i < h.At.Length; i++) h.Weights[h.At[i]] = new BoneWeight { boneIndex0 = h.Carrier, weight0 = 1f };
            Vector4[] tangents = g.Original.tangents; if (tangents != null && tangents.Length == n) { h.Tangents0 = tangents; h.Tangents = (Vector4[])tangents.Clone(); } h.V = new Vector3[n]; h.N = new Vector3[n];
            return h;
        }
        // How far down from the tops of the skirt bones it reaches in its cut, as if she stood at her usual size: at most, and round her.
        const int Chains = 8; // cf_j_sk_00 to 07, from the front all round her
        static void Hanging(Garment g, Hang h, float[] on)
        {
            float[] down = new float[h.Root.Length];
            for (int v = 0; v < on.Length; v++)
            {
                if (on[v] < .5f) continue; BoneWeight w = g.Weights[v]; int best = -1; float share = 0f; Most(h.Root, w.boneIndex0, w.weight0, ref best, ref share); Most(h.Root, w.boneIndex1, w.weight1, ref best, ref share); Most(h.Root, w.boneIndex2, w.weight2, ref best, ref share); Most(h.Root, w.boneIndex3, w.weight3, ref best, ref share);
                if (best >= 0) { int r = h.Root[best]; down[r] = Mathf.Max(down[r], g.Bind[r].MultiplyPoint3x4(g.OriginalVertices[v]).magnitude); }
            }
            float most = 0f, sum = 0f; int sides = 0; for (int r = 0; r < down.Length; r++) { most = Mathf.Max(most, down[r]); sum += down[r]; }
            for (int r = 0; r < down.Length; r++) if (down[r] > most * .4f) sides++; h.Length = most; h.Round = sum / Chains; h.Closed = sides >= Chains;
        }
        static void Most(int[] root, int bone, float weight, ref int best, ref float share) { if (root[bone] >= 0 && weight > share) { best = bone; share = weight; } }
        static bool SkirtBone(Transform b) { return b != null && b.name.StartsWith("cf_j_sk_", StringComparison.Ordinal); }

        // The bones with every chain hanging the way the skirt was made: what the hips alone would do with it. A bone someone scaled stays scaled.
        static void CutBones(Garment g)
        {
            Hang h = g.Hanging; UpdateGarmentMatrices(g); Array.Copy(g.Matrices, h.Bones, h.Bones.Length); bool scaled = false;
            for (int i = 0; i < h.Order.Length && !scaled; i++) scaled = (g.Bones[h.Order[i]].localScale - Vector3.one).sqrMagnitude > 1e-6f;
            for (int i = 0; i < h.Order.Length; i++)
            {
                int b = h.Order[i], r = h.Root[b]; if (!scaled) { h.Bones[b] = b != r ? h.Bones[r] : h.Above[b].localToWorldMatrix * g.Bind[r]; continue; }
                Matrix4x4 own = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, g.Bones[b].localScale); h.Bones[b] = (h.Parent[b] < 0 ? h.Above[b].localToWorldMatrix : h.Bones[h.Parent[b]] * h.FromParent[b]) * own; // where the bone stands; its bind pose comes after its children
            }
            if (scaled) for (int i = 0; i < h.Order.Length; i++) { int b = h.Order[i]; h.Bones[b] = h.Bones[b] * g.Bind[b]; }
        }

        void ReadLegSkin(Lease body)
        {
            if (legSkin == null || !ReferenceEquals(legSkin.Of, body))
            {
                bool[] off = LimbBones(body.Bones, NotUnderSkirts); Vector3[] at = body.SourceVertices ?? body.OriginalVertices; int[] t = body.SourceTriangles ?? body.Triangles; Dictionary<Vector3, int> place = new Dictionary<Vector3, int>(); List<int> rows = new List<int>(), faces = new List<int>(); int[] point = new int[at.Length];
                for (int v = 0; v < at.Length; v++) { point[v] = -1; if (On(off, body.Profiles[v]) > .5f) continue; int p; if (!place.TryGetValue(at[v], out p)) { place.Add(at[v], p = rows.Count); rows.Add(v); } point[v] = p; }
                for (int i = 0; i + 2 < t.Length; i += 3) { int a = point[t[i]], b = point[t[i + 1]], c = point[t[i + 2]]; if (a < 0 || b < 0 || c < 0 || a == b || b == c || a == c) continue; faces.Add(a); faces.Add(b); faces.Add(c); }
                legSkin = new LegSkin { Of = body, Rows = rows.ToArray(), Faces = faces.ToArray(), At = new float[rows.Count * 3] }; LegJoints(at);
            }
            if (legRows == null) legRows = LegRows; Array.Clear(followAny, 0, followAny.Length); C2HostParallel.For(legSkin.Rows.Length, GarmentChunks(legSkin.Rows.Length), legRows);
            legSkin.Moved = false; for (int i = 0; i < followAny.Length; i++) legSkin.Moved |= followAny[i];
        }
        // Hip, knee and ankle of either leg, for the cloth to see whether it goes across one. Knee and ankle are the middle of the skin round them: a
        // knee bent far has its joint outside.
        static readonly string[] JointBones = { "cf_s_thigh01_L", "cf_s_leg01_L", "cf_s_leg03_L", "cf_s_thigh01_R", "cf_s_leg01_R", "cf_s_leg03_R" }; const float RoundJoint = .07f;
        void LegJoints(Vector3[] at)
        {
            LegSkin l = legSkin; Lease b = l.Of; Transform[] hip = new Transform[6]; int[][] round = new int[6][];
            for (int j = 0; j < 6; j++)
            {
                int q = Array.FindIndex(b.Bones, delegate(Transform t) { return t != null && t.name == JointBones[j]; }); if (q < 0) return; if (j % 3 == 0) { hip[j] = b.Bones[q]; continue; }
                Vector3 c = b.Bind[q].inverse.MultiplyPoint3x4(Vector3.zero); List<int> near = new List<int>(); for (int i = 0; i < l.Rows.Length; i++) if ((at[l.Rows[i]] - c).sqrMagnitude < RoundJoint * RoundJoint) near.Add(i); if (near.Count == 0) return; round[j] = near.ToArray();
            }
            l.Hip = hip; l.Round = round; l.Joints = new float[18];
        }
        static float[] JointsNow(LegSkin l)
        {
            if (l.Joints == null) return null; float[] to = l.Joints, at = l.At;
            for (int j = 0; j < 6; j++)
            {
                int k = j * 3; if (l.Hip[j] != null) { Vector3 h = l.Hip[j].position; to[k] = h.x; to[k + 1] = h.y; to[k + 2] = h.z; continue; } int[] r = l.Round[j]; if (r == null) return null; // the bone is gone
                float x = 0f, y = 0f, z = 0f; for (int i = 0; i < r.Length; i++) { int v = r[i] * 3; x += at[v]; y += at[v + 1]; z += at[v + 2]; } to[k] = x / r.Length; to[k + 1] = y / r.Length; to[k + 2] = z / r.Length;
            }
            return to;
        }
        C2WorkerPool.Body legRows;
        // The skin as it is drawn: its pose, the soft motion, and a jiggle from elsewhere, that is laid over it at the end.
        void LegRows(int start, int end, int chunk)
        {
            Lease b = legSkin.Of; int[] rows = legSkin.Rows; float[] at = legSkin.At; Vector3[] w = b.World, ax = b.AxisX, ay = b.AxisY, az = b.AxisZ, d = b.Uploaded ? b.DisplayedDelta : null, j = b.JiggleShown ? b.JiggleV : null, s = b.Vertices; bool moved = false;
            if (d != null && d.Length != w.Length) d = null; if (j != null && (s == null || j.Length != s.Length || s.Length != w.Length)) j = null;
            for (int i = start; i < end; i++)
            {
                int v = rows[i], k = i * 3; float x = w[v].x, y = w[v].y, z = w[v].z, dx = 0f, dy = 0f, dz = 0f; if (d != null) { dx = d[v].x; dy = d[v].y; dz = d[v].z; } if (j != null) { dx += j[v].x - s[v].x; dy += j[v].y - s[v].y; dz += j[v].z - s[v].z; }
                if (dx != 0f || dy != 0f || dz != 0f) { x += ax[v].x * dx + ay[v].x * dy + az[v].x * dz; y += ax[v].y * dx + ay[v].y * dy + az[v].y * dz; z += ax[v].z * dx + ay[v].z * dy + az[v].z * dz; }
                if (!moved) moved = Math.Abs(at[k] - x) > SkirtStill || Math.Abs(at[k + 1] - y) > SkirtStill || Math.Abs(at[k + 2] - z) > SkirtStill;
                at[k] = x; at[k + 1] = y; at[k + 2] = z;
            }
            if (moved) followAny[chunk] = true;
        }
        const float SkirtStill = 2e-5f, SkirtRest = 1.5e-4f; const int SkirtRestFrames = 20; int skirtStep;

        void Lay(Skirt k)
        {
            bool made, first = k.Cloth == null; for (int p = 0; p < k.Parts.Count; p++) CutBones(k.Parts[p]);
            k.Moved = legSkin.Moved; made = k.Cloth == null || !ReferenceEquals(k.On, legSkin);
            if (!made) { PlaceCut(k, k.Needed); made = Resized(k); } if (made) { MakeCloth(k); PlaceCut(k, k.Needed); k.Moved = true; }
            C2SkirtCloth c = k.Cloth; Array.Copy(legSkin.At, c.Skin, legSkin.At.Length); c.Legs = JointsNow(legSkin); if (made) { if (first) c.PutOn(k.Now, k.Cut); else c.Reset(k.Now, k.Cut); }
            if (c.Meet()) k.Moved = true; float dt = Time.deltaTime; if (!(dt > 0f)) dt = Time.unscaledDeltaTime; if (k.Moved) k.Still = 0;
            bool paused = diagnosticPaused && diagnosticStep == skirtStep && !made; skirtStep = diagnosticStep; // Inspection: held where it is on her, or on by one step
            bool still = !paused && k.Still >= SkirtRestFrames; if (!still) { if (paused) c.Carry(k.Now, k.Cut); else c.Frame(k.Now, k.Cut, Math.Min(dt, .1f)); k.Moved = true; k.Still = !paused && c.Moved() < SkirtRest ? k.Still + 1 : 0; c.Shown(k.Now, k.World, k.Normal, k.Tangent); }
            for (int p = 0; p < k.Parts.Count; p++) { Garment g = k.Parts[p]; if (!still || !g.Hanging.Laid || g.Hanging.Written != g.Written) ShowHang(g, k.World, k.Normal, k.Tangent, g.Hanging.First, false); }
        }

        // Her skin with straight legs, as the hips carry it now.
        void StandStraight(Skirt k, float[] to)
        {
            Lease b = legSkin.Of; Garment g = k.Parts[0]; Transform hips = g.Bones[g.Hanging.Carrier]; Matrix4x4 m = g.Matrices[g.Hanging.Carrier]; Vector3[] at = b.SourceVertices ?? b.OriginalVertices;
            for (int i = 0; i < b.Bones.Length; i++) if (ReferenceEquals(b.Bones[i], hips)) { m = hips.localToWorldMatrix * b.Bind[i]; break; }
            for (int i = 0; i < legSkin.Rows.Length; i++) { Vector3 p = m.MultiplyPoint3x4(at[legSkin.Rows[i]]); to[i * 3] = p.x; to[i * 3 + 1] = p.y; to[i * 3 + 2] = p.z; }
        }

        // The cut in the pose she has now, for the cloth points in `rows`; and where the waist has those it holds (with the soft skin under them).
        static void PlaceCut(Skirt k, int[] rows)
        {
            for (int p = 0, i = 0; p < k.Parts.Count; p++)
            {
                Garment g = k.Parts[p]; Hang h = g.Hanging; int last = h.First + h.At.Length;
                for (; i < rows.Length && rows[i] < last; i++)
                {
                    int r = rows[i] - h.First, v = h.At[r], a = rows[i] * 3; W12 m; Weighted12(h.Bones, g.Weights[v], out m); Vector3 q = g.OriginalVertices[v]; float x = m.m00 * q.x + m.m01 * q.y + m.m02 * q.z + m.m03, y = m.m10 * q.x + m.m11 * q.y + m.m12 * q.z + m.m13, z = m.m20 * q.x + m.m21 * q.y + m.m22 * q.z + m.m23;
                    if (!k.Moved && (Math.Abs(k.Cut[a] - x) > SkirtStill || Math.Abs(k.Cut[a + 1] - y) > SkirtStill || Math.Abs(k.Cut[a + 2] - z) > SkirtStill)) k.Moved = true; k.Cut[a] = x; k.Cut[a + 1] = y; k.Cut[a + 2] = z; if (!h.Held[r]) continue;
                    Vector3 d = g.JiggleShown ? g.JiggleV[v] : g.Vertices[v]; d.x -= q.x; d.y -= q.y; d.z -= q.z; k.Now[a] = x + m.m00 * d.x + m.m01 * d.y + m.m02 * d.z; k.Now[a + 1] = y + m.m10 * d.x + m.m11 * d.y + m.m12 * d.z; k.Now[a + 2] = z + m.m20 * d.x + m.m21 * d.y + m.m22 * d.z;
                }
            }
        }

        // Her size changed (a slider, a scale): the cloth is cut again once it has stopped changing.
        bool Resized(Skirt k)
        {
            if (Time.unscaledTime < k.NextSize) return false; k.NextSize = Time.unscaledTime + .5f; float size = k.Cloth.Size(k.Cut); bool changed = Math.Abs(size - 1f) > .01f && Math.Abs(size - k.SizeSeen) < .002f; k.SizeSeen = size; return changed;
        }

        void MakeCloth(Skirt k)
        {
            int n = 0; List<int> faces = new List<int>(); bool tangents = false; bool first = k.Cloth == null;
            for (int p = 0; p < k.Parts.Count; p++) { Hang h = k.Parts[p].Hanging; h.First = n; for (int i = 0; i < h.Faces.Length; i++) faces.Add(n + h.Faces[i]); n += h.At.Length; tangents |= h.Tangents0 != null; }
            bool[] held = new bool[n]; int[] all = new int[n]; for (int i = 0; i < n; i++) all[i] = i; if (first) { k.Now = new float[n * 3]; k.Cut = new float[n * 3]; k.World = new float[n * 3]; k.Normal = new float[n * 3]; if (tangents) k.Tangent = new float[n * 3]; }
            for (int p = 0; p < k.Parts.Count; p++) Array.Copy(k.Parts[p].Hanging.Held, 0, held, k.Parts[p].Hanging.First, k.Parts[p].Hanging.At.Length);
            PlaceCut(k, all); if (!first) Array.Copy(k.World, k.Now, k.Now.Length); // from where it is drawn now

            // Upright, whichever way she lies: as the hips stand in the garment's own mesh.
            Matrix4x4 hips = k.Parts[0].Matrices[k.Parts[0].Hanging.Carrier]; Quaternion up = Quaternion.Inverse(Quaternion.LookRotation(hips.GetColumn(2), hips.GetColumn(1))); float[] rest = new float[n * 3], normal = new float[n * 3], tangent = tangents ? new float[n * 3] : null;
            for (int p = 0; p < k.Parts.Count; p++)
            {
                Garment g = k.Parts[p]; Hang h = g.Hanging;
                for (int i = 0; i < h.At.Length; i++)
                {
                    int v = h.At[i], a = (h.First + i) * 3; W12 m; Weighted12(h.Bones, g.Weights[v], out m); Vector3 q = up * new Vector3(k.Cut[a], k.Cut[a + 1], k.Cut[a + 2]); rest[a] = q.x; rest[a + 1] = q.y; rest[a + 2] = q.z;
                    q = up * Along(ref m, g.OriginalNormals[v]).normalized; normal[a] = q.x; normal[a + 1] = q.y; normal[a + 2] = q.z; if (h.Tangents0 == null) continue;
                    q = up * Along(ref m, h.Tangents0[v]).normalized; tangent[a] = q.x; tangent[a + 1] = q.y; tangent[a + 2] = q.z;
                    if (first && !h.Held[i]) { Vector3 now = Weighted(g.Matrices, g.Weights[v]).MultiplyPoint3x4(g.OriginalVertices[v]); k.Now[a] = now.x; k.Now[a + 1] = now.y; k.Now[a + 2] = now.z; } // from the game's own skirt
                }
            }
            k.Cloth = new C2SkirtCloth(rest, normal, tangent, faces.ToArray(), held, legSkin.Rows.Length, legSkin.Faces); C2SkirtCloth c = k.Cloth; c.Stand = delegate(float[] to) { StandStraight(k, to); }; c.Gather = delegate(float far) { MeetShapes(c, far); }; k.Faces = faces.ToArray(); k.On = legSkin; k.Still = 0; k.SizeSeen = 1f; k.NextSize = Time.unscaledTime + 1f;
            bool[] need = new bool[n]; for (int i = 0; i < k.Cloth.Seed.Length; i++) need[k.Cloth.Seed[i]] = true;
            for (int p = 0; p < k.Parts.Count; p++) { Hang h = k.Parts[p].Hanging; for (int i = 0; i < h.At.Length; i++) if (h.Held[i]) need[h.First + i] = true; }
            List<int> needed = new List<int>(); for (int i = 0; i < n; i++) if (need[i]) needed.Add(i); k.Needed = needed.ToArray();
        }
        static Vector3 Along(ref W12 m, Vector3 d) { return new Vector3(m.m00 * d.x + m.m01 * d.y + m.m02 * d.z, m.m10 * d.x + m.m11 * d.y + m.m12 * d.z, m.m20 * d.x + m.m21 * d.y + m.m22 * d.z); }

        // The garment as the plugin has it, with what hangs where the cloth is (from `first` on), seen from the bone that carries it. all: the
        // held points' shading too.
        static void ShowHang(Garment g, float[] world, float[] normal, float[] tangent, int first, bool all)
        {
            Hang h = g.Hanging; Vector3[] v = g.JiggleShown ? g.JiggleV : g.Vertices, n = g.JiggleShown ? g.JiggleN : g.Normals; Array.Copy(v, h.V, v.Length); Array.Copy(n, h.N, n.Length); Matrix4x4 b = g.Matrices[h.Carrier].inverse; bool turn = h.Tangents0 != null;
            for (int r = 0; r < h.At.Length; r++)
            {
                int a = (first + r) * 3, at = h.At[r]; float x = world[a], y = world[a + 1], z = world[a + 2], nx, ny, nz, tx = 0f, ty = 0f, tz = 0f;
                if (h.Held[r] && !all)
                {
                    W12 m; Weighted12(h.Bones, g.Weights[at], out m); Vector3 q = Along(ref m, n[at]); nx = q.x; ny = q.y; nz = q.z; if (turn) { q = Along(ref m, h.Tangents0[at]); tx = q.x; ty = q.y; tz = q.z; }
                }
                else { nx = normal[a]; ny = normal[a + 1]; nz = normal[a + 2]; if (turn) { tx = tangent[a]; ty = tangent[a + 1]; tz = tangent[a + 2]; } }
                h.V[at].x = b.m00 * x + b.m01 * y + b.m02 * z + b.m03; h.V[at].y = b.m10 * x + b.m11 * y + b.m12 * z + b.m13; h.V[at].z = b.m20 * x + b.m21 * y + b.m22 * z + b.m23;
                h.N[at].x = b.m00 * nx + b.m01 * ny + b.m02 * nz; h.N[at].y = b.m10 * nx + b.m11 * ny + b.m12 * nz; h.N[at].z = b.m20 * nx + b.m21 * ny + b.m22 * nz;
                if (turn) { h.Tangents[at].x = b.m00 * tx + b.m01 * ty + b.m02 * tz; h.Tangents[at].y = b.m10 * tx + b.m11 * ty + b.m12 * tz; h.Tangents[at].z = b.m20 * tx + b.m21 * ty + b.m22 * tz; }
            }
            if (!h.Laid) { g.Clone.boneWeights = h.Weights; h.Laid = true; }
            Put(g, h.V, h.N); if (h.Tangents0 != null) g.Clone.tangents = h.Tangents; h.Written = g.Written;
        }
    }
}
