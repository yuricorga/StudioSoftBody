using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace StudioSoftBody
{
    // The butt and upper thigh, one soft piece per side round a core at the bone. Unlike the breast
    // volume, its points hang on the bones (blended skin weights, also inside): that is what keeps the
    // cells whole when the hip bends. Made in the bind space of the game's female body. The genital
    // area is not part of it.
    internal sealed class C2LowerVolume
    {
        internal const string Resource = "StudioSoftBody.lower-body-volume.bin"; internal const int Influences = 6;
        internal int NodeCount; internal string[] Bones;
        internal float[] Rest; internal int[] Faces; internal bool[] Pinned; // Faces: the skin side, over all points
        byte[] nodeBone; ushort[] nodeWeight; int[][] tets, pins; int[] offset, count;
        static C2LowerVolume loaded; static readonly object gate = new object();

        internal static C2LowerVolume Get()
        { lock (gate) { if (loaded == null) loaded = Load(C2NativeRuntime.ReadResource(Resource, 4 << 20)); return loaded; } }
        static C2LowerVolume Load(byte[] data)
        {
            using (BinaryReader r = new BinaryReader(new MemoryStream(data)))
            {
                if (Encoding.ASCII.GetString(r.ReadBytes(8)) != "SBLOW001") throw new IOException("Not a lower body volume");
                C2LowerVolume v = new C2LowerVolume { NodeCount = r.ReadInt32() }; int n = v.NodeCount, faces = r.ReadInt32(); v.Bones = new string[r.ReadInt32()];
                for (int i = 0; i < v.Bones.Length; ++i) v.Bones[i] = Encoding.ASCII.GetString(r.ReadBytes(r.ReadByte()));
                v.tets = new int[2][]; v.pins = new int[2][]; v.offset = new int[2]; v.count = new int[2]; v.Pinned = new bool[n];
                for (int s = 0; s < 2; ++s)
                {
                    v.offset[s] = r.ReadInt32(); v.count[s] = r.ReadInt32(); v.tets[s] = new int[r.ReadInt32() * 4]; v.pins[s] = new int[r.ReadInt32()];
                    for (int i = 0; i < v.tets[s].Length; ++i) v.tets[s][i] = r.ReadUInt16();
                    for (int i = 0; i < v.pins[s].Length; ++i) v.Pinned[v.offset[s] + (v.pins[s][i] = r.ReadUInt16())] = true;
                }
                v.Rest = new float[n * 3]; for (int i = 0; i < v.Rest.Length; ++i) v.Rest[i] = r.ReadSingle();
                v.Faces = new int[faces * 3]; for (int i = 0; i < v.Faces.Length; ++i) v.Faces[i] = r.ReadUInt16();
                v.nodeBone = r.ReadBytes(n * Influences); v.nodeWeight = new ushort[n * Influences]; for (int i = 0; i < v.nodeWeight.Length; ++i) v.nodeWeight[i] = r.ReadUInt16();
                return v;
            }
        }

        // For Inspection: the skin side and the held points of what is switched on. Both are soft around the fold between them.
        readonly int[][] partFaces = new int[4][], partPins = new int[4][];
        internal void Parts(bool butt, bool thighs, out int[] faces, out int[] held)
        {
            int k = (butt ? 1 : 0) + (thighs ? 2 : 0);
            lock (gate)
            {
                if (partFaces[k] == null)
                {
                    bool[] of = new bool[NodeCount]; for (int i = 0; i < of.Length; ++i) { float share = C2LowerJiggle.ButtShare(Rest[i * 3 + 1]); of[i] = butt && share > 0f || thighs && share < 1f; }
                    List<int> f = new List<int>(), p = new List<int>(); for (int t = 0; t < Faces.Length; t += 3) if (of[Faces[t]] && of[Faces[t + 1]] && of[Faces[t + 2]]) { f.Add(Faces[t]); f.Add(Faces[t + 1]); f.Add(Faces[t + 2]); }
                    for (int i = 0; i < of.Length; ++i) if (of[i] && Pinned[i]) p.Add(i); partPins[k] = p.ToArray(); partFaces[k] = f.ToArray();
                }
                faces = partFaces[k]; held = partPins[k];
            }
        }

        internal void EachEdge(Action<int, int> edge)
        {
            for (int s = 0; s < 2; ++s) for (int t = 0; t < tets[s].Length; t += 4)
                for (int a = 0; a < 3; ++a) for (int b = a + 1; b < 4; ++b) edge(offset[s] + tets[s][t + a], offset[s] + tets[s][t + b]);
        }

        // material: a breast region, whose tissue this shares.
        internal C2PreparedNativeBank.SolverRegion[] Regions(C2PreparedNativeBank.SolverRegion material)
        {
            C2PreparedNativeBank.SolverRegion[] made = new C2PreparedNativeBank.SolverRegion[2];
            for (int s = 0; s < 2; ++s)
            {
                float[] rest = new float[count[s] * 3]; Array.Copy(Rest, offset[s] * 3, rest, 0, rest.Length);
                made[s] = new C2PreparedNativeBank.SolverRegion { Offset = offset[s], NodeCount = count[s],
                    Density = material.Density, Mu = material.Mu, Lambda = material.Lambda, Rest = rest, Tets = tets[s], Pins = pins[s] };
            }
            return made;
        }

        // The points on one body's bones.
        internal sealed class Rig
        {
            readonly int[] bone; readonly float[] weight, rest;
            internal Rig(int[] b, float[] w, float[] r) { bone = b; weight = w; rest = r; }
            // m: 12 numbers per bone of the body mesh (rows of bind space -> world).
            internal bool Pose(float[] m, float[] to)
            {
                for (int i = 0, n = rest.Length / 3; i < n; ++i)
                {
                    float a = 0, b = 0, c = 0, d = 0, e = 0, f = 0, g = 0, h = 0, k = 0, l = 0, o = 0, p = 0;
                    for (int j = i * Influences; j < (i + 1) * Influences; ++j)
                    {
                        float w = weight[j]; if (w == 0f) continue; int q = bone[j] * 12; if (q + 12 > m.Length) return false;
                        a += w * m[q]; b += w * m[q + 1]; c += w * m[q + 2]; d += w * m[q + 3]; e += w * m[q + 4]; f += w * m[q + 5];
                        g += w * m[q + 6]; h += w * m[q + 7]; k += w * m[q + 8]; l += w * m[q + 9]; o += w * m[q + 10]; p += w * m[q + 11];
                    }
                    int at = i * 3; float x = rest[at], y = rest[at + 1], z = rest[at + 2];
                    float X = a * x + b * y + c * z + d, Y = e * x + f * y + g * z + h, Z = k * x + l * y + o * z + p, sum = X + Y + Z;
                    if (float.IsNaN(sum) || float.IsInfinity(sum)) return false;
                    to[at] = X; to[at + 1] = Y; to[at + 2] = Z;
                }
                return true;
            }
        }
        // Null with why: a body without the bones the points need.
        internal Rig Fit(string[] names, out string why)
        {
            why = null; if (names == null) { why = "the body's bones are unknown"; return null; }
            int[] map = new int[Bones.Length]; for (int i = 0; i < map.Length; ++i) map[i] = Array.IndexOf(names, Bones[i]);
            int[] bone = new int[NodeCount * Influences]; float[] weight = new float[bone.Length];
            for (int i = 0; i < NodeCount; ++i)
            {
                float sum = 0; string missing = null;
                for (int j = i * Influences; j < (i + 1) * Influences; ++j)
                {
                    if (nodeWeight[j] == 0) continue;
                    if (map[nodeBone[j]] < 0) { missing = Bones[nodeBone[j]]; continue; }
                    bone[j] = map[nodeBone[j]]; sum += weight[j] = nodeWeight[j] / 65535f;
                }
                if (sum < .6f) { why = "the body has no bone " + missing; return null; }
                for (int j = i * Influences; j < (i + 1) * Influences; ++j) weight[j] /= sum;
            }
            return new Rig(bone, weight, Rest);
        }

        // The skin rows the volume carries, and where each lies on it (bind space): three corners and their
        // shares, how much of the movement the row takes, and the point standing in for it.
        internal sealed class Skin { internal int[] Rows, Corner, Node; internal float[] Share, Take; internal bool[] Filled; } // Filled: see Closed
        const float Near = .008f, Far = .03f, Cell = .03f;
        // points: xyz per row; kept: 0..1 per row, how much it may take part.
        // triangles: when given, the gaps in the carried skin are closed.
        internal Skin Carry(float[] points, float[] kept, int[] triangles = null)
        {
            Skin s = Tie(points, kept, null, null); if (triangles == null) return s;
            bool[] low = null; if (Below > 0f) { low = new bool[points.Length / 3]; for (int i = 0; i < low.Length; ++i) low[i] = points[i * 3 + 1] < Below; }
            return Tie(points, kept, Gaps(points, triangles, s.Rows), low);
        }
        // Where the volume ends in a ragged edge of fixed points, a few skin points inside the carried skin lie nearest to
        // such a point and were left out: they stood still while all the skin round them moved. These are the small pieces
        // of left out skin that have carried skin on every side. Null: none.
        // Over the knee (Below, metres in the bind pose) that edge is so ragged that all of these points are taken, at rest with the
        // fixed point they lie on: the dent then ends in the skin below instead of at a tooth of the edge.
        internal static float Below = .75f; const int GapMost = 24;
        static bool[] Gaps(float[] points, int[] triangles, int[] carried)
        {
            int n = points.Length / 3; int[] place = new int[n], up = new int[n], size = new int[n]; bool[] held = new bool[n]; Dictionary<string, int> at = new Dictionary<string, int>();
            for (int i = 0; i < n; ++i)
            {   // rows at one place are one point of the skin
                string k = Math.Round(points[i * 3], 5) + " " + Math.Round(points[i * 3 + 1], 5) + " " + Math.Round(points[i * 3 + 2], 5); int f; if (!at.TryGetValue(k, out f)) at.Add(k, f = i); place[i] = f; up[i] = i;
            }
            foreach (int r in carried) held[place[r]] = true;
            for (int t = 0; t + 2 < triangles.Length; t += 3) for (int j = 0; j < 3; ++j)
            {
                int a = place[triangles[t + j]], b = place[triangles[t + (j + 1) % 3]]; if (held[a] || held[b]) continue;
                a = Root(up, a); b = Root(up, b); if (a != b) up[a] = b;
            }
            for (int i = 0; i < n; ++i) if (place[i] == i && !held[i]) ++size[Root(up, i)];
            bool[] gap = new bool[n], soft = new bool[n]; bool any = false;
            for (int t = 0; t + 2 < triangles.Length; t += 3)
            {   // a loose piece beside no carried skin is no gap in it
                bool next = held[place[triangles[t]]] || held[place[triangles[t + 1]]] || held[place[triangles[t + 2]]]; if (!next) continue;
                for (int j = 0; j < 3; ++j) if (!held[place[triangles[t + j]]]) soft[Root(up, place[triangles[t + j]])] = true;
            }
            for (int i = 0; i < n; ++i) { int p = place[i]; if (held[p]) continue; p = Root(up, p); if (soft[p] && size[p] <= GapMost) any = gap[i] = true; }
            return any ? gap : null;
        }
        static int Root(int[] up, int i) { while (up[i] != i) i = up[i] = up[up[i]]; return i; }
        Skin Tie(float[] points, float[] kept, bool[] gap, bool[] low)
        {
            Dictionary<long, List<int>> grid = new Dictionary<long, List<int>>(); int[] lo = new int[3], hi = new int[3];
            for (int f = 0; f < Faces.Length / 3; ++f)
            {
                for (int c = 0; c < 3; ++c)
                {
                    float a = Rest[Faces[f * 3] * 3 + c], b = Rest[Faces[f * 3 + 1] * 3 + c], d = Rest[Faces[f * 3 + 2] * 3 + c];
                    lo[c] = (int)Math.Floor((Math.Min(a, Math.Min(b, d)) - Far) / Cell); hi[c] = (int)Math.Floor((Math.Max(a, Math.Max(b, d)) + Far) / Cell);
                }
                for (int x = lo[0]; x <= hi[0]; ++x) for (int y = lo[1]; y <= hi[1]; ++y) for (int z = lo[2]; z <= hi[2]; ++z)
                { long k = Key(x, y, z); List<int> l; if (!grid.TryGetValue(k, out l)) grid.Add(k, l = new List<int>()); l.Add(f); }
            }
            List<int> rows = new List<int>(), corner = new List<int>(), node = new List<int>(); List<float> share = new List<float>(), take = new List<float>(); List<bool> filled = new List<bool>();
            for (int r = 0; r < points.Length / 3; ++r)
            {
                if (kept[r] <= 0f) continue;
                float x = points[r * 3], y = points[r * 3 + 1], z = points[r * 3 + 2]; List<int> near;
                if (!grid.TryGetValue(Key((int)Math.Floor(x / Cell), (int)Math.Floor(y / Cell), (int)Math.Floor(z / Cell)), out near)) continue;
                float best = Far * Far, u = 0, v = 0; int at = -1;
                foreach (int f in near)
                {
                    float px, py, pz; C2FastSoftSolver.ClosestOnFace(Rest, Faces, f, x, y, z, out px, out py, out pz);
                    float d2 = (px - x) * (px - x) + (py - y) * (py - y) + (pz - z) * (pz - z); if (d2 >= best) continue;
                    best = d2; at = f; Shares(f, px, py, pz, out u, out v);
                }
                if (at < 0) continue;
                float w = 1f - u - v; int a0 = Faces[at * 3], a1 = Faces[at * 3 + 1], a2 = Faces[at * 3 + 2];
                float s0 = Pinned[a0] ? 0f : w, s1 = Pinned[a1] ? 0f : u, s2 = Pinned[a2] ? 0f : v; bool still = s0 + s1 + s2 < 1e-4f; bool hole = still && gap != null && gap[r]; if (still && !hole && (low == null || !low[r])) continue;
                if (still) { if (hole) w = u = v = 0f; s0 = Pinned[a0] ? 0f : 1f; s1 = Pinned[a1] ? 0f : 1f; s2 = Pinned[a2] ? 0f : 1f; if (s0 + s1 + s2 == 0f) { if (hole) continue; s0 = 1f; } } // a gap has no share of its own: it goes with the skin round it
                float away = ((float)Math.Sqrt(best) - Near) / (Far - Near); away = Math.Max(0f, Math.Min(1f, away));
                float part = kept[r] * (1f - away * away * (3f - 2f * away)); if (part < 1e-3f) continue;
                rows.Add(r); corner.Add(a0); corner.Add(a1); corner.Add(a2); share.Add(w); share.Add(u); share.Add(v); take.Add(part); filled.Add(still);
                node.Add(s0 >= s1 && s0 >= s2 ? a0 : s1 >= s2 ? a1 : a2);
            }
            return new Skin { Rows = rows.ToArray(), Corner = corner.ToArray(), Node = node.ToArray(), Share = share.ToArray(), Take = take.ToArray(), Filled = filled.ToArray() };
        }
        static long Key(int x, int y, int z) { return ((long)(x & 0x1FFFFF) << 42) | ((long)(y & 0x1FFFFF) << 21) | (long)(z & 0x1FFFFF); }
        void Shares(int f, float px, float py, float pz, out float u, out float v)
        {
            int a = Faces[f * 3] * 3, b = Faces[f * 3 + 1] * 3, c = Faces[f * 3 + 2] * 3; float[] p = Rest;
            float ex = p[b] - p[a], ey = p[b + 1] - p[a + 1], ez = p[b + 2] - p[a + 2], gx = p[c] - p[a], gy = p[c + 1] - p[a + 1], gz = p[c + 2] - p[a + 2];
            float dx = px - p[a], dy = py - p[a + 1], dz = pz - p[a + 2];
            float A = ex * ex + ey * ey + ez * ez, B = ex * gx + ey * gy + ez * gz, C = gx * gx + gy * gy + gz * gz, D = dx * ex + dy * ey + dz * ez, E = dx * gx + dy * gy + dz * gz, q = A * C - B * B;
            u = q > 1e-20f ? (C * D - B * E) / q : 0f; v = q > 1e-20f ? (A * E - B * D) / q : 0f;
            u = Math.Max(0f, Math.Min(1f, u)); v = Math.Max(0f, Math.Min(1f - u, v));
        }

        // Skin on the bones of the genital area keeps its own shape: per body row, 1 takes part, 0 does not.
        internal static float[] Kept(C2DeformationDefinition body)
        {
            int n = body.BindVertices.Length / 3; float[] kept = new float[n]; string[] names = body.BoneNames ?? new string[0]; bool[] left = new bool[names.Length];
            for (int b = 0; b < left.Length; ++b) { string s = (names[b] ?? "").ToLowerInvariant(); left[b] = s.Contains("kokan") || s.Contains("ana") || s.Contains("vagina") || s.Contains("dan"); }
            for (int i = 0; i < n; ++i)
            {
                float w = 0; for (int j = i * 4; j < i * 4 + 4; ++j) if (body.BoneWeights[j] > 0 && body.BoneIndices[j] < left.Length && left[body.BoneIndices[j]]) w += body.BoneWeights[j];
                float t = Math.Max(0f, Math.Min(1f, (w - .02f) / .18f)); kept[i] = 1f - t * t * (3f - 2f * t);
            }
            return kept;
        }
    }
}
