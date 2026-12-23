using System;
using System.Threading;

namespace StudioSoftBody
{
    // The butt and upper thighs of one character (C2LowerVolume): their own solver on their own thread,
    // beside the breasts. The breast backend hands over every input (Begin) and takes the finished skin
    // rows into its result (Wait, CopyInto); neither changes what the other computes. The solver only
    // answers to touch; the swinging is C2LowerJiggle's, on top of the game's own butt motion.
    internal sealed class C2LowerBody : IDisposable
    {
        internal static float Frequency = 2.2f, Settling = .6f, Support = 1.5f, Core = .7f, Elasticity = 1.5f, Damping = 5f, Bulk = .5f, VolumeStiffness = 1.5f, Deepest = .0935f;
        internal static int SmoothPasses = 1;
        internal static int SubstepHz = 480, MostSubsteps = 12; internal static bool Halves = true; // a long frame: no more small steps than this, or it only gets longer
        internal static bool SkipIdle = true; internal static float WakeNear = .02f, Free = .5f, Fade = .07f; // solved only with something this near, or until at rest again, or this many seconds; then the dent left fades out

        internal sealed class Job
        {
            internal C2DeformationInput Input; internal bool Reset, Paused; internal float[] Skin; internal string Failure; internal double Milliseconds; internal int Contacts;
            internal readonly ManualResetEvent Done = new ManualResetEvent(true), Solved = new ManualResetEvent(true); // Solved: the next step may begin; Done: the skin is there
            // What the drawn skin needs of the solve, so that can go on with the next step.
            internal readonly C2FastColliders Colliders = new C2FastColliders(); internal readonly C2FastSoftSolver.SkinState State = new C2FastSoftSolver.SkinState();
            internal float[] Refs, Shift, Kick; internal bool Kicked, JiggleRests, Idle, Calm; internal float Dt, SolveMs; internal C2LowerJiggle.Part Butt, Thigh;
        }
        readonly C2LowerVolume volume; readonly C2LowerVolume.Rig rig; readonly C2LowerVolume.Skin skin; readonly C2FastSoftSolver solver; readonly C2SkinSmooth smoother; readonly int renderRows;
        readonly C2FastSoftParams parameters = new C2FastSoftParams(); C2FastColliders colliders; readonly C2ColliderBuilder shapes = new C2ColliderBuilder();
        readonly float[] pose, refs; readonly int[] rowNodes; readonly C2LowerJiggle jiggle; readonly C2LowerWaves waves; readonly float[] rowButt, waveTake, wavePart, swing, swingShort, swingLong; float reach = -1f; float[] soft; bool calm; float alone; // refs: pose and jiggle; soft: the skin of refs; calm: the tissue at rest
        readonly C2SkinSmooth.Projector push; readonly C2SkinNormals normals;
        readonly Thread thread; readonly AutoResetEvent go = new AutoResetEvent(false), skinGo = new AutoResetEvent(false), skinFree = new AutoResetEvent(true); Thread skinThread; volatile Job current, drawing; volatile bool disposed, resting, solveRests;
        double lastTime = double.NaN; readonly C2Nearness nearness;
        internal bool Resting { get { return resting && solveRests; } }
        internal int[] Rows { get { return skin.Rows; } }
#if TESTVER
        internal C2FastSoftSolver Solver { get { return solver; } } internal float[] Refs { get { return refs; } } internal float[] Pose { get { return pose; } }
#endif

