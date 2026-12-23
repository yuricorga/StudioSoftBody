using System;
using System.Reflection;
using Studio;

namespace StudioSoftBody
{
    // What tells the test build (msbuild /p:TestVer=true) from the released plugin, so both can be
    // installed and loaded at once: its own plugin id (config, scene data), files, patches and window.
    internal static class SBBuild
    {
#if TESTVER
        internal const bool Test = true;
        internal const string Guid = "org.codex.koikatsu.studiosoftbody.test", Name = "Studio Soft Body (Test Ver)", Title = "Test Ver",
            Data = "BepInEx/StudioSoftBodyTest-data", Logs = "BepInEx/StudioSoftBodyTest-logs", Patch = "studiosoftbodytest";
        internal const int WindowId = 0x5B0D8;
#else
        internal const bool Test = false;
        internal const string Guid = "org.codex.koikatsu.studiosoftbody", Name = "Studio Soft Body", Title = "Soft Body",
            Data = "BepInEx/StudioSoftBody-data", Logs = "BepInEx/StudioSoftBody-logs", Patch = "studiosoftbody";
        internal const int WindowId = 0x5B0D7;
#endif

        // The released plugin's id: the test build reads its settings from scenes that have none of its own.
        internal const string ReleasedGuid = "org.codex.koikatsu.studiosoftbody";

        // Test build: the released plugin already runs this character (two would fight over one mesh).
#if TESTVER
        static Func<OCIChar, bool> released; static bool looked;
        internal static bool ReleasedRuns(OCIChar actor)
        {
            if (actor == null) return false;
            if (!looked)
            {
                looked = true;
                foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (a.GetName().Name != "KoikatsuStudioSoftBody") continue;
                    Type api = a.GetType("StudioSoftBody.SoftBodyApi", false);
                    MethodInfo m = api == null ? null : api.GetMethod("IsActive", new[] { typeof(OCIChar) });
                    if (m != null) released = (Func<OCIChar, bool>)Delegate.CreateDelegate(typeof(Func<OCIChar, bool>), m);
                }
            }
            return released != null && released(actor);
        }
#else
        internal static bool ReleasedRuns(OCIChar actor) { return false; }
#endif
    }
}
