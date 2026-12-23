using System;
using System.Collections.Generic;

namespace StudioSoftBody
{
    // The wobble of the butt and upper thighs: every point of the volume is a small mass on a spring
    // to its animated place. When the body speeds up, stops or lands the flesh stays behind, swings
    // back and past it and dies out. The flesh near the bone and at the rim of the soft part hardly
    // moves; points farther down swing a little slower, so the motion runs through the thigh as a
    // wave. It only moves the places the tissue is held to: how firm it is to the touch, and what
    // presses it, is the solver's. The thigh has a bone: its flesh wobbles round a core that keeps
    // still, mostly at the back and the inside, and gives way only a little toward it. Costs next to nothing, so it runs with the solver idle too.
    internal sealed class C2LowerJiggle
    {
        // One value per part; Share blends them.
        internal struct Part { internal float Firm, Hold, Jiggle, Speed, Settling, Ripple, Touch, Reach, Spread; internal bool On; }
        internal static float Depth = .045f, Farthest = .035f, Normal = .75f, MostKick = 2.5f, Step = 1f / 240f, Still = .0001f, StillSpeed = .004f, TouchLeast = .0004f;
        // The thigh: how much of the swing its flesh takes, of that in front and outside where it is muscle, toward the bone, and the most it goes that way (share of its thickness).
        internal static float Flesh = .5f, Muscle = .1f, Inward = .35f, Squeeze = .2f, Join = .82f;
        // Heights in the bind pose: no swing below Lean, all of it from Fat. First: the jiggle's reach at 0 (the upper thigh only), then at 1 (close to the knee).
        internal static float LeanShort = .68f, FatShort = .86f, LeanLong = .53f, FatLong = .62f;
        readonly int[] core; readonly float[] flesh, side, height, deep; float reach = -1f; // per point: the nearest one of the core, its share of the swing, that by its side of the thigh, its height in the bind pose, how far it is from the core
        readonly int count; readonly float[] weight, blend, along, offset, velocity, speed, last, dent, dentWas, scratch, scratchPull; readonly int[] start, near;
        internal readonly float[] Butt, Shift, Kick; // Kick: how much slower each point of the body goes than a frame ago
        internal bool Kicked { get; private set; }
        // Butt, Shift: how much of a point is butt (1) or thigh (0); what it is moved by now
        bool known; internal bool Resting { get; private set; }

        internal C2LowerJiggle(C2LowerVolume volume)
        {
            count = volume.NodeCount; float[] rest = volume.Rest; int n = count * 3;
            core = new int[count]; flesh = new float[count]; side = new float[count]; height = new float[count]; deep = new float[count]; blend = new float[count]; weight = new float[count]; along = new float[count]; Butt = new float[count]; Shift = new float[n]; Kick = new float[n]; Resting = true;
            offset = new float[n]; velocity = new float[n]; speed = new float[n]; last = new float[n]; dent = new float[n]; dentWas = new float[n]; scratch = new float[n]; scratchPull = new float[n];
            for (int i = 0; i < count; ++i)
            {
                float y = rest[i * 3 + 1], best = float.MaxValue;
                for (int j = 0; j < count; ++j)
                {
                    if (!volume.Pinned[j]) continue;
                    float dx = rest[i * 3] - rest[j * 3], dy = y - rest[j * 3 + 1], dz = rest[i * 3 + 2] - rest[j * 3 + 2], d = dx * dx + dy * dy + dz * dz; if (d < best) { best = d; core[i] = j; }
                }
                deep[i] = (float)Math.Sqrt(best);
                weight[i] = volume.Pinned[i] ? 0f : Smooth((float)Math.Sqrt(best) / Depth);
                Butt[i] = ButtShare(y);
                blend[i] = Smooth((y - Join) / .2f);
                // The bone runs 8.2 cm from the middle and 3.4 cm behind the front of the body's axis in the bind pose.
                float way = rest[i * 3] < 0f ? -1f : 1f, ox = rest[i * 3] * way - .082f, oz = rest[i * 3 + 2] + .034f, ol = (float)Math.Sqrt(ox * ox + oz * oz), back = ol > 1e-4f ? (-.6f * ox - .8f * oz) / ol : 0f;
                side[i] = Flesh * (Muscle + (1f - Muscle) * Smooth((back + .5f) / 1.2f)); height[i] = y;
                // -1 at the top of the butt (1.05 m in the bind pose), 0 at the fold, 1.4 just above the knee: nothing jumps where the two meet.
                along[i] = Math.Max(-1f, Math.Min(1.4f, y > .88f ? -(y - .88f) / .17f : (.88f - y) / .23f));
            }
            List<int>[] links = new List<int>[count]; for (int i = 0; i < count; ++i) links[i] = new List<int>();
            volume.EachEdge(delegate(int a, int b) { if (!links[a].Contains(b)) { links[a].Add(b); links[b].Add(a); } });
            start = new int[count + 1]; for (int i = 0; i < count; ++i) start[i + 1] = start[i] + links[i].Count;
            near = new int[start[count]]; for (int i = 0; i < count; ++i) links[i].CopyTo(near, start[i]);
        }
        // How far down the thigh it swings, 0 to 1.
        void Reaches(float to)
        {
            if (to == reach) return; reach = to; float lean = LeanShort + (LeanLong - LeanShort) * to, fat = FatShort + (FatLong - FatShort) * to;
            for (int i = 0; i < count; ++i) flesh[i] = 1f + (1f - blend[i]) * (side[i] * Smooth((height[i] - lean) / (fat - lean)) - 1f);
        }
        // The fold under the cheek lies at .88 m in the bind pose.
        internal static float ButtShare(float height) { return Smooth((height - .845f) / .08f); }
        static float Smooth(float t) { t = Math.Max(0f, Math.Min(1f, t)); return t * t * (3f - 2f * t); }

