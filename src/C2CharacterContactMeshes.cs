using System;
using System.Collections.Generic;
using System.Diagnostics;
using Studio;
using UnityEngine;

namespace StudioSoftBody
{
    // Immutable numeric copy of one entire admitted character renderer.  This is
    // deliberately separate from the bone-volume proxies used by the motor.
    internal sealed class C2CharacterContactMesh
    {
        internal readonly int RendererId, MeshId, OwnerActorId, OwnerSlot;
        internal readonly string SourcePath;
        internal readonly bool Skinned;
        internal readonly float[] Vertices;
        internal readonly int[] Triangles;
        internal readonly Matrix4x4 LocalToWorld;
        internal readonly bool SharedOwned;
        internal readonly float[] NativeWorldVertices;
        internal C2CharacterContactMesh(int renderer, int mesh, string path, bool skinned,
            float[] vertices, int[] triangles, Matrix4x4 matrix)
            : this(renderer,mesh,path,skinned,vertices,triangles,matrix,-1,-1,false,null) { }
        internal C2CharacterContactMesh(int renderer, int mesh, string path, bool skinned,
            float[] vertices, int[] triangles, Matrix4x4 matrix, int ownerActorId, int ownerSlot,
            bool sharedOwned, float[] nativeWorldVertices)
        { RendererId=renderer; MeshId=mesh; SourcePath=path; Skinned=skinned;
          Vertices=vertices; Triangles=triangles; LocalToWorld=matrix;
          OwnerActorId=ownerActorId; OwnerSlot=ownerSlot; SharedOwned=sharedOwned; NativeWorldVertices=nativeWorldVertices; }
    }

