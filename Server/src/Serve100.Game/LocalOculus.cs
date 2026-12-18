using System.Collections.Immutable;
using System.Diagnostics;
using System.Security.Cryptography;

namespace Serve100.Game;

public enum LocalOculusPhase { None, Recruiting, Starting, Running, Cleared, Failed }

/// <summary>The actual local party under this connection's serial owner. Channel
/// positions are projections and never replace the character's durable town.</summary>
public sealed record LocalOculusState(Guid Owner,long Epoch,ushort CharacterId,long SelectionGeneration,
    Guid PartyId,ushort PartyIndex,ushort Mode,LocalOculusPhase Phase,
    byte TitleStyleRaw,ImmutableArray<byte> TitleBytes,byte OptionsRaw,string SourceHash) : IModuleState
{
    public ImmutableArray<ushort> Members { get; init; }=[];
    public long ArmedAtTimestamp { get; init; }
    public LocalOculusRitualState? Ritual { get; init; }
    public byte PrayerProgress { get; init; }
    public LocalOculusSceneState? Scenes { get; init; }
    public LocalOculusCoinState? Coins { get; init; }
    public LocalOculusLayout? Layout { get; init; }
    public long ClearedAtTimestamp { get; init; }
    public static LocalOculusState Empty { get; }=new(Guid.Empty,0,0,0,Guid.Empty,0,0,
        LocalOculusPhase.None,0,[],0,string.Empty);
    public bool Current(LocalAccountSnapshot account,LocalChannelState? channel)=>Owner==account.OwnerGuid
        &&Epoch==account.Epoch&&CharacterId==account.Selected?.Id&&PartyId!=Guid.Empty
        &&channel is {Kind:LocalChannelKind.Oculus,Ready:true}
        &&SelectionGeneration==channel.SelectionGeneration&&Phase!=LocalOculusPhase.None;
}

public sealed record LocalOculusCreateCommand(ushort Mode,byte TitleStyleRaw,
    ImmutableArray<byte> TitleBytes,byte OptionsRaw,bool SupportedOptions) : SessionCommand;
public sealed record LocalOculusStartCommand : SessionCommand;
public sealed record LocalOculusFailCommand : SessionCommand
{ public Guid? ExpectedStartingPartyId { get; init; } }
public sealed record LocalOculusClockCommand(Guid RunId) : SessionCommand;
public enum LocalOculusStatus { Created,CreateReplay,StartArmed,StartReplay,Failed,FailReplay,Rejected,TimedOut,RitualUpdated,ClockIgnored,Retreated,RetreatReplay,ChoicePreview }
public sealed record LocalOculusOutcome(LocalOculusStatus Result,LocalAccountSnapshot Account,
    LocalOculusState? Party,bool Apply=false,string? Reason=null) : IModuleOutcome
{
    public LocalDungeonState? ResetSelector { get; init; }
    public LocalAssetsSnapshot? Assets { get; init; }
    public LocalOculusEntryCounts? Counts { get; init; }
    public LocalTownPoint? LobbyPoint { get; init; }
    public LocalTownRecovery? Recovery { get; init; }
    public bool ClearSceneState { get; init; }
    string IModuleOutcome.Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges
    {
        get
        {
            if(!Apply||Party is not {} party)return [];
            ImmutableArray<IModuleState> changes=Assets is null?[party]:[Account,Assets,party];
            if(Recovery is {} recovery)changes=changes.Add(recovery);
            if(ClearSceneState)changes=changes.Add(LocalDungeonSettlementState.Empty).Add(LocalDungeonPendingConfirmationState.Empty);
            return ResetSelector is {} selector?changes.Add(selector):changes;
        }
    }
}

