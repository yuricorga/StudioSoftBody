using System;
using System.Security.Cryptography;
using System.Threading;

namespace StudioSoftBody
{
    internal sealed class C2FastSoftFactory : IC2DeformationFactory
    {
        readonly string bankPath;
        internal C2FastSoftFactory(string preparedBankPath) { bankPath = preparedBankPath; }
        public IC2DeformationBackend Create(C2DeformationDefinition definition)
        {
            if (!definition.Body) throw new ArgumentException("The breast bank supports the body mesh only; garments stay native");
            return new C2FastSoftBackend(definition, bankPath);
        }
    }

    // Breast skin subdivision (C2BreastSubdivision). Prepared once per body mesh when a
    // character is enabled. Any failure keeps the body's own mesh: subdivision is never a
    // reason for the soft body not to run.
    internal sealed class C2FastSoftRefinedFactory : IC2RefinedDeformationFactory
    {
        readonly C2FastSoftFactory inner; readonly string bankPath; readonly int parts; // each breast triangle is split in (0: not)
        internal C2FastSoftRefinedFactory(string preparedBankPath, int skinDetail) { parts = skinDetail >= 4 ? 4 : skinDetail >= 2 ? 2 : 0; bankPath = preparedBankPath; inner = new C2FastSoftFactory(preparedBankPath); }
        public IC2DeformationBackend Create(C2DeformationDefinition definition) { return inner.Create(definition); }

        static readonly object cacheGate = new object();
        static readonly System.Collections.Generic.Dictionary<string, C2RefinedRenderLayout> layouts = new System.Collections.Generic.Dictionary<string, C2RefinedRenderLayout>();
        static C2PreparedNativeBank bankCache; static string bankCachePath;

        public C2RefinedRenderLayout PrepareRenderLayout(C2DeformationDefinition source)
        {
            if (source == null || !source.Body || parts == 0) return null;
            try
            {
                string identity = C2RefinementValidation.SourceIdentity(source), key = identity + "/" + parts + (source.NippleSides != null ? "/n" : "");
                lock (cacheGate)
                {
                    C2RefinedRenderLayout cached;
                    if (layouts.TryGetValue(key, out cached)) return cached;
                    long started = System.Diagnostics.Stopwatch.GetTimestamp();
                    if (bankCache == null || bankCachePath != bankPath) { bankCache = C2PreparedNativeBank.Load(C2NativeRuntime.ReadBank(bankPath)); bankCachePath = bankPath; }
                    C2PreparedNativeBank bank = bankCache;
                    if (source.BindVertices.Length != bank.SourceVertexCount * 3 || C2PreparedNativeBank.SourceIdentity(source) != bank.SourceGeometryHash)
                    {
                        string why; bank = bank.RemapToSource(source, out why);
                        if (bank == null) { SBPlugin.LogWarning("Breast skin detail off for " + source.SourceName + ": " + why); return null; }
                    }
                    int count = source.BindVertices.Length / 3; bool[] selected = new bool[count];
                    foreach (int id in bank.SimulatedSourceVertexIds()) if (id >= 0 && id < count) selected[id] = true;
                    // A nipple is firm and small: its own vertices are enough (see FirmNipples).
                    if (source.NippleSides != null && source.NippleSides.Length == count)
                        for (int i = 0; i < count; ++i) if (source.NippleSides[i] != 0) selected[i] = false;
                    C2RefinedRenderLayout layout = C2BreastSubdivision.Build(count, source.Triangles, selected, 1, identity, parts == 2 ? source.BindVertices : null);
                    C2RefinementValidation.Validate(layout, source); C2BreastSubdivision.Straighten(layout);
                    if (layouts.Count > 8) layouts.Clear();
                    layouts[key] = layout;
                    SBPlugin.LogInfo(string.Format("Breast skin detail x{0}: {1} -> {2} vertices for {3} ({4:F0} ms)", parts, count, layout.RenderCount, source.SourceName,
                        (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000.0 / System.Diagnostics.Stopwatch.Frequency));
                    return layout;
                }
            }
            catch (Exception error)
            {
                SBPlugin.LogWarning("Breast skin detail off for " + source.SourceName + ": " + error.GetType().Name + ": " + error.Message);
                return null;
            }
        }
    }

    // In-process soft-body solver. The solve for a
    // submitted frame starts immediately on a background thread and is normally
    // complete before the next Unity frame consumes it: one frame of latency
    // instead of hundreds of milliseconds.
    internal sealed class C2FastSoftBackend : IC2DeformationBackend, IC2SimulatedSourceDomain, IC2DeformationDiagnostics, IC2DebugFramePresenter, IC2RestState
    {
        internal static int SubstepHz = 480;
        internal static float Friction = .35f, SkinMargin = .0025f, VolumeStiffness = 1f;
        SBSettings settings = SBSettings.Default; // worker: the character's settings, as its last frame brought them
        // For the panel: litres of one breast (0: not measured yet), which volume, and time of the last step.
        internal volatile float Litres, Milliseconds; internal volatile bool Small;
        internal const float RestDistance = .0005f, RestSpeed = .01f;
        volatile bool resting;
        public bool Resting { get { return resting; } }
        internal static bool DebugCarriesStep = false;   // test probes: copy prop poses and skin output into the debug frame
        internal static bool Parallel = true;

        readonly C2BriefLock gate = new C2BriefLock();
        readonly AutoResetEvent wake = new AutoResetEvent(false);
        readonly C2DeformationDefinition definition;
        readonly string bankPath;
        readonly Thread thread; readonly C2WorkerPool pool = new C2WorkerPool(); // the pool: skin loops after the solve
        C2DeformationInput pending;
        C2DeformationOutput completed;
        volatile bool disposed; bool resetRequested;
        volatile int[] simulatedSourceVertexIds;
        volatile string failure = "";
        // diagnostics
        bool diagEnabled, diagPaused; int diagStep, diagStepSeen; volatile C2DeformationDebugFrame debugFrame;

        // worker-owned
        C2PreparedNativeBank bank;
        C2FastSoftSolver solver;
        // Small breasts use a lighter volume made for them (C2VolumeFit), with firmer settings to match it.
        internal static float SmallFrequency = 3f, SmallElasticity = 2f, SmallFreedom = .3f, SmallContact = .3f, SmallPull = 1.5f;
        internal static int SmallPasses = 8; // its points are far apart for the size of the breast: without this the skin shows facets
        C2PreparedNativeBank largeBank, smallBank; bool small, sizeKnown, smallWanted, smallFailed;
        int[] paintOf, domainIds; float[] paintElasticity, paintDamping;
        readonly C2FastSoftParams parameters = new C2FastSoftParams();
        C2FastColliders colliders; // of the step being solved
        float[] refs;
        readonly float[][] outputs = new float[3][];
        int outputIndex;
        double lastTime = double.NaN;
        long lastMutation = -1; int weightAge; float[] lastElasticityMap, lastDampingMap;
        int[] remap = new int[1];
        // Distance grids for rigid props, keyed by the exporter's immutable vertex array.
        static readonly object sdfGate = new object();
        static readonly System.Collections.Generic.Dictionary<float[], C2FastSdf> sdfCache = new System.Collections.Generic.Dictionary<float[], C2FastSdf>();
        static readonly System.Collections.Generic.HashSet<float[]> sdfBuilding = new System.Collections.Generic.HashSet<float[]>();
        readonly float[] rotationScratch = new float[9];
        readonly float[][] debugNodes = new float[3][], debugRefs = new float[3][]; int debugNodeIndex;
        float[] presentWorld, presentRefs, presented; // main thread only
        int sdfPending;

        static C2FastSdf GetSdf(float[] vertices, int[] triangles, out bool pending)
        {
            pending = false;
            lock (sdfGate)
            {
                C2FastSdf ready;
                if (sdfCache.TryGetValue(vertices, out ready)) return ready;
                if (sdfBuilding.Contains(vertices)) { pending = true; return null; }
                if (sdfCache.Count > 64) sdfCache.Clear();
                sdfBuilding.Add(vertices);
            }
            pending = true;
            ThreadPool.QueueUserWorkItem(delegate
            {
                C2FastSdf built = null;
                try { built = C2FastSdf.Build(vertices, triangles); } catch (Exception) { }
                lock (sdfGate) { sdfBuilding.Remove(vertices); if (built != null) sdfCache[vertices] = built; }
            });
            return null;
        }

        internal C2FastSoftBackend(C2DeformationDefinition source, string preparedBankPath)
        {
            definition = source; bankPath = preparedBankPath;
            thread = new Thread(Run); thread.IsBackground = true; thread.Name = "Soft body fast solver"; thread.Start();
        }

        public int[] GetSimulatedSourceVertices()
        { int[] ids = disposed ? null : simulatedSourceVertexIds; return ids == null ? new int[0] : (int[])ids.Clone(); }

        public void Submit(C2DeformationInput frame)
        {
            if (frame == null || frame.Instance != definition.Instance || frame.Generation != definition.Generation)
                throw new ArgumentException("Input does not belong to this source generation.");
            gate.Enter(); bool gone = disposed; if (!gone) pending = frame; gate.Exit(); if (gone) return;
            wake.Set();
        }

        public bool TryConsume(out C2DeformationOutput frame)
        {
            gate.Enter(); frame = completed; completed = null; gate.Exit(); return frame != null;
        }

        public void Reset()
        { gate.Enter(); pending = null; completed = null; resetRequested = true; resting = false; gate.Exit(); }

        public void SetDiagnosticMode(bool enabled, bool paused, int stepRequest)
        { gate.Enter(); diagEnabled = enabled; diagPaused = enabled && paused; diagStep = stepRequest; gate.Exit(); }

        public C2DeformationDebugFrame DebugFrame { get { return debugFrame; } }

        public void Dispose()
        {
            gate.Enter(); bool gone = disposed; disposed = true; pending = null; completed = null; gate.Exit(); if (gone) return;
            wake.Set();
            if (!thread.Join(500)) { /* background thread; it exits on its own */ }
        }

