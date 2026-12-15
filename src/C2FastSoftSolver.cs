using System;
using System.Threading;

namespace StudioSoftBody
{
    // Live solver settings. Plain values, read once per step.
    internal sealed class C2FastSoftParams
    {
        internal float GoalFrequency = 3.2f;     // Hz of the free tip around its animated shape
        internal float GoalDampingRatio = .85f;  // damping relative to the animated shape
        internal float Support = 1.4f;           // stiffening toward the chest wall
        internal float CoreSupport = 1f;         // extra stiffening of interior nodes
        internal float Elasticity = 1f;          // tissue stiffness multiplier
        internal float VolumeStiffness = 1f;     // volume preservation multiplier
        internal float DampingRate = 8f;         // absolute velocity damping per second
        internal float GravityScale = .67f;
        internal float MaxDeviation = .09f;      // hard safety clamp from the animated shape
        internal float Friction = .35f;
        internal float BulkFreedom = 0f;         // 0..0.95: share of the goal spring that follows the breast's own bulk motion
        internal float MouthScale = 1f;          // suction rate multiplier (the small volume gives way less at the same rate)
        internal float PropGrip = .25f;          // 0..1: grip of firmly pressed skin on a Studio item (friction coefficient up to GripMaxMu)
        internal bool SmoothFolds = true;        // keep pressed or lifted skin from folding into sharp ridges
        internal float LooseBase = 0f;           // 0..1: how much softer the tissue is where the breast meets the chest, so a lifted breast swings up from there in one piece
        internal float Together = 0f;            // 0..2: how firmly the breast keeps its whole shape while part of it is carried off (HoldTogether)
        internal float HeldElasticity = 1f;      // elasticity multiplier while something touches the breast
        internal float SkinMargin = .0025f;
        internal int SubstepHz = 480;
        // Deformation only: no gravity sag, no damping against the world and no inertia from the
        // body's own motion; the tissue follows the animated shape except where something presses it.
        internal bool DeformationOnly;
        // Left and right breast collide with each other (their skins meet instead of overlapping).
        internal bool Separation = true;
        internal float SeparationGap = .001f;
        // 0..1: share of the overlap in the breasts' own animated shapes taken out of their targets
        // (0.5 and above: all of it, they meet SeparationGap apart). 0 = the animated overlap is kept.
        internal float SeparationStrength = 1f;
        internal float[] ElasticityWeights, DampingWeights; // full node layout, optional
    }

    // Per-frame collision world in Unity world space. Built once, read by all regions.
    internal sealed class C2FastColliders
    {
        internal int SphereCount, CapsuleCount, TriangleCount, VertexCount;
        internal float[] Spheres = new float[4 * 32];       // cx cy cz r
        internal float[] Capsules = new float[7 * 64];      // ax ay az bx by bz r
        internal float[] CapsuleEnds = new float[64];       // radius at b: the same as r, or the capsule tapers
        internal float[] Vertices = new float[3 * 4096];
        internal int[] Triangles = new int[3 * 4096];
        internal float[] Normals = new float[3 * 4096];
        // Uniform grid over the query box.
        internal float MinX, MinY, MinZ, Cell = .02f;
        internal int Nx, Ny, Nz;
        internal int[] CellStart = new int[1], CellItems = new int[1];
        int[] cellCount = new int[1];

        internal void Clear() { SphereCount = CapsuleCount = TriangleCount = VertexCount = SdfCount = MouthCount = 0; Nx = Ny = Nz = 0; }

        // Mouths drawing skin in: lips xyz, cavity xyz, reach (7 floats each), and the strength.
        internal int MouthCount; internal float MouthSuction;
        internal float[] Mouths = new float[7 * 2];
        // Other soft-body characters' breast skin as displayed (read only; fresh arrays per frame).
        internal float[] PeerVertices; internal int[] PeerTriangles;
        internal void SetPeers(float[] vertices, int[] triangles)
        {
            bool ok = vertices != null && triangles != null && triangles.Length >= 3 && triangles.Length % 3 == 0;
            PeerVertices = ok ? vertices : null; PeerTriangles = ok ? triangles : null;
        }
        internal void SetMouths(float[] mouths, int count, float suction)
        {
            MouthCount = 0; MouthSuction = suction;
            if (mouths == null || count <= 0) return;   // kept with suction off: the lips also mark the opening
            count = Math.Min(count, mouths.Length / 7);
            if (Mouths.Length < count * 7) Mouths = new float[count * 7];
            Array.Copy(mouths, Mouths, count * 7); MouthCount = count;
        }

        // Rigid props as signed distance grids: rotation (row-major 3x3) and translation per instance.
        internal int SdfCount;
        internal C2FastSdf[] Sdfs = new C2FastSdf[8];
        internal float[] SdfPose = new float[12 * 8];
        internal float[] SdfBounds = new float[6 * 8]; // world AABB per instance, covering its sweep this frame
        internal float[] SdfPose0 = new float[12 * 8]; // pose at the start of the frame (equal to SdfPose when it did not move)
        internal void AddSdf(C2FastSdf sdf, float[] rotation, float tx, float ty, float tz) { AddSdf(sdf, rotation, tx, ty, tz, null); }
        // start: the instance's pose last frame (12 values) or null. Substeps sweep it from there.
        internal void AddSdf(C2FastSdf sdf, float[] rotation, float tx, float ty, float tz, float[] start) { AddSdf(sdf, rotation, tx, ty, tz, start, false); }
        // hand: a finger segment of real mesh (detailed fingers). Always outside the tissue, like
        // the finger capsules it replaces: no inside/outside history, never pushes skin outward over itself.
        internal bool[] SdfHand = new bool[8];
        internal void AddSdf(C2FastSdf sdf, float[] rotation, float tx, float ty, float tz, float[] start, bool hand)
        {
            if (SdfCount == Sdfs.Length) { Array.Resize(ref Sdfs, Sdfs.Length * 2); Array.Resize(ref SdfPose, SdfPose.Length * 2); Array.Resize(ref SdfBounds, SdfBounds.Length * 2); Array.Resize(ref SdfPose0, SdfPose0.Length * 2); }
            if (SdfHand.Length < Sdfs.Length) Array.Resize(ref SdfHand, Sdfs.Length);
            SdfHand[SdfCount] = hand;
            int at = SdfCount * 12; Array.Copy(rotation, 0, SdfPose, at, 9); SdfPose[at + 9] = tx; SdfPose[at + 10] = ty; SdfPose[at + 11] = tz;
            if (start != null && start.Length >= 12) Array.Copy(start, 0, SdfPose0, at, 12); else Array.Copy(SdfPose, at, SdfPose0, at, 12);
            // World AABB of the local sampling box at both ends of the sweep.
            float x0 = float.MaxValue, y0 = float.MaxValue, z0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue, z1 = float.MinValue;
            for (int e = 0; e < 2; ++e)
            {
                float[] q = e == 0 ? SdfPose : SdfPose0;
                for (int c = 0; c < 8; ++c)
                {
                    float lx = (c & 1) == 0 ? sdf.MinX : sdf.MaxX, ly = (c & 2) == 0 ? sdf.MinY : sdf.MaxY, lz = (c & 4) == 0 ? sdf.MinZ : sdf.MaxZ;
                    float wx = q[at] * lx + q[at + 1] * ly + q[at + 2] * lz + q[at + 9];
                    float wy = q[at + 3] * lx + q[at + 4] * ly + q[at + 5] * lz + q[at + 10];
                    float wz = q[at + 6] * lx + q[at + 7] * ly + q[at + 8] * lz + q[at + 11];
                    x0 = Math.Min(x0, wx); y0 = Math.Min(y0, wy); z0 = Math.Min(z0, wz); x1 = Math.Max(x1, wx); y1 = Math.Max(y1, wy); z1 = Math.Max(z1, wz);
                }
            }
            int b = SdfCount * 6; SdfBounds[b] = x0; SdfBounds[b + 1] = y0; SdfBounds[b + 2] = z0; SdfBounds[b + 3] = x1; SdfBounds[b + 4] = y1; SdfBounds[b + 5] = z1;
            Sdfs[SdfCount++] = sdf;
        }

        internal void AddSphere(float x, float y, float z, float r)
        {
            if (SphereCount * 4 + 4 > Spheres.Length) Array.Resize(ref Spheres, Spheres.Length * 2);
            int at = SphereCount++ * 4; Spheres[at] = x; Spheres[at + 1] = y; Spheres[at + 2] = z; Spheres[at + 3] = r;
        }
        internal void AddCapsule(float ax, float ay, float az, float bx, float by, float bz, float r) { AddCapsule(ax, ay, az, bx, by, bz, r, r); }
        // A capsule can be flat: a box with round edges, as wide as its side direction (unit) times the
        // half width at a and at b to each side of the axis, and as thick as its radius. Five numbers
        // each; no width: an ordinary capsule. A flat capsule is all the capsules side by side from one
        // edge to the other; a point meets the one it lies over (Lane) and that one only.
        internal float[] Wide = new float[5 * 64];
        internal void Widen(float sx, float sy, float sz, float wa, float wb)
        {
            if (CapsuleCount == 0 || !(wa > 1e-5f || wb > 1e-5f)) return; int o = (CapsuleCount - 1) * 5;
            float l = (float)Math.Sqrt(sx * sx + sy * sy + sz * sz); if (!(l > 1e-6f)) return;
            Wide[o] = sx / l; Wide[o + 1] = sy / l; Wide[o + 2] = sz / l; Wide[o + 3] = Math.Max(5e-4f, wa); Wide[o + 4] = Math.Max(5e-4f, wb);
        }
        // Which of the capsules side by side: -1 one edge, 0 the middle, 1 the other edge.
        internal static float Lane(float abx, float aby, float abz, float apx, float apy, float apz, float sx, float sy, float sz, float wa, float wb)
        {
            float ab2 = abx * abx + aby * aby + abz * abz, u = ab2 > 1e-12f ? (apx * abx + apy * aby + apz * abz) / ab2 : 0f; u = u < 0 ? 0 : u > 1 ? 1 : u;
            float t = (apx * sx + apy * sy + apz * sz) / (wa + (wb - wa) * u); return t < -1 ? -1 : t > 1 ? 1 : t;
        }
        // Capsule k as a point meets it: its own ends, or those of the lane.
        internal void Meet(int k, float px, float py, float pz, out float ax, out float ay, out float az, out float bx, out float by, out float bz)
        {
            int b = k * 7, o = k * 5; float[] q = Capsules, w = Wide; ax = q[b]; ay = q[b + 1]; az = q[b + 2]; bx = q[b + 3]; by = q[b + 4]; bz = q[b + 5];
            if (w[o + 3] == 0f) return;
            float t = Lane(bx - ax, by - ay, bz - az, px - ax, py - ay, pz - az, w[o], w[o + 1], w[o + 2], w[o + 3], w[o + 4]), ta = t * w[o + 3], tb = t * w[o + 4];
            ax += w[o] * ta; ay += w[o + 1] * ta; az += w[o + 2] * ta; bx += w[o] * tb; by += w[o + 1] * tb; bz += w[o + 2] * tb;
        }
        // How far it reaches from its axis at most.
        internal float CapsuleReach(int k) { return CapsuleMost(k) + Math.Max(Wide[k * 5 + 3], Wide[k * 5 + 4]); }
        // Where a tapered capsule (radius r1 at a, r2 at b) is met from a point: the ball along its
        // axis whose surface is nearest. ab: the axis, ap: the point from a. u: that ball's place
        // (0 at a, 1 at b); returns its radius. With it a tapered capsule is handled as a ball.
        internal static float Taper(float abx, float aby, float abz, float apx, float apy, float apz, float r1, float r2, out float u)
        {
            float len = (float)Math.Sqrt(abx * abx + aby * aby + abz * abz), s = len > 1e-6f ? (r1 - r2) / len : r1 - r2;
            if (len <= 1e-6f || s >= .999f || s <= -.999f) { u = s > 0f ? 0f : 1f; return Math.Max(r1, r2); } // one end's ball holds the other
            float along = (apx * abx + apy * aby + apz * abz) / len, off = (float)Math.Sqrt(Math.Max(0f, apx * apx + apy * apy + apz * apz - along * along));
            u = (along - off * s / (float)Math.Sqrt(1f - s * s)) / len; u = u < 0 ? 0 : u > 1 ? 1 : u;
            return r1 + (r2 - r1) * u;
        }
        internal float CapsuleMost(int k) { return Math.Max(Capsules[k * 7 + 6], CapsuleEnds[k]); }
        internal void AddCapsule(float ax, float ay, float az, float bx, float by, float bz, float r, float end)
        {
            if (CapsuleCount * 7 + 7 > Capsules.Length) Array.Resize(ref Capsules, Capsules.Length * 2);
            if (CapsuleCount >= CapsuleEnds.Length) Array.Resize(ref CapsuleEnds, CapsuleEnds.Length * 2);
            CapsuleEnds[CapsuleCount] = end;
            if (CapsuleCount * 5 + 5 > Wide.Length) Array.Resize(ref Wide, Wide.Length * 2);
            Array.Clear(Wide, CapsuleCount * 5, 5);
            int at = CapsuleCount++ * 7;
            Capsules[at] = ax; Capsules[at + 1] = ay; Capsules[at + 2] = az;
            Capsules[at + 3] = bx; Capsules[at + 4] = by; Capsules[at + 5] = bz; Capsules[at + 6] = r;
        }
        internal int AddVertex(float x, float y, float z)
        {
            if (VertexCount * 3 + 3 > Vertices.Length) Array.Resize(ref Vertices, Vertices.Length * 2);
            int at = VertexCount * 3; Vertices[at] = x; Vertices[at + 1] = y; Vertices[at + 2] = z; return VertexCount++;
        }
        // Per triangle: part of a face (mouth). Skin on the far side of a face triangle by
        // more than MouthBackside is left there (it is inside the mouth past a lip edge or
        // an inner wall), not shoved through to the front.
        internal bool[] TriMouth = new bool[4096];
        internal void AddTriangle(int a, int b, int c, bool mouth)
        {
            int before = TriangleCount; AddTriangle(a, b, c);
            if (TriangleCount == before) return;
            if (TriMouth.Length < TriangleCount) Array.Resize(ref TriMouth, Math.Max(TriangleCount, TriMouth.Length * 2));
            TriMouth[before] = mouth;
        }
        internal void AddTriangle(int a, int b, int c)
        {
            int at = VertexCount; if (a >= at || b >= at || c >= at) return;
            float[] v = Vertices; int ia = a * 3, ib = b * 3, ic = c * 3;
            float ux = v[ib] - v[ia], uy = v[ib + 1] - v[ia + 1], uz = v[ib + 2] - v[ia + 2];
            float wx = v[ic] - v[ia], wy = v[ic + 1] - v[ia + 1], wz = v[ic + 2] - v[ia + 2];
            float nx = uy * wz - uz * wy, ny = uz * wx - ux * wz, nz = ux * wy - uy * wx;
            float len = (float)Math.Sqrt(nx * nx + ny * ny + nz * nz);
            if (!(len > 1e-12f)) return;
            if (TriangleCount * 3 + 3 > Triangles.Length)
            { Array.Resize(ref Triangles, Triangles.Length * 2); Array.Resize(ref Normals, Normals.Length * 2); }
            if (TriMouth.Length <= TriangleCount) Array.Resize(ref TriMouth, TriMouth.Length * 2);
            TriMouth[TriangleCount] = false;
            int t = TriangleCount++ * 3;
            Triangles[t] = a; Triangles[t + 1] = b; Triangles[t + 2] = c;
            Normals[t] = nx / len; Normals[t + 1] = ny / len; Normals[t + 2] = nz / len;
        }

        // Bin triangles into a grid covering [min,max]. Triangles outside are dropped.
        internal void BuildGrid(float minX, float minY, float minZ, float maxX, float maxY, float maxZ)
        {
            Nx = Ny = Nz = 0;
            if (TriangleCount == 0) return;
            MinX = minX; MinY = minY; MinZ = minZ;
            Nx = Math.Max(1, Math.Min(64, (int)Math.Ceiling((maxX - minX) / Cell)));
            Ny = Math.Max(1, Math.Min(64, (int)Math.Ceiling((maxY - minY) / Cell)));
            Nz = Math.Max(1, Math.Min(64, (int)Math.Ceiling((maxZ - minZ) / Cell)));
            int cells = Nx * Ny * Nz;
            if (cellCount.Length < cells) { cellCount = new int[cells]; CellStart = new int[cells + 1]; }
            Array.Clear(cellCount, 0, cells);
            int total = 0;
            for (int pass = 0; pass < 2; ++pass)
            {
                if (pass == 1)
                {
                    int run = 0;
                    for (int c = 0; c < cells; ++c) { CellStart[c] = run; run += cellCount[c]; cellCount[c] = 0; }
                    CellStart[cells] = run; total = run;
                    if (CellItems.Length < total) CellItems = new int[Math.Max(total, CellItems.Length * 2)];
                }
                for (int t = 0; t < TriangleCount; ++t)
                {
                    int i0, j0, k0, i1, j1, k1;
                    if (!TriangleCells(t, out i0, out j0, out k0, out i1, out j1, out k1)) continue;
                    for (int k = k0; k <= k1; ++k) for (int j = j0; j <= j1; ++j) for (int i = i0; i <= i1; ++i)
                    {
                        int c = (k * Ny + j) * Nx + i;
                        if (pass == 0) cellCount[c]++;
                        else CellItems[CellStart[c] + cellCount[c]++] = t;
                    }
                }
            }
        }
        bool TriangleCells(int t, out int i0, out int j0, out int k0, out int i1, out int j1, out int k1)
        {
            int a = Triangles[t * 3] * 3, b = Triangles[t * 3 + 1] * 3, c = Triangles[t * 3 + 2] * 3;
            float[] v = Vertices;
            float x0 = Math.Min(v[a], Math.Min(v[b], v[c])), x1 = Math.Max(v[a], Math.Max(v[b], v[c]));
            float y0 = Math.Min(v[a + 1], Math.Min(v[b + 1], v[c + 1])), y1 = Math.Max(v[a + 1], Math.Max(v[b + 1], v[c + 1]));
            float z0 = Math.Min(v[a + 2], Math.Min(v[b + 2], v[c + 2])), z1 = Math.Max(v[a + 2], Math.Max(v[b + 2], v[c + 2]));
            i0 = (int)Math.Floor((x0 - MinX) / Cell); i1 = (int)Math.Floor((x1 - MinX) / Cell);
            j0 = (int)Math.Floor((y0 - MinY) / Cell); j1 = (int)Math.Floor((y1 - MinY) / Cell);
            k0 = (int)Math.Floor((z0 - MinZ) / Cell); k1 = (int)Math.Floor((z1 - MinZ) / Cell);
            if (i1 < 0 || j1 < 0 || k1 < 0 || i0 >= Nx || j0 >= Ny || k0 >= Nz) return false;
            // Skip huge triangles (floors, walls spanning the box): they would fill every cell.
            if ((i1 - i0) * (j1 - j0) * (k1 - k0) > 512) { i0 = Math.Max(0, i0); j0 = Math.Max(0, j0); k0 = Math.Max(0, k0);
                i1 = Math.Min(Nx - 1, i1); j1 = Math.Min(Ny - 1, j1); k1 = Math.Min(Nz - 1, k1); return true; }
            i0 = Math.Max(0, i0); j0 = Math.Max(0, j0); k0 = Math.Max(0, k0);
            i1 = Math.Min(Nx - 1, i1); j1 = Math.Min(Ny - 1, j1); k1 = Math.Min(Nz - 1, k1);
            return true;
        }
    }

    // XPBD soft body for the prepared breast regions. Every node is held to its
    // animated position by a goal spring that is stiff at the chest wall and soft
    // at the tip; edges and tetrahedral volumes couple the nodes into one body.
    // Rest lengths/volumes follow the current animated shape, so body sliders and
    // animation never fight the simulation. Runs in-process in a few milliseconds.
    internal sealed class C2FastSoftSolver : IDisposable
    {
        sealed class Region
        {
            internal int Offset, N;
            internal int RibSide, RibCount; internal int[] RibNodes; internal float[] RibLow; // PrepareRibs
            internal int[] Pins, Edges, Tets, Surface, SurfaceIndex;
            internal bool[] IsPin, IsInterior;
            internal bool[] Pressed;
            internal float Held;                  // 0..1: something touches this breast (eased)
            internal float[] LeftAlone;           // per node: seconds it still counts as just let go (EaseBack)
            internal bool[] Sucked;             // drawn by a mouth this frame: gets the pressed deviation limit
            internal float[] MouthLevel = new float[32]; // per mouth, 0..1: eases suction in and out (no on/off snaps)
            internal bool[] InMouth;            // behind a face surface (inside a mouth): face triangles ignored until it is in front again
            internal float[] PushAcc;           // prop push (normal correction) accumulated this substep
            internal float AlphaPrev = 0f;      // blend at the start of the current substep
            internal float Alpha = 1f;          // substep blend between last frame's and this frame's animated shape            // touched by a collider in the last contact pass of this substep
            internal float[] Mass, InvMass, SupportRatio, EdgeRest0, TetRest0, EdgeLen, TetVol;
            internal float[] Carried, OuterShare, OuterMass; internal float OuterMade; // HoldTogether: how far each node belongs to the body that moves as one
            internal float[] EdgeFirm; internal float LooseNow = 0f; // EdgeRest0 times the edge's firmness (LoosenBase), and the looseness it was made for
            internal float Mu, Lambda;
            internal float[] PinRest; // bank rest pin positions, for frame rotation
            internal double Qx, Qy, Qz, Qw = 1; // rotation rest->current, warm-started
            internal float Gx, Gy, Gz;          // effective gravity this frame
            internal double Bx, By, Bz, Bw = 1; // bulk rotation target->current, warm-started
            internal readonly float[] Bulk = new float[12];
            internal float[] SdfPrevStep = new float[12 * 8]; // prop poses at the start of the current substep
            internal float[] SdfNow = new float[12 * 8];     // prop poses at the current substep // bulk frame this substep: R (row-major), then current centre - R * target centre
            internal int[] SideMemo;            // unused (kept for layout)
            internal int[] CandStart, CandItems = new int[256]; // per surface node: nearby mesh triangles this frame
            internal int[] PrimStart, PrimItems = new int[256]; // per node: nearby spheres (-1-k) and capsules (k) this frame
            internal int[] FaceCaps = new int[256]; internal int FaceCapCount; // (outer face start, capsule) pairs near each other this frame
            // The other breast: its outer faces (full node layout), their outward normals at frame start,
            // and per node the nearest few of them with the signed distance at frame start.
            internal int[] PartnerFaces; internal float[] PartnerNormal;
            internal float[] SepCorr, SepCorrPrev; // per node (local layout): target moved out of the other breast's animated shape
            internal int PeerNodes;               // nodes moved out of another character's breasts this frame
            internal float[] PeerCorr;            // per node: the contact plane's offset from the target, along PeerNormal (kept between frames)
            internal bool[] PeerSeen;             // scratch: node measured against the other skin this frame
            internal float[] PeerNormal;          // per node: outward normal of the other skin where it touches
            internal bool[] PeerOn;               // per node: in contact with the other skin (kept between frames)
            internal bool[] PeerPressed;          // per node: held on the other skin this frame (a contact)
            internal float[] SepT;                // scratch: corrected end-of-frame targets
            internal bool SepAny, SepAnyPrev;
            internal float[] NatSd; // per node: how deep it lies inside the other breast in the animated pose (MaxValue: not inside)
            internal int[] PCandStart, PCandItems = new int[256]; internal float[] PCandS0;
            internal bool PartnerActive;
            internal bool[] NearExternal;       // node within reach of a sphere, capsule, prop or mesh this frame
            // One-sided contacts: outward direction of the tissue at every node (animated shape).
            internal int[] OuterFaces;          // boundary faces off the chest wall, oriented outward
            internal int[] RingNode, RingStart, RingItems; // skin nodes, and their near and wide rings of neighbours (SmoothSkin)
            internal float[] RingSize, RingHeight, RingFree, RingShare; internal bool[] RingSkip; internal bool Folded;
            internal int[] RingAt, RingLive; internal int LiveCount; // their places in the node array; the folded ones
            internal int[] NormalSource;        // interior node -> nearest surface node (itself for surface nodes)
            internal float[] Outward;           // per node, unit outward direction this frame
            internal float[] AnimOutward;       // per node, unit outward direction of the animated shape (hands, bodies)
            internal uint[] InsideMask;         // per node: bit k = SDF prop k is inside the tissue here (ignored)
            internal float[] Hang;              // per node: how far the breast hangs out of its animated shape by itself (weight; LearnHang)
            internal bool[] LetGo;              // per node: slipped off the hand, body or prop that dragged it away (MarkLetGo)
            internal uint[] SdfNear; internal float[] SdfNearAt; // per node: the first 32 SDF props it can meet within SdfNearReach of where it was (PrepareOneSided)
            internal uint[] TouchMask;          // per node: bit k = SDF prop k touches here from outside
            internal int[] NbrStart, NbrItems;  // edge neighbours
            internal float[] SdfTravel = new float[8]; // per prop: surface travel per substep this frame
            internal C2FastSdf[] MaskOwner = new C2FastSdf[32];
        }

        readonly Region[] regions;
        [ThreadStatic] static double[] bulkCovStorage;
        static double[] bulkCov { get { return bulkCovStorage ?? (bulkCovStorage = new double[9]); } }
        readonly int nodeCount;
        readonly float[] x, v, pPrev, tPrev, tCur, tVel;
        // Capsules sweep from last frame's pose through the substeps, like props (0.3.6 rev 8b): the
        // near-capsule list changes length and order between frames, so each capsule is matched to
        // last frame's by radius and nearest end points. capStart: its pose at the start of this frame.
        float[] capPrev = new float[0], capStart = new float[0], capPrevEnds = new float[0], capPrevWide = new float[0], capStartWide = new float[0]; int capPrevCount;
        bool initialized;
        internal int LastSubsteps;
        internal double LastMilliseconds;
        internal int LastContacts;
        int contactCounter;

        // Optional helper thread: region 1 solves in parallel with region 0.
        readonly Thread helper;
        readonly AutoResetEvent helperGo = new AutoResetEvent(false), helperDone = new AutoResetEvent(false);
        volatile bool helperExit;
        Region helperRegion; float helperDt; int helperSteps; C2FastSoftParams helperParams; C2FastColliders helperColliders;
        Exception helperError;

        internal C2FastSoftSolver(C2PreparedNativeBank.SolverRegion[] bankRegions, int totalNodes, bool parallel)
        {
            nodeCount = totalNodes;
            x = new float[totalNodes * 3]; v = new float[totalNodes * 3]; pPrev = new float[totalNodes * 3];
            tPrev = new float[totalNodes * 3]; tCur = new float[totalNodes * 3]; tVel = new float[totalNodes * 3];
            regions = new Region[bankRegions.Length];
            for (int r = 0; r < regions.Length; ++r) { regions[r] = Build(bankRegions[r]); regions[r].RibSide = r; }
            if (regions.Length == 2)
                for (int r = 0; r < 2; ++r)
                {
                    Region other = regions[1 - r]; int[] f = new int[other.OuterFaces.Length];
                    for (int i = 0; i < f.Length; ++i) f[i] = other.OuterFaces[i] + other.Offset;
                    regions[r].PartnerFaces = f; regions[r].PartnerNormal = new float[f.Length];
                }
            if (parallel && regions.Length > 1 && Environment.ProcessorCount > 1)
            {
                helper = new Thread(HelperLoop); helper.IsBackground = true; helper.Name = "Soft body region solver"; helper.Start();
            }
        }

        public void Dispose()
        {
            helperExit = true;
            if (helper != null) { helperGo.Set(); helper.Join(200); }
        }

        internal float[] Positions { get { return x; } }

        // Largest distance of a node from its animated position, and largest speed relative to it.
        internal void Settledness(out float maxDistance, out float maxRelativeSpeed)
        {
            float d2 = 0, s2 = 0;
            for (int i = 0; i + 2 < x.Length; i += 3)
            {
                float dx = x[i] - tCur[i], dy = x[i + 1] - tCur[i + 1], dz = x[i + 2] - tCur[i + 2];
                float vx = v[i] - tVel[i], vy = v[i + 1] - tVel[i + 1], vz = v[i + 2] - tVel[i + 2];
                float a = dx * dx + dy * dy + dz * dz, b = vx * vx + vy * vy + vz * vz;
                if (a > d2) d2 = a; if (b > s2) s2 = b;
            }
            maxDistance = (float)Math.Sqrt(d2); maxRelativeSpeed = (float)Math.Sqrt(s2);
        }
        internal void Reset() { initialized = false; }