/// <summary>Native party creation and the pre-entry animation under the existing
/// serial owner. Arming does not consume entry limits or fatigue; those must be
/// committed together when a dungeon entry is admitted.</summary>
public sealed partial class LocalOculusExecutor(ILocalEntryStore store,ILocalOculusCatalog catalog,
    ICommandExecutor inner,bool enabled,Func<DateTimeOffset>? clock=null,ILocalAssetsStore? assetsStore=null,TimeProvider? timeProvider=null,
    Func<long>? deathClock=null) : ICommandExecutor
{
    private readonly TimeProvider _time=timeProvider??TimeProvider.System;
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is LocalOculusClockCommand tick)return await Tick(tick,context,token);
        if(command is LocalCoinRevivalCommand revive&&context.Snapshot.Get<LocalChannelState>()?.Kind==LocalChannelKind.Oculus)
            return await Revive(revive,context,token);
        if(command is LocalPlayerDeathCommand lateDeath&&context.Snapshot.Get<LocalChannelState>()?.Kind==LocalChannelKind.Oculus
            &&context.Snapshot.Get<LocalOculusState>()?.Phase==LocalOculusPhase.Cleared)
            return await CompletedPlayerDeath(lateDeath,context,token);
        if(command is LocalPlayerDeathCommand&&context.Snapshot.Get<LocalChannelState>()?.Kind==LocalChannelKind.Oculus)
            return await ProjectPlayerDeath(command,context,token);
        if(command is LocalDungeonSettlementExitCommand retreat&&context.Snapshot.Get<LocalChannelState>()?.Kind==LocalChannelKind.Oculus
            &&context.Snapshot.Get<LocalOculusState>()?.Phase!=LocalOculusPhase.Cleared)
            return await Retreat(retreat,context,token);
        if(command is LocalDungeonBossConfirmationCommand confirmation&&context.Snapshot.Get<LocalChannelState>()?.Kind==LocalChannelKind.Oculus
            &&context.Snapshot.Get<LocalDungeonState>() is not {Phase:not LocalDungeonPhase.Idle})
            return await RejectRetiredConfirmation(confirmation,context,token);
        if(command is LocalDeathExpiryCommand or LocalDungeonReturnCommand
            &&context.Snapshot.Get<LocalChannelState>()?.Kind==LocalChannelKind.Oculus
            &&context.Snapshot.Get<LocalOculusState>()?.Phase==LocalOculusPhase.Running)
            return await DeathRetreat(command,context,token);
        // The authorized GM executor translates its actor command into a death
        // below this wrapper. Keep that prepared effect under the same Oculus
        // clock, bonus and terminal-clear publication as native death reports.
        if(command is LocalDungeonDeathCommand or LocalGmKillActorCommand
            &&context.Snapshot.Get<LocalChannelState>()?.Kind==LocalChannelKind.Oculus)
            return await Death(command,context,token);
        if(command is LocalDungeonMoveCommand move&&context.Snapshot.Get<LocalChannelState>()?.Kind==LocalChannelKind.Oculus)
            return await Move(move,context,token);
        // A special-channel projection must never open an ordinary selector at
        // the character's unrelated saved town. Native C15 acknowledges the
        // already prepared client selection; C16 owns the eventual durable entry.
        if(command is LocalDungeonSelectCommand or LocalDungeonEnterCommand
            &&context.Snapshot.Get<LocalChannelState>()?.Kind==LocalChannelKind.Oculus)
        {
            var state=context.Snapshot.Get<LocalAccountSnapshot>();
            if(state?.Selected is not {} selected||!LocalEntryRules.Owns(state,context.SessionId))throw new LocalEntryLeaseException();
            var durable=await store.ReadLocalEntryAsync(context.SessionId,state.Epoch,token);token.ThrowIfCancellationRequested();
            if(durable.Selected?.Id!=selected.Id||durable.Selected.Revision!=selected.Revision)throw new LocalEntryLeaseException();
            if(command is LocalDungeonSelectCommand select)return await Select(select,context,state,token);
            return await Enter((LocalDungeonEnterCommand)command,context,state,token);
        }
        if(command is not (LocalOculusCreateCommand or LocalOculusStartCommand or LocalOculusFailCommand))
            return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var channel=context.Snapshot.Get<LocalChannelState>();var party=context.Snapshot.Get<LocalOculusState>();
        CommandEffect Result(LocalOculusStatus result,LocalOculusState? next=null,bool apply=false,string? reason=null,LocalDungeonState? reset=null)
            =>new("LocalOculus",new LocalOculusOutcome(result,account,next??party,apply,reason){ResetSelector=reset});
        CommandEffect Reject(string reason)=>Result(LocalOculusStatus.Rejected,reason:reason);
        if(!LocalEntryRules.Owns(account,context.SessionId))throw new LocalEntryLeaseException();
        var current=await store.ReadLocalEntryAsync(context.SessionId,account.Epoch,token);
        token.ThrowIfCancellationRequested();
        if(current.Selected?.Id!=account.Selected?.Id||current.Selected?.Revision!=account.Selected?.Revision)
            throw new LocalEntryLeaseException();
        if(command is LocalOculusFailCommand {ExpectedStartingPartyId:{} expected}
            &&(party?.Current(account,channel)!=true||party.PartyId!=expected||party.Phase!=LocalOculusPhase.Starting))
            return Result(LocalOculusStatus.ClockIgnored);
        if(account.Selected is not {} character)return Reject("Oculus party requires a selected character");
        if(command is LocalOculusFailCommand&&party?.Current(account,channel)==true&&party.Phase==LocalOculusPhase.Running)
            return await EndRun(context,account,party,token);
        if(command is LocalOculusFailCommand&&party?.Current(account,channel)==true&&party.Phase==LocalOculusPhase.Failed)
            return Result(LocalOculusStatus.FailReplay);
        if(!enabled||account.Phase!=LocalEntryPhase.TownReady
            ||channel is not {Kind:LocalChannelKind.Oculus,Ready:true,Position:{}}
            ||!LocalOculusLobbyRules.Eligible(character,channel.RelaxedClient110Admission)||character.Gameplay.Progression.Hp==0
            ||context.Snapshot.Get<LocalTownRecovery>()?.Current(account)==true
            ||context.Snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle} active
                &&!OwnsSelector(active,account,party,channel)
            ||context.Snapshot.Get<LocalFateState>()?.Current(account)==true
            ||context.Snapshot.Get<LocalArcadeState>() is {Closed:false} arcade&&arcade.BelongsTo(account))
            return Reject("Oculus party requires the qualified current character in its ready channel lobby");
        bool owns=party?.Current(account,channel)==true;
        switch(command)
        {
            case LocalOculusCreateCommand create:
                var definition=catalog.Get(create.Mode);
                if(!create.SupportedOptions||create.Mode is not (0 or 2 or 6)||definition is null
                    ||definition.SourceCoinLimit is <1 or >byte.MaxValue
                    ||create.TitleBytes.IsDefault||create.TitleBytes.Length>128||(create.OptionsRaw&0xF8)!=0
                    ||definition.SourceHash.Length!=64||!definition.SourceHash.All(Uri.IsHexDigit))
                    return Reject("Unsupported Oculus creation options or unavailable prepared mode");
                if(!SameArea(channel.Position,LocalOculusLobbyRules.RecruitPoint(catalog)))
                    return Reject("Oculus parties can only be created at the prepared recruiting point");
                if(owns&&party!.Phase is not (LocalOculusPhase.Failed or LocalOculusPhase.Cleared))
                    return party.Mode==create.Mode&&party.TitleStyleRaw==create.TitleStyleRaw
                        &&party.OptionsRaw==create.OptionsRaw&&party.TitleBytes.AsSpan().SequenceEqual(create.TitleBytes.AsSpan())
                        &&party.SourceHash==definition.SourceHash
                        ?Result(LocalOculusStatus.CreateReplay):Reject("A different Oculus party is already active");
                // The index cannot alias a previous party during this connection,
                // even after a same-character selection generation has expired.
                bool priorIndex=party?.Owner==context.SessionId;
                if(priorIndex&&party!.PartyIndex==ushort.MaxValue)return Reject("Reconnect before creating another Oculus party");
                ushort index=priorIndex?checked((ushort)(party!.PartyIndex+1)):(ushort)1;
                return Result(LocalOculusStatus.Created,new(context.SessionId,account.Epoch,character.Id,
                    channel.SelectionGeneration,Guid.NewGuid(),index,create.Mode,LocalOculusPhase.Recruiting,
                    create.TitleStyleRaw,create.TitleBytes,create.OptionsRaw,definition.SourceHash){Members=[character.Id]},true);
            case LocalOculusStartCommand:
                if(!owns||party is null)return Reject("No current Oculus party");
                var mode=LocalOculusLayoutRules.Resolve(catalog,party);
                if(mode is null||mode.SourceHash!=party.SourceHash||!SameArea(channel.Position,LocalOculusLobbyRules.WaitingPoint(catalog,party.Mode)))
                    return Reject("Oculus start requires its unchanged prepared waiting area");
                if(party.Phase==LocalOculusPhase.Starting)return Result(LocalOculusStatus.StartReplay);
                if(party.Phase!=LocalOculusPhase.Recruiting||party.Members.IsDefaultOrEmpty
                    ||party.Members.Distinct().Count()!=party.Members.Length||!party.Members.Contains(character.Id)
                    ||party.Members.Length<mode.Rules.MinimumMembers)
                    return Reject("Oculus party does not have the resource-required real members");
                var now=(clock??(()=>DateTimeOffset.UtcNow))();
                var entryAssets=assetsStore??store as ILocalAssetsStore;
                if(entryAssets is null)return Reject("Oculus entry counters are unavailable");
                try
                {
                    var assets=await entryAssets.ReadAssetsAsync(account,token);
                    LocalAssetsRules.Validate(assets,account);
                    var counts=LocalOculusEntryRules.Read(assets,now);
                    if(!mode.Rules.UnlimitedChallenges)LocalOculusGuideBindingRules.EnsureCanEnter(assets,party.Mode,counts.Week);
                    if(!mode.Rules.UnlimitedChallenges&&(counts.DailyUsed>=mode.Rules.DailyEntryLimit||counts.WeeklyUsed>=mode.Rules.WeeklyEntryLimit))
                        return Reject("Oculus shared daily or weekly entry limit is exhausted");
                }
                catch(InvalidDataException error){return Reject(error.Message);}
                // This read only gates the animation. Admission still rechecks
                // the durable ledger and charges in its existing transaction.
                var progression=LocalProgressionRules.RefreshFatigue(character.Gameplay.Progression,now);
                if(progression.Fatigue<mode.Rules.NeedFatigue)return Reject("Insufficient fatigue for Oculus entry");
                return Result(LocalOculusStatus.StartArmed,party with {Phase=LocalOculusPhase.Starting,
                    ArmedAtTimestamp=_time.GetTimestamp()},true);
            case LocalOculusFailCommand:
                if(!owns)return Reject("No current Oculus party");
                if(party!.Phase==LocalOculusPhase.Failed)return Result(LocalOculusStatus.FailReplay);
                if(party.Phase is not (LocalOculusPhase.Recruiting or LocalOculusPhase.Starting))
                    return Reject("An admitted Oculus run must be ended by its dungeon owner");
                return Result(LocalOculusStatus.Failed,party with {Phase=LocalOculusPhase.Failed,ArmedAtTimestamp=0},true,
                    reset:OwnsSelector(context.Snapshot.Get<LocalDungeonState>(),account,party,channel)?LocalDungeonState.Empty:null);
            default:throw new InvalidOperationException("Unregistered Oculus party command");
        }
    }

    private async ValueTask<CommandEffect> Move(LocalDungeonMoveCommand command,CommandContext context,CancellationToken token)
    {
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var run=context.Snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty;
        CommandEffect Reject(string reason)=>new("LocalDungeon",new LocalDungeonOutcome(LocalDungeonStatus.Rejected,account,run,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))throw new LocalEntryLeaseException();
        var current=await store.ReadLocalEntryAsync(context.SessionId,account.Epoch,token);token.ThrowIfCancellationRequested();
        if(current.Selected?.Id!=account.Selected?.Id||current.Selected?.Revision!=account.Selected?.Revision)throw new LocalEntryLeaseException();
        var party=context.Snapshot.Get<LocalOculusState>();
        if(!enabled||assetsStore is null||party is null)return Reject("Oculus movement resources are unavailable");
        try
        {
            var mode=LocalOculusLayoutRules.Resolve(catalog,party);
            if(mode is null)return Reject("Oculus movement mode is unavailable");
            // Preassembled scenes retain the existing ordinary-door owner.
            if(!mode.UsesPublishedLayout)return await inner.ExecuteAsync(command,context,token);
            var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
            if(assets is null||!assets.Current(account))assets=await assetsStore.ReadAssetsAsync(account,token);
            token.ThrowIfCancellationRequested();
            var changed=LocalOculusNavigationRules.Move(account,assets,context.Snapshot.Get<LocalChannelState>(),party,mode,run,
                context.Snapshot.Get<LocalTownRecovery>(),command,_time.GetTimestamp(),_time.TimestampFrequency);
            bool replay=ReferenceEquals(changed,run);
            return new("LocalDungeon",new LocalDungeonOutcome(replay?LocalDungeonStatus.RoomReplay:LocalDungeonStatus.RoomStarted,account,changed,!replay)
                {Oculus=party,Assets=assets});
        }
        catch(InvalidDataException error){return Reject(error.Message);}
    }

    private async ValueTask<CommandEffect> Tick(LocalOculusClockCommand command,CommandContext context,CancellationToken token)
    {
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var party=context.Snapshot.Get<LocalOculusState>();var run=LocalOculusSceneRules.EffectiveRun(party,context.Snapshot.Get<LocalDungeonState>());
        CommandEffect Ignored()=>new("LocalOculus",new LocalOculusOutcome(LocalOculusStatus.ClockIgnored,account,party));
        if(party?.Phase==LocalOculusPhase.Starting)
            return await StartAfterCountdown(command,context,account,party,token);
        if(!enabled||party?.Current(account,context.Snapshot.Get<LocalChannelState>())!=true||party.Phase!=LocalOculusPhase.Running
            ||run?.Current(account)!=true||run.RunId!=command.RunId||run.RunId!=party.PartyId||run.DungeonCleared||party.Ritual is null)
            return Ignored();
        long observed=_time.GetTimestamp();
        long remaining=LocalOculusRitualRules.Remaining(party.Ritual,observed);
        if(remaining==0)return await EndRun(context,account,party,token);
        byte prayer=LocalOculusRitualRules.Progress(party.Ritual,observed);
        if(prayer==party.PrayerProgress)return Ignored();
        var durable=await store.ReadLocalEntryAsync(context.SessionId,account.Epoch,token);token.ThrowIfCancellationRequested();
        if(durable.Selected?.Id!=account.Selected?.Id||durable.Selected?.Revision!=account.Selected?.Revision)
            throw new LocalEntryLeaseException();
        return new("LocalOculus",new LocalOculusOutcome(LocalOculusStatus.RitualUpdated,
            account,party with {PrayerProgress=prayer},true));
    }

    private async ValueTask<CommandEffect> Death(SessionCommand command,CommandContext context,CancellationToken token)
    {
        var account=context.Snapshot.Get<LocalAccountSnapshot>();var party=context.Snapshot.Get<LocalOculusState>();
        var run=context.Snapshot.Get<LocalDungeonState>();
        if(account is null||party?.Current(account,context.Snapshot.Get<LocalChannelState>())!=true
            ||party.Phase!=LocalOculusPhase.Running||run?.Current(account)!=true||run.RunId!=party.PartyId)
            return await inner.ExecuteAsync(command,context,token);
        var mode=LocalOculusLayoutRules.Resolve(catalog,party);
        long observed=_time.GetTimestamp();
        if(mode is null||mode.SourceHash!=party.SourceHash||party.Ritual is null
            ||LocalOculusRitualRules.Remaining(party.Ritual,observed)==0)
            return new("LocalDungeonCombat",new LocalDungeonCombatOutcome(LocalDungeonCombatStatus.Rejected,account,
                context.Snapshot.Get<LocalAssetsSnapshot>(),run,Reason:"The Oculus ritual has expired or changed"));
        var effect=await inner.ExecuteAsync(command,context,token);
        var success=effect.Prepared?.Success??effect;
        if(success.Outcome is not LocalDungeonCombatOutcome outcome)return effect;
        try
        {
            var next=LocalOculusRitualRules.CommittedDeath(party,mode,outcome,observed,_time.TimestampFrequency);
            if(outcome.Result==LocalDungeonCombatStatus.Accepted&&outcome.Apply&&outcome.Assets is {} committedAssets
                &&outcome.PassiveObjectCode is null&&LocalOculusCoinRules.HasBonus(mode,outcome.Run,outcome.Actor))
            {
                var coins=LocalOculusCoinRules.Read(outcome.Account,committedAssets,next??party,mode,outcome.Run);
                if(coins!=party.Coins)next=(next??party) with {Coins=coins};
            }
            if(next is null)return effect;
            if(next.Ritual is {} ritual)next=next with {PrayerProgress=LocalOculusRitualRules.Progress(ritual,observed)};
            var projected=success with {Outcome=outcome with {Oculus=next}};
            return effect.Prepared is {} prepared?new(effect.Name,Prepared:new RitualPrepared(prepared,projected)):projected;
        }
        catch{effect.Prepared?.Dispose();throw;}
    }

    private sealed class RitualPrepared(IPreparedCommandEffect inner,CommandEffect success):IPreparedCommandEffect
    {
        public CommandEffect Success {get;}=success;
        public CommandEffect? Commit()=>inner.Commit();
        public void Dispose()=>inner.Dispose();
    }

    private async ValueTask<CommandEffect> Revive(LocalCoinRevivalCommand command,CommandContext context,CancellationToken token)
    {
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var party=context.Snapshot.Get<LocalOculusState>();var run=context.Snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty;
        LocalAssetsSnapshot? assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(string reason)=>new("LocalRevival",new LocalRevivalOutcome(LocalRevivalStatus.Rejected,account,assets,run,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))throw new LocalEntryLeaseException();
        var durable=await store.ReadLocalEntryAsync(context.SessionId,account.Epoch,token);token.ThrowIfCancellationRequested();
        if(durable.Selected?.Id!=account.Selected?.Id||durable.Selected?.Revision!=account.Selected?.Revision)throw new LocalEntryLeaseException();
        var mode=party is null?null:LocalOculusLayoutRules.Resolve(catalog,party);
        if(!enabled||assetsStore is null||party?.Current(account,context.Snapshot.Get<LocalChannelState>())!=true
            ||party.Phase!=LocalOculusPhase.Running||party.Scenes?.Parked is not null||mode is null||mode.SourceHash!=party.SourceHash
            ||!LocalRevivalRules.Active(account,run)||run.RunId!=party.PartyId||run.DungeonCleared
            ||account.Selected is not {} character||command.Target!=character.Id)
            return Reject("Oculus revival requires its current admitted character and active scene");
        LocalOculusCoinState before;
        long observed=_time.GetTimestamp();
        try
        {
            assets=await assetsStore.ReadAssetsAsync(account,token);
            var ritual=LocalOculusRitualRules.Proof(account,assets,party,mode,run,observed,_time.TimestampFrequency);
            if(ritual.Expired)return await EndRun(context,account,party,token);
            before=LocalOculusCoinRules.Read(account,assets,party,mode,run);
            if(party.Coins is {} cached&&cached!=before)return Reject("Oculus revival counters differ from committed receipts");
            if(run.Death is not null)
            {
                if(LocalRevivalRules.Due(run,(deathClock??Stopwatch.GetTimestamp)(),Stopwatch.Frequency))
                    return await DeathRetreat(new LocalDungeonReturnCommand(true),context,token);
                if(before.Used>=before.Total)return Reject("The Oculus challenge revival budget is exhausted");
            }
        }
        catch(InvalidDataException error){return Reject(error.Message);}
        CommandEffect effect;
        try{effect=await inner.ExecuteAsync(command,context,token);}
        catch(LocalEntryPersistenceException){return Reject("Oculus revival preparation rolled back");}
        var success=effect.Prepared?.Success??effect;
        if(success.Outcome is not LocalRevivalOutcome outcome)return effect;
        if(outcome.Result==LocalRevivalStatus.Returned)
        {
            // The existing revival owner rechecks its death clock. It may
            // cross ten seconds while this request is being prepared. Discard
            // its uncommitted ordinary return before planning the Oculus one;
            // never publish an empty run without retaining the challenge.
            if(effect.Prepared is not {} returning)
                throw new InvalidDataException("Oculus revival received an unprepared ordinary return");
            returning.Dispose();
            return await DeathRetreat(new LocalDungeonReturnCommand(true),context,token);
        }
        if(outcome.Result is not (LocalRevivalStatus.Revived or LocalRevivalStatus.Replay))return effect;
        try
        {
            var after=LocalOculusCoinRules.Read(outcome.Account,outcome.Assets??assets,party,mode,outcome.Run);
            int spent=outcome.Result==LocalRevivalStatus.Revived?1:0;
            if(after.Total!=before.Total||after.Used!=before.Used+spent)
                throw new InvalidDataException("Oculus revival did not commit exactly one shared usage");
            var next=party with {Coins=after,PrayerProgress=LocalOculusRitualRules.Progress(party.Ritual!,observed)};
            var projected=success with {Outcome=outcome with {Oculus=next}};
            return effect.Prepared is {} prepared?new(effect.Name,Prepared:new RitualPrepared(prepared,projected)):projected;
        }
        catch{effect.Prepared?.Dispose();throw;}
    }

    private async ValueTask<CommandEffect> ProjectPlayerDeath(SessionCommand command,CommandContext context,CancellationToken token)
    {
        var effect=await inner.ExecuteAsync(command,context,token);
        var success=effect.Prepared?.Success??effect;
        var party=context.Snapshot.Get<LocalOculusState>();
        if(success.Outcome is not LocalRevivalOutcome {Result:LocalRevivalStatus.Dead,Assets:{} assets} outcome
            ||party is not {Phase:LocalOculusPhase.Running,Scenes.Parked:null}||party.PartyId!=outcome.Run.RunId
            ||LocalOculusLayoutRules.Resolve(catalog,party) is not {} mode||mode.SourceHash!=party.SourceHash)
            return effect;
        LocalOculusCoinState coins;
        try{coins=LocalOculusCoinRules.Read(outcome.Account,assets,party,mode,outcome.Run);}
        catch(InvalidDataException){return effect;}
        if(party.Coins is {} cached&&cached!=coins)return effect;
        var projected=success with {Outcome=outcome with {SharedCoinAllowance=new(coins.Total,coins.Used)}};
        return effect.Prepared is {} prepared?new(effect.Name,Prepared:new RitualPrepared(prepared,projected)):projected;
    }

    private async ValueTask<CommandEffect> CompletedPlayerDeath(LocalPlayerDeathCommand command,CommandContext context,CancellationToken token)
    {
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var party=context.Snapshot.Get<LocalOculusState>();var run=context.Snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty;
        LocalAssetsSnapshot? assets=null;
        CommandEffect Result(LocalRevivalStatus status,string reason)=>new("LocalRevival",new LocalRevivalOutcome(status,account,assets,run,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))throw new LocalEntryLeaseException();
        var durable=await store.ReadLocalEntryAsync(context.SessionId,account.Epoch,token);token.ThrowIfCancellationRequested();
        if(durable.Selected?.Id!=account.Selected?.Id||durable.Selected?.Revision!=account.Selected?.Revision)throw new LocalEntryLeaseException();
        var mode=party is null?null:LocalOculusLayoutRules.Resolve(catalog,party);
        if(!enabled||assetsStore is null||mode is null||party?.Current(account,context.Snapshot.Get<LocalChannelState>())!=true
            ||command.RelatedActor!=0&&command.RelatedActor!=account.Selected?.Id)
            return Result(LocalRevivalStatus.Rejected,"Late Oculus player death lacks its completed owner");
        try
        {
            assets=await assetsStore.ReadAssetsAsync(account,token);
            if(run.Phase==LocalDungeonPhase.Idle)
                return Result(LocalRevivalStatus.Ignored,"Late player death cannot replace the returned Oculus completion");
            _=LocalOculusClearRules.Qualify(account,assets,party,mode,run);
            return Result(LocalRevivalStatus.Ignored,"Late player death cannot replace a committed Oculus clear");
        }
        catch(InvalidDataException error){return Result(LocalRevivalStatus.Rejected,error.Message);}
    }

    private async ValueTask<CommandEffect> RejectRetiredConfirmation(LocalDungeonBossConfirmationCommand command,CommandContext context,CancellationToken token)
    {
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        if(!LocalEntryRules.Owns(account,context.SessionId))throw new LocalEntryLeaseException();
        var durable=await store.ReadLocalEntryAsync(context.SessionId,account.Epoch,token);token.ThrowIfCancellationRequested();
        if(durable.Selected?.Id!=account.Selected?.Id||durable.Selected?.Revision!=account.Selected?.Revision)throw new LocalEntryLeaseException();
        return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.Rejected,account,
            context.Snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty,null,Reason:"The Oculus scene has already been retired")
            {ConfirmationActor=command.Actor});
    }

    private async ValueTask<CommandEffect> DeathRetreat(SessionCommand command,CommandContext context,CancellationToken token)
    {
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var run=context.Snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty;var party=context.Snapshot.Get<LocalOculusState>();
        CommandEffect Ignored()=>new("LocalRevival",new LocalRevivalOutcome(LocalRevivalStatus.Ignored,account,
            context.Snapshot.Get<LocalAssetsSnapshot>(),run));
        CommandEffect Reject(string reason)=>new("LocalOculus",new LocalOculusOutcome(LocalOculusStatus.Rejected,account,party,Reason:reason));
        if(command is LocalDeathExpiryCommand expiry&&(expiry.Run!=run.RunId||expiry.Cycle!=run.DeathCycle
            ||!LocalRevivalRules.Due(run,(deathClock??Stopwatch.GetTimestamp)(),Stopwatch.Frequency)))return Ignored();
        if(!LocalEntryRules.Owns(account,context.SessionId))throw new LocalEntryLeaseException();
        var durable=await store.ReadLocalEntryAsync(context.SessionId,account.Epoch,token);token.ThrowIfCancellationRequested();
        if(durable.Selected?.Id!=account.Selected?.Id||durable.Selected?.Revision!=account.Selected?.Revision)throw new LocalEntryLeaseException();
        if(!enabled||assetsStore is null||party?.Current(account,context.Snapshot.Get<LocalChannelState>())!=true
            ||party.Phase!=LocalOculusPhase.Running||account.Selected is not {} character)
            return Reject("Oculus death return requires its current admitted owner");
        if(command is LocalDungeonReturnCommand&&party.Scenes?.Parked is not null)
            return new("LocalOculus",new LocalOculusOutcome(LocalOculusStatus.RetreatReplay,account,party)
                {LobbyPoint=LocalOculusLobbyRules.WaitingPoint(catalog,party.Mode)});
        var mode=LocalOculusLayoutRules.Resolve(catalog,party);
        if(mode is null||mode.SourceHash!=party.SourceHash||!run.Current(account)||run.RunId!=party.PartyId
            ||run.Phase!=LocalDungeonPhase.Ready||run.Death is null||character.Gameplay.Progression.Hp!=0
            ||run.DungeonCleared||party.Scenes is not {} scenes)
            return Reject("Oculus death return has no current committed player death");
        try
        {
            var assets=await assetsStore.ReadAssetsAsync(account,token);
            var proof=LocalOculusRitualRules.Proof(account,assets,party,mode,run,_time.GetTimestamp(),_time.TimestampFrequency);
            if(proof.Expired)return await EndRun(context,account,party,token);
            // Reuse the existing death-return HP/MP policy, but preserve the
            // admitted Oculus challenge instead of abandoning its run owner.
            var restored=character with {State=0,Gameplay=character.Gameplay with {Progression=character.Gameplay.Progression with
                {Hp=checked((uint)character.Stats.Get("hp_max")),Mp=checked((uint)character.Stats.Get("mp_max"))}}};
            var write=await assetsStore.PrepareGameplayChangeAsync(account,assets,restored,assets,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,restored,assets);
                var parked=party with {Scenes=scenes with {Parked=run with {Death=null,LastRevived=false},ResumeSelected=false}};
                var success=new CommandEffect("LocalOculus",new LocalOculusOutcome(LocalOculusStatus.Retreated,write.ProposedAccount,parked,true)
                    {Assets=write.ProposedAssets,ResetSelector=LocalDungeonState.Empty,ClearSceneState=true,
                        Recovery=new(account.OwnerGuid,account.Epoch,character.Id,run.RunId),LobbyPoint=LocalOculusLobbyRules.WaitingPoint(catalog,party.Mode)});
                return new("LocalOculus",Prepared:new EndPrepared(write,success,Reject("Oculus death return commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(InvalidDataException error){return Reject(error.Message);}
        catch(LocalEntryPersistenceException){return Reject("Oculus death return preparation rolled back");}
    }

    private async ValueTask<CommandEffect> Retreat(LocalDungeonSettlementExitCommand command,CommandContext context,CancellationToken token)
    {
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var party=context.Snapshot.Get<LocalOculusState>();var active=context.Snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty;
        CommandEffect Reject(string reason)=>new("LocalOculus",new LocalOculusOutcome(LocalOculusStatus.Rejected,account,party,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))throw new LocalEntryLeaseException();
        var durable=await store.ReadLocalEntryAsync(context.SessionId,account.Epoch,token);token.ThrowIfCancellationRequested();
        if(durable.Selected?.Id!=account.Selected?.Id||durable.Selected?.Revision!=account.Selected?.Revision)throw new LocalEntryLeaseException();
        var channel=context.Snapshot.Get<LocalChannelState>();
        bool preview110=command.Action==2&&command.Option==2&&command.CompleteBody.Length==3
            &&command.CompleteBody[0]==2&&command.CompleteBody[1]==2&&command.CompleteBody[2]<=1;
        if(!enabled||assetsStore is null||party?.Current(account,channel)!=true
            ||party.Phase!=LocalOculusPhase.Running
            ||!preview110&&(command.Action!=1||command.Option!=2||!command.CompleteBody.AsSpan().SequenceEqual(new byte[]{1,2,1}))
            ||account.Selected is not {} character||character.Gameplay.Progression.Hp==0
            ||!LocalOculusLobbyRules.Eligible(character,channel?.RelaxedClient110Admission==true))return Reject("Oculus retreat requires the current living admitted party and exact native choice");
        if(preview110)return new("LocalOculus",new LocalOculusOutcome(LocalOculusStatus.ChoicePreview,account,party));
        var mode=LocalOculusLayoutRules.Resolve(catalog,party);var source=LocalOculusSceneRules.EffectiveRun(party,active);
        if(mode is null||mode.SourceHash!=party.SourceHash||source?.Current(account)!=true||source.RunId!=party.PartyId
            ||source.Phase!=LocalDungeonPhase.Ready||source.Death is not null||source.InCinematicLayer||source.DungeonCleared
            ||source.Room is not {} room||!source.InitializedRooms.Contains((room.X,room.Y))
            ||context.Snapshot.Get<LocalDungeonSettlementState>()?.Current(account,source)==true)
            return Reject("Oculus retreat requires its unchanged confirmed running scene");
        try
        {
            var assets=await assetsStore.ReadAssetsAsync(account,token);
            var proof=LocalOculusRitualRules.Proof(account,assets,party,mode,source,_time.GetTimestamp(),_time.TimestampFrequency);
            if(proof.Expired)return Reject("The Oculus ritual has expired");
            if(party.Scenes?.Parked is not null)
                return new("LocalOculus",new LocalOculusOutcome(LocalOculusStatus.RetreatReplay,account,party));
            var scenes=party.Scenes??LocalOculusSceneRules.Start(source);
            var parked=party with {Scenes=scenes with {Parked=source,ResumeSelected=false}};
            return new("LocalOculus",new LocalOculusOutcome(LocalOculusStatus.Retreated,account,parked,true)
            {ResetSelector=LocalDungeonState.Empty,Recovery=new(account.OwnerGuid,account.Epoch,character.Id,source.RunId),
                LobbyPoint=LocalOculusLobbyRules.WaitingPoint(catalog,party.Mode),ClearSceneState=true});
        }
        catch(InvalidDataException error){return Reject(error.Message);}
    }

    private LocalOculusModeDefinition? ResumeMode(CommandContext context,LocalAccountSnapshot account,LocalOculusState party,LocalDungeonState active)
    {
        var channel=context.Snapshot.Get<LocalChannelState>();var mode=LocalOculusLayoutRules.Resolve(catalog,party);
        if(!enabled||assetsStore is null||active.Phase!=LocalDungeonPhase.Idle||account.Phase!=LocalEntryPhase.TownReady
            ||party.Current(account,channel)!=true||party.Phase!=LocalOculusPhase.Running||party.Scenes?.Parked is not {} parked
            ||parked.Current(account)!=true||parked.Death is not null||parked.DungeonCleared
            ||account.Selected is not {} character||character.Gameplay.Progression.Hp==0||!LocalOculusLobbyRules.Eligible(character,channel?.RelaxedClient110Admission==true)
            ||context.Snapshot.Get<LocalTownRecovery>()?.Current(account)==true
            ||context.Snapshot.Get<LocalFateState>()?.Current(account)==true
            ||context.Snapshot.Get<LocalArcadeState>() is {Closed:false} arcade&&arcade.BelongsTo(account)
            ||mode is null||mode.SourceHash!=party.SourceHash
            ||!SameArea(channel?.Position,LocalOculusLobbyRules.WaitingPoint(catalog,party.Mode))
            ||party.Members.IsDefaultOrEmpty||party.Members.Length<mode.Rules.MinimumMembers
            ||party.Members.Distinct().Count()!=party.Members.Length||!party.Members.Contains(character.Id))return null;
        return mode;
    }

    private async ValueTask<CommandEffect> SelectResume(LocalDungeonSelectCommand command,CommandContext context,
        LocalAccountSnapshot account,LocalOculusState party,LocalDungeonState active,CancellationToken token)
    {
        CommandEffect Reject(string reason)=>new("LocalDungeon",new LocalDungeonOutcome(LocalDungeonStatus.Rejected,account,active,Reason:reason));
        var mode=ResumeMode(context,account,party,active);
        if(mode is null||command.Target!=mode.Dungeon.Id)return Reject("Oculus continue selection requires the current parked mode and completed native town barrier");
        try
        {
            var scenes=party.Scenes!;
            var assets=await assetsStore!.ReadAssetsAsync(account,token);
            var proof=LocalOculusRitualRules.Proof(account,assets,party,mode,scenes.Parked!,_time.GetTimestamp(),_time.TimestampFrequency);
            if(proof.Expired)return Reject("The Oculus ritual has expired");
            return new("LocalDungeon",new LocalDungeonOutcome(LocalDungeonStatus.SelectorAcknowledged,account,active,!scenes.ResumeSelected)
            {Oculus=party with {Scenes=scenes with {ResumeSelected=true}}});
        }
        catch(InvalidDataException error){return Reject(error.Message);}
    }

    private async ValueTask<CommandEffect> Resume(LocalDungeonEnterCommand command,CommandContext context,
        LocalAccountSnapshot account,LocalOculusState party,LocalDungeonState active,CancellationToken token)
    {
        CommandEffect Reject(string reason)=>new("LocalDungeon",new LocalDungeonOutcome(LocalDungeonStatus.Rejected,account,active,Reason:reason));
        var mode=ResumeMode(context,account,party,active);var scenes=party.Scenes;
        if(mode is null||scenes is not {ResumeSelected:true}||!command.NormalOptions||command.Difficulty!=4||command.ChallengeStage!=0||command.Dungeon!=mode.Dungeon.Id)
            return Reject("Oculus continue requires its unchanged native selection and options");
        try
        {
            var assets=await assetsStore!.ReadAssetsAsync(account,token);long observed=_time.GetTimestamp();
            var proof=LocalOculusRitualRules.Proof(account,assets,party,mode,scenes.Parked!,observed,_time.TimestampFrequency);
            if(proof.Expired)return Reject("The Oculus ritual has expired");
            var plan=LocalOculusSceneRules.Resume(account,assets,party,mode,scenes.Parked!,
                context.Snapshot.Get<LocalDungeonActorSpace>()??new(context.SessionId));
            var resumed=party with {Scenes=plan.Scenes,PrayerProgress=LocalOculusRitualRules.Progress(party.Ritual!,observed)};
            return new("LocalDungeon",new LocalDungeonOutcome(LocalDungeonStatus.EntryResumed,account,plan.Run,true)
            {ActorSpace=plan.Actors,Oculus=resumed});
        }
        catch(InvalidDataException error){return Reject(error.Message);}
    }

    private async ValueTask<CommandEffect> EndRun(CommandContext context,LocalAccountSnapshot account,LocalOculusState party,CancellationToken token)
    {
        var run=LocalOculusSceneRules.EffectiveRun(party,context.Snapshot.Get<LocalDungeonState>())??LocalDungeonState.Empty;
        CommandEffect Reject(string reason)=>new("LocalOculus",new LocalOculusOutcome(LocalOculusStatus.Rejected,account,party,Reason:reason));
        var mode=LocalOculusLayoutRules.Resolve(catalog,party);
        if(assetsStore is null||!enabled||mode is null||mode.SourceHash!=party.SourceHash||!run.Current(account)
            ||run.RunId!=party.PartyId||run.DungeonCleared
            ||party.Phase!=LocalOculusPhase.Running||context.Snapshot.Get<LocalDungeonSettlementState>()?.Current(account,run)==true)
            return Reject("Oculus ending requires the current unchanged uncleared run");
        try
        {
            var assets=await assetsStore.ReadAssetsAsync(account,token);
            long observed=_time.GetTimestamp();
            var proof=LocalOculusRitualRules.Proof(account,assets,party,mode,run,observed,_time.TimestampFrequency);
            var reason=proof.Expired?LocalOculusEntryEndReason.Timeout:LocalOculusEntryEndReason.Forfeit;
            var plan=LocalOculusEntryRules.PlanEnd(account,assets,party,mode,run,(clock??(()=>DateTimeOffset.UtcNow))(),observed,_time.TimestampFrequency,reason);
            var character=account.Selected!;
            var restored=character with {State=0,Gameplay=character.Gameplay with {Progression=character.Gameplay.Progression with
                {Hp=checked((uint)character.Stats.Get("hp_max")),Mp=checked((uint)character.Stats.Get("mp_max"))}}};
            var write=await assetsStore.PrepareGameplayChangeAsync(account,assets,restored,plan.Assets,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,restored,plan.Assets);
                var ended=party with {Phase=LocalOculusPhase.Failed,PrayerProgress=proof.Expired?(byte)100:party.PrayerProgress,
                    Scenes=party.Scenes is {} scenes?scenes with {Parked=null,ResumeSelected=false}:null};
                var success=new CommandEffect("LocalOculus",new LocalOculusOutcome(proof.Expired?LocalOculusStatus.TimedOut:LocalOculusStatus.Failed,
                    write.ProposedAccount,ended,true){Assets=write.ProposedAssets,ResetSelector=LocalDungeonState.Empty,
                        Counts=plan.Counts,LobbyPoint=LocalOculusLobbyRules.WaitingPoint(catalog,party.Mode),
                        Recovery=new(account.OwnerGuid,account.Epoch,character.Id,run.RunId)});
                return new("LocalOculus",Prepared:new EndPrepared(write,success,new("LocalOculus",new LocalOculusOutcome(LocalOculusStatus.Rejected,
                    account,party,Reason:"Oculus ending commit rolled back"))));
            }
            catch{write.Dispose();throw;}
        }
        catch(InvalidDataException error){return Reject(error.Message);}
        catch(LocalEntryPersistenceException){return Reject("Oculus ending preparation rolled back");}
    }

    private sealed class EndPrepared(IPreparedLocalAssetsWrite write,CommandEffect success,CommandEffect failed):IPreparedCommandEffect
    {
        public CommandEffect Success {get;}=success;
        public CommandEffect? Commit(){try{write.Commit();return null;}catch(LocalEntryPersistenceException){write.Dispose();return failed;}}
        public void Dispose()=>write.Dispose();
    }
    private static bool SameArea(LocalTownPoint? actual,LocalTownPoint? expected)=>actual is {} a&&expected is {} b
        &&a.Town==b.Town&&a.Area==b.Area;
    private const int OculusSelectorGate=-63; // Internal owner tag; never a native gate/port.
    private static bool OwnsSelector(LocalDungeonState? run,LocalAccountSnapshot account,LocalOculusState? party,LocalChannelState? channel)
        =>party?.Current(account,channel)==true&&party.Phase==LocalOculusPhase.Starting
            &&run is {Phase:LocalDungeonPhase.Selecting,Gate:OculusSelectorGate}
            &&run.Current(account)&&run.RunId==party.PartyId;
    private async ValueTask<CommandEffect> Select(LocalDungeonSelectCommand command,CommandContext context,LocalAccountSnapshot account,CancellationToken token)
    {
        var channel=context.Snapshot.Get<LocalChannelState>();var party=context.Snapshot.Get<LocalOculusState>();
        var run=context.Snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty;
        if(party?.Phase==LocalOculusPhase.Running&&party.Scenes?.Parked is not null)
            return await SelectResume(command,context,account,party,run,token);
        CommandEffect Reject()=>new("LocalDungeon",new LocalDungeonOutcome(LocalDungeonStatus.Rejected,account,run,
            Reason:"Oculus selector requires its current armed party and exact native mode dungeon"));
        if(!enabled||account.Phase!=LocalEntryPhase.TownReady||account.Selected is not {} character
            ||!LocalOculusLobbyRules.Eligible(character,channel?.RelaxedClient110Admission==true)||character.Gameplay.Progression.Hp==0
            ||context.Snapshot.Get<LocalTownRecovery>()?.Current(account)==true
            ||context.Snapshot.Get<LocalFateState>()?.Current(account)==true
            ||context.Snapshot.Get<LocalArcadeState>() is {Closed:false} arcade&&arcade.BelongsTo(account)
            ||party?.Current(account,channel)!=true||party.Phase!=LocalOculusPhase.Starting
            ||!SameArea(channel!.Position,LocalOculusLobbyRules.WaitingPoint(catalog,party.Mode)))return Reject();
        var mode=LocalOculusLayoutRules.Resolve(catalog,party);
        if(mode is null||mode.SourceHash!=party.SourceHash||command.Target!=mode.Dungeon.Id
            ||party.Members.IsDefaultOrEmpty||party.Members.Length<mode.Rules.MinimumMembers
            ||party.Members.Distinct().Count()!=party.Members.Length||!party.Members.Contains(character.Id))return Reject();
        if(run.Phase!=LocalDungeonPhase.Idle)
            return OwnsSelector(run,account,party,channel)&&run.Permissions.AsSpan().SequenceEqual(new[]{command.Target})
                ?new("LocalDungeon",new LocalDungeonOutcome(LocalDungeonStatus.SelectorAcknowledged,account,run)):Reject();
        // The native025CEBB0 has already prepared its common selection object
        // and sendsC16 immediately. N27 here would reset that prepared scene.
        var grant=new LocalDungeonState(context.SessionId,account.Epoch,character.Id,LocalDungeonPhase.Selecting,
            OculusSelectorGate,[mode.Dungeon.Id],mode.Dungeon){RunId=party.PartyId,PartyMemberCount=checked((byte)party.Members.Length)};
        return new("LocalDungeon",new LocalDungeonOutcome(LocalDungeonStatus.SelectorAcknowledged,account,grant,true));
    }

    private async ValueTask<CommandEffect> Enter(LocalDungeonEnterCommand command,CommandContext context,
        LocalAccountSnapshot account,CancellationToken token,LocalDungeonState? serverSelection=null)
    {
        var previous=context.Snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty;
        var run=serverSelection??previous;
        var party=context.Snapshot.Get<LocalOculusState>();var channel=context.Snapshot.Get<LocalChannelState>();
        if(party?.Phase==LocalOculusPhase.Running&&party.Scenes?.Parked is not null)
            return await Resume(command,context,account,party,run,token);
        CommandEffect Reject(string reason)=>new("LocalDungeon",new LocalDungeonOutcome(LocalDungeonStatus.Rejected,account,run,Reason:reason));
        if(assetsStore is null||!enabled||account.Selected is not {} character||account.Phase!=LocalEntryPhase.TownReady
            ||!LocalOculusLobbyRules.Eligible(character,channel?.RelaxedClient110Admission==true)||character.Gameplay.Progression.Hp==0
            ||channel is not {Kind:LocalChannelKind.Oculus,Ready:true,Position:{}}
            ||party?.Current(account,channel)!=true||!run.Current(account)||run.Gate!=OculusSelectorGate
            ||context.Snapshot.Get<LocalTownRecovery>()?.Current(account)==true
            ||context.Snapshot.Get<LocalFateState>()?.Current(account)==true
            ||context.Snapshot.Get<LocalArcadeState>() is {Closed:false} arcade&&arcade.BelongsTo(account)
            ||!command.NormalOptions||command.Difficulty!=4||command.ChallengeStage!=0||!run.Permissions.AsSpan().SequenceEqual(new[]{command.Dungeon}))
            return Reject("Oculus admission requires its current qualified selector, prepared mode and native options");
        var mode=LocalOculusLayoutRules.Resolve(catalog,party);
        if(mode is null||mode.Dungeon.Id!=command.Dungeon||mode.Dungeon.Difficulty!=command.Difficulty
            ||mode.SourceHash!=party.SourceHash
            ||!SameArea(channel.Position,LocalOculusLobbyRules.WaitingPoint(catalog,party.Mode))
            ||party.Members.IsDefaultOrEmpty||party.Members.Length<mode.Rules.MinimumMembers
            ||party.Members.Distinct().Count()!=party.Members.Length||!party.Members.Contains(character.Id))
            return Reject("Oculus prepared resource, real party members or waiting area changed after selection");
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        if(assets is null||!assets.Current(account))assets=await assetsStore.ReadAssetsAsync(account,token);
        token.ThrowIfCancellationRequested();
        if(run.Phase==LocalDungeonPhase.Loading&&party.Phase==LocalOculusPhase.Running)
        {
            try{LocalOculusSceneRules.Validate(account,assets,party,mode,run);}
            catch(InvalidDataException error){return Reject(error.Message);}
            return new("LocalDungeon",new LocalDungeonOutcome(LocalDungeonStatus.EntryReplay,account,run));
        }
        if(party.Phase!=LocalOculusPhase.Starting||!OwnsSelector(run,account,party,channel))
            return Reject("Oculus party is not awaiting its first committed entry");
        if(run.Definition!=mode.Dungeon)return Reject("Oculus first admission requires the exact prepared definition");
        try
        {
            if(mode.UsesPublishedLayout)
            {
                if(party.Layout is not null)return Reject("Oculus first admission already has a layout");
                var layout=LocalOculusLayoutRules.Create(mode,party.PartyId);
                party=party with {Layout=layout};mode=mode with {Dungeon=layout.Dungeon};
                run=run with {Definition=mode.Dungeon,Room=mode.Dungeon.Start};
            }
            // All admitted base modes use the same official entry ledger. A
            // changed shared limit must be coherent before any quota is spent.
            if(catalog.Modes.Length!=3||!catalog.Modes.Select(candidate=>candidate.Mode).Order().SequenceEqual(new ushort[]{0,2,6})
                ||catalog.Modes.Any(candidate=>candidate.Dungeon.Id!=(candidate.Mode switch {0=>LocalOculusRewardRules.Normal,
                    2=>LocalOculusRewardRules.Guide,6=>LocalOculusRewardRules.Single,_=>0})
                ||candidate.Rules.UnlimitedChallenges!=mode.Rules.UnlimitedChallenges
                ||candidate.Rules.DailyEntryLimit!=mode.Rules.DailyEntryLimit
                ||candidate.Rules.WeeklyEntryLimit!=mode.Rules.WeeklyEntryLimit))
                return Reject("Oculus shared modes have inconsistent prepared entry limits");
            var allocation=(context.Snapshot.Get<LocalDungeonActorSpace>()??new(context.SessionId)).Reserve(context.SessionId,mode.Dungeon);
            uint seed=BitConverter.ToUInt32(RandomNumberGenerator.GetBytes(4));
            var started=run with {Phase=LocalDungeonPhase.Loading,Seed=seed,ActorFirst=allocation.First,
                RewardLevel=character.Level,StartedAtTimestamp=_time.GetTimestamp(),Room=mode.Dungeon.Start,
                PartyMemberCount=checked((byte)party.Members.Length),
                Visited=ImmutableHashSet.Create((mode.Dungeon.Start.X,mode.Dungeon.Start.Y))};
            var plan=LocalOculusEntryRules.Plan(account,assets,party,mode,started,(clock??(()=>DateTimeOffset.UtcNow))(),channel.RelaxedClient110Admission);
            var write=await assetsStore.PrepareGameplayChangeAsync(account,assets,plan.Character,plan.Assets,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,plan.Character,plan.Assets);
                var running=party with {Phase=LocalOculusPhase.Running,Ritual=LocalOculusRitualRules.Start(mode,started.StartedAtTimestamp,_time.TimestampFrequency),
                    Scenes=LocalOculusSceneRules.Start(started),Coins=LocalOculusCoinRules.Start(mode)};
                _=LocalOculusEntryRules.ValidateRun(write.ProposedAssets,write.ProposedAccount,running,mode,started);
                return new("LocalDungeon",Prepared:new EntryPrepared(write,started,running,allocation.Next,plan.Counts,account,previous));
            }
            catch{write.Dispose();throw;}
        }
        catch(InvalidDataException error){return Reject(error.Message);}
        catch(LocalEntryPersistenceException){return Reject("Oculus entry preparation rolled back");}
    }

    private sealed class EntryPrepared(IPreparedLocalAssetsWrite write,LocalDungeonState run,LocalOculusState party,
        LocalDungeonActorSpace actors,LocalOculusEntryCounts counts,LocalAccountSnapshot before,LocalDungeonState oldRun) : IPreparedCommandEffect
    {
        public CommandEffect Success { get; }=new("LocalDungeon",new LocalDungeonOutcome(LocalDungeonStatus.EntryStarted,write.ProposedAccount,run,true)
            {Assets=write.ProposedAssets,ActorSpace=actors,Oculus=party,OculusEntryCounts=counts});
        public CommandEffect? Commit()
        {
            try{write.Commit();return null;}
            catch(LocalEntryPersistenceException){write.Dispose();return new("LocalDungeon",new LocalDungeonOutcome(LocalDungeonStatus.Rejected,before,oldRun,
                Reason:"Oculus entry commit rolled back"));}
        }
        public void Dispose()=>write.Dispose();
    }
}