        void Run()
        {
            try
            {
                {
                    byte[] bankBytes = C2NativeRuntime.ReadBank(bankPath);
                    bank = C2PreparedNativeBank.Load(bankBytes);
                    string hash;
                    using (SHA256 sha = SHA256.Create()) hash = BitConverter.ToString(sha.ComputeHash(bankBytes)).Replace("-", "").ToLowerInvariant();
                    // The skin profile stays keyed to the bank's own source, whatever body it is mapped to.
                    string bankSource = bank.SourceGeometryHash;
                    if (definition.BindVertices.Length != bank.SourceVertexCount * 3 || C2PreparedNativeBank.SourceIdentity(definition) != bank.SourceGeometryHash)
                    {
                        string why;
                        C2PreparedNativeBank mapped = bank.RemapToSource(definition, out why);
                        if (mapped == null) throw new InvalidOperationException("Prepared bank does not match this body mesh: " + why);
                        bank = mapped;
                    }
                    C2MaterialProfile.RegisterBank(bankPath, hash, bankSource, bank.NodeCount);
                }
                solver = new C2FastSoftSolver(bank.SolverRegions(), bank.NodeCount, Parallel);
                refs = new float[bank.NodeCount * 3]; largeBank = bank;
                int[] domain = domainIds = bank.SimulatedSourceVertexIds();
                skinNodes = bank.SimulatedSourceVertexNodes(domain);
                PrepareRenderRows(domain, skinNodes);
                simulatedSourceVertexIds = domain;
                try { paint = new C2PaintMap(largeBank, definition.BindVertices); } catch (Exception error) { SBPlugin.LogWarning("Painting off: " + error.Message); }
            }
            catch (Exception error)
            {
                failure = error.GetType().Name + ": " + error.Message;
            }
            try
            {
                while (true)
                {
                    wake.WaitOne();
                    C2DeformationInput input; bool reset, paused; bool diag;
                    if (disposed) return;
                    gate.Enter();
                    input = pending; pending = null; reset = resetRequested; resetRequested = false;
                    diag = diagEnabled;
                    paused = diagPaused && diagStep == diagStepSeen;
                    diagStepSeen = diagStep;
                    gate.Exit();
                    if (input == null) continue;
                    long am = C2AllocProfile.Mark();
                    Process(input, reset, paused, diag);
                    C2AllocProfile.Add(C2AllocProfile.Worker, ref am);
                }
            }
            finally
            {
                if (skinThread != null) { WaitForSkin(); skinExit = true; skinGo.Set(); skinThread.Join(500); }
                if (solver != null) solver.Dispose(); pool.Dispose();
            }
        }
        void Publish(C2DeformationOutput result) { gate.Enter(); if (!disposed) completed = result; gate.Exit(); }

        // A step has two parts: the solve (this thread and the solver's helper) and the drawn skin (Draw).
        // A step covers the time since the last one, 480 substeps a second, so whatever it has to wait
        // for makes the next one longer too. The skin is therefore finished on its own thread while the
        // next step is already being solved; it reads only its SkinJob, a copy of what it needs.
        // One job at a time, so results come out in order and no later than before.
        internal static bool Overlap = Environment.ProcessorCount >= 6;
        sealed class SkinJob
        {
            internal C2DeformationInput Input; internal SBSettings Settings; internal bool Paused, Diag; internal float[] Refs;
            internal readonly C2FastColliders Colliders = new C2FastColliders(); internal readonly C2FastSoftSolver.SkinState State = new C2FastSoftSolver.SkinState();
            internal C2RibCage Ribs, RibCopy; internal int Fingers, PropsPending; internal long Started, Solved, SolveTicks;
        }
        readonly SkinJob[] jobs = { new SkinJob(), new SkinJob() }; int jobIndex;
        Thread skinThread; readonly AutoResetEvent skinGo = new AutoResetEvent(false), skinFree = new AutoResetEvent(true); // free: no job is being finished
        volatile bool skinExit, resetSolver; SkinJob skinJob;
        SkinJob drawing; C2FastColliders drawn; // the skin part's: the job it finishes, and that job's colliders
        void WaitForSkin() { if (skinThread == null) return; skinFree.WaitOne(); skinFree.Set(); }
        void SkinLoop()
        {
            while (true)
            {
                skinGo.WaitOne(); if (skinExit) return;
                Publish(Draw(skinJob)); skinFree.Set();
            }
        }

        // Once, when a character starts (or is reset): which volume fits the size of the breasts.
        void ChooseVolume(float[] body)
        {
            sizeKnown = true; smallWanted = settings.On(SB.SmallVolume);
            float[] large = new float[largeBank.NodeCount * 3];
            if (!largeBank.TryBindNodesInto(body, large)) { sizeKnown = false; return; }
            float litres = largeBank.Litres(large); Litres = litres;
            bool use = smallWanted && !smallFailed && litres < (small ? C2PreparedNativeBank.LargeAbove : C2PreparedNativeBank.SmallBelow);
            if (use == small) return;
            C2PreparedNativeBank next = largeBank; int[] of = null, to = null;
            if (use)
                try
                {
                    if (smallBank == null)
                    {
                        C2PreparedNativeBank loaded = C2PreparedNativeBank.LoadSmall(C2NativeRuntime.ReadResource(C2PreparedNativeBank.SmallResource, 4 << 20));
                        if (definition.BindVertices.Length != loaded.SourceVertexCount * 3 || C2PreparedNativeBank.SourceIdentity(definition) != loaded.SourceGeometryHash)
                        {
                            string why; loaded = loaded.RemapToSource(definition, out why);
                            if (loaded == null) throw new InvalidOperationException(why);
                        }
                        int[] ids = loaded.SimulatedSourceVertexIds(); bool same = ids.Length == domainIds.Length;
                        for (int i = 0; same && i < ids.Length; ++i) same = ids[i] == domainIds[i];
                        if (!same) throw new InvalidOperationException("it covers other skin");
                        smallBank = loaded;
                    }
                    next = smallBank; float[] mine = new float[next.NodeCount * 3];
                    if (!next.TryBindNodesInto(body, mine)) throw new InvalidOperationException("it does not fit this pose");
                    of = next.Nearest(mine, largeBank, large); to = largeBank.Nearest(large, next, mine);
                }
                catch (Exception error) { smallFailed = true; SBPlugin.LogWarning("Small breast volume off: " + error.Message); if (!small) return; use = false; next = largeBank; of = to = null; }
            C2FastSoftSolver made = new C2FastSoftSolver(next.SolverRegions(), next.NodeCount, Parallel), old = solver;
            int[] nodes = next.SimulatedSourceVertexNodes(domainIds);
            bank = next; solver = made; small = Small = use; paintOf = of; refs = new float[next.NodeCount * 3]; lastMutation = -1; lastTime = double.NaN;
            parameters.ElasticityWeights = parameters.DampingWeights = null;
            skinNodes = nodes; PrepareRowNodes(domainIds, nodes);
            for (int i = 0; i < debugNodes.Length; ++i) debugNodes[i] = debugRefs[i] = null;
            old.Dispose();
            SBPlugin.LogInfo(string.Format("{0}: breasts of {1:F2} l, {2} volume ({3} points)", definition.SourceName, litres, use ? "small" : "large", next.NodeCount));
        }
        volatile C2PaintMap paint; internal C2PaintMap Paint { get { return paint; } } // null until the volume is loaded
        // The painted map for the volume in use: the character's own or the shared one, both with
        // one value per point of the large volume. target is this worker's own array.
        float[] Painted(bool elastic, ref float[] map, float[] target)
        {
            int count = bank.NodeCount; float[] own = elastic ? settings.ElasticityMap : settings.DampingMap;
            if (own != null && own.Length != largeBank.NodeCount) own = null;
            if (own == null)
            {
                if (paintOf == null) return C2MaterialProfile.CopyWeightsInto(elastic, target, count);
                own = C2MaterialProfile.CopyWeightsInto(elastic, map, largeBank.NodeCount); if (own == null) return null;
                map = own;
            }
            if (target == null || target.Length != count) target = new float[count];
            for (int i = 0; i < count; ++i) target[i] = own[paintOf == null ? i : paintOf[i]];
            return target;
        }

        void Process(C2DeformationInput input, bool reset, bool paused, bool diag)
        {
            string setupFailure = failure;
            if (solver == null)
            {
                Publish(new C2DeformationOutput(input.Instance, input.Generation, input.Sequence, C2DeformationCoordinates.SubmittedWorldPositions,
                    null, false, setupFailure.Length != 0 ? "fast solver unavailable: " + setupFailure : "fast solver loading", 0)); return;
            }
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            settings = input.Settings;
            try
            {
                if (resetSolver) { resetSolver = false; solver.Reset(); }
                if (reset) { solver.Reset(); lastTime = double.NaN; sizeKnown = false; }
                if (!sizeKnown || smallWanted != settings.On(SB.SmallVolume)) { WaitForSkin(); ChooseVolume(input.NativeWorldPositions); }
                SkinJob job = jobs[jobIndex]; colliders = job.Colliders; // the other one may still be drawn
                if (job.Refs == null || job.Refs.Length != bank.NodeCount * 3) job.Refs = new float[bank.NodeCount * 3]; refs = job.Refs;
                if (!bank.TryBindNodesInto(input.NativeWorldPositions, refs))
                { FailStep(input, "native pose could not drive the breast nodes"); return; }
                float dt = double.IsNaN(lastTime) ? input.Dt : (float)(input.Time - lastTime);
                lastTime = input.Time;
                // Only an invalid clock resets the tissue. A long frame (loading, a hitch) keeps
                // the state and the solver clamps the step: resetting would snap the breast to
                // its animated shape, through anything pressed into it, and the contact would
                // then push the skin out the far side of the object.
                if (!(dt >= 0) || float.IsInfinity(dt)) { solver.Reset(); dt = input.Dt; }
                ReadParameters();
                BuildColliders(input.CollisionSnapshot, input.Capsules, input.CapsuleEnds, input.CapsuleWide, input.CapsuleCount);
                SetFingers(input);
                colliders.SetMouths(input.Mouths, input.MouthCount, input.MouthSuction);
                colliders.SetPeers(input.PeerVertices, input.PeerTriangles);
                if (ribs != null && RibCage) { ribs.Follow(input.NativeWorldPositions); solver.Ribs = ribs; } else solver.Ribs = null;
                long stepStart = System.Diagnostics.Stopwatch.GetTimestamp();
                solver.Step(refs, dt, parameters, colliders, paused);
                job.SolveTicks = System.Diagnostics.Stopwatch.GetTimestamp() - stepStart;
                if (!paused)
                {
                    float dev, speed; solver.Settledness(out dev, out speed);
                    resting = solver.LastContacts == 0 && dev < RestDistance && speed < RestSpeed;
                }
                solver.CopySkin(job.State); job.Ribs = solver.Ribs == null ? null : job.RibCopy = ribs.CopyInto(job.RibCopy);
                job.Input = input; job.Settings = settings; job.Paused = paused; job.Diag = diag; job.Fingers = fingerCount; job.PropsPending = sdfPending; job.Started = started;
                job.Solved = System.Diagnostics.Stopwatch.GetTimestamp();
                // Inspection and another character's breast read more than the copy: those steps are drawn here.
                bool apart = Parallel && Overlap && !diag && !paused && !solver.MeetsPeer && colliders.PeerVertices == null;
                if (!apart) { WaitForSkin(); Publish(Draw(job)); return; }
                if (skinThread == null) { skinThread = new Thread(SkinLoop); skinThread.IsBackground = true; skinThread.Name = "Soft body skin"; skinThread.Start(); }
                skinFree.WaitOne();
                if (disposed) { skinFree.Set(); return; }
                jobIndex ^= 1; skinJob = job; skinGo.Set();
            }
            catch (Exception error)
            {
                solver.Reset();
                FailStep(input, "fast solver error " + error.GetType().Name + ": " + error.Message);
            }
        }
        void FailStep(C2DeformationInput input, string reason) { WaitForSkin(); Publish(Fail(input, reason)); } // after the results before it