        // Throws when this body cannot carry it.
        internal C2LowerBody(C2DeformationDefinition body, C2PreparedNativeBank.SolverRegion material)
        {
            string why; volume = C2LowerVolume.Get(); rig = volume.Fit(body.BoneNames, out why); if (rig == null) throw new InvalidOperationException(why);
            C2RefinedRenderLayout layout = body.RenderLayout; float[] bind = body.BindVertices, kept = C2LowerVolume.Kept(body);
            renderRows = layout == null ? bind.Length / 3 : layout.RenderCount;
            if (layout != null) { float[] b = new float[renderRows * 3], k = new float[renderRows]; layout.Interpolate(bind, 3, b); layout.Interpolate(kept, 1, k); bind = b; kept = k; }
            skin = volume.Carry(bind, kept, layout == null ? body.Triangles : layout.RefinedTriangles); if (skin.Rows.Length < 100) throw new InvalidOperationException("the body's skin is not where the volume is");
            rowNodes = new int[renderRows]; for (int i = 0; i < renderRows; ++i) rowNodes[i] = -1; bool[] mine = new bool[renderRows];
            for (int q = 0; q < skin.Rows.Length; ++q) { rowNodes[skin.Rows[q]] = skin.Node[q]; mine[skin.Rows[q]] = true; }
            smoother = new C2SkinSmooth(renderRows, layout == null ? body.Triangles : layout.RefinedTriangles, mine, bind);
            smoother.Blend(skin.Rows, skin.Corner, skin.Share, volume.NodeCount, bind, layout == null ? body.Triangles : layout.RefinedTriangles, BlendReach, out blendStart, out blendPoint, out blendPart);
            nearness = new C2Nearness(volume.Rest); normals = new C2SkinNormals(renderRows, layout == null ? body.Triangles : layout.RefinedTriangles, skin.Rows, bind);
            pose = new float[volume.NodeCount * 3]; jiggle = new C2LowerJiggle(volume); rowButt = new float[skin.Rows.Length];
            rowHeight = new float[rowButt.Length]; takes = new float[renderRows];
            for (int q = 0; q < rowButt.Length; ++q) rowButt[q] = C2LowerJiggle.ButtShare(rowHeight[q] = bind[skin.Rows[q] * 3 + 1]);
            int[] faces = layout == null ? body.Triangles : layout.RefinedTriangles; for (int q = 0; q < skin.Rows.Length; ++q) if (skin.Filled[q]) mine[skin.Rows[q]] = false; swing = new float[rowButt.Length];
            swingShort = Rim(bind, faces, mine, RimWidth, RimWidth); swingLong = Rim(bind, faces, mine, RimWidth, KneeRim); waveTake = Rim(bind, faces, mine, WaveRim, WaveRim); wavePart = new float[rowButt.Length];
            if (KneeEdge > 0f)
            {
                foreach (int r in skin.Rows) mine[r] = true; edge = Rim(bind, faces, mine, TopEdge, KneeEdge, true); var near = new System.Collections.Generic.List<int>();
                for (int q = 0; q < edge.Length; ++q) { if (rowHeight[q] < KneeBelow) edge[q] = Math.Min(edge[q], skin.Take[q]); if (edge[q] < 1f) near.Add(q); }
                edgeRows = near.ToArray();
            }
            waves = new C2LowerWaves(volume, jiggle.Butt);
            parameters.ElasticityWeights = new float[volume.NodeCount]; parameters.GoalWeights = new float[volume.NodeCount];
            refs = new float[volume.NodeCount * 3]; solver = new C2FastSoftSolver(volume.Regions(material), volume.NodeCount, C2FastSoftBackend.Parallel);
            solver.Pool = pool; push = Push; thread = new Thread(Loop); thread.IsBackground = true; thread.Name = "Soft body lower solver"; thread.Start();
        }