        internal void Reset()
        {
            known = false; Resting = true;
            Array.Clear(offset, 0, offset.Length); Array.Clear(velocity, 0, velocity.Length); Array.Clear(Shift, 0, Shift.Length); Array.Clear(dentWas, 0, dentWas.Length);
        }

        // pose: the animated points now. tissue, held: what the solver made of the last ones and where it
        // was holding them (null: nothing touches); a press or a hand letting go sets it swinging too.
        internal void Advance(float[] pose, float dt, Part butt, Part thigh, float[] tissue, float[] held)
        {
            Kicked = false; if (!(dt > 0f)) return; dt = Math.Min(dt, .1f); Reaches(thigh.Reach);
            if (known) for (int i = 0; i < pose.Length; i += 3)
            {
                float jx = pose[i] - last[i], jy = pose[i + 1] - last[i + 1], jz = pose[i + 2] - last[i + 2];
                if (!(jx * jx + jy * jy + jz * jz < .5f * .5f)) { Reset(); break; } // put somewhere else
            }
            if (!known) { known = true; Array.Copy(pose, last, pose.Length); Array.Clear(speed, 0, speed.Length); return; }
            float buttSoft = Softness(butt), thighSoft = Softness(thigh);
            Link(1f - (float)Math.Exp(-Together * dt), dt);
            bool pressed = tissue != null, touched = pressed && Dent(tissue, held); int steps = Math.Max(1, (int)Math.Ceiling(dt / Step)); float h = dt / steps, most = 0f, fastest = 0f, inv = 1f / dt;
            for (int i = 0; i < count; ++i)
            {
                int a = i * 3; float b = blend[i], amount = Normal * weight[i] * flesh[i] * (b * (butt.On ? butt.Jiggle * buttSoft : 0f) + (1f - b) * (thigh.On ? thigh.Jiggle * thighSoft : 0f));
                float sx = (pose[a] - last[a]) * inv, sy = (pose[a + 1] - last[a + 1]) * inv, sz = (pose[a + 2] - last[a + 2]) * inv;
                float kx = speed[a] - sx, ky = speed[a + 1] - sy, kz = speed[a + 2] - sz; speed[a] = sx; speed[a + 1] = sy; speed[a + 2] = sz; last[a] = pose[a]; last[a + 1] = pose[a + 1]; last[a + 2] = pose[a + 2];
                if (amount < 1e-4f) { offset[a] = offset[a + 1] = offset[a + 2] = velocity[a] = velocity[a + 1] = velocity[a + 2] = Shift[a] = Shift[a + 1] = Shift[a + 2] = 0f; continue; }
                float kick = (float)Math.Sqrt(kx * kx + ky * ky + kz * kz); if (kick > MostKick) { kick = MostKick / kick; kx *= kick; ky *= kick; kz *= kick; }
                Kick[a] = kx; Kick[a + 1] = ky; Kick[a + 2] = kz;
                float ripple = b * butt.Ripple + (1f - b) * thigh.Ripple, omega = (float)(2 * Math.PI) * (b * butt.Speed + (1f - b) * thigh.Speed) * (1f - .3f * ripple * along[i]), zeta = C2LowerWaves.Zeta(b * butt.Settling + (1f - b) * thigh.Settling);
                float x = offset[a], y = offset[a + 1], z = offset[a + 2], vx = velocity[a], vy = velocity[a + 1], vz = velocity[a + 2];
                if (touched)
                { float t = omega * (b * butt.Touch + (1f - b) * thigh.Touch); vx += t * (dent[a] - dentWas[a]); vy += t * (dent[a + 1] - dentWas[a + 1]); vz += t * (dent[a + 2] - dentWas[a + 2]); }
                // Under a hand that holds still it comes to rest fast, whatever Settling is.
                float under = 0f; if (pressed)
                {
                    float ex = dent[a], ey = dent[a + 1], ez = dent[a + 2], mx = ex - dentWas[a], my = ey - dentWas[a + 1], mz = ez - dentWas[a + 2];
                    under = Under * Math.Min(1f, (float)Math.Sqrt(ex * ex + ey * ey + ez * ez) / .003f) * Math.Max(0f, 1f - (float)Math.Sqrt(mx * mx + my * my + mz * mz) * inv / .08f);
                }
                // The change of the body's own speed, spread over the frame.
                kx /= steps; ky /= steps; kz /= steps; float ease = 1f / (1f + (2f * zeta * omega + under) * h), pull = omega * omega * h;
                for (int s = 0; s < steps; ++s)
                {
                    vx = (vx + kx - pull * x) * ease; vy = (vy + ky - pull * y) * ease; vz = (vz + kz - pull * z) * ease;
                    x += vx * h; y += vy * h; z += vz * h;
                }
                offset[a] = x; offset[a + 1] = y; offset[a + 2] = z; velocity[a] = vx; velocity[a + 1] = vy; velocity[a + 2] = vz;
                float d = amount * (float)Math.Sqrt(x * x + y * y + z * z), fit = d > 1e-6f ? Farthest * (float)Math.Tanh(d / Farthest) / d * amount : amount;
                x *= fit; y *= fit; z *= fit;
                if (b < 1f && deep[i] > .001f)
                {
                    int c = core[i] * 3; float nx = pose[a] - pose[c], ny = pose[a + 1] - pose[c + 1], nz = pose[a + 2] - pose[c + 2], l = (float)Math.Sqrt(nx * nx + ny * ny + nz * nz), into = l > 1e-5f ? -(x * nx + y * ny + z * nz) / l : 0f;
                    if (into > 0f) { float limit = Squeeze * deep[i]; into = (1f - b) * (into - limit * (float)Math.Tanh(into * Inward / limit)) / l; x += nx * into; y += ny * into; z += nz * into; }
                }
                Shift[a] = x; Shift[a + 1] = y; Shift[a + 2] = z;
                most = Math.Max(most, d); fastest = Math.Max(fastest, amount * amount * (vx * vx + vy * vy + vz * vz));
            }
            Hold(pose); Kicked = true; if (touched) Array.Copy(dent, dentWas, dent.Length); else if (tissue == null) Array.Clear(dentWas, 0, dentWas.Length);
            Resting = most < Still && fastest < StillSpeed * StillSpeed;
            if (Resting) { Array.Clear(offset, 0, offset.Length); Array.Clear(velocity, 0, velocity.Length); Array.Clear(Shift, 0, Shift.Length); }
        }

