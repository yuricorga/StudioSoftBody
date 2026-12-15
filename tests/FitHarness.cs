using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEngine;
// The limb fit and the tapered-capsule distance of the built plugin: FitHarness.exe <plugin dll> <limbs.txt> [fingers] (limbs.txt from fit3.py, fingers.txt from fingers.py in softbody-video/capfit)
static class FitHarness
{
    static float F(string s) { return float.Parse(s, System.Globalization.CultureInfo.InvariantCulture); }
    static int Main(string[] a)
    {
        BindingFlags S = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
        Assembly dll = Assembly.LoadFrom(a[0]);
        MethodInfo taper = dll.GetType("StudioSoftBody.C2FastColliders").GetMethod("Taper", S), caps = dll.GetType("StudioSoftBody.C2BoneCapsules") == null ? null : dll.GetType("StudioSoftBody.C2BoneCapsules").GetMethod("FitLimb", S), tipFit = dll.GetType("StudioSoftBody.C2BoneCapsules").GetMethod("FitTip", S);
        var rnd = new System.Random(3); double worst = 0; int n = 0;
        for (int i = 0; i < 4000; ++i)
        {
            Func<float, float> R = s => (float)(rnd.NextDouble() * 2 - 1) * s;
            Vector3 ab = new Vector3(R(.2f), R(.2f), R(.2f)), p = new Vector3(R(.3f), R(.3f), R(.3f)); float r1 = .01f + Math.Abs(R(.1f)), r2 = .01f + Math.Abs(R(.1f));
            object[] o = { ab.x, ab.y, ab.z, p.x, p.y, p.z, r1, r2, 0f }; float r = (float)taper.Invoke(null, o), u = (float)o[8];
            double got = Math.Sqrt((p.x - ab.x * u) * (p.x - ab.x * u) + (p.y - ab.y * u) * (p.y - ab.y * u) + (p.z - ab.z * u) * (p.z - ab.z * u)) - r, best = 1e9;
            for (int k = 0; k <= 4000; ++k) { double t = k / 4000.0, x = p.x - ab.x * t, y = p.y - ab.y * t, z = p.z - ab.z * t; best = Math.Min(best, Math.Sqrt(x * x + y * y + z * z) - (r1 + (r2 - r1) * t)); }
            worst = Math.Max(worst, Math.Abs(got - best)); ++n;
        }
        Console.WriteLine("taper distance against brute force, " + n + " cases: worst " + (worst * 1000).ToString("F4") + " mm");
        double most = 0; int limbs = 0, failed = 0;
        foreach (string line in File.ReadAllLines(a[1]))
        {
            string[] h = line.Split('\t'); string[] w = h[1].Split(' '), q = h[2].Split(' '); Func<int, Vector3> V = i => new Vector3(F(w[i]), F(w[i + 1]), F(w[i + 2]));
            var pts = new List<Vector3>(); for (int i = 0; i + 2 < q.Length; i += 3) pts.Add(new Vector3(F(q[i]), F(q[i + 1]), F(q[i + 2])));
            bool finger = a.Length > 2, tip = finger && h[0].Split(new[] { (char)62 })[0].Contains("03_");
            object[] o = tip ? new object[] { pts, V(0), V(3), F(w[6]), null, null, null, null } : new object[] { pts, V(0), V(3), F(w[6]), finger, null, null, null, null };
            bool ok = (bool)(tip ? tipFit : caps).Invoke(null, o); if (!tip) o = new object[] { o[0], o[1], o[2], o[3], o[5], o[6], o[7], o[8] }; ++limbs;
            if (!ok) { ++failed; Console.WriteLine("no fit: " + h[0] + " off " + ((Vector3)o[4]).magnitude * 1000 + " " + ((Vector3)o[5]).magnitude * 1000 + " r " + (float)o[6] * 1000 + " " + (float)o[7] * 1000 + " prototype " + F(w[13]) * 1000); continue; }
            if (Environment.GetEnvironmentVariable("EACH") != null) Console.WriteLine(h[0] + " a " + (V(0) + (Vector3)o[4] - V(7)).magnitude * 1000 + " b " + (V(3) + (Vector3)o[5] - V(10)).magnitude * 1000 + " r " + (float)o[6] * 1000 + "/" + F(w[13]) * 1000 + " " + (float)o[7] * 1000 + "/" + F(w[14]) * 1000);
            most = Math.Max(most, Math.Max((V(0) + (Vector3)o[4] - V(7)).magnitude, (V(3) + (Vector3)o[5] - V(10)).magnitude)); most = Math.Max(most, Math.Max(Math.Abs((float)o[6] - F(w[13])), Math.Abs((float)o[7] - F(w[14]))));
        }
        Console.WriteLine(limbs + " limbs, " + failed + " without a fit; largest difference from the prototype " + (most * 1000).ToString("F3") + " mm"); return 0;
    }
}
