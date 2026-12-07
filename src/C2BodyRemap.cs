using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;

namespace StudioSoftBody
{
    // 0.3.7: the breast bank was prepared on one body mesh (BP Innie, 9,048 vertices), but
    // most uncensor bodies (BP, SAC, Profundis, LO, Moderchan...) carry the very same breast
    // vertices at the very same bind positions, only numbered differently. The bank binds
    // nodes and render rows to source vertices by index; here every index is moved to the
    // vertex of the other body that sits at the same bind position. Seam duplicates (several
    // vertices at one position) all receive the row, so no seam can open.
    internal sealed partial class C2PreparedNativeBank
    {
        const string ReferenceResource = "StudioSoftBody.breast-source-reference.txt";
        const float MatchTolerance = .0001f, MatchCell = .0002f;
        static readonly object referenceGate = new object();
        static int referenceCount = -1;
        static Dictionary<int, float[]> referencePositions;

        // Bind positions (original mesh) of every source vertex the bank uses.
        static bool LoadReference(out string reason)
        {
            lock (referenceGate)
            {
                reason = null;
                if (referencePositions != null) return true;
                try
                {
                    Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ReferenceResource);
                    if (stream == null) { reason = "breast reference missing from the plugin"; return false; }
                    Dictionary<int, float[]> result = new Dictionary<int, float[]>();
                    int count;
                    using (StreamReader reader = new StreamReader(stream))
                    {
                        string[] head = reader.ReadLine().Split(' ');
                        if (head.Length < 3 || head[0] != "C2SRCREF1") { reason = "unknown breast reference"; return false; }
                        count = int.Parse(head[1], CultureInfo.InvariantCulture);
                        string line;
                        while ((line = reader.ReadLine()) != null)
                        {
                            string[] f = line.Split(' ');
                            if (f.Length < 4) continue;
                            result[int.Parse(f[0], CultureInfo.InvariantCulture)] = new float[] {
                                float.Parse(f[1], CultureInfo.InvariantCulture), float.Parse(f[2], CultureInfo.InvariantCulture),
                                float.Parse(f[3], CultureInfo.InvariantCulture) };
                        }
                    }
                    referenceCount = count; referencePositions = result; return true;
                }
                catch (Exception error) { reason = "breast reference unreadable: " + error.Message; return false; }
            }
        }

        static long CellKey(int x, int y, int z) { return ((long)(x & 0x1FFFFF) << 42) | ((long)(y & 0x1FFFFF) << 21) | (long)(z & 0x1FFFFF); }

