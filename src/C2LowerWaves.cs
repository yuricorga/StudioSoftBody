using System;
using System.Collections.Generic;

namespace StudioSoftBody
{
    // The skin of the butt and thighs as a stretched sheet over soft flesh, on top of what the solver
    // makes of a press. Each point of the volume's surface has a depth (inward along its normal) that
    // its neighbours pull along and the flesh under it pushes back:
    //     depth'' = c^2 * (how the ones around it lie) - w^2 * depth - damping * depth'
    // A press holds it at least as deep as the dent. That one rule gives the wide soft dip round a hand
    // (its width is c / w), the flesh coming back after it, and the waves that run away from a slap.
    // Drawn only: the solver never sees it, so it can not set a press trembling.
    internal sealed class C2LowerWaves
    {
        internal static float BackHz = 1.6f, WidthLeast = .012f, WidthMost = .12f, Fastest = 3.5f, Step = 1f / 480f; // Hz at Shape hold 1; how far the dip goes at Dent spread 0 and 1 (Firmness 4); wave speed at most
        internal static float Viscous = .0006f, RimDrag = 8f, HeldFrom = .0003f, Most = .035f, Still = .00008f, StillSpeed = .003f;
        internal static float SlapFrom = .2f, SlapFull = .5f, SlapKeep = .12f, Slap = 1.6f, ThighSlap = .2f, PerDepth = 45f, Jolt = .3f, MostJolt = .6f, Quiet = 14f, QuietFrom = .15f, Follow = .3f, SlapFade = .85f; internal static int SlapWide = 8; // press speeds (m/s) that count as a slap; how long it is remembered; how much of its speed the flesh comes back with
        readonly int count, total; readonly int[] node, at, start, near, faces; readonly float[] spring, drag, share; // per surface point
        readonly float[] depth, speed, next, dent, hit, normal, rowSum; readonly int[] rowCount; readonly float[] c2, w2, damp, slap, blow, pending, given, gained, calm, calmNext; // calm: near a hand that holds still, where nothing is to keep trembling
       
        internal readonly float[] Depth; // by node of the volume
        internal bool Resting { get; private set; } bool known;

        internal C2LowerWaves(C2LowerVolume volume, float[] buttShare)
        {
            total = volume.NodeCount; faces = volume.Faces; float[] rest = volume.Rest; at = new int[total]; for (int i = 0; i < total; ++i) at[i] = -1;
            List<int> nodes = new List<int>(); foreach (int i in faces) if (at[i] < 0) { at[i] = nodes.Count; nodes.Add(i); }
            node = nodes.ToArray(); count = node.Length; List<int>[] links = new List<int>[count]; for (int i = 0; i < count; ++i) links[i] = new List<int>();
            for (int f = 0; f < faces.Length; f += 3) for (int k = 0; k < 3; ++k)
            { int a = at[faces[f + k]], b = at[faces[f + (k + 1) % 3]]; if (!links[a].Contains(b)) links[a].Add(b); if (!links[b].Contains(a)) links[b].Add(a); }
            start = new int[count + 1]; for (int i = 0; i < count; ++i) start[i + 1] = start[i] + links[i].Count; near = new int[start[count]]; for (int i = 0; i < count; ++i) links[i].CopyTo(near, start[i]);
            spring = new float[count + 3]; drag = new float[count]; share = new float[count];
            for (int i = 0; i < count; ++i)
            {
                int a = node[i] * 3; float sum = 0f, rim = float.MaxValue;
                foreach (int j in links[i]) sum += Far2(rest, a, node[j] * 3);
                for (int j = 0; j < count; ++j) if (volume.Pinned[node[j]]) rim = Math.Min(rim, Far2(rest, a, node[j] * 3));
                spring[i] = volume.Pinned[node[i]] || links[i].Count == 0 ? 0f : 4f / Math.Max(.012f * .012f, sum / links[i].Count); // 0: held still
                float t = Math.Min(1f, (float)Math.Sqrt(rim) / .05f); drag[i] = RimDrag * (1f - t); share[i] = buttShare[node[i]]; // the rim swallows waves instead of sending them back
            }
            depth = new float[count]; speed = new float[count]; next = new float[count]; dent = new float[count + 3]; hit = new float[count]; normal = new float[total * 3]; rowSum = new float[total]; rowCount = new int[total];
            c2 = new float[count + 3]; w2 = new float[count + 3]; damp = new float[count]; slap = new float[count]; blow = new float[count]; given = new float[count]; gained = new float[count]; pending = new float[count]; calm = new float[count]; calmNext = new float[count]; Depth = new float[total]; Resting = true;
        }
        static float Far2(float[] p, int a, int b) { float x = p[a] - p[b], y = p[a + 1] - p[b + 1], z = p[a + 2] - p[b + 2]; return x * x + y * y + z * z; }
        internal void Reset() { known = false; Resting = true; Array.Clear(depth, 0, count); Array.Clear(speed, 0, count); Array.Clear(dent, 0, count); Array.Clear(hit, 0, count); Array.Clear(calm, 0, count); Array.Clear(pending, 0, count); Array.Clear(given, 0, count); Array.Clear(gained, 0, count); Array.Clear(Depth, 0, total); }

