using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Frozen Hope mission, equipment and clear-card resources. All draws use the stable run/actor identity.</summary>
public sealed class LocalOperationHopeRewardCatalog(PvfResourceProvider resources,LocalPvfItemTemplates items) : ILocalOperationHopeRewardCatalog
{
    private const string Info="etc/dungeonetc/operationhopedungeoninfo.etc",Pools="etc/operationhopedroplist.etc",Excluded="etc/operationhopedroplist_exclude.etc";
    private sealed record Snapshot(ImmutableArray<uint> All,ImmutableDictionary<(byte,byte),ImmutableHashSet<uint>> ByGrow,
        ImmutableDictionary<uint,LocalItemTemplate> Templates,ImmutableArray<LocalDungeonClearRewardSource.RewardItem> Materials,
        uint BonusWeight,uint SealingChance,uint SealedItem,uint SealedCount,string Hash);
    private Snapshot? _prepared;
    private Snapshot Prepared=>_prepared??throw new InvalidOperationException("Operation Hope rewards have not been prepared");
    public string Hash=>Prepared.Hash;

    public static ImmutableArray<LocalOperationHopeMissionRow> ReadMissions(PvfResourceProvider resources,ImmutableArray<ushort> missions)
    {
        if(missions.IsDefaultOrEmpty||missions.Length>32||missions.Distinct().Count()!=missions.Length)
            throw new InvalidDataException("Operation Hope mission list is missing or duplicated");
        int listBudget=resources.BudgetPolicy.MaxListBytes;
        int scriptBudget=resources.BudgetPolicy.MaxScriptBytes;
        var index=resources.ReadIndex("quest",listBudget);
        var rows=ImmutableArray.CreateBuilder<LocalOperationHopeMissionRow>();
        foreach(ushort id in missions)
        {
            if(!index.Entries.TryGetValue(id,out var path))throw new InvalidDataException($"Operation Hope mission {id} is missing");
            string text=resources.ReadText(path,scriptBudget);
            string Tag(string field)=>LocalGameplayResourceText.Tag(LocalGameplayResourceText.Section(text,field));
            var target=Numbers(text,"int data");var reward=Numbers(text,"reward int data");
            if(Tag("grade")!="op hope mission"||Tag("type")!="hunt monster"||Tag("reward type")!="operation hope"
                ||target.Length!=4||target[0]!=8523||target[1]!=-1||target[2]<=0||target[3]!=1
                ||reward.Length!=2||reward[0]<=0||reward[1]<=0)
                throw new InvalidDataException($"Unsupported Operation Hope mission {id}");
            rows.Add(new(id,(uint)target[2],(uint)reward[0],(uint)reward[1],resources.Probe(path).Sha256));
        }
        return rows.ToImmutable();
    }

