using System;
using System.Threading;

namespace StudioSoftBody
{
    // captureSkin is part of captureNative; contactQuery/Read/Characters/Tail split captureContacts.
    // Managed-allocation profile per pipeline stage. Studio runs Mono's Boehm
    // collector: every full collection stops the game for ~300 ms with the
    // usual 800 MB live heap, and how often it happens is set by how fast the
    // heap grows. Each stage adds the growth of the managed heap across it.
    // A collection inside a stage shows as a drop and is skipped. Worker-thread
    // allocations that overlap a main-thread stage are attributed to that stage,
    // so the figures are approximate but stable over many frames.
    internal static class C2AllocProfile
    {
        internal const int PanelTick=0,WorldTick=1,Configure=2,Prepare=3,CaptureNative=4,Register=5,Seal=6,
            CaptureContacts=7,Publish=8,Submit=9,Finish=10,Brush=11,Worker=12,WorkerDebug=13,CaptureSkin=14,ContactQuery=15,ContactRead=16,ContactCharacters=17,ContactTail=18,Count=19;
        internal static readonly string[] Names={"panel","world","configure","prepare","captureNative","register","seal",
            "captureContacts","publish","submit","finish","brush","worker","workerDebug","captureSkin","contactQuery","contactRead","contactCharacters","contactTail"};
        static readonly long[] bytes=new long[Count];
        static long frames,started=DateTime.UtcNow.Ticks;

        internal static long Mark(){return GC.GetTotalMemory(false);}
        internal static void Add(int slot,ref long mark)
        {
            long now=GC.GetTotalMemory(false),grown=now-mark;mark=now;
            if(grown>0)Interlocked.Add(ref bytes[slot],grown);
        }
        internal static void Frame(){Interlocked.Increment(ref frames);}
        internal static void Reset(){for(int i=0;i<Count;i++)Interlocked.Exchange(ref bytes[i],0);Interlocked.Exchange(ref frames,0);started=DateTime.UtcNow.Ticks;}

        // Bytes per frame per stage, and the total rate per second.
        internal static string Json()
        {
            long n=Math.Max(1,Interlocked.Read(ref frames));double seconds=Math.Max(1e-3,(DateTime.UtcNow.Ticks-started)/1e7);
            long total=0;string body="";
            for(int i=0;i<Count;i++)
            {
                long b=Interlocked.Read(ref bytes[i]);total+=b;
                body+=(body.Length==0?"":",")+"\""+Names[i]+"\":"+(b/n);
            }
            return "{\"frames\":"+n+",\"seconds\":"+seconds.ToString("F1",System.Globalization.CultureInfo.InvariantCulture)+
                ",\"bytesPerFrame\":"+(total/n)+",\"mbPerSecond\":"+(total/seconds/1048576.0).ToString("F2",System.Globalization.CultureInfo.InvariantCulture)+
                ",\"stages\":{"+body+"}}";
        }
    }
}
