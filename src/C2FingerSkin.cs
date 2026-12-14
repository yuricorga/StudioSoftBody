using System;
using System.Collections.Generic;

namespace StudioSoftBody
{
    // Detailed fingers, fine contact: how the drawn breast skin meets real fingers. The tissue's
    // points are about as far apart as a finger is wide, so under a hand its result is one flat
    // pit the fingers lie on. Here the flesh comes up between and around them: every drawn row
    // near a finger rises along the breast's outward direction by a share of how deep it is
    // pressed, until it meets the finger's own shape, or goes in until it is clear of it.
    // The height is found directly (no passes pushing rows around), from the tissue and the
    // fingers alone: a still hand gives the same skin every frame, and a row cannot end on the
    // wrong side of a finger. At most about the middle of a finger (FillMax): there a row beside
    // the finger and a row under its edge agree, so heights change smoothly as the hand slides.
    // Grip is the tissue's (C2FastSoftSolver). No Unity types (tests/HandReplayHarness.cs).
    internal sealed class C2FingerSkin
    {
        internal static float Fill = .35f, FillMax = .008f;             // share of the pressed depth the skin rises; at most (metres)
        internal static float FillNear = .009f, FillFar = .024f;        // all of it this near the contact along the skin, none from here on
        internal static float SeedReach = .004f;    // tissue this close to a finger counts as held by it
        internal static float ZoneReach = .03f;     // rows this close to a finger's box are looked at
        // On a coarse mesh (the body's own: about 1 cm between rows, as wide as a finger) often no
        // row lands between two fingers. The underside of a finger sunk in flesh cannot be seen:
        // rows under one may come up into it by up to SinkMax, so the skin meets its sides higher
        // and the pit closes. None at SinkFrom between rows, all of it at SinkFull.
        internal static float SinkMax = .004f, SinkFrom = .0065f, SinkFull = .0085f;
        internal static int SmoothPasses = 3; internal static float Smooth = .35f, SmoothLength = .004f; // heights even out, less where rows are farther apart than this
        // Between two rows the skin is straight: rows risen on both sides of a finger would close over
        // it. The middle of an edge longer than EdgeFrom goes at most EdgeSink
        // into one; its rows give way for that, down to EdgeDrop under the tissue.
        internal static float EdgeSink = .003f, EdgeFrom = .004f, EdgeDrop = .004f; const float EdgeSpan = .012f;
        // Last, the whole pressed shape is evened out (what moved the skin off its animated place, so
        // the breast's own shape stays), in rounds: where that lifted skin more than EvenSlack over
        // what the fingers allow, it is let down again, as softly, so grooves stay but turn round. Rows end up a little inside the fingers, where they cannot be
        // seen: the edge one sees is the finger's own outline on smooth skin, not the mesh's teeth.
        internal static int EvenPasses = 1, EvenRounds = 6; internal static float Even = .5f, EvenSlack = 0f, EvenNear = .02f, EvenFar = .034f;
        internal static float Ease = .5f;           // share of the way to the new height taken per frame,
        internal static float RiseStep = .0015f, SinkStep = .004f; // at most this much up, and in (out of a finger's way)
        internal static float DepthMax = .012f;     // at most this far in: a row deeper inside a finger is the tissue's to bring out

        // The finger segments this frame (world poses: row-major rotation, translation).
        internal sealed class Shapes
        {
            internal C2FastSdf[] Sdf = new C2FastSdf[32];
            internal float[] Pose = new float[12 * 32], Box = new float[6 * 32];
            internal int Count;
            internal void Clear() { Count = 0; }
            internal void Add(C2FastSdf sdf, float[] pose, int at)
            {
                if (Count == Sdf.Length) { Array.Resize(ref Sdf, Count * 2); Array.Resize(ref Pose, Count * 24); Array.Resize(ref Box, Count * 12); }
                int p = Count * 12; Array.Copy(pose, at, Pose, p, 12);
                float x0 = float.MaxValue, y0 = float.MaxValue, z0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue, z1 = float.MinValue;
                for (int c = 0; c < 8; ++c)
                {
                    float lx = (c & 1) == 0 ? sdf.MinX : sdf.MaxX, ly = (c & 2) == 0 ? sdf.MinY : sdf.MaxY, lz = (c & 4) == 0 ? sdf.MinZ : sdf.MaxZ;
                    float wx = Pose[p] * lx + Pose[p + 1] * ly + Pose[p + 2] * lz + Pose[p + 9], wy = Pose[p + 3] * lx + Pose[p + 4] * ly + Pose[p + 5] * lz + Pose[p + 10], wz = Pose[p + 6] * lx + Pose[p + 7] * ly + Pose[p + 8] * lz + Pose[p + 11];
                    x0 = Math.Min(x0, wx); y0 = Math.Min(y0, wy); z0 = Math.Min(z0, wz); x1 = Math.Max(x1, wx); y1 = Math.Max(y1, wy); z1 = Math.Max(z1, wz);
                }
                int b = Count * 6; Box[b] = x0; Box[b + 1] = y0; Box[b + 2] = z0; Box[b + 3] = x1; Box[b + 4] = y1; Box[b + 5] = z1;
                Sdf[Count++] = sdf;
            }
        }