        // The drawn skin of a solved step. Only one runs at a time, on the skin's thread or, with it idle, on the solver's.
        C2DeformationOutput Draw(SkinJob job)
        {
            C2DeformationInput input = job.Input; bool paused = job.Paused, diag = job.Diag; long begun = System.Diagnostics.Stopwatch.GetTimestamp();
            drawing = job; C2FastColliders colliders = drawn = job.Colliders; float[] refs = job.Refs; C2FastSoftSolver.SkinState state = solver.Skin = job.State;
            try
            {
                solver.Pool = Parallel ? pool : null; timeSolve += job.SolveTicks; ++timedSteps;
                // With breast skin detail the host sends the full render pose too; the bank and
                // solver only ever see the body's own rows.
                float[] renderNative = layout != null ? input.RenderNativeWorldPositions : input.NativeWorldPositions;
                if (renderNative == null || renderNative.Length != renderRows * 3)
                    return Fail(input, "render layout and submitted pose differ");
                float[] output = outputs[outputIndex];
                if (output == null || output.Length != renderNative.Length) outputs[outputIndex] = output = new float[renderNative.Length];
                outputIndex = (outputIndex + 1) % outputs.Length;
                float[] sourceOut = output;
                if (layout != null)
                {
                    if (sourceScratch == null || sourceScratch.Length != input.NativeWorldPositions.Length) sourceScratch = new float[input.NativeWorldPositions.Length];
                    sourceOut = sourceScratch;
                }
                if (!bank.TryTransferInto(input.NativeWorldPositions, refs, state.Points, sourceOut))
                { resetSolver = true; return Fail(input, "solver produced an invalid shape; reset to the animated pose"); }
                if (SmoothEdge && skinEdge != null) skinEdge.Apply(input.NativeWorldPositions, sourceOut);
                if (tissueSkin != null) Array.Copy(sourceOut, tissueSkin, sourceOut.Length); // the skin as the tissue has it, before fingers push it
                if (colliders.SdfCount > 0 && !paused) ProjectSkin(sourceOut);
                // Hands and bodies: no skin vertex inside or just over a capsule.
                if (colliders.CapsuleCount > 0 && !paused && C2FastSoftSolver.CapsuleOneSided)
                    solver.ProjectSkinOnCapsules(sourceOut, simulatedSourceVertexIds, skinNodes, colliders, Math.Max(0f, SkinMargin) * .5f);
                if (layout != null)
                {
                    Array.Copy(sourceOut, output, sourceOut.Length);
                    Array.Copy(renderNative, sourceOut.Length, output, sourceOut.Length, renderNative.Length - sourceOut.Length);
                }
                long finishStart = System.Diagnostics.Stopwatch.GetTimestamp();
                if (!paused) FinishSkin(output, renderNative);
                else if (layout != null) C2BreastSubdivision.Expand(layout, renderNative, output);
                timeFinish += System.Diagnostics.Stopwatch.GetTimestamp() - finishStart;
                LogTiming();
                double ms = (job.Solved - job.Started + System.Diagnostics.Stopwatch.GetTimestamp() - begun) * 1000.0 / System.Diagnostics.Stopwatch.Frequency; Milliseconds = (float)ms;
                if (diag)
                {
                    // Three rotating node buffers: the main thread reads the newest frame;
                    // a buffer is rewritten two steps after it was published.
                    float[] nodes = debugNodes[debugNodeIndex], nodeRefs = debugRefs[debugNodeIndex];
                    if (nodes == null || nodes.Length != state.Points.Length) debugNodes[debugNodeIndex] = nodes = new float[state.Points.Length];
                    if (nodeRefs == null || nodeRefs.Length != refs.Length) debugRefs[debugNodeIndex] = nodeRefs = new float[refs.Length];
                    Array.Copy(refs, nodeRefs, refs.Length);
                    debugNodeIndex = (debugNodeIndex + 1) % debugNodes.Length;
                    Array.Copy(state.Points, nodes, nodes.Length);
                    C2DeformationDebugFrame frame = new C2DeformationDebugFrame(nodes, bank.DiagnosticTriangles, bank.DiagnosticPins,
                        input.CollisionSnapshot, paused ? "fast solver paused" : "fast solver", !paused, input.Time, 0, input.Sequence);
                    frame.ReferenceNodes = nodeRefs;
                    frame.SolverCapsuleCount = colliders.CapsuleCount; frame.SolverCapsules = Copy(colliders.Capsules, colliders.CapsuleCount * 7); frame.SolverCapsuleEnds = Copy(colliders.CapsuleEnds, colliders.CapsuleCount); frame.SolverCapsuleWide = Copy(colliders.Wide, colliders.CapsuleCount * 5);
                    frame.SolverSphereCount = colliders.SphereCount; frame.SolverSpheres = Copy(colliders.Spheres, colliders.SphereCount * 4);
                    frame.SolverMouthCount = colliders.MouthCount; frame.SolverMouths = Copy(colliders.Mouths, colliders.MouthCount * 7);
                    frame.SolverBoundsCount = colliders.SdfCount; frame.SolverBounds = Copy(colliders.SdfBounds, colliders.SdfCount * 6);
                    if (job.Fingers > 0) { frame.SolverBoundsFinger = new bool[colliders.SdfCount]; Array.Copy(colliders.SdfHand, frame.SolverBoundsFinger, colliders.SdfCount); }
                    frame.SolverTriangleCount = colliders.TriangleCount;
                    frame.SolverPeerVertices = colliders.PeerVertices != null ? colliders.PeerVertices.Length / 3 : 0;
                    if (job.Fingers > 0)
                    {
                        frame.FingerCount = job.Fingers; frame.FingerSegments = new object[job.Fingers]; Array.Copy(fingerSegments, frame.FingerSegments, job.Fingers);
                        frame.FingerPoses = Copy(fingerPoses, job.Fingers * 12);
                    }
                    int ns = colliders.SdfCount;
                    // The overlay and brush need only the node positions. The prop poses
                    // are for test probes.
                    if (DebugCarriesStep)
                    {
                        frame.SdfCount = ns; frame.Sdfs = new object[ns]; Array.Copy(colliders.Sdfs, frame.Sdfs, ns);
                        frame.SdfPose = new float[ns * 12]; Array.Copy(colliders.SdfPose, frame.SdfPose, ns * 12);
                        frame.SdfBounds = new float[ns * 6]; Array.Copy(colliders.SdfBounds, frame.SdfBounds, ns * 6);
                    }
                    debugFrame = frame;
                }
                string status = "fast solver " + ms.ToString("F1") + " ms (" + state.Milliseconds.ToString("F1") + " physics), " +
                    state.Substeps + " substeps, " + state.Contacts + " contacts, " +
                    colliders.SphereCount + "/" + colliders.CapsuleCount + "/" + colliders.SdfCount + "/" + colliders.TriangleCount + " sphere/capsule/prop/triangle" + (job.PropsPending > 0 ? ", " + job.PropsPending + " prop shapes preparing" : "") +
                    (job.Fingers > 0 ? ", " + job.Fingers + " detailed finger segments" + fingerSheetNote : "");
                C2DeformationOutput result = new C2DeformationOutput(input.Instance, input.Generation, input.Sequence, C2DeformationCoordinates.SubmittedWorldPositions,
                    output, true, status, ms);
                result.MovableRows = movableRows;
                return result;
            }
            catch (Exception error)
            {
                resetSolver = true;
                return Fail(input, "fast skin error " + error.GetType().Name + ": " + error.Message);
            }
        }

        static float[] Copy(float[] a, int count)
        {
            if (a == null || count <= 0) return null;
            count = Math.Min(count, a.Length); float[] r = new float[count]; Array.Copy(a, r, count); return r;
        }

        static C2DeformationOutput Fail(C2DeformationInput input, string reason)
        {
            return new C2DeformationOutput(input.Instance, input.Generation, input.Sequence, C2DeformationCoordinates.SubmittedWorldPositions,
                null, false, reason, 0);
        }

        void ReadParameters()
        {
            C2FastSoftParams p = parameters;
            SBSettings c = settings;
            p.GoalFrequency = c[SB.Frequency]; p.GoalDampingRatio = c[SB.Settling];
            p.Support = c[SB.Support]; p.CoreSupport = c[SB.Core];
            p.Elasticity = c[SB.Elasticity]; p.DampingRate = c[SB.Damping]; p.GravityScale = c[SB.Gravity];
            p.MaxDeviation = Math.Max(.03f, 2f * c[SB.Limit]);
            p.DeformationOnly = c.On(SB.ContactOnly); p.Separation = c.On(SB.Separation);
            p.SeparationGap = c[SB.SeparationGap]; p.SeparationStrength = c[SB.SeparationStrength];
            p.Together = small ? 0f : 1f + c[SB.OnePiece]; p.LooseBase = small ? 0f : .7f + .3f * c[SB.OnePiece];
            p.PropGrip = c[SB.PropGrip]; p.SmoothFolds = c.On(SB.SmoothDents);
            p.BulkFreedom = c[SB.Bulk]; p.SubstepHz = SubstepHz; p.Friction = Friction; p.SkinMargin = SkinMargin; p.VolumeStiffness = VolumeStiffness;
            if (small) { p.GoalFrequency *= SmallFrequency; p.BulkFreedom *= SmallFreedom; p.Elasticity *= p.DeformationOnly ? SmallContact : SmallElasticity; }
            p.MouthScale = small ? SmallPull : 1f; p.HeldElasticity = small && !p.DeformationOnly ? SmallContact / SmallElasticity : 1f;
            long mutation = C2MaterialProfile.Mutation;
            if (mutation != lastMutation || !ReferenceEquals(c.ElasticityMap, lastElasticityMap) || !ReferenceEquals(c.DampingMap, lastDampingMap) || ++weightAge > 30)
            {
                lastMutation = mutation; lastElasticityMap = c.ElasticityMap; lastDampingMap = c.DampingMap; weightAge = 0;
                p.ElasticityWeights = Painted(true, ref paintElasticity, p.ElasticityWeights);
                p.DampingWeights = Painted(false, ref paintDamping, p.DampingWeights);
            }
        }

        static bool MouthPath(string path)
        {
            return path != null && path.EndsWith("/cf_O_face", StringComparison.Ordinal);
        }

