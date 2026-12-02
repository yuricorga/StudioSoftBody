using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Threading;
using Studio;
using UnityEngine;

namespace StudioSoftBody
{
    // RESEARCH SOURCE ONLY. Unity owns meshes, bones, blends and accessories.
    // No pressure solve, XPBD, held-contact recovery or worker launch lives here.
    internal sealed partial class C2SoftMeshContact : IDisposable
    {
        const int MaxMeshes=16, MaxOwnedVertices=500000, MaxMeshVertices=196608;
        const int MaxTriangleIndices=1200000, MaxOutstanding=3, MaxOutputReads=4;
        const int MaxPublishMeshes=3, MaxPublishVertices=196608, MaxActiveBlendShapes=32;
        const int MaxBones=1024, MaxBlendShapes=512;
        const float MaximumWorldDelta=.5f;
        static long nextInstance;

        sealed class Lease
        {
            internal SkinnedMeshRenderer Skin;
            internal Mesh Original, Authoring, Clone;
            internal C2RefinedRenderLayout Refinement;
            internal Vector3[] SourceVertices, AuthoredBase;
            internal int[] SourceTriangles;
            internal BoneWeight[] SourceWeights;
            internal C2TissueProfiles.VertexProfile[] SourceProfiles;
            internal bool BaselineDirty, PendingHasDelta;
            internal int BaselineRevision=-1;
            internal float[] RefSourceWorld, RefBoneMaps, RefAuthored, RefBlend, RefCorrected;
            internal Vector3[] RefBaseA, RefBaseB;
            internal float[] RefTrans;
            internal int[] RefBoneIds;
            internal float[] RefBoneWeights;
            internal bool Body, Uploaded, Dirty, ActiveNow, BoundsLease, BoundsAbandoned, CapturedNow;
            internal int ActiveFrame=-1, Frame, PoseRevision, BlendRevision, NormalBlendRevision;
            internal Bounds OldBounds, WrittenBounds;
            // Vertices always denotes the complete successfully displayed state.
            internal Vector3[] OriginalVertices, Vertices, OriginalNormals, UploadedNormals;
            internal Vector3[] VertexStageA, VertexStageB;
            internal Vector3[] World, AxisX, AxisY, AxisZ, BlendOffset, BlendNormalOffset;
            internal Vector3[] BlendWork, BlendNormalWork, ShapeLow, ShapeHigh, NormalLow, NormalHigh;
            internal Vector3[] NormalBaseWork, NormalDeformedWork, WeldBaseWork, WeldDeformedWork, TriangleBaseCross;
            internal Vector3[] NormalBaseline, NormalDisplayed, NormalStageA, NormalStageB, NormalBaselineSource;
            internal int NormalBaselineBlendRevision=-1, NormalBaselineGeometryRevision=-1;
            internal bool NormalBaselineValid;
            internal BoneWeight[] Weights;
            internal Matrix4x4[] Bind, Matrices;
            internal Transform[] Bones;
            internal bool[] UsedBones;
            internal C2TissueProfiles.BoneProfile[] BoneProfiles;
            internal C2TissueProfiles.VertexProfile[] Profiles;
            internal int[] Triangles, SkinFrame, SkinCheckedRevision, BoneRevision;
            internal int[] ValidMapRevision;
            internal bool[] ValidMap;
            internal long MapValidationBuilds;
            internal int[] NormalWeld, NormalWeldHeads;
            internal bool[] WeldCompatible;
            internal float[] BlendWeights, CapturedWeights;
            internal long Instance, NextSequence, DisplayedSequence, PendingSequence;
            internal int Generation=1;
            internal IC2DeformationBackend Backend;
            internal bool BackendAttempted;
            internal readonly Dictionary<long,Submission> Submitted=new Dictionary<long,Submission>();
            internal Vector3[] Pending, DisplayedDelta;
            internal OwnedCaptureSource OwnedCapture;
            internal int[] SimulatedIds; internal object SimulatedIdsBackend;
            // Breast skin shown to other soft-body characters: the simulated source rows on some
            // breast triangle, and those triangles in compact numbering (fixed per domain).
            internal int[] PeerRows, PeerTriangles; internal int[] PeerIdsKey, PeerTrisKey;
            // Nipples in that skin (compact rows) and the ring of rows around each nipple's base.
            internal int[][] PeerNipples, PeerNippleRings;
            // Packed pose buffers returned by consumed submissions (fast backend only).
            internal readonly Stack<float[]> FreePacked=new Stack<float[]>(),FreeBoneMaps=new Stack<float[]>();
            internal readonly Stack<Matrix4x4[]> FreeMatrices=new Stack<Matrix4x4[]>();
            // Reuse result conversion arrays without ever overwriting a pending
            // or successfully displayed frame. A third stage is lazy fallback
            // for multiple valid outputs consumed before publication.
            internal Vector3[] DeltaStageA, DeltaStageB, DeltaStageC;
            internal float PendingTime, LastPublishedAt;
            internal string Status="unsupported: no qualified backend connected";
            internal double SolverMilliseconds;
            internal int BoundsFrame=-1, BoundsPoseRevision=-1;
            internal Vector3[] BoundsDelta;
            internal Matrix4x4 BoundsBasis;
            internal CapturedMapValidation CapturedMaps;
            internal MapWeightValidation ProofWeights;
            // Rows the solver can move (sorted, immutable, from the backend). Every other row's
            // delta is exactly zero, so per-frame passes visit only these. Null: full passes.
            internal int[] SparseRows; internal bool SparseDisabled;
            internal readonly HashSet<Vector3[]> SyncedVertexStages=new HashSet<Vector3[]>(), UncleanDeltaStages=new HashSet<Vector3[]>();
            internal SparseNormalTopology SparseNormals; internal bool NormalBaselineSparse;
            internal Vector3[] RefreshZeroDelta;
            internal int[] SoftRows; internal C2TissueProfiles.VertexProfile[] SoftRowsProfiles;
            // What the last shared-cohort upload showed: settling compares against it.
            internal Vector3[] SettleVertices, SettleBase;
        }
        sealed class Submission
        {
            internal long Sequence;
            internal float Time;
            internal int MaterialRevision;
            // Packed source-world snapshot. This is also the native input for
            // the ordinary render domain, avoiding a Vector3 clone plus a
            // second float-pack copy for every submitted frame.
            internal float[] NativeWorld;
            // NativeWorld came from the lease pool and returns to it once its
            // result is consumed (the fast backend has finished with it then).
            internal bool PooledNativeWorld;
            internal float[] PooledBoneMaps;   // the input's packed bone maps (unused by the fast backend)
            internal Matrix4x4[] Matrices;
            internal SubmittedMapValidation ValidatedMaps;
        }
        // Only a complete successful native capture may issue this stamp. It is
        // tied to the exact lease buffers/revisions, never a current-pose hint
        // used to validate an unrelated asynchronous result.
        sealed class CapturedMapValidation
        {
            internal readonly long Instance;
            internal readonly int Generation,Frame,Pose,Blend,Count;
            internal readonly Matrix4x4[] Matrices;
            internal readonly BoneWeight[] Weights;
            internal readonly Vector3[] World;
            readonly Matrix4x4[] checkedMatrices;
            readonly MapWeightValidation checkedWeights;
            internal CapturedMapValidation(Lease mesh)
            {Instance=mesh.Instance;Generation=mesh.Generation;Frame=mesh.Frame;Pose=mesh.PoseRevision;Blend=mesh.BlendRevision;
                Count=mesh.World.Length;Matrices=mesh.Matrices;Weights=mesh.Weights;World=mesh.World;
                checkedMatrices=(Matrix4x4[])mesh.Matrices.Clone();checkedWeights=mesh.ProofWeights;}
            internal bool MatchesMaps(Matrix4x4[] snapshot)
            {
                if(snapshot==null||snapshot.Length!=checkedMatrices.Length)return false;
                for(int b=0;b<checkedMatrices.Length;b++)if(!SameSkinMatrix(checkedMatrices[b],snapshot[b]))return false;
                return true;
            }
            internal bool MatchesWeights(BoneWeight[] snapshot)
            {return checkedWeights!=null&&checkedWeights.Matches(snapshot);}
        }
        sealed class MapWeightValidation
        {
            readonly BoneWeight[] owner,checkedWeights;
            internal MapWeightValidation(BoneWeight[] source)
            {owner=source;checkedWeights=(BoneWeight[])source.Clone();}
            internal bool Matches(BoneWeight[] source)
            {
                if(!ReferenceEquals(owner,source)||source.Length!=checkedWeights.Length)return false;
                for(int v=0;v<source.Length;v++)
                {
                    BoneWeight a=source[v],b=checkedWeights[v];
                    if(a.boneIndex0!=b.boneIndex0||a.boneIndex1!=b.boneIndex1||a.boneIndex2!=b.boneIndex2||a.boneIndex3!=b.boneIndex3||
                        a.weight0!=b.weight0||a.weight1!=b.weight1||a.weight2!=b.weight2||a.weight3!=b.weight3)return false;
                }
                return true;
            }
        }
        sealed class SubmittedMapValidation
        {
            readonly long instance,sequence;
            readonly int generation,count;
            readonly Matrix4x4[] submittedMatrices;
            readonly float[] submittedWorld;
            readonly BoneWeight[] weights;
            readonly CapturedMapValidation capture;
            internal SubmittedMapValidation(Lease mesh,Submission source,CapturedMapValidation validation)
            {
                instance=mesh.Instance;generation=mesh.Generation;sequence=source.Sequence;count=source.NativeWorld.Length/3;
                submittedMatrices=source.Matrices;submittedWorld=source.NativeWorld;weights=mesh.Weights;
                capture=validation;
            }
            internal bool Matches(Lease mesh,Submission source,int vertexCount)
            {
                if(instance!=mesh.Instance||generation!=mesh.Generation||sequence!=source.Sequence||count!=vertexCount||
                    !ReferenceEquals(weights,mesh.Weights)||!ReferenceEquals(submittedMatrices,source.Matrices)||
                    !ReferenceEquals(submittedWorld,source.NativeWorld))return false;
                return capture.MatchesMaps(source.Matrices)&&capture.MatchesWeights(mesh.Weights);
            }
        }
        struct NormalSeamKey : IEquatable<NormalSeamKey>
        {
            internal Vector3 Point, Normal;
            public bool Equals(NormalSeamKey other) { return Point.Equals(other.Point)&&Normal.Equals(other.Normal); }
            public override bool Equals(object value) { return value is NormalSeamKey&&Equals((NormalSeamKey)value); }
            public override int GetHashCode() { unchecked { return Point.GetHashCode()*397^Normal.GetHashCode(); } }
        }
        readonly OCIChar actor;
        readonly Transform root;
        readonly List<Lease> meshes=new List<Lease>();
        readonly List<long> removeSequences=new List<long>(MaxOutstanding);
        readonly Dictionary<int,Mesh> blockedRefinements=new Dictionary<int,Mesh>();
        sealed class PhaseTiming
        {
            internal long Calls, Ticks;
            internal void Add(long started) { Calls++; Ticks+=Stopwatch.GetTimestamp()-started; }
        }
        readonly PhaseTiming applyTiming=new PhaseTiming(),captureTiming=new PhaseTiming(),collisionTiming=new PhaseTiming(),
            consumeTiming=new PhaseTiming(),publishTiming=new PhaseTiming(),normalTiming=new PhaseTiming(),setterTiming=new PhaseTiming(),
            boundsTiming=new PhaseTiming(),submitTiming=new PhaseTiming(),followerTiming=new PhaseTiming(),overlayTiming=new PhaseTiming();
        long normalBaselineBuilds,mapValidationBuilds,boundsDuplicateSkips,validatedMapSubmissions,zeroWorldDeltaFastPaths,unchangedOutputsSkipped;
        readonly float[] regionStrength={1f,1f,1f,1f,1f,1f,1f};
        IC2DeformationFactory factory;
        C2NativeCollisionSnapshotExporter collisionExporter;
        C2Environment collisionWorld;
        readonly Bounds[] collisionRegions=new Bounds[6];
        readonly bool[] collisionRegionUsed=new bool[6];
        string collisionStatus="unsupported: collision export not connected";
        bool disposed, cageEnabled=true;
        float softStrength=.8f, firmStrength=.35f, cageSoftness=.9f, retention=.96f, damping=.6f;
        float nextRefresh, lastMilliseconds, submittedSoftness=float.NaN, submittedCompression=float.NaN;
        int frame=-1, materialRevision, ownedVertices, unsupported, rejectedFrames, published;
        long totalPublished;
        string lastRejection="none";
        string note="unsupported: no qualified backend connected";
        // Rest mode (C2FastSoftBackend.ContactOnly): while nothing is near the breasts and the
        // tissue is back on its animated shape, nothing is captured or simulated and the native
        // skin is shown. A light probe looks for colliders near the breasts and wakes it.
        const float WakeMargin=.03f; const int SleepFrames=30, ProbeEvery=2;
        bool asleep; int restFrames, probeCounter;
        readonly C2BoneCapsules boneCapsules=new C2BoneCapsules();
        readonly Vector3[] breastLocal=new Vector3[2]; readonly float[] breastRadius=new float[2];
        readonly Transform[] breastBone=new Transform[2]; int breastCount;
        readonly Vector3[] breastCentre=new Vector3[2]; readonly Bounds[] probeRegions=new Bounds[2];
        internal bool Asleep { get { return asleep; } }
        bool diagnosticMode,diagnosticPaused,diagnosticMesh=true,diagnosticPins=true,diagnosticColliders=true;
        int diagnosticStep;
        C2DeformationOverlay diagnosticOverlay;
        internal C2DeformationDebugFrame InspectionFrame {get;private set;}
        string diagnosticStatus="Take control to inspect the simulation.";
        internal string DiagnosticLine {get{return diagnosticOverlay!=null&&!String.IsNullOrEmpty(diagnosticOverlay.VisibilityIssue)?
            diagnosticOverlay.VisibilityIssue+" "+diagnosticStatus:diagnosticStatus;}}
        internal void SetDiagnosticOptions(bool enabled,bool paused,int stepRequest,bool showMesh,bool showPins,bool showColliders)
        {
            // Overlay/scheduling changes do not own the physical tissue state.
            diagnosticMode=enabled;
            diagnosticPaused=paused;diagnosticStep=stepRequest;diagnosticMesh=showMesh;
            diagnosticPins=showPins;diagnosticColliders=showColliders;
            if(!enabled&&diagnosticOverlay!=null)diagnosticOverlay.Clear();
        }
        void UpdateDiagnosticOverlay()
        {
            long started=Stopwatch.GetTimestamp();
            try { UpdateDiagnosticOverlayCore(); } finally { overlayTiming.Add(started); }
        }
        void UpdateDiagnosticOverlayCore()
        {
            if(!diagnosticMode){diagnosticStatus="Inspection off; continuous simulation remains active.";return;}
            C2DeformationDebugFrame debug=null; float[] shown=null;
            for(int i=0;i<meshes.Count;i++)
            {
                IC2DeformationDiagnostics source=meshes[i].Backend as IC2DeformationDiagnostics;
                if(source!=null){debug=source.DebugFrame;if(debug!=null)
                {
                    // Draw it on the pose captured this frame (it was solved against an older one).
                    IC2DebugFramePresenter presenter=meshes[i].Backend as IC2DebugFramePresenter;
                    if(presenter!=null&&meshes[i].CapturedNow)shown=presenter.PresentDebugNodes(debug,meshes[i].World);
                    break;
                }}
            }
            if(diagnosticOverlay==null)
            {
                GameObject overlayRoot=new GameObject("C2.SimulationInspection");
                diagnosticOverlay=overlayRoot.AddComponent<C2DeformationOverlay>();
            }
            InspectionFrame=debug;
            Camera camera=Camera.main;
            if(Studio.Studio.IsInstance()&&Studio.Studio.Instance.cameraCtrl!=null)
            {
                Camera actual=Studio.Studio.Instance.cameraCtrl.GetComponent<Camera>();
                if(actual!=null)camera=actual;
            }
            diagnosticOverlay.RenderCamera=camera;
            diagnosticOverlay.SetFrame(debug,shown,diagnosticMesh,diagnosticPins,diagnosticColliders);
            diagnosticStatus=debug==null?"Waiting for mesh preparation. No physics step shown.":
                (debug.Simulated?"Cyan: simulated":"Amber: reference")+"; sim "+debug.SimulationSeconds.ToString("F2")+"s; behind "+debug.LagSeconds.ToString("F2")+"s\n"+debug.Status;
        }

