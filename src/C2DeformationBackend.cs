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
    // Optional numeric-only diagnostics. No Unity object crosses this boundary.
    internal interface IC2DeformationDiagnostics
    {
        void SetDiagnosticMode(bool enabled,bool paused,int stepRequest);
        C2DeformationDebugFrame DebugFrame { get; }
    }
    // Main thread only: moves a debug frame's nodes onto the body pose captured this frame
    // (the frame was solved against an older pose, so it trails the body during motion).
    // A backend whose last step had nothing touching the tissue and the tissue back on its
    // animated shape. The host may then stop capturing and simulating until something comes near.
    internal interface IC2RestState
    {
        bool Resting { get; }
    }
    internal interface IC2DebugFramePresenter
    {
        float[] PresentDebugNodes(C2DeformationDebugFrame frame, UnityEngine.Vector3[] currentNativeWorld);
    }
    internal sealed class C2DeformationDebugFrame
    {
        internal readonly float[] WorldNodes;
        internal readonly int[] Triangles,Pins;
        internal readonly C2NativeCollisionSnapshot Collisions;
        internal readonly string Status;
        internal readonly bool Simulated;
        internal readonly double SimulationSeconds,LagSeconds;
        internal readonly long Sequence;
        // Fast solver only: the prop poses this step ended with and the skin it produced.
        internal int SdfCount; internal object[] Sdfs; internal float[] SdfPose, SdfBounds, Output;
        // Fast solver: the animated (reference) node positions this step was solved against.
        internal float[] ReferenceNodes;
        // Small volume: the paint map belongs to the large one. Its point for each point here, and back.
        internal int[] PaintOf, PaintTo;
        // Fast solver: the shapes it collided with this step (world): capsules (a, b, r), spheres
        // (c, r), mouths (lips, cavity, reach), prop bounds (min, max), and the other character's
        // breast skin as a vertex count.
        internal float[] SolverCapsules, SolverSpheres, SolverMouths, SolverBounds;
        internal bool[] SolverBoundsFinger;   // per prop bounds: a detailed finger segment
        internal int SolverCapsuleCount, SolverSphereCount, SolverMouthCount, SolverBoundsCount, SolverTriangleCount, SolverPeerVertices;
        // Detailed fingers the skin was fitted to: segments (C2FingerMesh.Segment) and world poses.
        internal object[] FingerSegments; internal float[] FingerPoses; internal int FingerCount;
        internal C2DeformationDebugFrame(float[] nodes,int[] triangles,int[] pins,
            C2NativeCollisionSnapshot collisions,string status,bool simulated,double seconds,double lag,long sequence)
        {WorldNodes=nodes;Triangles=triangles;Pins=pins;Collisions=collisions;Status=status;Simulated=simulated;SimulationSeconds=seconds;LagSeconds=lag;Sequence=sequence;}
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
        internal readonly int[] Triangles, BoneIndices, Regions;
        internal readonly float[] BoneWeights;
        // Exact original source arrays above retain the C2SRC001 identity.
        // A refined clone has a separate output domain; v1 banks must reject it.
        internal readonly C2RefinedRenderLayout RenderLayout;
        // Per source vertex: 0, or 1/2 for a vertex of the left/right nipple (null: unknown).
        internal int[] NippleSides;
        internal C2DeformationDefinition(long instance, int generation, bool body, string name,
            float[] bindVertices, int[] triangles, int[] boneIndices, float[] boneWeights, int[] regions)
            : this(instance,generation,body,name,bindVertices,triangles,boneIndices,boneWeights,regions,null) { }
        internal C2DeformationDefinition(long instance, int generation, bool body, string name,
            float[] bindVertices, int[] triangles, int[] boneIndices, float[] boneWeights, int[] regions,
            C2RefinedRenderLayout renderLayout)
        {
            Instance=instance; Generation=generation; Body=body; SourceName=name;
            BindVertices=bindVertices; Triangles=triangles; BoneIndices=boneIndices;
            BoneWeights=boneWeights; Regions=regions;
            RenderLayout=renderLayout;
        }
    }

    internal sealed class C2DeformationInput
    {
        internal readonly long Instance, Sequence;
        internal readonly int Generation, PoseRevision, BlendRevision;
        internal readonly double Time;
        internal readonly float Dt;
        // Full native posed world render positions, 3 floats per source vertex.
        // BoneMaps is 12 floats/bone, row-major affine bone.localToWorld*bindpose.
        internal readonly float[] NativeWorldPositions, BoneMaps;
        // Optional complete refined native target, without deformation. Original
        // source rows above are always retained, even when output is expanded.
        internal readonly float[] RenderNativeWorldPositions;
        // A completed admitted local query may contain zero colliders. Missing,
        // building or incomplete inventory is never evidence of empty space.
        internal readonly bool CollisionSnapshotComplete = false;
        internal readonly string CollisionStatus = "unsupported: collision export not connected";
        internal readonly C2NativeCollisionSnapshot CollisionSnapshot;
        // Other characters as bone capsules (ax ay az bx by bz r), replacing their meshes.
        internal float[] Capsules; internal int CapsuleCount;
        // Detailed fingers: her own fingers are among Capsules, fitted to her skin (her own
        // finger primitives in the snapshot are then left out). Never set at present.
        internal bool OwnFingersFitted;
        // Detailed fingers: finger segments as solids of their own mesh (C2FastSdf), their world
        // poses (12 floats each: row-major rotation, translation) and segments (C2FingerMesh.Segment).
        internal object[] FingerSdfs, FingerSegments; internal float[] FingerPoses; internal int FingerCount;
        // Mouths drawing the skin in (lips xyz, cavity xyz, reach) and the suction strength.
        internal float[] Mouths; internal int MouthCount; internal float MouthSuction;
        internal SBSettings Settings=SBSettings.Default; // the character this frame belongs to
        // Other soft-body characters' breast skin as displayed this frame (their soft result):
        // world xyz per vertex and outward triangles. Each side holds its skin outside the other.
        internal float[] PeerVertices; internal int[] PeerTriangles;
        internal C2DeformationInput(long instance, int generation, long sequence, double time,
            float dt, int poseRevision, int blendRevision, float[] nativeWorld, float[] boneMaps)
            : this(instance,generation,sequence,time,dt,poseRevision,blendRevision,nativeWorld,boneMaps,null) { }
        // Optional immutable numeric capture. Admitted-query completeness is
        // distinct from global scene completeness, which remains unknown.
        internal C2DeformationInput(long instance, int generation, long sequence, double time,
            float dt, int poseRevision, int blendRevision, float[] nativeWorld, float[] boneMaps,
            C2NativeCollisionSnapshot collisions)
            : this(instance,generation,sequence,time,dt,poseRevision,blendRevision,nativeWorld,boneMaps,collisions,null) { }
        internal C2DeformationInput(long instance, int generation, long sequence, double time,
            float dt, int poseRevision, int blendRevision, float[] nativeWorld, float[] boneMaps,
            C2NativeCollisionSnapshot collisions,float[] renderNativeWorld)
        {
            Instance=instance; Generation=generation; Sequence=sequence; Time=time; Dt=dt;
            PoseRevision=poseRevision; BlendRevision=blendRevision;
            NativeWorldPositions=nativeWorld; BoneMaps=boneMaps;
            RenderNativeWorldPositions=renderNativeWorld;
            CollisionSnapshot=collisions;
            CollisionSnapshotComplete=collisions!=null && collisions.QueryScopeClosed &&
                collisions.QueryComplete && collisions.RawCandidatesComplete && collisions.RigidDefinitionsComplete;
            CollisionStatus=collisions==null ? "unsupported: collision export not connected" : collisions.Status;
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
