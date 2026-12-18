using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed record LocalEvildomWarAdmissionPartyMember(string Account,Guid Owner,long Epoch,ushort CharacterId,long SelectionGeneration);
public sealed record LocalEvildomWarAdmissionContext(Guid ChallengeId,ushort PartyId,Guid PartyGeneration,long PartyVersion,
    long SelectionGeneration,ushort Mode,uint Seed,ImmutableArray<LocalEvildomWarAdmissionPartyMember> Members,string ResourceHash)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalEvildomWarRewardBundle? Rewards {get;init;}
}
public readonly record struct LocalEvildomWarAdmissionCounts(long Day,long Week,byte DailyUsed,byte WeeklyUsed,
    byte DailyRemaining,byte WeeklyRemaining);
public sealed record LocalEvildomWarAdmissionReceipt(string Policy,Guid Owner,long Epoch,ushort CharacterId,
    long SourceRevision,long SourceAccountRevision,Guid ChallengeId,ushort PartyId,Guid PartyGeneration,long PartyVersion,
    long SelectionGeneration,ushort Mode,uint Seed,ImmutableArray<LocalEvildomWarAdmissionPartyMember> Members,
    string ResourceHash,string RulesHash,uint IncountDungeonId,DateTimeOffset EnteredAt,long Day,long Week,
    byte DailyOrdinal,byte WeeklyOrdinal,byte DailyLimit,byte WeeklyLimit,ushort FatigueCost,ushort FatigueBefore,ushort FatigueAfter)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalEvildomWarRewardBundle? Rewards {get;init;}
}
public sealed record LocalEvildomWarAdmissionPlan(LocalCharacter Character,LocalAssetsSnapshot Assets,
    LocalEvildomWarAdmissionReceipt Receipt,LocalEvildomWarAdmissionCounts Counts);
public sealed record LocalEvildomWarAdmissionMember(LocalAccountSnapshot Expected,LocalAssetsSnapshot Before,
    LocalEvildomWarAdmissionContext Context,LocalEvildomWarModeDefinition Mode,LocalEvildomWarAdmissionPlan Plan);
public interface ILocalEvildomWarStore
{
    ValueTask<IPreparedLocalPartyDungeonWrite> PrepareLifecycleAsync(ImmutableArray<LocalEvildomWarLifeMember> members,CancellationToken token)
        =>throw new NotSupportedException("Evildom player lifecycle requires its complete existing gameplay transaction");
    ValueTask<IPreparedLocalPartyDungeonWrite> PrepareRewardClaimsAsync(ImmutableArray<LocalEvildomWarRewardClaimMember> members,CancellationToken token)
        =>throw new NotSupportedException("Evildom complete reward claims require one complete cohort transaction");
    ValueTask<IPreparedLocalPartyDungeonWrite> PrepareCombatAsync(ImmutableArray<LocalEvildomWarCombatMember> members,CancellationToken token)
        =>throw new NotSupportedException("Evildom combat requires one complete cohort transaction");
    ValueTask<IPreparedLocalPartyDungeonWrite> PrepareAdmissionAsync(ImmutableArray<LocalEvildomWarAdmissionMember> members,CancellationToken token);
}

/// <summary>This server adopts UTC+8 day06/Thursday06. This is an explicit local policy, not a native reset claim.</summary>
public static partial class LocalEvildomWarAdmissionRules
{
    public static LocalEvildomWarAdmissionReceipt Committed(LocalAccountSnapshot account,LocalAssetsSnapshot assets,Guid challengeId)
    {
        if(!assets.BelongsTo(account)||assets.Revision<account.Selected!.Revision||assets.Revision>checked(account.Selected.Revision+1))
            throw new InvalidDataException("Evildom admission reader lost its bound owner or current/materialized revision");
        if(!ReadLedger(assets).Sources.TryGetValue(challengeId,out var receipt)||receipt.Owner!=account.OwnerGuid
            ||receipt.Epoch!=account.Epoch||receipt.CharacterId!=account.Selected!.Id)
            throw new InvalidDataException("Evildom committed admission does not belong to this selection");
        return receipt;
    }
    public const string Policy="evildom-admission:local-day06-thursday06:v1";
    public const string UnlimitedPolicy="evildom-admission:unlimited-challenges:v1";
    private const string Prefix="evildom-admission:v1:",SourcePrefix=Prefix+"challenge:",DayPrefix=Prefix+"day:",WeekPrefix=Prefix+"week:",Result="admitted";
    private static string SourceKey(Guid id)=>SourcePrefix+id.ToString("N");
    private static string DayKey(long day,int ordinal)=>DayPrefix+day.ToString(CultureInfo.InvariantCulture)+":"+ordinal.ToString(CultureInfo.InvariantCulture);
    private static string WeekKey(long week,int ordinal)=>WeekPrefix+week.ToString(CultureInfo.InvariantCulture)+":"+ordinal.ToString(CultureInfo.InvariantCulture);

