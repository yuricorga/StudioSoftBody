using System;
using System.Globalization;
using System.Text;

namespace StudioSoftBody
{
    // Immutable numeric actor inventory. No Unity references, file IO or worker
    // operations belong in this main-thread descriptor.
    internal sealed class C2JointLayout
    {
        internal readonly string[] ActorKeys;
        internal readonly C2DeformationDefinition[] Sources;
        internal const int ActorCount=2, OriginalBankNodes=1873, RegionsPerActor=2;

        internal C2JointLayout(string[] actorKeys,C2DeformationDefinition[] sources)
        {
            if(actorKeys==null||sources==null||actorKeys.Length!=ActorCount||sources.Length!=ActorCount)
                throw new ArgumentException("Joint layout requires exactly two actors and original source definitions.");
            ActorKeys=(string[])actorKeys.Clone();Sources=(C2DeformationDefinition[])sources.Clone();
            for(int slot=0;slot<ActorCount;slot++)
            {
                string key=ActorKeys[slot];C2DeformationDefinition source=Sources[slot];
                if(String.IsNullOrEmpty(key)||key.Trim().Length==0||key.Length>128)throw new ArgumentException("Invalid bounded joint actor key.");
                foreach(char value in key)if(value<32||value==127)throw new ArgumentException("Control character in joint actor key.");
                if(source==null||!source.Body||source.RenderLayout!=null)
                    throw new ArgumentException("Joint actor source must be an original body domain.");
            }
            if(String.Equals(ActorKeys[0],ActorKeys[1],StringComparison.Ordinal))
                throw new ArgumentException("Joint actor keys must be distinct.");
        }

        internal void AppendActorJson(StringBuilder text,int originalNodeCount)
        {
            if(text==null)throw new ArgumentNullException("text");
            if(originalNodeCount!=OriginalBankNodes)throw new InvalidOperationException("Joint mode requires the stock 1873-row bank.");
            text.Append(",\"actors\":[");
            for(int slot=0;slot<ActorCount;slot++)
            {
                if(slot!=0)text.Append(',');
                text.Append("{\"actor_key\":").Append(C2MaterialProfile.Json(ActorKeys[slot]));
                text.Append(",\"wire_start\":").Append((slot*originalNodeCount).ToString(CultureInfo.InvariantCulture));
                text.Append(",\"wire_count\":").Append(originalNodeCount.ToString(CultureInfo.InvariantCulture));
                text.Append(",\"region_start\":").Append((slot*RegionsPerActor).ToString(CultureInfo.InvariantCulture));
                text.Append(",\"region_count\":2}");
            }
            text.Append("],\"material_profile_node_count\":").Append(originalNodeCount.ToString(CultureInfo.InvariantCulture));
            text.Append(",\"material_profile_repeat\":2");
        }
    }
}
