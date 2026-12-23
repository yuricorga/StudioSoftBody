using System;
using Mono.Simd;
using UnityEngine;

namespace StudioSoftBody
{
    // The skin in its pose with the processor's vector instructions (C2Vectors): the same sums as SkinVertex and RefinedRows, in a
    // fraction of their time (tests/cloth.sh).
    // Only called while C2Vectors.On; no array is read or written outside its rows.
    internal static unsafe class C2ClothLanes
    {
        // Three floats of a vector, nothing beside them.
        static void Put(float* from, Vector3* to) { *(long*)to = *(long*)from; ((int*)to)[2] = ((int*)from)[2]; }

        // SkinRows for start to end. False: some row may have no way back (a bone scaled to nothing) or is not finite; the plain loop says which.
        internal static bool Skin(Matrix4x4[] matrices, int[] boneRevision, int blendRevision, int pose, BoneWeight[] weights, Vector3[] original, Vector3[] blend,
            int[] frame, int[] seen, int[] mapRevision, bool[] mapValid, Vector3[] world, Vector3[] axisX, Vector3[] axisY, Vector3[] axisZ, int start, int end)
        {
            if (start >= end) return true; int bones = matrices.Length, waiting = 0; float* cols = stackalloc float[4 * 16];
            Vector4f zero = new Vector4f(0f), all = zero, least = new Vector4f(1f), little = new Vector4f(4e-12f); bool good = true; int last = Math.Min(original.Length, blend.Length) - 1;
            fixed (Matrix4x4* matrix0 = matrices) fixed (BoneWeight* weight0 = weights) fixed (Vector3* o0 = original, b0 = blend, w0 = world, x0 = axisX, y0 = axisY, z0 = axisZ) fixed (int* revision0 = boneRevision)
            {
                for (int v = start; v < end; v++)
                {
                    if (seen[v] == pose) { if (mapRevision[v] != frame[v] || !mapValid[v]) { good = false; break; } continue; }
                    float* share = (float*)(weight0 + v); int* bone = (int*)(share + 4); int revision = blendRevision;
                    if (share[0] > 0f && (uint)bone[0] < (uint)bones && revision0[bone[0]] > revision) revision = revision0[bone[0]]; if (share[1] > 0f && (uint)bone[1] < (uint)bones && revision0[bone[1]] > revision) revision = revision0[bone[1]];
                    if (share[2] > 0f && (uint)bone[2] < (uint)bones && revision0[bone[2]] > revision) revision = revision0[bone[2]]; if (share[3] > 0f && (uint)bone[3] < (uint)bones && revision0[bone[3]] > revision) revision = revision0[bone[3]];
                    if (frame[v] == revision) { if (mapRevision[v] != revision || !mapValid[v]) { good = false; break; } seen[v] = pose; continue; }
                    // A number is spread over a vector by interleaving a row with itself (see C2ClothPass).
                    Vector4f a = *(Vector4f*)share, lo = a.InterleaveLow(a), hi = a.InterleaveHigh(a), c0 = zero, c1 = zero, c2 = zero, c3 = zero, s; Vector4f* m;
                    if (share[0] > 0f && (uint)bone[0] < (uint)bones) { s = lo.InterleaveLow(lo); m = (Vector4f*)(matrix0 + bone[0]); c0 += m[0] * s; c1 += m[1] * s; c2 += m[2] * s; c3 += m[3] * s; }
                    if (share[1] > 0f && (uint)bone[1] < (uint)bones) { s = lo.InterleaveHigh(lo); m = (Vector4f*)(matrix0 + bone[1]); c0 += m[0] * s; c1 += m[1] * s; c2 += m[2] * s; c3 += m[3] * s; }
                    if (share[2] > 0f && (uint)bone[2] < (uint)bones) { s = hi.InterleaveLow(hi); m = (Vector4f*)(matrix0 + bone[2]); c0 += m[0] * s; c1 += m[1] * s; c2 += m[2] * s; c3 += m[3] * s; }
                    if (share[3] > 0f && (uint)bone[3] < (uint)bones) { s = hi.InterleaveHigh(hi); m = (Vector4f*)(matrix0 + bone[3]); c0 += m[0] * s; c1 += m[1] * s; c2 += m[2] * s; c3 += m[3] * s; }
                    float* at = cols + waiting * 16; if (v < last) a = *(Vector4f*)(o0 + v) + *(Vector4f*)(b0 + v); else a = new Vector4f(o0[v].x + b0[v].x, o0[v].y + b0[v].y, o0[v].z + b0[v].z, 0f);
                    lo = a.InterleaveLow(a); hi = a.InterleaveHigh(a); c3 = c0 * lo.InterleaveLow(lo) + c1 * lo.InterleaveHigh(lo) + c2 * hi.InterleaveLow(hi) + c3; all = all + c3;
                    ((Vector4f*)at)[0] = c0; ((Vector4f*)at)[1] = c1; ((Vector4f*)at)[2] = c2; ((Vector4f*)at)[3] = c3;
                    Put(at, x0 + v); Put(at + 4, y0 + v); Put(at + 8, z0 + v); Put(at + 12, w0 + v);
                    seen[v] = pose; frame[v] = mapRevision[v] = revision; mapValid[v] = true;
                    if (++waiting == 4) { least = least.Min(Room(cols, little)); waiting = 0; }
                }
                if (waiting > 0) { for (int i = waiting * 16; i < 64; i++) cols[i] = cols[i - 16]; least = least.Min(Room(cols, little)); }
            }
            Vector4f sum = all * new Vector4f(0f); // not a number once anything was not finite
            if (good && sum.X == 0f && sum.Y == 0f && sum.Z == 0f && least.X > 0f && least.Y > 0f && least.Z > 0f && least.W > 0f) return true;
            for (int v = start; v < end; v++) seen[v] = frame[v] = mapRevision[v] = -1; return false;
        }
        // How far four maps are from having no way back (InverseDisplacement's check, a little stricter).
        static Vector4f Room(float* cols, Vector4f little)
        {
            Vector4f* c = (Vector4f*)cols; Vector4f l0, l1, h0, h1;
            l0 = c[0].InterleaveLow(c[8]); l1 = c[4].InterleaveLow(c[12]); h0 = c[0].InterleaveHigh(c[8]); h1 = c[4].InterleaveHigh(c[12]); Vector4f xx = l0.InterleaveLow(l1), xy = l0.InterleaveHigh(l1), xz = h0.InterleaveLow(h1);
            l0 = c[1].InterleaveLow(c[9]); l1 = c[5].InterleaveLow(c[13]); h0 = c[1].InterleaveHigh(c[9]); h1 = c[5].InterleaveHigh(c[13]); Vector4f yx = l0.InterleaveLow(l1), yy = l0.InterleaveHigh(l1), yz = h0.InterleaveLow(h1);
            l0 = c[2].InterleaveLow(c[10]); l1 = c[6].InterleaveLow(c[14]); h0 = c[2].InterleaveHigh(c[10]); h1 = c[6].InterleaveHigh(c[14]); Vector4f zx = l0.InterleaveLow(l1), zy = l0.InterleaveHigh(l1), zz = h0.InterleaveLow(h1);
            Vector4f det = xx * (yy * zz - yz * zy) + xy * (yz * zx - yx * zz) + xz * (yx * zy - yy * zx);
            return det * det - (xx * xx + xy * xy + xz * xz) * (yx * yx + yy * yy + yz * yz) * (zx * zx + zy * zy + zz * zz) * little;
        }