        // Outward direction of the breast at a render row (unit), false if unknown.
        internal delegate bool Outward(int row, out float nx, out float ny, out float nz);

        readonly int[] rows; readonly int[][] groupRows; readonly int[] groupOfRow;
        readonly int[] adjStart, adj;               // neighbour groups (CSR)
        readonly int[] triStart, triItems, tris;    // group -> its triangles (CSR); triangles as group triples
        readonly int n;
        // Per frame (group-indexed): tissue's position, outward normal, distance from the contact
        // along the skin, height (signed), the most it may be, smoothing share.
        readonly float[] b, nrm, scratch, dist, height, most, share;
        readonly bool[] zone, pinned; readonly int[] zoneList, queue; int zoneCount;
        int[] cand = new int[1024]; int candCount; readonly int[] candStart, candEnd; // segments a row can meet
        readonly float[] kept, move; // offset from the tissue shown last frame; this frame's (xyz)

        // Loops over rows that do not depend on each other are spread over the pool (null: all here).
        internal C2WorkerPool Pool; const int Least = 96;
        Shapes shapes; float skinMargin; float[] nativeRows, means; Outward outwardOf; int contacts;
        readonly C2WorkerPool.Body seedBody, faceBody, turnBody, heightBody, coverBody; float[] seeds, overs;
        void Each(C2WorkerPool.Body body) { if (Pool != null) Pool.For(zoneCount, Least, body); else body(0, zoneCount, 0); }
        internal int LastZone, LastContacts; internal float LastBulge, LastDepth;

        internal C2FingerSkin(int rowCount, int[] triangles, bool[] simulated, float[] bind)
        {
            groupOfRow = new int[rowCount]; for (int i = 0; i < rowCount; ++i) groupOfRow[i] = -1;
            var key = new Dictionary<long, int>(); var groups = new List<List<int>>();
            for (int r = 0; r < rowCount; ++r)
            {
                if (!simulated[r]) continue;
                long k = Quant(bind[r * 3]) * 73856093L ^ Quant(bind[r * 3 + 1]) * 19349663L ^ Quant(bind[r * 3 + 2]) * 83492791L;
                int g;
                if (!key.TryGetValue(k, out g)) g = -1;
                else
                {
                    int first = groups[g][0];
                    float dx = bind[first * 3] - bind[r * 3], dy = bind[first * 3 + 1] - bind[r * 3 + 1], dz = bind[first * 3 + 2] - bind[r * 3 + 2];
                    if (dx * dx + dy * dy + dz * dz > 1e-12f) g = -1;
                }
                if (g < 0) { g = groups.Count; groups.Add(new List<int>()); if (!key.ContainsKey(k)) key[k] = g; }
                groups[g].Add(r); groupOfRow[r] = g;
            }
            n = groups.Count; rows = new int[n]; groupRows = new int[n][];
            for (int g = 0; g < n; ++g) { groupRows[g] = groups[g].ToArray(); rows[g] = groupRows[g][0]; }
            var edges = new HashSet<long>(); var tl = new List<int>();
            for (int t = 0; t + 2 < triangles.Length; t += 3)
            {
                int a = Group(triangles[t]), bb = Group(triangles[t + 1]), c = Group(triangles[t + 2]);
                if (a < 0 || bb < 0 || c < 0 || a == bb || bb == c || a == c) continue;
                tl.Add(a); tl.Add(bb); tl.Add(c);
                Edge(edges, a, bb); Edge(edges, bb, c); Edge(edges, c, a);
            }
            tris = tl.ToArray();
            int[] edgeA = new int[edges.Count], edgeB = new int[edges.Count]; int e = 0;
            int[] degree = new int[n];
            foreach (long k in edges) { edgeA[e] = (int)(k >> 32); edgeB[e] = (int)(k & 0xffffffff); degree[edgeA[e]]++; degree[edgeB[e]]++; ++e; }
            adjStart = new int[n + 1]; for (int g = 0; g < n; ++g) adjStart[g + 1] = adjStart[g] + degree[g];
            adj = new int[adjStart[n]]; int[] fill = new int[n];
            for (int i = 0; i < edgeA.Length; ++i) { int a = edgeA[i], c = edgeB[i]; adj[adjStart[a] + fill[a]++] = c; adj[adjStart[c] + fill[c]++] = a; }
            int[] td = new int[n]; for (int t = 0; t < tris.Length; ++t) td[tris[t]]++;
            triStart = new int[n + 1]; for (int g = 0; g < n; ++g) triStart[g + 1] = triStart[g] + td[g];
            triItems = new int[triStart[n]]; Array.Clear(fill, 0, n);
            for (int t = 0; t < tris.Length; ++t) { int g = tris[t]; triItems[triStart[g] + fill[g]++] = t / 3; }
            b = new float[n * 3]; nrm = new float[n * 3]; scratch = new float[n * 3]; dist = new float[n]; height = new float[n]; most = new float[n]; share = new float[n];
            zone = new bool[n]; pinned = new bool[n]; zoneList = new int[n]; queue = new int[n]; candStart = new int[n]; candEnd = new int[n]; kept = new float[n * 3]; move = new float[n * 3];
            means = new float[n]; seeds = new float[n]; overs = new float[adj.Length];
            zonePart = new int[n]; scanBody = ScanRows; evenBody = EvenRows; putBody = PutRows; overBody = OverRows; downBody = DownRows; seedBody = SeedRows; faceBody = FaceRows; turnBody = TurnRows; heightBody = HeightRows; coverBody = CoverRows;
        }
        static long Quant(float v) { return (long)Math.Round(v * 1e5); }
        int Group(int row) { return row >= 0 && row < groupOfRow.Length ? groupOfRow[row] : -1; }
        static void Edge(HashSet<long> s, int a, int c) { if (a > c) { int t = a; a = c; c = t; } s.Add(((long)a << 32) | (uint)c); }