        internal C2SoftMeshContact(OCIChar target, Transform skeleton, Transform guide,
            Transform upperChest, float legLength)
        { actor=target; root=skeleton; Refresh(); }
        internal string Line
        {
            get
            {
                string states="";
                for(int i=0;i<meshes.Count;i++) states+=(i==0?"":" | ")+meshes[i].Original.name+": "+meshes[i].Status;
                return "Experimental cloth body: "+meshes.Count+" private meshes / "+ownedVertices+
                    "v; published this frame "+published+", total solver frames "+totalPublished+
                    ", rejected frames "+rejectedFrames+" (last: "+lastRejection+"), unsupported "+unsupported+
                    "; host "+lastMilliseconds.ToString("F2")+" ms; "+note+(states.Length>0?"; "+states:"")+
                    (diagnosticMode?"; "+DiagnosticLine+(diagnosticOverlay==null?"":"; "+diagnosticOverlay.Summary):"");
            }
        }
        internal string Summary
        { get { return factory==null?"Unsupported: no qualified deformation backend connected.":
            "Experimental breast simulation; "+totalPublished+" complete solver mesh frames published. "+note; } }

        // Cumulative instance-lifetime counters. Phases are inclusive: publication
        // includes normals, setters and bounds; apply includes every host phase.
        // Formatting allocates only when the diagnostic API explicitly requests it.
        internal string PerformanceJson()
        {
            StringBuilder json=new StringBuilder(1400);
            json.Append("{\"schemaVersion\":1,\"scope\":\"host\",\"cumulativeSince\":\"instance-created\",\"stopwatchFrequency\":");
            json.Append(Stopwatch.Frequency.ToString(CultureInfo.InvariantCulture));
            json.Append(",\"applyCalls\":").Append(applyTiming.Calls.ToString(CultureInfo.InvariantCulture));
            json.Append(",\"applyTicks\":").Append(applyTiming.Ticks.ToString(CultureInfo.InvariantCulture));
            json.Append(",\"applyMs\":").Append(TicksToMilliseconds(applyTiming.Ticks).ToString("R",CultureInfo.InvariantCulture));
            json.Append(",\"phases\":{");
            AppendPhase(json,"capture",captureTiming,false);AppendPhase(json,"collisions",collisionTiming,true);
            AppendPhase(json,"consume",consumeTiming,true);AppendPhase(json,"publish",publishTiming,true);
            AppendPhase(json,"normals",normalTiming,true);AppendPhase(json,"setters",setterTiming,true);
            AppendPhase(json,"bounds",boundsTiming,true);AppendPhase(json,"submit",submitTiming,true);
            AppendPhase(json,"followers",followerTiming,true);AppendPhase(json,"overlay",overlayTiming,true);
            json.Append("},\"normalBaselineBuilds\":").Append(normalBaselineBuilds.ToString(CultureInfo.InvariantCulture));
            json.Append(",\"mapValidationBuilds\":").Append(mapValidationBuilds.ToString(CultureInfo.InvariantCulture));
            json.Append(",\"boundsDuplicateSkips\":").Append(boundsDuplicateSkips.ToString(CultureInfo.InvariantCulture));
            json.Append(",\"validatedMapSubmissions\":").Append(validatedMapSubmissions.ToString(CultureInfo.InvariantCulture));
            json.Append(",\"zeroWorldDeltaFastPaths\":").Append(zeroWorldDeltaFastPaths.ToString(CultureInfo.InvariantCulture));
            json.Append(",\"parts\":{");
            for(int i=0;i<PartNames.Length;i++)json.Append(i==0?"":",").Append('"').Append(PartNames[i]).Append("\":").Append((PartTicks[i]*1000.0/Stopwatch.Frequency).ToString("F1",CultureInfo.InvariantCulture));
            json.Append('}');
            json.Append(",\"refinedBaselineKept\":").Append(refinedBaselineKept.ToString(CultureInfo.InvariantCulture));
            json.Append(",\"refinedBaselineBuilds\":").Append(refinedBaselineBuilds.ToString(CultureInfo.InvariantCulture));
            json.Append(",\"unchangedOutputsSkipped\":").Append(unchangedOutputsSkipped.ToString(CultureInfo.InvariantCulture));
            json.Append(",\"collisionExport\":").Append(collisionExporter==null?"null":collisionExporter.PerformanceJson());
            json.Append('}');return json.ToString();
        }
        static double TicksToMilliseconds(long ticks) { return ticks*(1000.0/Stopwatch.Frequency); }
        static void AppendPhase(StringBuilder json,string name,PhaseTiming timing,bool comma)
        {
            if(comma)json.Append(',');json.Append('"').Append(name).Append("\":{\"calls\":");
            json.Append(timing.Calls.ToString(CultureInfo.InvariantCulture));
            json.Append(",\"ticks\":").Append(timing.Ticks.ToString(CultureInfo.InvariantCulture));
            json.Append(",\"ms\":").Append(TicksToMilliseconds(timing.Ticks).ToString("R",CultureInfo.InvariantCulture)).Append('}');
        }

