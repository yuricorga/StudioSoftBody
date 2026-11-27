using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace StudioSoftBody
{
    // Numeric source identity and conforming-face validation, independent of Unity.
    internal static class C2RefinementValidation
    {
        internal static string SourceIdentity(C2DeformationDefinition source)
        {
            if(source==null||source.BindVertices==null||source.Triangles==null||source.BoneIndices==null||source.BoneWeights==null)
                throw new ArgumentException("Missing original source");
            int count=source.BindVertices.Length/3;
            if(count<3||source.BindVertices.Length!=count*3||source.Triangles.Length%3!=0||
                source.BoneIndices.Length!=count*4||source.BoneWeights.Length!=count*4)
                throw new ArgumentException("Invalid source identity layout");
            using(MemoryStream stream=new MemoryStream())
            {
                BinaryWriter writer=new BinaryWriter(stream);writer.Write(Encoding.ASCII.GetBytes("C2SRC001"));
                writer.Write(source.BindVertices.Length);writer.Write(source.Triangles.Length);
                writer.Write(source.BoneIndices.Length);writer.Write(source.BoneWeights.Length);
                foreach(float x in source.BindVertices){RequireFinite(x);writer.Write(x);}
                foreach(int x in source.Triangles){if(x<0||x>=count)throw new ArgumentException("Invalid source face");writer.Write(x);}
                foreach(int x in source.BoneIndices){if(x<0)throw new ArgumentException("Invalid source bone");writer.Write(x);}
                foreach(float x in source.BoneWeights){RequireFinite(x);writer.Write(x);}
                writer.Flush();stream.Position=0;
                using(SHA256 sha=new SHA256Managed())return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","").ToLowerInvariant();
            }
        }
        static void RequireFinite(float value){if(float.IsNaN(value)||float.IsInfinity(value))throw new ArgumentException("Nonfinite source");}
        struct Edge
        {
            internal int Count,Direction;
            internal int A,B;
        }
        struct BoundarySegment
        {
            internal double Start,End;
            internal int StartRow,EndRow;
        }
        static long EdgeKey(int a,int b){return ((long)Math.Min(a,b)<<32)|(uint)Math.Max(a,b);}
        // Each original face must be covered once, with positive winding,
        // paired interior edges and a complete, nonoverlapping boundary. Shared
        // source edges must also use the same partition and refined row IDs.
        // This rules out T-junctions and equal-area overlap/hole recipes.
        internal static void Validate(C2RefinedRenderLayout layout,C2DeformationDefinition source)
        {
            if(layout==null||layout.SourceCount!=source.BindVertices.Length/3||
                layout.SourceGeometryHash==null||layout.SourceGeometryHash!=SourceIdentity(source))
                throw new ArgumentException("Refinement does not identify this exact original source");
            int faceCount=source.Triangles.Length/3;
            List<int>[] children=new List<int>[faceCount];
            for(int f=0;f<layout.ParentFaces.Length;f++)
            {
                int parent=layout.ParentFaces[f];if(parent>=faceCount)throw new ArgumentException("Invalid original parent face");
                if(children[parent]==null)children[parent]=new List<int>();children[parent].Add(f);
            }
            double[] bary=new double[9];
            Dictionary<long,List<BoundarySegment>> sourceEdges=new Dictionary<long,List<BoundarySegment>>();
            for(int parent=0;parent<faceCount;parent++)
            {
                if(children[parent]==null)throw new ArgumentException("Missing source face coverage");
                Dictionary<long,Edge> edges=new Dictionary<long,Edge>();double area=0;
                foreach(int face in children[parent])
                {
                    int at=face*3,a=layout.RefinedTriangles[at],b=layout.RefinedTriangles[at+1],c=layout.RefinedTriangles[at+2];
                    if(a==b||a==c||b==c)throw new ArgumentException("Repeated refined corner");
                    Coordinates(layout,source,parent,a,bary,0);Coordinates(layout,source,parent,b,bary,3);Coordinates(layout,source,parent,c,bary,6);
                    double signed=(bary[4]-bary[1])*(bary[8]-bary[2])-(bary[5]-bary[2])*(bary[7]-bary[1]);
                    if(signed<=1e-12)throw new ArgumentException("Refinement reverses or collapses a source face");area+=signed;
                    AddEdge(edges,a,b);AddEdge(edges,b,c);AddEdge(edges,c,a);
                }
                if(Math.Abs(area-1)>1e-5)throw new ArgumentException("Refinement area is not the original face");
                List<BoundarySegment>[] intervals={new List<BoundarySegment>(),new List<BoundarySegment>(),new List<BoundarySegment>()};
                foreach(Edge edge in edges.Values)
                {
                    if(edge.Count==2&&edge.Direction==0)continue;
                    if(edge.Count!=1)throw new ArgumentException("Nonmanifold or same-direction refined edge");
                    Coordinates(layout,source,parent,edge.A,bary,0);Coordinates(layout,source,parent,edge.B,bary,3);
                    int boundary=-1;for(int k=0;k<3;k++)if(Math.Abs(bary[k])<1e-7&&Math.Abs(bary[k+3])<1e-7){boundary=k;break;}
                    if(boundary<0)throw new ArgumentException("Unpaired edge inside a source face");
                    int first=(boundary+1)%3,second=(boundary+2)%3;
                    // Use the same parameter direction on both parents. Source
                    // row IDs, rather than coincident positions, preserve seams.
                    int coordinate=source.Triangles[parent*3+first]>source.Triangles[parent*3+second]?first:second;
                    double x=bary[coordinate],y=bary[coordinate+3];
                    intervals[boundary].Add(new BoundarySegment {Start=Math.Min(x,y),End=Math.Max(x,y),
                        StartRow=x<y?edge.A:edge.B,EndRow=x<y?edge.B:edge.A});
                }
                for(int side=0;side<3;side++)
                {
                    intervals[side].Sort(delegate(BoundarySegment x,BoundarySegment y){return x.Start.CompareTo(y.Start);});double end=0;
                    foreach(BoundarySegment interval in intervals[side])
                    {if(Math.Abs(interval.Start-end)>1e-6||interval.End-interval.Start<=1e-9)throw new ArgumentException("Source boundary overlap or gap");end=interval.End;}
                    if(Math.Abs(end-1)>1e-6)throw new ArgumentException("Incomplete source boundary");
                    int a=source.Triangles[parent*3+(side+1)%3],b=source.Triangles[parent*3+(side+2)%3];
                    long key=EdgeKey(a,b);List<BoundarySegment> previous;
                    if(!sourceEdges.TryGetValue(key,out previous))sourceEdges.Add(key,intervals[side]);
                    else
                    {
                        if(previous.Count!=intervals[side].Count)throw new ArgumentException("Shared source edge has a T-junction");
                        for(int i=0;i<previous.Count;i++)
                        {
                            BoundarySegment x=previous[i],y=intervals[side][i];
                            if(Math.Abs(x.Start-y.Start)>1e-6||Math.Abs(x.End-y.End)>1e-6||
                                x.StartRow!=y.StartRow||x.EndRow!=y.EndRow)
                                throw new ArgumentException("Shared source edge has mismatched refined rows");
                        }
                    }
                }
            }
        }
        static void AddEdge(Dictionary<long,Edge> edges,int a,int b)
        {
            long key=EdgeKey(a,b);Edge value;edges.TryGetValue(key,out value);
            value.Count++;value.Direction+=a<b?1:-1;value.A=a;value.B=b;edges[key]=value;
        }
        static void Coordinates(C2RefinedRenderLayout layout,C2DeformationDefinition source,int parent,int row,double[] output,int offset)
        {
            output[offset]=output[offset+1]=output[offset+2]=0;
            if(row<layout.SourceCount)
            {
                for(int j=0;j<3;j++)if(source.Triangles[parent*3+j]==row){output[offset+j]=1;return;}
                throw new ArgumentException("Original corner is outside its stated source face");
            }
            int at=(row-layout.SourceCount)*3;
            for(int k=0;k<3;k++)
            {
                float weight=layout.SourceBarycentric[at+k];if(weight==0)continue;
                int id=layout.SourceTriangles[at+k],found=-1;
                for(int j=0;j<3;j++)if(source.Triangles[parent*3+j]==id){found=j;break;}
                if(found<0){if(weight<=1e-7)continue;throw new ArgumentException("Appended corner crosses a source face/seam");}
                output[offset+found]+=weight;
            }
        }
    }
}