        // Settling as the slider has it, as a share of critical damping: the low half of the slider is all wobble.
        internal static float Zeta(float settling) { return settling * (float)Math.Sqrt(settling); }

        C2LowerJiggle.Part buttWas, thighWas; bool tuned;
        void Tune(C2LowerJiggle.Part b, C2LowerJiggle.Part t)
        {
            if (tuned && b.Equals(buttWas) && t.Equals(thighWas)) return; tuned = true; buttWas = b; thighWas = t;
            for (int i = 0; i < count; ++i)
            {
                float s = share[i], q = 1f - s, hold = s * b.Hold + q * t.Hold, firm = s * b.Firm + q * t.Firm, spread = s * b.Spread + q * t.Spread, w = (float)(2 * Math.PI) * BackHz * hold;
                float wide = (WidthLeast + (WidthMost - WidthLeast) * spread) * (float)Math.Sqrt(firm / 4f), c = Math.Min(Fastest, wide * w);
                c2[i] = c * c; w2[i] = w * w; damp[i] = 2f * Zeta(s * b.Settling + q * t.Settling) * w + drag[i]; slap[i] = Slap * (s * b.Touch + q * t.Touch * ThighSlap);
            }
        }

        // placed: the points where the body holds them now. solved: the solver's points, or null when it rests.
        // skin, soft: the drawn rows with the press in them and without; rows, take: which, and how much of it they show.
        internal void Advance(float[] placed, float[] solved, float[] skin, float[] soft, int[] rows, int[] rowNode, float[] kick, bool contact, float dt, C2LowerJiggle.Part butt, C2LowerJiggle.Part thigh)
        {
            if (!(dt > 0f)) return; dt = Math.Min(dt, .1f); Tune(butt, thigh); Normals(placed);
            Array.Clear(rowSum, 0, total); Array.Clear(rowCount, 0, total); bool pressed = false;
            if (C2Vectors.On) { Values(); C2SkinLanes.Dents(rows, rowNode, value, skin, soft, rowSum, rowCount); }
            else for (int q = 0; q < rows.Length; ++q)
            {
                int r = rows[q] * 3, n = rowNode[q], a = n * 3; float x = skin[r] - soft[r], y = skin[r + 1] - soft[r + 1], z = skin[r + 2] - soft[r + 2];
                rowCount[n]++; if (x == 0f && y == 0f && z == 0f) continue; rowSum[n] -= x * normal[a] + y * normal[a + 1] + z * normal[a + 2];
            }
            float keep = (float)Math.Exp(-dt / SlapKeep); bool jolted = false, struck = false; Array.Clear(blow, 0, count);
            for (int i = 0; i < count; ++i)
            {
                int n = node[i], a = n * 3; float d = rowCount[n] > 0 ? rowSum[n] / rowCount[n] : 0f;
                if (solved != null) d = Math.Max(d, -((solved[a] - placed[a]) * normal[a] + (solved[a + 1] - placed[a + 1]) * normal[a + 1] + (solved[a + 2] - placed[a + 2]) * normal[a + 2]));
                if (!(d > HeldFrom) || spring[i] == 0f) d = 0f;
                // How fast it went in is kept a moment; let go, the flesh comes back with it.
                float was = dent[i], rate = known ? (d - was) / dt : 0f; hit[i] *= keep;
                // Slow changes ease in: the solver's small unrest is not to run through the skin.
                if (known && solved != null && contact) { float quick = rate / Follow; d = was + (d - was) * Math.Max(Math.Min(1f, 12f * dt), Math.Min(1f, quick * quick)); if (d < HeldFrom) d = 0f; }
                if (rate > 0f) { hit[i] = Math.Max(hit[i], Math.Min(2.5f, rate)); if (rate > SlapFrom) gained[i] += d - was; }
                else if (hit[i] > SlapFrom) { blow[i] = slap[i] * Math.Min(1f, (hit[i] - SlapFrom) / (SlapFull - SlapFrom)) * Math.Min(.03f, gained[i]) * PerDepth; hit[i] = gained[i] = 0f; struck = true; } // the hand has landed
                else gained[i] = 0f;
                float still = d > 0f ? Math.Max(0f, 1f - Math.Abs(rate) / QuietFrom) : 0f; for (int k = start[i]; k < start[i + 1]; ++k) still = Math.Max(still, .9f * calm[near[k]]);
                calmNext[i] = calm[i] + (still - calm[i]) * Math.Min(1f, dt / (still > calm[i] ? .15f : .03f)); dent[i] = d; if (d > 0f) pressed = true;
                if (kick != null && spring[i] > 0f)
                {
                    float s = share[i], k = Jolt * (s * (butt.On ? butt.Jiggle * butt.Ripple : 0f) + (1f - s) * (thigh.On ? thigh.Jiggle * thigh.Ripple : 0f)) * (kick[a] * normal[a] + kick[a + 1] * normal[a + 1] + kick[a + 2] * normal[a + 2]);
                    if (k > 1e-3f || k < -1e-3f) { speed[i] -= Math.Max(-MostJolt, Math.Min(MostJolt, k)); jolted = true; }
                }
            }
            Array.Copy(calmNext, calm, count);
            // A slap throws back a wide patch of flesh, not only what the hand covers: that is what travels.
            if (struck) for (int pass = 0; pass < SlapWide; ++pass)
            {
                for (int i = 0; i < count; ++i) { float v = blow[i]; for (int k = start[i]; k < start[i + 1]; ++k) v = Math.Max(v, SlapFade * blow[near[k]]); next[i] = v; }
                Array.Copy(next, blow, count);
            }
            for (int i = 0; i < count; ++i)
            {
                float v = Math.Max(0f, blow[i] - given[i]); given[i] = Math.Max(blow[i], given[i] * keep); v = Math.Max(v, pending[i]); if (v == 0f) continue; // one slap lands over several frames, but counts once
                if (spring[i] == 0f || v < .005f) { pending[i] = 0f; continue; }
                if (dent[i] > 0f) pending[i] = v * keep; else { speed[i] -= v; pending[i] = 0f; jolted = true; } // under the hand: when it lets go
            }
            known = true; if (Resting && !pressed && !jolted) return;
            int steps = Math.Max(1, (int)Math.Ceiling(dt / Step)); float h = dt / steps, most = 0f, fastest = 0f;
            if (C2Vectors.On)
            {
                if (over == null) { over = new float[count + 3]; slow = new float[count + 3]; for (int i = 0; i < count; ++i) over[i] = start[i + 1] > start[i] ? 1f / (start[i + 1] - start[i]) : 0f; }
                for (int i = 0; i < count; ++i) slow[i] = damp[i] + Quiet * calm[i];
                C2SkinLanes.Waves(count, start, near, over, spring, c2, w2, slow, dent, depth, speed, Viscous, Most, h, steps, ref state, ref after);
            }
            else for (int s = 0; s < steps; ++s)
            {
                for (int i = 0; i < count; ++i)
                {
                    if (spring[i] == 0f) continue; float own = depth[i], v = speed[i], sum = 0f, sumV = 0f; int from = start[i], to = start[i + 1];
                    for (int k = from; k < to; ++k) { int j = near[k]; sum += depth[j]; sumV += speed[j]; }
                    float one = 1f / (to - from); next[i] = (v + h * (spring[i] * (c2[i] * (sum * one - own) + Viscous * (sumV * one - v)) - w2[i] * own)) / (1f + (damp[i] + Quiet * calm[i]) * h);
                }
                for (int i = 0; i < count; ++i)
                {
                    if (spring[i] == 0f) continue; float v = next[i], d = depth[i] + v * h;
                    if (dent[i] > 0f && d < dent[i]) { d = dent[i]; if (v < 0f) v = 0f; }
                    if (d > Most && d > dent[i]) { d = Math.Max(Most, dent[i]); v = Math.Min(v, 0f); } else if (d < -Most) { d = -Most; v = Math.Max(v, 0f); }
                    depth[i] = d; speed[i] = v;
                }
            }
            for (int i = 0; i < count; ++i) { Depth[node[i]] = depth[i]; most = Math.Max(most, Math.Abs(depth[i])); fastest = Math.Max(fastest, Math.Abs(speed[i])); }
            Resting = !pressed && most < Still && fastest < StillSpeed; if (Resting) { Array.Clear(depth, 0, count); Array.Clear(speed, 0, count); Array.Clear(Depth, 0, total); }
        }

