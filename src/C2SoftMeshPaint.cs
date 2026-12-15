using System.Collections.Generic;
using UnityEngine;

namespace StudioSoftBody
{
    // The breast skin as it is drawn now, for the paint brush: its own rows in compact numbering.
    internal sealed class C2PaintSurface
    {
        internal long Instance; internal C2PaintMap Map; internal SkinnedMeshRenderer Skin;
        internal Matrix4x4[] Bind; internal Transform[] Bones; internal BoneWeight[] Weights;
        internal int[] Rows, Triangles;
        internal int[] Nodes; internal float[] Shares;     // three paint points and their shares per row
        internal float[] Edge;                              // 0 on the rim of the breast skin, 1 two triangles in
        internal Vector3[] Local, Normals, World, Native;   // before skinning; in the world; there without the soft body
        internal float[] Body;                              // the whole body's pose, packed (only when asked for)
        internal int SourceCount;
    }

    internal sealed partial class C2SoftMeshContact
    {
        // Refreshes surface (or makes it) for this frame; null while there is nothing to paint on.
        internal C2PaintSurface PaintSurface(C2PaintSurface surface, bool body)
        {
            foreach (Lease mesh in meshes)
            {
                C2FastSoftBackend backend = mesh.Backend as C2FastSoftBackend; C2PaintMap map = backend == null ? null : backend.Paint;
                if (map == null || !mesh.CapturedNow || !Active(mesh)) continue;
                if (surface == null || surface.Instance != mesh.Instance || !ReferenceEquals(surface.Map, map) || surface.Skin != mesh.Skin) surface = MakePaintSurface(mesh, map);
                Vector3[] delta = mesh.DisplayedDelta;
                for (int i = 0; i < surface.Rows.Length; ++i)
                {
                    int v = surface.Rows[i]; surface.Local[i] = mesh.Vertices[v] + mesh.BlendOffset[v]; surface.Normals[i] = mesh.UploadedNormals[v]; surface.Native[i] = mesh.World[v];
                    surface.World[i] = delta == null ? mesh.World[v] : mesh.World[v] + Forward(mesh, v, delta[v]);
                }
                if (body)
                {
                    if (surface.Body == null) surface.Body = new float[surface.SourceCount * 3];
                    for (int v = 0, k = 0; v < surface.SourceCount; ++v) { Vector3 p = mesh.World[v]; surface.Body[k++] = p.x; surface.Body[k++] = p.y; surface.Body[k++] = p.z; }
                }
                return surface;
            }
            return null;
        }
        static C2PaintSurface MakePaintSurface(Lease mesh, C2PaintMap map)
        {
            int total = mesh.OriginalVertices.Length; C2RefinedRenderLayout layout = mesh.Refinement;
            C2PaintSurface s = new C2PaintSurface { Instance = mesh.Instance, Map = map, Skin = mesh.Skin, Bind = mesh.Bind, Bones = mesh.Bones, SourceCount = layout == null ? total : layout.SourceCount };
            int[] carried = new int[total]; for (int v = 0; v < total; ++v) carried[v] = -1;
            for (int i = 0; i < map.SkinIds.Length; ++i) if (carried[map.SkinIds[i]] < 0) carried[map.SkinIds[i]] = i;
            List<int> rows = new List<int>(), nodes = new List<int>(); List<float> shares = new List<float>(); int[] row = new int[total];
            for (int v = 0; v < total; ++v)
            {
                row[v] = -1;
                if (v < s.SourceCount)
                {
                    if (carried[v] < 0) continue;
                    for (int k = 0; k < 3; ++k) { nodes.Add(map.SkinNodes[carried[v] * 3 + k]); shares.Add(map.SkinShares[carried[v] * 3 + k]); }
                }
                else
                {
                    // A row of the finer skin: between rows of the body's own; nine points then, the three with most say are kept.
                    int o = (v - s.SourceCount) * 3; bool all = true; for (int j = 0; j < 3; ++j) if (layout.SourceBarycentric[o + j] > 0f && carried[layout.SourceTriangles[o + j]] < 0) all = false;
                    if (!all) continue;
                    Dictionary<int, float> sum = new Dictionary<int, float>();
                    for (int j = 0; j < 3; ++j)
                    {
                        float b = layout.SourceBarycentric[o + j]; if (!(b > 0f)) continue; int c = carried[layout.SourceTriangles[o + j]];
                        for (int k = 0; k < 3; ++k) { float had; int n = map.SkinNodes[c * 3 + k]; sum.TryGetValue(n, out had); sum[n] = had + b * map.SkinShares[c * 3 + k]; }
                    }
                    float total3 = 0f; int from = shares.Count;
                    for (int k = 0; k < 3; ++k)
                    {
                        int best = -1; float most = -1f; foreach (KeyValuePair<int, float> q in sum) if (q.Value > most) { most = q.Value; best = q.Key; }
                        if (best < 0) { nodes.Add(nodes[nodes.Count - 1]); shares.Add(0f); continue; }
                        sum.Remove(best); nodes.Add(best); shares.Add(most); total3 += most;
                    }
                    for (int k = from; k < shares.Count; ++k) shares[k] /= total3;
                }
                row[v] = rows.Count; rows.Add(v);
            }
            int[] t = mesh.Triangles; List<int> tris = new List<int>(); s.Edge = new float[rows.Count]; for (int i = 0; i < s.Edge.Length; ++i) s.Edge[i] = 1f;
            for (int i = 0; i < t.Length; i += 3)
            {
                int a = row[t[i]], b = row[t[i + 1]], c = row[t[i + 2]];
                if (a >= 0 && b >= 0 && c >= 0) { tris.Add(a); tris.Add(b); tris.Add(c); continue; }
                if (a >= 0) s.Edge[a] = 0f; if (b >= 0) s.Edge[b] = 0f; if (c >= 0) s.Edge[c] = 0f;
            }
            for (int i = 0; i < tris.Count; i += 3)
            {
                if (s.Edge[tris[i]] > 0f && s.Edge[tris[i + 1]] > 0f && s.Edge[tris[i + 2]] > 0f) continue;
                for (int k = 0; k < 3; ++k) if (s.Edge[tris[i + k]] > .5f) s.Edge[tris[i + k]] = .5f;
            }
            s.Rows = rows.ToArray(); s.Triangles = tris.ToArray(); s.Nodes = nodes.ToArray(); s.Shares = shares.ToArray(); int count = rows.Count;
            s.Weights = new BoneWeight[count]; for (int i = 0; i < count; ++i) s.Weights[i] = mesh.Weights[rows[i]];
            s.Local = new Vector3[count]; s.Normals = new Vector3[count]; s.World = new Vector3[count]; s.Native = new Vector3[count];
            return s;
        }
    }
}
