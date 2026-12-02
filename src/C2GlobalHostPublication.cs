using System;
using System.Collections.Generic;

namespace StudioSoftBody
{
    internal static class C2GlobalHostPublication
    {
        // All hosts have already captured native poses and immutable contacts.
        // Nothing below waits for a worker. Results enter the display together.
        internal static long Publish(IList<C2SkinContact> actors)
        {bool restored;return Publish(actors,out restored);}
        internal static long Publish(IList<C2SkinContact> actors,out bool restored)
        {
            restored=false;
            long sequence=0;bool complete=actors.Count>0;
            for(int i=0;i<actors.Count;i++)
            {
                actors[i].ConsumeGlobalResults();long candidate=actors[i].PendingGlobalCohort;
                if(candidate==0||(sequence!=0&&candidate!=sequence))complete=false;
                if(sequence==0)sequence=candidate;
            }
            bool invalid=false;
            for(int i=0;i<actors.Count;i++)if(actors[i].GlobalDisplayInvalid)invalid=true;
            if(!invalid&&complete&&sequence>0)
            {
                // Every actor's new result already matches its display: accept it without uploading.
                bool settled=true;
                for(int i=0;i<actors.Count&&settled;i++)settled=actors[i].GlobalSettled;
                if(settled){for(int i=0;i<actors.Count;i++)actors[i].AcceptSettled();return sequence;}
                if(Transaction(actors,sequence))return sequence;
            }
            // Incomplete, late, unsupported and rejected incoming cohorts do
            // not erase the last accepted finite display or dispose its solver.
            // Native blends and poses may change while physics is in flight.
            // Reconstruct retained displays without advancing their solver age.
            Transaction(actors,0);return 0;
        }

        static bool Transaction(IList<C2SkinContact> actors,long sequence)
        {
            object[] prepared=new object[actors.Count];
            for(int i=0;i<actors.Count;i++)
            {
                prepared[i]=actors[i].PrepareGlobalPublication(sequence);
                if(prepared[i]==null)return false;
            }
            try
            {
                for(int i=0;i<actors.Count;i++)actors[i].CommitGlobalPublication(prepared[i]);
                for(int i=0;i<actors.Count;i++)actors[i].AcceptGlobalPublication(prepared[i]);
                return true;
            }
            catch
            {
                Exception rollbackFailure=null;
                for(int i=actors.Count-1;i>=0;i--)
                    try{actors[i].RollbackGlobalPublication(prepared[i]);}catch(Exception error){rollbackFailure=error;}
                if(rollbackFailure!=null)throw new InvalidOperationException("Scene cohort restoration failed",rollbackFailure);
                throw;
            }
        }
    }
}
