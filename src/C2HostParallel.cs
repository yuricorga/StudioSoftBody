using System;

namespace StudioSoftBody
{
    // Fork-join for the host's per-row main-thread loops (skinning, refined baseline,
    // consume). The main thread runs chunk 0 and waits for the others. Callers only
    // pass loops whose rows are independent, so every row gets exactly the value the
    // serial loop gives it; only the order of independent writes changes.
    internal static class C2HostParallel
    {
        internal const int MaxChunks = 8;
        // Rows below this per chunk are not worth a wake-up.
        internal static int MinRowsPerChunk = 384;
        // The solver keeps two threads busy; leave the render thread and those free.
        static readonly int helpers = Math.Max(0, Math.Min(MaxChunks - 1, Math.Min(3, Environment.ProcessorCount - 4)));
        static readonly C2WorkerPool pool = new C2WorkerPool(helpers, "Soft body host worker ");

        internal static int ChunkCount(int count) { return Math.Max(1, Math.Min(helpers + 1, count / Math.Max(1, MinRowsPerChunk))); }
        // Runs body over [0, count) as `chunks` contiguous ranges with chunk ids 0..chunks-1.
        internal static void For(int count, int chunks, C2WorkerPool.Body body)
        { if (chunks <= 1) body(0, count, 0); else pool.Run(count, chunks, body); }
    }
}
