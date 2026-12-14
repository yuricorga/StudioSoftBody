using System;
using System.Collections.Generic;
using Studio;
using UnityEngine;

namespace StudioSoftBody
{
    // Other characters as simple bone capsules (main thread only). Each character is measured once
    // from its own skin (CPU-skinned body, face, penis and testicle meshes): every capsule follows two
    // joints and gets the typical distance of the skin around that bone. Per frame only joint
    // positions are read, so contact with another character costs almost nothing, instead of baking
    // and searching its full triangle mesh every frame.
    //   torso: two side-by-side capsules per spine segment (a flat, wide chest)
    //   arms, hands, fingers, legs, feet, neck, a partner's breasts, the penis chain: one capsule each
    //   head, testicles: spheres
    internal sealed class C2BoneCapsules
    {
        internal static bool Enabled = true;
        // Soft-body characters whose breast skin the solvers get this frame (their bust capsules are left out).
        internal static readonly HashSet<OCIChar> SoftPeers = new HashSet<OCIChar>();
        // Mouths: the face mesh comes in as triangles (see
        // C2CharacterContactMeshes.MouthPart), and the head sphere shrinks to the
        // skull behind the mouth so lips and the mouth opening decide contact.
        internal static bool MouthContact = true;
        const float MouthReach = .035f;
        // How far the mouth turns toward the opening when the jaw opens: 0 not at all, 1 all the
        // way (its front then points at the middle of the opening).
        internal static float MouthTilt = .5f;     // suction reach from the lips (scaled with the head)
        const float Percentile = .55f, RescanSeconds = 2f, Range = 3f;

        sealed class Cap
        {
            internal Transform A, B;        // joints; B null for a sphere
            internal Vector3 LocalA;         // offset in A's local space (slab side, sphere centre)
            internal float Radius;
            internal float U0, U1 = 1f;      // the part of the A-B segment it covers (a tapering bone gets several)
            internal Renderer Gate;         // shown only while this renderer is visible (penis)
            internal int Group;             // measurement source: 0 body, 1 face, 2 penis, 3 testicles
            internal bool Slab, Sphere;
            internal bool Bust;             // a breast: replaced by the breast skin when she is a soft body too
            internal int Side;              // breast: 1 left, 2 right
            internal int Kind;              // what it collides as: KindBody, KindHand (palm, wrist) or KindFinger
            internal int Finger = -1;       // a finger's capsule: side * 5 + finger (thumb 0 .. little 4)
        }
        sealed class Character
        {
            internal OCIChar Actor; internal Transform Root;
            internal OCIItem Item;          // a loose Studio item (SoS cock, Magic Johnson): rig capsules only
            internal readonly List<Cap> Caps = new List<Cap>();
            internal int BodyVertices = -1; internal bool Measured;
            internal string CrotchKey = "";   // crotch accessory skins the caps were measured from
            internal readonly List<Transform> Mounts = new List<Transform>();   // a_n_kokan etc. (body attach points)
            internal bool MountsFound;
            internal bool Own;              // the soft body's own character: only her arms (hands are C2Environment's)
            internal Transform Lips0, Lips1, Cavity, Head;   // mouth: upper/lower lip joints, mouth cavity
            internal bool Mouth;            // measured with MouthContact on (skull sphere, suction)
            internal C2FingerMesh Fingers;  // detailed fingers: the finger segments as solids of their own mesh
            internal SkinnedMeshRenderer FingersBody; internal float FingersRetry;
        }
        internal float[] Mouths = new float[7 * 4];   // lips xyz, cavity xyz, reach
        internal int MouthCount;
        // Her own upper arm starts this far down from the shoulder joint: the shoulder and armpit
        // always sit against the side of the breast, so a capsule there would press it in any pose.
        internal static float OwnShoulderSkip = .35f;

        readonly Dictionary<int, Character> characters = new Dictionary<int, Character>();
        readonly List<int> gone = new List<int>();
        float nextScan;
        internal float[] Data = new float[7 * 64];
        internal int Count;
        // Collision types, switched per character (SB.BodyContact etc.): loose items count as environment.
        internal const int KindBody = 0, KindHand = 1, KindFinger = 2;
        // Detailed fingers: never her own (a soft body's hands keep their simple shapes).
        internal bool OwnFingersFitted;
        // Detailed fingers near the query box this frame: segment solids and their world poses
        // (row-major rotation, translation). The capsules above are kept for the tissue.
        internal C2FastSdf[] FingerSdfs = new C2FastSdf[32];
        internal C2FingerMesh.Segment[] FingerSegments = new C2FingerMesh.Segment[32];
        internal float[] FingerPoses = new float[12 * 32];
        internal int FingerCount;
        // Fingers of the character being collected whose segments are all built: their capsules are left out.
        readonly bool[] fitted = new bool[10], fingerPending = new bool[10];
        internal string Note = "character capsules: none";

