using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using StudioSoftBody;

// How much the breast deforms: lift from below with a real prop, a frontal poke with a
// sphere, and the jiggle after a quick body move. Parameters as key=value overrides.
// Usage: DeformHarness.exe <bank.bin> <source-native-rest.f32> <prop-mesh.txt> [key=value ...]
static class DeformHarness
{
    static readonly CultureInfo ci = CultureInfo.InvariantCulture;
    static bool Sweep = true;

    static C2FastSoftParams Params(string[] args)
    {
        var p = new C2FastSoftParams { GoalFrequency = 3.22f, GoalDampingRatio = .85f, Support = 1.43f, CoreSupport = 1.05f,
            Elasticity = .976f, DampingRate = 8.14f, GravityScale = .67f, MaxDeviation = .0935f, Friction = .35f };
        p.DeformationOnly = Environment.GetEnvironmentVariable("DEFONLY") == "1";
        for (int i = 3; i < args.Length; ++i)
        {
            string[] kv = args[i].Split('='); float v = float.Parse(kv[1], ci);
            switch (kv[0])
            {
                case "goal": p.GoalFrequency = v; break;
                case "zeta": p.GoalDampingRatio = v; break;
                case "support": p.Support = v; break;
                case "core": p.CoreSupport = v; break;
                case "elastic": p.Elasticity = v; break;
                case "damp": p.DampingRate = v; break;
                case "maxdev": p.MaxDeviation = v; break;
                case "bulk": p.BulkFreedom = v; break;
                case "volume": p.VolumeStiffness = v; break;
                case "friction": p.Friction = v; break;
                case "sweep": Sweep = v != 0; break;
                case "clampfix": C2FastSoftSolver.ContactAfterClamp = v != 0; break;
                default: throw new ArgumentException(kv[0]);
            }
        }
        return p;
    }