    private static ImmutableArray<int> Numbers(string text,string name)
        =>LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(text,name));

    public int Prepare()
    {
        if(_prepared is not null)return _prepared.Templates.Count;
        bool isClient110=resources.BudgetPolicy.IsClient110;
        int listBudget=resources.BudgetPolicy.MaxListBytes;
        int scriptBudget=resources.BudgetPolicy.MaxScriptBytes;
        byte maxJobId=resources.BudgetPolicy.MaxJobId;
        string info=resources.ReadText(Info,scriptBudget),pools=resources.ReadText(Pools,scriptBudget);
        var excluded=Numbers(resources.ReadText(Excluded,scriptBudget),"exclude list").ToImmutableHashSet();
        var byGrow=ImmutableDictionary.CreateBuilder<(byte,byte),ImmutableHashSet<uint>>();
        foreach(string block in LocalGameplayResourceText.Blocks(pools,"operation hope grow type"))
        {
            var row=LocalGameplayResourceText.Integers(block);
            if(row.Length<2||row[0]<0||row[0]>maxJobId||row[1] is <0 or >15||row.Skip(2).Any(id=>id<=0))
                throw new InvalidDataException("Operation Hope equipment pool is invalid");
            byGrow.Add(((byte)row[0],(byte)row[1]),row.Skip(2).Where(id=>!excluded.Contains(id)).Select(id=>(uint)id).ToImmutableHashSet());
        }
        var gear=byGrow.Values.SelectMany(row=>row).Distinct().Order().ToImmutableArray();
        var sealedItem=Numbers(pools,"operation hope sealing item");
        int bonus=LocalGameplayResourceText.Scalar(info,"current job bonus drop",0);
        int chance=LocalGameplayResourceText.Scalar(info,"result box sealing item prob",-1);
        if(gear.IsEmpty||sealedItem.Length!=2||sealedItem.Any(value=>value<=0)||bonus<1||chance is <0 or >10000)
            throw new InvalidDataException("Operation Hope equipment reward selection is invalid");
        var clear=LocalDungeonClearRewardSource.Prepare(resources).Native;
        var materials=clear.DungeonIndexRewardRates.Where(row=>row.DungeonIndex==8523&&row.Variant==0)
            .SelectMany(row=>row.Items).ToImmutableArray();
        if(materials.IsEmpty||materials.Any(row=>row.Quantity==0||row.Weight==0)||materials.Sum(row=>(long)row.Weight)!=10000)
            throw new InvalidDataException("Operation Hope clear reward weights are invalid");
        var missions=ReadMissions(resources,Numbers(info,"mission info list").Select(id=>checked((ushort)id)).ToImmutableArray());
        var ids=gear.Concat(materials.Select(row=>row.Item)).Concat(missions.Select(m=>m.Material)).Append((uint)sealedItem[0]).Distinct().ToArray();
        items.Prepare(ids);
        var templates=ImmutableDictionary.CreateBuilder<uint,LocalItemTemplate>();
        var stack=resources.ReadIndex("stackable",listBudget);
        var gearSet=gear.ToHashSet();
        var skippedGear=new HashSet<uint>();
        foreach(uint id in ids)
        {
            var template=items.Get(id);
            if(template is null)
            {
                if(!stack.Entries.TryGetValue(id,out var path))
                {
                    if(isClient110&&gearSet.Contains(id))
                    {
                        // 110CN adds Archer (job 16) swap gear whose [usable job] may not yet have an ordinary template.
                        skippedGear.Add(id);
                        continue;
                    }
                    throw new InvalidDataException($"Hope gear {id} has no supported template");
                }
                template=LocalGhentSpecialRewardCatalog.ParseTemplate(id,false,resources.ReadText(path,scriptBudget),resources.Probe(path).Sha256,null);
            }
            templates.Add(id,template);
        }
        if(skippedGear.Count>0)
        {
            gear=gear.Where(id=>!skippedGear.Contains(id)).ToImmutableArray();
            if(gear.IsEmpty)throw new InvalidDataException("Operation Hope equipment reward selection is invalid");
            foreach(var key in byGrow.Keys.ToArray())
                byGrow[key]=byGrow[key].Except(skippedGear);
        }
        items.RegisterGiftTemplates(templates.Values.Where(row=>items.Get(row.TemplateId) is null));
        string identity=string.Join("\n",new[]{LocalOperationHopeMission.CardPolicy,resources.Probe(Info).Sha256,resources.Probe(Pools).Sha256,
            resources.Probe(Excluded).Sha256,clear.Hash}.Concat(missions.Select(m=>m.SourceHash)).Concat(templates.Values.OrderBy(t=>t.TemplateId).Select(t=>t.ResourceHash)));
        _prepared=new(gear,byGrow.ToImmutable(),templates.ToImmutable(),materials,(uint)bonus,(uint)chance,(uint)sealedItem[0],(uint)sealedItem[1],
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity))));
        return templates.Count;
    }

    private static LocalItemTemplate Gear(Snapshot source,LocalCharacter character,LocalDungeonDropCatalog.StableDraw draw)
    {
        var own=source.ByGrow.GetValueOrDefault((character.Job,(byte)(character.Gameplay.Progression.GrowType&15)));
        var total=(ulong)source.All.Length+(ulong)(own?.Count??0)*(source.BonusWeight-1);
        ulong selected=draw.Next(total);
        foreach(uint id in source.All)
        {
            uint weight=own?.Contains(id)==true?source.BonusWeight:1;
            if(selected<weight)return source.Templates[id];
            selected-=weight;
        }
        throw new InvalidDataException("Operation Hope gear weights are inconsistent");
    }

    public LocalDungeonCardRewardPlan PlanCard(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run)
    {
        if(!run.Current(account)||!assets.Current(account)||run.Definition?.OperationHope is null||run.Definition.Id!=8523
            ||!run.DungeonCleared||run.Phase!=LocalDungeonPhase.Ready||run.Death is not null||account.Selected is not {} character)
            throw new InvalidDataException("Operation Hope reward requires its current committed clear");
        var source=Prepared;
        var draw=new LocalDungeonDropCatalog.StableDraw(run.Seed,run.RunId,0,new(8523,0,0),source.Hash);
        var result=ImmutableArray.CreateBuilder<LocalDungeonPaidCardItemReward>();
        void Add(LocalItemTemplate template,uint count)
        {
            bool stack=template.Kind==LocalItemKind.Stackable;
            var grant=LocalGiftBoxRules.Grant(template,count,DateTimeOffset.UnixEpoch,stack?null:checked((uint)draw.Next(999_999_998)+1));
            result.Add(new(template,grant.Attributes,grant.Raw119,ImmutableArray<byte>.Empty){StackCount=stack?count:null});
        }
        Add(Gear(source,character,draw),1);
        ulong value=draw.Next(10000);
        foreach(var row in source.Materials)
        {
            if(value<row.Weight){Add(source.Templates[row.Item],row.Quantity);break;}
            value-=row.Weight;
        }
        if(draw.Next(10000)<source.SealingChance)Add(source.Templates[source.SealedItem],source.SealedCount);
        if(LocalOperationHopeMission.ClearedMission(account,assets,run) is {} mission)
            Add(source.Templates[mission.Material],mission.Quantity);
        var card=new LocalDungeonCardRewardPlan(LocalOperationHopeMission.CardPolicy,source.Hash,0,result.ToImmutable());
        LocalDungeonSettlementRules.ValidateFreePlan(card);
        return card;
    }

    public ImmutableArray<LocalDungeonDropReward> PlanGround(LocalDungeonState run,ushort actor,LocalDungeonMonster monster,LocalCharacter character)
    {
        if(!LocalOperationHopeMission.GroundEligible(run,monster))return [];
        var source=Prepared;
        var draw=new LocalDungeonDropCatalog.StableDraw(run.Seed,run.RunId,actor,monster,source.Hash);
        var rewards=ImmutableArray.CreateBuilder<LocalDungeonDropReward>();
        int count=monster.Code==LocalOperationHopeMission.HiddenMonster?2:1;
        for(int i=0;i<count;i++)
        {
            var gear=Gear(source,character,draw);
            rewards.Add(new(0,gear,checked((uint)draw.Next(999_999_998)+1),gear.MaximumDurability));
        }
        return rewards.ToImmutable();
    }
}
