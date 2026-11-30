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
        bool globalPrepared,globalCaptured,globalInvalid;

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
                    for(int v=0;v<delta.Length;v++)
                    {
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