        // Explicit research wiring only; the default constructor stays native.
        internal void SetBackendFactory(IC2DeformationFactory value)
        {
            if(ReferenceEquals(factory,value))return;
            Reset();
            // A new optional layout is a new lease, never a resize of a live
            // worker's original source domain or an existing follower binding.
            for(int i=0;i<meshes.Count;i++)Release(meshes[i]);meshes.Clear();ownedVertices=0;
            blockedRefinements.Clear();factory=value; frame=-1;nextRefresh=0;Refresh();
            note=value==null?"unsupported: no backend":"explicit backend connected; awaiting native-body collision capture";
        }
        internal void ResetEnvironment(){Reset();blockedRefinements.Clear();frame=-1;}
        internal void SetRegionSettings(float soft, float firm)
        {
            soft=Clamp(soft,0f,1f,.8f); firm=Clamp(firm,0f,1f,.35f);
            if(softStrength!=soft||firmStrength!=firm)materialRevision++;
            softStrength=soft; firmStrength=firm;
        }
        internal void SetRegionStrength(C2TissueProfiles.Region region, float multiplier)
        {
            int i=(int)region;
            if(i<0||i>=regionStrength.Length||!Finite(multiplier))return;
            float value=Mathf.Clamp(multiplier,0f,2f);
            if(regionStrength[i]!=value)materialRevision++;
            regionStrength[i]=value;
        }
        internal void SetCageSettings(bool enabled,float softness,float volumeRetention,float valueDamping)
        {
            softness=Clamp(softness,0f,1f,.9f); volumeRetention=Clamp(volumeRetention,0f,1f,.96f);
            valueDamping=Clamp(valueDamping,0f,1f,.6f);
            if(cageEnabled!=enabled||cageSoftness!=softness||retention!=volumeRetention||damping!=valueDamping)materialRevision++;
            cageEnabled=enabled; cageSoftness=softness; retention=volumeRetention; damping=valueDamping;
        }
        internal void Apply(C2Environment world,float dt,float softness,float maxCompression)
        {
            if(disposed)return;
            if(world==null||!cageEnabled)
            { Reset(); frame=-1; note=world==null?"off; native skin restored":"deformation disabled; native skin restored"; return; }
            if(frame==Time.frameCount)return;
            frame=Time.frameCount; long applyStarted=Stopwatch.GetTimestamp(); published=0;
            try
            {
                if(asleep)
                {
                    if(!C2FastSoftBackend.ContactOnly||factory==null||ProbeWake(world))WakeUp();
                    else{note="resting: nothing near the breasts; native skin shown, no capture or simulation";return;}
                }
                // Exact successful follower compensation is removed before native pose capture.
                long followerStarted=Stopwatch.GetTimestamp();
                try { BeginSurfaceFollowers(); } finally { followerTiming.Add(followerStarted); }
                if(Time.realtimeSinceStartup>=nextRefresh||Changed())Refresh();
                dt=Clamp(dt,.001f,.05f,1f/60f); softness=Clamp(softness,0f,1f,.8f);
                maxCompression=Clamp(maxCompression,.1f,.9f,.75f);
                if(softness!=submittedSoftness||maxCompression!=submittedCompression)materialRevision++;
                submittedSoftness=softness; submittedCompression=maxCompression;
                if(factory!=null&&!ReferenceEquals(collisionWorld,world))
                { Reset(); collisionWorld=world; }
                bool allCaptured=true; int publishVertices=0;
                // Complete every native body capture before exporting contacts or
                // publishing deformation. Garments share this one immutable DTO.
                for(int m=0;m<meshes.Count;m++)
                {
                    Lease mesh=meshes[m];mesh.CapturedNow=false;CheckBoundsOwnership(mesh);
                    if(!Active(mesh)) { Restore(mesh); continue; }
                    string reason;
                    if(!Capture(mesh,out reason))
                    {
                        if(mesh.Refinement!=null)SuspendRefinement(mesh,"unsupported native refinement pose: "+reason);
                        else{mesh.Status="waiting for valid native pose; retained skin/state: "+reason;}
                        allCaptured=false;continue;
                    }
                    mesh.CapturedNow=true;
                }
                C2NativeCollisionSnapshot collisions=CaptureCollisions(world);
                for(int m=0;m<meshes.Count;m++)
                {
                    Lease mesh=meshes[m];if(!mesh.CapturedNow)continue;
                    EnsureBackend(mesh);
                    IC2DeformationDiagnostics diagnostics=mesh.Backend as IC2DeformationDiagnostics;
                    if(diagnostics!=null)diagnostics.SetDiagnosticMode(diagnosticMode,diagnosticPaused,diagnosticStep);
                    Consume(mesh);
                    if(mesh.Pending!=null)
                    {
                        if(published<MaxPublishMeshes&&publishVertices+mesh.Vertices.Length<=MaxPublishVertices)
                        {
                            if(Publish(mesh)) { published++; publishVertices+=mesh.Vertices.Length; }
                        }
                        else mesh.Status="publish capacity deferred; previous complete display retained";
                    }
                    if(mesh.Refinement!=null&&mesh.BaselineDirty)
                    {
                        if(published<MaxPublishMeshes&&publishVertices+mesh.Vertices.Length<=MaxPublishVertices)
                        {if(RefreshRefinedDisplay(mesh)){published++;publishVertices+=mesh.Vertices.Length;}}
                        else{SuspendRefinement(mesh,"refinement publication capacity; original source restored without buffer upload");continue;}
                    }
                    if(mesh.Uploaded&&mesh.NormalBlendRevision!=mesh.BlendRevision)
                    {
                        // Native blends can change while an asynchronous result is
                        // pending. Refresh normals from the displayed delta, never
                        // from that newer pending output, and never reset solver age.
                        if(published<MaxPublishMeshes&&publishVertices+mesh.Vertices.Length<=MaxPublishVertices)
                        {
                            if(RefreshDisplayedNormals(mesh)) { published++; publishVertices+=mesh.Vertices.Length; }
                        }
                        else
                        { Restore(mesh); mesh.Status="unsupported publication capacity: native blend normals unavailable; native skin restored"; }
                    }
                    if(mesh.Uploaded&&mesh.DisplayedDelta!=null)UpdateBounds(mesh,mesh.DisplayedDelta);
                    Submit(mesh,dt,softness,maxCompression,collisions);
                }
                followerStarted=Stopwatch.GetTimestamp();
                try { if(allCaptured)ApplySurfaceFollowers(); else RestoreSurfaceFollowers(); }
                finally { followerTiming.Add(followerStarted); }
                UpdateDiagnosticOverlay();
                note=factory==null?"unsupported: no qualified backend connected":
                    collisionStatus+"; raw material settings require backend calibration";
                if(C2FastSoftBackend.ContactOnly&&factory!=null)
                {
                    bool rest=allCaptured&&meshes.Count>0;
                    for(int m=0;m<meshes.Count&&rest;m++)
                    {
                        if(!meshes[m].CapturedNow)continue;
                        IC2RestState state=meshes[m].Backend as IC2RestState;
                        if(state==null||!state.Resting)rest=false;
                    }
                    if(rest&&(!UpdateBreastSpheres()||Near(collisions,breastCentre,breastRadius,breastCount,WakeMargin)||
                        NearCapsules(boneCapsules,breastCentre,breastRadius,breastCount,WakeMargin)))rest=false;
                    restFrames=rest?restFrames+1:0;
                    if(restFrames>=SleepFrames)EnterSleep();
                }
            }
            catch(Exception error)
            { note="retaining valid skin after "+error.GetType().Name+"; retrying fresh capture"; }
            finally
            {
                long elapsed=Stopwatch.GetTimestamp()-applyStarted;applyTiming.Calls++;applyTiming.Ticks+=elapsed;
                lastMilliseconds=(float)TicksToMilliseconds(elapsed);
            }
        }
        C2NativeCollisionSnapshot CaptureCollisions(C2Environment world)
        {
            long started=Stopwatch.GetTimestamp();
            try { return CaptureCollisionsCore(world); } finally { collisionTiming.Add(started); }
        }
        C2NativeCollisionSnapshot CaptureCollisionsCore(C2Environment world)
        {
            if(factory==null)return null;
            Array.Clear(collisionRegionUsed,0,collisionRegionUsed.Length);
            for(int m=0;m<meshes.Count;m++)
            {
                Lease mesh=meshes[m];
                if(mesh.Body&&mesh.CapturedNow)IncludeNativeSoftRegions(mesh,collisionRegions,collisionRegionUsed);
            }
            int count=0;
            for(int region=0;region<collisionRegions.Length;region++)
                if(collisionRegionUsed[region])
                {
                    Bounds bounds=collisionRegions[region];
                    if(region==0){Bounds q=bounds;q.Expand(.4f);boneCapsules.Update(actor,q);}
                    // The host accepts up to 0.5m Euclidean displacement. This
                    // per-axis envelope covers that entire admitted movement.
                    bounds.Expand(2f*MaximumWorldDelta);collisionRegions[count++]=bounds;
                }
            if(count==0)
            {
                collisionStatus="unsupported: no current native body soft-region bounds";return null;
            }
            if(collisionExporter==null)collisionExporter=new C2NativeCollisionSnapshotExporter();
            C2NativeCollisionSnapshot snapshot=collisionExporter.Capture(world,collisionRegions,count,true);
            collisionStatus=snapshot.Status;return snapshot;
        }
        // The soft region's rows are fixed per profile array: keep their list and take the
        // box with plain floats (same box as encapsulating every soft row).
        static void IncludeNativeSoftRegions(Lease mesh,Bounds[] regions,bool[] used)
        {
            Vector3[] native=mesh.World;C2TissueProfiles.VertexProfile[] profiles=mesh.Profiles;
            if(native==null||profiles==null||native.Length!=profiles.Length){IncludeNativeSoftRegions(native,profiles,regions,used);return;}
            if(!ReferenceEquals(mesh.SoftRowsProfiles,profiles))
            {
                List<int> rows=new List<int>();
                for(int v=0;v<profiles.Length;v++)if((int)profiles[v].Region-1==0)rows.Add(v);
                mesh.SoftRows=rows.ToArray();mesh.SoftRowsProfiles=profiles;
            }
            int[] soft=mesh.SoftRows;if(soft.Length==0)return;
            float minX=float.PositiveInfinity,minY=float.PositiveInfinity,minZ=float.PositiveInfinity;
            float maxX=float.NegativeInfinity,maxY=float.NegativeInfinity,maxZ=float.NegativeInfinity;
            for(int q=0;q<soft.Length;q++)
            {
                Vector3 p=native[soft[q]];
                if(p.x<minX)minX=p.x;if(p.x>maxX)maxX=p.x;
                if(p.y<minY)minY=p.y;if(p.y>maxY)maxY=p.y;
                if(p.z<minZ)minZ=p.z;if(p.z>maxZ)maxZ=p.z;
            }
            Bounds box=new Bounds();box.SetMinMax(new Vector3(minX,minY,minZ),new Vector3(maxX,maxY,maxZ));
            if(!used[0]){regions[0]=box;used[0]=true;}
            else{Bounds bounds=regions[0];bounds.Encapsulate(box);regions[0]=bounds;}
        }
        static void IncludeNativeSoftRegions(Vector3[] native,C2TissueProfiles.VertexProfile[] profiles,Bounds[] regions,bool[] used)
        {
            for(int v=0;v<native.Length;v++)
            {
                int region=(int)profiles[v].Region-1;
                if(region!=0)continue; // Firm skull/hands/feet are not query extent.
                Vector3 point=native[v];
                if(!used[region]){regions[region]=new Bounds(point,Vector3.zero);used[region]=true;}
                else {Bounds bounds=regions[region];bounds.Encapsulate(point);regions[region]=bounds;}
            }
        }
        void ReleaseCollisionExporter()
        {
            if(collisionExporter!=null){collisionExporter.Dispose();collisionExporter=null;}
            collisionWorld=null;Array.Clear(collisionRegionUsed,0,collisionRegionUsed.Length);
        }
        bool Changed()
        {
            for(int i=0;i<meshes.Count;i++)
                if(meshes[i].Skin==null||meshes[i].Skin.sharedMesh!=meshes[i].Clone)return true;
            return false;
        }
        void Refresh()
        {
            nextRefresh=Time.realtimeSinceStartup+1f;
            for(int i=meshes.Count-1;i>=0;i--)
                if(!Active(meshes[i])) { Release(meshes[i]); meshes.RemoveAt(i); }
            ownedVertices=0; unsupported=0;
            for(int i=0;i<meshes.Count;i++)ownedVertices+=meshes[i].Vertices.Length;
            if(root==null) { note="unsupported: native skeleton unavailable"; return; }
            SkinnedMeshRenderer[] skins=root.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            for(int pass=0;pass<2;pass++)
                for(int s=0;s<skins.Length;s++)
                {
                    SkinnedMeshRenderer skin=skins[s];
                    if(skin==null||!skin.enabled||!skin.gameObject.activeInHierarchy||skin.sharedMesh==null)continue;
                    int kind=MeshKind(skin); if(kind!=0||(pass==0)!=(kind==0))continue;
                    bool found=false;
                    for(int n=0;n<meshes.Count;n++)if(meshes[n].Skin==skin) { found=true; break; }
                    if(found)continue;
                    string why;
                    if(!BreastBodySupported(skin.sharedMesh,out why)) { unsupported++; note="unsupported body "+skin.sharedMesh.name+": "+why; continue; }
                    if(meshes.Count>=MaxMeshes||ownedVertices+skin.sharedMesh.vertexCount>MaxOwnedVertices)
                    { unsupported++; note="unsupported ownership capacity: "+skin.name; continue; }
                    string reason; Lease mesh=Acquire(skin,kind==0,out reason);
                    if(mesh==null) { unsupported++; note="unsupported "+skin.name+": "+reason; }
                    else { meshes.Add(mesh); ownedVertices+=mesh.Vertices.Length; }
                }
        }
        // 0.3.7: any body whose breast vertices sit where the bank's source has them (BP, SAC,
        // Profundis, LO, Moderchan... uncensors); checked once per body mesh asset.
        static readonly Dictionary<int,string> breastBodies=new Dictionary<int,string>();
        static bool BreastBodySupported(Mesh mesh,out string reason)
        {
            int id=mesh.GetInstanceID();
            if(!breastBodies.TryGetValue(id,out reason))
            {
                if(!C2PreparedNativeBank.BodyMatchesReference(mesh.vertices,out reason)&&reason==null)reason="breast vertices differ";
                breastBodies[id]=reason;
            }
            return reason==null;
        }
        Lease Acquire(SkinnedMeshRenderer skin,bool body,out string reason)
        {
            reason="unreadable mesh/skin data"; Lease mesh=null;
            try
            {
                Mesh source=skin.sharedMesh; Transform[] bones=skin.bones;
                Mesh blocked;
                if(blockedRefinements.TryGetValue(skin.GetInstanceID(),out blocked)&&blocked==source)
                {reason="refinement suspended for this source; explicit environment/factory reset required";return null;}
                if(source==null||source.vertexCount<1||source.vertexCount>MaxMeshVertices||bones==null||bones.Length==0||
                    bones.Length>MaxBones||source.blendShapeCount>MaxBlendShapes)
                { reason="vertex/bone/blend capacity or missing skin bones"; return null; }
                Vector3[] vertices=source.vertices, normals=source.normals;
                BoneWeight[] weights=source.boneWeights; Matrix4x4[] bind=source.bindposes; int[] triangles=source.triangles;
                if(weights.Length!=vertices.Length||normals.Length!=vertices.Length||bind.Length!=bones.Length)
                { reason="weights, normals or bind-pose layout"; return null; }
                if(triangles.Length==0||triangles.Length%3!=0||triangles.Length>MaxTriangleIndices)
                { reason="triangle topology capacity/layout"; return null; }
                for(int t=0;t<triangles.Length;t++)if(triangles[t]<0||triangles[t]>=vertices.Length)
                { reason="invalid source triangle"; return null; }
                mesh=new Lease(); int count=vertices.Length;
                mesh.Skin=skin; mesh.Original=source; mesh.Body=body; mesh.OriginalVertices=vertices;
                mesh.Vertices=(Vector3[])vertices.Clone(); mesh.OriginalNormals=normals; mesh.UploadedNormals=(Vector3[])normals.Clone();
                mesh.Triangles=triangles; mesh.Weights=weights; mesh.Bind=bind; mesh.Bones=bones;
                mesh.Matrices=new Matrix4x4[bones.Length]; mesh.BoneRevision=new int[bones.Length]; mesh.UsedBones=new bool[bones.Length];
                mesh.BoneProfiles=C2TissueProfiles.Build(bones,root); mesh.Profiles=new C2TissueProfiles.VertexProfile[count];
                mesh.World=new Vector3[count]; mesh.AxisX=new Vector3[count]; mesh.AxisY=new Vector3[count]; mesh.AxisZ=new Vector3[count];
                mesh.SkinFrame=new int[count]; mesh.SkinCheckedRevision=new int[count];
                mesh.ValidMapRevision=new int[count];mesh.ValidMap=new bool[count];
                mesh.BlendOffset=new Vector3[count]; mesh.BlendNormalOffset=new Vector3[count];
                mesh.BlendWeights=new float[source.blendShapeCount]; mesh.CapturedWeights=new float[source.blendShapeCount];
                int shapeCount=source.blendShapeCount>0?count:0;
                mesh.BlendWork=new Vector3[shapeCount]; mesh.BlendNormalWork=new Vector3[shapeCount];
                mesh.ShapeLow=new Vector3[shapeCount]; mesh.ShapeHigh=new Vector3[shapeCount];
                mesh.NormalLow=new Vector3[shapeCount]; mesh.NormalHigh=new Vector3[shapeCount];
                for(int s=0;s<mesh.BlendWeights.Length;s++)mesh.BlendWeights[s]=float.NaN;
                for(int v=0;v<count;v++)
                {
                    if(!Finite(vertices[v])||!Finite(normals[v])||!ValidWeights(mesh,weights[v]))
                    { reason="nonfinite vertex/normal or invalid native skin weights"; Release(mesh); return null; }
                    mesh.Profiles[v]=C2TissueProfiles.Sample(weights[v],mesh.BoneProfiles);
                    mesh.SkinFrame[v]=mesh.SkinCheckedRevision[v]=mesh.ValidMapRevision[v]=-1;
                }
                BuildNormalSeams(mesh);
                mesh.Instance=Interlocked.Increment(ref nextInstance);
                PrepareRefinement(mesh);
                if(ownedVertices+mesh.OriginalVertices.Length>MaxOwnedVertices)
                {reason="refined ownership capacity";Release(mesh);return null;}
                mesh.Clone=UnityEngine.Object.Instantiate(mesh.Authoring) as Mesh;
                if(mesh.Clone==null) { reason="private clone unavailable"; Release(mesh); return null; }
                mesh.Clone.name=source.name+" [C2 external deformation research]";
                mesh.Clone.hideFlags=HideFlags.DontSave; mesh.Clone.MarkDynamic();
                mesh.OldBounds=skin.localBounds; skin.sharedMesh=mesh.Clone;
                return mesh;
            }
            catch(Exception error) { reason=error.GetType().Name; if(mesh!=null)Release(mesh); return null; }
        }
        static bool ValidWeights(Lease mesh,BoneWeight weight)
        {
            float sum=weight.weight0+weight.weight1+weight.weight2+weight.weight3;
            return Finite(sum)&&Mathf.Abs(sum-1f)<.001f&&
                ValidInfluence(mesh,weight.boneIndex0,weight.weight0)&&ValidInfluence(mesh,weight.boneIndex1,weight.weight1)&&
                ValidInfluence(mesh,weight.boneIndex2,weight.weight2)&&ValidInfluence(mesh,weight.boneIndex3,weight.weight3);
        }
        static bool ValidInfluence(Lease mesh,int bone,float weight)
        {
            if(!Finite(weight)||weight<0f)return false;
            if(weight==0f)return true;
            if(bone<0||bone>=mesh.Bones.Length||mesh.Bones[bone]==null)return false;
            mesh.UsedBones[bone]=true; return true;
        }
        static bool Active(Lease mesh)
        {
            int current=Time.frameCount;
            if(mesh.ActiveFrame!=current)
            {
                mesh.ActiveFrame=current;
                // Renderer visibility is not simulation ownership. Keep the
                // lease/state through temporary hiding and off-screen changes.
                mesh.ActiveNow=mesh.Skin!=null&&mesh.Clone!=null&&mesh.Skin.sharedMesh==mesh.Clone;
            }
            return mesh.ActiveNow;
        }
        bool Capture(Lease mesh,out string reason)
        {
            long started=Stopwatch.GetTimestamp(),validationBuilds=mesh.MapValidationBuilds;
            try { return CaptureCore(mesh,out reason); }
            finally { captureTiming.Add(started);mapValidationBuilds+=mesh.MapValidationBuilds-validationBuilds; }
        }
        // Profiling detail: ticks spent in parts of capture and normals (see "parts" in Performance).
        internal static readonly string[] PartNames={"cMatrices","cBlend","cSkin","cRefined","cProof","nBaseline","nDisplayed","nFaces","nWeld","nFinal"};
        internal static readonly long[] PartTicks=new long[10];
        static long Lap(ref long t,int part){long now=Stopwatch.GetTimestamp();PartTicks[part]+=now-t;t=now;return now;}
        bool CaptureCore(Lease mesh,out string reason)
        {
            reason="";mesh.CapturedMaps=null;long lap=Stopwatch.GetTimestamp();
            for(int b=0;b<mesh.Bones.Length;b++)
                if(mesh.UsedBones[b]&&mesh.Bones[b]==null) { reason="native skin bone removed"; return false; }
            UpdateMatrices(mesh);
            for(int b=0;b<mesh.Matrices.Length;b++)
                if(mesh.UsedBones[b]&&!Finite(mesh.Matrices[b])) { reason="nonfinite native skin matrix"; return false; }
            Lap(ref lap,0);
            if(!CaptureBlend(mesh,out reason))return false;
            Lap(ref lap,1);
            int originalCount=mesh.SourceVertices.Length;
            // Rows are independent: each reads the shared matrices and writes only its own
            // slots. Chunks keep their own failure and counter; the first failing row wins.
            int chunks=C2HostParallel.ChunkCount(originalCount);
            for(int c=0;c<chunks;c++){skinFail[c]=int.MaxValue;skinBuilds[c]=0;}
            skinMesh=mesh;
            try { C2HostParallel.For(originalCount,chunks,SkinRows); } finally { skinMesh=null; }
            int failed=int.MaxValue;
            for(int c=0;c<chunks;c++){mesh.MapValidationBuilds+=skinBuilds[c];failed=Math.Min(failed,skinFail[c]);}
            if(failed!=int.MaxValue) { reason="singular/nonfinite weighted skin map at vertex "+failed; return false; }
            Lap(ref lap,2);
            if(mesh.Refinement!=null&&!CaptureRefinedBaseline(mesh,out reason))return false;
            Lap(ref lap,3);
            mesh.CapturedMaps=CompleteCaptureMapValidation(mesh);
            Lap(ref lap,4);
            return true;
        }

