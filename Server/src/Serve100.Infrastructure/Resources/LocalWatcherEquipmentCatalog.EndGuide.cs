using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalWatcherEquipmentCatalog
{
    private ImmutableDictionary<byte,ImmutableArray<LocalItemTemplate?>> _raid=ImmutableDictionary<byte,ImmutableArray<LocalItemTemplate?>>.Empty;
    private string? _endGuideHash;
    public string SourceHash(LocalWatcherResources source)=>source.EndGuide
        ?_endGuideHash??throw new InvalidOperationException("Terminal Guide rewards are not prepared"):Hash;
    private void PrepareEndGuide(string table)
    {
        var area=Regex.Matches(table,@"\[drop area\]\s*(\d+)(.*?)\[/drop area\]",RegexOptions.Singleline)
            .Cast<Match>().Single(m=>m.Groups[1].Value=="120").Groups[2].Value;
        var pools=LocalGameplayResourceText.Blocks(area,"drop epic item list").Select(LocalGameplayResourceText.Integers).ToArray();
        var text=new CommerceResourceTexts(resources);var source=new StringBuilder(LocalWatcherRules.EndGuidePolicy).Append('\n').Append(Hash);
        var all=Enumerable.Range(3,5).SelectMany(i=>LocalWatcherRules.RaidItems((byte)i)).Distinct().ToArray();
        equipment.Items.Prepare(all);
        var result=ImmutableDictionary.CreateBuilder<byte,ImmutableArray<LocalItemTemplate?>>();
        foreach(byte group in new byte[]{3,4,5,6,7})
        {
            var ids=LocalWatcherRules.RaidItems(group);var rows=pools.Single(v=>v[0]==group).RemoveAt(0);
            if(!rows.SequenceEqual(ids.SelectMany(id=>new[]{checked((int)id),12500})))throw new InvalidDataException("Terminal Guide raid pool source differs");
            var templates=ImmutableArray.CreateBuilder<LocalItemTemplate?>();
            foreach(uint id in ids)
            {
                string path=text.Resolve(id==10316033?"stackable":"equipment",id),definition=text.Text(path);
                var template=equipment.Items.Get(id);
                if(template is null)
                {
                    try{template=LocalGhentSpecialRewardCatalog.ParseTemplate(id,id!=10316033,definition,text.Hash(path),LocalPvfItemTemplates.HasQualificationField(definition)?text.WeaponRequirementTokens(path):null);}
                    catch(InvalidDataException){/* Preserve the unavailable interval; never reselect. */}
                    if(template is not null)equipment.Items.RegisterGiftTemplates([template]);
                }
                if(template is not null&&(id==10316033?template.Kind!=LocalItemKind.Stackable:template.Kind!=LocalItemKind.Equipment||template.MinimumLevel!=100))
                    throw new InvalidDataException("Terminal Guide source is not its supported material or level100 equipment");
                templates.Add(template);source.Append('\n').Append(group).Append(':').Append(id).Append(':').Append(text.Hash(path)).Append(':').Append(template is null?"unavailable":"ready");
            }
            result.Add(group,templates.ToImmutable());
        }
        var monsters=resources.ReadIndex("monster",1048576);
        foreach(uint id in LocalWatcherRules.EndGuideIntruders.Select(i=>i.Code).Append(LocalWatcherRules.EndGuideGuardian))
        {
            string p=monsters.Entries[id],script=resources.ReadText(p,1048576);
            if(Regex.IsMatch(LocalGameplayResourceText.Section(script,"drop restriction"),@"`item`",RegexOptions.IgnoreCase))
                throw new InvalidDataException("Terminal Guide reward monster forbids items");
            source.Append('\n').Append(id).Append(':').Append(resources.Probe(p).Sha256);
        }
        _raid=result.ToImmutable();_endGuideHash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source.ToString())));
    }
    private LocalWatcherReward PlanEndGuide(LocalWatcherResources source,uint seed,Func<uint,uint>? random)
    {
        string hash=SourceHash(source);uint sequence=0;
        uint Next(uint bound)
        {
            if(bound==0)throw new InvalidDataException("Terminal Guide draw has an empty bound");
            if(random is not null){uint draw=random(bound);return draw<bound?draw:throw new InvalidDataException("Terminal Guide draw exceeds its bound");}
            ulong limit=(1UL<<32)/bound*bound;
            for(int attempt=0;attempt<64;attempt++)
            {
                uint value=BinaryPrimitives.ReadUInt32LittleEndian(SHA256.HashData(Encoding.UTF8.GetBytes(FormattableString.Invariant($"{hash}\n{source.Hash}\n{seed}\n{sequence}\n{attempt}"))));
                if(value<limit){sequence++;return value%bound;}
            }
            throw new InvalidDataException("Terminal Guide sampling exhausted its bounded attempts");
        }
        uint outcome=Next(LocalWatcherRules.Denominator);var intruder=LocalWatcherRules.EndGuideIntrusion(outcome);
        LocalOculusBossEquipmentPlan Equipment(bool mythic)
        {
            bool first=true;return equipment.Plan(new Guid(unchecked((int)seed),0,0,new byte[8]),402,bound=>
                {if(first){first=false;return mythic?0:LocalOculusBossEquipmentRules.ReferenceMythic;}return Next(bound);});
        }
        var guaranteed=Equipment(false);LocalOculusBossEquipmentPlan? mythology=null;LocalWatcherRaidReward? raid=null;
        if(intruder?.Code==109013271)mythology=Equipment(true);
        else if(intruder is not null)
        {
            byte group=LocalWatcherRules.RaidGroup(intruder.Code);uint draw=Next(50000),index=draw/12500;
            var item=_raid[group][(int)index]??throw new InvalidDataException("Terminal Guide selected raid item is unavailable");
            var reward=item.Kind==LocalItemKind.Stackable?new LocalDungeonDropReward(0,item,0,0){StackCount=1,PvfDungeonReward=item.PvfGiftItem}
                :new LocalDungeonDropReward(0,item,Next(999999998)+1,item.MaximumDurability);
            raid=new(group,50000,draw,index*12500,12500,reward);
        }
        var plan=new LocalWatcherReward(LocalWatcherRules.EndGuidePolicy,hash,source.Hash,outcome,intruder,mythology){Guaranteed=guaranteed,Raid=raid};
        LocalWatcherRules.Validate(source,plan);return plan;
    }
}
