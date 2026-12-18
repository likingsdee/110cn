using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalWatcherEquipmentCatalog(PvfResourceProvider resources,LocalOculusBossEquipmentCatalog equipment):ILocalWatcherEquipmentCatalog
{
    private string? _hash;
    public string Hash=>_hash??throw new InvalidOperationException("Watcher equipment is not prepared");
    public int Prepare()
    {
        if(_hash is not null&&_endGuideHash is not null)return equipment.Prepare();
        int count=equipment.Prepare();string table=resources.ReadText("etc/helldropepicitemtable.etc",1048576);
        ImmutableArray<int> Pool(int area,int pool)
        {
            var body=Regex.Matches(table,@"\[drop area\]\s*(\d+)(.*?)\[/drop area\]",RegexOptions.Singleline).Cast<Match>()
                .Single(m=>m.Groups[1].Value==area.ToString(CultureInfo.InvariantCulture)).Groups[2].Value;
            return LocalGameplayResourceText.Blocks(body,"drop epic item list").Select(LocalGameplayResourceText.Integers)
                .Single(values=>values.Length>0&&values[0]==pool).RemoveAt(0);
        }
        var epic=Pool(78,2);var nativeMythic=Pool(120,2);var sharedMythic=Pool(78,3);
        bool epicShapeValid=resources.BudgetPolicy.IsClient110
            ? epic.Length is >=2 and <=16384&&epic.Length%2==0
            : epic.Length==198*2;
        if(!epicShapeValid||nativeMythic.Length!=35*2||!nativeMythic.SequenceEqual(sharedMythic)
            ||count!=(epic.Length+nativeMythic.Length)/2
            ||epic.Chunk(2).Concat(nativeMythic.Chunk(2)).Any(row=>row[0]<=0||row[1]<=0)
            ||resources.BudgetPolicy.IsClient110&&epic.Chunk(2).Select(row=>row[0]).Distinct().Count()!=epic.Length/2)
            throw new InvalidDataException("Watcher shared equipment bridge differs from its approved weighted pools");
        var monsters=resources.ReadIndex("monster",1048576);var monsterHashes=new List<string>();
        foreach(uint code in new uint[]{109013261,109013271})
        {
            string path=monsters.Entries[code],script=resources.ReadText(path,1048576);
            if(Regex.IsMatch(LocalGameplayResourceText.Section(script,"drop restriction"),@"`item`",RegexOptions.IgnoreCase))
                throw new InvalidDataException("Watcher selected intruder forbids its item reward");
            monsterHashes.Add(resources.Probe(path).Sha256);
        }
        _hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(LocalWatcherRules.Policy+"\n"+equipment.Hash+"\n"
            +resources.Probe("etc/helldropepicitemtable.etc").Sha256+"\n"+string.Join(',',epic)+"\n"+string.Join(',',nativeMythic)+"\n"+string.Join('\n',monsterHashes))));
        PrepareEndGuide(table);
        return count;
    }

    public LocalWatcherReward Plan(LocalWatcherResources source,uint seed)=>Plan(source,seed,null);
    public LocalWatcherReward Plan(LocalWatcherResources source,uint seed,bool prionBoost)=>Plan(source,seed,null,prionBoost);
    internal LocalWatcherReward Plan(LocalWatcherResources source,uint seed,Func<uint,uint>? random,bool prionBoost=false)
    {
        if(source.EndGuide&&prionBoost)throw new InvalidDataException("Prion potion cannot boost Terminal Guide");
        if(source.EndGuide)return PlanEndGuide(source,seed,random);
        uint epic=LocalWatcherRules.EpicWeight*(prionBoost?2u:1u);
        LocalWatcherRules.Validate(source,new(LocalWatcherRules.Policy,Hash,source.Hash,epic+LocalWatcherRules.MythicWeight,null,null){PrionBoost=prionBoost});
        uint sequence=0;
        uint Next(uint bound)
        {
            if(bound==0)throw new InvalidDataException("Watcher selection has an empty bound");
            if(random is not null){uint choice=random(bound);return choice<bound?choice:throw new InvalidDataException("Watcher selector exceeds its bound");}
            ulong limit=(1UL<<32)/bound*bound;
            for(int attempt=0;attempt<64;attempt++)
            {
                uint value=BinaryPrimitives.ReadUInt32LittleEndian(SHA256.HashData(Encoding.UTF8.GetBytes(Hash+"\n"+source.Hash+"\n"
                    +seed.ToString(CultureInfo.InvariantCulture)+"\n"+sequence+"\n"+attempt)));
                if(value<limit){sequence++;return value%bound;}
            }
            throw new InvalidDataException("Watcher rejection sampler exceeded its bounded budget");
        }
        uint outcome=Next(LocalWatcherRules.Denominator);
        var intrusion=outcome<epic?source.Intruders[0]
            :outcome<epic+LocalWatcherRules.MythicWeight?source.Intruders[1]:null;
        LocalOculusBossEquipmentPlan? selected=null;
        if(intrusion is not null)
        {
            bool first=true;
            selected=equipment.Plan(new Guid(unchecked((int)seed),0,0,new byte[8]),402,bound=>
            {
                if(first){first=false;return intrusion.Code==109013271?0U:LocalOculusBossEquipmentRules.ReferenceMythic;}
                return Next(bound);
            });
        }
        var result=new LocalWatcherReward(LocalWatcherRules.Policy,Hash,source.Hash,outcome,intrusion,selected){PrionBoost=prionBoost};
        LocalWatcherRules.Validate(source,result);return result;
    }
}
