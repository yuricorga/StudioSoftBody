using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace StudioSoftBody
{
    // Numeric prepared data only. Load and SourceIdentity MUST run off the Unity
    // thread before constructing the native client/child. Bind/Transfer perform no IO,
    // Unity calls, runtime surface searches, process launch or solver operation.
    internal sealed partial class C2PreparedNativeBank
    {
        private const int MaxBankBytes = 64 * 1024 * 1024, MaxNodes = 20000, MaxSourceVertices = 200000;
        private sealed class Region
        {
            internal string Name;
            internal int Offset, NodeCount, TetCount, FineCount, InteriorCount;
            internal float Density, Mu, Lambda, Damping;
            internal float[] Rest, SourceBary, SourceFrameOffset, FineBary, FineFrameOffset;
            internal int[] Tets, Pins, SourceTriangles, FineIds, FineTriangles;
            internal C2VolumeFit Fit; // small volume only: chest wall and inner points
        }
        private readonly Region[] regions;
        private readonly int[] diagnosticTriangles, diagnosticPins, diagnosticNodeTriangle;
        internal readonly int NodeCount, SourceVertexCount, SourceTriangleIndexCount, Substeps, Iterations;
        internal readonly string SourceGeometryHash;
        internal readonly bool Experimental = true;
        internal readonly string CoverageStatus = "experimental two breast regions; untouched source remains native; no full-body/self-contact proof";
        internal readonly string BindingStatus = "fixed experimental nearest-native triangle barycentric/orthonormal-frame bindings, including interior nodes; animation and FEM validity unqualified";

        // Shared bank-lifetime caches in the complete native node layout.
        // Consumers must never modify either array.
        internal int[] DiagnosticTriangles { get { return diagnosticTriangles; } }
        internal int[] DiagnosticPins { get { return diagnosticPins; } }

        private C2PreparedNativeBank(int nodes, int sourceVertices, int sourceIndices, int substeps,
            int iterations, string identity, Region[] prepared)
        {
            NodeCount = nodes; SourceVertexCount = sourceVertices; SourceTriangleIndexCount = sourceIndices;
            Substeps = substeps; Iterations = iterations; SourceGeometryHash = identity; regions = prepared;
            diagnosticTriangles = BuildDiagnosticTriangles(prepared);
            diagnosticPins = BuildDiagnosticPins(prepared);
            diagnosticNodeTriangle = new int[NodeCount];
            for (int i = 0; i < NodeCount; ++i) diagnosticNodeTriangle[i] = -1;
            for (int face = 0; face < diagnosticTriangles.Length / 3; ++face)
                for (int corner = 0; corner < 3; ++corner)
                {
                    int node = diagnosticTriangles[face * 3 + corner];
                    if (diagnosticNodeTriangle[node] < 0) diagnosticNodeTriangle[node] = face;
                }
        }

        private struct DiagnosticFaceKey : IEquatable<DiagnosticFaceKey>
        {
            private readonly int a, b, c;
            internal DiagnosticFaceKey(int first, int second, int third)
            {
                int swap;
                if (first > second) { swap = first; first = second; second = swap; }
                if (second > third) { swap = second; second = third; third = swap; }
                if (first > second) { swap = first; first = second; second = swap; }
                a = first; b = second; c = third;
            }
            public bool Equals(DiagnosticFaceKey other) { return a == other.a && b == other.b && c == other.c; }
            public override bool Equals(object other) { return other is DiagnosticFaceKey && Equals((DiagnosticFaceKey)other); }
            public override int GetHashCode() { unchecked { return ((a * 397) ^ b) * 397 ^ c; } }
        }

        private sealed class DiagnosticFace
        {
            internal int A, B, C, Count;
        }

        // Match native_shell.boundary_surface exactly: retain the first oriented
        // face only when its unordered vertex key occurs once in the region tets.
        // This exports existing topology; it performs no remeshing or nearest search.
        private static int[] BuildDiagnosticTriangles(Region[] prepared)
        {
            List<int> triangles = new List<int>();
            foreach (Region region in prepared)
            {
                Dictionary<DiagnosticFaceKey, DiagnosticFace> faces = new Dictionary<DiagnosticFaceKey, DiagnosticFace>();
                List<DiagnosticFace> ordered = new List<DiagnosticFace>();
                for (int i = 0; i < region.Tets.Length; i += 4)
                {
                    int a = region.Offset + region.Tets[i], b = region.Offset + region.Tets[i + 1];
                    int c = region.Offset + region.Tets[i + 2], d = region.Offset + region.Tets[i + 3];
                    AddDiagnosticFace(faces, ordered, b, c, d);
                    AddDiagnosticFace(faces, ordered, a, d, c);
                    AddDiagnosticFace(faces, ordered, a, b, d);
                    AddDiagnosticFace(faces, ordered, a, c, b);
                }
                int start = triangles.Count;
                foreach (DiagnosticFace face in ordered)
                    if (face.Count == 1) { triangles.Add(face.A); triangles.Add(face.B); triangles.Add(face.C); }
                if (triangles.Count == start) throw new IOException("Missing diagnostic bank boundary in " + region.Name);
            }
            return triangles.ToArray();
        }

        private static void AddDiagnosticFace(Dictionary<DiagnosticFaceKey, DiagnosticFace> faces,
            List<DiagnosticFace> ordered, int a, int b, int c)
        {
            DiagnosticFaceKey key = new DiagnosticFaceKey(a, b, c);
            DiagnosticFace face;
            if (faces.TryGetValue(key, out face))
            {
                if (++face.Count > 2) throw new IOException("Nonmanifold diagnostic bank tetrahedral boundary");
                return;
            }
            face = new DiagnosticFace(); face.A = a; face.B = b; face.C = c; face.Count = 1;
            faces.Add(key, face); ordered.Add(face);
        }

        private static int[] BuildDiagnosticPins(Region[] prepared)
        {
            int count = 0;
            foreach (Region region in prepared) count = checked(count + region.Pins.Length);
            int[] pins = new int[count]; int at = 0;
            foreach (Region region in prepared)
                foreach (int pin in region.Pins) pins[at++] = region.Offset + pin;
            return pins;
        }

        internal static C2PreparedNativeBank Load(string path)
        {
            if (!BitConverter.IsLittleEndian) throw new PlatformNotSupportedException("Prepared banks require little endian IEEE floats");
            if (String.IsNullOrEmpty(path) || !Path.IsPathRooted(path)) throw new ArgumentException("Absolute bank path required", "path");
            FileInfo info = new FileInfo(path);
            if (!info.Exists || info.Length < 104 || info.Length > MaxBankBytes) throw new IOException("Bank size outside limits");
            return Load(File.ReadAllBytes(path));
        }

        // Loads a bank from memory (the copy embedded in the DLL, or a file's bytes).
        internal static C2PreparedNativeBank Load(byte[] data)
        {
            if (!BitConverter.IsLittleEndian) throw new PlatformNotSupportedException("Prepared banks require little endian IEEE floats");
            if (data == null || data.Length < 104 || data.Length > MaxBankBytes) throw new IOException("Bank size outside limits");
            int payload = data.Length - 32;
            byte[] digest;
            using (SHA256 sha = new SHA256Managed()) digest = sha.ComputeHash(data, 0, payload);
            for (int i = 0; i < digest.Length; ++i) if (digest[i] != data[payload + i]) throw new IOException("Bank checksum mismatch");
            using (MemoryStream stream = new MemoryStream(data, 0, payload, false))
            using (BinaryReader reader = new BinaryReader(stream, new UTF8Encoding(false, true)))
            {
                if (Encoding.ASCII.GetString(Bytes(reader, 8)) != "C2NBK001" || reader.ReadInt32() != 1)
                    throw new IOException("Unknown prepared bank schema");
                if (reader.ReadInt32() != 1) throw new IOException("Bank must carry its explicit experimental flag");
                int substeps = reader.ReadInt32(), iterations = reader.ReadInt32();
                if ((substeps != 2 && substeps != 4 && substeps != 6 && substeps != 8) || iterations < 1 || iterations > 32)
                    throw new IOException("Solver budget outside worker limits");
                int sourceVertices = Count(reader, 4, MaxSourceVertices, "source vertices");
                int sourceIndices = Count(reader, 3, 1200000, "source triangle indices");
                if (sourceIndices % 3 != 0) throw new IOException("Source triangle count is not triangular");
                int regionCount = Count(reader, 2, 2, "bilateral breast region count"), nodes = Count(reader, 4, MaxNodes, "total nodes");
                string identity = Hex(Bytes(reader, 32));
                Region[] regions = new Region[regionCount];
                HashSet<string> regionNames = new HashSet<string>();
                bool[] occupiedFine = new bool[sourceVertices];
                int offset = 0;
                for (int r = 0; r < regions.Length; ++r)
                {
                    Region region = new Region();
                    region.Name = Encoding.UTF8.GetString(Bytes(reader, Count(reader, 1, 64, "region name bytes")));
                    if (region.Name != "breast-L" && region.Name != "breast-R") throw new IOException("Unsupported experimental region name");
                    if (!regionNames.Add(region.Name)) throw new IOException("Duplicate experimental region name");
                    region.NodeCount = Count(reader, 4, MaxNodes, "region nodes");
                    region.TetCount = Count(reader, 1, 200000, "tetrahedra");
                    int pins = Count(reader, 3, region.NodeCount, "pins");
                    region.FineCount = Count(reader, 1, sourceVertices, "fine render bindings");
                    region.InteriorCount = Count(reader, 0, region.NodeCount, "interior nodes");
                    region.Offset = offset; offset = checked(offset + region.NodeCount);
                    if (offset > nodes) throw new IOException("Region exceeds total node layout");
                    region.Density = Number(reader); region.Mu = Number(reader); region.Lambda = Number(reader); region.Damping = Number(reader);
                    if (region.Density <= 0 || region.Mu < 0 || region.Lambda < 0 || region.Damping < 0)
                        throw new IOException("Invalid fixed material");
                    region.Rest = Floats(reader, checked(region.NodeCount * 3));
                    region.Tets = Indices(reader, checked(region.TetCount * 4), region.NodeCount);
                    region.Pins = Indices(reader, pins, region.NodeCount);
                    HashSet<int> uniquePins = new HashSet<int>(region.Pins);
                    if (uniquePins.Count != pins) throw new IOException("Duplicate attachment pin");
                    region.SourceTriangles = Indices(reader, checked(region.NodeCount * 3), sourceVertices);
                    region.SourceBary = Floats(reader, checked(region.NodeCount * 3));
                    region.SourceFrameOffset = Floats(reader, checked(region.NodeCount * 3));
                    region.FineIds = Indices(reader, region.FineCount, sourceVertices);
                    foreach (int id in region.FineIds)
                    { if (occupiedFine[id]) throw new IOException("Duplicate fine render row across bank"); occupiedFine[id] = true; }
                    region.FineTriangles = Indices(reader, checked(region.FineCount * 3), region.NodeCount);
                    region.FineBary = Floats(reader, checked(region.FineCount * 3));
                    region.FineFrameOffset = Floats(reader, checked(region.FineCount * 3));
                    ValidateBary(region.SourceBary); ValidateBary(region.FineBary);
                    ValidateTriangleIds(region.SourceTriangles); ValidateTriangleIds(region.FineTriangles);
                    for (int i = 0; i < region.Tets.Length; i += 4)
                    {
                        for (int a = 0; a < 4; ++a) for (int b = a + 1; b < 4; ++b)
                            if (region.Tets[i + a] == region.Tets[i + b]) throw new IOException("Repeated tetrahedron vertex");
                    }
                    regions[r] = region;
                }
                if (offset != nodes || stream.Position != payload) throw new IOException("Bank node layout/trailing bytes mismatch");
                return new C2PreparedNativeBank(nodes, sourceVertices, sourceIndices, substeps, iterations, identity, regions);
            }
        }

        // Exact render-layout source identity; no weight normalization, slot sorting,
        // coordinate transformation, source-name or region-classification hashing.
        internal static string SourceIdentity(C2DeformationDefinition source)
        {
            if (source == null || source.BindVertices == null || source.Triangles == null || source.BoneIndices == null || source.BoneWeights == null)
                throw new ArgumentException("Missing source identity arrays", "source");
            int count = source.BindVertices.Length / 3;
            if (count < 4 || count > MaxSourceVertices || source.BindVertices.Length != count * 3 ||
                source.Triangles.Length < 3 || source.Triangles.Length % 3 != 0 || source.Triangles.Length > 1200000 ||
                source.BoneIndices.Length != count * 4 || source.BoneWeights.Length != count * 4)
                throw new ArgumentException("Invalid exact source layout", "source");
            using (MemoryStream stream = new MemoryStream())
            {
                BinaryWriter writer = new BinaryWriter(stream);
                writer.Write(Encoding.ASCII.GetBytes("C2SRC001"));
                writer.Write(source.BindVertices.Length); writer.Write(source.Triangles.Length);
                writer.Write(source.BoneIndices.Length); writer.Write(source.BoneWeights.Length);
                foreach (float value in source.BindVertices) { RequireFinite(value); writer.Write(value); }
                foreach (int value in source.Triangles) { if (value < 0 || value >= count) throw new ArgumentException("Invalid source triangle index"); writer.Write(value); }
                foreach (int value in source.BoneIndices) { if (value < 0) throw new ArgumentException("Invalid source bone index"); writer.Write(value); }
                foreach (float value in source.BoneWeights) { RequireFinite(value); writer.Write(value); }
                writer.Flush(); stream.Position = 0;
                using (SHA256 sha = new SHA256Managed()) return Hex(sha.ComputeHash(stream));
            }
        }

        // Read-only topology view for the in-process solver. Arrays are shared
        // with the bank and must never be modified by the consumer.
        internal sealed class SolverRegion
        {
            internal string Name;
            internal int Offset, NodeCount;
            internal float Density, Mu, Lambda, Damping;
            internal float[] Rest;
            internal int[] Tets, Pins;
        }
        internal SolverRegion[] SolverRegions()
        {
            SolverRegion[] result = new SolverRegion[regions.Length];
            for (int r = 0; r < regions.Length; ++r)
            {
                Region source = regions[r];
                result[r] = new SolverRegion { Name = source.Name, Offset = source.Offset, NodeCount = source.NodeCount,
                    Density = source.Density, Mu = source.Mu, Lambda = source.Lambda, Damping = source.Damping,
                    Rest = source.Rest, Tets = source.Tets, Pins = source.Pins };
            }
            return result;
        }

        // Allocation-free variants for the per-frame in-process path.
        internal bool TryBindNodesInto(float[] sourceNativeWorld, float[] output)
        {
            if (sourceNativeWorld == null || sourceNativeWorld.Length != SourceVertexCount * 3 || output == null || output.Length != NodeCount * 3) return false;
            foreach (Region region in regions)
            {
                for (int i = 0; i < region.NodeCount; ++i)
                {
                    if (region.Fit != null && region.Fit.Placed[i]) continue;
                    double x, y, z;
                    if (!Evaluate(sourceNativeWorld, 0, region.SourceTriangles, region.SourceBary, region.SourceFrameOffset, i, out x, out y, out z)) return false;
                    int at = (region.Offset + i) * 3;
                    output[at] = (float)x; output[at + 1] = (float)y; output[at + 2] = (float)z;
                }
                if (region.Fit != null && !region.Fit.Place(sourceNativeWorld, output, region.Offset)) return false;
            }
            return true;
        }
        // Writes the complete source layout: untouched rows copy the native pose.
        internal bool TryTransferInto(float[] sourceNativeWorld, float[] referenceNodes, float[] simulatedNodes, float[] output)
        {
            if (sourceNativeWorld == null || sourceNativeWorld.Length != SourceVertexCount * 3 || output == null || output.Length != sourceNativeWorld.Length ||
                referenceNodes == null || referenceNodes.Length != NodeCount * 3 || simulatedNodes == null || simulatedNodes.Length != NodeCount * 3) return false;
            Array.Copy(sourceNativeWorld, output, output.Length);
            foreach (Region region in regions)
                for (int i = 0; i < region.FineCount; ++i)
                {
                    double rx, ry, rz, sx, sy, sz;
                    if (!Evaluate(referenceNodes, region.Offset, region.FineTriangles, region.FineBary, region.FineFrameOffset, i, out rx, out ry, out rz) ||
                        !Evaluate(simulatedNodes, region.Offset, region.FineTriangles, region.FineBary, region.FineFrameOffset, i, out sx, out sy, out sz))
                        return false;
                    int at = region.FineIds[i] * 3;
                    output[at] = (float)((double)sourceNativeWorld[at] + (sx - rx));
                    output[at + 1] = (float)((double)sourceNativeWorld[at + 1] + (sy - ry));
                    output[at + 2] = (float)((double)sourceNativeWorld[at + 2] + (sz - rz));
                }
            return true;
        }

        // For each id of SimulatedSourceVertexIds (same order): the first solver node (full
        // node layout) of the node triangle that carries that rendered vertex.
        internal int[] SimulatedSourceVertexNodes(int[] ids)
        {
            Dictionary<int,int> node=new Dictionary<int,int>();
            foreach(Region region in regions)for(int i=0;i<region.FineCount;++i)
                if(!node.ContainsKey(region.FineIds[i]))node[region.FineIds[i]]=region.Offset+region.FineTriangles[i*3];
            int[] result=new int[ids.Length];
            for(int q=0;q<ids.Length;++q){int n;result[q]=node.TryGetValue(ids[q],out n)?n:-1;}
            return result;
        }

        internal int[] SimulatedSourceVertexIds()
        {
            HashSet<int> ids=new HashSet<int>();
            foreach(Region region in regions)foreach(int id in region.FineIds)ids.Add(id);
            int[] result=new int[ids.Count];ids.CopyTo(result);Array.Sort(result);return result;
        }

        // Off-thread only. Duplicate immutable region views while keeping three
        // domains distinct: local coarse IDs, joint wire IDs and merged source
        // render IDs. Original arrays are never modified or reauthored.
        internal static C2PreparedNativeBank CreateJointSameBank(C2PreparedNativeBank original,
            C2DeformationDefinition[] actorSources,C2DeformationDefinition mergedDefinition)
        {
            if(original==null||actorSources==null||actorSources.Length!=2||mergedDefinition==null)
                throw new ArgumentException("Joint bank requires two original sources and one merged numeric definition.");
            if(original.NodeCount!=C2JointLayout.OriginalBankNodes||original.regions.Length!=2)
                throw new InvalidOperationException("Joint mode requires the stock two-region 1873-row bank.");
            int sourceVertices=0,sourceIndices=0;
            for(int slot=0;slot<actorSources.Length;slot++)
            {
                C2DeformationDefinition source=actorSources[slot];
                if(source==null||!source.Body||source.RenderLayout!=null||source.BindVertices==null||
                    source.BindVertices.Length!=original.SourceVertexCount*3||SourceIdentity(source)!=original.SourceGeometryHash)
                    throw new InvalidOperationException("Joint actor does not match the exact original bank source identity.");
                sourceVertices=checked(sourceVertices+original.SourceVertexCount);
                sourceIndices=checked(sourceIndices+original.SourceTriangleIndexCount);
            }
            if(sourceVertices>MaxSourceVertices||!mergedDefinition.Body||mergedDefinition.RenderLayout!=null||
                mergedDefinition.BindVertices==null||mergedDefinition.BindVertices.Length!=sourceVertices*3||
                mergedDefinition.Triangles==null||mergedDefinition.Triangles.Length!=sourceIndices)
                throw new InvalidOperationException("Merged joint source layout does not match both original domains.");
            int sourceOffset=0,triangleOffset=0;
            Region[] joint=new Region[original.regions.Length*actorSources.Length];
            for(int slot=0;slot<actorSources.Length;slot++)
            {
                C2DeformationDefinition source=actorSources[slot];
                for(int i=0;i<source.BindVertices.Length;i++)
                    if(source.BindVertices[i]!=mergedDefinition.BindVertices[sourceOffset*3+i])
                        throw new InvalidOperationException("Merged joint bind vertices changed an original source domain.");
                for(int i=0;i<source.Triangles.Length;i++)
                    if(mergedDefinition.Triangles[triangleOffset+i]!=source.Triangles[i]+sourceOffset)
                        throw new InvalidOperationException("Merged joint triangles do not retain exact per-actor source offsets.");
                foreach(Region region in original.regions)
                {
                    Region copy=new Region();
                    copy.Name=region.Name;copy.Offset=checked(region.Offset+slot*original.NodeCount);
                    copy.NodeCount=region.NodeCount;copy.TetCount=region.TetCount;copy.FineCount=region.FineCount;copy.InteriorCount=region.InteriorCount;
                    copy.Density=region.Density;copy.Mu=region.Mu;copy.Lambda=region.Lambda;copy.Damping=region.Damping;
                    copy.Rest=region.Rest;copy.Tets=region.Tets;copy.Pins=region.Pins;
                    copy.SourceBary=region.SourceBary;copy.SourceFrameOffset=region.SourceFrameOffset;
                    copy.FineBary=region.FineBary;copy.FineFrameOffset=region.FineFrameOffset;copy.FineTriangles=region.FineTriangles;
                    copy.SourceTriangles=OffsetIds(region.SourceTriangles,sourceOffset);
                    copy.FineIds=OffsetIds(region.FineIds,sourceOffset);
                    joint[slot*original.regions.Length+Array.IndexOf(original.regions,region)]=copy;
                }
                sourceOffset+=original.SourceVertexCount;triangleOffset+=original.SourceTriangleIndexCount;
            }
            return new C2PreparedNativeBank(checked(original.NodeCount*2),sourceVertices,sourceIndices,
                original.Substeps,original.Iterations,SourceIdentity(mergedDefinition),joint);
        }

        private static int[] OffsetIds(int[] original,int offset)
        {
            int[] result=new int[original.Length];
            for(int i=0;i<result.Length;i++)result[i]=checked(original[i]+offset);
            return result;
        }

        // Appends the COMPLETE JSON array, including [ and ]. Intended for the
        // background definition builder, never for Submit/TryConsume hot paths.
        internal void AppendRegionsJson(StringBuilder text)
        {
            if (text == null) throw new ArgumentNullException("text");
            text.Append('[');
            for (int r = 0; r < regions.Length; ++r)
            {
                Region region = regions[r]; if (r != 0) text.Append(',');
                text.Append("{\"name\":\"").Append(region.Name).Append("\",\"vertices\":");
                AppendRows(text, region.Rest, 3); text.Append(",\"tetrahedra\":"); AppendRows(text, region.Tets, 4);
                text.Append(",\"pins\":[");
                for (int i = 0; i < region.Pins.Length; ++i) { if (i != 0) text.Append(','); text.Append(region.Pins[i].ToString(CultureInfo.InvariantCulture)); }
                text.Append("],\"density\":").Append(Float(region.Density)).Append(",\"mu\":").Append(Float(region.Mu));
                text.Append(",\"lambda\":").Append(Float(region.Lambda)).Append(",\"damping\":").Append(Float(region.Damping)).Append('}');
            }
            text.Append(']');
        }

        internal bool TryBindNodes(float[] sourceNativeWorld, out float[] nodeRefs, out string reason)
        {
            nodeRefs = null;
            if (!Valid(sourceNativeWorld, SourceVertexCount * 3)) { reason = "source native render layout/nonfinite mismatch"; return false; }
            float[] output = new float[NodeCount * 3];
            foreach (Region region in regions)
                for (int i = 0; i < region.NodeCount; ++i)
                {
                    double x, y, z;
                    if (!Evaluate(sourceNativeWorld, 0, region.SourceTriangles, region.SourceBary, region.SourceFrameOffset, i, out x, out y, out z))
                    { reason = "source native binding triangle is degenerate/nonfinite in " + region.Name; return false; }
                    int at = (region.Offset + i) * 3;
                    output[at] = (float)x; output[at + 1] = (float)y; output[at + 2] = (float)z;
                }
            if (!Valid(output, output.Length)) { reason = "source-node reference overflow"; return false; }
            nodeRefs = output; reason = null; return true;
        }

        internal bool TryTransfer(float[] sourceNativeWorld, float[] referenceNodes, float[] simulatedNodes,
            out float[] sourceWholeWorld, out string reason)
        { return TryTransfer(sourceNativeWorld, referenceNodes, simulatedNodes, referenceNodes, out sourceWholeWorld, out reason); }

        // A presentation frame may be less than one fixed tick ahead of the
        // simulated reference. Transport displacement by the exact binding
        // triangle frames; do not advance/scale dynamics or add a contact fix.
        internal bool TryTransfer(float[] sourceNativeWorld, float[] referenceNodes, float[] simulatedNodes,
            float[] currentReferenceNodes, out float[] sourceWholeWorld, out string reason)
        {
            sourceWholeWorld = null;
            if (!Valid(sourceNativeWorld, SourceVertexCount * 3) || !Valid(referenceNodes, NodeCount * 3) ||
                !Valid(simulatedNodes, NodeCount * 3) || !Valid(currentReferenceNodes, NodeCount * 3))
            { reason = "transfer layout/nonfinite mismatch"; return false; }
            float[] output = (float[])sourceNativeWorld.Clone();
            foreach (Region region in regions)
                for (int i = 0; i < region.FineCount; ++i)
                {
                    double rx, ry, rz, sx, sy, sz;
                    if (!Evaluate(referenceNodes, region.Offset, region.FineTriangles, region.FineBary, region.FineFrameOffset, i, out rx, out ry, out rz) ||
                        !Evaluate(simulatedNodes, region.Offset, region.FineTriangles, region.FineBary, region.FineFrameOffset, i, out sx, out sy, out sz))
                    { reason = "fine transfer triangle is degenerate/nonfinite in " + region.Name; return false; }
                    int at = region.FineIds[i] * 3;
                    double dx = sx-rx, dy = sy-ry, dz = sz-rz;
                    if (!Object.ReferenceEquals(referenceNodes,currentReferenceNodes) &&
                        !TransportDelta(referenceNodes,currentReferenceNodes,region.Offset,region.FineTriangles,i,ref dx,ref dy,ref dz))
                    { reason = "presentation binding triangle is degenerate/nonfinite in " + region.Name; return false; }
                    // Cancel mapping/rest mismatch. Native rows outside these exact
                    // prepared regions remain bit-for-bit the submitted source.
                    output[at] = (float)((double)sourceNativeWorld[at] + dx);
                    output[at + 1] = (float)((double)sourceNativeWorld[at + 1] + dy);
                    output[at + 2] = (float)((double)sourceNativeWorld[at + 2] + dz);
                }
            if (!Valid(output, output.Length)) { reason = "fine transfer overflow"; return false; }
            sourceWholeWorld = output; reason = null; return true;
        }

        // Presentation only: move retained displacement into the current animated
        // reference without advancing physical state or the simulation clock.
        // Every boundary node uses a fixed incident bank triangle; rigid actor
        // motion is reproduced exactly in that triangle's orthonormal frame.
        internal bool TryPresentNodes(float[] previousReference, float[] simulatedNodes, float[] currentReference,
            out float[] presentedNodes)
        {
            presentedNodes = null;
            if (!Valid(previousReference, NodeCount * 3) || !Valid(simulatedNodes, NodeCount * 3) ||
                !Valid(currentReference, NodeCount * 3)) return false;
            float[] output = (float[])currentReference.Clone();
            for (int node = 0; node < NodeCount; ++node)
            {
                int at = node * 3;
                double dx = (double)simulatedNodes[at] - previousReference[at];
                double dy = (double)simulatedNodes[at + 1] - previousReference[at + 1];
                double dz = (double)simulatedNodes[at + 2] - previousReference[at + 2];
                if (dx == 0.0 && dy == 0.0 && dz == 0.0) continue;
                int face = diagnosticNodeTriangle[node];
                if (face < 0 || !TransportDelta(previousReference, currentReference, 0, diagnosticTriangles, face, ref dx, ref dy, ref dz))
                    return false;
                output[at] = (float)(currentReference[at] + dx);
                output[at + 1] = (float)(currentReference[at + 1] + dy);
                output[at + 2] = (float)(currentReference[at + 2] + dz);
            }
            if (!Valid(output, output.Length)) return false;
            presentedNodes = output; return true;
        }

        private static bool TransportDelta(float[] previous,float[] current,int offset,int[] triangles,int row,
            ref double dx,ref double dy,ref double dz)
        {
            TriangleBasis a,b;
            if(!TriangleFrame(previous,offset,triangles,row,out a) || !TriangleFrame(current,offset,triangles,row,out b))return false;
            double x=dx*a.Xx+dy*a.Xy+dz*a.Xz, y=dx*a.Yx+dy*a.Yy+dz*a.Yz, z=dx*a.Zx+dy*a.Zy+dz*a.Zz;
            dx=x*b.Xx+y*b.Yx+z*b.Zx;dy=x*b.Xy+y*b.Yy+z*b.Zy;dz=x*b.Xz+y*b.Yz+z*b.Zz;
            return Finite(dx)&&Finite(dy)&&Finite(dz);
        }
        private struct TriangleBasis { internal double Xx,Xy,Xz,Yx,Yy,Yz,Zx,Zy,Zz; }
        private static bool TriangleFrame(float[] points,int offset,int[] triangles,int row,out TriangleBasis frame)
        {
            frame=new TriangleBasis();int at=row*3,a=(offset+triangles[at])*3,b=(offset+triangles[at+1])*3,c=(offset+triangles[at+2])*3;
            double x=(double)points[b]-points[a],y=(double)points[b+1]-points[a+1],z=(double)points[b+2]-points[a+2];
            double length=Math.Sqrt(x*x+y*y+z*z);if(!Finite(length)||length<=1e-10)return false;x/=length;y/=length;z/=length;
            double ux=(double)points[c]-points[a],uy=(double)points[c+1]-points[a+1],uz=(double)points[c+2]-points[a+2];
            double zx=y*uz-z*uy,zy=z*ux-x*uz,zz=x*uy-y*ux;length=Math.Sqrt(zx*zx+zy*zy+zz*zz);
            if(!Finite(length)||length<=1e-10)return false;zx/=length;zy/=length;zz/=length;
            frame.Xx=x;frame.Xy=y;frame.Xz=z;frame.Yx=zy*z-zz*y;frame.Yy=zz*x-zx*z;frame.Yz=zx*y-zy*x;
            frame.Zx=zx;frame.Zy=zy;frame.Zz=zz;return true;
        }

        private static bool Evaluate(float[] points, int nodeOffset, int[] triangles, float[] bary, float[] offset,
            int row, out double px, out double py, out double pz)
        {
            px = py = pz = 0;
            int at = row * 3, a = (nodeOffset + triangles[at]) * 3, b = (nodeOffset + triangles[at + 1]) * 3, c = (nodeOffset + triangles[at + 2]) * 3;
            double xx = (double)points[b] - points[a], xy = (double)points[b + 1] - points[a + 1], xz = (double)points[b + 2] - points[a + 2];
            double length = Math.Sqrt(xx * xx + xy * xy + xz * xz);
            if (!Finite(length) || length <= 1e-10) return false;
            xx /= length; xy /= length; xz /= length;
            double dx = (double)points[c] - points[a], dy = (double)points[c + 1] - points[a + 1], dz = (double)points[c + 2] - points[a + 2];
            double zx = xy * dz - xz * dy, zy = xz * dx - xx * dz, zz = xx * dy - xy * dx;
            length = Math.Sqrt(zx * zx + zy * zy + zz * zz);
            if (!Finite(length) || length <= 1e-10) return false;
            zx /= length; zy /= length; zz /= length;
            double yx = zy * xz - zz * xy, yy = zz * xx - zx * xz, yz = zx * xy - zy * xx;
            px = (double)bary[at] * points[a] + (double)bary[at + 1] * points[b] + (double)bary[at + 2] * points[c] + offset[at] * xx + offset[at + 1] * yx + offset[at + 2] * zx;
            py = (double)bary[at] * points[a + 1] + (double)bary[at + 1] * points[b + 1] + (double)bary[at + 2] * points[c + 1] + offset[at] * xy + offset[at + 1] * yy + offset[at + 2] * zy;
            pz = (double)bary[at] * points[a + 2] + (double)bary[at + 1] * points[b + 2] + (double)bary[at + 2] * points[c + 2] + offset[at] * xz + offset[at + 1] * yz + offset[at + 2] * zz;
            return Finite(px) && Finite(py) && Finite(pz);
        }

        private static void AppendRows(StringBuilder text, float[] values, int width)
        { text.Append('['); for (int i = 0; i < values.Length; ++i) { if (i % width == 0) { if (i != 0) text.Append(','); text.Append('['); } else text.Append(','); text.Append(Float(values[i])); if (i % width == width - 1) text.Append(']'); } text.Append(']'); }
        private static void AppendRows(StringBuilder text, int[] values, int width)
        { text.Append('['); for (int i = 0; i < values.Length; ++i) { if (i % width == 0) { if (i != 0) text.Append(','); text.Append('['); } else text.Append(','); text.Append(values[i].ToString(CultureInfo.InvariantCulture)); if (i % width == width - 1) text.Append(']'); } text.Append(']'); }
        private static string Float(float value) { return value.ToString("R", CultureInfo.InvariantCulture); }
        private static bool Finite(double value) { return !Double.IsNaN(value) && !Double.IsInfinity(value); }
        private static void RequireFinite(float value) { if (!Finite(value)) throw new IOException("Nonfinite bank/source number"); }
        private static bool Valid(float[] values, int count)
        { if (values == null || values.Length != count) return false; foreach (float value in values) if (!Finite(value)) return false; return true; }
        private static int Count(BinaryReader reader, int minimum, int maximum, string name)
        { int value = reader.ReadInt32(); if (value < minimum || value > maximum) throw new IOException("Invalid " + name); return value; }
        private static float Number(BinaryReader reader) { float value = reader.ReadSingle(); RequireFinite(value); return value; }
        private static float[] Floats(BinaryReader reader, int count)
        { float[] result = new float[count]; for (int i = 0; i < count; ++i) result[i] = Number(reader); return result; }
        private static int[] Indices(BinaryReader reader, int count, int maximum)
        { int[] result = new int[count]; for (int i = 0; i < count; ++i) { int value = reader.ReadInt32(); if (value < 0 || value >= maximum) throw new IOException("Bank index outside layout"); result[i] = value; } return result; }
        private static byte[] Bytes(BinaryReader reader, int count)
        { byte[] value = reader.ReadBytes(count); if (value.Length != count) throw new EndOfStreamException("Truncated prepared bank"); return value; }
        private static string Hex(byte[] values)
        { StringBuilder result = new StringBuilder(values.Length * 2); foreach (byte value in values) result.Append(value.ToString("x2", CultureInfo.InvariantCulture)); return result.ToString(); }
        private static void ValidateBary(float[] values)
        { for (int i = 0; i < values.Length; i += 3) { double sum = (double)values[i] + values[i + 1] + values[i + 2]; if (Math.Abs(sum - 1) > 1e-5 || values[i] < -1e-7 || values[i + 1] < -1e-7 || values[i + 2] < -1e-7 || values[i] > 1.0000001 || values[i + 1] > 1.0000001 || values[i + 2] > 1.0000001) throw new IOException("Bank barycentrics outside triangle"); } }
        private static void ValidateTriangleIds(int[] values)
        { for (int i = 0; i < values.Length; i += 3) if (values[i] == values[i + 1] || values[i] == values[i + 2] || values[i + 1] == values[i + 2]) throw new IOException("Repeated binding triangle vertex"); }
    }
}