        // Converts the host's collision snapshot into world-space primitives near the breasts.
        // Collision switches (settings): body, hands, environment. The character capsules come
        // already sorted by them (C2BoneCapsules); the snapshot's shapes are sorted here by where
        // they come from.
        void BuildColliders(C2NativeCollisionSnapshot snapshot, float[] capsules, float[] ends, float[] wide, int capsuleCount)
        {
            bool body = settings.On(SB.BodyContact), hands = settings.On(SB.HandContact), environment = settings.On(SB.EnvironmentContact);
            colliders.Clear(); sdfPending = 0;
            // Last frame's prop poses become the sweep starts; this frame's are collected anew.
            { C2FastSdf[] ts = lastSdfs; lastSdfs = nextSdfs; nextSdfs = ts; float[] tq = lastPoses; lastPoses = nextPoses; nextPoses = tq;
              lastCount = nextCount; nextCount = 0; Array.Clear(lastUsed, 0, lastUsed.Length); }
            if (capsules != null)
                for (int i = 0; i < capsuleCount && i * 7 + 6 < capsules.Length; ++i)
                {
                    int o = i * 7;
                    colliders.AddCapsule(capsules[o], capsules[o + 1], capsules[o + 2], capsules[o + 3], capsules[o + 4], capsules[o + 5], capsules[o + 6], ends != null && i < ends.Length ? ends[i] : capsules[o + 6]);
                    if (wide != null && i * 5 + 4 < wide.Length) colliders.Widen(wide[i * 5], wide[i * 5 + 1], wide[i * 5 + 2], wide[i * 5 + 3], wide[i * 5 + 4]);
                }
            bool characterCapsules = capsules != null;
            float minX = float.MaxValue, minY = float.MaxValue, minZ = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue, maxZ = float.MinValue;
            for (int i = 0; i < refs.Length; i += 3)
            {
                minX = Math.Min(minX, refs[i]); maxX = Math.Max(maxX, refs[i]);
                minY = Math.Min(minY, refs[i + 1]); maxY = Math.Max(maxY, refs[i + 1]);
                minZ = Math.Min(minZ, refs[i + 2]); maxZ = Math.Max(maxZ, refs[i + 2]);
            }
            float pad = parameters.MaxDeviation + .03f;
            minX -= pad; minY -= pad; minZ -= pad; maxX += pad; maxY += pad; maxZ += pad;
            if (snapshot == null || snapshot.Colliders == null) return;
            foreach (C2NativeCollisionFrame frame in snapshot.Colliders)
            {
                C2NativeCollisionGeometry g = frame == null ? null : frame.Geometry;
                if (g == null || !g.RigidDefinitionSupported || frame.RigidPose == null || frame.RigidPose.Length != 7) continue;
                {
                    string from = g.Provenance ?? "";
                    bool hand = from == C2NativeCollisionGeometry.OwnFingerProvenance || from == C2NativeCollisionGeometry.OwnHandProvenance;
                    bool person = !hand && (from.StartsWith("other-character", StringComparison.Ordinal) || from.StartsWith("active-character", StringComparison.Ordinal) ||
                        g.DeformingMesh && MouthPath(g.SourcePath));
                    if (hand ? !hands : person ? !body : !environment) continue;
                }
                float[] pose = frame.RigidPose;
                float tx = pose[0], ty = pose[1], tz = pose[2];
                double qx = pose[3], qy = pose[4], qz = pose[5], qw = pose[6];
                double ql = Math.Sqrt(qx * qx + qy * qy + qz * qz + qw * qw); if (!(ql > 1e-9)) continue;
                qx /= ql; qy /= ql; qz /= ql; qw /= ql;
                float r00 = (float)(1 - 2 * (qy * qy + qz * qz)), r01 = (float)(2 * (qx * qy - qz * qw)), r02 = (float)(2 * (qx * qz + qy * qw));
                float r10 = (float)(2 * (qx * qy + qz * qw)), r11 = (float)(1 - 2 * (qx * qx + qz * qz)), r12 = (float)(2 * (qy * qz - qx * qw));
                float r20 = (float)(2 * (qx * qz - qy * qw)), r21 = (float)(2 * (qy * qz + qx * qw)), r22 = (float)(1 - 2 * (qx * qx + qy * qy));
                float offset = Math.Max(0f, Math.Min(.01f, frame.ContactOffset));
                if (g.Kind == "sphere" || g.Kind == "capsule")
                {
                    float[] c = g.RigidCenter; if (c == null || c.Length != 3) continue;
                    float cx = r00 * c[0] + r01 * c[1] + r02 * c[2] + tx, cy = r10 * c[0] + r11 * c[1] + r12 * c[2] + ty, cz = r20 * c[0] + r21 * c[1] + r22 * c[2] + tz;
                    float radius = g.RigidRadius + offset;
                    if (!(radius > 0)) continue;
                    if (cx + radius < minX || cx - radius > maxX || cy + radius < minY || cy - radius > maxY || cz + radius < minZ || cz - radius > maxZ)
                    { if (g.Kind == "sphere") continue; }
                    if (g.Kind == "sphere") { colliders.AddSphere(cx, cy, cz, radius); continue; }
                    float[] axis = g.RigidCapsuleAxis; if (axis == null || axis.Length != 3) continue;
                    float al = (float)Math.Sqrt(axis[0] * axis[0] + axis[1] * axis[1] + axis[2] * axis[2]); if (!(al > 1e-9f)) continue;
                    float half = Math.Max(0f, .5f * g.RigidHeight - g.RigidRadius);
                    float ax = axis[0] / al * half, ay = axis[1] / al * half, az = axis[2] / al * half;
                    float wx = r00 * ax + r01 * ay + r02 * az, wy = r10 * ax + r11 * ay + r12 * az, wz = r20 * ax + r21 * ay + r22 * az;
                    if (Math.Max(cx + wx, cx - wx) + radius < minX || Math.Min(cx + wx, cx - wx) - radius > maxX ||
                        Math.Max(cy + wy, cy - wy) + radius < minY || Math.Min(cy + wy, cy - wy) - radius > maxY ||
                        Math.Max(cz + wz, cz - wz) + radius < minZ || Math.Min(cz + wz, cz - wz) - radius > maxZ) continue;
                    colliders.AddCapsule(cx - wx, cy - wy, cz - wz, cx + wx, cy + wy, cz + wz, radius);
                    continue;
                }
                // Characters come as capsules, except a face (lips, open mouth).
                bool mouthMesh = g.DeformingMesh && characterCapsules && MouthPath(g.SourcePath);
                if (g.DeformingMesh && characterCapsules && !mouthMesh) continue;
                float[] local = g.DeformingMesh && frame.DeformingVertices != null ? frame.DeformingVertices : g.RigidVertices;
                int[] tris = g.RigidTriangles;
                if (local == null || tris == null || local.Length < 9 || tris.Length < 3) continue;
                if (!g.DeformingMesh && SmallRigid(local))
                {
                    bool pending; C2FastSdf sdf = GetSdf(local, tris, out pending);
                    if (pending) { ++sdfPending; continue; }
                    if (sdf == null) continue;
                    float[] R = rotationScratch;
                    R[0] = r00; R[1] = r01; R[2] = r02; R[3] = r10; R[4] = r11; R[5] = r12; R[6] = r20; R[7] = r21; R[8] = r22;
                    float[] start = PreviousPose(sdf, R, tx, ty, tz);
                    colliders.AddSdf(sdf, R, tx, ty, tz, start);
                    RememberPose(sdf, R, tx, ty, tz);
                    int last = (colliders.SdfCount - 1) * 6; float[] B = colliders.SdfBounds;
                    if (B[last + 3] < minX || B[last] > maxX || B[last + 4] < minY || B[last + 1] > maxY || B[last + 5] < minZ || B[last + 2] > maxZ)
                        colliders.SdfCount--;
                    continue;
                }
                int count = local.Length / 3;
                if (remap.Length < count) remap = new int[Math.Max(count, remap.Length * 2)];
                for (int i = 0; i < count; ++i) remap[i] = -1;
                for (int t = 0; t + 2 < tris.Length; t += 3)
                {
                    int a = tris[t], b = tris[t + 1], c = tris[t + 2];
                    if (a < 0 || b < 0 || c < 0 || a >= count || b >= count || c >= count) continue;
                    // Quick reject in world space using the three corners.
                    float ax, ay, az, bx, by, bz, cx, cy, cz;
                    World(local, a, r00, r01, r02, r10, r11, r12, r20, r21, r22, tx, ty, tz, out ax, out ay, out az);
                    World(local, b, r00, r01, r02, r10, r11, r12, r20, r21, r22, tx, ty, tz, out bx, out by, out bz);
                    World(local, c, r00, r01, r02, r10, r11, r12, r20, r21, r22, tx, ty, tz, out cx, out cy, out cz);
                    if (Math.Max(ax, Math.Max(bx, cx)) < minX || Math.Min(ax, Math.Min(bx, cx)) > maxX ||
                        Math.Max(ay, Math.Max(by, cy)) < minY || Math.Min(ay, Math.Min(by, cy)) > maxY ||
                        Math.Max(az, Math.Max(bz, cz)) < minZ || Math.Min(az, Math.Min(bz, cz)) > maxZ) continue;
                    if (remap[a] < 0) remap[a] = colliders.AddVertex(ax, ay, az);
                    if (remap[b] < 0) remap[b] = colliders.AddVertex(bx, by, bz);
                    if (remap[c] < 0) remap[c] = colliders.AddVertex(cx, cy, cz);
                    colliders.AddTriangle(remap[a], remap[b], remap[c], mouthMesh);
                }
            }
            colliders.BuildGrid(minX, minY, minZ, maxX, maxY, maxZ);
        }

        // Overlay: current animated node positions plus the solved offset from the reference
        // the step used, so the wireframe stays on the body while it moves (like the skin,
        // which is applied as an offset on the current pose). Null if not possible.
        public float[] PresentDebugNodes(C2DeformationDebugFrame frame, UnityEngine.Vector3[] current)
        {
            C2PreparedNativeBank b = bank;
            if (b == null || frame == null || frame.ReferenceNodes == null || frame.WorldNodes == null || current == null) return null;
            int n = frame.WorldNodes.Length;
            if (frame.ReferenceNodes.Length != n || current.Length != b.SourceVertexCount) return null;
            if (presentWorld == null || presentWorld.Length != current.Length * 3) presentWorld = new float[current.Length * 3];
            for (int i = 0; i < current.Length; ++i) { presentWorld[i * 3] = current[i].x; presentWorld[i * 3 + 1] = current[i].y; presentWorld[i * 3 + 2] = current[i].z; }
            if (presentRefs == null || presentRefs.Length != n) presentRefs = new float[n];
            if (!b.TryBindNodesInto(presentWorld, presentRefs)) return null;
            if (presented == null || presented.Length != n) presented = new float[n];
            float[] w = frame.WorldNodes, r = frame.ReferenceNodes;
            for (int i = 0; i < n; ++i) presented[i] = presentRefs[i] + (w[i] - r[i]);
            return presented;
        }

        // Skin vertices are interpolated between solver nodes, so between two nodes resting on a
        // prop the surface can still dip into it. Push those rendered vertices back out.
        int[] skinNodes;

        // Render rows: with breast skin detail (definition.RenderLayout) the output has the
        // subdivided rows after the body's own. addedIds/addedNodes: the new skin rows and the
        // solver node standing in for each; rowNodes: node of every render row (-1: not skin).
        C2RefinedRenderLayout layout; int renderRows;
        int[] addedIds, addedNodes, rowNodes;
        int[] movableRows;      // render rows the solve can change: breast skin, the band past its edge and the added detail rows
        int[] skinRows;         // the same without that band
        internal static bool SmoothEdge = true;
        C2SkinEdge skinEdge;
        internal static bool RibCage = true;
        C2RibCage ribs;         // how far in the breasts can be pressed
        C2SkinSmooth smoother;
        float[] sourceScratch, tissueSkin, fingerDepths = new float[0]; C2DentSpread dentSpread;