    static int Main(string[] args)
    {
        if (Environment.GetEnvironmentVariable("ONESIDED") == "0") C2FastSoftSolver.OneSided = false;
        { string oe = Environment.GetEnvironmentVariable("OUTLIM"); if (oe != null) C2FastSoftSolver.OutwardLimit = float.Parse(oe, System.Globalization.CultureInfo.InvariantCulture); }
        { string ee = Environment.GetEnvironmentVariable("ENTRY"); if (ee != null) C2FastSoftSolver.EntryDepth = float.Parse(ee, System.Globalization.CultureInfo.InvariantCulture); }
        var bank = C2PreparedNativeBank.Load(Path.GetFullPath(args[0]));
        byte[] raw = File.ReadAllBytes(args[1]);
        float[] rest = new float[raw.Length / 4]; Buffer.BlockCopy(raw, 0, rest, 0, raw.Length);
        string[] lines = File.ReadAllLines(args[2]);
        float[] pv = Array.ConvertAll(lines[1].Split(' '), s => float.Parse(s, ci));
        int[] pt = Array.ConvertAll(lines[2].Split(' '), s => int.Parse(s, ci));
        var sdf = C2FastSdf.Build(pv, pt);
        var p = Params(args);
        foreach (var rg in bank.SolverRegions()) Console.WriteLine(string.Format(ci, "region nodes {0} tets {1} density {2} mu {3} lambda {4}", rg.NodeCount, rg.Tets.Length / 4, rg.Density, rg.Mu, rg.Lambda));
        var regions = bank.SolverRegions();
        float[] refs = new float[bank.NodeCount * 3];
        bank.TryBindNodesInto(rest, refs);
        var left = regions[0];
        int tip = 0; float best = float.MinValue;
        for (int i = 0; i < left.NodeCount; ++i) { float z = refs[(left.Offset + i) * 3 + 2]; if (z > best) { best = z; tip = left.Offset + i; } }
        float tipX = refs[tip * 3], tipY = refs[tip * 3 + 1], tipZ = refs[tip * 3 + 2];
        const float dt = 1f / 60f;

        // A. Lift: bar under the inner half of the left breast raised 6 cm.
        {
            var solver = new C2FastSoftSolver(regions, bank.NodeCount, true);
            float barZ = tipZ - .05f, under = float.MaxValue;
            for (int i = 0; i < left.NodeCount; ++i)
            {
                int a = (left.Offset + i) * 3;
                if (Math.Abs(refs[a] - tipX) < .02f && Math.Abs(refs[a + 2] - barZ) < .012f) under = Math.Min(under, refs[a + 1]);
            }
            float y0 = under - .022f - .008f, baseX = tipX + .07f;
            float[] R = { 0, -1, 0, 1, 0, 0, 0, 0, 1 };
            var c = new C2FastColliders();
            double rise = 0, pen = 0, centre = 0; float L = .06f;
            float cy0 = Centre(refs, left, 1);
            for (int frame = 0; frame < 6 * 60; ++frame)
            {
                float t = frame * dt, y = t < 1 ? 0 : t < 4 ? L * S((t - 1) / 3) : L;
                c.Clear(); c.AddSdf(sdf, R, baseX, y0 + y, barZ);
                solver.Step(refs, dt, p, c, false);
                float[] x = solver.Positions;
                if (t > 4.5f)
                {
                    rise = Math.Max(rise, x[tip * 3 + 1] - refs[tip * 3 + 1]);
                    centre = Math.Max(centre, Centre(x, left, 1) - cy0);
                }
                for (int i = 0; i < left.NodeCount; ++i)
                {
                    int a = (left.Offset + i) * 3;
                    pen = Math.Max(pen, Depth(sdf, R, baseX, y0 + y, barZ, x[a], x[a + 1], x[a + 2]));
                }
            }
            Console.WriteLine(string.Format(ci, "lift 60mm: tip rise {0,5:F1}mm  centre rise {1,5:F1}mm  node penetration {2,4:F1}mm", rise * 1000, centre * 1000, pen * 1000));
            solver.Dispose();
        }

        // B. Poke: a 25 mm sphere pressed 35 mm into the front of the left breast, then a sweep.
        {
            var solver = new C2FastSoftSolver(regions, bank.NodeCount, true);
            var c = new C2FastColliders(); const float r = .025f;
            double dent = 0, bulge = 0, far = 0, pen = 0;
            for (int frame = 0; frame < 6 * 60; ++frame)
            {
                float t = frame * dt, d = t < 1 ? 0 : t < 3 ? .035f * S((t - 1) / 2) : .035f;
                float sx = tipX + (t > 4 ? .02f * (float)Math.Sin((t - 4) * 3) : 0);
                float sz = tipZ + r + .002f - d;
                c.Clear(); c.AddSphere(sx, tipY, sz, r);
                solver.Step(refs, dt, p, c, false);
                float[] x = solver.Positions;
                if (t > 3 && t < 4)
                {
                    for (int i = 0; i < left.NodeCount; ++i)
                    {
                        int a = (left.Offset + i) * 3;
                        float dx = x[a] - refs[a], dy = x[a + 1] - refs[a + 1], dz = x[a + 2] - refs[a + 2];
                        float rx = refs[a] - tipX, ry = refs[a + 1] - tipY, rr = (float)Math.Sqrt(rx * rx + ry * ry);
                        double disp = Math.Sqrt(dx * dx + dy * dy + dz * dz);
                        if (rr < .012f) dent = Math.Max(dent, -dz);
                        else if (rr > .03f && rr < .05f) { far = Math.Max(far, disp); bulge = Math.Max(bulge, (dx * rx + dy * ry) / rr); }
                    }
                }
                for (int i = 0; i < left.NodeCount; ++i)
                {
                    int a = (left.Offset + i) * 3;
                    float dx = x[a] - sx, dy = x[a + 1] - tipY, dz = x[a + 2] - sz;
                    pen = Math.Max(pen, r - Math.Sqrt(dx * dx + dy * dy + dz * dz));
                }
            }
            Console.WriteLine(string.Format(ci, "poke 35mm: dent {0,5:F1}mm  ring 30-50mm moves {1,5:F1}mm  sideways bulge {2,5:F1}mm  penetration {3,4:F1}mm", dent * 1000, far * 1000, bulge * 1000, pen * 1000));
            solver.Dispose();
        }

        // C. Jiggle: the body rises 3 cm in 0.12 s and stops.
        {
            var solver = new C2FastSoftSolver(regions, bank.NodeCount, true);
            float[] moved = new float[refs.Length];
            double lag = 0, over = 0; int lastBig = 0, crossings = 0; double prev = 0;
            for (int frame = 0; frame < 5 * 60; ++frame)
            {
                float t = frame * dt, up = t < .5f ? 0 : .03f * S((t - .5f) / .12f);
                for (int i = 0; i < refs.Length; i += 3) { moved[i] = refs[i]; moved[i + 1] = refs[i + 1] + up; moved[i + 2] = refs[i + 2]; }
                solver.Step(moved, dt, p, null, false);
                double dev = solver.Positions[tip * 3 + 1] - moved[tip * 3 + 1];
                if (t < .7f) lag = Math.Min(lag, dev); else over = Math.Max(over, dev);
                if (Math.Abs(dev) > .001) lastBig = frame;
                if (t > .62f && prev != 0 && Math.Sign(dev) != Math.Sign(prev) && Math.Abs(dev) > .0003) ++crossings;
                prev = dev;
            }
            Console.WriteLine(string.Format(ci, "jiggle 30mm: tip lag {0,5:F1}mm  overshoot {1,5:F1}mm  settles {2,4:F2}s after stop  swings {3}", -lag * 1000, over * 1000, lastBig * dt - .62, crossings));
            solver.Dispose();
        }
        // E. Stress: 12 cm over-lift (past the deviation limit), then one-frame slams 45 mm into the underside.
        {
            var solver = new C2FastSoftSolver(regions, bank.NodeCount, true);
            float barZ = tipZ - .05f, under = float.MaxValue;
            for (int i = 0; i < left.NodeCount; ++i)
            {
                int a = (left.Offset + i) * 3;
                if (Math.Abs(refs[a] - tipX) < .02f && Math.Abs(refs[a + 2] - barZ) < .012f) under = Math.Min(under, refs[a + 1]);
            }
            float y0 = under - .022f - .008f, baseX = tipX + .07f;
            float[] R = { 0, -1, 0, 1, 0, 0, 0, 0, 1 };
            var c = new C2FastColliders();
            double penLift = 0, penSlam = 0, penPlaced = 0, rise = 0; float prevY = float.NaN; bool placed = false;
            for (int frame = 0; frame < 9 * 60; ++frame)
            {
                float t = frame * dt, y;
                if (t < 4) y = .12f * S((t - .5f) / 3f);
                else if (t < 5) y = -.15f;
                else { float u = (t - 5) % 1.15f; y = u < .5f ? .045f : -.03f; }
                c.Clear();
                float[] start = null;
                if (Sweep && !float.IsNaN(prevY) && Math.Abs(y - prevY) < .12f) start = new float[] { R[0], R[1], R[2], R[3], R[4], R[5], R[6], R[7], R[8], baseX, y0 + prevY, barZ };
                if (t >= 5 && start == null && y != prevY) placed = true; else if (start != null && y != prevY) placed = false;
                c.AddSdf(sdf, R, baseX, y0 + y, barZ, start); prevY = y;
                solver.Step(refs, dt, p, c, false);
                float[] x = solver.Positions;
                if (t < 4) rise = Math.Max(rise, x[tip * 3 + 1] - refs[tip * 3 + 1]);
                for (int i = 0; i < left.NodeCount; ++i)
                {
                    int a = (left.Offset + i) * 3;
                    double d = Depth(sdf, R, baseX, y0 + y, barZ, x[a], x[a + 1], x[a + 2]);
                    if (t < 4) penLift = Math.Max(penLift, d); else if (placed) penPlaced = Math.Max(penPlaced, d); else penSlam = Math.Max(penSlam, d);
                }
            }
            Console.WriteLine(string.Format(ci, "stress: 120mm over-lift tip rise {0,5:F1}mm node penetration {1,4:F1}mm; 45mm one-frame slams node penetration {2,4:F1}mm (sweep {3}); first slam is a 19.5cm jump (placed, not swept) {4,4:F1}mm", rise * 1000, penLift * 1000, penSlam * 1000, Sweep, penPlaced * 1000));
            solver.Dispose();
        }

        // D. Lying on her back: the whole body pitched 90 degrees over 1 s, tissue falls under gravity.
        {
            var solver = new C2FastSoftSolver(regions, bank.NodeCount, true);
            float[] turned = new float[refs.Length];
            float cy = Centre(refs, left, 1), cz = Centre(refs, left, 2);
            double sag = 0, sideMax = 0;
            for (int frame = 0; frame < 5 * 60; ++frame)
            {
                float t = frame * dt, ang = (float)(Math.PI / 2) * S(t - .5f);
                float cs = (float)Math.Cos(ang), sn = (float)Math.Sin(ang);
                // z (forward) turns to +y (up)
                for (int i = 0; i < refs.Length; i += 3)
                {
                    float y = refs[i + 1] - cy, z = refs[i + 2] - cz;
                    turned[i] = refs[i]; turned[i + 1] = cy + y * cs + z * sn; turned[i + 2] = cz - y * sn + z * cs;
                }
                solver.Step(turned, dt, p, null, false);
                if (t > 3)
                {
                    float[] x = solver.Positions;
                    sag = Math.Max(sag, turned[tip * 3 + 1] - x[tip * 3 + 1]);
                    sideMax = Math.Max(sideMax, Math.Abs(x[tip * 3] - turned[tip * 3]));
                }
            }
            Console.WriteLine(string.Format(ci, "lying: tip falls {0,5:F1}mm toward the chest, {1,5:F1}mm sideways", sag * 1000, sideMax * 1000));
            solver.Dispose();
        }
        return 0;
    }

    static float Centre(float[] x, C2PreparedNativeBank.SolverRegion g, int axis)
    {
        double s = 0; for (int i = 0; i < g.NodeCount; ++i) s += x[(g.Offset + i) * 3 + axis]; return (float)(s / g.NodeCount);
    }

    static double Depth(C2FastSdf sdf, float[] R, float tx, float ty, float tz, float px, float py, float pz)
    {
        float rx = px - tx, ry = py - ty, rz = pz - tz;
        float lx = R[0] * rx + R[3] * ry + R[6] * rz, ly = R[1] * rx + R[4] * ry + R[7] * rz, lz = R[2] * rx + R[5] * ry + R[8] * rz;
        float d, gx, gy, gz;
        if (!sdf.Sample(lx, ly, lz, out d, out gx, out gy, out gz)) return 0;
        return -d;
    }

    static float S(float u) { u = Math.Max(0f, Math.Min(1f, u)); return u * u * (3 - 2 * u); }
}
