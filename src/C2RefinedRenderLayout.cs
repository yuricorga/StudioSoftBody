using System;

namespace StudioSoftBody
{
    // Numeric-only research preparation. It does not own a Unity Mesh, register a
    // factory or alter source geometry. All hot-path work writes caller buffers.
    internal sealed class C2RefinedRenderLayout
    {
        internal readonly int SourceCount, RenderCount;
        internal readonly int[] SourceTriangles, RefinedTriangles, ParentFaces;
        internal System.Collections.Generic.HashSet<long> Diagonals; internal bool Turned; // see C2BreastSubdivision.Straighten
        internal readonly float[] SourceBarycentric;
        internal readonly string SourceGeometryHash;
        internal readonly string PreparedPayloadHash;
        internal C2RefinedRenderLayout(int sourceCount,int[] triples,float[] bary,int[] refined,int[] parents)
            :this(sourceCount,triples,bary,refined,parents,null) { }
        internal C2RefinedRenderLayout(int sourceCount,int[] triples,float[] bary,int[] refined,int[] parents,string sourceGeometryHash)
            :this(sourceCount,triples,bary,refined,parents,sourceGeometryHash,null) { }
        internal C2RefinedRenderLayout(int sourceCount,int[] triples,float[] bary,int[] refined,int[] parents,string sourceGeometryHash,string preparedPayloadHash)
        {
            if(sourceCount<3||sourceCount>196608||triples==null||bary==null||refined==null||parents==null||
                triples.Length%3!=0||bary.Length!=triples.Length||refined.Length%3!=0||parents.Length!=refined.Length/3)
                throw new ArgumentException("Invalid explicit render refinement recipe");
            SourceCount=sourceCount;RenderCount=sourceCount+triples.Length/3;
            SourceGeometryHash=sourceGeometryHash;
            PreparedPayloadHash=preparedPayloadHash;
            if(RenderCount>196608)throw new ArgumentException("Refinement capacity exceeded");
            SourceTriangles=(int[])triples.Clone();SourceBarycentric=(float[])bary.Clone();
            RefinedTriangles=(int[])refined.Clone();ParentFaces=(int[])parents.Clone();
            for(int row=0;row<triples.Length;row+=3)
            {
                double sum=0;
                for(int j=0;j<3;j++)
                {
                    if(triples[row+j]<0||triples[row+j]>=sourceCount||!Finite(bary[row+j])||bary[row+j]<-1e-7f)
                        throw new ArgumentException("Invalid original source provenance");
                    sum+=bary[row+j];
                }
                if(Math.Abs(sum-1)>1e-5)throw new ArgumentException("Invalid barycentric sum");
                double positive=0;for(int j=0;j<3;j++){SourceBarycentric[row+j]=Math.Max(0,SourceBarycentric[row+j]);positive+=SourceBarycentric[row+j];}
                for(int j=0;j<3;j++)SourceBarycentric[row+j]/=(float)positive;
            }
            foreach(int i in refined)if(i<0||i>=RenderCount)throw new ArgumentException("Render index outside explicit layout");
            foreach(int i in parents)if(i<0)throw new ArgumentException("Missing original source face identity");
        }
        static bool Finite(double x){return !Double.IsNaN(x)&&!Double.IsInfinity(x);}
        internal void Interpolate(float[] source,int components,float[] output)
        {
            if(components<1||components>4||source==null||output==null||source.Length!=SourceCount*components||output.Length!=RenderCount*components)
                throw new ArgumentException("Attribute/source layout mismatch");
            Array.Copy(source,output,source.Length);
            for(int row=0;row<SourceTriangles.Length/3;row++)for(int c=0;c<components;c++)
            {
                int at=row*3;double value=0;
                for(int j=0;j<3;j++)value+=(double)source[SourceTriangles[at+j]*components+c]*SourceBarycentric[at+j];
                if(!Finite(value))throw new ArgumentException("Nonfinite interpolated source attribute");
                output[(SourceCount+row)*components+c]=(float)value;
            }
        }
        // Creation-time approximation for the GPU's four influence slots. Native
        // targets are corrected below; this approximation is never called exact skinning.
        internal float ExpandBoneWeights(int[] sourceIds,float[] sourceWeights,out int[] ids,out float[] weights)
        {
            if(sourceIds==null||sourceWeights==null||sourceIds.Length!=SourceCount*4||sourceWeights.Length!=sourceIds.Length)
                throw new ArgumentException("Bone source layout mismatch");
            ids=new int[RenderCount*4];weights=new float[RenderCount*4];
            Array.Copy(sourceIds,ids,sourceIds.Length);Array.Copy(sourceWeights,weights,sourceWeights.Length);
            int[] mergedIds=new int[12];double[] mergedWeights=new double[12];float maximumDiscarded=0;
            for(int row=0;row<SourceTriangles.Length/3;row++)
            {
                int count=0;Array.Clear(mergedWeights,0,12);
                for(int corner=0;corner<3;corner++)for(int slot=0;slot<4;slot++)
                {
                    int at=SourceTriangles[row*3+corner]*4+slot,id=sourceIds[at];
                    double weight=(double)sourceWeights[at]*SourceBarycentric[row*3+corner];
                    if(!Finite(weight)||weight<0)throw new ArgumentException("Invalid source bone influence");
                    if(weight==0)continue;if(id<0)throw new ArgumentException("Invalid source bone index");
                    int found=0;while(found<count&&mergedIds[found]!=id)found++;
                    if(found==count){mergedIds[count]=id;count++;}mergedWeights[found]+=weight;
                }
                double total=0;for(int i=0;i<count;i++)total+=mergedWeights[i];
                if(total<=0)throw new ArgumentException("No native bone weight for refined row");
                double kept=0;int output=(SourceCount+row)*4;
                for(int slot=0;slot<4;slot++)
                {
                    int best=-1;for(int i=0;i<count;i++)if(best<0||mergedWeights[i]>mergedWeights[best])best=i;
                    if(best<0||mergedWeights[best]<=0)break;
                    ids[output+slot]=mergedIds[best];weights[output+slot]=(float)mergedWeights[best];kept+=mergedWeights[best];mergedWeights[best]=0;
                }
                maximumDiscarded=Math.Max(maximumDiscarded,(float)(total-kept));
                for(int slot=0;slot<4;slot++)weights[output+slot]/=(float)kept;
            }
            return maximumDiscarded;
        }
    }
}
