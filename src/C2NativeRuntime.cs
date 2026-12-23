using System;
using System.IO;
using System.Reflection;

namespace StudioSoftBody
{
    // Selects the prepared breast bank and creates the in-process solver.
    // The bank ships inside the DLL as an embedded resource. A custom bank saved
    // in BepInEx/StudioSoftBody-data/skin-authoring/active.c2bank replaces it.
    internal static class C2NativeRuntime
    {
        internal const string EmbeddedBankResource="StudioSoftBody.isotropic10-native-bank.bin";
        internal const string EmbeddedBankName="embedded:isotropic10-native-bank.bin";
        const int MaxBankBytes=64*1024*1024;

        // Absolute path of the custom bank, or EmbeddedBankName for the bank inside the DLL.
        internal static string BankPath()
        {
            string custom=C2MaterialProfile.CustomBankPath;
            return File.Exists(custom)?custom:EmbeddedBankName;
        }

        internal static byte[] ReadBank(string bankPath)
        {
            if(bankPath!=EmbeddedBankName)
            {
                FileInfo info=new FileInfo(bankPath);
                if(!info.Exists||info.Length>MaxBankBytes)throw new IOException("Custom bank missing or too large: "+bankPath);
                return File.ReadAllBytes(bankPath);
            }
            return ReadResource(EmbeddedBankResource,MaxBankBytes);
        }

        internal static byte[] ReadResource(string name,int maxBytes)
        {
            using(Stream stream=Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
            {
                if(stream==null)throw new IOException("Embedded resource missing: "+name);
                if(stream.Length<1||stream.Length>maxBytes)throw new IOException("Embedded resource size outside limits: "+name);
                byte[] data=new byte[(int)stream.Length];int offset=0;
                while(offset<data.Length){int n=stream.Read(data,offset,data.Length-offset);if(n==0)throw new IOException("Truncated embedded resource: "+name);offset+=n;}
                return data;
            }
        }

        internal static IC2DeformationFactory CreateFactory(int skinDetail,bool lowerBody)
        {
            return new C2FastSoftRefinedFactory(BankPath(),skinDetail,lowerBody);
        }
    }
}
