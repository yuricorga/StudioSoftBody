using System;
using System.Collections.Generic;
using UnityEngine;

namespace StudioSoftBody
{
    // The solver's skin thread also prepares what the main thread needs to show a result: each row's
    // movement in the bind pose and the skin's normals, both from the pose the result was made for. A
    // movement and a normal in the bind pose turn with the body, so they fit the pose on screen as they
    // fit their own. The main thread only picks them up. Whatever does not fit (a blend shape changed
    // meanwhile, a bad row) is done on the main thread as before.
    internal sealed partial class C2SoftMeshContact
    {
        internal static bool ReadyOn = true;
        static long readyUsed, readyMissed;

        sealed class ReadySkin
        {
            internal Vector3[] Delta, Normals; internal int[] Rows; internal int Blend; internal bool Ok, NormalsOk, Any;
            internal readonly Lease Shot = new Lease(); internal SurfaceWork Work; internal float[] Native; internal Matrix4x4[] Matrices;
            float[] values; readonly bool[] bad = new bool[C2HostParallel.MaxChunks], any = new bool[C2HostParallel.MaxChunks];
            readonly C2WorkerPool.Body poseRows, moveRows;
            internal ReadySkin(int count)
            {
                Delta = new Vector3[count]; Normals = new Vector3[count]; poseRows = PoseRows; moveRows = MoveRows;
                Shot.World = new Vector3[count]; Shot.AxisX = new Vector3[count]; Shot.AxisY = new Vector3[count]; Shot.AxisZ = new Vector3[count];
            }
            // On the backend's skin thread, before the result is handed over.
            internal void Run(C2DeformationOutput output, C2WorkerPool pool)
            {
                Ok = NormalsOk = Any = false;
                try
                {
                    if (output == null || !output.Supported || output.Values == null || output.Values.Length != Delta.Length * 3 || output.Coordinates != C2DeformationCoordinates.SubmittedWorldPositions || !ReferenceEquals(output.MovableRows, Rows)) return;
                    values = output.Values; Array.Clear(bad, 0, bad.Length); Array.Clear(any, 0, any.Length);
                    int[] skinned = Shot.Surface.Skinned; Work.Pool = pool;
                    Run(pool, skinned.Length, poseRows); Run(pool, Rows.Length, moveRows);
                    for (int c = 0; c < bad.Length; c++) { if (bad[c]) return; Any |= any[c]; }
                    Ok = true; if (!Any) return;
                    Array.Copy(Shot.OriginalNormals, Normals, Normals.Length);
                    NormalsOk = Work.Build(Shot, Shot.Surface, Delta, Normals);
                }
                catch (Exception) { NormalsOk = false; }
                finally { values = null; }
            }
            static void Run(C2WorkerPool pool, int count, C2WorkerPool.Body body) { int chunks = C2HostParallel.ChunkCount(count); if (chunks <= 1) body(0, count, 0); else pool.Run(count, chunks, body); }
            void PoseRows(int start, int end, int chunk)
            {
                int[] skinned = Shot.Surface.Skinned; Vector3[] offset = Shot.Surface.Offset; BoneWeight[] weights = Shot.Weights;
                for (int q = start; q < end; q++)
                {
                    int v = skinned[q], j = v * 3; W12 m; Weighted12(Matrices, weights[v], out m); offset[v] = Vector3.zero;
                    Shot.World[v] = new Vector3(Native[j], Native[j + 1], Native[j + 2]);
                    Shot.AxisX[v] = new Vector3(m.m00, m.m10, m.m20); Shot.AxisY[v] = new Vector3(m.m01, m.m11, m.m21); Shot.AxisZ[v] = new Vector3(m.m02, m.m12, m.m22);
                    if (!Finite(Shot.World[v])) { bad[chunk] = true; return; }
                }
            }
            // The same sums as ConsumeRows.
            void MoveRows(int start, int end, int chunk)
            {
                Vector3[] offset = Shot.Surface.Offset; bool moved = false;
                for (int q = start; q < end; q++)
                {
                    int v = Rows[q], j = v * 3; Vector3 value = new Vector3(values[j], values[j + 1], values[j + 2]), world = value - Shot.World[v], local;
                    if (Finite(value) && world.x == 0f && world.y == 0f && world.z == 0f) { Delta[v] = Vector3.zero; continue; }
                    if (!Finite(value) || !InverseDisplacement(Shot.AxisX[v], Shot.AxisY[v], Shot.AxisZ[v], world, out local) || !Finite(world) || world.sqrMagnitude > MaximumWorldDelta * MaximumWorldDelta) { bad[chunk] = true; return; }
                    Delta[v] = local; offset[v] = world; if (local.x != 0f || local.y != 0f || local.z != 0f) moved = true;
                }
                any[chunk] = moved;
            }
        }

