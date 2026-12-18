using System.Text.Json;

namespace Serve100.Game;

/// <summary>One command's immutable consistency capsule. This is not a durable
/// lease, a registry, or authorization of combat/clear facts.</summary>
public sealed class LocalRaidOwnerWitness
{
    private LocalRaidOwnerWitness(CommandContext context,StageProgram program,LocalAccountSnapshot account,
        LocalChannelState channel,LocalRaidState raid,LocalRaidExecutionState execution,LocalRaidSubpartyState party)
    {Context=context;Program=program;Account=account;Channel=channel;Raid=raid;Execution=execution;Party=party;}
    internal CommandContext Context {get;}
    internal StageProgram Program {get;}
    internal LocalAccountSnapshot Account {get;}
    internal LocalChannelState Channel {get;}
    internal LocalRaidState Raid {get;}
    internal LocalRaidExecutionState Execution {get;}
    internal LocalRaidSubpartyState Party {get;}
    public StageExecutionScope Scope=>Execution.Stage.Scope;
    public long StageVersion=>Execution.Stage.Version;
    public ushort CharacterId=>Account.Selected!.Id;
    public long CharacterRevision=>Account.Selected!.Revision;
    public long SelectionGeneration=>Channel.SelectionGeneration;
    public Guid PartyId=>Party.PartyId;
    public ushort PartyIndex=>Party.Index;
    public byte GroupNumber=>Party.GroupNumber;
    public static LocalRaidOwnerWitness Capture(CommandContext context,StageProgram program,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();
        var snapshot=context.Snapshot;
        if(context.SessionId==Guid.Empty||snapshot is null||!snapshot.Active||program is null)
            throw new InvalidDataException("Raid witness requires an active original command context");
        var account=snapshot.Get<LocalAccountSnapshot>();var channel=snapshot.Get<LocalChannelState>();
        var raid=snapshot.Get<LocalRaidState>();var execution=snapshot.Get<LocalRaidExecutionState>();
        var party=snapshot.Get<LocalRaidSubpartyState>();
        if(account?.Selected is not {} actor||!LocalEntryRules.Owns(account,context.SessionId)
            ||account.Phase!=LocalEntryPhase.TownReady||channel is not {Ready:true}||channel.SelectionGeneration<=0
            ||raid is null||raid.Members.IsDefaultOrEmpty||raid.Members.Length!=1||raid.Members[0]!=actor.Id
            ||raid.Mode!=LocalRaidMode.Normal||!raid.Current(account,channel)
            ||execution?.Stage is not {} stage||execution.Mechanics is null||execution.Admission is null
            ||execution.Mechanics.Members.IsDefaultOrEmpty||!execution.Current(account,channel,raid)
            ||stage.Scope is null||stage.Scope.PhaseGeneration<=0||stage.Version<=0
            ||stage.Dungeons is null||execution.Origin is not {} origin||origin.TimestampFrequency<=0
            ||origin.StartedAtTick<0||origin.StartedAtUtc.Offset!=TimeSpan.Zero
            ||party is null||!party.Current(account,channel,raid)||party.CharacterId!=actor.Id
            ||party.PartyId==raid.RaidId||!Hash(raid.SourceHash)
            ||program.RaidType!=raid.RaidType||program.Stages.IsDefaultOrEmpty
            ||program.Stages.Count(s=>s.WireIndex==stage.Scope.StageIndex)!=1
            ||StageRuntimeKernel.SourceIdentity(program)!=stage.Scope.SourceIdentity)
            throw new InvalidDataException("Raid witness requires the current single-member committed owner and exact source");
        token.ThrowIfCancellationRequested();
        return new(context,program,account,channel,raid,execution,party);
    }
    public void Revalidate(CommandContext current,StageProgram program,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();
        if(current.SessionId!=Context.SessionId||!ReferenceEquals(current.Snapshot,Context.Snapshot)
            ||current.Snapshot.ProcessedCommands!=Context.Snapshot.ProcessedCommands||!ReferenceEquals(program,Program))
            throw new InvalidDataException("Raid witness cannot leave its original command publication and source reference");
        var now=Capture(current,program,token);
        if(!ReferenceEquals(now.Account,Account)||!ReferenceEquals(now.Account.Selected,Account.Selected)
            ||!ReferenceEquals(now.Channel,Channel)||!ReferenceEquals(now.Raid,Raid)||!ReferenceEquals(now.Party,Party)
            ||!ReferenceEquals(now.Execution,Execution)||!ReferenceEquals(now.Execution.Stage,Execution.Stage)
            ||!ReferenceEquals(now.Execution.Mechanics,Execution.Mechanics)||!ReferenceEquals(now.Execution.Admission,Execution.Admission)
            ||!ReferenceEquals(now.Execution.Origin,Execution.Origin))
            throw new InvalidDataException("Raid witness original owner references changed");
    }
    public LocalRaidRunWitness CaptureRun(CommandContext current,LocalRaidDungeonDefinition prepared,
        LocalDungeonPhase requiredPhase,CancellationToken token=default)
        =>LocalRaidRunWitness.Capture(this,current,prepared,requiredPhase,token);
    internal static bool Hash(string? value)=>value is {Length:64}&&value.All(Uri.IsHexDigit);
}

