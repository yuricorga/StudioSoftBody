using System;
using System.Reflection;
using System.Runtime.InteropServices;

// The few vector operations the solver uses, under the names the game's Mono knows: its compiler replaces every
// call below with one processor instruction, as long as the library is called Mono.Simd. The bodies here only
// run where it does not (then C2Vectors.On stays off). Built by lib/simd/build.sh into assets/Mono.Simd.dll.
[assembly: AssemblyVersion("2.0.0.0")]
[assembly: AssemblyTitle("Mono.Simd")]
namespace Mono.Simd
{
    [Flags] public enum AccelMode { None = 0, SSE1 = 1, SSE2 = 2, SSE3 = 4, SSSE3 = 8, SSE41 = 16, SSE42 = 32, SSE4A = 64 }
    public static class SimdRuntime { public static AccelMode AccelMode { get { return AccelMode.None; } } }

    [StructLayout(LayoutKind.Explicit, Pack = 0, Size = 16)]
    public struct Vector4f
    {
        [FieldOffset(0)] internal float x; [FieldOffset(4)] internal float y; [FieldOffset(8)] internal float z; [FieldOffset(12)] internal float w;
        public Vector4f(float x, float y, float z, float w) { this.x = x; this.y = y; this.z = z; this.w = w; }
        public Vector4f(float f) { x = y = z = w = f; }
        public float X { get { return x; } } public float Y { get { return y; } } public float Z { get { return z; } } public float W { get { return w; } }
        public static Vector4f operator +(Vector4f a, Vector4f b) { return new Vector4f(a.x + b.x, a.y + b.y, a.z + b.z, a.w + b.w); }
        public static Vector4f operator -(Vector4f a, Vector4f b) { return new Vector4f(a.x - b.x, a.y - b.y, a.z - b.z, a.w - b.w); }
        public static Vector4f operator *(Vector4f a, Vector4f b) { return new Vector4f(a.x * b.x, a.y * b.y, a.z * b.z, a.w * b.w); }
        public static Vector4f operator /(Vector4f a, Vector4f b) { return new Vector4f(a.x / b.x, a.y / b.y, a.z / b.z, a.w / b.w); }
    }
    public static class VectorOperations
    {
        static float Root(float f) { return (float)global::System.Math.Sqrt(f); }
        public static Vector4f Sqrt(this Vector4f a) { return new Vector4f(Root(a.x), Root(a.y), Root(a.z), Root(a.w)); }
        public static Vector4f Max(this Vector4f a, Vector4f b) { return new Vector4f(a.x > b.x ? a.x : b.x, a.y > b.y ? a.y : b.y, a.z > b.z ? a.z : b.z, a.w > b.w ? a.w : b.w); }
        public static Vector4f Min(this Vector4f a, Vector4f b) { return new Vector4f(a.x < b.x ? a.x : b.x, a.y < b.y ? a.y : b.y, a.z < b.z ? a.z : b.z, a.w < b.w ? a.w : b.w); }
        public static Vector4f InterleaveLow(this Vector4f a, Vector4f b) { return new Vector4f(a.x, b.x, a.y, b.y); }
        public static Vector4f InterleaveHigh(this Vector4f a, Vector4f b) { return new Vector4f(a.z, b.z, a.w, b.w); }
    }
}
