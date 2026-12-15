using System;
using System.Collections.Generic;
using System.IO;
using StudioSoftBody;

// Hands must never sink into the breast. A hand of four finger chains (three capsules each,
// measured radii of a male hand) presses into the front of the left breast, and the skin must
// stay under every finger: no skin may close over a finger between it and the direction it came
// from. Scenarios: a slow press, a fast press, a hand placed deep in one frame (a Studio pose
// change), and an oblique slide. Reports per scenario: fingers covered by skin (rays from the
// finger axis back toward the approach side that hit the skin), the deepest covered point, and
// the deepest skin vertex inside a finger.
// Usage: FingerHarness.exe <bank.bin> <reference.mesh> [depth_m=0.03]
static class FingerHarness
{
    static float[] rest; static int[] tris; static C2PreparedNativeBank bank;
    static C2PreparedNativeBank.SolverRegion[] regions;
    static float[] refs;

    static int Main(string[] args)
    {
        bank = C2PreparedNativeBank.Load(Path.GetFullPath(args[0]));
        using (BinaryReader r = new BinaryReader(File.OpenRead(args[1])))
        {
            int n = r.ReadInt32(), t = r.ReadInt32();
            rest = new float[n * 3]; for (int i = 0; i < n * 3; ++i) rest[i] = r.ReadSingle();
            tris = new int[t]; for (int i = 0; i < t; ++i) tris[i] = r.ReadInt32();
        }
        float depth = args.Length > 2 ? float.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture) : .03f;
        {
            var ci = System.Globalization.CultureInfo.InvariantCulture; string e;
            if ((e = Environment.GetEnvironmentVariable("OUTCUR")) != null) C2FastSoftSolver.OutwardFromCurrent = e == "1";
            if ((e = Environment.GetEnvironmentVariable("CAPONE")) != null) C2FastSoftSolver.CapsuleOneSided = e == "1";
            if ((e = Environment.GetEnvironmentVariable("FACES")) != null) C2FastSoftSolver.CapsuleFaces = e != "0";
            if ((e = Environment.GetEnvironmentVariable("UNWRAP")) != null) C2FastSoftSolver.UnwrapStep = float.Parse(e, ci);
            if ((e = Environment.GetEnvironmentVariable("FCORNER")) != null) C2FastSoftSolver.FaceCornerSkip = float.Parse(e, ci);
            if ((e = Environment.GetEnvironmentVariable("FBAND")) != null) C2FastSoftSolver.FaceDeadBand = float.Parse(e, ci);
            if ((e = Environment.GetEnvironmentVariable("FRELAX")) != null) C2FastSoftSolver.FaceRelax = float.Parse(e, ci);
            if ((e = Environment.GetEnvironmentVariable("FACESALL")) != null) C2FastSoftSolver.FacesLastPassOnly = e != "1";
            if ((e = Environment.GetEnvironmentVariable("PREACH")) != null) C2FastSoftSolver.PrimitiveReach = float.Parse(e, ci);
            if ((e = Environment.GetEnvironmentVariable("ONESIDEDR")) != null) C2FastSoftSolver.OneSidedMaxRadius = float.Parse(e, ci);
            Palm = Environment.GetEnvironmentVariable("PALM") == "1"; int.TryParse(Environment.GetEnvironmentVariable("PALM"), out PalmKind);
            Mesh = Environment.GetEnvironmentVariable("SDF") == "1";
        }
        regions = bank.SolverRegions();
        refs = new float[bank.NodeCount * 3];
        if (!bank.TryBindNodesInto(rest, refs)) { Console.WriteLine("bind failed"); return 1; }
        // Simulated skin triangles.
        int[] ids = bank.SimulatedSourceVertexIds();
        bool[] sim = new bool[rest.Length / 3]; foreach (int id in ids) sim[id] = true;
        var skin = new List<int>();
        for (int q = 0; q + 2 < tris.Length; q += 3) if (sim[tris[q]] && sim[tris[q + 1]] && sim[tris[q + 2]]) { skin.Add(tris[q]); skin.Add(tris[q + 1]); skin.Add(tris[q + 2]); }
        skinTris = skin.ToArray(); skinIds = ids; skinNodes = bank.SimulatedSourceVertexNodes(ids);
        {
            var outer = new List<int>();
            foreach (var g in regions)
            {
                var faces = new Dictionary<long, int[]>(); int[] t = g.Tets;
                int[][] fi = { new[] { 0, 1, 2 }, new[] { 0, 1, 3 }, new[] { 0, 2, 3 }, new[] { 1, 2, 3 } };
                for (int q = 0; q < t.Length; q += 4)
                    foreach (int[] f in fi)
                    {
                        int[] v = { t[q + f[0]], t[q + f[1]], t[q + f[2]] }; Array.Sort(v);
                        long key = ((long)v[0] * 100000 + v[1]) * 100000 + v[2];
                        if (faces.ContainsKey(key)) faces.Remove(key); else faces[key] = v;
                    }
                foreach (int[] v in faces.Values) { outer.Add(g.Offset + v[0]); outer.Add(g.Offset + v[1]); outer.Add(g.Offset + v[2]); }
            }
            nodeTris = outer.ToArray();
        }
        int fails = 0;
        fails += Run("slow press (1 s)", depth, 60, 0f, 0f);
        fails += Run("fast press (0.15 s)", depth, 9, 0f, 0f);
        fails += Run("placed deep in one frame", depth, 1, 0f, 0f);
        fails += Run("press then slide down 3 cm", depth, 30, -.03f, 0f);
        fails += Run("oblique press (45 deg)", depth, 30, 0f, 1f);
        Console.WriteLine(fails == 0 ? "PASS" : "FAIL " + fails);
        return fails == 0 ? 0 : 1;
    }

    static int[] skinTris, skinIds, nodeTris, skinNodes;
    static float[] jitterNow, jitterPrev, nodePrev;
    static float Sq3(float[] a, float[] b, int i) { float x = a[i * 3] - b[i * 3], y = a[i * 3 + 1] - b[i * 3 + 1], z = a[i * 3 + 2] - b[i * 3 + 2]; return x * x + y * y + z * z; }

    // Hand: four fingers pointing down (-y), side by side along x, pressing toward -z.
    // FIT=1: fingers as Studio fits them to the skin, thinner toward the tip and ending at it.
    static readonly bool Fit = Environment.GetEnvironmentVariable("FIT") != null; static readonly float[] FitStart = Fits(0), FitEnd = Fits(3), FitLast = Fits(6); // FIT="start radii of the 3 bones, end radii, tip shortened by" in mm
    static float[] Fits(int at) { string e = Environment.GetEnvironmentVariable("FIT"); if (e == null) return new float[3]; string[] p = (e.Length < 3 ? "9.6 6.7 5.2 6.4 5.6 4.4 4.4" : e).Split((char)32); float[] f = new float[3]; for (int i = 0; i < 3 && at + i < p.Length; ++i) f[i] = float.Parse(p[at + i], System.Globalization.CultureInfo.InvariantCulture) * .001f; return f; }
    static readonly float[] Lengths = { .032f, .022f, .016f }, Radii = { .0085f, .0065f, .005f };

    static int Run(string name, float depth, int pressFrames, float slideY, float oblique)
    {
        var p = new C2FastSoftParams { GoalFrequency = 1.8f, GoalDampingRatio = .55f, Support = .25f, CoreSupport = .5f, Elasticity = 2f,
            DampingRate = 4f, GravityScale = .67f, MaxDeviation = .16f, BulkFreedom = .95f, DeformationOnly = true, Separation = true, SeparationGap = .005f, SeparationStrength = 1f };
        var solver = new C2FastSoftSolver(regions, bank.NodeCount, false);
        var c = new C2FastColliders(); mc = Mesh ? new C2FastColliders() : c; prevPose = null;
        // Front of the left breast: its tip, then the hand centred 2 cm above it.
        var g = regions[0]; int tip = g.Offset; float best = float.MinValue;
        for (int i = 0; i < g.NodeCount; ++i) { int n = g.Offset + i; if (refs[n * 3 + 2] > best) { best = refs[n * 3 + 2]; tip = n; } }
        float cx = refs[tip * 3], cy = refs[tip * 3 + 1] + .02f;
        { string e = Environment.GetEnvironmentVariable("SHIFT"); if (e != null) { string[] w = e.Split((char)32); cx += float.Parse(w[0]) * .001f; cy += float.Parse(w[1]) * .001f; } } // whole mm, the hand somewhere else
        // Surface z under the hand: the most forward node near each finger line.
        float surface = float.MinValue;
        for (int i = 0; i < g.NodeCount; ++i)
        {
            int n = (g.Offset + i) * 3;
            if (Math.Abs(refs[n] - cx) < .03f && refs[n + 1] < cy + .005f && refs[n + 1] > cy - .07f) surface = Math.Max(surface, refs[n + 2]);
        }
        // Direction of approach: -z, or tilted down by 45 degrees.
        float dz = -1f, dy = 0f;
        if (oblique > 0) { dz = -.7071f; dy = -.7071f; }
        float start = .012f, total = start + depth;
        const float dt = 1f / 60f;
        int settle = 20, hold = 60, slideFrames = slideY != 0 ? 40 : 0;
        float worstCover = 0, worstInside = 0; int covered = 0, samples = 0, nodeCovered = 0;
        long stepTicks = 0; int stepFrames = 0; float jitterMax = 0; int jitterCount = 0; float nodeJitter = 0; string nodeJitterNote = "";
        for (int frame = 0; frame < settle + pressFrames + slideFrames + hold; ++frame)
        {
            float travel = frame < settle ? 0f : Math.Min(1f, (frame - settle + 1) / (float)pressFrames) * total;
            float slide = slideFrames > 0 ? Math.Max(0f, Math.Min(1f, (frame - settle - pressFrames) / (float)slideFrames)) * slideY : 0f;
            c.Clear(); mc.Clear();
            Hand(c, cx, cy + slide, surface + start, travel, dy, dz, slide);
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            solver.Step(refs, dt, p, c, false);
            if (frame >= settle) { stepTicks += System.Diagnostics.Stopwatch.GetTimestamp() - t0; ++stepFrames; }
            // Jitter: the hand is still during the last 40 frames of the hold, so the visible skin
            // must be still too. Frame-to-frame skin motion there is twitching.
            int last = settle + pressFrames + slideFrames + hold;
            if (frame >= last - 41)
            {
                if (jitterNow == null || jitterNow.Length != rest.Length) { jitterNow = new float[rest.Length]; jitterPrev = new float[rest.Length]; }
                bank.TryTransferInto(rest, refs, solver.Positions, jitterNow);
                if (Environment.GetEnvironmentVariable("NOSKIN") == null) { solver.ProjectSkinOnCapsules(jitterNow, skinIds, skinNodes, c, .00125f); }
                if (frame >= last - 40)
                    foreach (int id in skinIds)
                    {
                        int a = id * 3; float mx = jitterNow[a] - jitterPrev[a], my = jitterNow[a + 1] - jitterPrev[a + 1], mz = jitterNow[a + 2] - jitterPrev[a + 2];
                        float m = (float)Math.Sqrt(mx * mx + my * my + mz * mz);
                        if (m > jitterMax) jitterMax = m;
                        if (m > .0005f) ++jitterCount;
                    }
                if (Environment.GetEnvironmentVariable("JFRAMES") != null && frame >= last - 40)
                { float fm = 0; foreach (int id in skinIds) { int q = id * 3; float mx = jitterNow[q] - jitterPrev[q], my = jitterNow[q + 1] - jitterPrev[q + 1], mz = jitterNow[q + 2] - jitterPrev[q + 2]; fm = Math.Max(fm, mx * mx + my * my + mz * mz); } Console.Write((1000 * Math.Sqrt(fm)).ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + (frame == last - 1 ? "\n" : " ")); }
                float[] sw = jitterPrev; jitterPrev = jitterNow; jitterNow = sw;
                // Nodes: the one that moves most, and where it is relative to the fingers.
                float[] xs = solver.Positions;
                if (nodePrev == null || nodePrev.Length != xs.Length) nodePrev = new float[xs.Length];
                if (frame >= last - 40)
                    for (int nd = 0; nd < xs.Length / 3; ++nd)
                    {
                        float mx = xs[nd * 3] - nodePrev[nd * 3], my = xs[nd * 3 + 1] - nodePrev[nd * 3 + 1], mz = xs[nd * 3 + 2] - nodePrev[nd * 3 + 2];
                        float m = (float)Math.Sqrt(mx * mx + my * my + mz * mz);
                        if (m > nodeJitter)
                        {
                            nodeJitter = m; float bestGap = 9; int bk = -1;
                            for (int k = 0; k < mc.CapsuleCount; ++k) { float gin = -Inside(mc.Capsules, k, xs[nd * 3], xs[nd * 3 + 1], xs[nd * 3 + 2]); if (gin < bestGap) { bestGap = gin; bk = k; } }
                            nodeJitterNote = string.Format("node {0} moved {1:F2} mm, nearest finger {2} seg {3} surface gap {4:F1} mm, rest-to-now {5:F1} mm, frame {6}",
                                nd, m * 1000, bk / 3, bk % 3, bestGap * 1000, 1000 * (float)Math.Sqrt(Sq3(xs, refs, nd)), frame);
                        }
                    }
                string tr = Environment.GetEnvironmentVariable("TRACE");
                if (tr != null && frame >= last - 12) { int nd = int.Parse(tr); float mx = xs[nd * 3] - nodePrev[nd * 3], my = xs[nd * 3 + 1] - nodePrev[nd * 3 + 1], mz = xs[nd * 3 + 2] - nodePrev[nd * 3 + 2]; Console.WriteLine(string.Format("      frame {0}: node {1} moved {2:F2} {3:F2} {4:F2} mm, contacts {5}, substeps {6}", frame, nd, mx * 1000, my * 1000, mz * 1000, solver.LastContacts, solver.LastSubsteps)); }
                Array.Copy(xs, nodePrev, xs.Length);
            }
        }
        Console.WriteLine(string.Format("    jitter (hand still, 40 frames): largest skin move per frame {0:F2} mm, moves over 0.5 mm {1}", jitterMax * 1000, jitterCount));
        if (Environment.GetEnvironmentVariable("JDIAG") != null) Console.WriteLine("    worst " + nodeJitterNote);
        float[] output = new float[rest.Length];
        bank.TryTransferInto(rest, refs, solver.Positions, output);
        long s0 = System.Diagnostics.Stopwatch.GetTimestamp();
        if (Environment.GetEnvironmentVariable("NOSKIN") == null) { solver.ProjectSkinOnCapsules(output, skinIds, skinNodes, c, .00125f); }
        double skinMs = (System.Diagnostics.Stopwatch.GetTimestamp() - s0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        // Coverage: from points on each finger axis, back toward the approach side.
        for (int k = 0; k < mc.CapsuleCount; ++k)
        {
            int b = k * 7; float[] q = mc.Capsules;
            for (int s = 0; s <= 4; ++s)
            {
                float u = s / 4f;
                float px = q[b] + u * (q[b + 3] - q[b]), py = q[b + 1] + u * (q[b + 4] - q[b + 1]), pz = q[b + 2] + u * (q[b + 5] - q[b + 2]);
                float hit = Ray(skinTris, output, px, py, pz, 0f, -dy, -dz, .08f);
                { float nh = Ray(nodeTris, solver.Positions, px, py, pz, 0f, -dy, -dz, .08f); if (nh >= 0) { ++nodeCovered; if (Environment.GetEnvironmentVariable("NDIAG") != null) Console.WriteLine(string.Format("    node cover: finger {0} segment {1} u {2:F2} at {3:F1} mm", k / 3, k % 3, u, nh * 1000)); } }
                ++samples;
                if (hit >= 0)
                {
                    ++covered; worstCover = Math.Max(worstCover, hit);
                    if (Environment.GetEnvironmentVariable("DIAG") != null)
                        { float chest = float.MaxValue; foreach (var rg in regions) for (int pi = 0; pi < rg.Pins.Length; ++pi) { int n = (rg.Offset + rg.Pins[pi]) * 3; if (Math.Abs(refs[n] - px) < .012f && Math.Abs(refs[n + 1] - py) < .012f) chest = Math.Min(chest, refs[n + 2]); } Console.WriteLine(string.Format("    covered: finger {0} segment {1} u {2:F2} skin {3:F1} mm in front; axis z {4:F3}, chest wall (pinned) z nearby {5:F3}", k / 3, k % 3, u, hit * 1000, pz, chest)); }
                }
            }
        }
        foreach (int id in skinIds)
        {
            int a = id * 3;
            for (int k = 0; k < mc.CapsuleCount; ++k)
            {
                float d = Inside(mc.Capsules, k, output[a], output[a + 1], output[a + 2]);
                if (d > worstInside) worstInside = d;
                if (d > .0015f && Environment.GetEnvironmentVariable("IDIAG") != null)
                {
                    int b = k * 7; float ax = mc.Capsules[b], ay = mc.Capsules[b + 1], az = mc.Capsules[b + 2], bx = mc.Capsules[b + 3], by = mc.Capsules[b + 4], bz = mc.Capsules[b + 5];
                    float abx = bx - ax, aby = by - ay, abz = bz - az, ab2 = abx * abx + aby * aby + abz * abz; float u = ((output[a] - ax) * abx + (output[a + 1] - ay) * aby + (output[a + 2] - az) * abz) / ab2;
                    string sd = "";
                    for (int q = 0; q < c.SdfCount; ++q) { int pa = q * 12; float[] R = c.SdfPose; float rx = output[a] - R[pa + 9], ry = output[a + 1] - R[pa + 10], rz = output[a + 2] - R[pa + 11]; float dd, gx, gy, gz; bool okS = c.Sdfs[q].Sample(R[pa] * rx + R[pa + 3] * ry + R[pa + 6] * rz, R[pa + 1] * rx + R[pa + 4] * ry + R[pa + 7] * rz, R[pa + 2] * rx + R[pa + 5] * ry + R[pa + 8] * rz, out dd, out gx, out gy, out gz); if (okS && dd < .01f) sd += string.Format(" sdf{0}={1:F1}mm", q, dd * 1000); }
                    Console.WriteLine(string.Format("      inside {0:F1} mm: finger {1} segment {2} along {3:F2};{4}", d * 1000, k / 3, k % 3, u, sd));
                    int nodeOf = -1; for (int z = 0; z < skinIds.Length; ++z) if (skinIds[z] == id) nodeOf = skinNodes[z]; Console.WriteLine("      its node " + nodeOf);
                }
            }
        }
        bool ok = covered == 0 && worstInside < .0015f;
        Console.WriteLine(string.Format("{0,-28} depth {1:F0} mm: finger axis points covered by skin {2}/{3} (by node surface {8}), deepest cover {4:F1} mm, deepest skin inside a finger {5:F1} mm, contacts {6} -> {7}",
            name, depth * 1000, covered, samples, worstCover * 1000, worstInside * 1000, solver.LastContacts, ok ? "ok" : "BURIED", nodeCovered));
        Console.WriteLine(string.Format("    timing: {0:F2} ms per frame in contact (physics), skin projection {1:F2} ms", stepTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency / Math.Max(1, stepFrames), skinMs));
        solver.Dispose();
        return ok ? 0 : 1;
    }

    // Fingers start `start` in front of the surface and move `travel` along (0, dy, dz).
    // PALM=1: a palm capsule above the fingers as Studio measures it (wrist to middle knuckle,
    // radius 16.5 mm, over the 12 mm finger limit), so a placed hand is tested whole.
    static bool Palm; static int PalmKind;
    // SDF=1: the fingers as meshes (detailed fingers: distance fields, one-sided hand contact) instead
    // of capsules; the capsules are kept apart (mc) for the measurements only.
    static bool Mesh; static C2FastColliders mc; static float[] prevPose; static C2FastSdf[] segSdf;
    static C2FastSdf CapsuleSdf(float half, float r)
    {
        var v = new List<float>(); var t = new List<int>(); int lon = 16, lat = 6;
        // rings: bottom cap, top cap; y from -half-r to half+r
        var rings = new List<float[]>(); // y, radius
        for (int i = 0; i <= lat; ++i) { double a = -Math.PI / 2 + Math.PI / 2 * i / lat; rings.Add(new[] { (float)(-half + r * Math.Sin(a)), (float)(r * Math.Cos(a)) }); }
        for (int i = 0; i <= lat; ++i) { double a = Math.PI / 2 * i / lat; rings.Add(new[] { (float)(half + r * Math.Sin(a)), (float)(r * Math.Cos(a)) }); }
        for (int i = 0; i < rings.Count; ++i) for (int j = 0; j < lon; ++j) { double a = 2 * Math.PI * j / lon; v.Add((float)(rings[i][1] * Math.Cos(a))); v.Add(rings[i][0]); v.Add((float)(rings[i][1] * Math.Sin(a))); }
        for (int i = 0; i + 1 < rings.Count; ++i) for (int j = 0; j < lon; ++j)
        { int a = i * lon + j, b = i * lon + (j + 1) % lon, cc = (i + 1) * lon + j, d = (i + 1) * lon + (j + 1) % lon; t.Add(a); t.Add(cc); t.Add(b); t.Add(b); t.Add(cc); t.Add(d); }
        return C2FastSdf.Build(v.ToArray(), t.ToArray(), .006f, .0012f, false);
    }

    static void Hand(C2FastColliders c, float cx, float cy, float z0, float travel, float dy, float dz, float slide)
    {
        // PALM=2: the man's palm as measured before 0.4.12 (a round one, knuckle height); PALM=3: the flat one
        // fitted to his skin; PALM=4: that one 12 mm thick at most, so it acts one-sided like a finger.
        if (PalmKind > 1)
        {
            float y = cy + travel * dy, z = z0 + travel * dz;
            if (PalmKind == 2) c.AddCapsule(cx, y + .061f, z + .0048f, cx, y, z + .0048f, .0165f);
            else { float w = PalmKind == 4 ? .012f : .0151f; c.AddCapsule(cx - .0031f, y + .061f, z - .0015f - (.0151f - w), cx + .0046f, y + .0042f, z - .0016f, w, .0093f); c.Widen(1, 0, 0, .0138f, .0251f); }
        }
        if (Palm) { float y = cy + travel * dy, z = z0 + travel * dz + .008f; c.AddCapsule(cx, y + .08f, z, cx, y + .005f, z, .0165f); }
        for (int f = 0; f < 4; ++f)
        {
            float x = cx + (f - 1.5f) * .019f;
            float y = cy + travel * dy, z = z0 + travel * dz;
            for (int s = 0; s < 3; ++s)
            {
                float y1 = y - Lengths[s];
                if (Fit) mc.AddCapsule(x, y, z, x, s == 2 ? y1 + FitLast[0] : y1, z, FitStart[s], FitEnd[s]); else mc.AddCapsule(x, y, z, x, y1, z, Radii[s]);
                if (Mesh)
                {
                    if (segSdf == null) { segSdf = new C2FastSdf[3]; for (int q = 0; q < 3; ++q) segSdf[q] = CapsuleSdf(Lengths[q] / 2, Radii[q]); }
                    int idx = f * 3 + s; if (prevPose == null) prevPose = new float[12 * 12];
                    float[] rot = { 1, 0, 0, 0, 1, 0, 0, 0, 1 }; float my = (y + y1) / 2;
                    float[] start = null; if (prevPose[idx * 12 + 4] == 1f) { start = new float[12]; Array.Copy(prevPose, idx * 12, start, 0, 12); }
                    c.AddSdf(segSdf[s], rot, x, my, z, start, true);
                    Array.Copy(rot, 0, prevPose, idx * 12, 9); prevPose[idx * 12 + 9] = x; prevPose[idx * 12 + 10] = my; prevPose[idx * 12 + 11] = z;
                }
                y = y1;
            }
        }
    }

    // Distance into capsule k (positive inside).
    static float Inside(float[] q, int k, float px, float py, float pz)
    {
        int b = k * 7; float abx = q[b + 3] - q[b], aby = q[b + 4] - q[b + 1], abz = q[b + 5] - q[b + 2];
        float apx = px - q[b], apy = py - q[b + 1], apz = pz - q[b + 2];
        float ab2 = abx * abx + aby * aby + abz * abz;
        float u = ab2 > 1e-12f ? (apx * abx + apy * aby + apz * abz) / ab2 : 0f; u = u < 0 ? 0 : u > 1 ? 1 : u;
        float r = q[b + 6]; if (Fit) r = C2FastColliders.Taper(abx, aby, abz, apx, apy, apz, r, FitEnd[k % 3], out u);
        float dx = apx - abx * u, dy = apy - aby * u, dz = apz - abz * u;
        return r - (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    // First skin hit along the ray within maxT, or -1.
    static float Ray(int[] skinTris, float[] v, float ox, float oy, float oz, float dx, float dy, float dz, float maxT)
    {
        float bestT = -1;
        for (int q = 0; q < skinTris.Length; q += 3)
        {
            int a = skinTris[q] * 3, b = skinTris[q + 1] * 3, cc = skinTris[q + 2] * 3;
            float e1x = v[b] - v[a], e1y = v[b + 1] - v[a + 1], e1z = v[b + 2] - v[a + 2];
            float e2x = v[cc] - v[a], e2y = v[cc + 1] - v[a + 1], e2z = v[cc + 2] - v[a + 2];
            float px = dy * e2z - dz * e2y, py = dz * e2x - dx * e2z, pz = dx * e2y - dy * e2x;
            float det = e1x * px + e1y * py + e1z * pz; if (Math.Abs(det) < 1e-12f) continue;
            float inv = 1f / det, tx = ox - v[a], ty = oy - v[a + 1], tz = oz - v[a + 2];
            float uu = (tx * px + ty * py + tz * pz) * inv; if (uu < 0 || uu > 1) continue;
            float qx = ty * e1z - tz * e1y, qy = tz * e1x - tx * e1z, qz = tx * e1y - ty * e1x;
            float vv = (dx * qx + dy * qy + dz * qz) * inv; if (vv < 0 || uu + vv > 1) continue;
            float t = (e2x * qx + e2y * qy + e2z * qz) * inv;
            if (t > 0 && t < maxT && (bestT < 0 || t < bestT)) bestT = t;
        }
        return bestT;
    }
}
