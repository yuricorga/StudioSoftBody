using System;
using System.IO;

namespace StudioSoftBody
{
    // Painted maps kept as files, to use on other characters and in other scenes.
    internal static class SBPaintFiles
    {
        const string Ending = ".sbpaint";
        static string Folder { get { return Path.Combine(BepInEx.Paths.GameRootPath, SBBuild.Data + "/paint-maps"); } }
        static string PathOf(string name) { return Path.Combine(Folder, name + Ending); }

        internal static string Clean(string name)
        {
            System.Text.StringBuilder b = new System.Text.StringBuilder(); char[] no = Path.GetInvalidFileNameChars();
            foreach (char c in name ?? "") if (Array.IndexOf(no, c) < 0) b.Append(c);
            return b.ToString().Trim(' ', '.');
        }
        internal static string[] Names()
        {
            if (!Directory.Exists(Folder)) return new string[0];
            string[] files = Directory.GetFiles(Folder, "*" + Ending); for (int i = 0; i < files.Length; ++i) files[i] = Path.GetFileNameWithoutExtension(files[i]);
            Array.Sort(files, StringComparer.OrdinalIgnoreCase); return files;
        }
        internal static void Save(string name, float[] elastic, float[] damping)
        {
            SBCharacter c = new SBCharacter(); c.SetMap(true, elastic); c.SetMap(false, damping); Directory.CreateDirectory(Folder);
            string path = PathOf(name), fresh = path + ".tmp"; File.WriteAllText(fresh, c.Write()); if (File.Exists(path)) File.Delete(path); File.Move(fresh, path);
        }
        internal static SBCharacter Load(string name)
        { if (new FileInfo(PathOf(name)).Length > 1 << 20) throw new IOException("not a painted map"); return SBCharacter.Read(File.ReadAllText(PathOf(name))); }
        internal static void Delete(string name) { File.Delete(PathOf(name)); }
    }
}