        static CapturedMapValidation CompleteCaptureMapValidation(Lease mesh)
        {
            // Refined layouts retain the original conversion path. Their extra
            // output rows are not covered by the original source capture loop.
            if(mesh.Refinement!=null||mesh.World==null||mesh.SourceVertices==null||mesh.Weights==null||
                mesh.Vertices==null||mesh.ValidMap==null||mesh.ValidMapRevision==null||mesh.SkinFrame==null||
                mesh.SkinCheckedRevision==null||mesh.Matrices==null||mesh.UsedBones==null)return null;
            int count=mesh.World.Length;
            if(count!=mesh.SourceVertices.Length||count!=mesh.Vertices.Length||count!=mesh.Weights.Length||
                count!=mesh.ValidMap.Length||count!=mesh.ValidMapRevision.Length||count!=mesh.SkinFrame.Length||
                count!=mesh.SkinCheckedRevision.Length||mesh.UsedBones.Length!=mesh.Matrices.Length)return null;
            for(int b=0;b<mesh.Matrices.Length;b++)if(mesh.UsedBones[b]&&!Finite(mesh.Matrices[b]))return null;
            for(int v=0;v<count;v++)
                if(!Finite(mesh.World[v])||!mesh.ValidMap[v]||mesh.ValidMapRevision[v]!=mesh.SkinFrame[v]||
                    mesh.SkinCheckedRevision[v]!=mesh.PoseRevision)return null;
            // Weights are lease-owned immutable data. Keep one private guard
            // per lease, rather than allocating a full weight copy per input.
            // An unexpected in-place edit or replacement disables this proof.
            if(mesh.ProofWeights==null)mesh.ProofWeights=new MapWeightValidation(mesh.Weights);
            return new CapturedMapValidation(mesh);
        }

