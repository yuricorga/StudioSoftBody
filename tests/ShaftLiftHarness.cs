using System;
using System.Globalization;
using System.IO;
using StudioSoftBody;

// A vertical shaft (capsule) pushes the left breast up from below, end first, like lifting it with
// a penis or a dildo. Live parameters (deformation-only, as in Studio). Reports, after the push and a
// hold: how far the breast rose as a whole, how far the underside around the shaft rose, and how deep
// the pocket around the shaft end is (shaft travel past first touch minus the rise around it).
// A real breast mostly lifts; this solver tended to wrap a deep pocket around the shaft instead.
// Usage: ShaftLiftHarness.exe <bank.bin> <source-native-rest.f32>
// Env: LIFTS (cm list, default 3,6,9), RADIUS (m), OFFSET (shaft position from under the tip, m back),
//      BULK FREQ ELAST SUPPORT MAXDEV PRESSDEV, ANGLE (deg tilt toward the body)
static class ShaftLiftHarness
{
    static float Env(string n, float d) { string s = Environment.GetEnvironmentVariable(n); return s == null ? d : float.Parse(s, CultureInfo.InvariantCulture); }

    static int Main(string[] args)
    {
        var ci = CultureInfo.InvariantCulture;
        { string osr = Environment.GetEnvironmentVariable("ONESIDEDR"); if (osr != null) C2FastSoftSolver.OneSidedMaxRadius = float.Parse(osr, System.Globalization.CultureInfo.InvariantCulture); }
        var bank = C2PreparedNativeBank.Load(Path.GetFullPath(args[0]));
        byte[] raw = File.ReadAllBytes(args[1]);
        float[] rest = new float[raw.Length / 4]; Buffer.BlockCopy(raw, 0, rest, 0, raw.Length);
        var regions = bank.SolverRegions();
        float[] refs = new float[bank.NodeCount * 3];
        bank.TryBindNodesInto(rest, refs);
        C2FastSoftSolver.PressedDeviation = Env("PRESSDEV", C2FastSoftSolver.PressedDeviation);
        C2FastSoftSolver.CapsuleFriction = Environment.GetEnvironmentVariable("CAPFRIC") != "0";
        C2FastSoftSolver.GripMaxMu = Env("MAXMU", C2FastSoftSolver.GripMaxMu); C2FastSoftSolver.GripFrom = Env("GFROM", C2FastSoftSolver.GripFrom); C2FastSoftSolver.GripFull = Env("GFULL", C2FastSoftSolver.GripFull);
        C2FastSoftSolver.PropGrip = Env("PROPGRIP", C2FastSoftSolver.PropGrip);
        var left = regions[0];
        int tip = 0; float best = float.MinValue;
        for (int i = 0; i < left.NodeCount; ++i) { float z = refs[(left.Offset + i) * 3 + 2]; if (z > best) { best = z; tip = left.Offset + i; } }
        float tipX = refs[tip * 3], tipY = refs[tip * 3 + 1], tipZ = refs[tip * 3 + 2];
        float sz = tipZ - Env("OFFSET", .04f), sx = tipX, r = Env("RADIUS", .02f);
        float under = float.MaxValue;
        for (int i = 0; i < left.NodeCount; ++i)
        {
            int a = (left.Offset + i) * 3;
            if (Math.Abs(refs[a] - sx) < .012f && Math.Abs(refs[a + 2] - sz) < .012f) under = Math.Min(under, refs[a + 1]);
        }
        float angle = Env("ANGLE", 0f) * (float)Math.PI / 180f, ux = 0, uy = (float)Math.Cos(angle), uz = -(float)Math.Sin(angle);
        Console.WriteLine(string.Format(ci, "tip ({0:F3},{1:F3},{2:F3}); shaft r {3:F0}mm at x {4:F3} z {5:F3}, underside y {6:F3}, tilt {7:F0} deg",
            tipX, tipY, tipZ, r * 1000, sx, sz, under, angle * 180 / Math.PI));
        // Underside ring: skin nodes 1-4 cm out from the shaft axis, below the breast's middle.
        double cy0 = 0; for (int i = 0; i < left.NodeCount; ++i) cy0 += refs[(left.Offset + i) * 3 + 1]; cy0 /= left.NodeCount;
        if (Environment.GetEnvironmentVariable("RUB") != null)
        {
            // A hand-like horizontal capsule (r 2.5 cm) pressed 2 cm into the front of the breast, then slid 8 cm up.
            var p = new C2FastSoftParams { GoalFrequency = 1.8f, GoalDampingRatio = .55f, Support = .25f, CoreSupport = .5f, Elasticity = .35f, DampingRate = 4f,
                GravityScale = .67f, MaxDeviation = .16f, BulkFreedom = .92f, Friction = .35f, SkinMargin = .0025f, DeformationOnly = true, Separation = true };
            var solver = new C2FastSoftSolver(regions, bank.NodeCount, true); var c = new C2FastColliders();
            float cr = .025f, front = tipZ + cr; float maxDrag = 0;
            for (int frame = 0; frame < 420; ++frame)
            {
                float t = frame / 60f, press = Math.Min(1f, t / 1.5f) * .02f, slide = t < 2f ? 0f : Math.Min(1f, (t - 2f) / 3f) * .08f;
                float cy = tipY - .03f + slide, cz = front - press;
                c.Clear(); c.AddCapsule(tipX - .06f, cy, cz, tipX + .06f, cy, cz, cr);
                solver.Step(refs, 1f / 60f, p, c, false);
                maxDrag = Math.Max(maxDrag, solver.Positions[tip * 3 + 1] - refs[tip * 3 + 1]);
            }
            Console.WriteLine(string.Format(ci, "rub: hand pressed 2 cm into the front, slid 8 cm up: nipple dragged up by {0:F1}mm, contacts at end {1}", maxDrag * 1000, solver.LastContacts));
            solver.Dispose(); return 0;
        }
        // SDF mode: a real Studio prop (the dildo mesh), upright, tip first.
        C2FastSdf sdf = null; float ymax = 0; float[] I3 = { 1, 0, 0, 0, 1, 0, 0, 0, 1 };
        string meshPath = Environment.GetEnvironmentVariable("MESH");
        if (meshPath != null)
        {
            string[] ml = File.ReadAllLines(meshPath);
            float[] pv = Array.ConvertAll(ml[1].Split(' '), q => float.Parse(q, ci));
            int[] pt = Array.ConvertAll(ml[2].Split(' '), q => int.Parse(q, ci));
            sdf = C2FastSdf.Build(pv, pt); ymax = float.MinValue;
            for (int i = 1; i < pv.Length; i += 3) ymax = Math.Max(ymax, pv[i]);
            Console.WriteLine("prop mesh: " + pv.Length / 3 + " verts, tip at local y " + ymax.ToString("F3", ci));
        }
        int[] domain = bank.SimulatedSourceVertexIds(); float[] output = new float[rest.Length];
        string[] lifts = (Environment.GetEnvironmentVariable("LIFTS") ?? "3,6,9").Split(',');
        foreach (string ls in lifts)
        {
            float L = float.Parse(ls, ci) * .01f;
            var p = new C2FastSoftParams { GoalFrequency = Env("FREQ", 1.8f), GoalDampingRatio = .55f, Support = Env("SUPPORT", .25f), CoreSupport = .5f,
                Elasticity = Env("ELAST", .35f), DampingRate = 4f, GravityScale = .67f, MaxDeviation = Env("MAXDEV", .16f), BulkFreedom = Env("BULK", .92f),
                Friction = Env("FRIC", .35f), SkinMargin = .0025f, DeformationOnly = true, Separation = true, SubstepHz = (int)Env("SUBHZ", 480f) };
            var solver = new C2FastSoftSolver(regions, bank.NodeCount, true);
            var c = new C2FastColliders();
            const float dt = 1f / 60f;
            float gap = .005f, top0 = under - gap; // shaft top starts 5 mm below the skin
            var sw = System.Diagnostics.Stopwatch.StartNew(); int frames = 0; float prevTop = top0;
            for (int frame = 0; frame < 300; ++frame)
            {
                float t = frame * dt, s = Math.Min(1f, t / 2.5f); s = s * s * (3 - 2 * s);
                float top = top0 + (gap + L) * s; // shaft end (centre of its end cap is r below)
                float ex = sx, ey = top - r, ez = sz;
                c.Clear();
                if (sdf != null) { float[] start = frame > 0 ? new float[] { 1, 0, 0, 0, 1, 0, 0, 0, 1, sx, prevTop - ymax, sz } : null; c.AddSdf(sdf, I3, sx, top - ymax, sz, start); prevTop = top; }
                else
                {
                    // JITTER: 0-3 other capsules (another body's limbs) come and go before the shaft, as the live near-list does.
                    int extra = Environment.GetEnvironmentVariable("JITTER") != null ? (frame * 7 % 4) : 0;
                    for (int q = 0; q < extra; ++q) c.AddCapsule(sx + .3f + q * .05f, under, sz, sx + .3f + q * .05f, under + .1f, sz, .02f + q * .001f);
                    c.AddCapsule(ex - ux * .2f, ey - uy * .2f, ez - uz * .2f, ex, ey, ez, r);
                }
                solver.Step(refs, dt, p, c, false); frames++;
                if (Environment.GetEnvironmentVariable("TRACE") != null && frame % 15 == 0)
                {
                    float[] xx = solver.Positions; float hi = float.MinValue;
                    for (int i = 0; i < left.NodeCount; ++i) { int a = (left.Offset + i) * 3; float hx = xx[a] - sx, hz = xx[a + 2] - sz; if (hx * hx + hz * hz < r * r * 1.5f && xx[a + 1] > top - .01f && xx[a + 1] < top + .03f) hi = Math.Max(hi, xx[a + 1]); }
                    Console.WriteLine(string.Format(ci, "    t {0:F2} shaft top +{1,5:F1}mm  contacts {2,4}", t, (top - top0 - gap) * 1000, solver.LastContacts));
                }
            }
            double ms = sw.Elapsed.TotalMilliseconds / frames;
            float[] x = solver.Positions;
            double rise = 0, ring = 0; int rn = 0; double tipRise = x[tip * 3 + 1] - refs[tip * 3 + 1];
            double deepest = 0; // deepest node inside the shaft
            float topEnd = top0 + gap + L;
            for (int i = 0; i < left.NodeCount; ++i)
            {
                int a = (left.Offset + i) * 3;
                rise += x[a + 1] - refs[a + 1];
                float hx = refs[a] - sx, hz = refs[a + 2] - sz, hd = (float)Math.Sqrt(hx * hx + hz * hz);
                if (refs[a + 1] < under + .02f && hd > r + .01f && hd < r + .04f) { ring += x[a + 1] - refs[a + 1]; ++rn; }
                float ex = sx, ey = topEnd - r, ez = sz;
                float apx = x[a] - (ex - ux * .2f), apy = x[a + 1] - (ey - uy * .2f), apz = x[a + 2] - (ez - uz * .2f);
                float abx = ux * .2f, aby = uy * .2f, abz = uz * .2f, ab2 = abx * abx + aby * aby + abz * abz;
                float u = Math.Max(0, Math.Min(1, (apx * abx + apy * aby + apz * abz) / ab2));
                float dx = apx - abx * u, dy = apy - aby * u, dz = apz - abz * u;
                deepest = Math.Max(deepest, r - Math.Sqrt(dx * dx + dy * dy + dz * dz));
            }
            rise /= left.NodeCount; ring /= Math.Max(1, rn);
            if (Environment.GetEnvironmentVariable("DUMP") != null)
            {
                float upper = float.MinValue;
                for (int i = 0; i < left.NodeCount; ++i) { int a = (left.Offset + i) * 3; if (Math.Abs(refs[a] - sx) < .012f && Math.Abs(refs[a + 2] - sz) < .012f) upper = Math.Max(upper, refs[a + 1]); }
                Console.WriteLine(string.Format(ci, "    breast at the shaft: underside {0:F3} top {1:F3} (thickness {2:F0}mm); shaft top now {3:F3}", under, upper, (upper - under) * 1000, topEnd));
                // Nodes whose rest position was in the column above the shaft: where are they now?
                for (int i = 0; i < left.NodeCount; ++i)
                {
                    int a = (left.Offset + i) * 3; float hx = refs[a] - sx, hz = refs[a + 2] - sz;
                    if (hx * hx + hz * hz > .008f * .008f) continue;
                    float nx = x[a] - sx, nz = x[a + 2] - sz;
                    Console.WriteLine(string.Format(ci, "      node {0,4}: rest y {1:F3} -> now y {2:F3}, off-axis {3,5:F1}mm -> {4,5:F1}mm", i, refs[a + 1], x[a + 1], Math.Sqrt(hx * hx + hz * hz) * 1000, Math.Sqrt(nx * nx + nz * nz) * 1000));
                }
            }
            // Drawn skin inside the shaft (what the screen shows).
            bank.TryTransferInto(rest, refs, x, output);
            double skin = 0; int skinIn = 0;
            foreach (int v in domain)
            {
                float qx = output[v * 3], qy = output[v * 3 + 1], qz = output[v * 3 + 2]; double d;
                if (sdf != null)
                {
                    float dd, gx, gy, gz;
                    d = sdf.Sample(qx - sx, qy - (topEnd - ymax), qz - sz, out dd, out gx, out gy, out gz) ? -dd : 0;
                }
                else
                {
                    float ex = sx, ey = topEnd - r, ez = sz;
                    float apx = qx - (ex - ux * .2f), apy = qy - (ey - uy * .2f), apz = qz - (ez - uz * .2f);
                    float abx = ux * .2f, aby = uy * .2f, abz = uz * .2f, ab2 = abx * abx + aby * aby + abz * abz;
                    float u = Math.Max(0, Math.Min(1, (apx * abx + apy * aby + apz * abz) / ab2));
                    float dx = apx - abx * u, dy = apy - aby * u, dz = apz - abz * u;
                    d = r - Math.Sqrt(dx * dx + dy * dy + dz * dz);
                }
                if (d > skin) skin = d; if (d > .002) ++skinIn;
            }
            // Shaft tip (and points 1 and 2 cm below it) inside the breast's tissue = it went through the skin.
            if (sdf != null)
            {
                deepest = 0;
                for (int i = 0; i < left.NodeCount; ++i)
                {
                    int a = (left.Offset + i) * 3; float dd, gx, gy, gz;
                    if (sdf.Sample(x[a] - sx, x[a + 1] - (topEnd - ymax), x[a + 2] - sz, out dd, out gx, out gy, out gz)) deepest = Math.Max(deepest, -dd);
                }
            }
            Console.WriteLine(string.Format(ci, "  push {0,2:F0}cm past touch: breast rise {1,5:F1}mm, tip {2,5:F1}mm, underside ring ({3} nodes) {4,5:F1}mm -> pocket {5,5:F1}mm | inside: nodes {6:F1}mm, skin {9:F1}mm ({10} verts >2mm) | {7:F2} ms/step",
                L * 100, rise * 1000, tipRise * 1000, rn, ring * 1000, (L - ring) * 1000, deepest * 1000, ms, "", skin * 1000, skinIn));
            // Release: the shaft goes away; the breast must settle back (rest mode then sleeps).
            if (Environment.GetEnvironmentVariable("RELEASE") != null)
            {
                string line = "    released:";
                for (int f = 1; f <= 150; ++f)
                {
                    c.Clear(); solver.Step(refs, dt, p, c, false);
                    if (f == 15 || f == 30 || f == 60 || f == 150) { float dev, spd; solver.Settledness(out dev, out spd); line += string.Format(ci, " {0:F2}s dev {1:F1}mm speed {2:F3}m/s;", f * dt, dev * 1000, spd); }
                }
                Console.WriteLine(line);
            }
            solver.Dispose();
        }
        return 0;
    }
}
