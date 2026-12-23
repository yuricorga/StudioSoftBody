#if TESTVER
using System.Collections.Generic;
using System.Diagnostics;

namespace StudioSoftBody
{
    // Test Ver only: how long each part of a frame takes, read by the live measuring scripts.
    internal sealed partial class C2SoftMeshContact
    {
        internal sealed class PhaseTiming { internal long Calls, Ticks; }
        internal readonly Dictionary<string, PhaseTiming> Phases = new Dictionary<string, PhaseTiming>();
        internal static readonly string[] PartNames = { "cMatrices", "cBlend", "cSkin", "cRefined", "cProof", "gFollow", "gUpload", "wSkin", "wHold", "wPose", "wSpread", "lastSkin", "skirt", "wWait" };
        internal static readonly long[] PartTicks = new long[14];
        static partial void Clock(ref long now) { now = Stopwatch.GetTimestamp(); }
        static partial void Lap(ref long last, int part) { long now = Stopwatch.GetTimestamp(); PartTicks[part] += now - last; last = now; }
        partial void Took(string phase, long started)
        {
            PhaseTiming t; if (!Phases.TryGetValue(phase, out t)) Phases.Add(phase, t = new PhaseTiming());
            t.Calls++; t.Ticks += Stopwatch.GetTimestamp() - started;
        }
    }
}
#endif
