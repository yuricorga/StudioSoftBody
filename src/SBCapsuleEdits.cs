using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

namespace StudioSoftBody
{
    // Player changes to a character's contact capsules (Capsules tab): each capsule can move, get
    // thicker or thinner, longer or shorter at either end, or be turned off. Kept per character
    // name in BepInEx/StudioSoftBody-data/capsules/characters, so they come back in every scene;
    // named sets in BepInEx/StudioSoftBody-data/capsules can be put on any character.
    internal static class SBCapsuleEdits
    {
        internal sealed class Edit
        {
            internal Vector3 Offset, OffsetEnd;             // metres at the start and at the end, in the first joint's frame
            internal float Scale = 1f, ScaleEnd = 1f;       // thickness at the start and at the end, times this
            internal float Start, End;        // metres added at each end (negative: shorter)
            internal float Wide, WideEnd;     // metres added to the half width at the start and at the end (flat: a box with round edges)
            internal float Turn;              // degrees a flat one is turned about its length
            internal bool Off;
            internal bool Straight;           // made before limbs were fitted to the skin: keeps the straight shape it was made on
            internal bool Plain { get { return !Off && Offset.sqrMagnitude < 1e-12f && OffsetEnd.sqrMagnitude < 1e-12f && Mathf.Abs(Scale - 1f) < 1e-4f && Mathf.Abs(ScaleEnd - 1f) < 1e-4f && Mathf.Abs(Start) < 1e-6f && Mathf.Abs(End) < 1e-6f && Mathf.Abs(Wide) < 1e-6f && Mathf.Abs(WideEnd) < 1e-6f && Mathf.Abs(Turn) < 1e-3f; } }
            internal Edit Copy() { return new Edit { Offset = Offset, OffsetEnd = OffsetEnd, Scale = Scale, ScaleEnd = ScaleEnd, Start = Start, End = End, Wide = Wide, WideEnd = WideEnd, Turn = Turn, Off = Off, Straight = Straight }; }
        }

        const string Ending = ".sbcaps";
        static string Root { get { return Path.Combine(BepInEx.Paths.GameRootPath, SBBuild.Data + "/capsules"); } }
        static string People { get { return Path.Combine(Root, "characters"); } }
        static readonly Dictionary<string, Dictionary<string, Edit>> byName = new Dictionary<string, Dictionary<string, Edit>>();
        static readonly HashSet<string> dirty = new HashSet<string>();
        static float saveAt;
        internal static string Problem;
        internal static int Stamp;            // counts resets and loads (capsules are then measured again)

        internal static string Clean(string name)
        {
            StringBuilder b = new StringBuilder(); char[] no = Path.GetInvalidFileNameChars();
            foreach (char c in name ?? "") if (Array.IndexOf(no, c) < 0) b.Append(c);
            return b.ToString().Trim(' ', '.');
        }

        static Dictionary<string, Edit> Of(string who)
        {
            if (String.IsNullOrEmpty(who)) return null;
            Dictionary<string, Edit> set;
            if (byName.TryGetValue(who, out set)) return set;
            set = new Dictionary<string, Edit>();
            try { string path = Path.Combine(People, Clean(who) + Ending); if (File.Exists(path)) Read(File.ReadAllText(path), set); }
            catch (Exception e) { Problem = "Could not read the capsules of " + who + ": " + e.Message; }
            byName[who] = set; return set;
        }

        // The change for one capsule, or null if it is as measured.
        internal static Edit Find(string who, string key)
        {
            Dictionary<string, Edit> set = Of(who); Edit e;
            return set != null && key != null && set.TryGetValue(key, out e) ? e : null;
        }
        internal static Edit Get(string who, string key)
        {
            Dictionary<string, Edit> set = Of(who); if (set == null || key == null) return null;
            Edit e; if (!set.TryGetValue(key, out e)) set[key] = e = new Edit();
            return e;
        }
        internal static bool Any(string who) { Dictionary<string, Edit> set = Of(who); if (set == null) return false; foreach (Edit e in set.Values) if (!e.Plain) return true; return false; }
        internal static void Changed(string who) { if (!String.IsNullOrEmpty(who)) { dirty.Add(who); saveAt = Time.realtimeSinceStartup + 1f; } }
        internal static void Reset(string who, string key) { Dictionary<string, Edit> set = Of(who); if (set != null && key != null && set.Remove(key)) { ++Stamp; Changed(who); } }
        internal static void ResetAll(string who) { Dictionary<string, Edit> set = Of(who); if (set != null && set.Count > 0) { set.Clear(); ++Stamp; Changed(who); } }

        // Writes changed characters a second after the last change (and when the game closes).
        internal static void Flush(bool now)
        {
            if (dirty.Count == 0 || !now && Time.realtimeSinceStartup < saveAt) return;
            foreach (string who in dirty)
            {
                try
                {
                    Directory.CreateDirectory(People); string path = Path.Combine(People, Clean(who) + Ending);
                    Dictionary<string, Edit> set = Of(who); bool any = false; foreach (Edit e in set.Values) if (!e.Plain) any = true;
                    if (!any) { if (File.Exists(path)) File.Delete(path); continue; }
                    Write(path, set);
                }
                catch (Exception e) { Problem = "Could not save the capsules of " + who + ": " + e.Message; }
            }
            dirty.Clear();
        }

