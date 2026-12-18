using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>The resource's surprise card replaces the ordinary paid plan only on
/// its own successful draw. Ground smart drops and daily free cards have separate rules.</summary>
public sealed class LocalGhentPremiumCardRewardCatalog(PvfResourceProvider? resources,LocalPvfItemTemplates? items,
    ILocalDungeonPaidCardRewardCatalog ordinary,bool challengeOnly=false) : ILocalDungeonPaidCardRewardCatalog
{
    public const string Policy="LocalGhentResourcePremium/v1";
    public const string MemoryLandPolicy="LocalMemoryLandResourcePremium/v1";
    public const string MineOfAbyssPolicy="LocalMineOfAbyssResourcePremium/v1";
    public const string CryptOfPainPolicy="LocalCryptOfPainResourcePremium/v1";
    public const string DarkTemplePolicy="LocalDarkTempleResourcePremium/v1";
    public const string ChallengePolicyPrefix="LocalFarmingChallengeResourcePremium/v1";
    private static string PolicyFor(uint dungeon)=>LocalDungeonSpecialRewardRules.CounterDungeon(dungeon) switch
    {
        LocalDungeonSpecialRewardRules.Ghent=>Policy,LocalDungeonSpecialRewardRules.MemoryLand=>MemoryLandPolicy,
        LocalDungeonSpecialRewardRules.MineOfAbyss=>MineOfAbyssPolicy,LocalDungeonSpecialRewardRules.CryptOfPain=>CryptOfPainPolicy,
        LocalDungeonSpecialRewardRules.DarkTemple=>DarkTemplePolicy,_=>throw new InvalidDataException("Unsupported premium dungeon")
    };
    private static string ChallengePolicy(uint dungeon,ushort stage)
        =>$"{ChallengePolicyPrefix}/{dungeon}/{stage}";
    private sealed record Choice(uint Count,uint Weight)
    {
        public uint Id {get;init;}=10312874;
    }
    private sealed record Snapshot(string Hash,uint Chance,uint Cost,ImmutableDictionary<uint,LocalItemTemplate> Templates,
        ImmutableArray<Choice> Choices,ImmutableDictionary<byte,LocalDungeonDefinition> Definitions);
    private ImmutableDictionary<uint,Snapshot> _snapshots=ImmutableDictionary<uint,Snapshot>.Empty;
    private ImmutableDictionary<(uint Dungeon,ushort Stage),Snapshot> _challengeSnapshots=ImmutableDictionary<(uint,ushort),Snapshot>.Empty;
    private Snapshot? _snapshot=>_snapshots.GetValueOrDefault(LocalDungeonSpecialRewardRules.Ghent);
    public string Hash=>_snapshot?.Hash??ordinary.Hash;
    public uint Chance=>_snapshot?.Chance??0;
    public uint Cost=>_snapshot?.Cost??0;
    public uint MemoryLandCost=>_snapshots.GetValueOrDefault(LocalDungeonSpecialRewardRules.MemoryLand)?.Cost??0;
    internal ImmutableArray<(uint Count,uint Weight)> Weights=>_snapshot?.Choices.Select(row=>(row.Count,row.Weight)).ToImmutableArray()??[];
    internal ImmutableArray<(uint Id,uint Count,uint Weight)> WeightsFor(uint dungeon)
        =>_snapshots[dungeon].Choices.Select(row=>(row.Id,row.Count,row.Weight)).ToImmutableArray();

    public int Prepare(IEnumerable<LocalDungeonDefinition> definitions)
    {
        var all=definitions.ToImmutableArray();
        var sources=ImmutableDictionary.CreateBuilder<uint,Snapshot>();
        var challengeSources=ImmutableDictionary.CreateBuilder<(uint,ushort),Snapshot>();
        if(challengeOnly)
        {
            foreach(uint dungeon in all.Select(definition=>definition.Id).Where(LocalFarmingDungeonRules.Challenge).Distinct().Order())
            foreach(ushort stage in all.Where(definition=>definition.Id==dungeon)
                .SelectMany(definition=>definition.ChallengeStages.IsEmpty?new[]{definition.ChallengeStage}:definition.ChallengeStages.ToArray())
                .Where(stage=>stage!=0).Distinct().Order())
                if(PrepareChallengeDungeon(all,dungeon,stage) is {} source)challengeSources.Add((dungeon,stage),source);
        }
        else foreach(uint dungeon in all.Select(definition=>definition.Id).Where(LocalDungeonSpecialRewardRules.Supported).Distinct().Order())
            if(PrepareDungeon(all,dungeon) is {} source)sources.Add(dungeon,source);
        var templates=sources.Values.SelectMany(source=>source.Templates.Values)
            .Concat(challengeSources.Values.SelectMany(source=>source.Templates.Values))
            .DistinctBy(template=>template.TemplateId).ToArray();
        if(templates.Length==0)throw new InvalidDataException("Premium card source produced no reward templates");
        items!.Prepare(templates.Select(template=>template.TemplateId));
        items.RegisterGiftTemplates(templates);
        _snapshots=sources.ToImmutable();_challengeSnapshots=challengeSources.ToImmutable();return templates.Length;
    }
    private Snapshot? PrepareDungeon(ImmutableArray<LocalDungeonDefinition> definitions,uint dungeon)
    {
        var prepared=definitions.Where(row=>row.Id==dungeon).ToImmutableArray();
        if(prepared.IsEmpty)return null;
        var provider=resources??throw new InvalidOperationException("Premium resources are absent");
        string special=provider.ReadText("etc/dungeonspecialreward.etc",1024*1024);
        var row=PremiumRow(special,dungeon);var index=provider.ReadCommerceIndex("stackable");
        string booster=provider.ReadText(index.Entries[row.Container],1024*1024);
        var choices=BoosterRows(booster,dungeon);
        LocalItemTemplate Read(uint id)
        {
            string path=index.Entries[id],text=provider.ReadText(path,1024*1024);
            return LocalPvfGiftItemTemplates.Parse(id,false,text,provider.Probe(path).Sha256,null);
        }
        var templates=choices.Choices.Select(choice=>choice.Id).Distinct().Select(Read).ToImmutableDictionary(template=>template.TemplateId);
        return Create(special,booster,templates,prepared,dungeon);
    }
    private Snapshot? PrepareChallengeDungeon(ImmutableArray<LocalDungeonDefinition> definitions,uint dungeon,ushort stage)
    {
        var prepared=definitions.Where(row=>row.Id==dungeon).ToImmutableArray();
        if(prepared.IsEmpty)return null;
        var provider=resources??throw new InvalidOperationException("Premium resources are absent");
        string special=provider.ReadText("etc/dungeonspecialreward.etc",1024*1024);
        var row=ChallengePremiumRow(special,dungeon,stage);
        var stackable=provider.ReadCommerceIndex("stackable").Entries;
        var equipment=provider.ReadCommerceIndex("equipment").Entries;
        string booster=provider.ReadText(stackable[row.Container],1024*1024);
        var choices=BoosterRows(booster,dungeon,challenge:true);
        LocalItemTemplate Read(uint id)
        {
            bool isEquipment=equipment.TryGetValue(id,out string? path);
            if(!isEquipment&&!stackable.TryGetValue(id,out path))
                throw new InvalidDataException("Challenge premium reward template is absent: "+id);
            string text=provider.ReadText(path!,1024*1024);
            return LocalPvfGiftItemTemplates.Parse(id,isEquipment,text,provider.Probe(path!).Sha256,null);
        }
        var templates=choices.Choices.Select(choice=>choice.Id).Distinct().Select(Read).ToImmutableDictionary(template=>template.TemplateId);
        return Create(special,booster,templates,prepared,dungeon,stage,row);
    }
    internal static LocalGhentPremiumCardRewardCatalog Parse(string special,string booster,LocalItemTemplate template,
        IEnumerable<LocalDungeonDefinition> definitions,ILocalDungeonPaidCardRewardCatalog ordinary)
        =>Parse(special,booster,[template],definitions,ordinary,LocalDungeonSpecialRewardRules.Ghent);
    internal static LocalGhentPremiumCardRewardCatalog Parse(string special,string booster,IEnumerable<LocalItemTemplate> templates,
        IEnumerable<LocalDungeonDefinition> definitions,ILocalDungeonPaidCardRewardCatalog ordinary,uint dungeon)
    {
        var rows=templates.Take(257).ToArray();
        if(rows.Length is 0 or >256||rows.Any(template=>template is null)||rows.Select(template=>template.TemplateId).Distinct().Count()!=rows.Length)
            throw new InvalidDataException("Premium templates are absent, repeated or unbounded");
        return new(null,null,ordinary){_snapshots=ImmutableDictionary<uint,Snapshot>.Empty.Add(dungeon,
            Create(special,booster,rows.ToImmutableDictionary(template=>template.TemplateId),definitions.ToImmutableArray(),dungeon))};
    }
    internal static LocalGhentPremiumCardRewardCatalog ParseChallenge(string special,string booster,IEnumerable<LocalItemTemplate> templates,
        IEnumerable<LocalDungeonDefinition> definitions,ILocalDungeonPaidCardRewardCatalog ordinary,uint dungeon,ushort stage)
    {
        var rows=templates.Take(257).ToArray();
        if(rows.Length is 0 or >256||rows.Any(template=>template is null)||rows.Select(template=>template.TemplateId).Distinct().Count()!=rows.Length)
            throw new InvalidDataException("Premium challenge templates are absent, repeated or unbounded");
        var snapshot=Create(special,booster,rows.ToImmutableDictionary(template=>template.TemplateId),definitions.ToImmutableArray(),
            dungeon,stage,ChallengePremiumRow(special,dungeon,stage));
        return new LocalGhentPremiumCardRewardCatalog(null,null,ordinary,true)
            {_challengeSnapshots=ImmutableDictionary<(uint,ushort),Snapshot>.Empty.Add((dungeon,stage),snapshot)};
    }

    public LocalDungeonPaidCardRewardPlan Plan(LocalDungeonState run,uint weightedKills)=>PlanCore(run,weightedKills,null,null);
    public LocalDungeonPaidCardRewardPlan Plan(LocalDungeonState run,uint weightedKills,LocalCharacter character,ILocalDungeonLuckPolicy? luck)
        =>PlanCore(run,weightedKills,character,luck);
    private LocalDungeonPaidCardRewardPlan PlanCore(LocalDungeonState run,uint weightedKills,LocalCharacter? character,ILocalDungeonLuckPolicy? luck)
    {
        LocalDungeonPaidCardRewardPlan Ordinary()=>character is null?ordinary.Plan(run,weightedKills):ordinary.Plan(run,weightedKills,character,luck);
        if(challengeOnly)
        {
            if(run.Definition is {} challenge&&LocalFarmingDungeonRules.Challenge(challenge.Id))
                return PlanChallenge(run,weightedKills,challenge,Ordinary);
            // This owner prepared challenge sources only. Nonchallenge clears
            // use the ordinary catalog; do not consult an unprepared premium
            // map or silently enable the event-gated ordinary premium branch.
            return Ordinary();
        }
        if(run.Definition is not {} current||!LocalDungeonSpecialRewardRules.Supported(current.Id))return Ordinary();
        string policy=PolicyFor(current.Id);
        var source=_snapshots.GetValueOrDefault(current.Id)??throw new InvalidOperationException("Dungeon premium cards must be prepared before listening");
        if(run.RunId==Guid.Empty||run.Phase!=LocalDungeonPhase.Ready||!run.DungeonCleared||weightedKills==0
            ||run.RewardLevel is <1 or >100||run.Definition is not {} definition
            ||!source.Definitions.TryGetValue(definition.MazeIndex,out var prepared)||!prepared.MatchesPreparedVariant(definition)
            ||definition.DisableClearReward||!definition.UsesOrdinaryRewards)
            throw new InvalidDataException("Ghent premium card requires the current cleared prepared run");
        var random=new Draw(run,weightedKills,source.Hash);
        if(!Hit(random.Next(10000),source.Chance))
        {
            var fallback=Ordinary();
            // Even a miss must retain the rule which decided not to create the
            // premium card. The result receipt still freezes the ordinary items.
            string hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source.Hash+"\n"+fallback.ResourceHash)));
            return fallback with {Policy=policy+";ordinary="+fallback.Policy,ResourceHash=hash};
        }
        uint total=checked((uint)source.Choices.Sum(choice=>(long)choice.Weight));
        uint ticket=random.Next(total),count=0,id=0;
        foreach(var choice in source.Choices)
        {
            if(ticket<choice.Weight){count=choice.Count;id=choice.Id;break;}
            ticket-=choice.Weight;
        }
        if(count==0)throw new InvalidDataException("Ghent premium booster draw is incomplete");
        var grant=LocalGiftBoxRules.Grant(source.Templates[id],count,DateTimeOffset.UnixEpoch);
        var item=new LocalDungeonPaidCardItemReward(grant.Template,grant.Attributes,grant.Raw119,[]){StackCount=count};
        var plan=new LocalDungeonPaidCardRewardPlan(policy,source.Hash,source.Cost,0,[item]){Surprise=true};
        LocalDungeonSettlementRules.ValidatePaidPlan(plan);return plan;
    }
    private LocalDungeonPaidCardRewardPlan PlanChallenge(LocalDungeonState run,uint weightedKills,LocalDungeonDefinition definition,Func<LocalDungeonPaidCardRewardPlan> ordinaryPlan)
    {
        var source=_challengeSnapshots.GetValueOrDefault((definition.Id,definition.ChallengeStage))
            ??throw new InvalidOperationException("Challenge premium cards must be prepared before listening");
        if(run.RunId==Guid.Empty||run.Phase!=LocalDungeonPhase.Ready||!run.DungeonCleared||weightedKills==0
            ||run.RewardLevel is <1 or >100||definition.Difficulty!=4||definition.ChallengeStage==0
            ||definition.DisableClearReward||!definition.UsesOrdinaryRewards
            ||!source.Definitions.TryGetValue(definition.MazeIndex,out var prepared)||!prepared.MatchesPreparedVariant(definition))
            throw new InvalidDataException("Challenge premium card requires the current cleared prepared run");
        string policy=ChallengePolicy(definition.Id,definition.ChallengeStage);
        var random=new Draw(run,weightedKills,source.Hash);
        if(!Hit(random.Next(10000),source.Chance))
        {
            var fallback=ordinaryPlan();
            string hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source.Hash+"\n"+fallback.ResourceHash)));
            return fallback with {Policy=policy+";ordinary="+fallback.Policy,ResourceHash=hash};
        }
        uint total=checked((uint)source.Choices.Sum(choice=>(long)choice.Weight));
        uint ticket=random.Next(total),count=0,id=0;
        foreach(var choice in source.Choices)
        {
            if(ticket<choice.Weight){count=choice.Count;id=choice.Id;break;}
            ticket-=choice.Weight;
        }
        if(count==0||!source.Templates.TryGetValue(id,out var template))throw new InvalidDataException("Challenge premium booster draw is incomplete");
        var grant=LocalGiftBoxRules.Grant(template,count,DateTimeOffset.UnixEpoch);
        var item=new LocalDungeonPaidCardItemReward(grant.Template,grant.Attributes,grant.Raw119,[])
            {StackCount=template.Kind==LocalItemKind.Stackable?count:null};
        var plan=new LocalDungeonPaidCardRewardPlan(policy,source.Hash,source.Cost,0,[item]){Surprise=true};
        LocalDungeonSettlementRules.ValidatePaidPlan(plan);return plan;
    }
    internal static bool Hit(uint ticket,uint chance)
    {
        if(ticket>=10000||chance>10000)throw new InvalidDataException("Premium chance is outside its reference table scale");
        return ticket<chance;
    }
    private static Snapshot Create(string special,string booster,ImmutableDictionary<uint,LocalItemTemplate> templates,
        ImmutableArray<LocalDungeonDefinition> definitions,uint dungeon,ushort challengeStage=0,
        (uint Container,uint Chance,uint Cost)? challengeRow=null)
    {
        var row=challengeStage==0?PremiumRow(special,dungeon):challengeRow??ChallengePremiumRow(special,dungeon,challengeStage);
        var pool=BoosterRows(booster,dungeon,challenge:challengeStage!=0);
        if(templates.Count!=pool.Choices.Select(choice=>choice.Id).Distinct().Count()
            ||definitions.IsDefaultOrEmpty||definitions.Length>16||definitions.Select(definition=>definition.MazeIndex).Distinct().Count()!=definitions.Length
            ||definitions.Any(definition=>definition.Id!=dungeon
                ||definition.DisableClearReward||!definition.UsesOrdinaryRewards))
            throw new InvalidDataException("Ghent premium card requires complete ordinary material and dungeon qualifications");
        foreach(var choice in pool.Choices)
        {
            if(!templates.TryGetValue(choice.Id,out var item))throw new InvalidDataException("Premium reward template is absent");
            bool challengeReward=challengeStage!=0;
            if(item.TemplateId!=choice.Id||!LocalItemRules.ValidTemplate(item)
                ||!challengeReward&&item.Kind!=LocalItemKind.Stackable
                ||challengeReward&&item.Kind is not (LocalItemKind.Stackable or LocalItemKind.Equipment)
                ||item.AccountCommonInventory||item.FateCollection||item.ResourceExpiration is not null||item.RelativeLifetimeSeconds!=0
                ||item.DailyDeletion||item.WeeklyDeletionDay is not null)throw new InvalidDataException("Unsupported premium material lifecycle");
            var grant=LocalGiftBoxRules.Grant(item,choice.Count,DateTimeOffset.UnixEpoch);
            if(challengeReward&&item.Kind!=LocalItemKind.Stackable&&choice.Count!=1)
                throw new InvalidDataException("Challenge premium equipment quantity is not one");
            if(!LocalItemRules.OrdinaryNew(new(Guid.Empty,item,choice.Count,0,item.FirstBagSlot,grant.Attributes,grant.Raw119,
                grant.Detail.IsDefault?[]:grant.Detail)))
                throw new InvalidDataException("Ghent premium reward is not an ordinary supported material");
        }
        // Keep the exact Ghent/Memory v1 source identity for existing frozen plans.
        string templateHashes=dungeon is LocalDungeonSpecialRewardRules.Ghent or LocalDungeonSpecialRewardRules.MemoryLand
            ?templates[pool.Material].ResourceHash+"\n"+(templates.TryGetValue(10312873,out var crystal)?crystal.ResourceHash+"\n":"")
            :string.Join('\n',templates.OrderBy(row=>row.Key).Select(row=>row.Key.ToString(System.Globalization.CultureInfo.InvariantCulture)+"|"+row.Value.ResourceHash))+"\n";
        string dungeonIdentity=dungeon is LocalDungeonSpecialRewardRules.Ghent or LocalDungeonSpecialRewardRules.MemoryLand
            ?"":dungeon.ToString(System.Globalization.CultureInfo.InvariantCulture)+"\n";
        string policy=challengeStage==0?PolicyFor(dungeon):ChallengePolicy(dungeon,challengeStage);
        string identity=challengeStage==0
            ?PolicyFor(dungeon)+"\n"+special+"\n"+booster+"\n"+dungeonIdentity+templateHashes
                +string.Join('\n',definitions.OrderBy(definition=>definition.MazeIndex).Select(definition=>definition.ResourceHash))
            :policy+"\n"+special+"\n"+booster+"\n"+dungeonIdentity+challengeStage+"\n"+row.Container+"\n"+templateHashes
                +string.Join('\n',definitions.OrderBy(definition=>definition.MazeIndex).Select(definition=>definition.ResourceHash));
        return new(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity))),row.Chance,row.Cost,templates,
            pool.Choices,definitions.ToImmutableDictionary(definition=>definition.MazeIndex));
    }
    private static (uint Container,uint Chance,uint Cost) PremiumRow(string text,uint dungeon=LocalDungeonSpecialRewardRules.Ghent)
    {
        var values=Numbers(LocalGameplayResourceText.Section(text,"dungeon premium card reward"));
        if(values.Length==0||values.Length>1024||values.Length%4!=0)
            throw new InvalidDataException("Premium reward table requires complete four-integer rows");
        var rows=values.Chunk(4).Where(row=>row[0]==dungeon).ToArray();
        uint container=LocalDungeonSpecialRewardRules.CounterDungeon(dungeon) switch
        {
            LocalDungeonSpecialRewardRules.Ghent=>10313918,
            LocalDungeonSpecialRewardRules.MineOfAbyss or LocalDungeonSpecialRewardRules.MemoryLand=>10313919,
            LocalDungeonSpecialRewardRules.CryptOfPain or LocalDungeonSpecialRewardRules.DarkTemple=>10313920,
            _=>throw new InvalidDataException("Unsupported premium dungeon")
        };
        if(rows.Length!=1||rows[0][1]!=container||rows[0][2]>10000||rows[0][3]==0)
            throw new InvalidDataException("Ghent premium container chance or price is unsupported");
        return(rows[0][1],rows[0][2],rows[0][3]);
    }
    private static (uint Container,uint Chance,uint Cost) ChallengePremiumRow(string text,uint dungeon,ushort stage)
    {
        var values=Numbers(LocalGameplayResourceText.Section(text,"dungeon premium card reward challenge"));
        if(values.Length==0||values.Length>2048||values.Length%5!=0)
            throw new InvalidDataException("Challenge premium reward table requires complete five-integer rows");
        var rows=values.Chunk(5).Where(row=>row[0]==dungeon&&row[1]==stage).ToArray();
        if(rows.Length!=1||rows[0][2] is 0 or uint.MaxValue||rows[0][3] is 0 or >10000||rows[0][4]==0)
            throw new InvalidDataException("Challenge premium reward row is absent, repeated or outside its native scale");
        return(rows[0][2],rows[0][3],rows[0][4]);
    }
    private static (uint Material,ImmutableArray<Choice> Choices) BoosterRows(string text,uint dungeon=LocalDungeonSpecialRewardRules.Ghent,bool challenge=false)
    {
        if(LocalGameplayResourceText.Section(text,"stackable type").Trim()!="`[booster]` 0")
            throw new InvalidDataException("Ghent premium container must be an ordinary booster");
        string body=LocalGameplayResourceText.Section(text,"booster info");
        var groups=LocalGameplayResourceText.Blocks(body,"etc").ToArray();
        if(groups.Length!=1||!string.IsNullOrWhiteSpace(Regex.Replace(body,@"(?ms)^\[etc\].*?^\[/etc\]","")))
            throw new InvalidDataException("Ghent premium booster requires one unconditional group");
        var values=Numbers(groups[0]);
        if(values.Length<4||values.Length>769||(values.Length-1)%3!=0||values[0]!=1)
            throw new InvalidDataException("Ghent premium booster requires one bounded draw");
        uint material=values[1];var choices=ImmutableArray.CreateBuilder<Choice>();
        for(int at=1;at<values.Length;at+=3)
        {
            uint counter=challenge?0:LocalDungeonSpecialRewardRules.CounterDungeon(dungeon);
            bool supported=challenge?values[at]>2&&values[at]!=uint.MaxValue:counter==LocalDungeonSpecialRewardRules.Ghent?values[at]==10312874
                :counter is LocalDungeonSpecialRewardRules.MineOfAbyss or LocalDungeonSpecialRewardRules.MemoryLand?values[at] is 10312874 or 10312873
                :values[at]>2&&values[at]!=uint.MaxValue;
            if(!supported||values[at+1]==0||values[at+2] is 0 or >1000000)
                throw new InvalidDataException("Ghent premium booster has an unsupported reward or weight");
            choices.Add(new(values[at+2],values[at+1]){Id=values[at]});
        }
        if(choices.Sum(choice=>(long)choice.Weight)>uint.MaxValue)
            throw new InvalidDataException("Premium booster total weight exceeds its supported scale");
        return(material,choices.ToImmutable());
    }
    private static uint[] Numbers(string text)
    {
        var tokens=text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        if(tokens.Any(token=>!uint.TryParse(token,out _)))throw new InvalidDataException("Premium source requires unsigned integer rows");
        return tokens.Select(uint.Parse).ToArray();
    }
    private sealed class Draw
    {
        private readonly byte[] _seed;private uint _counter;
        public Draw(LocalDungeonState run,uint kills,string hash)
            =>_seed=SHA256.HashData(Encoding.UTF8.GetBytes($"{run.RunId:N}\n{run.Seed}\n{kills}\n{hash}"));
        public uint Next(uint upper)
        {
            uint threshold=unchecked(0U-upper)%upper;Span<byte> input=stackalloc byte[36];_seed.CopyTo(input);
            for(int attempt=0;attempt<16;attempt++)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(input[32..],_counter++);
                uint sample=BinaryPrimitives.ReadUInt32LittleEndian(SHA256.HashData(input));
                if(sample>=threshold)return sample%upper;
            }
            throw new InvalidDataException("Ghent premium rejection sampling did not complete");
        }
    }
}
