using System;

namespace StudioSoftBody
{
    // Numeric-only research preparation. It does not own a Unity Mesh, register a
    // factory or alter source geometry. All hot-path work writes caller buffers.
    internal sealed class C2RefinedRenderLayout
    {
        internal readonly int SourceCount, RenderCount;
        internal readonly int[] SourceTriangles, RefinedTriangles, ParentFaces;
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
        // Exact target = barycentric interpolation of ORIGINAL posed vertices.
        // Compensate the clone GPU's interpolated four-weight map in bind space.
        // Original source rows remain bit-identical; only appended baselines change.
        internal bool TryNativeBaseline(float[] originalNativeWorld,float[] boneMaps,int[] ids,float[] weights,
            float[] authoredBase,float[] blendOffset,float[] correctedBase,out string reason)
        {
            reason=null;
            if(originalNativeWorld==null||originalNativeWorld.Length!=SourceCount*3||boneMaps==null||boneMaps.Length%12!=0||
                ids==null||weights==null||ids.Length!=RenderCount*4||weights.Length!=ids.Length||authoredBase==null||
                authoredBase.Length!=RenderCount*3||blendOffset==null||blendOffset.Length!=authoredBase.Length||
                correctedBase==null||correctedBase.Length!=authoredBase.Length)
            {reason="Native refinement layout mismatch";return false;}
            Array.Copy(authoredBase,correctedBase,authoredBase.Length);double[] m=new double[12];
            for(int row=SourceCount;row<RenderCount;row++)
            {
                int recipe=(row-SourceCount)*3;double tx=0,ty=0,tz=0;
                for(int j=0;j<3;j++)
                {int at=SourceTriangles[recipe+j]*3;double w=SourceBarycentric[recipe+j];tx+=originalNativeWorld[at]*w;ty+=originalNativeWorld[at+1]*w;tz+=originalNativeWorld[at+2]*w;}
                Array.Clear(m,0,12);
                for(int slot=0;slot<4;slot++)
                {
                    int at=row*4+slot;double w=weights[at];int b=ids[at]*12;
                    if(!Finite(w)||w<0){reason="Invalid weighted clone weight";return false;}
                    if(w==0)continue;
                    if(b<0||b+11>=boneMaps.Length){reason="Invalid weighted clone map";return false;}
                    for(int j=0;j<12;j++)m[j]+=w*boneMaps[b+j];
                }
                int p=row*3;double x=authoredBase[p]+blendOffset[p],y=authoredBase[p+1]+blendOffset[p+1],z=authoredBase[p+2]+blendOffset[p+2];
                double dx=tx-(m[0]*x+m[1]*y+m[2]*z+m[3]),dy=ty-(m[4]*x+m[5]*y+m[6]*z+m[7]),dz=tz-(m[8]*x+m[9]*y+m[10]*z+m[11]);
                double c00=m[5]*m[10]-m[6]*m[9],c01=m[2]*m[9]-m[1]*m[10],c02=m[1]*m[6]-m[2]*m[5];
                double c10=m[6]*m[8]-m[4]*m[10],c11=m[0]*m[10]-m[2]*m[8],c12=m[2]*m[4]-m[0]*m[6];
                double c20=m[4]*m[9]-m[5]*m[8],c21=m[1]*m[8]-m[0]*m[9],c22=m[0]*m[5]-m[1]*m[4];
                double det=m[0]*c00+m[1]*c10+m[2]*c20,scale=0;
                for(int r=0;r<3;r++)for(int column=0;column<3;column++)scale=Math.Max(scale,Math.Abs(m[r*4+column]));
                if(!Finite(det)||scale<=0||Math.Abs(det)<=scale*scale*scale*1e-8){reason="Singular refined native skin map";return false;}
                double a=authoredBase[p]+(c00*dx+c01*dy+c02*dz)/det;
                double b0=authoredBase[p+1]+(c10*dx+c11*dy+c12*dz)/det;
                double c=authoredBase[p+2]+(c20*dx+c21*dy+c22*dz)/det;
                if(!Finite(a)||!Finite(b0)||!Finite(c)||Math.Abs(a)>1e6||Math.Abs(b0)>1e6||Math.Abs(c)>1e6)
                {reason="Refinement native compensation overflow";return false;}
                correctedBase[p]=(float)a;correctedBase[p+1]=(float)b0;correctedBase[p+2]=(float)c;
            }
            return true;
        }
    }
}