        void PrepareRowNodes(int[] ids, int[] nodes)
        {
            int sourceRows = definition.BindVertices.Length / 3;
            rowNodes = new int[renderRows]; for (int i = 0; i < renderRows; ++i) rowNodes[i] = -1;
            for (int q = 0; q < ids.Length; ++q) if (ids[q] >= 0 && ids[q] < sourceRows) rowNodes[ids[q]] = nodes[q];
            var ai = new System.Collections.Generic.List<int>(); var an = new System.Collections.Generic.List<int>();
            if (layout != null)
            {
                int[] dominant = C2BreastSubdivision.DominantCorners(layout);
                for (int r = 0; r < dominant.Length; ++r)
                {
                    int node = rowNodes[dominant[r]]; if (node < 0) continue;
                    ai.Add(sourceRows + r); an.Add(node); rowNodes[sourceRows + r] = node;
                }
            }
            addedIds = ai.ToArray(); addedNodes = an.ToArray();
            ribs = null;
            try { if (definition.Body) ribs = C2RibCage.Build(definition.BindVertices, definition.Triangles, rowNodes, bank.RegionOffsets()); if (ribs == null) SBPlugin.LogWarning("Rib cage off: no chest found around the breasts"); }
            catch (Exception error) { ribs = null; SBPlugin.LogWarning("Rib cage off: " + error.Message); }
        }
        void PrepareRenderRows(int[] ids, int[] nodes)
        {
            layout = definition.RenderLayout as C2RefinedRenderLayout;
            int sourceRows = definition.BindVertices.Length / 3;
            renderRows = layout != null ? layout.RenderCount : sourceRows;
            PrepareRowNodes(ids, nodes);
            {
                bool[] movable = new bool[renderRows];
                for (int q = 0; q < ids.Length; ++q) if (ids[q] >= 0 && ids[q] < renderRows) movable[ids[q]] = true;
                for (int r = sourceRows; r < renderRows; ++r) movable[r] = true;
                var list = new System.Collections.Generic.List<int>();
                for (int r = 0; r < renderRows; ++r) if (movable[r]) list.Add(r);
                movableRows = skinRows = list.ToArray();
                try { skinEdge = definition.Body ? C2SkinEdge.Build(definition.BindVertices, definition.Triangles, ids) : null; }
                catch (Exception error) { skinEdge = null; SBPlugin.LogWarning("Breast edge smoothing off: " + error.Message); }
                if (skinEdge != null)
                {
                    foreach (int r in skinEdge.OuterRows) movable[r] = true;
                    list.Clear(); for (int r = 0; r < renderRows; ++r) if (movable[r]) list.Add(r);
                    movableRows = list.ToArray();
                }
            }
            bool[] skin = new bool[renderRows]; for (int i = 0; i < renderRows; ++i) skin[i] = rowNodes[i] >= 0;
            float[] bind = definition.BindVertices;
            if (layout != null) { bind = new float[renderRows * 3]; layout.Interpolate(definition.BindVertices, 3, bind); }
            smoother = new C2SkinSmooth(renderRows, layout != null ? layout.RefinedTriangles : definition.Triangles, skin, bind);
            dentSpread = new C2DentSpread(skinRows); tissueSkin = new float[renderRows * 3];
            // Detailed fingers' fine contact sheet: built the first time a finger is near.
            fingerSkin = null; fingerSkinTriangles = layout != null ? layout.RefinedTriangles : definition.Triangles; fingerSkinRows = skin; fingerSkinBind = bind;
            PrepareNipples(sourceRows);
        }

        // Nipples (definition.NippleSides). A real nipple is firmer than the breast: it moves
        // and turns with the areola around it as one piece. What presses it (fingers, bodies,
        // items) it meets as one piece too (C2NippleShape): a little shorter, bent over, and the
        // rest of the push sinks it and the areola around it into the breast. How much it gives
        // is the character's "Nipple hardness". Of the solve's own shape it keeps only a pull
        // outward (a mouth sucking it). The areola stays soft.
        internal static float NippleOutward = .85f;
        // A crushed areola can face any way: the nipple turns with it at most this far (radians).
        internal static float NippleMaxTurn = .45f;
        // The base's shift spreads over the skin around the nipple. Up to 0.4.11 fully to its base
        // ring, then fading out over 1.2 ring radii (at least 1 cm): around a fingertip the skin
        // sank in a crater twice as wide as the finger, a ring that showed beside it. Now "Nipple
        // pull" p (0..1) sets both: the areola at the base ring goes along by NippleFollow (from
        // p 0 to 1), fading out over NippleFade metres; the nipple itself always takes all of it.
        internal static float NippleFollowMin = .35f, NippleFadeMin = .003f, NippleFadeMax = .02f;
        readonly C2NippleShape nipShape = new C2NippleShape();
        C2NippleShape.Probe nipProbe;
        float[] nipIn = new float[0], nipOut = new float[0];
        // Per nipple, this frame: ring middle (solved) xyz, axis xyz, base shift xyz, ring middle
        // (animated) xyz, animated axis xyz, ring radius (0: nothing to spread).
        const int NipState = 16;
        float[] nipState;
        int[][] nipNear; // rows around each nipple (not its own) that its base shift moves
        int[] nipCaps = new int[16], nipSpheres = new int[8]; int nipCapCount, nipSphereCount;
        int[] nipMixed; float[] nipPart, nipBefore; // mixed rows with their three corners; each corner's nipple share; corners before the step
        int[][] nipRows, nipRing, nipPatch; // nipple rows; rows around its base; areola triangles next to it
        void PrepareNipples(int sourceRows)
        {
            nipRows = nipRing = nipPatch = null; nipNear = null; nipState = null;
            int[] sides = definition.NippleSides;
            if (sides == null || sides.Length != sourceRows) return;
            int[] side = new int[renderRows];
            Array.Copy(sides, side, sourceRows);
            if (layout != null)
            {
                // An added row is nipple when every corner it is made from is that nipple.
                int[] tri = layout.SourceTriangles; float[] bary = layout.SourceBarycentric;
                for (int r = sourceRows; r < renderRows; ++r)
                {
                    int at = (r - sourceRows) * 3, s = -1;
                    for (int k = 0; k < 3; ++k)
                    {
                        if (!(bary[at + k] > 1e-6f)) continue;
                        int c = sides[tri[at + k]]; s = s < 0 ? c : s == c ? s : 0;
                    }
                    side[r] = s > 0 ? s : 0;
                }
            }
            int[] t = layout != null ? layout.RefinedTriangles : definition.Triangles;
            var rows = new System.Collections.Generic.List<int[]>(); var rings = new System.Collections.Generic.List<int[]>(); var patches = new System.Collections.Generic.List<int[]>();
            for (int s = 1; s <= 2; ++s)
            {
                var nip = new System.Collections.Generic.List<int>(); var ring = new System.Collections.Generic.HashSet<int>();
                for (int r = 0; r < renderRows; ++r) if (side[r] == s) nip.Add(r);
                if (nip.Count == 0) continue;
                for (int k = 0; k + 2 < t.Length; k += 3)
                {
                    if (side[t[k]] != s && side[t[k + 1]] != s && side[t[k + 2]] != s) continue;
                    for (int c = 0; c < 3; ++c) if (side[t[k + c]] != s) ring.Add(t[k + c]);
                }
                if (ring.Count < 3) continue;
                var patch = new System.Collections.Generic.List<int>();
                for (int k = 0; k + 2 < t.Length; k += 3)
                {
                    int a = t[k], b = t[k + 1], c = t[k + 2];
                    if (side[a] == s || side[b] == s || side[c] == s) continue;
                    if (!ring.Contains(a) && !ring.Contains(b) && !ring.Contains(c)) continue;
                    patch.Add(a); patch.Add(b); patch.Add(c);
                }
                if (patch.Count < 9) continue;
                int[] rr = new int[ring.Count]; ring.CopyTo(rr);
                rows.Add(nip.ToArray()); rings.Add(rr); patches.Add(patch.ToArray());
            }
            if (rows.Count > 0) { nipRows = rows.ToArray(); nipRing = rings.ToArray(); nipPatch = patches.ToArray(); nipState = new float[rows.Count * NipState]; }
            if (nipRows != null) nipNear = NearNipples(side, sourceRows);
            // Subdivided rows on a face between nipple and areola: part nipple, part areola.
            nipMixed = null; nipPart = null;
            if (nipRows != null && layout != null)
            {
                var mixed = new System.Collections.Generic.List<int>(); var part = new System.Collections.Generic.List<float>();
                int[] tri = layout.SourceTriangles; float[] bary = layout.SourceBarycentric;
                for (int r = sourceRows; r < renderRows; ++r)
                {
                    if (side[r] != 0) continue;
                    int at = (r - sourceRows) * 3; float w0 = 0, w1 = 0, w2 = 0;
                    if (sides[tri[at]] != 0) w0 = bary[at]; if (sides[tri[at + 1]] != 0) w1 = bary[at + 1]; if (sides[tri[at + 2]] != 0) w2 = bary[at + 2];
                    if (w0 + w1 + w2 <= 1e-6f) continue;
                    mixed.Add(r); mixed.Add(tri[at]); mixed.Add(tri[at + 1]); mixed.Add(tri[at + 2]); part.Add(w0); part.Add(w1); part.Add(w2);
                }
                if (part.Count > 0) { nipMixed = mixed.ToArray(); nipPart = part.ToArray(); nipBefore = new float[part.Count * 3]; }
            }
            // Check that only the nipple itself is firm: its width against the ring around it.
            for (int k = 0; k < rows.Count; ++k)
            {
                float[] b = definition.BindVertices; int[] rr = rings[k]; double cx = 0, cy = 0, cz = 0;
                foreach (int r in rr) if (r < sourceRows) { cx += b[r * 3]; cy += b[r * 3 + 1]; cz += b[r * 3 + 2]; }
                int nr = 0; foreach (int r in rr) if (r < sourceRows) nr++;
                if (nr == 0) continue; cx /= nr; cy /= nr; cz /= nr;
                double nipMax = 0, ringMax = 0; int ns = 0;
                foreach (int r in rows[k]) if (r < sourceRows) { ns++; double dx = b[r * 3] - cx, dy = b[r * 3 + 1] - cy, dz = b[r * 3 + 2] - cz; nipMax = Math.Max(nipMax, Math.Sqrt(dx * dx + dy * dy + dz * dz)); }
                foreach (int r in rr) if (r < sourceRows) { double dx = b[r * 3] - cx, dy = b[r * 3 + 1] - cy, dz = b[r * 3 + 2] - cz; ringMax = Math.Max(ringMax, Math.Sqrt(dx * dx + dy * dy + dz * dz)); }
                SBPlugin.LogInfo(string.Format("Nipple {0}: {1} source vertices firm, reach {2:F1} mm; base ring {3} vertices, reach {4:F1} mm", k + 1, ns, nipMax * 1000, nr, ringMax * 1000));
            }
        }

        static void PatchNormal(float[] p, int[] tris, out float nx, out float ny, out float nz)
        {
            double sx = 0, sy = 0, sz = 0;
            for (int k = 0; k + 2 < tris.Length; k += 3)
            {
                int a = tris[k] * 3, b = tris[k + 1] * 3, c = tris[k + 2] * 3;
                float ux = p[b] - p[a], uy = p[b + 1] - p[a + 1], uz = p[b + 2] - p[a + 2];
                float vx = p[c] - p[a], vy = p[c + 1] - p[a + 1], vz = p[c + 2] - p[a + 2];
                sx += uy * vz - uz * vy; sy += uz * vx - ux * vz; sz += ux * vy - uy * vx;
            }
            double l = Math.Sqrt(sx * sx + sy * sy + sz * sz);
            if (!(l > 1e-12)) { nx = ny = nz = 0; return; }
            nx = (float)(sx / l); ny = (float)(sy / l); nz = (float)(sz / l);
        }

