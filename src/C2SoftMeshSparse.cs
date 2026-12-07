using System;
using System.Collections.Generic;
using UnityEngine;

namespace StudioSoftBody
{
    // Per-frame host passes over only the rows the solver can move. The body mesh has tens of
    // thousands of rows and the breasts a few thousand; every other row's delta is exactly zero
    // and its display and normal stay the native ones, so visiting it changes nothing.
    internal sealed partial class C2SoftMeshContact
    {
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
            if(!valid){mesh.SparseDisabled=true;mesh.SparseRows=null;return null;}
            mesh.SparseRows=rows;return rows;
        }

        static int[] SparseFor(Lease mesh,int count)
        {
            int[] rows=mesh.SparseRows;
            if(rows==null||mesh.SparseDisabled||rows.Length==0||rows[rows.Length-1]>=count)return null;
            return rows;
        }
    }
}