        C2SkinLanes.Blocks blocks; float[] depth2, over, slow, state, after, value; // with vector instructions; value: each point's normal and its depth
        void Values() { if (value == null) value = new float[total * 4]; for (int i = 0; i < count; ++i) { int a = node[i] * 3, v = node[i] * 4; value[v] = normal[a]; value[v + 1] = normal[a + 1]; value[v + 2] = normal[a + 2]; value[v + 3] = Depth[node[i]]; } }
        // Shows it: skin between the points follows a blend of them (C2SkinSmooth.Blend). Where it already lies in a dent of
        // its own the deeper of the two counts, one running into the other without an edge.
        internal static float Meet = .004f;
        internal void Show(float[] skin, float[] soft, int[] rows, int[] start, int[] point, float[] part, float[] take, C2WorkerPool pool)
        {
            if (Resting) return;
            if (C2Vectors.On)
            {
                Values(); if (blocks == null) { blocks = new C2SkinLanes.Blocks(rows.Length, start, point); depth2 = new float[total]; } for (int i = 0; i < total; ++i) depth2[i] = Depth[i] * Depth[i];
                C2SkinLanes.Show(rows, start, point, part, value, depth2, take, skin, soft, Meet, blocks); return;
            }
            showSkin = skin; showSoft = soft; showRows = rows; showStart = start; showPoint = point; showPart = part; showTake = take;
            if (showBody == null) showBody = ShowRows; pool.For(rows.Length, 512, showBody);
        }
        float[] showSkin, showSoft, showPart, showTake; int[] showRows, showStart, showPoint; C2WorkerPool.Body showBody;
        void ShowRows(int from, int to, int chunk)
        {
            float[] skin = showSkin, soft = showSoft, part = showPart, take = showTake; int[] rows = showRows, start = showStart, point = showPoint;
            for (int q = from; q < to; ++q)
            {
                float d = 0f, x = 0f, y = 0f, z = 0f; for (int k = start[q]; k < start[q + 1]; ++k) { int a = point[k]; float w = part[k]; d += w * Depth[a]; a *= 3; x += w * normal[a]; y += w * normal[a + 1]; z += w * normal[a + 2]; }
                d *= take[q]; float l = x * x + y * y + z * z; if (d == 0f || l < 1e-6f) continue; l = 1f / (float)Math.Sqrt(l); x *= l; y *= l; z *= l; int r = rows[q] * 3;
                float own = -((skin[r] - soft[r]) * x + (skin[r + 1] - soft[r + 1]) * y + (skin[r + 2] - soft[r + 2]) * z); if (own < 0f) own = 0f;
                if (own > 0f) { float t = Math.Min(1f, own / Meet), a = own - d, e = Meet * t; t = t * t * (3f - 2f * t); d = (1f - t) * d + t * .5f * ((float)Math.Sqrt(a * a + e * e) - a); }
                skin[r] -= x * d; skin[r + 1] -= y * d; skin[r + 2] -= z * d;
            }
        }

        void Normals(float[] p)
        {
            Array.Clear(normal, 0, normal.Length);
            for (int f = 0; f < faces.Length; f += 3)
            {
                int a = faces[f] * 3, b = faces[f + 1] * 3, c = faces[f + 2] * 3; float ux = p[b] - p[a], uy = p[b + 1] - p[a + 1], uz = p[b + 2] - p[a + 2], vx = p[c] - p[a], vy = p[c + 1] - p[a + 1], vz = p[c + 2] - p[a + 2];
                float x = uy * vz - uz * vy, y = uz * vx - ux * vz, z = ux * vy - uy * vx;
                normal[a] += x; normal[a + 1] += y; normal[a + 2] += z; normal[b] += x; normal[b + 1] += y; normal[b + 2] += z; normal[c] += x; normal[c + 1] += y; normal[c + 2] += z;
            }
            for (int i = 0; i < count; ++i) { int a = node[i] * 3; float l = normal[a] * normal[a] + normal[a + 1] * normal[a + 1] + normal[a + 2] * normal[a + 2]; if (l < 1e-20f) continue; l = 1f / (float)Math.Sqrt(l); normal[a] *= l; normal[a + 1] *= l; normal[a + 2] *= l; }
        }
    }
}