        // Rows around each nipple, in the bind shape: within four base-ring radii of the ring's
        // middle, not the nipple itself. Which of them move, and how far, is decided per frame.
        int[][] NearNipples(int[] side, int sourceRows)
        {
            float[] b = definition.BindVertices; int[] tri = layout != null ? layout.SourceTriangles : null; float[] bary = layout != null ? layout.SourceBarycentric : null;
            int[][] near = new int[nipRows.Length][];
            for (int k = 0; k < nipRows.Length; ++k)
            {
                double cx = 0, cy = 0, cz = 0; int n = 0;
                foreach (int r in nipRing[k]) { float x, y, z; BindRow(b, tri, bary, sourceRows, r, out x, out y, out z); cx += x; cy += y; cz += z; n++; }
                cx /= n; cy /= n; cz /= n; double reach = 0;
                foreach (int r in nipRing[k]) { float x, y, z; BindRow(b, tri, bary, sourceRows, r, out x, out y, out z); reach = Math.Max(reach, Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy) + (z - cz) * (z - cz))); }
                double limit = 4 * Math.Max(reach, .005); limit *= limit;
                var list = new System.Collections.Generic.List<int>();
                for (int r = 0; r < renderRows; ++r)
                {
                    if (side[r] != 0) continue;
                    float x, y, z; BindRow(b, tri, bary, sourceRows, r, out x, out y, out z);
                    if ((x - cx) * (x - cx) + (y - cy) * (y - cy) + (z - cz) * (z - cz) <= limit) list.Add(r);
                }
                near[k] = list.ToArray();
            }
            return near;
        }
        static void BindRow(float[] b, int[] tri, float[] bary, int sourceRows, int r, out float x, out float y, out float z)
        {
            if (r < sourceRows || tri == null) { x = b[r * 3]; y = b[r * 3 + 1]; z = b[r * 3 + 2]; return; }
            int at = (r - sourceRows) * 3; x = y = z = 0;
            for (int k = 0; k < 3; ++k) { int c = tri[at + k] * 3; float w = bary[at + k]; x += w * b[c]; y += w * b[c + 1]; z += w * b[c + 2]; }
        }

        // o: solved render rows (world), a: the animated ones.
        void FirmNipples(float[] o, float[] a)
        {
            if (nipRows == null || o == null || a == null || o.Length != a.Length || o.Length != renderRows * 3) return;
            if (nipProbe == null) nipProbe = NippleProbe;
            float hardness = drawing.Settings[SB.NippleHardness];
            for (int k = 0; k < nipRows.Length; ++k)
            {
                int[] ring = nipRing[k], rows = nipRows[k]; int st = k * NipState;
                nipState[st + 15] = 0;
                double ax = 0, ay = 0, az = 0, dx = 0, dy = 0, dz = 0, tx = 0, ty = 0, tz = 0;
                for (int q = 0; q < ring.Length; ++q) { int i = ring[q] * 3; ax += a[i]; ay += a[i + 1]; az += a[i + 2]; dx += o[i]; dy += o[i + 1]; dz += o[i + 2]; }
                for (int q = 0; q < rows.Length; ++q) { int i = rows[q] * 3; tx += a[i]; ty += a[i + 1]; tz += a[i + 2]; }
                float ir = 1f / ring.Length, inn = 1f / rows.Length;
                float cax = (float)(ax * ir), cay = (float)(ay * ir), caz = (float)(az * ir);
                float cdx = (float)(dx * ir), cdy = (float)(dy * ir), cdz = (float)(dz * ir);
                float nax, nay, naz, ndx, ndy, ndz;
                PatchNormal(a, nipPatch[k], out nax, out nay, out naz);
                PatchNormal(o, nipPatch[k], out ndx, out ndy, out ndz);
                if (nax == 0 && nay == 0 && naz == 0 || ndx == 0 && ndy == 0 && ndz == 0) continue;
                // Outward: toward the nipple's tip.
                if ((float)(tx * inn - cax) * nax + (float)(ty * inn - cay) * nay + (float)(tz * inn - caz) * naz < 0)
                { nax = -nax; nay = -nay; naz = -naz; ndx = -ndx; ndy = -ndy; ndz = -ndz; }
                // Turn taking the animated areola normal toward the solved one, limited.
                float kx = nay * ndz - naz * ndy, ky = naz * ndx - nax * ndz, kz = nax * ndy - nay * ndx;
                float sn = (float)Math.Sqrt(kx * kx + ky * ky + kz * kz), cs = nax * ndx + nay * ndy + naz * ndz;
                float angle = (float)Math.Atan2(sn, cs), turn = Math.Min(angle, Math.Max(0f, NippleMaxTurn));
                if (sn > 1e-6f) { kx /= sn; ky /= sn; kz /= sn; } else { kx = ky = kz = 0; turn = 0; }
                float tc = (float)Math.Cos(turn), ts = (float)Math.Sin(turn), tv = 1f - tc;
                // The nipple's own axis after the turn: the direction it is held and pressed along.
                {
                    float d = kx * nax + ky * nay + kz * naz;
                    ndx = nax * tc + (ky * naz - kz * nay) * ts + kx * d * tv;
                    ndy = nay * tc + (kz * nax - kx * naz) * ts + ky * d * tv;
                    ndz = naz * tc + (kx * nay - ky * nax) * ts + kz * d * tv;
                }
                if (nipIn.Length < rows.Length * 3) { nipIn = new float[rows.Length * 3]; nipOut = new float[rows.Length * 3]; }
                float outward = Math.Max(0f, Math.Min(1f, NippleOutward));
                for (int q = 0; q < rows.Length; ++q)
                {
                    int i = rows[q] * 3;
                    float rx = a[i] - cax, ry = a[i + 1] - cay, rz = a[i + 2] - caz;
                    float kr = kx * rx + ky * ry + kz * rz;
                    float px = cdx + rx * tc + (ky * rz - kz * ry) * ts + kx * kr * tv;
                    float py = cdy + ry * tc + (kz * rx - kx * rz) * ts + ky * kr * tv;
                    float pz = cdz + rz * tc + (kx * ry - ky * rx) * ts + kz * kr * tv;
                    // Drawn out (a mouth sucking it) it follows nearly all the way: a sucked nipple
                    // stretches. Pressed in, or pushed sideways, vertex by vertex: none of it (that
                    // crumpled the tip); the shape below takes what presses it.
                    float en = (o[i] - px) * ndx + (o[i + 1] - py) * ndy + (o[i + 2] - pz) * ndz;
                    if (en > 0f) { px += outward * en * ndx; py += outward * en * ndy; pz += outward * en * ndz; }
                    nipIn[q * 3] = px; nipIn[q * 3 + 1] = py; nipIn[q * 3 + 2] = pz;
                }
                float reach = 0;
                for (int q = 0; q < rows.Length; ++q)
                {
                    float ex = nipIn[q * 3] - cdx, ey = nipIn[q * 3 + 1] - cdy, ez = nipIn[q * 3 + 2] - cdz;
                    reach = Math.Max(reach, ex * ex + ey * ey + ez * ez);
                }
                NearColliders(cdx, cdy, cdz, (float)Math.Sqrt(reach) + .01f);
                nipShape.Solve(nipIn, rows.Length, cdx, cdy, cdz, ndx, ndy, ndz, hardness, nipCapCount + nipSphereCount + drawn.SdfCount > 0 ? nipProbe : null, nipOut);
                for (int q = 0; q < rows.Length; ++q) { int i = rows[q] * 3; o[i] = nipOut[q * 3]; o[i + 1] = nipOut[q * 3 + 1]; o[i + 2] = nipOut[q * 3 + 2]; }
                // Base ring radius around the animated axis: how far the base shift spreads.
                float rad = 0;
                for (int q = 0; q < ring.Length; ++q)
                {
                    int i = ring[q] * 3; float ex = a[i] - cax, ey = a[i + 1] - cay, ez = a[i + 2] - caz, al = ex * nax + ey * nay + ez * naz;
                    ex -= al * nax; ey -= al * nay; ez -= al * naz; rad += (float)Math.Sqrt(ex * ex + ey * ey + ez * ez);
                }
                nipState[st] = cdx; nipState[st + 1] = cdy; nipState[st + 2] = cdz; nipState[st + 3] = ndx; nipState[st + 4] = ndy; nipState[st + 5] = ndz;
                nipState[st + 6] = nipShape.Dx; nipState[st + 7] = nipShape.Dy; nipState[st + 8] = nipShape.Dz;
                nipState[st + 9] = cax; nipState[st + 10] = cay; nipState[st + 11] = caz; nipState[st + 12] = nax; nipState[st + 13] = nay; nipState[st + 14] = naz;
                nipState[st + 15] = Math.Max(1e-4f, rad / ring.Length);
            }
        }

        // After the rows between nipple and areola have followed the nipple: the shift of its
        // base (what it could not take itself) moves it and the skin around it, fading out; then
        // another character's breast presses it flat.
        void SinkNipples(float[] o, float[] a)
        {
            if (nipRows == null || nipState == null) return;
            for (int k = 0; k < nipRows.Length; ++k)
            {
                int st = k * NipState; float r0 = nipState[st + 15]; if (!(r0 > 0)) continue;
                float sx = nipState[st + 6], sy = nipState[st + 7], sz = nipState[st + 8];
                bool shift = sx * sx + sy * sy + sz * sz > 1e-12f;
                if (shift)
                {
                    foreach (int r in nipRows[k]) { int i = r * 3; o[i] += sx; o[i + 1] += sy; o[i + 2] += sz; }
                    float cx = nipState[st + 9], cy = nipState[st + 10], cz = nipState[st + 11], nx = nipState[st + 12], ny = nipState[st + 13], nz = nipState[st + 14];
                    float pull = Math.Max(0f, Math.Min(1f, drawing.Settings[SB.NipplePull])), follow = NippleFollowMin + (1f - NippleFollowMin) * pull;
                    float fade = NippleFadeMin + (NippleFadeMax - NippleFadeMin) * pull, outer = r0 + fade;
                    foreach (int r in nipNear[k])
                    {
                        int i = r * 3; float ex = a[i] - cx, ey = a[i + 1] - cy, ez = a[i + 2] - cz, al = ex * nx + ey * ny + ez * nz;
                        if (al > outer || al < -outer) continue;
                        ex -= al * nx; ey -= al * ny; ez -= al * nz;
                        float d = (float)Math.Sqrt(ex * ex + ey * ey + ez * ez); if (d >= outer) continue;
                        float w = d <= r0 ? 1f : 1f - (d - r0) / fade; w = follow * w * w * (3f - 2f * w);
                        o[i] += w * sx; o[i + 1] += w * sy; o[i + 2] += w * sz;
                    }
                }
                FlattenOnPeer(o, nipRows[k], nipState[st] + sx, nipState[st + 1] + sy, nipState[st + 2] + sz, nipState[st + 3], nipState[st + 4], nipState[st + 5]);
            }
        }

