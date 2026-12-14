using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace StudioSoftBody
{
    // Detailed fingers: every finger segment (thumb to little finger, three bones each) as a
    // solid made of the finger's own mesh triangles. The triangles are read once from the posed
    // body (BakeMesh, so any rig or bind pose works) and kept in the frame of their finger bone,
    // which moves them rigidly every frame; open ends (knuckles, finger base) are capped. Each
    // segment becomes a fine distance grid (about 1 mm cells) on a worker thread.
    // The breast skin that is drawn is fitted to these solids (C2FastSoftBackend.ProjectFingers).
    // The tissue underneath (nodes 12 mm or more apart) still meets the plain finger capsules,
    // which keep press, hold, grab and pinch as they were.
    internal sealed class C2FingerMesh
    {
        internal sealed class Segment
        {
            internal Transform Joint;
            internal int Finger;                 // side * 5 + finger (thumb 0 .. little 4)
            internal float[] Local;              // xyz in the joint's frame (rotation and position, no scale)
            internal int[] Triangles;            // the finger's own triangles, then the caps
            internal int[] Edges;                // unique edges of the finger's own triangles (inspection)
            internal Vector3 Centre; internal float Reach;   // local bounding sphere
            internal volatile C2FastSdf Sdf;
            internal volatile bool Failed;
        }

        internal const float SdfPad = .006f, SdfCell = .0012f;
        internal SkinnedMeshRenderer Body;
        internal Mesh Source;
        internal Vector3 Scale;
        internal readonly List<Segment> Segments = new List<Segment>();

        internal bool Valid(SkinnedMeshRenderer body, Transform root)
        {
            if (!ReferenceEquals(Body, body) || body == null || !ReferenceEquals(Source, body.sharedMesh) || root == null) return false;
            Vector3 s = root.lossyScale;
            return Mathf.Abs(s.x - Scale.x) <= .02f * Mathf.Abs(Scale.x) + 1e-4f && Mathf.Abs(s.y - Scale.y) <= .02f * Mathf.Abs(Scale.y) + 1e-4f;
        }

        internal int Ready { get { int n = 0; foreach (Segment s in Segments) if (s.Sdf != null) n++; return n; } }
        internal int Failures { get { int n = 0; foreach (Segment s in Segments) if (s.Failed) n++; return n; } }

        internal static C2FingerMesh Build(SkinnedMeshRenderer body, Transform root, out string why)
        {
            why = null;
            Mesh mesh = body != null ? body.sharedMesh : null; Transform[] bones = body != null ? body.bones : null;
            if (mesh == null || bones == null) { why = "no mesh or bones"; return null; }
            BoneWeight[] w = mesh.boneWeights; int[] tris = mesh.triangles; int vc = mesh.vertexCount;
            if (w == null || w.Length != vc || tris == null || tris.Length < 3) { why = "mesh not readable (weights " + (w == null ? -1 : w.Length) + ", vertices " + vc + ")"; return null; }
            // Finger bones: finger (side * 5 + finger) and segment (0 .. 2) of every bone slot.
            int[] finger = new int[bones.Length], seg = new int[bones.Length];
            for (int i = 0; i < bones.Length; ++i)
            {
                string n = bones[i] != null ? bones[i].name : null;
                finger[i] = C2BoneCapsules.FingerOf(n); seg[i] = -1;
                if (finger[i] < 0) continue;
                int at = 5 + C2BoneCapsules.FingerNames[finger[i] % 5].Length + 1;
                int digit = at < n.Length ? n[at] - '0' : 0;
                if (digit < 1 || digit > 4) { finger[i] = -1; continue; }
                seg[i] = Math.Min(digit, 3) - 1;
            }
            // Each vertex goes to the finger segment with most of its weight (fingers at least half).
            int[] slot = new int[vc]; int fingerVertices = 0;
            for (int i = 0; i < vc; ++i)
            {
                BoneWeight bw = w[i]; float share = 0, top = 0; int dom = -1;
                Take(finger, bw.boneIndex0, bw.weight0, ref share, ref top, ref dom); Take(finger, bw.boneIndex1, bw.weight1, ref share, ref top, ref dom);
                Take(finger, bw.boneIndex2, bw.weight2, ref share, ref top, ref dom); Take(finger, bw.boneIndex3, bw.weight3, ref share, ref top, ref dom);
                slot[i] = share >= .5f && dom >= 0 ? finger[dom] * 3 + seg[dom] : -1;
                if (slot[i] >= 0) fingerVertices++;
            }
            if (fingerVertices == 0) { why = "no finger vertices"; return null; }
            var lists = new List<int>[30];
            for (int t = 0; t + 2 < tris.Length; t += 3)
            {
                int a = tris[t], b = tris[t + 1], c = tris[t + 2];
                if (a < 0 || b < 0 || c < 0 || a >= vc || b >= vc || c >= vc) continue;
                int sa = slot[a], sb = slot[b], sc = slot[c];
                if (sa < 0 || sb < 0 || sc < 0) continue;
                // A triangle across a knuckle belongs to both segments: the solids overlap there.
                Add(lists, sa, a, b, c); if (sb != sa) Add(lists, sb, a, b, c); if (sc != sa && sc != sb) Add(lists, sc, a, b, c);
            }
            Mesh baked = new Mesh(); Vector3[] posed;
            try { body.BakeMesh(baked); posed = baked.vertices; }
            finally { UnityEngine.Object.Destroy(baked); }
            if (posed == null || posed.Length != vc) { why = "posed mesh differs (" + (posed == null ? -1 : posed.Length) + " of " + vc + " vertices)"; return null; }
            // Unity 5.6 BakeMesh already carries the renderer's scale: position and rotation only.
            Matrix4x4 toWorld = Matrix4x4.TRS(body.transform.position, body.transform.rotation, Vector3.one);
            var named = new Dictionary<string, Transform>();
            foreach (Transform t in root.GetComponentsInChildren<Transform>(true)) if (!named.ContainsKey(t.name)) named[t.name] = t;
            var built = new C2FingerMesh { Body = body, Source = mesh, Scale = root.lossyScale };
            var map = new Dictionary<int, int>();
            for (int k = 0; k < 30; ++k)
            {
                List<int> list = lists[k]; if (list == null || list.Count < 3 * 8) continue;
                int f = k / 3, s = k % 3; Transform joint;
                if (!named.TryGetValue("cf_j_" + C2BoneCapsules.FingerNames[f % 5] + "0" + (s + 1) + (f < 5 ? "_L" : "_R"), out joint) || joint == null) continue;
                Quaternion inv = Quaternion.Inverse(joint.rotation); Vector3 origin = joint.position;
                map.Clear(); var local = new List<float>(); var own = new int[list.Count];
                for (int q = 0; q < list.Count; ++q)
                {
                    int i = list[q], at;
                    if (!map.TryGetValue(i, out at))
                    {
                        at = local.Count / 3; map[i] = at;
                        Vector3 p = inv * (toWorld.MultiplyPoint3x4(posed[i]) - origin);
                        local.Add(p.x); local.Add(p.y); local.Add(p.z);
                    }
                    own[q] = at;
                }
                var segment = new Segment { Joint = joint, Finger = f, Edges = UniqueEdges(own) };
                segment.Triangles = Capped(own, local);
                segment.Local = local.ToArray();
                Vector3 lo = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue), hi = -lo;
                for (int i = 0; i + 2 < segment.Local.Length; i += 3) { Vector3 p = new Vector3(segment.Local[i], segment.Local[i + 1], segment.Local[i + 2]); lo = Vector3.Min(lo, p); hi = Vector3.Max(hi, p); }
                segment.Centre = (lo + hi) * .5f; segment.Reach = (hi - lo).magnitude * .5f + SdfPad;
                built.Segments.Add(segment);
                Segment job = segment;
                ThreadPool.QueueUserWorkItem(delegate
                {
                    try { job.Sdf = C2FastSdf.Build(job.Local, job.Triangles, SdfPad, SdfCell, false); }
                    catch (Exception) { }
                    if (job.Sdf == null) job.Failed = true;
                });
            }
            if (built.Segments.Count == 0) { why = "no finger segments (" + fingerVertices + " finger vertices, joints not found)"; return null; }
            return built;
        }

        static void Add(List<int>[] lists, int k, int a, int b, int c)
        { if (lists[k] == null) lists[k] = new List<int>(); lists[k].Add(a); lists[k].Add(b); lists[k].Add(c); }
        static void Take(int[] finger, int bone, float weight, ref float share, ref float top, ref int dom)
        {
            if (weight <= 0 || bone < 0 || bone >= finger.Length || finger[bone] < 0) return;
            share += weight; if (weight > top) { top = weight; dom = bone; }
        }

        static int[] UniqueEdges(int[] t)
        {
            var seen = new HashSet<long>(); var e = new List<int>();
            for (int i = 0; i + 2 < t.Length; i += 3)
                for (int j = 0; j < 3; ++j)
                {
                    int a = t[i + j], b = t[i + (j + 1) % 3]; long key = a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
                    if (seen.Add(key)) { e.Add(a); e.Add(b); }
                }
            return e.ToArray();
        }

        // Closes every open rim (edges used by one triangle) with a fan to the rim's middle, so
        // the segment is a solid: inside and outside are told apart by the winding number.
        static int[] Capped(int[] t, List<float> v)
        {
            var count = new Dictionary<long, int>(); var dir = new Dictionary<long, int[]>();
            for (int i = 0; i + 2 < t.Length; i += 3)
                for (int j = 0; j < 3; ++j)
                {
                    int a = t[i + j], b = t[i + (j + 1) % 3]; long key = a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
                    int n; count.TryGetValue(key, out n); count[key] = n + 1; dir[key] = new[] { a, b };
                }
            int vc = v.Count / 3; int[] parent = new int[vc]; for (int i = 0; i < vc; ++i) parent[i] = i;
            var rim = new List<int[]>();
            foreach (KeyValuePair<long, int> kv in count)
                if (kv.Value == 1) { int[] e = dir[kv.Key]; rim.Add(e); Union(parent, e[0], e[1]); }
            var result = new List<int>(t);
            if (rim.Count == 0) return result.ToArray();
            var middle = new Dictionary<int, int>(); var sum = new Dictionary<int, Vector4>();
            foreach (int[] e in rim)
                foreach (int p in e)
                {
                    int r = Find(parent, p); Vector4 s; sum.TryGetValue(r, out s);
                    sum[r] = s + new Vector4(v[p * 3], v[p * 3 + 1], v[p * 3 + 2], 1f);
                }
            foreach (KeyValuePair<int, Vector4> kv in sum)
            {
                middle[kv.Key] = v.Count / 3; float n = Mathf.Max(1f, kv.Value.w);
                v.Add(kv.Value.x / n); v.Add(kv.Value.y / n); v.Add(kv.Value.z / n);
            }
            // The rim edge runs a -> b in its triangle: the cap runs b -> a, keeping the winding.
            foreach (int[] e in rim) { result.Add(e[1]); result.Add(e[0]); result.Add(middle[Find(parent, e[0])]); }
            return result.ToArray();
        }
        static int Find(int[] p, int i) { while (p[i] != i) { p[i] = p[p[i]]; i = p[i]; } return i; }
        static void Union(int[] p, int a, int b) { a = Find(p, a); b = Find(p, b); if (a != b) p[a] = b; }

        // World pose (row-major rotation, then translation) of a segment this frame.
        internal static void Pose(Segment s, float[] into, int at)
        {
            Quaternion q = s.Joint.rotation; Vector3 t = s.Joint.position;
            Matrix4x4 r = Matrix4x4.TRS(Vector3.zero, q, Vector3.one);
            into[at] = r.m00; into[at + 1] = r.m01; into[at + 2] = r.m02;
            into[at + 3] = r.m10; into[at + 4] = r.m11; into[at + 5] = r.m12;
            into[at + 6] = r.m20; into[at + 7] = r.m21; into[at + 8] = r.m22;
            into[at + 9] = t.x; into[at + 10] = t.y; into[at + 11] = t.z;
        }
    }
}
