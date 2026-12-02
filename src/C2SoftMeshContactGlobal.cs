using System;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;

namespace StudioSoftBody
{
    // Main-thread phase boundary. A scene coordinator captures every actor before
    // querying contacts, and prepares every upload before changing any display.
    internal sealed partial class C2SoftMeshContact
    {
        C2Environment globalWorld;
        C2NativeCollisionSnapshot globalCollisions;
        float globalDt,globalSoftness,globalCompression,globalTime;
        long globalCohort,globalStarted;
        bool globalPrepared,globalCaptured,globalInvalid,preparedEmpty;
        // Last prepared frame found no supported breast body on this character (checked again
        // every refresh): its contact environment has nothing to serve and need not tick.
        internal bool NoBreastBody {get{return preparedEmpty;}}

        sealed class PreparedMesh
        {
            internal Lease Mesh;
            internal Vector3[] Delta,Vertices,Normals,PreviousVertices,PreviousNormals,PreviousDelta,PreviousBoundsDelta;
            internal bool Any,NewResult,Touched,PreviousUploaded,PreviousDirty,PreviousBaselineDirty,PreviousBoundsLease,PreviousBoundsAbandoned;
            internal int PreviousNormalRevision,PreviousBoundsFrame,PreviousBoundsPose;
            internal long PreviousSequence;
            internal float PreviousPublishedAt;
            internal Bounds PreviousLocalBounds,PreviousWrittenBounds;
            internal Matrix4x4 PreviousBoundsBasis;
            internal string PreviousStatus;
        }
        sealed class PreparedDisplay
        {
            internal readonly List<PreparedMesh> Meshes=new List<PreparedMesh>();
            internal bool Committed,Finalized;
        }

        internal bool PrepareGlobalFrame(C2Environment world,float dt,float softness,float compression,long cohort,double time,int slot,int actorId)
        {
            globalPrepared=false;globalCaptured=false;globalInvalid=false;globalCollisions=null;
            peerVertices=null;peerTriangles=null;
            if(disposed)return false;
            if(world==null||!cageEnabled)
            {Reset();frame=-1;note=world==null?"off; native skin restored":"deformation disabled; native skin restored";return false;}
            if(frame==Time.frameCount)return false;
            frame=Time.frameCount;globalStarted=Stopwatch.GetTimestamp();published=0;
            globalWorld=world;globalCohort=cohort;globalTime=(float)time;
            globalDt=Clamp(dt,.001f,.05f,1f/60f);globalSoftness=Clamp(softness,0f,1f,.8f);
            globalCompression=Clamp(compression,.1f,.9f,.75f);
            if(globalSoftness!=submittedSoftness||globalCompression!=submittedCompression)materialRevision++;
            submittedSoftness=globalSoftness;submittedCompression=globalCompression;
            if(factory!=null&&!ReferenceEquals(collisionWorld,world)){Reset();collisionWorld=world;}
            long started=Stopwatch.GetTimestamp();
            try{BeginSurfaceFollowers();}finally{followerTiming.Add(started);}
            if(Time.realtimeSinceStartup>=nextRefresh||Changed())Refresh();
            preparedEmpty=meshes.Count==0;
            foreach(Lease mesh in meshes)
                if(mesh.Skin!=null&&mesh.Original!=null)
                    C2SharedSceneCapture.MarkOwnedRenderer(slot,actorId,root,mesh.Skin.GetInstanceID(),mesh.Original.GetInstanceID());
            globalPrepared=true;return true;
        }

        internal bool CaptureGlobalNative()
        {
            if(!globalPrepared)return false;
            bool complete=true;int count=0;
            for(int m=0;m<meshes.Count;m++)
            {
                Lease mesh=meshes[m];mesh.CapturedNow=false;CheckBoundsOwnership(mesh);
                if(!Active(mesh)){Restore(mesh);continue;}
                string reason;long am=C2AllocProfile.Mark();bool ok=Capture(mesh,out reason);C2AllocProfile.Add(C2AllocProfile.CaptureSkin,ref am);
                if(!ok)
                {
                    if(mesh.Refinement!=null)SuspendRefinement(mesh,"unsupported native refinement pose: "+reason);
                    else{mesh.Status="waiting for a valid native pose; retained skin/state: "+reason;}
                    complete=false;continue;
                }
                mesh.CapturedNow=true;count++;EnsureBackend(mesh);
            }
            globalCaptured=complete&&count>0;return globalCaptured;
        }

