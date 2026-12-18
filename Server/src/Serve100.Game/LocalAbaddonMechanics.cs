using System.Collections.Immutable;
using System.Buffers.Binary;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalAbaddonHpTime(uint Monster,byte Percent,uint Milliseconds);
public sealed record LocalAbaddonSymbol(byte X,byte Y,byte Bit);
public sealed record LocalAbaddonMechanics(ImmutableDictionary<uint,uint> RoomTimes,
    ImmutableArray<LocalAbaddonHpTime> HpTimes,ImmutableDictionary<uint,uint> KillTimes,
    ImmutableArray<LocalAbaddonSymbol> Symbols,uint Maximum=60000,uint TimeoutGrace=7000,uint ReturnDelay=3000);
// Native combat owns HP, skill timers and appendages. This is a conservative
// server watchdog, not a second damage/HP implementation. A native HP report
// does not contain maximum HP or the crossed-segment count.
public sealed record LocalAbaddonRoomClock(byte X,byte Y,uint Map,long Started,long Updated,uint Remaining,
    ImmutableDictionary<ushort,long> Hp,bool Stopped=false,long? Failed=null);
public sealed record LocalAbaddonTimerCommand : SessionCommand;
public sealed record LocalAbaddonTimeoutCommand : SessionCommand;
public sealed record LocalAbaddonHpCommand(ushort Kind,uint Actor,uint Monster,long Hp,ImmutableArray<byte> Body) : SessionCommand;
public sealed record LocalAbaddonClockCommand(Guid Run) : SessionCommand;
public sealed record LocalAbaddonMechanicsOutcome(string Status,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    LocalDungeonState Run,bool Apply=false,string? Reason=null) : IModuleOutcome
{
    public ImmutableArray<IModuleState> StateChanges=>!Apply?[]:Assets is null?[Run]:[Account,Assets,Run];
}

public static class LocalAbaddonMechanicsRules
{
    public static bool Failed(LocalDungeonState run)=>run.AbaddonClock?.Failed is not null;
    public static uint Remaining(LocalAbaddonRoomClock clock,long now,long frequency)
    {
        if(frequency<=0||now<clock.Updated)throw new InvalidDataException("Abaddon monotonic clock moved backwards");
        ulong elapsed=(ulong)((now-clock.Updated)*1000d/frequency);
        return elapsed>=clock.Remaining?0:clock.Remaining-(uint)elapsed;
    }
    public static bool Due(LocalDungeonState? run,long now,long frequency)
    {
        if(frequency<=0||run?.Definition?.AbaddonMechanics is not {} rules||run.AbaddonClock is not {} clock)return false;
        if(clock.Failed is {} failed)return now>=failed&&(now-failed)*1000d/frequency>=rules.ReturnDelay;
        return !clock.Stopped&&!run.DungeonCleared&&now>=clock.Updated
            &&(now-clock.Updated)*1000d/frequency>=(ulong)clock.Remaining+rules.TimeoutGrace;
    }
    public static LocalDungeonState Killed(LocalDungeonState before,LocalDungeonState after,LocalDungeonMonster monster,bool clear,long now,long frequency)
    {
        if(before.Definition?.AbaddonMechanics is not {} rules)return after;
        byte symbols=before.AbaddonSymbols;
        if(clear&&before.Room is {} room)
            foreach(var symbol in rules.Symbols.Where(s=>s.X==room.X&&s.Y==room.Y))symbols|=symbol.Bit;
        var clock=before.AbaddonClock;
        if(clock is not null&&!clock.Stopped&&clock.Failed is null)
            clock=clock with {Remaining=(uint)Math.Min(rules.Maximum,(ulong)Remaining(clock,now,frequency)+rules.KillTimes.GetValueOrDefault(monster.Code)),
                Updated=now,Stopped=clear};
        return after with {AbaddonClock=clock,AbaddonSymbols=symbols};
    }
}

