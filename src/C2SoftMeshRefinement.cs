using System;
using System.Diagnostics;
using UnityEngine;

namespace StudioSoftBody
{
    internal sealed partial class C2SoftMeshContact
    {
        void SuspendRefinement(Lease mesh,string reason)
        {
            // A failed current-pose map cannot use an older compensated clone.
            // Switching the renderer back to its unchanged original is O(1);
            // it does not bypass the full-buffer publication budget.
            if(mesh.Skin!=null)
            {
                blockedRefinements[mesh.Skin.GetInstanceID()]=mesh.Original;
                C2MeshOwnership.Release(mesh.Skin,mesh.Clone,mesh.Original);
            }
            InvalidateBackend(mesh);RestoreBounds(mesh);mesh.CapturedNow=false;
            mesh.Uploaded=false;mesh.DisplayedDelta=null;mesh.BaselineDirty=false;
            mesh.ActiveFrame=-1;mesh.ActiveNow=false;mesh.Status=reason;
        }
        static C2DeformationDefinition SourceDefinition(Lease mesh,C2RefinedRenderLayout layout)
        {
            int count=mesh.SourceVertices.Length;int[] ids=new int[count*4],regions=new int[count];float[] weights=new float[ids.Length];
            for(int i=0;i<count;i++)
            {
                BoneWeight w=mesh.SourceWeights[i];int at=i*4;ids[at]=w.boneIndex0;ids[at+1]=w.boneIndex1;ids[at+2]=w.boneIndex2;ids[at+3]=w.boneIndex3;
                weights[at]=w.weight0;weights[at+1]=w.weight1;weights[at+2]=w.weight2;weights[at+3]=w.weight3;regions[i]=(int)mesh.SourceProfiles[i].Region;
            }
            C2DeformationDefinition definition=new C2DeformationDefinition(mesh.Instance,mesh.Generation,mesh.Body,mesh.Original.name,
                Pack(mesh.SourceVertices),(int[])mesh.SourceTriangles.Clone(),ids,weights,regions,layout);
            definition.NippleSides=SourceNippleSides(mesh);
            return definition;
        }
        // Nipple bones (the areola, cf_s_bnip01, stays skin): 0 none, 1 left, 2 right.
        internal static int NippleBoneSide(string n)
        {
            if(n==null)return 0;
            bool nipple=n.StartsWith("cf_j_bnip02")||n.StartsWith("cf_s_bnip02")||n.StartsWith("cf_s_bnip025")||n.StartsWith("cf_s_bnip03")||n.StartsWith("cf_d_bnip02");
            return !nipple?0:n.EndsWith("_L")?1:n.EndsWith("_R")?2:0;
        }
        // Source vertices weighted at least half to one nipple's bones.
        static int[] SourceNippleSides(Lease mesh)
        {
            Transform[] bones;try{bones=mesh.Skin!=null?mesh.Skin.bones:null;}catch(Exception){return null;}
            BoneWeight[] weights=mesh.SourceWeights;int count=mesh.SourceVertices.Length;
            if(bones==null||weights==null||weights.Length<count)return null;
            int[] side=new int[bones.Length];
            for(int b=0;b<bones.Length;b++)side[b]=bones[b]!=null?NippleBoneSide(bones[b].name):0;
            int[] result=new int[count];int found=0;
            for(int i=0;i<count;i++)
            {
                BoneWeight w=weights[i];float l=0,r=0;
                NippleWeight(side,w.boneIndex0,w.weight0,ref l,ref r);NippleWeight(side,w.boneIndex1,w.weight1,ref l,ref r);
                NippleWeight(side,w.boneIndex2,w.weight2,ref l,ref r);NippleWeight(side,w.boneIndex3,w.weight3,ref l,ref r);
                result[i]=l>=.5f?1:r>=.5f?2:0;if(result[i]!=0)found++;
            }
            return found>0?result:null;
        }
        static void NippleWeight(int[] side,int bone,float weight,ref float l,ref float r)
        {if(weight<=0||bone<0||bone>=side.Length)return;if(side[bone]==1)l+=weight;else if(side[bone]==2)r+=weight;}
        void PrepareRefinement(Lease mesh)
        {
            mesh.Authoring=mesh.Original;mesh.SourceVertices=mesh.OriginalVertices;mesh.SourceTriangles=mesh.Triangles;
            mesh.SourceWeights=mesh.Weights;mesh.SourceProfiles=mesh.Profiles;
            IC2RefinedDeformationFactory refined=factory as IC2RefinedDeformationFactory;
            if(refined==null)return;
            C2DeformationDefinition source=SourceDefinition(mesh,null);C2RefinedRenderLayout layout=refined.PrepareRenderLayout(source);
            if(layout==null)return;
            if(!layout.Turned)C2RefinementValidation.Validate(layout,source); // a turned one was validated before
            Mesh authoring=C2RefinedRenderMesh.Create(mesh.Original,layout);mesh.Authoring=authoring;mesh.Refinement=layout;
            int count=layout.RenderCount;
            mesh.OriginalVertices=authoring.vertices;mesh.OriginalNormals=authoring.normals;
            AlignSeamCopies(mesh,authoring);
            mesh.OriginalVertices=authoring.vertices;mesh.AuthoredBase=(Vector3[])mesh.OriginalVertices.Clone();mesh.OriginalNormals=authoring.normals;
            mesh.Vertices=(Vector3[])mesh.OriginalVertices.Clone();mesh.UploadedNormals=(Vector3[])mesh.OriginalNormals.Clone();
            mesh.Triangles=authoring.triangles;mesh.Weights=authoring.boneWeights;mesh.Profiles=new C2TissueProfiles.VertexProfile[count];
            mesh.World=new Vector3[count];mesh.AxisX=new Vector3[count];mesh.AxisY=new Vector3[count];mesh.AxisZ=new Vector3[count];
            mesh.SkinFrame=new int[count];mesh.SkinCheckedRevision=new int[count];
            mesh.ValidMapRevision=new int[count];mesh.ValidMap=new bool[count];
            mesh.BlendOffset=new Vector3[count];mesh.BlendNormalOffset=new Vector3[count];
            int shapeCount=authoring.blendShapeCount>0?count:0;
            mesh.BlendWork=new Vector3[shapeCount];mesh.BlendNormalWork=new Vector3[shapeCount];
            mesh.ShapeLow=new Vector3[shapeCount];mesh.ShapeHigh=new Vector3[shapeCount];mesh.NormalLow=new Vector3[shapeCount];mesh.NormalHigh=new Vector3[shapeCount];
            mesh.RefBoneIds=new int[count*4];mesh.RefBoneWeights=new float[count*4];
            for(int v=0;v<count;v++)
            {
                if(!ValidWeights(mesh,mesh.Weights[v]))throw new ArgumentException("Invalid refined skin weights");
                mesh.Profiles[v]=C2TissueProfiles.Sample(mesh.Weights[v],mesh.BoneProfiles);
                mesh.SkinFrame[v]=mesh.SkinCheckedRevision[v]=mesh.ValidMapRevision[v]=-1;
                BoneWeight w=mesh.Weights[v];int at=v*4;
                mesh.RefBoneIds[at]=w.boneIndex0;mesh.RefBoneIds[at+1]=w.boneIndex1;mesh.RefBoneIds[at+2]=w.boneIndex2;mesh.RefBoneIds[at+3]=w.boneIndex3;
                mesh.RefBoneWeights[at]=w.weight0;mesh.RefBoneWeights[at+1]=w.weight1;mesh.RefBoneWeights[at+2]=w.weight2;mesh.RefBoneWeights[at+3]=w.weight3;
            }
            mesh.RefSourceWorld=new float[layout.SourceCount*3];mesh.RefBoneMaps=new float[mesh.Matrices.Length*12];
            mesh.RefAuthored=Pack(mesh.AuthoredBase);mesh.RefBlend=new float[count*3];mesh.RefCorrected=new float[count*3];
            mesh.NormalStageA=new Vector3[count];mesh.NormalStageB=new Vector3[count];
        }
        // 0.02 mm in bind space: far below one texel or shading change.
        internal static float RefinedBaselineTolerance=2e-5f;
        static long refinedBaselineKept,refinedBaselineBuilds;
        static Lease refMesh;
        static readonly float[] refDrift=new float[C2HostParallel.MaxChunks];
        static readonly bool[] refFail=new bool[C2HostParallel.MaxChunks];
        static readonly C2HostParallel.RangeBody RefinedRows=delegate(int start,int end,int chunk)
        {
            Lease mesh=refMesh;int first=mesh.SourceVertices.Length;
            C2RefinedRenderLayout layout=mesh.Refinement;int[] tri=layout.SourceTriangles;float[] bary=layout.SourceBarycentric;
            Vector3[] current=mesh.OriginalVertices;float drift=0;
            for(int i=first+start;i<first+end;i++)
            {
                int revision=SkinRevision(mesh,i);
                W12 m;Weighted12(mesh.Matrices,mesh.Weights[i],out m);
                Vector3 p=current[i]+mesh.BlendOffset[i];
                float cx=m.m00*p.x+m.m01*p.y+m.m02*p.z+m.m03,cy=m.m10*p.x+m.m11*p.y+m.m12*p.z+m.m13,cz=m.m20*p.x+m.m21*p.y+m.m22*p.z+m.m23;
                int at=(i-first)*3;float tx=0,ty=0,tz=0;
                for(int k=0;k<3;k++){float w=bary[at+k];Vector3 c=mesh.World[tri[at+k]];tx+=c.x*w;ty+=c.y*w;tz+=c.z*w;}
                Vector3 correction;
                if(!InverseDisplacement(m.m00,m.m10,m.m20,m.m01,m.m11,m.m21,m.m02,m.m12,m.m22,new Vector3(tx-cx,ty-cy,tz-cz),out correction)||!Finite(cx)||!Finite(cy)||!Finite(cz))
                {refFail[chunk]=true;break;}
                int r=i*3;
                mesh.RefCorrected[r]=current[i].x+correction.x;mesh.RefCorrected[r+1]=current[i].y+correction.y;mesh.RefCorrected[r+2]=current[i].z+correction.z;
                mesh.RefTrans[r]=m.m03;mesh.RefTrans[r+1]=m.m13;mesh.RefTrans[r+2]=m.m23;
                drift=Mathf.Max(drift,Mathf.Max(Mathf.Abs(correction.x),Mathf.Max(Mathf.Abs(correction.y),Mathf.Abs(correction.z))));
                mesh.World[i]=new Vector3(cx,cy,cz);
                mesh.AxisX[i]=new Vector3(m.m00,m.m10,m.m20);mesh.AxisY[i]=new Vector3(m.m01,m.m11,m.m21);mesh.AxisZ[i]=new Vector3(m.m02,m.m12,m.m22);
                mesh.SkinFrame[i]=revision;mesh.ValidMapRevision[i]=revision;mesh.ValidMap[i]=true;
            }
            refDrift[chunk]=drift;
        };
        static bool CaptureRefinedBaseline(Lease mesh,out string reason)
        {
            reason="";
            int first=mesh.SourceVertices.Length,count=mesh.OriginalVertices.Length;
            if(mesh.BaselineRevision==mesh.PoseRevision)
            {
                for(int i=first;i<count;i++)
                {
                    SkinVertex(mesh,i);
                    if(!Finite(mesh.World[i])||!ValidNativeSkinMap(mesh,i))
                    {reason="Nonfinite/singular appended native skin map";return false;}
                }
                return true;
            }
            // One float pass per appended row. Its skin map M is the weighted bone map the
            // GPU uses for it; its target is the barycentric blend of its source corners'
            // posed positions (the exact refined surface). The baseline that M carries onto
            // the target is the current one plus M^-1 (target - M (current + blend)): the
            // map is affine, so this equals the compensation from the authored position.
            // The row's world position is M (baseline + blend), the same sums SkinVertex
            // makes, so no second skinning pass is needed.
            if(mesh.RefTrans==null||mesh.RefTrans.Length!=count*3)mesh.RefTrans=new float[count*3];
            Vector3[] current=mesh.OriginalVertices;float drift=0;bool failed=false;
            // Rows only read source rows (already skinned) and write their own slots.
            int chunks=C2HostParallel.ChunkCount(count-first);
            for(int c=0;c<chunks;c++){refDrift[c]=0;refFail[c]=false;}
            refMesh=mesh;
            try { C2HostParallel.For(count-first,chunks,RefinedRows); } finally { refMesh=null; }
            for(int c=0;c<chunks;c++){drift=Mathf.Max(drift,refDrift[c]);failed|=refFail[c];}
            if(failed){reason="Nonfinite/singular appended native skin map";return false;}
            // The compensation is second order and drifts slowly with pose. Keep the
            // displayed baseline (no re-upload, no normal rebuild) while every appended row
            // stays within the display tolerance of it; error is bounded, never accumulated.
            if(mesh.BaselineRevision>=0&&!ReferenceEquals(current,mesh.AuthoredBase)&&drift<=RefinedBaselineTolerance)
            {
                mesh.BaselineRevision=mesh.PoseRevision;refinedBaselineKept++;
                return true;
            }
            // Complete staged baseline; previously displayed Vertices retains its old array
            // until the corresponding full upload succeeds. Two lease-owned buffers
            // alternate; neither is ever Vertices.
            if(mesh.RefBaseA==null){mesh.RefBaseA=(Vector3[])mesh.AuthoredBase.Clone();mesh.RefBaseB=(Vector3[])mesh.AuthoredBase.Clone();}
            Vector3[] baseline=ReferenceEquals(current,mesh.RefBaseA)?mesh.RefBaseB:mesh.RefBaseA;
            for(int i=first;i<count;i++)
            {
                int r=i*3;Vector3 b=new Vector3(mesh.RefCorrected[r],mesh.RefCorrected[r+1],mesh.RefCorrected[r+2]);baseline[i]=b;
                Vector3 p=b+mesh.BlendOffset[i],x=mesh.AxisX[i],y=mesh.AxisY[i],z=mesh.AxisZ[i];
                mesh.World[i]=new Vector3(x.x*p.x+y.x*p.y+z.x*p.z+mesh.RefTrans[r],x.y*p.x+y.y*p.y+z.y*p.z+mesh.RefTrans[r+1],x.z*p.x+y.z*p.y+z.z*p.z+mesh.RefTrans[r+2]);
                if(!Finite(mesh.World[i])){reason="Nonfinite/singular appended native skin map";return false;}
            }
            mesh.OriginalVertices=baseline;mesh.BaselineRevision=mesh.PoseRevision;mesh.BaselineDirty=true;refinedBaselineBuilds++;
            return true;
        }
        bool RefreshRefinedDisplay(Lease mesh)
        {
            long started=Stopwatch.GetTimestamp();
            try { return RefreshRefinedDisplayCore(mesh); } finally { publishTiming.Add(started); }
        }
        bool RefreshRefinedDisplayCore(Lease mesh)
        {
            if(!Active(mesh))return false;
            Vector3[] delta=mesh.DisplayedDelta??(mesh.RefreshZeroDelta!=null&&mesh.RefreshZeroDelta.Length==mesh.OriginalVertices.Length?mesh.RefreshZeroDelta:(mesh.RefreshZeroDelta=new Vector3[mesh.OriginalVertices.Length]));
            Vector3[] vertices=StageDisplayVertices(mesh,delta.Length);
            // Rows outside the movable set have zero delta and an unchanged original: a stage
            // already holding them needs only the movable rows (and all refined rows) rewritten.
            int[] rows=SparseFor(mesh,delta.Length);
            if(rows==null||!mesh.SyncedVertexStages.Contains(vertices))
            {
                mesh.SyncedVertexStages.Remove(vertices);
                for(int i=0;i<vertices.Length;i++)
                {
                    Vector3 world=Exact(delta[i],Vector3.zero)?Vector3.zero:Forward(mesh,i,delta[i]);vertices[i]=mesh.OriginalVertices[i]+delta[i];
                    if(!Finite(vertices[i])||!Finite(world)||world.sqrMagnitude>MaximumWorldDelta*MaximumWorldDelta)
                    {Restore(mesh);mesh.Status="Refinement display displacement capacity";return false;}
                }
                mesh.SyncedVertexStages.Add(vertices);
            }
            else
            {
                int first=mesh.SourceVertices.Length;
                for(int q=0;q<rows.Length;q++)
                {
                    int i=rows[q];
                    Vector3 world=Exact(delta[i],Vector3.zero)?Vector3.zero:Forward(mesh,i,delta[i]);vertices[i]=mesh.OriginalVertices[i]+delta[i];
                    if(!Finite(vertices[i])||!Finite(world)||world.sqrMagnitude>MaximumWorldDelta*MaximumWorldDelta)
                    {mesh.SyncedVertexStages.Remove(vertices);Restore(mesh);mesh.Status="Refinement display displacement capacity";return false;}
                }
            }
            Vector3[] normals;if(!BuildNormals(mesh,delta,mesh.DisplayedDelta!=null,out normals))
            {Restore(mesh);mesh.Status="Refinement matching normal reconstruction failed";return false;}
            Vector3[] previous=mesh.Vertices,previousNormals=mesh.UploadedNormals;mesh.Dirty=true;
            try
            {
                UploadMeshBuffers(mesh,vertices,normals);
                mesh.Vertices=vertices;mesh.UploadedNormals=normals;mesh.Dirty=false;mesh.BaselineDirty=false;
                mesh.NormalBlendRevision=mesh.BlendRevision;
                // Do not refresh LastPublishedAt/Sequence. Native pose correction
                // is not a new solver result and cannot extend stale physics.
                return true;
            }
            catch
            {
                if(mesh.Skin!=null&&mesh.Skin.sharedMesh==mesh.Clone){UploadMeshBuffers(mesh,previous,previousNormals);}
                mesh.Vertices=previous;mesh.UploadedNormals=previousNormals;mesh.Dirty=false;throw;
            }
        }
    }
}
