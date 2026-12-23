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
        const int MaxTriangleIndices=1200000, MaxOutstanding=4, MaxOutputReads=4;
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
            internal bool BaselineDirty;
            internal int BaselineRevision=-1;
            internal float[] RefCorrected;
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
            internal Vector3[] JiggleV, JiggleN, LateNormals; internal bool JiggleShown; // C2JellyLayer
            // Skin held under the clothes, for the picture only (C2ClothWall): added to Vertices once the display is final.
            internal Vector3[] WallPush, WallSkin, WallNormal; internal C2ClothWall.Sheet WallSheet; internal int[] WallRows, WallTriangles; internal bool WallOn, WallNew, WallShown, Reuploaded;
            internal Vector3[] World, AxisX, AxisY, AxisZ, BlendOffset, BlendNormalOffset;
            internal Vector3[] BlendWork, BlendNormalWork, ShapeLow, ShapeHigh, NormalLow, NormalHigh;
            internal Vector3[] NormalStageA, NormalStageB;
            internal SurfaceNormals Surface;
            internal List<ReadySkin> Readies; internal SurfaceNormals ReadyOf, ReadySurface; internal SurfaceWork ReadyWork; internal ReadySkin PendingReady; // C2ReadySkin
            internal BoneWeight[] Weights;
            internal Matrix4x4[] Bind, Matrices;
            internal Transform[] Bones;
            internal bool[] UsedBones;
            internal C2TissueProfiles.BoneProfile[] BoneProfiles;
            internal C2TissueProfiles.VertexProfile[] Profiles;
            internal int[] Triangles, SkinFrame, SkinCheckedRevision, BoneRevision;
            internal int[] ValidMapRevision;
            internal bool[] ValidMap;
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
            internal readonly Stack<float[]> FreePacked=new Stack<float[]>(),FreeSource=new Stack<float[]>(),FreeBones=new Stack<float[]>();
            internal readonly Stack<Matrix4x4[]> FreeMatrices=new Stack<Matrix4x4[]>();
            // Reuse result conversion arrays without ever overwriting a pending
            // or successfully displayed frame. A third stage is lazy fallback
            // for multiple valid outputs consumed before publication.
            internal Vector3[] DeltaStageA, DeltaStageB, DeltaStageC;
            internal float LastPublishedAt;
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
            internal float[] PooledSource;     // with breast skin detail: the source rows of NativeWorld (pooled too)
            internal float[] PooledBones; internal C2NativeCollisionSnapshot Collisions; // likewise done with when the result is here
            internal Matrix4x4[] Matrices;
            internal SubmittedMapValidation ValidatedMaps;
            internal ReadySkin Ready;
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
        readonly OCIChar actor;
        readonly Transform root;
        readonly List<Lease> meshes=new List<Lease>();
        readonly List<long> removeSequences=new List<long>(MaxOutstanding);
        readonly Dictionary<int,Mesh> blockedRefinements=new Dictionary<int,Mesh>();
        // How long each part takes: measured in the Test Ver only (C2Timing.cs); a release has neither these nor the calls to them.
        static partial void Clock(ref long now);
        static partial void Lap(ref long last,int part);
        partial void Took(string phase,long started);
        IC2DeformationFactory factory;
        C2NativeCollisionSnapshotExporter collisionExporter;
        C2Environment collisionWorld;
        readonly Bounds[] collisionRegions=new Bounds[6];
        readonly bool[] collisionRegionUsed=new bool[6];
        string collisionStatus="unsupported: collision export not connected";
        bool disposed, cageEnabled=true;
        float nextRefresh, lastMilliseconds;
        int frame=-1, materialRevision, ownedVertices, unsupported, rejectedFrames, published;
        long totalPublished;
        string lastRejection="none";
        string note="unsupported: no qualified backend connected";
        readonly C2BoneCapsules boneCapsules=new C2BoneCapsules();
        internal SBSettings Settings=SBSettings.Default; // set by the host every frame
        internal C2FastSoftBackend Solver{get{for(int i=0;i<meshes.Count;i++){C2FastSoftBackend b=meshes[i].Backend as C2FastSoftBackend;if(b!=null)return b;}return null;}}
        internal C2SoftMeshContact(OCIChar target, Transform skeleton)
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
                    (diagnosticMode?"; "+DiagnosticLine:"");
            }
        }
        internal string Summary
        { get { return factory==null?"Unsupported: no qualified deformation backend connected.":
            "Experimental breast simulation; "+totalPublished+" complete solver mesh frames published. "+note; } }

        static double TicksToMilliseconds(long ticks) { return ticks*(1000.0/Stopwatch.Frequency); }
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
        internal void SetSoftVolume(bool enabled)
        {
            if(cageEnabled!=enabled)materialRevision++;
            cageEnabled=enabled;
        }
        C2NativeCollisionSnapshot CaptureCollisions(C2Environment world)
        {
            long started=0;Clock(ref started);
            try { return CaptureCollisionsCore(world); } finally { Took("collision",started); }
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
            Bounds lowerBox=new Bounds();bool hasLower=(Settings.Lower||SkirtWorn)&&LowerBox(out lowerBox);Bounds skirtRoom=lowerBox;if(hasLower){if(SkirtWorn)SkirtRoom(ref skirtRoom);lowerBox.Expand(.4f);skirtRoom.Expand(.4f);}
            int count=0;bool found=false,breasts=Settings.On(SB.Breasts);
            for(int region=0;region<collisionRegions.Length;region++)
                if(collisionRegionUsed[region])
                {
                    Bounds bounds=collisionRegions[region];
                    if(region==0){Bounds q=bounds;q.Expand(.4f);UpdateCapsules(q,hasLower,skirtRoom);}
                    // The host accepts up to 0.5m Euclidean displacement. This
                    // per-axis envelope covers that entire admitted movement.
                    bounds.Expand(2f*MaximumWorldDelta);found=true;if(breasts)collisionRegions[count++]=bounds;
                }
            if(found&&hasLower&&Settings.Lower)collisionRegions[count++]=lowerBox;if(found&&hasLower&&SkirtWorn)collisionRegions[count++]=skirtRoom;
            regionsNow=count;
            if(count==0)
            {
                collisionStatus=found?"nothing soft is switched on":"unsupported: no current native body soft-region bounds";return null;
            }
            if(collisionExporter==null)collisionExporter=new C2NativeCollisionSnapshotExporter();
            C2NativeCollisionSnapshot snapshot=collisionExporter.Capture(world,collisionRegions,count,true);
            collisionStatus=snapshot.Status;return snapshot;
        }
        // Other characters as capsules, by this character's collision switches.
        void UpdateCapsules(Bounds query,bool withLower,Bounds lower)
        {
            boneCapsules.Update(actor,query,Settings.On(SB.OwnArms),Settings.On(SB.BodyContact),Settings.On(SB.HandContact),
                Settings.On(SB.EnvironmentContact),Settings.On(SB.DetailedFingers),withLower,lower);
        }
        // Butt and upper thighs as spheres round their bones (the volume's points in the rest pose, 14 to 15 cm round).
        static readonly string[] LowerBones={"cf_s_siri_","cf_s_thigh01_","cf_s_thigh02_","cf_s_thigh03_"}; static readonly float[] LowerRadius={.145f,.15f,.15f,.1f};
        Transform[] lowerOf;readonly List<Transform> lowerBones=new List<Transform>();readonly List<float> lowerWide=new List<float>(); // found by name once: reading a name makes a new string
        bool LowerBox(out Bounds box)
        {
            box=new Bounds();bool any=false;Lease body=null;
            for(int i=0;i<meshes.Count;i++)if(meshes[i].Body&&meshes[i].CapturedNow&&meshes[i].Bones!=null){body=meshes[i];break;}
            if(body==null)return false;
            if(!ReferenceEquals(lowerOf,body.Bones))
            {
                lowerOf=body.Bones;lowerBones.Clear();lowerWide.Clear();
                for(int i=0;i<body.Bones.Length;i++)
                {
                    if(body.Bones[i]==null)continue;string n=body.Bones[i].name;
                    for(int k=0;k<LowerBones.Length;k++)if(n.Length==LowerBones[k].Length+1&&n.StartsWith(LowerBones[k],StringComparison.Ordinal)){lowerBones.Add(body.Bones[i]);lowerWide.Add(LowerRadius[k]);break;}
                }
            }
            for(int i=0;i<lowerBones.Count;i++)
            {
                Transform b=lowerBones[i];if(b==null)continue;Vector3 s=b.lossyScale;float d=2f*lowerWide[i]*Mathf.Max(Mathf.Abs(s.x),Mathf.Max(Mathf.Abs(s.y),Mathf.Abs(s.z)));
                Bounds one=new Bounds(b.position,new Vector3(d,d,d));if(any)box.Encapsulate(one);else{box=one;any=true;}
            }
            return any;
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
                    if(C2MeshOwnership.Held(skin)) { note="paused: the mesh is being edited in KKShapeEditor"; nextRefresh=Time.realtimeSinceStartup+.2f; continue; }
                    C2MeshOwnership.Repair(skin);
                    // Checked on the mesh we start from: another plugin's working copy carries its jiggle.
                    string why; Mesh start=C2JellyCompat.Source(skin);
                    if(!BreastBodySupported(start,out why)) { unsupported++; note="unsupported body "+start.name+": "+why; continue; }
                    if(meshes.Count>=MaxMeshes||ownedVertices+start.vertexCount>MaxOwnedVertices)
                    { unsupported++; note="unsupported ownership capacity: "+skin.name; continue; }
                    string reason; Lease mesh=Acquire(skin,kind==0,out reason);
                    if(mesh==null) { unsupported++; note="unsupported "+skin.name+": "+reason; }
                    else { meshes.Add(mesh); ownedVertices+=mesh.Vertices.Length; }
                }
        }
        // 0.3.7: any body whose breast vertices sit where the bank's source has them (BP, SAC,
        // Profundis, LO, Moderchan... uncensors); checked once per body mesh asset.
        static readonly Dictionary<long,string> breastBodies=new Dictionary<long,string>();
        static bool BreastBodySupported(Mesh mesh,out string reason)
        {
            long id=((long)mesh.GetInstanceID()<<32)|(uint)mesh.vertexCount; // a mesh can be subdivided in place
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
                Mesh source=C2JellyCompat.Source(skin); Transform[] bones=skin.bones;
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
                mesh.NormalStageA=new Vector3[count];mesh.NormalStageB=new Vector3[count];
                mesh.Instance=Interlocked.Increment(ref nextInstance);
                PrepareRefinement(mesh);
                if(ownedVertices+mesh.OriginalVertices.Length>MaxOwnedVertices)
                {reason="refined ownership capacity";Release(mesh);return null;}
                mesh.Clone=UnityEngine.Object.Instantiate(mesh.Authoring) as Mesh;
                if(mesh.Clone==null) { reason="private clone unavailable"; Release(mesh); return null; }
                mesh.Clone.name=source.name+" [C2 external deformation research]";
                mesh.Clone.hideFlags=HideFlags.DontSave; mesh.Clone.MarkDynamic();
                mesh.OldBounds=skin.localBounds; C2MeshOwnership.Show(skin,mesh.Clone,source);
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
            long started=0;Clock(ref started);
            try { return CaptureCore(mesh,out reason); } finally { Took("capture",started); }
        }
        bool CaptureCore(Lease mesh,out string reason)
        {
            reason="";mesh.CapturedMaps=null;long lap=0;Clock(ref lap);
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
            // slots. Chunks keep their own failure; the first failing row wins.
            int chunks=C2HostParallel.ChunkCount(originalCount);
            for(int c=0;c<chunks;c++)skinFail[c]=int.MaxValue;
            skinMesh=mesh;
            try { C2HostParallel.For(originalCount,chunks,SkinRows); } finally { skinMesh=null; }
            int failed=int.MaxValue;
            for(int c=0;c<chunks;c++)failed=Math.Min(failed,skinFail[c]);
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
        void Submit(Lease mesh,float dt,C2NativeCollisionSnapshot collisions)
        {
            long started=0;Clock(ref started);
            try { SubmitCore(mesh,dt,collisions); } finally { Took("submit",started); }
        }
        void SubmitCore(Lease mesh,float dt,C2NativeCollisionSnapshot collisions)
        {
            if(mesh.Backend==null)return;
            if(mesh.Submitted.Count>=MaxOutstanding)
            { if(!mesh.Status.StartsWith("waiting for simulation: "))mesh.Status="waiting for simulation: "+mesh.Status; return; }
            long sequence=globalPrepared?globalCohort:mesh.NextSequence+1;
            if(sequence<=mesh.NextSequence)return;
            mesh.NextSequence=sequence;
            // The fast backend reads the packed pose only while it processes that
            // input, in submission order, so a consumed result frees its buffer.
            // The fast backend reads its input only while processing it, with or without breast
            // skin detail, so both packed poses come from the pool (about 0.3 MB a frame each).
            bool pooled=mesh.Backend is C2FastSoftBackend;
            Submission submission=new Submission { Sequence=sequence, Time=globalPrepared?globalTime:Time.realtimeSinceStartup,
                MaterialRevision=materialRevision, NativeWorld=pooled?PackInto(mesh.World,TakePacked(mesh,mesh.World.Length*3)):Pack(mesh.World),
                PooledNativeWorld=pooled, Matrices=pooled?CopyMatrices(mesh):(Matrix4x4[])mesh.Matrices.Clone() };
            submission.ValidatedMaps=ProveSubmittedMaps(mesh,submission,Time.frameCount);
            mesh.Submitted.Add(submission.Sequence,submission);
            float[] renderNative=submission.NativeWorld,sourceNative=renderNative;
            if(mesh.Refinement!=null)
            {
                int sourceLength=mesh.SourceVertices.Length*3;
                sourceNative=pooled?(submission.PooledSource=TakeSource(mesh,sourceLength)):new float[sourceLength];
                Array.Copy(renderNative,sourceNative,sourceLength);
            }
            C2DeformationInput input=new C2DeformationInput(mesh.Instance,mesh.Generation,submission.Sequence,submission.Time,dt,
                sourceNative,
                collisions,mesh.Refinement==null?null:renderNative);
            bool breasts=Settings.On(SB.Breasts);
            if(C2BoneCapsules.Enabled)
            {
                if(Settings.Lower)input.LowerCapsuleCount=CapsulesOf(2,out input.LowerCapsules,out input.LowerCapsuleEnds,out input.LowerCapsuleWide);
                if(breasts)input.CapsuleCount=CapsulesOf(1,out input.Capsules,out input.CapsuleEnds,out input.CapsuleWide); // the rest is near the skirt or the butt only
                int fn=boneCapsules.FingerCount;
                if(fn>0)
                {
                    input.FingerCount=fn; input.FingerSdfs=new object[fn]; input.FingerSegments=new object[fn]; input.FingerPoses=new float[fn*12];
                    Array.Copy(boneCapsules.FingerSdfs,input.FingerSdfs,fn); Array.Copy(boneCapsules.FingerSegments,input.FingerSegments,fn);
                    Array.Copy(boneCapsules.FingerPoses,input.FingerPoses,fn*12);
                }
                if(breasts&&boneCapsules.MouthCount>0)
                {
                    float[] mouths=new float[boneCapsules.MouthCount*7];
                    Array.Copy(boneCapsules.Mouths,mouths,mouths.Length);
                    input.Mouths=mouths; input.MouthCount=boneCapsules.MouthCount; input.MouthSuction=Settings.On(SB.SuctionOn)?Settings[SB.Suction]:0f;
                }
            }
            input.Settings=Settings;
            if(pooled){ReadySkin ready=submission.Ready=TakeReady(mesh,submission);if(ready!=null)input.Finish=ready.Run;}
            if(Settings.Lower)input.BoneMatrices=submission.PooledBones=PackMatrices(mesh,submission.Matrices);
            if(collisions!=null&&pooled){submission.Collisions=collisions;collisions.Users++;}
            if(breasts&&globalPrepared&&peerVertices!=null&&Settings.On(SB.BodyContact)){input.PeerVertices=peerVertices;input.PeerTriangles=peerTriangles;}
            try { mesh.Backend.Submit(input); }
            catch(Exception error)
            { mesh.Submitted.Remove(submission.Sequence); mesh.Status="unsupported Submit: "+error.GetType().Name; if(globalPrepared)globalInvalid=true;else Restore(mesh); InvalidateBackend(mesh); }
        }
        static float[] PackMatrices(Lease mesh,Matrix4x4[] m)
        {
            float[] p=null;while(mesh.FreeBones.Count>0&&p==null){p=mesh.FreeBones.Pop();if(p.Length!=m.Length*12)p=null;}if(p==null)p=new float[m.Length*12];
            for(int b=0;b<m.Length;b++)
            {
                int o=b*12;Matrix4x4 a=m[b];p[o]=a.m00;p[o+1]=a.m01;p[o+2]=a.m02;p[o+3]=a.m03;p[o+4]=a.m10;p[o+5]=a.m11;p[o+6]=a.m12;p[o+7]=a.m13;
                p[o+8]=a.m20;p[o+9]=a.m21;p[o+10]=a.m22;p[o+11]=a.m23;
            }
            return p;
        }
        // The capsules near one part of the body (C2BoneCapsules.Parts).
        int CapsulesOf(int part,out float[] caps,out float[] ends,out float[] wide)
        {
            int n=0;for(int k=0;k<boneCapsules.Count;k++)if((boneCapsules.Parts[k]&part)!=0)n++;
            caps=new float[n*7];ends=new float[n];wide=new float[n*5];int at=0;
            for(int k=0;k<boneCapsules.Count;k++)
            {
                if((boneCapsules.Parts[k]&part)==0)continue;
                Array.Copy(boneCapsules.Data,k*7,caps,at*7,7);ends[at]=boneCapsules.Ends[k];Array.Copy(boneCapsules.Wide,k*5,wide,at*5,5);at++;
            }
            return n;
        }
        void Consume(Lease mesh)
        {
            long started=0;Clock(ref started);
            try { ConsumeCore(mesh); } finally { Took("consume",started); }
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
                ReadySkin ready=submitted.Ready;
                if(ready!=null&&ready.Ok&&ReferenceEquals(AcceptSparseRows(mesh,output.MovableRows,mesh.Vertices.Length),ready.Rows))
                {
                    mesh.Pending=ready.Delta; mesh.PendingSequence=output.SourceSequence; mesh.PendingReady=ready;
                    mesh.SolverMilliseconds=output.SolverMilliseconds; mesh.Status="completed: "+SafeStatus(output.Status); continue;
                }
                mesh.PendingReady=null;
                Vector3[] deltas=TakeDeltaStage(mesh,mesh.Vertices.Length); bool valid=true,anyDelta=false;
                int[] rows=AcceptSparseRows(mesh,output.MovableRows,deltas.Length);
                if(rows!=null){if(mesh.UncleanDeltaStages.Remove(deltas))Array.Clear(deltas,0,deltas.Length);}
                else mesh.UncleanDeltaStages.Add(deltas);
                int rowCount=rows!=null?rows.Length:deltas.Length;
                bool provenMaps=submitted.ValidatedMaps!=null&&submitted.ValidatedMaps.Matches(mesh,submitted,deltas.Length);
                // Rows are independent; chunks keep their own first failure,
                // and the lowest failing row gives the same rejection as the serial loop.
                int chunks=C2HostParallel.ChunkCount(rowCount);
                for(int c=0;c<chunks;c++){consumeFail[c]=int.MaxValue;consumeAny[c]=false;}
                consumeOutput=output;consumeSubmitted=submitted;consumeDeltas=deltas;consumeMesh=mesh;consumeRowList=rows;
                consumeFast=provenMaps||mesh.Refinement!=null;
                try { C2HostParallel.For(rowCount,chunks,ConsumeRows); }
                finally { consumeOutput=null;consumeSubmitted=null;consumeDeltas=null;consumeMesh=null;consumeRowList=null; }
                int bad=int.MaxValue,badChunk=-1;
                for(int c=0;c<chunks;c++)
                {
                    anyDelta|=consumeAny[c];
                    if(consumeFail[c]<bad){bad=consumeFail[c];badChunk=c;}
                }
                if(badChunk>=0)
                {
                    if(consumeFailKind[badChunk]==1)Reject(mesh,"rejected nonfinite position or singular submitted skin map at vertex "+bad);
                    else Reject(mesh,"rejected nonfinite or over-cap submitted displacement at vertex "+bad+"; distance="+consumeFailDistance[badChunk].ToString("R")+"m, cap="+MaximumWorldDelta+"m");
                    valid=false;
                }
                if(!valid)continue;
                mesh.Pending=deltas; mesh.PendingSequence=output.SourceSequence;
                mesh.SolverMilliseconds=output.SolverMilliseconds; mesh.Status="completed: "+SafeStatus(output.Status);
                }
                finally{ReturnPacked(mesh,submitted);}
            }
        }
        static Lease consumeMesh;static C2DeformationOutput consumeOutput;static Submission consumeSubmitted;
        static Vector3[] consumeDeltas;static bool consumeFast;static int[] consumeRowList;
        static readonly int[] consumeFail=new int[C2HostParallel.MaxChunks],consumeFailKind=new int[C2HostParallel.MaxChunks];
        static readonly float[] consumeFailDistance=new float[C2HostParallel.MaxChunks];
        static readonly bool[] consumeAny=new bool[C2HostParallel.MaxChunks];
        static readonly C2WorkerPool.Body ConsumeRows=delegate(int start,int end,int chunk)
        {
            Lease mesh=consumeMesh;C2DeformationOutput output=consumeOutput;Submission submitted=consumeSubmitted;
            Vector3[] deltas=consumeDeltas;bool fast=consumeFast,any=false;int[] list=consumeRowList;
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
                    {deltas[v]=Vector3.zero;continue;}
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
            consumeAny[chunk]=any;
        };
        static float[] TakePacked(Lease mesh,int length)
        {
            while(mesh.FreePacked.Count>0){float[] free=mesh.FreePacked.Pop();if(free.Length==length)return free;}
            return new float[length];
        }
        void ReturnPacked(Lease mesh,Submission done)
        {
            if(done==null||!done.PooledNativeWorld||done.NativeWorld==null)return;
            float[] buffer=done.NativeWorld;done.NativeWorld=null;done.PooledNativeWorld=false;
            if(mesh.FreePacked.Count<MaxOutstanding+2)mesh.FreePacked.Push(buffer);
            if(done.Matrices!=null&&mesh.FreeMatrices.Count<MaxOutstanding+2)mesh.FreeMatrices.Push(done.Matrices);
            if(done.PooledSource!=null&&mesh.FreeSource.Count<MaxOutstanding+2)mesh.FreeSource.Push(done.PooledSource);
            if(done.PooledBones!=null&&mesh.FreeBones.Count<MaxOutstanding+2)mesh.FreeBones.Push(done.PooledBones);
            if(done.Collisions!=null&&--done.Collisions.Users==0)done.Collisions.Release();
            done.Matrices=null;done.PooledSource=null;done.PooledBones=null;done.Collisions=null;
        }
        static Matrix4x4[] CopyMatrices(Lease mesh)
        {
            Matrix4x4[] copy=null;
            while(mesh.FreeMatrices.Count>0){Matrix4x4[] free=mesh.FreeMatrices.Pop();if(free.Length==mesh.Matrices.Length){copy=free;break;}}
            if(copy==null)copy=new Matrix4x4[mesh.Matrices.Length];
            Array.Copy(mesh.Matrices,copy,copy.Length);return copy;
        }
        static float[] TakeSource(Lease mesh,int length)
        {
            while(mesh.FreeSource.Count>0){float[] free=mesh.FreeSource.Pop();if(free.Length==length)return free;}
            return new float[length];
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
        bool BuildNormals(Lease mesh,Vector3[] delta,bool any,out Vector3[] normals)
        {
            long started=0;Clock(ref started);
            try { return BuildNormalsCore(mesh,delta,any,out normals); } finally { Took("normal",started); }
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
            return BuildSurfaceNormals(mesh,delta,normals);
        }
        // The rotation taking direction `from` to `to`, applied to normalize(n) (Rodrigues).
        // Same result as Quaternion.FromToRotation(from,to)*n.normalized, in plain floats:
        // this runs for every moved vertex on every publish.
        static Vector3 RotateFromTo(Vector3 from,Vector3 to,Vector3 n)
        {
            float fl=Mathf.Sqrt(from.x*from.x+from.y*from.y+from.z*from.z),tl=Mathf.Sqrt(to.x*to.x+to.y*to.y+to.z*to.z),nl=Mathf.Sqrt(n.x*n.x+n.y*n.y+n.z*n.z);
            float ax=from.x/fl,ay=from.y/fl,az=from.z/fl,bx=to.x/tl,by=to.y/tl,bz=to.z/tl,nx=n.x/nl,ny=n.y/nl,nz=n.z/nl;
            float c=ax*bx+ay*by+az*bz;
            // Nearly opposite: half a turn about any axis across it.
            if(c<-.999f)
            {
                Vector3 k1=(Mathf.Abs(ax)<.8f?new Vector3(0f,-az,ay):new Vector3(az,0f,-ax)).normalized;float kn=2f*(k1.x*nx+k1.y*ny+k1.z*nz);
                return new Vector3(k1.x*kn-nx,k1.y*kn-ny,k1.z*kn-nz);
            }
            float vx=ay*bz-az*by,vy=az*bx-ax*bz,vz=ax*by-ay*bx,k=(vx*nx+vy*ny+vz*nz)/(1f+c);
            return new Vector3(nx*c+(vy*nz-vz*ny)+vx*k,ny*c+(vz*nx-vx*nz)+vy*k,nz*c+(vx*ny-vy*nx)+vz*k);
        }
        // Reads the shapes from our own clone: another plugin can rewrite those of the original.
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
                int count=mesh.Clone.GetBlendShapeFrameCount(s);
                if(count<=0) { reason="blend shape has no frames"; return false; }
                // Include Unity's implicit all-zero frame at weight 0. Frames
                // may extend below/above zero; extrapolate from the end segment.
                int lower=-1, upper=-1; float lo=0f, hi=0f;
                bool hasLo=false, hasHi=false;
                for(int f=-1;f<count;f++)
                {
                    float frameWeight=f<0?0f:mesh.Clone.GetBlendShapeFrameWeight(s,f);
                    if(!Finite(frameWeight)) { reason="nonfinite shape frame weight"; return false; }
                    if(frameWeight<=weight&&(!hasLo||frameWeight>lo)) { lower=f; lo=frameWeight; hasLo=true; }
                    if(frameWeight>=weight&&(!hasHi||frameWeight<hi)) { upper=f; hi=frameWeight; hasHi=true; }
                }
                if(hasLo&&hasHi&&lo==hi)
                {
                    if(lower<0)continue;
                    mesh.Clone.GetBlendShapeFrameVertices(s,lower,mesh.ShapeLow,mesh.NormalLow,null);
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
                        float fw=f<0?0f:mesh.Clone.GetBlendShapeFrameWeight(s,f);
                        if(hasLo?(fw<end&&fw>adjacent):(fw>end&&fw<adjacent))
                        { adjacent=fw; adjacentIndex=f; second=true; }
                    }
                    if(!second) { reason="blend frame range cannot be evaluated"; return false; }
                    if(hasLo) { upper=endpoint; hi=end; lower=adjacentIndex; lo=adjacent; }
                    else { lower=endpoint; lo=end; upper=adjacentIndex; hi=adjacent; }
                }
                float mix=(weight-lo)/(hi-lo);
                if(lower>=0)mesh.Clone.GetBlendShapeFrameVertices(s,lower,mesh.ShapeLow,mesh.NormalLow,null);
                if(upper>=0)mesh.Clone.GetBlendShapeFrameVertices(s,upper,mesh.ShapeHigh,mesh.NormalHigh,null);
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
            }
            return mesh.ValidMap[vertex];
        }
        static Lease skinMesh;
        static readonly int[] skinFail=new int[C2HostParallel.MaxChunks];
        static readonly C2WorkerPool.Body SkinRows=delegate(int start,int end,int chunk)
        {
            Lease mesh=skinMesh;
            if(C2Vectors.On&&C2ClothLanes.Skin(mesh.Matrices,mesh.BoneRevision,mesh.BlendRevision,mesh.PoseRevision,mesh.Weights,mesh.OriginalVertices,mesh.BlendOffset,
                mesh.SkinFrame,mesh.SkinCheckedRevision,mesh.ValidMapRevision,mesh.ValidMap,mesh.World,mesh.AxisX,mesh.AxisY,mesh.AxisZ,start,end))return;
            for(int v=start;v<end;v++)
            {
                SkinVertex(mesh,v);
                if(!Finite(mesh.World[v])||!ValidNativeSkinMap(mesh,v)){skinFail[chunk]=v;break;}
            }
        };
        static void CheckBoundsOwnership(Lease mesh)
        {
            if(mesh.Skin==null)return;
            if(mesh.BoundsLease&&!Exact(mesh.Skin.localBounds,mesh.WrittenBounds))
            { mesh.BoundsLease=false; mesh.BoundsAbandoned=true; }
            else if(!mesh.BoundsLease&&!mesh.BoundsAbandoned&&!Exact(mesh.Skin.localBounds,mesh.OldBounds))mesh.BoundsAbandoned=true;
        }
        internal static float BoundsScale=3f;
        void UpdateBounds(Lease mesh,Vector3[] delta)
        {
            long started=0;Clock(ref started);
            try { UpdateBoundsCore(mesh,delta); } finally { Took("bounds",started); }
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
            return;
            // Only a conservative extent is needed (culling): the longest bind-space offset,
            // grown by BoundsScale for the skin maps (breast bones may be scaled up), on every
            // axis. Mapping each row to world and back (two matrix blends per row) cost about
            // 0.5 ms a frame per character for the same result a few mm tighter.
            int[] rows=SparseFor(mesh,delta.Length);int rowCount=rows!=null?rows.Length:delta.Length;
            float longest=0f;
            for(int q=0;q<rowCount;q++)
            {
                Vector3 d=delta[rows!=null?rows[q]:q];
                float l=d.x*d.x+d.y*d.y+d.z*d.z;if(l>longest)longest=l;
            }
            if(!Finite(longest))return;
            if(longest>0f)
            {
                float reach=Mathf.Sqrt(longest)*BoundsScale;
                extent=new Vector3(reach,reach,reach);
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
        void UploadMeshBuffers(Lease mesh,Vector3[] vertices,Vector3[] normals) { UploadMeshBuffers(mesh,vertices,normals,false); }
        // display: a new display. While cloth or another plugin's jiggle changes what is shown, LayerJiggle
        // sends the vertices at the end of this frame anyway: sending them here too would only cost time. The normals wait for it as well.
        void UploadMeshBuffers(Lease mesh,Vector3[] vertices,Vector3[] normals,bool display)
        {
            long started=0;Clock(ref started);
            try
            {
                mesh.Reuploaded=true; CloseSeams(mesh,vertices,normals);
                bool late=display&&Spread&&(mesh.WallShown||mesh.JiggleShown);mesh.LateNormals=late?normals:null;if(late)return;
                if(vertices!=null)mesh.Clone.vertices=vertices;if(normals!=null)mesh.Clone.normals=normals;
            }
            finally { Took("setter",started); }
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
            mesh.Pending=null; mesh.PendingSequence=mesh.DisplayedSequence;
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
            mesh.Submitted.Clear(); mesh.Pending=null; mesh.PendingSequence=mesh.DisplayedSequence; DropReady(mesh);
            if(backend!=null)
            {
                try { backend.Reset(); } catch { }
                try { backend.Dispose(); } catch { }
            }
        }
        void Reset()
        {
            if(overlay!=null)overlay.Clear();
            RestoreSurfaceFollowers();
            ReleaseCollisionExporter();collisionStatus="unsupported: collision export reset";
            for(int i=0;i<meshes.Count;i++) { Restore(meshes[i]); InvalidateBackend(meshes[i]); }
        }
        static void Release(Lease mesh)
        {
            if(mesh.Skin!=null)C2SharedSceneCapture.ForgetOwnedRenderer(mesh.Skin.GetInstanceID());
            InvalidateBackend(mesh); RestoreBounds(mesh);
            C2MeshOwnership.Release(mesh.Skin,mesh.Clone,mesh.Original);
            if(mesh.Clone!=null)UnityEngine.Object.Destroy(mesh.Clone);
            if(mesh.Authoring!=null&&mesh.Authoring!=mesh.Original)UnityEngine.Object.Destroy(mesh.Authoring);
            mesh.Authoring=null;
            mesh.Clone=null; mesh.ActiveNow=false; mesh.ActiveFrame=-1;
        }
        public void Dispose()
        {
            if(disposed)return; disposed=true; RestoreSurfaceFollowers();
            if(overlay!=null)UnityEngine.Object.Destroy(overlay.gameObject);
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