        internal int GroupCount { get { return n; } }
        internal void Reset() { Array.Clear(kept, 0, n * 3); }

        // output: render rows (world), the tissue's result in, the fitted skin out. native: the same
        // rows where the animation puts them, unpressed. margin: skin contact margin.
        internal int Apply(float[] output, float[] native, Shapes s, Outward outward, float margin)
        {
            LastZone = LastContacts = 0; LastBulge = LastDepth = 0; zoneCount = 0;
            if (s == null || native == null || native.Length != output.Length) { Reset(); return 0; }
            float reach = ZoneReach + margin, slack = FillMax + margin + .5f * EdgeSpan; candCount = 0;
            float bx0 = float.MaxValue, by0 = float.MaxValue, bz0 = float.MaxValue, bx1 = float.MinValue, by1 = float.MinValue, bz1 = float.MinValue; float[] B = s.Box;
            for (int k = 0; k < s.Count * 6; k += 6)
            { bx0 = Math.Min(bx0, B[k]); by0 = Math.Min(by0, B[k + 1]); bz0 = Math.Min(bz0, B[k + 2]); bx1 = Math.Max(bx1, B[k + 3]); by1 = Math.Max(by1, B[k + 4]); bz1 = Math.Max(bz1, B[k + 5]); }
            bx0 -= reach; by0 -= reach; bz0 -= reach; bx1 += reach; by1 += reach; bz1 += reach;
            if (blocks.Length < (s.Count / Block + 1) * 6) blocks = new float[(s.Count / Block + 1) * 6]; float[] W = blocks;
            for (int f = 0, q = 0; f < s.Count; f += Block, q += 6)
            {
                W[q] = W[q + 1] = W[q + 2] = float.MaxValue; W[q + 3] = W[q + 4] = W[q + 5] = float.MinValue;
                for (int k = f; k < Math.Min(s.Count, f + Block); ++k)
                    for (int c = 0; c < 3; ++c) { W[q + c] = Math.Min(W[q + c], B[k * 6 + c] - reach * 1.001f); W[q + 3 + c] = Math.Max(W[q + 3 + c], B[k * 6 + 3 + c] + reach * 1.001f); }
            }
            x0All = bx0; y0All = by0; z0All = bz0; x1All = bx1; y1All = by1; z1All = bz1; scanReach = reach; scanSlack = slack; outputRows = output; shapes = s;
            for (int c = 0; c < zoneOf.Length; ++c) zoneOf[c] = candOf[c] = 0;
            if (Pool != null) Pool.For(n, 512, scanBody); else scanBody(0, n, 0);
            // Each part's rows and candidates one after the other, as one scan would leave them.
            for (int c = 0; c < zoneOf.Length; ++c)
            {
                int rowsHere = zoneOf[c], items = candOf[c], at = fromOf[c]; if (rowsHere == 0) continue;
                if (cand.Length < candCount + items) Array.Resize(ref cand, (candCount + items) * 2);
                Array.Copy(candPart[c], 0, cand, candCount, items);
                for (int q = 0; q < rowsHere; ++q) { int g = zonePart[at + q]; zoneList[zoneCount++] = g; candStart[g] += candCount; candEnd[g] += candCount; }
                candCount += items;
            }
            if (zoneCount == 0) return 0;
            // Tissue at a finger, and how far along the skin every other row is from it.
            shapes = s; skinMargin = margin; nativeRows = native; outwardOf = outward;
            Distances(s, margin);
            int left = 0;
            for (int q = 0; q < zoneCount; ++q)
            { int g = zoneList[q]; if (dist[g] < EvenFar || Held(g)) zoneList[left++] = g; else { zone[g] = false; Drop(g); } }
            zoneCount = left; if (left == 0) return 0;
            Normals(); float span = 0; contacts = 0;
            Each(heightBody); LastContacts = contacts;
            for (int q = 0; q < zoneCount; ++q) span += means[zoneList[q]];
            Uncover();
            for (int q = 0; q < zoneCount; ++q) height[zoneList[q]] = most[zoneList[q]];
            for (int pass = 0; pass < SmoothPasses; ++pass)
            {
                for (int q = 0; q < zoneCount; ++q)
                {
                    int g = zoneList[q], s0 = adjStart[g], s1 = adjStart[g + 1]; float m = 0; if (s1 == s0) { scratch[g] = height[g]; continue; }
                    for (int e = s0; e < s1; ++e) if (zone[adj[e]]) m += height[adj[e]];
                    scratch[g] = Math.Min(most[g], height[g] + share[g] * (m / (s1 - s0) - height[g]));
                }
                for (int q = 0; q < zoneCount; ++q) height[zoneList[q]] = scratch[zoneList[q]];
            }
            EvenOut(native, span / zoneCount < .0045f ? EvenPasses * 2 : EvenPasses); // a finer mesh needs more to even out as far
            for (int q = 0; q < zoneCount; ++q)
            {
                int g = zoneList[q], i = g * 3; float dx = Ease * (move[i] - kept[i]), dy = Ease * (move[i + 1] - kept[i + 1]), dz = Ease * (move[i + 2] - kept[i + 2]);
                float l = (float)Math.Sqrt(dx * dx + dy * dy + dz * dz), step = dx * nrm[i] + dy * nrm[i + 1] + dz * nrm[i + 2] > 0f ? RiseStep : SinkStep;
                if (l > step) { l = step / l; dx *= l; dy *= l; dz *= l; }
                dx = kept[i] += dx; dy = kept[i + 1] += dy; dz = kept[i + 2] += dz;
                float h = dx * nrm[i] + dy * nrm[i + 1] + dz * nrm[i + 2]; if (h > LastBulge) LastBulge = h; if (-h > LastDepth) LastDepth = -h;
                foreach (int r in groupRows[g]) { int o = r * 3; output[o] = b[i] + dx; output[o + 1] = b[i + 1] + dy; output[o + 2] = b[i + 2] + dz; }
            }
            return LastZone = zoneCount;
        }