        // Named sets.
        internal static string[] Names()
        {
            if (!Directory.Exists(Root)) return new string[0];
            string[] files = Directory.GetFiles(Root, "*" + Ending); for (int i = 0; i < files.Length; ++i) files[i] = Path.GetFileNameWithoutExtension(files[i]);
            Array.Sort(files, StringComparer.OrdinalIgnoreCase); return files;
        }
        internal static void Save(string name, string who) { Directory.CreateDirectory(Root); Write(Path.Combine(Root, name + Ending), Of(who) ?? new Dictionary<string, Edit>()); }
        internal static int Load(string name, string who)
        {
            Dictionary<string, Edit> set = Of(who); if (set == null) return 0;
            string path = Path.Combine(Root, name + Ending); if (new FileInfo(path).Length > 1 << 20) throw new IOException("not a capsule set");
            var read = new Dictionary<string, Edit>(); Read(File.ReadAllText(path), read);
            set.Clear(); foreach (KeyValuePair<string, Edit> kv in read) set[kv.Key] = kv.Value; ++Stamp; Changed(who); return read.Count;
        }
        internal static void Delete(string name) { File.Delete(Path.Combine(Root, name + Ending)); }

        // One capsule a line: key, then offset x y z (mm), thickness (times), start and end (mm), on; since
        // 0.4.12 also the thickness and offset x y z of the far end, whether it keeps the straight
        // shape, the half width added at the start and at the end (mm) and the turn (degrees).
        static void Write(string path, Dictionary<string, Edit> set)
        {
            StringBuilder b = new StringBuilder("# StudioSoftBody capsules: key, move x y z (mm), thickness (x), longer at start, at end (mm), on, at the far end: thickness (x), move x y z (mm), straight, half width at start, at end (mm), turn\n");
            CultureInfo c = CultureInfo.InvariantCulture;
            foreach (KeyValuePair<string, Edit> kv in set)
            {
                Edit e = kv.Value; if (e.Plain) continue;
                b.Append(kv.Key).Append('\t').Append((e.Offset.x * 1000f).ToString("F2", c)).Append('\t').Append((e.Offset.y * 1000f).ToString("F2", c)).Append('\t').Append((e.Offset.z * 1000f).ToString("F2", c))
                 .Append('\t').Append(e.Scale.ToString("F3", c)).Append('\t').Append((e.Start * 1000f).ToString("F2", c)).Append('\t').Append((e.End * 1000f).ToString("F2", c)).Append('\t').Append(e.Off ? "0" : "1")
                 .Append('\t').Append(e.ScaleEnd.ToString("F3", c)).Append('\t').Append((e.OffsetEnd.x * 1000f).ToString("F2", c)).Append('\t').Append((e.OffsetEnd.y * 1000f).ToString("F2", c)).Append('\t').Append((e.OffsetEnd.z * 1000f).ToString("F2", c))
                 .Append('\t').Append(e.Straight ? "1" : "0")
                 .Append('\t').Append((e.Wide * 1000f).ToString("F2", c)).Append('\t').Append((e.WideEnd * 1000f).ToString("F2", c)).Append('\t').Append(e.Turn.ToString("F1", c)).Append('\n');
            }
            string fresh = path + ".tmp"; File.WriteAllText(fresh, b.ToString()); if (File.Exists(path)) File.Delete(path); File.Move(fresh, path);
        }
        static void Read(string text, Dictionary<string, Edit> into)
        {
            CultureInfo c = CultureInfo.InvariantCulture;
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.Trim('\r'); if (line.Length == 0 || line[0] == '#') continue;
                string[] p = line.Split('\t'); if (p.Length < 8) continue;
                float x, y, z, s, a, e;
                if (!float.TryParse(p[1], NumberStyles.Float, c, out x) || !float.TryParse(p[2], NumberStyles.Float, c, out y) || !float.TryParse(p[3], NumberStyles.Float, c, out z) ||
                    !float.TryParse(p[4], NumberStyles.Float, c, out s) || !float.TryParse(p[5], NumberStyles.Float, c, out a) || !float.TryParse(p[6], NumberStyles.Float, c, out e)) continue;
                Edit edit = new Edit { Offset = new Vector3(x, y, z) * .001f, Scale = Mathf.Clamp(s, .1f, 10f), Start = a * .001f, End = e * .001f, Off = p[7].Trim() == "0" };
                edit.OffsetEnd = edit.Offset; edit.ScaleEnd = edit.Scale; edit.Straight = true;
                if (p.Length >= 13 && float.TryParse(p[8], NumberStyles.Float, c, out s) && float.TryParse(p[9], NumberStyles.Float, c, out x) && float.TryParse(p[10], NumberStyles.Float, c, out y) && float.TryParse(p[11], NumberStyles.Float, c, out z))
                { edit.ScaleEnd = Mathf.Clamp(s, .1f, 10f); edit.OffsetEnd = new Vector3(x, y, z) * .001f; edit.Straight = p[12].Trim() == "1"; }
                if (p.Length >= 16 && float.TryParse(p[13], NumberStyles.Float, c, out x) && float.TryParse(p[14], NumberStyles.Float, c, out y) && float.TryParse(p[15], NumberStyles.Float, c, out z))
                { edit.Wide = Mathf.Clamp(x * .001f, -.3f, .3f); edit.WideEnd = Mathf.Clamp(y * .001f, -.3f, .3f); edit.Turn = Mathf.Clamp(z, -180f, 180f); }
                into[p[0]] = edit;
            }
        }
    }
}
