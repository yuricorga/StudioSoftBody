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
        internal static int SkinDetail = 1; // breast skin subdivision levels for newly enabled characters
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
        readonly C2FastSoftFactory inner; readonly string bankPath;
        internal C2FastSoftRefinedFactory(string preparedBankPath) { bankPath = preparedBankPath; inner = new C2FastSoftFactory(preparedBankPath); }
        public IC2DeformationBackend Create(C2DeformationDefinition definition) { return inner.Create(definition); }

        static readonly object cacheGate = new object();
        static readonly System.Collections.Generic.Dictionary<string, C2RefinedRenderLayout> layouts = new System.Collections.Generic.Dictionary<string, C2RefinedRenderLayout>();
        static C2PreparedNativeBank bankCache; static string bankCachePath;

        public C2RefinedRenderLayout PrepareRenderLayout(C2DeformationDefinition source)
        {
            int levels = C2FastSoftFactory.SkinDetail;
            if (source == null || !source.Body || levels <= 0) return null;
            try
            {
                string identity = C2RefinementValidation.SourceIdentity(source), key = identity + "/" + levels;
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
        internal static float BulkFreedom = .95f;
        // Simulate only on contact: deformation-only dynamics, and the host sleeps while resting.
        internal static bool ContactOnly = true;
        internal static bool BreastCollision = true; // left and right breast meet instead of overlapping where something presses them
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
        readonly C2FastSoftParams parameters = new C2FastSoftParams();
        readonly C2FastColliders colliders = new C2FastColliders();
        float[] refs;
        readonly float[][] outputs = new float[3][];
        int outputIndex;
        double lastTime = double.NaN;
        long lastMutation = -1; int weightAge;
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
                refs = new float[bank.NodeCount * 3];
                int[] domain = bank.SimulatedSourceVertexIds();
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

        C2DeformationOutput Process(C2DeformationInput input, bool reset, bool paused, bool diag)
        {
            string setupFailure; lock (gate) setupFailure = failure;
            if (solver == null)
                return new C2DeformationOutput(input.Instance, input.Generation, input.Sequence, C2DeformationCoordinates.SubmittedWorldPositions,
                    null, false, setupFailure.Length != 0 ? "fast solver unavailable: " + setupFailure : "fast solver loading", 0);
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                if (reset) { solver.Reset(); lastTime = double.NaN; }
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
                double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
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
                    frame.ReferenceNodes = nodeRefs;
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

        static C2DeformationOutput Fail(C2DeformationInput input, string reason)
        {
            return new C2DeformationOutput(input.Instance, input.Generation, input.Sequence, C2DeformationCoordinates.SubmittedWorldPositions,
                null, false, reason, 0);
        }

        void ReadParameters()
        {
            C2FastSoftParams p = parameters;
            p.GoalFrequency = C2MaterialProfile.WiggleFrequency;
            p.GoalDampingRatio = C2MaterialProfile.WiggleDamping;
            p.Support = C2MaterialProfile.SupportStrength;
            p.CoreSupport = C2MaterialProfile.CoreSupport;
            p.Elasticity = C2MaterialProfile.Elasticity;
            p.DampingRate = C2MaterialProfile.DampingRate;
            p.GravityScale = C2MaterialProfile.GravityScale;
            p.MaxDeviation = Math.Max(.03f, 2f * C2MaterialProfile.DeformationLimit);
            p.DeformationOnly = ContactOnly; p.Separation = BreastCollision && C2MaterialProfile.SeparationEnabled;
            p.SeparationGap = C2MaterialProfile.SeparationGap; p.SeparationStrength = C2MaterialProfile.SeparationStrength;
            p.BulkFreedom = BulkFreedom; p.SubstepHz = SubstepHz; p.Friction = Friction; p.SkinMargin = SkinMargin; p.VolumeStiffness = VolumeStiffness;
            long mutation = C2MaterialProfile.Mutation;
            if (mutation != lastMutation || ++weightAge > 30)
            {
                lastMutation = mutation; weightAge = 0;
                p.ElasticityWeights = C2MaterialProfile.CopyWeightsInto(true, p.ElasticityWeights, bank.NodeCount);
                p.DampingWeights = C2MaterialProfile.CopyWeightsInto(false, p.DampingWeights, bank.NodeCount);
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
                // Characters come as capsules, except a face (lips, open mouth, teeth, tongue).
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
        internal static bool SmoothDents = true;
        C2RefinedRenderLayout layout; int renderRows;
        int[] addedIds, addedNodes, rowNodes;
        int[] movableRows;      // render rows the solve can change: breast skin and the added detail rows
        C2SkinSmooth smoother;
        float[] sourceScratch;

        void PrepareRenderRows(int[] ids, int[] nodes)
        {
            layout = definition.RenderLayout as C2RefinedRenderLayout;
            int sourceRows = definition.BindVertices.Length / 3;
            renderRows = layout != null ? layout.RenderCount : sourceRows;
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
            {
                bool[] movable = new bool[renderRows];
                for (int q = 0; q < ids.Length; ++q) if (ids[q] >= 0 && ids[q] < renderRows) movable[ids[q]] = true;
                for (int r = sourceRows; r < renderRows; ++r) movable[r] = true;
                var list = new System.Collections.Generic.List<int>();
                for (int r = 0; r < renderRows; ++r) if (movable[r]) list.Add(r);
                movableRows = list.ToArray();
            }
            bool[] skin = new bool[renderRows]; for (int i = 0; i < renderRows; ++i) skin[i] = rowNodes[i] >= 0;
            float[] bind = definition.BindVertices;
            if (layout != null) { bind = new float[renderRows * 3]; layout.Interpolate(definition.BindVertices, 3, bind); }
            smoother = new C2SkinSmooth(renderRows, layout != null ? layout.RefinedTriangles : definition.Triangles, skin, bind);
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
            if (SmoothDents && smoother != null && (colliders.CapsuleCount > 0 || colliders.SdfCount > 0))
                smoother.Apply(output, renderNative, rowNodes, delegate(float[] o, int[] pi, int[] pn, int pc)
                {
                    if (colliders.SdfCount > 0) ProjectSkin(o, pi, pn, pc);
                    if (colliders.CapsuleCount > 0 && C2FastSoftSolver.CapsuleOneSided) solver.ProjectSkinOnCapsules(o, pi, pn, colliders, Math.Max(0f, SkinMargin) * .5f, pc);
                });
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
