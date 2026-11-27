using System;
using System.Diagnostics;
using System.IO;
using StudioSoftBody;

// Cost of contact with another character's body (a deforming triangle mesh), per frame:
// building the collision triangles (transform + box filter, like C2FastSoftBackend.BuildColliders),
// the grid, and the solver step with its candidate search. The "body" is a dense ellipsoid
// (about the size of a chest, ~35k triangles in total) that comes in from the front, presses
// the left breast and sways, re-sent every frame as a deforming mesh.
// Usage: MeshPerfHarness.exe <bank.bin> <source-native-rest.f32> [pad_m=0.124] [rings=120]
static class MeshPerfHarness
{
    static int Main(string[] args)
    {
        var ci = System.Globalization.CultureInfo.InvariantCulture;
        { string mc = Environment.GetEnvironmentVariable("MAXCAND"); if (mc != null) C2FastSoftSolver.MaxCandidates = int.Parse(mc); }
        var bank = C2PreparedNativeBank.Load(Path.GetFullPath(args[0]));
        byte[] raw = File.ReadAllBytes(args[1]);
        float[] rest = new float[raw.Length / 4]; Buffer.BlockCopy(raw, 0, rest, 0, raw.Length);
        float pad = args.Length > 2 ? float.Parse(args[2], ci) : .124f;
        int rings = args.Length > 3 ? int.Parse(args[3], ci) : 120;
        var regions = bank.SolverRegions(); var left = regions[0];
        float[] refs = new float[bank.NodeCount * 3];
        bank.TryBindNodesInto(rest, refs);
        int tip = 0; float best = float.MinValue;
        for (int i = 0; i < left.NodeCount; ++i) { float z = refs[(left.Offset + i) * 3 + 2]; if (z > best) { best = z; tip = left.Offset + i; } }
        float TX = refs[tip * 3], TY = refs[tip * 3 + 1], TZ = refs[tip * 3 + 2];
        // Ellipsoid "chest" 36 x 30 x 20 cm.
        int seg = rings * 2;
        var lv = new float[(rings + 1) * seg * 3]; var lt = new int[rings * seg * 6]; int nt = 0;
        for (int i = 0; i <= rings; ++i) for (int j = 0; j < seg; ++j)
        {
            double th = Math.PI * i / rings, ph = 2 * Math.PI * j / seg; int a = (i * seg + j) * 3;
            lv[a] = (float)(.18 * Math.Sin(th) * Math.Cos(ph)); lv[a + 1] = (float)(.15 * Math.Cos(th)); lv[a + 2] = (float)(.10 * Math.Sin(th) * Math.Sin(ph));
        }
        for (int i = 0; i < rings; ++i) for (int j = 0; j < seg; ++j)
        {
            int a = i * seg + j, b = i * seg + (j + 1) % seg, d = (i + 1) * seg + j, e = (i + 1) * seg + (j + 1) % seg;
            lt[nt++] = a; lt[nt++] = b; lt[nt++] = d; lt[nt++] = b; lt[nt++] = e; lt[nt++] = d;
        }
        Console.WriteLine("body mesh " + lv.Length / 3 + " vertices, " + nt / 3 + " triangles; box pad " + (pad * 1000).ToString("F0") + "mm");
        var p = new C2FastSoftParams { GoalFrequency = 1.8f, GoalDampingRatio = .55f, Support = .25f, CoreSupport = .5f, Elasticity = .35f,
            DampingRate = 4f, GravityScale = .67f, MaxDeviation = .0935f, BulkFreedom = .92f, DeformationOnly = true };
        var solver = new C2FastSoftSolver(regions, bank.NodeCount, true);
        var c = new C2FastColliders();
        int[] remap = new int[lv.Length / 3];
        var swB = new Stopwatch(); var swG = new Stopwatch(); var swS = new Stopwatch();
        int frames = 0, kept = 0, maxContacts = 0; double worst = 0;
        const float dt = 1f / 60f;
        for (int frame = 0; frame < 300; ++frame)
        {
            float t = frame * dt;
            // Centre: starts 4 cm clear in front of the nipple, presses 4 cm in, then sways.
            float press = Math.Min(1f, t / 1.5f) * .08f;
            float cx = TX + .03f * (float)Math.Sin(t * 3), cy = TY, cz = TZ + .10f + .04f - press;
            float minX = float.MaxValue, minY = float.MaxValue, minZ = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue, maxZ = float.MinValue;
            var sw = Stopwatch.StartNew();
            swB.Start();
            c.Clear();
            for (int i = 0; i < refs.Length; i += 3)
            {
                minX = Math.Min(minX, refs[i]); maxX = Math.Max(maxX, refs[i]); minY = Math.Min(minY, refs[i + 1]); maxY = Math.Max(maxY, refs[i + 1]);
                minZ = Math.Min(minZ, refs[i + 2]); maxZ = Math.Max(maxZ, refs[i + 2]);
            }
            minX -= pad; minY -= pad; minZ -= pad; maxX += pad; maxY += pad; maxZ += pad;
            int count = lv.Length / 3; for (int i = 0; i < count; ++i) remap[i] = -1;
            for (int q = 0; q < nt; q += 3)
            {
                int a = lt[q], b = lt[q + 1], d = lt[q + 2];
                float ax = lv[a * 3] + cx, ay = lv[a * 3 + 1] + cy, az = lv[a * 3 + 2] + cz;
                float bx = lv[b * 3] + cx, by = lv[b * 3 + 1] + cy, bz = lv[b * 3 + 2] + cz;
                float dx = lv[d * 3] + cx, dy = lv[d * 3 + 1] + cy, dz = lv[d * 3 + 2] + cz;
                if (Math.Max(ax, Math.Max(bx, dx)) < minX || Math.Min(ax, Math.Min(bx, dx)) > maxX || Math.Max(ay, Math.Max(by, dy)) < minY ||
                    Math.Min(ay, Math.Min(by, dy)) > maxY || Math.Max(az, Math.Max(bz, dz)) < minZ || Math.Min(az, Math.Min(bz, dz)) > maxZ) continue;
                if (remap[a] < 0) remap[a] = c.AddVertex(ax, ay, az);
                if (remap[b] < 0) remap[b] = c.AddVertex(bx, by, bz);
                if (remap[d] < 0) remap[d] = c.AddVertex(dx, dy, dz);
                c.AddTriangle(remap[a], remap[b], remap[d]);
            }
            swB.Stop();
            if (Environment.GetEnvironmentVariable("CAPS") != null)
            {
                // Capsule stand-in instead of the mesh: 40 capsules (a hand's fingers, forearm, torso slabs) around the same body.
                c.Clear(); int nc = int.Parse(Environment.GetEnvironmentVariable("CAPS"));
                for (int k = 0; k < nc; ++k)
                {
                    float ang = k * 6.283f / nc, ox = .12f * (float)Math.Cos(ang), oy = .10f * (float)Math.Sin(ang);
                    c.AddCapsule(cx + ox, cy + oy, cz - .10f + .02f, cx + ox * .5f, cy + oy * .5f, cz - .10f + .02f, k < 4 ? .06f : .01f);
                }
            }
            swG.Start(); c.BuildGrid(minX, minY, minZ, maxX, maxY, maxZ); swG.Stop();
            swS.Start(); solver.Step(refs, dt, p, c, false); swS.Stop();
            sw.Stop();
            if (frame >= 60) { frames++; worst = Math.Max(worst, sw.Elapsed.TotalMilliseconds); kept = Math.Max(kept, c.TriangleCount); maxContacts = Math.Max(maxContacts, solver.LastContacts); }
            if (frame < 60) { swB.Reset(); swG.Reset(); swS.Reset(); }
        }
        Console.WriteLine(string.Format(ci, "kept triangles up to {0}, contacts up to {1} | per frame: build {2:F2} ms, grid {3:F2} ms, step {4:F2} ms (physics only {5:F2}), worst frame total {6:F2} ms",
            kept, maxContacts, swB.Elapsed.TotalMilliseconds / frames, swG.Elapsed.TotalMilliseconds / frames, swS.Elapsed.TotalMilliseconds / frames, solver.LastMilliseconds, worst));
        solver.Dispose();
        return 0;
    }
}
