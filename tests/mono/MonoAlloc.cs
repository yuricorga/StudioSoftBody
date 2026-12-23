using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

// MonoHost with a count of everything allocated: which class, and by which methods. SKIP: allocations before that many are left out (loading).
// Usage: MonoAlloc.exe <game _Data folder> <program.exe> [args]; env ALLOCFROM: count only once a method with this name has allocated or, "@n", after n seconds.
static class MonoAlloc
{
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr LoadLibraryW(string p);
    const string M = "mono.dll"; const CallingConvention C = CallingConvention.Cdecl;
    [DllImport(M, CallingConvention = C)] static extern void mono_set_dirs(string a, string e);
    [DllImport(M, CallingConvention = C)] static extern void mono_set_assemblies_path(string a);
    [DllImport(M, CallingConvention = C)] static extern IntPtr mono_jit_init_version(string n, string v);
    [DllImport(M, CallingConvention = C)] static extern IntPtr mono_domain_assembly_open(IntPtr d, string n);
    [DllImport(M, CallingConvention = C)] static extern int mono_jit_exec(IntPtr d, IntPtr a, int argc, string[] argv);
    [UnmanagedFunctionPointer(C)] delegate void Alloc(IntPtr prof, IntPtr obj, IntPtr klass);
    [UnmanagedFunctionPointer(C)] delegate void Shut(IntPtr prof);
    [UnmanagedFunctionPointer(C)] delegate int Walk(IntPtr method, int native, int il, int managed, IntPtr data);
    [DllImport(M, CallingConvention = C)] static extern void mono_profiler_install(IntPtr prof, Shut s);
    [DllImport(M, CallingConvention = C)] static extern void mono_profiler_install_allocation(Alloc a);
    [DllImport(M, CallingConvention = C)] static extern void mono_profiler_set_events(int e);
    [DllImport(M, CallingConvention = C)] static extern void mono_stack_walk(Walk w, IntPtr data);
    [DllImport(M, CallingConvention = C)] static extern IntPtr mono_class_get_name(IntPtr k);
    [DllImport(M, CallingConvention = C)] static extern IntPtr mono_method_get_name(IntPtr m);
    [DllImport(M, CallingConvention = C)] static extern IntPtr mono_method_get_class(IntPtr m);
    [DllImport(M, CallingConvention = C)] static extern uint mono_object_get_size(IntPtr o);
    static readonly Dictionary<string, long[]> all = new Dictionary<string, long[]>(); static readonly object gate = new object();
    static readonly DateTime begun = DateTime.UtcNow; static double from; static bool on; [ThreadStatic] static bool busy; [ThreadStatic] static int depth; [ThreadStatic] static string path;
    static string Str(IntPtr p) { return p == IntPtr.Zero ? "?" : Marshal.PtrToStringAnsi(p); }
    static readonly Walk walk = delegate(IntPtr m, int n, int il, int managed, IntPtr d)
    { if (managed == 0 || m == IntPtr.Zero) return 0; path += " < " + Str(mono_class_get_name(mono_method_get_class(m))) + "." + Str(mono_method_get_name(m)); return ++depth >= 4 ? 1 : 0; };
    static readonly Alloc alloc = delegate(IntPtr p, IntPtr o, IntPtr k)
    {
        if (busy) return; if (!on) { if ((DateTime.UtcNow - begun).TotalSeconds < from) return; on = true; }
        busy = true; try
        {
            depth = 0; path = Str(mono_class_get_name(k)); mono_stack_walk(walk, IntPtr.Zero); long size = o == IntPtr.Zero ? 0 : mono_object_get_size(o);
            lock (gate) { long[] v; if (!all.TryGetValue(path, out v)) all.Add(path, v = new long[2]); v[0]++; v[1] += size; }
        }
        catch (Exception) { } finally { busy = false; }
    };
    static int Main(string[] a)
    {
        string mono = Path.Combine(a[0], "Mono"), managed = Path.Combine(a[0], "Managed"), f = Environment.GetEnvironmentVariable("ALLOCFROM"); from = f == null ? 0 : double.Parse(f, System.Globalization.CultureInfo.InvariantCulture);
        if (LoadLibraryW(Path.Combine(mono, "mono.dll")) == IntPtr.Zero) { Console.WriteLine("mono.dll: " + Marshal.GetLastWin32Error()); return 1; }
        mono_profiler_install(IntPtr.Zero, null); mono_profiler_install_allocation(alloc); mono_profiler_set_events(1 << 7);
        mono_set_dirs(managed, Path.Combine(mono, "etc")); mono_set_assemblies_path(managed);
        IntPtr d = mono_jit_init_version("test", "v2.0.50727"); IntPtr asm = mono_domain_assembly_open(d, a[1]);
        if (asm == IntPtr.Zero) { Console.WriteLine("cannot open " + a[1]); return 1; }
        string[] v = new string[a.Length - 1]; Array.Copy(a, 1, v, 0, v.Length); int r = mono_jit_exec(d, asm, v.Length, v); Console.Out.Flush();
        List<KeyValuePair<string, long[]>> l; lock (gate) { l = new List<KeyValuePair<string, long[]>>(all); } l.Sort((x, y) => y.Value[1].CompareTo(x.Value[1])); long sum = 0; foreach (var x in l) sum += x.Value[1];
        Console.WriteLine("ALLOC total " + sum / 1024 + " KB in " + (DateTime.UtcNow - begun).TotalSeconds.ToString("F0") + " s"); for (int i = 0; i < Math.Min(40, l.Count); i++) Console.WriteLine("ALLOC " + l[i].Value[1] / 1024 + " KB, " + l[i].Value[0] + " times: " + l[i].Key);
        Console.Out.Flush(); Environment.Exit(r); return r;
    }
}