        internal void CaptureGlobalContacts()
        {if(globalPrepared)globalCollisions=CaptureCollisions(globalWorld);}

        internal bool RegisterGlobalCapture(int slot,int actorId,bool requireDomain)
        {
            bool ready=globalCaptured;
            foreach(Lease mesh in meshes)
            {
                if(!mesh.CapturedNow||mesh.Skin==null||mesh.Original==null)continue;
                IC2SimulatedSourceDomain domain=mesh.Backend as IC2SimulatedSourceDomain;
                // The domain is fixed per backend; its getter returns a fresh copy.
                if(!ReferenceEquals(mesh.SimulatedIdsBackend,mesh.Backend)||mesh.SimulatedIds==null||mesh.SimulatedIds.Length==0)
                {mesh.SimulatedIds=domain==null?null:domain.GetSimulatedSourceVertices();mesh.SimulatedIdsBackend=mesh.Backend;}
                int[] simulatedSourceVertexIds=mesh.SimulatedIds;
                // The renderer was already marked before capture. Leaving it
                // unpublished is an explicit incomplete contact snapshot until
                // its checked bank domain arrives; it never permits BakeMesh.
                if(requireDomain&&(simulatedSourceVertexIds==null||simulatedSourceVertexIds.Length==0))
                {

                    mesh.Status="preparing exact simulated source domain";
                    ready=false;continue;
                }
                if(mesh.OwnedCapture==null)mesh.OwnedCapture=new OwnedCaptureSource(mesh);
                mesh.OwnedCapture.Arm(simulatedSourceVertexIds);
                C2SharedSceneCapture.RegisterOwner(slot,actorId,root,mesh.Skin.GetInstanceID(),mesh.Original.GetInstanceID(),mesh.OwnedCapture);
            }
            return ready;
        }

        // Records the registered frame's identity and copies the arrays only
        // when another actor's contact capture asks for them (same sealed
        // frame, before publication). Any change in between is a failure.
        sealed class OwnedCaptureSource : IC2OwnedCaptureSource
        {
            readonly Lease mesh;
            int[] simulated;int frame,pose;long displayed;bool uploaded;Vector3[] delta;Vector3[] world;
            internal OwnedCaptureSource(Lease owner){mesh=owner;}
            internal void Arm(int[] simulatedIds)
            {simulated=simulatedIds;frame=Time.frameCount;pose=mesh.PoseRevision;displayed=mesh.DisplayedSequence;uploaded=mesh.Uploaded;delta=mesh.DisplayedDelta;world=mesh.World;}
            public bool Build(out float[] native,out int[] triangles,out int[] simulatedIds,out float[] displayWorld,out string reason)
            {
                native=displayWorld=null;triangles=null;simulatedIds=null;reason="";
                if(frame!=Time.frameCount||pose!=mesh.PoseRevision||displayed!=mesh.DisplayedSequence||uploaded!=mesh.Uploaded||
                    !ReferenceEquals(delta,mesh.DisplayedDelta)||!ReferenceEquals(world,mesh.World))
                {reason="owned native capture changed before it was read";return false;}
                int count=mesh.SourceVertices.Length;native=new float[count*3];displayWorld=new float[count*3];
                for(int v=0;v<count;v++)
                {
                    Vector3 point=mesh.World[v],visible=point;
                    if(mesh.Uploaded&&mesh.DisplayedDelta!=null)visible+=Forward(mesh,v,mesh.DisplayedDelta[v]);
                    native[v*3]=point.x;native[v*3+1]=point.y;native[v*3+2]=point.z;
                    displayWorld[v*3]=visible.x;displayWorld[v*3+1]=visible.y;displayWorld[v*3+2]=visible.z;
                }
                triangles=mesh.SourceTriangles;simulatedIds=simulated;return true;
            }
        }

        internal void ConsumeGlobalResults()
        {
            if(!globalPrepared)return;
            for(int m=0;m<meshes.Count;m++)
            {
                Lease mesh=meshes[m];if(!mesh.CapturedNow)continue;
                EnsureBackend(mesh);
                IC2DeformationDiagnostics diagnostics=mesh.Backend as IC2DeformationDiagnostics;
                if(diagnostics!=null)diagnostics.SetDiagnosticMode(diagnosticMode,diagnosticPaused,diagnosticStep);
                Consume(mesh);
            }
        }