        void OverRows(int from, int to, int chunk)
        {
            float[] native = nativeRows;
            for (int q = from; q < to; ++q)
            {
                int g = zoneList[q], i = g * 3, o = rows[g] * 3;
                float h = (move[i] + native[o] - b[i]) * nrm[i] + (move[i + 1] + native[o + 1] - b[i + 1]) * nrm[i + 1] + (move[i + 2] + native[o + 2] - b[i + 2]) * nrm[i + 2];
                height[g] = share[g] > 0f ? Math.Max(0f, h - most[g] - EvenSlack) : 0f;
            }
        }
        void DownRows(int from, int to, int chunk)
        {
            // Neighbours come along by half, so it makes no new teeth.
            for (int q = from; q < to; ++q)
            {
                int g = zoneList[q], i = g * 3; if (share[g] <= 0f) continue; float d = height[g], m = 0f;
                for (int e = adjStart[g]; e < adjStart[g + 1]; ++e) m += height[adj[e]];
                d = Math.Max(d, .5f * d + .5f * m / (adjStart[g + 1] - adjStart[g]));
                move[i] -= d * nrm[i]; move[i + 1] -= d * nrm[i + 1]; move[i + 2] -= d * nrm[i + 2];
            }
        }
        float x0All, y0All, z0All, x1All, y1All, z1All, scanReach, scanSlack; float[] outputRows; readonly C2WorkerPool.Body scanBody, evenBody, putBody, overBody, downBody;
        readonly int[] zonePart, zoneOf = new int[C2WorkerPool.Threads + 1], candOf = new int[C2WorkerPool.Threads + 1], fromOf = new int[C2WorkerPool.Threads + 1]; readonly int[][] candPart = new int[C2WorkerPool.Threads + 1][];
        void ScanRows(int from, int to, int chunk)
        {
            Shapes s = shapes; float[] B = s.Box, W = blocks, output = outputRows; float reach = scanReach, slack = scanSlack, bx0 = x0All, by0 = y0All, bz0 = z0All, bx1 = x1All, by1 = y1All, bz1 = z1All;
            int[] mine = candPart[chunk] ?? (candPart[chunk] = new int[1024]); int count = 0, found = 0;
            for (int g = from; g < to; ++g)
            {
                int o = rows[g] * 3; float px = output[o], py = output[o + 1], pz = output[o + 2];
                b[g * 3] = px; b[g * 3 + 1] = py; b[g * 3 + 2] = pz; bool z = false; candStart[g] = count;
                if (px >= bx0 && py >= by0 && pz >= bz0 && px <= bx1 && py <= by1 && pz <= bz1)
                    for (int block = 0, f = 0; f < s.Count; ++block, f += Block)
                    {
                        // A few segments at once first (a finger's three lie together), by plain comparisons:
                        // this runs for every row near the hands.
                        int q = block * 6; if (px < W[q] || px > W[q + 3] || py < W[q + 1] || py > W[q + 4] || pz < W[q + 2] || pz > W[q + 5]) continue;
                        for (int k = f, ke = f + Block < s.Count ? f + Block : s.Count; k < ke; ++k)
                        {
                            q = k * 6; float x0 = B[q] - px, x1 = px - B[q + 3], y0 = B[q + 1] - py, y1 = py - B[q + 4], z0 = B[q + 2] - pz, z1 = pz - B[q + 5];
                            if (x0 > reach || x1 > reach || y0 > reach || y1 > reach || z0 > reach || z1 > reach) continue;
                            z = true;
                            if (x0 > slack || x1 > slack || y0 > slack || y1 > slack || z0 > slack || z1 > slack) continue;
                            if (count == mine.Length) { Array.Resize(ref mine, count * 2); candPart[chunk] = mine; }
                            mine[count++] = k;
                        }
                    }
                // Rows a finger just left stay until they have glided back to the tissue.
                candEnd[g] = count; zone[g] = z |= Held(g);
                if (z) zonePart[from + found++] = g; else Drop(g);
            }
            zoneOf[chunk] = found; candOf[chunk] = count; fromOf[chunk] = from;
        }
        void HeightRows(int from, int to, int chunk)
        {
            Shapes s = shapes; float margin = skinMargin; float[] native = nativeRows; int touching = 0;
            for (int q = from; q < to; ++q)
            {
                int g = zoneList[q], i = g * 3, o = rows[g] * 3; bool edge = false; float mean = 0; int c = adjStart[g + 1] - adjStart[g];
                for (int e = adjStart[g]; e < adjStart[g + 1]; ++e)
                { int h = adj[e] * 3; edge |= !zone[adj[e]]; float dx = b[h] - b[i], dy = b[h + 1] - b[i + 1], dz = b[h + 2] - b[i + 2]; mean += (float)Math.Sqrt(dx * dx + dy * dy + dz * dz); }
                pinned[g] = edge || c == 0; mean /= Math.Max(1, c); means[g] = mean;
                float f = SmoothLength / Math.Max(1e-4f, mean); share[g] = Smooth * Math.Min(1f, f * f);
                // How far the flesh comes up here, and how far a finger lets it.
                float deep = (native[o] - b[i]) * nrm[i] + (native[o + 1] - b[i + 1]) * nrm[i + 1] + (native[o + 2] - b[i + 2]) * nrm[i + 2];
                float w = dist[g] <= FillNear ? 1f : dist[g] >= FillFar ? 0f : 1f - (dist[g] - FillNear) / (FillFar - FillNear); w = w * w * (3f - 2f * w);
                float lift = deep > 0f ? w * Math.Min(FillMax, Fill * deep) : 0f;
                float coarse = (mean - SinkFrom) / (SinkFull - SinkFrom); coarse = coarse < 0f ? 0f : coarse > 1f ? 1f : coarse;
                // A light touch barely sinks the finger: no more than the flesh rises there.
                float room = Room(s, g, b[i], b[i + 1], b[i + 2], nrm[i], nrm[i + 1], nrm[i + 2], margin, lift), top = room + Math.Min(SinkMax, .6f * lift) * coarse;
                if (top < lift) ++touching;
                most[g] = Math.Min(lift, top);
            }
            System.Threading.Interlocked.Add(ref contacts, touching);
        }

