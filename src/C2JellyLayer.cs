using System;
using UnityEngine;

namespace StudioSoftBody
{
    // IsvratEverythingJellyPhysic's jiggle under our deformation (see C2JellyCompat). Our
    // physics runs on the still body; once this frame's display is final, the jiggle is added
    // to what the renderer gets. Where our skin is moved (pressed, held, pushed) the jiggle
    // fades out, so a hand keeps what it holds; the rest of the body keeps jiggling.
    internal sealed partial class C2SoftMeshContact
    {
        // Displayed skin motion, in metres, at which the jiggle is halved (a tenth at 3x).
        const float JiggleFade = .002f;

        int jiggleFrame = -1;
        // Once per frame, after the display for the frame is final (SBPlugin, every path).
        internal void LayerJiggle()
        {
            if (disposed || jiggleFrame == Time.frameCount) { EndWall(); return; }
            jiggleFrame = Time.frameCount; long lap = 0; Clock(ref lap); bool jelly = false;
            for (int m = 0; m < meshes.Count; m++) if (meshes[m].JiggleShown || Active(meshes[m]) && C2JellyCompat.For(meshes[m].Skin) != null) jelly = true;
            // What does not need the wall goes first: it is being worked out beside this (HoldSkin). A skirt hangs over skin that jiggles too.
            if (!jelly) { SendNormals(); Lap(ref lap, 11); LayerGarments(); LaySkirts(); Lap(ref lap, 12); }
            EndWall(); Lap(ref lap, 13);
            for (int m = 0; m < meshes.Count; m++)
            {
                Lease mesh = meshes[m];
                if (!Active(mesh)) { mesh.JiggleShown = false; continue; }
                LayerJiggle(mesh);
            }
            Lap(ref lap, 11); if (jelly) { LayerGarments(); LaySkirts(); Lap(ref lap, 12); }
            Inspect();
        }
        void LayerGarments() { for (int i = 0; i < garments.Count; i++) LayerJiggle(garments[i]); }
        void SendNormals()
        {
            for (int m = 0; m < meshes.Count; m++) { Lease mesh = meshes[m]; if (mesh.LateNormals != null && Active(mesh)) mesh.Clone.normals = mesh.LateNormals; mesh.LateNormals = null; }
        }

        static bool Walled(Lease mesh) { return mesh.WallOn && mesh.Uploaded && mesh.WallPush != null && mesh.Vertices != null && mesh.WallPush.Length == mesh.Vertices.Length; }

        static float Fade(Vector3 moved)
        {
            float s = moved.sqrMagnitude / (JiggleFade * JiggleFade);
            return s <= 0f ? 1f : 1f / (1f + s);
        }

        void LayerJiggle(Lease mesh)
        {
            C2JellyCompat.Jiggle j = C2JellyCompat.For(mesh.Skin);
            Vector3[] shown = mesh.Vertices, shownNormals = mesh.UploadedNormals;
            int source = mesh.SourceVertices != null ? mesh.SourceVertices.Length : 0;
            C2RefinedRenderLayout layout = mesh.Refinement;
            if (j == null || j.Offset.Length != source || shown == null || shownNormals == null || shown.Length != shownNormals.Length ||
                (layout != null && layout.SourceCount != source))
            {
                if (Walled(mesh))
                {
                    if (!mesh.Reuploaded && !mesh.WallNew && !mesh.JiggleShown) return;
                    int count = shown.Length; if (mesh.JiggleV == null || mesh.JiggleV.Length != count) { mesh.JiggleV = new Vector3[count]; mesh.JiggleN = new Vector3[count]; }
                    Array.Copy(shown, mesh.JiggleV, count); for (int i = 0; i < mesh.WallRows.Length; i++) { int r = mesh.WallRows[i]; mesh.JiggleV[r] = shown[r] + mesh.WallPush[r]; }
                    UploadMeshBuffers(mesh, mesh.JiggleV, mesh.JiggleShown || mesh.LateNormals != null ? shownNormals : null);
                    mesh.JiggleShown = mesh.WallNew = mesh.Reuploaded = false; mesh.WallShown = true; return;
                }
                // It stopped: show our own display again.
                if (mesh.JiggleShown || mesh.WallShown) { if (shown != null) UploadMeshBuffers(mesh, shown, shownNormals); }
                mesh.JiggleShown = mesh.WallShown = mesh.Reuploaded = false;
                return;
            }
            bool wall = Walled(mesh); int n = shown.Length;
            if (mesh.JiggleV == null || mesh.JiggleV.Length != n) { mesh.JiggleV = new Vector3[n]; mesh.JiggleN = new Vector3[n]; }
            Vector3[] moved = mesh.DisplayedDelta; if (moved != null && moved.Length != n) moved = null;
            int[] tri = layout != null ? layout.SourceTriangles : null; float[] bary = layout != null ? layout.SourceBarycentric : null;
            Vector3[] offset = j.Offset, normal = j.Normal; bool normals = j.HasNormal;
            for (int v = 0; v < n; v++)
            {
                Vector3 o, no = Vector3.zero;
                if (v < source) { o = offset[v]; if (normals) no = normal[v]; }
                else if (tri != null)
                {
                    // A finer skin-detail vertex takes the jiggle of the source face it lies on.
                    int at = (v - source) * 3, a = tri[at], b = tri[at + 1], c = tri[at + 2]; float wa = bary[at], wb = bary[at + 1], wc = bary[at + 2];
                    o = offset[a] * wa + offset[b] * wb + offset[c] * wc;
                    if (normals) no = normal[a] * wa + normal[b] * wb + normal[c] * wc;
                }
                else o = Vector3.zero;
                float k = moved != null ? Fade(moved[v]) : 1f;
                mesh.JiggleV[v] = shown[v] + o * k; if (wall) mesh.JiggleV[v] += mesh.WallPush[v];
                Vector3 nn = shownNormals[v] + no * k; float length = nn.magnitude;
                mesh.JiggleN[v] = length > 1e-6f ? nn / length : shownNormals[v];
            }
            UploadMeshBuffers(mesh, mesh.JiggleV, mesh.JiggleN); mesh.JiggleShown = true;
        }

        static void LayerJiggle(Garment g)
        {
            if (g.Clone == null || g.Skin == null || g.Skin.sharedMesh != g.Clone || g.Vertices == null || g.Normals == null) { g.JiggleShown = false; return; }
            C2JellyCompat.Jiggle j = C2JellyCompat.For(g.Skin);
            int n = g.Vertices.Length;
            if (j == null || j.Offset.Length != n || g.Normals.Length != n || g.OriginalVertices == null || g.OriginalVertices.Length != n)
            {
                if (g.JiggleShown) { g.JiggleShown = false; Put(g, g.Vertices, g.Normals); }
                return;
            }
            if (g.JiggleV == null || g.JiggleV.Length != n) { g.JiggleV = new Vector3[n]; g.JiggleN = new Vector3[n]; }
            for (int v = 0; v < n; v++)
            {
                float k = Fade(g.Vertices[v] - g.OriginalVertices[v]);
                g.JiggleV[v] = g.Vertices[v] + j.Offset[v] * k;
                Vector3 nn = g.Normals[v] + (j.HasNormal ? j.Normal[v] * k : Vector3.zero); float length = nn.magnitude;
                g.JiggleN[v] = length > 1e-6f ? nn / length : g.Normals[v];
            }
            Put(g, g.JiggleV, g.JiggleN); g.JiggleShown = true;
        }
    }
}