        internal long PendingGlobalCohort
        {
            get
            {
                if(!globalPrepared||!globalCaptured)return 0;
                long sequence=0;int count=0;
                foreach(Lease mesh in meshes)
                {
                    if(!mesh.CapturedNow)continue;
                    if(mesh.Pending==null)return 0;
                    if(sequence!=0&&sequence!=mesh.PendingSequence)return 0;
                    sequence=mesh.PendingSequence;count++;
                }
                return count==0?0:sequence;
            }
        }
        internal bool GlobalDisplayExpired
        {
            get
            {
                // Age alone never invalidates a finite owned deformation. Its
                // bind-space delta follows the current animated bone maps.
                return false;
            }
        }
        internal bool GlobalDisplayInvalid {get{return globalInvalid;}}

        // Settled: every captured mesh has a new result that differs from what it already
        // shows by less than SettleTolerance (bind space) on every movable row, over the same
        // baseline and blend. Display = original + bind-space delta and its normals depend only
        // on those, so uploading it would change nothing visible. Error never accumulates: the
        // comparison is always against the displayed delta.
        internal static float SettleTolerance=1e-4f; // 0.1 mm: below a pixel in close-ups; never accumulates
        internal static bool SettleSkip=true, SettleMeasure;
        internal static long SettledSkips;
        // Diagnostics: per checked frame, the largest bind-space row change (metres), and a histogram.
        internal static float LastSettleChange; internal static readonly long[] SettleHistogram=new long[8]; static readonly float[] SettleEdges={2e-5f,5e-5f,1e-4f,2e-4f,5e-4f,1e-3f,5e-3f}; // <2e-5,<5e-5,<1e-4,<2e-4,<5e-4,<1e-3,<5e-3,more
        internal bool GlobalSettled
        {
            get
            {
                if(!SettleSkip||!globalPrepared||!globalCaptured)return false;
                int count=0;
                foreach(Lease mesh in meshes)
                {
                    if(!mesh.CapturedNow)continue;
                    Vector3[] pending=mesh.Pending,shown=mesh.DisplayedDelta;
                    if(pending==null||shown==null||!mesh.Uploaded||mesh.Dirty||mesh.BaselineDirty||
                        mesh.NormalBlendRevision!=mesh.BlendRevision||!ReferenceEquals(mesh.Vertices,mesh.SettleVertices)||
                        !ReferenceEquals(mesh.OriginalVertices,mesh.SettleBase)||pending.Length!=shown.Length)return false;
                    int[] rows=SparseFor(mesh,pending.Length);if(rows==null)return false;
                    float tol=SettleTolerance,most=0f;
                    for(int q=0;q<rows.Length;q++)
                    {
                        int v=rows[q];Vector3 a=pending[v],b=shown[v];
                        float dx=Math.Abs(a.x-b.x),dy=Math.Abs(a.y-b.y),dz=Math.Abs(a.z-b.z);
                        if(dx>most)most=dx;if(dy>most)most=dy;if(dz>most)most=dz;
                        if(!(most<=tol)&&!SettleMeasure)break;
                    }
                    LastSettleChange=most;
                    {float[] edges=SettleEdges;int bin=edges.Length;for(int k=0;k<edges.Length;k++)if(most<edges[k]){bin=k;break;}SettleHistogram[bin]++;}
                    if(!(most<=tol))return false;
                    count++;
                }
                return count>0;
            }
        }
        // The cohort is accepted as already displayed: its results are consumed, nothing uploads.
        internal void AcceptSettled()
        {
            foreach(Lease mesh in meshes)
            {
                if(!mesh.CapturedNow||mesh.Pending==null)continue;
                mesh.DisplayedSequence=mesh.PendingSequence;mesh.LastPublishedAt=Time.realtimeSinceStartup;
                mesh.Pending=null;mesh.PendingHasDelta=false;totalPublished++;
                mesh.Status="settled; display "+mesh.DisplayedSequence+" kept (no upload)";
            }
            SettledSkips++;
        }
        // Prepared, but this character has no supported breast body (a male, say): it takes no
        // part in the shared frame and must not hold the other characters' capture or display.
        internal bool GlobalEmpty {get{return globalPrepared&&meshes.Count==0;}}