        static SubmittedMapValidation ProveSubmittedMaps(Lease mesh,Submission source,int currentFrame)
        {
            CapturedMapValidation proof=mesh.CapturedMaps;
            if(proof==null||proof.Instance!=mesh.Instance||proof.Generation!=mesh.Generation||proof.Frame!=currentFrame||
                proof.Frame!=mesh.Frame||proof.Pose!=mesh.PoseRevision||proof.Blend!=mesh.BlendRevision||
                !ReferenceEquals(proof.Matrices,mesh.Matrices)||!ReferenceEquals(proof.Weights,mesh.Weights)||
                !ReferenceEquals(proof.World,mesh.World)||source.NativeWorld==null||source.Matrices==null||
                source.NativeWorld.Length!=proof.Count*3||source.Matrices.Length!=mesh.Matrices.Length)return null;
            if(!proof.MatchesMaps(source.Matrices)||!proof.MatchesWeights(mesh.Weights))return null;
            for(int v=0;v<proof.Count;v++)
            {
                int at=v*3;Vector3 value=new Vector3(source.NativeWorld[at],source.NativeWorld[at+1],source.NativeWorld[at+2]);
                if(!Finite(value)||!Exact(value,mesh.World[v]))return null;
            }
            return new SubmittedMapValidation(mesh,source,proof);
        }
        void EnsureBackend(Lease mesh)
        {
            if(factory==null||mesh.BackendAttempted)return;
            mesh.BackendAttempted=true;
            try
            {
                mesh.Backend=factory.Create(SourceDefinition(mesh,mesh.Refinement));
                mesh.Status=mesh.Backend==null?"unsupported: backend rejected exact source geometry":"backend ready; awaiting first complete result";
            }
            catch(Exception error) { mesh.Status="unsupported Create: "+error.GetType().Name; }
        }
        void Submit(Lease mesh,float dt,float softness,float compression,C2NativeCollisionSnapshot collisions)
        {
            long started=Stopwatch.GetTimestamp();
            try { SubmitCore(mesh,dt,softness,compression,collisions); } finally { submitTiming.Add(started); }
        }
        void SubmitCore(Lease mesh,float dt,float softness,float compression,C2NativeCollisionSnapshot collisions)
        {
            if(mesh.Backend==null)return;
            if(mesh.Submitted.Count>=MaxOutstanding)
            { if(!mesh.Status.StartsWith("waiting for simulation: "))mesh.Status="waiting for simulation: "+mesh.Status; return; }
            long sequence=globalPrepared?globalCohort:mesh.NextSequence+1;
            if(sequence<=mesh.NextSequence)return;
            mesh.NextSequence=sequence;
            // The fast backend reads the packed pose only while it processes that
            // input, in submission order, so a consumed result frees its buffer.
            bool pooled=mesh.Refinement==null&&mesh.Backend is C2FastSoftBackend;
            Submission submission=new Submission { Sequence=sequence, Time=globalPrepared?globalTime:Time.realtimeSinceStartup,
                MaterialRevision=materialRevision, NativeWorld=pooled?PackInto(mesh.World,TakePacked(mesh,mesh.World.Length*3)):Pack(mesh.World),
                PooledNativeWorld=pooled, Matrices=pooled?CopyMatrices(mesh):(Matrix4x4[])mesh.Matrices.Clone() };
            submission.ValidatedMaps=ProveSubmittedMaps(mesh,submission,Time.frameCount);
            if(submission.ValidatedMaps!=null)validatedMapSubmissions++;
            mesh.Submitted.Add(submission.Sequence,submission);
            float[] renderNative=submission.NativeWorld,sourceNative=renderNative;
            if(mesh.Refinement!=null){sourceNative=new float[mesh.SourceVertices.Length*3];Array.Copy(renderNative,sourceNative,sourceNative.Length);}
            C2DeformationInput input=new C2DeformationInput(mesh.Instance,mesh.Generation,submission.Sequence,submission.Time,dt,
                mesh.PoseRevision,mesh.BlendRevision,sourceNative,pooled?(submission.PooledBoneMaps=PackInto(submission.Matrices,TakeBoneMaps(mesh,submission.Matrices.Length*12))):Pack(submission.Matrices),
                new C2DeformationMaterialRequest(cageEnabled,softStrength,firmStrength,cageSoftness,retention,damping,
                    softness,compression,(float[])regionStrength.Clone()),collisions,mesh.Refinement==null?null:renderNative);
            if(C2BoneCapsules.Enabled)
            {
                float[] caps=new float[boneCapsules.Count*7];
                Array.Copy(boneCapsules.Data,caps,caps.Length);
                input.Capsules=caps; input.CapsuleCount=boneCapsules.Count;
                if(boneCapsules.MouthCount>0)
                {
                    float[] mouths=new float[boneCapsules.MouthCount*7];
                    Array.Copy(boneCapsules.Mouths,mouths,mouths.Length);
                    input.Mouths=mouths; input.MouthCount=boneCapsules.MouthCount; input.MouthSuction=C2BoneCapsules.MouthSuction;
                }
            }
            if(globalPrepared&&peerVertices!=null){input.PeerVertices=peerVertices;input.PeerTriangles=peerTriangles;}
            try { mesh.Backend.Submit(input); }
            catch(Exception error)
            { mesh.Submitted.Remove(submission.Sequence); mesh.Status="unsupported Submit: "+error.GetType().Name; if(globalPrepared)globalInvalid=true;else Restore(mesh); InvalidateBackend(mesh); }
        }
        void Consume(Lease mesh)
        {
            long started=Stopwatch.GetTimestamp();
            try { ConsumeCore(mesh); } finally { consumeTiming.Add(started); }
        }
        void ConsumeCore(Lease mesh)
        {
            for(int read=0;read<MaxOutputReads&&mesh.Backend!=null;read++)
            {
                C2DeformationOutput output;
                try { if(!mesh.Backend.TryConsume(out output))return; }
                catch(Exception error)
                { mesh.Status="unsupported consume: "+error.GetType().Name; if(globalPrepared)globalInvalid=true;else Restore(mesh); InvalidateBackend(mesh); return; }
                Submission submitted;
                if(output==null||output.Instance!=mesh.Instance||output.Generation!=mesh.Generation||
                    !mesh.Submitted.TryGetValue(output.SourceSequence,out submitted))
                { Reject(mesh,"rejected unknown/stale instance, generation or source frame"); continue; }
                mesh.Submitted.Remove(output.SourceSequence);
                // A newer complete result supersedes old inputs, but never uses their matrices.
                removeSequences.Clear();
                foreach(long key in mesh.Submitted.Keys)if(key<output.SourceSequence)removeSequences.Add(key);
                for(int i=0;i<removeSequences.Count;i++)
                {
                    Submission older;
                    if(mesh.Submitted.TryGetValue(removeSequences[i],out older))ReturnPacked(mesh,older);
                    mesh.Submitted.Remove(removeSequences[i]);
                }
                try{
                if(!output.Supported)
                { mesh.Status="retaining last valid skin: "+SafeStatus(output.Status); continue; }
                if(output.SourceSequence<=Math.Max(mesh.DisplayedSequence,mesh.PendingSequence)||
                    submitted.MaterialRevision!=materialRevision)
                { Reject(mesh,"rejected result sequence="+output.SourceSequence+", display/pending="+mesh.DisplayedSequence+"/"+mesh.PendingSequence+
                    ", material="+submitted.MaterialRevision+"/"+materialRevision+", age="+(Time.realtimeSinceStartup-submitted.Time).ToString("F3")+"s"); continue; }
                if(output.Values==null||output.Values.Length!=mesh.Vertices.Length*3||
                    (output.Coordinates!=C2DeformationCoordinates.SubmittedWorldPositions&&output.Coordinates!=C2DeformationCoordinates.BindLocalDeltas)||
                    double.IsNaN(output.SolverMilliseconds)||double.IsInfinity(output.SolverMilliseconds)||output.SolverMilliseconds<0)
                { Reject(mesh,"rejected invalid complete-frame layout/diagnostics"); continue; }
                Vector3[] deltas=TakeDeltaStage(mesh,mesh.Vertices.Length); bool valid=true,anyDelta=false;
                int[] rows=AcceptSparseRows(mesh,output.MovableRows,deltas.Length);
                if(rows!=null){if(mesh.UncleanDeltaStages.Remove(deltas))Array.Clear(deltas,0,deltas.Length);}
                else mesh.UncleanDeltaStages.Add(deltas);
                int rowCount=rows!=null?rows.Length:deltas.Length;
                bool provenMaps=submitted.ValidatedMaps!=null&&submitted.ValidatedMaps.Matches(mesh,submitted,deltas.Length);
                // Rows are independent; chunks keep their own counters and first failure,
                // and the lowest failing row gives the same rejection as the serial loop.
                int chunks=C2HostParallel.ChunkCount(rowCount);
                for(int c=0;c<chunks;c++){consumeFail[c]=int.MaxValue;consumeZero[c]=0;consumeAny[c]=false;}
                consumeOutput=output;consumeSubmitted=submitted;consumeDeltas=deltas;consumeMesh=mesh;consumeRowList=rows;
                consumeFast=provenMaps||mesh.Refinement!=null;
                try { C2HostParallel.For(rowCount,chunks,ConsumeRows); }
                finally { consumeOutput=null;consumeSubmitted=null;consumeDeltas=null;consumeMesh=null;consumeRowList=null; }
                int bad=int.MaxValue,badChunk=-1;
                for(int c=0;c<chunks;c++)
                {
                    zeroWorldDeltaFastPaths+=consumeZero[c];anyDelta|=consumeAny[c];
                    if(consumeFail[c]<bad){bad=consumeFail[c];badChunk=c;}
                }
                if(badChunk>=0)
                {
                    if(consumeFailKind[badChunk]==1)Reject(mesh,"rejected nonfinite position or singular submitted skin map at vertex "+bad);
                    else Reject(mesh,"rejected nonfinite or over-cap submitted displacement at vertex "+bad+"; distance="+consumeFailDistance[badChunk].ToString("R")+"m, cap="+MaximumWorldDelta+"m");
                    valid=false;
                }
                if(!valid)continue;
                mesh.Pending=deltas; mesh.PendingHasDelta=anyDelta; mesh.PendingSequence=output.SourceSequence; mesh.PendingTime=submitted.Time;
                mesh.SolverMilliseconds=output.SolverMilliseconds; mesh.Status="completed: "+SafeStatus(output.Status);
                }
                finally{ReturnPacked(mesh,submitted);}
            }
        }
        static Lease consumeMesh;static C2DeformationOutput consumeOutput;static Submission consumeSubmitted;
        static Vector3[] consumeDeltas;static bool consumeFast;static int[] consumeRowList;
        static readonly int[] consumeFail=new int[C2HostParallel.MaxChunks],consumeFailKind=new int[C2HostParallel.MaxChunks];
        static readonly float[] consumeFailDistance=new float[C2HostParallel.MaxChunks];
        static readonly long[] consumeZero=new long[C2HostParallel.MaxChunks];
        static readonly bool[] consumeAny=new bool[C2HostParallel.MaxChunks];
        static readonly C2HostParallel.RangeBody ConsumeRows=delegate(int start,int end,int chunk)
        {
            Lease mesh=consumeMesh;C2DeformationOutput output=consumeOutput;Submission submitted=consumeSubmitted;
            Vector3[] deltas=consumeDeltas;bool fast=consumeFast,any=false;long zero=0;int[] list=consumeRowList;
            bool world=output.Coordinates==C2DeformationCoordinates.SubmittedWorldPositions;
            for(int q=start;q<end;q++)
            {
                int v=list!=null?list[q]:q;
                int j=v*3; Vector3 value=new Vector3(output.Values[j],output.Values[j+1],output.Values[j+2]);
                Vector3 delta, worldDelta;
                if(world)
                {
                    Vector3 submittedWorld=ReadPackedVector(submitted.NativeWorld,v);
                    worldDelta=value-submittedWorld;
                    // Refined capture checks every row's map at this pose, and
                    // zero world motion is zero bind motion for any such map.
                    if(fast&&Finite(value)&&Finite(submittedWorld)&&Exact(worldDelta,Vector3.zero))
                    {deltas[v]=Vector3.zero;zero++;continue;}
                    W12 map;Weighted12(submitted.Matrices,mesh.Weights[v],out map);
                    if(!Finite(value)||!InverseDisplacement(map.m00,map.m10,map.m20,map.m01,map.m11,map.m21,map.m02,map.m12,map.m22,worldDelta,out delta))
                    { consumeFail[chunk]=v;consumeFailKind[chunk]=1;break; }
                }
                else { delta=value; worldDelta=Weighted(submitted.Matrices,mesh.Weights[v]).MultiplyVector(delta); }
                if(!Finite(delta)||!Finite(worldDelta)||worldDelta.sqrMagnitude>MaximumWorldDelta*MaximumWorldDelta)
                { consumeFail[chunk]=v;consumeFailKind[chunk]=2;consumeFailDistance[chunk]=worldDelta.magnitude;break; }
                deltas[v]=delta;
                if(!Exact(delta,Vector3.zero))any=true;
            }
            consumeZero[chunk]=zero;consumeAny[chunk]=any;
        };
        static float[] TakePacked(Lease mesh,int length)
        {
            while(mesh.FreePacked.Count>0){float[] free=mesh.FreePacked.Pop();if(free.Length==length)return free;}
            return new float[length];
        }
        static void ReturnPacked(Lease mesh,Submission done)
        {
            if(done==null||!done.PooledNativeWorld||done.NativeWorld==null)return;
            float[] buffer=done.NativeWorld;done.NativeWorld=null;done.PooledNativeWorld=false;
            if(mesh.FreePacked.Count<MaxOutstanding+2)mesh.FreePacked.Push(buffer);
            if(done.Matrices!=null&&mesh.FreeMatrices.Count<MaxOutstanding+2)mesh.FreeMatrices.Push(done.Matrices);
            if(done.PooledBoneMaps!=null&&mesh.FreeBoneMaps.Count<MaxOutstanding+2)mesh.FreeBoneMaps.Push(done.PooledBoneMaps);
            done.Matrices=null;done.PooledBoneMaps=null;
        }
        static Matrix4x4[] CopyMatrices(Lease mesh)
        {
            Matrix4x4[] copy=null;
            while(mesh.FreeMatrices.Count>0){Matrix4x4[] free=mesh.FreeMatrices.Pop();if(free.Length==mesh.Matrices.Length){copy=free;break;}}
            if(copy==null)copy=new Matrix4x4[mesh.Matrices.Length];
            Array.Copy(mesh.Matrices,copy,copy.Length);return copy;
        }
        static float[] TakeBoneMaps(Lease mesh,int length)
        {
            while(mesh.FreeBoneMaps.Count>0){float[] free=mesh.FreeBoneMaps.Pop();if(free.Length==length)return free;}
            return new float[length];
        }
        static float[] PackInto(Matrix4x4[] matrices,float[] values)
        {
            for(int m=0;m<matrices.Length;m++)
            {
                Matrix4x4 a=matrices[m]; int j=m*12;
                values[j]=a.m00; values[j+1]=a.m01; values[j+2]=a.m02; values[j+3]=a.m03;
                values[j+4]=a.m10; values[j+5]=a.m11; values[j+6]=a.m12; values[j+7]=a.m13;
                values[j+8]=a.m20; values[j+9]=a.m21; values[j+10]=a.m22; values[j+11]=a.m23;
            }
            return values;
        }
        static float[] PackInto(Vector3[] vertices,float[] values)
        {
            for(int v=0;v<vertices.Length;v++) { values[v*3]=vertices[v].x; values[v*3+1]=vertices[v].y; values[v*3+2]=vertices[v].z; }
            return values;
        }
        static Vector3[] TakeDeltaStage(Lease mesh,int count)
        {
            if(mesh.DeltaStageA==null||mesh.DeltaStageA.Length!=count)mesh.DeltaStageA=new Vector3[count];
            if(!ReferenceEquals(mesh.DeltaStageA,mesh.Pending)&&!ReferenceEquals(mesh.DeltaStageA,mesh.DisplayedDelta))return mesh.DeltaStageA;
            if(mesh.DeltaStageB==null||mesh.DeltaStageB.Length!=count)mesh.DeltaStageB=new Vector3[count];
            if(!ReferenceEquals(mesh.DeltaStageB,mesh.Pending)&&!ReferenceEquals(mesh.DeltaStageB,mesh.DisplayedDelta))return mesh.DeltaStageB;
            if(mesh.DeltaStageC==null||mesh.DeltaStageC.Length!=count)mesh.DeltaStageC=new Vector3[count];
            if(!ReferenceEquals(mesh.DeltaStageC,mesh.Pending)&&!ReferenceEquals(mesh.DeltaStageC,mesh.DisplayedDelta))return mesh.DeltaStageC;
            // Pending and displayed are the only live owners; this is defensive
            // for an unusual nested publication rather than a normal allocation.
            return mesh.DeltaStageC=new Vector3[count];
        }
        void Reject(Lease mesh,string reason)
        { rejectedFrames++; lastRejection=SafeStatus(reason); mesh.Status=reason; }
        bool Publish(Lease mesh)
        {
            long started=Stopwatch.GetTimestamp();
            try { return PublishCore(mesh); } finally { publishTiming.Add(started); }
        }
        bool PublishCore(Lease mesh)
        {
            Vector3[] delta=mesh.Pending;
            if(delta==null||!Active(mesh))return false;
            if(!mesh.PendingHasDelta&&!mesh.Uploaded&&mesh.DisplayedDelta==null)
            {
                // The clone already matches the native skinned mesh. Accept the
                // solver sequence without rebuilding normals or uploading an
                // identical full mesh. Keep the CPU path allocation-free here.
                mesh.DisplayedSequence=mesh.PendingSequence;
                mesh.LastPublishedAt=Time.realtimeSinceStartup;
                mesh.Pending=null;mesh.PendingHasDelta=false;RestoreBounds(mesh);
                mesh.Status="display unchanged; last accepted solver result";unchangedOutputsSkipped++;
                return false;
            }
            Vector3[] vertices=StageDisplayVertices(mesh,delta.Length);
            bool any=false;
            {
                // Sparse: rows outside SparseRows have zero delta, so a stage that already holds
                // the original rows there needs only the movable rows written.
                int[] rows=SparseFor(mesh,delta.Length);
                if(rows!=null&&!mesh.SyncedVertexStages.Contains(vertices))
                { Array.Copy(mesh.OriginalVertices,vertices,vertices.Length); mesh.SyncedVertexStages.Add(vertices); }
                int rowCount=rows!=null?rows.Length:vertices.Length;
                // Rows are independent; the lowest failing row gives the serial loop's rejection.
                int chunks=C2HostParallel.ChunkCount(rowCount);
                for(int c=0;c<chunks;c++){publishFail[c]=int.MaxValue;publishAny[c]=false;}
                publishMesh=mesh;publishDelta=delta;publishOut=vertices;publishRowList=rows;
                try { C2HostParallel.For(rowCount,chunks,PublishRows); } finally { publishMesh=null;publishDelta=publishOut=null;publishRowList=null; }
                if(rows==null)mesh.SyncedVertexStages.Add(vertices);
                int bad=int.MaxValue,badChunk=-1;
                for(int c=0;c<chunks;c++){any|=publishAny[c];if(publishFail[c]<bad){bad=publishFail[c];badChunk=c;}}
                if(badChunk>=0)
                {
                    mesh.Pending=null;mesh.PendingHasDelta=false;
                    if(publishFailKind[badChunk]==1)Reject(mesh,"rejected nonfinite bind vertex "+bad);
                    else Reject(mesh,"rejected current-pose displacement at vertex "+bad+"; distance="+publishFailDistance[badChunk].ToString("R")+"m, cap="+MaximumWorldDelta+"m");
                    return false;
                }
            }
            Vector3[] normals;
            if(!BuildNormals(mesh,delta,any,out normals))
            { mesh.Pending=null;mesh.PendingHasDelta=false; Reject(mesh,"unsupported matching normal reconstruction"); return false; }
            // All CPU work completes first. Unity renders after this main-thread
            // phase; no deferred normal cycle can belong to a different display.
            Vector3[] previousVertices=mesh.Vertices, previousNormals=mesh.UploadedNormals;
            mesh.Dirty=true;
            try
            {
                UploadMeshBuffers(mesh,vertices,normals);
                mesh.Vertices=vertices; mesh.UploadedNormals=normals;
                mesh.Uploaded=any; mesh.DisplayedDelta=any?delta:null; mesh.NormalBlendRevision=mesh.BlendRevision;
                mesh.DisplayedSequence=mesh.PendingSequence;
                mesh.LastPublishedAt=Time.realtimeSinceStartup;
                UpdateBounds(mesh,delta); mesh.Pending=null;mesh.PendingHasDelta=false; mesh.Dirty=false;mesh.BaselineDirty=false;
                mesh.Status="display "+mesh.DisplayedSequence+"; solver "+mesh.SolverMilliseconds.ToString("F2")+" ms";
                totalPublished++;
                return true;
            }
            catch
            {
                // Retain a complete previous display if either Unity setter fails.
                if(mesh.Skin!=null&&mesh.Clone!=null&&mesh.Skin.sharedMesh==mesh.Clone)
                { UploadMeshBuffers(mesh,previousVertices,previousNormals); }
                mesh.Vertices=previousVertices; mesh.UploadedNormals=previousNormals; mesh.Dirty=false;
                throw;
            }
        }
        static Lease publishMesh;static Vector3[] publishDelta,publishOut;static int[] publishRowList;
        static readonly int[] publishFail=new int[C2HostParallel.MaxChunks],publishFailKind=new int[C2HostParallel.MaxChunks];
        static readonly float[] publishFailDistance=new float[C2HostParallel.MaxChunks];
        static readonly bool[] publishAny=new bool[C2HostParallel.MaxChunks];
        static readonly C2HostParallel.RangeBody PublishRows=delegate(int start,int end,int chunk)
        {
            Lease mesh=publishMesh;Vector3[] delta=publishDelta,vertices=publishOut;bool any=false;int[] list=publishRowList;
            for(int q=start;q<end;q++)
            {
                int v=list!=null?list[q]:q;
                // Zero bind motion is zero world motion; only the bind sum is left to check.
                if(Exact(delta[v],Vector3.zero))
                {
                    vertices[v]=mesh.OriginalVertices[v]+delta[v];
                    if(!Finite(vertices[v])){publishFail[chunk]=v;publishFailKind[chunk]=1;break;}
                    continue;
                }
                Vector3 worldDelta=Forward(mesh,v,delta[v]);
                if(!Finite(worldDelta)||worldDelta.sqrMagnitude>MaximumWorldDelta*MaximumWorldDelta)
                {publishFail[chunk]=v;publishFailKind[chunk]=2;publishFailDistance[chunk]=worldDelta.magnitude;break;}
                vertices[v]=mesh.OriginalVertices[v]+delta[v];
                if(!Finite(vertices[v])){publishFail[chunk]=v;publishFailKind[chunk]=1;break;}
                any=true;
            }
            publishAny[chunk]=any;
        };
        bool RefreshDisplayedNormals(Lease mesh)
        {
            long started=Stopwatch.GetTimestamp();
            try { return RefreshDisplayedNormalsCore(mesh); } finally { publishTiming.Add(started); }
        }
        bool RefreshDisplayedNormalsCore(Lease mesh)
        {
            Vector3[] normals;
            if(mesh.DisplayedDelta==null||!BuildNormals(mesh,mesh.DisplayedDelta,true,out normals))
            { Restore(mesh); mesh.Status="unsupported matching normals after native blend change"; return false; }
            // Vertex buffer is unchanged; the renderer has applied its current
            // native blend. Rebuild only its matching base normal buffer here.
            UploadMeshBuffers(mesh,null,normals); mesh.UploadedNormals=normals;
            mesh.NormalBlendRevision=mesh.BlendRevision;
            return true;
        }
        static void BuildNormalSeams(Lease mesh)
        {
            int count=mesh.OriginalVertices.Length;
            mesh.NormalWeld=new int[count]; List<int> heads=new List<int>();
            Dictionary<NormalSeamKey,int> first=new Dictionary<NormalSeamKey,int>(count);
            for(int v=0;v<count;v++)
            {
                // Preserve hard edges: only identical source position AND normal.
                NormalSeamKey key=new NormalSeamKey { Point=mesh.OriginalVertices[v], Normal=mesh.OriginalNormals[v] };
                int head;
                if(first.TryGetValue(key,out head))
                {
                    int group=mesh.NormalWeld[head];
                    if(group<0) { group=heads.Count; heads.Add(head); mesh.NormalWeld[head]=group; }
                    mesh.NormalWeld[v]=group;
                }
                else { first.Add(key,v); mesh.NormalWeld[v]=-1; }
            }
            mesh.NormalWeldHeads=heads.ToArray(); mesh.WeldCompatible=new bool[heads.Count];
            mesh.WeldBaseWork=new Vector3[heads.Count]; mesh.WeldDeformedWork=new Vector3[heads.Count];
            mesh.NormalBaseWork=new Vector3[count]; mesh.NormalDeformedWork=new Vector3[count];
            mesh.NormalBaseline=new Vector3[count];mesh.NormalDisplayed=new Vector3[count];
            mesh.NormalStageA=new Vector3[count];mesh.NormalStageB=new Vector3[count];
            mesh.NormalBaselineSource=null;mesh.NormalBaselineValid=false;
        }
        bool BuildNormals(Lease mesh,Vector3[] delta,bool any,out Vector3[] normals)
        {
            long started=Stopwatch.GetTimestamp();
            try { return BuildNormalsCore(mesh,delta,any,out normals); } finally { normalTiming.Add(started); }
        }
        bool BuildNormalsCore(Lease mesh,Vector3[] delta,bool any,out Vector3[] normals)
        {
            // Never edit the successfully displayed normal array. A failed build
            // or either Unity setter can still restore the complete prior display.
            normals=ReferenceEquals(mesh.UploadedNormals,mesh.NormalStageA)?mesh.NormalStageB:mesh.NormalStageA;
            Array.Copy(mesh.OriginalNormals,normals,mesh.OriginalNormals.Length);
            // Exact zero deformation retains native authored normals, including
            // all original blend-shape normal deltas applied by Unity itself.
            if(!any)return true;
            SparseNormalTopology sparse=SparseNormalsFor(mesh,delta.Length);
            if(sparse!=null)
            {
                if(!BuildNormalsSparse(mesh,sparse,delta,normals))return false;
                if(SparseCheck)CheckSparseNormals(mesh,delta,normals);
                return true;
            }
            return BuildNormalsFull(mesh,delta,normals);
        }
        bool BuildNormalsFull(Lease mesh,Vector3[] delta,Vector3[] normals)
        {
            int count=delta.Length;long lap=Stopwatch.GetTimestamp();
            Vector3[] baseline=mesh.NormalBaseline,displayed=mesh.NormalDisplayed;
            // OriginalVertices is lease-owned and replaced, never modified in
            // place, by native refinement. Blend and geometry revisions must both
            // match; a new baseline array also invalidates the geometric cache.
            if(!mesh.NormalBaselineValid||mesh.NormalBaselineSparse||mesh.NormalBaselineBlendRevision!=mesh.BlendRevision||
                mesh.NormalBaselineGeometryRevision!=mesh.BaselineRevision||!ReferenceEquals(mesh.NormalBaselineSource,mesh.OriginalVertices))
            {
                mesh.NormalBaselineValid=false;
                for(int v=0;v<count;v++)
                {
                    baseline[v]=mesh.OriginalVertices[v]+mesh.BlendOffset[v];
                    if(!Finite(baseline[v]))return false;
                }
                Array.Clear(mesh.NormalBaseWork,0,count);
                if(mesh.TriangleBaseCross==null||mesh.TriangleBaseCross.Length!=mesh.Triangles.Length/3)
                    mesh.TriangleBaseCross=new Vector3[mesh.Triangles.Length/3];
                for(int t=0;t<mesh.Triangles.Length;t+=3)
                {
                    int a=mesh.Triangles[t],b=mesh.Triangles[t+1],c=mesh.Triangles[t+2];
                    Vector3 old=Vector3.Cross(baseline[b]-baseline[a],baseline[c]-baseline[a]);
                    if(!Finite(old))return false;
                    mesh.TriangleBaseCross[t/3]=old;
                    mesh.NormalBaseWork[a]+=old;mesh.NormalBaseWork[b]+=old;mesh.NormalBaseWork[c]+=old;
                }
                Array.Clear(mesh.WeldBaseWork,0,mesh.WeldBaseWork.Length);
                for(int v=0;v<count;v++)
                {
                    int group=mesh.NormalWeld[v];if(group>=0)mesh.WeldBaseWork[group]+=mesh.NormalBaseWork[v];
                }
                mesh.NormalBaselineSource=mesh.OriginalVertices;mesh.NormalBaselineBlendRevision=mesh.BlendRevision;
                mesh.NormalBaselineGeometryRevision=mesh.BaselineRevision;mesh.NormalBaselineValid=true;mesh.NormalBaselineSparse=false;normalBaselineBuilds++;
            }
            Lap(ref lap,5);
            {
                int parts=C2HostParallel.ChunkCount(count);
                for(int c=0;c<parts;c++)displayFail[c]=false;
                displayBase=baseline;displayDelta=delta;displayOut=displayed;
                try { C2HostParallel.For(count,parts,DisplayRows); } finally { displayBase=displayDelta=displayOut=null; }
                for(int c=0;c<parts;c++)if(displayFail[c])return false;
            }
            Lap(ref lap,6);
            // A triangle with three exactly unmoved corners has displayed ==
            // baseline bit for bit, so its face term equals the cached one. Start
            // from the baseline sums and add only moved faces' differences: every
            // vertex away from the contact keeps its exact native normal.
            Array.Copy(mesh.NormalBaseWork,mesh.NormalDeformedWork,count);
            for(int t=0;t<mesh.Triangles.Length;t+=3)
            {
                int a=mesh.Triangles[t], b=mesh.Triangles[t+1], c=mesh.Triangles[t+2];
                Vector3 da=delta[a],db=delta[b],dc=delta[c];
                if(da.x==0f&&da.y==0f&&da.z==0f&&db.x==0f&&db.y==0f&&db.z==0f&&dc.x==0f&&dc.y==0f&&dc.z==0f)continue;
                // Cross(b-a, c-a) in plain floats, minus the cached baseline term.
                Vector3 pa=displayed[a],pb=displayed[b],pc=displayed[c],old=mesh.TriangleBaseCross[t/3];
                float ux=pb.x-pa.x,uy=pb.y-pa.y,uz=pb.z-pa.z,vx=pc.x-pa.x,vy=pc.y-pa.y,vz=pc.z-pa.z;
                float nx=uy*vz-uz*vy-old.x,ny=uz*vx-ux*vz-old.y,nz=ux*vy-uy*vx-old.z;
                if(!Finite(nx)||!Finite(ny)||!Finite(nz))return false;
                Vector3[] work=mesh.NormalDeformedWork;
                work[a].x+=nx;work[a].y+=ny;work[a].z+=nz;work[b].x+=nx;work[b].y+=ny;work[b].z+=nz;work[c].x+=nx;work[c].y+=ny;work[c].z+=nz;
            }
            Lap(ref lap,7);
            Array.Clear(mesh.WeldDeformedWork,0,mesh.WeldDeformedWork.Length);
            for(int g=0;g<mesh.WeldCompatible.Length;g++)mesh.WeldCompatible[g]=true;
            for(int v=0;v<count;v++)
            {
                int group=mesh.NormalWeld[v]; if(group<0)continue;
                int head=mesh.NormalWeldHeads[group];
                if(!Exact(baseline[v],baseline[head])||!Exact(displayed[v],displayed[head]))mesh.WeldCompatible[group]=false;
                mesh.WeldDeformedWork[group]+=mesh.NormalDeformedWork[v];
            }
            Lap(ref lap,8);
            // Each row reads the finished sums and writes only its own normal.
            int chunks=C2HostParallel.ChunkCount(count);
            for(int c=0;c<chunks;c++)normalFail[c]=false;
            normalMesh=mesh;normalOut=normals;normalRowList=null;
            try { C2HostParallel.For(count,chunks,NormalRows); } finally { normalMesh=null;normalOut=null; }
            Lap(ref lap,9);
            for(int c=0;c<chunks;c++)if(normalFail[c])return false;
            return true;
        }
        static Lease normalMesh;static Vector3[] normalOut,displayBase,displayDelta,displayOut;static int[] normalRowList;
        static readonly bool[] normalFail=new bool[C2HostParallel.MaxChunks],displayFail=new bool[C2HostParallel.MaxChunks];
        static readonly C2HostParallel.RangeBody DisplayRows=delegate(int start,int end,int chunk)
        {
            Vector3[] baseline=displayBase,delta=displayDelta,displayed=displayOut;
            for(int v=start;v<end;v++)
            {
                displayed[v]=baseline[v]+delta[v];if(!Finite(displayed[v])){displayFail[chunk]=true;return;}
            }
        };
        static readonly C2HostParallel.RangeBody NormalRows=delegate(int start,int end,int chunk)
        {
            Lease mesh=normalMesh;Vector3[] normals=normalOut;int[] list=normalRowList;
            for(int q=start;q<end;q++)
            {
                int v=list!=null?list[q]:q;
                int group=mesh.NormalWeld[v]; bool welded=group>=0&&mesh.WeldCompatible[group];
                Vector3 old=welded?mesh.WeldBaseWork[group]:mesh.NormalBaseWork[v];
                Vector3 current=welded?mesh.WeldDeformedWork[group]:mesh.NormalDeformedWork[v];
                if(Exact(old,current))continue;
                if(old.sqrMagnitude<1e-20f||current.sqrMagnitude<1e-20f){normalFail[chunk]=true;return;}
                Vector3 native=mesh.OriginalNormals[v]+mesh.BlendNormalOffset[v];
                if(native.sqrMagnitude<1e-20f){normalFail[chunk]=true;return;}
                Vector3 desired=RotateFromTo(old,current,native);
                // Unity still applies the original shape normal deltas once.
                normals[v]=desired-mesh.BlendNormalOffset[v];
                if(!Finite(normals[v])){normalFail[chunk]=true;return;}
            }
        };
        // The rotation taking direction `from` to `to`, applied to normalize(n) (Rodrigues).
        // Same result as Quaternion.FromToRotation(from,to)*n.normalized, in plain floats:
        // this runs for every moved vertex on every publish.
        static Vector3 RotateFromTo(Vector3 from,Vector3 to,Vector3 n)
        {
            float fl=Mathf.Sqrt(from.x*from.x+from.y*from.y+from.z*from.z),tl=Mathf.Sqrt(to.x*to.x+to.y*to.y+to.z*to.z),nl=Mathf.Sqrt(n.x*n.x+n.y*n.y+n.z*n.z);
            float ax=from.x/fl,ay=from.y/fl,az=from.z/fl,bx=to.x/tl,by=to.y/tl,bz=to.z/tl,nx=n.x/nl,ny=n.y/nl,nz=n.z/nl;
            float c=ax*bx+ay*by+az*bz;
            // Nearly opposite: the axis is ill-defined; keep Unity's own choice.
            if(c<-.999f)return Quaternion.FromToRotation(from,to)*n.normalized;
            float vx=ay*bz-az*by,vy=az*bx-ax*bz,vz=ax*by-ay*bx,k=(vx*nx+vy*ny+vz*nz)/(1f+c);
            return new Vector3(nx*c+(vy*nz-vz*ny)+vx*k,ny*c+(vz*nx-vx*nz)+vy*k,nz*c+(vx*ny-vy*nx)+vz*k);
        }
        static bool CaptureBlend(Lease mesh,out string reason)
        {
            reason=""; bool changed=false; int active=0;
            for(int s=0;s<mesh.CapturedWeights.Length;s++)
            {
                float weight=mesh.Skin.GetBlendShapeWeight(s);
                if(!Finite(weight)) { reason="nonfinite blend weight"; return false; }
                mesh.CapturedWeights[s]=weight;
                if(weight!=0f)active++;
                if(weight!=mesh.BlendWeights[s])changed=true;
            }
            if(active>MaxActiveBlendShapes) { reason="active blend capacity exceeds 32"; return false; }
            if(!changed)return true;
            Array.Clear(mesh.BlendWork,0,mesh.BlendWork.Length); Array.Clear(mesh.BlendNormalWork,0,mesh.BlendNormalWork.Length);
            for(int s=0;s<mesh.CapturedWeights.Length;s++)
            {
                float weight=mesh.CapturedWeights[s]; if(weight==0f)continue;
                int count=mesh.Authoring.GetBlendShapeFrameCount(s);
                if(count<=0) { reason="blend shape has no frames"; return false; }
                // Include Unity's implicit all-zero frame at weight 0. Frames
                // may extend below/above zero; extrapolate from the end segment.
                int lower=-1, upper=-1; float lo=0f, hi=0f;
                bool hasLo=false, hasHi=false;
                for(int f=-1;f<count;f++)
                {
                    float frameWeight=f<0?0f:mesh.Authoring.GetBlendShapeFrameWeight(s,f);
                    if(!Finite(frameWeight)) { reason="nonfinite shape frame weight"; return false; }
                    if(frameWeight<=weight&&(!hasLo||frameWeight>lo)) { lower=f; lo=frameWeight; hasLo=true; }
                    if(frameWeight>=weight&&(!hasHi||frameWeight<hi)) { upper=f; hi=frameWeight; hasHi=true; }
                }
                if(hasLo&&hasHi&&lo==hi)
                {
                    if(lower<0)continue;
                    mesh.Authoring.GetBlendShapeFrameVertices(s,lower,mesh.ShapeLow,mesh.NormalLow,null);
                    for(int v=0;v<mesh.Vertices.Length;v++)
                    { mesh.BlendWork[v]+=mesh.ShapeLow[v]; mesh.BlendNormalWork[v]+=mesh.NormalLow[v]; }
                    continue;
                }
                if(!hasLo||!hasHi)
                {
                    float end=hasLo?lo:hi; int endpoint=hasLo?lower:upper;
                    bool second=false; float adjacent=hasLo?float.NegativeInfinity:float.PositiveInfinity; int adjacentIndex=-1;
                    for(int f=-1;f<count;f++)
                    {
                        float fw=f<0?0f:mesh.Authoring.GetBlendShapeFrameWeight(s,f);
                        if(hasLo?(fw<end&&fw>adjacent):(fw>end&&fw<adjacent))
                        { adjacent=fw; adjacentIndex=f; second=true; }
                    }
                    if(!second) { reason="blend frame range cannot be evaluated"; return false; }
                    if(hasLo) { upper=endpoint; hi=end; lower=adjacentIndex; lo=adjacent; }
                    else { lower=endpoint; lo=end; upper=adjacentIndex; hi=adjacent; }
                }
                float mix=(weight-lo)/(hi-lo);
                if(lower>=0)mesh.Authoring.GetBlendShapeFrameVertices(s,lower,mesh.ShapeLow,mesh.NormalLow,null);
                if(upper>=0)mesh.Authoring.GetBlendShapeFrameVertices(s,upper,mesh.ShapeHigh,mesh.NormalHigh,null);
                for(int v=0;v<mesh.Vertices.Length;v++)
                {
                    Vector3 a=lower<0?Vector3.zero:mesh.ShapeLow[v], b=upper<0?Vector3.zero:mesh.ShapeHigh[v];
                    Vector3 na=lower<0?Vector3.zero:mesh.NormalLow[v], nb=upper<0?Vector3.zero:mesh.NormalHigh[v];
                    mesh.BlendWork[v]+=a+(b-a)*mix; mesh.BlendNormalWork[v]+=na+(nb-na)*mix;
                }
            }
            for(int v=0;v<mesh.BlendWork.Length;v++)
                if(!Finite(mesh.BlendWork[v])||!Finite(mesh.BlendNormalWork[v])) { reason="nonfinite evaluated shape"; return false; }
            Vector3[] swap=mesh.BlendOffset; mesh.BlendOffset=mesh.BlendWork; mesh.BlendWork=swap;
            swap=mesh.BlendNormalOffset; mesh.BlendNormalOffset=mesh.BlendNormalWork; mesh.BlendNormalWork=swap;
            Array.Copy(mesh.CapturedWeights,mesh.BlendWeights,mesh.BlendWeights.Length);
            mesh.BlendRevision=AdvanceSkinRevision(mesh); return true;
        }
        static bool InverseDisplacement(Matrix4x4 map,Vector3 world,out Vector3 local)
        {
            Vector3 x=new Vector3(map.m00,map.m10,map.m20), y=new Vector3(map.m01,map.m11,map.m21), z=new Vector3(map.m02,map.m12,map.m22);
            return InverseDisplacement(x,y,z,world,out local);
        }
        static bool InverseDisplacement(Vector3 x,Vector3 y,Vector3 z,Vector3 world,out Vector3 local)
        {
            return InverseDisplacement(x.x,x.y,x.z,y.x,y.y,y.z,z.x,z.y,z.z,world,out local);
        }
        // Columns x, y, z of the skin map, as plain floats (no Vector3 temporaries).
        static bool InverseDisplacement(float xx,float xy,float xz,float yx,float yy,float yz,float zx,float zy,float zz,Vector3 world,out Vector3 local)
        {
            float cx=yy*zz-yz*zy, cy=yz*zx-yx*zz, cz=yx*zy-yy*zx; // y x z
            float determinant=xx*cx+xy*cy+xz*cz;
            // |det| / (|x||y||z|) < 1e-6, squared in double: no square roots per vertex.
            double scale2=(double)(xx*xx+xy*xy+xz*xz)*(yx*yx+yy*yy+yz*yz)*(zx*zx+zy*zy+zz*zz);
            if(double.IsNaN(scale2)||double.IsInfinity(scale2)||!Finite(determinant)||scale2<1e-40||(double)determinant*determinant<1e-12*scale2)
            { local=Vector3.zero; return false; }
            float ax=world.x*cx+world.y*cy+world.z*cz;
            float ay=world.x*(zy*xz-zz*xy)+world.y*(zz*xx-zx*xz)+world.z*(zx*xy-zy*xx); // z x x
            float az=world.x*(xy*yz-xz*yy)+world.y*(xz*yx-xx*yz)+world.z*(xx*yy-xy*yx); // x x y
            local=new Vector3(ax/determinant,ay/determinant,az/determinant);
            return Finite(local);
        }
        static bool ValidNativeSkinMap(Lease mesh,int vertex)
        {
            // SkinVertex has already refreshed these exact weighted columns. Its
            // revision changes for every influencing matrix/blend change; never
            // use a timer, movement epsilon or another submission's matrices.
            int revision=mesh.SkinFrame[vertex];
            if(mesh.ValidMapRevision[vertex]!=revision)
            {
                Vector3 ignored;mesh.ValidMapRevision[vertex]=revision;
                mesh.ValidMap[vertex]=InverseDisplacement(mesh.AxisX[vertex],mesh.AxisY[vertex],mesh.AxisZ[vertex],Vector3.zero,out ignored);
                mesh.MapValidationBuilds++;
            }
            return mesh.ValidMap[vertex];
        }
        // ValidNativeSkinMap for worker chunks: the build counter is the chunk's own.
        static bool ValidNativeSkinMap(Lease mesh,int vertex,ref long builds)
        {
            int revision=mesh.SkinFrame[vertex];
            if(mesh.ValidMapRevision[vertex]!=revision)
            {
                Vector3 ignored;mesh.ValidMapRevision[vertex]=revision;
                mesh.ValidMap[vertex]=InverseDisplacement(mesh.AxisX[vertex],mesh.AxisY[vertex],mesh.AxisZ[vertex],Vector3.zero,out ignored);
                builds++;
            }
            return mesh.ValidMap[vertex];
        }
        static Lease skinMesh;
        static readonly int[] skinFail=new int[C2HostParallel.MaxChunks];
        static readonly long[] skinBuilds=new long[C2HostParallel.MaxChunks];
        static readonly C2HostParallel.RangeBody SkinRows=delegate(int start,int end,int chunk)
        {
            Lease mesh=skinMesh;long builds=0;
            for(int v=start;v<end;v++)
            {
                SkinVertex(mesh,v);
                if(!Finite(mesh.World[v])||!ValidNativeSkinMap(mesh,v,ref builds)){skinFail[chunk]=v;break;}
            }
            skinBuilds[chunk]=builds;
        };
        static void CheckBoundsOwnership(Lease mesh)
        {
            if(mesh.Skin==null)return;
            if(mesh.BoundsLease&&!Exact(mesh.Skin.localBounds,mesh.WrittenBounds))
            { mesh.BoundsLease=false; mesh.BoundsAbandoned=true; }
            else if(!mesh.BoundsLease&&!mesh.BoundsAbandoned&&!Exact(mesh.Skin.localBounds,mesh.OldBounds))mesh.BoundsAbandoned=true;
        }
        void UpdateBounds(Lease mesh,Vector3[] delta)
        {
            long started=Stopwatch.GetTimestamp();
            try { UpdateBoundsCore(mesh,delta); } finally { boundsTiming.Add(started); }
        }
        void UpdateBoundsCore(Lease mesh,Vector3[] delta)
        {
            CheckBoundsOwnership(mesh);
            if(mesh.Skin==null||mesh.BoundsAbandoned)return;
            Transform basis=mesh.Skin.rootBone==null?mesh.Skin.transform:mesh.Skin.rootBone;
            Matrix4x4 inverse=basis.worldToLocalMatrix; Vector3 extent=Vector3.zero;
            // Publication and Apply can request the same bounds in one frame.
            // Reuse only that successful exact capture, after ownership checks.
            if(mesh.BoundsLease&&mesh.BoundsFrame==Time.frameCount&&mesh.BoundsPoseRevision==mesh.PoseRevision&&
                ReferenceEquals(mesh.BoundsDelta,delta)&&SameSkinMatrix(mesh.BoundsBasis,inverse))
            {boundsDuplicateSkips++;return;}
            int[] rows=SparseFor(mesh,delta.Length);int rowCount=rows!=null?rows.Length:delta.Length;
            for(int q=0;q<rowCount;q++)
            {
                int v=rows!=null?rows[q]:q;
                // A linear map of zero is zero: it cannot widen the extent.
                if(Exact(delta[v],Vector3.zero))continue;
                Vector3 local=inverse.MultiplyVector(Forward(mesh,v,delta[v]));
                if(!Finite(local))return;
                extent.x=Mathf.Max(extent.x,Mathf.Abs(local.x)); extent.y=Mathf.Max(extent.y,Mathf.Abs(local.y)); extent.z=Mathf.Max(extent.z,Mathf.Abs(local.z));
            }
            Bounds desired=mesh.OldBounds; desired.Expand(extent*2f);
            mesh.Skin.localBounds=desired; mesh.WrittenBounds=mesh.Skin.localBounds; mesh.BoundsLease=true;
            mesh.BoundsFrame=Time.frameCount;mesh.BoundsPoseRevision=mesh.PoseRevision;mesh.BoundsDelta=delta;mesh.BoundsBasis=inverse;
        }
        static void RestoreBounds(Lease mesh)
        {
            if(mesh.Skin!=null&&mesh.BoundsLease&&Exact(mesh.Skin.localBounds,mesh.WrittenBounds))mesh.Skin.localBounds=mesh.OldBounds;
            else if(mesh.BoundsLease)mesh.BoundsAbandoned=true;
            mesh.BoundsLease=false;
            mesh.BoundsFrame=-1;mesh.BoundsDelta=null;
        }
        void UploadMeshBuffers(Lease mesh,Vector3[] vertices,Vector3[] normals)
        {
            long started=Stopwatch.GetTimestamp();
            try
            {
                if(vertices!=null)mesh.Clone.vertices=vertices;
                if(normals!=null)mesh.Clone.normals=normals;
            }
            finally { setterTiming.Add(started); }
        }
        static Vector3[] StageDisplayVertices(Lease mesh,int count)
        {
            // Match normal staging: never overwrite the successfully displayed
            // array, including while a cohort still needs its rollback state.
            // Unity 5.6's array setter already uploads directly; converting this
            // array into a List would add a full copy without reducing upload.
            if(ReferenceEquals(mesh.Vertices,mesh.VertexStageA))
            {
                if(mesh.VertexStageB==null||mesh.VertexStageB.Length!=count)mesh.VertexStageB=new Vector3[count];
                return mesh.VertexStageB;
            }
            if(mesh.VertexStageA==null||mesh.VertexStageA.Length!=count)mesh.VertexStageA=new Vector3[count];
            return mesh.VertexStageA;
        }
        void Restore(Lease mesh)
        {
            mesh.Pending=null;mesh.PendingHasDelta=false; mesh.PendingSequence=mesh.DisplayedSequence;
            if((mesh.Uploaded||mesh.Dirty||mesh.BaselineDirty)&&mesh.Clone!=null&&mesh.Skin!=null&&mesh.Skin.sharedMesh==mesh.Clone)
            { UploadMeshBuffers(mesh,mesh.OriginalVertices,mesh.OriginalNormals); }
            if(mesh.OriginalVertices!=null)mesh.Vertices=mesh.OriginalVertices;
            if(mesh.OriginalNormals!=null)mesh.UploadedNormals=mesh.OriginalNormals;
            mesh.Dirty=false; mesh.Uploaded=false; mesh.DisplayedDelta=null;mesh.BaselineDirty=false; mesh.NormalBlendRevision=mesh.BlendRevision; RestoreBounds(mesh);
        }
        static void InvalidateBackend(Lease mesh)
        {
            IC2DeformationBackend backend=mesh.Backend;
            if(backend!=null||mesh.BackendAttempted||mesh.Submitted.Count>0||mesh.Pending!=null)mesh.Generation++;
            mesh.Backend=null; mesh.BackendAttempted=false;
            mesh.Submitted.Clear(); mesh.Pending=null;mesh.PendingHasDelta=false; mesh.PendingSequence=mesh.DisplayedSequence;
            if(backend!=null)
            {
                try { backend.Reset(); } catch { }
                try { backend.Dispose(); } catch { }
            }
        }
        void EnterSleep()
        {
            asleep=true; restFrames=0; probeCounter=0;
            for(int i=0;i<meshes.Count;i++)
            {
                Lease mesh=meshes[i];
                foreach(KeyValuePair<long,Submission> pair in mesh.Submitted)ReturnPacked(mesh,pair.Value);
                mesh.Submitted.Clear(); mesh.Generation++;
                if(mesh.Backend!=null){try{mesh.Backend.Reset();}catch{}}
                Restore(mesh); mesh.Status="resting: no contact";
            }
            RestoreSurfaceFollowers();
            InspectionFrame=null; if(diagnosticOverlay!=null)diagnosticOverlay.Clear();
            diagnosticStatus="Resting: nothing near the breasts; simulation stopped.";
        }
        void WakeUp()
        {
            asleep=false; restFrames=0;
            for(int i=0;i<meshes.Count;i++)
                if(meshes[i].Backend!=null){try{meshes[i].Backend.Reset();}catch{}}
        }
        // Breast bounding spheres from this frame's capture, kept in the local space of the nearest
        // bust (or chest) bone so they follow the breasts' bone motion while resting.
        bool UpdateBreastSpheres()
        {
            Lease body=null;
            for(int i=0;i<meshes.Count;i++)if(meshes[i].Body&&meshes[i].CapturedNow&&meshes[i].World!=null&&meshes[i].Profiles!=null){body=meshes[i];break;}
            if(body==null||root==null)return false;
            Vector3[] w=body.World; Vector3 min0=Vector3.zero,max0=Vector3.zero,min1=Vector3.zero,max1=Vector3.zero; bool any0=false,any1=false;
            for(int v=0;v<w.Length;v++)
            {
                if(body.Profiles[v].Region!=C2TissueProfiles.Region.Breast)continue;
                Vector3 p=w[v]; bool left=root.InverseTransformPoint(p).x<0f;
                if(left){if(!any0){min0=max0=p;any0=true;}else{min0=Vector3.Min(min0,p);max0=Vector3.Max(max0,p);}}
                else{if(!any1){min1=max1=p;any1=true;}else{min1=Vector3.Min(min1,p);max1=Vector3.Max(max1,p);}}
            }
            breastCount=0;
            if(any0)AddBreastSphere(body,(min0+max0)*.5f,(max0-min0).magnitude*.5f);
            if(any1)AddBreastSphere(body,(min1+max1)*.5f,(max1-min1).magnitude*.5f);
            return breastCount>0;
        }
        void AddBreastSphere(Lease body,Vector3 centre,float radius)
        {
            Transform best=null; float bestD=float.MaxValue;
            Transform[] bones=body.Skin!=null?body.Skin.bones:null;
            if(bones!=null)
                for(int i=0;i<bones.Length;i++)
                {
                    Transform b=bones[i]; if(b==null)continue;
                    string n=b.name; if(n!="cf_j_bust01_L"&&n!="cf_j_bust01_R"&&n!="cf_j_spine03")continue;
                    float d=(b.position-centre).sqrMagnitude; if(d<bestD){bestD=d;best=b;}
                }
            int k=breastCount++;
            breastBone[k]=best; breastLocal[k]=best!=null?best.InverseTransformPoint(centre):centre;
            breastRadius[k]=radius; breastCentre[k]=centre;
        }
        bool ProbeWake(C2Environment world)
        {
            if(world==null||breastCount==0)return true;
            if(++probeCounter%ProbeEvery!=0)return false;
            for(int i=0;i<breastCount;i++)
            {
                breastCentre[i]=breastBone[i]!=null?breastBone[i].TransformPoint(breastLocal[i]):breastLocal[i];
                float r=2f*(breastRadius[i]+WakeMargin);
                probeRegions[i]=new Bounds(breastCentre[i],new Vector3(r,r,r));
            }
            if(collisionExporter==null)collisionExporter=new C2NativeCollisionSnapshotExporter();
            C2NativeCollisionSnapshot probe;
            long started=Stopwatch.GetTimestamp();
            try{probe=collisionExporter.Capture(world,probeRegions,breastCount,true);}
            catch{return true;}
            finally{collisionTiming.Add(started);}
            if(Near(probe,breastCentre,breastRadius,breastCount,WakeMargin))return true;
            Bounds all=probeRegions[0]; for(int i=1;i<breastCount;i++)all.Encapsulate(probeRegions[i]);
            boneCapsules.Update(actor,all);
            return NearCapsules(boneCapsules,breastCentre,breastRadius,breastCount,WakeMargin);
        }
        static bool NearCapsules(C2BoneCapsules caps,Vector3[] centres,float[] radii,int count,float margin)
        {
            if(!C2BoneCapsules.Enabled)return false;
            float[] d=caps.Data;
            for(int c=0;c<caps.Count;c++)
            {
                int o=c*7; Vector3 a=new Vector3(d[o],d[o+1],d[o+2]),b=new Vector3(d[o+3],d[o+4],d[o+5]); float r=d[o+6];
                Vector3 ab=b-a;
                for(int s=0;s<count;s++)
                {
                    float u=ab.sqrMagnitude>1e-12f?Mathf.Clamp01(Vector3.Dot(centres[s]-a,ab)/ab.sqrMagnitude):0f;
                    if((a+ab*u-centres[s]).magnitude<radii[s]+r+margin)return true;
                }
            }
            return false;
        }
        // Any collider within margin of a breast sphere (spheres/capsules exactly, meshes by vertices).
        static bool Near(C2NativeCollisionSnapshot snapshot,Vector3[] centres,float[] radii,int count,float margin)
        {
            if(snapshot==null||snapshot.Colliders==null||count==0)return false;
            foreach(C2NativeCollisionFrame frame in snapshot.Colliders)
            {
                C2NativeCollisionGeometry g=frame==null?null:frame.Geometry;
                if(g==null||!g.RigidDefinitionSupported||frame.RigidPose==null||frame.RigidPose.Length!=7)continue;
                float[] pose=frame.RigidPose;
                Quaternion q=new Quaternion(pose[3],pose[4],pose[5],pose[6]); Vector3 t=new Vector3(pose[0],pose[1],pose[2]);
                if(g.Kind=="sphere"||g.Kind=="capsule")
                {
                    float[] c=g.RigidCenter; if(c==null||c.Length!=3)continue;
                    Vector3 a=q*new Vector3(c[0],c[1],c[2])+t,b=a; float r=g.RigidRadius+Math.Max(0f,frame.ContactOffset);
                    if(g.Kind=="capsule"&&g.RigidCapsuleAxis!=null&&g.RigidCapsuleAxis.Length==3)
                    {
                        Vector3 axis=new Vector3(g.RigidCapsuleAxis[0],g.RigidCapsuleAxis[1],g.RigidCapsuleAxis[2]);
                        if(axis.sqrMagnitude>1e-12f){axis=q*axis.normalized*Math.Max(0f,.5f*g.RigidHeight-g.RigidRadius);b=a+axis;a-=axis;}
                    }
                    for(int s=0;s<count;s++)
                    {
                        Vector3 ab=b-a; float u=ab.sqrMagnitude>1e-12f?Mathf.Clamp01(Vector3.Dot(centres[s]-a,ab)/ab.sqrMagnitude):0f;
                        if((a+ab*u-centres[s]).magnitude<radii[s]+r+margin)return true;
                    }
                    continue;
                }
                float[] local=g.DeformingMesh&&frame.DeformingVertices!=null?frame.DeformingVertices:g.RigidVertices;
                if(local==null)continue;
                for(int v=0;v+2<local.Length;v+=3)
                {
                    Vector3 p=q*new Vector3(local[v],local[v+1],local[v+2])+t;
                    for(int s=0;s<count;s++)if((p-centres[s]).sqrMagnitude<(radii[s]+margin)*(radii[s]+margin))return true;
                }
            }
            return false;
        }
        void Reset()
        {
            asleep=false; restFrames=0;
            InspectionFrame=null;
            if(diagnosticOverlay!=null)diagnosticOverlay.Clear();
            RestoreSurfaceFollowers();
            ReleaseCollisionExporter();collisionStatus="unsupported: collision export reset";
            for(int i=0;i<meshes.Count;i++) { Restore(meshes[i]); InvalidateBackend(meshes[i]); }
        }
        static void Release(Lease mesh)
        {
            if(mesh.Skin!=null)C2SharedSceneCapture.ForgetOwnedRenderer(mesh.Skin.GetInstanceID());
            InvalidateBackend(mesh); RestoreBounds(mesh);
            if(mesh.Skin!=null&&mesh.Clone!=null&&mesh.Skin.sharedMesh==mesh.Clone)mesh.Skin.sharedMesh=mesh.Original;
            if(mesh.Clone!=null)UnityEngine.Object.Destroy(mesh.Clone);
            if(mesh.Authoring!=null&&mesh.Authoring!=mesh.Original)UnityEngine.Object.Destroy(mesh.Authoring);
            mesh.Authoring=null;
            mesh.Clone=null; mesh.ActiveNow=false; mesh.ActiveFrame=-1;
        }
        public void Dispose()
        {
            if(disposed)return; disposed=true; RestoreSurfaceFollowers();
            if(diagnosticOverlay!=null)UnityEngine.Object.Destroy(diagnosticOverlay.gameObject);
            ReleaseCollisionExporter();
            ReleaseGarments();
            for(int i=0;i<meshes.Count;i++)Release(meshes[i]); meshes.Clear();
        }
        static bool Finite(float value) { return !float.IsNaN(value)&&!float.IsInfinity(value); }
        static bool Finite(Vector3 value) { return Finite(value.x)&&Finite(value.y)&&Finite(value.z); }
        static bool Finite(Matrix4x4 value)
        {
            return Finite(value.m00)&&Finite(value.m01)&&Finite(value.m02)&&Finite(value.m03)&&
                Finite(value.m10)&&Finite(value.m11)&&Finite(value.m12)&&Finite(value.m13)&&
                Finite(value.m20)&&Finite(value.m21)&&Finite(value.m22)&&Finite(value.m23);
        }
        static bool Exact(Vector3 a,Vector3 b) { return a.x==b.x&&a.y==b.y&&a.z==b.z; }
        static Vector3 ReadPackedVector(float[] values,int vertex)
        { int at=vertex*3;return new Vector3(values[at],values[at+1],values[at+2]); }
        static bool Exact(Bounds a,Bounds b) { return Exact(a.center,b.center)&&Exact(a.size,b.size); }
        static float Clamp(float value,float min,float max,float fallback) { return Finite(value)?Mathf.Clamp(value,min,max):fallback; }
        static string SafeStatus(string value) { return string.IsNullOrEmpty(value)?"no backend diagnostics":value.Length>240?value.Substring(0,240):value; }
        static float[] Pack(Vector3[] vertices)
        {
            float[] values=new float[vertices.Length*3];
            for(int v=0;v<vertices.Length;v++) { values[v*3]=vertices[v].x; values[v*3+1]=vertices[v].y; values[v*3+2]=vertices[v].z; }
            return values;
        }
        static float[] Pack(Matrix4x4[] matrices)
        {
            float[] values=new float[matrices.Length*12];
            for(int m=0;m<matrices.Length;m++)
            {
                Matrix4x4 a=matrices[m]; int j=m*12;
                values[j]=a.m00; values[j+1]=a.m01; values[j+2]=a.m02; values[j+3]=a.m03;
                values[j+4]=a.m10; values[j+5]=a.m11; values[j+6]=a.m12; values[j+7]=a.m13;
                values[j+8]=a.m20; values[j+9]=a.m21; values[j+10]=a.m22; values[j+11]=a.m23;
            }
            return values;
        }
        static void UpdateMatrices(Lease mesh)
        {
            mesh.Frame = Time.frameCount;
            int revision = 0;
            for (int b = 0; b < mesh.Bones.Length; b++)
            {
                Matrix4x4 next = mesh.Bones[b] == null ? Matrix4x4.identity : mesh.Bones[b].localToWorldMatrix * mesh.Bind[b];
                if (SameSkinMatrix(next, mesh.Matrices[b])) continue;
                if (revision == 0) revision = AdvanceSkinRevision(mesh);
                mesh.Matrices[b] = next; mesh.BoneRevision[b] = revision;
            }
        }