        const int Block = 3; float[] blocks = new float[0];
        bool Held(int g) { g *= 3; return Math.Abs(kept[g]) + Math.Abs(kept[g + 1]) + Math.Abs(kept[g + 2]) > 5e-5f; }
        void Drop(int g) { g *= 3; kept[g] = kept[g + 1] = kept[g + 2] = 0f; }

        // move: from the heights, with the pressed shape (tissue and height, off the animated skin) evened out.
        void EvenRows(int from, int to, int chunk)
        {
            for (int q = from; q < to; ++q)
            {
                int g = zoneList[q], i = g * 3, s0 = adjStart[g], s1 = adjStart[g + 1]; if (share[g] <= 0f) continue; // pinned: a neighbour is outside
                float x = 0, y = 0, z = 0; for (int e = s0; e < s1; ++e) { int h = adj[e] * 3; x += move[h]; y += move[h + 1]; z += move[h + 2]; }
                float w = 1f / (s1 - s0), f = share[g]; scratch[i] = move[i] + f * (x * w - move[i]); scratch[i + 1] = move[i + 1] + f * (y * w - move[i + 1]); scratch[i + 2] = move[i + 2] + f * (z * w - move[i + 2]);
            }
        }
        void PutRows(int from, int to, int chunk)
        {
            for (int q = from; q < to; ++q) { int g = zoneList[q], i = g * 3; if (share[g] <= 0f) continue; move[i] = scratch[i]; move[i + 1] = scratch[i + 1]; move[i + 2] = scratch[i + 2]; }
        }
        void EvenOut(float[] native, int passes)
        {
            for (int q = 0; q < zoneCount; ++q)
            {
                int g = zoneList[q], i = g * 3, o = rows[g] * 3; float h = height[g];
                move[i] = b[i] + h * nrm[i] - native[o]; move[i + 1] = b[i + 1] + h * nrm[i + 1] - native[o + 1]; move[i + 2] = b[i + 2] + h * nrm[i + 2] - native[o + 2];
                float w = dist[g] <= EvenNear ? 1f : dist[g] >= EvenFar ? 0f : 1f - (dist[g] - EvenNear) / (EvenFar - EvenNear); w = w * w * (3f - 2f * w);
                share[g] = pinned[g] ? 0f : Even * w;
            }
            for (int round = 0; round < EvenRounds; ++round)
            {
                if (round > 0) { Each(overBody); Each(downBody); }
                for (int pass = 0; pass < passes; ++pass)
                {
                    Each(evenBody); Each(putBody);
                }
            }
            for (int q = 0; q < zoneCount; ++q) { int i = zoneList[q] * 3, o = rows[zoneList[q]] * 3; move[i] += native[o] - b[i]; move[i + 1] += native[o + 1] - b[i + 1]; move[i + 2] += native[o + 2] - b[i + 2]; }
        }

