using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace StudioSoftBody
{
    // Explicit prepared cache, to be loaded off Unity's thread before a factory
    // is offered. No runtime remeshing or geometry search is performed here.
    internal static class C2PreparedRenderLayout
    {
        const int MaxBytes=32*1024*1024,MaxVertices=65535,MaxFaces=400000;
        internal static C2RefinedRenderLayout Load(string path)
        {
            if(!BitConverter.IsLittleEndian)throw new PlatformNotSupportedException("Little-endian recipe required");
            if(String.IsNullOrEmpty(path)||!Path.IsPathRooted(path))throw new ArgumentException("Absolute prepared layout path required");
            FileInfo file=new FileInfo(path);if(!file.Exists||file.Length<120||file.Length>MaxBytes)throw new IOException("Prepared layout size outside limits");
            byte[] bytes=File.ReadAllBytes(path);int size=bytes.Length-32;byte[] hash;
            using(SHA256 sha=new SHA256Managed())hash=sha.ComputeHash(bytes,0,size);
            for(int i=0;i<32;i++)if(hash[i]!=bytes[size+i])throw new IOException("Prepared layout checksum mismatch");
            using(MemoryStream stream=new MemoryStream(bytes,0,size,false))
            using(BinaryReader reader=new BinaryReader(stream))
            {
                if(Encoding.ASCII.GetString(Read(reader,8))!="C2RLM001"||reader.ReadInt32()!=1||reader.ReadInt32()!=1)
                    throw new IOException("Unknown or unmarked experimental layout schema");
                int source=Count(reader,3,MaxVertices),sourceFaces=Count(reader,1,MaxFaces),added=Count(reader,1,MaxVertices-source),faces=Count(reader,sourceFaces,MaxFaces);
                long expected=8+6*4+32+(long)added*24+(long)faces*16;
                if(expected!=size)throw new IOException("Prepared layout payload length mismatch");
                string sourceHash=Hex(Read(reader,32));
                int[] triples=Indices(reader,added*3,source);float[] bary=new float[added*3];
                for(int i=0;i<bary.Length;i++){bary[i]=reader.ReadSingle();if(Single.IsNaN(bary[i])||Single.IsInfinity(bary[i]))throw new IOException("Nonfinite prepared barycentric");}
                int[] refined=Indices(reader,faces*3,source+added),parents=Indices(reader,faces,sourceFaces);
                if(stream.Position!=size)throw new IOException("Trailing prepared layout bytes");
                return new C2RefinedRenderLayout(source,triples,bary,refined,parents,sourceHash,Hex(hash));
            }
        }
        static int Count(BinaryReader reader,int min,int max){int x=reader.ReadInt32();if(x<min||x>max)throw new IOException("Prepared layout count outside limits");return x;}
        static int[] Indices(BinaryReader reader,int count,int max)
        {int[] values=new int[count];for(int i=0;i<count;i++){int x=reader.ReadInt32();if(x<0||x>=max)throw new IOException("Prepared layout index outside domain");values[i]=x;}return values;}
        static byte[] Read(BinaryReader reader,int count){byte[] result=reader.ReadBytes(count);if(result.Length!=count)throw new EndOfStreamException();return result;}
        static string Hex(byte[] bytes){return BitConverter.ToString(bytes).Replace("-","").ToLowerInvariant();}
    }
}