        static bool SameSkinMatrix(Matrix4x4 a, Matrix4x4 b)
        {
            // Exact affine equality: even submillimetre native movement must
            // invalidate its influenced vertices, with no timer or pose epsilon.
            return a.m00 == b.m00 && a.m01 == b.m01 && a.m02 == b.m02 && a.m03 == b.m03 &&
                a.m10 == b.m10 && a.m11 == b.m11 && a.m12 == b.m12 && a.m13 == b.m13 &&
                a.m20 == b.m20 && a.m21 == b.m21 && a.m22 == b.m22 && a.m23 == b.m23;
        }

        static int AdvanceSkinRevision(Lease mesh)
        {
            if (mesh.PoseRevision == int.MaxValue)
            {
                mesh.PoseRevision = mesh.BlendRevision = 0;
                Array.Clear(mesh.BoneRevision, 0, mesh.BoneRevision.Length);
                for (int v = 0; v < mesh.SkinFrame.Length; v++)
                    mesh.SkinFrame[v] = mesh.SkinCheckedRevision[v] = mesh.ValidMapRevision[v] = -1;
                mesh.NormalBaselineValid=false;
            }
            return ++mesh.PoseRevision;
        }

        static void SkinVertex(Lease mesh, int i)
        {
            // Work/probe/held passes share the result across rendered frames.
            // One moving bone invalidates only its own weighted vertices;
            // publishing a blend cache invalidates every affected skin result.
            if (mesh.SkinCheckedRevision[i] == mesh.PoseRevision) return;
            mesh.SkinCheckedRevision[i] = mesh.PoseRevision;
            BoneWeight weight = mesh.Weights[i]; int revision = mesh.BlendRevision;
            revision = Mathf.Max(revision, BoneSkinRevision(mesh, weight.boneIndex0, weight.weight0));
            revision = Mathf.Max(revision, BoneSkinRevision(mesh, weight.boneIndex1, weight.weight1));
            revision = Mathf.Max(revision, BoneSkinRevision(mesh, weight.boneIndex2, weight.weight2));
            revision = Mathf.Max(revision, BoneSkinRevision(mesh, weight.boneIndex3, weight.weight3));
            if (mesh.SkinFrame[i] == revision) return;
            mesh.SkinFrame[i] = revision;
            // Plain float math: Mono copies every Matrix4x4/Vector3 temporary, and this
            // runs for every vertex each time the pose changes. Same sums, same order.
            W12 m; Weighted12(mesh.Matrices, weight, out m);
            Vector3 p = mesh.OriginalVertices[i] + mesh.BlendOffset[i];
            mesh.World[i] = new Vector3(m.m00 * p.x + m.m01 * p.y + m.m02 * p.z + m.m03,
                m.m10 * p.x + m.m11 * p.y + m.m12 * p.z + m.m13, m.m20 * p.x + m.m21 * p.y + m.m22 * p.z + m.m23);
            mesh.AxisX[i] = new Vector3(m.m00, m.m10, m.m20); mesh.AxisY[i] = new Vector3(m.m01, m.m11, m.m21); mesh.AxisZ[i] = new Vector3(m.m02, m.m12, m.m22);
        }