        // How much of the jiggle each row takes: none next to skin that keeps still, all of it 12 cm away, so the skin between does not crease.
        // Over the knee that fade gets as short as KneeRim, the farther down the jiggle reaches.
        internal static float RimWidth = .12f, WaveRim = .05f, KneeRim = .045f, KneeBelow = .75f;
        // Over the knee a hand pushed the last soft skin away by centimetres and the skin under it, a centimetre lower, not at all: a
        // torn step that showed through stockings. What touching does fades out over KneeEdge there, and over TopEdge along the front
        // borders (groin, belly): a hand in the groin tore the skin off the part that keeps its shape. Not behind: the cheeks are pressed right up to theirs.
        internal static float KneeEdge = .05f, TopEdge = .03f; readonly float[] edge; readonly int[] edgeRows;
        void Ease(float[] o)
        {
            if (edgeRows == null) return; int[] rows = skin.Rows;
            for (int k = 0; k < edgeRows.Length; ++k)
            { int q = edgeRows[k], i = rows[q] * 3; float on = edge[q]; o[i] = soft[i] + on * (o[i] - soft[i]); o[i + 1] = soft[i + 1] + on * (o[i + 1] - soft[i + 1]); o[i + 2] = soft[i + 2] + on * (o[i + 2] - soft[i + 2]); }
        }
        void Reaches(float to)
        {
            if (to == reach) return; reach = to; for (int q = 0; q < swing.Length; ++q) swing[q] = swingShort[q] + (swingLong[q] - swingShort[q]) * to;
        }
        float[] Rim(float[] bind, int[] tris, bool[] mine, float width, float knee, bool touch = false)
        {
            var still = new System.Collections.Generic.List<int>(); bool[] seen = new bool[mine.Length];
            for (int f = 0; f < tris.Length; f += 3)
            {
                int n = (mine[tris[f]] ? 1 : 0) + (mine[tris[f + 1]] ? 1 : 0) + (mine[tris[f + 2]] ? 1 : 0); if (n == 0 || n == 3) continue;
                for (int c = 0; c < 3; ++c) { int r = tris[f + c]; if (!mine[r] && !seen[r]) { seen[r] = true; still.Add(r * 3); } }
            }
            float[] part = new float[skin.Rows.Length];
            for (int q = 0; q < part.Length; ++q)
            {
                int a = skin.Rows[q] * 3; float best = 1f;
                foreach (int b in still) { float x = bind[a] - bind[b], y = bind[a + 1] - bind[b + 1], z = bind[a + 2] - bind[b + 2], w = bind[b + 1] < KneeBelow ? knee : touch ? Math.Max(1e-4f, width * Math.Max(0f, Math.Min(1f, (bind[b + 2] + .06f) / .03f))) : width, d = (x * x + y * y + z * z) / (w * w); if (d < best) best = d; }
                float t = (float)Math.Sqrt(best); part[q] = Math.Min(touch ? 1f : skin.Take[q], t * t * (3f - 2f * t));
            }
            return part;
        }