        // Distance from a point to the nearest candidate segment of row g (Far: none within its grid's padding).
        const float Far = .0055f;
        float Nearest(Shapes s, int g, float px, float py, float pz)
        {
            float near = Far; float[] R = s.Pose, B = s.Box;
            for (int ci = candStart[g], ce = candEnd[g]; ci < ce; ++ci)
            {
                int k = cand[ci], q = k * 6, pa = k * 12;
                if (px < B[q] || py < B[q + 1] || pz < B[q + 2] || px > B[q + 3] || py > B[q + 4] || pz > B[q + 5]) continue;
                float rx = px - R[pa + 9], ry = py - R[pa + 10], rz = pz - R[pa + 11], d, gx, gy, gz;
                if (s.Sdf[k].Sample(R[pa] * rx + R[pa + 3] * ry + R[pa + 6] * rz, R[pa + 1] * rx + R[pa + 4] * ry + R[pa + 7] * rz, R[pa + 2] * rx + R[pa + 5] * ry + R[pa + 8] * rz, out d, out gx, out gy, out gz) && d < near) near = d;
            }
            return near;
        }

        // How far row g can go outward (at most lift) before it meets a finger; negative: how far in
        // it must go to be clear of the one it is in. Steps by the distance itself.
        // x, y, z: the row itself, or a point near it (its candidates are used).
        float Room(Shapes s, int g, float x, float y, float z, float nx, float ny, float nz, float margin, float lift)
        {
            float d = Nearest(s, g, x, y, z) - margin, t = 0f;
            if (d < 0f)
            {
                for (int k = 0; k < 32 && d < -.00005f && t > -DepthMax; ++k) { t -= Math.Max(.0004f, -d); d = Nearest(s, g, x + t * nx, y + t * ny, z + t * nz) - margin; }
                return Math.Max(t, -DepthMax);
            }
            for (int k = 0; k < 24 && t < lift; ++k)
            {
                if (d < .00005f) return t;
                t += Math.Max(.0001f, d); if (t >= lift) break;
                d = Nearest(s, g, x + t * nx, y + t * ny, z + t * nz) - margin;
            }
            return Math.Min(t, lift);
        }

