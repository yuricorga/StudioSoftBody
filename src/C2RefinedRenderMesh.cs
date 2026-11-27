using System;
using System.Collections.Generic;
using UnityEngine;

namespace StudioSoftBody
{
    internal static class C2RefinedRenderMesh
    {
        // Main-thread, creation-only Unity work. Every material submesh, four
        // supported Unity5 UV channels and every shape frame stays on the clone.
        // The original Mesh and renderer material list are never written.
        internal static Mesh Create(Mesh source,C2RefinedRenderLayout layout)
        {
            if(source.vertexCount!=layout.SourceCount||layout.RenderCount>65535)
                throw new ArgumentException("Unity5 refinement source/index capacity");
            Mesh clone=null;
            try
            {
                clone=new Mesh();clone.name=source.name+" [C2 refined authoring baseline]";clone.hideFlags=HideFlags.DontSave;
                clone.vertices=Expand(source.vertices,layout);clone.normals=Expand(source.normals,layout);
                Vector4[] tangents=source.tangents;if(tangents.Length>0)clone.tangents=Expand(tangents,layout);
                Color[] colors=source.colors;if(colors.Length>0)clone.colors=Expand(colors,layout);
                for(int channel=0;channel<4;channel++)
                {
                    List<Vector4> values=new List<Vector4>();source.GetUVs(channel,values);
                    if(values.Count>0)clone.SetUVs(channel,new List<Vector4>(Expand(values.ToArray(),layout)));
                }
                BoneWeight[] original=source.boneWeights;int[] ids=new int[original.Length*4];float[] weights=new float[ids.Length];
                for(int v=0;v<original.Length;v++)
                {
                    BoneWeight b=original[v];int at=v*4;
                    ids[at]=b.boneIndex0;ids[at+1]=b.boneIndex1;ids[at+2]=b.boneIndex2;ids[at+3]=b.boneIndex3;
                    weights[at]=b.weight0;weights[at+1]=b.weight1;weights[at+2]=b.weight2;weights[at+3]=b.weight3;
                }
                int[] expandedIds;float[] expandedWeights;layout.ExpandBoneWeights(ids,weights,out expandedIds,out expandedWeights);
                BoneWeight[] result=new BoneWeight[layout.RenderCount];
                for(int v=0;v<result.Length;v++)
                {
                    int at=v*4;result[v]=new BoneWeight{boneIndex0=expandedIds[at],boneIndex1=expandedIds[at+1],boneIndex2=expandedIds[at+2],boneIndex3=expandedIds[at+3],
                        weight0=expandedWeights[at],weight1=expandedWeights[at+1],weight2=expandedWeights[at+2],weight3=expandedWeights[at+3]};
                }
                clone.boneWeights=result;clone.bindposes=source.bindposes;
                int[] originalTriangles=source.triangles;int[] faceMaterial=new int[originalTriangles.Length/3];int cursor=0;
                clone.subMeshCount=source.subMeshCount;
                List<int>[] materialFaces=new List<int>[source.subMeshCount];
                for(int sub=0;sub<source.subMeshCount;sub++)
                {
                    if(source.GetTopology(sub)!=MeshTopology.Triangles)throw new ArgumentException("Nontriangle source submesh");
                    int[] indices=source.GetTriangles(sub);if(indices.Length%3!=0)throw new ArgumentException("Invalid source submesh");
                    for(int i=0;i<indices.Length;i++)if(cursor*3+i>=originalTriangles.Length||indices[i]!=originalTriangles[cursor*3+i])throw new ArgumentException("Source submesh concatenation mismatch");
                    for(int i=0;i<indices.Length/3;i++)faceMaterial[cursor++]=sub;materialFaces[sub]=new List<int>();
                }
                if(cursor!=faceMaterial.Length)throw new ArgumentException("Unassigned source material face");
                for(int face=0;face<layout.ParentFaces.Length;face++)
                {List<int> list=materialFaces[faceMaterial[layout.ParentFaces[face]]];for(int j=0;j<3;j++)list.Add(layout.RefinedTriangles[face*3+j]);}
                for(int sub=0;sub<materialFaces.Length;sub++)clone.SetTriangles(materialFaces[sub].ToArray(),sub,false);
                Vector3[] delta=new Vector3[layout.SourceCount],normal=new Vector3[layout.SourceCount],tangent=new Vector3[layout.SourceCount];int frames=0;
                for(int shape=0;shape<source.blendShapeCount;shape++)for(int frame=0;frame<source.GetBlendShapeFrameCount(shape);frame++)
                {
                    if(++frames>2048||(long)frames*layout.RenderCount*9>20000000)throw new ArgumentException("Refined blend memory capacity");
                    source.GetBlendShapeFrameVertices(shape,frame,delta,normal,tangent);
                    clone.AddBlendShapeFrame(source.GetBlendShapeName(shape),source.GetBlendShapeFrameWeight(shape,frame),
                        Expand(delta,layout),Expand(normal,layout),Expand(tangent,layout));
                }
                clone.bounds=source.bounds;return clone;
            }
            catch{if(clone!=null)UnityEngine.Object.Destroy(clone);throw;}
        }
        internal static Vector3[] Expand(Vector3[] source,C2RefinedRenderLayout layout)
        {
            if(source.Length!=layout.SourceCount)throw new ArgumentException("Vector3 source attribute count");
            float[] input=new float[source.Length*3],output=new float[layout.RenderCount*3];
            for(int i=0;i<source.Length;i++){input[i*3]=source[i].x;input[i*3+1]=source[i].y;input[i*3+2]=source[i].z;}layout.Interpolate(input,3,output);
            Vector3[] result=new Vector3[layout.RenderCount];for(int i=0;i<result.Length;i++)result[i]=new Vector3(output[i*3],output[i*3+1],output[i*3+2]);return result;
        }
        static Vector4[] Expand(Vector4[] source,C2RefinedRenderLayout layout)
        {
            if(source.Length!=layout.SourceCount)throw new ArgumentException("Vector4 source attribute count");
            float[] input=new float[source.Length*4],output=new float[layout.RenderCount*4];
            for(int i=0;i<source.Length;i++){input[i*4]=source[i].x;input[i*4+1]=source[i].y;input[i*4+2]=source[i].z;input[i*4+3]=source[i].w;}layout.Interpolate(input,4,output);
            Vector4[] result=new Vector4[layout.RenderCount];for(int i=0;i<result.Length;i++)result[i]=new Vector4(output[i*4],output[i*4+1],output[i*4+2],output[i*4+3]);return result;
        }
        static Color[] Expand(Color[] source,C2RefinedRenderLayout layout)
        {Vector4[] values=new Vector4[source.Length];for(int i=0;i<source.Length;i++)values[i]=new Vector4(source[i].r,source[i].g,source[i].b,source[i].a);
            values=Expand(values,layout);Color[] output=new Color[values.Length];for(int i=0;i<values.Length;i++)output[i]=new Color(values[i].x,values[i].y,values[i].z,values[i].w);return output;}
    }
}