        // World capsules (ax ay az bx by bz r) of every other character near the query box.
        internal void Update(OCIChar own, Bounds query, bool ownArms)
        { Update(own, query, ownArms, true, true, true, false); }
        internal void Update(OCIChar own, Bounds query, bool ownArms, bool body, bool hands, bool environment, bool detailedFingers)
        {
            Count = 0; MouthCount = 0; OwnFingersFitted = false; FingerCount = 0;
            if (!Enabled || !Studio.Studio.IsInstance()) return;
            if (Time.realtimeSinceStartup >= nextScan) Rescan(own, query.center);
            int caps = 0, chars = 0;
            foreach (Character c in characters.Values)
            {
                if (c.Root == null || !c.Root.gameObject.activeInHierarchy) continue;
                // Studio's workspace eye hides a character without deactivating it.
                if (c.Item == null && (c.Actor == null || c.Actor.charInfo == null || !c.Actor.charInfo.visibleAll)) continue;
                // Detailed fingers: the finger segments of a character near the breasts, as solids
                // of their own mesh. Not for soft-body characters (her own hands included).
                Array.Clear(fitted, 0, fitted.Length);
                if (detailedFingers && hands && c.Item == null && !c.Own && c.Actor != null && !SoftPeers.Contains(c.Actor) &&
                    (c.Root.position - query.center).sqrMagnitude <= Range * Range) AddFingers(c, query);
                if (c.Own && !ownArms) continue;
                if (c.Item != null ? !environment : !body && !hands) continue;
                if ((c.Root.position - query.center).sqrMagnitude > Range * Range) continue;
                if (!c.Measured) Measure(c);
                if (!c.Measured) continue;
                if (c.Mouth != MouthContact && !c.Own && c.Item == null) { c.Measured = false; continue; }
                chars++;
                // Mouths are listed with suction off too: the solver also uses them to know
                // where the opening between the lips is (suction itself checks its strength).
                if (body && c.Mouth && c.Lips0 != null && c.Lips1 != null && c.Cavity != null && c.Head != null)
                {
                    Vector3 lips = (c.Lips0.position + c.Lips1.position) * .5f, cavity = c.Cavity.position;
                    // Opening the jaw only tilts the mouth: it turns about the back of the mouth
                    // (the cavity bone, which stays put) toward the opening the face shows (the
                    // middle of its lips' edges), by MouthTilt of that turn; its front at the depth of the lips.
                    Vector3 up, low;
                    if (C2CharacterContactMeshes.TryLips(c.Actor, out up, out low))
                    {
                        Vector3 open = (up + low) * .5f, rest = lips - cavity, toOpen = open - cavity;
                        if (rest.sqrMagnitude > 1e-8f && toOpen.sqrMagnitude > 1e-8f)
                            lips = cavity + Vector3.Slerp(rest.normalized, toOpen.normalized, Mathf.Clamp01(MouthTilt)) * toOpen.magnitude;
                    }
                    float reach = MouthReach * Mathf.Abs(c.Head.lossyScale.y);
                    if (query.SqrDistance(lips) < reach * reach)
                    {
                        if ((MouthCount + 1) * 7 > Mouths.Length) Array.Resize(ref Mouths, Mouths.Length * 2);
                        int m = MouthCount++ * 7;
                        Mouths[m] = lips.x; Mouths[m + 1] = lips.y; Mouths[m + 2] = lips.z;
                        Mouths[m + 3] = cavity.x; Mouths[m + 4] = cavity.y; Mouths[m + 5] = cavity.z; Mouths[m + 6] = reach;
                    }
                }
                foreach (Cap cap in c.Caps)
                {
                    if (cap.A == null || (cap.B == null && !cap.Sphere)) continue;
                    if (c.Item == null && (cap.Kind == KindBody ? !body : !hands)) continue;
                    if (cap.Finger >= 0 && cap.Finger < 10 && fitted[cap.Finger]) continue; // detailed fingers stand in for it
                    if (cap.Gate != null && !(cap.Gate.enabled && cap.Gate.gameObject.activeInHierarchy)) continue;
                    if (cap.Bust && c.Actor != null && SoftPeers.Contains(c.Actor)) continue;
                    Vector3 a, b;
                    if (cap.Sphere) { a = b = cap.A.TransformPoint(cap.LocalA); }
                    else if (cap.Slab) { Vector3 off = cap.A.TransformVector(cap.LocalA); a = cap.A.position + off; b = cap.B.position + off; }
                    else { Vector3 pa = cap.A.position, pb = cap.B.position; a = Vector3.LerpUnclamped(pa, pb, cap.U0); b = Vector3.LerpUnclamped(pa, pb, cap.U1); }
                    float r = cap.Radius;
                    Vector3 lo = Vector3.Min(a, b) - new Vector3(r, r, r), hi = Vector3.Max(a, b) + new Vector3(r, r, r);
                    if (hi.x < query.min.x || lo.x > query.max.x || hi.y < query.min.y || lo.y > query.max.y || hi.z < query.min.z || lo.z > query.max.z) continue;
                    if ((Count + 1) * 7 > Data.Length) Array.Resize(ref Data, Data.Length * 2);
                    int o = Count++ * 7;
                    Data[o] = a.x; Data[o + 1] = a.y; Data[o + 2] = a.z; Data[o + 3] = b.x; Data[o + 4] = b.y; Data[o + 5] = b.z; Data[o + 6] = r;
                    caps++;
                }
            }
            Note = "character capsules: " + chars + " characters, " + caps + " capsules near";
        }

