using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace StudioSoftBody
{
    // One main-thread capture phase for the active cohort. All numeric arrays
    // handed to RegisterOwner/PublishExternal are immutable ownership transfers;
    // neither this broker nor any receiver may write them after publication.
    // Renderer ownership survives frame expiry, so missing publications cannot
    // turn a private deformed clone into a native BakeMesh reference.
    // Builds an owned renderer's numeric snapshot on demand. Only another
    // soft-body actor reads it, so a single-actor scene never pays for the
    // full-body copy (two 9k-vertex arrays plus a filtered triangle list per
    // frame, ~400 KB of garbage). Build runs in the same sealed frame, before
    // any display publication, and must see the state registered this frame.
    internal interface IC2OwnedCaptureSource
    {
        bool Build(out float[] nativeWorld, out int[] sourceTriangles, out int[] simulatedSourceIds,
            out float[] displayWorld, out string reason);
    }

    internal static class C2SharedSceneCapture
    {
        private sealed class ActorOwner
        {
            internal int Slot, ActorId, MarkFrame;
            internal Transform Root;
        }
        private sealed class OwnedRenderer
        {
            internal int Slot, ActorId, RendererId, MeshId, MarkFrame, CaptureFrame = -1;
            internal Transform Root;
            internal C2CharacterContactMesh Snapshot;
            internal Bounds Bounds;
            internal float[] NativeWorld;
            internal IC2OwnedCaptureSource Source;
            internal string Failure = "owned renderer has no current native publication";
        }
        private sealed class ExternalFrame
        {
            internal int MeshId;
            internal C2CharacterContactMesh Snapshot;
            internal string Failure;
        }
        private static readonly Dictionary<int, OwnedRenderer> owned = new Dictionary<int, OwnedRenderer>();
        private static readonly Dictionary<int, ExternalFrame> external = new Dictionary<int, ExternalFrame>();
        private static readonly ActorOwner[] actors = new ActorOwner[2];
        private static int threadId, frame = -1;
        private static bool active, sealedFrame;
        private static long ownedReads, externalReads, externalCopies;
        internal static bool Active { get { return active; } }
        internal static int Frame { get { return frame; } }

        private static void RequireThread()
        {
            if (threadId != 0 && threadId != Thread.CurrentThread.ManagedThreadId)
                throw new InvalidOperationException("shared scene capture requires its owning main thread");
        }
        internal static void BeginFrame(int unityFrame)
        {
            RequireThread();
            if (unityFrame < 0) throw new ArgumentOutOfRangeException("unityFrame");
            if (active && frame == unityFrame) throw new InvalidOperationException("shared scene frame has already begun");
            if (threadId == 0) threadId = Thread.CurrentThread.ManagedThreadId;
            frame = unityFrame; active = true; sealedFrame = false; external.Clear();
            foreach (OwnedRenderer row in owned.Values)
            { row.MarkFrame = -1; row.CaptureFrame = -1; row.Snapshot = null; row.NativeWorld = null; row.Source = null; row.Failure = "owned renderer has no current native publication"; }
            for (int i = 0; i < actors.Length; ++i) if (actors[i] != null) actors[i].MarkFrame = -1;
        }
        internal static void MarkOwnedActor(int slot, int actorId, Transform root)
        {
            RequireRegistration();
            if (slot < 0 || slot >= actors.Length || actorId < 0 || ReferenceEquals(root, null))
                throw new InvalidOperationException("invalid active actor ownership");
            ActorOwner other = actors[1 - slot];
            if (other != null && other.MarkFrame == frame && (other.ActorId == actorId || ReferenceEquals(other.Root, root)))
                throw new InvalidOperationException("one actor cannot own two cohort slots");
            actors[slot] = new ActorOwner { Slot = slot, ActorId = actorId, Root = root, MarkFrame = frame };
        }
        internal static void MarkOwnedRenderer(int slot, int actorId, Transform root, int rendererId, int sourceMeshId)
        {
            RequireRegistration();
            MarkOwnedActor(slot, actorId, root);
            OwnedRenderer row;
            if (owned.TryGetValue(rendererId, out row))
            {
                if (row.Slot != slot || row.ActorId != actorId || !ReferenceEquals(row.Root, root))
                    throw new InvalidOperationException("renderer ownership changed without release");
            }
            else { row = new OwnedRenderer(); owned.Add(rendererId, row); }
            row.Slot = slot; row.ActorId = actorId; row.Root = root; row.RendererId = rendererId;
            row.MeshId = sourceMeshId; row.MarkFrame = frame; row.CaptureFrame = -1;
            row.Snapshot = null; row.NativeWorld = null; row.Source = null;
            row.Failure = "owned renderer has no current native publication";
        }
        internal static void RegisterOwner(int slot, int actorId, Transform root, int rendererId, int sourceMeshId,
            float[] nativeWorldVertices, int[] originalTriangles, int[] simulatedSourceVertexIds,
            float[] acceptedDisplayWorldVertices)
        {
            RequireRegistration();
            OwnedRenderer row;
            if (!owned.TryGetValue(rendererId, out row) || row.MarkFrame != frame || row.Slot != slot ||
                row.ActorId != actorId || row.MeshId != sourceMeshId || !ReferenceEquals(row.Root, root))
                throw new InvalidOperationException("renderer must be marked before native capture");
            try
            {
                Bounds bounds;
                C2CharacterContactMesh snapshot = CreateOwnedSnapshot(slot, actorId, rendererId, sourceMeshId,
                    nativeWorldVertices, originalTriangles, simulatedSourceVertexIds, acceptedDisplayWorldVertices, out bounds);
                row.Snapshot = snapshot; row.Bounds = bounds; row.NativeWorld = nativeWorldVertices;
                row.CaptureFrame = frame; row.Failure = "";
            }
            catch (Exception error)
            {
                row.CaptureFrame = -1; row.Snapshot = null; row.NativeWorld = null;
                row.Failure = "owned renderer capture incomplete: " + error.Message;
                throw;
            }
        }
        // Deferred registration: the snapshot is built by the first reader.
        internal static void RegisterOwner(int slot, int actorId, Transform root, int rendererId, int sourceMeshId,
            IC2OwnedCaptureSource source)
        {
            RequireRegistration();
            OwnedRenderer row;
            if (source == null || !owned.TryGetValue(rendererId, out row) || row.MarkFrame != frame || row.Slot != slot ||
                row.ActorId != actorId || row.MeshId != sourceMeshId || !ReferenceEquals(row.Root, root))
                throw new InvalidOperationException("renderer must be marked before native capture");
            row.Snapshot = null; row.NativeWorld = null; row.Source = source;
            row.CaptureFrame = frame; row.Failure = "";
        }
        private static void BuildDeferred(OwnedRenderer row)
        {
            IC2OwnedCaptureSource source = row.Source; row.Source = null;
            try
            {
                float[] native, displayed; int[] triangles, simulated; string reason;
                if (!source.Build(out native, out triangles, out simulated, out displayed, out reason))
                    throw new InvalidOperationException(reason);
                Bounds bounds;
                row.Snapshot = CreateOwnedSnapshot(row.Slot, row.ActorId, row.RendererId, row.MeshId,
                    native, triangles, simulated, displayed, out bounds);
                row.Bounds = bounds; row.NativeWorld = native;
            }
            catch (Exception error)
            {
                row.CaptureFrame = -1; row.Snapshot = null; row.NativeWorld = null;
                row.Failure = "owned renderer capture incomplete: " + error.Message;
            }
        }
        internal static void SealFrame()
        { RequireThread(); if (!active) throw new InvalidOperationException("shared scene capture is inactive"); sealedFrame = true; }
        private static void RequireRegistration()
        {
            RequireThread();
            if (!active || sealedFrame) throw new InvalidOperationException("shared scene owner registration is outside the native capture phase");
        }
        internal static void ForgetOwnedRenderer(int rendererId)
        { RequireThread(); owned.Remove(rendererId); external.Remove(rendererId); }
        internal static void Disable()
        {
            RequireThread(); active = sealedFrame = false; frame = -1; owned.Clear(); external.Clear();
            for (int i = 0; i < actors.Length; ++i) actors[i] = null;
        }
        internal static int GetOwnerSlot(int actorId, Transform root)
        {
            if (!active) return -1;
            RequireThread();
            for (int i = 0; i < actors.Length; ++i)
            {
                ActorOwner row = actors[i];
                if (row != null && row.MarkFrame == frame && row.ActorId == actorId && ReferenceEquals(row.Root, root)) return row.Slot;
            }
            return -1;
        }
        // true means owned/handled, including failure. A null snapshot with an
        // empty reason is a complete omission: every triangle belongs to the
        // joint simulated domain, so no kinematic body triangles remain.
        internal static bool TryGetOwned(int rendererId, int unityFrame, out C2CharacterContactMesh snapshot,
            out Bounds worldBounds, out string reason)
        {
            snapshot = null; worldBounds = new Bounds(); reason = "";
            if (!active) return false;
            RequireThread();
            OwnedRenderer row;
            if (!owned.TryGetValue(rendererId, out row)) return false;
            ownedReads++;
            if (!sealedFrame || unityFrame != frame || row.MarkFrame != frame || row.CaptureFrame != frame)
            { reason = row.Failure.Length == 0 ? "owned renderer has no coherent current-frame publication" : row.Failure; return true; }
            if (GetOwnerSlot(row.ActorId, row.Root) != row.Slot)
            { reason = "owned renderer actor membership is not current"; return true; }
            if (row.Source != null)
            {
                BuildDeferred(row);
                if (row.CaptureFrame != frame) { reason = row.Failure; return true; }
            }
            snapshot = row.Snapshot; worldBounds = row.Bounds;
            return true;
        }
        // Active phase failures are handled and never authorize a fallback
        // bake. Successes/failures are shared for this Unity frame only.
        internal static bool TryGetExternal(int rendererId, int meshId, int unityFrame,
            out C2CharacterContactMesh snapshot, out string reason)
        {
            snapshot = null; reason = "";
            if (!active) return false;
            RequireThread();
            if (!sealedFrame || unityFrame != frame) { reason = "shared scene capture is not sealed for this frame"; return true; }
            if (owned.ContainsKey(rendererId)) { reason = "owned private renderer cannot use an external bake fallback"; return true; }
            ExternalFrame row;
            if (!external.TryGetValue(rendererId, out row)) return false;
            externalReads++;
            if (row.MeshId != meshId) { reason = "external mesh identity changed during the shared frame"; return true; }
            snapshot = row.Snapshot; reason = row.Failure;
            return true;
        }
        internal static void PublishExternal(int rendererId, int meshId, int unityFrame,
            C2CharacterContactMesh snapshot, string reason)
        {
            RequireThread();
            if (!active || !sealedFrame || unityFrame != frame || owned.ContainsKey(rendererId))
                throw new InvalidOperationException("external publication is outside the coherent scene capture phase");
            if (external.ContainsKey(rendererId)) throw new InvalidOperationException("external renderer was already captured this frame");
            if (snapshot == null && String.IsNullOrEmpty(reason)) throw new InvalidOperationException("missing external geometry requires an exclusion reason");
            if (snapshot != null && (snapshot.RendererId != rendererId || snapshot.MeshId != meshId || snapshot.SharedOwned))
                throw new InvalidOperationException("external numeric snapshot identity does not match its source");
            external.Add(rendererId, new ExternalFrame { MeshId = meshId, Snapshot = snapshot, Failure = reason ?? "" });
            externalCopies++;
        }
        internal static string PerformanceJson()
        {
            int published = 0;
            foreach (OwnedRenderer row in owned.Values) if (row.CaptureFrame == frame && row.MarkFrame == frame) published++;
            return "{\"active\":" + (active ? "true" : "false") + ",\"frame\":" + frame +
                ",\"sealed\":" + (sealedFrame ? "true" : "false") + ",\"ownedRenderers\":" + owned.Count +
                ",\"publishedOwnedRenderers\":" + published + ",\"externalCopiesThisFrame\":" + external.Count +
                ",\"ownedReadsTotal\":" + ownedReads + ",\"externalReadsTotal\":" + externalReads +
                ",\"externalCopiesTotal\":" + externalCopies + "}";
        }
        // Pure numeric construction; no source renderer/mesh or Unity query is
        // involved. Null domain means preparation is incomplete, while an
        // explicit empty domain retains all non-simulated body/clothing faces.
        internal static C2CharacterContactMesh CreateOwnedSnapshot(int slot, int actorId, int rendererId, int meshId,
            float[] nativeWorld, int[] sourceTriangles, int[] simulatedSourceIds, float[] displayWorld, out Bounds bounds)
        {
            if (slot < 0 || slot > 1 || actorId < 0) throw new InvalidOperationException("invalid numeric owner metadata");
            if (nativeWorld == null || nativeWorld.Length < 9 || nativeWorld.Length % 3 != 0 ||
                nativeWorld.Length / 3 > C2CharacterContactMeshes.MaxVertices || displayWorld == null || displayWorld.Length != nativeWorld.Length)
                throw new InvalidOperationException("owned native/display vertex layout is incomplete");
            for (int i = 0; i < nativeWorld.Length; ++i)
                if (!Finite(nativeWorld[i]) || !Finite(displayWorld[i])) throw new InvalidOperationException("nonfinite owned native/display vertex");
            int[] bodyTriangles = BodyTriangles(sourceTriangles, simulatedSourceIds, nativeWorld.Length / 3);
            Vector3 first = new Vector3(displayWorld[0], displayWorld[1], displayWorld[2]);
            bounds = new Bounds(first, Vector3.zero);
            for (int i = 0; i < displayWorld.Length; i += 3)
            {
                bounds.Encapsulate(new Vector3(displayWorld[i], displayWorld[i + 1], displayWorld[i + 2]));
                bounds.Encapsulate(new Vector3(nativeWorld[i], nativeWorld[i + 1], nativeWorld[i + 2]));
            }
            if (bodyTriangles.Length == 0) return null;
            return new C2CharacterContactMesh(rendererId, meshId, "active-actor-" + actorId + "/renderer-" + rendererId,
                true, displayWorld, bodyTriangles, Matrix4x4.identity, actorId, slot, true, nativeWorld);
        }
        internal static int[] BodyTriangles(int[] source, int[] simulatedSourceIds, int vertexCount)
        {
            if (source == null || source.Length < 3 || source.Length % 3 != 0 || source.Length / 3 > C2CharacterContactMeshes.MaxCaptureTriangles)
                throw new InvalidOperationException("invalid owned source triangle layout");
            if (simulatedSourceIds == null) throw new InvalidOperationException("simulated source domain is not prepared");
            bool[] simulated = new bool[vertexCount];
            for (int i = 0; i < simulatedSourceIds.Length; ++i)
            {
                int id = simulatedSourceIds[i];
                if (id < 0 || id >= vertexCount) throw new InvalidOperationException("simulated source vertex is outside the native mesh");
                simulated[id] = true;
            }
            int retained = 0;
            for (int i = 0; i < source.Length; i += 3)
            {
                int a = source[i], b = source[i + 1], c = source[i + 2];
                if (a < 0 || b < 0 || c < 0 || a >= vertexCount || b >= vertexCount || c >= vertexCount)
                    throw new InvalidOperationException("owned source triangle index is outside the native mesh");
                if (!simulated[a] && !simulated[b] && !simulated[c]) retained += 3;
            }
            if (retained == source.Length) return source;
            int[] filtered = new int[retained]; int at = 0;
            for (int i = 0; i < source.Length; i += 3)
                if (!simulated[source[i]] && !simulated[source[i + 1]] && !simulated[source[i + 2]])
                { filtered[at++] = source[i]; filtered[at++] = source[i + 1]; filtered[at++] = source[i + 2]; }
            return filtered;
        }
        private static bool Finite(float value) { return !Single.IsNaN(value) && !Single.IsInfinity(value); }
    }
}
