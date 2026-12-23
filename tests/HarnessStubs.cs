// Minimal stand-ins so the bank loader compiles outside Unity.
namespace StudioSoftBody
{
    internal sealed class C2DeformationDefinition
    {
        internal float[] BindVertices; internal int[] Triangles, BoneIndices; internal float[] BoneWeights;
        internal bool Body; internal object RenderLayout;
    }
    internal static class C2LowerBody { internal static bool Overlap = System.Environment.ProcessorCount >= 6; } // C2SoftHalves asks it how many threads are free
    internal static class C2JointLayout { internal const int OriginalBankNodes = 1873; }
}
