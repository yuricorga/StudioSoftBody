using System.IO;
using System.Reflection;

namespace StudioSoftBody
{
    // The release selects one numerical solver. Unity still owns all poses and
    // only this host owns the private visible mesh and accessory compensation.
    internal static class C2NativeRuntime
    {
        internal const string NativeResourceVersion="0.2.12";
        internal static string PythonPath=@"";
        internal static bool TraceRequests;
        // In-process solver (default). False selects the legacy external Python/CUDA worker.
        internal static bool UseFastSolver=true;
        internal static string BankPath()
        {
            string folder=Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            string assets=Path.Combine(Path.Combine(folder,"native-soft"),NativeResourceVersion);
            string custom=C2MaterialProfile.CustomBankPath;
            return File.Exists(custom)?custom:Path.Combine(assets,"isotropic10-native-bank.bin");
        }
        internal static IC2DeformationFactory CreateFactory()
        {
            if(UseFastSolver)return new C2FastSoftFactory(BankPath());
            string folder=Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            string assets=Path.Combine(Path.Combine(folder,"native-soft"),NativeResourceVersion);
            string spool=Path.Combine(Path.GetTempPath(),"StudioSoftBody-native-soft-0.2.12");
            string custom=C2MaterialProfile.CustomBankPath;
            string bank=File.Exists(custom)?custom:Path.Combine(assets,"isotropic10-native-bank.bin");
            return new C2QueuedNativeFactory(PythonPath,
                Path.Combine(assets,"native_worker.py"),bank,spool,true);
        }
        internal static IC2DeformationBackend CreateJointBackend(C2DeformationDefinition source,C2JointLayout layout)
        {
            string folder=Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            string assets=Path.Combine(Path.Combine(folder,"native-soft"),NativeResourceVersion);
            string custom=C2MaterialProfile.CustomBankPath;
            return new C2QueuedNativeBackend(source,PythonPath,Path.Combine(assets,"native_worker.py"),
                File.Exists(custom)?custom:Path.Combine(assets,"isotropic10-native-bank.bin"),
                Path.Combine(Path.GetTempPath(),"StudioSoftBody-native-soft-0.2.12"),true,layout);
        }
    }
}
