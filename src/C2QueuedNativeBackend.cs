using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using StudioSoftBody.Research;

namespace StudioSoftBody
{
    // Research opt-in only. Creating this factory does not read files or launch a child.
    // The existing Unity host does not register it or supply collision snapshots yet.
    internal sealed class C2QueuedNativeFactory : IC2DeformationFactory
    {
        readonly string python, worker, bank, spool;
        readonly bool experimental;
        internal C2QueuedNativeFactory(string pythonPath,string workerPath,string preparedBankPath,
            string ownedSpoolDirectory,bool allowExperimentalBank)
        { python=pythonPath;worker=workerPath;bank=preparedBankPath;spool=ownedSpoolDirectory;experimental=allowExperimentalBank; }
        public IC2DeformationBackend Create(C2DeformationDefinition definition)
        {
            if(!definition.Body)throw new ArgumentException("This experimental bank supports the exact body mesh only; garments remain native");
            if(definition.RenderLayout!=null)throw new ArgumentException("C2NBK001 cannot accept a refined output domain");
            return new C2QueuedNativeBackend(definition,python,worker,bank,spool,experimental);
        }
    }

    internal sealed class C2QueuedNativeBackend : IC2DeformationBackend, IC2DeformationDiagnostics, IC2SimulatedSourceDomain
    {
        const double FixedStep=1.0/60.0, TimeEpsilon=1e-8;
        const int MaxInputSteps=2;
        const int MaxSourceVertices=196608, MaxMeshVertices=200000;
        const string Coverage="native cloth / pressure / compliant internal support core; experimental two-breast bank; other source vertices native; " +
            "live material profile and exterior-only admitted contacts; scene coverage unknown";
        readonly object gate=new object();
        readonly AutoResetEvent wake=new AutoResetEvent(false);
        readonly C2DeformationDefinition definition;
        readonly string python,worker,bankPath,spool;
        readonly bool allowExperimental;
        readonly C2JointLayout jointLayout;
        readonly Thread thread;
        int[] simulatedSourceVertexIds;
        string setupFailure="";
        C2DeformationInput pending;
        C2DeformationOutput completed;
        long epoch=1,lastSubmitted=-1,pendingEpoch;
        bool disposed;
        // Shared diagnostic options and immutable snapshots are guarded by gate.
        bool diagnosticEnabled,diagnosticPaused,diagnosticOptionsSeen;
        int diagnosticStepRequest;
        long diagnosticStepTickets;
        long clockModeRevision,seenClockModeRevision;
        double diagnosticSourceOrigin=Double.NaN;
        C2DeformationInput latestDiagnosticInput;
        C2DeformationDebugFrame debugFrame;
        float[] debugAnchorReferences,debugAnchorPositions;
        string debugAnchorStatus;

        // Fields below belong only to Run's background thread.
        C2PreparedNativeBank bank;
        string preparedBankHash,originalSourceGeometryHash;
        int originalBankNodeCount;
        C2NativeSoftClient client;
        C2DeformationInput flight;
        float[] flightReferences,flightCurrentReferences;
        int flightSteps;
        int flightRequestSteps;
        long requestSequence,flightRequestSequence;
        float[][] flightNodeSteps,flightBodySteps,flightMeshSteps;
        double flightMilliseconds;
        double flightSolverTime;
        bool flightDiagnostic;
        long flightEpoch,flightClientGeneration;
        string activeKey,stableKey,activeFile;
        C2NativeCollisionSnapshot activeSnapshot,reconfigureSnapshot;
        string reconfigureKey;
        string rejectedCollisionKey,rejectedCollisionReason;
        long rejectedRetryAt;
        float[] reconfigureBodies,reconfigureMeshes;
        bool flightReconfigure;
        int stableCount;
        double sourceOrigin=Double.NaN,lastInputTime=Double.NaN;
        double sourceFractionalSeconds,dilatedSourceSeconds;
        long simulatedTicks;
        float[] lastInputReferences,lastInputBodies,lastInputMeshes,latestReferences,latestPositions;
        double latestSimulationSeconds;
        string timingFailure,workerFailure;

        internal C2QueuedNativeBackend(C2DeformationDefinition source,string pythonPath,string workerPath,
            string preparedBankPath,string ownedSpoolDirectory,bool experimental,C2JointLayout layout=null)
        {
            if(source==null)throw new ArgumentNullException("source");
            definition=source;python=pythonPath;worker=workerPath;bankPath=preparedBankPath;
            spool=ownedSpoolDirectory;allowExperimental=experimental;jointLayout=layout;
            thread=new Thread(Run);thread.IsBackground=true;thread.Name="C2 prepared native bank";thread.Start();
        }

        public int[] GetSimulatedSourceVertices()
        {
            lock(gate)
                return disposed||simulatedSourceVertexIds==null?new int[0]:(int[])simulatedSourceVertexIds.Clone();
        }

        internal string FailureReason { get { lock(gate)return setupFailure; } }

        public void Submit(C2DeformationInput frame)
        {
            if(frame==null || frame.Instance!=definition.Instance || frame.Generation!=definition.Generation)
                throw new ArgumentException("Input does not belong to this exact source generation.");
            int count=definition.BindVertices==null ? 0 : definition.BindVertices.Length;
            if(count<3 || count>MaxSourceVertices*3 || frame.NativeWorldPositions==null || frame.NativeWorldPositions.Length!=count)
                throw new ArgumentException("Input is not a bounded complete source frame.");
            long submittedEpoch;
            lock(gate)
            {
                if(disposed)return;
                if(frame.Sequence<0 || frame.Sequence<=lastSubmitted)throw new ArgumentException("Sequence must increase.");
                submittedEpoch=epoch;
            }
            // The input contract makes sender-owned arrays immutable after
            // Submit. Retain this exact pose snapshot through worker completion
            // rather than cloning the full mesh array again at the queue edge.
            C2DeformationInput copy=CreateQueuedInput(frame);
            lock(gate)
            {
                if(disposed || submittedEpoch!=epoch)return;
                if(frame.Sequence<=lastSubmitted)throw new ArgumentException("A newer input arrived while enqueuing.");
                lastSubmitted=frame.Sequence;pending=copy;pendingEpoch=submittedEpoch; // one replaceable pending frame
                if(diagnosticEnabled)
                {
                    latestDiagnosticInput=copy;
                    if(debugFrame!=null)
                    {
                        PresentDebugLocked(copy,debugAnchorStatus,debugFrame.Simulated,debugFrame.SimulationSeconds,debugFrame.Sequence);
                    }
                }
            }
            Signal();
        }