        // RefinedRows for start to end (counted from first): each added point's pose, and what its place at rest must be for it to
        // lie on the face it was cut from. corner, nearness: that face's points and how near it lies to each. False: a row has no way back or is not finite.
        internal static bool Refined(Matrix4x4[] matrices, int[] boneRevision, int blendRevision, int pose, BoneWeight[] weights, Vector3[] current, Vector3[] blend, int first, int[] corner, float[] nearness,
            int[] frame, int[] seen, int[] mapRevision, bool[] mapValid, Vector3[] world, Vector3[] axisX, Vector3[] axisY, Vector3[] axisZ, float[] corrected, float[] moved, int start, int end, out float drift)
        {
            drift = 0f; if (start >= end) return true; int bones = matrices.Length; float* r = stackalloc float[4 * 20]; Vector4f* c = (Vector4f*)r;
            Vector4f zero = new Vector4f(0f), one = new Vector4f(1f), little = new Vector4f(4e-12f), all = zero, most = zero, least = one; int last = Math.Min(current.Length, blend.Length) - 1, shares = nearness.Length / 3 - 1;
            fixed (Matrix4x4* matrix0 = matrices) fixed (BoneWeight* weight0 = weights) fixed (Vector3* o0 = current, b0 = blend, w0 = world, x0 = axisX, y0 = axisY, z0 = axisZ) fixed (int* revision0 = boneRevision, corner0 = corner) fixed (float* share0 = nearness, to = corrected, trans = moved)
                for (int i = start; i < end; i += 4)
                {
                    int some = Math.Min(4, end - i);
                    for (int k = 0; k < 4; k++)
                    {
                        if (k >= some) { for (int j = k; j < 20; j += 4) c[j] = c[j - 1]; continue; }
                        int at = i + k, v = first + at, revision = blendRevision;
                        float* share = (float*)(weight0 + v); int* bone = (int*)(share + 4); Vector4f a = *(Vector4f*)share, lo = a.InterleaveLow(a), hi = a.InterleaveHigh(a), c0 = zero, c1 = zero, c2 = zero, c3 = zero, s; Vector4f* m;
                        if (share[0] > 0f && (uint)bone[0] < (uint)bones) { if (revision0[bone[0]] > revision) revision = revision0[bone[0]]; s = lo.InterleaveLow(lo); m = (Vector4f*)(matrix0 + bone[0]); c0 += m[0] * s; c1 += m[1] * s; c2 += m[2] * s; c3 += m[3] * s; }
                        if (share[1] > 0f && (uint)bone[1] < (uint)bones) { if (revision0[bone[1]] > revision) revision = revision0[bone[1]]; s = lo.InterleaveHigh(lo); m = (Vector4f*)(matrix0 + bone[1]); c0 += m[0] * s; c1 += m[1] * s; c2 += m[2] * s; c3 += m[3] * s; }
                        if (share[2] > 0f && (uint)bone[2] < (uint)bones) { if (revision0[bone[2]] > revision) revision = revision0[bone[2]]; s = hi.InterleaveLow(hi); m = (Vector4f*)(matrix0 + bone[2]); c0 += m[0] * s; c1 += m[1] * s; c2 += m[2] * s; c3 += m[3] * s; }
                        if (share[3] > 0f && (uint)bone[3] < (uint)bones) { if (revision0[bone[3]] > revision) revision = revision0[bone[3]]; s = hi.InterleaveHigh(hi); m = (Vector4f*)(matrix0 + bone[3]); c0 += m[0] * s; c1 += m[1] * s; c2 += m[2] * s; c3 += m[3] * s; }
                        Put((float*)&c3, (Vector3*)(trans + v * 3)); Vector4f own; if (v < last) { own = *(Vector4f*)(o0 + v); a = own + *(Vector4f*)(b0 + v); } else { own = new Vector4f(o0[v].x, o0[v].y, o0[v].z, 0f); a = own + new Vector4f(b0[v].x, b0[v].y, b0[v].z, 0f); }
                        lo = a.InterleaveLow(a); hi = a.InterleaveHigh(a); c3 = c0 * lo.InterleaveLow(lo) + c1 * lo.InterleaveHigh(lo) + c2 * hi.InterleaveLow(hi) + c3; all = all + c3;
                        int* on = corner0 + at * 3; float* near = share0 + at * 3; if (at < shares) a = *(Vector4f*)near; else a = new Vector4f(near[0], near[1], near[2], 0f); lo = a.InterleaveLow(a); hi = a.InterleaveHigh(a);
                        // A face's points come before the added ones: four floats there are inside the array.
                        c[k] = *(Vector4f*)(w0 + on[0]) * lo.InterleaveLow(lo) + *(Vector4f*)(w0 + on[1]) * lo.InterleaveHigh(lo) + *(Vector4f*)(w0 + on[2]) * hi.InterleaveLow(hi) - c3; c[4 + k] = c0; c[8 + k] = c1; c[12 + k] = c2; c[16 + k] = own;
                        Put((float*)&c3, w0 + v); Put((float*)&c0, x0 + v); Put((float*)&c1, y0 + v); Put((float*)&c2, z0 + v); seen[v] = pose; frame[v] = mapRevision[v] = revision; mapValid[v] = true;
                    }
                    for (int j = 0; j < 20; j += 4)
                    {
                        Vector4f l0 = c[j].InterleaveLow(c[j + 2]), l1 = c[j + 1].InterleaveLow(c[j + 3]), h0 = c[j].InterleaveHigh(c[j + 2]), h1 = c[j + 1].InterleaveHigh(c[j + 3]);
                        c[j] = l0.InterleaveLow(l1); c[j + 1] = l0.InterleaveHigh(l1); c[j + 2] = h0.InterleaveLow(h1);
                    }
                    Vector4f wx = c[0], wy = c[1], wz = c[2], xx = c[4], xy = c[5], xz = c[6], yx = c[8], yy = c[9], yz = c[10], zx = c[12], zy = c[13], zz = c[14];
                    Vector4f cx = yy * zz - yz * zy, cy = yz * zx - yx * zz, cz = yx * zy - yy * zx, det = xx * cx + xy * cy + xz * cz; least = least.Min(det * det - (xx * xx + xy * xy + xz * xz) * (yx * yx + yy * yy + yz * yz) * (zx * zx + zy * zy + zz * zz) * little);
                    det = one / det; wx = wx * det; wy = wy * det; wz = wz * det; Vector4f x = wx * cx + wy * cy + wz * cz, y = wx * (zy * xz - zz * xy) + wy * (zz * xx - zx * xz) + wz * (zx * xy - zy * xx), z = wx * (xy * yz - xz * yy) + wy * (xz * yx - xx * yz) + wz * (xx * yy - xy * yx);
                    most = most.Max(x.Max(zero - x)).Max(y.Max(zero - y)).Max(z.Max(zero - z)); all = all + x + y + z; x = x + c[16]; y = y + c[17]; z = z + c[18]; { Vector4f l0 = x.InterleaveLow(z), l1 = y.InterleaveLow(zero), h0 = x.InterleaveHigh(z), h1 = y.InterleaveHigh(zero); c[0] = l0.InterleaveLow(l1); c[1] = l0.InterleaveHigh(l1); c[2] = h0.InterleaveLow(h1); c[3] = h0.InterleaveHigh(h1); }
                    for (int k = 0; k < some; k++) Put(r + k * 4, (Vector3*)(to + (first + i + k) * 3));
                }
            Vector4f sum = all * zero; drift = Math.Max(Math.Max(most.X, most.Y), Math.Max(most.Z, most.W)); // not a number once anything was not finite
            return sum.X == 0f && sum.Y == 0f && sum.Z == 0f && sum.W == 0f && least.X > 0f && least.Y > 0f && least.Z > 0f && least.W > 0f;
        }
        // RefinedBase for start to end (counted from first): the place at rest worked out above becomes the row's, and it is posed again. False: a row is not finite.
        internal static bool Rebase(float[] corrected, float[] moved, Vector3[] blend, Vector3[] baseline, Vector3[] world, Vector3[] axisX, Vector3[] axisY, Vector3[] axisZ, int first, int start, int end)
        {
            Vector4f zero = new Vector4f(0f), all = zero; int last = blend.Length - 1; float* r = stackalloc float[4];
            fixed (float* c0 = corrected, t0 = moved) fixed (Vector3* b0 = blend, to = baseline, w0 = world, x0 = axisX, y0 = axisY, z0 = axisZ)
                for (int v = first + start; v < first + end; v++)
                {
                    Vector4f at, on, x, y, z, t;
                    if (v < last) { at = *(Vector4f*)(c0 + v * 3); on = *(Vector4f*)(b0 + v); x = *(Vector4f*)(x0 + v); y = *(Vector4f*)(y0 + v); z = *(Vector4f*)(z0 + v); t = *(Vector4f*)(t0 + v * 3); }
                    else
                    {
                        at = new Vector4f(c0[v * 3], c0[v * 3 + 1], c0[v * 3 + 2], 0f); on = new Vector4f(b0[v].x, b0[v].y, b0[v].z, 0f); t = new Vector4f(t0[v * 3], t0[v * 3 + 1], t0[v * 3 + 2], 0f);
                        x = new Vector4f(x0[v].x, x0[v].y, x0[v].z, 0f); y = new Vector4f(y0[v].x, y0[v].y, y0[v].z, 0f); z = new Vector4f(z0[v].x, z0[v].y, z0[v].z, 0f);
                    }
                    *(Vector4f*)r = at; Put(r, to + v); at = at + on; Vector4f lo = at.InterleaveLow(at), hi = at.InterleaveHigh(at); at = x * lo.InterleaveLow(lo) + y * lo.InterleaveHigh(lo) + z * hi.InterleaveLow(hi) + t; *(Vector4f*)r = at; Put(r, w0 + v); all = all + at;
                }
            Vector4f sum = all * zero; return sum.X == 0f && sum.Y == 0f && sum.Z == 0f; // not a number once anything was not finite
        }
    }
}
