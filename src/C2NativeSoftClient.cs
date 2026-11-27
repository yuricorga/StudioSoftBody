using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace StudioSoftBody.Research
{
    public enum NativeSoftClientStatus { Starting, Ready, Stopping, Stopped, Failed }

    // Numeric transport only: no Unity references and no caller-thread pipe I/O.
    public sealed class C2NativeSoftClient : IDisposable
    {
        public const uint Magic = 0x43325342, ProtocolVersion = 1, BatchProtocolVersion = 2, DeformingProtocolVersion = 3, PersistentProtocolVersion = 4;
        public const int MaxNodes = 20000, MaxBodies = 256, MaxBatchSteps = 8, MaxDeformingMeshFloats = 262144 * 3;
        const int DiagnosticCapacity = 4096;
        static long nextGeneration;

        public sealed class CompletedFrame
        {
            public readonly long Generation, Sequence;
            public readonly float EngineMilliseconds;
            public readonly double RoundTripMilliseconds;
            // Zero for v2 initialization; otherwise the number of fixed 1/60 s steps.
            public readonly int StepCount;
            public readonly bool Reconfigured;
            public readonly string ReconfigureFailure;
            // The consumer owns this array after TryConsume returns it.
            public readonly float[] Positions;
            internal CompletedFrame(long generation, long sequence, float milliseconds, float[] positions, double roundTrip, int stepCount, bool reconfigured, string reconfigureFailure)
            { Generation = generation; Sequence = sequence; EngineMilliseconds = milliseconds; Positions = positions; RoundTripMilliseconds = roundTrip; StepCount = stepCount; Reconfigured = reconfigured; ReconfigureFailure = reconfigureFailure; }
        }

        sealed class PendingFrame
        {
            internal long Sequence;
            internal float[][] Native, Bodies, Meshes;
            internal bool Initialize;
            internal byte[] Definition;
            internal bool Reconfigure { get { return Definition != null; } }
            internal int StepCount { get { return Initialize || Reconfigure ? 0 : Native.Length; } }
        }

        readonly object gate = new object();
        readonly AutoResetEvent wake = new AutoResetEvent(false);
        readonly string python, worker, definition;
        readonly int operationTimeoutMs, shutdownTimeoutMs, wireProtocolVersion, expectedMeshFloatCount;
        readonly Thread transportThread;
        readonly StringBuilder diagnostics = new StringBuilder(DiagnosticCapacity);
        readonly long generation;
        NativeSoftClientStatus status = NativeSoftClientStatus.Starting;
        string failure = "", operation = "starting", transportPhase = "starting";
        int nodes, bodies, meshFloats;
        long lastSubmitted = -1, lastCompleted = -1, deadline;
        long submittedCount, completedCount, replacedPendingCount, replacedCompletedCount;
        bool stopRequested, terminated, inFlight, initialized;
        PendingFrame pending;
        CompletedFrame completed;
        Process ownedProcess;
        Timer watchdog;

        public C2NativeSoftClient(string pythonPath, string workerPath, string definitionPath)
            : this(pythonPath, workerPath, definitionPath, 120000, 3000, 1) { }

        public C2NativeSoftClient(string pythonPath, string workerPath, string definitionPath, int protocolVersion)
            : this(pythonPath, workerPath, definitionPath, 120000, 3000, protocolVersion) { }

        public C2NativeSoftClient(string pythonPath, string workerPath, string definitionPath,
            int operationTimeoutMilliseconds, int shutdownTimeoutMilliseconds)
            : this(pythonPath, workerPath, definitionPath, operationTimeoutMilliseconds, shutdownTimeoutMilliseconds, 1) { }

        public C2NativeSoftClient(string pythonPath, string workerPath, string definitionPath,
            int operationTimeoutMilliseconds, int shutdownTimeoutMilliseconds, int protocolVersion)
            : this(pythonPath, workerPath, definitionPath, operationTimeoutMilliseconds, shutdownTimeoutMilliseconds, protocolVersion, 0) { }

        public C2NativeSoftClient(string pythonPath, string workerPath, string definitionPath,
            int operationTimeoutMilliseconds, int shutdownTimeoutMilliseconds, int protocolVersion, int deformingMeshFloatCount)
        {
            if (!BitConverter.IsLittleEndian) throw new PlatformNotSupportedException("The native wire format is little-endian.");
            if (protocolVersion != 1 && protocolVersion != 2 && protocolVersion != 3 && protocolVersion != 4) throw new ArgumentOutOfRangeException("protocolVersion");
            if (deformingMeshFloatCount < 0 || deformingMeshFloatCount > MaxDeformingMeshFloats || deformingMeshFloatCount % 3 != 0 ||
                (protocolVersion < 3 && deformingMeshFloatCount != 0)) throw new ArgumentOutOfRangeException("deformingMeshFloatCount");
            wireProtocolVersion = protocolVersion;
            expectedMeshFloatCount = deformingMeshFloatCount;
            python = ExistingAbsoluteFile(pythonPath, "pythonPath");
            worker = ExistingAbsoluteFile(workerPath, "workerPath");
            definition = ExistingAbsoluteFile(definitionPath, "definitionPath");
            if (operationTimeoutMilliseconds != 0 && (operationTimeoutMilliseconds < 100 || operationTimeoutMilliseconds > 600000))
                throw new ArgumentOutOfRangeException("operationTimeoutMilliseconds");
            if (shutdownTimeoutMilliseconds < 100 || shutdownTimeoutMilliseconds > 30000)
                throw new ArgumentOutOfRangeException("shutdownTimeoutMilliseconds");
            operationTimeoutMs = operationTimeoutMilliseconds; shutdownTimeoutMs = shutdownTimeoutMilliseconds;
            generation = Interlocked.Increment(ref nextGeneration);
            transportThread = new Thread(TransportMain); transportThread.IsBackground = true;
            transportThread.Name = "C2 native soft transport " + generation;
            transportThread.Start();
        }

        public long Generation { get { return generation; } }
        public int WireProtocolVersion { get { return wireProtocolVersion; } }
        public NativeSoftClientStatus Status { get { lock (gate) return status; } }
        public int NodeCount { get { lock (gate) return nodes; } }
        public int BodyCount { get { lock (gate) return bodies; } }
        public int DeformingMeshFloatCount { get { lock (gate) return meshFloats; } }
        public string FailureReason { get { lock (gate) return failure; } }
        public string Diagnostics { get { lock (gate) return diagnostics.ToString(); } }
        public string TransportPhase { get { lock (gate) return transportPhase; } }
        public bool IsTerminated { get { lock (gate) return terminated; } }
        public long LastCompletedSequence { get { lock (gate) return lastCompleted; } }
        public long SubmittedCount { get { lock (gate) return submittedCount; } }
        public long CompletedCount { get { lock (gate) return completedCount; } }
        public long ReplacedPendingCount { get { lock (gate) return replacedPendingCount; } }
        public long ReplacedCompletedCount { get { lock (gate) return replacedCompletedCount; } }

        public bool Submit(long sequence, float[] nativeReferences, float[] targetTransforms)
        { string ignored; return Submit(sequence, nativeReferences, targetTransforms, out ignored); }

        public bool Submit(long sequence, float[] nativeReferences, float[] targetTransforms, out string rejection)
        { return Submit(sequence, nativeReferences, targetTransforms, null, out rejection); }

        public bool Submit(long sequence, float[] nativeReferences, float[] targetTransforms, float[] deformingVertices, out string rejection)
        { return SubmitFrames(sequence, new float[][] { nativeReferences }, new float[][] { targetTransforms },
            deformingVertices == null ? null : new float[][] { deformingVertices }, false, out rejection); }

        // v2 starts at the caller's source-time anchor without advancing physics.
        public bool Initialize(long sequence, float[] nativeReferences, float[] targetTransforms, out string rejection)
        { return Initialize(sequence, nativeReferences, targetTransforms, null, out rejection); }

        public bool Initialize(long sequence, float[] nativeReferences, float[] targetTransforms, float[] deformingVertices, out string rejection)
        {
            if (wireProtocolVersion < 2) { rejection = "Initialization requires protocol 2 or later."; return false; }
            return SubmitFrames(sequence, new float[][] { nativeReferences }, new float[][] { targetTransforms },
                deformingVertices == null ? null : new float[][] { deformingVertices }, true, out rejection);
        }

        // Each pair is one source-grid sample advancing exactly 1/60 s. The
        // bounded copy is the only caller work; all pipe I/O stays off-thread.
        public bool SubmitBatch(long sequence, float[][] nodeReferences, float[][] bodyTargets, out string rejection)
        { return SubmitBatch(sequence, nodeReferences, bodyTargets, null, out rejection); }

        public bool SubmitBatch(long sequence, float[][] nodeReferences, float[][] bodyTargets, float[][] deformingVertices, out string rejection)
        {
            if (wireProtocolVersion < 2) { rejection = "Batch submission requires protocol 2 or later."; return false; }
            return SubmitFrames(sequence, nodeReferences, bodyTargets, deformingVertices, false, out rejection);
        }

        // Collider-only transaction. Numeric copies remain bounded and the
        // transport retains its child, request order and initialized tissue.
        public bool Reconfigure(long sequence, string immutableDefinition, float[] baselineBodies, float[] baselineMeshes, out string rejection)
        {
            if (wireProtocolVersion < 4) { rejection = "Reconfigure requires protocol 4."; return false; }
            lock (gate) if (!CanSubmit(sequence, false, out rejection)) return false;
            if (String.IsNullOrEmpty(immutableDefinition) || immutableDefinition.Length > 32 * 1024 * 1024 ||
                baselineBodies == null || baselineBodies.Length % 7 != 0 || baselineBodies.Length > MaxBodies * 7 ||
                baselineMeshes == null || baselineMeshes.Length % 3 != 0 || baselineMeshes.Length > MaxDeformingMeshFloats)
            { rejection = "Reconfigure definition/frame exceeds bounded protocol."; return false; }
            byte[] encoded = new UTF8Encoding(false, true).GetBytes(immutableDefinition);
            float[] bodyCopy = (float[])baselineBodies.Clone(), meshCopy = (float[])baselineMeshes.Clone();
            if (encoded.Length > 32 * 1024 * 1024 || !AllFinite(bodyCopy) || !AllFinite(meshCopy))
            { rejection = "Reconfigure definition/frame is oversized or nonfinite."; return false; }
            lock (gate)
            {
                if (!CanSubmit(sequence, false, out rejection)) return false;
                pending = new PendingFrame { Sequence = sequence, Definition = encoded,
                    Bodies = new float[][] { bodyCopy }, Meshes = new float[][] { meshCopy } };
                lastSubmitted = sequence; submittedCount++;
            }
            rejection = null; Signal(); return true;
        }

        bool SubmitFrames(long sequence, float[][] nodeReferences, float[][] bodyTargets, float[][] deformingVertices, bool initialize, out string rejection)
        {
            int expectedNodes, expectedBodies, expectedMeshes;
            lock (gate)
            {
                if (!CanSubmit(sequence, initialize, out rejection)) return false;
                expectedNodes = nodes; expectedBodies = bodies; expectedMeshes = meshFloats;
            }
            // Validate and copy outside the lock. The caller may reuse its arrays after return.
            if (nodeReferences == null || bodyTargets == null || nodeReferences.Length != bodyTargets.Length ||
                nodeReferences.Length < 1 || nodeReferences.Length > (initialize || wireProtocolVersion == 1 ? 1 : MaxBatchSteps))
            { rejection = "Batch must contain matching node/body arrays for 1.." + (initialize || wireProtocolVersion == 1 ? 1 : MaxBatchSteps) + " steps."; return false; }
            int count = nodeReferences.Length;
            if ((deformingVertices != null && deformingVertices.Length != count) || (expectedMeshes != 0 && deformingVertices == null))
            { rejection = "Deforming mesh frames do not match the batch/handshake."; return false; }
            float[][] nativeCopy = new float[count][], bodyCopy = new float[count][], meshCopy = new float[count][];
            for (int step = 0; step < count; step++)
            {
                float[] native = nodeReferences[step], targets = bodyTargets[step];
                if (native == null || native.Length != expectedNodes * 3 || targets == null || targets.Length != expectedBodies * 7)
                { rejection = "Frame array counts do not match the handshake."; return false; }
                nativeCopy[step] = (float[])native.Clone(); bodyCopy[step] = (float[])targets.Clone();
                float[] mesh = deformingVertices == null ? new float[0] : deformingVertices[step];
                if (mesh == null || mesh.Length != expectedMeshes)
                { rejection = "Deforming mesh array count does not match the handshake."; return false; }
                meshCopy[step] = (float[])mesh.Clone();
                if (!AllFinite(nativeCopy[step]) || !AllFinite(bodyCopy[step]) || !AllFinite(meshCopy[step]))
                { rejection = "Frame contains a nonfinite value."; return false; }
            }
            lock (gate)
            {
                if (!CanSubmit(sequence, initialize, out rejection)) return false;
                if (pending != null) replacedPendingCount++;
                pending = new PendingFrame { Sequence = sequence, Native = nativeCopy, Bodies = bodyCopy, Meshes = meshCopy, Initialize = initialize };
                lastSubmitted = sequence; submittedCount++;
            }
            rejection = null; Signal(); return true;
        }

        // Called only under gate. v1 retains its latest-frame mailbox; v2 cannot
        // replace fixed simulation ticks, so a busy submission is rejected.
        bool CanSubmit(long sequence, bool initialize, out string rejection)
        {
            if (status != NativeSoftClientStatus.Ready || stopRequested)
            { rejection = "Client is " + status + "."; return false; }
            if (sequence < 0 || sequence <= lastSubmitted)
            { rejection = "Sequence must increase monotonically and be nonnegative."; return false; }
            if (wireProtocolVersion >= 2)
            {
                if (initialize ? lastSubmitted >= 0 : !initialized)
                { rejection = initialize ? "Initialization must be the first request." : "Batch protocol must be initialized before stepping."; return false; }
                if (pending != null || inFlight || completed != null)
                { rejection = "Batch protocol has an outstanding request or unconsumed result."; return false; }
            }
            rejection = null; return true;
        }

        public bool TryConsume(out CompletedFrame result)
        {
            lock (gate)
            {
                result = completed;
                if (result == null) return false;
                completed = null; return true;
            }
        }

        // Nonblocking. The transport sends Stop after an in-flight response, then
        // waits a bounded interval; the watchdog kills only this client's child.
        public void Dispose()
        {
            lock (gate)
            {
                stopRequested = true; pending = null; completed = null;
                if (status != NativeSoftClientStatus.Failed && status != NativeSoftClientStatus.Stopped)
                    status = NativeSoftClientStatus.Stopping;
                if (deadline != 0 || inFlight || status == NativeSoftClientStatus.Stopping)
                {
                    long disposalDeadline = Stopwatch.GetTimestamp() + (long)(shutdownTimeoutMs * (double)Stopwatch.Frequency / 1000.0);
                    if (deadline == 0 || deadline > disposalDeadline)
                    { deadline = disposalDeadline; operation = "disposal while awaiting " + operation; }
                }
            }
            Signal();
        }

        void TransportMain()
        {
            Process child = null; BinaryReader input = null; BinaryWriter output = null; Thread stderrThread = null;
            try
            {
                lock (gate) if (stopRequested) return;
                watchdog = new Timer(CheckTimeout, null, 50, 50);
                BeginOperation("process launch", operationTimeoutMs);
                child = new Process();
                child.StartInfo = new ProcessStartInfo(python, "-B -u " + QuoteArgument(worker) + " --definition " + QuoteArgument(definition) +
                    (wireProtocolVersion >= 2 ? " --protocol " + wireProtocolVersion : ""));
                child.StartInfo.UseShellExecute = false; child.StartInfo.CreateNoWindow = true;
                child.StartInfo.WindowStyle = ProcessWindowStyle.Hidden;
                child.StartInfo.RedirectStandardInput = child.StartInfo.RedirectStandardOutput = child.StartInfo.RedirectStandardError = true;
                child.StartInfo.WorkingDirectory = Path.GetDirectoryName(worker);
                child.StartInfo.EnvironmentVariables["STUDIOSOFTBODY_NATIVE_TRACE"] = C2NativeRuntime.TraceRequests ? "1" : "0";
                if (!child.Start()) throw new IOException("The native worker did not start.");
                lock (gate) ownedProcess = child;
                Process stderrChild = child;
                stderrThread = new Thread(delegate() { PumpStderr(stderrChild); });
                stderrThread.IsBackground = true; stderrThread.Name = "C2 native soft stderr " + generation; stderrThread.Start();
                lock (gate) if (stopRequested) return;
                // Use the raw redirected pipes so each complete request is
                // handed directly to the transport before awaiting a response.
                input = new BinaryReader(child.StandardOutput.BaseStream);
                output = new BinaryWriter(child.StandardInput.BaseStream);
                BeginOperation("handshake", operationTimeoutMs);
                uint magic = ReadUInt32(input), version = ReadUInt32(input), nodeCount = ReadUInt32(input), bodyCount = ReadUInt32(input);
                if (magic != Magic || version != (uint)wireProtocolVersion)
                    throw new IOException("Native worker handshake magic/version mismatch.");
                uint meshFloatCount = wireProtocolVersion >= 3 ? ReadUInt32(input) : 0;
                if (nodeCount < 1 || nodeCount > MaxNodes || bodyCount > MaxBodies)
                    throw new IOException("Native worker handshake counts exceed the bounded protocol.");
                if (meshFloatCount > MaxDeformingMeshFloats || meshFloatCount % 3 != 0 || meshFloatCount != expectedMeshFloatCount)
                    throw new IOException("Native worker deforming mesh handshake differs from the immutable definition.");
                EndOperation();
                lock (gate)
                {
                    nodes = (int)nodeCount; bodies = (int)bodyCount; meshFloats = (int)meshFloatCount;
                    if (stopRequested) return;
                    status = NativeSoftClientStatus.Ready;
                }
                while (true)
                {
                    PendingFrame frame;
                    lock (gate)
                    {
                        if (stopRequested) break;
                        frame = pending; pending = null;
                        if (frame != null) inFlight = true;
                    }
                    if (frame == null)
                    {
                        if (child.HasExited) throw new EndOfStreamException("Native worker exited while idle (" + child.ExitCode + ").");
                        wake.WaitOne(100, false); continue;
                    }
                    BeginOperation("step " + frame.Sequence, operationTimeoutMs);
                    Stopwatch roundTrip = Stopwatch.StartNew();
                    SetTransportPhase("serialize_start", frame.Sequence, 0);
                    byte[] request = SerializeRequest(frame);
                    SetTransportPhase("write_start", frame.Sequence, request.Length);
                    output.Write(request);
                    SetTransportPhase("write_done", frame.Sequence, request.Length);
                    SetTransportPhase("flush_start", frame.Sequence, request.Length);
                    output.Flush();
                    SetTransportPhase("flush_done", frame.Sequence, request.Length);
                    SetTransportPhase("response_read_start", frame.Sequence, 16 + nodes * 12);
                    uint opcode = ReadUInt32(input); long sequence = ReadInt64(input); float milliseconds = ReadSingle(input);
                    if ((frame.Reconfigure ? opcode != 102u && opcode != 103u : opcode != 101u) || sequence != frame.Sequence)
                        throw new IOException("Response opcode/sequence mismatch.");
                    if (!Finite(milliseconds) || milliseconds < 0f)
                        throw new IOException("Response engine time is not finite and nonnegative.");
                    int newBodies = bodies, newMeshes = meshFloats; string reconfigureFailure = null;
                    if (frame.Reconfigure)
                    {
                        uint newNodes = ReadUInt32(input), responseBodies = ReadUInt32(input), responseMeshes = ReadUInt32(input);
                        if (newNodes != nodes || responseBodies != (opcode == 102u ? frame.Bodies[0].Length / 7 : bodies) ||
                            responseMeshes != (opcode == 102u ? frame.Meshes[0].Length : meshFloats))
                            throw new IOException("Reconfigure response counts differ from immutable request.");
                        newBodies = (int)responseBodies; newMeshes = (int)responseMeshes;
                        if (opcode == 103u)
                        {
                            uint length = ReadUInt32(input);
                            if (length < 1 || length > 1024) throw new IOException("Reconfigure rejection exceeds bounded protocol.");
                            byte[] reason = new byte[(int)length]; ReadExact(input, reason, reason.Length);
                            reconfigureFailure = new UTF8Encoding(false, true).GetString(reason);
                        }
                    }
                    float[] positions = ReadSingles(input, nodes * 3);
                    roundTrip.Stop();
                    if (!AllFinite(positions)) throw new IOException("Response contains nonfinite particle positions.");
                    SetTransportPhase("response_read_done", frame.Sequence, 16 + nodes * 12);
                    EndOperation();
                    lock (gate)
                    {
                        if (stopRequested) break;
                        if (sequence <= lastCompleted) throw new IOException("Response sequence regressed.");
                        if (completed != null) replacedCompletedCount++;
                        bodies = newBodies; meshFloats = newMeshes;
                        completed = new CompletedFrame(generation, sequence, milliseconds, positions, roundTrip.Elapsed.TotalMilliseconds, frame.StepCount, frame.Reconfigure && opcode == 102u, reconfigureFailure);
                        inFlight = false;
                        if (frame.Initialize) initialized = true;
                        lastCompleted = sequence; completedCount++;
                    }
                }
            }
            catch (Exception error) { Fail(error.GetType().Name + ": " + error.Message); }
            finally
            {
                if (child != null)
                {
                    bool failed; lock (gate) failed = status == NativeSoftClientStatus.Failed;
                    if (!failed && output != null)
                    {
                        try
                        {
                            BeginOperation("worker shutdown", shutdownTimeoutMs);
                            output.Write((uint)2); output.Flush();
                            if (!child.WaitForExit(shutdownTimeoutMs))
                            { Fail("Native worker shutdown timed out."); KillOwned(child); }
                        }
                        catch (Exception error) { Fail("Worker shutdown failed: " + error.Message); KillOwned(child); }
                    }
                    else KillOwned(child);
                    try { if (!child.HasExited) { KillOwned(child); child.WaitForExit(shutdownTimeoutMs); } } catch (Exception) { }
                }
                EndOperation();
                if (watchdog != null) watchdog.Dispose();
                // Closing readers/writers, joining stderr and disposing the child
                // all happen on this background transport, never in Submit/Dispose.
                try { if (output != null) output.Close(); } catch (Exception) { }
                try { if (input != null) input.Close(); } catch (Exception) { }
                if (stderrThread != null) stderrThread.Join(500);
                lock (gate)
                {
                    ownedProcess = null; pending = null;
                    if (status != NativeSoftClientStatus.Failed) status = NativeSoftClientStatus.Stopped;
                }
                try { if (child != null) child.Close(); } catch (Exception) { }
                wake.Close();
                lock (gate) terminated = true;
            }
        }

        void PumpStderr(Process child)
        {
            try
            {
                char[] buffer = new char[512]; int count;
                while ((count = child.StandardError.Read(buffer, 0, buffer.Length)) > 0)
                    lock (gate)
                    {
                        int excess = diagnostics.Length + count - DiagnosticCapacity;
                        if (excess > 0) diagnostics.Remove(0, Math.Min(excess, diagnostics.Length));
                        diagnostics.Append(buffer, 0, count);
                    }
            }
            catch (Exception) { /* Child teardown closes this stream. */ }
        }

        void BeginOperation(string name, int timeout)
        { lock (gate) { operation = name;
            int bounded=stopRequested?shutdownTimeoutMs:timeout;
            deadline=bounded==0?0:Stopwatch.GetTimestamp()+(long)(bounded*(double)Stopwatch.Frequency/1000.0); } }
        void EndOperation() { lock (gate) deadline = 0; }
        void SetTransportPhase(string phase, long sequence, int bytes)
        {
            lock (gate)
            {
                transportPhase = phase + " sequence=" + sequence + " bytes=" + bytes;
                string message = "[client_transport] " + transportPhase + "\n";
                int excess = diagnostics.Length + message.Length - DiagnosticCapacity;
                if (excess > 0) diagnostics.Remove(0, Math.Min(excess, diagnostics.Length));
                diagnostics.Append(message);
            }
        }
        void CheckTimeout(object ignored)
        {
            Process child = null;
            lock (gate)
            {
                if (deadline == 0 || Stopwatch.GetTimestamp() < deadline || status == NativeSoftClientStatus.Failed || status == NativeSoftClientStatus.Stopped) return;
                failure = "Native worker timed out during " + operation + " (" + transportPhase + ").";
                status = NativeSoftClientStatus.Failed; stopRequested = true;
                pending = null; completed = null; deadline = 0; child = ownedProcess;
            }
            KillOwned(child); Signal();
        }
        void Fail(string message)
        {
            lock (gate)
            {
                if (status != NativeSoftClientStatus.Failed)
                { failure = message.Length > 1024 ? message.Substring(0, 1024) : message; status = NativeSoftClientStatus.Failed; }
                stopRequested = true; pending = null; completed = null;
            }
            Signal();
        }
        void Signal() { try { wake.Set(); } catch (ObjectDisposedException) { } }
        static void KillOwned(Process child)
        { try { if (child != null && !child.HasExited) child.Kill(); } catch (Exception) { } }
        static bool Finite(float value) { return !float.IsNaN(value) && !float.IsInfinity(value); }
        static bool AllFinite(float[] values)
        { for (int i = 0; i < values.Length; i++) if (!Finite(values[i])) return false; return true; }
        static string ExistingAbsoluteFile(string path, string parameter)
        {
            if (String.IsNullOrEmpty(path) || !Path.IsPathRooted(path)) throw new ArgumentException("An absolute existing file path is required.", parameter);
            string full = Path.GetFullPath(path);
            if (!File.Exists(full)) throw new FileNotFoundException(parameter + " does not exist.", full);
            return full;
        }
        static string QuoteArgument(string value)
        {
            StringBuilder text = new StringBuilder("\""); int slashes = 0;
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (c == '\\') { slashes++; continue; }
                if (c == '"') { text.Append('\\', slashes * 2 + 1); text.Append(c); }
                else { text.Append('\\', slashes); text.Append(c); }
                slashes = 0;
            }
            text.Append('\\', slashes * 2); text.Append('"'); return text.ToString();
        }
        static void ReadExact(BinaryReader reader, byte[] data, int count)
        {
            int offset = 0;
            while (offset < count)
            {
                int read = reader.Read(data, offset, count - offset);
                if (read == 0) throw new EndOfStreamException("Native worker closed a partial response.");
                offset += read;
            }
        }
        static uint ReadUInt32(BinaryReader reader) { byte[] bytes = new byte[4]; ReadExact(reader, bytes, 4); return BitConverter.ToUInt32(bytes, 0); }
        static long ReadInt64(BinaryReader reader) { byte[] bytes = new byte[8]; ReadExact(reader, bytes, 8); return BitConverter.ToInt64(bytes, 0); }
        static float ReadSingle(BinaryReader reader) { byte[] bytes = new byte[4]; ReadExact(reader, bytes, 4); return BitConverter.ToSingle(bytes, 0); }
        static float[] ReadSingles(BinaryReader reader, int count)
        { byte[] bytes = new byte[count * 4]; ReadExact(reader, bytes, bytes.Length); float[] values = new float[count]; Buffer.BlockCopy(bytes, 0, values, 0, bytes.Length); return values; }
        byte[] SerializeRequest(PendingFrame frame)
        {
            if (frame.Reconfigure)
            {
                int length = checked(24 + frame.Definition.Length + (frame.Bodies[0].Length + frame.Meshes[0].Length) * 4);
                byte[] transaction = new byte[length]; int cursor = 0;
                CopyRequestBytes(BitConverter.GetBytes((uint)5), transaction, ref cursor);
                CopyRequestBytes(BitConverter.GetBytes(frame.Sequence), transaction, ref cursor);
                CopyRequestBytes(BitConverter.GetBytes((uint)frame.Definition.Length), transaction, ref cursor);
                CopyRequestBytes(BitConverter.GetBytes((uint)(frame.Bodies[0].Length / 7)), transaction, ref cursor);
                CopyRequestBytes(BitConverter.GetBytes((uint)frame.Meshes[0].Length), transaction, ref cursor);
                CopyRequestBytes(frame.Definition, transaction, ref cursor);
                CopyRequestSingles(frame.Bodies[0], transaction, ref cursor); CopyRequestSingles(frame.Meshes[0], transaction, ref cursor);
                if (cursor != length) throw new IOException("Reconfigure serialization length mismatch.");
                return transaction;
            }
            int size = wireProtocolVersion >= 2 && !frame.Initialize ? 16 : 12;
            checked
            {
                for (int step = 0; step < frame.Native.Length; step++)
                    size += (frame.Native[step].Length + frame.Bodies[step].Length + frame.Meshes[step].Length) * 4;
            }
            if (size > 16 + MaxBatchSteps * (MaxNodes * 12 + MaxBodies * 28 + MaxDeformingMeshFloats * 4))
                throw new IOException("Native request exceeds the bounded protocol.");
            byte[] request = new byte[size]; int offset = 0;
            CopyRequestBytes(BitConverter.GetBytes((uint)(wireProtocolVersion == 1 ? 1 : frame.Initialize ? 4 : 3)), request, ref offset);
            CopyRequestBytes(BitConverter.GetBytes(frame.Sequence), request, ref offset);
            if (wireProtocolVersion >= 2 && !frame.Initialize)
                CopyRequestBytes(BitConverter.GetBytes((uint)frame.StepCount), request, ref offset);
            for (int step = 0; step < frame.Native.Length; step++)
            {
                CopyRequestSingles(frame.Native[step], request, ref offset);
                CopyRequestSingles(frame.Bodies[step], request, ref offset);
                if (wireProtocolVersion >= 3) CopyRequestSingles(frame.Meshes[step], request, ref offset);
            }
            if (offset != size) throw new IOException("Native request serialization length mismatch.");
            return request;
        }
        static void CopyRequestBytes(byte[] values, byte[] request, ref int offset)
        { Buffer.BlockCopy(values, 0, request, offset, values.Length); offset += values.Length; }
        static void CopyRequestSingles(float[] values, byte[] request, ref int offset)
        { int count = values.Length * 4; Buffer.BlockCopy(values, 0, request, offset, count); offset += count; }
    }
}