        // Neighbours out of step may not crumple or tear the skin between them: no two end up more than a
        // share of their distance nearer or farther. Only what is shown; the swing goes on as it was.
        void Hold(float[] pose)
        {
            float limit2 = Strain * Strain; if (C2Vectors.On) { if (ends == null) { List<int> l = new List<int>(); for (int i = 0; i < count; ++i) for (int k = start[i]; k < start[i + 1]; ++k) if (near[k] > i) { l.Add(i); l.Add(near[k]); } ends = l.ToArray(); } if (!C2SkinLanes.Strained(ends, Shift, pose, limit2)) return; }
            for (int pass = 0; pass < StrainPasses; ++pass)
            {
                bool any = false;
                for (int i = 0; i < count; ++i) for (int k = start[i]; k < start[i + 1]; ++k)
                {
                    int j = near[k]; if (j < i) continue; int a = i * 3, b = j * 3; float x = Shift[a] - Shift[b], y = Shift[a + 1] - Shift[b + 1], z = Shift[a + 2] - Shift[b + 2], d2 = x * x + y * y + z * z; if (d2 < 1e-8f) continue;
                    float px = pose[a] - pose[b], py = pose[a + 1] - pose[b + 1], pz = pose[a + 2] - pose[b + 2], most2 = limit2 * (px * px + py * py + pz * pz); if (d2 <= most2) continue;
                    float over = 1f - (float)Math.Sqrt(most2 / d2), wi = weight[i], wj = weight[j], sum = wi + wj; if (sum < 1e-4f) continue; any = true; wi = over * wi / sum; wj = over * wj / sum;
                    Shift[a] -= x * wi; Shift[a + 1] -= y * wi; Shift[a + 2] -= z * wi; Shift[b] += x * wj; Shift[b + 1] += y * wj; Shift[b + 2] += z * wj;
                }
                if (!any) return;
            }
        }

