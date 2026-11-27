using System;
using System.Collections.Generic;
using System.Threading;

namespace StudioSoftBody
{
    // Unity's main thread owns this coordinator. Only the aggregate immutable
    // numeric frame crosses the existing worker boundary. The two adapters do
    // not own independent clocks, pending slots, solver states or processes.
    internal sealed class C2JointNativeGroup : IDisposable
    {
        static long nextInstance=-1000000;
        readonly string[] keys;
        readonly C2DeformationDefinition[] sources=new C2DeformationDefinition[2];
        readonly C2DeformationInput[] inputs=new C2DeformationInput[2];
        readonly C2DeformationOutput[] outputs=new C2DeformationOutput[2];
        readonly Slot[] slots=new Slot[2];
        readonly Dictionary<string,int> colliderIds=new Dictionary<string,int>(StringComparer.Ordinal);
        readonly Func<C2DeformationDefinition,C2JointLayout,IC2DeformationBackend> createBackend;
        C2DeformationDefinition merged;
        IC2DeformationBackend backend;
        long cohort,lastSubmitted;
        double time;
        bool collecting,inFlight,disposed;
        int nextCollider=-2000000;
        string error="";

        internal C2JointNativeGroup(string[] actorKeys)
            : this(actorKeys,C2NativeRuntime.CreateJointBackend) { }
        internal C2JointNativeGroup(string[] actorKeys,
            Func<C2DeformationDefinition,C2JointLayout,IC2DeformationBackend> factory)
        {
            if(actorKeys==null||actorKeys.Length!=2||factory==null)throw new ArgumentException("Two actors and a backend are required.");
            keys=(string[])actorKeys.Clone();createBackend=factory;
            for(int i=0;i<2;i++)slots[i]=new Slot(this,i);
        }
        internal IC2DeformationFactory FactoryFor(int slot){CheckSlot(slot);return slots[slot];}
        internal bool CanSubmit {get{return !disposed&&backend!=null&&!collecting&&!inFlight;}}
        internal bool HasInFlight {get{return inFlight;}}
        internal string LastError
        {
            get
            {
                C2QueuedNativeBackend native=backend as C2QueuedNativeBackend;
                return native!=null&&!String.IsNullOrEmpty(native.FailureReason)?"Shared model unavailable: "+native.FailureReason:error;
            }
        }
        static void CheckSlot(int slot){if(slot<0||slot>=2)throw new ArgumentOutOfRangeException("slot");}
        IC2DeformationBackend Attach(int slot,C2DeformationDefinition source)
        {
            if(disposed)throw new ObjectDisposedException("C2JointNativeGroup");
            if(source==null||!source.Body||source.RenderLayout!=null)throw new ArgumentException("Joint mode requires an original body source.");
            if(!ReferenceEquals(sources[slot],source))
            {
                StopBackend();sources[slot]=source;slots[slot].Detached=false;
                if(sources[0]!=null&&sources[1]!=null)
                {
                    C2JointLayout layout=new C2JointLayout(keys,sources);
                    merged=MergeDefinitions(sources);
                    // Construction starts asynchronous bank validation before
                    // the first input: the contact broker needs its exact IDs.
                    backend=createBackend(merged,layout);
                }
            }
            return slots[slot];
        }
        internal static C2DeformationDefinition MergeDefinitions(C2DeformationDefinition[] defs)
        {
            if(defs==null||defs.Length!=2||defs[0]==null||defs[1]==null)throw new ArgumentException("Two definitions required.");
            int vertices=0,indices=0,bones=0,weights=0,regions=0;
            foreach(C2DeformationDefinition def in defs)
            {
                if(!def.Body||def.RenderLayout!=null||def.BindVertices==null||def.BindVertices.Length%3!=0||def.Triangles==null||
                    def.BoneIndices==null||def.BoneWeights==null||def.Regions==null)throw new ArgumentException("Incomplete original body definition.");
                vertices=checked(vertices+def.BindVertices.Length);indices=checked(indices+def.Triangles.Length);
                bones=checked(bones+def.BoneIndices.Length);weights=checked(weights+def.BoneWeights.Length);regions=checked(regions+def.Regions.Length);
            }
            float[] bind=new float[vertices],weight=new float[weights];
            int[] triangles=new int[indices],bone=new int[bones],region=new int[regions];
            int v=0,t=0,b=0,w=0,r=0,boneBase=0;
            foreach(C2DeformationDefinition def in defs)
            {
                Array.Copy(def.BindVertices,0,bind,v,def.BindVertices.Length);
                for(int i=0;i<def.Triangles.Length;i++)triangles[t+i]=checked(def.Triangles[i]+v/3);
                int maximum=-1;
                for(int i=0;i<def.BoneIndices.Length;i++)
                {int id=def.BoneIndices[i];bone[b+i]=id<0?id:checked(id+boneBase);maximum=Math.Max(maximum,id);}
                boneBase=checked(boneBase+maximum+1);
                Array.Copy(def.BoneWeights,0,weight,w,def.BoneWeights.Length);Array.Copy(def.Regions,0,region,r,def.Regions.Length);
                v+=def.BindVertices.Length;t+=def.Triangles.Length;b+=def.BoneIndices.Length;w+=def.BoneWeights.Length;r+=def.Regions.Length;
            }
            return new C2DeformationDefinition(Interlocked.Decrement(ref nextInstance),1,true,"Joint original body domains",bind,triangles,bone,weight,region);
        }
        internal int[] GetSimulatedSourceVertexIds(int slot)
        {
            CheckSlot(slot);IC2SimulatedSourceDomain domain=backend as IC2SimulatedSourceDomain;
            if(disposed||slots[slot].Detached||domain==null||merged==null)return new int[0];
            int[] all=domain.GetSimulatedSourceVertices();int start=slot==0?0:sources[0].BindVertices.Length/3,end=start+sources[slot].BindVertices.Length/3;
            List<int> local=new List<int>();foreach(int id in all)if(id>=start&&id<end)local.Add(id-start);
            return local.ToArray();
        }
        internal void BeginCohort(long sequence,double seconds)
        {
            if(!CanSubmit||sequence<=lastSubmitted||Double.IsNaN(seconds)||Double.IsInfinity(seconds))throw new InvalidOperationException("Shared cohort is not ready or monotonic.");
            cohort=sequence;time=seconds;inputs[0]=inputs[1]=null;collecting=true;
        }
        void Submit(int slot,C2DeformationInput frame)
        {
            if(!collecting||frame==null||frame.Instance!=sources[slot].Instance||frame.Generation!=sources[slot].Generation||
                frame.Sequence!=cohort||frame.Time!=time||inputs[slot]!=null||frame.NativeWorldPositions==null||
                frame.NativeWorldPositions.Length!=sources[slot].BindVertices.Length)
                throw new InvalidOperationException("Both complete sources must belong to the same shared cohort.");
            inputs[slot]=frame;
        }
        internal void EndCohort()
        {
            if(!collecting)throw new InvalidOperationException("No shared capture is open.");
            collecting=false;
            if(inputs[0]==null||inputs[1]==null)throw new InvalidOperationException("Incomplete two-character capture.");
            if(!SameMaterial(inputs[0].Material,inputs[1].Material))throw new InvalidOperationException("Joint mode requires one shared material profile.");
            float[] world=new float[merged.BindVertices.Length];
            Array.Copy(inputs[0].NativeWorldPositions,world,inputs[0].NativeWorldPositions.Length);
            Array.Copy(inputs[1].NativeWorldPositions,0,world,inputs[0].NativeWorldPositions.Length,inputs[1].NativeWorldPositions.Length);
            C2NativeCollisionSnapshot collisions=MergeCollisions(inputs[0].CollisionSnapshot,inputs[1].CollisionSnapshot);
            backend.Submit(new C2DeformationInput(merged.Instance,merged.Generation,cohort,time,Math.Min(inputs[0].Dt,inputs[1].Dt),
                inputs[0].PoseRevision,inputs[0].BlendRevision,world,null,inputs[0].Material,collisions));
            lastSubmitted=cohort;inFlight=true;error="";
        }
        void Poll()
        {
            if(backend==null||!inFlight||outputs[0]!=null||outputs[1]!=null)return;
            C2DeformationOutput result=null;
            for(int read=0;read<4;read++)
            {
                if(!backend.TryConsume(out result))return;
                // An old informational completion cannot invalidate the next
                // physical cohort. Future/wrong-domain replies still reject.
                if(result.Instance==merged.Instance&&result.Generation==merged.Generation&&result.SourceSequence<cohort)
                {result=null;continue;}
                break;
            }
            if(result==null)return;
            if(result.Instance!=merged.Instance||result.Generation!=merged.Generation||result.SourceSequence!=cohort)
            {error="Shared worker returned a mismatched cohort";result=new C2DeformationOutput(merged.Instance,merged.Generation,cohort,C2DeformationCoordinates.SubmittedWorldPositions,null,false,error,0);}
            bool valid=result.Supported&&result.Values!=null&&result.Values.Length==merged.BindVertices.Length;
            int offset=0;
            for(int slot=0;slot<2;slot++)
            {
                int length=sources[slot].BindVertices.Length;float[] values=valid?new float[length]:null;
                if(valid)Array.Copy(result.Values,offset,values,0,length);
                outputs[slot]=new C2DeformationOutput(sources[slot].Instance,sources[slot].Generation,cohort,result.Coordinates,values,valid,result.Status,result.SolverMilliseconds);
                offset+=length;
            }
        }
        bool TryConsume(int slot,out C2DeformationOutput frame)
        {
            Poll();frame=outputs[slot];outputs[slot]=null;
            if(frame!=null&&outputs[0]==null&&outputs[1]==null)inFlight=false;
            return frame!=null;
        }
        C2DeformationDebugFrame Debug(int slot)
        {
            IC2DeformationDiagnostics diagnostic=backend as IC2DeformationDiagnostics;
            C2DeformationDebugFrame all=diagnostic==null?null:diagnostic.DebugFrame;
            if(all==null||all.WorldNodes==null||all.WorldNodes.Length!=C2JointLayout.OriginalBankNodes*6)return null;
            int start=slot*C2JointLayout.OriginalBankNodes,end=start+C2JointLayout.OriginalBankNodes;
            float[] nodes=new float[C2JointLayout.OriginalBankNodes*3];Array.Copy(all.WorldNodes,start*3,nodes,0,nodes.Length);
            List<int> triangles=new List<int>(),pins=new List<int>();
            for(int i=0;i+2<all.Triangles.Length;i+=3)
                if(all.Triangles[i]>=start&&all.Triangles[i]<end&&all.Triangles[i+1]>=start&&all.Triangles[i+1]<end&&all.Triangles[i+2]>=start&&all.Triangles[i+2]<end)
                {triangles.Add(all.Triangles[i]-start);triangles.Add(all.Triangles[i+1]-start);triangles.Add(all.Triangles[i+2]-start);}
            foreach(int id in all.Pins)if(id>=start&&id<end)pins.Add(id-start);
            return new C2DeformationDebugFrame(nodes,triangles.ToArray(),pins.ToArray(),inputs[slot]==null?null:inputs[slot].CollisionSnapshot,
                all.Status,all.Simulated,all.SimulationSeconds,all.LagSeconds,all.Sequence);
        }
        void SetDiagnostic(bool enabled,bool paused,int step)
        {
            if(backend==null)return;
            // Inspection changes neither the worker's physical epoch nor its
            // outstanding cohort. Let the same transaction finish normally.
            IC2DeformationDiagnostics diagnostic=backend as IC2DeformationDiagnostics;
            if(diagnostic!=null)diagnostic.SetDiagnosticMode(enabled,paused,step);
        }
        void ClearPending(){collecting=inFlight=false;inputs[0]=inputs[1]=null;outputs[0]=outputs[1]=null;}
        void Reset(){ClearPending();if(backend!=null)backend.Reset();}
        void StopBackend(){ClearPending();if(backend!=null)backend.Dispose();backend=null;merged=null;}
        public void Dispose(){if(disposed)return;disposed=true;StopBackend();}

