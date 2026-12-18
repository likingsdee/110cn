using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalExileEntryCounts(long Day,long Week,byte DailyUsed,byte WeeklyUsed);
public sealed record LocalExileEntryReceipt(string Policy,Guid Challenge,ushort Mode,uint CounterDungeon,
    Guid Owner,long Epoch,ushort Character,long SelectionGeneration,Guid PartyGeneration,ImmutableArray<ushort> Members,
    string SourceHash,DateTimeOffset EnteredAt,long Day,long Week,byte DailyOrdinal,byte WeeklyOrdinal,
    byte DailyLimit,byte WeeklyLimit,ushort FatigueCost,ushort FatigueBefore,ushort FatigueAfter);
public sealed record LocalExileEntryPlan(LocalCharacter Character,LocalAssetsSnapshot Assets,
    LocalExileEntryReceipt Receipt,LocalExileEntryCounts Counts);
public static class LocalExileEntryRules
{
    public const string Policy="LocalExileSourceCountersCnSchedule/v1";
    public const string UnlimitedPolicy="LocalExileUnlimitedChallenges/v1";
    private const string Prefix="exile-entry:run:";
    public static string Key(Guid challenge)=>Prefix+challenge.ToString("N");
    public static LocalExileEntryCounts Read(LocalAssetsSnapshot assets,uint counter,DateTimeOffset now)
    {
        if(counter is not (100000381 or 100000386))throw new InvalidDataException("Exile entry counter is unsupported");
        var ledger=ReadLedger(assets);var period=Periods(now);
        long day=Math.Max(period.Day,ledger.Select(e=>e.Day).DefaultIfEmpty(0).Max());
        long week=Math.Max(period.Week,ledger.Select(e=>e.Week).DefaultIfEmpty(0).Max());
        return new(day,week,checked((byte)ledger.Count(e=>e.Policy==Policy&&e.CounterDungeon==counter&&e.Day==day)),
            checked((byte)ledger.Count(e=>e.Policy==Policy&&e.CounterDungeon==counter&&e.Week==week)));
    }
    public static (long Day,long Week) Periods(DateTimeOffset now)
    {
        if(now.Year is <2000 or >9998)throw new InvalidDataException("Exile period clock is outside the supported calendar");
        var date=DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(8)).AddHours(-6).DateTime);
        var thursday=date.AddDays(-((7+(int)date.DayOfWeek-(int)DayOfWeek.Thursday)%7));
        static long Value(DateOnly date)=>long.Parse(date.ToString("yyyyMMdd",CultureInfo.InvariantCulture),CultureInfo.InvariantCulture);
        return (Value(date),Value(thursday));
    }
    public static bool AllowsMemberCount(LocalExileModeDefinition mode,int count)
        =>mode.Mode==0?count is >=1 and <=4&&count<=mode.Rules.MinimumMembers:count==mode.Rules.MinimumMembers;
    public static LocalExileEntryPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalExileState challenge,
        LocalExileModeDefinition mode,LocalPartyIdentity identity,DateTimeOffset now)
    {
        LocalAssetsRules.Validate(assets,account);var character=account.Selected??throw new InvalidDataException("Exile character is absent");
        var members=challenge.Roster.Members.Select(m=>m.Identity.Character).ToImmutableArray();
        if(account.Phase!=LocalEntryPhase.Selected||identity.Account!=account.Account||identity.Owner!=account.OwnerGuid||identity.Epoch!=account.Epoch
            ||identity.Character!=character.Id||identity.RaidChannel!=72||identity.SelectionGeneration<=0
            ||challenge.Challenge==Guid.Empty||challenge.Mode!=mode.Mode||challenge.SourceHash!=mode.SourceHash
            ||challenge.Roster.Generation==Guid.Empty||challenge.Roster.Settings.SemiRaidType!=7||challenge.Roster.Settings.SemiRaidMode!=mode.Mode
            ||!AllowsMemberCount(mode,members.Length)||members.Distinct().Count()!=members.Length||!members.Contains(character.Id)
            ||character.Level<mode.Rules.MinimumLevel||!character.Gameplay.Initialized||character.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)12361)==0
            ||assets.Receipts.ContainsKey(Key(challenge.Challenge))||mode.Rules.DailyEntryLimit is <1 or >127||mode.Rules.WeeklyEntryLimit is <1 or >127)
            throw new InvalidDataException("Exile admission lacks its unchanged native party source");
        var counts=Read(assets,mode.Rules.EntryCountDungeonId,now);
        if(!mode.Rules.UnlimitedChallenges&&(counts.DailyUsed>=mode.Rules.DailyEntryLimit||counts.WeeklyUsed>=mode.Rules.WeeklyEntryLimit))
            throw new InvalidDataException("Exile daily or weekly entry limit is exhausted");
        var progression=LocalProgressionRules.RefreshFatigue(character.Gameplay.Progression,now);
        if(progression.Hp==0||progression.Fatigue<mode.Rules.NeedFatigue)throw new InvalidDataException("Exile requires a living player and full admission fatigue");
        ushort after=checked((ushort)(progression.Fatigue-mode.Rules.NeedFatigue));
        var next=character with {Gameplay=character.Gameplay with {Progression=progression with {Fatigue=after}}};
        var receipt=new LocalExileEntryReceipt(mode.Rules.UnlimitedChallenges?UnlimitedPolicy:Policy,challenge.Challenge,mode.Mode,mode.Rules.EntryCountDungeonId,account.OwnerGuid,
            account.Epoch,character.Id,identity.SelectionGeneration,challenge.Roster.Generation,members,mode.SourceHash,now.ToUniversalTime(),
            counts.Day,counts.Week,mode.Rules.UnlimitedChallenges?(byte)0:checked((byte)(counts.DailyUsed+1)),mode.Rules.UnlimitedChallenges?(byte)0:checked((byte)(counts.WeeklyUsed+1)),
            checked((byte)mode.Rules.DailyEntryLimit),checked((byte)mode.Rules.WeeklyEntryLimit),mode.Rules.NeedFatigue,progression.Fatigue,after);
        var planned=LocalAssetMutations.PlanChange(account,assets,[],[],new(),new(Key(challenge.Challenge),JsonSerializer.Serialize(receipt),"admitted"));
        return new(next,planned,receipt,new(counts.Day,counts.Week,mode.Rules.UnlimitedChallenges?counts.DailyUsed:receipt.DailyOrdinal,mode.Rules.UnlimitedChallenges?counts.WeeklyUsed:receipt.WeeklyOrdinal));
    }
    public static LocalExileEntryReceipt Require(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalExileState state,
        LocalExileModeDefinition mode,LocalPartyIdentity identity)
    {
        var entry=ReadLedger(assets).SingleOrDefault(e=>e.Challenge==state.Challenge)??throw new InvalidDataException("Exile challenge has no committed admission");
        if(entry.Owner!=account.OwnerGuid||entry.Epoch!=account.Epoch||entry.Character!=account.Selected?.Id
            ||entry.SelectionGeneration!=identity.SelectionGeneration||entry.Mode!=mode.Mode||entry.CounterDungeon!=mode.Rules.EntryCountDungeonId
            ||entry.PartyGeneration!=state.Roster.Generation||entry.SourceHash!=mode.SourceHash||entry.SourceHash!=state.SourceHash
            ||!entry.Members.SequenceEqual(state.Roster.Members.Select(m=>m.Identity.Character)))
            throw new InvalidDataException("Exile challenge differs from its committed source");return entry;
    }
    private static ImmutableArray<LocalExileEntryReceipt> ReadLedger(LocalAssetsSnapshot assets)
    {
        var result=ImmutableArray.CreateBuilder<LocalExileEntryReceipt>();long lastRevision=0;long lastDay=0,lastWeek=0;
        var challenges=new HashSet<Guid>();var days=new Dictionary<(uint,long),byte>();var weeks=new Dictionary<(uint,long),byte>();
        foreach(var pair in assets.Receipts.Where(p=>p.Key.StartsWith(Prefix,StringComparison.Ordinal)).OrderBy(p=>p.Value.Revision))
        {
            var saved=pair.Value;LocalExileEntryReceipt entry;
            try{entry=JsonSerializer.Deserialize<LocalExileEntryReceipt>(saved.Input)??throw new InvalidDataException("Exile admission is absent");}
            catch(JsonException error){throw new InvalidDataException("Exile admission is malformed",error);}
            var period=Periods(entry.EnteredAt);uint counter=entry.Mode switch {0 or 6=>100000381,2=>100000386,_=>0};
            bool unlimited=entry.Policy==UnlimitedPolicy;
            if(entry.Policy is not (Policy or UnlimitedPolicy)||entry.Challenge==Guid.Empty||entry.Owner==Guid.Empty||entry.Epoch<=0||entry.Character!=assets.CharacterId
                ||entry.SelectionGeneration<=0||entry.PartyGeneration==Guid.Empty||entry.SourceHash is not {Length:64}||!entry.SourceHash.All(Uri.IsHexDigit)
                ||entry.Members.IsDefaultOrEmpty||entry.Members.Length is <1 or >4||entry.Members.Distinct().Count()!=entry.Members.Length
                ||entry.Members.Any(id=>id==0)||!entry.Members.Contains(entry.Character)||(entry.Mode==0?entry.Members.Length is <1 or >4:entry.Members.Length!=1)
                ||counter==0||entry.CounterDungeon!=counter||entry.EnteredAt.Offset!=TimeSpan.Zero
                ||entry.Day!=Math.Max(lastDay,period.Day)||entry.Week!=Math.Max(lastWeek,period.Week)
                ||entry.DailyLimit is <1 or >127||entry.WeeklyLimit is <1 or >127
                ||(!unlimited&&(entry.DailyOrdinal!=days.GetValueOrDefault((counter,entry.Day))+1||entry.DailyOrdinal>entry.DailyLimit
                    ||entry.WeeklyOrdinal!=weeks.GetValueOrDefault((counter,entry.Week))+1||entry.WeeklyOrdinal>entry.WeeklyLimit))
                ||unlimited&&(entry.DailyOrdinal!=0||entry.WeeklyOrdinal!=0)
                ||entry.FatigueCost==0||entry.FatigueBefore<entry.FatigueCost||entry.FatigueAfter!=entry.FatigueBefore-entry.FatigueCost
                ||pair.Key!=Key(entry.Challenge)||saved.Key!=pair.Key||saved.Result!="admitted"||saved.Revision<=lastRevision||saved.Revision>assets.Revision
                ||!saved.Grants.IsEmpty||!saved.SpecialGrants.IsDefaultOrEmpty||!challenges.Add(entry.Challenge)||JsonSerializer.Serialize(entry)!=saved.Input)
                throw new InvalidDataException("Exile admission ledger conflicts with its complete source or contiguous counter");
            lastRevision=saved.Revision;lastDay=entry.Day;lastWeek=entry.Week;if(!unlimited){days[(counter,entry.Day)]=entry.DailyOrdinal;weeks[(counter,entry.Week)]=entry.WeeklyOrdinal;}result.Add(entry);
        }
        return result.ToImmutable();
    }
}