        internal static C2DeformationInput CreateQueuedInput(C2DeformationInput frame)
        {
            if(frame==null)throw new ArgumentNullException("frame");
            return new C2DeformationInput(frame.Instance,frame.Generation,frame.Sequence,frame.Time,
                frame.Dt,frame.PoseRevision,frame.BlendRevision,frame.NativeWorldPositions,null,
                frame.Material,frame.CollisionSnapshot);
        }

        public bool TryConsume(out C2DeformationOutput frame)
        { lock(gate){frame=completed;completed=null;return frame!=null;} }
        public C2DeformationDebugFrame DebugFrame { get { lock(gate)return debugFrame; } }
        public void SetDiagnosticMode(bool enabled,bool paused,int stepRequest)
        {
            lock(gate)
            {
                if(disposed)return;
                // First observation establishes the UI ticket baseline, so a new
                // backend cannot replay steps consumed by a previous generation.
                long added=diagnosticOptionsSeen&&stepRequest>diagnosticStepRequest?(long)stepRequest-diagnosticStepRequest:0;
                if(enabled!=diagnosticEnabled || (enabled&&paused!=diagnosticPaused))
                {
                    // Inspection changes scheduling only. Retain the native
                    // worker, physical age and both state buffers.
                    ++clockModeRevision;diagnosticStepTickets=0;
                    debugFrame=null;debugAnchorReferences=debugAnchorPositions=null;debugAnchorStatus=null;
                }
                diagnosticEnabled=enabled;diagnosticPaused=paused;diagnosticStepRequest=stepRequest;diagnosticOptionsSeen=true;
                if(enabled&&paused)diagnosticStepTickets+=added;
                else diagnosticStepTickets=0;
            }
            Signal();
        }
        // Called only with gate held. Pause changes deliberately do not reset state.
        void ResetState()
        {
            ++epoch;pending=null;completed=null;lastSubmitted=-1;
            debugFrame=null;latestDiagnosticInput=null;diagnosticSourceOrigin=Double.NaN;
            debugAnchorReferences=debugAnchorPositions=null;
            debugAnchorStatus=null;
        }
        public void Reset()
        { lock(gate){if(disposed)return;ResetState();diagnosticStepTickets=0;}Signal(); }
        public void Dispose()
        { lock(gate){disposed=true;ResetState();diagnosticStepTickets=0;}Signal(); }
        void Signal(){try{wake.Set();}catch(ObjectDisposedException){}}
        bool State(out long current)
        { lock(gate){current=epoch;return !disposed;} }
        C2DeformationInput Take(out long queuedEpoch)
        { lock(gate){C2DeformationInput value=pending;queuedEpoch=pendingEpoch;pending=null;return value;} }
        void Publish(C2DeformationInput source,long generation,float[] values,bool supported,string status,double milliseconds)
        {
            if(status==null)status="unknown";if(status.Length>1024)status=status.Substring(0,1024);
            C2DeformationOutput result=new C2DeformationOutput(source.Instance,source.Generation,source.Sequence,
                C2DeformationCoordinates.SubmittedWorldPositions,values,supported,status,milliseconds);
            lock(gate)if(!disposed && generation==epoch)completed=result; // one completed whole source frame
        }
        void Native(C2DeformationInput frame,long current,string reason)
        {
            string status="ready_native: "+reason;
            Publish(frame,current,null,false,status,0);
            PublishDebugInput(frame,current,status);
        }
        bool ReadDiagnosticOptions(long current,out bool enabled,out bool paused,out bool stepRequested)
        {
            lock(gate)
            {
                enabled=diagnosticEnabled;paused=diagnosticPaused;stepRequested=diagnosticStepTickets>0;
                return !disposed&&current==epoch;
            }
        }
        void ConsumeDiagnosticStep(long current)
        { lock(gate)if(!disposed&&current==epoch&&diagnosticEnabled&&diagnosticStepTickets>0)--diagnosticStepTickets; }
        void PublishDebugInput(C2DeformationInput source,long generation,string status)
        {
            bool enabled,paused,step;
            if(!ReadDiagnosticOptions(generation,out enabled,out paused,out step)||!enabled)return;
            float[] nodes=latestPositions,references=latestReferences;double seconds=latestSimulationSeconds;
            bool simulated=nodes!=null&&references!=null&&seconds>0&&!status.StartsWith("ready_native:",StringComparison.Ordinal);
            if(!simulated)
            { string reason;nodes=null;if(bank!=null)bank.TryBindNodes(source.NativeWorldPositions,out nodes,out reason);references=nodes;seconds=0; }
            PublishDebug(source,generation,nodes,references,simulated,status,seconds);
        }
        void PublishDebug(C2DeformationInput source,long generation,float[] nodes,float[] references,bool simulated,string status,double seconds)
        {
            lock(gate)
            {
                if(disposed||generation!=epoch||!diagnosticEnabled)return;
                bool valid=bank!=null&&nodes!=null&&references!=null&&nodes.Length==bank.NodeCount*3&&references.Length==nodes.Length&&AllFinite(nodes)&&AllFinite(references);
                debugAnchorPositions=valid?(float[])nodes.Clone():null;
                debugAnchorReferences=valid?(float[])references.Clone():null;
                debugAnchorStatus=status;
                C2DeformationInput latest=latestDiagnosticInput??source;
                diagnosticSourceOrigin=Double.IsNaN(sourceOrigin)?latest.Time:sourceOrigin;
                PresentDebugLocked(latest,status,valid&&simulated,seconds,source.Sequence);
            }
        }
        // gate held. Always derive from the physical anchor, so repeated UI
        // transport cannot accumulate drift or advance the physical simulation.
        void PresentDebugLocked(C2DeformationInput latest,string status,bool simulated,double seconds,long sequence)
        {
            float[] current=null,presented=null;string reason;
            bool valid=bank!=null&&debugAnchorReferences!=null&&debugAnchorPositions!=null&&
                bank.TryBindNodes(latest.NativeWorldPositions,out current,out reason)&&
                bank.TryPresentNodes(debugAnchorReferences,debugAnchorPositions,current,out presented);
            double now=Finite(latest.Time)?latest.Time:0;
            double wall=Double.IsNaN(diagnosticSourceOrigin)?seconds:Math.Max(0,now-diagnosticSourceOrigin);
            debugFrame=new C2DeformationDebugFrame(valid?presented:new float[0],valid?bank.DiagnosticTriangles:new int[0],valid?bank.DiagnosticPins:new int[0],
                latest.CollisionSnapshot,(status??"unknown")+(valid?"; cage presented in current native reference":"; stale cage hidden: current reference transport unavailable"),
                valid&&simulated,seconds,Math.Max(0,wall-seconds),sequence);
        }