        static bool SameMaterial(C2DeformationMaterialRequest a,C2DeformationMaterialRequest b)
        {
            return a!=null&&b!=null&&a.Enabled==b.Enabled&&a.SoftStrength==b.SoftStrength&&a.FirmStrength==b.FirmStrength&&
                a.CageSoftness==b.CageSoftness&&a.Retention==b.Retention&&a.Damping==b.Damping&&a.Softness==b.Softness&&
                a.MaxCompression==b.MaxCompression&&Equal(a.RegionStrength,b.RegionStrength);
        }
        static bool Equal<T>(T[] a,T[] b)
        {if(ReferenceEquals(a,b))return true;if(a==null||b==null||a.Length!=b.Length)return false;for(int i=0;i<a.Length;i++)if(!EqualityComparer<T>.Default.Equals(a[i],b[i]))return false;return true;}
        static bool SameGeometry(C2NativeCollisionGeometry a,C2NativeCollisionGeometry b)
        {
            return ReferenceEquals(a,b)||(a.MeshId==b.MeshId&&a.OwnerActorId==b.OwnerActorId&&a.SourcePath==b.SourcePath&&a.Kind==b.Kind&&
                a.DeformingMesh==b.DeformingMesh&&a.RigidRadius==b.RigidRadius&&a.RigidHeight==b.RigidHeight&&
                Equal(a.RigidVertices,b.RigidVertices)&&Equal(a.RigidTriangles,b.RigidTriangles)&&Equal(a.ShapeAffine,b.ShapeAffine)&&
                Equal(a.PrimitiveParameters,b.PrimitiveParameters)&&Equal(a.RigidCenter,b.RigidCenter)&&Equal(a.RigidCapsuleAxis,b.RigidCapsuleAxis));
        }
        static bool SameShape(C2NativeCollisionFrame a,C2NativeCollisionFrame b)
        {return SameGeometry(a.Geometry,b.Geometry)&&a.ContactOffset==b.ContactOffset&&Equal(a.RigidPose,b.RigidPose)&&Equal(a.LocalToWorld,b.LocalToWorld)&&Equal(a.DeformingVertices,b.DeformingVertices);}
        static C2NativeCollisionFrame WithMask(C2NativeCollisionFrame f,int mask)
        {return new C2NativeCollisionFrame(f.Geometry,f.LocalToWorld,f.RigidPose,f.ContactOffset,f.RawShapeAffine,f.MaximumWorldShapeError,f.RawPrimitiveParameters,f.DeformingVertices,mask);}
        internal C2NativeCollisionSnapshot MergeCollisions(C2NativeCollisionSnapshot a,C2NativeCollisionSnapshot b)
        {
            if(a==null||b==null)return null;
            List<C2NativeCollisionFrame> shapes=new List<C2NativeCollisionFrame>();
            Dictionary<string,List<int>> candidates=new Dictionary<string,List<int>>(StringComparer.Ordinal);
            int approximations=0,unsupported=0;
            for(int slot=0;slot<2;slot++)foreach(C2NativeCollisionFrame frame in (slot==0?a:b).Colliders)
            {
                C2NativeCollisionGeometry g=frame.Geometry;
                // Admission remains receiver-specific, including own-hand
                // proxies; never broaden a single receiver to both actors.
                if(g.OwnerSlot==slot)continue;
                string key=g.OwnerActorId+"|"+g.MeshId+"|"+g.Kind+"|"+g.SourcePath;
                List<int> ids;if(!candidates.TryGetValue(key,out ids)){ids=new List<int>();candidates.Add(key,ids);}
                int match=-1;foreach(int id in ids)if(SameShape(shapes[id],frame)){match=id;break;}
                if(match>=0){shapes[match]=WithMask(shapes[match],shapes[match].ActorMask|(1<<slot));continue;}
                if(shapes.Count>=256)throw new InvalidOperationException("Shared collision inventory exceeds 256 admitted shapes.");
                // Stable union IDs avoid local-query proxy ID aliases.
                string identity=key+"|"+ids.Count;int collider;
                if(!colliderIds.TryGetValue(identity,out collider)){collider=nextCollider--;colliderIds.Add(identity,collider);}
                if(colliderIds.Count>4096)throw new InvalidOperationException("Shared geometry identity budget exceeded; refresh terrain.");
                C2NativeCollisionGeometry copy=new C2NativeCollisionGeometry(collider,g.MeshId,g.Generation,g.EnvironmentGeometryRevision,g.Kind,g.Provenance,g.SourcePath,
                    g.Approximation,g.ProvenanceNameClassified,g.ConvexSource,g.Mirrored,g.NonUniformScale,g.Sheared,g.UnsupportedReason,g.LocalVertices,g.SourceTriangles,
                    g.ShapeAffine,g.PrimitiveParameters,g.RigidVertices,g.RigidTriangles,g.RigidCenter,g.RigidCapsuleAxis,g.RigidRadius,g.RigidHeight,g.DeformingMesh,g.OwnerActorId,g.OwnerSlot);
                C2NativeCollisionFrame added=new C2NativeCollisionFrame(copy,frame.LocalToWorld,frame.RigidPose,frame.ContactOffset,frame.RawShapeAffine,frame.MaximumWorldShapeError,
                    frame.RawPrimitiveParameters,frame.DeformingVertices,1<<slot);
                ids.Add(shapes.Count);shapes.Add(added);if(g.Approximation)approximations++;if(!g.RigidDefinitionSupported)unsupported++;
            }
            string[] exclusions=new string[a.Exclusions.Length+b.Exclusions.Length];Array.Copy(a.Exclusions,exclusions,a.Exclusions.Length);Array.Copy(b.Exclusions,0,exclusions,a.Exclusions.Length,b.Exclusions.Length);
            return new C2NativeCollisionSnapshot(shapes.ToArray(),exclusions,Math.Max(a.Generation,b.Generation),Math.Max(a.UnityFrame,b.UnityFrame),
                Math.Max(a.EnvironmentGeometryRevision,b.EnvironmentGeometryRevision),Math.Max(a.InventoryVersion,b.InventoryVersion),shapes.Count,
                approximations,unsupported,a.ChangedDefinitions+b.ChangedDefinitions,a.QueryComplete&&b.QueryComplete,a.RawCandidatesComplete&&b.RawCandidatesComplete,
                a.RigidDefinitionsComplete&&b.RigidDefinitionsComplete,a.InventoryBuilding||b.InventoryBuilding,a.QueryScopeClosed&&b.QueryScopeClosed,
                "Two receiver-local queries", "Shared current native character surfaces", "Actor masks retain per-receiver admission", "Shared collision capture");
        }
        sealed class Slot : IC2DeformationFactory,IC2DeformationBackend,IC2DeformationDiagnostics,IC2SimulatedSourceDomain
        {
            readonly C2JointNativeGroup owner;readonly int index;internal bool Detached;
            internal Slot(C2JointNativeGroup group,int slot){owner=group;index=slot;}
            public IC2DeformationBackend Create(C2DeformationDefinition source){return owner.Attach(index,source);}
            public void Submit(C2DeformationInput frame){if(!Detached)owner.Submit(index,frame);}
            public bool TryConsume(out C2DeformationOutput frame){if(Detached){frame=null;return false;}return owner.TryConsume(index,out frame);}
            public void Reset(){if(!Detached)owner.Reset();}
            public void Dispose(){Detached=true;}
            public int[] GetSimulatedSourceVertices(){return owner.GetSimulatedSourceVertexIds(index);}
            public void SetDiagnosticMode(bool enabled,bool paused,int request){if(!Detached)owner.SetDiagnostic(enabled,paused,request);}
            public C2DeformationDebugFrame DebugFrame{get{return Detached?null:owner.Debug(index);}}
        }
    }
}
