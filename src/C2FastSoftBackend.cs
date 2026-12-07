using System;
using System.IO;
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
        readonly C2FastSoftFactory inner; readonly string bankPath; readonly int levels; // of subdivision
        internal C2FastSoftRefinedFactory(string preparedBankPath, int skinDetail) { levels = Math.Max(0, Math.Min(2, skinDetail)); bankPath = preparedBankPath; inner = new C2FastSoftFactory(preparedBankPath); }
        public IC2DeformationBackend Create(C2DeformationDefinition definition) { return inner.Create(definition); }

        static readonly object cacheGate = new object();
        static readonly System.Collections.Generic.Dictionary<string, C2RefinedRenderLayout> layouts = new System.Collections.Generic.Dictionary<string, C2RefinedRenderLayout>();
        static C2PreparedNativeBank bankCache; static string bankCachePath;

        public C2RefinedRenderLayout PrepareRenderLayout(C2DeformationDefinition source)
        {
            if (source == null || !source.Body || levels <= 0) return null;
            try
            {
                string identity = C2RefinementValidation.SourceIdentity(source), key = identity + "/" + levels + (source.NippleSides != null ? "/n" : "");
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
                    C2RefinedRenderLayout layout = C2BreastSubdivision.Build(count, source.Triangles, selected, levels, identity);
                    C2RefinementValidation.Validate(layout, source);
                    if (layouts.Count > 8) layouts.Clear();
                    layouts[key] = layout;
                    SBPlugin.LogInfo(string.Format("Breast skin detail {0}: {1} -> {2} vertices for {3} ({4:F0} ms)", levels, count, layout.RenderCount, source.SourceName,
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

        readonly object gate = new object();
        readonly AutoResetEvent wake = new AutoResetEvent(false);
        readonly C2DeformationDefinition definition;
        readonly string bankPath;
        readonly Thread thread;
        C2DeformationInput pending;
        C2DeformationOutput completed;
        bool disposed, resetRequested;
        int[] simulatedSourceVertexIds;
        string failure = "";
        // diagnostics
        bool diagEnabled, diagPaused; int diagStep, diagStepSeen; C2DeformationDebugFrame debugFrame;

        // worker-owned
        C2PreparedNativeBank bank;
        C2FastSoftSolver solver;
        // Small breasts use a lighter volume made for them (C2VolumeFit), with firmer settings to match it.
        internal static float SmallFrequency = 3f, SmallElasticity = 2f, SmallFreedom = .3f, SmallContact = .3f, SmallPull = 1.5f;
        internal static int SmallPasses = 8; // its points are far apart for the size of the breast: without this the skin shows facets
        C2PreparedNativeBank largeBank, smallBank; bool small, sizeKnown, smallWanted, smallFailed;
        int[] paintOf, paintTo, domainIds; float[] paintElasticity, paintDamping;
        readonly C2FastSoftParams parameters = new C2FastSoftParams();
        readonly C2FastColliders colliders = new C2FastColliders();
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
        { lock (gate) return disposed || simulatedSourceVertexIds == null ? new int[0] : (int[])simulatedSourceVertexIds.Clone(); }

        public void Submit(C2DeformationInput frame)
        {
            if (frame == null || frame.Instance != definition.Instance || frame.Generation != definition.Generation)
                throw new ArgumentException("Input does not belong to this source generation.");
            lock (gate) { if (disposed) return; pending = frame; }
            wake.Set();
        }

        public bool TryConsume(out C2DeformationOutput frame)
        {
            lock (gate) { frame = completed; completed = null; return frame != null; }
        }

        public void Reset()
        { lock (gate) { pending = null; completed = null; resetRequested = true; resting = false; } }

        public void SetDiagnosticMode(bool enabled, bool paused, int stepRequest)
        { lock (gate) { diagEnabled = enabled; diagPaused = enabled && paused; diagStep = stepRequest; } }

        public C2DeformationDebugFrame DebugFrame { get { lock (gate) return debugFrame; } }

        public void Dispose()
        {
            lock (gate) { if (disposed) return; disposed = true; pending = null; completed = null; }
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
                lock (gate) if (!disposed) simulatedSourceVertexIds = domain;
            }
            catch (Exception error)
            {
                lock (gate) failure = error.GetType().Name + ": " + error.Message;
            }
            try
            {
                while (true)
                {
                    wake.WaitOne();
                    C2DeformationInput input; bool reset, paused; bool diag;
                    lock (gate)
                    {
                        if (disposed) return;
                        input = pending; pending = null; reset = resetRequested; resetRequested = false;
                        diag = diagEnabled;
                        paused = diagPaused && diagStep == diagStepSeen;
                        diagStepSeen = diagStep;
                    }
                    if (input == null) continue;
                    long am = C2AllocProfile.Mark();
                    C2DeformationOutput result = Process(input, reset, paused, diag);
                    C2AllocProfile.Add(C2AllocProfile.Worker, ref am);
                    lock (gate) { if (disposed) return; completed = result; }
                }
            }
            finally { if (solver != null) solver.Dispose(); }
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
            bank = next; solver = made; small = Small = use; paintOf = of; paintTo = to; refs = new float[next.NodeCount * 3]; lastMutation = -1; lastTime = double.NaN;
            parameters.ElasticityWeights = parameters.DampingWeights = null;
            skinNodes = nodes; PrepareRowNodes(domainIds, nodes);
            for (int i = 0; i < debugNodes.Length; ++i) debugNodes[i] = debugRefs[i] = null;
            old.Dispose();
            SBPlugin.LogInfo(string.Format("{0}: breasts of {1:F2} l, {2} volume ({3} points)", definition.SourceName, litres, use ? "small" : "large", next.NodeCount));
        }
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

        C2DeformationOutput Process(C2DeformationInput input, bool reset, bool paused, bool diag)
        {
            string setupFailure; lock (gate) setupFailure = failure;
            if (solver == null)
                return new C2DeformationOutput(input.Instance, input.Generation, input.Sequence, C2DeformationCoordinates.SubmittedWorldPositions,
                    null, false, setupFailure.Length != 0 ? "fast solver unavailable: " + setupFailure : "fast solver loading", 0);
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            settings = input.Settings;
            try
            {
                if (reset) { solver.Reset(); lastTime = double.NaN; sizeKnown = false; }
                if (!sizeKnown || smallWanted != settings.On(SB.SmallVolume)) ChooseVolume(input.NativeWorldPositions);
                if (!bank.TryBindNodesInto(input.NativeWorldPositions, refs))
                    return Fail(input, "native pose could not drive the breast nodes");
                float dt = double.IsNaN(lastTime) ? input.Dt : (float)(input.Time - lastTime);
                lastTime = input.Time;
                // Only an invalid clock resets the tissue. A long frame (loading, a hitch) keeps
                // the state and the solver clamps the step: resetting would snap the breast to
                // its animated shape, through anything pressed into it, and the contact would
                // then push the skin out the far side of the object.
                if (!(dt >= 0) || float.IsInfinity(dt)) { solver.Reset(); dt = input.Dt; }
                ReadParameters();
                BuildColliders(input.CollisionSnapshot, input.Capsules, input.CapsuleCount);
                colliders.SetMouths(input.Mouths, input.MouthCount, input.MouthSuction);
                colliders.SetPeers(input.PeerVertices, input.PeerTriangles);
                solver.Step(refs, dt, parameters, colliders, paused);
                if (!paused)
                {
                    float dev, speed; solver.Settledness(out dev, out speed);
                    resting = solver.LastContacts == 0 && dev < RestDistance && speed < RestSpeed;
                }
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
                if (!bank.TryTransferInto(input.NativeWorldPositions, refs, solver.Positions, sourceOut))
                { solver.Reset(); return Fail(input, "solver produced an invalid shape; reset to the animated pose"); }
                if (SmoothEdge && skinEdge != null) skinEdge.Apply(input.NativeWorldPositions, sourceOut);
                if (colliders.SdfCount > 0 && !paused) ProjectSkin(sourceOut);
                // Hands and bodies: no skin vertex inside or just over a capsule.
                if (colliders.CapsuleCount > 0 && !paused && C2FastSoftSolver.CapsuleOneSided)
                    solver.ProjectSkinOnCapsules(sourceOut, simulatedSourceVertexIds, skinNodes, colliders, Math.Max(0f, SkinMargin) * .5f);
                if (layout != null)
                {
                    Array.Copy(sourceOut, output, sourceOut.Length);
                    Array.Copy(renderNative, sourceOut.Length, output, sourceOut.Length, renderNative.Length - sourceOut.Length);
                }
                if (!paused) FinishSkin(output, renderNative);
                else if (layout != null) C2BreastSubdivision.Expand(layout, renderNative, output);
                double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000.0 / System.Diagnostics.Stopwatch.Frequency; Milliseconds = (float)ms;
                if (diag)
                {
                    // Three rotating node buffers: the main thread reads the newest frame;
                    // a buffer is rewritten two steps after it was published.
                    float[] nodes = debugNodes[debugNodeIndex], nodeRefs = debugRefs[debugNodeIndex];
                    if (nodes == null || nodes.Length != solver.Positions.Length) debugNodes[debugNodeIndex] = nodes = new float[solver.Positions.Length];
                    if (nodeRefs == null || nodeRefs.Length != refs.Length) debugRefs[debugNodeIndex] = nodeRefs = new float[refs.Length];
                    Array.Copy(refs, nodeRefs, refs.Length);
                    debugNodeIndex = (debugNodeIndex + 1) % debugNodes.Length;
                    Array.Copy(solver.Positions, nodes, nodes.Length);
                    C2DeformationDebugFrame frame = new C2DeformationDebugFrame(nodes, bank.DiagnosticTriangles, bank.DiagnosticPins,
                        input.CollisionSnapshot, paused ? "fast solver paused" : "fast solver", !paused, input.Time, 0, input.Sequence);
                    frame.ReferenceNodes = nodeRefs; frame.PaintOf = paintOf; frame.PaintTo = paintTo;
                    frame.SolverCapsuleCount = colliders.CapsuleCount; frame.SolverCapsules = Copy(colliders.Capsules, colliders.CapsuleCount * 7);
                    frame.SolverSphereCount = colliders.SphereCount; frame.SolverSpheres = Copy(colliders.Spheres, colliders.SphereCount * 4);
                    frame.SolverMouthCount = colliders.MouthCount; frame.SolverMouths = Copy(colliders.Mouths, colliders.MouthCount * 7);
                    frame.SolverBoundsCount = colliders.SdfCount; frame.SolverBounds = Copy(colliders.SdfBounds, colliders.SdfCount * 6);
                    frame.SolverTriangleCount = colliders.TriangleCount;
                    frame.SolverPeerVertices = colliders.PeerVertices != null ? colliders.PeerVertices.Length / 3 : 0;
                    int ns = colliders.SdfCount;
                    // The overlay and brush need only the node positions. The prop poses
                    // and the full skin copy (~110 KB per frame) are for test probes.
                    if (DebugCarriesStep)
                    {
                        frame.SdfCount = ns; frame.Sdfs = new object[ns]; Array.Copy(colliders.Sdfs, frame.Sdfs, ns);
                        frame.SdfPose = new float[ns * 12]; Array.Copy(colliders.SdfPose, frame.SdfPose, ns * 12);
                        frame.SdfBounds = new float[ns * 6]; Array.Copy(colliders.SdfBounds, frame.SdfBounds, ns * 6);
                        frame.Output = (float[])output.Clone();
                    }
                    lock (gate) debugFrame = frame;
                }
                string status = "fast solver " + ms.ToString("F1") + " ms (" + solver.LastMilliseconds.ToString("F1") + " physics), " +
                    solver.LastSubsteps + " substeps, " + solver.LastContacts + " contacts, " +
                    colliders.SphereCount + "/" + colliders.CapsuleCount + "/" + colliders.SdfCount + "/" + colliders.TriangleCount + " sphere/capsule/prop/triangle" + (sdfPending > 0 ? ", " + sdfPending + " prop shapes preparing" : "");
                C2DeformationOutput result = new C2DeformationOutput(input.Instance, input.Generation, input.Sequence, C2DeformationCoordinates.SubmittedWorldPositions,
                    output, true, status, ms);
                result.MovableRows = movableRows;
                return result;
            }
            catch (Exception error)
            {
                solver.Reset();
                return Fail(input, "fast solver error " + error.GetType().Name + ": " + error.Message);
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
        void BuildColliders(C2NativeCollisionSnapshot snapshot, float[] capsules, int capsuleCount)
        {
            colliders.Clear(); sdfPending = 0;
            // Last frame's prop poses become the sweep starts; this frame's are collected anew.
            { C2FastSdf[] ts = lastSdfs; lastSdfs = nextSdfs; nextSdfs = ts; float[] tq = lastPoses; lastPoses = nextPoses; nextPoses = tq;
              lastCount = nextCount; nextCount = 0; Array.Clear(lastUsed, 0, lastUsed.Length); }
            if (capsules != null)
                for (int i = 0; i < capsuleCount && i * 7 + 6 < capsules.Length; ++i)
                {
                    int o = i * 7;
                    colliders.AddCapsule(capsules[o], capsules[o + 1], capsules[o + 2], capsules[o + 3], capsules[o + 4], capsules[o + 5], capsules[o + 6]);
                }
            if (snapshot == null || snapshot.Colliders == null) return;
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
            foreach (C2NativeCollisionFrame frame in snapshot.Colliders)
            {
                C2NativeCollisionGeometry g = frame == null ? null : frame.Geometry;
                if (g == null || !g.RigidDefinitionSupported || frame.RigidPose == null || frame.RigidPose.Length != 7) continue;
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
        C2SkinSmooth smoother;
        float[] sourceScratch;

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
            PrepareNipples(sourceRows);
        }

        // Nipples (definition.NippleSides). A real nipple is firmer than the breast: it moves
        // and turns with the areola around it as one piece. Of the solve's own shape it keeps
        // part of a push straight in (it flattens) and little of a push sideways, so it neither
        // bends over nor fences with another nipple. The areola stays soft.
        internal static float NippleSideways = .15f, NippleInward = .6f;
        internal static float NippleOutward = .85f;
        // A crushed areola can face any way: the nipple turns with it at most this far (radians),
        // and pressed flat it keeps at least this share of its height above the areola.
        internal static float NippleMaxTurn = .45f, NippleMinHeight = .3f;
        int[] nipMixed; float[] nipPart, nipBefore; // mixed rows with their three corners; each corner's nipple share; corners before the step
        int[][] nipRows, nipRing, nipPatch; // nipple rows; rows around its base; areola triangles next to it
        void PrepareNipples(int sourceRows)
        {
            nipRows = nipRing = nipPatch = null;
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
            if (rows.Count > 0) { nipRows = rows.ToArray(); nipRing = rings.ToArray(); nipPatch = patches.ToArray(); }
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

        // o: solved render rows (world), a: the animated ones.
        void FirmNipples(float[] o, float[] a)
        {
            if (nipRows == null || o == null || a == null || o.Length != a.Length || o.Length != renderRows * 3) return;
            float side = Math.Max(0f, Math.Min(1f, NippleSideways)), inward = Math.Max(0f, Math.Min(1f, NippleInward));
            for (int k = 0; k < nipRows.Length; ++k)
            {
                int[] ring = nipRing[k], rows = nipRows[k];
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
                for (int q = 0; q < rows.Length; ++q)
                {
                    int i = rows[q] * 3;
                    float rx = a[i] - cax, ry = a[i + 1] - cay, rz = a[i + 2] - caz;
                    float kr = kx * rx + ky * ry + kz * rz;
                    float px = cdx + rx * tc + (ky * rz - kz * ry) * ts + kx * kr * tv;
                    float py = cdy + ry * tc + (kz * rx - kx * rz) * ts + ky * kr * tv;
                    float pz = cdz + rz * tc + (kx * ry - ky * rx) * ts + kz * kr * tv;
                    float ex = o[i] - px, ey = o[i + 1] - py, ez = o[i + 2] - pz, en = ex * ndx + ey * ndy + ez * ndz;
                    // Drawn out (a mouth sucking it) it follows nearly all the way: a sucked nipple stretches.
                    float keep = en < 0f ? inward : Math.Max(0f, Math.Min(1f, NippleOutward));
                    o[i] = px + side * (ex - en * ndx) + keep * en * ndx;
                    o[i + 1] = py + side * (ey - en * ndy) + keep * en * ndy;
                    o[i + 2] = pz + side * (ez - en * ndz) + keep * en * ndz;
                }
                // Never pressed into her own areola: keep part of each row's height above it.
                // Before the other breast flattens it: that breast sees this nipple only as a
                // flat disc, so a height kept after that would poke the nipple into it.
                float floor = Math.Max(0f, Math.Min(1f, NippleMinHeight));
                for (int q = 0; q < rows.Length; ++q)
                {
                    int i = rows[q] * 3;
                    float rest = (a[i] - cax) * nax + (a[i + 1] - cay) * nay + (a[i + 2] - caz) * naz;
                    if (!(rest > 0f)) continue;
                    float now = (o[i] - cdx) * ndx + (o[i + 1] - cdy) * ndy + (o[i + 2] - cdz) * ndz, low = floor * rest;
                    if (now < low) { float up = low - now; o[i] += ndx * up; o[i + 1] += ndy * up; o[i + 2] += ndz * up; }
                }
                FlattenOnPeer(o, rows, cdx, cdy, cdz, ndx, ndy, ndz);
            }
        }

        // Another character's breast skin (colliders.PeerVertices) sees this nipple as a flat
        // disc, so it does not give way to it: the nipple is pressed flat on that skin instead
        // of passing through it (or through her nipple).
        internal static float NippleMargin = .0005f;
        int[] nipFaces = new int[64];
        void FlattenOnPeer(float[] o, int[] rows, float cx, float cy, float cz, float nx, float ny, float nz)
        {
            float[] fv = colliders.PeerVertices; int[] f = colliders.PeerTriangles;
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
                if (colliders.SdfCount > 0) ProjectSkin(output, addedIds, addedNodes, addedIds.Length);
                if (colliders.CapsuleCount > 0 && C2FastSoftSolver.CapsuleOneSided)
                    solver.ProjectSkinOnCapsules(output, addedIds, addedNodes, colliders, Math.Max(0f, SkinMargin) * .5f, addedIds.Length);
            }
            bool pressed = colliders.CapsuleCount > 0 || colliders.SdfCount > 0;
            if (settings.On(SB.SmoothDents) && smoother != null && (small || pressed))
            {
                C2SkinSmooth.Projector push = delegate(float[] o, int[] pi, int[] pn, int pc)
                {
                    if (colliders.SdfCount > 0) ProjectSkin(o, pi, pn, pc);
                    if (colliders.CapsuleCount > 0 && C2FastSoftSolver.CapsuleOneSided) solver.ProjectSkinOnCapsules(o, pi, pn, colliders, Math.Max(0f, SkinMargin) * .5f, pc);
                };
                if (small) smoother.ApplyWide(output, renderNative, rowNodes, pressed ? push : null, SmallPasses);
                else smoother.Apply(output, renderNative, rowNodes, push);
            }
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
        }

        void ProjectSkin(float[] output)
        { if (simulatedSourceVertexIds != null) ProjectSkin(output, simulatedSourceVertexIds, skinNodes, simulatedSourceVertexIds.Length); }

        // The first `count` rows of ids (nodes: their solver node).
        void ProjectSkin(float[] output, int[] ids, int[] nodes, int count)
        {
            if (ids == null) return;
            bool oneSided = C2FastSoftSolver.OneSided && nodes != null && nodes.Length >= count;
            float limit = C2FastSoftSolver.OutwardLimit;
            C2FastColliders c = colliders; float margin = Math.Max(0f, SkinMargin) * .5f;
            float[] B = c.SdfBounds, R = c.SdfPose;
            for (int q = 0; q < count; ++q)
            {
                int a = ids[q] * 3; if (a < 0 || a + 2 >= output.Length) continue;
                float px = output[a], py = output[a + 1], pz = output[a + 2];
                bool moved = false;
                float ox = 0, oy = 0, oz = 0; uint inside = 0;
                // Skin follows its solver node: no push where the prop is inside the tissue,
                // and never outward.
                bool gate = oneSided && solver.OneSidedAt(nodes[q], out ox, out oy, out oz, out inside);
                for (int k = 0; k < c.SdfCount; ++k)
                {
                    int bb = k * 6;
                    if (px < B[bb] || py < B[bb + 1] || pz < B[bb + 2] || px > B[bb + 3] || py > B[bb + 4] || pz > B[bb + 5]) continue;
                    int pa = k * 12;
                    float rx = px - R[pa + 9], ry = py - R[pa + 10], rz = pz - R[pa + 11];
                    float lx = R[pa] * rx + R[pa + 3] * ry + R[pa + 6] * rz;
                    float ly = R[pa + 1] * rx + R[pa + 4] * ry + R[pa + 7] * rz;
                    float lz = R[pa + 2] * rx + R[pa + 5] * ry + R[pa + 8] * rz;
                    float dist, gx, gy, gz;
                    if (!c.Sdfs[k].Sample(lx, ly, lz, out dist, out gx, out gy, out gz) || dist >= margin) continue;
                    float push = margin - dist;
                    float wx = R[pa] * gx + R[pa + 1] * gy + R[pa + 2] * gz, wy = R[pa + 3] * gx + R[pa + 4] * gy + R[pa + 5] * gz, wz = R[pa + 6] * gx + R[pa + 7] * gy + R[pa + 8] * gz;
                    if (gate && ((k < 32 && (inside & (1u << k)) != 0) || wx * ox + wy * oy + wz * oz > limit)) continue;
                    px += wx * push; py += wy * push; pz += wz * push;
                    moved = true;
                }
                if (moved) { output[a] = px; output[a + 1] = py; output[a + 2] = pz; }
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
