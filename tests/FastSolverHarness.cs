using System;
using System.Diagnostics;
using System.IO;
using StudioSoftBody;

// Offline check of the in-process solver on the real prepared bank.
// Usage: FastSolverHarness.exe <bank.bin> <source-native-rest.f32>
static class FastSolverHarness
{
    static float elasticity = .976f, support = 1.43f, zeta = .85f; static bool quiet;
    static void AddSphereMesh(C2FastColliders c, float cx, float cy, float cz, float r, int seg, int rings)
    {
        int b = c.VertexCount;
        for (int i = 0; i <= rings; ++i)
        {
            double th = Math.PI * i / rings;
            for (int j = 0; j < seg; ++j)
            {
                double ph = 2 * Math.PI * j / seg;
                c.AddVertex(cx + (float)(r * Math.Sin(th) * Math.Cos(ph)), cy + (float)(r * Math.Cos(th)), cz + (float)(r * Math.Sin(th) * Math.Sin(ph)));
            }
        }
        for (int i = 0; i < rings; ++i)
            for (int j = 0; j < seg; ++j)
            {
                int a = b + i * seg + j, a2 = b + i * seg + (j + 1) % seg, d = b + (i + 1) * seg + j, d2 = b + (i + 1) * seg + (j + 1) % seg;
                // Unity-style winding: (b-a)x(c-a) points outward.
                c.AddTriangle(a, a2, d); c.AddTriangle(a2, d2, d);
            }
    }

