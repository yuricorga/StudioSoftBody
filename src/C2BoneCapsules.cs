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
    //   torso, palms, feet: flat capsules (boxes with round edges) fitted to the skin
    //   shoulders, arms, fingers, legs, neck, skull: capsules with their own thickness at each end
    //   a partner's breasts, testicles: spheres; the penis chain: plain capsules
    internal sealed class C2BoneCapsules
    {
        internal static bool Enabled = true, InspectAll;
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
            internal bool Fitted;            // a limb: its own place and thickness at each end (FitLimbs), from the skin
            internal Vector3 FitA, FitB;     // where each end sits off the bone, in A's local space
            internal float FitRA, FitRB;     // thickness at each end
            internal Vector3 FitSide;        // a flat one: the direction it is wide in, in A's local space
            internal float FitWA, FitWB;     // and how far it reaches to each side there, besides its thickness
            internal bool Box;               // a torso part as one flat capsule (it replaces a pair of slabs)
            internal float U0, U1 = 1f;      // the part of the A-B segment it covers (a tapering bone gets several)
            internal Renderer Gate;         // shown only while this renderer is visible (penis)
            internal int Group;             // measurement source: 0 body, 1 face, 2 penis, 3 testicles
            internal bool Slab, Sphere;
            internal bool Bust;             // a breast: replaced by the breast skin when she is a soft body too
            internal int Side;              // breast: 1 left, 2 right
            internal int Kind;              // what it collides as: KindBody, KindHand (palm, wrist) or KindFinger
            internal int Finger = -1;       // a finger's capsule: side * 5 + finger (thumb 0 .. little 4)
            internal string Key, Label;     // which capsule it is (player edits, SBCapsuleEdits) and its name in the Capsules tab
        }
        // A capsule in the world: from A to B, as thick as RA and RB there, and reaching WA and WB to
        // each side (along Side) when it is flat.
        internal struct Shape { internal Vector3 A, B, Side; internal float RA, RB, WA, WB; }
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
            internal int Stamp;             // SBCapsuleEdits.Stamp it was measured at
            internal string EditName;       // whose capsule edits apply (the character's name)
        }
        internal float[] Mouths = new float[7 * 4];   // lips xyz, cavity xyz, reach
        internal int MouthCount;
        // Her own upper arm starts this far down from the shoulder joint: the shoulder and armpit
        // always sit against the side of the breast, so a capsule there would press it in any pose.
        internal static float OwnShoulderSkip = .35f;

        readonly Dictionary<int, Character> characters = new Dictionary<int, Character>();
        readonly List<int> gone = new List<int>();
        float nextScan;
        internal float[] Data = new float[7 * 64], Ends = new float[64];   // Ends: thickness at b (Data holds it at a)
        internal float[] Wide = new float[5 * 64];   // flat ones: side direction, half width at a and at b (0: round)
        internal int Count;
        // Collision types, switched per character (SB.BodyContact etc.): loose items count as environment.
        internal const int KindBody = 0, KindHand = 1, KindFinger = 2;
        // Detailed fingers (never her own: a soft body's hands keep their simple shapes) near the query box this frame: segment solids and their world poses
        // (row-major rotation, translation). The capsules above are kept for the tissue.
        internal C2FastSdf[] FingerSdfs = new C2FastSdf[32];
        internal C2FingerMesh.Segment[] FingerSegments = new C2FingerMesh.Segment[32];
        internal float[] FingerPoses = new float[12 * 32];
        internal int FingerCount;
        // Fingers of the character being collected whose segments are all built: their capsules are left out.
        readonly bool[] fitted = new bool[10], fingerPending = new bool[10];

        // World capsules (ax ay az bx by bz r) of every other character near the query box.
        internal void Update(OCIChar own, Bounds query, bool ownArms)
        { Update(own, query, ownArms, true, true, true, false); }
        internal void Update(OCIChar own, Bounds query, bool ownArms, bool body, bool hands, bool environment, bool detailedFingers)
        { Update(own, query, ownArms, body, hands, environment, detailedFingers, false, new Bounds()); }
        // Per capsule: 1 near the breasts (query), 2 near the butt and thighs (lower), 3 both; 0 near neither, listed for Inspection only.
        internal byte[] Parts = new byte[64];
        internal void Update(OCIChar own, Bounds query, bool ownArms, bool body, bool hands, bool environment, bool detailedFingers, bool withLower, Bounds lower)
        {
            Count = 0; MouthCount = 0; FingerCount = 0;
            if (!Enabled || !Studio.Studio.IsInstance()) return;
            if (Time.realtimeSinceStartup >= nextScan) Rescan(own, query.center);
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
                // Reset or loaded in the Capsules tab: parts kept in an older shape for their edits may go back.
                if (c.Measured && !c.Own && c.Item == null && c.Stamp != SBCapsuleEdits.Stamp) c.Measured = false;
                if (!c.Measured) Measure(c);
                if (!c.Measured) continue;
                if (c.Mouth != MouthContact && !c.Own && c.Item == null) { c.Measured = false; continue; }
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
                    bool fittedFinger = cap.Finger >= 0 && cap.Finger < 10 && fitted[cap.Finger]; // at the breasts, detailed fingers stand in for it
                    if (fittedFinger && !withLower) continue;
                    if (cap.Gate != null && !(cap.Gate.enabled && cap.Gate.gameObject.activeInHierarchy)) continue;
                    if (cap.Bust && c.Actor != null && SoftPeers.Contains(c.Actor)) continue;
                    Shape s; if (!Place(c, cap, out s)) continue; // turned off in the Capsules tab
                    Vector3 a = s.A, b = s.B; float r = Mathf.Max(s.RA, s.RB) + Mathf.Max(s.WA, s.WB);
                    Vector3 lo = Vector3.Min(a, b) - new Vector3(r, r, r), hi = Vector3.Max(a, b) + new Vector3(r, r, r);
                    int part = fittedFinger || hi.x < query.min.x || lo.x > query.max.x || hi.y < query.min.y || lo.y > query.max.y || hi.z < query.min.z || lo.z > query.max.z ? 0 : 1;
                    if (withLower && !(hi.x < lower.min.x || lo.x > lower.max.x || hi.y < lower.min.y || lo.y > lower.max.y || hi.z < lower.min.z || lo.z > lower.max.z)) part |= 2;
                    if (part == 0 && !InspectAll) continue;
                    if ((Count + 1) * 7 > Data.Length) Array.Resize(ref Data, Data.Length * 2);
                    if (Count >= Ends.Length) Array.Resize(ref Ends, Ends.Length * 2);
                    if ((Count + 1) * 5 > Wide.Length) Array.Resize(ref Wide, Wide.Length * 2);
                    int w = Count * 5; Wide[w] = s.Side.x; Wide[w + 1] = s.Side.y; Wide[w + 2] = s.Side.z; Wide[w + 3] = s.WA; Wide[w + 4] = s.WB;
                    if (Count >= Parts.Length) Array.Resize(ref Parts, Parts.Length * 2); Parts[Count] = (byte)part;
                    Ends[Count] = s.RB;
                    int o = Count++ * 7;
                    Data[o] = a.x; Data[o + 1] = a.y; Data[o + 2] = a.z; Data[o + 3] = b.x; Data[o + 4] = b.y; Data[o + 5] = b.z; Data[o + 6] = s.RA;
                }
            }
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

        // Where a capsule is now: as measured, then as the player changed it (Capsules tab).
        // False when the player turned it off.
        static bool Place(Character c, Cap cap, out Shape s)
        {
            s = new Shape();
            SBCapsuleEdits.Edit e = c.EditName != null ? SBCapsuleEdits.Find(c.EditName, cap.Key) : null;
            // A change made before capsules were fitted to the skin was made on the simple shape: it keeps it.
            bool fit = cap.Fitted && (e == null || !e.Straight), ball = cap.Sphere && !fit; Vector3 a, b;
            if (cap.Sphere) { a = b = cap.A.TransformPoint(fit ? Vector3.zero : cap.LocalA); }
            else if (cap.Slab) { Vector3 off = cap.A.TransformVector(cap.LocalA); a = cap.A.position + off; b = cap.B.position + off; }
            else { Vector3 pa = cap.A.position, pb = cap.B.position; a = Vector3.LerpUnclamped(pa, pb, cap.U0); b = Vector3.LerpUnclamped(pa, pb, cap.U1); }
            s.RA = s.RB = cap.Radius;
            if (fit)
            {
                a += cap.A.TransformVector(cap.FitA); b += cap.A.TransformVector(cap.FitB); s.RA = cap.FitRA; s.RB = cap.FitRB;
                if (cap.FitWA > 0f || cap.FitWB > 0f) { s.Side = cap.A.TransformVector(cap.FitSide).normalized; s.WA = cap.FitWA; s.WB = cap.FitWB; }
            }
            s.A = a; s.B = b;
            if (e == null) return true;
            if (e.Off) return false;
            Quaternion q = cap.A.rotation; a += q * e.Offset; s.RA *= e.Scale;
            if (ball) { s.A = s.B = a; s.RB = s.RA; return true; }
            b += q * e.OffsetEnd; s.RB *= e.ScaleEnd;
            Vector3 d = b - a; float len = d.magnitude;
            if (len > 1e-5f)
            {
                d /= len; float start = e.Start, end = e.End;
                // Never shorter than nothing: a capsule cut past its middle becomes a ball there.
                if (len + start + end < 0f) { float k = len / Mathf.Max(1e-6f, -(start + end)); start *= k; end *= k; }
                a -= d * start; b += d * end;
                if (s.Side == Vector3.zero && (e.Wide > 0f || e.WideEnd > 0f)) // a round one made flat: across the bone
                { s.Side = Vector3.Cross(d, q * Vector3.up); if (s.Side.sqrMagnitude < .05f) s.Side = Vector3.Cross(d, q * Vector3.forward); s.Side.Normalize(); }
                if (e.Turn != 0f) s.Side = Quaternion.AngleAxis(e.Turn, d) * s.Side;
            }
            s.WA = Mathf.Max(0f, s.WA + e.Wide); s.WB = Mathf.Max(0f, s.WB + e.WideEnd);
            if (s.Side == Vector3.zero || s.WA + s.WB < 1e-4f) s.WA = s.WB = 0f;
            s.A = a; s.B = b; return true;
        }

        // Keys and names of the capsules, for the player's edits.
        static void Name(Character c)
        {
            c.EditName = c.Actor != null ? SBPlugin.Name(c.Actor) : null;
            var seen = new Dictionary<string, int>();
            foreach (Cap cap in c.Caps)
            {
                string a = cap.A != null ? cap.A.name : "?", b = cap.B != null ? cap.B.name : cap.Sphere ? "ball" : "?";
                string key = a + ">" + b;
                if (cap.U0 != 0f || cap.U1 != 1f) key += "@" + cap.U0.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) + "-" + cap.U1.ToString("F2", System.Globalization.CultureInfo.InvariantCulture);
                if (cap.Slab) key += "#slab"; if (cap.Box) key += "#box"; if (cap.Group == -3) key += "#skull";
                int n; seen.TryGetValue(key, out n); seen[key] = n + 1; if (n > 0) key += "#" + n;
                cap.Key = key; cap.Label = Label(cap);
            }
        }
        static string Label(Cap cap)
        {
            string a = cap.A != null ? cap.A.name : "", b = cap.B != null ? cap.B.name : "";
            string side = a.EndsWith("_L") ? "Left " : a.EndsWith("_R") ? "Right " : "";
            string part = cap.U0 != 0f || cap.U1 != 1f ? " (" + (cap.U0 < .01f ? "start" : cap.U1 > .99f ? "end" : "middle") + ")" : "";
            if (cap.Bust) return side + "breast";
            if (cap.Group == -3) return "Skull";
            if (cap.Group == 1) return "Head";
            if (cap.Group == 2) return "Penis " + a.Substring(Math.Max(0, a.Length - 5), 2);
            if (cap.Group == 3) return side + "testicle";
            if (cap.Group >= CrotchGroup) return "Accessory " + (cap.Group - CrotchGroup + 1) + ": " + a;
            if (cap.Slab || cap.Box)
            {
                if (a == "cf_j_waist01") return "Hips"; if (a == "cf_j_spine01") return "Belly"; if (a == "cf_j_spine02") return "Chest"; if (a == "cf_j_spine03") return "Upper chest";
                return a;
            }
            if (a == "cf_j_neck") return "Neck";
            if (a.StartsWith("cf_j_shoulder")) return side + "shoulder";
            if (a.StartsWith("cf_j_arm00")) return side + "upper arm" + part;
            if (a.StartsWith("cf_j_forearm01")) return side + "forearm" + part;
            if (a.StartsWith("cf_j_hand")) return side + "palm";
            if (a.StartsWith("cf_j_thigh00")) return side + "thigh";
            if (a.StartsWith("cf_j_leg01")) return side + "shin" + part;
            if (a.StartsWith("cf_j_foot")) return side + "foot";
            foreach (string f in FingerNames)
                if (a.StartsWith("cf_j_" + f) && a.Length > 6 + f.Length)
                    return side + f + " " + a[5 + f.Length + 1] + part;
            return a + (b.Length > 0 ? " to " + b : "");
        }

        // The Capsules tab: one character's capsules, measured on their own (not tied to any soft body).
        internal sealed class View
        {
            readonly Character c;
            internal View(OCIChar actor)
            {
                c = new Character { Actor = actor, Root = actor != null && actor.charInfo != null ? actor.charInfo.transform : null };
                if (c.Root != null) try { new C2BoneCapsules().Measure(c); } catch (Exception e) { Problem = e.Message; }
            }
            internal string Problem;
            internal OCIChar Actor { get { return c.Actor; } }
            internal string Who { get { return c.EditName; } }
            internal int Count { get { return c.Caps.Count; } }
            internal bool Ready { get { return c.Measured && c.Root != null; } }
            internal string Key(int i) { return c.Caps[i].Key; }
            internal string Label(int i) { return c.Caps[i].Label; }
            internal int Kind(int i) { return c.Caps[i].Kind; }
            internal bool Ball(int i) { return c.Caps[i].Sphere && (!c.Caps[i].Fitted || Straight(i)); }
            // Measured thickness at an end (0 start, 1 end), half the flat width there (0: round), and
            // whether an old edit keeps it from following the skin.
            internal float Radius(int i, int end)
            {
                Cap cap = c.Caps[i]; if (!cap.Fitted || Straight(i)) return cap.Radius;
                return end == 0 ? cap.FitRA : cap.FitRB;
            }
            internal float Half(int i, int end)
            {
                Cap cap = c.Caps[i]; if (!cap.Fitted || Straight(i)) return 0f;
                return end == 0 ? cap.FitWA : cap.FitWB;
            }
            internal bool Straight(int i)
            {
                if (c.Caps[i].Slab) return c.EditName != null && SBCapsuleEdits.Find(c.EditName, c.Caps[i].Key) != null;
                SBCapsuleEdits.Edit e = c.Caps[i].Fitted && c.EditName != null ? SBCapsuleEdits.Find(c.EditName, c.Caps[i].Key) : null;
                return e != null && e.Straight;
            }
            internal Quaternion Frame(int i) { Cap cap = c.Caps[i]; return cap.A != null ? cap.A.rotation : Quaternion.identity; }
            internal bool Alive(int i) { Cap cap = c.Caps[i]; return cap.A != null && (cap.Sphere || cap.B != null); }
            internal bool World(int i, out Shape s)
            {
                s = new Shape(); if (!Alive(i)) return false;
                return Place(c, c.Caps[i], out s);
            }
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
                // Shin: the calf swells below the knee and narrows to the ankle. One piece again for a
                // character whose whole shin was changed in the Capsules tab before it had two.
                if (!c.Own && c.Actor != null && SBCapsuleEdits.Find(SBPlugin.Name(c.Actor), "cf_j_leg01_" + s + ">cf_j_leg03_" + s) == null)
                    pieces("cf_j_leg01_" + s, "cf_j_leg03_" + s, new[] { 0f, .4f, 1f });
                else seg("cf_j_leg01_" + s, "cf_j_leg03_" + s, 0);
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
            if (body == null || body.sharedMesh == null) return;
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
            if (!c.Own) { FitLimbs(c, body); FitParts(c, body, J); }
            foreach (Cap cap in c.Caps) { cap.Kind = CapKind(cap); cap.Finger = FingerOf(cap.A != null ? cap.A.name : null); }
            Name(c); c.Stamp = SBCapsuleEdits.Stamp;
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

        // Arms and legs follow their skin: each capsule gets a thickness at each end and sits in the
        // middle of the flesh, which is not where the bone is (the calf lies behind the shin bone).
        // Only a limb's own bones place its skin here, so a bent elbow or a raised leg does not
        // change the shape. Fingers too, and the round end of a fingertip stops at the tip of its skin.
        // The wider parts (palm, foot, torso, head) are fitted as boxes with round edges: FitParts.
        static readonly string[] Limbs = { "cf_j_thigh00_", "cf_j_leg01_", "cf_j_arm00_", "cf_j_forearm01_" };
        internal static float FingerLeast = .0055f; // smallest that held in every press of tests/finger.sh, hands of a man and of a woman
        static void FitLimbs(Character c, SkinnedMeshRenderer body)
        {
            Mesh m = body.sharedMesh; Vector3[] v = m.vertices; BoneWeight[] w = m.boneWeights; Matrix4x4[] bind = m.bindposes; Transform[] bones = body.bones;
            if (w == null || w.Length != v.Length || bones == null) return;
            Transform limb = null; List<Vector3> skin = new List<Vector3>();
            bool[] own = new bool[bones.Length]; Matrix4x4[] map = new Matrix4x4[bones.Length];
            foreach (Cap cap in c.Caps)
            {
                if (cap.Sphere || cap.Slab || cap.Group != 0 || cap.A == null || cap.B == null) continue;
                string name = cap.A.name; bool finger = FingerOf(name) >= 0 && !name.StartsWith("cf_j_thumb01", StringComparison.Ordinal);
                if (!finger && !Array.Exists(Limbs, delegate (string n) { return name.StartsWith(n, StringComparison.Ordinal); })) continue;
                if (cap.A != limb)
                {
                    limb = cap.A; skin.Clear();
                    for (int i = 0; i < bones.Length; ++i)
                    {
                        Transform t = bones[i]; string n = t != null ? t.name : "";
                        // Elbow and knee helpers move with the bend.
                        own[i] = t != null && i < bind.Length && t.IsChildOf(cap.A) && !t.IsChildOf(cap.B) && !n.Contains("elbo") && !n.Contains("knee") && !n.Contains("hand");
                        if (own[i]) map[i] = t.localToWorldMatrix * bind[i];
                    }
                    for (int i = 0; i < v.Length; ++i)
                    {
                        BoneWeight b = w[i]; Vector3 p = Vector3.zero; float sum = 0f;
                        if (b.weight0 > 0f && own[b.boneIndex0]) { p += map[b.boneIndex0].MultiplyPoint3x4(v[i]) * b.weight0; sum += b.weight0; }
                        if (b.weight1 > 0f && own[b.boneIndex1]) { p += map[b.boneIndex1].MultiplyPoint3x4(v[i]) * b.weight1; sum += b.weight1; }
                        if (b.weight2 > 0f && own[b.boneIndex2]) { p += map[b.boneIndex2].MultiplyPoint3x4(v[i]) * b.weight2; sum += b.weight2; }
                        if (b.weight3 > 0f && own[b.boneIndex3]) { p += map[b.boneIndex3].MultiplyPoint3x4(v[i]) * b.weight3; sum += b.weight3; }
                        if (sum >= .3f) skin.Add(p / sum);
                    }
                }
                Vector3 pa = cap.A.position, pb = cap.B.position, a = Vector3.LerpUnclamped(pa, pb, cap.U0), e = Vector3.LerpUnclamped(pa, pb, cap.U1), offA, offB; float ra, rb;
                if (finger && name.IndexOf("03_", StringComparison.Ordinal) > 0)
                { if (!FitTip(skin, a, e, cap.Radius, out offA, out offB, out ra, out rb)) continue; }
                else if (!FitLimb(skin, a, e, cap.Radius, finger, out offA, out offB, out ra, out rb)) continue; // as measured
                // Finger-sized stays finger-sized: only those never let skin close over them. Nor thinner
                // than FingerLeast: a thinner tip slips between the points of the tissue, 12 mm apart.
                if (finger) { ra = Mathf.Max(ra, FingerLeast); rb = Mathf.Max(rb, FingerLeast); }
                if (finger && cap.Radius <= C2FastSoftSolver.OneSidedMaxRadius) { ra = Mathf.Min(ra, C2FastSoftSolver.OneSidedMaxRadius); rb = Mathf.Min(rb, C2FastSoftSolver.OneSidedMaxRadius); }
                cap.FitA = cap.A.InverseTransformVector(offA); cap.FitB = cap.A.InverseTransformVector(offB); cap.FitRA = ra; cap.FitRB = rb; cap.Fitted = true;
            }
        }

        // The rest of the body: the palm, foot and torso as flat capsules, the shoulder, neck, thumb
        // base and skull as tapered ones, each placed and sized from the skin of its own bones.
        static void FitParts(Character c, SkinnedMeshRenderer body, Func<string, Transform> J)
        {
            SkinOf skin = new SkinOf(body); if (!skin.Ready) return;
            bool male = Male(c); string who = c.Actor != null ? SBPlugin.Name(c.Actor) : null; List<Vector3> pts;
            foreach (string s in new[] { "_L", "_R" })
            {
                Transform hand = J("cf_j_hand" + s), knuckle = J("cf_j_middle01" + s), index = J("cf_j_index01" + s), little = J("cf_j_little01" + s);
                Cap palm = c.Caps.Find(cap => cap.Group == 0 && cap.A == hand && cap.B == knuckle);
                if (palm != null && index != null && little != null)
                    FitBox(palm, skin.Of(new[] { "cf_j_hand" + s }, FingerNames, .3f), little.position - index.position, .025f, .03f, .012f, false, true, true);
                Transform thumb = J("cf_j_thumb01" + s), next = J("cf_j_thumb02" + s);
                List<Cap> halves = c.Caps.FindAll(cap => cap.Group == 0 && cap.A == thumb && cap.B == next);
                if (halves.Count == 2 && thumb != null && next != null)
                {
                    // One shape over the whole bone; the halves are two pieces of it.
                    Cap whole = new Cap { A = thumb, B = next };
                    FitBox(whole, skin.Of(new[] { "cf_j_thumb01" + s }, new[] { "thumb02" }, .3f), Vector3.up, 0f, 0f, .012f, false, false, false);
                    if (whole.Fitted) foreach (Cap h in halves)
                    {
                        h.FitA = Vector3.Lerp(whole.FitA, whole.FitB, h.U0); h.FitB = Vector3.Lerp(whole.FitA, whole.FitB, h.U1);
                        h.FitRA = Mathf.Lerp(whole.FitRA, whole.FitRB, h.U0); h.FitRB = Mathf.Lerp(whole.FitRA, whole.FitRB, h.U1); h.Fitted = true;
                    }
                }
                Transform heel = J("cf_j_foot" + s), toes = J("cf_j_toes" + s);
                Cap foot = c.Caps.Find(cap => cap.Group == 0 && cap.A == heel && cap.B == toes);
                if (foot != null) // wide across the sole: the leg above points away from it
                {
                    Transform knee = J("cf_j_leg01" + s); Vector3 down = knee != null ? heel.position - knee.position : Vector3.down;
                    FitBox(foot, skin.Of(new[] { "cf_j_foot" + s }, None, .3f), Vector3.Cross(down, toes.position - heel.position), .01f, .02f, .025f, true, true, true);
                }
                Transform blade = J("cf_j_shoulder" + s), arm = J("cf_j_arm00" + s);
                if (blade != null && arm != null && (arm.position - blade.position).magnitude > .03f)
                {
                    Cap shoulder = new Cap { A = blade, B = arm, Group = -5, U0 = .4f };
                    pts = Beside(skin.Of(new[] { "cf_j_shoulder" + s }, new[] { "arm00" }, .3f), shoulder, -.1f, 1.25f);
                    FitBox(shoulder, pts, c.Root.forward, .01f, .01f, .045f, false, false, true);
                    if (shoulder.Fitted) c.Caps.Add(shoulder);
                }
            }
            Transform neck = J("cf_j_neck"), head = J("cf_j_head");
            Cap throat = c.Caps.Find(cap => cap.Group == 0 && !cap.Slab && cap.A == neck && cap.B == head);
            if (throat != null) FitBox(throat, skin.Of(new[] { "cf_j_neck" }, None, .3f), c.Root.right, .003f, .003f, .045f, false, false, true);

            // Torso: a woman's breast skin belongs to her breasts, a man's chest is his chest.
            string[] trunk = { "cf_j_spine01", "cf_j_waist01" };
            List<string> not = new List<string> { "neck", "thigh0", "Vagina", "_ana", "kokan", "dan" }; if (!male) { not.Add("bust"); not.Add("nip"); }
            List<Vector3> withShoulders = null; not.Add("arm00"); withShoulders = skin.Of(trunk, not.ToArray(), .5f);
            not.Remove("arm00"); not.Add("shoulder"); List<Vector3> torso = skin.Of(trunk, not.ToArray(), .5f);
            string[] a = { "cf_j_spine01", "cf_j_spine02", "cf_j_spine03", "cf_j_waist01" }, b = { "cf_j_spine02", "cf_j_spine03", "cf_j_neck", "cf_j_waist02" };
            for (int i = 0; i < 4; ++i)
            {
                Transform ta = J(a[i]), tb = J(b[i]); if (ta == null || tb == null || (ta.position - tb.position).magnitude < .02f) continue;
                // Changed before it was one piece: the pair of capsules the change was made on stays.
                string old = a[i] + ">" + (i == 3 ? "cf_j_spine01" : b[i]) + "#slab";
                if (who != null && (SBCapsuleEdits.Find(who, old) != null || SBCapsuleEdits.Find(who, old + "#1") != null)) continue;
                Cap part = new Cap { A = ta, B = tb, Box = true, Group = -6 };
                if (i == 2) { pts = Beside(withShoulders, part, -.1f, 1.3f); part.U1 = .6f; }
                else pts = Beside(torso, part, -.1f, i == 3 ? 1.5f : 1.1f);
                FitBox(part, pts, c.Root.right, .06f, .06f, i == 3 ? .09f : .08f, false, i > 1, true);
                if (!part.Fitted) continue;
                c.Caps.RemoveAll(cap => cap.Slab && cap.A == ta); c.Caps.Add(part);
            }

            // Skull: the top of the head down to behind the mouth. The face and lips are the face mesh
            // (see MouthContact), so it stays clear of the back of the mouth.
            Cap skull = c.Caps.Find(cap => cap.Group == -3); SkinnedMeshRenderer face = FindSkin(c.Root, "cf_O_face");
            if (skull == null || face == null || c.Cavity == null || neck == null || head == null) return;
            SkinOf faceSkin = new SkinOf(face); if (!faceSkin.Ready) return;
            Vector3 centre = head.TransformPoint(skull.LocalA), cavity = c.Cavity.position; float back = (cavity - centre).magnitude;
            Shape h1 = new Shape { A = centre, B = centre + (head.position - neck.position).normalized * back * .7f };
            if (!FitBox(faceSkin.Of(new[] { "cf_J_FaceUp_ty" }, new[] { "Ear", "Eye", "Mayu", "megane" }, .3f), ref h1, cavity - centre, .02f, .02f, .07f, true, true, true)) return;
            for (int i = 0; i < 40 && Distance(cavity, h1) < back * .08f; ++i) h1.RA *= .98f;
            Keep(skull, h1, head.position, head.position);
        }
        static readonly string[] None = new string[0];

        // Skin of a mesh by its bones: the points moved by the bones under some joints and not under
        // others, where only those bones put them (so a neighbouring joint's bend does not matter).
        sealed class SkinOf
        {
            readonly Vector3[] v; readonly BoneWeight[] w; readonly Transform[] bones; readonly Matrix4x4[] map; readonly string[] path; readonly bool[] used;
            internal readonly bool Ready;
            internal SkinOf(SkinnedMeshRenderer r)
            {
                Mesh m = r.sharedMesh; if (m == null) return; v = m.vertices; w = m.boneWeights; bones = r.bones; Matrix4x4[] bind = m.bindposes; int[] t = m.triangles;
                if (w == null || bones == null || w.Length != v.Length) return;
                map = new Matrix4x4[bones.Length]; path = new string[bones.Length];
                for (int i = 0; i < bones.Length; ++i)
                {
                    path[i] = "/"; if (bones[i] == null || i >= bind.Length) continue;
                    map[i] = bones[i].localToWorldMatrix * bind[i]; System.Text.StringBuilder p = new System.Text.StringBuilder("/");
                    for (Transform b = bones[i]; b != null; b = b.parent) p.Append(b.name).Append('/');
                    path[i] = p.ToString();
                }
                used = new bool[v.Length]; foreach (int i in t) used[i] = true; Ready = true;
            }
            internal List<Vector3> Of(string[] under, string[] not, float least)
            {
                bool[] own = new bool[bones.Length]; List<Vector3> o = new List<Vector3>();
                for (int i = 0; i < own.Length; ++i)
                    own[i] = Array.Exists(under, delegate (string n) { return path[i].Contains("/" + n + "/"); }) && !Array.Exists(not, delegate (string n) { return path[i].Contains(n); });
                for (int i = 0; i < v.Length; ++i)
                {
                    if (!used[i]) continue; BoneWeight b = w[i]; Vector3 p = Vector3.zero; float sum = 0f;
                    if (b.weight0 > 0f && own[b.boneIndex0]) { p += map[b.boneIndex0].MultiplyPoint3x4(v[i]) * b.weight0; sum += b.weight0; }
                    if (b.weight1 > 0f && own[b.boneIndex1]) { p += map[b.boneIndex1].MultiplyPoint3x4(v[i]) * b.weight1; sum += b.weight1; }
                    if (b.weight2 > 0f && own[b.boneIndex2]) { p += map[b.boneIndex2].MultiplyPoint3x4(v[i]) * b.weight2; sum += b.weight2; }
                    if (b.weight3 > 0f && own[b.boneIndex3]) { p += map[b.boneIndex3].MultiplyPoint3x4(v[i]) * b.weight3; sum += b.weight3; }
                    if (sum >= least) o.Add(p / sum);
                }
                return o;
            }
        }
        // The points level with a capsule's stretch of bone, from lo to hi (0 its start, 1 its end).
        static List<Vector3> Beside(List<Vector3> pts, Cap cap, float lo, float hi)
        {
            Vector3 pa = cap.A.position, pb = cap.B.position, a = Vector3.Lerp(pa, pb, cap.U0), d = Vector3.Lerp(pa, pb, cap.U1) - a; float l2 = d.sqrMagnitude;
            return pts.FindAll(p => { float u = Vector3.Dot(p - a, d) / l2; return u >= lo && u <= hi; });
        }
        static void FitBox(Cap cap, List<Vector3> pts, Vector3 side, float wa, float wb, float r, bool freeA, bool freeB, bool wide)
        {
            Vector3 pa = cap.A.position, pb = cap.B.position, a = Vector3.Lerp(pa, pb, cap.U0), b = Vector3.Lerp(pa, pb, cap.U1);
            Shape s = new Shape { A = a, B = b }; if (FitBox(pts, ref s, side, wa, wb, r, freeA, freeB, wide)) Keep(cap, s, a, b);
        }
        static void Keep(Cap cap, Shape s, Vector3 a, Vector3 b)
        {
            cap.FitA = cap.A.InverseTransformVector(s.A - a); cap.FitB = cap.A.InverseTransformVector(s.B - b); cap.FitRA = s.RA; cap.FitRB = s.RB;
            bool flat = Mathf.Max(s.WA, s.WB) > .002f; // less is as good as round
            cap.FitSide = flat ? cap.A.InverseTransformVector(s.Side) : Vector3.zero; cap.FitWA = flat ? s.WA : 0f; cap.FitWB = flat ? s.WB : 0f;
            cap.Fitted = true; if (!(cap.Radius > 0f)) cap.Radius = Mathf.Max(s.RA, s.RB);
        }
        // Signed distance from the surface of a capsule, flat or not (as the solver sees it).
        static float Distance(Vector3 p, Shape s)
        {
            Vector3 a = s.A, b = s.B, ab = b - a, ap = p - a; float u;
            if (s.WA > 0f || s.WB > 0f)
            {
                float t = C2FastColliders.Lane(ab.x, ab.y, ab.z, ap.x, ap.y, ap.z, s.Side.x, s.Side.y, s.Side.z, Mathf.Max(5e-4f, s.WA), Mathf.Max(5e-4f, s.WB));
                a += s.Side * (t * s.WA); b += s.Side * (t * s.WB); ab = b - a; ap = p - a;
            }
            float r = C2FastColliders.Taper(ab.x, ab.y, ab.z, ap.x, ap.y, ap.z, s.RA, s.RB, out u);
            return (ap - ab * u).magnitude - r;
        }
        // The capsule, flat if wide is set, that best follows the points, starting from s.A-s.B, wide
        // along side: least squares (Gauss-Newton with damping) in which far-off points count little.
        // An end moves along the axis only if it is free. False: nothing sensible fits.
        static bool FitBox(List<Vector3> pts, ref Shape s, Vector3 side, float wa, float wb, float r, bool freeA, bool freeB, bool wide)
        {
            const int Most = 150; const float Near = .004f, Hold = .002f, Thin = .008f; // thinner edges (toes) slip between the points of the tissue
            Vector3 a = s.A, b = s.B, d = b - a; float len = d.magnitude; if (pts.Count < 16 || !(len > .01f)) return false; d /= len;
            side -= d * Vector3.Dot(side, d); if (side.sqrMagnitude < 1e-8f) side = Vector3.Cross(d, Mathf.Abs(d.y) < .9f ? Vector3.up : Vector3.right); side.Normalize(); Vector3 deep = Vector3.Cross(d, side);
            int n = Math.Min(Most, pts.Count); Vector3[] p = new Vector3[n]; for (int i = 0; i < n; ++i) p[i] = pts[(int)((long)i * (pts.Count - 1) / (n - 1))];
            // Sideways, deep and along at each end, turn (times 5 cm), half widths, thicknesses.
            float[] x0 = { 0, 0, 0, 0, 0, 0, 0, wa, wb, r, r }, x = (float[])x0.Clone(), y = new float[11];
            bool[] on = { true, true, freeA, true, true, freeB, wide, wide, wide, true, true }; int m = 0; int[] k = new int[11]; for (int i = 0; i < 11; ++i) if (on[i]) k[m++] = i;
            float[] e = new float[n], e2 = new float[n]; float[,] J = new float[n, 11]; double[,] H = new double[11, 12], M = new double[11, 12]; double mu = 1e-2;
            Func<float[], Shape> At = q =>
            {
                float turn = q[6] / .05f; Shape o = new Shape { A = a + side * q[0] + deep * q[1] + d * q[2], B = b + side * q[3] + deep * q[4] + d * q[5], WA = q[7], WB = q[8], RA = q[9], RB = q[10] };
                Vector3 axis = (o.B - o.A).normalized; o.Side = side * Mathf.Cos(turn) + deep * Mathf.Sin(turn); o.Side = (o.Side - axis * Vector3.Dot(o.Side, axis)).normalized; return o;
            };
            Func<float[], float[], double> Cost = (q, miss) =>
            {
                Shape o = At(q); double sum = 0;
                for (int i = 0; i < n; ++i) { float v = miss[i] = Distance(p[i], o), g = Math.Abs(v); sum += g < Near ? v * v : 2 * Near * g - Near * Near; }
                sum /= n; for (int i = 0; i < 11; ++i) sum += Hold * (q[i] - x0[i]) * (q[i] - x0[i]); return sum;
            };
            double cost = Cost(x, e);
            for (int pass = 0; pass < 40; ++pass)
            {
                for (int j = 0; j < m; ++j)
                {
                    Array.Copy(x, y, 11); y[k[j]] += 2e-4f; Shape o = At(y);
                    for (int i = 0; i < n; ++i) J[i, j] = (Distance(p[i], o) - e[i]) / 2e-4f;
                }
                Array.Clear(H, 0, H.Length);
                for (int i = 0; i < n; ++i)
                {
                    double g = Math.Abs(e[i]), w = (g < Near ? 1 : Near / g) / n;
                    for (int q = 0; q < m; ++q) { double jq = w * J[i, q]; H[q, m] -= jq * e[i]; for (int t = 0; t < m; ++t) H[q, t] += jq * J[i, t]; }
                }
                for (int q = 0; q < m; ++q) { H[q, q] += Hold; H[q, m] -= Hold * (x[k[q]] - x0[k[q]]); }
                bool better = false; float most = 0f;
                for (int go = 0; go < 6 && !better; ++go, mu *= 5)
                {
                    Array.Copy(H, M, H.Length); for (int q = 0; q < m; ++q) M[q, q] += mu;
                    if (!Solve(M, m)) return false;
                    Array.Copy(x, y, 11); for (int q = 0; q < m; ++q) y[k[q]] += (float)M[q, m];
                    y[7] = Mathf.Max(0f, y[7]); y[8] = Mathf.Max(0f, y[8]); y[9] = Mathf.Max(Thin, y[9]); y[10] = Mathf.Max(Thin, y[10]);
                    double now = Cost(y, e2); if (!(now < cost)) continue;
                    better = true; most = 0f; for (int q = 0; q < 11; ++q) most = Mathf.Max(most, Mathf.Abs(y[q] - x[q]));
                    cost = now; float[] swap = x; x = y; y = swap; swap = e; e = e2; e2 = swap; mu *= .06;
                }
                if (!better || most < 1e-4f) break;
                mu = Math.Max(mu, 1e-5);
            }
            Shape f = At(x); double off = 0; for (int i = 0; i < n; ++i) off += Math.Abs(e[i]); off /= n;
            // Anything odd (a body this does not suit): the simple shape stays.
            if (!Finite(f.A) || !Finite(f.B) || !Finite(f.Side) || off > .03 || f.RA > r * 3f || f.RB > r * 3f || f.WA > .3f || f.WB > .3f || (f.A - a).magnitude > .12f || (f.B - b).magnitude > .12f) return false;
            s = f; return true;
        }

        // The last bone of a finger: the joint at its end is near the tip of the skin, so a round end
        // there would stick out by its thickness. Its middle goes that much back from the tip.
        static bool FitTip(List<Vector3> skin, Vector3 a, Vector3 b, float radius, out Vector3 offA, out Vector3 offB, out float ra, out float rb)
        {
            offA = offB = Vector3.zero; ra = rb = radius;
            Vector3 d = (b - a).normalized; float tip = 0f; foreach (Vector3 p in skin) tip = Mathf.Max(tip, Vector3.Dot(p - a, d));
            Vector3 end = a + d * (tip - radius), off = Vector3.zero;
            for (int i = 0; i < 4; ++i)
            {
                if (tip - rb < .004f || !FitLimb(skin, a, end, radius, true, out offA, out off, out ra, out rb)) return false;
                offB = end + off - b; end = a + d * (tip - Mathf.Max(rb, FingerLeast));
            }
            offB = end + off - b; return true;
        }

        // The tapered tube round a-b that best follows the skin: its middle at each end (off the
        // axis) and its thickness there. Least squares over the skin beside a-b, evened out along
        // the axis; skin that does not belong to the tube (a fold, a buttock) counts little.
        static bool FitLimb(List<Vector3> skin, Vector3 a, Vector3 b, float radius, bool finger, out Vector3 offA, out Vector3 offB, out float ra, out float rb)
        {
            const int Bins = 8; const float Near = .004f, Hold = .004f;
            offA = offB = Vector3.zero; ra = rb = radius;
            Vector3 d = b - a; float len = d.magnitude; if (!(len > (finger ? .004f : .02f))) return false; d /= len;
            Vector3 h = Vector3.Cross(d, Mathf.Abs(d.z) < .9f ? Vector3.forward : Vector3.up).normalized, k = Vector3.Cross(d, h);
            List<Vector3> pts = new List<Vector3>(); int[] bins = new int[Bins]; double mx = 0, my = 0;
            foreach (Vector3 s in skin)
            {
                Vector3 p = s - a; float u = Vector3.Dot(p, d) / len; if (u < -.02f || u > 1.02f) continue;
                Vector3 q = new Vector3(Vector3.Dot(p, h), Vector3.Dot(p, k), u); pts.Add(q); mx += q.x; my += q.y;
                bins[Mathf.Clamp((int)(u * Bins), 0, Bins - 1)]++;
            }
            int filled = 0; foreach (int n in bins) if (n >= 3) ++filled;
            if (pts.Count < 24 || filled < (finger ? 3 : Bins / 2)) return false;
            mx /= pts.Count; my /= pts.Count;
            double[] x = { mx, mx, my, my, radius, radius }, x0 = (double[])x.Clone(), J = new double[6]; double[,] M = new double[6, 7];
            for (int pass = 0; pass < 40; ++pass)
            {
                Array.Clear(M, 0, M.Length); double total = 0;
                foreach (Vector3 q in pts)
                {
                    double u = q.z, v = 1 - u, dx = q.x - x[0] * v - x[1] * u, dy = q.y - x[2] * v - x[3] * u, dist = Math.Max(1e-6, Math.Sqrt(dx * dx + dy * dy));
                    double miss = dist - x[4] * v - x[5] * u, w = 1.0 / bins[Mathf.Clamp((int)(q.z * Bins), 0, Bins - 1)]; if (Math.Abs(miss) > Near) w *= Near / Math.Abs(miss);
                    dx /= dist; dy /= dist; J[0] = dx * v; J[1] = dx * u; J[2] = dy * v; J[3] = dy * u; J[4] = v; J[5] = u; total += w;
                    for (int r = 0; r < 6; ++r) { M[r, 6] += w * J[r] * miss; for (int s = 0; s < 6; ++s) M[r, s] += w * J[r] * J[s]; }
                }
                for (int r = 0; r < 6; ++r) { M[r, r] += Hold * total; M[r, 6] -= Hold * total * (x[r] - x0[r]); }
                if (!Solve(M, 6)) return false;
                double most = 0; for (int r = 0; r < 6; ++r) { x[r] += M[r, 6]; most = Math.Max(most, Math.Abs(M[r, 6])); }
                if (most < 1e-5) break;
            }
            ra = (float)x[4]; rb = (float)x[5]; offA = h * (float)x[0] + k * (float)x[2]; offB = h * (float)x[1] + k * (float)x[3];
            // Anything odd (a body this does not suit): the simple shape stays.
            return Finite(offA) && Finite(offB) && ra > radius * .3f && rb > radius * .3f && ra < radius * 2.2f && rb < radius * 2.2f && offA.magnitude < ra && offB.magnitude < rb;
        }
        // Gauss-Jordan with row choice; the answer ends in the last column.
        static bool Solve(double[,] A, int n)
        {
            for (int c = 0; c < n; ++c)
            {
                int p = c; for (int r = c + 1; r < n; ++r) if (Math.Abs(A[r, c]) > Math.Abs(A[p, c])) p = r;
                if (!(Math.Abs(A[p, c]) > 1e-14)) return false;
                if (p != c) for (int k = 0; k <= n; ++k) { double t = A[c, k]; A[c, k] = A[p, k]; A[p, k] = t; }
                for (int r = 0; r < n; ++r) { if (r == c) continue; double f = A[r, c] / A[c, c]; for (int k = c; k <= n; ++k) A[r, k] -= f * A[c, k]; }
            }
            for (int r = 0; r < n; ++r) A[r, n] /= A[r, r];
            return true;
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

    }
}
