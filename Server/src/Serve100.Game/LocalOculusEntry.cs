using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public readonly record struct LocalOculusPeriods(long Day,long Week);
public readonly record struct LocalOculusEntryCounts(long Day,long Week,byte DailyUsed,byte WeeklyUsed)
{
    public bool UnlimitedChallenges {get;init;}
}
public sealed record LocalOculusEntryReceipt(string Policy,Guid Owner,long Epoch,ushort CharacterId,long SelectionGeneration,
    Guid RunId,ushort Mode,uint Dungeon,string ModeHash,string DungeonHash,byte Maze,uint Seed,ushort ActorFirst,
    byte StartX,byte StartY,uint StartMap,DateTimeOffset EnteredAt,long Day,long Week,
    byte DailyOrdinal,byte WeeklyOrdinal,byte DailyLimit,byte WeeklyLimit,ushort FatigueCost,ushort FatigueBefore,ushort FatigueAfter)
{
    // Legacy v1 JSON remains byte-for-byte stable. Tickets count attempts and
    // never decrease when a timeout releases an entry's used allowance.
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public long DailyTicket {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public long WeeklyTicket {get;init;}
}
public sealed record LocalOculusEntryPlan(LocalCharacter Character,LocalAssetsSnapshot Assets,LocalOculusEntryReceipt Receipt,
    LocalOculusEntryCounts Counts);
public enum LocalOculusEntryEndReason { Timeout,Forfeit }
public sealed record LocalOculusEntryEndReceipt(string Policy,Guid RunId,long EntryRevision,string EntryInput,
    LocalOculusEntryEndReason Reason,DateTimeOffset EndedAt,long Day,long Week,LocalOculusRitualProof Proof);
public sealed record LocalOculusEntryEndPlan(LocalAssetsSnapshot Assets,LocalOculusEntryCounts Counts,bool Replay);

/// <summary>Adopted official shared-entry policy with the current PVF limits.
/// Run/day/week proofs and fatigue are planned for one existing asset transaction.</summary>
public static partial class LocalOculusEntryRules
{
    public const string Policy="OfficialSharedOculusEntryCnSchedule/v2";
    public const string UnlimitedPolicy="LocalOculusUnlimitedChallenges/v1";
    private const string LegacyPolicy="OfficialSharedOculusEntryCnSchedule/v1";
    private const string RunPrefix="oculus-entry:run:";
    private const string EndPrefix="oculus-entry:end:";
    private const string DayPrefix="oculus-entry:day:100000007:";
    private const string WeekPrefix="oculus-entry:week:100000007:";
    private const string Result="admitted";
    private const string EndResult="ended";
    public static string RunKey(Guid run)=>RunPrefix+run.ToString("N");
    public static string EndKey(Guid run)=>EndPrefix+run.ToString("N");
    private static string DayKey(long day,long ticket)=>DayPrefix+day.ToString(CultureInfo.InvariantCulture)+":"+ticket.ToString(CultureInfo.InvariantCulture);
    private static string WeekKey(long week,long ticket)=>WeekPrefix+week.ToString(CultureInfo.InvariantCulture)+":"+ticket.ToString(CultureInfo.InvariantCulture);

    public static LocalOculusPeriods Periods(DateTimeOffset now)
    {
        if(now.Year is <2000 or >9998)throw new InvalidDataException("Oculus period clock is outside the supported calendar");
        var local=now.ToOffset(TimeSpan.FromHours(8)).AddHours(-6);
        var date=DateOnly.FromDateTime(local.DateTime);
        var thursday=date.AddDays(-((7+(int)date.DayOfWeek-(int)DayOfWeek.Thursday)%7));
        static long Key(DateOnly value)=>long.Parse(value.ToString("yyyyMMdd",CultureInfo.InvariantCulture),CultureInfo.InvariantCulture);
        return new(Key(date),Key(thursday));
    }

    public static LocalOculusEntryCounts Read(LocalAssetsSnapshot assets,DateTimeOffset now)
        =>ReadLedger(assets).Counts(now);

    public static LocalOculusEntryPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalOculusState party,LocalOculusModeDefinition mode,LocalDungeonState run,DateTimeOffset now,bool relaxedClient110=false)
    {
        LocalAssetsRules.Validate(assets,account);
        var character=account.Selected!;
        if(party.Owner!=account.OwnerGuid||party.Epoch!=account.Epoch||party.CharacterId!=character.Id
            ||party.SelectionGeneration<=0||party.PartyId==Guid.Empty||party.Phase!=LocalOculusPhase.Starting
            ||party.Mode!=mode.Mode||party.SourceHash!=mode.SourceHash
            ||party.Members.IsDefaultOrEmpty||party.Members.Length<mode.Rules.MinimumMembers
            ||party.Members.Distinct().Count()!=party.Members.Length||!party.Members.Contains(character.Id)
            ||run.Owner!=account.OwnerGuid||run.Epoch!=account.Epoch||run.CharacterId!=character.Id
            ||run.RunId!=party.PartyId||run.Phase!=LocalDungeonPhase.Loading||run.Definition!=mode.Dungeon
            ||run.Room!=mode.Dungeon.Start||run.ActorFirst<402||!LocalOculusLobbyRules.Eligible(character,relaxedClient110)
            ||mode.Rules.NeedFatigue==0||mode.Rules.DailyEntryLimit is <1 or >127||mode.Rules.WeeklyEntryLimit is <1 or >127
            ||assets.Receipts.ContainsKey(RunKey(run.RunId)))
            throw new InvalidDataException("Oculus entry lacks its unchanged armed party, prepared dungeon or fresh run identity");
        var ledger=ReadLedger(assets);var counts=ledger.Counts(now);
        if(!mode.Rules.UnlimitedChallenges)LocalOculusGuideBindingRules.EnsureCanEnter(assets,party.Mode,counts.Week);
        if(!mode.Rules.UnlimitedChallenges&&(counts.DailyUsed>=mode.Rules.DailyEntryLimit||counts.WeeklyUsed>=mode.Rules.WeeklyEntryLimit))
            throw new InvalidDataException("Oculus shared daily or weekly entry limit is exhausted");
        var progression=LocalProgressionRules.RefreshFatigue(character.Gameplay.Progression,now);
        if(progression.Hp==0||progression.Fatigue<mode.Rules.NeedFatigue)
            throw new InvalidDataException("Insufficient fatigue or living player for Oculus entry");
        ushort remaining=checked((ushort)(progression.Fatigue-mode.Rules.NeedFatigue));
        var nextCharacter=character with {Gameplay=character.Gameplay with {Progression=progression with {Fatigue=remaining}}};
        var receipt=new LocalOculusEntryReceipt(mode.Rules.UnlimitedChallenges?UnlimitedPolicy:Policy,account.OwnerGuid,account.Epoch,character.Id,party.SelectionGeneration,
            run.RunId,mode.Mode,mode.Dungeon.Id,mode.SourceHash,mode.Dungeon.ResourceHash,mode.Dungeon.MazeIndex,run.Seed,run.ActorFirst,
            run.Room.X,run.Room.Y,run.Room.MapId,now.ToUniversalTime(),counts.Day,counts.Week,
            mode.Rules.UnlimitedChallenges?(byte)0:checked((byte)(counts.DailyUsed+1)),mode.Rules.UnlimitedChallenges?(byte)0:checked((byte)(counts.WeeklyUsed+1)),
            checked((byte)mode.Rules.DailyEntryLimit),checked((byte)mode.Rules.WeeklyEntryLimit),
            mode.Rules.NeedFatigue,progression.Fatigue,remaining)
        {DailyTicket=mode.Rules.UnlimitedChallenges?0:NextTicket(ledger.DayTickets,counts.Day),
            WeeklyTicket=mode.Rules.UnlimitedChallenges?0:NextTicket(ledger.WeekTickets,counts.Week)};
        string input=JsonSerializer.Serialize(receipt);
        var next=LocalAssetMutations.PlanChange(account,assets,[],[],new(),new(RunKey(run.RunId),input,Result));
        if(!mode.Rules.UnlimitedChallenges)next=LocalReceiptChanges.Add(
            LocalReceiptChanges.Add(next with {OculusGuideBindings=LocalOculusGuideBindingRules.Plan(assets,receipt)},
                new(DayKey(receipt.Day,receipt.DailyTicket),input,Result)),
            new(WeekKey(receipt.Week,receipt.WeeklyTicket),input,Result));
        return new(nextCharacter,next,receipt,mode.Rules.UnlimitedChallenges?counts with {UnlimitedChallenges=true}:new(counts.Day,counts.Week,receipt.DailyOrdinal,receipt.WeeklyOrdinal));
    }

    public static LocalOculusEntryReceipt ValidateRun(LocalAssetsSnapshot assets,LocalAccountSnapshot account,
        LocalOculusState party,LocalOculusModeDefinition mode,LocalDungeonState run)
    {
        if(!ReadLedger(assets).Sources.TryGetValue(run.RunId,out var saved))
            throw new InvalidDataException("Oculus run has no jointly committed entry proof");
        var source=saved.Entry;
        if(source.Owner!=account.OwnerGuid||source.Epoch!=account.Epoch||source.CharacterId!=account.Selected?.Id
            ||party.Owner!=source.Owner||party.Epoch!=source.Epoch||party.CharacterId!=source.CharacterId
            ||run.Owner!=source.Owner||run.Epoch!=source.Epoch||run.CharacterId!=source.CharacterId
            ||source.SelectionGeneration!=party.SelectionGeneration||source.RunId!=party.PartyId||source.Mode!=party.Mode
            ||source.Mode!=mode.Mode||source.Dungeon!=mode.Dungeon.Id||source.ModeHash!=party.SourceHash||source.ModeHash!=mode.SourceHash
            ||run.Definition!=mode.Dungeon||source.DungeonHash!=run.Definition.ResourceHash||source.Maze!=run.Definition.MazeIndex
            ||source.Seed!=run.Seed||source.ActorFirst!=run.ActorFirst||source.StartX!=run.Definition.Start.X
            ||source.StartY!=run.Definition.Start.Y||source.StartMap!=run.Definition.Start.MapId)
            throw new InvalidDataException("Oculus run differs from its complete committed admission");
        return source;
    }

    public static LocalOculusEntryEndPlan PlanEnd(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalOculusState party,LocalOculusModeDefinition mode,LocalDungeonState run,DateTimeOffset now,
        long observedTimestamp,long frequency,LocalOculusEntryEndReason reason)
    {
        LocalAssetsRules.Validate(assets,account);
        var source=ValidateRun(assets,account,party,mode,LocalOculusSceneRules.Admission(party,run));
        if(reason is not (LocalOculusEntryEndReason.Timeout or LocalOculusEntryEndReason.Forfeit))
            throw new InvalidDataException("Unsupported Oculus entry end reason");
        var ledger=ReadLedger(assets);var saved=ledger.Sources[source.RunId];
        if(ledger.Ends.TryGetValue(source.RunId,out var prior))
        {
            if(prior.Reason!=reason||prior.EntryRevision!=saved.Receipt.Revision||prior.EntryInput!=saved.Receipt.Input)
                throw new InvalidDataException("Oculus entry already ended with a different frozen source or reason");
            return new(assets,ledger.Counts(now),true);
        }
        var proof=LocalOculusRitualRules.Proof(account,assets,party,mode,run,observedTimestamp,frequency);
        if(reason==LocalOculusEntryEndReason.Timeout&&!proof.Expired)
            throw new InvalidDataException("Oculus timeout release requires the expired server ritual clock");
        var counts=ledger.Counts(now);
        var end=new LocalOculusEntryEndReceipt(Policy,source.RunId,saved.Receipt.Revision,saved.Receipt.Input,
            reason,now.ToUniversalTime(),counts.Day,counts.Week,proof);
        var next=LocalAssetMutations.PlanChange(account,assets,[],[],new(),new(EndKey(source.RunId),JsonSerializer.Serialize(end),EndResult));
        if(reason==LocalOculusEntryEndReason.Timeout)ledger.Release(source);
        return new(next,ledger.Counts(now) with {UnlimitedChallenges=mode.Rules.UnlimitedChallenges},false);
    }

    private sealed record Source(LocalOculusEntryReceipt Entry,LocalRewardReceipt Receipt);
    private sealed class Ledger
    {
        public Dictionary<Guid,Source> Sources {get;}=[];
        public Dictionary<Guid,LocalOculusEntryEndReceipt> Ends {get;}=[];
        public HashSet<Guid> DailyCredits {get;}=[];
        public HashSet<Guid> WeeklyCredits {get;}=[];
        public Dictionary<long,long> DayTickets {get;}=[];
        public Dictionary<long,long> WeekTickets {get;}=[];
        public Dictionary<long,byte> Days {get;}=[];
        public Dictionary<long,byte> Weeks {get;}=[];
        public long LatestDay {get;set;}
        public long LatestWeek {get;set;}
        public LocalOculusEntryCounts Counts(DateTimeOffset now)
        {
            var observed=Periods(now);long day=Math.Max(LatestDay,observed.Day),week=Math.Max(LatestWeek,observed.Week);
            return new(day,week,Days.GetValueOrDefault(day),Weeks.GetValueOrDefault(week));
        }
        public void Release(LocalOculusEntryReceipt source)
        {
            if(source.Policy==UnlimitedPolicy)return;
            if(Days.GetValueOrDefault(source.Day)==0||Weeks.GetValueOrDefault(source.Week)==0)
                throw new InvalidDataException("Oculus release has no used allowance in its original periods");
            Days[source.Day]--;Weeks[source.Week]--;
        }
    }

    private static Ledger ReadLedger(LocalAssetsSnapshot assets)
    {
        var ledger=new Ledger();
        var markers=new HashSet<string>(StringComparer.Ordinal);
        long revision=0;bool version2=false;
        foreach(var pair in assets.Receipts.Where(pair=>pair.Key.StartsWith(RunPrefix,StringComparison.Ordinal)
            ||pair.Key.StartsWith(EndPrefix,StringComparison.Ordinal)
            ||pair.Key.StartsWith(CreditPrefix,StringComparison.Ordinal)).OrderBy(pair=>pair.Value.Revision))
        {
            var receipt=pair.Value;
            if(receipt.Key!=pair.Key||receipt.Revision<=revision||receipt.Revision>assets.Revision||!receipt.Grants.IsEmpty)
                throw new InvalidDataException("Oculus ledger facts lack distinct jointly committed revisions");
            revision=receipt.Revision;
            if(pair.Key.StartsWith(CreditPrefix,StringComparison.Ordinal))
            {ApplyCredit(ledger,assets,receipt);version2=true;continue;}
            if(pair.Key.StartsWith(EndPrefix,StringComparison.Ordinal))
            {
                var end=Parse<LocalOculusEntryEndReceipt>(receipt.Input);
                var observedEnd=Periods(end.EndedAt);
                if(end.Policy!=Policy||end.RunId==Guid.Empty||pair.Key!=EndKey(end.RunId)||receipt.Result!=EndResult
                    ||!ledger.Sources.TryGetValue(end.RunId,out var source)||ledger.Ends.ContainsKey(end.RunId)
                    ||end.EntryRevision!=source.Receipt.Revision||end.EntryRevision>=receipt.Revision||end.EntryInput!=source.Receipt.Input
                    ||end.Reason is not (LocalOculusEntryEndReason.Timeout or LocalOculusEntryEndReason.Forfeit)
                    ||end.EndedAt.Offset!=TimeSpan.Zero||observedEnd.Day<20000101||observedEnd.Week<19991230
                    ||end.Day!=Math.Max(ledger.LatestDay,observedEnd.Day)||end.Week!=Math.Max(ledger.LatestWeek,observedEnd.Week)
                    ||end.Proof is null||end.Proof.RunId!=source.Entry.RunId||end.Proof.Mode!=source.Entry.Mode
                    ||end.Proof.Dungeon!=source.Entry.Dungeon||end.Proof.ResourceHash!=source.Entry.ModeHash
                    ||JsonSerializer.Serialize(end)!=receipt.Input)
                    throw new InvalidDataException("Oculus entry end conflicts with its unique earlier admission and observation");
                LocalOculusRitualRules.ValidateProof(end.Proof);
                if(end.Reason==LocalOculusEntryEndReason.Timeout)
                {
                    if(!end.Proof.Expired||ledger.DailyCredits.Contains(end.RunId)||ledger.WeeklyCredits.Contains(end.RunId))
                        throw new InvalidDataException("Oculus timeout proof is unexpired or its allowance was already restored");
                    ledger.Release(source.Entry);
                }
                ledger.Ends.Add(end.RunId,end);ledger.LatestDay=end.Day;ledger.LatestWeek=end.Week;version2=true;
                continue;
            }
            var entry=Parse<LocalOculusEntryReceipt>(receipt.Input);
            var observed=Periods(entry.EnteredAt);
            uint dungeon=entry.Mode switch {0=>LocalOculusRewardRules.Normal,2=>LocalOculusRewardRules.Guide,6=>LocalOculusRewardRules.Single,_=>0};
            bool legacy=entry.Policy==LegacyPolicy,unlimited=entry.Policy==UnlimitedPolicy;
            long dayTicket=legacy?entry.DailyOrdinal:entry.DailyTicket,weekTicket=legacy?entry.WeeklyOrdinal:entry.WeeklyTicket;
            if((!legacy&&!unlimited&&entry.Policy!=Policy)||legacy&&(version2||entry.DailyTicket!=0||entry.WeeklyTicket!=0)
                ||entry.Owner==Guid.Empty||entry.Epoch<=0||entry.CharacterId!=assets.CharacterId
                ||entry.SelectionGeneration<=0||entry.RunId==Guid.Empty||dungeon==0||entry.Dungeon!=dungeon
                ||!Hash(entry.ModeHash)||!Hash(entry.DungeonHash)||entry.ActorFirst<402||entry.StartX>=5||entry.StartY>=3||entry.StartMap==0
                ||entry.EnteredAt.Offset!=TimeSpan.Zero||observed.Day<20000101||observed.Week<19991230
                ||entry.Day!=Math.Max(ledger.LatestDay,observed.Day)||entry.Week!=Math.Max(ledger.LatestWeek,observed.Week)
                ||entry.DailyLimit is <1 or >127||entry.WeeklyLimit is <1 or >127
                ||!unlimited&&(entry.DailyOrdinal!=ledger.Days.GetValueOrDefault(entry.Day)+1||entry.DailyOrdinal>entry.DailyLimit
                    ||entry.WeeklyOrdinal!=ledger.Weeks.GetValueOrDefault(entry.Week)+1||entry.WeeklyOrdinal>entry.WeeklyLimit
                    ||dayTicket!=NextTicket(ledger.DayTickets,entry.Day)||weekTicket!=NextTicket(ledger.WeekTickets,entry.Week))
                ||unlimited&&(entry.DailyOrdinal!=0||entry.WeeklyOrdinal!=0||entry.DailyTicket!=0||entry.WeeklyTicket!=0)
                ||entry.FatigueCost==0||entry.FatigueBefore<entry.FatigueCost||entry.FatigueAfter!=entry.FatigueBefore-entry.FatigueCost
                ||pair.Key!=RunKey(entry.RunId)||receipt.Result!=Result||ledger.Sources.ContainsKey(entry.RunId)
                ||JsonSerializer.Serialize(entry)!=receipt.Input)
                throw new InvalidDataException("Oculus entry receipt conflicts with its frozen source or contiguous limits");
            foreach(string key in unlimited?Array.Empty<string>():new[]{DayKey(entry.Day,dayTicket),WeekKey(entry.Week,weekTicket)})
                if(!markers.Add(key)||!assets.Receipts.TryGetValue(key,out var marker)
                    ||!LocalItemRules.SameReceipt(receipt with {Key=key},marker))
                    throw new InvalidDataException("Oculus entry lacks its jointly committed daily and weekly markers");
            ledger.LatestDay=entry.Day;ledger.LatestWeek=entry.Week;
            if(!unlimited)
            {
                ledger.Days[entry.Day]=entry.DailyOrdinal;ledger.Weeks[entry.Week]=entry.WeeklyOrdinal;
                ledger.DayTickets[entry.Day]=dayTicket;ledger.WeekTickets[entry.Week]=weekTicket;
            }
            ledger.Sources.Add(entry.RunId,new(entry,receipt));version2|=!legacy;
        }
        if(assets.Receipts.Keys.Any(key=>(key.StartsWith(DayPrefix,StringComparison.Ordinal)||key.StartsWith(WeekPrefix,StringComparison.Ordinal))&&!markers.Contains(key)))
            throw new InvalidDataException("Oculus entry counter has no complete run source");
        return ledger;
    }
    private static T Parse<T>(string input) where T:class
    {
        try{return JsonSerializer.Deserialize<T>(input)??throw new InvalidDataException("Oculus ledger receipt is absent");}
        catch(JsonException error){throw new InvalidDataException("Oculus ledger receipt is malformed",error);}
    }
    private static long NextTicket(Dictionary<long,long> tickets,long period)
    {
        long prior=tickets.GetValueOrDefault(period);
        if(prior==long.MaxValue)throw new InvalidDataException("Oculus entry ticket space is exhausted");
        return prior+1;
    }
    private static bool Hash(string value)=>value is {Length:64}&&value.All(Uri.IsHexDigit);
}