        // Breast skin for the other soft-body characters this frame: the animated (native) world
        // positions of this character's simulated breast rows and their triangles. The positions
        // are a fresh array (the other solvers read it on their own threads).
        float[] peerVertices;int[] peerTriangles;
        internal bool PeerSurface(out float[] vertices,out int[] triangles)
        {
            vertices=null;triangles=null;
            if(!globalPrepared||!globalCaptured)return false;
            foreach(Lease mesh in meshes)
            {
                if(!mesh.Body||!mesh.CapturedNow||mesh.SimulatedIds==null||mesh.SourceTriangles==null||mesh.World==null)continue;
                int sourceCount=mesh.SourceVertices!=null?mesh.SourceVertices.Length:0;
                if(sourceCount<3||mesh.World.Length<sourceCount)continue;
                if(!ReferenceEquals(mesh.PeerIdsKey,mesh.SimulatedIds)||!ReferenceEquals(mesh.PeerTrisKey,mesh.SourceTriangles))
                {
                    bool[] simulated=new bool[sourceCount];
                    foreach(int id in mesh.SimulatedIds)if(id>=0&&id<sourceCount)simulated[id]=true;
                    int[] compact=new int[sourceCount];for(int v=0;v<sourceCount;v++)compact[v]=-1;
                    List<int> rows=new List<int>(),tris=new List<int>();int[] src=mesh.SourceTriangles;
                    for(int t=0;t+2<src.Length;t+=3)
                    {
                        int a=src[t],b=src[t+1],c=src[t+2];
                        if(a<0||b<0||c<0||a>=sourceCount||b>=sourceCount||c>=sourceCount)continue;
                        if(!simulated[a]||!simulated[b]||!simulated[c])continue;
                        foreach(int v in new[]{a,b,c}){if(compact[v]<0){compact[v]=rows.Count;rows.Add(v);}tris.Add(compact[v]);}
                    }
                    mesh.PeerRows=rows.ToArray();mesh.PeerTriangles=tris.ToArray();
                    mesh.PeerIdsKey=mesh.SimulatedIds;mesh.PeerTrisKey=mesh.SourceTriangles;
                    FindPeerNipples(mesh,compact);
                }
                if(mesh.PeerTriangles.Length<3)continue;
                // As displayed: the native pose plus the shown deformation.
                int[] use=mesh.PeerRows;float[] packed=new float[use.Length*3];
                bool shown=mesh.Uploaded&&mesh.DisplayedDelta!=null&&mesh.DisplayedDelta.Length>=sourceCount;
                for(int q=0;q<use.Length;q++)
                {
                    int row=use[q];Vector3 p=mesh.World[row];
                    if(shown)p+=Forward(mesh,row,mesh.DisplayedDelta[row]);
                    packed[q*3]=p.x;packed[q*3+1]=p.y;packed[q*3+2]=p.z;
                }
                FlattenPeerNipples(mesh,packed);
                for(int i=0;i<packed.Length;i++)if(float.IsNaN(packed[i])||float.IsInfinity(packed[i]))return false;
                vertices=packed;triangles=mesh.PeerTriangles;return true;
            }
            return false;
        }
        // A nipple is a spike in the skin the other character presses on: skin pressing near it
        // gets pushed every which way and the nipples stab past each other. The other character
        // sees each nipple flattened to the middle of its base ring (a flat disc); her own
        // nipple still meets the other breast as skin and is squashed by it.
        internal static bool PeerFlatNipples=true;
        static void FindPeerNipples(Lease mesh,int[] compact)
        {
            mesh.PeerNipples=null;mesh.PeerNippleRings=null;
            if(!PeerFlatNipples||mesh.Original==null||mesh.Skin==null)return;
            BoneWeight[] weights;Transform[] bones;
            try{weights=mesh.Original.boneWeights;bones=mesh.Skin.bones;}catch(Exception){return;}
            int count=compact.Length;if(weights==null||weights.Length<count||bones==null)return;
            // Nipple bones (areola cf_s_bnip01 stays skin): 0 none, 1 left, 2 right.
            int[] side=new int[bones.Length];
            for(int b=0;b<bones.Length;b++)
            {
                string n=bones[b]!=null?bones[b].name:"";
                bool nipple=n.StartsWith("cf_j_bnip02")||n.StartsWith("cf_s_bnip02")||n.StartsWith("cf_s_bnip025")||n.StartsWith("cf_s_bnip03")||n.StartsWith("cf_d_bnip02");
                if(nipple)side[b]=n.EndsWith("_L")?1:n.EndsWith("_R")?2:0;
            }
            int[] rowSide=new int[mesh.PeerRows.Length];
            for(int q=0;q<mesh.PeerRows.Length;q++)
            {
                BoneWeight w=weights[mesh.PeerRows[q]];float l=0,r=0;
                AddNipple(side,w.boneIndex0,w.weight0,ref l,ref r);AddNipple(side,w.boneIndex1,w.weight1,ref l,ref r);
                AddNipple(side,w.boneIndex2,w.weight2,ref l,ref r);AddNipple(side,w.boneIndex3,w.weight3,ref l,ref r);
                rowSide[q]=l>=.5f?1:r>=.5f?2:0;
            }
            List<int[]> nipples=new List<int[]>(),rings=new List<int[]>();
            for(int s=1;s<=2;s++)
            {
                List<int> nip=new List<int>();HashSet<int> ring=new HashSet<int>();
                for(int q=0;q<rowSide.Length;q++)if(rowSide[q]==s)nip.Add(q);
                if(nip.Count==0)continue;
                int[] t=mesh.PeerTriangles;
                for(int k=0;k+2<t.Length;k+=3)
                {
                    bool has=rowSide[t[k]]==s||rowSide[t[k+1]]==s||rowSide[t[k+2]]==s;if(!has)continue;
                    for(int c=0;c<3;c++)if(rowSide[t[k+c]]!=s)ring.Add(t[k+c]);
                }
                if(ring.Count<3)continue;
                nipples.Add(nip.ToArray());int[] rr=new int[ring.Count];ring.CopyTo(rr);rings.Add(rr);
            }
            if(nipples.Count>0){mesh.PeerNipples=nipples.ToArray();mesh.PeerNippleRings=rings.ToArray();}
        }
        static void AddNipple(int[] side,int bone,float weight,ref float l,ref float r)
        {if(weight<=0||bone<0||bone>=side.Length)return;if(side[bone]==1)l+=weight;else if(side[bone]==2)r+=weight;}
        static void FlattenPeerNipples(Lease mesh,float[] packed)
        {
            if(!PeerFlatNipples||mesh.PeerNipples==null)return;
            for(int k=0;k<mesh.PeerNipples.Length;k++)
            {
                int[] ring=mesh.PeerNippleRings[k];float cx=0,cy=0,cz=0;
                for(int i=0;i<ring.Length;i++){cx+=packed[ring[i]*3];cy+=packed[ring[i]*3+1];cz+=packed[ring[i]*3+2];}
                cx/=ring.Length;cy/=ring.Length;cz/=ring.Length;
                foreach(int q in mesh.PeerNipples[k]){packed[q*3]=cx;packed[q*3+1]=cy;packed[q*3+2]=cz;}
            }
        }
        // The other characters' breast skin for this frame's submission (null: none).
        internal void SetPeerSurfaces(List<float[]> vertices,List<int[]> triangles)
        {
            peerVertices=null;peerTriangles=null;
            if(vertices==null||vertices.Count==0)return;
            if(vertices.Count==1){peerVertices=vertices[0];peerTriangles=triangles[0];return;}
            int nv=0,nt=0;for(int i=0;i<vertices.Count;i++){nv+=vertices[i].Length;nt+=triangles[i].Length;}
            float[] pv=new float[nv];int[] pt=new int[nt];int ov=0,ot=0;
            for(int i=0;i<vertices.Count;i++)
            {
                Array.Copy(vertices[i],0,pv,ov,vertices[i].Length);
                int[] t=triangles[i];int baseRow=ov/3;for(int k=0;k<t.Length;k++)pt[ot+k]=t[k]+baseRow;
                ov+=vertices[i].Length;ot+=t.Length;
            }
            peerVertices=pv;peerTriangles=pt;
        }