        void Run()
        {
            string permanentFailure=null;long seenEpoch=1,current;
            try
            {
                try
                {
                    ValidatePath(python,true);ValidatePath(worker,true);ValidatePath(bankPath,true);ValidatePath(spool,false);
                    if(!allowExperimental)throw new InvalidOperationException("Experimental prepared-bank opt-in is required.");
                    // Keep one read lease across validation and full-file hash,
                    // so an atomic custom-bank replacement cannot mix identities.
                    using(FileStream bankLease=new FileStream(bankPath,FileMode.Open,FileAccess.Read,FileShare.Read))
                    {
                        bank=C2PreparedNativeBank.Load(bankPath);
                        using(SHA256 hash=SHA256.Create())preparedBankHash=BitConverter.ToString(hash.ComputeHash(bankLease)).Replace("-","").ToLowerInvariant();
                    }
                    originalBankNodeCount=bank.NodeCount;originalSourceGeometryHash=bank.SourceGeometryHash;
                    if(jointLayout==null)
                    {
                        if(!definition.Body || definition.RenderLayout!=null || definition.BindVertices.Length!=bank.SourceVertexCount*3 ||
                            C2PreparedNativeBank.SourceIdentity(definition)!=bank.SourceGeometryHash)
                            throw new InvalidOperationException("Prepared bank does not match exact bind vertices/triangles/bone weights.");
                    }
                    else bank=C2PreparedNativeBank.CreateJointSameBank(bank,jointLayout.Sources,definition);
                    // Authoring remains tied to the ORIGINAL bank/profile; the
                    // merged render domain never replaces C2MATERIAL1 identity.
                    C2MaterialProfile.RegisterBank(bankPath,preparedBankHash,originalSourceGeometryHash,originalBankNodeCount);
                    Directory.CreateDirectory(spool);
                    int[] sourceDomain=bank.SimulatedSourceVertexIds();
                    lock(gate)if(!disposed)simulatedSourceVertexIds=sourceDomain;
                }
                catch(Exception error)
                {
                    permanentFailure=error.GetType().Name+": "+error.Message;
                    lock(gate)setupFailure=permanentFailure;
                }
                while(State(out current))
                {
                    if(current!=seenEpoch)
                    {
                        StopClient();stableKey=null;stableCount=0;timingFailure=null;workerFailure=null;
                        seenEpoch=current;
                    }
                    if(flight!=null)
                    {
                        C2DeformationInput source=flight;long sourceEpoch=flightEpoch;
                        try
                        {
                            C2NativeSoftClient.CompletedFrame result;
                            if(client.TryConsume(out result))
                            {
                                float[] references=flightReferences,currentReferences=flightCurrentReferences;
                                flight=null;flightReferences=null;flightCurrentReferences=null;
                                if(result.Generation!=flightClientGeneration || result.Sequence!=flightRequestSequence || result.StepCount!=flightRequestSteps)
                                { Native(source,flightEpoch,"worker generation/sequence mismatch");StopClient();continue; }
                                if(flightReconfigure)
                                {
                                    if(!String.IsNullOrEmpty(result.ReconfigureFailure))
                                    {
                                        rejectedCollisionKey=reconfigureKey;rejectedCollisionReason=result.ReconfigureFailure;
                                        rejectedRetryAt=Stopwatch.GetTimestamp()+5L*Stopwatch.Frequency;
                                        flightReconfigure=false;reconfigureSnapshot=null;reconfigureKey=null;
                                        reconfigureBodies=reconfigureMeshes=null;
                                        PresentRetained(source,sourceEpoch,"collision update deferred; physical state retained: "+result.ReconfigureFailure);
                                        continue;
                                    }
                                    if(!result.Reconfigured)throw new InvalidOperationException("Worker did not acknowledge collider transaction.");
                                    activeSnapshot=reconfigureSnapshot;activeKey=reconfigureKey;
                                    rejectedCollisionKey=rejectedCollisionReason=null;rejectedRetryAt=0;
                                    lastInputBodies=reconfigureBodies;lastInputMeshes=reconfigureMeshes;
                                    flightReconfigure=false;reconfigureSnapshot=null;reconfigureKey=null;
                                    reconfigureBodies=reconfigureMeshes=null;
                                    // No initialization, tick, epoch or physical state reset.
                                    Process(source,sourceEpoch);continue;
                                }
                                if(result.Reconfigured)throw new InvalidOperationException("Unexpected collider transaction response.");
                                flightMilliseconds+=result.EngineMilliseconds;
                                float[] whole;string reason;
                                if(!bank.TryTransfer(source.NativeWorldPositions,references,result.Positions,currentReferences,out whole,out reason))
                                { Native(source,flightEpoch,"fine transfer rejected: "+reason);StopClient();continue; }
                                latestReferences=references;latestPositions=result.Positions;
                                latestSimulationSeconds=simulatedTicks*FixedStep;
                                string status=flightDiagnostic?DiagnosticStatus(flightSteps):TimingStatus(source.Time,flightSolverTime,flightSteps);
                                Publish(source,flightEpoch,whole,true,status,flightMilliseconds);
                                PublishDebug(source,flightEpoch,result.Positions,references,latestSimulationSeconds>0,status,latestSimulationSeconds);
                                flightNodeSteps=flightBodySteps=flightMeshSteps=null;
                            }
                            else if(client.Status==NativeSoftClientStatus.Failed || client.Status==NativeSoftClientStatus.Stopped)
                            { workerFailure="worker failed: "+client.FailureReason;Native(flight,flightEpoch,workerFailure);StopClient(); }
                            else { wake.WaitOne(2,false);continue; }
                        }
                        catch(Exception error)
                        {
                            workerFailure=error.GetType().Name+": "+error.Message;
                            Native(source,sourceEpoch,workerFailure);StopClient();
                        }
                    }
                    long queuedEpoch;C2DeformationInput frame=Take(out queuedEpoch);
                    if(frame==null){wake.WaitOne(10,false);continue;}
                    // Reset/new Submit may occur after the loop's State read.
                    // The queued frame carries its own epoch and cannot be lost
                    // by being processed/published under the previous epoch.
                    if(!State(out current) || current!=queuedEpoch)continue;
                    if(queuedEpoch!=seenEpoch)
                    {
                        StopClient();stableKey=null;stableCount=0;timingFailure=null;workerFailure=null;
                        seenEpoch=queuedEpoch;
                    }
                    current=queuedEpoch;
                    if(permanentFailure!=null){Native(frame,current,permanentFailure);continue;}
                    try{Process(frame,current);}
                    catch(Exception error){workerFailure=error.GetType().Name+": "+error.Message;Native(frame,current,workerFailure);StopClient();}
                }
            }
            finally{StopClient();wake.Close();}
        }