        // Main thread, at Submit: one that is neither shown, waiting to be shown nor at work. Null: not yet known what can move.
        static ReadySkin TakeReady(Lease mesh, Submission submission)
        {
            SurfaceNormals s = mesh.Surface; int count = mesh.World.Length; int[] rows = SparseFor(mesh, count);
            if (!ReadyOn || s == null || rows == null || !ReferenceEquals(s.Rows, rows) || !ReferenceEquals(s.Triangles, mesh.Triangles)) return null;
            if (mesh.Readies == null || !ReferenceEquals(mesh.ReadyOf, s))
            { mesh.Readies = new List<ReadySkin>(); mesh.ReadyOf = s; mesh.ReadySurface = s.Copy(); mesh.ReadyWork = new SurfaceWork(null, true); }
            ReadySkin ready = null;
            for (int i = 0; i < mesh.Readies.Count && ready == null; i++)
            {
                ReadySkin r = mesh.Readies[i]; if (ReferenceEquals(r.Delta, mesh.Pending) || ReferenceEquals(r.Delta, mesh.DisplayedDelta) || ReferenceEquals(r.Normals, mesh.UploadedNormals)) continue;
                bool busy = false; foreach (Submission other in mesh.Submitted.Values) if (ReferenceEquals(other.Ready, r)) busy = true;
                if (!busy) ready = r;
            }
            if (ready == null) { if (mesh.Readies.Count > MaxOutstanding + 2) return null; mesh.Readies.Add(ready = new ReadySkin(count)); }
            Lease shot = ready.Shot; shot.Refinement = mesh.Refinement; shot.Weights = mesh.Weights; shot.OriginalNormals = mesh.OriginalNormals; shot.BlendNormalOffset = mesh.BlendNormalOffset; shot.Surface = mesh.ReadySurface;
            ready.Work = mesh.ReadyWork; ready.Rows = rows; ready.Blend = mesh.BlendRevision; ready.Native = submission.NativeWorld; ready.Matrices = submission.Matrices; ready.Ok = ready.NormalsOk = false;
            return ready;
        }
        // Its thread may still be at work: leave everything to it and start afresh.
        static void DropReady(Lease mesh) { mesh.Readies = null; mesh.ReadyOf = null; mesh.ReadySurface = null; mesh.ReadyWork = null; mesh.PendingReady = null; }

        // The normals for this display if they are known already (null: to be built).
        static Vector3[] KnownNormals(Lease mesh, Vector3[] delta, bool result)
        {
            if (!ReadyOn) return null;
            if (!result) return mesh.Uploaded && ReferenceEquals(delta, mesh.DisplayedDelta) && mesh.NormalBlendRevision == mesh.BlendRevision ? mesh.UploadedNormals : null;
            ReadySkin r = mesh.PendingReady; bool fits = r != null && r.NormalsOk && ReferenceEquals(r.Delta, delta) && r.Blend == mesh.BlendRevision;
            if (fits) readyUsed++; else readyMissed++;
            return fits ? r.Normals : null;
        }

        static Lease showMesh; static Vector3[] showDelta, showVertices; static int[] showRows;
        static readonly int[] showFail = new int[C2HostParallel.MaxChunks]; static readonly bool[] showAny = new bool[C2HostParallel.MaxChunks];
        static readonly C2WorkerPool.Body ShowRows = delegate (int start, int end, int chunk)
        {
            Lease mesh = showMesh; Vector3[] delta = showDelta, vertices = showVertices, original = mesh.OriginalVertices; int[] rows = showRows; bool any = false; float cap = MaximumWorldDelta * MaximumWorldDelta;
            for (int q = start; q < end; q++)
            {
                int v = rows != null ? rows[q] : q; Vector3 d = delta[v], o = original[v], p = new Vector3(o.x + d.x, o.y + d.y, o.z + d.z); vertices[v] = p;
                if (!Finite(p)) { showFail[chunk] = v; return; }
                if (d.x == 0f && d.y == 0f && d.z == 0f) continue; // no movement, whatever the pose
                Vector3 world = Forward(mesh, v, d); any = true;
                if (!Finite(world) || world.sqrMagnitude > cap) { showFail[chunk] = v; return; }
            }
            showAny[chunk] = any;
        };
        // The shown positions; -1, or the first row that cannot be shown.
        static int StageRows(Lease mesh, Vector3[] delta, Vector3[] vertices, int[] rows, out bool any)
        {
            int count = rows != null ? rows.Length : delta.Length, chunks = C2HostParallel.ChunkCount(count), bad = int.MaxValue; any = false;
            for (int c = 0; c < chunks; c++) { showFail[c] = int.MaxValue; showAny[c] = false; }
            showMesh = mesh; showDelta = delta; showVertices = vertices; showRows = rows;
            try { C2HostParallel.For(count, chunks, ShowRows); } finally { showMesh = null; showDelta = showVertices = null; showRows = null; }
            for (int c = 0; c < chunks; c++) { bad = Math.Min(bad, showFail[c]); any |= showAny[c]; }
            return bad == int.MaxValue ? -1 : bad;
        }
    }
}
