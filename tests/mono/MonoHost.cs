using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

// Runs a test program in the game's own Mono (read from the game folder, nothing is started or changed there).
// Usage: MonoHost.exe <game _Data folder> <program.exe> [args]
static class MonoHost
{
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr LoadLibraryW(string p);
    [DllImport("mono.dll", CallingConvention = CallingConvention.Cdecl)] static extern void mono_set_dirs(string a, string e);
    [DllImport("mono.dll", CallingConvention = CallingConvention.Cdecl)] static extern void mono_set_assemblies_path(string a);
    [DllImport("mono.dll", CallingConvention = CallingConvention.Cdecl)] static extern IntPtr mono_jit_init_version(string n, string v);
    [DllImport("mono.dll", CallingConvention = CallingConvention.Cdecl)] static extern IntPtr mono_domain_assembly_open(IntPtr d, string n);
    [DllImport("mono.dll", CallingConvention = CallingConvention.Cdecl)] static extern int mono_jit_exec(IntPtr d, IntPtr a, int argc, string[] argv);
    static int Main(string[] a)
    {
        string mono = Path.Combine(a[0], "Mono"), managed = Path.Combine(a[0], "Managed");
        if (LoadLibraryW(Path.Combine(mono, "mono.dll")) == IntPtr.Zero) { Console.WriteLine("mono.dll: " + Marshal.GetLastWin32Error()); return 1; }
        mono_set_dirs(managed, Path.Combine(mono, "etc")); mono_set_assemblies_path(managed);
        IntPtr d = mono_jit_init_version("test", "v2.0.50727"); IntPtr asm = mono_domain_assembly_open(d, a[1]);
        if (asm == IntPtr.Zero) { Console.WriteLine("cannot open " + a[1]); return 1; }
        string[] v = new string[a.Length - 1]; Array.Copy(a, 1, v, 0, v.Length);
        int r = mono_jit_exec(d, asm, v.Length, v); Console.Out.Flush(); Environment.Exit(r); return r;
    }
}