        // The returned token owns only staged CPU arrays. No Unity setter runs.
        // sequence=0 refreshes native blends/refinement around retained deltas.
        internal object PrepareGlobalPublication(long sequence)
        {
            if(!globalPrepared||!globalCaptured)return null;
            PreparedDisplay prepared=new PreparedDisplay();int vertices=0;
            long started=Stopwatch.GetTimestamp();
            try
            {
                foreach(Lease mesh in meshes)
                {
                    if(!mesh.CapturedNow)continue;
                    bool result=sequence>0;
                    if(result&&(mesh.Pending==null||mesh.PendingSequence!=sequence))return null;
                    if(!result&&!mesh.BaselineDirty&&(!mesh.Uploaded||mesh.NormalBlendRevision==mesh.BlendRevision))continue;
                    if(prepared.Meshes.Count>=MaxPublishMeshes||vertices+mesh.Vertices.Length>MaxPublishVertices)
                    {mesh.Status="complete cohort exceeds publication capacity";return null;}
                    Vector3[] delta=result?mesh.Pending:mesh.DisplayedDelta??new Vector3[mesh.OriginalVertices.Length];
                    PreparedMesh item=new PreparedMesh {Mesh=mesh,Delta=delta,NewResult=result,Vertices=StageDisplayVertices(mesh,delta.Length),
                        PreviousVertices=mesh.Vertices,PreviousNormals=mesh.UploadedNormals,PreviousDelta=mesh.DisplayedDelta,
                        PreviousUploaded=mesh.Uploaded,PreviousDirty=mesh.Dirty,PreviousBaselineDirty=mesh.BaselineDirty,
                        PreviousNormalRevision=mesh.NormalBlendRevision,PreviousSequence=mesh.DisplayedSequence,
                        PreviousPublishedAt=mesh.LastPublishedAt,PreviousStatus=mesh.Status,PreviousLocalBounds=mesh.Skin.localBounds,
                        PreviousWrittenBounds=mesh.WrittenBounds,PreviousBoundsLease=mesh.BoundsLease,PreviousBoundsAbandoned=mesh.BoundsAbandoned,
                        PreviousBoundsFrame=mesh.BoundsFrame,PreviousBoundsPose=mesh.BoundsPoseRevision,
                        PreviousBoundsDelta=mesh.BoundsDelta,PreviousBoundsBasis=mesh.BoundsBasis};
                    int[] rows=SparseFor(mesh,delta.Length);
                    if(rows!=null&&!mesh.SyncedVertexStages.Contains(item.Vertices))
                    {Array.Copy(mesh.OriginalVertices,item.Vertices,item.Vertices.Length);mesh.SyncedVertexStages.Add(item.Vertices);}
                    if(rows==null)mesh.SyncedVertexStages.Remove(item.Vertices);
                    int rowCount=rows!=null?rows.Length:delta.Length;
                    for(int q=0;q<rowCount;q++)
                    {
                        int v=rows!=null?rows[q]:q;
                        if(Exact(delta[v],Vector3.zero))
                        {
                            // Zero bind motion is zero world motion: no map needed.
                            item.Vertices[v]=mesh.OriginalVertices[v]+delta[v];
                            if(!Finite(item.Vertices[v])){mesh.Pending=null;mesh.PendingHasDelta=false;Reject(mesh,"rejected current-pose cohort displacement at vertex "+v);return null;}
                            continue;
                        }
                        Vector3 world=Forward(mesh,v,delta[v]);item.Vertices[v]=mesh.OriginalVertices[v]+delta[v];
                        if(!Finite(world)||world.sqrMagnitude>MaximumWorldDelta*MaximumWorldDelta||!Finite(item.Vertices[v]))
                        {mesh.Pending=null;mesh.PendingHasDelta=false;Reject(mesh,"rejected current-pose cohort displacement at vertex "+v);return null;}
                        if(!Exact(delta[v],Vector3.zero))item.Any=true;
                    }
                    if(rows==null)mesh.SyncedVertexStages.Add(item.Vertices);
                    if(!BuildNormals(mesh,delta,item.Any,out item.Normals))
                    {mesh.Pending=null;mesh.PendingHasDelta=false;Reject(mesh,"unsupported matching cohort normal reconstruction");return null;}
                    prepared.Meshes.Add(item);vertices+=mesh.Vertices.Length;
                }
                return prepared;
            }
            finally{publishTiming.Add(started);}
        }