        void Process(C2DeformationInput frame,long current)
        {
            bool diagnostic,paused,stepRequested;
            if(!ReadDiagnosticOptions(current,out diagnostic,out paused,out stepRequested))return;
            if(workerFailure!=null){Native(frame,current,workerFailure+"; Reset required");return;}
            if(!Finite(frame.Time) || !Finite(frame.Dt) || frame.Dt<=0 || !AllFinite(frame.NativeWorldPositions))
                throw new InvalidOperationException("Nonfinite source frame/time.");
            if(frame.Material==null || !frame.Material.Enabled)
            { Native(frame,current,"deformation disabled or material request absent");StopClient();return; }
            C2NativeCollisionSnapshot snapshot=frame.CollisionSnapshot;
            // A background refresh of the global inventory does not invalidate
            // this explicitly closed and complete admitted local query.
            if(snapshot==null || !snapshot.QueryScopeClosed || !snapshot.QueryComplete || !snapshot.RawCandidatesComplete ||
                !snapshot.RigidDefinitionsComplete || snapshot.Colliders==null || snapshot.Colliders.Length>256 ||
                snapshot.CandidateCount!=snapshot.Colliders.Length)
            { PresentRetained(frame,current,"collision refresh incomplete; holding last physical state");return; }
            string key=CollisionIdentity(snapshot); // includes exact definitions, never current rigid poses
            if(client==null)
            {
                if(timingFailure!=null){Native(frame,current,timingFailure+"; Reset required");return;}
                if(stableKey!=key){stableKey=key;stableCount=1;Native(frame,current,"waiting for a stable exact collider definition");return;}
                if(++stableCount<2){Native(frame,current,"waiting for stable collider definition");return;}
                StartClient(snapshot,key,diagnostic);
            }
            if(client.Status!=NativeSoftClientStatus.Ready)
            {
                if(client.Status==NativeSoftClientStatus.Failed)throw new InvalidOperationException("Worker startup failed: "+client.FailureReason);
                Native(frame,current,"native worker starting; "+Coverage);return;
            }
            if(key!=activeKey)
            {
                if(Double.IsNaN(sourceOrigin))
                {
                    // Initialize the original handshake domain once before a
                    // collider transaction; its first request consumes no tick.
                    snapshot=activeSnapshot;key=activeKey;
                }
                else
                {
                    if(key==rejectedCollisionKey&&Stopwatch.GetTimestamp()<rejectedRetryAt)
                    {
                        PresentRetained(frame,current,"collision update deferred; retry cooldown; physical state retained: "+rejectedCollisionReason);return;
                    }
                    BeginReconfigure(frame,current,snapshot,key);
                    // A successful transaction owns this source until its ack
                    // and subsequent fixed-step processing produce ONE output.
                    // Publishing retained output here would release the joint
                    // cohort early and make its eventual result look stale.
                    PublishDebugInput(frame,current,"updating collision inventory; tissue state and simulation age retained");return;
                }
            }
            float[] meshes=DeformingMeshVertices(snapshot);
            if(client.NodeCount!=bank.NodeCount || client.BodyCount!=snapshot.Colliders.Length || client.DeformingMeshFloatCount!=meshes.Length)
                throw new InvalidOperationException("Worker handshake differs from prepared geometry.");
            float[] references;string reason;
            if(!bank.TryBindNodes(frame.NativeWorldPositions,out references,out reason))
                throw new InvalidOperationException("Experimental prepared node reference rejected: "+reason);
            float[] poses=BodyPoses(snapshot);
            bool modeChanged;
            lock(gate){modeChanged=seenClockModeRevision!=clockModeRevision;seenClockModeRevision=clockModeRevision;}
            if(modeChanged&&!Double.IsNaN(sourceOrigin))
            {
                // Rebase source scheduling around the retained physical age;
                // diagnostic wall time never turns into a physics catch-up.
                sourceOrigin=frame.Time-simulatedTicks*FixedStep;lastInputTime=frame.Time;
                lastInputReferences=references;lastInputBodies=poses;lastInputMeshes=meshes;
                sourceFractionalSeconds=0;
            }
            int steps;float[] solvedReferences;double solverTime;
            if(Double.IsNaN(sourceOrigin))
            {
                // Anchor physical time at the first ready source. Bootstrap
                // returns initialized state and consumes zero simulation ticks.
                flightRequestSequence=++requestSequence;flightRequestSteps=0;
                if(!client.Initialize(flightRequestSequence,references,poses,meshes,out reason))throw new InvalidOperationException("Worker initialize rejected: "+reason);
                sourceOrigin=frame.Time;simulatedTicks=0;steps=0;solverTime=frame.Time;solvedReferences=references;
            }
            else if(diagnostic&&paused)
            {
                // Explicit pause/step is the only inspection scheduling policy
                // distinct from the normal source-time 60 Hz simulation.
                if(!stepRequested)
                {
                    float[] whole;reason=null;
                    if(latestPositions==null||!bank.TryTransfer(frame.NativeWorldPositions,latestReferences,latestPositions,references,out whole,out reason))
                        throw new InvalidOperationException("No retained diagnostic state for presentation: "+reason);
                    lastInputTime=frame.Time;lastInputReferences=references;lastInputBodies=poses;lastInputMeshes=meshes;
                    string status=DiagnosticStatus(0);
                    Publish(frame,current,whole,true,status,0);
                    PublishDebug(frame,current,latestPositions,latestReferences,latestSimulationSeconds>0,status,latestSimulationSeconds);
                    return;
                }
                flightNodeSteps=flightBodySteps=flightMeshSteps=null;
                flightRequestSequence=++requestSequence;flightRequestSteps=1;
                if(!client.SubmitBatch(flightRequestSequence,new float[][]{references},new float[][]{poses},new float[][]{meshes},out reason))
                    throw new InvalidOperationException("Worker diagnostic step rejected: "+reason);
                if(paused)ConsumeDiagnosticStep(current);
                ++simulatedTicks;steps=1;solverTime=sourceOrigin+simulatedTicks*FixedStep;solvedReferences=references;
            }
            else
            {
                if(frame.Time<lastInputTime-TimeEpsilon)
                { TimingRejected(frame,current,"source clock moved backwards");return; }
                // Each accepted input owns at most two real fixed ticks and one
                // host completion. Long gaps deliberately dilate physical time;
                // they never become an internal queue of old catch-up goals.
                double omitted;
                steps=PlanSourceTicks(frame.Time-lastInputTime,ref sourceFractionalSeconds,out omitted);
                dilatedSourceSeconds+=omitted;
                solverTime=sourceOrigin+(simulatedTicks+steps)*FixedStep;
                if(steps==0)
                {
                    float[] whole;reason=null;
                    if(latestPositions==null || !bank.TryTransfer(frame.NativeWorldPositions,latestReferences,latestPositions,references,out whole,out reason))
                        throw new InvalidOperationException("No complete fixed-tick state for presentation: "+reason);
                    lastInputTime=frame.Time;lastInputReferences=references;lastInputBodies=poses;lastInputMeshes=meshes;
                    string status=diagnostic?DiagnosticStatus(0):TimingStatus(frame.Time,solverTime,0);
                    Publish(frame,current,whole,true,status,0);
                    PublishDebug(frame,current,latestPositions,latestReferences,latestSimulationSeconds>0,status,latestSimulationSeconds);return;
                }
                float[][] nodeSteps=new float[steps][],bodySteps=new float[steps][],meshSteps=new float[steps][];
                for(int step=0;step<steps;step++)
                {
                    // Reach the freshest observed reference/collider endpoint
                    // within this input's bounded work, including after overload.
                    double fraction=(step+1.0)/steps;
                    nodeSteps[step]=Interpolate(lastInputReferences,references,fraction);
                    bodySteps[step]=InterpolateBodies(lastInputBodies,poses,fraction);
                    meshSteps[step]=Interpolate(lastInputMeshes,meshes,fraction);
                }
                flightNodeSteps=nodeSteps;flightBodySteps=bodySteps;flightMeshSteps=meshSteps;flightSteps=steps;
                SubmitInputBatch();
                simulatedTicks+=steps;solvedReferences=nodeSteps[steps-1];
            }
            lastInputTime=frame.Time;lastInputReferences=references;lastInputBodies=poses;lastInputMeshes=meshes;
            flight=frame;flightReferences=solvedReferences;flightCurrentReferences=references;flightSteps=steps;flightSolverTime=solverTime;
            flightEpoch=current;flightClientGeneration=client.Generation;
            flightMilliseconds=0;flightDiagnostic=diagnostic;
            PublishDebugInput(frame,current,diagnostic?"diagnostic worker request pending":TimingStatus(frame.Time,solverTime,steps));
        }