    // Unity-main-thread discovery and posed-mesh capture.  No collider, cooking,
    // Rigidbody, visible mesh write, pose write or scene object is created here.
    internal sealed class C2CharacterContactMeshes : IDisposable
    {
        internal const int MaxActors=16, MaxSourcesPerActor=28, MaxVertices=65535;
        internal const int MaxCaptureMeshes=32, MaxCaptureVertices=131072, MaxCaptureTriangles=262144;
        private const int MaxRegistryWork=128, MaxScanWork=128;
        private const float Radius=3.5f;
        private sealed class Source
        {
            internal Renderer Renderer;
            internal Mesh Mesh, Baked;
            internal SkinnedMeshRenderer Skin;
            internal int Seen;
            internal readonly List<Vector3> Points=new List<Vector3>();
            internal readonly List<int> Indices=new List<int>();
            internal int[] Topology;
        }
        private sealed class Actor
        {
            internal int Id, Seen, ScanGeneration;
            internal OCIChar Character;
            internal Transform Root;
            internal float NextScan;
            internal bool Ready, Limited, ScanLimited;
            internal readonly Stack<Transform> Scan=new Stack<Transform>();
            internal readonly Dictionary<int,Source> Sources=new Dictionary<int,Source>();
        }
        private readonly OCIChar owner;
        private readonly Transform self;
        private readonly Dictionary<int,Actor> actors=new Dictionary<int,Actor>();
        private readonly List<int> removed=new List<int>();
        private readonly List<int> removedSources=new List<int>();
        private IEnumerator<KeyValuePair<int,ObjectCtrlInfo>> registry;
        private int registryGeneration, actorCursor;
        private float nextRegistry;
        private bool registryReady, registryLimited, registryScanLimited, disposed;
        private int hiddenActors, farActors, selfActors, sourceCount, captured, skinned, vertices, triangles, failed;
        private string captureIssue="not captured";
        private double captureMs, capturePeakMs;
        internal C2CharacterContactMeshes(OCIChar own)
        { owner=own; self=own!=null&&own.charInfo!=null?own.charInfo.transform:null; }
        internal string Note
        {
            get
            {
                int preparing=0;
                foreach(Actor actor in actors.Values)if(!actor.Ready||actor.Scan.Count>0)preparing++;
                return "native character meshes: actors "+actors.Count+"/"+MaxActors+", sources "+sourceCount+
                    ", registry "+(registryReady?"ready":"preparing")+(registryLimited?" limited":"")+
                    ", hidden/far/self "+hiddenActors+"/"+farActors+"/"+selfActors+", discovering "+preparing+
                    "; captured "+captured+" (skinned "+skinned+"), "+vertices+" vertices, "+triangles+
                    " triangles; failed "+failed+"; "+captureIssue+"; capture last/peak "+
                    captureMs.ToString("F2")+"/"+capturePeakMs.ToString("F2")+"ms";
            }
        }
        internal void Tick(Vector3 centre,long deadline)
        {
            if(disposed)return;
            RefreshRegistry(centre,deadline);
            List<Actor> active=new List<Actor>(actors.Values);
            int work=0;
            while(active.Count>0&&work++<MaxScanWork&&Stopwatch.GetTimestamp()<deadline)
            {
                if(actorCursor>=active.Count)actorCursor=0;
                Actor actor=active[actorCursor++];
                if(!Current(actor)||!NearActor(actor,centre))continue;
                if(actor.Scan.Count==0)
                {
                    if(Time.unscaledTime<actor.NextScan)continue;
                    actor.ScanGeneration++; actor.Scan.Push(actor.Root);actor.ScanLimited=false;
                    actor.NextScan=Time.unscaledTime+2f;
                }
                Transform current=actor.Scan.Pop();
                if(current!=null&&current.gameObject.activeInHierarchy&&!Excluded(current))
                {
                    ChaControl character=current.GetComponent<ChaControl>();
                    // A separately owned Studio character can be parented below
                    // another character.  It is scanned only through its own ID.
                    if(character==null||ReferenceEquals(character,actor.Character.charInfo))
                    {
                        for(int c=current.childCount-1;c>=0;--c)actor.Scan.Push(current.GetChild(c));
                        Renderer renderer=current.GetComponent<Renderer>();
                        if(renderer!=null&&(renderer is SkinnedMeshRenderer||renderer is MeshRenderer)&&BodySource(actor,renderer))
                            RegisterSource(actor,renderer);
                    }
                }
                if(actor.Scan.Count==0)
                {
                    removedSources.Clear();
                    foreach(KeyValuePair<int,Source> pair in actor.Sources)
                        if(pair.Value.Seen!=actor.ScanGeneration)removedSources.Add(pair.Key);
                    foreach(int id in removedSources){Release(actor.Sources[id]);actor.Sources.Remove(id);sourceCount--;}
                    actor.Limited=actor.ScanLimited;actor.Ready=true;
                }
            }
        }
        private void RefreshRegistry(Vector3 centre,long deadline)
        {
            if(registry==null&&Time.unscaledTime>=nextRegistry)
            {
                Studio.Studio studio=Singleton<Studio.Studio>.Instance;
                if(studio==null||studio.dicObjectCtrl==null){registryReady=false;return;}
                registry=studio.dicObjectCtrl.GetEnumerator();registryGeneration++;
                hiddenActors=farActors=selfActors=0;registryScanLimited=false;
            }
            int work=0;
            try
            {
                while(registry!=null&&work++<MaxRegistryWork&&Stopwatch.GetTimestamp()<deadline)
                {
                    if(!registry.MoveNext())
                    {
                        registry.Dispose();registry=null;registryReady=true;registryLimited=registryScanLimited;nextRegistry=Time.unscaledTime+.5f;
                        removed.Clear();foreach(KeyValuePair<int,Actor> pair in actors)
                            if(pair.Value.Seen!=registryGeneration)removed.Add(pair.Key);
                        foreach(int id in removed)Remove(id);break;
                    }
                    KeyValuePair<int,ObjectCtrlInfo> row=registry.Current;
                    OCIChar character=row.Value as OCIChar;if(character==null||character.charInfo==null)continue;
                    Transform root=character.charInfo.transform;
                    if(ReferenceEquals(character,owner)||root==self){selfActors++;continue;}
                    if(!C2Environment.CharacterVisibleNow(character)){hiddenActors++;continue;}
                    // Distant registered actors must not reserve all16 slots
                    // and starve a character inside the actual capture radius.
                    if(!Finite(root.position)||(root.position-centre).sqrMagnitude>Radius*Radius){farActors++;continue;}
                    Actor actor;
                    if(actors.TryGetValue(row.Key,out actor)&&(!ReferenceEquals(actor.Character,character)||actor.Root!=root))
                    {Remove(row.Key);actor=null;}
                    if(actor==null)
                    {
                        if(actors.Count>=MaxActors){registryScanLimited=true;continue;}
                        actor=new Actor{Id=row.Key,Character=character,Root=root};actors.Add(row.Key,actor);
                    }
                    actor.Seen=registryGeneration;
                }
            }
            catch(InvalidOperationException)
            {if(registry!=null)registry.Dispose();registry=null;registryReady=false;nextRegistry=Time.unscaledTime+.1f;}
        }
        private void RegisterSource(Actor actor,Renderer renderer)
        {
            int id=renderer.GetInstanceID();Source source;
            if(actor.Sources.TryGetValue(id,out source)){source.Seen=actor.ScanGeneration;return;}
            if(actor.Sources.Count>=MaxSourcesPerActor){actor.ScanLimited=true;return;}
            SkinnedMeshRenderer skin=renderer as SkinnedMeshRenderer;
            MeshFilter filter=skin==null?renderer.GetComponent<MeshFilter>():null;
            Mesh mesh=skin!=null?skin.sharedMesh:filter!=null?filter.sharedMesh:null;
            if(mesh==null||mesh.vertexCount==0)return;
            actor.Sources.Add(id,new Source{Renderer=renderer,Skin=skin,Mesh=mesh,Seen=actor.ScanGeneration});sourceCount++;
        }
        // Face, teeth and tongue: with the other characters as bone capsules these
        // are still captured as exact meshes, so lips, the open mouth and the
        // inside of the mouth follow every expression (the head capsule then
        // leaves the mouth free).
        internal static bool MouthPart(Renderer renderer)
        {
            string name=renderer!=null?renderer.name:null;
            // Only the face: teeth and tongue are thin open shells inside the mouth that
            // drawn-in skin flipped across, back and forth (twitching).
            return name=="cf_O_face";
        }
        internal bool Capture(Bounds[] regions,int regionCount,List<C2CharacterContactMesh> output,List<string> exclusions)
        { return Capture(regions,regionCount,output,exclusions,false); }
        internal bool Capture(Bounds[] regions,int regionCount,List<C2CharacterContactMesh> output,List<string> exclusions,bool mouthOnly)
        {
            captured=skinned=vertices=triangles=failed=0;captureIssue="complete admitted renderer copies";
            if(disposed||regions==null||regionCount<1||regionCount>regions.Length||output==null||exclusions==null)
            {captureIssue="invalid/disposed character capture";return false;}
            bool complete=registryReady&&!registryLimited;long started=Stopwatch.GetTimestamp();
            try
            {
                foreach(Actor actor in actors.Values)
                {
                    if(!Current(actor))continue;
                    // Discovery uses the same finite near-character radius as
                    // measured silhouettes; individual contact bounds still gate
                    // every actual mesh copy.
                    Vector3 queryCentre=regions!=null&&regionCount>0?regions[0].center:self!=null?self.position:Vector3.zero;
                    if(!NearActor(actor,queryCentre))continue;
                    if(!actor.Ready||actor.Limited)
                    {complete=false;exclusions.Add("character "+actor.Id+": renderer discovery pending or source capacity");}
                    foreach(Source source in actor.Sources.Values)
                    {
                        Renderer renderer=source.Renderer;
                        if(renderer==null||!renderer.enabled||!renderer.gameObject.activeInHierarchy||!BodySource(actor,renderer))continue;
                        if(mouthOnly&&!MouthPart(renderer))continue;
                        if(C2SharedSceneCapture.Active)
                        {
                            try{CaptureShared(actor,source,renderer,regions,regionCount,output);}
                            catch(Exception error){complete=false;failed++;exclusions.Add("character "+actor.Id+"/"+renderer.name+": "+error.GetType().Name+": "+error.Message);}
                            continue;
                        }
                        Bounds bounds=renderer.bounds;
                        if(!Finite(bounds.center)||!Finite(bounds.extents)){complete=false;failed++;continue;}
                        bool intersects=false;bounds.Expand(.012f);
                        for(int r=0;r<regionCount&&r<regions.Length;r++)if(bounds.Intersects(regions[r])){intersects=true;break;}
                        if(!intersects)continue;
                        try
                        {
                            MeshFilter filter=source.Skin==null?renderer.GetComponent<MeshFilter>():null;
                            Mesh mesh=source.Skin!=null?source.Skin.sharedMesh:filter!=null?filter.sharedMesh:null;
                            if(mesh==null||mesh.vertexCount<1||mesh.vertexCount>MaxVertices)throw new InvalidOperationException("missing/oversized mesh");
                            if(captured>=MaxCaptureMeshes||vertices+mesh.vertexCount>MaxCaptureVertices)
                                throw new InvalidOperationException("character capture mesh/vertex capacity");
                            // Native Unity bake: every vertex, bone weight and
                            // active authored blend, with the original topology.
                            // Never replace it with sampled dominant-bone bounds.
                            Mesh posed=mesh;
                            if(source.Skin!=null)
                            {
                                if(source.Baked==null){source.Baked=new Mesh();source.Baked.name="C2.CharacterNumericSnapshot";source.Baked.hideFlags=HideFlags.HideAndDontSave;}
                                source.Skin.BakeMesh(source.Baked);posed=source.Baked;
                            }
                            posed.GetVertices(source.Points);List<Vector3> points=source.Points;
                            int[] indices=CaptureTopology(source,posed,points.Count);
                            if(points.Count!=mesh.vertexCount||indices.Length<3||indices.Length%3!=0||
                                triangles+indices.Length/3>MaxCaptureTriangles)throw new InvalidOperationException("invalid/oversized character topology");
                            float[] packed=PackPosedVertices(points,"nonfinite posed character vertex");
                            output.Add(new C2CharacterContactMesh(renderer.GetInstanceID(),mesh.GetInstanceID(),Path(renderer.transform),
                                source.Skin!=null,packed,indices,PoseMatrix(source,renderer),actor.Id,-1,false,null));
                            captured++;if(source.Skin!=null)skinned++;vertices+=points.Count;triangles+=indices.Length/3;
                        }
                        catch(Exception error){complete=false;failed++;exclusions.Add("character "+actor.Id+"/"+renderer.name+": "+error.GetType().Name+": "+error.Message);}
                    }
                }
                if(!complete)captureIssue="partial; absent geometry is not empty space";
                return complete;
            }
            finally{captureMs=(Stopwatch.GetTimestamp()-started)*1000.0/Stopwatch.Frequency;capturePeakMs=Math.Max(capturePeakMs,captureMs);}
        }
        private void CaptureShared(Actor actor,Source source,Renderer renderer,Bounds[] regions,int regionCount,
            List<C2CharacterContactMesh> output)
        {
            int rendererId=renderer.GetInstanceID(),currentFrame=Time.frameCount;
            C2CharacterContactMesh snapshot;Bounds bounds;string reason;
            if(C2SharedSceneCapture.TryGetOwned(rendererId,currentFrame,out snapshot,out bounds,out reason))
            {
                // A failed/missing owned publication is never a reason to bake
                // this renderer: its sharedMesh may be the private display clone.
                if(snapshot==null)
                {if(reason.Length!=0)throw new InvalidOperationException(reason);return;}
                if(!Intersects(bounds,regions,regionCount))return;
                AppendShared(snapshot,output);return;
            }
            bounds=renderer.bounds;
            if(!Intersects(bounds,regions,regionCount))return;
            MeshFilter filter=source.Skin==null?renderer.GetComponent<MeshFilter>():null;
            Mesh mesh=source.Skin!=null?source.Skin.sharedMesh:filter!=null?filter.sharedMesh:null;
            if(mesh==null||mesh.vertexCount<1||mesh.vertexCount>MaxVertices)throw new InvalidOperationException("missing/oversized shared mesh");
            if(captured>=MaxCaptureMeshes||vertices+mesh.vertexCount>MaxCaptureVertices)
                throw new InvalidOperationException("character capture mesh/vertex capacity");
            int meshId=mesh.GetInstanceID();
            if(C2SharedSceneCapture.TryGetExternal(rendererId,meshId,currentFrame,out snapshot,out reason))
            {
                if(snapshot==null)throw new InvalidOperationException(reason);
            }
            else
            {
                try{snapshot=CaptureSharedNumeric(actor,source,renderer,mesh);}
                catch(Exception error)
                {
                    C2SharedSceneCapture.PublishExternal(rendererId,meshId,currentFrame,null,error.GetType().Name+": "+error.Message);
                    throw;
                }
                C2SharedSceneCapture.PublishExternal(rendererId,meshId,currentFrame,snapshot,"");
            }
            AppendShared(snapshot,output);
        }
        private static bool Intersects(Bounds bounds,Bounds[] regions,int regionCount)
        {
            if(!Finite(bounds.center)||!Finite(bounds.extents))throw new InvalidOperationException("nonfinite shared character bounds");
            bounds.Expand(.012f);
            for(int r=0;r<regionCount&&r<regions.Length;r++)if(bounds.Intersects(regions[r]))return true;
            return false;
        }
        private static C2CharacterContactMesh CaptureSharedNumeric(Actor actor,Source source,Renderer renderer,Mesh mesh)
        {
            // Only an explicitly unowned source can reach this method. Native
            // BakeMesh plus complete CPU topology is captured once per frame by
            // the first receiver and then shared as immutable numeric arrays.
            Mesh posed=mesh;
            if(source.Skin!=null)
            {
                if(source.Baked==null){source.Baked=new Mesh();source.Baked.name="C2.CharacterNumericSnapshot";source.Baked.hideFlags=HideFlags.HideAndDontSave;}
                source.Skin.BakeMesh(source.Baked);posed=source.Baked;
            }
            posed.GetVertices(source.Points);List<Vector3> points=source.Points;
            int[] indices=CaptureTopology(source,posed,points.Count);
            if(points.Count!=mesh.vertexCount||indices.Length<3||indices.Length%3!=0||indices.Length/3>MaxCaptureTriangles)
                throw new InvalidOperationException("invalid/oversized shared character topology");
            float[] packed=PackPosedVertices(points,"nonfinite shared posed character vertex");
            return new C2CharacterContactMesh(renderer.GetInstanceID(),mesh.GetInstanceID(),Path(renderer.transform),source.Skin!=null,
                packed,indices,PoseMatrix(source,renderer),actor.Id,C2SharedSceneCapture.GetOwnerSlot(actor.Id,actor.Root),false,null);
        }
        private static float[] PackPosedVertices(List<Vector3> points,string nonfiniteReason)
        {
            // This remains a fresh immutable snapshot. Reusing this packed
            // buffer would let later frames rewrite an outstanding native input.
            float[] packed=new float[points.Count*3];
            for(int v=0;v<points.Count;v++)
            {
                Vector3 point=points[v];if(!Finite(point))throw new InvalidOperationException(nonfiniteReason);
                packed[v*3]=point.x;packed[v*3+1]=point.y;packed[v*3+2]=point.z;
            }
            return packed;
        }
        private static int[] CaptureTopology(Source source,Mesh posed,int vertexCount)
        {
            // Check every current submesh on every capture. Mesh identity and
            // counts alone cannot detect an in-place authored topology change.
            int submeshes=posed.subMeshCount,total=0;
            for(int sub=0;sub<submeshes;sub++)
            {
                uint count=posed.GetIndexCount(sub);
                if(count>(uint)(MaxCaptureTriangles*3-total))throw new InvalidOperationException("oversized character topology");
                total+=(int)count;
            }
            if(total<3||total%3!=0)throw new InvalidOperationException("invalid character topology");
            int offset=0;int[] replacement=null;
            for(int sub=0;sub<submeshes;sub++)
            {
                posed.GetTriangles(source.Indices,sub);
                replacement=CopyTopologyRange(source.Indices,vertexCount,source.Topology,replacement,offset,total);
                offset+=source.Indices.Count;
            }
            if(offset!=total)throw new InvalidOperationException("character submesh topology changed during capture");
            // Arrays already published as numeric snapshots are never modified.
            // A replacement is adopted only after the complete capture validates.
            if(replacement!=null)source.Topology=replacement;
            return source.Topology;
        }
        private static int[] CopyTopologyRange(List<int> indices,int vertexCount,int[] previous,int[] replacement,int offset,int total)
        {
            if(offset<0||offset>total||indices.Count>total-offset)throw new InvalidOperationException("character submesh topology length");
            for(int i=0;i<indices.Count;i++)
            {
                int index=indices[i],at=offset+i;
                if(index<0||index>=vertexCount)throw new InvalidOperationException("character triangle index");
                if(replacement==null&&(previous==null||previous.Length!=total||previous[at]!=index))
                {
                    replacement=new int[total];
                    if(previous!=null&&previous.Length==total)Array.Copy(previous,replacement,at);
                }
                if(replacement!=null)replacement[at]=index;
            }
            return replacement;
        }
        private void AppendShared(C2CharacterContactMesh snapshot,List<C2CharacterContactMesh> output)
        {
            int count=snapshot.Vertices.Length/3,faces=snapshot.Triangles.Length/3;
            if(captured>=MaxCaptureMeshes||vertices+count>MaxCaptureVertices||triangles+faces>MaxCaptureTriangles)
                throw new InvalidOperationException("shared character capture mesh/vertex/triangle capacity");
            output.Add(snapshot);captured++;if(snapshot.Skinned)skinned++;vertices+=count;triangles+=faces;
        }
        private static bool Current(Actor actor)
        {
            if(actor.Root==null||actor.Character==null||actor.Character.charInfo==null||actor.Character.charInfo.transform!=actor.Root||
                !C2Environment.CharacterVisibleNow(actor.Character))return false;
            Studio.Studio studio=Singleton<Studio.Studio>.Instance;ObjectCtrlInfo current;
            return studio!=null&&studio.dicObjectCtrl!=null&&studio.dicObjectCtrl.TryGetValue(actor.Id,out current)&&ReferenceEquals(current,actor.Character);
        }
        private static bool NearActor(Actor actor,Vector3 centre)
        {return actor.Root!=null&&Finite(actor.Root.position)&&(actor.Root.position-centre).sqrMagnitude<=Radius*Radius;}
        // Unity 5.6 BakeMesh output already carries the renderer's own scale
        // (world size in the renderer's position/rotation frame), so a baked
        // skinned mesh must not be multiplied by lossyScale a second time.
        // Unit-scale body renderers are unchanged; scaled accessories were not.
        private static Matrix4x4 PoseMatrix(Source source,Renderer renderer)
        {
            Transform t=renderer.transform;
            return source.Skin!=null?Matrix4x4.TRS(t.position,t.rotation,Vector3.one):t.localToWorldMatrix;
        }
        private static bool Excluded(Transform transform)
        {
            if(transform.GetComponent<GuideBase>()!=null||transform.GetComponent<ParticleSystem>()!=null)return true;
            string name=(transform.name??"").ToLowerInvariant();
            if(name.StartsWith("c2.")||name.IndexOf("hair")>=0)return true;
            bool accessory=name.IndexOf("accessor")>=0||name.IndexOf("ca_slot")>=0||name.StartsWith("acs_")||name.StartsWith("ca_");
            return accessory&&!CrotchAccessory(transform);
        }
        // Accessories stay out of character contact, except ones attached at the
        // crotch: penis accessories (SoS Cock and similar) replace the body part
        // and must push like it. Bounded parent walk; read-only.
        private static bool CrotchAccessory(Transform transform)
        {
            int depth=0;
            for(Transform t=transform.parent;t!=null&&depth++<6;t=t.parent)
            {
                string name=t.name??"";
                if(name=="a_n_kokan"||name=="a_n_ana"||name=="a_n_dan")return true;
            }
            return false;
        }
        private static bool BodySource(Actor actor,Renderer renderer)
        {
            if(actor.Root==null||renderer==null||
                renderer.transform!=actor.Root&&!renderer.transform.IsChildOf(actor.Root))return false;
            int depth=0;bool crotch=false;
            for(Transform t=renderer.transform;t!=null;t=t.parent)
            {
                if(++depth>128||Excluded(t))return false;
                string part=(t.name??"").ToLowerInvariant();
                if((part.IndexOf("ca_slot")>=0||part.IndexOf("accessor")>=0)&&CrotchAccessory(t))crotch=true;
                ChaControl character=t.GetComponent<ChaControl>();
                if(character!=null&&!ReferenceEquals(character,actor.Character.charInfo))return false;
                if(t==actor.Root)break;
            }
            if(crotch)return true;
            if(actor.Character.charInfo.objClothes!=null)
                foreach(GameObject clothes in actor.Character.charInfo.objClothes)
                    if(clothes!=null&&renderer.transform.IsChildOf(clothes.transform))return true;
            string name=(renderer.name??"").ToLowerInvariant();
            if(name.IndexOf("body")>=0||name.IndexOf("face")>=0||name.IndexOf("head")>=0||name.IndexOf("hand")>=0||
                name.IndexOf("foot")>=0||name.IndexOf("feet")>=0||name.StartsWith("cf_o_")||name.StartsWith("cm_o_"))return true;
            SkinnedMeshRenderer skin=renderer as SkinnedMeshRenderer;
            if(skin==null)return false;
            Transform[] bones=skin.bones;
            foreach(Transform bone in bones)if(bone!=null&&bone.IsChildOf(actor.Root))
            {string boneName=(bone.name??"").ToLowerInvariant();if((boneName.StartsWith("cf_j_")||boneName.StartsWith("cm_j_"))&&boneName.IndexOf("hair")<0)return true;}
            return false;
        }
        private static string Path(Transform source)
        {string result="";int depth=0;for(Transform t=source;t!=null&&depth++<64;t=t.parent){result=t.name+(result.Length==0?"":"/"+result);if(result.Length>1024)return ".../"+result.Substring(result.Length-1024);}return result;}
        private static bool Finite(Vector3 value)
        {return !(Single.IsNaN(value.x)||Single.IsNaN(value.y)||Single.IsNaN(value.z)||Single.IsInfinity(value.x)||Single.IsInfinity(value.y)||Single.IsInfinity(value.z));}
        private static void Release(Source source){if(source.Baked!=null)UnityEngine.Object.Destroy(source.Baked);}
        private void Remove(int id)
        {Actor actor;if(!actors.TryGetValue(id,out actor))return;foreach(Source source in actor.Sources.Values)Release(source);sourceCount-=actor.Sources.Count;actors.Remove(id);}
        internal void Clear()
        {foreach(Actor actor in actors.Values)foreach(Source source in actor.Sources.Values)Release(source);actors.Clear();sourceCount=0;registryReady=false;nextRegistry=0f;
         if(registry!=null){registry.Dispose();registry=null;}}
        public void Dispose(){if(disposed)return;Clear();disposed=true;}
    }
}