        internal void CommitGlobalPublication(object token)
        {
            PreparedDisplay prepared=token as PreparedDisplay;if(prepared==null)throw new ArgumentException("Missing prepared cohort display");
            foreach(PreparedMesh item in prepared.Meshes)
            {
                Lease mesh=item.Mesh;
                if(!Active(mesh))throw new InvalidOperationException("Native mesh ownership changed during cohort publication");
                item.Touched=true;mesh.Dirty=true;
                UploadMeshBuffers(mesh,item.Vertices,item.Normals);
                mesh.Vertices=item.Vertices;mesh.UploadedNormals=item.Normals;mesh.Uploaded=item.Any;
                mesh.SettleVertices=item.Vertices;mesh.SettleBase=mesh.OriginalVertices;
                mesh.DisplayedDelta=item.Any?item.Delta:null;mesh.NormalBlendRevision=mesh.BlendRevision;
                mesh.BaselineDirty=false;mesh.Dirty=false;UpdateBounds(mesh,item.Delta);
                if(item.NewResult)
                {
                    mesh.DisplayedSequence=mesh.PendingSequence;mesh.LastPublishedAt=Time.realtimeSinceStartup;
                    mesh.Status="display cohort "+mesh.DisplayedSequence+"; solver "+mesh.SolverMilliseconds.ToString("F2")+" ms";
                }
            }
            prepared.Committed=true;
        }

