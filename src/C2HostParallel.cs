using System;
using System.Threading;

namespace StudioSoftBody
{
    // Fork-join for the host's per-row main-thread loops (skinning, refined baseline,
    // consume). The main thread runs chunk 0 and waits for the others. Callers only
    // pass loops whose rows are independent, so every row gets exactly the value the
    // serial loop gives it; only the order of independent writes changes.
    internal static class C2HostParallel
    {
        internal delegate void RangeBody(int start, int end, int chunk);
        internal const int MaxChunks = 8;
        // Rows below this per chunk are not worth a wake-up.
        internal static int MinRowsPerChunk = 384;
        static Thread[] threads;
        static readonly object gate = new object();
        static RangeBody job;
        static int jobCount, jobChunks, generation, remaining;
        static Exception failure;

        static void Ensure()
        {
            if (threads != null) return;
            // The solver keeps two threads busy; leave the render thread and those free.
            int n = Math.Max(0, Math.Min(MaxChunks - 1, Math.Min(3, Environment.ProcessorCount - 4)));
            threads = new Thread[n];
            for (int i = 0; i < n; i++)
            {
                int id = i + 1;
                Thread t = new Thread(delegate () { Loop(id); });
                t.IsBackground = true; t.Name = "Soft body host worker " + id;
                threads[i] = t; t.Start();
            }
        }

        internal static int ChunkCount(int count)
        {
            Ensure();
            return Math.Max(1, Math.Min(threads.Length + 1, count / Math.Max(1, MinRowsPerChunk)));
        }

        static int End(int chunk, int count, int chunks) { return (int)((long)count * (chunk + 1) / chunks); }

        // Runs body over [0, count) as `chunks` contiguous ranges with chunk ids 0..chunks-1.
        internal static void For(int count, int chunks, RangeBody body)
        {
            if (chunks <= 1) { body(0, count, 0); return; }
            lock (gate)
            {
                job = body; jobCount = count; jobChunks = chunks; remaining = chunks - 1; failure = null;
                generation++; Monitor.PulseAll(gate);
            }
            Exception own = null;
            try { body(0, End(0, count, chunks), 0); } catch (Exception e) { own = e; }
            Exception other;
            lock (gate) { while (remaining > 0) Monitor.Wait(gate); job = null; other = failure; failure = null; }
            if (own != null) throw own;
            if (other != null) throw new InvalidOperationException("soft body host worker failed: " + other.Message, other);
        }

        static void Loop(int id)
        {
            int seen = 0;
            while (true)
            {
                RangeBody body; int count, chunks;
                lock (gate)
                {
                    while (generation == seen) Monitor.Wait(gate);
                    seen = generation; body = job; count = jobCount; chunks = jobChunks;
                }
                if (body == null || id >= chunks) continue;
                Exception error = null;
                try { body(End(id - 1, count, chunks), End(id, count, chunks), id); } catch (Exception e) { error = e; }
                lock (gate)
                {
                    if (error != null && failure == null) failure = error;
                    if (--remaining == 0) Monitor.PulseAll(gate);
                }
            }
        }
    }
}
