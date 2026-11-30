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
                if(mesh.Clone!=null&&mesh.Skin.sharedMesh==mesh.Clone)mesh.Skin.sharedMesh=mesh.Original;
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
            return new C2DeformationDefinition(mesh.Instance,mesh.Generation,mesh.Body,mesh.Original.name,
                Pack(mesh.SourceVertices),(int[])mesh.SourceTriangles.Clone(),ids,weights,regions,layout);
        }
        void PrepareRefinement(Lease mesh)
        {
            mesh.Authoring=mesh.Original;mesh.SourceVertices=mesh.OriginalVertices;mesh.SourceTriangles=mesh.Triangles;
            mesh.SourceWeights=mesh.Weights;mesh.SourceProfiles=mesh.Profiles;
            IC2RefinedDeformationFactory refined=factory as IC2RefinedDeformationFactory;
            if(refined==null)return;
            C2DeformationDefinition source=SourceDefinition(mesh,null);C2RefinedRenderLayout layout=refined.PrepareRenderLayout(source);
            if(layout==null)return;
            C2RefinementValidation.Validate(layout,source);
            Mesh authoring=C2RefinedRenderMesh.Create(mesh.Original,layout);mesh.Authoring=authoring;mesh.Refinement=layout;
            int count=layout.RenderCount;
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
            BuildNormalSeams(mesh);
        }
        // 0.02 mm in bind space: far below one texel or shading change.
        internal static float RefinedBaselineTolerance=2e-5f;
        static long refinedBaselineKept,refinedBaselineBuilds;
        static bool CaptureRefinedBaseline(Lease mesh,out string reason)
        {
            reason="";
            if(mesh.BaselineRevision!=mesh.PoseRevision)
            {
                for(int i=0;i<mesh.SourceVertices.Length;i++)
                {Vector3 p=mesh.World[i];mesh.RefSourceWorld[i*3]=p.x;mesh.RefSourceWorld[i*3+1]=p.y;mesh.RefSourceWorld[i*3+2]=p.z;}
                for(int i=0;i<mesh.Matrices.Length;i++)
                {Matrix4x4 m=mesh.Matrices[i];int at=i*12;for(int row=0;row<3;row++)for(int column=0;column<4;column++)mesh.RefBoneMaps[at+row*4+column]=m[row,column];}
                for(int i=0;i<mesh.BlendOffset.Length;i++)
                {Vector3 p=mesh.BlendOffset[i];mesh.RefBlend[i*3]=p.x;mesh.RefBlend[i*3+1]=p.y;mesh.RefBlend[i*3+2]=p.z;}
                if(!mesh.Refinement.TryNativeBaseline(mesh.RefSourceWorld,mesh.RefBoneMaps,mesh.RefBoneIds,mesh.RefBoneWeights,
                    mesh.RefAuthored,mesh.RefBlend,mesh.RefCorrected,out reason))return false;
                // The compensation is second order and drifts slowly with pose.
                // Keep the displayed baseline (no re-upload, no normal rebuild)
                // while every appended row stays within the display tolerance
                // of it; error is bounded by that tolerance, never accumulated.
                int first=mesh.SourceVertices.Length;
                if(mesh.BaselineRevision>=0&&!ReferenceEquals(mesh.OriginalVertices,mesh.AuthoredBase))
                {
                    float drift=0;Vector3[] current=mesh.OriginalVertices;
                    for(int i=first;i<current.Length&&drift<=RefinedBaselineTolerance;i++)
                    {
                        Vector3 c=current[i];
                        drift=Mathf.Max(drift,Mathf.Max(Mathf.Abs(mesh.RefCorrected[i*3]-c.x),
                            Mathf.Max(Mathf.Abs(mesh.RefCorrected[i*3+1]-c.y),Mathf.Abs(mesh.RefCorrected[i*3+2]-c.z))));
                    }
                    if(drift<=RefinedBaselineTolerance)
                    {
                        if(mesh.NormalBaselineValid&&mesh.NormalBaselineGeometryRevision==mesh.BaselineRevision)
                            mesh.NormalBaselineGeometryRevision=mesh.PoseRevision;
                        mesh.BaselineRevision=mesh.PoseRevision;refinedBaselineKept++;
                        goto skin;
                    }
                }
                // Complete staged baseline; previously displayed Vertices retains
                // its old array until the corresponding full upload succeeds.
                // Two lease-owned buffers alternate; neither is ever Vertices.
                if(mesh.RefBaseA==null){mesh.RefBaseA=(Vector3[])mesh.AuthoredBase.Clone();mesh.RefBaseB=(Vector3[])mesh.AuthoredBase.Clone();}
                Vector3[] baseline=ReferenceEquals(mesh.OriginalVertices,mesh.RefBaseA)?mesh.RefBaseB:mesh.RefBaseA;
                for(int i=first;i<baseline.Length;i++)
                {baseline[i]=new Vector3(mesh.RefCorrected[i*3],mesh.RefCorrected[i*3+1],mesh.RefCorrected[i*3+2]);mesh.SkinFrame[i]=mesh.SkinCheckedRevision[i]=-1;}
                mesh.OriginalVertices=baseline;mesh.BaselineRevision=mesh.PoseRevision;mesh.BaselineDirty=true;refinedBaselineBuilds++;
            }
            skin:
            for(int i=mesh.SourceVertices.Length;i<mesh.OriginalVertices.Length;i++)
            {
                SkinVertex(mesh,i);
                if(!Finite(mesh.World[i])||!ValidNativeSkinMap(mesh,i))
                {reason="Nonfinite/singular appended native skin map";return false;}
            }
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
            Vector3[] delta=mesh.DisplayedDelta??new Vector3[mesh.OriginalVertices.Length];
            Vector3[] vertices=new Vector3[delta.Length];
            for(int i=0;i<vertices.Length;i++)
            {
                Vector3 world=Forward(mesh,i,delta[i]);vertices[i]=mesh.OriginalVertices[i]+delta[i];
                if(!Finite(vertices[i])||!Finite(world)||world.sqrMagnitude>MaximumWorldDelta*MaximumWorldDelta)
                {Restore(mesh);mesh.Status="Refinement display displacement capacity";return false;}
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
