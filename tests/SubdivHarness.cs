using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using StudioSoftBody;

// Render subdivision of the breast skin (C2BreastSubdivision). For 0, 1 and 2 levels:
// builds the layout on the real body mesh, checks it with C2RefinementValidation (no cracks,
// every source face covered once), presses the FingerHarness hand into the left breast, and
// expands the solved skin to the new rows exactly as the plugin does. Reports vertex counts,
// build and per-frame time, how many skin vertices lie on a finger's surface (more = a truer
// finger outline), the deepest vertex inside a finger, and writes a shaded picture per level.
// Usage: SubdivHarness.exe <bank.bin> <reference.mesh> [depth_m=0.02] [outdir]
static class SubdivHarness
{
    static float[] rest; static int[] tris; static C2PreparedNativeBank bank;
    static readonly float[] Lengths = { .032f, .022f, .016f }, Radii = { .0085f, .0065f, .005f };

    static int Main(string[] args)
    {
        var ci = System.Globalization.CultureInfo.InvariantCulture;
        bank = C2PreparedNativeBank.Load(Path.GetFullPath(args[0]));
        using (BinaryReader r = new BinaryReader(File.OpenRead(args[1])))
        {
            int n = r.ReadInt32(), t = r.ReadInt32();
            rest = new float[n * 3]; for (int i = 0; i < n * 3; ++i) rest[i] = r.ReadSingle();
            tris = new int[t]; for (int i = 0; i < t; ++i) tris[i] = r.ReadInt32();
        }
        float depth = args.Length > 2 ? float.Parse(args[2], ci) : .02f;
        string outDir = args.Length > 3 ? args[3] : ".";
        int count = rest.Length / 3;
        int[] ids = bank.SimulatedSourceVertexIds(); int[] idNodes = bank.SimulatedSourceVertexNodes(ids);
        bool[] sim = new bool[count]; var nodeOf = new Dictionary<int, int>();
        for (int q = 0; q < ids.Length; ++q) { sim[ids[q]] = true; nodeOf[ids[q]] = idNodes[q]; }
        // Dummy one-bone skin: validation only needs the source identity.
        int[] boneIds = new int[count * 4]; float[] boneW = new float[count * 4]; for (int v = 0; v < count; ++v) boneW[v * 4] = 1;
        var def = new C2DeformationDefinition { Body = true, BindVertices = rest, Triangles = tris, BoneIndices = boneIds, BoneWeights = boneW };
        string hash = C2RefinementValidation.SourceIdentity(def);
        Console.WriteLine(string.Format("body: {0} vertices, {1} faces; simulated skin vertices {2}", count, tris.Length / 3, ids.Length));

        // Solve once, shared by every level: the same tissue, only the skin rows differ.
        var regions = bank.SolverRegions(); float[] refs = new float[bank.NodeCount * 3];
        if (!bank.TryBindNodesInto(rest, refs)) { Console.WriteLine("bind failed"); return 1; }
        var p = new C2FastSoftParams { GoalFrequency = 1.8f, GoalDampingRatio = .55f, Support = .25f, CoreSupport = .5f, Elasticity = 2f,
            DampingRate = 4f, GravityScale = .67f, MaxDeviation = .16f, BulkFreedom = .95f, DeformationOnly = true, Separation = true, SeparationGap = .005f, SeparationStrength = 1f };
        var solver = new C2FastSoftSolver(regions, bank.NodeCount, false);
        var c = new C2FastColliders();
        var g = regions[0]; int tip = g.Offset; float best = float.MinValue;
        for (int i = 0; i < g.NodeCount; ++i) { int n = g.Offset + i; if (refs[n * 3 + 2] > best) { best = refs[n * 3 + 2]; tip = n; } }
        float cx = refs[tip * 3], cy = refs[tip * 3 + 1] + .02f, surface = float.MinValue;
        for (int i = 0; i < g.NodeCount; ++i)
        {
            int n = (g.Offset + i) * 3;
            if (Math.Abs(refs[n] - cx) < .03f && refs[n + 1] < cy + .005f && refs[n + 1] > cy - .07f) surface = Math.Max(surface, refs[n + 2]);
        }
        float start = .012f, total = start + depth;
        for (int frame = 0; frame < 20 + 60 + 40; ++frame)
        {
            float travel = frame < 20 ? 0f : Math.Min(1f, (frame - 19) / 60f) * total;
            c.Clear(); Hand(c, cx, cy, surface + start, travel);
            solver.Step(refs, 1f / 60f, p, c, false);
        }
        float[] source = new float[rest.Length];
        bank.TryTransferInto(rest, refs, solver.Positions, source);
        solver.ProjectSkinOnCapsules(source, ids, idNodes, c, .00125f);

        int maxLevel = Environment.GetEnvironmentVariable("LEVELS") != null ? int.Parse(Environment.GetEnvironmentVariable("LEVELS")) : 2;
        for (int level = 0; level <= maxLevel; ++level)
        {
            C2RefinedRenderLayout layout = null; double buildMs = 0;
            if (level > 0)
            {
                long b0 = System.Diagnostics.Stopwatch.GetTimestamp();
                layout = C2BreastSubdivision.Build(count, tris, sim, level, hash);
                buildMs = Ms(b0);
                long v0 = System.Diagnostics.Stopwatch.GetTimestamp();
                try { C2RefinementValidation.Validate(layout, def); }
                catch (Exception e) { Console.WriteLine("  level " + level + " INVALID: " + e.Message); return 1; }
                Console.WriteLine(string.Format("level {0}: render vertices {1} (+{2}), faces {3}; build {4:F1} ms, validation {5:F1} ms -> valid",
                    level, layout.RenderCount, layout.RenderCount - count, layout.RefinedTriangles.Length / 3, buildMs, Ms(v0)));
            }
            else Console.WriteLine("level 0: original mesh");
            int renderCount = layout == null ? count : layout.RenderCount;
            int[] faces = layout == null ? tris : layout.RefinedTriangles;
            // Native pose of every row (the rest pose here) and the deformed result.
            float[] native = new float[renderCount * 3], output = new float[renderCount * 3];
            if (layout == null) Array.Copy(rest, native, rest.Length); else layout.Interpolate(rest, 3, native);
            int[] addedIds = null, addedNodes = null;
            if (layout != null)
            {
                int[] dom = C2BreastSubdivision.DominantCorners(layout);
                var ai = new List<int>(); var an = new List<int>();
                for (int r = 0; r < dom.Length; ++r) { int nd; if (nodeOf.TryGetValue(dom[r], out nd)) { ai.Add(count + r); an.Add(nd); } }
                addedIds = ai.ToArray(); addedNodes = an.ToArray();
            }
            bool[] simRow = new bool[renderCount]; foreach (int id in ids) simRow[id] = true; if (addedIds != null) foreach (int id in addedIds) simRow[id] = true;
            int[] allIds, allNodes;
            {
                var ai = new List<int>(ids); var an = new List<int>(idNodes);
                if (addedIds != null) { ai.AddRange(addedIds); an.AddRange(addedNodes); }
                allIds = ai.ToArray(); allNodes = an.ToArray();
            }
            int[] rowNodes = new int[renderCount]; for (int v = 0; v < renderCount; ++v) rowNodes[v] = -1;
            for (int q = 0; q < allIds.Length; ++q) rowNodes[allIds[q]] = allNodes[q];
            float[] bindRows = new float[renderCount * 3]; if (layout == null) Array.Copy(rest, bindRows, rest.Length); else layout.Interpolate(rest, 3, bindRows);
            long sm0 = System.Diagnostics.Stopwatch.GetTimestamp();
            var smooth = new C2SkinSmooth(renderCount, faces, simRow, bindRows);
            double smoothBuild = Ms(sm0);
            foreach (bool smoothed in new[] { false, true })
            {
                // Per-frame cost of everything after the solve, averaged over repeats.
                const int reps = 20; long e0 = System.Diagnostics.Stopwatch.GetTimestamp(); int smoothRows = 0;
                for (int rep = 0; rep < reps; ++rep)
                {
                    Array.Copy(source, output, source.Length);
                    if (layout != null)
                    {
                        C2BreastSubdivision.Expand(layout, native, output);
                        solver.ProjectSkinOnCapsules(output, addedIds, addedNodes, c, .00125f);
                    }
                    if (smoothed) smoothRows = smooth.Apply(output, native, rowNodes, (o, pi, pn, pcount) => solver.ProjectSkinOnCapsules(o, pi, pn, c, .00125f, pcount));
                }
                double frameMs = Ms(e0) / reps;
                // Skin rows resting on a finger (the skin keeps a 1.25 mm margin), and the deepest inside.
                int onFinger = 0; float deepest = 0;
                for (int v = 0; v < renderCount; ++v)
                {
                    if (!simRow[v]) continue;
                    float most = float.MinValue;
                    for (int k = 0; k < c.CapsuleCount; ++k) most = Math.Max(most, Inside(c.Capsules, k, output[v * 3], output[v * 3 + 1], output[v * 3 + 2]));
                    if (most > -.0025f) ++onFinger;
                    if (most > deepest) deepest = most;
                }
                float worstCrease, meanCrease; Crease(faces, output, simRow, c, out worstCrease, out meanCrease);
                Console.WriteLine(string.Format("    {0}: per frame {1:F2} ms{6}; skin vertices resting on a finger {2}; deepest inside {3:F2} mm; creases near the hand: mean {4:F1} deg, sharpest {5:F0} deg",
                    smoothed ? "smoothed" : "raw     ", frameMs, onFinger, deepest * 1000, meanCrease, worstCrease,
                    smoothed ? string.Format(" ({0} rows smoothed; setup {1:F0} ms)", smoothRows, smoothBuild) : ""));
                Render(Path.Combine(outDir, "subdiv-level" + level + (smoothed ? "-smooth" : "") + ".png"), faces, output, simRow, cx, cy - .03f, surface - depth * .5f, c);
            }
        }
        solver.Dispose();
        return 0;
    }

