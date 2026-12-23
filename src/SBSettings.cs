using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace StudioSoftBody
{
    // Everything a character can have on its own. The order is only used in memory; scenes and
    // the config file name the settings (SBField.Key, the config entries).
    internal enum SB
    {
        Elasticity, Support, Core, Limit, Frequency, Settling, Bulk, OnePiece, Damping, Gravity,
        Breasts, ContactOnly, Separation, SeparationGap, SeparationStrength,
        OwnArms, HandsReach, SuctionOn, Suction, PropGrip,
        Garments, Skirts, SmoothDents, SmallVolume, SkinDetail,
        NippleHardness, BodyContact, HandContact, EnvironmentContact, DetailedFingers, DentSpread, NipplePull,
        // Two parts with the same settings in the same order (C2LowerBody.PartOf).
        Butt, ButtFirmness, ButtHold, ButtJiggle, ButtSpeed, ButtSettling, ButtRipple, ButtTouch, ButtSpread,
        Thighs, ThighsFirmness, ThighsHold, ThighsJiggle, ThighsSpeed, ThighsSettling, ThighsRipple, ThighsTouch, ThighsSpread, ThighsReach, // the last one only here
        Count
    }

    internal sealed class SBField
    {
        internal readonly string Key; internal readonly float Min, Max, Default;
        SBField(string key, float min, float max, float value) { Key = key; Min = min; Max = max; Default = value; }
        // Not to be changed in this version: nothing can set it, neither the panel nor a scene or the config file.
        internal bool Locked { get { return Max <= Min; } }
        internal float Clamp(float v) { return float.IsNaN(v) || float.IsInfinity(v) ? Default : Math.Max(Min, Math.Min(Max, v)); }

        // skin_parts: 0 body mesh, 2 or 4 parts per triangle (was skin_detail to 0.4.10: 0, 1 x4, 2 x16; see Read).
        // Indexed by SB. Lengths in metres.
        internal static readonly SBField[] All = {
            new SBField("elasticity", .1f, 2f, .35f), new SBField("support", .25f, 4f, .25f), new SBField("core", 0f, 3f, .5f),
            new SBField("limit", .005f, .08f, .08f), new SBField("frequency", 1f, 8f, 1.8f), new SBField("settling", .25f, 2f, .55f),
            new SBField("bulk", 0f, .95f, .95f), new SBField("one_piece_more", 0f, 1f, 0f), new SBField("damping", 0f, 40f, 4f), new SBField("gravity", 0f, 2f, .67f),
            new SBField("breasts", 0f, 1f, 1f), new SBField("contact_only", 0f, 1f, 1f), new SBField("separation", 0f, 1f, 1f), new SBField("separation_gap", .0005f, .005f, .005f), new SBField("separation_strength", 0f, 1f, 1f),
            new SBField("own_arms", 0f, 1f, 1f), new SBField("hands_reach", 0f, 1f, 1f), new SBField("suction_on", 0f, 1f, 1f), new SBField("suction", 0f, 1f, .5f), new SBField("prop_grip", 0f, 1f, .1f),
            new SBField("garments", 0f, 1f, 1f), new SBField("skirts", 0f, 1f, 0f), new SBField("smooth_dents", 0f, 1f, 1f), new SBField("small_volume", 0f, 1f, 1f), new SBField("skin_parts", 0f, 4f, 0f),
            new SBField("nipple_hardness", 0f, 1f, .5f),
            new SBField("body_contact", 0f, 1f, 1f), new SBField("hand_contact", 0f, 1f, 1f), new SBField("environment_contact", 0f, 1f, 1f), new SBField("detailed_fingers", 0f, 0f, 0f),
            new SBField("dent_spread", 0f, 1f, .5f), new SBField("nipple_pull", 0f, 1f, .3f),
            new SBField("butt", 0f, 1f, 0f), new SBField("butt_firmness", .25f, 16f, 4f), new SBField("butt_hold", .5f, 6f, 2f), new SBField("butt_jiggle", 0f, 3f, 1f),
            new SBField("butt_speed", 1f, 8f, 2.6f), new SBField("butt_settling", .01f, 1f, .17f), new SBField("butt_ripple", 0f, 1f, .5f), new SBField("butt_touch", 0f, 3f, .6f), new SBField("butt_spread", 0f, 1f, .6f),
            new SBField("thighs", 0f, 1f, 0f), new SBField("thighs_firmness", .25f, 16f, 4f), new SBField("thighs_hold", .5f, 6f, 2f), new SBField("thighs_jiggle", 0f, 3f, 1f),
            new SBField("thighs_speed", 1f, 8f, 4.2f), new SBField("thighs_settling", .01f, 1f, .22f), new SBField("thighs_ripple", 0f, 1f, .25f), new SBField("thighs_touch", 0f, 3f, .6f), new SBField("thighs_spread", 0f, 1f, .7f), new SBField("thighs_reach", 0f, 1f, .6f)
        };
        internal static int Find(string key) { for (int i = 0; i < All.Length; ++i) if (All[i].Key == key) return i; return -1; }
    }

    // The settings one character runs with: its own ones over the global ones. Never changes
    // after it is made, so the solver thread can keep reading the one its frame came with.
    internal sealed class SBSettings
    {
        readonly float[] values;
        // Painted maps of its own (one value per point of the large volume); null: the shared map.
        internal readonly float[] ElasticityMap, DampingMap;
        internal SBSettings(float[] resolved, float[] elasticityMap, float[] dampingMap) { values = resolved; ElasticityMap = elasticityMap; DampingMap = dampingMap; }
        internal float this[SB setting] { get { return values[(int)setting]; } }
        internal bool Lower { get { return On(SB.Butt) || On(SB.Thighs); } }
        internal bool On(SB setting) { return values[(int)setting] > .5f; }
        internal static readonly SBSettings Default = new SBSettings(SBStore.DefaultValues(), null, null);
    }

    // What one character has on its own.
    internal sealed class SBCharacter
    {
        readonly float[] values = new float[(int)SB.Count]; readonly bool[] own = new bool[(int)SB.Count];
        float[] elasticityMap, dampingMap; // replaced, never written into: snapshots share them
        SBSettings made; float[] madeFrom; bool madeSeparation;

        internal bool Own(SB s) { return own[(int)s]; }
        internal float Value(SB s) { return values[(int)s]; }
        internal void Set(SB s, float v) { values[(int)s] = SBField.All[(int)s].Clamp(v); own[(int)s] = true; made = null; }
        internal void UseGlobal(SB s) { own[(int)s] = false; made = null; }
        internal void UseGlobal() { Array.Clear(own, 0, own.Length); elasticityMap = dampingMap = null; made = null; }
        internal int OwnCount { get { int n = 0; foreach (bool b in own) if (b) n++; return n + (HasMaps ? 1 : 0); } }
        internal bool HasMaps { get { return elasticityMap != null || dampingMap != null; } }
        internal float[] Map(bool elastic) { return elastic ? elasticityMap : dampingMap; }
        internal void SetMap(bool elastic, float[] map) { if (elastic) elasticityMap = map; else dampingMap = map; made = null; }
        internal void CopyFrom(SBCharacter other)
        {
            if (other == null) { UseGlobal(); return; }
            Array.Copy(other.values, values, values.Length); Array.Copy(other.own, own, own.Length);
            elasticityMap = other.elasticityMap; dampingMap = other.dampingMap; made = null;
        }

        // global: replaced as a whole when a global setting changes. separation: whether the left
        // and right breast may meet at all (off by itself while two characters are simulated).
        internal SBSettings Resolve(float[] global, bool separation)
        {
            if (made != null && ReferenceEquals(madeFrom, global) && madeSeparation == separation) return made;
            float[] v = (float[])global.Clone();
            for (int i = 0; i < v.Length; ++i) if (own[i]) v[i] = values[i];
            if (!separation) v[(int)SB.Separation] = 0f;
            madeFrom = global; madeSeparation = separation;
            return made = new SBSettings(v, elasticityMap, dampingMap);
        }

        // One line of text: key=value pairs, and the maps as base64 of 16-bit steps over 0 to 2.
        internal string Write()
        {
            StringBuilder b = new StringBuilder();
            for (int i = 0; i < own.Length; ++i)
                if (own[i]) { if (b.Length > 0) b.Append(';'); b.Append(SBField.All[i].Key).Append('=').Append(values[i].ToString("R", CultureInfo.InvariantCulture)); }
            WriteMap(b, "map_elasticity", elasticityMap); WriteMap(b, "map_damping", dampingMap);
            return b.ToString();
        }
        static void WriteMap(StringBuilder b, string key, float[] map)
        {
            if (map == null) return;
            byte[] raw = new byte[map.Length * 2];
            for (int i = 0; i < map.Length; ++i) { int q = (int)Math.Round(Math.Max(0f, Math.Min(2f, map[i])) * 32767.5); raw[i * 2] = (byte)q; raw[i * 2 + 1] = (byte)(q >> 8); }
            if (b.Length > 0) b.Append(';'); b.Append(key).Append('=').Append(Convert.ToBase64String(raw));
        }
        // Unknown keys (a newer version's) are left out; a damaged value only loses itself.
        internal static SBCharacter Read(string text)
        {
            SBCharacter c = new SBCharacter(); if (String.IsNullOrEmpty(text)) return c;
            foreach (string part in text.Split(';'))
            {
                int eq = part.IndexOf('='); if (eq <= 0) continue;
                string key = part.Substring(0, eq), value = part.Substring(eq + 1);
                if (key == "map_elasticity") c.elasticityMap = ReadMap(value);
                else if (key == "map_damping") c.dampingMap = ReadMap(value);
                else if (key == "butt_thighs") { c.Set(SB.Butt, value == "1" ? 1f : 0f); c.Set(SB.Thighs, value == "1" ? 1f : 0f); } // the first test version's one switch
                else
                {
                    bool old = key == "skin_detail"; int f = SBField.Find(old ? "skin_parts" : key); float v;
                    if (f >= 0 && !SBField.All[f].Locked && float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out v)) c.Set((SB)f, old && v > .5f ? 4f : v);
                }
            }
            return c;
        }
        static float[] ReadMap(string text)
        {
            try
            {
                if (text.Length > 200000) return null;
                byte[] raw = Convert.FromBase64String(text); if (raw.Length < 8 || raw.Length % 2 != 0) return null;
                float[] map = new float[raw.Length / 2];
                for (int i = 0; i < map.Length; ++i) map[i] = (raw[i * 2] | raw[i * 2 + 1] << 8) / 32767.5f;
                return map;
            }
            catch (FormatException) { return null; }
        }
    }

    // Main thread only. Characters are Studio's own objects (OCIChar), kept as plain keys.
    internal sealed class SBStore
    {
        float[] global = DefaultValues();
        readonly Dictionary<object, SBCharacter> characters = new Dictionary<object, SBCharacter>();
        static readonly SBCharacter Nothing = new SBCharacter();
        readonly SBCharacter plain = new SBCharacter(); // resolves characters without anything of their own

        internal static float[] DefaultValues()
        { float[] v = new float[(int)SB.Count]; for (int i = 0; i < v.Length; ++i) v[i] = SBField.All[i].Default; return v; }

        internal float Global(SB s) { return global[(int)s]; }
        internal void SetGlobal(SB s, float v)
        {
            v = SBField.All[(int)s].Clamp(v); if (global[(int)s] == v) return;
            float[] next = (float[])global.Clone(); next[(int)s] = v; global = next;
        }
        internal SBCharacter Find(object actor) { SBCharacter c; return actor != null && characters.TryGetValue(actor, out c) ? c : Nothing; }
        internal SBCharacter Edit(object actor)
        { SBCharacter c; if (!characters.TryGetValue(actor, out c)) characters[actor] = c = new SBCharacter(); return c; }
        internal void Put(object actor, SBCharacter value) { if (actor != null && value != null) characters[actor] = value; }
        internal void Remove(object actor) { if (actor != null) characters.Remove(actor); }
        internal void Clear() { characters.Clear(); }
        internal bool Own(object actor, SB s) { return actor != null && Find(actor).Own(s); }
        // actor null: the global setting.
        internal float Get(object actor, SB s) { SBCharacter c = Find(actor); return actor != null && c.Own(s) ? c.Value(s) : global[(int)s]; }
        internal SBSettings Resolve(object actor, bool separation)
        { SBCharacter c; return (actor != null && characters.TryGetValue(actor, out c) ? c : plain).Resolve(global, separation); }
    }
}