        void PresentRetained(C2DeformationInput frame,long current,string status)
        {
            float[] references,whole;string reason;
            if(latestPositions==null||latestReferences==null||!bank.TryBindNodes(frame.NativeWorldPositions,out references,out reason)||
                !bank.TryTransfer(frame.NativeWorldPositions,latestReferences,latestPositions,references,out whole,out reason))
            { Native(frame,current,status);return; }
            Publish(frame,current,whole,true,status+"; "+Coverage,0);
            PublishDebug(frame,current,latestPositions,latestReferences,latestSimulationSeconds>0,status,latestSimulationSeconds);
        }

        void BeginReconfigure(C2DeformationInput frame,long current,C2NativeCollisionSnapshot snapshot,string key)
        {
            float[] bodies=BodyPoses(snapshot),meshes=DeformingMeshVertices(snapshot);
            int newMeshOffset=0;
            for(int i=0;i<snapshot.Colliders.Length;i++)
            {
                C2NativeCollisionFrame next=snapshot.Colliders[i];int oldMeshOffset=0;
                for(int j=0;j<activeSnapshot.Colliders.Length;j++)
                {
                    C2NativeCollisionFrame previous=activeSnapshot.Colliders[j];
                    if(SameCollider(previous,next))
                    {
                        Array.Copy(lastInputBodies,j*7,bodies,i*7,7);
                        if(next.Geometry.DeformingMesh)Array.Copy(lastInputMeshes,oldMeshOffset,meshes,newMeshOffset,next.Geometry.RigidVertices.Length);
                        break;
                    }
                    if(previous.Geometry.DeformingMesh)oldMeshOffset+=previous.Geometry.RigidVertices.Length;
                }
                if(next.Geometry.DeformingMesh)newMeshOffset+=next.Geometry.RigidVertices.Length;
            }
            string reason;flightRequestSequence=++requestSequence;flightRequestSteps=0;
            if(!client.Reconfigure(flightRequestSequence,BuildDefinition(snapshot),bodies,meshes,out reason))
                throw new InvalidOperationException("Worker collider transaction rejected: "+reason);
            reconfigureSnapshot=snapshot;reconfigureKey=key;reconfigureBodies=bodies;reconfigureMeshes=meshes;
            flight=frame;flightEpoch=current;flightClientGeneration=client.Generation;flightReconfigure=true;
            flightReferences=latestReferences;flightCurrentReferences=latestReferences;
        }

        static bool SameCollider(C2NativeCollisionFrame a,C2NativeCollisionFrame b)
        {
            C2NativeCollisionGeometry x=a.Geometry,y=b.Geometry;
            return a.ActorMask==b.ActorMask&&x.ColliderId==y.ColliderId&&x.MeshId==y.MeshId&&x.Kind==y.Kind&&x.DeformingMesh==y.DeformingMesh&&
                x.RigidRadius==y.RigidRadius&&x.RigidHeight==y.RigidHeight&&Same(x.RigidVertices,y.RigidVertices)&&
                Same(x.RigidCenter,y.RigidCenter)&&Same(x.RigidCapsuleAxis,y.RigidCapsuleAxis)&&Same(x.RigidTriangles,y.RigidTriangles);
        }
        static bool Same<T>(T[] a,T[] b)
        {
            if(Object.ReferenceEquals(a,b))return true;if(a==null||b==null||a.Length!=b.Length)return false;
            for(int i=0;i<a.Length;i++)if(!EqualityComparer<T>.Default.Equals(a[i],b[i]))return false;return true;
        }

        void SubmitInputBatch()
        {
            int count=flightSteps;
            if(count<1||count>MaxInputSteps||count>C2NativeSoftClient.MaxBatchSteps)
                throw new InvalidOperationException("A source input may submit only one bounded physical batch.");
            float[][] nodes=new float[count][],bodies=new float[count][],meshes=new float[count][];
            Array.Copy(flightNodeSteps,0,nodes,0,count);
            Array.Copy(flightBodySteps,0,bodies,0,count);
            Array.Copy(flightMeshSteps,0,meshes,0,count);
            string reason;flightRequestSequence=++requestSequence;flightRequestSteps=count;
            if(!client.SubmitBatch(flightRequestSequence,nodes,bodies,meshes,out reason))
                throw new InvalidOperationException("Worker fixed-step chunk rejected: "+reason);
        }