        void Rescan(OCIChar own, Vector3 centre)
        {
            nextScan = Time.realtimeSinceStartup + RescanSeconds;
            gone.Clear(); foreach (int id in characters.Keys) gone.Add(id);
            foreach (ObjectCtrlInfo info in Studio.Studio.Instance.dicObjectCtrl.Values)
            {
                OCIItem item = info as OCIItem;
                if (item != null && item.objectItem != null)
                {
                    // Skinned items rebake every frame while they jiggle, which keeps
                    // their rigid-prop distance grid from ever finishing; they get
                    // capsules on their own bones like a penis accessory.
                    int itemId = item.objectItem.GetInstanceID();
                    if ((item.objectItem.transform.position - centre).sqrMagnitude > Range * Range * 4f) continue;
                    gone.Remove(itemId);
                    Character entry;
                    if (!characters.TryGetValue(itemId, out entry))
                        characters[itemId] = new Character { Item = item, Root = item.objectItem.transform };
                    else if (entry.Measured && !Alive(entry)) entry.Measured = false;
                    continue;
                }
                OCIChar actor = info as OCIChar;
                if (actor == null || actor.charInfo == null) continue;
                bool isOwn = ReferenceEquals(actor, own);
                int id = actor.charInfo.GetInstanceID();
                gone.Remove(id);
                Character c;
                if (!characters.TryGetValue(id, out c)) characters[id] = c = new Character { Actor = actor, Root = actor.charInfo.transform, Own = isOwn };
                else if (c.Own != isOwn) { c.Own = isOwn; c.Measured = false; }
                else if (c.Measured)
                {
                    // Re-measure when the body mesh changed (another outfit or body).
                    SkinnedMeshRenderer body = FindSkin(c.Root, "o_body_a");
                    int n = body != null && body.sharedMesh != null ? body.sharedMesh.vertexCount : -1;
                    if (n != c.BodyVertices) c.Measured = false;
                    // An outfit change rebuilds accessories: a new penis accessory
                    // (new renderer and bones) must be measured, and caps on the
                    // destroyed one dropped.
                    else if (!c.Own && CrotchKey(CrotchSkins(c)) != c.CrotchKey) c.Measured = false;
                }
            }
            foreach (int id in gone) characters.Remove(id);
        }

        static SkinnedMeshRenderer FindSkin(Transform root, string name)
        {
            foreach (SkinnedMeshRenderer r in root.GetComponentsInChildren<SkinnedMeshRenderer>(true)) if (r.name == name) return r;
            return null;
        }

        // Caps whose joints or mesh were destroyed (item rebuilt) need a re-measure.
        static bool Alive(Character c)
        {
            foreach (Cap cap in c.Caps)
                if (cap.A == null || (!cap.Sphere && cap.B == null) || (cap.Gate == null && c.Item != null)) return false;
            return true;
        }

