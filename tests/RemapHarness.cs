using System;
using System.Collections.Generic;
using System.IO;
using StudioSoftBody;

// 0.3.7 offline check: the bank remapped to other uncensor bodies must give the same solver
// nodes and the same skin displacement as on its own source body (BP Innie Studio).
// Usage: RemapHarness.exe <bank.bin> <reference.mesh> <other.mesh>...
static class RemapHarness
{
    static C2DeformationDefinition Read(string path)
    {
        using (BinaryReader r = new BinaryReader(File.OpenRead(path)))
        {
            int n = r.ReadInt32(), t = r.ReadInt32();
            C2DeformationDefinition d = new C2DeformationDefinition();
            d.Body = true; d.BindVertices = new float[n * 3]; d.Triangles = new int[t];
            for (int i = 0; i < n * 3; ++i) d.BindVertices[i] = r.ReadSingle();
            for (int i = 0; i < t; ++i) d.Triangles[i] = r.ReadInt32();
            d.BoneIndices = new int[n * 4]; d.BoneWeights = new float[n * 4];
            for (int i = 0; i < n; ++i) d.BoneWeights[i * 4] = 1;
            return d;
        }
    }
    static int Main(string[] args)
    {
        C2PreparedNativeBank bank = C2PreparedNativeBank.Load(Path.GetFullPath(args[0]));
        C2DeformationDefinition refDef = Read(args[1]);
        float[] refBind = refDef.BindVertices;
        float[] refNodes = new float[bank.NodeCount * 3];
        if (!bank.TryBindNodesInto(refBind, refNodes)) { Console.WriteLine("reference bind failed"); return 1; }
        // A smooth fake deformation of every node.
        float[] sim = new float[refNodes.Length];
        for (int i = 0; i < refNodes.Length; i += 3)
        { sim[i] = refNodes[i] + .01f * (float)Math.Sin(refNodes[i + 1] * 40); sim[i + 1] = refNodes[i + 1] - .006f; sim[i + 2] = refNodes[i + 2] + .004f * (float)Math.Cos(refNodes[i] * 50); }
        float[] refOut = new float[refBind.Length];
        if (!bank.TryTransferInto(refBind, refNodes, sim, refOut)) { Console.WriteLine("reference transfer failed"); return 1; }
        int fail = 0;
        for (int a = 1; a < args.Length; ++a)
        {
            C2DeformationDefinition def = Read(args[a]);
            string why; C2PreparedNativeBank mapped = bank.RemapToSource(def, out why);
            string name = Path.GetFileNameWithoutExtension(args[a]);
            if (mapped == null) { Console.WriteLine(name + ": not supported (" + why + ")"); continue; }
            float[] bind = def.BindVertices, nodes = new float[bank.NodeCount * 3], output = new float[bind.Length];
            double nodeErr = 0, outErr = 0; int moved = 0, left = 0, refMoved = 0;
            if (!mapped.TryBindNodesInto(bind, nodes)) { Console.WriteLine(name + ": bind failed"); fail++; continue; }
            for (int i = 0; i < nodes.Length; ++i) nodeErr = Math.Max(nodeErr, Math.Abs(nodes[i] - refNodes[i]));
            if (!mapped.TryTransferInto(bind, nodes, sim, output)) { Console.WriteLine(name + ": transfer failed"); fail++; continue; }
            // Compare each target vertex with the reference vertex at the same bind position.
            Dictionary<string, int> at = new Dictionary<string, int>();
            for (int i = 0; i < refBind.Length / 3; ++i) { string k = Key(refBind, i); if (!at.ContainsKey(k)) at[k] = i; }
            for (int j = 0; j < bind.Length / 3; ++j)
            {
                bool m = Moved(bind, output, j); if (m) moved++;
                int i; if (!at.TryGetValue(Key(bind, j), out i)) { if (m) { Console.WriteLine(name + ": vertex " + j + " moved but has no reference counterpart"); fail++; } continue; }
                bool rm = Moved(refBind, refOut, i); if (rm) refMoved++;
                if (rm && !m) left++;
                for (int c = 0; c < 3; ++c) outErr = Math.Max(outErr, Math.Abs((output[j * 3 + c] - bind[j * 3 + c]) - (refOut[i * 3 + c] - refBind[i * 3 + c])));
            }
            bool ok = nodeErr < 1e-5 && outErr < 1e-4 && left == 0;
            if (!ok) fail++;
            Console.WriteLine(string.Format("{0}: verts {1}  node err {2:0.000000} m  skin err {3:0.000000} m  moved {4}  (reference-side moved {5})  left behind {6}  {7}",
                name, bind.Length / 3, nodeErr, outErr, moved, refMoved, left, ok ? "OK" : "FAIL"));
        }
        return fail == 0 ? 0 : 2;
    }
    static string Key(float[] p, int i) { return Math.Round(p[i * 3] * 20000) + "," + Math.Round(p[i * 3 + 1] * 20000) + "," + Math.Round(p[i * 3 + 2] * 20000); }
    static bool Moved(float[] a, float[] b, int i) { return Math.Abs(a[i * 3] - b[i * 3]) + Math.Abs(a[i * 3 + 1] - b[i * 3 + 1]) + Math.Abs(a[i * 3 + 2] - b[i * 3 + 2]) > 1e-7; }
}