        internal static int PlanSourceTicks(double sourceInterval,ref double fractionalSeconds,out double dilatedSeconds)
        {
            if(!Finite(sourceInterval)||sourceInterval< -TimeEpsilon||!Finite(fractionalSeconds)||
                fractionalSeconds<0||fractionalSeconds>=FixedStep+TimeEpsilon)
                throw new InvalidOperationException("Invalid bounded source-time interval.");
            double available=Math.Max(0,sourceInterval)+fractionalSeconds;
            double whole=Math.Floor((available+TimeEpsilon)/FixedStep);
            if(!Finite(whole))throw new InvalidOperationException("Source-time interval exceeds finite scheduling range.");
            int steps=(int)Math.Min(whole,MaxInputSteps);
            fractionalSeconds=Math.Max(0,available-whole*FixedStep);
            if(fractionalSeconds>=FixedStep)fractionalSeconds=0; // floating-point cancellation at very large source ages
            dilatedSeconds=Math.Max(0,(whole-steps)*FixedStep);
            return steps;
        }

        void TimingRejected(C2DeformationInput frame,long current,string reason)
        { timingFailure=reason;Native(frame,current,reason+"; Reset required");StopClient(); }
        string TimingStatus(double source,double solver,int steps)
        { return Coverage+"; fixed 60Hz ticks="+steps+"; max "+MaxInputSteps+" ticks/input; source/physics elapsed gap="+Math.Max(0,source-solver).ToString("R",CultureInfo.InvariantCulture)+
            "s; cumulative source time omitted under bounded pacing="+dilatedSourceSeconds.ToString("R",CultureInfo.InvariantCulture)+
            "s; physical time dilates under overload; latest native/collider endpoints reached within each bounded batch"; }
        string DiagnosticStatus(int steps)
        {
            bool paused;lock(gate)paused=diagnosticPaused;
            return "Inspection "+(paused?"paused":"running")+"; "+
                (simulatedTicks==0?"initialized 0 ticks":"fixed 1/60 s ticks="+steps)+
                "; simulation="+(simulatedTicks*FixedStep).ToString("R",CultureInfo.InvariantCulture)+
                "s; "+(paused?"explicit single-tick stepping; wall-clock lag informational":"source-time paced fixed60Hz; max "+MaxInputSteps+" ticks/input; physical time dilates under overload; cumulative omitted source="+dilatedSourceSeconds.ToString("R",CultureInfo.InvariantCulture)+"s")+"; "+Coverage;
        }
        static float[] Interpolate(float[] previous,float[] next,double fraction)
        { float[] value=new float[next.Length];for(int i=0;i<value.Length;i++)value[i]=(float)(previous[i]+((double)next[i]-previous[i])*fraction);return value; }
        static float[] InterpolateBodies(float[] previous,float[] next,double fraction)
        {
            float[] value=new float[next.Length];
            for(int i=0;i<value.Length;i+=7)
            {
                for(int j=0;j<3;j++)value[i+j]=(float)(previous[i+j]+((double)next[i+j]-previous[i+j])*fraction);
                double dot=0;for(int j=3;j<7;j++)dot+=(double)previous[i+j]*next[i+j];
                double sign=dot<0?-1:1;dot=Math.Min(1,Math.Abs(dot));double a=1-fraction,b=fraction;
                if(dot<.9995){double angle=Math.Acos(dot),sine=Math.Sin(angle);a=Math.Sin((1-fraction)*angle)/sine;b=Math.Sin(fraction*angle)/sine;}
                double norm=0;for(int j=3;j<7;j++){double q=a*previous[i+j]+b*sign*next[i+j];value[i+j]=(float)q;norm+=q*q;}
                norm=Math.Sqrt(norm);for(int j=3;j<7;j++)value[i+j]=(float)(value[i+j]/norm);
            }
            return value;
        }

        static double Length(double[] v){return Math.Sqrt(Dot(v,v));}
        static double Dot(double[] a,double[] b){return a[0]*b[0]+a[1]*b[1]+a[2]*b[2];}
        string BuildDefinition(C2NativeCollisionSnapshot snapshot)
        {
            StringBuilder text=new StringBuilder();
            text.Append("{\"format\":\"C2NATIVE1\",\"engine\":\"native_shell\",\"full_surface_contact\":true,\"shell_internal_springs\":true,\"friction_epsilon_m_s\":0.01,\"substeps\":4,\"iterations\":6,\"regions\":");
            bank.AppendRegionsJson(text);
            text.Append(",\"material_profile_path\":").Append(C2MaterialProfile.Json(C2MaterialProfile.ProfilePath));
            text.Append(",\"bank_sha256\":").Append(C2MaterialProfile.Json(preparedBankHash));
            text.Append(",\"source_hash\":").Append(C2MaterialProfile.Json(originalSourceGeometryHash));
            if(jointLayout!=null)jointLayout.AppendActorJson(text,originalBankNodeCount);
            text.Append(",\"colliders\":[");
            float[] poses=BodyPoses(snapshot);
            for(int i=0;i<snapshot.Colliders.Length;i++)
            {
                if(i!=0)text.Append(',');C2NativeCollisionGeometry geometry=snapshot.Colliders[i].Geometry;
                text.Append("{\"name\":\"admitted-").Append(geometry.ColliderId).Append("\",\"type\":\"");
                if(geometry.Kind=="sphere")
                { text.Append("sphere\",\"radius\":");Number(text,geometry.RigidRadius); }
                else if(geometry.Kind=="capsule")
                {
                    text.Append("capsule\",\"radius\":");Number(text,geometry.RigidRadius);
                    text.Append(",\"half_height\":");Number(text,geometry.RigidHeight*.5f-geometry.RigidRadius);
                    text.Append(",\"axis\":[");for(int j=0;j<3;j++){if(j!=0)text.Append(',');Number(text,geometry.RigidCapsuleAxis[j]);}text.Append(']');
                }
                else if(geometry.Kind=="box")
                {
                    // Native box for an orthogonal affine; no mesh/SDF approximation.
                    float[] v=geometry.RigidVertices;
                    double[] ex={v[3]-v[0],v[4]-v[1],v[5]-v[2]};
                    double[] ey={v[9]-v[0],v[10]-v[1],v[11]-v[2]};
                    double[] ez={v[12]-v[0],v[13]-v[1],v[14]-v[2]};
                    double lx=Length(ex),ly=Length(ey),lz=Length(ez);
                    if(lx<=0||ly<=0||lz<=0||Math.Abs(Dot(ex,ey))>1e-5*lx*ly||Math.Abs(Dot(ex,ez))>1e-5*lx*lz||Math.Abs(Dot(ey,ez))>1e-5*ly*lz)
                        throw new InvalidOperationException("Sheared box has no native orthogonal box equivalence");
                    // Geometry affine is inverse(globalRotation)*M. Ordinary box
                    // transforms yield positive diagonal coefficients here.
                    float[] af=geometry.ShapeAffine;
                    if(af[0]<=0||af[4]<=0||af[8]<=0||Math.Abs(af[1])+Math.Abs(af[2])+Math.Abs(af[3])+Math.Abs(af[5])+Math.Abs(af[6])+Math.Abs(af[7])>1e-5)
                        throw new InvalidOperationException("Rotated/sheared box affine requires mesh conversion");
                    text.Append("box\",\"half_extents\":[");Number(text,(float)(lx*.5));text.Append(',');Number(text,(float)(ly*.5));text.Append(',');Number(text,(float)(lz*.5));text.Append(']');
                    // BodyPoses carries the authored box center, just as it
                    // does for sphere/capsule centers. Half-extents stay local.
                }
                else
                {
                    text.Append("mesh\",\"vertices\":");Vectors(text,geometry.RigidVertices,3);
                    text.Append(",\"triangles\":");Integers(text,geometry.RigidTriangles);
                    text.Append(geometry.DeformingMesh?",\"deforming_mesh\":true,\"force_sdf\":false":",\"force_sdf\":true");
                }
                text.Append(",\"actor_mask\":").Append(snapshot.Colliders[i].ActorMask.ToString(CultureInfo.InvariantCulture));
                text.Append(",\"transform\":[");
                for(int j=0;j<7;j++){if(j!=0)text.Append(',');Number(text,poses[i*7+j]);}text.Append("]}");
            }
            text.Append("]}");
            if(text.Length>32*1024*1024)throw new InvalidOperationException("Worker definition exceeds bounded JSON size.");
            return text.ToString();
        }