        // Fingers, bodies and spheres near a nipple (centre, reach): only those are probed.
        void NearColliders(float x, float y, float z, float reach)
        {
            C2FastColliders c = drawn; float margin = Math.Max(0f, SkinMargin) * .5f; float[] q = c.Capsules;
            nipCapCount = 0;
            for (int k = 0; k < c.CapsuleCount; ++k)
            {
                int b = k * 7; float r = c.CapsuleReach(k) + margin + reach;
                if (C2NippleShape.SegmentDistance2(x, y, z, q[b], q[b + 1], q[b + 2], q[b + 3], q[b + 4], q[b + 5]) >= r * r) continue;
                if (nipCapCount == nipCaps.Length) Array.Resize(ref nipCaps, nipCapCount * 2);
                nipCaps[nipCapCount++] = k;
            }
            float[] s = c.Spheres; nipSphereCount = 0;
            for (int k = 0; k < c.SphereCount; ++k)
            {
                int b = k * 4; float r = s[b + 3] + margin + reach, ex = x - s[b], ey = y - s[b + 1], ez = z - s[b + 2];
                if (ex * ex + ey * ey + ez * ez >= r * r) continue;
                if (nipSphereCount == nipSpheres.Length) Array.Resize(ref nipSpheres, nipSphereCount * 2);
                nipSpheres[nipSphereCount++] = k;
            }
        }

        // C2NippleShape.Probe: pushes a point out of the fingers, bodies, spheres and items near
        // the nipple, with the skin's contact margin.
        bool NippleProbe(float x, float y, float z, out float px, out float py, out float pz)
        {
            C2FastColliders c = drawn; float margin = Math.Max(0f, SkinMargin) * .5f;
            float ox = x, oy = y, oz = z; bool hit = false; float[] q = c.Capsules;
            for (int j = 0; j < nipCapCount; ++j)
            {
                int b = nipCaps[j] * 7; float r = q[b + 6] + margin;
                float ax, ay, az, bx, by, bz; c.Meet(nipCaps[j], x, y, z, out ax, out ay, out az, out bx, out by, out bz);
                float abx = bx - ax, aby = by - ay, abz = bz - az, ab2 = abx * abx + aby * aby + abz * abz;
                float t = ab2 > 1e-12f ? ((x - ax) * abx + (y - ay) * aby + (z - az) * abz) / ab2 : 0f; t = t < 0 ? 0 : t > 1 ? 1 : t;
                float end = c.CapsuleEnds[nipCaps[j]]; if (end != q[b + 6]) r = C2FastColliders.Taper(abx, aby, abz, x - ax, y - ay, z - az, r, end + margin, out t);
                float ex = x - ax - abx * t, ey = y - ay - aby * t, ez = z - az - abz * t, d2 = ex * ex + ey * ey + ez * ez;
                if (d2 >= r * r) continue; float d = (float)Math.Sqrt(d2); if (!(d > 1e-7f)) continue;
                float f = (r - d) / d; x += ex * f; y += ey * f; z += ez * f; hit = true;
            }
            float[] s = c.Spheres;
            for (int j = 0; j < nipSphereCount; ++j)
            {
                int b = nipSpheres[j] * 4; float r = s[b + 3] + margin, ex = x - s[b], ey = y - s[b + 1], ez = z - s[b + 2], d2 = ex * ex + ey * ey + ez * ez;
                if (d2 >= r * r) continue; float d = (float)Math.Sqrt(d2); if (!(d > 1e-7f)) continue;
                float f = (r - d) / d; x += ex * f; y += ey * f; z += ez * f; hit = true;
            }
            float[] B = c.SdfBounds, R = c.SdfPose;
            for (int k = 0; k < c.SdfCount; ++k)
            {
                int bb = k * 6;
                if (x < B[bb] || y < B[bb + 1] || z < B[bb + 2] || x > B[bb + 3] || y > B[bb + 4] || z > B[bb + 5]) continue;
                int pa = k * 12;
                float rx = x - R[pa + 9], ry = y - R[pa + 10], rz = z - R[pa + 11];
                float lx = R[pa] * rx + R[pa + 3] * ry + R[pa + 6] * rz, ly = R[pa + 1] * rx + R[pa + 4] * ry + R[pa + 7] * rz, lz = R[pa + 2] * rx + R[pa + 5] * ry + R[pa + 8] * rz;
                float dist, gx, gy, gz;
                if (!c.Sdfs[k].Sample(lx, ly, lz, out dist, out gx, out gy, out gz) || dist >= margin) continue;
                float push = margin - dist;
                x += (R[pa] * gx + R[pa + 1] * gy + R[pa + 2] * gz) * push; y += (R[pa + 3] * gx + R[pa + 4] * gy + R[pa + 5] * gz) * push; z += (R[pa + 6] * gx + R[pa + 7] * gy + R[pa + 8] * gz) * push;
                hit = true;
            }
            px = x - ox; py = y - oy; pz = z - oz;
            return hit;
        }

        // Another character's breast skin (drawn.PeerVertices) sees this nipple as a flat
        // disc, so it does not give way to it: the nipple is pressed flat on that skin instead
        // of passing through it (or through her nipple).
        internal static float NippleMargin = .0005f;
        int[] nipFaces = new int[64];
        void FlattenOnPeer(float[] o, int[] rows, float cx, float cy, float cz, float nx, float ny, float nz)
        {
            float[] fv = drawn.PeerVertices; int[] f = drawn.PeerTriangles;
            if (fv == null || f == null || f.Length < 3) return;
            // The other skin's faces near this nipple.
            float reach2 = 0;
            for (int q = 0; q < rows.Length; ++q)
            {
                int i = rows[q] * 3; float dx = o[i] - cx, dy = o[i + 1] - cy, dz = o[i + 2] - cz, d2 = dx * dx + dy * dy + dz * dz;
                if (d2 > reach2) reach2 = d2;
            }
            float reach = (float)Math.Sqrt(reach2) + .01f; reach2 = reach * reach;
            int count = 0, nv = fv.Length / 3;
            for (int t = 0; t + 2 < f.Length; t += 3)
            {
                bool near = false;
                for (int k = 0; k < 3 && !near; ++k)
                {
                    int w = f[t + k]; if (w < 0 || w >= nv) { near = false; break; }
                    w *= 3; float dx = fv[w] - cx, dy = fv[w + 1] - cy, dz = fv[w + 2] - cz;
                    near = dx * dx + dy * dy + dz * dz < reach2;
                }
                if (!near) continue;
                if (count == nipFaces.Length) Array.Resize(ref nipFaces, count * 2);
                nipFaces[count++] = t / 3;
            }
            if (count == 0) return;
            float margin = Math.Max(0f, NippleMargin);
            for (int q = 0; q < rows.Length; ++q)
            {
                int i = rows[q] * 3; float px = o[i], py = o[i + 1], pz = o[i + 2];
                float best = float.MaxValue, hx = 0, hy = 0, hz = 0, fx = 0, fy = 0, fz = 0; bool found = false;
                for (int k = 0; k < count; ++k)
                {
                    int t = nipFaces[k]; float qx, qy, qz;
                    C2FastSoftSolver.ClosestOnFace(fv, f, t, px, py, pz, out qx, out qy, out qz);
                    float dx = px - qx, dy = py - qy, dz = pz - qz, d2 = dx * dx + dy * dy + dz * dz;
                    if (d2 >= best) continue;
                    int fa = f[t * 3] * 3, fb = f[t * 3 + 1] * 3, fc = f[t * 3 + 2] * 3;
                    float ux = fv[fb] - fv[fa], uy = fv[fb + 1] - fv[fa + 1], uz = fv[fb + 2] - fv[fa + 2], wx = fv[fc] - fv[fa], wy = fv[fc + 1] - fv[fa + 1], wz = fv[fc + 2] - fv[fa + 2];
                    float ax = uy * wz - uz * wy, ay = uz * wx - ux * wz, az = ux * wy - uy * wx, l = (float)Math.Sqrt(ax * ax + ay * ay + az * az);
                    if (!(l > 1e-12f)) continue;
                    best = d2; hx = qx; hy = qy; hz = qz; fx = ax / l; fy = ay / l; fz = az / l; found = true;
                }
                if (!found) continue;
                float sd = (px - hx) * fx + (py - hy) * fy + (pz - hz) * fz;
                if (sd >= margin) continue;
                // Past the open rim of that skin the nearest point is an edge: not inside.
                if (sd < 0 && -sd < .7f * (float)Math.Sqrt(best)) continue;
                // Pressed back into her own breast (the nipple flattens); along the other skin's
                // normal where it meets it at a slant.
                float c = -(nx * fx + ny * fy + nz * fz), need = margin - sd;
                if (need > .015f) need = .015f;
                // One direction turns into the other gradually: a switch made nipple and areola jump.
                float w = Math.Max(0f, Math.Min(1f, (c - .3f) / .5f)); w = w * w * (3f - 2f * w);
                float mx = fx + (-nx - fx) * w, my = fy + (-ny - fy) * w, mz = fz + (-nz - fz) * w;
                float s = need / Math.Max(.3f, mx * fx + my * fy + mz * fz);
                o[i] += mx * s; o[i + 1] += my * s; o[i + 2] += mz * s;
            }
        }

        // After the solve: the new rows follow their corners, everything is pushed out of
        // fingers and props, and the dent is evened out.
        void FinishSkin(float[] output, float[] renderNative)
        {
            if (layout != null)
            {
                C2BreastSubdivision.Expand(layout, renderNative, output);
                if (tissueSkin != null) C2BreastSubdivision.Expand(layout, renderNative, tissueSkin); // added rows from the unpushed tissue
                if (drawn.SdfCount > 0) ProjectSkin(output, addedIds, addedNodes, addedIds.Length);
                if (drawn.CapsuleCount > 0 && C2FastSoftSolver.CapsuleOneSided)
                    solver.ProjectSkinOnCapsules(output, addedIds, addedNodes, drawn, Math.Max(0f, SkinMargin) * .5f, addedIds.Length);
            }
            bool pressed = drawn.CapsuleCount > 0 || drawn.SdfCount > 0;
            float spread = drawing.Settings[SB.DentSpread];
            if (pressed && dentSpread != null && spread > 0f)
            {
                int[] pulled = dentSpread.Rows; bool deep = false;
                if (drawn.SdfCount > 0 && pulled != null)
                {
                    if (fingerDepths.Length != pulled.Length * 4) fingerDepths = new float[pulled.Length * 4];
                    deep = solver.FingerDepth(tissueSkin, pulled, rowNodes, drawn, Math.Max(0f, SkinMargin) * .5f, fingerDepths);
                }
                dentSpread.Pool = Parallel ? pool : null; dentSpread.Apply(tissueSkin, output, spread, deep ? fingerDepths : null);
            }
            if (drawing.Settings.On(SB.SmoothDents) && smoother != null && (small || pressed))
            {
                C2SkinSmooth.Projector push = delegate(float[] o, int[] pi, int[] pn, int pc)
                {
                    if (drawn.SdfCount > 0) ProjectSkin(o, pi, pn, pc);
                    if (drawn.CapsuleCount > 0 && C2FastSoftSolver.CapsuleOneSided) solver.ProjectSkinOnCapsules(o, pi, pn, drawn, Math.Max(0f, SkinMargin) * .5f, pc);
                };
                if (small) smoother.ApplyWide(output, renderNative, rowNodes, pressed ? push : null, SmallPasses);
                else smoother.Apply(output, renderNative, rowNodes, push);
            }
            FingerSheet(output, renderNative);
            if (drawing.Ribs != null) drawing.Ribs.Hold(output, renderNative, skinRows, rowNodes);
            solver.ProjectOnPeer(output, skinRows);
            if (nipMixed != null) for (int k = 0; k < nipPart.Length; ++k) { int c = nipMixed[k / 3 * 4 + 1 + k % 3] * 3; nipBefore[k * 3] = output[c]; nipBefore[k * 3 + 1] = output[c + 1]; nipBefore[k * 3 + 2] = output[c + 2]; }
            FirmNipples(output, renderNative);
            // Rows between nipple and areola follow the nipple by their share of it.
            if (nipMixed != null) for (int k = 0; k < nipPart.Length; ++k)
            {
                float w = nipPart[k]; if (w == 0) continue;
                int r = nipMixed[k / 3 * 4] * 3, c = nipMixed[k / 3 * 4 + 1 + k % 3] * 3;
                output[r] += w * (output[c] - nipBefore[k * 3]); output[r + 1] += w * (output[c + 1] - nipBefore[k * 3 + 1]); output[r + 2] += w * (output[c + 2] - nipBefore[k * 3 + 2]);
            }
            SinkNipples(output, renderNative);
        }