    static double Ms(long t0) { return (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency; }

    static void Hand(C2FastColliders c, float cx, float cy, float z0, float travel)
    {
        for (int f = 0; f < 4; ++f)
        {
            float x = cx + (f - 1.5f) * .019f, y = cy, z = z0 - travel;
            for (int s = 0; s < 3; ++s) { float y1 = y - Lengths[s]; c.AddCapsule(x, y, z, x, y1, z, Radii[s]); y = y1; }
        }
    }

    static float Inside(float[] q, int k, float px, float py, float pz)
    {
        int b = k * 7; float abx = q[b + 3] - q[b], aby = q[b + 4] - q[b + 1], abz = q[b + 5] - q[b + 2];
        float apx = px - q[b], apy = py - q[b + 1], apz = pz - q[b + 2];
        float ab2 = abx * abx + aby * aby + abz * abz;
        float u = ab2 > 1e-12f ? (apx * abx + apy * aby + apz * abz) / ab2 : 0f; u = u < 0 ? 0 : u > 1 ? 1 : u;
        float dx = apx - abx * u, dy = apy - aby * u, dz = apz - abz * u;
        return q[b + 6] - (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    static void Normal(int[] f, int t, float[] v, out float nx, out float ny, out float nz)
    {
        int a = f[t] * 3, b = f[t + 1] * 3, c = f[t + 2] * 3;
        float e1x = v[b] - v[a], e1y = v[b + 1] - v[a + 1], e1z = v[b + 2] - v[a + 2], e2x = v[c] - v[a], e2y = v[c + 1] - v[a + 1], e2z = v[c + 2] - v[a + 2];
        nx = e1y * e2z - e1z * e2y; ny = e1z * e2x - e1x * e2z; nz = e1x * e2y - e1y * e2x;
        float l = (float)Math.Sqrt(nx * nx + ny * ny + nz * nz); if (l > 0) { nx /= l; ny /= l; nz /= l; }
    }

    // Angles between neighbouring face normals, over faces within 1.5 cm of a finger.
    static void Crease(int[] f, float[] v, bool[] sim, C2FastColliders caps, out float worst, out float mean)
    {
        var edges = new Dictionary<long, int>(); worst = 0; double sum = 0; int count = 0;
        for (int t = 0; t < f.Length; t += 3)
        {
            if (!sim[f[t]] || !sim[f[t + 1]] || !sim[f[t + 2]]) continue;
            int a0 = f[t] * 3; float near = float.MinValue;
            for (int k = 0; k < caps.CapsuleCount; ++k) near = Math.Max(near, Inside(caps.Capsules, k, v[a0], v[a0 + 1], v[a0 + 2]));
            if (near < -.015f) continue;
            for (int j = 0; j < 3; ++j)
            {
                int a = f[t + j], b = f[t + (j + 1) % 3]; long key = ((long)Math.Min(a, b) << 32) | (uint)Math.Max(a, b);
                int other;
                if (edges.TryGetValue(key, out other))
                {
                    float n1x, n1y, n1z, n2x, n2y, n2z; Normal(f, t, v, out n1x, out n1y, out n1z); Normal(f, other, v, out n2x, out n2y, out n2z);
                    float d = Math.Max(-1f, Math.Min(1f, n1x * n2x + n1y * n2y + n1z * n2z));
                    float ang = (float)(Math.Acos(d) * 180 / Math.PI);
                    worst = Math.Max(worst, ang); sum += ang; ++count;
                }
                else edges[key] = t;
            }
        }
        mean = count > 0 ? (float)(sum / count) : 0;
    }

    // Flat-shaded picture of the skin around the hand, seen from the side and front
    // (camera up and to the right of the breast), with the fingers hidden so the dent shows.
    static void Render(string path, int[] f, float[] v, bool[] sim, float cx, float cy, float cz, C2FastColliders caps)
    {
        const int W = 640, H = 640; float scale = W / .12f;
        // View basis: looking from (+x, +y, +z) toward the hand.
        float vx = .55f, vy = .35f, vz = .76f; { float l = (float)Math.Sqrt(vx * vx + vy * vy + vz * vz); vx /= l; vy /= l; vz /= l; }
        float rx = vz, ry = 0, rz = -vx; { float l = (float)Math.Sqrt(rx * rx + rz * rz); rx /= l; rz /= l; }
        float ux = vy * rz - vz * ry, uy = vz * rx - vx * rz, uz = vx * ry - vy * rx;
        float[] zb = new float[W * H]; for (int i = 0; i < zb.Length; ++i) zb[i] = float.MinValue;
        var bmp = new Bitmap(W, H, PixelFormat.Format24bppRgb);
        using (var gr = Graphics.FromImage(bmp)) gr.Clear(Color.FromArgb(40, 40, 46));
        float lx = .3f, ly = .6f, lz = .74f;
        for (int t = 0; t < f.Length; t += 3)
        {
            if (!sim[f[t]] || !sim[f[t + 1]] || !sim[f[t + 2]]) continue;
            float nx, ny, nz; Normal(f, t, v, out nx, out ny, out nz);
            float shade = Math.Max(0f, nx * lx + ny * ly + nz * lz) * .8f + .2f;
            Color col = Color.FromArgb((int)(240 * shade), (int)(196 * shade), (int)(178 * shade));
            float[] sx = new float[3], sy = new float[3], sd = new float[3];
            for (int j = 0; j < 3; ++j)
            {
                int a = f[t + j] * 3; float px = v[a] - cx, py = v[a + 1] - cy, pz = v[a + 2] - cz;
                sx[j] = W * .5f + (px * rx + py * ry + pz * rz) * scale; sy[j] = H * .5f - (px * ux + py * uy + pz * uz) * scale; sd[j] = px * vx + py * vy + pz * vz;
            }
            int x0 = Math.Max(0, (int)Math.Floor(Math.Min(sx[0], Math.Min(sx[1], sx[2])))), x1 = Math.Min(W - 1, (int)Math.Ceiling(Math.Max(sx[0], Math.Max(sx[1], sx[2]))));
            int y0 = Math.Max(0, (int)Math.Floor(Math.Min(sy[0], Math.Min(sy[1], sy[2])))), y1 = Math.Min(H - 1, (int)Math.Ceiling(Math.Max(sy[0], Math.Max(sy[1], sy[2]))));
            float area = (sx[1] - sx[0]) * (sy[2] - sy[0]) - (sx[2] - sx[0]) * (sy[1] - sy[0]); if (Math.Abs(area) < 1e-6f) continue;
            for (int y = y0; y <= y1; ++y) for (int x = x0; x <= x1; ++x)
            {
                float px = x + .5f, py = y + .5f;
                float w0 = ((sx[1] - px) * (sy[2] - py) - (sx[2] - px) * (sy[1] - py)) / area;
                float w1 = ((sx[2] - px) * (sy[0] - py) - (sx[0] - px) * (sy[2] - py)) / area;
                float w2 = 1 - w0 - w1; if (w0 < 0 || w1 < 0 || w2 < 0) continue;
                float d = w0 * sd[0] + w1 * sd[1] + w2 * sd[2];
                if (d <= zb[y * W + x]) continue; zb[y * W + x] = d; bmp.SetPixel(x, y, col);
            }
        }
        bmp.Save(path, ImageFormat.Png); bmp.Dispose();
    }
}