public sealed class LocalAbaddonMechanicsExecutor(ILocalAssetsStore store,ICommandExecutor inner,TimeProvider? timeProvider=null) : ICommandExecutor
{
    private readonly TimeProvider _time=timeProvider??TimeProvider.System;
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not (LocalAbaddonTimerCommand or LocalAbaddonTimeoutCommand or LocalAbaddonHpCommand or LocalAbaddonClockCommand))
            return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var run=context.Snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty;
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Result(string status,bool apply=false,string? reason=null,LocalDungeonState? next=null)=>new("LocalAbaddonMechanics",
            new LocalAbaddonMechanicsOutcome(status,account,assets,next??run,apply,reason));
        long now=_time.GetTimestamp();
        if(command is LocalAbaddonClockCommand tick&&(tick.Run!=run.RunId||!LocalAbaddonMechanicsRules.Due(run,now,_time.TimestampFrequency)))return Result("Ignored");
        if(!LocalEntryRules.Owns(account,context.SessionId)||!run.Current(account)||run.Phase!=LocalDungeonPhase.Ready
            ||run.Definition?.AbaddonMechanics is not {} rules||run.Room is not {} room)return Result("Rejected",reason:"No current loaded Abaddon room");
        assets=await store.ReadAssetsAsync(account,token);LocalAbaddonRules.RequireEntry(assets,run);
        if(run.AbaddonClock?.Failed is not null)
        {
            if(command is LocalAbaddonClockCommand)return await inner.ExecuteAsync(new LocalDungeonReturnCommand(true),context,token);
            return Result("Ignored",reason:"Abaddon failure is already committed");
        }
        if(command is LocalAbaddonTimerCommand)
        {
            // C1701 is empty and cannot identify a previous room. Repeated start
            // never resets an existing clock; rooms with no limit have no clock.
            if(run.DungeonCleared||run.ClearedRooms.Contains((room.X,room.Y))||run.AbaddonClock is not null)return Result("Ignored");
            if(run.Death is not null||account.Selected!.Gameplay.Progression.Hp==0)return Result("Rejected",reason:"Dead player cannot start a room timer");
            if(!rules.RoomTimes.TryGetValue(room.MapId,out uint limit))return Result("Ignored");
            return Result("Started",true,next:run with {AbaddonClock=new(room.X,room.Y,room.MapId,now,now,limit,ImmutableDictionary<ushort,long>.Empty)});
        }
        if(command is LocalAbaddonHpCommand hp)
        {
            ushort first=LocalDungeonNavigation.ActorBase(run);
            long index=(long)hp.Actor-first;
            if(hp.Kind!=1||hp.Body.Length!=18||index<0||index>=room.Monsters.Length||hp.Hp<0||hp.Actor>=ushort.MaxValue
                ||BinaryPrimitives.ReadUInt16LittleEndian(hp.Body.AsSpan())!=hp.Kind
                ||BinaryPrimitives.ReadUInt32LittleEndian(hp.Body.AsSpan()[2..])!=hp.Actor
                ||BinaryPrimitives.ReadUInt32LittleEndian(hp.Body.AsSpan()[6..])!=hp.Monster
                ||BinaryPrimitives.ReadInt64LittleEndian(hp.Body.AsSpan()[10..])!=hp.Hp
                ||room.Monsters[(int)index].Code!=hp.Monster||run.DeadActors.Contains((ushort)hp.Actor)
                ||!rules.HpTimes.Any(row=>row.Monster==hp.Monster)||run.Death is not null||run.DungeonCleared
                ||run.AbaddonClock is not {Stopped:false,Failed:null} current)
                return Result("Rejected",reason:"HP report lacks its live current-room spawn and configured bonus source");
            // The native writer reports only crossings. Exact replay cannot
            // refresh the watchdog; maximum HP is deliberately not invented.
            if(current.Hp.TryGetValue((ushort)hp.Actor,out long prior)&&prior==hp.Hp)return Result("Ignored");
            return Result("HpObserved",true,next:run with {AbaddonClock=current with {Updated=now,Remaining=rules.Maximum,
                Hp=current.Hp.SetItem((ushort)hp.Actor,hp.Hp)}});
        }
        if(run.DungeonCleared||run.ClearedRooms.Contains((room.X,room.Y))||run.AbaddonClock is not {Stopped:false} clock)return Result("Ignored");
        // A native MAP_TIMEOUT is a voluntary failed attempt, never a clear or
        // reward source. The server also detects an abandoned native clock.
        string key=$"abaddon-timeout:{run.RunId:N}:{room.X}:{room.Y}";
        string input=JsonSerializer.Serialize(new {Version="ClientDelegatedAbaddonClock/v1",run.Owner,run.Epoch,run.CharacterId,run.RunId,
            run.Definition.Id,run.Definition.ResourceHash,room.X,room.Y,room.MapId,Clock=clock,Source=command is LocalAbaddonTimeoutCommand?"NativeMapTimeout":"Watchdog"});
        var planned=LocalAssetMutations.PlanChange(account,assets,[],[],new(),new(key,input,"failed;reward:none"));
        var next=run with {AbaddonClock=clock with {Failed=now,Stopped=true}};
        IPreparedLocalAssetsWrite write;
        try{write=await store.PrepareGameplayChangeAsync(account,assets,account.Selected!,planned,token);}
        catch(LocalEntryPersistenceException){return Result("Rejected",reason:"Timeout preparation rolled back");}
        try
        {
            LocalPreparedGameplayProof.Validate(write,account,assets,account.Selected!,planned);
            return new("LocalAbaddonMechanics",Prepared:new LocalDungeonPreparedEffect(write,
                new("LocalAbaddonMechanics",new LocalAbaddonMechanicsOutcome("Failed",write.ProposedAccount,write.ProposedAssets,next,true)),
                Result("Rejected",reason:"Timeout transaction rolled back")));
        }
        catch{write.Dispose();throw;}
    }
}