        // Called only after ALL actor commits succeeded. Pending buffers and
        // counters remain intact until the complete transaction can be accepted.
        internal void AcceptGlobalPublication(object token)
        {
            PreparedDisplay prepared=token as PreparedDisplay;if(prepared==null||!prepared.Committed||prepared.Finalized)return;
            foreach(PreparedMesh item in prepared.Meshes)
            {
                published++;
                if(item.NewResult){item.Mesh.Pending=null;item.Mesh.PendingHasDelta=false;totalPublished++;}
            }
            prepared.Finalized=true;
        }
        internal void RollbackGlobalPublication(object token)
        {
            PreparedDisplay prepared=token as PreparedDisplay;if(prepared==null||prepared.Finalized)return;
            foreach(PreparedMesh item in prepared.Meshes)
            {
                if(!item.Touched)continue;Lease mesh=item.Mesh;
                if(mesh.Skin!=null&&mesh.Clone!=null&&mesh.Skin.sharedMesh==mesh.Clone)
                {
                    UploadMeshBuffers(mesh,item.PreviousVertices,item.PreviousNormals);
                    mesh.Skin.localBounds=item.PreviousLocalBounds;
                }
                mesh.Vertices=item.PreviousVertices;mesh.UploadedNormals=item.PreviousNormals;mesh.DisplayedDelta=item.PreviousDelta;
                mesh.Uploaded=item.PreviousUploaded;mesh.Dirty=item.PreviousDirty;mesh.BaselineDirty=item.PreviousBaselineDirty;
                mesh.NormalBlendRevision=item.PreviousNormalRevision;mesh.DisplayedSequence=item.PreviousSequence;
                mesh.LastPublishedAt=item.PreviousPublishedAt;mesh.Status=item.PreviousStatus;
                mesh.WrittenBounds=item.PreviousWrittenBounds;mesh.BoundsLease=item.PreviousBoundsLease;mesh.BoundsAbandoned=item.PreviousBoundsAbandoned;
                mesh.BoundsFrame=item.PreviousBoundsFrame;mesh.BoundsPoseRevision=item.PreviousBoundsPose;
                mesh.BoundsDelta=item.PreviousBoundsDelta;mesh.BoundsBasis=item.PreviousBoundsBasis;
            }
            prepared.Committed=false;
        }
        internal void RestoreGlobalDisplay(string reason)
        {foreach(Lease mesh in meshes){Restore(mesh);mesh.Status=reason;}}

        internal void HoldGlobalDisplay(string reason)
        {foreach(Lease mesh in meshes)mesh.Status=reason;note=reason;}

        internal void SubmitGlobalFrame()
        {
            if(!globalPrepared||!globalCaptured)return;
            foreach(Lease mesh in meshes)
            {
                if(!mesh.CapturedNow)continue;
                if(mesh.Uploaded&&mesh.DisplayedDelta!=null)UpdateBounds(mesh,mesh.DisplayedDelta);
                Submit(mesh,globalDt,globalSoftness,globalCompression,globalCollisions);
            }
        }
        internal void FinishGlobalFrame()
        {
            if(!globalPrepared)return;
            try
            {
                long started=Stopwatch.GetTimestamp();
                try{if(globalCaptured)ApplySurfaceFollowers();else RestoreSurfaceFollowers();}finally{followerTiming.Add(started);}
                UpdateDiagnosticOverlay();
                note=factory==null?"unsupported: no qualified backend connected":collisionStatus+"; shared scene cohort "+globalCohort;
            }
            finally
            {
                long elapsed=Stopwatch.GetTimestamp()-globalStarted;applyTiming.Calls++;applyTiming.Ticks+=elapsed;
                lastMilliseconds=(float)TicksToMilliseconds(elapsed);globalPrepared=false;
            }
        }
    }
}