        static Region Build(C2PreparedNativeBank.SolverRegion source)
        {
            Region g = new Region();
            g.Offset = source.Offset; g.N = source.NodeCount; g.Tets = source.Tets; g.Pins = source.Pins;
            g.Mu = source.Mu; g.Lambda = source.Lambda;
            int n = g.N; float[] rest = source.Rest;
            g.IsPin = new bool[n]; foreach (int p in g.Pins) g.IsPin[p] = true;
            g.Pressed = new bool[n]; g.LeftAlone = new float[n]; g.PushAcc = new float[n]; g.InMouth = new bool[n]; g.Sucked = new bool[n];
            // Unique edges from tetrahedra.
            var seen = new System.Collections.Generic.HashSet<long>();
            var edges = new System.Collections.Generic.List<int>();
            int[] tets = g.Tets;
            for (int t = 0; t < tets.Length; t += 4)
                for (int a = 0; a < 4; ++a) for (int b = a + 1; b < 4; ++b)
                {
                    int i = tets[t + a], j = tets[t + b]; if (i > j) { int s = i; i = j; j = s; }
                    if (seen.Add((long)i * n + j)) { edges.Add(i); edges.Add(j); }
                }
            g.Edges = edges.ToArray();
            g.NbrStart = new int[n + 1];
            for (int e = 0; e < g.Edges.Length; ++e) ++g.NbrStart[g.Edges[e] + 1];
            for (int i = 0; i < n; ++i) g.NbrStart[i + 1] += g.NbrStart[i];
            g.NbrItems = new int[g.Edges.Length]; int[] fill = new int[n];
            for (int e = 0; e < g.Edges.Length; e += 2)
            {
                int i = g.Edges[e], j = g.Edges[e + 1];
                g.NbrItems[g.NbrStart[i] + fill[i]++] = j; g.NbrItems[g.NbrStart[j] + fill[j]++] = i;
            }
            // Boundary faces -> surface nodes.
            var faces = new System.Collections.Generic.Dictionary<long, int>();
            var faceOwner = new System.Collections.Generic.Dictionary<long, int>();
            int[] fo = { 1, 2, 3, 0, 3, 2, 0, 1, 3, 0, 2, 1 };
            for (int t = 0; t < tets.Length; t += 4)
                for (int f = 0; f < 4; ++f)
                {
                    int p = tets[t + fo[f * 3]], q = tets[t + fo[f * 3 + 1]], s = tets[t + fo[f * 3 + 2]];
                    int lo = Math.Min(p, Math.Min(q, s)), hi = Math.Max(p, Math.Max(q, s)), mid = p + q + s - lo - hi;
                    long key = ((long)lo * n + mid) * n + hi; int count; faces.TryGetValue(key, out count); faces[key] = count + 1;
                    faceOwner[key] = t + f;
                }
            var outer = new System.Collections.Generic.List<int>();
            foreach (var pair in faces)
            {
                if (pair.Value != 1) continue;
                int tf = faceOwner[pair.Key], t0 = tf - tf % 4, f0 = tf % 4;
                int p = tets[t0 + fo[f0 * 3]], q = tets[t0 + fo[f0 * 3 + 1]], s = tets[t0 + fo[f0 * 3 + 2]], r = tets[t0 + f0];
                if (g.IsPin[p] && g.IsPin[q] && g.IsPin[s]) continue; // chest wall
                // Orient away from the tetrahedron's fourth node.
                float ux = rest[q * 3] - rest[p * 3], uy = rest[q * 3 + 1] - rest[p * 3 + 1], uz = rest[q * 3 + 2] - rest[p * 3 + 2];
                float vx = rest[s * 3] - rest[p * 3], vy = rest[s * 3 + 1] - rest[p * 3 + 1], vz = rest[s * 3 + 2] - rest[p * 3 + 2];
                float nx = uy * vz - uz * vy, ny = uz * vx - ux * vz, nz = ux * vy - uy * vx;
                float ox = rest[p * 3] - rest[r * 3], oy = rest[p * 3 + 1] - rest[r * 3 + 1], oz = rest[p * 3 + 2] - rest[r * 3 + 2];
                if (nx * ox + ny * oy + nz * oz < 0) { int sw = q; q = s; s = sw; }
                outer.Add(p); outer.Add(q); outer.Add(s);
            }
            g.OuterFaces = outer.ToArray();
            bool[] surface = new bool[n];
            foreach (var pair in faces)
                if (pair.Value == 1)
                {
                    long key = pair.Key; int hi = (int)(key % n); key /= n; int mid = (int)(key % n); int lo = (int)(key / n);
                    surface[lo] = surface[mid] = surface[hi] = true;
                }
            var surfaceList = new System.Collections.Generic.List<int>();
            g.IsInterior = new bool[n];
            for (int i = 0; i < n; ++i) { if (surface[i]) surfaceList.Add(i); else g.IsInterior[i] = true; }
            g.Surface = surfaceList.ToArray(); g.SideMemo = new int[g.Surface.Length]; g.CandStart = new int[g.Surface.Length + 1];
            g.PrimStart = new int[n + 1]; g.PCandStart = new int[n + 1]; g.PCandS0 = new float[n]; g.NearExternal = new bool[n]; g.SepCorr = new float[n * 3]; g.SepCorrPrev = new float[n * 3]; g.SepT = new float[n * 3]; g.PeerCorr = new float[n * 3]; g.PeerOn = new bool[n]; g.PeerSeen = new bool[n]; g.PeerNormal = new float[n * 3]; g.PeerPressed = new bool[n];
            g.SurfaceIndex = new int[n]; for (int i = 0; i < n; ++i) g.SurfaceIndex[i] = -1; for (int i = 0; i < g.Surface.Length; ++i) g.SurfaceIndex[g.Surface[i]] = i;
            // Interior nodes take the outward direction of the nearest outer-surface node.
            bool[] outerNode = new bool[n]; foreach (int vi in g.OuterFaces) outerNode[vi] = true;
            g.NormalSource = new int[n]; g.Outward = new float[n * 3]; g.AnimOutward = new float[n * 3]; g.InsideMask = new uint[n]; g.TouchMask = new uint[n]; g.SdfNear = new uint[n]; g.SdfNearAt = new float[n * 3]; g.LetGo = new bool[n]; g.Hang = new float[n * 3];
            for (int i = 0; i < n; ++i)
            {
                if (outerNode[i]) { g.NormalSource[i] = i; continue; }
                int best = i; float bestD = float.MaxValue;
                for (int j = 0; j < n; ++j)
                {
                    if (!outerNode[j]) continue;
                    float dx = rest[i * 3] - rest[j * 3], dy = rest[i * 3 + 1] - rest[j * 3 + 1], dz = rest[i * 3 + 2] - rest[j * 3 + 2], dd = dx * dx + dy * dy + dz * dz;
                    if (dd < bestD) { bestD = dd; best = j; }
                }
                g.NormalSource[i] = best;
            }
            // Lumped masses and rest measures from the bank rest shape.
            g.Mass = new float[n]; g.InvMass = new float[n];
            g.TetRest0 = new float[tets.Length / 4]; g.TetVol = new float[tets.Length / 4];
            for (int t = 0; t < tets.Length; t += 4)
            {
                float vol = Math.Abs(Volume(rest, 0, tets[t], tets[t + 1], tets[t + 2], tets[t + 3]));
                g.TetRest0[t / 4] = vol;
                float m = vol * source.Density * .25f;
                for (int c = 0; c < 4; ++c) g.Mass[tets[t + c]] += m;
            }
            for (int i = 0; i < n; ++i)
            {
                if (!(g.Mass[i] > 0)) g.Mass[i] = 1e-4f;
                g.InvMass[i] = g.IsPin[i] ? 0f : 1f / g.Mass[i];
            }
            g.EdgeRest0 = new float[g.Edges.Length / 2]; g.EdgeLen = new float[g.Edges.Length / 2];
            for (int e = 0; e < g.Edges.Length; e += 2)
                g.EdgeRest0[e / 2] = Dist(rest, g.Edges[e], g.Edges[e + 1]);
            BuildRings(g, rest);
            // Graph distance from the pins: 0 at the chest wall, 1 at the farthest tip.
            float[] d = new float[n]; bool[] done = new bool[n];
            for (int i = 0; i < n; ++i) d[i] = float.MaxValue;
            foreach (int p in g.Pins) d[p] = 0;
            var adjacency = new System.Collections.Generic.List<int>[n];
            for (int i = 0; i < n; ++i) adjacency[i] = new System.Collections.Generic.List<int>(12);
            for (int e = 0; e < g.Edges.Length; e += 2) { adjacency[g.Edges[e]].Add(e / 2); adjacency[g.Edges[e + 1]].Add(e / 2); }
            for (int iter = 0; iter < n; ++iter)
            {
                int best = -1; float bestD = float.MaxValue;
                for (int i = 0; i < n; ++i) if (!done[i] && d[i] < bestD) { bestD = d[i]; best = i; }
                if (best < 0) break; done[best] = true;
                foreach (int e in adjacency[best])
                {
                    int o = g.Edges[e * 2] == best ? g.Edges[e * 2 + 1] : g.Edges[e * 2];
                    float nd = bestD + g.EdgeRest0[e]; if (nd < d[o]) d[o] = nd;
                }
            }
            float dmax = 0; for (int i = 0; i < n; ++i) if (d[i] < float.MaxValue) dmax = Math.Max(dmax, d[i]);
            g.SupportRatio = new float[n];
            for (int i = 0; i < n; ++i) g.SupportRatio[i] = d[i] == float.MaxValue || dmax <= 0 ? 1f : Math.Min(1f, d[i] / dmax);
            g.EdgeFirm = (float[])g.EdgeRest0.Clone();
            g.PinRest = new float[g.Pins.Length * 3];
            for (int i = 0; i < g.Pins.Length; ++i) Array.Copy(rest, g.Pins[i] * 3, g.PinRest, i * 3, 3);
            return g;
        }

        // targets: animated node positions (full node layout). dt in seconds.
        internal const int MaxSubsteps = 24;
        float[] xFrame; float separationGap = .001f;
        int[] pCellCount = new int[1], pCellStart = new int[2], pCellItems = new int[256];
        float[] pCandDist = new float[256];
        const float PartnerReach = .02f, PartnerCell = .02f; const int PartnerKeep = 6;