    public static LocalEvildomWarAdmissionCounts Read(LocalAssetsSnapshot assets,DateTimeOffset now,bool unlimitedChallenges=false)
    {
        var counts=ReadLedger(assets).Counts(now);
        return unlimitedChallenges?counts with {DailyUsed=0,WeeklyUsed=0,DailyRemaining=1,WeeklyRemaining=1}:counts;
    }

    public static LocalEvildomWarAdmissionPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalEvildomWarAdmissionContext context,LocalEvildomWarModeDefinition mode,DateTimeOffset now)
    {
        LocalAssetsRules.Validate(assets,account);ValidateContext(account,context,mode);
        if(context.Rewards is {} frozen)
        {
            frozen.RequireFrozen(account.Selected!);
            LocalEvildomWarRewardRules.Validate(frozen,mode);
            if(frozen.FrozenAt!=now.ToUniversalTime())throw new InvalidDataException("Evildom reward draw does not belong to this actual admission");
        }
        else if(!mode.RewardGroupIds.IsEmpty)throw new InvalidDataException("Evildom admission requires every reward branch to be prepared and frozen");
        var character=account.Selected!;
        if(account.Phase!=LocalEntryPhase.Selected||!character.Gameplay.Initialized||character.Level<mode.MinimumLevel
            ||LocalTutorialRules.Pending(character))throw new InvalidDataException("Evildom admission requires the current selected special-lobby character");
        var ledger=ReadLedger(assets);var counts=ledger.Counts(now);
        if(ledger.Sources.ContainsKey(context.ChallengeId))throw new InvalidDataException("Evildom challenge already has its durable admission");
        if(!mode.Rules.UnlimitedChallenges&&(counts.DailyRemaining==0||counts.WeeklyRemaining==0))throw new InvalidDataException("Evildom shared daily or weekly entry limit is exhausted");
        var progression=LocalProgressionRules.RefreshFatigue(character.Gameplay.Progression,now);
        if(progression.Hp==0||progression.Fatigue<mode.Rules.NeedFatigue)throw new InvalidDataException("Evildom admission requires a living character and thirty fatigue");
        ushort after=checked((ushort)(progression.Fatigue-mode.Rules.NeedFatigue));
        var nextCharacter=character with {Gameplay=character.Gameplay with {Progression=progression with {Fatigue=after}}};
        var receipt=new LocalEvildomWarAdmissionReceipt(mode.Rules.UnlimitedChallenges?UnlimitedPolicy:Policy,account.OwnerGuid,account.Epoch,character.Id,
            assets.Revision,assets.AccountRevision,context.ChallengeId,context.PartyId,context.PartyGeneration,context.PartyVersion,
            context.SelectionGeneration,context.Mode,context.Seed,context.Members,context.ResourceHash,mode.Rules.SourceHash,
            mode.Rules.IncountDungeonId,now.ToUniversalTime(),counts.Day,counts.Week,mode.Rules.UnlimitedChallenges?(byte)0:checked((byte)(counts.DailyUsed+1)),
            mode.Rules.UnlimitedChallenges?(byte)0:checked((byte)(counts.WeeklyUsed+1)),checked((byte)(counts.DailyUsed+counts.DailyRemaining)),checked((byte)(counts.WeeklyUsed+counts.WeeklyRemaining)),
            mode.Rules.NeedFatigue,progression.Fatigue,after){Rewards=context.Rewards};
        string input=JsonSerializer.Serialize(receipt);
        var next=LocalAssetMutations.PlanChange(account,assets,[],[],new(),new(SourceKey(context.ChallengeId),input,Result),nextCharacter);
        if(!mode.Rules.UnlimitedChallenges)next=LocalReceiptChanges.Add(
            LocalReceiptChanges.Add(next,new(DayKey(receipt.Day,receipt.DailyOrdinal),input,Result)),
            new(WeekKey(receipt.Week,receipt.WeeklyOrdinal),input,Result));
        if(mode.Rules.UnlimitedChallenges)return new(nextCharacter,next,receipt,counts);
        return new(nextCharacter,next,receipt,new(counts.Day,counts.Week,receipt.DailyOrdinal,receipt.WeeklyOrdinal,
            checked((byte)(receipt.DailyLimit-receipt.DailyOrdinal)),checked((byte)(receipt.WeeklyLimit-receipt.WeeklyOrdinal))));
    }

    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalEvildomWarAdmissionContext context,
        LocalEvildomWarModeDefinition mode,LocalEvildomWarAdmissionPlan plan)
    {
        if(plan is null||plan.Receipt is null||plan.Character is null||plan.Assets is null)
            throw new InvalidDataException("Evildom admission plan is absent");
        var expected=Plan(account,before,context,mode,plan.Receipt.EnteredAt);
        if(JsonSerializer.Serialize(expected.Receipt)!=JsonSerializer.Serialize(plan.Receipt)||expected.Counts!=plan.Counts
            ||expected.Assets.Owner!=plan.Assets.Owner||expected.Assets.Epoch!=plan.Assets.Epoch
            ||expected.Assets.CharacterId!=plan.Assets.CharacterId||expected.Assets.Revision!=plan.Assets.Revision
            ||expected.Assets.LastMove!=plan.Assets.LastMove||expected.Assets.CarryLimits!=plan.Assets.CarryLimits
            ||!LocalItemRules.SameAssets(expected.Assets,plan.Assets)
            ||!LocalAssetsRules.SameAccountFacts(account with {Selected=expected.Character},account with {Selected=plan.Character}))
            throw new InvalidDataException("Evildom admission differs from its complete frozen plan");
        LocalAssetsRules.ValidateGameplayPlan(account,before,plan.Character,plan.Assets);
    }

    public static LocalEvildomWarAdmissionReceipt ValidateCommitted(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalEvildomWarAdmissionContext context,LocalEvildomWarModeDefinition mode)
    {
        LocalAssetsRules.Validate(assets,account);ValidateContext(account,context,mode);
        if(!ReadLedger(assets).Sources.TryGetValue(context.ChallengeId,out var receipt)
            ||receipt.Owner!=account.OwnerGuid||receipt.Epoch!=account.Epoch||receipt.CharacterId!=account.Selected!.Id
            ||receipt.SourceRevision>=assets.Revision||receipt.SourceAccountRevision>assets.AccountRevision
            ||receipt.PartyId!=context.PartyId||receipt.PartyGeneration!=context.PartyGeneration||receipt.PartyVersion!=context.PartyVersion
            ||receipt.SelectionGeneration!=context.SelectionGeneration||receipt.Mode!=context.Mode||receipt.Seed!=context.Seed
            ||receipt.ResourceHash!=context.ResourceHash||receipt.RulesHash!=mode.Rules.SourceHash||!receipt.Members.SequenceEqual(context.Members)
            ||JsonSerializer.Serialize(receipt.Rewards)!=JsonSerializer.Serialize(context.Rewards))
            throw new InvalidDataException("Evildom challenge differs from its complete jointly committed admission");
        return receipt;
    }

    public static void ValidateMembers(ImmutableArray<LocalEvildomWarAdmissionMember> members)
    {
        if(members.IsDefaultOrEmpty||members.Length>4||members.Any(m=>m is null))
            throw new InvalidDataException("Evildom shared admission requires one to four real members");
        var source=members[0];
        if(source.Context is null||source.Mode is null||members.Length!=source.Mode.MemberCount)
            throw new InvalidDataException("Evildom shared admission differs from its frozen mode size");
        var identities=new HashSet<(string,Guid,long,ushort,long)>();
        foreach(var member in members)
        {
            if(member.Expected is null||member.Before is null||member.Context is null||member.Mode is null)
                throw new InvalidDataException("Evildom shared admission has an absent member source");
            ValidatePlan(member.Expected,member.Before,member.Context,member.Mode,member.Plan);
            var context=member.Context;
            if(context.ChallengeId!=source.Context.ChallengeId||context.PartyId!=source.Context.PartyId
                ||context.PartyGeneration!=source.Context.PartyGeneration||context.PartyVersion!=source.Context.PartyVersion
                ||context.Mode!=source.Context.Mode||context.Seed!=source.Context.Seed||context.ResourceHash!=source.Context.ResourceHash
                ||!context.Members.SequenceEqual(source.Context.Members)||member.Mode!=source.Mode
                ||member.Plan.Receipt.EnteredAt!=source.Plan.Receipt.EnteredAt
                ||!identities.Add((member.Expected.Account,member.Expected.OwnerGuid,member.Expected.Epoch,member.Expected.Selected!.Id,context.SelectionGeneration)))
                throw new InvalidDataException("Evildom shared admission requires one complete identical challenge and distinct sources");
        }
        if(source.Context.Members.Length!=identities.Count||source.Context.Members.Any(m=>!identities.Contains((m.Account,m.Owner,m.Epoch,m.CharacterId,m.SelectionGeneration))))
            throw new InvalidDataException("Evildom shared admission lacks a real frozen write for every member");
    }

    private static void ValidateContext(LocalAccountSnapshot account,LocalEvildomWarAdmissionContext context,LocalEvildomWarModeDefinition mode)
    {
        if(context is null||mode is null||mode.Rules is null||!LocalEntryRules.Owns(account,account.OwnerGuid)||account.Selected is not {} character
            ||context.ChallengeId==Guid.Empty||context.PartyId==0||context.PartyGeneration==Guid.Empty||context.PartyVersion<=0
            ||context.SelectionGeneration<=0||context.Mode!=mode.Mode||!Hash(context.ResourceHash)||context.ResourceHash!=mode.SourceHash
            ||!Hash(mode.Rules.SourceHash)||mode.MemberCount!=MemberCount(mode.Mode)||mode.MinimumLevel!=(mode.Mode==4?100:95)
            ||mode.Rules.NeedFatigue!=30||mode.Rules.DailyEntryLimit!=1||mode.Rules.WeeklyEntryLimit!=1||mode.Rules.IncountDungeonId!=5428
            ||!ValidMembers(context.Members,mode.Mode)||!context.Members.Contains(new(account.Account,account.OwnerGuid,account.Epoch,character.Id,context.SelectionGeneration)))
            throw new InvalidDataException("Evildom admission lacks its current owner complete party and unchanged resource snapshot");
    }
    private static bool ValidMembers(ImmutableArray<LocalEvildomWarAdmissionPartyMember> members,ushort mode)
        =>!members.IsDefault&&members.Length==MemberCount(mode)&&members.All(m=>m is not null&&LocalAccountIdentity.IsValid(m.Account)
            &&m.Owner!=Guid.Empty&&m.Epoch>0&&m.CharacterId>0&&m.SelectionGeneration>0)
            &&members.Select(m=>m.Account).Distinct(StringComparer.Ordinal).Count()==members.Length
            &&members.Select(m=>m.Owner).Distinct().Count()==members.Length&&members.Select(m=>m.CharacterId).Distinct().Count()==members.Length;
    private static int MemberCount(ushort mode)=>mode switch {0 or 1=>4,2 or 4 or 6=>1,_=>0};
    private static bool Hash(string hash)=>hash is {Length:64}&&hash.All(Uri.IsHexDigit);
    private static (long Day,long Week) Periods(DateTimeOffset now)
    {
        var date=DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(8)).AddHours(-6).DateTime);
        var thursday=date.AddDays(-(((int)date.DayOfWeek-(int)DayOfWeek.Thursday+7)%7));
        static long Key(DateOnly d)=>long.Parse(d.ToString("yyyyMMdd",CultureInfo.InvariantCulture),CultureInfo.InvariantCulture);
        if(date.Year<2000)throw new InvalidDataException("Evildom admission period predates this server policy");
        return(Key(date),Key(thursday));
    }
    private sealed class Ledger
    {
        public Dictionary<Guid,LocalEvildomWarAdmissionReceipt> Sources {get;}=[];
        public Dictionary<long,byte> Days {get;}=[];
        public Dictionary<long,byte> Weeks {get;}=[];
        public Dictionary<long,byte> DayCredits {get;}=[];
        public Dictionary<long,byte> WeekCredits {get;}=[];
        public long LatestDay {get;set;}
        public long LatestWeek {get;set;}
        public LocalEvildomWarAdmissionCounts Counts(DateTimeOffset now)
        {
            var observed=Periods(now);long day=Math.Max(LatestDay,observed.Day),week=Math.Max(LatestWeek,observed.Week);
            byte daily=Days.GetValueOrDefault(day),weekly=Weeks.GetValueOrDefault(week);
            return new(day,week,daily,weekly,checked((byte)(1+DayCredits.GetValueOrDefault(day)-daily)),checked((byte)(1+WeekCredits.GetValueOrDefault(week)-weekly)));
        }
    }
    private static Ledger ReadLedger(LocalAssetsSnapshot assets)
    {
        var ledger=new Ledger();var markers=new HashSet<string>(StringComparer.Ordinal);long revision=0;
        foreach(var pair in assets.Receipts.Where(p=>p.Key.StartsWith(SourcePrefix,StringComparison.Ordinal)
            ||p.Key.StartsWith(ResetPrefix,StringComparison.Ordinal)).OrderBy(p=>p.Value.Revision))
        {
            if(pair.Key.StartsWith(ResetPrefix,StringComparison.Ordinal))
            {
                ReadReset(assets,ledger,pair,revision);markers.Add(pair.Key);revision=pair.Value.Revision;
                continue;
            }
            var saved=pair.Value;LocalEvildomWarAdmissionReceipt entry;
            try{entry=JsonSerializer.Deserialize<LocalEvildomWarAdmissionReceipt>(saved.Input)??throw new InvalidDataException("Evildom admission is absent");}
            catch(JsonException error){throw new InvalidDataException("Evildom admission JSON is malformed",error);}
            var observed=Periods(entry.EnteredAt);bool unlimited=entry.Policy==UnlimitedPolicy;
            if(saved.Key!=pair.Key||saved.Revision<=revision||saved.Revision>assets.Revision||!saved.Grants.IsEmpty||!saved.SpecialGrants.IsDefaultOrEmpty
                ||saved.Result!=Result||entry.Policy is not (Policy or UnlimitedPolicy)||entry.Owner==Guid.Empty||entry.Epoch<=0||entry.CharacterId!=assets.CharacterId
                ||entry.SourceRevision<0||entry.SourceRevision>=long.MaxValue||saved.Revision!=entry.SourceRevision+1
                ||entry.SourceAccountRevision<0||entry.SourceAccountRevision>assets.AccountRevision||entry.ChallengeId==Guid.Empty
                ||entry.PartyId==0||entry.PartyGeneration==Guid.Empty||entry.PartyVersion<=0||entry.SelectionGeneration<=0
                ||!ValidMembers(entry.Members,entry.Mode)||!entry.Members.Any(m=>m.Owner==entry.Owner&&m.Epoch==entry.Epoch
                    &&m.CharacterId==entry.CharacterId&&m.SelectionGeneration==entry.SelectionGeneration)
                ||!Hash(entry.ResourceHash)||!Hash(entry.RulesHash)||entry.IncountDungeonId!=5428||entry.EnteredAt.Offset!=TimeSpan.Zero
                ||entry.Day!=Math.Max(ledger.LatestDay,observed.Day)||entry.Week!=Math.Max(ledger.LatestWeek,observed.Week)
                ||entry.DailyLimit!=1+ledger.DayCredits.GetValueOrDefault(entry.Day)||entry.WeeklyLimit!=1+ledger.WeekCredits.GetValueOrDefault(entry.Week)
                ||!unlimited&&(entry.DailyOrdinal!=ledger.Days.GetValueOrDefault(entry.Day)+1
                    ||entry.WeeklyOrdinal!=ledger.Weeks.GetValueOrDefault(entry.Week)+1||entry.DailyOrdinal>entry.DailyLimit||entry.WeeklyOrdinal>entry.WeeklyLimit)
                ||unlimited&&(entry.DailyOrdinal!=0||entry.WeeklyOrdinal!=0)
                ||entry.FatigueCost!=30||entry.FatigueBefore<30||entry.FatigueAfter!=entry.FatigueBefore-30
                ||pair.Key!=SourceKey(entry.ChallengeId)||ledger.Sources.ContainsKey(entry.ChallengeId)||JsonSerializer.Serialize(entry)!=saved.Input)
                throw new InvalidDataException("Evildom admission conflicts with its complete source and contiguous shared limits");
            foreach(string key in unlimited?Array.Empty<string>():new[]{DayKey(entry.Day,entry.DailyOrdinal),WeekKey(entry.Week,entry.WeeklyOrdinal)})
                if(!markers.Add(key)||!assets.Receipts.TryGetValue(key,out var marker)||!LocalItemRules.SameReceipt(saved with {Key=key},marker))
                    throw new InvalidDataException("Evildom admission lacks its jointly committed daily and weekly facts");
            markers.Add(pair.Key);revision=saved.Revision;ledger.LatestDay=entry.Day;ledger.LatestWeek=entry.Week;
            if(!unlimited){ledger.Days[entry.Day]=entry.DailyOrdinal;ledger.Weeks[entry.Week]=entry.WeeklyOrdinal;}ledger.Sources.Add(entry.ChallengeId,entry);
        }
        if(assets.Receipts.Keys.Any(key=>key.StartsWith(Prefix,StringComparison.Ordinal)&&!markers.Contains(key)))
            throw new InvalidDataException("Evildom admission contains an orphan or unknown ledger fact");
        return ledger;
    }
}