    static readonly float[] Identity = { 1, 0, 0, 0, 1, 0, 0, 0, 1 };
    // Dense mesh path relative to the tip: 11.5-12 s from 3cm in front to 1cm behind it, then 6cm sideways.
    static void MeshPath(float t, out float x, out float z)
    {
        float u = Math.Max(0f, Math.Min(1f, (t - 11.5f) / .5f)), w = Math.Max(0f, Math.Min(1f, (t - 12f) / 1.5f));
        x = -.03f + .06f * w; z = .04f - .05f * u;
    }
    static int Main(string[] args)
    {
        { string oe = Environment.GetEnvironmentVariable("OUTLIM"); if (oe != null) C2FastSoftSolver.OutwardLimit = float.Parse(oe, System.Globalization.CultureInfo.InvariantCulture); }
        if (Environment.GetEnvironmentVariable("ONESIDED") == "0") C2FastSoftSolver.OneSided = false;
        var bank = C2PreparedNativeBank.Load(Path.GetFullPath(args[0]));
        byte[] raw = File.ReadAllBytes(args[1]);
        float[] rest = new float[raw.Length / 4]; Buffer.BlockCopy(raw, 0, rest, 0, raw.Length);
        if (rest.Length != bank.SourceVertexCount * 3) { Console.WriteLine("source size mismatch"); return 2; }
        int failures = 0;
        if (args.Length >= 4)
        {
            elasticity = float.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture);
            support = float.Parse(args[3], System.Globalization.CultureInfo.InvariantCulture);
            if (args.Length >= 5) zeta = float.Parse(args[4], System.Globalization.CultureInfo.InvariantCulture);
            quiet = true; return Run(bank, rest, true);
        }
        foreach (bool parallel in new[] { false, true })
        {
            Console.WriteLine("== parallel=" + parallel);
            failures += Run(bank, rest, parallel);
        }
        Console.WriteLine(failures == 0 ? "ALL PASS" : failures + " FAILURES");
        return failures == 0 ? 0 : 1;
    }

    static int Run(C2PreparedNativeBank bank, float[] rest, bool parallel)
    {
        int failures = 0;
        var solver = new C2FastSoftSolver(bank.SolverRegions(), bank.NodeCount, parallel);
        var p = new C2FastSoftParams { GoalFrequency = 3.22f, GoalDampingRatio = zeta, Support = support, CoreSupport = 1.05f,
            Elasticity = elasticity, DampingRate = 8.14f, GravityScale = .67f, MaxDeviation = .0935f };
        if (Environment.GetEnvironmentVariable("NOSEP") != null) p.SeparationStrength = 0f;
        p.DeformationOnly = Environment.GetEnvironmentVariable("DEFONLY") == "1";
        var colliders = new C2FastColliders();
        float[] posed = new float[rest.Length], refs = new float[bank.NodeCount * 3], output = new float[rest.Length];
        // Breast centre for the press (mean of node rest)
        bank.TryBindNodesInto(rest, refs);
        double cx = 0, cy = 0, cz = 0; for (int i = 0; i < refs.Length; i += 3) { cx += refs[i]; cy += refs[i + 1]; cz += refs[i + 2]; }
        int nodes = refs.Length / 3; cx /= nodes; cy /= nodes; cz /= nodes;
        // Left breast front-most node
        var regions = bank.SolverRegions(); var left = regions[0];
        int tip = 0; float best = float.MinValue;
        for (int i = 0; i < left.NodeCount; ++i) { float z = refs[(left.Offset + i) * 3 + 2]; if (z > best) { best = z; tip = left.Offset + i; } }
        float tipX = refs[tip * 3], tipY = refs[tip * 3 + 1], tipZ = refs[tip * 3 + 2];
        Console.WriteLine("nodes " + nodes + ", left tip node " + tip + " at z=" + tipZ.ToString("F3"));

        var local = new C2FastColliders(); AddSphereMesh(local, 0, 0, 0, .02f, 40, 25);
        float[] lv = new float[local.VertexCount * 3]; Array.Copy(local.Vertices, lv, lv.Length);
        int[] lt = new int[local.TriangleCount * 3]; Array.Copy(local.Triangles, lt, lt.Length);
        var build = Stopwatch.StartNew(); var propSdf = C2FastSdf.Build(lv, lt); build.Stop();
        float sd, gx, gy, gz; propSdf.Sample(0, 0, 0, out sd, out gx, out gy, out gz);
        Console.WriteLine("prop distance grid: " + local.TriangleCount + " triangles, " + propSdf.Nx + "x" + propSdf.Ny + "x" + propSdf.Nz + " built in " + build.ElapsedMilliseconds + " ms; centre " + (sd * 1000).ToString("F1") + "mm");
        if (sd > -.015f) { Console.WriteLine("FAIL: grid sign/inside wrong"); failures++; }
        const float dt = 1f / 60f; var times = new System.Collections.Generic.List<double>(); var meshTimes = new System.Collections.Generic.List<double>(); double meshPenetration = 0;
        double maxDev = 0, maxJiggle = 0; bool nan = false;
        float settleDev = 0, pressDepth = 0, releaseResidual = 0;
        for (int frame = 0; frame < 1080; ++frame)
        {
            float t = frame * dt;
            // Motion: 0-3s still, 3-5s vertical bounce 6cm at 2.5 Hz, 5-8s still, 8-11s press sphere, 11-15s release.
            float oy = t >= 3 && t < 5 ? .06f * (float)Math.Sin(2 * Math.PI * 2.5 * (t - 3)) : 0f;
            for (int i = 0; i < rest.Length; i += 3) { posed[i] = rest[i]; posed[i + 1] = rest[i + 1] + oy; posed[i + 2] = rest[i + 2]; }
            colliders.Clear();
            if (t >= 8 && t < 10)
            {
                // Sphere r=4cm pushing 3cm into the left tip along -z.
                float depth = Math.Min(1f, (t - 8) / .5f) * .03f;
                colliders.AddSphere(tipX, tipY, tipZ + .04f - depth, .04f);
            }
            if (t >= 11.5f && t < 13.5f)
            {
                // Dense closed mesh (UV sphere r=2cm, ~2000 triangles) that comes in from the front,
                // presses 3cm into the left tip and then slides 6cm sideways across it. (0.3.6:
                // a prop that appears inside the breast is ignored there, so it must come from outside.)
                float sx0, sz0; MeshPath(t, out sx0, out sz0);
                float sx1, sz1; MeshPath(Math.Max(11.5f, t - dt), out sx1, out sz1);
                colliders.AddSdf(propSdf, Identity, tipX + sx0, tipY, tipZ + sz0, new float[] { 1, 0, 0, 0, 1, 0, 0, 0, 1, tipX + sx1, tipY, tipZ + sz1 });
            }
            colliders.BuildGrid(-.3f, .9f, -.2f, .3f, 1.5f, .4f);
            bank.TryBindNodesInto(posed, refs);
            var sw = Stopwatch.StartNew();
            solver.Step(refs, dt, p, colliders, false);
            if (!bank.TryTransferInto(posed, refs, solver.Positions, output)) { Console.WriteLine("transfer failed frame " + frame); failures++; break; }
            sw.Stop(); if (frame > 30) times.Add(sw.Elapsed.TotalMilliseconds);
            float[] x = solver.Positions;
            double frameMax = 0;
            for (int i = 0; i < x.Length; ++i) { if (float.IsNaN(x[i]) || float.IsInfinity(x[i])) nan = true; }
            for (int i = 0; i < x.Length; i += 3)
            {
                double dx = x[i] - refs[i], dy = x[i + 1] - refs[i + 1], dz = x[i + 2] - refs[i + 2];
                frameMax = Math.Max(frameMax, Math.Sqrt(dx * dx + dy * dy + dz * dz));
            }
            maxDev = Math.Max(maxDev, frameMax);
            if (t >= 3 && t < 5.5) maxJiggle = Math.Max(maxJiggle, frameMax);
            if (Math.Abs(t - 2.95f) < dt / 2) settleDev = (float)frameMax;
            if (Math.Abs(t - 9.9f) < dt / 2) pressDepth = refs[tip * 3 + 2] - x[tip * 3 + 2];
            if (frame == 1079) releaseResidual = (float)frameMax;
            if (t >= 11.6f && t < 13.5f)
            {
                meshTimes.Add(sw.Elapsed.TotalMilliseconds);
                float mxo, mzo; MeshPath(t, out mxo, out mzo);
                for (int i = 0; i < x.Length; i += 3)
                {
                    double dx = x[i] - (tipX + mxo), dy = x[i + 1] - tipY, dz = x[i + 2] - (tipZ + mzo);
                    double inside = .02 - Math.Sqrt(dx * dx + dy * dy + dz * dz);
                    if (inside > meshPenetration) meshPenetration = inside;
                }
            }
            if (!quiet && frame % 60 == 0) Console.WriteLine("t=" + t.ToString("F1") + "s maxdev " + (frameMax * 1000).ToString("F2") + "mm contacts " + solver.LastContacts + " substeps " + solver.LastSubsteps);
        }
        times.Sort();
        Console.WriteLine("step+transfer ms: median " + times[times.Count / 2].ToString("F2") + " p95 " + times[(int)(times.Count * .95)].ToString("F2") + " max " + times[times.Count - 1].ToString("F2"));
        Console.WriteLine("settled (still) deviation " + (settleDev * 1000).ToString("F2") + "mm; jiggle peak " + (maxJiggle * 1000).ToString("F1") + "mm; press tip depth " + (pressDepth * 1000).ToString("F1") + "mm; residual after release " + (releaseResidual * 1000).ToString("F2") + "mm; overall max " + (maxDev * 1000).ToString("F1") + "mm");
        meshTimes.Sort();
        Console.WriteLine("dense mesh phase ms: median " + meshTimes[meshTimes.Count / 2].ToString("F2") + " max " + meshTimes[meshTimes.Count - 1].ToString("F2") + "; worst skin node inside the mesh " + (meshPenetration * 1000).ToString("F1") + "mm");
        if (meshPenetration > .004) { Console.WriteLine("FAIL: skin stays inside the dense mesh"); failures++; }
        if (nan) { Console.WriteLine("FAIL: non-finite"); failures++; }
        if (settleDev > .002f) { Console.WriteLine("FAIL: drifts while still"); failures++; }
        if (maxJiggle < .003) { Console.WriteLine("FAIL: no jiggle"); failures++; }
        if (pressDepth < .015f) { Console.WriteLine("FAIL: press did not indent"); failures++; }
        if (releaseResidual > .002f) { Console.WriteLine("FAIL: did not recover"); failures++; }
        solver.Dispose();
        return failures;
    }
}