        void Uncover()
        {
            Each(coverBody);
            for (int q = 0; q < zoneCount; ++q) scratch[zoneList[q]] = 0f;
            for (int q = 0; q < zoneCount; ++q)
            {
                int g = zoneList[q]; if (candStart[g] == candEnd[g]) continue;
                for (int k = adjStart[g]; k < adjStart[g + 1]; ++k) { float over = overs[k]; if (over <= 0f) continue; int h = adj[k]; if (over > scratch[g]) scratch[g] = over; if (over > scratch[h]) scratch[h] = over; }
            }
            for (int q = 0; q < zoneCount; ++q) { int g = zoneList[q]; if (scratch[g] > 0f) most[g] = Math.Max(Math.Min(most[g], -EdgeDrop), most[g] - scratch[g]); }
        }
        void CoverRows(int from, int to, int chunk)
        {
            for (int q = from; q < to; ++q)
            {
                int g = zoneList[q], i = g * 3; if (candStart[g] == candEnd[g]) continue;
                for (int k = adjStart[g]; k < adjStart[g + 1]; ++k)
                {
                    int h = adj[k], j = h * 3; overs[k] = 0f; if (!zone[h] || h < g && candStart[h] != candEnd[h]) continue; // once per edge
                    float up = .5f * (most[g] + most[h]); if (up <= -EdgeDrop || Length(g, h) < EdgeFrom) continue;
                    overs[k] = up - EdgeSink - Room(shapes, g, .5f * (b[i] + b[j]), .5f * (b[i + 1] + b[j + 1]), .5f * (b[i + 2] + b[j + 2]),
                        .5f * (nrm[i] + nrm[j]), .5f * (nrm[i + 1] + nrm[j + 1]), .5f * (nrm[i + 2] + nrm[j + 2]), skinMargin, Math.Max(0f, up));
                }
            }
        }

        void SeedRows(int from, int to, int chunk)
        {
            for (int q = from; q < to; ++q)
            { int g = zoneList[q], i = g * 3; seeds[g] = candStart[g] == candEnd[g] ? float.MaxValue : Nearest(shapes, g, b[i], b[i + 1], b[i + 2]) - skinMargin; }
        }
        // Along the skin, from the tissue's rows at a finger (taken from the tissue, not from the
        // fitted skin). Rows farther than FillFar keep a larger number.
        void Distances(Shapes s, float margin)
        {
            int head = 0, tail = 0; Each(seedBody);
            for (int q = 0; q < zoneCount; ++q)
            {
                int g = zoneList[q]; dist[g] = float.MaxValue; float d = seeds[g];
                if (d < SeedReach) { dist[g] = Math.Max(0f, d); queue[tail++] = g; }
            }
            while (head < tail)
            {
                int g = queue[head++];
                for (int k = adjStart[g]; k < adjStart[g + 1]; ++k)
                {
                    int h = adj[k]; if (!zone[h]) continue; float d = dist[g] + Length(g, h); if (d >= dist[h] || d > EvenFar) continue;
                    if (dist[h] == float.MaxValue) queue[tail++] = h; dist[h] = d;
                }
            }
            // Shorter ways found late: two sweeps, so distances change smoothly as the hand moves.
            for (int pass = 0; pass < 2; ++pass)
                for (int q = 0; q < tail; ++q)
                {
                    int g = queue[q];
                    for (int k = adjStart[g]; k < adjStart[g + 1]; ++k) { int h = adj[k]; if (zone[h] && dist[h] < dist[g]) { float d = dist[h] + Length(g, h); if (d < dist[g]) dist[g] = d; } }
                }
        }
        float Length(int g, int h) { g *= 3; h *= 3; float x = b[g] - b[h], y = b[g + 1] - b[h + 1], z = b[g + 2] - b[h + 2]; return (float)Math.Sqrt(x * x + y * y + z * z); }

