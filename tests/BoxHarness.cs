using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEngine;
// The flat capsule of the built plugin: BoxHarness.exe <plugin dll> <boxes.txt> (from softbody-video/capfit2).
// Its distance against brute force over its lanes, then how closely FitBox follows each body part's skin.
static class BoxHarness
{
    static float F(string s) { return float.Parse(s, System.Globalization.CultureInfo.InvariantCulture); }
    static int Main(string[] a)
    {
        BindingFlags S = BindingFlags.Static | BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        Type t = Assembly.LoadFrom(a[0]).GetType("StudioSoftBody.C2BoneCapsules"), shape = t.GetNestedType("Shape", S);
        MethodInfo fit = t.GetMethods(S).First(m => m.Name == "FitBox" && m.GetParameters().Length == 9 && m.GetParameters()[0].Name == "pts"), dist = t.GetMethod("Distance", S);
        Action<object, string, object> Set = (o, n, v) => shape.GetField(n, S).SetValue(o, v); Func<object, string, object> Get = (o, n) => shape.GetField(n, S).GetValue(o);
        var rnd = new System.Random(5); double deep = 0, high = 0; int cases = 3000, off = 0;
        for (int i = 0; i < cases; ++i)
        {
            Func<float, float> R = s => (float)(rnd.NextDouble() * 2 - 1) * s;
            object o = Activator.CreateInstance(shape); Vector3 A = new Vector3(R(.1f), R(.1f), R(.1f)), B = A + new Vector3(R(.1f), .1f + R(.05f), R(.1f)), d = (B - A).normalized, side = Vector3.Cross(d, new Vector3(R(1), R(1), R(1))).normalized;
            float wa = Math.Abs(R(.08f)), wb = Math.Abs(R(.08f)), ra = .01f + Math.Abs(R(.04f)), rb = .01f + Math.Abs(R(.04f));
            Set(o, "A", A); Set(o, "B", B); Set(o, "Side", side); Set(o, "WA", wa); Set(o, "WB", wb); Set(o, "RA", ra); Set(o, "RB", rb);
            Vector3 p = new Vector3(R(.25f), R(.25f), R(.25f)); double got = (float)dist.Invoke(null, new object[] { p, o }), best = 1e9;
            for (int k = -60; k <= 60; ++k) for (int j = 0; j <= 120; ++j)
            { double q = k / 60.0, u = j / 120.0; Vector3 c = A + side * (float)(q * wa) + (B + side * (float)(q * wb) - A - side * (float)(q * wa)) * (float)u; best = Math.Min(best, (p - c).magnitude - (ra + (rb - ra) * u)); }
            // got is never less than the true distance (its shape is inside the true one); how much more near the surface matters
            if (Math.Abs(best) < .012) { ++off; high = Math.Max(high, got - best); } deep = Math.Max(deep, best - got);
        }
        Console.WriteLine("box distance: " + off + " points near the surface, at most " + (high * 1000).ToString("F2") + " mm inside the ideal box, " + (deep * 1000).ToString("F2") + " mm outside");
        int failed = 0; double worse = 0; var clock = new System.Diagnostics.Stopwatch(); int parts = 0;
        for (int round = 0; round < 2; ++round)
        foreach (string line in File.ReadAllLines(a[1]))
        {
            string[] h = line.Split('\t'); float[] x = h[1].Split(' ').Select(F).ToArray(), q = h[3].Split(' ').Select(F).ToArray();
            var pts = new List<Vector3>(); for (int i = 0; i + 2 < q.Length; i += 3) pts.Add(new Vector3(q[i], q[i + 1], q[i + 2]));
            object o = Activator.CreateInstance(shape); Set(o, "A", new Vector3(x[0], x[1], x[2])); Set(o, "B", new Vector3(x[3], x[4], x[5]));
            object[] g = { pts, o, new Vector3(x[6], x[7], x[8]), x[9], x[10], x[11], x[12] > 0, x[13] > 0, x[14] > 0 };
            if (round == 1) clock.Start(); bool ok = (bool)fit.Invoke(null, g); clock.Stop(); if (round == 0) continue; ++parts;
            if (!ok) { ++failed; Console.WriteLine("no fit: " + h[0]); continue; }
            o = g[1]; double miss = 0; foreach (Vector3 p in pts) miss += Math.Abs((float)dist.Invoke(null, new object[] { p, o })); miss = miss / pts.Count * 1000; worse = Math.Max(worse, miss - F(h[2]));
            if (a.Length > 2 || miss - F(h[2]) > .5) Console.WriteLine(h[0].PadRight(16) + " miss " + miss.ToString("F2") + " prototype " + h[2] + "  w " + ((float)Get(o, "WA") * 1000).ToString("F0") + " " + ((float)Get(o, "WB") * 1000).ToString("F0") + " r " + ((float)Get(o, "RA") * 1000).ToString("F0") + " " + ((float)Get(o, "RB") * 1000).ToString("F0"));
        }
        Console.WriteLine(parts + " parts, " + failed + " without a fit, at most " + worse.ToString("F2") + " mm farther from the skin than the prototype; " + (clock.Elapsed.TotalMilliseconds / 4).ToString("F0") + " ms for a character"); return 0;
    }
}