        void StartClient(C2NativeCollisionSnapshot snapshot,string key,bool diagnostic)
        {
            string path=Path.Combine(Path.GetFullPath(spool),"c2-native-"+Guid.NewGuid().ToString("N")+".json");
            using(StreamWriter writer=new StreamWriter(path,false,new UTF8Encoding(false)))writer.Write(BuildDefinition(snapshot));
            activeFile=path;activeKey=key;activeSnapshot=snapshot;sourceOrigin=Double.NaN;requestSequence=0;
            lock(gate)
            {
                if(diagnosticEnabled){debugFrame=null;debugAnchorReferences=debugAnchorPositions=null;debugAnchorStatus=null;diagnosticSourceOrigin=Double.NaN;}
            }
            // All lifecycle work is on Run, never Create/Submit/TryConsume/Reset/Dispose.
            client=new C2NativeSoftClient(python,worker,path,diagnostic?0:120000,3000,4,DeformingMeshVertices(snapshot).Length);
        }

        void StopClient()
        {
            flight=null;flightReferences=null;flightCurrentReferences=null;activeKey=null;
            activeSnapshot=reconfigureSnapshot=null;reconfigureKey=null;reconfigureBodies=reconfigureMeshes=null;
            rejectedCollisionKey=rejectedCollisionReason=null;rejectedRetryAt=0;
            flightReconfigure=false;
            flightNodeSteps=flightBodySteps=flightMeshSteps=null;flightRequestSteps=0;flightMilliseconds=0;
            sourceOrigin=lastInputTime=Double.NaN;simulatedTicks=0;
            sourceFractionalSeconds=dilatedSourceSeconds=0;
            latestSimulationSeconds=0;
            lastInputReferences=lastInputBodies=lastInputMeshes=latestReferences=latestPositions=null;
            if(client!=null)
            {
                client.Dispose();Stopwatch stop=Stopwatch.StartNew();
                while(!client.IsTerminated && stop.ElapsedMilliseconds<6000)Thread.Sleep(5);
                // Its watchdog owns child termination. Do not kill any other process.
                if(!client.IsTerminated)return;
                client=null;
            }
            if(activeFile!=null)
            { try{File.Delete(activeFile);}catch(IOException){}catch(UnauthorizedAccessException){}activeFile=null; }
        }