        // Outward normals of the tissue's surface, evened out over the neighbours so rows rising
        // side by side do not cross.
        void Normals()
        {
            Each(faceBody);
            for (int pass = 0; pass < 2; ++pass)
            {
                Each(turnBody);
                for (int q = 0; q < zoneCount; ++q) { int i = zoneList[q] * 3; nrm[i] = scratch[i]; nrm[i + 1] = scratch[i + 1]; nrm[i + 2] = scratch[i + 2]; }
            }
        }
        void FaceRows(int from, int to, int chunk)
        {
            for (int q = from; q < to; ++q)
            {
                int g = zoneList[q]; float nx = 0, ny = 0, nz = 0, ox, oy, oz;
                for (int t = triStart[g]; t < triStart[g + 1]; ++t)
                {
                    int f = triItems[t] * 3, i0 = tris[f] * 3, i1 = tris[f + 1] * 3, i2 = tris[f + 2] * 3;
                    float ux = b[i1] - b[i0], uy = b[i1 + 1] - b[i0 + 1], uz = b[i1 + 2] - b[i0 + 2], vx = b[i2] - b[i0], vy = b[i2 + 1] - b[i0 + 1], vz = b[i2 + 2] - b[i0 + 2];
                    nx += uy * vz - uz * vy; ny += uz * vx - ux * vz; nz += ux * vy - uy * vx;
                }
                float l = (float)Math.Sqrt(nx * nx + ny * ny + nz * nz); if (l > 1e-12f) { nx /= l; ny /= l; nz /= l; }
                if (outwardOf != null && outwardOf(rows[g], out ox, out oy, out oz))
                { if (l <= 1e-12f) { nx = ox; ny = oy; nz = oz; } else if (nx * ox + ny * oy + nz * oz < 0) { nx = -nx; ny = -ny; nz = -nz; } }
                nrm[g * 3] = nx; nrm[g * 3 + 1] = ny; nrm[g * 3 + 2] = nz;
            }
        }
        void TurnRows(int from, int to, int chunk)
        {
                for (int q = from; q < to; ++q)
                {
                    int g = zoneList[q], i = g * 3; float x = 0, y = 0, z = 0; int c = 0;
                    for (int k = adjStart[g]; k < adjStart[g + 1]; ++k) { int h = adj[k]; if (!zone[h]) continue; h *= 3; x += nrm[h]; y += nrm[h + 1]; z += nrm[h + 2]; ++c; }
                    float w = 1f / Math.Max(1, c); x = nrm[i] + x * w; y = nrm[i + 1] + y * w; z = nrm[i + 2] + z * w;
                    float l = (float)Math.Sqrt(x * x + y * y + z * z); if (l < 1e-6f) { x = nrm[i]; y = nrm[i + 1]; z = nrm[i + 2]; l = 1f; }
                    scratch[i] = x / l; scratch[i + 1] = y / l; scratch[i + 2] = z / l;
                }
        }

        // The sheet's rows of the last Apply (one per position), and back to every row sharing them.
        internal int SheetRows(ref int[] ids)
        {
            if (ids.Length < zoneCount) ids = new int[zoneCount * 2];
            int c = 0; for (int q = 0; q < zoneCount; ++q) if (!pinned[zoneList[q]]) ids[c++] = rows[zoneList[q]];
            return c;
        }
        internal void CopySeams(float[] output)
        {
            for (int q = 0; q < zoneCount; ++q)
            {
                int[] same = groupRows[zoneList[q]]; int o = same[0] * 3;
                for (int k = 1; k < same.Length; ++k) { int p = same[k] * 3; output[p] = output[o]; output[p + 1] = output[o + 1]; output[p + 2] = output[o + 2]; }
            }
        }
    }
}
