using System;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;

namespace StudioSoftBody
{
    // Per-frame host passes over only the rows the solver can move. The body mesh has tens of
    // thousands of rows and the breasts a few thousand; every other row's delta is exactly zero
    // and its display and normal stay the native ones, so visiting it changes nothing.
    internal sealed partial class C2SoftMeshContact
    {
        // Rows the backend can move, triangles touching them, and the closure needed to rebuild
        // their normals exactly as the full pass does (welded seam copies and their faces).
        sealed class SparseNormalTopology
        {
            internal int[] Rows, Triangles, Weld;
            internal int[] MovedTriangles;   // triangle starts with a movable corner: the only faces that can change
            internal int[] Vertices;         // corners of those faces, closed over weld groups: the only normals that can change
            internal int[] BaseTriangles;    // every face touching Vertices: their complete baseline sums
            internal int[] Corners;          // corners of BaseTriangles (and Vertices)
            internal int[] Groups;           // weld groups of Vertices
        }

        // Accepts the movable rows an output carries. The set is fixed for a lease; a different
        // set (or an invalid one) turns the sparse passes off for that lease for good.
        static int[] AcceptSparseRows(Lease mesh,int[] rows,int count)
        {
            if(mesh.SparseDisabled)return null;
            if(rows==null){mesh.SparseRows=null;return null;}
            if(ReferenceEquals(rows,mesh.SparseRows))return rows;
            bool valid=true;
            for(int i=0;i<rows.Length&&valid;i++)valid=rows[i]>=0&&rows[i]<count&&(i==0||rows[i]>rows[i-1]);
            if(valid&&mesh.SparseRows!=null)
            {
                int[] old=mesh.SparseRows;
                if(old.Length!=rows.Length)valid=false;
                else for(int i=0;i<rows.Length&&valid;i++)valid=old[i]==rows[i];
            }
            if(!valid){mesh.SparseDisabled=true;mesh.SparseRows=null;mesh.SparseNormals=null;return null;}
            mesh.SparseRows=rows;return rows;
        }

        static int[] SparseFor(Lease mesh,int count)
        {
            int[] rows=mesh.SparseRows;
            if(rows==null||mesh.SparseDisabled||rows.Length==0||rows[rows.Length-1]>=count)return null;
            return rows;
        }

        static SparseNormalTopology SparseNormalsFor(Lease mesh,int count)
        {
            int[] rows=SparseFor(mesh,count);
            if(rows==null||mesh.Triangles==null||mesh.NormalWeld==null||mesh.NormalWeld.Length!=count)return null;
            SparseNormalTopology t=mesh.SparseNormals;
            if(t!=null&&ReferenceEquals(t.Rows,rows)&&ReferenceEquals(t.Triangles,mesh.Triangles)&&ReferenceEquals(t.Weld,mesh.NormalWeld))return t;
            int[] tri=mesh.Triangles,weld=mesh.NormalWeld;
            bool[] movable=new bool[count],vertex=new bool[count],corner=new bool[count];
            foreach(int r in rows)movable[r]=true;
            List<int> moved=new List<int>();
            for(int f=0;f+2<tri.Length;f+=3)
            {
                int a=tri[f],b=tri[f+1],c=tri[f+2];
                if(!movable[a]&&!movable[b]&&!movable[c])continue;
                moved.Add(f);vertex[a]=vertex[b]=vertex[c]=true;
            }
            bool[] group=new bool[mesh.WeldCompatible.Length];
            for(int v=0;v<count;v++)if(vertex[v]&&weld[v]>=0)group[weld[v]]=true;
            for(int v=0;v<count;v++)if(weld[v]>=0&&group[weld[v]])vertex[v]=true;
            List<int> baseTris=new List<int>();
            for(int f=0;f+2<tri.Length;f+=3)
            {
                int a=tri[f],b=tri[f+1],c=tri[f+2];
                if(!vertex[a]&&!vertex[b]&&!vertex[c])continue;
                baseTris.Add(f);corner[a]=corner[b]=corner[c]=true;
            }
            List<int> verts=new List<int>(),corners=new List<int>(),groups=new List<int>();
            for(int v=0;v<count;v++){if(vertex[v]){verts.Add(v);corner[v]=true;}if(corner[v])corners.Add(v);}
            for(int g=0;g<group.Length;g++)if(group[g])groups.Add(g);
            t=new SparseNormalTopology{Rows=rows,Triangles=tri,Weld=weld,MovedTriangles=moved.ToArray(),Vertices=verts.ToArray(),
                BaseTriangles=baseTris.ToArray(),Corners=corners.ToArray(),Groups=groups.ToArray()};
            mesh.SparseNormals=t;mesh.NormalBaselineValid=false;
            return t;
        }