        static string CollisionIdentity(C2NativeCollisionSnapshot snapshot)
        {
            using(MemoryStream bytes=new MemoryStream())
            using(BinaryWriter writer=new BinaryWriter(bytes))
            {
                int totalVertices=0,totalIndices=0;HashSet<int> ids=new HashSet<int>();
                writer.Write(snapshot.Colliders.Length);
                foreach(C2NativeCollisionFrame frame in snapshot.Colliders)
                {
                    if(frame==null || frame.Geometry==null)throw new InvalidOperationException("Missing collider definition.");
                    C2NativeCollisionGeometry g=frame.Geometry;
                    if(!ids.Add(g.ColliderId))throw new InvalidOperationException("Duplicate admitted collider identity.");
                    if(!g.RigidDefinitionSupported || g.ConvexSource || (g.Kind!="mesh" && g.Kind!="box" && g.Kind!="sphere" && g.Kind!="capsule"))
                        throw new InvalidOperationException("Unsupported native worker shape/convex conversion: "+g.Kind+" "+g.UnsupportedReason);
                    // Cache allocations and global inventory revisions are not
                    // shape changes. Deforming xyz is a per-frame payload; only
                    // its immutable canonical geometry/topology belongs here.
                    if(frame.ActorMask<1||frame.ActorMask>3)throw new InvalidOperationException("Invalid native collision actor mask.");
                    writer.Write(g.ColliderId);writer.Write(g.MeshId);writer.Write(g.Kind);writer.Write(g.DeformingMesh);writer.Write(frame.ActorMask);
                    if(g.DeformingMesh && g.Kind!="mesh")throw new InvalidOperationException("Only mesh colliders may have deforming vertices.");
                    if(g.Kind=="sphere" || g.Kind=="capsule")
                    {
                        if(!Finite(g.RigidRadius) || g.RigidRadius<=0 || g.RigidCenter==null || g.RigidCenter.Length!=3)
                            throw new InvalidOperationException("Invalid prepared sphere.");
                        writer.Write(g.RigidRadius);Write(writer,g.RigidCenter);
                        if(g.Kind=="capsule")
                        {
                            if(!Finite(g.RigidHeight) || g.RigidHeight<2*g.RigidRadius || g.RigidCapsuleAxis==null || g.RigidCapsuleAxis.Length!=3)
                                throw new InvalidOperationException("Invalid prepared capsule dimensions/axis.");
                            double norm=0;foreach(float axis in g.RigidCapsuleAxis)norm+=(double)axis*axis;
                            if(!Finite(norm)||Math.Abs(norm-1)>.0001)throw new InvalidOperationException("Non-unit prepared capsule axis.");
                            writer.Write(g.RigidHeight);Write(writer,g.RigidCapsuleAxis);
                        }
                    }
                    else
                    {
                        if(g.RigidVertices==null || g.RigidVertices.Length<9 || g.RigidVertices.Length%3!=0 || g.RigidVertices.Length>MaxMeshVertices*3 ||
                            g.RigidTriangles==null || g.RigidTriangles.Length<3 || g.RigidTriangles.Length%3!=0 || g.RigidTriangles.Length>131072*3)
                            throw new InvalidOperationException("Invalid bounded collider mesh.");
                        if(g.Kind=="box" && g.RigidVertices.Length!=24)
                            throw new InvalidOperationException("Prepared box must contain its eight ordered corners.");
                        totalVertices+=g.RigidVertices.Length/3;totalIndices+=g.RigidTriangles.Length;
                        if(totalVertices>262144 || totalIndices>524288*3)throw new InvalidOperationException("Aggregate collider geometry capacity exceeded.");
                        foreach(int index in g.RigidTriangles)if(index<0 || index>=g.RigidVertices.Length/3)throw new InvalidOperationException("Collider index out of range.");
                        Write(writer,g.RigidVertices);writer.Write(g.RigidTriangles.Length);foreach(int index in g.RigidTriangles)writer.Write(index);
                    }
                }
                writer.Flush();using(SHA256 hash=SHA256.Create())return BitConverter.ToString(hash.ComputeHash(bytes.ToArray())).Replace("-","");
            }
        }
        static float[] DeformingMeshVertices(C2NativeCollisionSnapshot snapshot)
        {
            int count=0;
            foreach(C2NativeCollisionFrame frame in snapshot.Colliders)
                if(frame.Geometry.DeformingMesh)
                {
                    float[] vertices=frame.DeformingVertices;
                    if(frame.Geometry.Kind!="mesh" || vertices==null || vertices.Length!=frame.Geometry.RigidVertices.Length || vertices.Length%3!=0 || !AllFinite(vertices))
                        throw new InvalidOperationException("Invalid complete deforming mesh frame.");
                    checked{count+=vertices.Length;}
                    if(count>C2NativeSoftClient.MaxDeformingMeshFloats)throw new InvalidOperationException("Deforming mesh frame capacity exceeded.");
                }
            float[] result=new float[count];int offset=0;
            foreach(C2NativeCollisionFrame frame in snapshot.Colliders)
                if(frame.Geometry.DeformingMesh)
                { Array.Copy(frame.DeformingVertices,0,result,offset,frame.DeformingVertices.Length);offset+=frame.DeformingVertices.Length; }
            return result;
        }
        static float[] BodyPoses(C2NativeCollisionSnapshot snapshot)
        {
            float[] result=new float[snapshot.Colliders.Length*7];
            for(int i=0;i<snapshot.Colliders.Length;i++)
            {
                C2NativeCollisionFrame frame=snapshot.Colliders[i];float[] pose=frame.RigidPose;
                if(pose==null || pose.Length!=7 || !AllFinite(pose))throw new InvalidOperationException("Invalid collider pose.");
                double norm=0;for(int j=3;j<7;j++)norm+=(double)pose[j]*pose[j];
                if(Math.Abs(norm-1)>0.002)throw new InvalidOperationException("Non-unit collider quaternion.");
                Array.Copy(pose,0,result,i*7,7);
                if(frame.Geometry.Kind=="sphere" || frame.Geometry.Kind=="capsule" || frame.Geometry.Kind=="box")
                {
                    float[] c=frame.Geometry.RigidCenter;
                    if(frame.Geometry.Kind=="box")
                    {
                        float[] v=frame.Geometry.RigidVertices;
                        if(v==null || v.Length!=24 || !AllFinite(v))throw new InvalidOperationException("Invalid prepared box corners.");
                        c=new float[]{(v[0]+v[18])*.5f,(v[1]+v[19])*.5f,(v[2]+v[20])*.5f};
                    }
                    if(c==null || c.Length!=3 || !AllFinite(c))throw new InvalidOperationException("Invalid prepared primitive center.");
                    double x=pose[3],y=pose[4],z=pose[5],w=pose[6];
                    double tx=2*(y*c[2]-z*c[1]),ty=2*(z*c[0]-x*c[2]),tz=2*(x*c[1]-y*c[0]);
                    result[i*7]+=(float)(c[0]+w*tx+y*tz-z*ty);
                    result[i*7+1]+=(float)(c[1]+w*ty+z*tx-x*tz);
                    result[i*7+2]+=(float)(c[2]+w*tz+x*ty-y*tx);
                }
            }
            if(!AllFinite(result))throw new InvalidOperationException("Nonfinite collider center pose.");return result;
        }
        static void ValidatePath(string value,bool file)
        { if(String.IsNullOrEmpty(value) || !Path.IsPathRooted(value) || (file && !File.Exists(value)))throw new IOException("An existing absolute runtime/worker/bank path and absolute spool directory are required."); }
        static bool Finite(double value){return !Double.IsNaN(value)&&!Double.IsInfinity(value);}
        static bool AllFinite(float[] values){foreach(float value in values)if(!Finite(value))return false;return true;}
        static void Write(BinaryWriter writer,float[] values)
        { if(!AllFinite(values))throw new InvalidOperationException("Nonfinite collider geometry.");writer.Write(values.Length);foreach(float value in values)writer.Write(value); }
        static void Number(StringBuilder text,float value)
        { if(!Finite(value))throw new InvalidOperationException("Nonfinite definition number.");text.Append(value.ToString("R",CultureInfo.InvariantCulture)); }
        static void Integers(StringBuilder text,int[] values)
        { text.Append('[');for(int i=0;i<values.Length;i++){if(i!=0)text.Append(',');text.Append(values[i]);}text.Append(']'); }
        static void Vectors(StringBuilder text,float[] values,int width)
        { text.Append('[');for(int i=0;i<values.Length;i++){if(i%width==0){if(i!=0)text.Append(',');text.Append('[');}else text.Append(',');Number(text,values[i]);if(i%width==width-1)text.Append(']');}text.Append(']'); }
    }
}