        // The 3x4 part of the weighted skin matrix.
        internal struct W12 { internal float m00, m01, m02, m03, m10, m11, m12, m13, m20, m21, m22, m23; }
        static void Weighted12(Matrix4x4[] matrices, BoneWeight w, out W12 r)
        {
            r = new W12();
            Acc12(ref r, matrices, w.boneIndex0, w.weight0); Acc12(ref r, matrices, w.boneIndex1, w.weight1);
            Acc12(ref r, matrices, w.boneIndex2, w.weight2); Acc12(ref r, matrices, w.boneIndex3, w.weight3);
        }
        static void Acc12(ref W12 r, Matrix4x4[] matrices, int index, float weight)
        {
            if (!Finite(weight) || weight <= 0f || index < 0 || index >= matrices.Length) return;
            r.m00 += matrices[index].m00 * weight; r.m01 += matrices[index].m01 * weight; r.m02 += matrices[index].m02 * weight; r.m03 += matrices[index].m03 * weight;
            r.m10 += matrices[index].m10 * weight; r.m11 += matrices[index].m11 * weight; r.m12 += matrices[index].m12 * weight; r.m13 += matrices[index].m13 * weight;
            r.m20 += matrices[index].m20 * weight; r.m21 += matrices[index].m21 * weight; r.m22 += matrices[index].m22 * weight; r.m23 += matrices[index].m23 * weight;
        }

