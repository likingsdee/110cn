using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalGuildDungeonSnapshot(LocalGuildSnapshot Guild,LocalGuildProgressState Progress);
public sealed record LocalGuildDungeonEntryProof(string Policy,Guid Owner,long Epoch,ushort CharacterId,uint GuildId,Guid RunId,
    int Gate,ushort SourceTown,ushort SourceArea,uint Dungeon,byte Maze,byte Difficulty,uint Seed,string ResourceHash,string RulesHash,
    LocalDungeonEnterCommand Request);
public sealed record LocalGuildDungeonEntryPlan(LocalGuildSnapshot Guild,LocalGuildProgressState Progress,
    LocalGuildDungeonResources Resources,LocalGuildDungeonEntryProof Entry)
{public LocalDungeonState Run {get;init;}=LocalDungeonState.Empty;}
public sealed record LocalGuildDungeonClearProof(string Policy,LocalGuildDungeonEntryProof Entry,LocalDungeonSettlementReceiptInput Settlement,
    uint PreviousGauge,uint Gauge,LocalGuildDungeonReward Reward,int ContributionMonth,uint GuildPoints);
public sealed record LocalGuildDungeonClearPlan(LocalGuildSnapshot Guild,LocalGuildProgressState Before,LocalGuildProgressState Progress,
    LocalGuildDungeonResources Resources,LocalGuildDungeonClearProof Clear)
{public LocalDungeonState Run {get;init;}=LocalDungeonState.Empty;}
public sealed record LocalGuildDungeonSettlementReward(LocalGuildDungeonClearProof Clear,LocalItemTemplate Template);
public sealed record LocalGuildDungeonRebasedClear(LocalGuildDungeonClearPlan Plan,LocalAssetsSnapshot Assets,
    LocalDungeonSettlementReceiptResult Result);
