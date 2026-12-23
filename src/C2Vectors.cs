using System;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace StudioSoftBody
{
    // The processor's vector instructions, which the game's Mono offers to code that calls a library named Mono.Simd.
    // The game does not bring that library; ours lies in this DLL.
    internal static class C2Vectors
    {
        internal static bool On; // off: everything is worked out one by one, as before
        // Before anything that uses the library is compiled: a library Mono once failed to find stays missing for good.
        internal static void Start()
        {
            try { Load(); On = Ready(); } catch (Exception error) { On = false; SBPlugin.LogWarning("Vector instructions off: " + error.Message); }
        }
        static void Load()
        {
            // Another plugin, or the other build of this one, may have brought it already.
            foreach (Assembly loaded in AppDomain.CurrentDomain.GetAssemblies()) if (loaded.GetName().Name == "Mono.Simd") return;
            Assembly.Load(C2NativeRuntime.ReadResource("StudioSoftBody.Mono.Simd.dll", 1 << 20));
        }
        // Never inlined: Start would then need the library before it has loaded it.
        [MethodImpl(MethodImplOptions.NoInlining)] static bool Ready() { return (Mono.Simd.SimdRuntime.AccelMode & Mono.Simd.AccelMode.SSE2) != 0; }
    }
}