        // Same sums and rotation as BuildNormalsCore, restricted to the faces and normals that can
        // change. normals already holds the native normals (copied by the caller).
        bool BuildNormalsSparse(Lease mesh,SparseNormalTopology t,Vector3[] delta,Vector3[] normals)
        {
            long lap=Stopwatch.GetTimestamp();
            Vector3[] baseline=mesh.NormalBaseline,displayed=mesh.NormalDisplayed;
            int[] tri=mesh.Triangles;
            if(!mesh.NormalBaselineValid||!mesh.NormalBaselineSparse||mesh.NormalBaselineBlendRevision!=mesh.BlendRevision||
                mesh.NormalBaselineGeometryRevision!=mesh.BaselineRevision||!ReferenceEquals(mesh.NormalBaselineSource,mesh.OriginalVertices))
            {
                mesh.NormalBaselineValid=false;
                foreach(int v in t.Corners)
                {
                    baseline[v]=mesh.OriginalVertices[v]+mesh.BlendOffset[v];
                    if(!Finite(baseline[v]))return false;
                    mesh.NormalBaseWork[v]=Vector3.zero;
                }
                if(mesh.TriangleBaseCross==null||mesh.TriangleBaseCross.Length!=tri.Length/3)
                    mesh.TriangleBaseCross=new Vector3[tri.Length/3];
                foreach(int f in t.BaseTriangles)
                {
                    int a=tri[f],b=tri[f+1],c=tri[f+2];
                    Vector3 old=Vector3.Cross(baseline[b]-baseline[a],baseline[c]-baseline[a]);
                    if(!Finite(old))return false;
                    mesh.TriangleBaseCross[f/3]=old;
                    mesh.NormalBaseWork[a]+=old;mesh.NormalBaseWork[b]+=old;mesh.NormalBaseWork[c]+=old;
                }
                foreach(int g in t.Groups)mesh.WeldBaseWork[g]=Vector3.zero;
                foreach(int v in t.Vertices){int g=mesh.NormalWeld[v];if(g>=0)mesh.WeldBaseWork[g]+=mesh.NormalBaseWork[v];}
                mesh.NormalBaselineSource=mesh.OriginalVertices;mesh.NormalBaselineBlendRevision=mesh.BlendRevision;
                mesh.NormalBaselineGeometryRevision=mesh.BaselineRevision;mesh.NormalBaselineValid=true;mesh.NormalBaselineSparse=true;normalBaselineBuilds++;
            }
            Lap(ref lap,5);
            Vector3[] work=mesh.NormalDeformedWork;
            foreach(int v in t.Vertices)
            {
                displayed[v]=baseline[v]+delta[v];if(!Finite(displayed[v]))return false;
                work[v]=mesh.NormalBaseWork[v];
            }
            Lap(ref lap,6);
            foreach(int f in t.MovedTriangles)
            {
                int a=tri[f],b=tri[f+1],c=tri[f+2];
                Vector3 da=delta[a],db=delta[b],dc=delta[c];
                if(da.x==0f&&da.y==0f&&da.z==0f&&db.x==0f&&db.y==0f&&db.z==0f&&dc.x==0f&&dc.y==0f&&dc.z==0f)continue;
                Vector3 pa=displayed[a],pb=displayed[b],pc=displayed[c],old=mesh.TriangleBaseCross[f/3];
                float ux=pb.x-pa.x,uy=pb.y-pa.y,uz=pb.z-pa.z,vx=pc.x-pa.x,vy=pc.y-pa.y,vz=pc.z-pa.z;
                float nx=uy*vz-uz*vy-old.x,ny=uz*vx-ux*vz-old.y,nz=ux*vy-uy*vx-old.z;
                if(!Finite(nx)||!Finite(ny)||!Finite(nz))return false;
                work[a].x+=nx;work[a].y+=ny;work[a].z+=nz;work[b].x+=nx;work[b].y+=ny;work[b].z+=nz;work[c].x+=nx;work[c].y+=ny;work[c].z+=nz;
            }
            Lap(ref lap,7);
            foreach(int g in t.Groups){mesh.WeldDeformedWork[g]=Vector3.zero;mesh.WeldCompatible[g]=true;}
            foreach(int v in t.Vertices)
            {
                int g=mesh.NormalWeld[v];if(g<0)continue;
                int head=mesh.NormalWeldHeads[g];
                if(!Exact(baseline[v],baseline[head])||!Exact(displayed[v],displayed[head]))mesh.WeldCompatible[g]=false;
                mesh.WeldDeformedWork[g]+=work[v];
            }
            Lap(ref lap,8);
            int n=t.Vertices.Length,chunks=C2HostParallel.ChunkCount(n);
            for(int c=0;c<chunks;c++)normalFail[c]=false;
            normalMesh=mesh;normalOut=normals;normalRowList=t.Vertices;
            try { C2HostParallel.For(n,chunks,NormalRows); } finally { normalMesh=null;normalOut=null;normalRowList=null; }
            Lap(ref lap,9);
            for(int c=0;c<chunks;c++)if(normalFail[c])return false;
            return true;
        }

        // Test switch: after each sparse normal build, rebuild with the full pass into a scratch
        // buffer and count rows that differ (exact bits). The full pass invalidates the sparse
        // baseline, so the next frame rebuilds it: slow, for verification only.
        internal static bool SparseCheck;
        internal static long SparseChecks, SparseMismatchRows, SparseMismatchFrames;
        internal static float SparseMaxError;
        Vector3[] sparseCheckScratch;
        void CheckSparseNormals(Lease mesh,Vector3[] delta,Vector3[] sparse)
        {
            if(sparseCheckScratch==null||sparseCheckScratch.Length!=sparse.Length)sparseCheckScratch=new Vector3[sparse.Length];
            Vector3[] full=sparseCheckScratch;
            Array.Copy(mesh.OriginalNormals,full,full.Length);
            mesh.NormalBaselineValid=false;
            bool ok=BuildNormalsFull(mesh,delta,full);
            mesh.NormalBaselineValid=false;
            SparseChecks++;
            if(!ok){SparseMismatchFrames++;return;}
            int bad=0;
            for(int v=0;v<full.Length;v++)
                if(!Exact(full[v],sparse[v])){bad++;SparseMaxError=Mathf.Max(SparseMaxError,(full[v]-sparse[v]).magnitude);}
            if(bad>0){SparseMismatchFrames++;SparseMismatchRows+=bad;}
        }
    }
}
