using System;
using System.Threading;

namespace StudioSoftBody
{
    // Fork-join for a solver worker's own loops after the solve (C2HostParallel serves the main
    // thread only). One per character. Only for loops whose rows do not depend on each other:
    // every row gets the value the serial loop gives it.
    // Waking a sleeping thread takes the game's Mono about 0.2 ms, as long as many of these loops:
    // a helper that finished one spins a moment (SpinMs) for the next before it goes to sleep.
    internal sealed class C2WorkerPool : IDisposable
    {
        internal delegate void Body(int start, int end, int chunk);
        internal static int Threads = Math.Max(0, Math.Min(3, Environment.ProcessorCount / 2 - 2)); // besides the calling one
        internal static double SpinMs = .3;
        readonly object gate = new object(); Thread[] threads;
        Body job; int count, chunks, remaining, sleeping; volatile int generation; Exception failure; volatile bool disposed;

        // least: rows a chunk must have to be worth handing over.
        internal void For(int rows, int least, Body body)
        {
            int parts = Math.Min(Threads + 1, rows / Math.Max(1, least));
            if (parts <= 1 || disposed) { if (rows > 0) body(0, rows, 0); return; }
            if (threads == null)
            {
                threads = new Thread[Threads];
                for (int i = 0; i < threads.Length; ++i)
                { int id = i + 1; threads[i] = new Thread(delegate() { Loop(id); }); threads[i].IsBackground = true; threads[i].Name = "Soft body skin worker " + id; threads[i].Start(); }
            }
            lock (gate)
            {
                // Every helper reports, also one without a part: none is still reading this job when the next is set.
                job = body; count = rows; chunks = parts; failure = null; Interlocked.Exchange(ref remaining, Threads); ++generation;
                if (sleeping > 0) Monitor.PulseAll(gate);
            }
            Exception own = null, other;
            try { body(0, End(0, rows, parts), 0); } catch (Exception e) { own = e; }
            for (int spin = 0; Interlocked.CompareExchange(ref remaining, 0, 0) > 0; ++spin) if (spin < 2000) Thread.SpinWait(20); else Thread.Sleep(0);
            job = null; other = failure;
            if (own != null) throw own;
            if (other != null) throw new InvalidOperationException("skin worker failed: " + other.Message, other);
        }
        static int End(int chunk, int rows, int parts) { return (int)((long)rows * (chunk + 1) / parts); }

        void Loop(int id)
        {
            int seen = 0; long limit = (long)(SpinMs * .001 * System.Diagnostics.Stopwatch.Frequency);
            while (true)
            {
                long from = System.Diagnostics.Stopwatch.GetTimestamp();
                while (generation == seen && !disposed && System.Diagnostics.Stopwatch.GetTimestamp() - from < limit) Thread.SpinWait(20);
                Body body; int rows, parts;
                lock (gate)
                {
                    while (generation == seen && !disposed) { ++sleeping; Monitor.Wait(gate); --sleeping; }
                    if (disposed) return;
                    seen = generation; body = job; rows = count; parts = chunks;
                }
                try { if (id < parts) body(End(id - 1, rows, parts), End(id, rows, parts), id); }
                catch (Exception e) { lock (gate) if (failure == null) failure = e; }
                Interlocked.Decrement(ref remaining);
            }
        }
        public void Dispose() { lock (gate) { disposed = true; Monitor.PulseAll(gate); } }
    }
}