        void ProjectSkin(float[] output)
        { if (simulatedSourceVertexIds != null) ProjectSkin(output, simulatedSourceVertexIds, skinNodes, simulatedSourceVertexIds.Length); }

        // The first `count` rows of ids (nodes: their solver node).
        void ProjectSkin(float[] output, int[] ids, int[] nodes, int count)
        { if (ids != null) solver.ProjectSkinOnSdfs(output, ids, nodes, drawn, Math.Max(0f, SkinMargin) * .5f, count); }

        // Detailed fingers (C2FingerMesh): each finger segment near the breasts as a solid of its
        // own mesh, posed this frame. They take the place of the finger capsules (C2BoneCapsules
        // leaves those out): the tissue, the drawn skin and the nipples all meet the real fingers.
        object[] fingerSegments = new object[0]; float[] fingerPoses = new float[0]; int fingerCount;
        // Timing, logged every 5 s while something presses (solver step, skin finish, fine sheet).
        long timeSolve, timeFinish, timeSheet, timedSteps, timeLogAt; int timedSheetRows, timedSdfs, timedCaps;
        void LogTiming()
        {
            timedSdfs = Math.Max(timedSdfs, drawn.SdfCount); timedCaps = Math.Max(timedCaps, drawn.CapsuleCount);
            long now = System.Diagnostics.Stopwatch.GetTimestamp(), f = System.Diagnostics.Stopwatch.Frequency;
            if (timeLogAt == 0) timeLogAt = now + 5 * f;
            if (now < timeLogAt) return;
            timeLogAt = now + 5 * f;
            if (timedSteps > 0 && (timedSdfs > 0 || timedCaps > 0))
            {
                double k = 1000.0 / f / timedSteps;
                SBPlugin.LogInfo("Soft body timing: " + timedSteps / 5 + " steps/s, solve " + (timeSolve * k).ToString("F1") + " ms, skin finish " + (timeFinish * k).ToString("F1") +
                    " ms (fine finger skin " + (timeSheet * k).ToString("F1") + " ms, " + timedSheetRows + " rows), up to " + timedCaps + " capsules, " + timedSdfs + " solids (" + drawing.Fingers + " finger segments), " + drawing.State.Substeps + " substeps");
            }
            timeSolve = timeFinish = timeSheet = timedSteps = 0; timedSheetRows = timedSdfs = timedCaps = 0;
        }
        // The visible skin around them, solved as its own fine sheet (C2FingerSkin).
        C2FingerSkin fingerSkin; int[] fingerSkinTriangles; bool[] fingerSkinRows; float[] fingerSkinBind;
        readonly C2FingerSkin.Shapes fingerShapes = new C2FingerSkin.Shapes();
        C2FingerSkin.Outward fingerOutward; string fingerSheetNote = "";
        int[] sheetIds = new int[0], sheetNodes = new int[0];
        void FingerSheet(float[] output, float[] renderNative)
        {
            fingerSheetNote = "";
            fingerShapes.Clear();
            for (int k = 0; k < drawn.SdfCount; ++k) if (drawn.SdfHand[k]) fingerShapes.Add(drawn.Sdfs[k], drawn.SdfPose, k * 12);
            if (fingerShapes.Count == 0 && fingerSkin == null) return; // with none left, skin still glides back
            if (fingerSkin == null)
            {
                if (fingerSkinTriangles == null || fingerSkinRows == null || fingerSkinBind == null || fingerSkinRows.Length != renderRows) return;
                try { fingerSkin = new C2FingerSkin(renderRows, fingerSkinTriangles, fingerSkinRows, fingerSkinBind); }
                catch (Exception error) { fingerSkinTriangles = null; SBPlugin.LogWarning("Detailed fingers' fine skin off: " + error.Message); return; }
            }
            if (fingerOutward == null) fingerOutward = delegate(int row, out float nx, out float ny, out float nz)
            {
                uint inside; nx = ny = nz = 0;
                return rowNodes != null && row >= 0 && row < rowNodes.Length && rowNodes[row] >= 0 && solver.OneSidedAt(rowNodes[row], out nx, out ny, out nz, out inside) && nx * nx + ny * ny + nz * nz > .25f;
            };
            var w = System.Diagnostics.Stopwatch.StartNew();
            fingerSkin.Pool = pool;
            fingerSkin.Apply(output, renderNative, fingerShapes, fingerOutward, Math.Max(0f, SkinMargin) * .5f);
            // Skin that rose between the fingers stays out of the palm and other capsules.
            if (fingerSkin.LastZone > 0 && drawn.CapsuleCount > 0 && C2FastSoftSolver.CapsuleOneSided)
            {
                int count = fingerSkin.SheetRows(ref sheetIds); if (sheetNodes.Length < count) sheetNodes = new int[sheetIds.Length];
                for (int q = 0; q < count; ++q) sheetNodes[q] = rowNodes[sheetIds[q]];
                solver.ProjectSkinOnCapsules(output, sheetIds, sheetNodes, drawn, Math.Max(0f, SkinMargin) * .5f, count);
                fingerSkin.CopySeams(output);
            }
            timeSheet += w.ElapsedTicks; timedSheetRows = Math.Max(timedSheetRows, fingerSkin.LastZone);
            fingerSheetNote = "; fine finger skin " + fingerSkin.LastZone + " rows, " + fingerSkin.LastContacts + " touching, dent " + (fingerSkin.LastDepth * 1000).ToString("F1") +
                " mm, bulge " + (fingerSkin.LastBulge * 1000).ToString("F1") + " mm, " + w.Elapsed.TotalMilliseconds.ToString("F1") + " ms";
        }
        void SetFingers(C2DeformationInput input)
        {
            fingerCount = 0;
            int n = input.FingerSdfs != null && input.FingerPoses != null ? Math.Min(input.FingerCount, Math.Min(input.FingerSdfs.Length, input.FingerPoses.Length / 12)) : 0;
            if (n <= 0 || !settings.On(SB.HandContact) || !settings.On(SB.DetailedFingers)) return;
            if (fingerSegments.Length < n) { fingerSegments = new object[n]; fingerPoses = new float[n * 12]; }
            float[] R = rotationScratch;
            for (int k = 0; k < n; ++k)
            {
                C2FastSdf sdf = input.FingerSdfs[k] as C2FastSdf; if (sdf == null) continue;
                int at = k * 12; Array.Copy(input.FingerPoses, at, R, 0, 9);
                float tx = input.FingerPoses[at + 9], ty = input.FingerPoses[at + 10], tz = input.FingerPoses[at + 11];
                colliders.AddSdf(sdf, R, tx, ty, tz, PreviousPose(sdf, R, tx, ty, tz), true);
                RememberPose(sdf, R, tx, ty, tz);
                Array.Copy(input.FingerPoses, at, fingerPoses, fingerCount * 12, 12);
                fingerSegments[fingerCount++] = input.FingerSegments != null && k < input.FingerSegments.Length ? input.FingerSegments[k] : null;
            }
        }

        C2FastSdf[] lastSdfs = new C2FastSdf[8], nextSdfs = new C2FastSdf[8];
        float[] lastPoses = new float[96], nextPoses = new float[96], startScratch = new float[12];
        bool[] lastUsed = new bool[8];
        int lastCount, nextCount;
        const float SweepMaxTravel = .12f; // farther than this in one frame is a placement, not motion

        float[] PreviousPose(C2FastSdf sdf, float[] R, float tx, float ty, float tz)
        {
            int best = -1; float bestD = SweepMaxTravel * SweepMaxTravel;
            for (int j = 0; j < lastCount; ++j)
            {
                if (lastUsed[j] || !ReferenceEquals(lastSdfs[j], sdf)) continue;
                int a = j * 12;
                float dx = lastPoses[a + 9] - tx, dy = lastPoses[a + 10] - ty, dz = lastPoses[a + 11] - tz, d = dx * dx + dy * dy + dz * dz;
                // Rotation change under about 60 degrees: trace(R0^T R) > 1 + 2 cos 60.
                float tr = 0; for (int k = 0; k < 9; ++k) tr += lastPoses[a + k] * R[k];
                if (d <= bestD && tr > 2f) { bestD = d; best = j; }
            }
            if (best < 0) return null;
            lastUsed[best] = true;
            Array.Copy(lastPoses, best * 12, startScratch, 0, 12);
            return startScratch;
        }

        void RememberPose(C2FastSdf sdf, float[] R, float tx, float ty, float tz)
        {
            if (nextCount == nextSdfs.Length)
            {
                int cap = nextCount * 2;
                Array.Resize(ref nextSdfs, cap); Array.Resize(ref nextPoses, cap * 12);
                Array.Resize(ref lastSdfs, cap); Array.Resize(ref lastPoses, cap * 12); Array.Resize(ref lastUsed, cap);
            }
            int a = nextCount * 12; Array.Copy(R, 0, nextPoses, a, 9); nextPoses[a + 9] = tx; nextPoses[a + 10] = ty; nextPoses[a + 11] = tz;
            nextSdfs[nextCount++] = sdf;
        }

        // Props up to 1.5m across get an exact distance grid; larger meshes (rooms, floors) use triangles.
        static bool SmallRigid(float[] v)
        {
            float x0 = float.MaxValue, y0 = float.MaxValue, z0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue, z1 = float.MinValue;
            for (int i = 0; i + 2 < v.Length; i += 3)
            {
                x0 = Math.Min(x0, v[i]); x1 = Math.Max(x1, v[i]); y0 = Math.Min(y0, v[i + 1]); y1 = Math.Max(y1, v[i + 1]); z0 = Math.Min(z0, v[i + 2]); z1 = Math.Max(z1, v[i + 2]);
            }
            return Math.Max(x1 - x0, Math.Max(y1 - y0, z1 - z0)) <= 1.5f;
        }

        static void World(float[] p, int i, float r00, float r01, float r02, float r10, float r11, float r12, float r20, float r21, float r22,
            float tx, float ty, float tz, out float x, out float y, out float z)
        {
            int a = i * 3; float lx = p[a], ly = p[a + 1], lz = p[a + 2];
            x = r00 * lx + r01 * ly + r02 * lz + tx; y = r10 * lx + r11 * ly + r12 * lz + ty; z = r20 * lx + r21 * ly + r22 * lz + tz;
        }
    }
}
