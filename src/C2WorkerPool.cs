using System;
using System.Threading;

namespace StudioSoftBody
{
    // Fork-join for loops whose rows do not depend on each other: every row gets the value the
    // serial loop gives it. One per character for the skin, one for the main thread (C2HostParallel).
    // No Monitor here: in the game's Mono a thread that has to wait for a lock can sleep 100 ms
    // although it was let go at once, which showed as a hitch every ten seconds or so.
    // Waking a sleeping thread takes about 0.2 ms, as long as many of these loops: a helper that
    // finished one spins a moment (SpinMs) for the next before it goes to sleep.
    internal sealed class C2WorkerPool : IDisposable
    {
        internal delegate void Body(int start, int end, int chunk);
        internal static int Threads = Math.Max(0, Math.Min(3, Environment.ProcessorCount / 2 - 2)); // besides the calling one
        internal static double SpinMs = .3;
        readonly int helpers; readonly string name; Thread[] threads; AutoResetEvent[] go; int[] asleep;
        Body job; int count, chunks, remaining; volatile int generation; Exception failure; volatile bool disposed;
        internal C2WorkerPool() : this(Threads, "Soft body skin worker ") { }
        internal C2WorkerPool(int helpers, string name) { this.helpers = helpers; this.name = name; }

        // least: rows a chunk must have to be worth handing over.
        internal void For(int rows, int least, Body body) { Run(rows, Math.Min(helpers + 1, rows / Math.Max(1, least)), body); }
        internal void Run(int rows, int parts, Body body)
        {
            parts = Math.Min(parts, helpers + 1);
            if (parts <= 1 || disposed) { if (rows > 0) body(0, rows, 0); return; }
            if (threads == null)
            {
                threads = new Thread[helpers]; go = new AutoResetEvent[helpers]; asleep = new int[helpers];
                for (int i = 0; i < helpers; ++i) go[i] = new AutoResetEvent(false);
                for (int i = 0; i < helpers; ++i)
                { int id = i + 1; threads[i] = new Thread(delegate() { Loop(id); }); threads[i].IsBackground = true; threads[i].Name = name + id; threads[i].Start(); }
            }
            // Every helper reports, also one without a part: none is still reading this job when the next is set.
            job = body; count = rows; chunks = parts; failure = null; Interlocked.Exchange(ref remaining, helpers);
            Next();
            Exception own = null, other;
            try { body(0, End(0, rows, parts), 0); } catch (Exception e) { own = e; }
            for (int spin = 0; Interlocked.CompareExchange(ref remaining, 0, 0) > 0; ++spin) if (spin < 2000) Thread.SpinWait(20); else Thread.Sleep(0);
            job = null; other = failure;
            if (own != null) throw own;
            if (other != null) throw new InvalidOperationException("soft body worker failed: " + other.Message, other);
        }
        static int End(int chunk, int rows, int parts) { return (int)((long)rows * (chunk + 1) / parts); }
        void Next()
        {
            Interlocked.Increment(ref turn); generation = turn; Thread.MemoryBarrier();
            for (int i = 0; i < helpers; ++i) if (Interlocked.CompareExchange(ref asleep[i], 0, 1) == 1) go[i].Set();
        }
        int turn;

        void Loop(int id)
        {
            int seen = 0, me = id - 1; long limit = (long)(SpinMs * .001 * System.Diagnostics.Stopwatch.Frequency);
            while (true)
            {
                long from = System.Diagnostics.Stopwatch.GetTimestamp();
                while (generation == seen && !disposed && System.Diagnostics.Stopwatch.GetTimestamp() - from < limit) Thread.SpinWait(20);
                while (generation == seen && !disposed)
                {
                    // Says it sleeps, then looks once more: a job set in between either is seen here or sets the event.
                    Interlocked.Exchange(ref asleep[me], 1);
                    if ((generation != seen || disposed) && Interlocked.CompareExchange(ref asleep[me], 0, 1) == 1) break;
                    go[me].WaitOne();
                }
                if (disposed) return;
                seen = generation; Thread.MemoryBarrier();
                Body body = job; int rows = count, parts = chunks;
                try { if (id < parts) body(End(id - 1, rows, parts), End(id, rows, parts), id); }
                catch (Exception e) { Interlocked.CompareExchange(ref failure, e, null); }
                Interlocked.Decrement(ref remaining);
            }
        }
        public void Dispose() { disposed = true; if (threads != null) Next(); }
    }

    // A lock for a few assignments: waits by spinning, never asleep (see C2WorkerPool). Not reentrant.
    internal sealed class C2BriefLock
    {
        int held;
        internal void Enter() { for (int spin = 0; Interlocked.CompareExchange(ref held, 1, 0) != 0; ++spin) if (spin < 200) Thread.SpinWait(20); else Thread.Sleep(0); }
        internal void Exit() { Interlocked.Exchange(ref held, 0); }
    }
}