        // For each referenced source id: the target vertices at its bind position, nearest first.
        static Dictionary<int, int[]> MatchReference(float[] bind, out string reason)
        {
            reason = null;
            if (!LoadReference(out reason)) return null;
            if (bind == null || bind.Length < 3 || bind.Length % 3 != 0) { reason = "no bind vertices"; return null; }
            int n = bind.Length / 3;
            Dictionary<long, List<int>> grid = new Dictionary<long, List<int>>();
            for (int i = 0; i < n; ++i)
            {
                long key = CellKey((int)Math.Floor(bind[i * 3] / MatchCell), (int)Math.Floor(bind[i * 3 + 1] / MatchCell), (int)Math.Floor(bind[i * 3 + 2] / MatchCell));
                List<int> cell; if (!grid.TryGetValue(key, out cell)) grid[key] = cell = new List<int>(2);
                cell.Add(i);
            }
            Dictionary<int, int[]> result = new Dictionary<int, int[]>(referencePositions.Count);
            List<KeyValuePair<float, int>> found = new List<KeyValuePair<float, int>>(4);
            foreach (KeyValuePair<int, float[]> entry in referencePositions)
            {
                float[] p = entry.Value; found.Clear();
                int cx = (int)Math.Floor(p[0] / MatchCell), cy = (int)Math.Floor(p[1] / MatchCell), cz = (int)Math.Floor(p[2] / MatchCell);
                for (int x = cx - 1; x <= cx + 1; ++x) for (int y = cy - 1; y <= cy + 1; ++y) for (int z = cz - 1; z <= cz + 1; ++z)
                {
                    List<int> cell; if (!grid.TryGetValue(CellKey(x, y, z), out cell)) continue;
                    foreach (int j in cell)
                    {
                        float dx = bind[j * 3] - p[0], dy = bind[j * 3 + 1] - p[1], dz = bind[j * 3 + 2] - p[2];
                        float d = (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
                        if (d <= MatchTolerance) found.Add(new KeyValuePair<float, int>(d, j));
                    }
                }
                if (found.Count == 0) { reason = "breast vertex " + entry.Key + " has no counterpart on this body"; return null; }
                found.Sort((a, b) => a.Key.CompareTo(b.Key));
                int[] ids = new int[found.Count];
                for (int i = 0; i < ids.Length; ++i) ids[i] = found[i].Value;
                result[entry.Key] = ids;
            }
            return result;
        }

        // Cheap host-side test: does this body carry the bank's breast vertices?
        internal static bool BodyMatchesReference(UnityEngine.Vector3[] vertices, out string reason)
        {
            float[] bind = new float[vertices.Length * 3];
            for (int i = 0; i < vertices.Length; ++i) { bind[i * 3] = vertices[i].x; bind[i * 3 + 1] = vertices[i].y; bind[i * 3 + 2] = vertices[i].z; }
            return MatchReference(bind, out reason) != null;
        }

        // A copy of this bank bound to another body mesh; null (with a reason) if the breast
        // vertices are not all present at their bind positions.
        internal C2PreparedNativeBank RemapToSource(C2DeformationDefinition source, out string reason)
        {
            Dictionary<int, int[]> match = MatchReference(source.BindVertices, out reason);
            if (match == null) return null;
            if (referenceCount != SourceVertexCount) { reason = "breast reference belongs to another bank source"; return null; }
            int n = source.BindVertices.Length / 3;
            bool[] occupied = new bool[n];
            Region[] mapped = new Region[regions.Length];
            for (int r = 0; r < regions.Length; ++r)
            {
                Region a = regions[r], b = new Region();
                b.Name = a.Name; b.Offset = a.Offset; b.NodeCount = a.NodeCount; b.TetCount = a.TetCount; b.InteriorCount = a.InteriorCount;
                b.Density = a.Density; b.Mu = a.Mu; b.Lambda = a.Lambda; b.Damping = a.Damping;
                b.Rest = a.Rest; b.Tets = a.Tets; b.Pins = a.Pins; b.SourceBary = a.SourceBary; b.SourceFrameOffset = a.SourceFrameOffset;
                if (a.Fit != null && (b.Fit = a.Fit.Remap(match)) == null) { reason = "edge vertex outside the breast reference"; return null; }
                b.SourceTriangles = new int[a.SourceTriangles.Length];
                for (int i = 0; i < a.SourceTriangles.Length; ++i)
                {
                    int[] ids; if (!match.TryGetValue(a.SourceTriangles[i], out ids)) { reason = "node source vertex outside the breast reference"; return null; }
                    b.SourceTriangles[i] = ids[0];
                }
                List<int> fineIds = new List<int>(a.FineCount + 64), fineTriangles = new List<int>((a.FineCount + 64) * 3);
                List<float> fineBary = new List<float>((a.FineCount + 64) * 3), fineOffset = new List<float>((a.FineCount + 64) * 3);
                for (int i = 0; i < a.FineCount; ++i)
                {
                    int[] ids; if (!match.TryGetValue(a.FineIds[i], out ids)) { reason = "render vertex outside the breast reference"; return null; }
                    foreach (int t in ids)
                    {
                        if (occupied[t]) continue;
                        occupied[t] = true; fineIds.Add(t);
                        for (int k = 0; k < 3; ++k)
                        {
                            fineTriangles.Add(a.FineTriangles[i * 3 + k]); fineBary.Add(a.FineBary[i * 3 + k]); fineOffset.Add(a.FineFrameOffset[i * 3 + k]);
                        }
                    }
                }
                b.FineCount = fineIds.Count; b.FineIds = fineIds.ToArray(); b.FineTriangles = fineTriangles.ToArray();
                b.FineBary = fineBary.ToArray(); b.FineFrameOffset = fineOffset.ToArray();
                mapped[r] = b;
            }
            return new C2PreparedNativeBank(NodeCount, n, source.Triangles.Length, Substeps, Iterations, SourceIdentity(source), mapped);
        }
    }
}
