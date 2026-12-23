using System;

namespace StudioSoftBody
{
    // All operations must return promptly; no wait for an external worker is permitted.
    // Numeric-only boundary. Arrays are owned by their sender and immutable
    // after submission. No Unity object or pointer may cross this boundary.
    internal interface IC2DeformationFactory
    {
        IC2DeformationBackend Create(C2DeformationDefinition definition);
    }
    // Optional, explicit source-specific clone layout. Preparation must return
    // promptly from already loaded numeric data, with no solver or file wait.
    internal interface IC2RefinedDeformationFactory : IC2DeformationFactory
    {
        C2RefinedRenderLayout PrepareRenderLayout(C2DeformationDefinition originalSource);
    }
    internal interface IC2DeformationBackend : IDisposable
    {
        // Must enqueue/copy and return promptly; never wait for a worker here.
        void Submit(C2DeformationInput frame);
        bool TryConsume(out C2DeformationOutput frame);
        void Reset();
    }
    // Exact original-source vertices with authored simulated bindings. An empty
    // array means the checked background bank/domain is not available yet.
    internal interface IC2SimulatedSourceDomain
    {
        int[] GetSimulatedSourceVertices();
    }
    // What Inspection reads of a backend. No Unity object is in it.
    internal interface IC2DeformationDiagnostics
    {
        void SetDiagnosticMode(bool enabled,bool paused,int stepRequest);
        C2DeformationDebugFrame DebugFrame { get; }
        // Main thread only: the frame's points on the pose captured this frame (it was solved against an older one, so it would trail
        // the body in motion). native: the body in the world; bones: 12 numbers each. Null: switched off, or not there yet.
        float[] BreastsNow(C2DeformationDebugFrame frame, UnityEngine.Vector3[] native);
        float[] LowerNow(C2DeformationDebugFrame frame, float[] bones);
    }
    // One step as it was solved: how far each point is off the pose (xyz, metres). Null: that part is switched off.
    internal sealed class C2DeformationDebugFrame
    {
        internal float[] Breasts, Lower; internal int[] BreastFaces, BreastPins, LowerFaces, LowerPins; internal bool Paused;
    }
    internal enum C2DeformationCoordinates { SubmittedWorldPositions, BindLocalDeltas }

    internal sealed class C2DeformationDefinition
    {
        internal readonly long Instance;
        internal readonly int Generation;
        internal readonly bool Body;
        internal readonly string SourceName;
        // Original mesh bind-space render vertices and exact source triangles.
        // Reduction/transfer/pins must be qualified by a backend; none are invented here.
        internal readonly float[] BindVertices;
        internal readonly int[] Triangles, BoneIndices;
        internal readonly float[] BoneWeights;
        // Exact original source arrays above retain the C2SRC001 identity.
        // A refined clone has a separate output domain; v1 banks must reject it.
        internal readonly C2RefinedRenderLayout RenderLayout;
        // Per source vertex: 0, or 1/2 for a vertex of the left/right nipple (null: unknown).
        internal int[] NippleSides;
        internal string[] BoneNames; // of BoneIndices (null: unknown)
        internal C2DeformationDefinition(long instance, int generation, bool body, string name,
            float[] bindVertices, int[] triangles, int[] boneIndices, float[] boneWeights,
            C2RefinedRenderLayout renderLayout = null)
        {
            Instance=instance; Generation=generation; Body=body; SourceName=name;
            BindVertices=bindVertices; Triangles=triangles; BoneIndices=boneIndices;
            BoneWeights=boneWeights;
            RenderLayout=renderLayout;
        }
    }

    internal sealed class C2DeformationInput
    {
        internal readonly long Instance, Sequence;
        internal readonly int Generation;
        internal readonly double Time;
        internal readonly float Dt;
        // Full native posed world render positions, 3 floats per source vertex.
        internal readonly float[] NativeWorldPositions;
        // Optional complete refined native target, without deformation. Original
        // source rows above are always retained, even when output is expanded.
        internal readonly float[] RenderNativeWorldPositions;
        internal readonly C2NativeCollisionSnapshot CollisionSnapshot;
        // Other characters as bone capsules (ax ay az bx by bz r), replacing their meshes.
        internal float[] CapsuleWide; // flat ones: side direction, half width at a and at b (five numbers each; null: none)
        internal float[] Capsules, CapsuleEnds; internal int CapsuleCount; // ends: radius at b (null: as at a)
        // Detailed fingers: finger segments as solids of their own mesh (C2FastSdf), their world
        // poses (12 floats each: row-major rotation, translation) and segments (C2FingerMesh.Segment).
        internal object[] FingerSdfs, FingerSegments; internal float[] FingerPoses; internal int FingerCount;
        // For the butt and upper thighs (C2LowerBody), null without them: 12 numbers per bone of the body
        // mesh (rows of bind space -> world), and the characters' capsules near them.
        internal float[] BoneMatrices, LowerCapsules, LowerCapsuleEnds, LowerCapsuleWide; internal int LowerCapsuleCount;
        // Mouths drawing the skin in (lips xyz, cavity xyz, reach) and the suction strength.
        internal float[] Mouths; internal int MouthCount; internal float MouthSuction;
        internal delegate void Finisher(C2DeformationOutput output,C2WorkerPool pool);
        internal Finisher Finish; // called with the result on the backend's own thread before it is handed over (null: nothing)
        internal SBSettings Settings=SBSettings.Default; // the character this frame belongs to
        // Other soft-body characters' breast skin as displayed this frame (their soft result):
        // world xyz per vertex and outward triangles. Each side holds its skin outside the other.
        internal float[] PeerVertices; internal int[] PeerTriangles;
        internal C2DeformationInput(long instance, int generation, long sequence, double time,
            float dt, float[] nativeWorld,
            C2NativeCollisionSnapshot collisions,float[] renderNativeWorld)
        {
            Instance=instance; Generation=generation; Sequence=sequence; Time=time; Dt=dt;
            NativeWorldPositions=nativeWorld;
            RenderNativeWorldPositions=renderNativeWorld;
            CollisionSnapshot=collisions;
        }
    }

    internal sealed class C2DeformationOutput
    {
        internal readonly long Instance, SourceSequence;
        internal readonly int Generation;
        internal readonly C2DeformationCoordinates Coordinates;
        // Complete active render layout, exactly 3*renderVertexCount floats;
        // refinement does not change the separate original source identity.
        // World positions refer to SourceSequence, never the current Unity pose.
        internal readonly float[] Values;
        internal readonly bool Supported;
        internal readonly string Status;
        internal readonly double SolverMilliseconds;
        // Optional: the only render rows whose value can differ from the submitted pose
        // (sorted, immutable, the same array for the backend's lifetime). Null: any row.
        internal int[] MovableRows;
        internal C2DeformationOutput(long instance, int generation, long sourceSequence,
            C2DeformationCoordinates coordinates, float[] values, bool supported,
            string status, double solverMilliseconds)
        {
            Instance=instance; Generation=generation; SourceSequence=sourceSequence;
            Coordinates=coordinates; Values=values; Supported=supported;
            Status=status; SolverMilliseconds=solverMilliseconds;
        }
    }
}