public interface ILocalGuildDungeonStore:ILocalGuildStore
{
    ValueTask<LocalGuildDungeonSnapshot> ReadGuildDungeonAsync(LocalAccountSnapshot expected,CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareGuildDungeonEntryAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalCharacter nextCharacter,LocalAssetsSnapshot next,LocalGuildDungeonEntryPlan plan,CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareGuildDungeonClearAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalCharacter nextCharacter,LocalAssetsSnapshot next,LocalGuildDungeonClearPlan plan,CancellationToken token);
}
public static class LocalGuildDungeonProgressRules
{
    public static string EntryKey(Guid run)=>$"guild-dungeon-entry:v1:{run:N}";
    public static string ClearKey(Guid run)=>$"guild-dungeon-clear:v1:{run:N}";
    public static LocalRewardReceipt EntryReceipt(LocalGuildDungeonEntryPlan plan)=>new(EntryKey(plan.Entry.RunId),JsonSerializer.Serialize(plan.Entry),"admitted");
    public static LocalRewardReceipt ClearReceipt(LocalGuildDungeonClearPlan plan)=>new(ClearKey(plan.Clear.Entry.RunId),JsonSerializer.Serialize(plan.Clear),"cleared");
    private static LocalGuildDungeonEntryProof Proof(LocalAccountSnapshot account,LocalGuildDungeonResources resources,
        LocalDungeonState run,LocalDungeonEnterCommand request,bool requireLiving=true)
    {
        LocalGuildDungeonRules.Validate(resources);
        if(account.Selected is not {Gameplay.Initialized:true} character||requireLiving&&character.Gameplay.Progression.Hp==0||character.Gameplay.Guild is not {} guild
            ||!run.Current(account)||run.RunId==Guid.Empty||run.Gate!=LocalGuildDungeonRules.Gate||run.Definition is not {} definition
            ||run.Phase is not (LocalDungeonPhase.Loading or LocalDungeonPhase.Ready)||!run.Permissions.Contains(definition.Id)
            ||!resources.Dungeons.Any(d=>d.Id==definition.Id)||character.Level<definition.MinimumLevel||character.Town!=8||character.Area!=2
            ||definition.Difficulty!=2||definition.EntryFatigueCost!=0||definition.RoomFatigueCost!=0||definition.ResourceHash is not {Length:64}
            ||!definition.ResourceHash.All(Uri.IsHexDigit)||request.Dungeon!=definition.Id||request.Difficulty!=2||!request.NormalOptions
            ||request.TrainingOptions||request.QuestHint is not (0 or uint.MaxValue)||request.ChallengeStage!=0)
            throw new InvalidDataException("Guild dungeon admission lacks its current qualified native entrance and full run identity");
        return new(LocalGuildDungeonRules.Policy,account.OwnerGuid,account.Epoch,character.Id,guild.Id,run.RunId,run.Gate,
            character.Town,character.Area,definition.Id,definition.MazeIndex,definition.Difficulty,run.Seed,definition.ResourceHash,resources.Hash,request);
    }
    public static LocalGuildDungeonEntryPlan CreateEntry(LocalAccountSnapshot account,LocalGuildDungeonSnapshot snapshot,
        LocalGuildDungeonResources resources,LocalDungeonState run,LocalDungeonEnterCommand request)
    {
        LocalGuildGrowthRules.RequireMember(account,snapshot.Guild,snapshot.Progress);
        if(run.Phase!=LocalDungeonPhase.Loading)throw new InvalidDataException("Guild dungeon admission must precede loading publication");
        var entry=Proof(account,resources,run,request);
        if(!LocalGuildDungeonRules.Open(resources,snapshot.Progress.DungeonGauges,entry.Dungeon))
            throw new InvalidDataException("Guild dungeon prerequisite is not conquered");
        return new(snapshot.Guild,snapshot.Progress,resources,entry){Run=run};
    }
    public static void ValidateEntry(LocalAccountSnapshot account,LocalGuildDungeonSnapshot snapshot,LocalGuildDungeonEntryPlan plan)
    {
        var expected=CreateEntry(account,snapshot,plan.Resources,plan.Run,plan.Entry.Request);
        if(!LocalGuildLifecycleRules.SameGuild(snapshot.Guild,plan.Guild)||!LocalGuildGrowthRules.Same(snapshot.Progress,plan.Progress)
            ||expected.Entry!=plan.Entry)throw new InvalidDataException("Guild dungeon admission changed under its global owner");
    }
    public static LocalGuildDungeonEntryProof ReadEntry(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run,
        LocalGuildDungeonResources resources)
    {
        if(!assets.Current(account)||!assets.Receipts.TryGetValue(EntryKey(run.RunId),out var receipt)||receipt.Key!=EntryKey(run.RunId)
            ||receipt.Revision<=0||receipt.Revision>assets.Revision||!receipt.Grants.IsDefaultOrEmpty||!receipt.SpecialGrants.IsDefaultOrEmpty||receipt.Result!="admitted")
            throw new InvalidDataException("Guild dungeon run has no committed admission receipt");
        LocalGuildDungeonEntryProof entry;
        try{entry=JsonSerializer.Deserialize<LocalGuildDungeonEntryProof>(receipt.Input)??throw new InvalidDataException("Guild dungeon entry is absent");}
        catch(JsonException error){throw new InvalidDataException("Guild dungeon entry is malformed",error);}
        var expected=Proof(account,resources,run,entry.Request,requireLiving:false);
        if(entry!=expected||receipt.Input!=JsonSerializer.Serialize(expected))throw new InvalidDataException("Guild dungeon admission conflicts with the current owner, run or resources");
        return entry;
    }
    public static LocalGuildDungeonClearPlan CreateClear(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run,
        LocalGuildDungeonSnapshot snapshot,LocalGuildDungeonResources resources,int month,uint guildPoints)
    {
        LocalGuildGrowthRules.RequireMember(account,snapshot.Guild,snapshot.Progress,town:false);
        if(assets.Receipts.ContainsKey(ClearKey(run.RunId))||assets.Receipts.ContainsKey(LocalDungeonSettlementRules.ResultKey(run)))
            throw new InvalidDataException("Guild dungeon clear has already consumed this settlement");
        var entry=ReadEntry(account,assets,run,resources);
        // This revalidates the original boss confirmation against the permanent
        // death receipts; C43 or a client result body cannot create this proof.
        var settlement=LocalDungeonSettlementRules.ReadEntry(account,assets,run);
        if(entry.GuildId!=snapshot.Guild.Id||settlement.RunId!=entry.RunId||settlement.ResourceHash!=entry.ResourceHash)
            throw new InvalidDataException("Guild dungeon settlement belongs to another admitted guild or resource");
        LocalGuildDungeonRules.ValidateGauges(resources,snapshot.Progress.DungeonGauges);
        var rule=resources.Dungeons.Single(d=>d.Id==entry.Dungeon);uint previous=snapshot.Progress.DungeonGauges.GetValueOrDefault(rule.Id);
        uint percent=checked((uint)((ulong)previous*100/rule.GaugeLimit));
        var reward=rule.Rewards.First(r=>r.MaximumGaugePercent>=percent);
        var gauges=LocalGuildDungeonRules.AddClear(resources,snapshot.Progress.DungeonGauges,rule.Id);
        var progress=LocalGuildGrowthRules.Credit(snapshot.Progress,account.Selected!.Id,month,guildPoints,reward.Contribution,0)
            with {Revision=checked(snapshot.Progress.Revision+1),DungeonGauges=gauges};
        var proof=new LocalGuildDungeonClearProof(LocalGuildDungeonRules.Policy,entry,settlement,previous,gauges[rule.Id],reward,month,guildPoints);
        return new(snapshot.Guild,snapshot.Progress,progress,resources,proof){Run=run};
    }
    public static void ValidateClear(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalGuildDungeonSnapshot snapshot,LocalGuildDungeonClearPlan plan)
    {
        var expected=CreateClear(account,assets,plan.Run,snapshot,plan.Resources,plan.Clear.ContributionMonth,plan.Clear.GuildPoints);
        if(!LocalGuildLifecycleRules.SameGuild(snapshot.Guild,plan.Guild)||!LocalGuildGrowthRules.Same(snapshot.Progress,plan.Before)
            ||!LocalGuildGrowthRules.Same(expected.Progress,plan.Progress)||JsonSerializer.Serialize(expected.Clear)!=JsonSerializer.Serialize(plan.Clear))
            throw new InvalidDataException("Guild dungeon clear differs from its complete committed settlement and resource plan");
    }
    public static LocalGuildDungeonRebasedClear RebaseClear(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalGuildDungeonSnapshot current,LocalGuildDungeonClearPlan frozen,LocalAssetsSnapshot planned)
    {
        // A retained C46 may outlive another member's legitimate guild write.
        // Revalidate its original qualification before moving only the guild
        // credit onto the current owner. No reward planner is called here.
        ValidateClear(account,before,new(frozen.Guild,frozen.Before),frozen);
        var additions=LocalReceiptChanges.NewReceipts(before,planned);
        string clearKey=ClearKey(frozen.Run.RunId),resultKey=LocalDungeonSettlementRules.ResultKey(frozen.Run);
        var qualification=additions.SingleOrDefault(r=>r.Key==clearKey)
            ??throw new InvalidDataException("Frozen guild clear omitted its pending qualification receipt");
        var settlement=additions.SingleOrDefault(r=>r.Key==resultKey)
            ??throw new InvalidDataException("Frozen guild clear omitted its pending complete C46 result");
        var expectedReceipt=ClearReceipt(frozen);
        if(qualification.Input!=expectedReceipt.Input||qualification.Result!=expectedReceipt.Result
            ||!qualification.Grants.IsDefaultOrEmpty||!qualification.SpecialGrants.IsDefaultOrEmpty
            ||qualification.Revision!=0||settlement.Revision!=0
            ||planned.Owner!=before.Owner||planned.Epoch!=before.Epoch||planned.CharacterId!=before.CharacterId||planned.Revision!=before.Revision)
            throw new InvalidDataException("Frozen guild clear changed its uncommitted complete source");
        // ReadResult validates the full native C46 body and every frozen card
        // plan. The temporary revision allows reading this pending receipt;
        // it never materializes a grant or publishes an inventory identity.
        long candidateRevision=checked(before.Revision+1);
        var candidate=planned with{Revision=candidateRevision,
            Receipts=planned.Receipts.SetItem(resultKey,settlement with{Revision=candidateRevision})};
        var result=LocalDungeonSettlementRules.ReadResult(candidate,frozen.Run,frozen.Clear.Settlement);
        if(result.GuildReward is not {} reward||JsonSerializer.Serialize(reward.Clear)!=JsonSerializer.Serialize(frozen.Clear))
            throw new InvalidDataException("Frozen guild result lost its original complete reward proof");
        ValidateReward(reward,frozen.Run);
        var rebased=CreateClear(account,before,frozen.Run,current,frozen.Resources,frozen.Clear.ContributionMonth,frozen.Clear.GuildPoints);
        var originalReward=frozen.Clear.Reward;var currentReward=rebased.Clear.Reward;
        // MaximumGaugePercent names the tier, not an acquired reward field.
        // The pinned100 99/100 tiers have identical item/count/contribution.
        if(originalReward.Item!=currentReward.Item||originalReward.Count!=currentReward.Count||originalReward.Contribution!=currentReward.Contribution)
            throw new InvalidDataException("Guild progress changed the frozen reward tier; this clear cannot be rebased without changing its reward");
        var rebasedResult=result with{GuildReward=reward with{Clear=rebased.Clear}};
        var assets=planned with{Receipts=before.Receipts,ReceiptDelta=null};
        foreach(var receipt in additions)
            assets=LocalReceiptChanges.Add(assets,receipt.Key==clearKey?receipt with{Input=JsonSerializer.Serialize(rebased.Clear)}
                :receipt.Key==resultKey?receipt with{Result=JsonSerializer.Serialize(rebasedResult)}:receipt);
        ValidateClear(account,before,current,rebased);
        return new(rebased,assets,rebasedResult);
    }
    public static ImmutableArray<LocalAssetGrant> Grants(LocalGuildDungeonReward reward,ILocalItemTemplates templates)
    {
        var template=templates.Get(reward.Item)??throw new InvalidDataException("Guild dungeon reward template is unavailable");
        if(!LocalItemRules.ValidTemplate(template)||template.Kind!=LocalItemKind.Stackable||reward.Count==0||reward.Count>template.StackLimit)
            throw new InvalidDataException("Guild dungeon reward is not a complete supported stackable grant");
        return [new(template,reward.Count,new(0,0))];
    }
    public static LocalGuildDungeonSettlementReward FreezeReward(LocalGuildDungeonClearPlan plan,ILocalItemTemplates templates)
    {
        var grant=Grants(plan.Clear.Reward,templates).Single();return new(plan.Clear,grant.Template);
    }
    public static void ValidateReward(LocalGuildDungeonSettlementReward reward,LocalDungeonState run)
    {
        var entry=reward.Clear.Entry;
        if(reward.Clear.Policy!=LocalGuildDungeonRules.Policy||entry.Policy!=LocalGuildDungeonRules.Policy
            ||entry.Owner!=run.Owner||entry.Epoch!=run.Epoch||entry.CharacterId!=run.CharacterId||entry.RunId!=run.RunId
            ||entry.Dungeon!=run.Definition?.Id||entry.Maze!=run.Definition.MazeIndex||entry.ResourceHash!=run.Definition.ResourceHash
            ||reward.Template.TemplateId!=reward.Clear.Reward.Item||reward.Template.Kind!=LocalItemKind.Stackable
            ||!LocalItemRules.ValidTemplate(reward.Template)||reward.Clear.Reward.Count==0||reward.Clear.Reward.Count>reward.Template.StackLimit)
            throw new InvalidDataException("Guild settlement reward lost its admitted run, resource or complete template");
    }
    public static ImmutableArray<LocalAssetGrant> Grants(LocalGuildDungeonSettlementReward? reward)=>reward is null?[]:
        [new(reward.Template,reward.Clear.Reward.Count,new(0,0))];
    public static void ValidateSettlementGrants(LocalGuildDungeonSettlementReward reward,LocalDungeonCompletionRewardPlan? completion,
        ImmutableArray<LocalAssetGrantResult> grants,LocalDungeonState run)
    {
        ValidateReward(reward,run);if(completion is not null)LocalDungeonCompletionRewardRules.Validate(completion);
        var expected=(completion?.Items.Select(i=>(i.Template,i.Count))??[]).Append((reward.Template,reward.Clear.Reward.Count))
            .GroupBy(row=>row.Template.TemplateId).ToDictionary(g=>g.Key,g=>(Template:g.First().Template,Count:g.Aggregate(0UL,(sum,row)=>checked(sum+row.Count))));
        if(grants.IsDefault||grants.IsEmpty||grants.Select(g=>g.InstanceId).Distinct().Count()!=grants.Length
            ||grants.Any(g=>g.InstanceId==Guid.Empty||g.Granted==0||!expected.TryGetValue(g.TemplateId,out var item)
                ||g.Granted>item.Template.StackLimit||!LocalDungeonCompletionRewardRules.GrantSlot(item.Template,g.Location,g.Slot))
            ||grants.GroupBy(g=>g.TemplateId).Count()!=expected.Count
            ||grants.GroupBy(g=>g.TemplateId).Any(g=>g.Aggregate(0UL,(sum,row)=>checked(sum+row.Granted))!=expected[g.Key].Count))
            throw new InvalidDataException("Guild settlement actual grants differ from its frozen reward and completion plan");
    }
}