/// <summary>A selector or an actual entered run in the same command. An entered
/// receipt and active presence still do not prove a kill or successful clear.</summary>
public sealed class LocalRaidRunWitness
{
    private LocalRaidRunWitness(LocalRaidOwnerWitness owner,LocalRaidDungeonDefinition prepared,
        LocalRaidDungeonState binding,LocalDungeonState run,LocalAssetsSnapshot? assets,LocalDungeonActorSpace? actors,
        LocalRaidDungeonEntryProof? entry,bool resultScene,bool selectorNeedsOpen)
    {Owner=owner;Prepared=prepared;Binding=binding;Run=run;Assets=assets;Actors=actors;Entry=entry;ResultScene=resultScene;SelectorNeedsOpen=selectorNeedsOpen;}
    internal LocalRaidOwnerWitness Owner {get;}
    internal LocalRaidDungeonDefinition Prepared {get;}
    internal LocalRaidDungeonState Binding {get;}
    internal LocalDungeonState Run {get;}
    internal LocalAssetsSnapshot? Assets {get;}
    internal LocalDungeonActorSpace? Actors {get;}
    internal LocalRaidDungeonEntryProof? Entry {get;}
    private bool ResultScene {get;}
    private bool SelectorNeedsOpen {get;}
    public StageExecutionScope Scope=>Owner.Scope;
    public Guid RunId=>Run.RunId;
    public Guid PartyId=>Owner.PartyId;
    public uint Dungeon=>Binding.Dungeon;
    public LocalDungeonPhase Phase=>Run.Phase;
    public ushort ActorFirst=>Run.ActorFirst;
    public uint Seed=>Run.Seed;
    public string SourceHash=>Binding.SourceHash;
    public string LayoutHash=>Binding.LayoutHash;
    public bool ActorsAllocated=>Entry is not null;
    public bool IsBattleActive=>Phase==LocalDungeonPhase.Ready&&!Owner.Execution.Stage.Cleared&&!Run.DungeonCleared&&!ResultScene;
    // Only occupancy may inspect an already closed unentered selector. The
    // ordinary/public entry witness retains its current-Open admission gate.
    internal static LocalRaidRunWitness CaptureSelectingForOccupancy(LocalRaidOwnerWitness owner,CommandContext current,
        LocalRaidDungeonDefinition prepared,CancellationToken token)
        =>Capture(owner,current,prepared,LocalDungeonPhase.Selecting,token,selectorNeedsOpen:false);
    internal static LocalRaidRunWitness Capture(LocalRaidOwnerWitness owner,CommandContext current,
        LocalRaidDungeonDefinition prepared,LocalDungeonPhase requiredPhase,CancellationToken token,bool selectorNeedsOpen=true)
    {
        owner.Revalidate(current,owner.Program,token);
        var snapshot=current.Snapshot;var account=owner.Account;var stage=owner.Execution.Stage;
        var binding=snapshot.Get<LocalRaidDungeonState>();var run=snapshot.Get<LocalDungeonState>();
        if(requiredPhase is not (LocalDungeonPhase.Selecting or LocalDungeonPhase.Loading or LocalDungeonPhase.Ready)
            ||prepared?.Layout is not {} layout||prepared.RaidType!=owner.Raid.RaidType||prepared.StageIndex!=stage.Scope.StageIndex
            ||prepared.Dungeon is 0 or >int.MaxValue||layout.Id!=prepared.Dungeon||!LocalRaidOwnerWitness.Hash(prepared.SourceHash)
            ||!LocalRaidOwnerWitness.Hash(layout.ResourceHash)||layout.UsesOrdinaryRewards||layout.UsesOrdinaryMonsterDrops
            ||layout.EntryFatigueCost!=0||layout.RoomFatigueCost!=0
            ||!owner.Program.Stages.Single(s=>s.WireIndex==stage.Scope.StageIndex).Dungeons.Any(d=>(uint)d.Id.Value==prepared.Dungeon&&d.PartyMax>=1)
            ||binding is null||!binding.Current(account,owner.Channel,owner.Raid,owner.Execution,owner.Party)
            ||binding.StageVersion<=0||binding.Dungeon!=prepared.Dungeon||binding.SourceHash!=prepared.SourceHash
            ||binding.LayoutHash!=layout.ResourceHash||run is null||!run.Current(account)||run.Phase!=requiredPhase
            ||run.RunId!=binding.RunId||run.PartyMemberCount!=1||run.Gate!=LocalRaidDungeonExecutor.Gate(owner.Raid.RaidType)
            ||run.Permissions.IsDefault||!run.Permissions.AsSpan().SequenceEqual(new[]{prepared.Dungeon})
            ||!ReferenceEquals(run.Definition,layout)||snapshot.Get<LocalTownRecovery>()?.Current(account)==true)
            throw new InvalidDataException("Run witness requires the exact real run, current party, phase and prepared resource");
        var assets=snapshot.Get<LocalAssetsSnapshot>();var actors=snapshot.Get<LocalDungeonActorSpace>();
        LocalRaidDungeonEntryProof? entry=null;
        if(requiredPhase==LocalDungeonPhase.Selecting)
        {
            if(binding.Entered||binding.CommittedEntry is not null||stage.Cleared
                ||selectorNeedsOpen&&(!stage.Dungeons.TryGetValue(new(checked((int)prepared.Dungeon)),out var open)||open!=StageDungeonState.Open))
                throw new InvalidDataException("Selector witness requires the target to remain open in the current VM");
        }
        else
        {
            if(!binding.Entered||run.RequestedDungeon!=prepared.Dungeon||assets is null||!assets.Current(account)
                ||actors is null||actors.Owner!=current.SessionId||run.ActorFirst<402||actors.NextActor<=run.ActorFirst
                ||run.StartedAtTimestamp<owner.Execution.Origin!.StartedAtTick)
                throw new InvalidDataException("Entered run witness requires actual committed actor and asset evidence");
            // The dedicated entry reserves the complete prepared static scene
            // range. Recheck the same count without allocating or moving its
            // connection high-water mark; one actor is insufficient evidence.
            var scenes=LocalDungeonNavigation.Scenes(LocalDungeonNavigation.OrderedRooms(layout));
            int staticCount=Math.Max(1,scenes.Sum(scene=>checked(scene.Monsters.Length+scene.Companions.Length)));
            long staticEnd=checked((long)run.ActorFirst+staticCount);
            if(staticEnd>ushort.MaxValue||actors.NextActor>ushort.MaxValue||staticEnd>actors.NextActor)
                throw new InvalidDataException("Entered run witness actor space does not cover its full prepared static range");
            string key=LocalRaidDungeonExecutor.EntryKey(run.RunId);
            if(assets.Receipts is null||!assets.Receipts.TryGetValue(key,out var saved)||saved.Key!=key
                ||saved.Revision<=0||saved.Revision>assets.Revision||saved.Result!="raid-dungeon-entered"
                ||saved.Input is null||saved.Input.Length>8192||saved.Grants.IsDefault||!saved.Grants.IsEmpty
                ||!saved.SpecialGrants.IsDefaultOrEmpty||binding.CommittedEntry is not {} expected
                ||!LocalItemRules.SameReceipt(saved,expected))
                throw new InvalidDataException("Entered run witness lacks the exact committed entry receipt");
            try{entry=JsonSerializer.Deserialize<LocalRaidDungeonEntryProof>(saved.Input);}
            catch(JsonException error){throw new InvalidDataException("Raid entry receipt is invalid JSON",error);}
            if(entry is null||entry.Policy!="RaidDedicatedAttemptV1"||JsonSerializer.Serialize(entry)!=saved.Input
                ||entry.Account!=account.Account||entry.Scope!=binding.Scope||entry.CharacterId!=owner.CharacterId
                ||entry.SelectionGeneration!=owner.SelectionGeneration||entry.PartyId!=owner.PartyId||entry.PartyIndex!=owner.PartyIndex
                ||entry.RunId!=run.RunId||entry.Dungeon!=prepared.Dungeon||entry.SourceHash!=prepared.SourceHash
                ||entry.LayoutHash!=layout.ResourceHash||entry.Difficulty!=layout.Difficulty
                ||entry.ActorFirst!=run.ActorFirst||entry.Seed!=run.Seed||entry.EnteredAtTick!=run.StartedAtTimestamp
                ||entry.EnteredAtTick<owner.Execution.Origin.StartedAtTick||entry.EnteredAtUtc<owner.Execution.Origin.StartedAtUtc)
                throw new InvalidDataException("Entered run receipt differs from its actual run witness");
        }
        bool result=snapshot.Get<LocalDungeonSettlementState>() is {ResultSent:true} settlement&&settlement.Current(account,run);
        token.ThrowIfCancellationRequested();
        return new(owner,prepared,binding,run,assets,actors,entry,result,selectorNeedsOpen);
    }
    public void Revalidate(CommandContext current,StageProgram program,LocalRaidDungeonDefinition prepared,CancellationToken token=default)
    {
        Owner.Revalidate(current,program,token);
        if(!ReferenceEquals(prepared,Prepared)||!ReferenceEquals(prepared.Layout,Prepared.Layout))
            throw new InvalidDataException("Run witness prepared source reference changed");
        var now=Capture(Owner,current,prepared,Phase,token,SelectorNeedsOpen);
        if(!ReferenceEquals(now.Binding,Binding)||!ReferenceEquals(now.Run,Run)||!ReferenceEquals(now.Run.Definition,Run.Definition)
            ||!ReferenceEquals(now.Assets,Assets)||!ReferenceEquals(now.Actors,Actors)||now.Entry!=Entry||now.ResultScene!=ResultScene)
            throw new InvalidDataException("Run witness original run evidence changed");
    }
}