        // A loose item: one capsule chain per skinned mesh with a rig. An item
        // with none is still marked measured (no caps) so it is not searched again.
        static void MeasureItem(Character c)
        {
            List<SkinnedMeshRenderer> skins = new List<SkinnedMeshRenderer>();
            foreach (SkinnedMeshRenderer r in c.Root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                if (r.sharedMesh != null && r.bones != null && r.bones.Length > 1 && skins.Count < MaxCrotchSkins) skins.Add(r);
            for (int i = 0; i < skins.Count; ++i) AddRigChain(c, skins[i], CrotchGroup + i);
            for (int i = 0; i < skins.Count; ++i) MeasureGroup(c, Skin(skins[i], false), CrotchGroup + i, c.Root.right);
            c.Caps.RemoveAll(cap => !(cap.Radius > .002f));
            c.Measured = true;
        }

        void Measure(Character c)
        {
            c.Caps.Clear(); c.Measured = false;
            if (c.Item != null) { MeasureItem(c); return; }
            Dictionary<string, Transform> bone = new Dictionary<string, Transform>();
            foreach (Transform t in c.Root.GetComponentsInChildren<Transform>(true)) if (!bone.ContainsKey(t.name)) bone[t.name] = t;
            Func<string, Transform> J = n => { Transform t; return bone.TryGetValue(n, out t) ? t : null; };
            Action<string, string, int> seg = (a, b, g) => { Transform ta = J(a), tb = J(b); if (ta != null && tb != null && (ta.position - tb.position).magnitude > .01f) c.Caps.Add(new Cap { A = ta, B = tb, Group = g }); };
            // A tapering bone as consecutive pieces, each measured from its own skin.
            Action<string, string, float[]> pieces = (a, b, u) =>
            {
                Transform ta = J(a), tb = J(b);
                if (ta == null || tb == null || (ta.position - tb.position).magnitude <= .01f) return;
                for (int k = 0; k + 1 < u.Length; ++k) c.Caps.Add(new Cap { A = ta, B = tb, Group = 0, U0 = u[k], U1 = u[k + 1] });
            };
            foreach (string s in new[] { "L", "R" })
            {
                // Arms: thick shoulder/elbow, slim elbow/wrist. Her own upper arm leaves out the
                // shoulder (see OwnShoulderSkip); the left-out part is still measured below so its
                // skin does not inflate the next piece, then dropped.
                if (c.Own) pieces("cf_j_arm00_" + s, "cf_j_forearm01_" + s, new[] { 0f, OwnShoulderSkip, (1f + OwnShoulderSkip) * .5f, 1f });
                else pieces("cf_j_arm00_" + s, "cf_j_forearm01_" + s, new[] { 0f, .5f, 1f });
                pieces("cf_j_forearm01_" + s, "cf_j_hand_" + s, new[] { 0f, .5f, 1f });
                seg("cf_j_hand_" + s, "cf_j_middle01_" + s, 0);
                foreach (string f in new[] { "thumb", "index", "middle", "ring", "little" })
                    for (int k = 1; k <= 3; ++k)
                    {
                        string ja = "cf_j_" + f + "0" + k + "_" + s, jb = "cf_j_" + f + "0" + (k + 1) + "_" + s;
                        if (f != "thumb" || k != 1) { seg(ja, jb, 0); continue; }
                        // The thumb base runs from the thick ball of the thumb to a slim knuckle; one
                        // radius for the whole bone holds skin far off the knuckle in a pinch. Two
                        // halves, each measured from its own skin.
                        Transform ta = J(ja), tb = J(jb);
                        if (ta == null || tb == null || (ta.position - tb.position).magnitude <= .01f) continue;
                        c.Caps.Add(new Cap { A = ta, B = tb, Group = 0, U0 = 0f, U1 = .5f });
                        c.Caps.Add(new Cap { A = ta, B = tb, Group = 0, U0 = .5f, U1 = 1f });
                    }
                seg("cf_j_thigh00_" + s, "cf_j_leg01_" + s, 0);
                seg("cf_j_leg01_" + s, "cf_j_leg03_" + s, 0);
                seg("cf_j_foot_" + s, "cf_j_toes_" + s, 0);
                // Breasts: women only, a ball fitted to the breast skin (see MeasureBusts) that
                // follows the middle breast bone. The male rig has the same bust bones, but his
                // chest is just the thorax (the torso capsules below).
                if (!Male(c))
                {
                    Transform tb = J("cf_j_bust02_" + s) ?? J("cf_j_bust01_" + s);
                    if (tb != null) c.Caps.Add(new Cap { A = tb, Sphere = true, Bust = true, Group = BustGroup, Side = s == "L" ? 1 : 2 });
                }
            }
            seg("cf_j_neck", "cf_j_head", 0);
            string[] spine = { "cf_j_waist01", "cf_j_spine01", "cf_j_spine02", "cf_j_spine03", "cf_j_neck" };
            for (int i = 0; i + 1 < spine.Length; ++i)
            {
                Transform ta = J(spine[i]), tb = J(spine[i + 1]);
                if (ta == null || tb == null || (ta.position - tb.position).magnitude < .02f) continue;
                c.Caps.Add(new Cap { A = ta, B = tb, Slab = true, Group = 0 });
            }
            Transform head = J("cf_j_head");
            Transform earL = J("cf_J_EarBase_ry_L"), earR = J("cf_J_EarBase_ry_R"), cavity = J("cf_J_MouthCavity");
            c.Mouth = MouthContact && !c.Own;
            c.Head = head; c.Lips0 = J("cf_J_Mouthup"); c.Lips1 = J("cf_J_MouthLow"); c.Cavity = cavity;
            if (head != null && c.Mouth && earL != null && earR != null && cavity != null)
            {
                // The skull only: centred between the ears, reaching forward to the back of
                // the mouth. Face and lips are the face mesh.
                Vector3 centre = (earL.position + earR.position) * .5f;
                float radius = .92f * (cavity.position - centre).magnitude;
                if (radius > .02f) c.Caps.Add(new Cap { A = head, Sphere = true, Group = -3, LocalA = head.InverseTransformPoint(centre), Radius = radius });
            }
            else if (head != null) c.Caps.Add(new Cap { A = head, Sphere = true, Group = 1 });
            // Penis chain: cm_J_dan1xx_00 joints in number order.
            List<KeyValuePair<int, Transform>> dan = new List<KeyValuePair<int, Transform>>();
            foreach (KeyValuePair<string, Transform> p in bone)
            {
                string n = p.Key; int num;
                if (n.StartsWith("cm_J_dan1") && n.EndsWith("_00") && n.Length == 14 && int.TryParse(n.Substring(8, 3), out num) && num <= 109) dan.Add(new KeyValuePair<int, Transform>(num, p.Value));
            }
            dan.Sort((x, y) => x.Key.CompareTo(y.Key));
            SkinnedMeshRenderer penis = FindSkin(c.Root, "o_dankon"), balls = FindSkin(c.Root, "o_dan_f");
            for (int i = 0; i + 1 < dan.Count; ++i)
                if ((dan[i].Value.position - dan[i + 1].Value.position).magnitude > .005f)
                    c.Caps.Add(new Cap { A = dan[i].Value, B = dan[i + 1].Value, Group = 2, Gate = penis });
            foreach (string s in new[] { "L", "R" }) { Transform t = J("cm_J_dan_f_" + s); if (t != null) c.Caps.Add(new Cap { A = t, Sphere = true, Group = 3, Gate = balls }); }
            List<SkinnedMeshRenderer> crotch = c.Own ? new List<SkinnedMeshRenderer>() : CrotchSkins(c);
            c.CrotchKey = CrotchKey(crotch);
            for (int i = 0; i < crotch.Count; ++i) AddRigChain(c, crotch[i], CrotchGroup + i);

            // Measure radii from the skin.
            SkinnedMeshRenderer body = FindSkin(c.Root, "o_body_a");
            if (body == null || body.sharedMesh == null) { Note = "character capsules: no body mesh on " + c.Root.name; return; }
            c.BodyVertices = body.sharedMesh.vertexCount;
            Vector3 lateral = c.Root.right;
            if (c.Own)
            {
                // Only skin that moves with the arms: in her own pose an arm may lie across her
                // chest, and breast or torso vertices must not count as arm.
                MeasureGroup(c, Skin(body, true), 0, lateral);
                c.Caps.RemoveAll(cap => !IsOwnArm(cap));
            }
            else
            {
                // Breast skin goes to the breast balls only, so it does not widen the torso.
                Vector3[] skin = Skin(body, false);
                int[] sides = BustSides(body);
                if (sides != null && sides.Length == skin.Length && c.Caps.Exists(cap => cap.Bust))
                {
                    MeasureBusts(c, skin, sides);
                    List<Vector3> rest = new List<Vector3>(skin.Length);
                    for (int i = 0; i < skin.Length; ++i) if (sides[i] == 0) rest.Add(skin[i]);
                    skin = rest.ToArray();
                }
                MeasureGroup(c, skin, 0, lateral);
                SkinnedMeshRenderer face = FindSkin(c.Root, "cf_O_face");
                if (face != null) MeasureGroup(c, Skin(face, false), 1, lateral);
                if (penis != null) MeasureGroup(c, Skin(penis, false), 2, lateral);
                if (balls != null) MeasureGroup(c, Skin(balls, false), 3, lateral);
                for (int i = 0; i < crotch.Count; ++i) MeasureGroup(c, Skin(crotch[i], false), CrotchGroup + i, lateral);
            }
            c.Caps.RemoveAll(cap => !(cap.Radius > .002f));
            foreach (Cap cap in c.Caps) { cap.Kind = CapKind(cap); cap.Finger = FingerOf(cap.A != null ? cap.A.name : null); }
            c.Measured = c.Caps.Count > 0;
        }

        // Palm (wrist to middle knuckle) is the hand; every finger bone, the thumb's too, is a finger.
        static int CapKind(Cap cap)
        {
            string n = cap.A != null ? cap.A.name : "";
            if (n.StartsWith("cf_j_hand_", StringComparison.Ordinal)) return KindHand;
            foreach (string f in FingerNames) if (n.StartsWith("cf_j_" + f + "0", StringComparison.Ordinal)) return KindFinger;
            return KindBody;
        }
        internal static readonly string[] FingerNames = { "thumb", "index", "middle", "ring", "little" };
        // side * 5 + finger for a finger bone (cf_j_ or cf_s_, then the finger's name, its
        // number and _L / _R), else -1.
        internal static int FingerOf(string n)
        {
            if (n == null || n.Length < 10 || !(n.StartsWith("cf_j_", StringComparison.Ordinal) || n.StartsWith("cf_s_", StringComparison.Ordinal))) return -1;
            int side = n.EndsWith("_L", StringComparison.Ordinal) ? 0 : n.EndsWith("_R", StringComparison.Ordinal) ? 1 : -1;
            if (side < 0) return -1;
            for (int f = 0; f < FingerNames.Length; ++f)
                if (string.CompareOrdinal(n, 5, FingerNames[f] + "0", 0, FingerNames[f].Length + 1) == 0) return side * 5 + f;
            return -1;
        }

        // Adds the finger segments of this character near the query box (their solids once
        // built; the first time they are measured from its body mesh, then built on a worker).
        void AddFingers(Character c, Bounds query)
        {
            SkinnedMeshRenderer body = FindSkinCached(c);
            if (body == null || body.sharedMesh == null) { Trace(c, body == null ? "no body mesh with finger bones" : "body has no mesh"); return; }
            if (c.Fingers == null || !c.Fingers.Valid(body, c.Root))
            {
                if (Time.realtimeSinceStartup < c.FingersRetry && ReferenceEquals(c.FingersBody, body)) return;
                c.FingersBody = body; c.FingersRetry = Time.realtimeSinceStartup + 5f; string why;
                try { c.Fingers = C2FingerMesh.Build(body, c.Root, out why); }
                catch (Exception error) { c.Fingers = null; why = error.GetType().Name + ": " + error.Message; }
                if (c.Fingers == null) { Trace(c, "off: " + why); return; }
                int verts = 0, tris = 0; foreach (C2FingerMesh.Segment s in c.Fingers.Segments) { verts += s.Local.Length / 3; tris += s.Triangles.Length / 3; }
                SBPlugin.LogInfo("Detailed fingers for " + c.Root.name + " (" + body.name + "): " + c.Fingers.Segments.Count + " finger segments, " + verts + " vertices, " + tris + " triangles");
            }
            Bounds near = query; near.Expand(.03f);
            int inRange = 0, added = 0;
            foreach (C2FingerMesh.Segment s in c.Fingers.Segments)
            {
                if (s.Joint == null) continue;
                Vector3 centre = s.Joint.position + s.Joint.rotation * s.Centre;
                if (near.SqrDistance(centre) > s.Reach * s.Reach) continue;
                inRange++;
                C2FastSdf sdf = s.Sdf; if (sdf == null) continue;
                if (FingerCount == FingerSdfs.Length)
                {
                    Array.Resize(ref FingerSdfs, FingerCount * 2); Array.Resize(ref FingerSegments, FingerCount * 2); Array.Resize(ref FingerPoses, FingerCount * 24);
                }
                FingerSdfs[FingerCount] = sdf; FingerSegments[FingerCount] = s; C2FingerMesh.Pose(s, FingerPoses, FingerCount * 12);
                FingerCount++; added++;
            }
            // A finger's capsules give way to its segments once all of them are built.
            for (int f = 0; f < 10; ++f) fitted[f] = false;
            bool[] pending = fingerPending; Array.Clear(pending, 0, 10);
            foreach (C2FingerMesh.Segment s in c.Fingers.Segments) if (s.Finger >= 0 && s.Finger < 10) { if (s.Sdf == null) pending[s.Finger] = true; else fitted[s.Finger] = true; }
            for (int f = 0; f < 10; ++f) if (pending[f]) fitted[f] = false;
            int ready = c.Fingers.Ready, failed = c.Fingers.Failures, all = c.Fingers.Segments.Count;
            Trace(c, inRange + " segments near, " + added + " in contact use" + (ready < all ? " (" + (all - ready - failed) + " still building" + (failed > 0 ? ", " + failed + " failed" : "") + ")" : ""));
        }
        // Detailed fingers diagnostics: one line per character every 3 s while it changes.
        readonly Dictionary<int, string> traced = new Dictionary<int, string>(); float traceAt;
        void Trace(Character c, string what)
        {
            int id = c.Root != null ? c.Root.GetInstanceID() : 0; string last;
            if (traced.TryGetValue(id, out last) && last == what && Time.realtimeSinceStartup < traceAt) return;
            traced[id] = what; traceAt = Time.realtimeSinceStartup + 3f;
            SBPlugin.LogInfo("Detailed fingers, " + (c.Root != null ? c.Root.name : "?") + (c.Own ? " (own)" : "") + ": " + what);
        }
        static SkinnedMeshRenderer FindSkinCached(Character c)
        {
            if (c.FingersBody != null && c.FingersBody.transform.IsChildOf(c.Root)) return c.FingersBody;
            SkinnedMeshRenderer body = FindSkin(c.Root, "o_body_a");
            if (body != null) return body;
            // Otherwise the skinned mesh with the most finger bones (a male or modded body).
            int best = 0;
            foreach (SkinnedMeshRenderer r in c.Root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                Transform[] bones = r.bones; if (bones == null) continue;
                int fingers = 0; foreach (Transform t in bones) if (t != null && FingerOf(t.name) >= 0) fingers++;
                if (fingers > best) { best = fingers; body = r; }
            }
            return best >= 10 ? body : null;
        }

        // Penis accessories (SoS Cock and similar) attached at the crotch carry
        // their own rig instead of the cm_J_dan bones. Each gets capsules along
        // its own skin bones, measured from its mesh like the body and placed
        // from the live bones every frame, so they follow its DynamicBone sway.
        const int CrotchGroup = 10, MaxCrotchSkins = 4, MaxRigCaps = 24;
        static List<SkinnedMeshRenderer> CrotchSkins(Character c)
        {
            List<SkinnedMeshRenderer> found = new List<SkinnedMeshRenderer>();
            // The attach points belong to the body skeleton and survive outfit
            // changes; find them once (full walk) and again only if one is gone.
            bool stale = !c.MountsFound;
            foreach (Transform m in c.Mounts) if (m == null) stale = true;
            if (stale)
            {
                c.Mounts.Clear(); c.MountsFound = true;
                foreach (Transform t in c.Root.GetComponentsInChildren<Transform>(true))
                    if (t.name == "a_n_kokan" || t.name == "a_n_dan" || t.name == "a_n_ana") c.Mounts.Add(t);
            }
            foreach (Transform t in c.Mounts)
            {
                for (int i = 0; i < t.childCount && found.Count < MaxCrotchSkins; ++i)
                {
                    Transform slot = t.GetChild(i);
                    if (!slot.name.StartsWith("ca_slot", StringComparison.Ordinal)) continue;
                    foreach (SkinnedMeshRenderer r in slot.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                        if (r.sharedMesh != null && r.bones != null && r.bones.Length > 1 && found.Count < MaxCrotchSkins) found.Add(r);
                }
            }
            return found;
        }

        static string CrotchKey(List<SkinnedMeshRenderer> skins)
        {
            string key = "";
            foreach (SkinnedMeshRenderer r in skins)
                key += r.GetInstanceID() + ":" + (r.sharedMesh != null ? r.sharedMesh.GetInstanceID() : 0) + ";";
            return key;
        }

        static void AddRigChain(Character c, SkinnedMeshRenderer skin, int group)
        {
            HashSet<Transform> rig = new HashSet<Transform>();
            foreach (Transform b in skin.bones) if (b != null) rig.Add(b);
            HashSet<Transform> parents = new HashSet<Transform>();
            int added = 0;
            foreach (Transform b in rig)
            {
                // Nearest skinned ancestor (rigs may hold unskinned helpers between).
                Transform p = b.parent; int up = 0;
                while (p != null && up++ < 3 && !rig.Contains(p)) p = p.parent;
                if (p == null || !rig.Contains(p) || (p.position - b.position).magnitude <= .005f) continue;
                parents.Add(p);
                if (added++ < MaxRigCaps) c.Caps.Add(new Cap { A = p, B = b, Group = group, Gate = skin });
            }
            // End bones (tip, each ball) hold skin past the last segment.
            foreach (Transform b in rig)
                if (!parents.Contains(b) && added++ < MaxRigCaps) c.Caps.Add(new Cap { A = b, Sphere = true, Group = group, Gate = skin });
        }

        // Her own arm pieces: upper arm (past the shoulder) and forearm.
        static bool IsOwnArm(Cap cap)
        {
            if (cap.Sphere || cap.Slab || cap.A == null || cap.B == null) return false;
            string a = cap.A.name;
            if (a.StartsWith("cf_j_arm00_")) return cap.U0 >= OwnShoulderSkip - 1e-4f;
            return a.StartsWith("cf_j_forearm01_");
        }

        // Skin bones that move with the arm (upper arm, elbow, forearm, wrist, hand, fingers).
        static bool ArmBone(Transform t)
        {
            if (t == null) return false;
            string n = t.name;
            return n.Contains("arm") || n.Contains("elbo") || n.Contains("wrist") || n.Contains("hand") ||
                n.Contains("thumb") || n.Contains("index") || n.Contains("middle") || n.Contains("ring") || n.Contains("little");
        }

        // CPU-skinned world positions of a skinned mesh's vertices (once, at measurement).
        // armsOnly: vertices mostly weighted to other bones are left out (returned shorter).
        static Vector3[] Skin(SkinnedMeshRenderer r, bool armsOnly)
        {
            Mesh m = r.sharedMesh; if (m == null) return new Vector3[0];
            Vector3[] v = m.vertices; BoneWeight[] w = m.boneWeights; Matrix4x4[] bind = m.bindposes; Transform[] bones = r.bones;
            if (w == null || w.Length != v.Length || bones == null) return new Vector3[0];
            Matrix4x4[] map = new Matrix4x4[bones.Length];
            for (int i = 0; i < bones.Length; ++i) map[i] = bones[i] != null && i < bind.Length ? bones[i].localToWorldMatrix * bind[i] : Matrix4x4.zero;
            bool[] arm = null;
            if (armsOnly) { arm = new bool[bones.Length]; for (int i = 0; i < bones.Length; ++i) arm[i] = ArmBone(bones[i]); }
            List<Vector3> kept = armsOnly ? new List<Vector3>(v.Length / 4) : null;
            Vector3[] o = new Vector3[v.Length];
            for (int i = 0; i < v.Length; ++i)
            {
                BoneWeight b = w[i]; Vector3 p = Vector3.zero;
                if (armsOnly)
                {
                    float armWeight = (b.weight0 > 0 && b.boneIndex0 < arm.Length && arm[b.boneIndex0] ? b.weight0 : 0f) +
                        (b.weight1 > 0 && b.boneIndex1 < arm.Length && arm[b.boneIndex1] ? b.weight1 : 0f) +
                        (b.weight2 > 0 && b.boneIndex2 < arm.Length && arm[b.boneIndex2] ? b.weight2 : 0f) +
                        (b.weight3 > 0 && b.boneIndex3 < arm.Length && arm[b.boneIndex3] ? b.weight3 : 0f);
                    if (armWeight < .6f) continue;
                }
                if (b.weight0 > 0) p += map[b.boneIndex0].MultiplyPoint3x4(v[i]) * b.weight0;
                if (b.weight1 > 0) p += map[b.boneIndex1].MultiplyPoint3x4(v[i]) * b.weight1;
                if (b.weight2 > 0) p += map[b.boneIndex2].MultiplyPoint3x4(v[i]) * b.weight2;
                if (b.weight3 > 0) p += map[b.boneIndex3].MultiplyPoint3x4(v[i]) * b.weight3;
                if (armsOnly) kept.Add(p); else o[i] = p;
            }
            if (armsOnly) return kept.ToArray();
            return o;
        }

        // Assign each vertex to the nearest capsule axis of the group; radius = typical distance.
        static void MeasureGroup(Character c, Vector3[] verts, int group, Vector3 lateral)
        {
            List<Cap> caps = c.Caps.FindAll(cap => cap.Group == group);
            if (caps.Count == 0 || verts.Length == 0) return;
            List<float>[] dist = new List<float>[caps.Count];
            List<Vector3>[] offs = new List<Vector3>[caps.Count];
            for (int i = 0; i < caps.Count; ++i) { dist[i] = new List<float>(); offs[i] = new List<Vector3>(); }
            // Sphere centres: mean of the vertices nearest to the joint (first pass uses the joint).
            foreach (Vector3 p in verts)
            {
                int best = -1; float bd = float.MaxValue; Vector3 bo = Vector3.zero;
                for (int i = 0; i < caps.Count; ++i)
                {
                    Cap cap = caps[i]; Vector3 a = cap.A.position, off;
                    if (cap.Sphere) off = p - a;
                    else
                    {
                        Vector3 b = cap.B.position;
                        if (!cap.Slab) { Vector3 full = b - a; b = a + full * cap.U1; a = a + full * cap.U0; }
                        Vector3 ab = b - a; float u = Mathf.Clamp01(Vector3.Dot(p - a, ab) / ab.sqrMagnitude);
                        off = p - (a + ab * u);
                    }
                    float d = off.magnitude; if (d < bd) { bd = d; best = i; bo = off; }
                }
                if (best >= 0 && bd < .35f) { dist[best].Add(bd); offs[best].Add(bo); }
            }
            for (int i = 0; i < caps.Count; ++i)
            {
                Cap cap = caps[i]; List<float> d = dist[i];
                if (d.Count < 6) { cap.Radius = 0; continue; }
                if (cap.Sphere)
                {
                    Vector3 sum = Vector3.zero; foreach (Vector3 o in offs[i]) sum += o;
                    Vector3 centre = cap.A.position + sum / offs[i].Count;
                    List<float> r = new List<float>(); foreach (Vector3 o in offs[i]) r.Add((cap.A.position + o - centre).magnitude);
                    cap.LocalA = cap.A.InverseTransformPoint(centre); cap.Radius = Quantile(r, .7f);
                    continue;
                }
                if (cap.Slab)
                {
                    // Flat torso: its cross-section around the spine axis. The spine runs near the
                    // back, so the capsules sit at the middle between back and front skin, with
                    // half that thickness as radius, and spread sideways to the sides.
                    Vector3 axis = (cap.B.position - cap.A.position).normalized;
                    Vector3 side = (lateral - Vector3.Dot(lateral, axis) * axis).normalized, front = Vector3.Cross(axis, side);
                    List<float> w = new List<float>(), t = new List<float>();
                    foreach (Vector3 o in offs[i]) { w.Add(Mathf.Abs(Vector3.Dot(o, side))); t.Add(Vector3.Dot(o, front)); }
                    float half = Quantile(w, .85f), fore = Quantile(t, .85f), back = -Quantile(t, .15f);
                    if (fore < -back) { float sw = fore; fore = -back; back = -sw; }
                    float depth = Mathf.Max(.01f, .5f * (fore + back)), shift = .5f * (fore - back);
                    cap.Radius = depth;
                    float spread = Mathf.Max(0f, half - depth);
                    cap.LocalA = cap.A.InverseTransformVector(side * spread + front * shift);
                    // Its mirror image as a second capsule.
                    c.Caps.Add(new Cap { A = cap.A, B = cap.B, Slab = true, Group = -1, Radius = depth, LocalA = cap.A.InverseTransformVector(-side * spread + front * shift) });
                    continue;
                }
                cap.Radius = Quantile(d, Percentile);
            }
        }

        const int BustGroup = -4;
        // Breast skin: vertices mostly on one side's breast bones (not the chest base, bust00).
        static int BustSide(string n)
        {
            if (n == null || !n.StartsWith("cf_") || n.Length < 3) return 0;
            bool bust = (n.Contains("_bust0") && !n.Contains("_bust00")) || n.Contains("_bnip");
            if (!bust) return 0;
            return n.EndsWith("_L") ? 1 : n.EndsWith("_R") ? 2 : 0;
        }
        static int[] BustSides(SkinnedMeshRenderer r)
        {
            Mesh m = r.sharedMesh; Transform[] bones = r.bones;
            if (m == null || bones == null) return null;
            BoneWeight[] w = m.boneWeights; if (w == null || w.Length != m.vertexCount) return null;
            int[] side = new int[bones.Length];
            for (int i = 0; i < bones.Length; ++i) side[i] = bones[i] != null ? BustSide(bones[i].name) : 0;
            int[] o = new int[w.Length];
            for (int i = 0; i < w.Length; ++i)
            {
                BoneWeight b = w[i]; float l = 0, rr = 0;
                Action<int, float> add = (bi, wt) => { if (wt <= 0 || bi < 0 || bi >= side.Length) return; if (side[bi] == 1) l += wt; else if (side[bi] == 2) rr += wt; };
                add(b.boneIndex0, b.weight0); add(b.boneIndex1, b.weight1); add(b.boneIndex2, b.weight2); add(b.boneIndex3, b.weight3);
                o[i] = l >= .5f ? 1 : rr >= .5f ? 2 : 0;
            }
            return o;
        }
        // Each breast ball: the sphere that best fits its breast skin (least squares). The
        // skin is the front of the breast only, so its average point lies toward the nipple;
        // the fitted sphere's centre is inside the breast and its surface follows the skin.
        // The radius reaches BustReach of that skin (a half: the ball meets the skin).
        static void MeasureBusts(Character c, Vector3[] skin, int[] sides)
        {
            foreach (Cap cap in c.Caps)
            {
                if (!cap.Bust) continue;
                Vector3 sum = Vector3.zero; int n = 0;
                for (int i = 0; i < skin.Length; ++i) if (sides[i] == cap.Side) { sum += skin[i]; ++n; }
                if (n < 12) { cap.Radius = 0; continue; }
                Vector3 mean = sum / n, centre = mean;
                // |p|^2 + D.p + E = 0, in coordinates around the mean for precision.
                double[,] M = new double[4, 5];
                for (int i = 0; i < skin.Length; ++i)
                {
                    if (sides[i] != cap.Side) continue;
                    Vector3 q = skin[i] - mean; double[] row = { q.x, q.y, q.z, 1.0 }; double rhs = -(double)q.sqrMagnitude;
                    for (int r = 0; r < 4; ++r) { M[r, 4] += row[r] * rhs; for (int k = 0; k < 4; ++k) M[r, k] += row[r] * row[k]; }
                }
                double[] sol = Solve4(M);
                if (sol != null)
                {
                    Vector3 fit = mean + new Vector3((float)(-sol[0] * .5), (float)(-sol[1] * .5), (float)(-sol[2] * .5));
                    if (Finite(fit) && (fit - mean).magnitude < .15f) centre = fit;
                }
                List<float> d = new List<float>(n);
                for (int i = 0; i < skin.Length; ++i) if (sides[i] == cap.Side) d.Add((skin[i] - centre).magnitude);
                float radius = Quantile(d, BustReach);
                if (!(radius > .01f && radius < .25f)) { centre = mean; d.Clear(); for (int i = 0; i < skin.Length; ++i) if (sides[i] == cap.Side) d.Add((skin[i] - centre).magnitude); radius = Quantile(d, .5f); }
                cap.LocalA = cap.A.InverseTransformPoint(centre); cap.Radius = radius;
            }
        }
        internal static float BustReach = .5f;   // share of the breast skin inside the ball

        static bool Finite(Vector3 v) { return !(float.IsNaN(v.x) || float.IsNaN(v.y) || float.IsNaN(v.z) || float.IsInfinity(v.x) || float.IsInfinity(v.y) || float.IsInfinity(v.z)); }

        // Gauss-Jordan on a 4x4 system with its right-hand side in column 4.
        static double[] Solve4(double[,] A)
        {
            for (int c = 0; c < 4; ++c)
            {
                int p = c; for (int r = c + 1; r < 4; ++r) if (Math.Abs(A[r, c]) > Math.Abs(A[p, c])) p = r;
                if (Math.Abs(A[p, c]) < 1e-14) return null;
                if (p != c) for (int k = 0; k < 5; ++k) { double t = A[c, k]; A[c, k] = A[p, k]; A[p, k] = t; }
                for (int r = 0; r < 4; ++r)
                {
                    if (r == c) continue;
                    double f = A[r, c] / A[c, c];
                    for (int k = c; k < 5; ++k) A[r, k] -= f * A[c, k];
                }
            }
            return new[] { A[0, 4] / A[0, 0], A[1, 4] / A[1, 1], A[2, 4] / A[2, 2], A[3, 4] / A[3, 3] };
        }

        static bool Male(Character c)
        {
            try { return c.Actor != null && c.Actor.charInfo != null && c.Actor.charInfo.sex == 0; }
            catch (Exception) { return false; }
        }

        static float Quantile(List<float> v, float q)
        {
            v.Sort(); return v[Mathf.Clamp((int)(q * (v.Count - 1)), 0, v.Count - 1)];
        }

        internal void Clear() { characters.Clear(); Count = 0; }
    }
}
