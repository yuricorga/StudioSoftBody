using System;
using System.Threading;

namespace StudioSoftBody
{
    // Fork-join for loops whose rows do not depend on each other: every row gets the value the
    // serial loop gives it. One per character for the skin, one for the main thread (C2HostParallel).
    // No Monitor here: in the game's Mono a thread that has to wait for a lock can sleep 100 ms
    // although it was let go at once, which showed as a hitch every ten seconds or so.
    // The chunks are taken one by one by whoever is free, the caller too. Waking a sleeping thread takes
    // about 0.2 ms, as long as many of these loops: the caller never waits for a helper that is still
    // waking up, only for a chunk one has begun, and a helper that comes too late goes back to sleep. So none
    // has to wait awake for the next loop: three of them doing that all through a frame kept more than one
    // processor core busy for nothing, and the frame was no shorter for it.
    internal sealed class C2WorkerPool : IDisposable
    {
        internal delegate void Body(int start, int end, int chunk);
        internal static int Threads = Math.Max(0, Math.Min(3, Environment.ProcessorCount / 2 - 2)); // besides the calling one
        readonly int helpers; readonly string name; Thread[] threads; AutoResetEvent[] go; int[] asleep;
        Body job; int count, remaining; Exception failure; volatile bool disposed;
        long ticket; // which loop (from bit 16), how many chunks it has (8 to 15), and the next one nobody has taken (0 to 7)
        internal C2WorkerPool() : this(Threads, "Soft body skin worker ") { }
        internal C2WorkerPool(int helpers, string name) { this.helpers = helpers; this.name = name; }

        // least: rows a chunk must have to be worth handing over.
        internal void For(int rows, int least, Body body) { Run(rows, Math.Min(helpers + 1, rows / Math.Max(1, least)), body); }
        internal void Run(int rows, int parts, Body body)
        {
            parts = Math.Min(parts, helpers + 1);
            if (parts <= 1 || disposed) { if (rows > 0) body(0, rows, 0); return; }
            Start(rows, parts, body, parts - 1); Join(null);
        }
        // One piece of work for a helper while the caller does something else, until its Join: that does it itself if no helper has begun yet.
        internal void Begin(Body body) { Start(1, 1, body, 1); }
        void Start(int rows, int parts, Body body, int wake)
        {
            if (threads == null)
            {
                threads = new Thread[helpers]; go = new AutoResetEvent[helpers]; asleep = new int[helpers];
                for (int i = 0; i < helpers; ++i) go[i] = new AutoResetEvent(false);
                for (int i = 0; i < helpers; ++i)
                { int me = i; threads[i] = new Thread(delegate() { Loop(me); }); threads[i].IsBackground = true; threads[i].Name = name + (i + 1); threads[i].Start(); }
            }
            // All chunks of the last loop are taken and done: nobody reads these until the ticket says a new one is there.
            job = body; count = rows; failure = null; Interlocked.Exchange(ref remaining, parts);
            Interlocked.Exchange(ref ticket, (Interlocked.Read(ref ticket) >> 16) + 1 << 16 | (long)parts << 8);
            for (int i = 0; i < helpers && i < wake; ++i) Wake(i);
        }
        // Until all of it is done. used: a pool that work uses itself; the caller lends it a hand meanwhile (null: none).
        internal void Join(C2WorkerPool used)
        {
            while (Take()) { }
            for (int spin = 0; Interlocked.CompareExchange(ref remaining, 0, 0) > 0; ++spin) if (used != null && used.Take()) spin = 0; else if (spin < 2000) Thread.SpinWait(20); else Thread.Sleep(0);
            job = null; Exception failed = failure;
            if (failed != null) throw new InvalidOperationException("soft body worker failed: " + failed.Message, failed);
        }
        static int End(int chunk, int rows, int parts) { return (int)((long)rows * (chunk + 1) / parts); }
        void Wake(int i) { if (Interlocked.CompareExchange(ref asleep[i], 0, 1) == 1) go[i].Set(); }
        // Does one chunk; false when none is left. What it reads belongs to the ticket: as long as a chunk
        // is free the loop is not over, and if the ticket changed meanwhile the exchange fails.
        bool Take()
        {
            while (true)
            {
                long now = Interlocked.Read(ref ticket); int chunk = (int)(now & 255), parts = (int)(now >> 8 & 255), rows = count; Body body = job;
                if (chunk >= parts) return false;
                if (Interlocked.CompareExchange(ref ticket, now + 1, now) != now) continue;
                try { body(End(chunk - 1, rows, parts), End(chunk, rows, parts), chunk); }
                catch (Exception e) { Interlocked.CompareExchange(ref failure, e, null); }
                Interlocked.Decrement(ref remaining); return true;
            }
        }

        void Loop(int me)
        {
            while (!disposed)
            {
                long seen = Interlocked.Read(ref ticket) >> 16; while (Take()) { }
                // Says it sleeps, then looks once more: a loop set in between either is seen here or sets the event.
                Interlocked.Exchange(ref asleep[me], 1);
                if ((Interlocked.Read(ref ticket) >> 16 != seen || disposed) && Interlocked.CompareExchange(ref asleep[me], 0, 1) == 1) continue;
                go[me].WaitOne();
            }
        }
        public void Dispose() { disposed = true; if (threads != null) for (int i = 0; i < helpers; ++i) Wake(i); }
    }

    // A lock for a few assignments: waits by spinning, never asleep (see C2WorkerPool). Not reentrant.
    internal sealed class C2BriefLock
    {
        int held;
        internal void Enter() { for (int spin = 0; Interlocked.CompareExchange(ref held, 1, 0) != 0; ++spin) if (spin < 200) Thread.SpinWait(20); else Thread.Sleep(0); }
        internal void Exit() { Interlocked.Exchange(ref held, 0); }
    }
}