        // Once per frame and region (before the regions solve): the other breast's outer faces at
        // frame start, binned in a grid, and for each of this region's skin nodes near them the
        // nearest few with the signed distance (negative = inside the other breast).
        void PreparePartner(Region g)
        {
            int[] f = g.PartnerFaces; if (f == null || f.Length == 0) return;
            float[] v = xFrame; int nf = f.Length / 3;
            float bx0 = float.MaxValue, by0 = float.MaxValue, bz0 = float.MaxValue, bx1 = float.MinValue, by1 = float.MinValue, bz1 = float.MinValue;
            for (int i = 0; i < f.Length; ++i)
            {
                int a = f[i] * 3;
                if (v[a] < bx0) bx0 = v[a]; if (v[a] > bx1) bx1 = v[a]; if (v[a + 1] < by0) by0 = v[a + 1]; if (v[a + 1] > by1) by1 = v[a + 1];
                if (v[a + 2] < bz0) bz0 = v[a + 2]; if (v[a + 2] > bz1) bz1 = v[a + 2];
            }
            float r = PartnerReach;
            bx0 -= r; by0 -= r; bz0 -= r; bx1 += r; by1 += r; bz1 += r;
            // Zone where the breasts can meet: this region's skin nodes inside the partner box.
            int o = g.Offset; bool near = false;
            float zx0 = float.MaxValue, zy0 = float.MaxValue, zz0 = float.MaxValue, zx1 = float.MinValue, zy1 = float.MinValue, zz1 = float.MinValue;
            foreach (int si in g.Surface)
            {
                if (g.IsPin[si]) continue;
                int a = (o + si) * 3;
                if (v[a] < bx0 || v[a] > bx1 || v[a + 1] < by0 || v[a + 1] > by1 || v[a + 2] < bz0 || v[a + 2] > bz1) continue;
                near = true;
                if (v[a] < zx0) zx0 = v[a]; if (v[a] > zx1) zx1 = v[a]; if (v[a + 1] < zy0) zy0 = v[a + 1]; if (v[a + 1] > zy1) zy1 = v[a + 1];
                if (v[a + 2] < zz0) zz0 = v[a + 2]; if (v[a + 2] > zz1) zz1 = v[a + 2];
            }
            if (!near) return;
            bx0 = zx0 - r; by0 = zy0 - r; bz0 = zz0 - r; bx1 = zx1 + r; by1 = zy1 + r; bz1 = zz1 + r;
            float[] nrm = g.PartnerNormal;
            for (int t = 0; t < nf; ++t)
            {
                int a = f[t * 3] * 3, b = f[t * 3 + 1] * 3, c = f[t * 3 + 2] * 3;
                if (Math.Max(v[a], Math.Max(v[b], v[c])) < bx0 || Math.Min(v[a], Math.Min(v[b], v[c])) > bx1 ||
                    Math.Max(v[a + 1], Math.Max(v[b + 1], v[c + 1])) < by0 || Math.Min(v[a + 1], Math.Min(v[b + 1], v[c + 1])) > by1 ||
                    Math.Max(v[a + 2], Math.Max(v[b + 2], v[c + 2])) < bz0 || Math.Min(v[a + 2], Math.Min(v[b + 2], v[c + 2])) > bz1)
                { nrm[t * 3] = float.NaN; continue; }
                float ux = v[b] - v[a], uy = v[b + 1] - v[a + 1], uz = v[b + 2] - v[a + 2], wx = v[c] - v[a], wy = v[c + 1] - v[a + 1], wz = v[c + 2] - v[a + 2];
                float nx = uy * wz - uz * wy, ny = uz * wx - ux * wz, nz = ux * wy - uy * wx, l = (float)Math.Sqrt(nx * nx + ny * ny + nz * nz);
                if (l > 1e-12f) { nx /= l; ny /= l; nz /= l; } else nx = ny = nz = 0;
                nrm[t * 3] = nx; nrm[t * 3 + 1] = ny; nrm[t * 3 + 2] = nz;
            }
            int Nx = Math.Max(1, Math.Min(48, (int)Math.Ceiling((bx1 - bx0) / PartnerCell))), Ny = Math.Max(1, Math.Min(48, (int)Math.Ceiling((by1 - by0) / PartnerCell))), Nz = Math.Max(1, Math.Min(48, (int)Math.Ceiling((bz1 - bz0) / PartnerCell)));
            float cx = (bx1 - bx0) / Nx, cy = (by1 - by0) / Ny, cz = (bz1 - bz0) / Nz;
            int cells = Nx * Ny * Nz;
            if (pCellCount.Length < cells) { pCellCount = new int[cells]; pCellStart = new int[cells + 1]; }
            Array.Clear(pCellCount, 0, cells);
            for (int pass = 0; pass < 2; ++pass)
            {
                if (pass == 1)
                {
                    int run = 0; for (int q = 0; q < cells; ++q) { pCellStart[q] = run; run += pCellCount[q]; pCellCount[q] = 0; }
                    pCellStart[cells] = run; if (pCellItems.Length < run) pCellItems = new int[Math.Max(run, pCellItems.Length * 2)];
                }
                for (int t = 0; t < nf; ++t)
                {
                    if (float.IsNaN(nrm[t * 3])) continue;
                    int a = f[t * 3] * 3, b = f[t * 3 + 1] * 3, c = f[t * 3 + 2] * 3;
                    int i0 = Clamp((int)((Math.Min(v[a], Math.Min(v[b], v[c])) - bx0) / cx), Nx), i1 = Clamp((int)((Math.Max(v[a], Math.Max(v[b], v[c])) - bx0) / cx), Nx);
                    int j0 = Clamp((int)((Math.Min(v[a + 1], Math.Min(v[b + 1], v[c + 1])) - by0) / cy), Ny), j1 = Clamp((int)((Math.Max(v[a + 1], Math.Max(v[b + 1], v[c + 1])) - by0) / cy), Ny);
                    int k0 = Clamp((int)((Math.Min(v[a + 2], Math.Min(v[b + 2], v[c + 2])) - bz0) / cz), Nz), k1 = Clamp((int)((Math.Max(v[a + 2], Math.Max(v[b + 2], v[c + 2])) - bz0) / cz), Nz);
                    for (int k = k0; k <= k1; ++k) for (int j = j0; j <= j1; ++j) for (int i = i0; i <= i1; ++i)
                    {
                        int q = (k * Ny + j) * Nx + i;
                        if (pass == 0) pCellCount[q]++; else pCellItems[pCellStart[q] + pCellCount[q]++] = t;
                    }
                }
            }
            int count = 0; int[] items = g.PCandItems; bool any = false;
            for (int i = 0; i < g.N; ++i)
            {
                g.PCandStart[i] = count; g.PCandS0[i] = float.MaxValue;
                if (g.IsPin[i] || g.IsInterior[i]) continue;
                int a = (o + i) * 3; float px = v[a], py = v[a + 1], pz = v[a + 2];
                if (px < bx0 || px > bx1 || py < by0 || py > by1 || pz < bz0 || pz > bz1) continue;
                int ci = Clamp((int)((px - bx0) / cx), Nx), cj = Clamp((int)((py - by0) / cy), Ny), ck = Clamp((int)((pz - bz0) / cz), Nz);
                int start = count; float bestD = float.MaxValue; int bestT = -1; float bqx = 0, bqy = 0, bqz = 0;
                for (int k = Math.Max(0, ck - 1); k <= Math.Min(Nz - 1, ck + 1); ++k)
                    for (int j = Math.Max(0, cj - 1); j <= Math.Min(Ny - 1, cj + 1); ++j)
                        for (int ii = Math.Max(0, ci - 1); ii <= Math.Min(Nx - 1, ci + 1); ++ii)
                        {
                            int q = (k * Ny + j) * Nx + ii;
                            for (int it = pCellStart[q], e = pCellStart[q + 1]; it < e; ++it)
                            {
                                int t = pCellItems[it]; bool dup = false;
                                for (int z = start; z < count; ++z) if (items[z] == t) { dup = true; break; }
                                if (dup) continue;
                                float qx, qy, qz; ClosestOnFace(v, f, t, px, py, pz, out qx, out qy, out qz);
                                float dx = px - qx, dy = py - qy, dz = pz - qz, d = (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
                                if (d > PartnerReach) continue;
                                if (count >= items.Length) { Array.Resize(ref g.PCandItems, items.Length * 2); items = g.PCandItems; }
                                if (pCandDist.Length < items.Length) Array.Resize(ref pCandDist, items.Length);
                                items[count] = t; pCandDist[count] = d; ++count;
                                if (d < bestD) { bestD = d; bestT = t; bqx = qx; bqy = qy; bqz = qz; }
                            }
                        }
                if (count - start > PartnerKeep)
                {
                    for (int z = 0; z < PartnerKeep; ++z)
                    {
                        int m = start + z;
                        for (int w = m + 1; w < count; ++w) if (pCandDist[w] < pCandDist[m]) m = w;
                        int ti = items[start + z]; items[start + z] = items[m]; items[m] = ti;
                        float td = pCandDist[start + z]; pCandDist[start + z] = pCandDist[m]; pCandDist[m] = td;
                    }
                    count = start + PartnerKeep;
                }
                if (bestT >= 0)
                {
                    g.PCandS0[i] = (px - bqx) * nrm[bestT * 3] + (py - bqy) * nrm[bestT * 3 + 1] + (pz - bqz) * nrm[bestT * 3 + 2];
                    any = true;
                }
            }
            g.PCandStart[g.N] = count;
            g.PartnerActive = any;
        }

        static int Clamp(int i, int n) { return i < 0 ? 0 : i >= n ? n - 1 : i; }

        // Overlap in the animated shapes (0.3.6 rev 9). Very large breasts overlap at the cleavage in
        // their own animation; the contact separation above only acts near something pressing (pushing
        // two overlapping goals apart every step just jitters). Instead, once per frame, every node of
        // this breast that lies inside the other breast's animated shape gets its target moved out
        // along the other surface's normal by half the overlap (the other breast does the same), so the
        // two meet gap apart and flatten against each other there. Nodes merely close are left alone.
        // Only the targets move: rest lengths and volumes stay those of the animated shape, so the
        // tissue bulges around the flattened part as the solver keeps its volume.
        internal static float NativeSeparationReach = .05f; // deepest animated overlap recorded
        bool NativeSeparation(Region g, float[] v, float gap, float share)
        {
            int[] f = g.PartnerFaces; if (f == null || f.Length == 0) return false;
            int nf = f.Length / 3, o = g.Offset; float r = NativeSeparationReach;
            float bx0 = float.MaxValue, by0 = float.MaxValue, bz0 = float.MaxValue, bx1 = float.MinValue, by1 = float.MinValue, bz1 = float.MinValue;
            for (int i = 0; i < f.Length; ++i)
            {
                int a = f[i] * 3;
                if (v[a] < bx0) bx0 = v[a]; if (v[a] > bx1) bx1 = v[a]; if (v[a + 1] < by0) by0 = v[a + 1]; if (v[a + 1] > by1) by1 = v[a + 1];
                if (v[a + 2] < bz0) bz0 = v[a + 2]; if (v[a + 2] > bz1) bz1 = v[a + 2];
            }
            // This breast's nodes inside the other's box (shrunk to where they overlap).
            float zx0 = float.MaxValue, zy0 = float.MaxValue, zz0 = float.MaxValue, zx1 = float.MinValue, zy1 = float.MinValue, zz1 = float.MinValue; bool near = false;
            for (int i = 0; i < g.N; ++i)
            {
                if (g.IsPin[i]) continue;
                int a = (o + i) * 3;
                if (v[a] < bx0 || v[a] > bx1 || v[a + 1] < by0 || v[a + 1] > by1 || v[a + 2] < bz0 || v[a + 2] > bz1) continue;
                near = true;
                if (v[a] < zx0) zx0 = v[a]; if (v[a] > zx1) zx1 = v[a]; if (v[a + 1] < zy0) zy0 = v[a + 1]; if (v[a + 1] > zy1) zy1 = v[a + 1];
                if (v[a + 2] < zz0) zz0 = v[a + 2]; if (v[a + 2] > zz1) zz1 = v[a + 2];
            }
            if (!near) return false;
            bx0 = zx0 - r; by0 = zy0 - r; bz0 = zz0 - r; bx1 = zx1 + r; by1 = zy1 + r; bz1 = zz1 + r;
            if (sepNormal.Length < nf * 3) sepNormal = new float[nf * 3];
            float[] nrm = sepNormal;
            for (int t = 0; t < nf; ++t)
            {
                int a = f[t * 3] * 3, b = f[t * 3 + 1] * 3, c = f[t * 3 + 2] * 3;
                if (Math.Max(v[a], Math.Max(v[b], v[c])) < bx0 || Math.Min(v[a], Math.Min(v[b], v[c])) > bx1 ||
                    Math.Max(v[a + 1], Math.Max(v[b + 1], v[c + 1])) < by0 || Math.Min(v[a + 1], Math.Min(v[b + 1], v[c + 1])) > by1 ||
                    Math.Max(v[a + 2], Math.Max(v[b + 2], v[c + 2])) < bz0 || Math.Min(v[a + 2], Math.Min(v[b + 2], v[c + 2])) > bz1)
                { nrm[t * 3] = float.NaN; continue; }
                float ux = v[b] - v[a], uy = v[b + 1] - v[a + 1], uz = v[b + 2] - v[a + 2], wx = v[c] - v[a], wy = v[c + 1] - v[a + 1], wz = v[c + 2] - v[a + 2];
                float nx = uy * wz - uz * wy, ny = uz * wx - ux * wz, nz = ux * wy - uy * wx, l = (float)Math.Sqrt(nx * nx + ny * ny + nz * nz);
                if (l > 1e-12f) { nx /= l; ny /= l; nz /= l; } else nx = ny = nz = 0;
                nrm[t * 3] = nx; nrm[t * 3 + 1] = ny; nrm[t * 3 + 2] = nz;
            }
            float cell = Math.Max(.02f, r); // the search looks one cell around: a cell spans the reach
            int Nx = Math.Max(1, Math.Min(48, (int)Math.Ceiling((bx1 - bx0) / cell))), Ny = Math.Max(1, Math.Min(48, (int)Math.Ceiling((by1 - by0) / cell))), Nz = Math.Max(1, Math.Min(48, (int)Math.Ceiling((bz1 - bz0) / cell)));
            float cx = (bx1 - bx0) / Nx, cy = (by1 - by0) / Ny, cz = (bz1 - bz0) / Nz;
            int cells = Nx * Ny * Nz;
            if (pCellCount.Length < cells) { pCellCount = new int[cells]; pCellStart = new int[cells + 1]; }
            Array.Clear(pCellCount, 0, cells);
            for (int pass = 0; pass < 2; ++pass)
            {
                if (pass == 1)
                {
                    int run = 0; for (int q = 0; q < cells; ++q) { pCellStart[q] = run; run += pCellCount[q]; pCellCount[q] = 0; }
                    pCellStart[cells] = run; if (pCellItems.Length < run) pCellItems = new int[Math.Max(run, pCellItems.Length * 2)];
                }
                for (int t = 0; t < nf; ++t)
                {
                    if (float.IsNaN(nrm[t * 3])) continue;
                    int a = f[t * 3] * 3, b = f[t * 3 + 1] * 3, c = f[t * 3 + 2] * 3;
                    int i0 = Clamp((int)((Math.Min(v[a], Math.Min(v[b], v[c])) - bx0) / cx), Nx), i1 = Clamp((int)((Math.Max(v[a], Math.Max(v[b], v[c])) - bx0) / cx), Nx);
                    int j0 = Clamp((int)((Math.Min(v[a + 1], Math.Min(v[b + 1], v[c + 1])) - by0) / cy), Ny), j1 = Clamp((int)((Math.Max(v[a + 1], Math.Max(v[b + 1], v[c + 1])) - by0) / cy), Ny);
                    int k0 = Clamp((int)((Math.Min(v[a + 2], Math.Min(v[b + 2], v[c + 2])) - bz0) / cz), Nz), k1 = Clamp((int)((Math.Max(v[a + 2], Math.Max(v[b + 2], v[c + 2])) - bz0) / cz), Nz);
                    for (int k = k0; k <= k1; ++k) for (int j = j0; j <= j1; ++j) for (int i = i0; i <= i1; ++i)
                    {
                        int q = (k * Ny + j) * Nx + i;
                        if (pass == 0) pCellCount[q]++; else pCellItems[pCellStart[q] + pCellCount[q]++] = t;
                    }
                }
            }
            bool any = false;
            for (int i = 0; i < g.N; ++i)
            {
                if (g.IsPin[i]) continue;
                int a = (o + i) * 3; float px = v[a], py = v[a + 1], pz = v[a + 2];
                if (px < bx0 || px > bx1 || py < by0 || py > by1 || pz < bz0 || pz > bz1) continue;
                int ci = Clamp((int)((px - bx0) / cx), Nx), cj = Clamp((int)((py - by0) / cy), Ny), ck = Clamp((int)((pz - bz0) / cz), Nz);
                float best = r * r; int bt = -1; float qx = 0, qy = 0, qz = 0;
                for (int k = Math.Max(0, ck - 1); k <= Math.Min(Nz - 1, ck + 1); ++k)
                    for (int j = Math.Max(0, cj - 1); j <= Math.Min(Ny - 1, cj + 1); ++j)
                        for (int ii = Math.Max(0, ci - 1); ii <= Math.Min(Nx - 1, ci + 1); ++ii)
                        {
                            int q = (k * Ny + j) * Nx + ii;
                            for (int it = pCellStart[q], e = pCellStart[q + 1]; it < e; ++it)
                            {
                                int t = pCellItems[it]; float hx, hy, hz; ClosestOnFace(v, f, t, px, py, pz, out hx, out hy, out hz);
                                float dx = px - hx, dy = py - hy, dz = pz - hz, d2 = dx * dx + dy * dy + dz * dz;
                                if (d2 < best) { best = d2; bt = t; qx = hx; qy = hy; qz = hz; }
                            }
                        }
                if (bt < 0) continue;
                float nx = nrm[bt * 3], ny = nrm[bt * 3 + 1], nz = nrm[bt * 3 + 2];
                float sd = (px - qx) * nx + (py - qy) * ny + (pz - qz) * nz;
                if (sd >= 0) continue; // outside the other breast: left alone
                if (sd < g.NatSd[i]) g.NatSd[i] = sd; any = true;
            }
            return any;
        }
        float[] sepNormal = new float[0], sepRef;
        float sepGapUsed = -1, sepShareUsed = -1;
        internal static float NativeSeparationRedo = .0005f; // recompute once the animated shapes moved this far

        void PrepareNativeSeparation(C2FastSoftParams p, bool separate, bool fresh)
        {
            // The animated shapes are left as they are (0.4.6): her natural cleavage is her shape.
            // Moving the targets (and rest lengths) out of the animated overlap was recomputed from
            // a pose that sways every frame, and the whole breast was re-shaped with it (tremor
            // while anything slid over her). Instead every node only records how deep it lies inside
            // the other breast in the animated pose; the contact separation lets it stay that deep
            // and only stops the breasts squeezing further into each other.
            foreach (Region g in regions)
            {
                if (g.SepAny || g.SepAnyPrev) { Array.Clear(g.SepCorr, 0, g.SepCorr.Length); Array.Clear(g.SepCorrPrev, 0, g.SepCorrPrev.Length); }
                g.SepAny = g.SepAnyPrev = false;
                if (g.NatSd == null || g.NatSd.Length != g.N) { g.NatSd = new float[g.N]; for (int i = 0; i < g.N; ++i) g.NatSd[i] = float.MaxValue; sepRef = null; }
            }
            float gap = Math.Max(0f, p.SeparationGap), share = Math.Min(1f, Math.Max(0f, p.SeparationStrength) / .5f);
            if (!separate || share <= 0)
            {
                if (sepGapUsed >= 0) foreach (Region g in regions) for (int i = 0; i < g.N; ++i) g.NatSd[i] = float.MaxValue;
                sepGapUsed = -1; return;
            }
            // Same animated shapes as last time (within NativeSeparationRedo): keep the depths.
            bool same = !fresh && sepRef != null && sepRef.Length == tCur.Length && gap == sepGapUsed && share == sepShareUsed;
            if (same)
            {
                float lim = NativeSeparationRedo * NativeSeparationRedo;
                for (int i = 0; i + 2 < tCur.Length && same; i += 3)
                {
                    float dx = tCur[i] - sepRef[i], dy = tCur[i + 1] - sepRef[i + 1], dz = tCur[i + 2] - sepRef[i + 2];
                    if (dx * dx + dy * dy + dz * dz > lim) same = false;
                }
            }
            if (same) return;
            if (sepRef == null || sepRef.Length != tCur.Length) sepRef = new float[tCur.Length];
            Array.Copy(tCur, sepRef, tCur.Length); sepGapUsed = gap; sepShareUsed = share;
            foreach (Region g in regions) for (int i = 0; i < g.N; ++i) g.NatSd[i] = float.MaxValue;
            foreach (Region g in regions) NativeSeparation(g, tCur, gap, share);
        }

        // Another soft-body character's breasts (0.4.6). Each character gets the other's breast
        // skin as it is displayed (its last result: sag, sway and its own contact included). Skin
        // inside it (or nearer than the gap) is held outside a plane that is set anew each frame
        // from where the skin is, PeerRelax of the overlap further out; once clear, the plane
        // falls back by PeerRelease. Both characters doing this meet where their displayed skins
        // touch; taking only a share per frame keeps the exchange through each other's (one or
        // two frames old) results from overshooting into a gap or a flicker.
        internal static bool PeerSeparation = true;
        internal static float PeerFreshReach = .025f; // search distance of a node not yet pushed
        internal static float PeerReach = .08f;   // deepest overlap with another character handled (characters can stand chest to chest)
        internal static float PeerRelax = .25f;   // share of the remaining overlap taken per frame (each side)
        internal static float PeerRelease = .12f; // share of the clearance given back per frame
        internal static float PeerBand = .001f;   // clearance beyond the gap where a push is simply kept
        // Node clearance from the other skin where the skins meet: surface nodes sit about
        // 1 mm under the skin they drive, so this leaves the two skins about touching.
        internal static float PeerGap = .0015f;
        internal static float PeerNormalBlend = .3f; // share of this frame's surface normal in the held direction
        // The shares above are per frame at this rate. A shorter frame takes the part of them that
        // belongs to its time, so contact is as fast and as steady at 90 FPS as at 45; a longer one
        // takes them once (more would overshoot, each side answering the other's last result).
        internal static float PeerReferenceRate = 45f; // 0: the shares are taken every frame
        float stepRelax, stepRelease, stepBlend, stepFrames = 1f;
        void PeerShares(float dt)
        {
            float frames = PeerReferenceRate > 0f ? Math.Max(0f, Math.Min(1f, dt * PeerReferenceRate)) : 1f;
            stepRelax = ShareOver(PeerRelax, frames); stepRelease = ShareOver(PeerRelease, frames);
            stepBlend = ShareOver(PeerNormalBlend, frames); stepFrames = frames;
        }
        static float ShareOver(float share, float frames)
        {
            share = Math.Max(0f, Math.Min(1f, share));
            return frames >= 1f ? share : 1f - (float)Math.Pow(1f - share, frames);
        }
        float[] peerV;
        void PreparePeerSeparation(C2FastSoftParams p, C2FastColliders c, bool fresh)
        {
            peerGridValid = false;
            foreach (Region g in regions) { if (fresh || !PeerSeparation) { Array.Clear(g.PeerCorr, 0, g.PeerCorr.Length); Array.Clear(g.PeerOn, 0, g.N); } Array.Clear(g.PeerSeen, 0, g.N); g.PeerNodes = 0; }
            if (PeerSeparation) PreparePeerSeparationCore(p, c);
            // Skin the other skin no longer reaches is free. Skin in contact is held on the
            // outside of the other skin while the tissue solves (a contact, like a hand's): its
            // target and rest shape stay its own, so the pressed breast keeps its volume and
            // bulges around the contact instead of taking the flat shape.
            foreach (Region g in regions)
            {
                int held = 0;
                for (int i = 0; i < g.N; ++i)
                {
                    if (g.PeerOn[i] && !g.PeerSeen[i]) { g.PeerOn[i] = false; int l = i * 3; g.PeerCorr[l] = g.PeerCorr[l + 1] = g.PeerCorr[l + 2] = 0; }
                    g.PeerPressed[i] = g.PeerOn[i] && !g.IsInterior[i] && !g.IsPin[i];
                    if (g.PeerPressed[i]) held++;
                }
                g.PeerNodes = held;
            }
        }
        internal static float PeerCell = .015f;
        // Peer skin topology (fixed per triangle array): triangles around each peer vertex.
        int[] peerTopoKey, peerVtStart = new int[1], peerVtItems = new int[0];
        int[] gCount = new int[1], gStart = new int[2], gItems = new int[0];
        void PreparePeerSeparationCore(C2FastSoftParams p, C2FastColliders c)
        {
            if (c == null || c.PeerVertices == null || c.PeerTriangles == null) return;
            float[] fv = c.PeerVertices; int[] f = c.PeerTriangles; int nv = fv.Length / 3, nf = f.Length / 3;
            if (!ReferenceEquals(peerTopoKey, f))
            {
                for (int i = 0; i < f.Length; ++i) if (f[i] < 0 || f[i] >= nv) return;
                peerVtStart = new int[nv + 1];
                for (int i = 0; i < f.Length; ++i) peerVtStart[f[i] + 1]++;
                for (int i = 0; i < nv; ++i) peerVtStart[i + 1] += peerVtStart[i];
                peerVtItems = new int[f.Length]; int[] fill = new int[nv];
                for (int i = 0; i < f.Length; ++i) { int vv = f[i]; peerVtItems[peerVtStart[vv] + fill[vv]++] = i / 3; }
                peerTopoKey = f;
            }
            else if (peerVtStart.Length != nv + 1) return;
            float gap = Math.Max(0f, PeerGap), relax = stepRelax, r = PeerReach, rimGive = PeerRimGive * stepFrames;
            // This tissue's targets as pushed so far (her own breasts' separation and the kept push in them).
            if (peerV == null || peerV.Length != tCur.Length) peerV = new float[tCur.Length];
            // Measured where the skin is now (moved along with the body), not where its target
            // is: pressed tissue slides sideways, and a target outside can have its skin inside.
            for (int i = 0; i < x.Length; ++i) peerV[i] = x[i] + tCur[i] - tPrev[i];
            PeerVertexNormals(fv, f);
            float[] v = peerV;
            // Where the shapes can meet: this tissue's movable nodes, grown by the reach.
            float bx0 = float.MaxValue, by0 = float.MaxValue, bz0 = float.MaxValue, bx1 = float.MinValue, by1 = float.MinValue, bz1 = float.MinValue;
            foreach (Region g in regions)
                for (int i = 0; i < g.N; ++i)
                {
                    if (g.IsPin[i]) continue;
                    int a = (g.Offset + i) * 3;
                    if (v[a] < bx0) bx0 = v[a]; if (v[a] > bx1) bx1 = v[a]; if (v[a + 1] < by0) by0 = v[a + 1]; if (v[a + 1] > by1) by1 = v[a + 1];
                    if (v[a + 2] < bz0) bz0 = v[a + 2]; if (v[a + 2] > bz1) bz1 = v[a + 2];
                }
            bx0 -= r; by0 -= r; bz0 -= r; bx1 += r; by1 += r; bz1 += r;
            // Peer vertices inside that box, and their own box.
            float fx0 = float.MaxValue, fy0 = float.MaxValue, fz0 = float.MaxValue, fx1 = float.MinValue, fy1 = float.MinValue, fz1 = float.MinValue; int inBox = 0;
            for (int i = 0; i < nv; ++i)
            {
                float px = fv[i * 3], py = fv[i * 3 + 1], pz = fv[i * 3 + 2];
                if (!(px >= bx0 && px <= bx1 && py >= by0 && py <= by1 && pz >= bz0 && pz <= bz1)) continue;
                ++inBox;
                if (px < fx0) fx0 = px; if (px > fx1) fx1 = px; if (py < fy0) fy0 = py; if (py > fy1) fy1 = py; if (pz < fz0) fz0 = pz; if (pz > fz1) fz1 = pz;
            }
            if (inBox == 0) return;
            // Grid over those peer vertices; a node searches the cells within the reach of it.
            float cell = Math.Max(.005f, PeerCell);
            float gx0 = fx0 - 1e-4f, gy0 = fy0 - 1e-4f, gz0 = fz0 - 1e-4f;
            int Nx = (int)Math.Ceiling((fx1 - gx0 + 1e-4f) / cell), Ny = (int)Math.Ceiling((fy1 - gy0 + 1e-4f) / cell), Nz = (int)Math.Ceiling((fz1 - gz0 + 1e-4f) / cell);
            while ((long)Nx * Ny * Nz > 200000) { cell *= 1.5f; Nx = (int)Math.Ceiling((fx1 - gx0 + 1e-4f) / cell); Ny = (int)Math.Ceiling((fy1 - gy0 + 1e-4f) / cell); Nz = (int)Math.Ceiling((fz1 - gz0 + 1e-4f) / cell); }
            Nx = Math.Max(1, Nx); Ny = Math.Max(1, Ny); Nz = Math.Max(1, Nz);
            int cells = Nx * Ny * Nz, span = Math.Max(1, (int)Math.Ceiling(r / cell));
            pgx0 = gx0; pgy0 = gy0; pgz0 = gz0; pgCell = cell; pgNx = Nx; pgNy = Ny; pgNz = Nz; pgV = fv; pgF = f;
            if (gCount.Length < cells) { gCount = new int[cells]; gStart = new int[cells + 1]; }
            Array.Clear(gCount, 0, cells);
            if (gItems.Length < inBox) gItems = new int[Math.Max(inBox, gItems.Length * 2)];
            for (int pass = 0; pass < 2; ++pass)
            {
                if (pass == 1) { int run = 0; for (int q = 0; q < cells; ++q) { gStart[q] = run; run += gCount[q]; gCount[q] = 0; } gStart[cells] = run; }
                for (int i = 0; i < nv; ++i)
                {
                    float px = fv[i * 3], py = fv[i * 3 + 1], pz = fv[i * 3 + 2];
                    if (!(px >= bx0 && px <= bx1 && py >= by0 && py <= by1 && pz >= bz0 && pz <= bz1)) continue;
                    int q = (Clamp((int)((pz - gz0) / cell), Nz) * Ny + Clamp((int)((py - gy0) / cell), Ny)) * Nx + Clamp((int)((px - gx0) / cell), Nx);
                    if (pass == 0) gCount[q]++; else gItems[gStart[q] + gCount[q]++] = i;
                }
            }
            // Cells with a vertex of the other skin within two cells: a point anywhere else has
            // nothing within the short searches (fresh nodes, the shown skin) and is skipped at once.
            if (pgNear.Length < cells) pgNear = new bool[Math.Max(cells, pgNear.Length * 2)];
            Array.Clear(pgNear, 0, cells);
            for (int q = 0; q < cells; ++q)
            {
                if (gStart[q + 1] == gStart[q]) continue;
                int qi = q % Nx, qj = (q / Nx) % Ny, qk = q / (Nx * Ny);
                for (int k = Math.Max(0, qk - 2); k <= Math.Min(Nz - 1, qk + 2); ++k)
                    for (int j = Math.Max(0, qj - 2); j <= Math.Min(Ny - 1, qj + 2); ++j)
                    {
                        int row = (k * Ny + j) * Nx;
                        for (int ii = Math.Max(0, qi - 2); ii <= Math.Min(Nx - 1, qi + 2); ++ii) pgNear[row + ii] = true;
                    }
            }
            peerGridValid = true;
            // Nodes inside the other skin, or near enough to let a push go.
            float qx0 = fx0 - r, qy0 = fy0 - r, qz0 = fz0 - r, qx1 = fx1 + r, qy1 = fy1 + r, qz1 = fz1 + r, r2 = r * r;
            foreach (Region g in regions)
            {
                int o = g.Offset; float[] pc = g.PeerCorr;
                for (int i = 0; i < g.N; ++i)
                {
                    if (g.IsPin[i] || g.IsInterior[i]) continue;
                    int a = (o + i) * 3; float px = v[a], py = v[a + 1], pz = v[a + 2];
                    if (px < qx0 || px > qx1 || py < qy0 || py > qy1 || pz < qz0 || pz > qz1) continue;
                    // Nearest peer vertex within the reach.
                    int ci = (int)Math.Floor((px - gx0) / cell), cj = (int)Math.Floor((py - gy0) / cell), ck = (int)Math.Floor((pz - gz0) / cell);
                    // Rings of cells outward; rings 0..s-1 hold every vertex nearer than (s-1) cells.
                    // A node with no push yet only looks nearby: the skins come together a few mm a
                    // frame, and searching the full reach around every node of a close chest
                    // (thousands of cells each) made the contact itself lag.
                    int li0 = i * 3; bool held0 = g.PeerOn[i];
                    float hnx = g.PeerNormal[li0], hny = g.PeerNormal[li0 + 1], hnz = g.PeerNormal[li0 + 2];
                    if (!held0 && PeerFreshReach <= 2f * cell && !pgNear[(Clamp(ck, Nz) * Ny + Clamp(cj, Ny)) * Nx + Clamp(ci, Nx)]) continue;
                    float nr = held0 ? r : Math.Min(r, Math.Max(cell, PeerFreshReach));
                    int nspan = held0 ? span : Math.Max(1, (int)Math.Ceiling(nr / cell));
                    float bestV = nr * nr; int bv = -1;
                    for (int sr = 0; sr <= nspan + 1; ++sr)
                    {
                        float reached = (sr - 1) * cell; if (sr > 1 && bv >= 0 && bestV <= reached * reached) break;
                        for (int k = Math.Max(0, ck - sr); k <= Math.Min(Nz - 1, ck + sr); ++k)
                        {
                            bool kEdge = k == ck - sr || k == ck + sr;
                            for (int j = Math.Max(0, cj - sr); j <= Math.Min(Ny - 1, cj + sr); ++j)
                            {
                                bool jEdge = kEdge || j == cj - sr || j == cj + sr;
                                int row = (k * Ny + j) * Nx;
                                // Inside the ring's slab only its two end cells are new.
                                int iStep = jEdge || sr == 0 ? 1 : 2 * sr;
                                for (int ii = ci - sr; ii <= ci + sr; ii += iStep)
                                {
                                    if (ii < 0 || ii >= Nx) continue;
                                    int q = row + ii;
                                    for (int it = gStart[q], e = gStart[q + 1]; it < e; ++it)
                                    {
                                        int w = gItems[it] * 3; float dx = px - fv[w], dy = py - fv[w + 1], dz = pz - fv[w + 2], d2 = dx * dx + dy * dy + dz * dz;
                                        // In a fold both sides are near: the other side only wins when it is clearly nearer.
                                        if (held0 && peerVn[w] * hnx + peerVn[w + 1] * hny + peerVn[w + 2] * hnz < 0f) d2 *= PeerSwitch;
                                        if (d2 < bestV) { bestV = d2; bv = gItems[it]; }
                                    }
                                }
                            }
                        }
                    }
                    if (bv < 0) continue;
                    // The nearest point of the skin is on a triangle around that vertex.
                    float best = float.MaxValue, nx = 0, ny = 0, nz = 0, qx = 0, qy = 0, qz = 0; bool found = false; int bt = -1;
                    for (int it = peerVtStart[bv], e = peerVtStart[bv + 1]; it < e; ++it)
                    {
                        int t = peerVtItems[it]; float hx, hy, hz; ClosestOnFace(fv, f, t, px, py, pz, out hx, out hy, out hz);
                        float dx = px - hx, dy = py - hy, dz = pz - hz, d2 = dx * dx + dy * dy + dz * dz;
                        if (d2 >= best) continue;
                        int fa = f[t * 3] * 3, fb = f[t * 3 + 1] * 3, fc = f[t * 3 + 2] * 3;
                        float ux = fv[fb] - fv[fa], uy = fv[fb + 1] - fv[fa + 1], uz = fv[fb + 2] - fv[fa + 2], wx = fv[fc] - fv[fa], wy = fv[fc + 1] - fv[fa + 1], wz = fv[fc + 2] - fv[fa + 2];
                        float cx = uy * wz - uz * wy, cy = uz * wx - ux * wz, cz = ux * wy - uy * wx, l = (float)Math.Sqrt(cx * cx + cy * cy + cz * cz);
                        if (!(l > 1e-12f)) continue;
                        best = d2; nx = cx / l; ny = cy / l; nz = cz / l; qx = hx; qy = hy; qz = hz; found = true; bt = t;
                    }
                    if (!found) continue;
                    float sd = (px - qx) * nx + (py - qy) * ny + (pz - qz) * nz;
                    // Inside only straight under the skin: past the open rim of the breast skin the
                    // nearest point is an edge, and the offset runs along the body, not into it.
                    int li = i * 3, at = (o + i) * 3;
                    if (sd < 0 && -sd < .7f * (float)Math.Sqrt(best))
                    {
                        // Held skin at the rim stays as it is (slowly let go): dropping it here and
                        // catching it again a frame later made the rim pump.
                        if (held0) { g.PeerSeen[i] = true; pc[li] -= hnx * rimGive; pc[li + 1] -= hny * rimGive; pc[li + 2] -= hnz * rimGive; }
                        continue;
                    }
                    g.PeerSeen[i] = true;
                    float err = gap - sd;
                    if (!held0 && err <= 0) continue;
                    if (-err > PeerLetGo) { g.PeerSeen[i] = false; continue; }
                    if (PeerSmoothNormals) SmoothNormal(fv, f, bt, qx, qy, qz, ref nx, ref ny, ref nz);
                    // The held direction turns smoothly (the nearest face changes from frame to frame).
                    if (held0 && hnx * nx + hny * ny + hnz * nz > -.2f)
                    {
                        float b = stepBlend, sx2 = hnx + (nx - hnx) * b, sy2 = hny + (ny - hny) * b, sz2 = hnz + (nz - hnz) * b, sl = (float)Math.Sqrt(sx2 * sx2 + sy2 * sy2 + sz2 * sz2);
                        if (sl > 1e-6f) { nx = sx2 / sl; ny = sy2 / sl; nz = sz2 / sl; }
                    }
                    // The skin is held outside a plane across that direction. The plane is set from
                    // where the skin is: a share of the overlap ahead of it, or (once clear, past a
                    // small band) a share of the clearance behind it. Contact starting on skin that
                    // is already deep, or a turned direction, then never moves it in one jump.
                    float ox = tCur[at], oy = tCur[at + 1], oz = tCur[at + 2];
                    if (g.SepAny) { ox += g.SepCorr[li]; oy += g.SepCorr[li + 1]; oz += g.SepCorr[li + 2]; }
                    float now = (px - ox) * nx + (py - oy) * ny + (pz - oz) * nz, plane;
                    if (err > 0) plane = now + relax * err;
                    else
                    {
                        plane = held0 ? Math.Min(now, pc[li] * nx + pc[li + 1] * ny + pc[li + 2] * nz) : now;
                        if (-err > PeerBand) plane -= stepRelease * (-err - PeerBand);
                    }
                    g.PeerOn[i] = true;
                    g.PeerNormal[li] = nx; g.PeerNormal[li + 1] = ny; g.PeerNormal[li + 2] = nz;
                    pc[li] = nx * plane; pc[li + 1] = ny * plane; pc[li + 2] = nz * plane;
                }
            }
        }
        internal static float PeerSwitch = 4f;     // the other side of a fold must be this much nearer (squared)
        internal static float PeerRimGive = .0005f; // held skin at the open rim of the other skin is let go by this per frame
        internal static float PeerLetGo = .012f;   // clearance where a contact ends
        internal static bool PeerSmoothNormals = true;
        // The surface direction at a point of a face, blended from its corners: across the flat
        // faces themselves it would change in steps while skin slides over them.
        void SmoothNormal(float[] fv, int[] f, int t, float qx, float qy, float qz, ref float nx, ref float ny, ref float nz)
        {
            int a = f[t * 3] * 3, b = f[t * 3 + 1] * 3, c = f[t * 3 + 2] * 3;
            float ux = fv[b] - fv[a], uy = fv[b + 1] - fv[a + 1], uz = fv[b + 2] - fv[a + 2], wx = fv[c] - fv[a], wy = fv[c + 1] - fv[a + 1], wz = fv[c + 2] - fv[a + 2], dx = qx - fv[a], dy = qy - fv[a + 1], dz = qz - fv[a + 2];
            float uu = ux * ux + uy * uy + uz * uz, uw = ux * wx + uy * wy + uz * wz, ww = wx * wx + wy * wy + wz * wz, du = dx * ux + dy * uy + dz * uz, dw = dx * wx + dy * wy + dz * wz, den = uu * ww - uw * uw;
            if (!(den > 1e-20f)) return;
            float v = (ww * du - uw * dw) / den, w = (uu * dw - uw * du) / den, u = 1f - v - w; float[] n = peerVn;
            float sx = u * n[a] + v * n[b] + w * n[c], sy = u * n[a + 1] + v * n[b + 1] + w * n[c + 1], sz = u * n[a + 2] + v * n[b + 2] + w * n[c + 2], l = (float)Math.Sqrt(sx * sx + sy * sy + sz * sz);
            if (!(l > 1e-9f) || (sx * nx + sy * ny + sz * nz) < .3f * l) return;
            nx = sx / l; ny = sy / l; nz = sz / l;
        }
        float[] peerVn;
        void PeerVertexNormals(float[] fv, int[] f)
        {
            if (peerVn == null || peerVn.Length != fv.Length) peerVn = new float[fv.Length]; else Array.Clear(peerVn, 0, peerVn.Length);
            float[] n = peerVn;
            for (int t = 0; t + 2 < f.Length; t += 3)
            {
                int a = f[t] * 3, b = f[t + 1] * 3, c = f[t + 2] * 3;
                float ux = fv[b] - fv[a], uy = fv[b + 1] - fv[a + 1], uz = fv[b + 2] - fv[a + 2], wx = fv[c] - fv[a], wy = fv[c + 1] - fv[a + 1], wz = fv[c + 2] - fv[a + 2];
                float cx = uy * wz - uz * wy, cy = uz * wx - ux * wz, cz = ux * wy - uy * wx;
                n[a] += cx; n[a + 1] += cy; n[a + 2] += cz; n[b] += cx; n[b + 1] += cy; n[b + 2] += cz; n[c] += cx; n[c + 1] += cy; n[c + 2] += cz;
            }
            for (int i = 0; i + 2 < n.Length; i += 3)
            {
                float l = (float)Math.Sqrt(n[i] * n[i] + n[i + 1] * n[i + 1] + n[i + 2] * n[i + 2]);
                if (l > 1e-12f) { n[i] /= l; n[i + 1] /= l; n[i + 2] /= l; }
            }
        }
        // The grid over the other skin's vertices from this step's contact search (valid until
        // the next step); the display reuses it.
        bool peerGridValid; float pgx0, pgy0, pgz0, pgCell; int pgNx, pgNy, pgNz; float[] pgV; int[] pgF; bool[] pgNear = new bool[0];
        internal static float PeerShowShare = .5f;
        // Clearance between the two rendered skins: skins at the same place show through each
        // other in patches that flicker.
        internal static float PeerShowGap = .0006f;
        // The rendered skin (rows of o, world) out of the other character's skin: each side moves
        // its share of the overlap, so the two skins meet. Contacts in the solve are on its coarse
        // nodes; between them, and around a firm nipple, the finer skin could still pass inside.
        internal void ProjectOnPeer(float[] o, int[] rows) { ProjectOnPeer(o, rows, PeerShowShare); }
        internal void ProjectOnPeer(float[] o, int[] rows, float showShare)
        {
            if (!peerGridValid || rows == null || o == null) return;
            float[] fv = pgV; int[] f = pgF; float cell = pgCell, share = Math.Max(0f, Math.Min(1f, showShare));
            int Nx = pgNx, Ny = pgNy, Nz = pgNz;
            float reach = Math.Min(PeerReach, 2.5f * cell), reach2 = reach * reach;
            for (int q = 0; q < rows.Length; ++q)
            {
                int a = rows[q] * 3; if (a < 0 || a + 2 >= o.Length) continue;
                float px = o[a], py = o[a + 1], pz = o[a + 2];
                int ci = (int)Math.Floor((px - pgx0) / cell), cj = (int)Math.Floor((py - pgy0) / cell), ck = (int)Math.Floor((pz - pgz0) / cell);
                if (ci < -2 || cj < -2 || ck < -2 || ci > Nx + 1 || cj > Ny + 1 || ck > Nz + 1) continue;
                if (!pgNear[(Clamp(ck, Nz) * Ny + Clamp(cj, Ny)) * Nx + Clamp(ci, Nx)]) continue;
                float bestV = reach2; int bv = -1;
                for (int k = Math.Max(0, ck - 2); k <= Math.Min(Nz - 1, ck + 2); ++k)
                    for (int j = Math.Max(0, cj - 2); j <= Math.Min(Ny - 1, cj + 2); ++j)
                    {
                        int row = (k * Ny + j) * Nx;
                        for (int ii = Math.Max(0, ci - 2); ii <= Math.Min(Nx - 1, ci + 2); ++ii)
                            for (int it = gStart[row + ii], e = gStart[row + ii + 1]; it < e; ++it)
                            {
                                int w = gItems[it] * 3; float dx = px - fv[w], dy = py - fv[w + 1], dz = pz - fv[w + 2], d2 = dx * dx + dy * dy + dz * dz;
                                if (d2 < bestV) { bestV = d2; bv = gItems[it]; }
                            }
                    }
                if (bv < 0) continue;
                float best = float.MaxValue, nx = 0, ny = 0, nz = 0, hx = 0, hy = 0, hz = 0; bool found = false; int bt = -1;
                for (int it = peerVtStart[bv], e = peerVtStart[bv + 1]; it < e; ++it)
                {
                    int t = peerVtItems[it]; float qx, qy, qz; ClosestOnFace(fv, f, t, px, py, pz, out qx, out qy, out qz);
                    float dx = px - qx, dy = py - qy, dz = pz - qz, d2 = dx * dx + dy * dy + dz * dz;
                    if (d2 >= best) continue;
                    int fa = f[t * 3] * 3, fb = f[t * 3 + 1] * 3, fc = f[t * 3 + 2] * 3;
                    float ux = fv[fb] - fv[fa], uy = fv[fb + 1] - fv[fa + 1], uz = fv[fb + 2] - fv[fa + 2], wx = fv[fc] - fv[fa], wy = fv[fc + 1] - fv[fa + 1], wz = fv[fc + 2] - fv[fa + 2];
                    float cx = uy * wz - uz * wy, cy = uz * wx - ux * wz, cz = ux * wy - uy * wx, l = (float)Math.Sqrt(cx * cx + cy * cy + cz * cz);
                    if (!(l > 1e-12f)) continue;
                    best = d2; nx = cx / l; ny = cy / l; nz = cz / l; hx = qx; hy = qy; hz = qz; found = true; bt = t;
                }
                if (!found) continue;
                float sd = (px - hx) * nx + (py - hy) * ny + (pz - hz) * nz;
                if (sd >= PeerShowGap || Math.Abs(sd) < .7f * (float)Math.Sqrt(best)) continue; // clear, or past the open rim
                float m = (PeerShowGap - sd) * share;
                if (PeerSmoothNormals) SmoothNormal(fv, f, bt, hx, hy, hz, ref nx, ref ny, ref nz);
                o[a] = px + nx * m; o[a + 1] = py + ny * m; o[a + 2] = pz + nz * m;
            }
        }

        // Test probe: largest target correction per region (mm).
        internal string NativeSeparationState()
        {
            var sb = new System.Text.StringBuilder();
            foreach (Region g in regions)
            {
                float m = 0; int count = 0; float[] c = g.SepCorr;
                float moved = 0;
                for (int i = 0; i < g.N; ++i)
                {
                    float l = (float)Math.Sqrt(c[i * 3] * c[i * 3] + c[i * 3 + 1] * c[i * 3 + 1] + c[i * 3 + 2] * c[i * 3 + 2]); if (l > 0) { ++count; if (l > m) m = l; }
                    if (l > 0) { int a = (g.Offset + i) * 3; float dx = x[a] - tCur[a], dy = x[a + 1] - tCur[a + 1], dz = x[a + 2] - tCur[a + 2]; moved = Math.Max(moved, (float)Math.Sqrt(dx * dx + dy * dy + dz * dz)); }
                }
                sb.Append(count + " targets moved, most " + (m * 1000).ToString("F1") + " mm (tissue moved " + (moved * 1000).ToString("F1") + " mm); ");
            }
            return sb.ToString();
        }
        internal static float SeparationStep = .0003f; // largest separation move per contact pass (eases in)
        internal static float SeparationReach = .08f;  // breasts are kept apart within this distance of anything touching them

        // Breasts are kept apart only where something else touches them (a squeeze, a shaft between):
        // elsewhere their animated shapes may overlap a little at the cleavage, and pushing that apart
        // would change the look at rest and keep the soft body from resting.
        void MarkNearExternal(Region g, C2FastColliders c)
        {
            int o = g.Offset; float reach = SeparationReach;
            for (int i = 0; i < g.N; ++i)
            {
                bool near = false;
                {
                    int a = (o + i) * 3; float px = x[a], py = x[a + 1], pz = x[a + 2];
                    for (int k = 0; k < c.SphereCount && !near; ++k)
                    {
                        int b = k * 4; float r = c.Spheres[b + 3] + reach, dx = px - c.Spheres[b], dy = py - c.Spheres[b + 1], dz = pz - c.Spheres[b + 2];
                        near = dx * dx + dy * dy + dz * dz < r * r;
                    }
                    float[] q = c.Capsules;
                    for (int k = 0; k < c.CapsuleCount && !near; ++k)
                    {
                        int b = k * 7; float r = c.CapsuleReach(k) + reach;
                        float abx = q[b + 3] - q[b], aby = q[b + 4] - q[b + 1], abz = q[b + 5] - q[b + 2], apx = px - q[b], apy = py - q[b + 1], apz = pz - q[b + 2];
                        float ab2 = abx * abx + aby * aby + abz * abz, u = ab2 > 1e-12f ? (apx * abx + apy * aby + apz * abz) / ab2 : 0f; u = u < 0 ? 0 : u > 1 ? 1 : u;
                        float dx = apx - abx * u, dy = apy - aby * u, dz = apz - abz * u;
                        near = dx * dx + dy * dy + dz * dz < r * r;
                    }
                }
                int si = g.SurfaceIndex[i];
                if (!near && si >= 0 && g.CandStart[si + 1] > g.CandStart[si]) near = true;
                if (!near && c != null && c.SdfCount > 0)
                {
                    int a = (o + i) * 3; float px = x[a], py = x[a + 1], pz = x[a + 2]; float[] B = c.SdfBounds;
                    for (int k = 0; k < c.SdfCount && !near; ++k)
                    {
                        int b = k * 6;
                        near = px > B[b] - reach && py > B[b + 1] - reach && pz > B[b + 2] - reach && px < B[b + 3] + reach && py < B[b + 4] + reach && pz < B[b + 5] + reach;
                    }
                }
                g.NearExternal[i] = near;
            }
        }
        internal static float SeparationShare = .5f; // share of the frame-start overlap each side resolves

        // Test probe: movable skin nodes of each breast inside the other breast (current shapes).
        internal string PartnerOverlap()
        {
            if (regions.Length != 2) return "n/a";
            var sb = new System.Text.StringBuilder();
            for (int r = 0; r < 2; ++r)
            {
                Region g = regions[r]; int[] f = g.PartnerFaces; int nf = f.Length / 3, count = 0; float deepest = 0;
                for (int i = 0; i < g.N; ++i)
                {
                    if (g.IsPin[i] || g.IsInterior[i]) continue;
                    int a = (g.Offset + i) * 3; float px = x[a], py = x[a + 1], pz = x[a + 2];
                    float best = float.MaxValue, sd = 0;
                    for (int t = 0; t < nf; ++t)
                    {
                        float qx, qy, qz; ClosestOnFace(x, f, t, px, py, pz, out qx, out qy, out qz);
                        float dx = px - qx, dy = py - qy, dz = pz - qz, d2 = dx * dx + dy * dy + dz * dz;
                        if (d2 >= best) continue;
                        int fa = f[t * 3] * 3, fb = f[t * 3 + 1] * 3, fc = f[t * 3 + 2] * 3;
                        float ux = x[fb] - x[fa], uy = x[fb + 1] - x[fa + 1], uz = x[fb + 2] - x[fa + 2], wx = x[fc] - x[fa], wy = x[fc + 1] - x[fa + 1], wz = x[fc + 2] - x[fa + 2];
                        float nx = uy * wz - uz * wy, ny = uz * wx - ux * wz, nz = ux * wy - uy * wx, l = (float)Math.Sqrt(nx * nx + ny * ny + nz * nz);
                        if (!(l > 1e-12f)) continue;
                        best = d2; sd = (dx * nx + dy * ny + dz * nz) / l;
                    }
                    if (best < .03f * .03f && sd < -.001f) { count++; if (-sd > deepest) deepest = -sd; }
                }
                sb.Append("breast " + r + ": " + count + " skin nodes inside the other, deepest " + (deepest * 1000).ToString("F1") + " mm; ");
            }
            return sb.ToString();
        }

        internal static void ClosestOnFace(float[] v, int[] f, int t, float px, float py, float pz, out float rx, out float ry, out float rz)
        {
            int a = f[t * 3] * 3, b = f[t * 3 + 1] * 3, d = f[t * 3 + 2] * 3;
            float ax = v[a], ay = v[a + 1], az = v[a + 2];
            float abx = v[b] - ax, aby = v[b + 1] - ay, abz = v[b + 2] - az;
            float acx = v[d] - ax, acy = v[d + 1] - ay, acz = v[d + 2] - az;
            float apx = px - ax, apy = py - ay, apz = pz - az;
            float d1 = abx * apx + aby * apy + abz * apz, d2 = acx * apx + acy * apy + acz * apz;
            if (d1 <= 0 && d2 <= 0) { rx = ax; ry = ay; rz = az; return; }
            float bpx = px - v[b], bpy = py - v[b + 1], bpz = pz - v[b + 2];
            float d3 = abx * bpx + aby * bpy + abz * bpz, d4 = acx * bpx + acy * bpy + acz * bpz;
            if (d3 >= 0 && d4 <= d3) { rx = v[b]; ry = v[b + 1]; rz = v[b + 2]; return; }
            float vc = d1 * d4 - d3 * d2;
            if (vc <= 0 && d1 >= 0 && d3 <= 0) { float w = d1 / (d1 - d3); rx = ax + w * abx; ry = ay + w * aby; rz = az + w * abz; return; }
            float cpx = px - v[d], cpy = py - v[d + 1], cpz = pz - v[d + 2];
            float d5 = abx * cpx + aby * cpy + abz * cpz, d6 = acx * cpx + acy * cpy + acz * cpz;
            if (d6 >= 0 && d5 <= d6) { rx = v[d]; ry = v[d + 1]; rz = v[d + 2]; return; }
            float vb = d5 * d2 - d1 * d6;
            if (vb <= 0 && d2 >= 0 && d6 <= 0) { float w = d2 / (d2 - d6); rx = ax + w * acx; ry = ay + w * acy; rz = az + w * acz; return; }
            float va = d3 * d6 - d5 * d4;
            if (va <= 0 && (d4 - d3) >= 0 && (d5 - d6) >= 0)
            {
                float w = (d4 - d3) / ((d4 - d3) + (d5 - d6));
                rx = v[b] + w * (v[d] - v[b]); ry = v[b + 1] + w * (v[d + 1] - v[b + 1]); rz = v[b + 2] + w * (v[d + 2] - v[b + 2]); return;
            }
            float denom = 1f / (va + vb + vc), vv = vb * denom, ww = vc * denom;
            rx = ax + abx * vv + acx * ww; ry = ay + aby * vv + acy * ww; rz = az + abz * vv + acz * ww;
        }
        internal static bool ExtraContactPass = true;
        internal static bool ContactAfterClamp = true;
        // One-sided contacts: a prop pushes the breast only from outside. A prop that got inside
        // the tissue (placed there, or pushed through the skin) is ignored where it is inside, so
        // moving it does not drag the breast from within. Distance-grid props (Studio items) keep
        // a per-node contact history (see Collide); spheres, capsules and meshes (hands, bodies)
        // are not affected (as in 0.3.5).
        internal static bool OneSided = true;
        internal static bool PropFriction = true; // friction relative to the moving prop surface (0.3.6)
        float propGrip = .25f;                       // C2FastSoftParams.PropGrip of this step
        internal static float GripMaxMu = 2f;
        internal static float GripFrom = .015f, GripFull = .045f; // pressed this far from the animated shape: grip starts / is full
        internal static float PressedDeviation = .30f; // deviation limit for tissue a collider is pressing (safety cap only)
        internal static float OutwardLimit = .7f;      // skin projection: largest cosine between a push and the tissue's outward direction
        internal static float StartOutwardLimit = .7f; // a skin contact with no history is from outside unless it pushes the skin this far outward
        internal static float EntryDepth = .006f;      // a new contact deeper than this (plus this substep's motion) is a prop already inside
        internal static bool OutwardFromCurrent = true; // outward directions from the current (deformed) shape, not the animated one
        internal static float ReleaseGap = .003f; // contact memory ends this far outside the prop

        internal void Step(float[] targets, float dt, C2FastSoftParams p, C2FastColliders colliders, bool paused)
        {
            long started = System.Diagnostics.Stopwatch.GetTimestamp(); propGrip = p.PropGrip;
            Array.Copy(targets, tCur, nodeCount * 3);
            bool fresh = !initialized;
            if (!initialized || TeleportDetected())
            {
                fresh = true;
                Array.Copy(tCur, x, x.Length); Array.Copy(tCur, tPrev, x.Length); Array.Clear(v, 0, v.Length);
                foreach (Region g in regions) { Array.Clear(g.Hang, 0, g.Hang.Length); g.Qx = g.Qy = g.Qz = 0; g.Qw = 1; g.Bx = g.By = g.Bz = 0; g.Bw = 1; Array.Clear(g.SideMemo, 0, g.SideMemo.Length); Array.Clear(g.InsideMask, 0, g.InsideMask.Length); Array.Clear(g.TouchMask, 0, g.TouchMask.Length); }
                initialized = true;
            }
            if (paused || !(dt > 0)) { LastSubsteps = 0; Finish(started); return; }
            // A long frame is simulated as a short one with substeps no longer than usual:
            // a coarse substep lets the springs pull pressed skin deep enough into a prop
            // that the contact pushes it out of the far side.
            dt = Math.Min(dt, 1f / 20f);
            int steps = Math.Max(2, Math.Min(MaxSubsteps, (int)Math.Ceiling(dt * Math.Max(120, p.SubstepHz))));
            float inv = 1f / dt;
            if (p.DeformationOnly)
            {
                // Keep each node's velocity relative to the animated motion: the body's own
                // acceleration then does not make the tissue lag or swing.
                for (int i = 0; i < x.Length; ++i)
                {
                    float nv = (tCur[i] - tPrev[i]) * inv;
                    v[i] += fresh ? nv : nv - tVel[i];
                    tVel[i] = nv;
                }
            }
            else for (int i = 0; i < x.Length; ++i) tVel[i] = (tCur[i] - tPrev[i]) * inv;
            contactCounter = 0;
            bool separate = p.Separation && regions.Length == 2;
            if (separate)
            {
                if (xFrame == null || xFrame.Length != x.Length) xFrame = new float[x.Length];
                Array.Copy(x, xFrame, x.Length);
            }
            foreach (Region g in regions) { g.PartnerActive = false; if (separate) PreparePartner(g); }
            PrepareNativeSeparation(p, separate, fresh);
            PeerShares(dt);
            PreparePeerSeparation(p, colliders, fresh);
            if (colliders != null) MatchCapsules(colliders);
            handSpeed = HandSpeed(colliders, inv);
            separationGap = Math.Max(0f, p.SeparationGap);
            if (helper != null)
            {
                helperRegion = regions[1]; helperDt = dt; helperSteps = steps; helperParams = p; helperColliders = colliders;
                helperError = null; helperGo.Set();
                SolveRegion(regions[0], dt, steps, p, colliders);
                for (int r = 2; r < regions.Length; ++r) SolveRegion(regions[r], dt, steps, p, colliders);
                helperDone.WaitOne();
                if (helperError != null) throw new InvalidOperationException("region solver failed", helperError);
            }
            else foreach (Region g in regions) SolveRegion(g, dt, steps, p, colliders);
            Array.Copy(tCur, tPrev, x.Length);
            if (colliders != null)
            {
                int nc = colliders.CapsuleCount;
                if (capPrev.Length < nc * 7) capPrev = new float[nc * 7];
                Array.Copy(colliders.Capsules, capPrev, nc * 7); capPrevCount = nc;
                if (capPrevEnds.Length < nc) capPrevEnds = new float[nc]; Array.Copy(colliders.CapsuleEnds, capPrevEnds, nc);
                if (capPrevWide.Length < nc * 5) capPrevWide = new float[nc * 5]; Array.Copy(colliders.Wide, capPrevWide, nc * 5);
            }
            else capPrevCount = 0;
            LastSubsteps = steps; LastContacts = contactCounter;
            Finish(started);
        }

        void Finish(long started)
        { LastMilliseconds = (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000.0 / System.Diagnostics.Stopwatch.Frequency; }

        bool TeleportDetected()
        {
            foreach (Region g in regions)
                foreach (int pin in g.Pins)
                {
                    int a = (g.Offset + pin) * 3;
                    float dx = tCur[a] - tPrev[a], dy = tCur[a + 1] - tPrev[a + 1], dz = tCur[a + 2] - tPrev[a + 2];
                    if (!(dx * dx + dy * dy + dz * dz < .3f * .3f)) return true;
                }
            return false;
        }

        void HelperLoop()
        {
            while (true)
            {
                helperGo.WaitOne();
                if (helperExit) return;
                try { SolveRegion(helperRegion, helperDt, helperSteps, helperParams, helperColliders); }
                catch (Exception error) { helperError = error; }
                helperDone.Set();
            }
        }

        // The rib cage behind each breast (null: none), following the body before each step.
        internal C2RibCage Ribs;
        internal static float RibGive = .006f;   // tissue may go this far under the chest's skin (the skin itself less: C2RibCage.Give)
        internal static float RibGrip = 1f;
        internal static float RibWatch = .03f;   // only tissue this near the ribs at the start of the frame is looked at
        // Nodes near the ribs, and how low each may go: where it lies by itself, if that is lower.
        void PrepareRibs(Region g)
        {
            g.RibCount = 0; if (Ribs == null) return;
            if (g.RibNodes == null) { g.RibNodes = new int[g.N]; g.RibLow = new float[g.N]; }
            for (int i = 0; i < g.N; ++i)
            {
                if (g.IsPin[i]) continue;
                int a = (g.Offset + i) * 3; float d, nx, ny, nz, own;
                // Where it would be had it only followed the body this frame.
                if (!Ribs.Above(g.RibSide, x[a] + tCur[a] - tPrev[a], x[a + 1] + tCur[a + 1] - tPrev[a + 1], x[a + 2] + tCur[a + 2] - tPrev[a + 2], out d, out nx, out ny, out nz) || d > RibWatch) continue;
                float low = -RibGive; if (Ribs.Above(g.RibSide, tCur[a], tCur[a + 1], tCur[a + 2], out own, out nx, out ny, out nz)) low = Math.Min(low, own - RibGive);
                g.RibNodes[g.RibCount] = i; g.RibLow[g.RibCount++] = low;
            }
        }
        // Last word over contacts: whatever presses, the breast stops at the ribs.
        void HoldOffRibs(Region g, float beta, float share)
        {
            for (int q = 0; q < g.RibCount; ++q)
            {
                int a = (g.Offset + g.RibNodes[q]) * 3; float d, nx, ny, nz;
                if (!Ribs.Above(g.RibSide, x[a] + beta * (tCur[a] - tPrev[a]), x[a + 1] + beta * (tCur[a + 1] - tPrev[a + 1]), x[a + 2] + beta * (tCur[a + 2] - tPrev[a + 2]), out d, out nx, out ny, out nz)) continue;
                float push = g.RibLow[q] - d; if (!(push > 0f)) continue;
                x[a] += nx * push; x[a + 1] += ny * push; x[a + 2] += nz * push;
                // Pinched between hand and ribs it does not slide: friction, up to RibGrip times the push.
                float sx = x[a] - pPrev[a] - share * (tCur[a] - tPrev[a]), sy = x[a + 1] - pPrev[a + 1] - share * (tCur[a + 1] - tPrev[a + 1]), sz = x[a + 2] - pPrev[a + 2] - share * (tCur[a + 2] - tPrev[a + 2]);
                float sn = sx * nx + sy * ny + sz * nz; sx -= sn * nx; sy -= sn * ny; sz -= sn * nz; float sl = (float)Math.Sqrt(sx * sx + sy * sy + sz * sz); if (sl < 1e-9f) continue;
                float k = Math.Min(1f, RibGrip * push / sl); x[a] -= k * sx; x[a + 1] -= k * sy; x[a + 2] -= k * sz;
            }
        }

        void SolveRegion(Region g, float dt, int steps, C2FastSoftParams p, C2FastColliders colliders)
        {
            int n = g.N, o = g.Offset;
            float h = dt / steps, h2 = h * h;
            float[] ew = p.ElasticityWeights, dw = p.DampingWeights;
            bool ewOk = ew != null && ew.Length == nodeCount, dwOk = dw != null && dw.Length == nodeCount;
            // Rest measures follow the animated shape at the end of this frame (with the overlap in it
            // taken out where the breasts' animated shapes overlap: the flattened cleavage is their rest).
            int[] tets = g.Tets;
            if (g.SepAny)
            {
                float[] T = g.SepT, cr = g.SepCorr;
                for (int i = 0; i < n; ++i) { int a = (o + i) * 3, l = i * 3; T[l] = tCur[a] + cr[l]; T[l + 1] = tCur[a + 1] + cr[l + 1]; T[l + 2] = tCur[a + 2] + cr[l + 2]; }
                for (int e = 0; e < g.Edges.Length; e += 2) g.EdgeLen[e / 2] = Dist(T, g.Edges[e], g.Edges[e + 1]);
                for (int t = 0; t < tets.Length; t += 4) g.TetVol[t / 4] = Volume(T, 0, tets[t], tets[t + 1], tets[t + 2], tets[t + 3]);
            }
            else
            {
                for (int e = 0; e < g.Edges.Length; e += 2)
                    g.EdgeLen[e / 2] = Dist(tCur, o + g.Edges[e], o + g.Edges[e + 1]);
                for (int t = 0; t < tets.Length; t += 4)
                    g.TetVol[t / 4] = Volume(tCur, o, tets[t], tets[t + 1], tets[t + 2], tets[t + 3]);
            }
            if (p.SmoothFolds && SkinBend > 0f) PrepareRings(g);
            PrepareRibs(g);
            ComputeGravity(g, p);
            if (p.DeformationOnly) { g.Gx = g.Gy = g.Gz = 0; }
            if (colliders != null) PrepareMeshCandidates(g, colliders);
            if (colliders != null) { PreparePrimitiveCandidates(g, colliders); LearnHang(g, p.DeformationOnly, dt); MarkLetGo(g, SlipReach, colliders.SdfCount > 0); }
            if (g.PartnerActive) { if (colliders != null) MarkNearExternal(g, colliders); else g.PartnerActive = false; }
            if (colliders != null) PrepareOneSided(g, colliders, steps);
            // Material constants.
            float nu = g.Lambda / (2f * (g.Lambda + g.Mu));
            float elasticity = Math.Max(.05f, p.Elasticity);
            if (p.HeldElasticity != 1f || (p.LooseBase > 0f || p.Together > 0f) && !p.DeformationOnly)
            {
                bool held = false;
                for (int i = 0; i < g.N && !held; ++i) held = g.Pressed[i] || g.Sucked[i] || g.PeerPressed[i] || g.TouchMask[i] != 0;
                g.Held = held ? Math.Min(1f, g.Held + dt / HeldIn) : Math.Max(0f, g.Held - dt / HeldOut);
                elasticity = Math.Max(.05f, p.Elasticity * (1f + (p.HeldElasticity - 1f) * g.Held));
            }
            // Swaying by itself the breast is held as before: loose only while something touches it.
            LoosenBase(g, Math.Max(0f, Math.Min(1f, p.LooseBase)) * (p.DeformationOnly ? 1f : g.Held));
            float young = 2f * g.Mu * (1f + nu) * elasticity;
            float lambda = g.Lambda * elasticity * Math.Max(.05f, p.VolumeStiffness);
            float omegaTip = (float)(2 * Math.PI) * Math.Max(.2f, p.GoalFrequency);
            float baseRatio = 1f + .5f * Math.Max(0f, p.Support);
            float coreRatio = 1f + .25f * Math.Max(0f, p.CoreSupport);
            float zeta = Math.Max(0f, p.GoalDampingRatio);
            float maxDev = Math.Max(.01f, p.MaxDeviation);
            float pressedDev = Math.Max(maxDev, PressedDeviation);
            float margin = Math.Max(0f, p.SkinMargin), friction = Math.Max(0f, Math.Min(1f, p.Friction));
            float[] sx = x, sv = v, sp = pPrev, tp = tPrev, tc = tCur, tv = tVel;
            float[] sc0 = g.SepCorrPrev, sc1 = g.SepCorr; bool sepOn = g.SepAny || g.SepAnyPrev;
            int mouthCount = colliders != null ? colliders.MouthCount : 0;
            float[] mouths = colliders != null ? colliders.Mouths : null;
            float suction = colliders != null ? Math.Max(0f, Math.Min(1f, colliders.MouthSuction)) : 0f;
            // A mouth sucks only while its lips are on this breast: some skin within
            // MouthEngage of the lip centre (or already drawn past the lips); it lets go only
            // beyond twice that. The level eases in and out over MouthRamp seconds.
            int engagedMouths = 0;
            for (int m = 0; m < 32; ++m)
            {
                bool on = false;
                if (suction > 0f && mouths != null && m < mouthCount)
                {
                    int b = m * 7; float e = g.MouthLevel[m] > 0f ? 2f * MouthEngage : MouthEngage, e2 = e * e;
                    float ix = mouths[b + 3] - mouths[b], iy = mouths[b + 4] - mouths[b + 1], iz = mouths[b + 5] - mouths[b + 2];
                    for (int i = 0; i < n; ++i)
                    {
                        if (g.IsInterior[i]) continue;
                        int a = (o + i) * 3;
                        float dx = x[a] - mouths[b], dy = x[a + 1] - mouths[b + 1], dz = x[a + 2] - mouths[b + 2];
                        float d2 = dx * dx + dy * dy + dz * dz;
                        if (d2 < e2 || (d2 < 4f * e2 && dx * ix + dy * iy + dz * iz > 0f)) { on = true; break; }
                    }
                }
                float step = dt / Math.Max(.01f, MouthRamp);
                g.MouthLevel[m] = on ? Math.Min(1f, g.MouthLevel[m] + step) : Math.Max(0f, g.MouthLevel[m] - step);
                if (g.MouthLevel[m] > 0f && m < mouthCount && mouths != null) engagedMouths |= 1 << m;
            }
            if (engagedMouths == 0) Array.Clear(g.Sucked, 0, n);
            float bulkFreedom = Math.Max(0f, Math.Min(.95f, p.BulkFreedom));
            float together = Math.Max(0f, Math.Min(2f, p.Together)) * (p.DeformationOnly ? 1f : g.Held); // swaying by itself: as before
            bool bulk = bulkFreedom > 0 || together > 0f;

            // Simulated only on contact, nothing swings: what moves on its own is tissue coming back.
            // Otherwise only skin let go a moment ago, and the tissue round it, is eased.
            float easeStep = ReturnSpeed > 0f ? (ReturnSpeed + handSpeed) * h : 0f; bool easeAll = p.DeformationOnly;
            if (easeStep > 0f && !easeAll && !NoteLetGo(g, dt, p.MouthScale != 1f)) easeStep = 0f;
            for (int s = 1; s <= steps; ++s)
            {
                float alpha = (float)s / steps, beta = 1f - alpha;
                g.Alpha = alpha; g.AlphaPrev = (float)(s - 1) / steps;
                // 0. Bulk frame: the rigid motion that best maps the animated shape onto the current one.
                // Goals partly ride along with it, so the breast swings and lifts as a whole
                // (soft attachment) while still resisting changes of its shape at full strength.
                if (bulk) { if (together > 0f) WeighOuter(g); else g.Carried = null; BulkFrame(g, alpha, beta); }
                float[] B = g.Bulk;
                if (colliders != null && colliders.SdfCount > 0)
                {
                    SweepPoses(colliders, (float)(s - 1) / steps, ref g.SdfPrevStep);
                    SweepPoses(colliders, alpha, ref g.SdfNow);
                }
                // 1. Predict.
                for (int i = 0; i < n; ++i)
                {
                    int a = (o + i) * 3;
                    sp[a] = sx[a]; sp[a + 1] = sx[a + 1]; sp[a + 2] = sx[a + 2];
                    g.PushAcc[i] = 0;
                    float txs = beta * tp[a] + alpha * tc[a], tys = beta * tp[a + 1] + alpha * tc[a + 1], tzs = beta * tp[a + 2] + alpha * tc[a + 2];
                    if (g.IsPin[i]) { sx[a] = txs; sx[a + 1] = tys; sx[a + 2] = tzs; continue; }
                    if (sepOn) { int l = i * 3; txs += beta * sc0[l] + alpha * sc1[l]; tys += beta * sc0[l + 1] + alpha * sc1[l + 1]; tzs += beta * sc0[l + 2] + alpha * sc1[l + 2]; }
                    float gxs = txs, gys = tys, gzs = tzs;
                    if (bulk)
                    {
                        float bw = bulkFreedom * (float)Math.Sqrt(g.SupportRatio[i]);
                        gxs += bw * (B[0] * txs + B[1] * tys + B[2] * tzs + B[9] - txs);
                        gys += bw * (B[3] * txs + B[4] * tys + B[5] * tzs + B[10] - tys);
                        gzs += bw * (B[6] * txs + B[7] * tys + B[8] * tzs + B[11] - tzs);
                    }
                    float ratio = baseRatio + (1f - baseRatio) * (float)Math.Sqrt(g.SupportRatio[i]);
                    if (g.IsInterior[i]) ratio *= coreRatio;
                    float omega = omegaTip * ratio;
                    // Relative damping (toward the animated motion) plus absolute damping.
                    float cRel = 2f * zeta * omega, cAbs = p.DeformationOnly ? 0f : p.DampingRate * (dwOk ? dw[o + i] : .25f);
                    float relScale = 1f / (1f + cRel * h), absScale = 1f / (1f + cAbs * h);
                    float vx = sv[a] + g.Gx * h, vy = sv[a + 1] + g.Gy * h, vz = sv[a + 2] + g.Gz * h;
                    vx = (tv[a] + (vx - tv[a]) * relScale) * absScale;
                    vy = (tv[a + 1] + (vy - tv[a + 1]) * relScale) * absScale;
                    vz = (tv[a + 2] + (vz - tv[a + 2]) * relScale) * absScale;
                    sv[a] = vx; sv[a + 1] = vy; sv[a + 2] = vz;
                    float px = sx[a] + vx * h, py = sx[a + 1] + vy * h, pz = sx[a + 2] + vz * h;
                    // Goal spring (implicit, exact per substep).
                    float k = omega * omega * h2, f = k / (1f + k);
                    px += (gxs - px) * f; py += (gys - py) * f; pz += (gzs - pz) * f;
                    sx[a] = px; sx[a + 1] = py; sx[a + 2] = pz;
                }
                if (together > 0f) HoldTogether(g, alpha, beta, together);
                // 1b. Contacts before the tissue constraints too, so edges and volumes work on
                // skin that is already outside the props (deep presses stay on the near side).
                if (colliders != null && ExtraContactPass) Collide(g, colliders, margin, 0f, false);
                // 2. Edges.
                int[] edges = g.Edges; float[] inv = g.InvMass;
                for (int e = 0, ei = 0; e < edges.Length; e += 2, ++ei)
                {
                    int i = edges[e], j = edges[e + 1]; float wi = inv[i], wj = inv[j], w = wi + wj;
                    if (w <= 0) continue;
                    int a = (o + i) * 3, b = (o + j) * 3;
                    float dx = sx[a] - sx[b], dy = sx[a + 1] - sx[b + 1], dz = sx[a + 2] - sx[b + 2];
                    float len = (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
                    if (len < 1e-9f) continue;
                    float stiffness = young * g.EdgeFirm[ei] * (ewOk ? .5f * (ew[o + i] + ew[o + j]) : 1f);
                    float c = len - g.EdgeLen[ei];
                    float dl = -c / (w + 1f / (stiffness * h2)) / len;
                    sx[a] += wi * dl * dx; sx[a + 1] += wi * dl * dy; sx[a + 2] += wi * dl * dz;
                    sx[b] -= wj * dl * dx; sx[b + 1] -= wj * dl * dy; sx[b + 2] -= wj * dl * dz;
                }
                // 3. Volumes.
                for (int t = 0, ti = 0; t < tets.Length; t += 4, ++ti)
                {
                    int i0 = tets[t], i1 = tets[t + 1], i2 = tets[t + 2], i3 = tets[t + 3];
                    float w0 = inv[i0], w1 = inv[i1], w2 = inv[i2], w3 = inv[i3];
                    if (w0 + w1 + w2 + w3 <= 0) continue;
                    int a0 = (o + i0) * 3, a1 = (o + i1) * 3, a2 = (o + i2) * 3, a3 = (o + i3) * 3;
                    float e1x = sx[a1] - sx[a0], e1y = sx[a1 + 1] - sx[a0 + 1], e1z = sx[a1 + 2] - sx[a0 + 2];
                    float e2x = sx[a2] - sx[a0], e2y = sx[a2 + 1] - sx[a0 + 1], e2z = sx[a2 + 2] - sx[a0 + 2];
                    float e3x = sx[a3] - sx[a0], e3y = sx[a3 + 1] - sx[a0 + 1], e3z = sx[a3 + 2] - sx[a0 + 2];
                    // gradients (1/6 folded into the volume definition)
                    float g1x = e2y * e3z - e2z * e3y, g1y = e2z * e3x - e2x * e3z, g1z = e2x * e3y - e2y * e3x;
                    float g2x = e3y * e1z - e3z * e1y, g2y = e3z * e1x - e3x * e1z, g2z = e3x * e1y - e3y * e1x;
                    float g3x = e1y * e2z - e1z * e2y, g3y = e1z * e2x - e1x * e2z, g3z = e1x * e2y - e1y * e2x;
                    float vol = (e1x * g1x + e1y * g1y + e1z * g1z) / 6f;
                    g1x /= 6f; g1y /= 6f; g1z /= 6f; g2x /= 6f; g2y /= 6f; g2z /= 6f; g3x /= 6f; g3y /= 6f; g3z /= 6f;
                    float g0x = -g1x - g2x - g3x, g0y = -g1y - g2y - g3y, g0z = -g1z - g2z - g3z;
                    float rest = g.TetVol[ti], rest0 = g.TetRest0[ti];
                    if (!(rest0 > 1e-12f)) continue;
                    float sum = w0 * (g0x * g0x + g0y * g0y + g0z * g0z) + w1 * (g1x * g1x + g1y * g1y + g1z * g1z) +
                                w2 * (g2x * g2x + g2y * g2y + g2z * g2z) + w3 * (g3x * g3x + g3y * g3y + g3z * g3z);
                    float compliance = rest0 / (lambda * h2);
                    float denom = sum + compliance; if (!(denom > 1e-30f)) continue;
                    float dl = -(vol - rest) / denom;
                    sx[a0] += w0 * dl * g0x; sx[a0 + 1] += w0 * dl * g0y; sx[a0 + 2] += w0 * dl * g0z;
                    sx[a1] += w1 * dl * g1x; sx[a1 + 1] += w1 * dl * g1y; sx[a1 + 2] += w1 * dl * g1z;
                    sx[a2] += w2 * dl * g2x; sx[a2 + 1] += w2 * dl * g2y; sx[a2 + 2] += w2 * dl * g2z;
                    sx[a3] += w3 * dl * g3x; sx[a3 + 1] += w3 * dl * g3y; sx[a3 + 2] += w3 * dl * g3z;
                }
                // 3a. Sharp folds in the skin. While there are none, one look per frame is enough.
                if (p.SmoothFolds && SkinBend > 0f && (g.Folded || s == 1)) g.Folded = SmoothSkin(g, s % Math.Max(1, SkinBendLook) == 1 % Math.Max(1, SkinBendLook)) || g.Folded && s > 1;
                // 3a2. Skin the hand let go comes back at a speed, not at once.
                if (easeStep > 0f) EaseBack(g, easeStep, h, easeAll);
                // 3b. Suction, after the tissue constraints so they cannot undo it. The lips seal on
                // a circle of skin around the mouth's axis; inside it the skin is drawn into the
                // mouth along that axis, deepest at the middle (the nipple, toward the back of the
                // mouth) and none at the seal, and squeezed toward the axis as it goes in: a teat,
                // not a point. The tissue around follows through its constraints, so the breast is
                // pulled toward the mouth. Strength is the share of the way closed per substep
                // (scaled by MouthPull), as in 0.4.6.
                if (engagedMouths != 0)
                {
                    if (s == 1) Array.Clear(g.Sucked, 0, n);
                    float pull = Math.Max(0f, MouthPull * p.MouthScale) * suction;
                    float seal = Math.Max(.1f, MouthSeal), squeeze = Math.Max(0f, Math.Min(.9f, MouthSqueeze));
                    for (int m = 0; m < mouthCount && m < 32; ++m)
                    {
                        if ((engagedMouths & (1 << m)) == 0) continue;
                        int b = m * 7; float R = mouths[b + 6], lvl = g.MouthLevel[m], Rs = R * seal;
                        float Lx = mouths[b], Ly = mouths[b + 1], Lz = mouths[b + 2];
                        float ix = mouths[b + 3] - Lx, iy = mouths[b + 4] - Ly, iz = mouths[b + 5] - Lz;
                        float il = (float)Math.Sqrt(ix * ix + iy * iy + iz * iz); if (!(il > 1e-4f)) continue;
                        ix /= il; iy /= il; iz /= il;
                        float k = pull * lvl, deep = il, front = .8f * R;
                        for (int i = 0; i < n; ++i)
                        {
                            if (g.IsPin[i]) continue;
                            int a = (o + i) * 3;
                            float lx = sx[a] - Lx, ly = sx[a + 1] - Ly, lz = sx[a + 2] - Lz;
                            float along = lx * ix + ly * iy + lz * iz;
                            if (along < -front || along > il + .01f) continue;
                            float rx = lx - ix * along, ry = ly - iy * along, rz = lz - iz * along, r = (float)Math.Sqrt(rx * rx + ry * ry + rz * rz);
                            if (!(r < Rs)) continue;
                            float u = r / Rs, f = 1f - u * u;                     // 1 on the axis, 0 at the seal
                            float wf = (along + front) / (.5f * front); if (wf > 1f) wf = 1f; // fades in from the front
                            float goal = Math.Max(along, deep * f);
                            float rg = goal > 0f ? r * (1f - squeeze * f * Math.Min(1f, goal / Math.Max(1e-4f, il))) : r;
                            float sc = r > 1e-6f ? rg / r : 0f;
                            float gx = Lx + ix * goal + rx * sc, gy = Ly + iy * goal + ry * sc, gz = Lz + iz * goal + rz * sc;
                            float fs = k * wf; if (!(fs > 0f)) continue;
                            sx[a] += (gx - sx[a]) * fs; sx[a + 1] += (gy - sx[a + 1]) * fs; sx[a + 2] += (gz - sx[a + 2]) * fs;
                            g.Sucked[i] = true;
                        }
                    }
                }
                // 3c. Another character's breast: skin it presses is held on the outside of where
                // the two skins meet (its animated position plus the kept offset), along the other
                // skin's normal; the tissue around it then spreads and bulges.
                if (g.PeerNodes > 0)
                {
                    float[] pc = g.PeerCorr, pn = g.PeerNormal;
                    for (int i = 0; i < n; ++i)
                    {
                        if (!g.PeerPressed[i]) continue;
                        int a = (o + i) * 3, l = i * 3;
                        float txs = beta * tp[a] + alpha * tc[a] + pc[l], tys = beta * tp[a + 1] + alpha * tc[a + 1] + pc[l + 1], tzs = beta * tp[a + 2] + alpha * tc[a + 2] + pc[l + 2];
                        if (sepOn) { txs += beta * sc0[l] + alpha * sc1[l]; tys += beta * sc0[l + 1] + alpha * sc1[l + 1]; tzs += beta * sc0[l + 2] + alpha * sc1[l + 2]; }
                        float d = (sx[a] - txs) * pn[l] + (sx[a + 1] - tys) * pn[l + 1] + (sx[a + 2] - tzs) * pn[l + 2];
                        if (d < 0) { sx[a] -= pn[l] * d; sx[a + 1] -= pn[l + 1] * d; sx[a + 2] -= pn[l + 2] * d; }
                    }
                }
                // 4. Contacts on surface nodes, last so they win.
                if (colliders != null) Collide(g, colliders, margin, friction, true);
                // 5. Safety clamp. Contacts still win: a prop that lifts or presses the
                // tissue past the limit must not pull it back inside the prop.
                // Tissue a collider is pressing gets a much larger limit: clamping it back would pull
                // it through the collider (the collider then passes through the breast).
                bool clamped = false;
                for (int i = 0; i < n; ++i)
                {
                    if (g.IsPin[i]) continue;
                    int a = (o + i) * 3;
                    float txs = beta * tp[a] + alpha * tc[a], tys = beta * tp[a + 1] + alpha * tc[a + 1], tzs = beta * tp[a + 2] + alpha * tc[a + 2];
                    if (sepOn) { int l = i * 3; txs += beta * sc0[l] + alpha * sc1[l]; tys += beta * sc0[l + 1] + alpha * sc1[l + 1]; tzs += beta * sc0[l + 2] + alpha * sc1[l + 2]; }
                    float dx = sx[a] - txs, dy = sx[a + 1] - tys, dz = sx[a + 2] - tzs, d2 = dx * dx + dy * dy + dz * dz;
                    float lim = g.Pressed[i] || g.Sucked[i] || g.PeerPressed[i] ? pressedDev : maxDev;
                    if (easeStep > 0f && lim < pressedDev && d2 > lim * lim && (easeAll || g.LeftAlone[i] > 0f))
                    {
                        // Let go past the free limit: the limit closes in at the same speed.
                        float ex = sp[a] - txs, ey = sp[a + 1] - tys, ez = sp[a + 2] - tzs; float was = (float)Math.Sqrt(ex * ex + ey * ey + ez * ez) - easeStep;
                        if (was > lim) lim = Math.Min(was, pressedDev);
                    }
                    if (!(d2 <= lim * lim))
                    {
                        float scale = d2 > 0 && !float.IsNaN(d2) && !float.IsInfinity(d2) ? lim / (float)Math.Sqrt(d2) : 0f;
                        sx[a] = txs + dx * scale; sx[a + 1] = tys + dy * scale; sx[a + 2] = tzs + dz * scale;
                        clamped = true;
                    }
                }
                if (clamped && colliders != null && ContactAfterClamp) Collide(g, colliders, margin, 0f, false, false);
                if (g.RibCount > 0) HoldOffRibs(g, beta, 1f / steps);
                // 6. Velocities.
                float invH = 1f / h;
                for (int i = 0; i < n; ++i)
                {
                    if (g.IsPin[i]) continue;
                    int a = (o + i) * 3;
                    sv[a] = (sx[a] - sp[a]) * invH; sv[a + 1] = (sx[a + 1] - sp[a + 1]) * invH; sv[a + 2] = (sx[a + 2] - sp[a + 2]) * invH;
                }
            }
        }

        // Skin does not fold sharply. The tissue's edges and volumes alone let a pressed or lifted
        // breast buckle into ridges one to four nodes wide, or fold flat onto itself. Each skin node
        // may stand off the mean of its ring of neighbours only as far as it does in the animated
        // shape, measured along the skin as it is turned now, plus a small free share of their
        // distance. The rest is taken back, between the node and the ring, so nothing is pushed as a
        // whole. The wide ring (two edges away) sees ridges that the near one is too narrow for.
        // Pressed skin takes part like the rest: holding it still made the skin around it jump, and
        // contacts come after this anyway. At full strength the skin slips out of a hand that drags it.
        internal static float SkinBend = .5f;      // share of a too sharp bend taken back per substep (0 = off)
        internal static float SkinBendFree = .05f; // free share of the ring's distance
        // The same two for a breast loose at the chest (from half loose on): swinging up, the skin above it is pushed together.
        internal static float LooseBend = 1f, LooseBendFree = .02f;
        static void BuildRings(Region g, float[] rest)
        {
            int n = g.N; int[] f = g.OuterFaces; var next = new System.Collections.Generic.Dictionary<int, int>[n];
            for (int t = 0; t < f.Length; t += 3)
                for (int c = 0; c < 3; ++c)
                {
                    int i = f[t + c]; if (next[i] == null) next[i] = new System.Collections.Generic.Dictionary<int, int>();
                    next[i][f[t + (c + 1) % 3]] = f[t + (c + 2) % 3];
                }
            var node = new System.Collections.Generic.List<int>(); var items = new System.Collections.Generic.List<int>(); var size = new System.Collections.Generic.List<float>();
            var start = new System.Collections.Generic.List<int>(); // two per node: near ring, wide ring
            int[] seen = new int[n]; for (int i = 0; i < n; ++i) seen[i] = -1;
            for (int i = 0; i < n; ++i)
            {
                if (next[i] == null || g.IsPin[i] || next[i].Count < 3) continue;
                // Near ring, in order round the node (its direction is the skin's).
                int first = -1; foreach (int k in next[i].Keys) { first = k; break; }
                int at = items.Count, j = first; float sum = 0; bool closed = true;
                for (int k = 0; k < next[i].Count; ++k) { items.Add(j); sum += Dist(rest, i, j); if (!next[i].TryGetValue(j, out j)) { closed = false; break; } }
                if (!closed || j != first) { items.RemoveRange(at, items.Count - at); continue; } // the rim
                int wide = items.Count; node.Add(i); start.Add(at); size.Add(sum / (wide - at)); start.Add(wide);
                // Wide ring: their neighbours. None next to the chest wall.
                bool rim = false; seen[i] = i; for (int k = at; k < wide; ++k) { seen[items[k]] = i; rim |= g.IsPin[items[k]]; }
                sum = 0;
                for (int k = at; k < wide && !rim; ++k)
                    foreach (var pair in next[items[k]])
                    {
                        if (seen[pair.Key] != i) { seen[pair.Key] = i; items.Add(pair.Key); sum += Dist(rest, i, pair.Key); }
                        if (seen[pair.Value] != i) { seen[pair.Value] = i; items.Add(pair.Value); sum += Dist(rest, i, pair.Value); }
                    }
                int count = items.Count - wide; if (count < 5) { items.RemoveRange(wide, count); count = 0; }
                size.Add(count > 0 ? sum / count : 0f);
            }
            start.Add(items.Count);
            g.RingNode = node.ToArray(); g.RingStart = start.ToArray(); g.RingItems = items.ToArray(); g.RingSize = size.ToArray();
            g.RingHeight = new float[size.Count]; g.RingFree = new float[size.Count]; g.RingSkip = new bool[node.Count];
            g.RingLive = new int[node.Count]; g.RingShare = new float[size.Count]; g.RingAt = new int[items.Count];
            for (int k = 0; k < items.Count; ++k) g.RingAt[k] = (g.Offset + items[k]) * 3;
            for (int q = 0; q < size.Count; ++q)
            { float w = 0; int c = start[q + 1] - start[q]; for (int k = start[q]; k < start[q + 1]; ++k) w += g.InvMass[items[k]]; g.RingShare[q] = c > 0 ? w / c / c : 0f; }
        }

        // Offset of node a (index into p) from the mean of ring items s..e.
        static void RingOffset(float[] p, int o, int[] ring, int s, int e, int a, out float dx, out float dy, out float dz)
        {
            float mx = 0, my = 0, mz = 0;
            for (int k = s; k < e; ++k) { int b = (o + ring[k]) * 3; mx += p[b]; my += p[b + 1]; mz += p[b + 2]; }
            float m = 1f / (e - s); dx = p[a] - mx * m; dy = p[a + 1] - my * m; dz = p[a + 2] - mz * m;
        }
        // Direction of the skin at the node inside an ordered ring.
        static void RingNormal(float[] p, int o, int[] ring, int s, int e, int a, out float nx, out float ny, out float nz)
        {
            float ax = p[a], ay = p[a + 1], az = p[a + 2]; int l = (o + ring[e - 1]) * 3; float lx = p[l] - ax, ly = p[l + 1] - ay, lz = p[l + 2] - az;
            nx = ny = nz = 0;
            for (int k = s; k < e; ++k)
            {
                int b = (o + ring[k]) * 3; float bx = p[b] - ax, by = p[b + 1] - ay, bz = p[b + 2] - az;
                nx += ly * bz - lz * by; ny += lz * bx - lx * bz; nz += lx * by - ly * bx; lx = bx; ly = by; lz = bz;
            }
            float n2 = nx * nx + ny * ny + nz * nz, n = n2 > 1e-20f ? 1f / (float)Math.Sqrt(n2) : 0f; nx *= n; ny *= n; nz *= n;
        }

        // Once per frame: how far each node stands off its rings in the animated shape.
        void PrepareRings(Region g)
        {
            int o = g.Offset; int[] ring = g.RingItems, st = g.RingStart; float share = SkinBendFree + (LooseBendFree - SkinBendFree) * Math.Min(1f, 2f * g.LooseNow);
            for (int q = 0; q < g.RingNode.Length; ++q)
            {
                int a = (o + g.RingNode[q]) * 3; float nx, ny, nz; RingNormal(tCur, o, ring, st[q * 2], st[q * 2 + 1], a, out nx, out ny, out nz);
                for (int r = q * 2; r < q * 2 + 2; ++r)
                {
                    if (st[r + 1] == st[r]) continue;
                    float dx, dy, dz; RingOffset(tCur, o, ring, st[r], st[r + 1], a, out dx, out dy, out dz);
                    // Off to the side (an uneven ring) it may stand as far in any direction.
                    float h = dx * nx + dy * ny + dz * nz, side2 = dx * dx + dy * dy + dz * dz - h * h;
                    g.RingHeight[r] = h; g.RingFree[r] = share * g.RingSize[r] + (side2 > 0 ? (float)Math.Sqrt(side2) : 0f);
                }
                // A mouth draws the nipple in to a teat: skin it sucks, and the skin next to it, is left alone.
                bool skip = g.Sucked[g.RingNode[q]]; for (int k = st[q * 2]; k < st[q * 2 + 2] && !skip; ++k) skip = g.Sucked[ring[k]];
                g.RingSkip[q] = skip;
            }
        }

        // Returns whether any bend was too sharp. all: look at every point and note the folded ones
        // (and those close to it); otherwise only at the noted ones.
        internal static int SkinBendLook = 4; // substeps between looks at all the skin
        bool SmoothSkin(Region g, bool all)
        {
            int o3 = g.Offset * 3; int[] at = g.RingAt, st = g.RingStart, node = g.RingNode, live = g.RingLive; float[] sx = x, inv = g.InvMass, height = g.RingHeight, frees = g.RingFree, share = g.RingShare;
            bool any = false; int count = all ? node.Length : g.LiveCount, kept = 0; float bend = SkinBend + (LooseBend - SkinBend) * Math.Min(1f, 2f * g.LooseNow);
            for (int n = 0; n < count; ++n)
            {
                int q = all ? n : live[n], i = node[q];
                // Skin a Studio item presses keeps its place: evened out, it slipped round the item and let it in.
                if (g.RingSkip[q] || g.TouchMask[i] != 0) continue;
                int a = o3 + i * 3, s = st[q * 2], e = st[q * 2 + 1], w = st[q * 2 + 2];
                float ax = sx[a], ay = sx[a + 1], az = sx[a + 2];
                // Direction of the skin and mean of the near ring in one go.
                int b = at[e - 1]; float lx = sx[b] - ax, ly = sx[b + 1] - ay, lz = sx[b + 2] - az, nx = 0, ny = 0, nz = 0, mx = 0, my = 0, mz = 0;
                for (int k = s; k < e; ++k)
                {
                    b = at[k]; float bx = sx[b] - ax, by = sx[b + 1] - ay, bz = sx[b + 2] - az;
                    nx += ly * bz - lz * by; ny += lz * bx - lx * bz; nz += lx * by - ly * bx; mx += bx; my += by; mz += bz; lx = bx; ly = by; lz = bz;
                }
                float n2 = nx * nx + ny * ny + nz * nz, nl = n2 > 1e-20f ? 1f / (float)Math.Sqrt(n2) : 0f; nx *= nl; ny *= nl; nz *= nl;
                bool near = false;
                for (int r = q * 2; ; )
                {
                    float m = 1f / (e - s), h = height[r], free = frees[r], dx = -mx * m - h * nx, dy = -my * m - h * ny, dz = -mz * m - h * nz, l2 = dx * dx + dy * dy + dz * dz, f2 = free * free;
                    if (l2 > .5f * f2) near = true;
                    if (l2 > f2)
                    {
                        float l = (float)Math.Sqrt(l2), c = bend * (l - free) / (l * (inv[i] + share[r])), ci = c * inv[i];
                        sx[a] -= dx * ci; sx[a + 1] -= dy * ci; sx[a + 2] -= dz * ci; c *= m;
                        int[] ring = g.RingItems;
                        for (int k = s; k < e; ++k) { b = at[k]; float cj = c * inv[ring[k]]; sx[b] += dx * cj; sx[b + 1] += dy * cj; sx[b + 2] += dz * cj; }
                        any = true;
                    }
                    if ((r & 1) != 0 || w == e) break;
                    ++r; s = e; e = w; ax = sx[a]; ay = sx[a + 1]; az = sx[a + 2]; mx = my = mz = 0;
                    for (int k = s; k < e; ++k) { b = at[k]; mx += sx[b]; my += sx[b + 1]; mz += sx[b + 2]; }
                    float c0 = e - s; mx -= ax * c0; my -= ay * c0; mz -= az * c0;
                }
                if (all && near) live[kept++] = q;
            }
            if (all) g.LiveCount = kept;
            return any;
        }

        // Tissue pressed far out of shape used to spring back within a frame or two when the hand
        // slid off it: it seemed to teleport. Skin and tissue nothing presses moves, against the
        // animated body, at most at this speed (world m/s) plus the speed of the hand.
        internal static float ReturnSpeed = .25f;
        float handSpeed;
        float HandSpeed(C2FastColliders c, float inv)
        {
            float d2 = 0; if (c == null) return 0f;
            for (int k = 0; k < c.CapsuleCount * 7; k += 7)
                for (int j = k; j < k + 6; j += 3)
                { float ax = c.Capsules[j] - capStart[j], ay = c.Capsules[j + 1] - capStart[j + 1], az = c.Capsules[j + 2] - capStart[j + 2]; d2 = Math.Max(d2, ax * ax + ay * ay + az * az); }
            for (int k = 0; k < c.SdfCount * 12; k += 12)
            { float ax = c.SdfPose[k + 9] - c.SdfPose0[k + 9], ay = c.SdfPose[k + 10] - c.SdfPose0[k + 10], az = c.SdfPose[k + 11] - c.SdfPose0[k + 11]; d2 = Math.Max(d2, ax * ax + ay * ay + az * az); }
            return Math.Min(1.5f, (float)Math.Sqrt(d2) * inv);
        }
        internal static float LetGoTime = .35f, HeldIn = .1f, HeldOut = .5f;
        // Skin pressed now counts as let go for a while after; so does what its edges reach.
        // mouth: skin held by suction too (small volume, which springs back harder).
        static bool NoteLetGo(Region g, float dt, bool mouth)
        {
            float[] left = g.LeftAlone; bool any = false, touched = false; float t = LetGoTime;
            for (int i = 0; i < left.Length; ++i)
            { if (g.Pressed[i] || mouth && g.Sucked[i]) { left[i] = t; any = touched = true; } else if (left[i] > 0f) { left[i] -= dt; any |= left[i] > 0f; } }
            if (touched) { int[] e = g.Edges; for (int k = 0; k < e.Length; k += 2) { int a = e[k], b = e[k + 1]; if (g.Pressed[a] || mouth && g.Sucked[a]) { if (left[b] < t) left[b] = t; } else if ((g.Pressed[b] || mouth && g.Sucked[b]) && left[a] < t) left[a] = t; } }
            return any;
        }
        void EaseBack(Region g, float step, float h, bool all)
        {
            int o = g.Offset, n = g.N; float[] sx = x, sp = pPrev, tv = tVel; float s2 = step * step;
            for (int i = 0; i < n; ++i)
            {
                int a = (o + i) * 3; float ux = tv[a] * h, uy = tv[a + 1] * h, uz = tv[a + 2] * h;
                float dx = sx[a] - sp[a] - ux, dy = sx[a + 1] - sp[a + 1] - uy, dz = sx[a + 2] - sp[a + 2] - uz, d2 = dx * dx + dy * dy + dz * dz;
                if (!(d2 > s2) || !all && !(g.LeftAlone[i] > 0f) || g.IsPin[i] || g.Pressed[i] || g.Sucked[i] || g.PeerPressed[i] || g.TouchMask[i] != 0) continue;
                float k = step / (float)Math.Sqrt(d2);
                sx[a] = sp[a] + ux + dx * k; sx[a + 1] = sp[a + 1] + uy + dy * k; sx[a + 2] = sp[a + 2] + uz + dz * k;
            }
        }

        // Prop poses at this substep: translation and rotation move from last frame's pose to
        // this frame's, so a fast prop sweeps through the substeps instead of appearing deep
        // inside the tissue at once (which would push skin out of the wrong side).
        static void SweepPoses(C2FastColliders c, float alpha, ref float[] target)
        {
            int n = c.SdfCount;
            if (target.Length < n * 12) target = new float[n * 12];
            float[] A = c.SdfPose0, Bp = c.SdfPose, R = target; float beta = 1f - alpha;
            for (int k = 0; k < n; ++k)
            {
                int a = k * 12;
                for (int j = 0; j < 12; ++j) R[a + j] = beta * A[a + j] + alpha * Bp[a + j];
                if (alpha >= 1f) continue;
                // Re-orthonormalise the blended rotation (columns 0 and 1, then their cross product).
                float c0x = R[a], c0y = R[a + 3], c0z = R[a + 6];
                float l0 = (float)Math.Sqrt(c0x * c0x + c0y * c0y + c0z * c0z);
                if (!(l0 > 1e-6f)) { Array.Copy(Bp, a, R, a, 12); continue; }
                c0x /= l0; c0y /= l0; c0z /= l0;
                float c1x = R[a + 1], c1y = R[a + 4], c1z = R[a + 7], d = c0x * c1x + c0y * c1y + c0z * c1z;
                c1x -= d * c0x; c1y -= d * c0y; c1z -= d * c0z;
                float l1 = (float)Math.Sqrt(c1x * c1x + c1y * c1y + c1z * c1z);
                if (!(l1 > 1e-6f)) { Array.Copy(Bp, a, R, a, 12); continue; }
                c1x /= l1; c1y /= l1; c1z /= l1;
                R[a] = c0x; R[a + 3] = c0y; R[a + 6] = c0z;
                R[a + 1] = c1x; R[a + 4] = c1y; R[a + 7] = c1z;
                R[a + 2] = c0y * c1z - c0z * c1y; R[a + 5] = c0z * c1x - c0x * c1z; R[a + 8] = c0x * c1y - c0y * c1x;
            }
        }

        // A real breast is tied loosely to the chest. Equally firm all through, its base held back
        // everything a hand does not touch: the lifted part went up alone and the underside folded.
        internal static float BaseSoft = .1f, BaseEnd = .5f; // firmness left at the chest, and how far out (share of the way to the tip) it is whole again
        static void LoosenBase(Region g, float loose)
        {
            if (loose == g.LooseNow) return;
            g.LooseNow = loose; float soft = 1f - loose * (1f - BaseSoft); int[] edges = g.Edges;
            for (int e = 0; e < g.EdgeFirm.Length; ++e)
            {
                float q = Math.Min(1f, .5f * (g.SupportRatio[edges[e * 2]] + g.SupportRatio[edges[e * 2 + 1]]) / BaseEnd);
                g.EdgeFirm[e] = g.EdgeRest0[e] * (soft + (1f - soft) * q * q * (3f - 2f * q));
            }
        }

        // A hand that carries the front of the breast carries all of it: tissue far from where the breast,
        // moved as one body (BulkFrame), would have it is drawn there. Dents up to ShapeFree deep are left to the
        // tissue; at the chest, where it is tied, it stretches instead.
        internal static float ShapeFree = .04f, ShapePull = .1f, ShapeRoot = .6f; // metres; share taken per substep; share of the way to the tip from which a point belongs to the body
        static void WeighOuter(Region g)
        {
            if (g.Carried != null && g.OuterMade == ShapeRoot) return;
            int n = g.N; if (g.OuterShare == null) { g.OuterShare = new float[n]; g.OuterMass = new float[n]; }
            for (int i = 0; i < n; ++i) { float q = g.IsPin[i] ? 0f : Math.Min(1f, g.SupportRatio[i] / ShapeRoot); q = q * q * (3f - 2f * q); g.OuterShare[i] = q; g.OuterMass[i] = g.Mass[i] * q; }
            g.Carried = g.OuterMass; g.OuterMade = ShapeRoot;
        }
        internal static bool HoldSkips = true; // what something presses gives way as before
        void HoldTogether(Region g, float alpha, float beta, float strength)
        {
            int o = g.Offset, n = g.N; float[] B = g.Bulk, sx = x, tp = tPrev, tc = tCur, share = g.OuterShare; float free = ShapeFree / Math.Max(1f, strength), pull = ShapePull * strength; // above 1 it also starts at smaller dents
            for (int i = 0; i < n; ++i)
            {
                float q = share[i]; if (q <= 0f || HoldSkips && (g.TouchMask[i] != 0 || g.Pressed[i])) continue;
                int a = (o + i) * 3; float tx = beta * tp[a] + alpha * tc[a], ty = beta * tp[a + 1] + alpha * tc[a + 1], tz = beta * tp[a + 2] + alpha * tc[a + 2];
                float dx = B[0] * tx + B[1] * ty + B[2] * tz + B[9] - sx[a], dy = B[3] * tx + B[4] * ty + B[5] * tz + B[10] - sx[a + 1], dz = B[6] * tx + B[7] * ty + B[8] * tz + B[11] - sx[a + 2];
                float d2 = dx * dx + dy * dy + dz * dz; if (d2 <= free * free) continue;
                float f = pull * q * (1f - free / (float)Math.Sqrt(d2)); sx[a] += dx * f; sx[a + 1] += dy * f; sx[a + 2] += dz * f;
            }
        }

        void BulkFrame(Region g, float alpha, float beta)
        {
            int o = g.Offset; float[] tp = tPrev, tc = tCur, m = g.Carried ?? g.Mass;
            double cx = 0, cy = 0, cz = 0, ux = 0, uy = 0, uz = 0, mt = 0;
            for (int i = 0; i < g.N; ++i)
            {
                int a = (o + i) * 3; double w = m[i];
                cx += w * x[a]; cy += w * x[a + 1]; cz += w * x[a + 2];
                ux += w * (beta * tp[a] + alpha * tc[a]); uy += w * (beta * tp[a + 1] + alpha * tc[a + 1]); uz += w * (beta * tp[a + 2] + alpha * tc[a + 2]);
                mt += w;
            }
            if (!(mt > 0)) return;
            cx /= mt; cy /= mt; cz /= mt; ux /= mt; uy /= mt; uz /= mt;
            double[] A = bulkCov; Array.Clear(A, 0, 9);
            for (int i = 0; i < g.N; ++i)
            {
                int a = (o + i) * 3; double w = m[i];
                double qx = x[a] - cx, qy = x[a + 1] - cy, qz = x[a + 2] - cz;
                double px = beta * tp[a] + alpha * tc[a] - ux, py = beta * tp[a + 1] + alpha * tc[a + 1] - uy, pz = beta * tp[a + 2] + alpha * tc[a + 2] - uz;
                A[0] += w * qx * px; A[1] += w * qx * py; A[2] += w * qx * pz;
                A[3] += w * qy * px; A[4] += w * qy * py; A[5] += w * qy * pz;
                A[6] += w * qz * px; A[7] += w * qz * py; A[8] += w * qz * pz;
            }
            ExtractRotation(A, ref g.Bx, ref g.By, ref g.Bz, ref g.Bw);
            double X = g.Bx, Y = g.By, Z = g.Bz, W = g.Bw; float[] B = g.Bulk;
            B[0] = (float)(1 - 2 * (Y * Y + Z * Z)); B[1] = (float)(2 * (X * Y - Z * W)); B[2] = (float)(2 * (X * Z + Y * W));
            B[3] = (float)(2 * (X * Y + Z * W)); B[4] = (float)(1 - 2 * (X * X + Z * Z)); B[5] = (float)(2 * (Y * Z - X * W));
            B[6] = (float)(2 * (X * Z - Y * W)); B[7] = (float)(2 * (Y * Z + X * W)); B[8] = (float)(1 - 2 * (X * X + Y * Y));
            B[9] = (float)(cx - (B[0] * ux + B[1] * uy + B[2] * uz));
            B[10] = (float)(cy - (B[3] * ux + B[4] * uy + B[5] * uz));
            B[11] = (float)(cz - (B[6] * ux + B[7] * uy + B[8] * uz));
        }

        // Gravity relative to the breast's authored (standing) orientation: zero when
        // upright, so the authored shape is kept; tilting the body lets the tissue fall.
        void ComputeGravity(Region g, C2FastSoftParams p)
        {
            double cx = 0, cy = 0, cz = 0, rx = 0, ry = 0, rz = 0; int m = g.Pins.Length;
            for (int i = 0; i < m; ++i)
            {
                int a = (g.Offset + g.Pins[i]) * 3;
                cx += tCur[a]; cy += tCur[a + 1]; cz += tCur[a + 2];
                rx += g.PinRest[i * 3]; ry += g.PinRest[i * 3 + 1]; rz += g.PinRest[i * 3 + 2];
            }
            cx /= m; cy /= m; cz /= m; rx /= m; ry /= m; rz /= m;
            double[] A = new double[9];
            for (int i = 0; i < m; ++i)
            {
                int a = (g.Offset + g.Pins[i]) * 3;
                double qx = tCur[a] - cx, qy = tCur[a + 1] - cy, qz = tCur[a + 2] - cz;
                double px = g.PinRest[i * 3] - rx, py = g.PinRest[i * 3 + 1] - ry, pz = g.PinRest[i * 3 + 2] - rz;
                A[0] += qx * px; A[1] += qx * py; A[2] += qx * pz;
                A[3] += qy * px; A[4] += qy * py; A[5] += qy * pz;
                A[6] += qz * px; A[7] += qz * py; A[8] += qz * pz;
            }
            ExtractRotation(A, ref g.Qx, ref g.Qy, ref g.Qz, ref g.Qw);
            // R * (0,-1,0)
            double x = g.Qx, y = g.Qy, z = g.Qz, w = g.Qw;
            double r01 = 2 * (x * y - z * w), r11 = 1 - 2 * (x * x + z * z), r21 = 2 * (y * z + x * w);
            double gs = 9.81 * Math.Max(0f, p.GravityScale);
            g.Gx = (float)(gs * r01); g.Gy = (float)(-gs + gs * r11); g.Gz = (float)(gs * r21);
        }

        // Müller et al. 2016, "A Robust Method to Extract the Rotational Part of Deformations".
        static void ExtractRotation(double[] A, ref double qx, ref double qy, ref double qz, ref double qw)
        {
            for (int iter = 0; iter < 16; ++iter)
            {
                double x = qx, y = qy, z = qz, w = qw;
                double r00 = 1 - 2 * (y * y + z * z), r01 = 2 * (x * y - z * w), r02 = 2 * (x * z + y * w);
                double r10 = 2 * (x * y + z * w), r11 = 1 - 2 * (x * x + z * z), r12 = 2 * (y * z - x * w);
                double r20 = 2 * (x * z - y * w), r21 = 2 * (y * z + x * w), r22 = 1 - 2 * (x * x + y * y);
                // omega = sum_i r_i x a_i / (|sum r_i . a_i| + eps), columns of R and A
                double ox = (r10 * A[6] - r20 * A[3]) + (r11 * A[7] - r21 * A[4]) + (r12 * A[8] - r22 * A[5]);
                double oy = (r20 * A[0] - r00 * A[6]) + (r21 * A[1] - r01 * A[7]) + (r22 * A[2] - r02 * A[8]);
                double oz = (r00 * A[3] - r10 * A[0]) + (r01 * A[4] - r11 * A[1]) + (r02 * A[5] - r12 * A[2]);
                double dot = Math.Abs(r00 * A[0] + r10 * A[3] + r20 * A[6] + r01 * A[1] + r11 * A[4] + r21 * A[7] + r02 * A[2] + r12 * A[5] + r22 * A[8]);
                ox /= dot + 1e-9; oy /= dot + 1e-9; oz /= dot + 1e-9;
                double angle = Math.Sqrt(ox * ox + oy * oy + oz * oz);
                if (angle < 1e-9) break;
                double s = Math.Sin(angle * .5) / angle, c = Math.Cos(angle * .5);
                double ax = ox * s, ay = oy * s, az = oz * s;
                // q = dq * q
                double nx = c * x + ax * w + ay * z - az * y;
                double ny = c * y - ax * z + ay * w + az * x;
                double nz = c * z + ax * y - ay * x + az * w;
                double nw = c * w - ax * x - ay * y - az * z;
                double len = Math.Sqrt(nx * nx + ny * ny + nz * nz + nw * nw);
                qx = nx / len; qy = ny / len; qz = nz / len; qw = nw / len;
            }
            if (double.IsNaN(qx) || double.IsNaN(qw)) { qx = qy = qz = 0; qw = 1; }
        }

        // Once per frame: outward directions from the animated shape, and forget inside marks
        // of prop slots that now hold a different prop.
        const float SdfNearReach = .02f;
        static bool NearHolds(float[] at, int l, float px, float py, float pz)
        { float dx = px - at[l], dy = py - at[l + 1], dz = pz - at[l + 2]; return dx * dx + dy * dy + dz * dz < .999f * SdfNearReach * SdfNearReach; }
        void PrepareOneSided(Region g, C2FastColliders c, int steps)
        {
            if (g.SdfTravel.Length < c.SdfCount) g.SdfTravel = new float[c.SdfCount];
            for (int k = 0; k < c.SdfCount; ++k)
            {
                // Translation plus rotation (times a typical prop reach of 25 cm), per substep.
                int a = k * 12; float[] P = c.SdfPose, Q = c.SdfPose0;
                float dx = P[a + 9] - Q[a + 9], dy = P[a + 10] - Q[a + 10], dz = P[a + 11] - Q[a + 11];
                float tr = 0; for (int j = 0; j < 9; ++j) tr += P[a + j] * Q[a + j];
                float angle = (float)Math.Acos(Math.Max(-1f, Math.Min(1f, (tr - 1f) * .5f)));
                g.SdfTravel[k] = ((float)Math.Sqrt(dx * dx + dy * dy + dz * dz) + .25f * angle) / Math.Max(1, steps);
            }
            for (int k = 0; k < 32; ++k)
            {
                C2FastSdf now = k < c.SdfCount ? c.Sdfs[k] : null;
                if (ReferenceEquals(g.MaskOwner[k], now)) continue;
                g.MaskOwner[k] = now; uint keep = ~(1u << k);
                for (int i = 0; i < g.N; ++i) { g.InsideMask[i] &= keep; g.TouchMask[i] &= keep; }
            }
            // Which props each node can meet at all this frame: their bounds cover the whole sweep. A
            // node that moved farther than the reach since tests them all again (Collide), so the
            // result is the same, without 30 finger segments tested per node and pass.
            float[] B = c.SdfBounds, at = g.SdfNearAt; int near = Math.Min(32, c.SdfCount);
            for (int i = 0; i < g.N && near > 0; ++i)
            {
                int a = (g.Offset + i) * 3, l = i * 3; float px = at[l] = x[a], py = at[l + 1] = x[a + 1], pz = at[l + 2] = x[a + 2]; uint bits = 0;
                for (int k = 0, b = 0; k < near; ++k, b += 6)
                    if (px >= B[b] - SdfNearReach && px <= B[b + 3] + SdfNearReach && py >= B[b + 1] - SdfNearReach && py <= B[b + 4] + SdfNearReach && pz >= B[b + 2] - SdfNearReach && pz <= B[b + 5] + SdfNearReach) bits |= 1u << k;
                g.SdfNear[i] = bits;
            }
            if (!OneSided) return;
            // Hands and bodies use the animated shape: a deep dent, or skin already folded over a
            // finger, cannot turn the tissue's outside round. Props keep their own choice.
            Normals(g, tCur, g.AnimOutward);
            if (OutwardFromCurrent) Normals(g, x, g.Outward); else Array.Copy(g.AnimOutward, g.Outward, g.Outward.Length);
        }

        void Normals(Region g, float[] t, float[] nrm)
        {
            int o = g.Offset, n = g.N; int[] f = g.OuterFaces;
            Array.Clear(nrm, 0, nrm.Length);
            for (int q = 0; q < f.Length; q += 3)
            {
                int i = f[q], j = f[q + 1], k = f[q + 2];
                int a = (o + i) * 3, b = (o + j) * 3, cc = (o + k) * 3;
                float ux = t[b] - t[a], uy = t[b + 1] - t[a + 1], uz = t[b + 2] - t[a + 2];
                float vx = t[cc] - t[a], vy = t[cc + 1] - t[a + 1], vz = t[cc + 2] - t[a + 2];
                float nx = uy * vz - uz * vy, ny = uz * vx - ux * vz, nz = ux * vy - uy * vx;
                nrm[i * 3] += nx; nrm[i * 3 + 1] += ny; nrm[i * 3 + 2] += nz;
                nrm[j * 3] += nx; nrm[j * 3 + 1] += ny; nrm[j * 3 + 2] += nz;
                nrm[k * 3] += nx; nrm[k * 3 + 1] += ny; nrm[k * 3 + 2] += nz;
            }
            for (int i = 0; i < n; ++i)
            {
                if (g.NormalSource[i] != i) continue;
                float nx = nrm[i * 3], ny = nrm[i * 3 + 1], nz = nrm[i * 3 + 2], l = (float)Math.Sqrt(nx * nx + ny * ny + nz * nz);
                if (l > 1e-20f) { nrm[i * 3] = nx / l; nrm[i * 3 + 1] = ny / l; nrm[i * 3 + 2] = nz / l; }
                else nrm[i * 3] = nrm[i * 3 + 1] = nrm[i * 3 + 2] = 0;
            }
            for (int i = 0; i < n; ++i)
            {
                int s = g.NormalSource[i]; if (s == i) continue;
                nrm[i * 3] = nrm[s * 3]; nrm[i * 3 + 1] = nrm[s * 3 + 1]; nrm[i * 3 + 2] = nrm[s * 3 + 2];
            }
        }

        // Test probes: contact states of prop slot 0 per region.
        internal string ContactStates()
        {
            var sb = new System.Text.StringBuilder();
            foreach (Region g in regions)
            {
                int ts = 0, ti = 0, ins = 0, insS = 0;
                for (int i = 0; i < g.N; ++i) { if ((g.TouchMask[i] & 1) != 0) { if (g.IsInterior[i]) ++ti; else ++ts; } if ((g.InsideMask[i] & 1) != 0) { ++ins; if (!g.IsInterior[i]) ++insS; } }
                sb.Append("touch skin " + ts + " int " + ti + " inside " + ins + " (skin " + insS + "); ");
            }
            return sb.ToString();
        }

        // What the drawn skin needs of a step: per breast the outward directions and the props inside
        // the tissue, and the points. A copy (CopySkin) lets the skin be finished while the next step runs.
        internal sealed class SkinSide { internal int Offset, N; internal float[] Outward, AnimOutward; internal uint[] InsideMask; }
        internal sealed class SkinState { internal SkinSide[] Sides = new SkinSide[0]; internal float[] Points = new float[0]; internal int Substeps, Contacts; internal double Milliseconds; }
        internal SkinState Skin;   // where the skin functions below look; null: the solver's own state
        SkinSide[] ownSides;
        SkinSide[] Sides
        {
            get
            {
                if (Skin != null) return Skin.Sides;
                if (ownSides == null)
                {
                    SkinSide[] made = new SkinSide[regions.Length];
                    for (int r = 0; r < made.Length; ++r) { Region g = regions[r]; made[r] = new SkinSide { Offset = g.Offset, N = g.N, Outward = g.Outward, AnimOutward = g.AnimOutward, InsideMask = g.InsideMask }; }
                    ownSides = made;
                }
                return ownSides;
            }
        }
        internal void CopySkin(SkinState to)
        {
            if (to.Sides.Length != regions.Length) to.Sides = new SkinSide[regions.Length];
            for (int r = 0; r < regions.Length; ++r)
            {
                Region g = regions[r]; SkinSide s = to.Sides[r];
                if (s == null || s.N != g.N) to.Sides[r] = s = new SkinSide { N = g.N, Outward = new float[g.Outward.Length], AnimOutward = new float[g.AnimOutward.Length], InsideMask = new uint[g.InsideMask.Length] };
                s.Offset = g.Offset; Array.Copy(g.Outward, s.Outward, s.Outward.Length); Array.Copy(g.AnimOutward, s.AnimOutward, s.AnimOutward.Length); Array.Copy(g.InsideMask, s.InsideMask, s.InsideMask.Length);
            }
            if (to.Points.Length != x.Length) to.Points = new float[x.Length];
            Array.Copy(x, to.Points, x.Length); to.Substeps = LastSubsteps; to.Contacts = LastContacts; to.Milliseconds = LastMilliseconds;
        }
        // Another character's breast is being met: the skin then also needs that breast's grid, which a step rebuilds.
        internal bool MeetsPeer { get { return peerGridValid; } }

        // Outward direction of the tissue and the props inside it at a node (full node layout), this frame.
        internal bool OneSidedAt(int node, out float nx, out float ny, out float nz, out uint inside)
        {
            nx = ny = nz = 0; inside = 0;
            foreach (SkinSide g in Sides)
            {
                int i = node - g.Offset; if (i < 0 || i >= g.N) continue;
                nx = g.Outward[i * 3]; ny = g.Outward[i * 3 + 1]; nz = g.Outward[i * 3 + 2]; inside = g.InsideMask[i];
                return true;
            }
            return false;
        }

        // Skin against props and finger segments (solids), after the transfer to the visible mesh: the
        // first `count` rows of ids (nodes: their solver node) are moved out to `margin` from them.
        internal C2WorkerPool Pool; // spreads the rows over a few threads (null: all here); each row only depends on itself
        const int SkinBlock = 3, SkinLeast = 256;
        float[] skinBlocks = new float[0], skinOut; int[] skinIds, skinNodes; C2FastColliders skinColliders; float skinMargin; int skinMoved;
        C2WorkerPool.Body sdfBody, capBody;
        internal void ProjectSkinOnSdfs(float[] output, int[] ids, int[] nodes, C2FastColliders c, float margin, int count)
        {
            if (ids == null || c.SdfCount == 0) return;
            int blocks = (c.SdfCount + SkinBlock - 1) / SkinBlock; if (skinBlocks.Length < blocks * 6) skinBlocks = new float[blocks * 6]; float[] W = skinBlocks, B = c.SdfBounds;
            for (int w = 0; w < blocks; ++w)
                for (int a = 0; a < 3; ++a)
                {
                    float lo = float.MaxValue, hi = float.MinValue;
                    for (int k = w * SkinBlock; k < Math.Min(c.SdfCount, (w + 1) * SkinBlock); ++k) { lo = Math.Min(lo, B[k * 6 + a]); hi = Math.Max(hi, B[k * 6 + 3 + a]); }
                    W[w * 6 + a] = lo; W[w * 6 + 3 + a] = hi;
                }
            skinOut = output; skinIds = ids; skinNodes = nodes; skinColliders = c; skinMargin = margin;
            if (sdfBody == null) sdfBody = SdfRows;
            if (Pool != null) Pool.For(count, SkinLeast, sdfBody); else sdfBody(0, count, 0);
        }
        void SdfRows(int from, int to, int chunk)
        {
            float[] output = skinOut, W = skinBlocks; int[] ids = skinIds, nodes = skinNodes; C2FastColliders c = skinColliders; float margin = skinMargin;
            bool oneSided = OneSided && nodes != null && nodes.Length >= to; float limit = OutwardLimit; float[] B = c.SdfBounds, R = c.SdfPose;
            for (int q = from; q < to; ++q)
            {
                int a = ids[q] * 3; if (a < 0 || a + 2 >= output.Length) continue;
                float px = output[a], py = output[a + 1], pz = output[a + 2];
                bool moved = false;
                float ox = 0, oy = 0, oz = 0; uint inside = 0;
                // Skin follows its solver node: no push where the prop is inside the tissue,
                // and never outward.
                bool gate = oneSided, known = false;
                // A few props at once first (a finger's three segments lie together), while the row is where it was.
                for (int k = 0; k < c.SdfCount; ++k)
                {
                    int bb = k * 6;
                    if (!moved && k % SkinBlock == 0)
                    {
                        int w = k / SkinBlock * 6;
                        if (px < W[w] || py < W[w + 1] || pz < W[w + 2] || px > W[w + 3] || py > W[w + 4] || pz > W[w + 5]) { k += SkinBlock - 1; continue; }
                    }
                    if (px < B[bb] || py < B[bb + 1] || pz < B[bb + 2] || px > B[bb + 3] || py > B[bb + 4] || pz > B[bb + 5]) continue;
                    int pa = k * 12;
                    float rx = px - R[pa + 9], ry = py - R[pa + 10], rz = pz - R[pa + 11];
                    float lx = R[pa] * rx + R[pa + 3] * ry + R[pa + 6] * rz;
                    float ly = R[pa + 1] * rx + R[pa + 4] * ry + R[pa + 7] * rz;
                    float lz = R[pa + 2] * rx + R[pa + 5] * ry + R[pa + 8] * rz;
                    float dist, gx, gy, gz;
                    if (!c.Sdfs[k].Sample(lx, ly, lz, out dist, out gx, out gy, out gz) || dist >= margin) continue;
                    if (!known && gate) { known = true; gate = OneSidedAt(nodes[q], out ox, out oy, out oz, out inside); }
                    float push = margin - dist;
                    float wx = R[pa] * gx + R[pa + 1] * gy + R[pa + 2] * gz, wy = R[pa + 3] * gx + R[pa + 4] * gy + R[pa + 5] * gz, wz = R[pa + 6] * gx + R[pa + 7] * gy + R[pa + 8] * gz;
                    if (gate && ((k < 32 && (inside & (1u << k)) != 0) || wx * ox + wy * oy + wz * oz > limit)) continue;
                    px += wx * push; py += wy * push; pz += wz * push;
                    moved = true;
                }
                if (moved) { output[a] = px; output[a + 1] = py; output[a + 2] = pz; }
            }
        }

        // How deep detailed fingers (hand meshes) lie in the skin at each of rows (nodes: solver node
        // per row id): out, four per entry, the inward direction and the depth in metres. Only for
        // C2DentSpread: nothing is moved here. The depth is the length of finger straight in from the
        // skin, fading out for skin lying over a finger, so it starts from nothing at the finger's
        // outline and grows evenly: no jump as a hand slides or a row changes sides.
        internal static float FingerDepthMost = .009f, FingerDepthOver = .005f;
        const float FingerStep = .001f; const int FingerSteps = 20;
        float[] fingerDepth; C2WorkerPool.Body fingerDepthBody;
        internal bool FingerDepth(float[] skin, int[] rows, int[] nodes, C2FastColliders c, float margin, float[] into)
        {
            bool any = false; for (int k = 0; k < c.SdfCount && !any; ++k) any = c.SdfHand[k];
            if (!any || nodes == null) return false;
            skinOut = skin; skinIds = rows; skinNodes = nodes; skinColliders = c; skinMargin = margin; fingerDepth = into;
            if (fingerDepthBody == null) fingerDepthBody = FingerDepthRows;
            if (Pool != null) Pool.For(rows.Length, SkinLeast, fingerDepthBody); else fingerDepthBody(0, rows.Length, 0);
            return true;
        }
        void FingerDepthRows(int from, int to, int chunk)
        {
            float[] skin = skinOut, into = fingerDepth; int[] rows = skinIds, nodes = skinNodes; C2FastColliders c = skinColliders; SkinSide[] sides = Sides;
            float[] B = c.SdfBounds, R = c.SdfPose; float length = FingerStep * FingerSteps, margin = skinMargin; int[] near = new int[c.SdfCount];
            for (int q = from; q < to; ++q)
            {
                int o = q * 4, a = rows[q] * 3; into[o + 3] = 0f; if (a + 2 >= skin.Length) continue;
                float px = skin[a], py = skin[a + 1], pz = skin[a + 2]; bool close = false; // a finger's box has 6 mm around it
                for (int k = 0; k < c.SdfCount && !close; ++k) { int b = k * 6; close = c.SdfHand[k] && px >= B[b] && py >= B[b + 1] && pz >= B[b + 2] && px <= B[b + 3] && py <= B[b + 4] && pz <= B[b + 5]; }
                if (!close) continue; int node = rows[q] < nodes.Length ? nodes[rows[q]] : -1; if (node < 0 || a + 2 >= skin.Length) continue;
                SkinSide g = null; foreach (SkinSide rg in sides) if (node >= rg.Offset && node < rg.Offset + rg.N) { g = rg; break; }
                if (g == null) continue;
                int li = (node - g.Offset) * 3; float nx = -g.AnimOutward[li], ny = -g.AnimOutward[li + 1], nz = -g.AnimOutward[li + 2];
                if (nx * nx + ny * ny + nz * nz < .25f) continue;
                float ex = px + nx * length, ey = py + ny * length, ez = pz + nz * length; int count = 0;
                for (int k = 0; k < c.SdfCount; ++k)
                {
                    if (!c.SdfHand[k]) continue; int b = k * 6;
                    if (px < B[b] && ex < B[b] || py < B[b + 1] && ey < B[b + 1] || pz < B[b + 2] && ez < B[b + 2] || px > B[b + 3] && ex > B[b + 3] || py > B[b + 4] && ey > B[b + 4] || pz > B[b + 5] && ez > B[b + 5]) continue;
                    near[count++] = k;
                }
                if (count == 0) continue;
                float over = NearFinger(c, near, count, px, py, pz) - margin; if (over >= FingerDepthOver) continue;
                float sum = 0f;
                for (int t = 0; t < FingerSteps; ++t)
                {
                    float l = (t + .5f) * FingerStep, d = NearFinger(c, near, count, px + nx * l, py + ny * l, pz + nz * l) - margin;
                    sum += FingerStep * Math.Max(0f, Math.Min(1f, .5f - d / FingerStep)); // a step partly in counts partly
                }
                if (sum <= 0f) continue;
                if (over > 0f) sum *= 1f - over / FingerDepthOver;
                into[o] = nx; into[o + 1] = ny; into[o + 2] = nz; into[o + 3] = FingerDepthMost * (1f - (float)Math.Exp(-sum / FingerDepthMost));
            }
        }
        static float NearFinger(C2FastColliders c, int[] near, int count, float x, float y, float z)
        {
            float best = 1f; float[] B = c.SdfBounds, R = c.SdfPose;
            for (int q = 0; q < count; ++q)
            {
                int k = near[q], b = k * 6, p = k * 12;
                if (x < B[b] || y < B[b + 1] || z < B[b + 2] || x > B[b + 3] || y > B[b + 4] || z > B[b + 5]) continue;
                float rx = x - R[p + 9], ry = y - R[p + 10], rz = z - R[p + 11], d, gx, gy, gz;
                if (c.Sdfs[k].Sample(R[p] * rx + R[p + 3] * ry + R[p + 6] * rz, R[p + 1] * rx + R[p + 4] * ry + R[p + 7] * rz, R[p + 2] * rx + R[p + 5] * ry + R[p + 8] * rz, out d, out gx, out gy, out gz) && d < best) best = d;
            }
            return best;
        }

        // Skin against hands and bodies, after the transfer to the visible mesh. Skin vertices sit
        // between and slightly off the solver nodes, so a finger can still show through between
        // them. Every simulated skin vertex inside a capsule, or lying over one within
        // SkinCoverDepth, is moved inward (along the animated outward direction of its node) to
        // just under the capsule; a vertex beside a capsule is pushed off it as usual. ids: skin
        // vertex indices, nodes: their solver node. Returns the number of vertices moved.
        internal static float SkinCoverDepth = .006f;
        int[] fingerList = new int[0]; float[] fingerBox = new float[0];
        internal int ProjectSkinOnCapsules(float[] output, int[] ids, int[] nodes, C2FastColliders c, float margin)
        { return ids == null ? 0 : ProjectSkinOnCapsules(output, ids, nodes, c, margin, ids.Length); }
        // The first `count` entries of ids/nodes only.
        internal int ProjectSkinOnCapsules(float[] output, int[] ids, int[] nodes, C2FastColliders c, float margin, int count)
        {
            int nc = c.CapsuleCount; if (nc == 0 || ids == null || nodes == null || count > ids.Length || count > nodes.Length) return 0;
            float[] q = c.Capsules; float reach = SkinCoverDepth;
            // Broad phase: only finger-sized capsules can act, and only on rows inside their
            // reach. One box around all of them rejects most rows with a single test; a row
            // inside it still checks every finger exactly as before.
            if (fingerList.Length < nc) { fingerList = new int[nc]; fingerBox = new float[nc * 6]; }
            float thick = OneSidedMaxRadius; int nf = 0; float bx0 = float.MaxValue, by0 = float.MaxValue, bz0 = float.MaxValue, bx1 = float.MinValue, by1 = float.MinValue, bz1 = float.MinValue;
            for (int k = 0; k < nc; ++k)
            {
                int b = k * 7; if (!ActsOneSided(c, k)) continue; thick = Math.Max(thick, c.CapsuleMost(k));
                float ext = c.CapsuleReach(k) + margin + reach; int fb = nf * 6;
                fingerBox[fb] = Math.Min(q[b], q[b + 3]) - ext; fingerBox[fb + 1] = Math.Min(q[b + 1], q[b + 4]) - ext; fingerBox[fb + 2] = Math.Min(q[b + 2], q[b + 5]) - ext;
                fingerBox[fb + 3] = Math.Max(q[b], q[b + 3]) + ext; fingerBox[fb + 4] = Math.Max(q[b + 1], q[b + 4]) + ext; fingerBox[fb + 5] = Math.Max(q[b + 2], q[b + 5]) + ext;
                fingerList[nf++] = k;
                bx0 = Math.Min(bx0, Math.Min(q[b], q[b + 3]) - ext); bx1 = Math.Max(bx1, Math.Max(q[b], q[b + 3]) + ext);
                by0 = Math.Min(by0, Math.Min(q[b + 1], q[b + 4]) - ext); by1 = Math.Max(by1, Math.Max(q[b + 1], q[b + 4]) + ext);
                bz0 = Math.Min(bz0, Math.Min(q[b + 2], q[b + 5]) - ext); bz1 = Math.Max(bz1, Math.Max(q[b + 2], q[b + 5]) + ext);
            }
            if (nf == 0) return 0;
            // A push can carry a row at most one capsule diameter plus the reach per pass.
            float slack = 3f * (2f * (thick + margin) + reach);
            bx0 -= slack; by0 -= slack; bz0 -= slack; bx1 += slack; by1 += slack; bz1 += slack;
            skinOut = output; skinIds = ids; skinNodes = nodes; skinColliders = c; skinMargin = margin; skinMoved = 0; capCount = nf;
            cx0 = bx0; cy0 = by0; cz0 = bz0; cx1 = bx1; cy1 = by1; cz1 = bz1;
            if (capBody == null) capBody = CapsuleRows;
            if (Pool != null) Pool.For(count, SkinLeast, capBody); else capBody(0, count, 0);
            return skinMoved;
        }
        int capCount; float cx0, cy0, cz0, cx1, cy1, cz1;
        void CapsuleRows(int from, int to, int chunk)
        {
            float[] output = skinOut, q = skinColliders.Capsules, ends = skinColliders.CapsuleEnds; int[] ids = skinIds, nodes = skinNodes; int nf = capCount, moved = 0; float margin = skinMargin, reach = SkinCoverDepth;
            float bx0 = cx0, by0 = cy0, bz0 = cz0, bx1 = cx1, by1 = cy1, bz1 = cz1; SkinSide[] sides = Sides;
            for (int v = from; v < to; ++v)
            {
                int a = ids[v] * 3; if (a < 0 || a + 2 >= output.Length) continue;
                { float x = output[a], y = output[a + 1], z = output[a + 2]; if (x < bx0 || x > bx1 || y < by0 || y > by1 || z < bz0 || z > bz1) continue; }
                int node = nodes[v]; SkinSide g = null;
                foreach (SkinSide rg in sides) if (node >= rg.Offset && node < rg.Offset + rg.N) { g = rg; break; }
                if (g == null) continue;
                int li = (node - g.Offset) * 3;
                float hx = g.AnimOutward[li], hy = g.AnimOutward[li + 1], hz = g.AnimOutward[li + 2];
                bool hasN = hx * hx + hy * hy + hz * hz > .25f;
                float px = output[a], py = output[a + 1], pz = output[a + 2]; bool changed = false;
                for (int pass = 0; pass < 3; ++pass)
                {
                    // A pass that moves nothing leaves the next passes nothing to do.
                    bool passChanged = false;
                    for (int fi = 0; fi < nf; ++fi)
                    {
                        int fb = fi * 6;
                        if (px < fingerBox[fb] || px > fingerBox[fb + 3] || py < fingerBox[fb + 1] || py > fingerBox[fb + 4] ||
                            pz < fingerBox[fb + 2] || pz > fingerBox[fb + 5]) continue;
                        int b = fingerList[fi] * 7;
                        float r = q[b + 6] + margin;
                        float ax, ay, az, bx, by, bz; skinColliders.Meet(fingerList[fi], px, py, pz, out ax, out ay, out az, out bx, out by, out bz);
                        float abx = bx - ax, aby = by - ay, abz = bz - az, ab2 = abx * abx + aby * aby + abz * abz;
                        float u = ab2 > 1e-12f ? ((px - ax) * abx + (py - ay) * aby + (pz - az) * abz) / ab2 : 0f; u = u < 0 ? 0 : u > 1 ? 1 : u;
                        float end = ends[fingerList[fi]];
                        if (end != q[b + 6])
                        {
                            r = C2FastColliders.Taper(abx, aby, abz, px - ax, py - ay, pz - az, r, end + margin, out u); // from here on: that ball
                            ax += abx * u; ay += aby * u; az += abz * u; bx = ax; by = ay; bz = az; abx = aby = abz = 0f; u = 0f;
                        }
                        float dx = px - ax - abx * u, dy = py - ay - aby * u, dz = pz - az - abz * u, d2 = dx * dx + dy * dy + dz * dz;
                        float d = (float)Math.Sqrt(d2);
                        if (!hasN)
                        {
                            if (d2 < r * r && d > 1e-7f) { float s = (r - d) / d; px += dx * s; py += dy * s; pz += dz * s; passChanged = true; }
                            continue;
                        }
                        bool inside = d2 < r * r; float gap = d - r;
                        // Beyond the reach, the push below is never used: skip computing it.
                        if (!inside && (gap >= reach || !(d > 1e-7f))) continue;
                        float ox, oy, oz;
                        OneSidedPush(ax, ay, az, bx, by, bz, r, px, py, pz, hx, hy, hz, out ox, out oy, out oz);
                        if (inside) { px += ox; py += oy; pz += oz; passChanged = true; continue; }
                        // Lying over a finger (outside it, its axis deeper): only the part of the
                        // push that carries the skin round to the finger's inner side, fading out
                        // over SkinCoverDepth, so the skin moves continuously and never snaps.
                        float rs = (r - d) / d, w = 1f - gap / reach;
                        float cxd = ox - dx * rs, cyd = oy - dy * rs, czd = oz - dz * rs;
                        if (cxd * cxd + cyd * cyd + czd * czd < 1e-12f) continue;
                        px += w * cxd; py += w * cyd; pz += w * czd; passChanged = true;
                    }
                    if (!passChanged) break;
                    changed = true;
                }
                if (changed) { output[a] = px; output[a + 1] = py; output[a + 2] = pz; ++moved; }
            }
            Interlocked.Add(ref skinMoved, moved);
        }

        void Collide(Region g, C2FastColliders c, float margin, float friction, bool count) { Collide(g, c, margin, friction, count, true); }
        internal static float MouthBackside = .004f, MouthEngage = .012f, MouthRamp = .25f;
        // Suction: rate at full strength (share of the way per substep), seal circle (share of
        // the mouth's reach), and how much drawn-in skin narrows toward the mouth's axis.
        internal static float MouthPull = .05f, MouthSeal = .6f, MouthSqueeze = .45f;
        // Skin is beside an open face edge (in the mouth opening) when its offset from the
        // nearest face point is less than this share along the face's normal.
        internal static float FaceEdgeShare = .7f;
        // Only the lips' edges are the opening: a face point within this share of a mouth's
        // reach from its lips (elsewhere an edge is just a fold of the simplified face).
        internal static float LipZone = .8f;
        static bool NearLips(C2FastColliders c, float x, float y, float z)
        {
            float[] m = c.Mouths;
            for (int k = 0; k < c.MouthCount; ++k)
            {
                int b = k * 7; float r = m[b + 6] * LipZone, dx = x - m[b], dy = y - m[b + 1], dz = z - m[b + 2];
                if (dx * dx + dy * dy + dz * dz < r * r) return true;
            }
            return false;
        }

        // judge: depth may mark a prop as inside (not after the deviation clamp, which can
        // itself pull tissue deep into a prop that presses past the limit).
        void Collide(Region g, C2FastColliders c, float margin, float friction, bool count, bool judge)
        {
            int o = g.Offset; float[] sx = x, sp = pPrev;
            int contacts = 0;
            bool oneSided = OneSided; const uint all = 0xffffffffu; uint live = c.SdfCount >= 32 ? all : (1u << c.SdfCount) - 1u;
            // Skin nodes first, so an interior node sees this pass's skin contacts next to it.
            for (int it = 0; it < 2 * g.N; ++it)
            {
                int i = it < g.N ? it : it - g.N;
                if (g.IsPin[i] || g.IsInterior[i] != it >= g.N) continue;
                int si = g.SurfaceIndex[i];
                int a = (o + i) * 3;
                float px = sx[a], py = sx[a + 1], pz = sx[a + 2];
                bool touched = false; float nxs = 0, nys = 0, nzs = 0;
                float mvx = 0, mvy = 0, mvz = 0; int moving = 0; // motion of the touching prop / capsule surface this substep
                float ox = 0, oy = 0, oz = 0; uint mask = 0, mask0 = 0, touch = 0, touch0 = 0;
                if (oneSided) { ox = g.Outward[i * 3]; oy = g.Outward[i * 3 + 1]; oz = g.Outward[i * 3 + 2]; mask = mask0 = g.InsideMask[i]; touch = touch0 = g.TouchMask[i]; }
                bool letGo = g.LetGo[i]; // slipped off what dragged it away (MarkLetGo)
                int primEnd = letGo ? g.PrimStart[i] : g.PrimStart[i + 1];
                for (int pi = g.PrimStart[i], pe = primEnd; pi < pe; ++pi)
                {
                    int k = g.PrimItems[pi];
                    if (k >= 0) continue;
                    k = -1 - k;
                    int b = k * 4; float r = c.Spheres[b + 3] + margin;
                    float dx = px - c.Spheres[b], dy = py - c.Spheres[b + 1], dz = pz - c.Spheres[b + 2];
                    float d2 = dx * dx + dy * dy + dz * dz;
                    if (d2 >= r * r || d2 < 1e-14f) continue;
                    float d = (float)Math.Sqrt(d2), push = (r - d) / d;
                    px += dx * push; py += dy * push; pz += dz * push; touched = true; nxs += dx; nys += dy; nzs += dz;
                }
                for (int pi = g.PrimStart[i], pe = primEnd; pi < pe; ++pi)
                {
                    int k = g.PrimItems[pi];
                    if (k < 0) continue;
                    int b = k * 7; float[] q = c.Capsules, q0 = capStart; float r = q[b + 6] + margin;
                    float c0 = q[b], c1 = q[b + 1], c2 = q[b + 2], c3 = q[b + 3], c4 = q[b + 4], c5 = q[b + 5], s0 = q0[b], s1 = q0[b + 1], s2 = q0[b + 2], s3 = q0[b + 3], s4 = q0[b + 4], s5 = q0[b + 5];
                    // Pose at this substep (swept from last frame's) and at the start of the substep.
                    float al = g.Alpha, ap = g.AlphaPrev;
                    if (c.Wide[k * 5 + 3] != 0f)
                    {
                        // Flat: the capsule of it this node lies over, now and at the start of the frame.
                        int wo = k * 5; float[] w = c.Wide, w0s = capStartWide; float x0 = s0 + al * (c0 - s0), y0 = s1 + al * (c1 - s1), z0 = s2 + al * (c2 - s2);
                        float t = C2FastColliders.Lane(s3 + al * (c3 - s3) - x0, s4 + al * (c4 - s4) - y0, s5 + al * (c5 - s5) - z0, px - x0, py - y0, pz - z0,
                            w0s[wo] + al * (w[wo] - w0s[wo]), w0s[wo + 1] + al * (w[wo + 1] - w0s[wo + 1]), w0s[wo + 2] + al * (w[wo + 2] - w0s[wo + 2]), w[wo + 3], w[wo + 4]);
                        float ta = t * w[wo + 3], tb = t * w[wo + 4];
                        c0 += w[wo] * ta; c1 += w[wo + 1] * ta; c2 += w[wo + 2] * ta; c3 += w[wo] * tb; c4 += w[wo + 1] * tb; c5 += w[wo + 2] * tb;
                        s0 += w0s[wo] * ta; s1 += w0s[wo + 1] * ta; s2 += w0s[wo + 2] * ta; s3 += w0s[wo] * tb; s4 += w0s[wo + 1] * tb; s5 += w0s[wo + 2] * tb;
                    }
                    float qax = s0 + al * (c0 - s0), qay = s1 + al * (c1 - s1), qaz = s2 + al * (c2 - s2);
                    float qbx = s3 + al * (c3 - s3), qby = s4 + al * (c4 - s4), qbz = s5 + al * (c5 - s5);
                    float abx = qbx - qax, aby = qby - qay, abz = qbz - qaz;
                    float apx = px - qax, apy = py - qay, apz = pz - qaz;
                    float ab2 = abx * abx + aby * aby + abz * abz;
                    float u = ab2 > 1e-12f ? (apx * abx + apy * aby + apz * abz) / ab2 : 0f; u = u < 0 ? 0 : u > 1 ? 1 : u;
                    float end = c.CapsuleEnds[k]; bool tapered = end != q[b + 6];
                    if (tapered) r = C2FastColliders.Taper(abx, aby, abz, apx, apy, apz, r, end + margin, out u);
                    float dx = apx - abx * u, dy = apy - aby * u, dz = apz - abz * u;
                    float d2 = dx * dx + dy * dy + dz * dz;
                    if (d2 >= r * r) continue;
                    float d = (float)Math.Sqrt(d2), push;
                    // One-sided: a hand is always outside the tissue. A node whose finger axis lies
                    // deeper than itself (the finger got past it) goes to the finger's inner side,
                    // never outward over it, so skin cannot close over a hand (OneSidedPush).
                    float hx = 0, hy = 0, hz = 0;
                    if (oneSided && CapsuleOneSided) { hx = g.AnimOutward[i * 3]; hy = g.AnimOutward[i * 3 + 1]; hz = g.AnimOutward[i * 3 + 2]; }
                    if (ActsOneSided(c, k) && hx * hx + hy * hy + hz * hz > .25f)
                    {
                        if (tapered) { float bax = qax + abx * u, bay = qay + aby * u, baz = qaz + abz * u; OneSidedPush(bax, bay, baz, bax, bay, baz, r, px, py, pz, hx, hy, hz, out dx, out dy, out dz); }
                        else OneSidedPush(qax, qay, qaz, qbx, qby, qbz, r, px, py, pz, hx, hy, hz, out dx, out dy, out dz);
                        // Carried round the finger a little per pass, not in one jump: a node that
                        // jumped past its neighbours would turn elements inside out and twitch.
                        float pl = (float)Math.Sqrt(dx * dx + dy * dy + dz * dz), cap = (r - d) + UnwrapStep;
                        if (pl > cap) { float ks = cap / pl; dx *= ks; dy *= ks; dz *= ks; pl = cap; }
                        push = 1f; d = r - pl; // PushAcc below adds r - d = push length
                    }
                    else if (d2 < 1e-14f) continue;
                    else push = (r - d) / d;
                    if (CapsuleFriction)
                    {
                        // Motion of this point of the capsule over the substep (its surface carries the skin it presses).
                        float du = al - ap, w0 = 1f - u;
                        mvx += du * (w0 * (c0 - s0) + u * (c3 - s3));
                        mvy += du * (w0 * (c1 - s1) + u * (c4 - s4));
                        mvz += du * (w0 * (c2 - s2) + u * (c5 - s5));
                        ++moving; g.PushAcc[i] += r - d;
                    }
                    px += dx * push; py += dy * push; pz += dz * push; touched = true; nxs += dx; nys += dy; nzs += dz;
                }
                uint near = all; int sdfEnd = c.SdfCount;
                if (sdfEnd > 0 && NearHolds(g.SdfNearAt, i * 3, px, py, pz))
                {
                    // Out of every other prop's bounds: as the bounds test below leaves them.
                    near = g.SdfNear[i]; mask &= near | ~live; touch &= near | ~live;
                    if (near == 0 && sdfEnd <= 32) sdfEnd = 0;
                }
                for (int k = 0; k < sdfEnd; ++k)
                {
                    if (k < 32 && (near & (1u << k)) == 0) continue;
                    int bb = k * 6; float[] B = c.SdfBounds;
                    uint bit = k < 32 ? 1u << k : 0u;
                    if (letGo) { mask &= ~bit; touch &= ~bit; continue; }
                    if (px < B[bb] || py < B[bb + 1] || pz < B[bb + 2] || px > B[bb + 3] || py > B[bb + 4] || pz > B[bb + 5]) { mask &= ~bit; touch &= ~bit; continue; }
                    int pa = k * 12; float[] R = g.SdfNow;
                    float rx = px - R[pa + 9], ry = py - R[pa + 10], rz = pz - R[pa + 11];
                    // local = R^T * (p - t)
                    float lx = R[pa] * rx + R[pa + 3] * ry + R[pa + 6] * rz;
                    float ly = R[pa + 1] * rx + R[pa + 4] * ry + R[pa + 7] * rz;
                    float lz = R[pa + 2] * rx + R[pa + 5] * ry + R[pa + 8] * rz;
                    float dist, gx, gy, gz;
                    if (!c.Sdfs[k].Sample(lx, ly, lz, out dist, out gx, out gy, out gz)) { mask &= ~bit; touch &= ~bit; continue; }
                    if (dist >= margin) { if (dist >= margin + ReleaseGap) { mask &= ~bit; touch &= ~bit; } continue; }
                    float wx = R[pa] * gx + R[pa + 1] * gy + R[pa + 2] * gz;
                    float wy = R[pa + 3] * gx + R[pa + 4] * gy + R[pa + 5] * gz;
                    float wz = R[pa + 6] * gx + R[pa + 7] * gy + R[pa + 8] * gz;
                    float flip = -1f; // a finger the node got past: how far it goes toward the finger's inner side
                    if (c.SdfHand[k])
                    {
                        // A finger is always outside the tissue (as OneSidedPush for the finger
                        // capsules): a node it would push outward over itself goes through to its
                        // inner side instead, a little per pass, so skin cannot close over a hand.
                        float hx = 0, hy = 0, hz = 0;
                        if (oneSided && CapsuleOneSided) { hx = g.AnimOutward[i * 3]; hy = g.AnimOutward[i * 3 + 1]; hz = g.AnimOutward[i * 3 + 2]; }
                        float sh = wx * hx + wy * hy + wz * hz;
                        if (hx * hx + hy * hy + hz * hz > .25f && sh > 0f)
                        {
                            // The push with its outward part turned inward (continuous, as OneSidedPush),
                            // as far as it takes to leave the finger, at most the depth plus a step per pass.
                            float mx = wx - 2f * sh * hx, my = wy - 2f * sh * hy, mz = wz - 2f * sh * hz, ml = (float)Math.Sqrt(mx * mx + my * my + mz * mz);
                            if (ml < 1e-6f) { mx = -hx; my = -hy; mz = -hz; } else { mx /= ml; my /= ml; mz /= ml; }
                            float dlx = R[pa] * mx + R[pa + 3] * my + R[pa + 6] * mz, dly = R[pa + 1] * mx + R[pa + 4] * my + R[pa + 7] * mz, dlz = R[pa + 2] * mx + R[pa + 5] * my + R[pa + 8] * mz;
                            float most = (margin - dist) + UnwrapStep;
                            flip = c.Sdfs[k].ExitAlong(lx, ly, lz, dlx, dly, dlz, margin, most);
                            wx = mx; wy = my; wz = mz;
                        }
                        goto accept;
                    }
                    if (oneSided && bit != 0)
                    {
                        // Contact history decides whether the prop is outside or inside the tissue
                        // at this node; inside means the prop is ignored here until it leaves.
                        //  - Skin contact from outside starts shallow (props sweep through the
                        //    substeps) and does not push the skin outward.
                        //  - A prop reaches the first layer of interior nodes between skin nodes
                        //    that it presses; reaching interior tissue with no skin pressed next to
                        //    it means it got through the skin: inside.
                        //  - Contact from outside lasts until the node is clear of the prop: pressing
                        //    from outside never turns into "inside", however hard.
                        if ((mask & bit) != 0) continue;
                        bool skin = !g.IsInterior[i];
                        float dot = wx * ox + wy * oy + wz * oz;
                        int nTouch = 0, nTouchSkin = 0, nInside = 0;
                        for (int q = g.NbrStart[i], qe = g.NbrStart[i + 1]; q < qe; ++q)
                        {
                            int j = g.NbrItems[q];
                            if ((g.TouchMask[j] & bit) != 0) { ++nTouch; if (!g.IsInterior[j]) ++nTouchSkin; }
                            else if ((g.InsideMask[j] & bit) != 0) ++nInside;
                        }
                        bool ok;
                        if ((touch & bit) != 0)
                        {
                            ok = true; // contact from outside is never released while it lasts
                        }
                        else
                        {
                            float mx = px - sp[a], my = py - sp[a + 1], mz = pz - sp[a + 2];
                            float reach = EntryDepth + 1.5f * ((k < g.SdfTravel.Length ? g.SdfTravel[k] : 0f) + (float)Math.Sqrt(mx * mx + my * my + mz * mz));
                            if (judge && margin - dist > reach) ok = false;
                            else if (!skin) ok = nTouchSkin > 0 && nTouch > nInside;
                            else if (nTouch > nInside) ok = true;
                            else if (nInside > 0) ok = false;
                            else ok = dot <= StartOutwardLimit;
                        }
                        if (!ok) { mask |= bit; touch &= ~bit; continue; }
                        touch |= bit;
                        goto accept;
                    }
                    accept:
                    float push = flip >= 0f ? flip : margin - dist;
                    g.PushAcc[i] += margin - dist;
                    {
                        // Where this point of the prop was at the start of the substep.
                        float[] Q = g.SdfPrevStep;
                        float qx = Q[pa] * lx + Q[pa + 1] * ly + Q[pa + 2] * lz + Q[pa + 9];
                        float qy = Q[pa + 3] * lx + Q[pa + 4] * ly + Q[pa + 5] * lz + Q[pa + 10];
                        float qz = Q[pa + 6] * lx + Q[pa + 7] * ly + Q[pa + 8] * lz + Q[pa + 11];
                        mvx += px - qx; mvy += py - qy; mvz += pz - qz; ++moving;
                    }
                    px += wx * push; py += wy * push; pz += wz * push; touched = true; nxs += wx; nys += wy; nzs += wz;
                    if (near != all && !NearHolds(g.SdfNearAt, i * 3, px, py, pz)) near = all;
                }
                if (si >= 0 && g.CandStart[si + 1] > g.CandStart[si])
                {
                    float qx, qy, qz, nx, ny, nz; int tri;
                    if (ClosestCandidate(c, g, si, px, py, pz, out qx, out qy, out qz, out nx, out ny, out nz, out tri))
                    {
                        // Closed props/bodies: the outward face normal tells inside from outside,
                        // so skin that starts inside or tunnels in is still pushed out.
                        float sNow = (px - qx) * nx + (py - qy) * ny + (pz - qz) * nz;
                        // A face is an open shell: skin well behind one of its triangles is inside
                        // the mouth (past the lip edge or an inner wall) and stays there.
                        // With hysteresis: once inside it stays inside until it is clearly in front
                        // of the nearest face triangle again, so it cannot flip every pass.
                        bool face = tri >= 0 && tri < c.TriMouth.Length && c.TriMouth[tri];
                        bool behindFace = false;
                        // Beside an open edge of the face (the lips at the mouth opening): the
                        // nearest point is on the edge and the skin lies off to its side, not in
                        // front of or behind it. That is the opening itself: not pushed.
                        if (face)
                        {
                            float ex = px - qx, ey = py - qy, ez = pz - qz, ed = (float)Math.Sqrt(ex * ex + ey * ey + ez * ez);
                            bool lips = NearLips(c, qx, qy, qz);
                            if (lips && ed > 1e-5f && Math.Abs(sNow) < FaceEdgeShare * ed) behindFace = true;
                            else if (g.InMouth[i]) { if (sNow > margin) g.InMouth[i] = false; else behindFace = true; }
                            // Skin gets inside only through the mouth: behind a cheek, the chin or
                            // the nose it is pushed out like any solid body.
                            else if (sNow < -MouthBackside && lips) { g.InMouth[i] = true; behindFace = true; }
                        }
                        else g.InMouth[i] = false;
                        if (sNow < margin && !behindFace)
                        {
                            float push = margin - sNow;
                            px += nx * push; py += ny * push; pz += nz * push; touched = true;
                            nxs += nx; nys += ny; nzs += nz;
                        }
                    }
                }
                if (count) g.Pressed[i] = touched;
                bool partnerMoved = false;
                if (g.PartnerActive && g.NearExternal[i] && g.PCandStart[i + 1] > g.PCandStart[i])
                {
                    // The other breast (rigid at its frame-start shape for this frame): each side
                    // resolves half of the overlap it started the frame with, so they meet midway.
                    float best = float.MaxValue, qx = 0, qy = 0, qz = 0; int bt = -1;
                    for (int pc = g.PCandStart[i], pce = g.PCandStart[i + 1]; pc < pce; ++pc)
                    {
                        int t = g.PCandItems[pc]; float cx, cy, cz;
                        ClosestOnFace(xFrame, g.PartnerFaces, t, px, py, pz, out cx, out cy, out cz);
                        float dx = px - cx, dy = py - cy, dz = pz - cz, d2 = dx * dx + dy * dy + dz * dz;
                        if (d2 < best) { best = d2; bt = t; qx = cx; qy = cy; qz = cz; }
                    }
                    if (bt >= 0)
                    {
                        float nx = g.PartnerNormal[bt * 3], ny = g.PartnerNormal[bt * 3 + 1], nz = g.PartnerNormal[bt * 3 + 2];
                        float sd = (px - qx) * nx + (py - qy) * ny + (pz - qz) * nz, s0 = g.PCandS0[i];
                        // A node may stay as deep in the other breast as it is in the animated pose;
                        // only overlap beyond that (a squeeze) is taken back, half by each side.
                        float nat = g.NatSd != null ? g.NatSd[i] : float.MaxValue, allowed = Math.Min(separationGap, nat), floor = Math.Min(0f, nat);
                        float smin = s0 < allowed ? floor + (s0 - floor) * (1f - SeparationShare) : allowed;
                        if (sd < smin) { float push = Math.Min(smin - sd, SeparationStep); px += nx * push; py += ny * push; pz += nz * push; partnerMoved = true; }
                    }
                }
                if (mask != mask0) g.InsideMask[i] = mask;
                if (touch != touch0) g.TouchMask[i] = touch;
                if (touched)
                {
                    ++contacts;
                    float nl = (float)Math.Sqrt(nxs * nxs + nys * nys + nzs * nzs);
                    if (nl > 1e-9f && friction > 0)
                    {
                        nxs /= nl; nys /= nl; nzs /= nl;
                        float dx = px - sp[a], dy = py - sp[a + 1], dz = pz - sp[a + 2];
                        if (moving > 0 && PropFriction)
                        {
                            // Studio items: Coulomb friction against the prop's own surface motion
                            // (position-based: the tangential slip this substep may be cancelled up
                            // to mu times the push the prop gave the node this substep). Light
                            // contact slides; firmly pressed skin holds, so a hard push carries the
                            // breast instead of letting the prop slip round into it. mu rises from the
                            // contact friction to the grip setting as the tissue is pressed deeper.
                            float im = 1f / moving; dx -= mvx * im; dy -= mvy * im; dz -= mvz * im;
                            float dn = dx * nxs + dy * nys + dz * nzs;
                            float tx = dx - dn * nxs, ty = dy - dn * nys, tz = dz - dn * nzs;
                            float tl = (float)Math.Sqrt(tx * tx + ty * ty + tz * tz);
                            if (tl > 1e-9f)
                            {
                                float al = g.Alpha, be = 1f - al;
                                float ex = px - (be * tPrev[a] + al * tCur[a]), ey = py - (be * tPrev[a + 1] + al * tCur[a + 1]), ez = pz - (be * tPrev[a + 2] + al * tCur[a + 2]);
                                float u = ((float)Math.Sqrt(ex * ex + ey * ey + ez * ez) - GripFrom) / Math.Max(1e-4f, GripFull - GripFrom);
                                u = u < 0 ? 0 : u > 1 ? 1 : u; u = u * u * (3 - 2 * u);
                                float mu = friction + (Math.Max(friction, propGrip * GripMaxMu) - friction) * u;
                                float budget = mu * g.PushAcc[i];
                                float k = tl <= budget ? 1f : budget / tl;
                                px -= tx * k; py -= ty * k; pz -= tz * k;
                            }
                        }
                        else
                        {
                            // Hands and bodies: remove part of the tangential motion (as in 0.3.5).
                            float dn = dx * nxs + dy * nys + dz * nzs;
                            float tx = dx - dn * nxs, ty = dy - dn * nys, tz = dz - dn * nzs;
                            px -= tx * friction; py -= ty * friction; pz -= tz * friction;
                        }
                    }
                    sx[a] = px; sx[a + 1] = py; sx[a + 2] = pz;
                }
                else if (partnerMoved) { sx[a] = px; sx[a + 1] = py; sx[a + 2] = pz; }
            }
            if (count) Interlocked.Add(ref contactCounter, contacts);
            if (CapsuleFaces && oneSided && c.CapsuleCount > 0 && (count || !FacesLastPassOnly)) CollideFaces(g, c, margin);
        }

        const float CandidateRadius = .02f, CandidateSlack = .01f;
        internal static float PrimitiveReach = .04f; // a sphere/capsule further than this from a node at frame start is skipped for that node

        // Once per frame and region: for every node, the spheres and capsules close enough to touch
        // it during this frame (the node stays near its start; colliders are this frame's poses).
        // Each contact pass then tests a handful instead of every primitive.
        void PreparePrimitiveCandidates(Region g, C2FastColliders c)
        {
            int o = g.Offset, count = 0; int[] items = g.PrimItems;
            int ns = c.SphereCount, nc = c.CapsuleCount;
            g.FaceCapCount = 0;
            if (ns + nc == 0) { Array.Clear(g.PrimStart, 0, g.PrimStart.Length); return; }
            float reach = PrimitiveReach;
            for (int i = 0; i < g.N; ++i)
            {
                g.PrimStart[i] = count;
                if (g.IsPin[i]) continue;
                int a = (o + i) * 3; float px = x[a], py = x[a + 1], pz = x[a + 2];
                for (int k = 0; k < ns; ++k)
                {
                    int b = k * 4; float r = c.Spheres[b + 3] + reach;
                    float dx = px - c.Spheres[b], dy = py - c.Spheres[b + 1], dz = pz - c.Spheres[b + 2];
                    if (dx * dx + dy * dy + dz * dz >= r * r) continue;
                    if (count >= items.Length) { Array.Resize(ref g.PrimItems, items.Length * 2); items = g.PrimItems; }
                    items[count++] = -1 - k;
                }
                float[] q = c.Capsules;
                for (int k = 0; k < nc; ++k)
                {
                    int b = k * 7; float r = c.CapsuleReach(k) + reach;
                    float abx = q[b + 3] - q[b], aby = q[b + 4] - q[b + 1], abz = q[b + 5] - q[b + 2];
                    float apx = px - q[b], apy = py - q[b + 1], apz = pz - q[b + 2];
                    float ab2 = abx * abx + aby * aby + abz * abz;
                    float u = ab2 > 1e-12f ? (apx * abx + apy * aby + apz * abz) / ab2 : 0f; u = u < 0 ? 0 : u > 1 ? 1 : u;
                    float dx = apx - abx * u, dy = apy - aby * u, dz = apz - abz * u;
                    if (dx * dx + dy * dy + dz * dz >= r * r) continue;
                    if (count >= items.Length) { Array.Resize(ref g.PrimItems, items.Length * 2); items = g.PrimItems; }
                    items[count++] = k;
                }
            }
            g.PrimStart[g.N] = count;
            if (!CapsuleFaces || nc == 0 || g.OuterFaces == null) return;
            // Outer faces near a capsule: any capsule a corner node has as a candidate.
            // Kept only where the face's bounding sphere comes within the capsule's radius plus this
            // frame's capsule travel plus FaceSlack: the face pass runs several times per substep,
            // so the 4 cm node reach would make it test far too many pairs.
            int[] f = g.OuterFaces; int fc = 0; int[] pairs = g.FaceCaps; float[] cq = c.Capsules, c0 = capStart;
            for (int t = 0; t < f.Length; t += 3)
            {
                bool sphere = false; float fx = 0, fy = 0, fz = 0, frad = 0;
                for (int e = 0; e < 3; ++e)
                {
                    int v = f[t + e];
                    for (int pi = g.PrimStart[v], pe = g.PrimStart[v + 1]; pi < pe; ++pi)
                    {
                        int k = items[pi]; if (k < 0 || cq[k * 7 + 6] > OneSidedMaxRadius) continue;
                        bool dup = false;
                        for (int back = fc - 2; back >= 0 && pairs[back] == t; back -= 2) if (pairs[back + 1] == k) { dup = true; break; }
                        if (dup) continue;
                        if (!sphere) { FaceSphere(o, f, t, x, out fx, out fy, out fz, out frad); sphere = true; }
                        int b = k * 7;
                        float travel = Math.Max(Dist(cq, b, c0, b), Dist(cq, b + 3, c0, b + 3));
                        float faceReach = cq[b + 6] + frad + travel + FaceSlack;
                        if (SegmentDistance2(fx, fy, fz, cq[b], cq[b + 1], cq[b + 2], cq[b + 3], cq[b + 4], cq[b + 5]) >= faceReach * faceReach &&
                            SegmentDistance2(fx, fy, fz, c0[b], c0[b + 1], c0[b + 2], c0[b + 3], c0[b + 4], c0[b + 5]) >= faceReach * faceReach) continue;
                        if (fc + 2 > pairs.Length) { Array.Resize(ref g.FaceCaps, pairs.Length * 2); pairs = g.FaceCaps; }
                        pairs[fc++] = t; pairs[fc++] = k;
                    }
                }
            }
            g.FaceCapCount = fc / 2;
        }

        internal static float FaceSlack = .004f;
        internal static bool FacesLastPassOnly = true; // once per substep, in the main contact pass
        internal static float FaceCornerSkip = 1.01f, FaceDeadBand = 0f, FaceRelax = 1f;

        // Centre of a face (outer face starting at t) and the largest corner distance from it.
        static void FaceSphere(int o, int[] f, int t, float[] x, out float cx, out float cy, out float cz, out float rad)
        {
            int a0 = (o + f[t]) * 3, a1 = (o + f[t + 1]) * 3, a2 = (o + f[t + 2]) * 3;
            cx = (x[a0] + x[a1] + x[a2]) / 3f; cy = (x[a0 + 1] + x[a1 + 1] + x[a2 + 1]) / 3f; cz = (x[a0 + 2] + x[a1 + 2] + x[a2 + 2]) / 3f;
            float d0 = Sq(x[a0] - cx, x[a0 + 1] - cy, x[a0 + 2] - cz), d1 = Sq(x[a1] - cx, x[a1 + 1] - cy, x[a1 + 2] - cz), d2 = Sq(x[a2] - cx, x[a2 + 1] - cy, x[a2 + 2] - cz);
            rad = (float)Math.Sqrt(Math.Max(d0, Math.Max(d1, d2)));
        }
        static float Sq(float x, float y, float z) { return x * x + y * y + z * z; }
        static float Dist(float[] p, int i, float[] q, int j) { return (float)Math.Sqrt(Sq(p[i] - q[j], p[i + 1] - q[j + 1], p[i + 2] - q[j + 2])); }
        static float SegmentDistance2(float px, float py, float pz, float ax, float ay, float az, float bx, float by, float bz)
        {
            float abx = bx - ax, aby = by - ay, abz = bz - az, ab2 = abx * abx + aby * aby + abz * abz;
            float u = ab2 > 1e-12f ? ((px - ax) * abx + (py - ay) * aby + (pz - az) * abz) / ab2 : 0f; u = u < 0 ? 0 : u > 1 ? 1 : u;
            return Sq(px - ax - abx * u, py - ay - aby * u, pz - az - abz * u);
        }

        // Surface triangles against hands and bodies. Node contacts alone let a thin finger slip
        // between two surface nodes, so that the face between them bridges over the finger. Here
        // a face the capsule reaches is moved inward (along the animated outward direction) until
        // its closest point leaves the capsule, shared among its corners by barycentric weight.
        internal static bool CapsuleFaces = false; // off: faces popping in and out of contact made the surface twitch; node contacts suffice
        void CollideFaces(Region g, C2FastColliders c, float margin)
        {
            if (g.FaceCapCount == 0) return;
            int o = g.Offset; int[] f = g.OuterFaces, pairs = g.FaceCaps; float[] q = c.Capsules, q0 = capStart, sx = x, hn = g.AnimOutward;
            float al = g.Alpha;
            for (int p = 0; p < g.FaceCapCount; ++p)
            {
                int t = pairs[2 * p], k = pairs[2 * p + 1];
                if (q[k * 7 + 6] > OneSidedMaxRadius || c.Wide[k * 5 + 3] != 0f) continue;
                int i0 = f[t], i1 = f[t + 1], i2 = f[t + 2];
                int a0 = (o + i0) * 3, a1 = (o + i1) * 3, a2 = (o + i2) * 3;
                int b = k * 7; float r = q[b + 6] + margin;
                float qax = q0[b] + al * (q[b] - q0[b]), qay = q0[b + 1] + al * (q[b + 1] - q0[b + 1]), qaz = q0[b + 2] + al * (q[b + 2] - q0[b + 2]);
                float qbx = q0[b + 3] + al * (q[b + 3] - q0[b + 3]), qby = q0[b + 4] + al * (q[b + 4] - q0[b + 4]), qbz = q0[b + 5] + al * (q[b + 5] - q0[b + 5]);
                {
                    float fx, fy, fz, frad; FaceSphere(o, f, t, sx, out fx, out fy, out fz, out frad);
                    float reach = r + frad;
                    if (SegmentDistance2(fx, fy, fz, qax, qay, qaz, qbx, qby, qbz) >= reach * reach) continue;
                }
                float w0, w1, w2, d2;
                SegmentTriangle(qax, qay, qaz, qbx, qby, qbz, sx, a0, a1, a2, out w0, out w1, out w2, out d2);
                if (d2 >= r * r) continue;
                // A face touching the finger at a corner is the node contact's job; faces act only
                // where a finger lies between corners.
                if (Math.Max(w0, Math.Max(w1, w2)) > FaceCornerSkip) continue;
                float fdepth = r - (float)Math.Sqrt(d2);
                // A thin band at the finger's surface is left to the node contacts and the skin
                // projection: faces popping in and out of contact there make the surface twitch.
                if (fdepth <= FaceDeadBand) continue;
                float nx = hn[i0 * 3] + hn[i1 * 3] + hn[i2 * 3], ny = hn[i0 * 3 + 1] + hn[i1 * 3 + 1] + hn[i2 * 3 + 1], nz = hn[i0 * 3 + 2] + hn[i1 * 3 + 2] + hn[i2 * 3 + 2];
                float nl = (float)Math.Sqrt(nx * nx + ny * ny + nz * nz); if (nl < 1e-6f) continue;
                nx /= nl; ny /= nl; nz /= nl;
                float cx = w0 * sx[a0] + w1 * sx[a1] + w2 * sx[a2], cy = w0 * sx[a0 + 1] + w1 * sx[a1 + 1] + w2 * sx[a2 + 1], cz = w0 * sx[a0 + 2] + w1 * sx[a1 + 2] + w2 * sx[a2 + 2];
                // The face's closest point is inside the finger: the same continuous one-sided push
                // as for nodes, shared among the corners by barycentric weight.
                float ex, ey, ez;
                OneSidedPush(qax, qay, qaz, qbx, qby, qbz, r, cx, cy, cz, nx, ny, nz, out ex, out ey, out ez);
                {
                    float el = (float)Math.Sqrt(ex * ex + ey * ey + ez * ez), cap = (r - (float)Math.Sqrt(d2)) + UnwrapStep;
                    if (el > cap) { float kk = cap / el; ex *= kk; ey *= kk; ez *= kk; el = cap; }
                    // Out to the dead band only, and part of the way per substep.
                    float want = Math.Max(0f, el - FaceDeadBand) * FaceRelax;
                    if (el > 1e-9f) { float kk = want / el; ex *= kk; ey *= kk; ez *= kk; }
                }
                float m0 = g.IsPin[i0] ? 0f : w0, m1 = g.IsPin[i1] ? 0f : w1, m2 = g.IsPin[i2] ? 0f : w2;
                // Never more than the push itself per corner: with pinned corners the usual 1/sum(w^2)
                // share would blow a tiny weight up into a huge move.
                float s = Math.Max(m0 * m0 + m1 * m1 + m2 * m2, Math.Max(m0, Math.Max(m1, m2)));
                if (s < 1e-6f) continue;
                float k0 = m0 / s, k1 = m1 / s, k2 = m2 / s;
                sx[a0] += ex * k0; sx[a0 + 1] += ey * k0; sx[a0 + 2] += ez * k0;
                sx[a1] += ex * k1; sx[a1 + 1] += ey * k1; sx[a1 + 2] += ez * k1;
                sx[a2] += ex * k2; sx[a2 + 1] += ey * k2; sx[a2 + 2] += ez * k2;
            }
        }

        // Closest point of triangle (x[a0], x[a1], x[a2]) to segment a-b: its barycentric weights
        // and the squared distance.
        static void SegmentTriangle(float ax, float ay, float az, float bx, float by, float bz, float[] x, int a0, int a1, int a2,
            out float w0, out float w1, out float w2, out float d2)
        {
            float px = x[a0], py = x[a0 + 1], pz = x[a0 + 2];
            float e1x = x[a1] - px, e1y = x[a1 + 1] - py, e1z = x[a1 + 2] - pz;
            float e2x = x[a2] - px, e2y = x[a2 + 1] - py, e2z = x[a2 + 2] - pz;
            float best = float.MaxValue; w0 = 1; w1 = w2 = 0;
            // Segment crossing the triangle.
            {
                float dx = bx - ax, dy = by - ay, dz = bz - az;
                float hx = dy * e2z - dz * e2y, hy = dz * e2x - dx * e2z, hz = dx * e2y - dy * e2x;
                float det = e1x * hx + e1y * hy + e1z * hz;
                if (Math.Abs(det) > 1e-14f)
                {
                    float inv = 1f / det, sx = ax - px, sy = ay - py, sz = az - pz;
                    float u = (sx * hx + sy * hy + sz * hz) * inv;
                    float qx = sy * e1z - sz * e1y, qy = sz * e1x - sx * e1z, qz = sx * e1y - sy * e1x;
                    float v = (dx * qx + dy * qy + dz * qz) * inv, s = (e2x * qx + e2y * qy + e2z * qz) * inv;
                    if (u >= 0 && v >= 0 && u + v <= 1 && s >= 0 && s <= 1) { w0 = 1 - u - v; w1 = u; w2 = v; d2 = 0; return; }
                }
            }
            // Segment end points against the triangle.
            for (int e = 0; e < 2; ++e)
            {
                float qx = e == 0 ? ax : bx, qy = e == 0 ? ay : by, qz = e == 0 ? az : bz, u, v;
                ClosestBary(px, py, pz, e1x, e1y, e1z, e2x, e2y, e2z, qx, qy, qz, out u, out v);
                float cx = px + u * e1x + v * e2x - qx, cy = py + u * e1y + v * e2y - qy, cz = pz + u * e1z + v * e2z - qz;
                float dd = cx * cx + cy * cy + cz * cz;
                if (dd < best) { best = dd; w0 = 1 - u - v; w1 = u; w2 = v; }
            }
            // Segment against the three edges.
            for (int e = 0; e < 3; ++e)
            {
                // edge from corner (bu0, bv0) to (bu1, bv1) in (u, v)
                float bu0 = e == 0 ? 0 : e == 1 ? 1 : 0, bv0 = e == 0 ? 0 : e == 1 ? 0 : 1;
                float bu1 = e == 0 ? 1 : e == 1 ? 0 : 0, bv1 = e == 0 ? 0 : e == 1 ? 1 : 0;
                float c0x = px + bu0 * e1x + bv0 * e2x, c0y = py + bu0 * e1y + bv0 * e2y, c0z = pz + bu0 * e1z + bv0 * e2z;
                float c1x = px + bu1 * e1x + bv1 * e2x, c1y = py + bu1 * e1y + bv1 * e2y, c1z = pz + bu1 * e1z + bv1 * e2z;
                float s, tt;
                SegmentSegment(ax, ay, az, bx, by, bz, c0x, c0y, c0z, c1x, c1y, c1z, out s, out tt);
                float dx = ax + s * (bx - ax) - (c0x + tt * (c1x - c0x)), dy = ay + s * (by - ay) - (c0y + tt * (c1y - c0y)), dz = az + s * (bz - az) - (c0z + tt * (c1z - c0z));
                float dd = dx * dx + dy * dy + dz * dz;
                if (dd < best) { best = dd; float u = bu0 + tt * (bu1 - bu0), v = bv0 + tt * (bv1 - bv0); w0 = 1 - u - v; w1 = u; w2 = v; }
            }
            d2 = best;
        }

        // Closest point of triangle p + u*e1 + v*e2 to q (Ericson, region tests).
        static void ClosestBary(float px, float py, float pz, float e1x, float e1y, float e1z, float e2x, float e2y, float e2z,
            float qx, float qy, float qz, out float u, out float v)
        {
            float apx = qx - px, apy = qy - py, apz = qz - pz;
            float d1 = e1x * apx + e1y * apy + e1z * apz, d2 = e2x * apx + e2y * apy + e2z * apz;
            if (d1 <= 0 && d2 <= 0) { u = 0; v = 0; return; }
            float bpx = apx - e1x, bpy = apy - e1y, bpz = apz - e1z;
            float d3 = e1x * bpx + e1y * bpy + e1z * bpz, d4 = e2x * bpx + e2y * bpy + e2z * bpz;
            if (d3 >= 0 && d4 <= d3) { u = 1; v = 0; return; }
            float vc = d1 * d4 - d3 * d2;
            if (vc <= 0 && d1 >= 0 && d3 <= 0) { u = d1 / (d1 - d3); v = 0; return; }
            float cpx = apx - e2x, cpy = apy - e2y, cpz = apz - e2z;
            float d5 = e1x * cpx + e1y * cpy + e1z * cpz, d6 = e2x * cpx + e2y * cpy + e2z * cpz;
            if (d6 >= 0 && d5 <= d6) { u = 0; v = 1; return; }
            float vb = d5 * d2 - d1 * d6;
            if (vb <= 0 && d2 >= 0 && d6 <= 0) { u = 0; v = d2 / (d2 - d6); return; }
            float va = d3 * d6 - d5 * d4;
            if (va <= 0 && (d4 - d3) >= 0 && (d5 - d6) >= 0) { float w = (d4 - d3) / ((d4 - d3) + (d5 - d6)); u = 1 - w; v = w; return; }
            float den = 1f / (va + vb + vc); u = vb * den; v = vc * den;
        }

        // Parameters s, t of the closest points of segments p1-q1 and p2-q2 (Ericson).
        static void SegmentSegment(float p1x, float p1y, float p1z, float q1x, float q1y, float q1z,
            float p2x, float p2y, float p2z, float q2x, float q2y, float q2z, out float s, out float t)
        {
            float d1x = q1x - p1x, d1y = q1y - p1y, d1z = q1z - p1z, d2x = q2x - p2x, d2y = q2y - p2y, d2z = q2z - p2z;
            float rx = p1x - p2x, ry = p1y - p2y, rz = p1z - p2z;
            float a = d1x * d1x + d1y * d1y + d1z * d1z, e = d2x * d2x + d2y * d2y + d2z * d2z, f = d2x * rx + d2y * ry + d2z * rz;
            if (a <= 1e-12f && e <= 1e-12f) { s = t = 0; return; }
            if (a <= 1e-12f) { s = 0; t = Clamp01(f / e); return; }
            float c = d1x * rx + d1y * ry + d1z * rz;
            if (e <= 1e-12f) { t = 0; s = Clamp01(-c / a); return; }
            float b = d1x * d2x + d1y * d2y + d1z * d2z, den = a * e - b * b;
            s = den > 1e-14f ? Clamp01((b * f - c * e) / den) : 0f;
            t = (b * s + f) / e;
            if (t < 0) { t = 0; s = Clamp01(-c / a); }
            else if (t > 1) { t = 1; s = Clamp01((b - c) / a); }
        }
        static float Clamp01(float v) { return v < 0 ? 0 : v > 1 ? 1 : v; }

        // Capsules (other bodies) press with the same friction as props: against their own surface motion,
        // so skin a moving end presses rides with it instead of sliding off round it (0.3.6 rev 8b).
        internal static bool CapsuleFriction = true;
        // Hands never end up inside the tissue: tissue a finger gets past goes to its inner side
        // (OneSidedPush), never outward over it.
        internal static bool CapsuleOneSided = true;
        internal static float UnwrapStep = .0005f; // largest move per contact pass beyond the plain radial push (carrying tissue round a finger)
        // A palm is a flat plate thicker than a finger, and skin must not end up behind it either.
        internal static float OneSidedMaxFlat = .02f;
        static bool ActsOneSided(C2FastColliders c, int k) { float most = c.CapsuleMost(k); return most <= OneSidedMaxRadius || most <= OneSidedMaxFlat && c.Wide[k * 5 + 3] != 0f; }
        internal static float OneSidedMaxRadius = .012f; // only hand-sized capsules (fingers, thumb); larger ones press as before

        // One-sided push of a point inside capsule a-b (radius r) for tissue with outward direction
        // n (unit): the direction from the capsule axis to the point, with any outward part
        // reflected inward, then out to the capsule surface. With no outward part this is the plain
        // radial push; a point over the finger goes to the inner side. Continuous in the point and
        // never longer than 2r, so contacts stay still instead of flipping between two answers.
        internal static void OneSidedPush(float ax, float ay, float az, float bx, float by, float bz, float r,
            float px, float py, float pz, float nx, float ny, float nz, out float dx, out float dy, out float dz)
        {
            float abx = bx - ax, aby = by - ay, abz = bz - az, ab2 = abx * abx + aby * aby + abz * abz;
            float u = ab2 > 1e-12f ? ((px - ax) * abx + (py - ay) * aby + (pz - az) * abz) / ab2 : 0f; u = u < 0 ? 0 : u > 1 ? 1 : u;
            float cx = ax + abx * u, cy = ay + aby * u, cz = az + abz * u;
            float mx = px - cx, my = py - cy, mz = pz - cz, ml = (float)Math.Sqrt(mx * mx + my * my + mz * mz);
            if (ml < 1e-7f) { mx = -nx; my = -ny; mz = -nz; }
            else
            {
                mx /= ml; my /= ml; mz /= ml;
                float s = mx * nx + my * ny + mz * nz;
                if (s > 0f)
                {
                    mx -= 2f * s * nx; my -= 2f * s * ny; mz -= 2f * s * nz;
                    float l = (float)Math.Sqrt(mx * mx + my * my + mz * mz);
                    if (l < 1e-6f) { mx = -nx; my = -ny; mz = -nz; } else { mx /= l; my /= l; mz /= l; }
                }
            }
            dx = cx + mx * r - px; dy = cy + my * r - py; dz = cz + mz * r - pz;
        }

        // Tissue a hand, body or prop drags farther than this out of the breast's own (animated) shape slips
        // off it and stays free until it is back. Pressing, squeezing, pinching, lifting and twisting
        // all hold skin inside or near that shape; only tissue hooked by something that left goes farther
        // (one hooked node was enough to pull the whole breast after a hand, from any distance).
        // With weight on, the shape is where the breast hangs by itself (LearnHang).
        internal static float SlipReach = .06f, SlipBack = .01f;
        void MarkLetGo(Region g, float reach, bool props)
        {
            int o = g.Offset, n = g.N; float far2 = reach * reach, back2 = SlipBack * SlipBack; float[] h = g.Hang;
            for (int i = 0; i < n; ++i)
            {
                if (!props && g.PrimStart[i + 1] == g.PrimStart[i] || !(reach > 0f)) { g.LetGo[i] = false; continue; }
                int a = (o + i) * 3, l = i * 3; float px = x[a], py = x[a + 1], pz = x[a + 2];
                float stop = g.LetGo[i] ? back2 : far2;
                // Its own place first: nearly every node is near it.
                float dx = px - tCur[a] - h[l], dy = py - tCur[a + 1] - h[l + 1], dz = pz - tCur[a + 2] - h[l + 2];
                bool near = dx * dx + dy * dy + dz * dz <= stop;
                for (int q = o * 3, w = 0, e = n * 3; w < e && !near; q += 3, w += 3)
                { dx = px - tCur[q] - h[w]; dy = py - tCur[q + 1] - h[w + 1]; dz = pz - tCur[q + 2] - h[w + 2]; near = dx * dx + dy * dy + dz * dz <= stop; }
                g.LetGo[i] = !near;
            }
        }
        // Learned slowly (swinging averages out) and only while nothing touches the breast, so
        // something that drags it never becomes part of its own shape.
        internal static float HangTime = 1f; // seconds
        void LearnHang(Region g, bool deformationOnly, float dt)
        {
            float[] h = g.Hang; int o = g.Offset * 3;
            if (deformationOnly) { Array.Clear(h, 0, h.Length); return; }
            if (g.PeerNodes > 0) return;
            for (int i = 0; i < g.N; ++i) if (g.Pressed[i] || g.Sucked[i]) return;
            float share = 1f - (float)Math.Exp(-dt / Math.Max(.05f, HangTime));
            for (int l = 0; l < h.Length; ++l) h[l] += share * (x[o + l] - tPrev[o + l] - h[l]);
        }

        internal static float CapsuleSweepMax = .12f; // farther than this in one frame: a placement, not a sweep

        void MatchCapsules(C2FastColliders c)
        {
            int nc = c.CapsuleCount; float[] q = c.Capsules;
            if (capStart.Length < nc * 7) capStart = new float[Math.Max(nc, 8) * 7]; if (capStartWide.Length < nc * 5) capStartWide = new float[Math.Max(nc, 8) * 5];
            float far = CapsuleSweepMax * CapsuleSweepMax;
            for (int k = 0; k < nc; ++k)
            {
                int b = k * 7, best = -1; float bd = far, r = q[b + 6];
                for (int j = 0; j < capPrevCount; ++j)
                {
                    int e = j * 7; if (capPrev[e + 6] != r || capPrevEnds[j] != c.CapsuleEnds[k] || Math.Abs(capPrevWide[j * 5 + 3] - c.Wide[k * 5 + 3]) > 1e-4f || Math.Abs(capPrevWide[j * 5 + 4] - c.Wide[k * 5 + 4]) > 1e-4f) continue;
                    float ax = q[b] - capPrev[e], ay = q[b + 1] - capPrev[e + 1], az = q[b + 2] - capPrev[e + 2];
                    float bx = q[b + 3] - capPrev[e + 3], by = q[b + 4] - capPrev[e + 4], bz = q[b + 5] - capPrev[e + 5];
                    float d = Math.Max(ax * ax + ay * ay + az * az, bx * bx + by * by + bz * bz);
                    if (d < bd) { bd = d; best = j; }
                }
                Array.Copy(best >= 0 ? capPrev : q, best >= 0 ? best * 7 : b, capStart, b, 7);
                Array.Copy(best >= 0 ? capPrevWide : c.Wide, best >= 0 ? best * 5 : k * 5, capStartWide, k * 5, 5);
            }
        }

        internal static int MaxCandidates = 12; // nearest triangles kept per skin node (0 = all)

        // Once per frame and region: for every surface node near the meshes, keep only the
        // triangles that could become its closest surface during this frame.
        void PrepareMeshCandidates(Region g, C2FastColliders c)
        {
            int count = 0; int[] items = g.CandItems; int o = g.Offset;
            bool any = c.Nx > 0 && c.TriangleCount > 0;
            float bx0 = 0, by0 = 0, bz0 = 0, bx1 = 0, by1 = 0, bz1 = 0;
            if (any) { bx0 = c.MinX; by0 = c.MinY; bz0 = c.MinZ; bx1 = c.MinX + c.Nx * c.Cell; by1 = c.MinY + c.Ny * c.Cell; bz1 = c.MinZ + c.Nz * c.Cell; }
            float[] dist = candidateDistance;
            for (int si = 0; si < g.Surface.Length; ++si)
            {
                g.CandStart[si] = count;
                if (!any || g.IsPin[g.Surface[si]]) continue;
                int a = (o + g.Surface[si]) * 3;
                // Use the animated target: the node stays within MaxDeviation of it.
                float px = tCur[a], py = tCur[a + 1], pz = tCur[a + 2];
                float sx0 = x[a], sy0 = x[a + 1], sz0 = x[a + 2];
                float r = CandidateRadius;
                if (px + r < bx0 || px - r > bx1 || py + r < by0 || py - r > by1 || pz + r < bz0 || pz - r > bz1) continue;
                int start = count;
                float dmin = float.MaxValue;
                int i0 = Math.Max(0, (int)Math.Floor((Math.Min(px, sx0) - r - c.MinX) / c.Cell)), i1 = Math.Min(c.Nx - 1, (int)Math.Floor((Math.Max(px, sx0) + r - c.MinX) / c.Cell));
                int j0 = Math.Max(0, (int)Math.Floor((Math.Min(py, sy0) - r - c.MinY) / c.Cell)), j1 = Math.Min(c.Ny - 1, (int)Math.Floor((Math.Max(py, sy0) + r - c.MinY) / c.Cell));
                int k0 = Math.Max(0, (int)Math.Floor((Math.Min(pz, sz0) - r - c.MinZ) / c.Cell)), k1 = Math.Min(c.Nz - 1, (int)Math.Floor((Math.Max(pz, sz0) + r - c.MinZ) / c.Cell));
                if (i0 > i1 || j0 > j1 || k0 > k1) continue;
                if (stamp == null || stamp.Length < c.TriangleCount) { stamp = new int[Math.Max(c.TriangleCount, 1024)]; stampValue = 0; }
                if (++stampValue == int.MaxValue) { Array.Clear(stamp, 0, stamp.Length); stampValue = 1; }
                for (int k = k0; k <= k1; ++k) for (int j = j0; j <= j1; ++j) for (int i = i0; i <= i1; ++i)
                {
                    int cell = (k * c.Ny + j) * c.Nx + i;
                    for (int it = c.CellStart[cell], end = c.CellStart[cell + 1]; it < end; ++it)
                    {
                        int t = c.CellItems[it];
                        if (stamp[t] == stampValue) continue; stamp[t] = stampValue;
                        float qx, qy, qz; ClosestPoint(c, t, sx0, sy0, sz0, out qx, out qy, out qz);
                        float dx = sx0 - qx, dy = sy0 - qy, dz = sz0 - qz, d = (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
                        if (d > CandidateRadius) continue;
                        if (count >= items.Length) { Array.Resize(ref g.CandItems, items.Length * 2); items = g.CandItems; }
                        if (dist == null || dist.Length < items.Length) candidateDistance = dist = new float[items.Length];
                        items[count] = t; dist[count] = d; ++count;
                        if (d < dmin) dmin = d;
                    }
                }
                // Prune to the triangles near the closest one, then keep only the nearest few: a
                // finely tessellated body would otherwise give each node dozens of triangles to
                // re-test in every contact pass of every substep.
                int keep = start;
                for (int q = start; q < count; ++q) if (dist[q] <= dmin + CandidateSlack) { items[keep] = items[q]; dist[keep] = dist[q]; ++keep; }
                count = keep;
                int cap = MaxCandidates;
                if (cap > 0 && count - start > cap)
                {
                    for (int q = 0; q < cap; ++q)
                    {
                        int m = start + q;
                        for (int w = m + 1; w < count; ++w) if (dist[w] < dist[m]) m = w;
                        int ti = items[start + q]; items[start + q] = items[m]; items[m] = ti;
                        float td = dist[start + q]; dist[start + q] = dist[m]; dist[m] = td;
                    }
                    count = start + cap;
                }
            }
            g.CandStart[g.Surface.Length] = count;
        }
        [ThreadStatic] static float[] candidateDistance;

        static bool ClosestCandidate(C2FastColliders c, Region g, int si, float px, float py, float pz,
            out float qx, out float qy, out float qz, out float nx, out float ny, out float nz, out int tri)
        {
            qx = qy = qz = nx = ny = nz = 0; tri = -1; float best = float.MaxValue, bestAlign = 0; bool found = false;
            for (int it = g.CandStart[si], end = g.CandStart[si + 1]; it < end; ++it)
            {
                int t = g.CandItems[it];
                float cx, cy, cz; ClosestPoint(c, t, px, py, pz, out cx, out cy, out cz);
                float dx = px - cx, dy = py - cy, dz = pz - cz, d2 = dx * dx + dy * dy + dz * dz;
                float tnx = c.Normals[t * 3], tny = c.Normals[t * 3 + 1], tnz = c.Normals[t * 3 + 2];
                // Ties happen at shared edges/vertices: prefer the face the point lies most squarely over.
                float align = Math.Abs(dx * tnx + dy * tny + dz * tnz);
                if (d2 < best - 1e-10f || (d2 < best + 1e-10f && align > bestAlign))
                {
                    best = d2; bestAlign = align; found = true; qx = cx; qy = cy; qz = cz; nx = tnx; ny = tny; nz = tnz; tri = t;
                }
            }
            return found;
        }

        [ThreadStatic] static int[] stamp;
        [ThreadStatic] static int stampValue;

        // Ericson, Real-Time Collision Detection 5.1.5.
        static void ClosestPoint(C2FastColliders c, int t, float px, float py, float pz, out float rx, out float ry, out float rz)
        {
            float[] v = c.Vertices; int a = c.Triangles[t * 3] * 3, b = c.Triangles[t * 3 + 1] * 3, d = c.Triangles[t * 3 + 2] * 3;
            float ax = v[a], ay = v[a + 1], az = v[a + 2];
            float abx = v[b] - ax, aby = v[b + 1] - ay, abz = v[b + 2] - az;
            float acx = v[d] - ax, acy = v[d + 1] - ay, acz = v[d + 2] - az;
            float apx = px - ax, apy = py - ay, apz = pz - az;
            float d1 = abx * apx + aby * apy + abz * apz, d2 = acx * apx + acy * apy + acz * apz;
            if (d1 <= 0 && d2 <= 0) { rx = ax; ry = ay; rz = az; return; }
            float bpx = px - v[b], bpy = py - v[b + 1], bpz = pz - v[b + 2];
            float d3 = abx * bpx + aby * bpy + abz * bpz, d4 = acx * bpx + acy * bpy + acz * bpz;
            if (d3 >= 0 && d4 <= d3) { rx = v[b]; ry = v[b + 1]; rz = v[b + 2]; return; }
            float vc = d1 * d4 - d3 * d2;
            if (vc <= 0 && d1 >= 0 && d3 <= 0) { float w = d1 / (d1 - d3); rx = ax + w * abx; ry = ay + w * aby; rz = az + w * abz; return; }
            float cpx = px - v[d], cpy = py - v[d + 1], cpz = pz - v[d + 2];
            float d5 = abx * cpx + aby * cpy + abz * cpz, d6 = acx * cpx + acy * cpy + acz * cpz;
            if (d6 >= 0 && d5 <= d6) { rx = v[d]; ry = v[d + 1]; rz = v[d + 2]; return; }
            float vb = d5 * d2 - d1 * d6;
            if (vb <= 0 && d2 >= 0 && d6 <= 0) { float w = d2 / (d2 - d6); rx = ax + w * acx; ry = ay + w * acy; rz = az + w * acz; return; }
            float va = d3 * d6 - d5 * d4;
            if (va <= 0 && (d4 - d3) >= 0 && (d5 - d6) >= 0)
            {
                float w = (d4 - d3) / ((d4 - d3) + (d5 - d6));
                rx = v[b] + w * (v[d] - v[b]); ry = v[b + 1] + w * (v[d + 1] - v[b + 1]); rz = v[b + 2] + w * (v[d + 2] - v[b + 2]); return;
            }
            float denom = 1f / (va + vb + vc), vv = vb * denom, ww = vc * denom;
            rx = ax + abx * vv + acx * ww; ry = ay + aby * vv + acy * ww; rz = az + abz * vv + acz * ww;
        }

        static float Dist(float[] p, int i, int j)
        {
            int a = i * 3, b = j * 3;
            float dx = p[a] - p[b], dy = p[a + 1] - p[b + 1], dz = p[a + 2] - p[b + 2];
            return (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }
        static float Volume(float[] p, int o, int i0, int i1, int i2, int i3)
        {
            int a = (o + i0) * 3, b = (o + i1) * 3, c = (o + i2) * 3, d = (o + i3) * 3;
            float e1x = p[b] - p[a], e1y = p[b + 1] - p[a + 1], e1z = p[b + 2] - p[a + 2];
            float e2x = p[c] - p[a], e2y = p[c + 1] - p[a + 1], e2z = p[c + 2] - p[a + 2];
            float e3x = p[d] - p[a], e3y = p[d + 1] - p[a + 1], e3z = p[d + 2] - p[a + 2];
            return (e1x * (e2y * e3z - e2z * e3y) + e1y * (e2z * e3x - e2x * e3z) + e1z * (e2x * e3y - e2y * e3x)) / 6f;
        }
    }
}