        // The step before is always finished first: its state is what this one starts from.
        internal void Begin(Job job)
        {
            if (current != null) current.Solved.WaitOne(); if (disposed) return;
            current = job; job.Done.Reset(); job.Solved.Reset(); go.Set();
        }
        internal static void Wait(Job job) { job.Done.WaitOne(); }
        void Loop()
        {
            while (true)
            {
                go.WaitOne(); if (disposed) { skinFree.WaitOne(500); skinGo.Set(); solver.Dispose(); pool.Dispose(); return; }
                Job job = current; long started = System.Diagnostics.Stopwatch.GetTimestamp(); job.Failure = null;
                try { Step(job); } catch (Exception error) { solver.Reset(); jiggle.Reset(); calm = solveRests = false; job.Failure = error.GetType().Name + ": " + error.Message; }
                job.SolveMs = Since(started);
                skinFree.WaitOne(); // the skin of the step before
                if (skinFailed) { skinFailed = false; solver.Reset(); jiggle.Reset(); calm = false; }
                behindWas = behindNow;
                if (!Overlap) { Finish(job); skinFree.Set(); job.Solved.Set(); continue; }
                if (skinThread == null) { skinThread = new Thread(SkinLoop); skinThread.IsBackground = true; skinThread.Name = "Soft body lower skin"; skinThread.Start(); }
                drawing = job; skinGo.Set(); job.Solved.Set();
            }
        }
        // The skin of one step is drawn while the next is solved: it takes a third to half of a step with something touching.
        internal static bool Overlap = Environment.ProcessorCount >= 6; volatile bool skinFailed, behindNow; bool behindWas;
        static float Since(long started) { return (float)((System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000.0 / System.Diagnostics.Stopwatch.Frequency); }
        void SkinLoop() { while (true) { skinGo.WaitOne(); if (disposed) { skinFree.Set(); return; } Finish(drawing); skinFree.Set(); } }
        void Finish(Job job)
        {
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            if (job.Failure == null) try { Draw(job); } catch (Exception error) { skinFailed = true; job.Failure = error.GetType().Name + ": " + error.Message; }
            if (job.Failure != null) { waves.Reset(); Still(); resting = false; }
            job.Milliseconds = job.SolveMs + Since(started); job.Input = null; job.Done.Set();
        }
        public void Dispose() { if (current != null) current.Done.WaitOne(500); disposed = true; go.Set(); thread.Join(500); }

        void Step(Job job)
        {
            C2DeformationInput input = job.Input; SBSettings settings = input.Settings; float[] native = input.RenderNativeWorldPositions ?? input.NativeWorldPositions;
            if (native == null || native.Length != renderRows * 3 || input.BoneMatrices == null || !rig.Pose(input.BoneMatrices, pose)) throw new InvalidOperationException("the pose does not fit");
            if (job.Reset) { solver.Reset(); jiggle.Reset(); lastTime = double.NaN; solveRests = calm = behindWas = false; alone = 0f; }
            colliders = job.Colliders; if (behindWas) calm = false;
            float dt = double.IsNaN(lastTime) ? input.Dt : (float)(input.Time - lastTime); lastTime = input.Time;
            if (!(dt >= 0) || float.IsInfinity(dt)) { solver.Reset(); dt = input.Dt; }
            C2LowerJiggle.Part butt = PartOf(settings, SB.Butt), thigh = PartOf(settings, SB.Thighs);
            if (!job.Paused) jiggle.Advance(pose, dt, butt, thigh, calm || !solved ? null : solver.Positions, refs);
            for (int i = 0; i < refs.Length; ++i) refs[i] = pose[i] + jiggle.Shift[i];
            C2FastSoftParams p = parameters; Tune(p, butt, thigh);
            p.GoalDampingRatio = Settling; p.Support = Support; p.CoreSupport = Core; p.DampingRate = Damping; p.BulkFreedom = Bulk;
            p.VolumeStiffness = VolumeStiffness; p.MaxDeviation = Deepest; p.GravityScale = 0f; p.DeformationOnly = true; p.Separation = settings.On(SB.Separation);
            p.PropGrip = settings[SB.PropGrip]; p.SmoothFolds = settings.On(SB.SmoothDents);
            p.SubstepHz = SubstepHz; p.MostSubsteps = MostSubsteps; p.Halves = Halves; p.Friction = C2FastSoftBackend.Friction; p.SkinMargin = C2FastSoftBackend.SkinMargin;
            shapes.Build(colliders, settings, refs, Deepest + .03f, input.CollisionSnapshot, input.LowerCapsules, input.LowerCapsuleEnds, input.LowerCapsuleWide, input.LowerCapsuleCount);
            bool near = shapes.Pending != 0 || nearness.Near(colliders, refs, WakeNear); alone = near || solver.LastContacts != 0 ? 0f : alone + dt;
            // While she keeps moving, the swinging flesh never comes to rest: the time alone counts too.
            job.Idle = SkipIdle && (calm || alone > Free) && !job.Paused && !near;
            if (job.Idle) { solver.Skip(refs, colliders); solved = false; calm = true; }
            else
            {
                solver.Step(refs, dt, p, colliders, job.Paused); solved = true;
                if (!job.Paused)
                {
                    float away, speed; solver.Settledness(out away, out speed);
                    calm = solver.LastContacts == 0 && away < C2FastSoftBackend.RestDistance && speed < C2FastSoftBackend.RestSpeed;
                }
                solver.CopySkin(job.State);
            }
            job.Contacts = solver.LastContacts; job.Calm = calm; job.Dt = dt; job.Butt = butt; job.Thigh = thigh; job.JiggleRests = jiggle.Resting; job.Kicked = jiggle.Kicked; solveRests = calm && jiggle.Resting;
            if (job.Refs == null) { job.Refs = new float[refs.Length]; job.Shift = new float[refs.Length]; job.Kick = new float[jiggle.Kick.Length]; }
            Array.Copy(refs, job.Refs, refs.Length); Array.Copy(jiggle.Shift, job.Shift, job.Shift.Length); if (job.Kicked) Array.Copy(jiggle.Kick, job.Kick, job.Kick.Length);
        }
        // The drawn skin: the body's own pose, the jiggle, and what the tissue under each row moved.
        // Reads of the solve only what the job carries.
        void Draw(Job job)
        {
            C2DeformationInput input = job.Input; SBSettings settings = input.Settings; float[] native = input.RenderNativeWorldPositions ?? input.NativeWorldPositions; C2LowerJiggle.Part butt = job.Butt, thigh = job.Thigh; float dt = job.Dt;
            if (job.Reset) { Still(); waves.Reset(); resting = false; behindNow = false; wasTouched = 0; }
            drawn = job; solver.Skin = job.State; C2FastColliders c = job.Colliders; int[] rows = skin.Rows; Reaches(thigh.Reach); Takes(butt.On, thigh.On);
            if (soft == null) soft = new float[renderRows * 3]; Array.Copy(native, soft, soft.Length); if (job.Skin == null) job.Skin = new float[renderRows * 3];
            if (C2Vectors.On && blendBlocks == null) blendBlocks = new C2SkinLanes.Blocks(rows.Length, blendStart, blendPoint); if (swingBody == null) { swingBody = SwingRows; tissueBody = TissueRows; }
            if (!job.JiggleRests) { if (C2Vectors.On) C2SkinLanes.Blend(rows, blendStart, blendPoint, blendPart, job.Shift, null, swing, null, soft, soft, true, blendBlocks, ref blendRoom); else pool.For(rows.Length, 512, swingBody); }
            if (job.Idle)
            {
                float part = (float)Math.Exp(-dt / Fade), left = 0f;
                for (int q = 0; q < rows.Length; ++q)
                {
                    int i = rows[q] * 3, a = q * 3; float x0 = 0f, y0 = 0f, z0 = 0f;
                    if (shown != null) { x0 = shown[a] *= part; y0 = shown[a + 1] *= part; z0 = shown[a + 2] *= part; left = Math.Max(left, x0 * x0 + y0 * y0 + z0 * z0); }
                    job.Skin[i] = soft[i] + x0; job.Skin[i + 1] = soft[i + 1] + y0; job.Skin[i + 2] = soft[i + 2] + z0;
                }
                Wave(job, null); if (!job.JiggleRests || !waves.Resting) smoother.Limit(job.Skin, native); if (left < 1e-5f * 1e-5f) Still(); resting = job.JiggleRests && waves.Resting && left < 1e-5f * 1e-5f; behindNow = false;
                return;
            }
            float[] o = job.Skin; if (C2Vectors.On) C2SkinLanes.Blend(rows, blendStart, blendPoint, blendPart, job.State.Points, job.Refs, skin.Take, takes, soft, o, false, blendBlocks, ref blendRoom); else pool.For(rows.Length, 512, tissueBody); normals.Begin(soft); solver.Normal = C2SkinNormals.Use ? normals : null;
            if (job.Paused) return; bool pushed = false; // the skin alone can meet an object the tissue does not feel (put down inside it): smoothed all the same
            if (c.CapsuleCount + c.SdfCount > 0)
            {
                onlyButt = butt.On && !thigh.On; onlyThigh = thigh.On && !butt.On; if (tissue == null) tissue = new float[rows.Length * 3]; for (int q = 0; q < rows.Length; ++q) { int i = rows[q] * 3, a = q * 3; tissue[a] = o[i]; tissue[a + 1] = o[i + 1]; tissue[a + 2] = o[i + 2]; }
                Push(o, rows, skin.Node, rows.Length);
                for (int q = 0; q < rows.Length && !pushed; ++q) { int i = rows[q] * 3, a = q * 3; pushed = o[i] != tissue[a] || o[i + 1] != tissue[a + 1] || o[i + 2] != tissue[a + 2]; }
                // The breasts' own dent spread: rows around each pushed row go in with it, a share fading over a reach that grows with the push
                float spread = (butt.On && thigh.On) ? (butt.Spread + thigh.Spread) * .5f : butt.On ? butt.Spread : thigh.Spread;
                if (pushed && BreastSpread && spread > 0f)
                {
                    if (dentSpread == null) { dentSpread = new C2DentSpread(rows); tissueSkin = new float[renderRows * 3]; }
                    for (int q = 0; q < rows.Length; ++q) { int i = rows[q] * 3, a = q * 3; tissueSkin[i] = tissue[a]; tissueSkin[i + 1] = tissue[a + 1]; tissueSkin[i + 2] = tissue[a + 2]; }
                    dentSpread.Pool = pool; dentSpread.Apply(tissueSkin, o, spread, null);
                }
                if (settings.On(SB.SmoothDents)) smoother.Apply(o, soft, rowNodes, push, SmoothPasses);
            }
            behindNow = false; if (Steady) Calm(o, soft, job.Contacts == 0);
            Wave(job, job.State.Points); if (job.Contacts > 0 || pushed || wasTouched > 0) { smoother.Settle(o, native, rowNodes, push, Rounds, RoundPasses, LastPasses, pool); if (EndPushed > 0 && c.CapsuleCount + c.SdfCount > 0) { if (endPush == null) endPush = EndPush; smoother.Apply(o, soft, rowNodes, endPush, EndPushed); } Ease(o); } else if (!job.JiggleRests || !waves.Resting) smoother.Limit(o, native);
            wasTouched = job.Contacts > 0 || pushed ? 30 : Math.Max(0, wasTouched - 1);
            resting = job.Calm && !behindNow && job.JiggleRests && waves.Resting;
        }
        C2SkinLanes.Blocks blendBlocks; float[] blendRoom; C2WorkerPool.Body swingBody, tissueBody; Job drawn; float[] tissue, tissueSkin; C2DentSpread dentSpread; internal static bool BreastSpread = true; internal static int EndPushed = 6; // the breasts' Smooth dents again after settling: smoothing must not carry skin back into a finger
        // The rows between from and to: the skin with the jiggle (soft), and with what the tissue moved as well.
        void SwingRows(int from, int to, int chunk)
        {
            int[] rows = skin.Rows; float[] shift = drawn.Shift;
            for (int q = from; q < to; ++q)
            {
                float mx = 0f, my = 0f, mz = 0f, on = swing[q]; int r = rows[q] * 3; if (on <= 0f) continue;
                for (int k = blendStart[q]; k < blendStart[q + 1]; ++k) { int a = blendPoint[k] * 3; float w = blendPart[k]; mx += w * shift[a]; my += w * shift[a + 1]; mz += w * shift[a + 2]; }
                soft[r] += on * mx; soft[r + 1] += on * my; soft[r + 2] += on * mz;
            }
        }
        void TissueRows(int from, int to, int chunk)
        {
            int[] rows = skin.Rows; float[] take = skin.Take, o = drawn.Skin, x = drawn.State.Points, refs = drawn.Refs;
            for (int q = from; q < to; ++q)
            {
                int r = rows[q] * 3; float on = take[q] * takes[rows[q]], mx = 0f, my = 0f, mz = 0f;
                for (int k = blendStart[q]; k < blendStart[q + 1]; ++k) { int a = blendPoint[k] * 3; float w = blendPart[k]; mx += w * (x[a] - refs[a]); my += w * (x[a + 1] - refs[a + 1]); mz += w * (x[a + 2] - refs[a + 2]); }
                o[r] = soft[r] + on * mx; o[r + 1] = soft[r + 1] + on * my; o[r + 2] = soft[r + 2] + on * mz;
            }
        }
        void Wave(Job job, float[] solved)
        {
            float[] o = job.Skin; waves.Advance(job.Refs, solved, o, soft, skin.Rows, skin.Node, job.Kicked ? job.Kick : null, solved != null && job.Contacts > 0, job.Dt, job.Butt, job.Thigh); if (waves.Resting) return;
            for (int q = 0; q < wavePart.Length; ++q) wavePart[q] = waveTake[q] * takes[skin.Rows[q]];
            waves.Show(o, soft, skin.Rows, blendStart, blendPoint, blendPart, wavePart, pool);
        }
        // How far the skin blends the volume's points (metres), and how it is smoothed while something touches it: C2SkinSmooth.Settle.
        internal static float BlendReach = .025f; internal static int Rounds = 3, RoundPasses = 6, LastPasses = 12;
        readonly C2WorkerPool pool = new C2WorkerPool(Math.Min(Overlap ? 1 : 2, C2WorkerPool.Threads), "Soft body lower worker "); readonly int[] blendStart, blendPoint; readonly float[] blendPart; int wasTouched;
        // With only one of the two on, its softness fades out over the other's skin: FadeOver metres from the fold (.88 m in the bind pose).
        internal static float FadeOver = .16f; int takesFor = -1;
        void Takes(bool butt, bool thigh)
        {
            int now = (butt ? 1 : 0) + (thigh ? 2 : 0); if (now == takesFor) return; takesFor = now;
            for (int q = 0; q < rowHeight.Length; ++q)
            { float t = now == 0 ? 0f : now == 3 ? 1f : butt ? 1f + (rowHeight[q] - .89f) / FadeOver : 1f - (rowHeight[q] - .86f) / FadeOver; t = Math.Max(0f, Math.Min(1f, t)); takes[skin.Rows[q]] = t * t * (3f - 2f * t); }
        }
        bool onlyButt, onlyThigh; float[] unpushed; readonly float[] takes, rowHeight; // takes: by drawn row, how much of it is soft now
        bool solved; // the solver has a step to read
        static C2LowerJiggle.Part PartOf(SBSettings s, SB first)
        {
            int f = (int)first; return new C2LowerJiggle.Part { On = s.On(first), Firm = s[(SB)(f + 1)], Hold = s[(SB)(f + 2)], Jiggle = s[(SB)(f + 3)], Speed = s[(SB)(f + 4)],
                Settling = s[(SB)(f + 5)], Ripple = s[(SB)(f + 6)], Touch = s[(SB)(f + 7)], Reach = s[SB.ThighsReach], Spread = s[(SB)(f + 8)] };
        }
        // Firmness 1 is Elasticity, Shape hold 1 is Frequency; the solver gets their middle and each point its share of it.
        C2LowerJiggle.Part buttWas, thighWas;
        void Tune(C2FastSoftParams p, C2LowerJiggle.Part butt, C2LowerJiggle.Part thigh)
        {
            float firm = (butt.Firm + thigh.Firm) * .5f, hold = (butt.Hold + thigh.Hold) * .5f; p.Elasticity = Elasticity * firm; p.GoalFrequency = Frequency * hold;
            if (butt.Firm == buttWas.Firm && butt.Hold == buttWas.Hold && thigh.Firm == thighWas.Firm && thigh.Hold == thighWas.Hold) return; buttWas = butt; thighWas = thigh;
            for (int i = 0; i < p.GoalWeights.Length; ++i)
            { float b = jiggle.Butt[i]; p.ElasticityWeights[i] = (b * butt.Firm + (1f - b) * thigh.Firm) / firm; p.GoalWeights[i] = (b * butt.Hold + (1f - b) * thigh.Hold) / hold; }
        }
        // A pressed row can jump back and forth between two places that fit it as well. The more often a
        // row turns round, the smaller the part of the way it goes, until it stays between the two; one
        // that keeps going the same way follows fully, and so does all of it soon after nothing touches.
        internal static bool Steady = true; internal static float Slowest = .03f, Regain = 1.1f;
        float[] shown, way, pace; // per row: its move off the pose as drawn, the last way it wanted to go, the part of the way it goes
        void Calm(float[] o, float[] native, bool free)
        {
            int[] rows = skin.Rows; if (shown == null) { shown = new float[rows.Length * 3]; way = new float[rows.Length * 3]; pace = new float[rows.Length]; Still(); }
            float behind = 0f;
            for (int q = 0; q < rows.Length; ++q)
            {
                int i = rows[q] * 3, a = q * 3; float x = o[i] - native[i] - shown[a], y = o[i + 1] - native[i + 1] - shown[a + 1], z = o[i + 2] - native[i + 2] - shown[a + 2], d = x * x + y * y + z * z, part = pace[q];
                if (d < 5e-5f * 5e-5f) part = Math.Min(1f, part * Regain); // standing still for a step is no proof
                else if (free) part = Math.Min(1f, part * 2f);
                else if (x * way[a] + y * way[a + 1] + z * way[a + 2] < 0f) part = Math.Max(Slowest, part * .5f);
                else part = Math.Min(1f, part * Regain);
                pace[q] = part; way[a] = x; way[a + 1] = y; way[a + 2] = z;
                behind = Math.Max(behind, (1f - part) * (1f - part) * d);
                shown[a] += part * x; shown[a + 1] += part * y; shown[a + 2] += part * z;
                o[i] = native[i] + shown[a]; o[i + 1] = native[i + 1] + shown[a + 1]; o[i + 2] = native[i + 2] + shown[a + 2];
            }
            if (behind > C2FastSoftBackend.RestDistance * C2FastSoftBackend.RestDistance) behindNow = true;
        }
        void Still() { if (shown == null) return; Array.Clear(shown, 0, shown.Length); Array.Clear(way, 0, way.Length); for (int q = 0; q < pace.Length; ++q) pace[q] = 1f; }
        // As the breasts' detailed fingers on a coarse mesh (C2FingerSkin.SinkMax): rows about a finger's width apart cannot follow its
        // round underside, so after settling they may stay up to EndInside in it; the skin closes over the pit instead of creasing.
        internal static float EndInside = .002f; C2SkinSmooth.Projector endPush; float pushInside;
        void EndPush(float[] o, int[] ids, int[] nodes, int count) { pushInside = EndInside; Push(o, ids, nodes, count); pushInside = 0f; }
        void Push(float[] o, int[] ids, int[] nodes, int count)
        {
            float margin = Math.Max(0f, C2FastSoftBackend.SkinMargin) * .5f - pushInside;
            bool some = onlyButt || onlyThigh; // a part that is off is pushed less and less away from the one that is on: a border would tear the skin
            if (some) { if (unpushed == null) unpushed = new float[renderRows * 3]; for (int q = 0; q < count; ++q) { int i = ids[q] * 3; unpushed[i] = o[i]; unpushed[i + 1] = o[i + 1]; unpushed[i + 2] = o[i + 2]; } }
            if (drawn.Colliders.SdfCount > 0) solver.ProjectSkinOnSdfs(o, ids, nodes, drawn.Colliders, margin, count);
            if (drawn.Colliders.CapsuleCount > 0 && C2FastSoftSolver.CapsuleOneSided) solver.ProjectSkinOnCapsules(o, ids, nodes, drawn.Colliders, margin, count);
            if (some) for (int q = 0; q < count; ++q) { int i = ids[q] * 3; float on = takes[ids[q]]; o[i] = unpushed[i] + on * (o[i] - unpushed[i]); o[i + 1] = unpushed[i + 1] + on * (o[i + 1] - unpushed[i + 1]); o[i + 2] = unpushed[i + 2] + on * (o[i + 2] - unpushed[i + 2]); }
        }
        // For Inspection: how far each point is off the pose, with the jiggle; and the pose itself (any thread).
        internal bool PoseInto(float[] bones, float[] to) { return rig.Pose(bones, to); }
        internal void Inspected(Job job, C2DeformationDebugFrame f)
        {
            if (f.Lower == null) f.Lower = new float[job.Shift.Length]; Array.Copy(job.Shift, f.Lower, f.Lower.Length); if (!job.Idle) { float[] at = job.State.Points, from = job.Refs; for (int i = 0; i < from.Length; ++i) f.Lower[i] += at[i] - from[i]; }
            volume.Parts(job.Butt.On, job.Thigh.On, out f.LowerFaces, out f.LowerPins);
        }
        internal void CopyInto(Job job, float[] output)
        { foreach (int r in skin.Rows) { int i = r * 3; output[i] = job.Skin[i]; output[i + 1] = job.Skin[i + 1]; output[i + 2] = job.Skin[i + 2]; } }
    }
}