        // SkinVertex's cache key for vertex i at the current pose; marks it checked.
        static int SkinRevision(Lease mesh, int i)
        {
            mesh.SkinCheckedRevision[i] = mesh.PoseRevision;
            BoneWeight weight = mesh.Weights[i]; int revision = mesh.BlendRevision;
            revision = Mathf.Max(revision, BoneSkinRevision(mesh, weight.boneIndex0, weight.weight0));
            revision = Mathf.Max(revision, BoneSkinRevision(mesh, weight.boneIndex1, weight.weight1));
            revision = Mathf.Max(revision, BoneSkinRevision(mesh, weight.boneIndex2, weight.weight2));
            revision = Mathf.Max(revision, BoneSkinRevision(mesh, weight.boneIndex3, weight.weight3));
            return revision;
        }

        static int BoneSkinRevision(Lease mesh, int index, float weight)
        {
            return Finite(weight) && weight > 0f && index >= 0 && index < mesh.BoneRevision.Length ? mesh.BoneRevision[index] : 0;
        }

        static Matrix4x4 Weighted(Matrix4x4[] matrices, BoneWeight w)
        {
            if (w.weight0 == 1f && w.weight1 == 0f && w.weight2 == 0f && w.weight3 == 0f &&
                w.boneIndex0 >= 0 && w.boneIndex0 < matrices.Length) return matrices[w.boneIndex0];
            Matrix4x4 value = new Matrix4x4();
            Add(ref value, matrices, w.boneIndex0, w.weight0); Add(ref value, matrices, w.boneIndex1, w.weight1);
            Add(ref value, matrices, w.boneIndex2, w.weight2); Add(ref value, matrices, w.boneIndex3, w.weight3); return value;
        }

        static void Add(ref Matrix4x4 value, Matrix4x4[] matrices, int index, float weight)
        {
            if (!Finite(weight) || weight <= 0f || index < 0 || index >= matrices.Length) return;
            Matrix4x4 m = matrices[index];
            value.m00 += m.m00 * weight; value.m01 += m.m01 * weight; value.m02 += m.m02 * weight; value.m03 += m.m03 * weight;
            value.m10 += m.m10 * weight; value.m11 += m.m11 * weight; value.m12 += m.m12 * weight; value.m13 += m.m13 * weight;
            value.m20 += m.m20 * weight; value.m21 += m.m21 * weight; value.m22 += m.m22 * weight; value.m23 += m.m23 * weight;
            value.m33 += weight;
        }

        static Vector3 Forward(Lease mesh, int i, Vector3 local)
        {
            Vector3 x = mesh.AxisX[i], y = mesh.AxisY[i], z = mesh.AxisZ[i];
            return new Vector3(x.x * local.x + y.x * local.y + z.x * local.z,
                x.y * local.x + y.y * local.y + z.y * local.z, x.z * local.x + y.z * local.y + z.z * local.z);
        }

    }
}