        // Flesh hangs together: every point is drawn a little toward how the ones around it swing.
        internal static float Together = 5f, Elastic = 700f, Strain = .45f, Under = 25f; internal static int StrainPasses = 6;
        // Firm flesh that holds its shape swings less: 1 at the normal Firmness (4) and Shape hold (2).
        internal static float Softness(Part p) { return Math.Max(.2f, Math.Min(1.7f, (float)(Math.Pow(4f / p.Firm, .35) * Math.Pow(2f / p.Hold, .5)))); }
        // Pulled together like rubber: it keeps neighbours in step without taking the swing away, as rubbing would.
        void Link(float share, float dt)
        {
            if (Resting) return; float pull = Math.Min(Elastic * dt, .8f / dt);
            if (C2Vectors.On)
            {
                Ready(); float[] to = value; C2SkinLanes.Rows4(offset, to, count); C2SkinLanes.Toward(to, room, count, start, near, part4, over4, on4, 1f);
                for (int i = 0, a = 0; i < count; ++i, a += 3) { velocity[a] += pull * (to[i * 4] - offset[a]); velocity[a + 1] += pull * (to[i * 4 + 1] - offset[a + 1]); velocity[a + 2] += pull * (to[i * 4 + 2] - offset[a + 2]); }
                C2SkinLanes.Rows4(offset, to, count); C2SkinLanes.Toward(to, room, count, start, near, part4, over4, on4, share); C2SkinLanes.Rows3(to, offset, count);
                C2SkinLanes.Rows4(velocity, to, count); C2SkinLanes.Toward(to, room, count, start, near, part4, over4, on4, share); C2SkinLanes.Rows3(to, velocity, count); return;
            }
            Array.Copy(offset, scratchPull, offset.Length); Spread(scratchPull, 1f);
            for (int i = 0; i < offset.Length; ++i) velocity[i] += pull * (scratchPull[i] - offset[i]);
            Spread(offset, share); Spread(velocity, share);
        }
        // With vector instructions: each point's weight, one over its neighbours' weights and over how many they are with it, four times each.
        int[] ends; float[] value, room, part4, over4, on4, mean4;
        void Ready()
        {
            if (value != null) return; value = new float[count * 4]; room = new float[count * 4]; part4 = new float[count * 4]; over4 = new float[count * 4]; on4 = new float[count * 4]; mean4 = new float[count * 4];
            for (int i = 0; i < count; ++i)
            {
                float sum = 0f; for (int k = start[i]; k < start[i + 1]; ++k) sum += weight[near[k]]; bool on = weight[i] > 0f && sum >= 1e-4f;
                for (int k = i * 4; k < i * 4 + 4; ++k) { part4[k] = weight[i]; over4[k] = on ? 1f / sum : 0f; on4[k] = on ? 1f : 0f; mean4[k] = 1f / (1 + start[i + 1] - start[i]); }
            }
        }
        void Spread(float[] v, float share)
        {
            for (int i = 0; i < count; ++i)
            {
                int a = i * 3; float x = 0, y = 0, z = 0, sum = 0; scratch[a] = v[a]; scratch[a + 1] = v[a + 1]; scratch[a + 2] = v[a + 2]; if (weight[i] <= 0f) continue;
                for (int k = start[i]; k < start[i + 1]; ++k) { int j = near[k], b = j * 3; float w = weight[j]; x += w * v[b]; y += w * v[b + 1]; z += w * v[b + 2]; sum += w; }
                if (sum < 1e-4f) continue; sum = 1f / sum; scratch[a] += share * (x * sum - v[a]); scratch[a + 1] += share * (y * sum - v[a + 1]); scratch[a + 2] += share * (z * sum - v[a + 2]);
            }
            Array.Copy(scratch, v, v.Length);
        }

        // The press spread into the flesh around it. Changes too small to see do not count.
        bool Dent(float[] tissue, float[] held)
        {
            for (int i = 0; i < dent.Length; ++i) dent[i] = tissue[i] - held[i];
            if (C2Vectors.On) { Ready(); C2SkinLanes.Rows4(dent, value, count); C2SkinLanes.Means(value, room, count, start, near, mean4, 5); C2SkinLanes.Rows3(value, dent, count); }
            else for (int pass = 0; pass < 5; ++pass)
            {
                for (int i = 0; i < count; ++i)
                {
                    int a = i * 3; float x = dent[a], y = dent[a + 1], z = dent[a + 2], m = 1f / (1 + start[i + 1] - start[i]);
                    for (int k = start[i]; k < start[i + 1]; ++k) { int b = near[k] * 3; x += dent[b]; y += dent[b + 1]; z += dent[b + 2]; }
                    scratch[a] = x * m; scratch[a + 1] = y * m; scratch[a + 2] = z * m;
                }
                Array.Copy(scratch, dent, dent.Length);
            }
            for (int i = 0; i < dent.Length; ++i) if (Math.Abs(dent[i] - dentWas[i]) > TouchLeast) return true;
            return false;
        }
    }
}
