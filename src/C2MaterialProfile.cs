using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace StudioSoftBody
{
    // Numeric material authoring only. Unity callers change bounded memory;
    // one background worker owns all profile reads and atomic file replacement.
    internal static class C2MaterialProfile
    {
        // 2: goals follow the breast's bulk motion and support stiffens gently (0.3.2).
        // Profiles saved for an older model keep their painted maps but take the new scalars.
        internal const int ResponseModel=2;
        const int MaxNodes=20000,MaxBytes=4*1024*1024,WriteIntervalMs=250;
        static readonly object gate=new object();
        // Only background bank registration and the background file writer use
        // this lease. UI memory access never waits for a filesystem operation.
        static readonly object bankCommitGate=new object();
        static readonly string dataFolder=Path.GetFullPath(Path.Combine(BepInEx.Paths.GameRootPath,"BepInEx/StudioSoftBody-data/skin-authoring"));
        static bool ready,workerScheduled,loadPending,dirty;
        static int nodeCount;
        static float dampingRate=18f,elasticity=1f,defaultDamping=18f,defaultElasticity=1f;
        static float gravityScale=1f,supportStrength=1f,defaultGravityScale=1f,defaultSupportStrength=1f;
        static float coreSupport=1f,defaultCoreSupport=1f;
        static float wiggleFrequency=4f,wiggleDamping=.9f,wiggleTravel=.008f,wiggleAngle=12f,deformationLimit=.03f;
        static float defaultWiggleFrequency=4f,defaultWiggleDamping=.9f,defaultWiggleTravel=.008f,defaultWiggleAngle=12f,defaultDeformationLimit=.03f;
        static bool separationEnabled=true,defaultSeparationEnabled=true;
        static float separationGap=.002f,separationStrength=.15f,defaultSeparationGap=.002f,defaultSeparationStrength=.15f;
        static float[] dampingWeights,elasticityWeights;
        static string bankPath,bankHash,sourceHash,status="Waiting for the skin mesh";
        static long generation,mutation,revision,writeDueTicks;

        internal static string DataFolder { get { return dataFolder; } }
        internal static string DirectoryPath { get { return dataFolder; } }
        internal static string CustomBankPath { get { return Path.Combine(dataFolder,"active.c2bank"); } }
        internal static string ProfilePath { get { return Path.Combine(dataFolder,"active.materials.json"); } }
        internal static bool Ready { get { lock(gate)return ready; } }
        internal static int NodeCount { get { lock(gate)return nodeCount; } }
        // Increments on every live change (sliders, paint, reload).
        internal static long Mutation { get { lock(gate)return mutation; } }
        internal static string Status { get { lock(gate)return status; } }
        internal static bool SeparationEnabled {get{lock(gate)return separationEnabled;}set{lock(gate){if(value==separationEnabled)return;separationEnabled=value;if(!ready)defaultSeparationEnabled=value;Changed();}}}
        internal static float SeparationGap {get{lock(gate)return separationGap;}set{lock(gate){float v=Bound(value,.0005f,.005f,separationGap);if(v==separationGap)return;separationGap=v;if(!ready)defaultSeparationGap=v;Changed();}}}
        internal static float SeparationStrength {get{lock(gate)return separationStrength;}set{lock(gate){float v=Bound(value,0f,1f,separationStrength);if(v==separationStrength)return;separationStrength=v;if(!ready)defaultSeparationStrength=v;Changed();}}}
        internal static void ConfigureSeparationDefaults(bool enabled,float gap,float strength)
        {lock(gate){defaultSeparationEnabled=enabled;defaultSeparationGap=Bound(gap,.0005f,.005f,.002f);defaultSeparationStrength=Bound(strength,0f,1f,.15f);
            if(!ready){separationEnabled=enabled;separationGap=defaultSeparationGap;separationStrength=defaultSeparationStrength;}}}
        internal static float DampingRate
        {
            get { lock(gate)return dampingRate; }
            set { lock(gate){float v=Bound(value,0f,40f,dampingRate);if(v==dampingRate)return;dampingRate=v;if(!ready)defaultDamping=v;Changed();} }
        }
        internal static float Elasticity
        {
            get { lock(gate)return elasticity; }
            set { lock(gate){float v=Bound(value,.1f,2f,elasticity);if(v==elasticity)return;elasticity=v;if(!ready)defaultElasticity=v;Changed();} }
        }
        internal static float GravityScale
        {
            get { lock(gate)return gravityScale; }
            set { lock(gate){float v=Bound(value,0f,2f,gravityScale);if(v==gravityScale)return;gravityScale=v;if(!ready)defaultGravityScale=v;Changed();} }
        }
        internal static float SupportStrength
        {
            get { lock(gate)return supportStrength; }
            set { lock(gate){float v=Bound(value,.25f,4f,supportStrength);if(v==supportStrength)return;supportStrength=v;if(!ready)defaultSupportStrength=v;Changed();} }
        }
        internal static float CoreSupport
        {
            get { lock(gate)return coreSupport; }
            set { lock(gate){float v=Bound(value,0f,3f,coreSupport);if(v==coreSupport)return;coreSupport=v;if(!ready)defaultCoreSupport=v;Changed();} }
        }
        internal static float WiggleFrequency
        {
            get { lock(gate)return wiggleFrequency; }
            set { lock(gate){float v=Bound(value,1f,8f,wiggleFrequency);if(v==wiggleFrequency)return;wiggleFrequency=v;if(!ready)defaultWiggleFrequency=v;Changed();} }
        }
        internal static float WiggleDamping
        {
            get { lock(gate)return wiggleDamping; }
            set { lock(gate){float v=Bound(value,.25f,2f,wiggleDamping);if(v==wiggleDamping)return;wiggleDamping=v;if(!ready)defaultWiggleDamping=v;Changed();} }
        }
        internal static float DeformationLimit
        {
            get { lock(gate)return deformationLimit; }
            set { lock(gate){float v=Bound(value,.005f,.08f,deformationLimit);if(v==deformationLimit)return;deformationLimit=v;if(!ready)defaultDeformationLimit=v;Changed();} }
        }

        internal static void ConfigureWiggleDefaults(float frequency,float damping,float deformation)
        {
            lock(gate)
            {
                defaultWiggleFrequency=Bound(frequency,1f,8f,4f);defaultWiggleDamping=Bound(damping,.25f,2f,.9f);
                defaultDeformationLimit=Bound(deformation,.005f,.08f,.03f);
                if(!ready){wiggleFrequency=defaultWiggleFrequency;wiggleDamping=defaultWiggleDamping;wiggleTravel=defaultWiggleTravel;
                    wiggleAngle=defaultWiggleAngle;deformationLimit=defaultDeformationLimit;}
            }
        }

        internal static void ConfigureCoreDefault(float support)
        {
            lock(gate)
            {
                defaultCoreSupport=Bound(support,0f,3f,1f);
                if(!ready)coreSupport=defaultCoreSupport;
            }
        }

        internal static void ConfigureWeightDefaults(float gravity,float support)
        {
            lock(gate)
            {
                defaultGravityScale=Bound(gravity,0f,2f,1f);defaultSupportStrength=Bound(support,.25f,4f,1f);
                if(!ready){gravityScale=defaultGravityScale;supportStrength=defaultSupportStrength;}
            }
        }

        internal static void ConfigureDefaults(float damping,float stiffness)
        {
            lock(gate)
            {
                defaultDamping=Bound(damping,0f,40f,18f);defaultElasticity=Bound(stiffness,.1f,2f,1f);
                if(!ready){dampingRate=defaultDamping;elasticity=defaultElasticity;}
            }
        }

        // Called by the prepared-bank backend, after checksum/source validation.
        // Registration itself performs no file I/O; it schedules the saved profile.
        internal static void RegisterBank(string path,string hash,string source,int count)
        {
            if(String.IsNullOrEmpty(path)||String.IsNullOrEmpty(hash)||
                String.IsNullOrEmpty(source)||count<4||count>MaxNodes)throw new ArgumentException("Invalid material bank identity");
            lock(bankCommitGate)lock(gate)
            {
                if(ready&&bankPath==path&&bankHash==hash&&sourceHash==source&&nodeCount==count)return;
                bankPath=path;bankHash=hash;sourceHash=source;nodeCount=count;++generation;++mutation;
                dampingWeights=Ones(count);elasticityWeights=Ones(count);
                dampingRate=defaultDamping;elasticity=defaultElasticity;ready=true;dirty=false;
                gravityScale=defaultGravityScale;supportStrength=defaultSupportStrength;
                coreSupport=defaultCoreSupport;
                wiggleFrequency=defaultWiggleFrequency;wiggleDamping=defaultWiggleDamping;wiggleTravel=defaultWiggleTravel;
                wiggleAngle=defaultWiggleAngle;deformationLimit=defaultDeformationLimit;
                separationEnabled=defaultSeparationEnabled;separationGap=defaultSeparationGap;separationStrength=defaultSeparationStrength;
                loadPending=true;status="Loading material for "+count.ToString(CultureInfo.InvariantCulture)+" nodes";Queue();
            }
        }

        // Copies into target (reused when it has the node count); null when the profile has no map of that size.
        internal static float[] CopyWeightsInto(bool elastic,float[] target,int count)
        {
            lock(gate)
            {
                float[] values=elastic?elasticityWeights:dampingWeights;
                if(values==null||values.Length!=count)return null;
                if(target==null||target.Length!=count)target=new float[count];
                Array.Copy(values,target,count);return target;
            }
        }
        internal static float[] CopyWeights(bool elastic)
        { lock(gate){float[] values=elastic?elasticityWeights:dampingWeights;return values==null?new float[0]:(float[])values.Clone();} }

        internal static void Paint(int[] ids,float[] falloff,float target,float strength,bool elastic)
        {
            if(ids==null||falloff==null||ids.Length!=falloff.Length||ids.Length>MaxNodes)return;
            lock(gate)
            {
                if(!ready)return;
                float[] values=elastic?elasticityWeights:dampingWeights;
                target=Bound(target,elastic?.1f:0f,elastic?2f:1f,1f);strength=Bound(strength,0f,1f,0f);
                if(Blend(values,ids,falloff,target,strength))Changed();
            }
        }
        static bool Blend(float[] values,int[] ids,float[] falloff,float target,float strength)
        {
            bool changed=false;
            for(int i=0;i<ids.Length;i++)
            {
                int id=ids[i];if(id<0||id>=values.Length)continue;
                float amount=strength*Bound(falloff[i],0f,1f,0f);
                float value=values[id]+(target-values[id])*amount;
                if(value==values[id])continue;values[id]=value;changed=true;
            }
            return changed;
        }
        // The same on a character's own map, which starts as a copy of the shared one.
        internal static void Paint(SBCharacter character,int[] ids,float[] falloff,float target,float strength,bool elastic)
        {
            if(!Ready||ids==null||falloff==null||ids.Length!=falloff.Length)return;
            float[] own=character.Map(elastic),map=own!=null?(float[])own.Clone():CopyWeights(elastic);
            if(Blend(map,ids,falloff,Bound(target,elastic?.1f:0f,elastic?2f:1f,1f),Bound(strength,0f,1f,0f)))character.SetMap(elastic,map);
        }
        internal static void Fill(SBCharacter character,float value,bool elastic)
        {
            int count=NodeCount;if(!Ready||count==0)return;
            float[] map=new float[count];value=Bound(value,elastic?.1f:0f,elastic?2f:1f,1f);
            for(int i=0;i<count;i++)map[i]=value;character.SetMap(elastic,map);
        }
        // The sliders' values saved by 0.4.8 and before (or shipped, when nothing was saved), to
        // move them into the config once. Null when there are none for the current response.
        internal static System.Collections.Generic.Dictionary<string,float> SavedSliders()
        {
            try
            {
                string text=File.Exists(ProfilePath)?File.ReadAllText(ProfilePath):Encoding.UTF8.GetString(C2NativeRuntime.ReadResource(DefaultProfileResource,MaxBytes));
                int end=text.IndexOf("\"damping_weights\"",StringComparison.Ordinal);if(end>0)text=text.Substring(0,end);
                System.Collections.Generic.Dictionary<string,float> found=new System.Collections.Generic.Dictionary<string,float>();
                foreach(System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text,"\"(\\w+)\":(-?[0-9.eE+-]+|true|false)"))
                {
                    string raw=m.Groups[2].Value;float v;
                    if(raw=="true"||raw=="false")found[m.Groups[1].Value]=raw=="true"?1f:0f;
                    else if(Single.TryParse(raw,NumberStyles.Float,CultureInfo.InvariantCulture,out v))found[m.Groups[1].Value]=v;
                }
                float model;return found.TryGetValue("response_model",out model)&&model>=ResponseModel?found:null;
            }
            catch(Exception){return null;}
        }

        internal static void Fill(float value,bool elastic)
        {
            lock(gate)
            {
                if(!ready)return;
                float[] values=elastic?elasticityWeights:dampingWeights;
                value=Bound(value,elastic?.1f:0f,elastic?2f:1f,1f);bool changed=false;
                for(int i=0;i<values.Length;i++)if(values[i]!=value){values[i]=value;changed=true;}
                if(changed)Changed();
            }
        }

        internal static void Save()
        { lock(gate){if(ready)Changed();else status="Enable simulation before saving";} }
        internal static void Reload()
        { lock(gate){if(!ready){status="Enable simulation before reloading";return;}loadPending=true;status="Reloading material";Queue();} }

        // All helpers ending in state mutation below run with gate held.
        static void Changed()
        {
            ++mutation;
            if(!ready)return;
            if(!dirty)writeDueTicks=DateTime.UtcNow.AddMilliseconds(WriteIntervalMs).Ticks;
            dirty=true;status="Material changed; saving";Queue();
        }
        static void Queue()
        { if(!workerScheduled){workerScheduled=true;ThreadPool.QueueUserWorkItem(Work);} }

        sealed class Snapshot
        {
            internal int Count;
            internal long Generation,Mutation,Revision;
            internal int Model=1;
            internal string Bank,Source;
            internal float Damping,Elasticity;
            internal float GravityScale=1f,SupportStrength=1f;
            internal float CoreSupport=1f;
            internal float WiggleFrequency=4f,WiggleDamping=.9f,WiggleTravel=.008f,WiggleAngle=12f,DeformationLimit=.03f;
            internal bool SeparationEnabled=true;
            internal float SeparationGap=.002f,SeparationStrength=.15f;
            internal float[] DampingWeights,ElasticityWeights;
        }
        static Snapshot Capture()
        {
            Snapshot s=new Snapshot();s.Model=ResponseModel;s.Count=nodeCount;s.Generation=generation;s.Mutation=mutation;s.Revision=revision;
            s.Bank=bankHash;s.Source=sourceHash;s.Damping=dampingRate;s.Elasticity=elasticity;
            s.GravityScale=gravityScale;s.SupportStrength=supportStrength;
            s.CoreSupport=coreSupport;
            s.WiggleFrequency=wiggleFrequency;s.WiggleDamping=wiggleDamping;s.WiggleTravel=wiggleTravel;
            s.WiggleAngle=wiggleAngle;s.DeformationLimit=deformationLimit;
            s.SeparationEnabled=separationEnabled;s.SeparationGap=separationGap;s.SeparationStrength=separationStrength;
            s.DampingWeights=(float[])dampingWeights.Clone();s.ElasticityWeights=(float[])elasticityWeights.Clone();return s;
        }
        static void Work(object ignored)
        {
            for(;;)
            {
                Snapshot snapshot=null;bool load=false;int wait=0;
                lock(gate)
                {
                    if(loadPending&&ready){loadPending=false;load=true;snapshot=Capture();}
                    else if(dirty&&ready)
                    {
                        long remaining=writeDueTicks-DateTime.UtcNow.Ticks;
                        if(remaining>0)wait=(int)Math.Min(WriteIntervalMs,Math.Max(1,remaining/TimeSpan.TicksPerMillisecond));
                        else snapshot=Capture();
                    }
                    else {workerScheduled=false;return;}
                }
                if(wait>0){Thread.Sleep(wait);continue;}
                if(load)Load(snapshot);else Write(snapshot);
            }
        }

        static void Load(Snapshot snapshot)
        {
            Snapshot saved=null;string failure=null;
            try
            {
                if(File.Exists(ProfilePath))saved=Read(ProfilePath,snapshot.Count);
                else saved=ReadDefault(snapshot);
                if(saved!=null&&(saved.Bank!=snapshot.Bank||saved.Source!=snapshot.Source))
                    failure="Identidade do perfil difere do banco ativo";
            }
            catch(Exception error){failure=Short(error.Message);}
            lock(gate)
            {
                if(snapshot.Generation!=generation)return;
                // Recover the saved revision even if an edit arrived while the
                // background read was in flight; never discard that newer edit.
                if(failure!=null){status="Profile rejected; current material retained: "+failure;return;}
                if(saved!=null)revision=Math.Max(revision,saved.Revision);
                if(snapshot.Mutation!=mutation)return;
                if(saved!=null&&saved.Model<ResponseModel)
                {
                    dampingWeights=saved.DampingWeights;elasticityWeights=saved.ElasticityWeights;
                    Changed();status="Profile moved to the softer response; painted maps kept";return;
                }
                // The sliders' values in the file are only a copy of the global settings, which
                // the plugin's config holds (older versions read them from here).
                if(saved!=null)
                {
                    dampingWeights=saved.DampingWeights;elasticityWeights=saved.ElasticityWeights;
                }
                // Republish with an increasing revision, including explicit
                // Reload, so the numeric worker observes restored values live.
                Changed();status=saved==null?"Default response prepared":"Profile loaded; solver refresh pending";
            }
        }

        static void Write(Snapshot snapshot)
        {
            try
            {
                if(snapshot.Revision==Int64.MaxValue)throw new IOException("Material revision capacity exceeded");
                snapshot.Revision++;
                string json=Serialize(snapshot);
                lock(bankCommitGate)
                {
                    lock(gate)if(snapshot.Generation!=generation)return;
                    AtomicWrite(ProfilePath,json);
                }
                lock(gate)
                {
                    revision=Math.Max(revision,snapshot.Revision);
                    if(snapshot.Generation==generation&&snapshot.Mutation==mutation)
                    {dirty=false;status="Saved response revision "+revision.ToString(CultureInfo.InvariantCulture);}
                    else if(dirty)writeDueTicks=DateTime.UtcNow.AddMilliseconds(WriteIntervalMs).Ticks;
                }
            }
            catch(Exception error)
            {
                lock(gate)
                {
                    if(snapshot.Generation!=generation)return;
                    status="Save failed; current response retained: "+Short(error.Message);
                    if(snapshot.Mutation==mutation)dirty=false;
                    else writeDueTicks=DateTime.UtcNow.AddMilliseconds(WriteIntervalMs).Ticks;
                }
            }
        }

        static Snapshot Read(string path,int count)
        {
            byte[] bytes;
            using(FileStream stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
            {
                if(stream.Length<1||stream.Length>MaxBytes)throw new IOException("Profile size outside limit");
                bytes=new byte[(int)stream.Length];int offset=0;
                while(offset<bytes.Length){int n=stream.Read(bytes,offset,bytes.Length-offset);if(n==0)throw new IOException("Truncated material profile");offset+=n;}
                if(stream.ReadByte()!=-1)throw new IOException("Material profile grew while reading");
            }
            return Parse(bytes,count);
        }

        internal const string DefaultProfileResource="StudioSoftBody.default.materials.json";
        // Tested skin tuning shipped inside the DLL. Used until the player saves a
        // profile, and only when it was made for the active bank and its source mesh.
        static Snapshot ReadDefault(Snapshot snapshot)
        {
            Snapshot value=Parse(C2NativeRuntime.ReadResource(DefaultProfileResource,MaxBytes),snapshot.Count);
            return value!=null&&value.Bank==snapshot.Bank&&value.Source==snapshot.Source?value:null;
        }

        static Snapshot Parse(byte[] bytes,int count)
        {
            int start=bytes.Length>=3&&bytes[0]==239&&bytes[1]==187&&bytes[2]==191?3:0;
            return new Parser(new UTF8Encoding(false,true).GetString(bytes,start,bytes.Length-start),count).Parse();
        }

        static void AtomicWrite(string path,string text)
        {
            Directory.CreateDirectory(dataFolder);
            string temporary=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                using(FileStream stream=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                using(StreamWriter writer=new StreamWriter(stream,new UTF8Encoding(false)))
                {writer.Write(text);writer.Flush();stream.Flush();}
                if(File.Exists(path))File.Replace(temporary,path,null);
                else
                {
                    try{File.Move(temporary,path);}
                    catch(IOException){if(!File.Exists(path))throw;File.Replace(temporary,path,null);}
                }
            }
            finally {if(File.Exists(temporary))File.Delete(temporary);}
        }

        static string Serialize(Snapshot s)
        {
            StringBuilder b=new StringBuilder(256+s.Count*20);
            b.Append("{\"format\":\"C2MATERIAL1\",\"bank_sha256\":").Append(Json(s.Bank));
            b.Append(",\"source_hash\":").Append(Json(s.Source)).Append(",\"node_count\":").Append(s.Count.ToString(CultureInfo.InvariantCulture));
            b.Append(",\"revision\":").Append(s.Revision.ToString(CultureInfo.InvariantCulture));
            b.Append(",\"response_model\":").Append(s.Model.ToString(CultureInfo.InvariantCulture));
            b.Append(",\"elasticity\":").Append(s.Elasticity.ToString("R",CultureInfo.InvariantCulture));
            b.Append(",\"damping_rate\":").Append(s.Damping.ToString("R",CultureInfo.InvariantCulture));
            b.Append(",\"gravity_scale\":").Append(s.GravityScale.ToString("R",CultureInfo.InvariantCulture));
            b.Append(",\"support_strength\":").Append(s.SupportStrength.ToString("R",CultureInfo.InvariantCulture));
            b.Append(",\"core_support\":").Append(s.CoreSupport.ToString("R",CultureInfo.InvariantCulture));
            b.Append(",\"wiggle_frequency_hz\":").Append(s.WiggleFrequency.ToString("R",CultureInfo.InvariantCulture));
            b.Append(",\"wiggle_damping\":").Append(s.WiggleDamping.ToString("R",CultureInfo.InvariantCulture));
            b.Append(",\"wiggle_travel_m\":").Append(s.WiggleTravel.ToString("R",CultureInfo.InvariantCulture));
            b.Append(",\"wiggle_angle_deg\":").Append(s.WiggleAngle.ToString("R",CultureInfo.InvariantCulture));
            b.Append(",\"deformation_limit_m\":").Append(s.DeformationLimit.ToString("R",CultureInfo.InvariantCulture));
            b.Append(",\"separation_enabled\":").Append(s.SeparationEnabled?"true":"false");
            b.Append(",\"separation_gap_m\":").Append(s.SeparationGap.ToString("R",CultureInfo.InvariantCulture));
            b.Append(",\"separation_strength\":").Append(s.SeparationStrength.ToString("R",CultureInfo.InvariantCulture));
            b.Append(",\"damping_weights\":");ArrayJson(b,s.DampingWeights);
            b.Append(",\"elasticity_weights\":");ArrayJson(b,s.ElasticityWeights);b.Append("}\n");return b.ToString();
        }
        static void ArrayJson(StringBuilder b,float[] values)
        {b.Append('[');for(int i=0;i<values.Length;i++){if(i!=0)b.Append(',');b.Append(values[i].ToString("R",CultureInfo.InvariantCulture));}b.Append(']');}
        internal static string Json(string value)
        {
            StringBuilder b=new StringBuilder();b.Append('"');
            foreach(char c in value??String.Empty)
            {if(c=='"'||c=='\\'){b.Append('\\');b.Append(c);}else if(c<32)b.Append("\\u").Append(((int)c).ToString("x4",CultureInfo.InvariantCulture));else b.Append(c);}
            return b.Append('"').ToString();
        }
        static float[] Ones(int count){float[] values=new float[count];for(int i=0;i<count;i++)values[i]=1f;return values;}
        static float Bound(float value,float minimum,float maximum,float fallback)
        {return Single.IsNaN(value)||Single.IsInfinity(value)?fallback:Math.Max(minimum,Math.Min(maximum,value));}
        static string Short(string value){return value==null?"unknown":value.Length>240?value.Substring(0,240):value;}

        // Deliberately fixed-schema JSON: no recursive tree, external serializer
        // or Unity API. Allocation is bounded by the trusted wire-node count.
        sealed class Parser
        {
            readonly string text;readonly int count;int at,seen;
            internal Parser(string value,int nodes){text=value;count=nodes;}
            internal Snapshot Parse()
            {
                Snapshot s=new Snapshot();s.Count=count;s.Damping=18f;s.Elasticity=1f;
                s.DampingWeights=Ones(count);s.ElasticityWeights=Ones(count);Expect('{');
                if(Take('}'))throw Bad("Missing profile fields");
                for(;;)
                {
                    string key=ReadString();Expect(':');int bit;
                    switch(key)
                    {
                        case "format":bit=1;Unique(bit);if(ReadString()!="C2MATERIAL1")throw Bad("Unknown material format");break;
                        case "bank_sha256":bit=2;Unique(bit);s.Bank=ReadString();break;
                        case "source_hash":bit=4;Unique(bit);s.Source=ReadString();break;
                        case "node_count":bit=8;Unique(bit);if(Integer()!=count)throw Bad("Full wire node_count mismatch");break;
                        case "revision":bit=16;Unique(bit);s.Revision=Integer();break;
                        case "response_model":bit=1048576;Unique(bit);s.Model=(int)Math.Min(1000,Integer());break;
                        case "elasticity":bit=32;Unique(bit);s.Elasticity=Number(.1,2.0);break;
                        case "damping_rate":bit=64;Unique(bit);s.Damping=Number(0.0,40.0);break;
                        case "damping_weights":bit=128;Unique(bit);s.DampingWeights=Weights(0.0,1.0);break;
                        case "elasticity_weights":bit=256;Unique(bit);s.ElasticityWeights=Weights(.1,2.0);break;
                        case "separation_enabled":bit=512;Unique(bit);s.SeparationEnabled=Boolean();break;
                        case "separation_gap_m":bit=1024;Unique(bit);s.SeparationGap=Number(.0005,.005);break;
                        case "separation_strength":bit=2048;Unique(bit);s.SeparationStrength=Number(0,1);break;
                        case "gravity_scale":bit=4096;Unique(bit);s.GravityScale=Number(0,2);break;
                        case "support_strength":bit=8192;Unique(bit);s.SupportStrength=Number(.25,4);break;
                        case "core_support":bit=16384;Unique(bit);s.CoreSupport=Number(0,3);break;
                        case "wiggle_frequency_hz":bit=32768;Unique(bit);s.WiggleFrequency=Number(1,8);break;
                        case "wiggle_damping":bit=65536;Unique(bit);s.WiggleDamping=Number(.25,2);break;
                        case "wiggle_travel_m":bit=131072;Unique(bit);s.WiggleTravel=Number(.001,.025);break;
                        case "wiggle_angle_deg":bit=262144;Unique(bit);s.WiggleAngle=Number(0,25);break;
                        case "deformation_limit_m":bit=524288;Unique(bit);s.DeformationLimit=Number(.005,.08);break;
                        default:throw Bad("Unknown profile field");
                    }
                    if(Take('}'))break;Expect(',');
                }
                Space();if(at!=text.Length)throw Bad("Trailing profile data");
                if((seen&31)!=31||String.IsNullOrEmpty(s.Bank)||String.IsNullOrEmpty(s.Source))throw Bad("Missing material identity");return s;
            }
            void Unique(int bit){if((seen&bit)!=0)throw Bad("Duplicate profile field");seen|=bit;}
            bool Boolean()
            {Space();if(at+4<=text.Length&&text.Substring(at,4)=="true"){at+=4;return true;}
                if(at+5<=text.Length&&text.Substring(at,5)=="false"){at+=5;return false;}throw Bad("Expected boolean");}
            float[] Weights(double minimum,double maximum)
            {
                Space();if(at+4<=text.Length&&text.Substring(at,4)=="null"){at+=4;return Ones(count);}
                Expect('[');float[] values=new float[count];
                for(int i=0;i<count;i++){if(i>0)Expect(',');values[i]=Number(minimum,maximum);}Expect(']');return values;
            }
            long Integer()
            {
                Space();int start=at;
                if(at>=text.Length||text[at]<'0'||text[at]>'9')throw Bad("Expected nonnegative integer");
                if(text[at]=='0')at++;else while(at<text.Length&&Digit(text[at]))at++;
                long value;if(!Int64.TryParse(text.Substring(start,at-start),NumberStyles.None,CultureInfo.InvariantCulture,out value))throw Bad("Integer outside limit");return value;
            }
            float Number(double minimum,double maximum)
            {
                Space();int start=at;if(at<text.Length&&text[at]=='-')at++;
                if(at>=text.Length)throw Bad("Missing number");
                if(text[at]=='0')at++;
                else {if(text[at]<'1'||text[at]>'9')throw Bad("Invalid JSON number");while(at<text.Length&&Digit(text[at]))at++;}
                if(at<text.Length&&text[at]=='.'){at++;int digits=at;while(at<text.Length&&Digit(text[at]))at++;if(at==digits)throw Bad("Missing fractional digits");}
                if(at<text.Length&&(text[at]=='e'||text[at]=='E'))
                {at++;if(at<text.Length&&(text[at]=='+'||text[at]=='-'))at++;int digits=at;while(at<text.Length&&Digit(text[at]))at++;if(at==digits)throw Bad("Missing exponent digits");}
                double value;if(!Double.TryParse(text.Substring(start,at-start),NumberStyles.Float,CultureInfo.InvariantCulture,out value)||
                    Double.IsNaN(value)||Double.IsInfinity(value)||value<minimum||value>maximum)throw Bad("Material value outside bounds");return (float)value;
            }
            string ReadString()
            {
                Expect('"');StringBuilder b=new StringBuilder();bool closed=false;
                while(at<text.Length)
                {
                    char c=text[at++];if(c=='"'){closed=true;break;}if(c<32)throw Bad("Control character in JSON string");
                    if(c=='\\')
                    {
                        if(at>=text.Length)throw Bad("Truncated string escape");c=text[at++];
                        switch(c)
                        {
                            case '"':case '\\':case '/':break;
                            case 'b':c='\b';break;case 'f':c='\f';break;case 'n':c='\n';break;case 'r':c='\r';break;case 't':c='\t';break;
                            case 'u':
                                int code=0;for(int i=0;i<4;i++){if(at>=text.Length)throw Bad("Truncated Unicode escape");char h=text[at++];int n=h>='0'&&h<='9'?h-'0':h>='a'&&h<='f'?h-'a'+10:h>='A'&&h<='F'?h-'A'+10:-1;if(n<0)throw Bad("Invalid Unicode escape");code=code*16+n;}c=(char)code;break;
                            default:throw Bad("Invalid string escape");
                        }
                    }
                    b.Append(c);if(b.Length>1024)throw Bad("Profile string too long");
                }
                if(!closed)throw Bad("Unterminated JSON string");
                string value=b.ToString();
                for(int i=0;i<value.Length;i++)
                    if(Char.IsHighSurrogate(value[i])){if(i+1>=value.Length||!Char.IsLowSurrogate(value[++i]))throw Bad("Unpaired Unicode surrogate");}
                    else if(Char.IsLowSurrogate(value[i]))throw Bad("Unpaired Unicode surrogate");
                return value;
            }
            void Space(){while(at<text.Length&&(text[at]==' '||text[at]=='\t'||text[at]=='\r'||text[at]=='\n'))at++;}
            bool Take(char c){Space();if(at<text.Length&&text[at]==c){at++;return true;}return false;}
            void Expect(char c){if(!Take(c))throw Bad("Expected '"+c+"'");}
            static bool Digit(char c){return c>='0'&&c<='9';}
            FormatException Bad(string reason){return new FormatException(reason+" at "+at.ToString(CultureInfo.InvariantCulture));}
        }
    }
}
