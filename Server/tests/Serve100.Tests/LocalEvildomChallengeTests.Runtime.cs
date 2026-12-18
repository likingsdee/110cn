using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalEvildomChallengeTests
{
    private static async Task Lifecycle()
    {
        await using var f=await Fixture.Create();await f.Enter();Check.Equal(1,f.Store.Commits);
        Check.True(f.Players.All(p=>p.Account.Selected!.Gameplay.Progression.Fatigue==0));
        foreach(var p in f.Players)Check.True(p.Run.Current(p.Account));
        Check.True((await f.Send(0,new LocalDungeonLoadedCommand())).Accepted);
        Check.True((await f.Send(0,Report(0,ushort.MaxValue))).Accepted);Check.Equal(1,f.Store.Commits);Check.True(f.Players[0].Run.DeadActors.IsEmpty);
        Check.Equal(LocalDungeonPhase.Loading,f.Players[1].Run.Phase);
        Check.True(!(await f.Send(1,Report(f.Players[1].Run.ActorFirst,f.Players[1].Account.Selected!.Id))).Accepted);
        var death=Report(f.Players[0].Run.ActorFirst,f.Players[0].Account.Selected!.Id);
        var killed=await f.Send(0,death);Check.True(killed.Accepted,killed.Reason??"start death rejected");Check.Equal(2,f.Store.Commits);
        var move=await f.Send(0,new LocalDungeonMoveCommand(1,0));Check.True(move.Accepted,move.Reason??"move rejected");
        Check.Equal((byte)1,f.Players[0].Run.Scene!.X);Check.Equal((byte)0,f.Players[1].Run.Scene!.X);
        Check.Equal(LocalDungeonPhase.Loading,f.Players[1].Run.Phase);Check.True(f.Players[1].Run.InitializedRooms.IsEmpty);
        Check.True((await f.Send(0,new LocalDungeonLoadedCommand())).Accepted);
        ushort boss=LocalDungeonNavigation.ActorBase(f.Players[0].Run);var report=Report(boss,f.Players[0].Account.Selected!.Id);
        var clear=await f.Send(0,report);Check.True(clear.Accepted,clear.Reason??"terminal rejected");Check.Equal("Cleared",clear.Status);Check.Equal(3,f.Store.Commits);
        foreach(var p in f.Players)
        {
            Check.True(p.Run.DungeonCleared);var assets=f.Store.Accounts[p.Account.Account].Assets;
            Check.Equal(3L,LocalItemRules.All(assets).Where(a=>a.Template.TemplateId==490014021).Sum(a=>(long)a.Count));
            Check.Equal(0L,assets.Gold);Check.Equal(0UL,p.Account.Selected!.Gameplay.Progression.Experience);
            var receipt=assets.Receipts[LocalEvildomChallengeCombatProof.MaterialKey(p.Run.RunId)];
            Check.Equal(3L,receipt.Grants.Sum(g=>(long)g.Granted));
            Check.True(assets.Receipts[LocalEvildomChallengeCombatProof.DeathKey(p.Run.RunId,boss)].Grants.IsEmpty);
        }
        Check.Equal(LocalDungeonPhase.Loading,f.Players[1].Run.Phase);Check.Equal((byte)0,f.Players[1].Run.Scene!.X);
        Check.True((await f.Send(0,report)).Accepted);Check.Equal(3,f.Store.Commits);
        var changed=report.CompleteBody.ToArray();changed[20]=7;
        Check.True(!(await f.Send(0,report with {CompleteBody=changed.ToImmutableArray()})).Accepted);
        var resultBody=new byte[42];resultBody[10]=1;
        Check.True((await f.Send(0,new LocalDungeonPlayResultCommand(1,resultBody.ToImmutableArray()))).Accepted);
        Check.True((await f.Send(0,new LocalDungeonFreeCardCommand(0,false,[0,0]))).Accepted);
        Check.True(!(await f.Send(0,new LocalDungeonPaidCardCommand(0,[1,0]))).Accepted);
        Check.True((await f.Send(0,new LocalDungeonSettlementExitCommand(1,2,[1,2,1]))).Accepted);
        Check.True(f.Players.All(p=>p.Run.Phase==LocalDungeonPhase.Idle));
        await f.Enter();Check.Equal(4,f.Store.Commits); // no fabricated daily or weekly ceiling
    }
    private static async Task Rejections()
    {
        await using(var f=await Fixture.Create(3))Check.True(!(await f.Send(0,new LocalDungeonSelectCommand(400000105))).Accepted);
        await using(var f=await Fixture.Create())
        {
            Check.True((await f.Send(0,new LocalDungeonSelectCommand(400000105))).Accepted);
            Check.True(!(await f.Send(0,new LocalDungeonEnterCommand(400000105,true,0){Difficulty=4})).Accepted);
            Check.Equal(0,f.Store.Commits);Check.True(f.Players.All(p=>p.Run.Phase==LocalDungeonPhase.Selecting));
            Check.True(!(await f.Send(1,new LocalDungeonEnterCommand(400000105,true,0){Difficulty=2})).Accepted);
            Check.True((await f.Send(0,new LocalDungeonEnterCommand(400000105,true,0){Difficulty=2})).Accepted);
            Check.True(!(await f.Coordinator.ExecuteAsync(f.Players[0].Identity,new LocalDungeonLoadedCommand(),scope:new(Guid.NewGuid(),0,0,LocalDungeonPhase.Loading))).Accepted);
            Check.Equal(LocalDungeonPhase.Loading,f.Players[0].Run.Phase);
            Check.True((await f.Coordinator.CloseAsync(f.Players[0].Session.Id)).Accepted);
            Check.True(f.Players.All(p=>p.Run.Phase==LocalDungeonPhase.Idle));Check.Equal(1,f.Store.Commits);
        }
    }
    private static async Task Failures()
    {
        foreach(bool unknown in new[]{false,true})
        {
            await using var f=await Fixture.Create();await f.Send(0,new LocalDungeonSelectCommand(400000105));
            Exception error=unknown?new IOException("CN uncertain commit"):new LocalEntryPersistenceException("CN proven rollback",new IOException());
            f.Store.CommitError=error;
            if(unknown)
            {
                try{await f.Send(0,new LocalDungeonEnterCommand(400000105,true,0){Difficulty=2});throw new Exception("uncertain commit was swallowed");}
                catch(IOException actual){Check.True(ReferenceEquals(error,actual));}
                Check.True(f.Players.All(p=>!p.Session.Snapshot.Active));
            }
            else
            {
                Check.True(!(await f.Send(0,new LocalDungeonEnterCommand(400000105,true,0){Difficulty=2})).Accepted);
                Check.True(f.Players.All(p=>p.Session.Snapshot.Active&&p.Run.Phase==LocalDungeonPhase.Selecting));
            }
            Check.Equal(0,f.Store.Commits);Check.True(f.Store.Accounts.Values.All(a=>a.Assets.Receipts.IsEmpty));
        }
        await using(var f=await Fixture.Create())
        {
            using var stop=new CancellationTokenSource();await f.Send(0,new LocalDungeonSelectCommand(400000105));
            f.Store.Prepared=()=>stop.Cancel();
            await Check.ThrowsAsync<OperationCanceledException>(()=>f.Coordinator.ExecuteAsync(f.Players[0].Identity,
                new LocalDungeonEnterCommand(400000105,true,0){Difficulty=2},stop.Token));
            Check.Equal(0,f.Store.Commits);Check.True(f.Players.All(p=>p.Run.Phase==LocalDungeonPhase.Selecting));
        }
    }
    internal static LocalDungeonDeathCommand Report(ushort actor,ushort owner)
    {byte[] body=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(body,actor);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),owner);return new(actor,owner,body.ToImmutableArray());}
    internal sealed class Fixture : IAsyncDisposable
    {
        public LocalPartyWorld World {get;}=new();public MemoryStore Store {get;}=new();public List<Player> Players {get;}=[];
        public LocalEvildomChallengeCoordinator Coordinator {get;}
        public Catalog Resources {get;}
        public ManualClock Clock {get;}=new();
        public Fixture(LocalDungeonDefinition? definition=null,LocalItemTemplate? material=null)
        {Resources=new(definition);Coordinator=new(World,Store,Store,Store,Resources,new Quests(),_=>material??Material,Clock,peerReady:_=>true);}
        public static async Task<Fixture> Create(int count=4,LocalDungeonDefinition? definition=null,LocalItemTemplate? material=null)
        {
            var f=new Fixture(definition,material);for(ushort id=1;id<=count;id++)f.Players.Add(await Player.Create(id,f.Store));
            Check.True((await f.World.SetAsync(f.Players[0].Identity,LocalPartyPreferences.Default with {EvildomChallenge=true})).Accepted);
            foreach(var p in f.Players.Skip(1))
            {Check.True((await f.World.InviteAsync(f.Players[0].Identity,p.Identity,0)).Accepted);Check.True((await f.World.AnswerAsync(p.Identity,f.Players[0].Identity.Character,true)).Accepted);}
            return f;
        }
        public Task<LocalEvildomChallengeResult> Send(int member,SessionCommand command)=>Coordinator.ExecuteAsync(Players[member].Identity,command);
        public async Task Enter()
        {
            var select=await Send(0,new LocalDungeonSelectCommand(400000105));Check.True(select.Accepted,select.Reason??"selector rejected");
            var enter=await Send(0,new LocalDungeonEnterCommand(400000105,true,0){Difficulty=2});Check.True(enter.Accepted,enter.Reason??"entry rejected");
        }
        public async ValueTask DisposeAsync(){foreach(var p in Players)await p.Session.DisposeAsync();await World.DisposeAsync();}
    }
    internal sealed class Player(GameSession session)
    {
        public GameSession Session {get;}=session;
        public LocalAccountSnapshot Account=>Session.Snapshot.Get<LocalAccountSnapshot>()!;
        public LocalDungeonState Run=>Session.Snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty;
        public LocalPartyIdentity Identity=>LocalPartyIdentity.CaptureEvildomChallenge(Session,66,false)!;
        public static async Task<Player> Create(ushort id,MemoryStore store)
        {
            var p=new Player(new GameSession(16,new Publisher()));
            string[] keys=["hp_max","mp_max","strength","vitality","intelligence","spirit","fire_resistance","water_resistance","dark_resistance","light_resistance","inventory_limit","hp_regen_speed","mp_regen_speed","move_speed","attack_speed","cast_speed","hit_recovery","jump_power","weight"];
            var character=new LocalCharacter(id,0,"NativeCN"+id,0,100,1,7,new(keys.ToImmutableDictionary(k=>k,k=>k is "hp_max" or "mp_max"?100L:1L)),1,1,0,0,0,0,new('A',64))
                {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {Fatigue=0,FatigueDay=20261113,Hp=100,Mp=100}}};
            var account=new LocalAccountSnapshot("cloud:"+id,p.Session.Id,1,LocalEntryPhase.Selected,[character],character);
            var assets=new LocalAssetsSnapshot(account.OwnerGuid,1,id,7,[]);
            await p.Publish(account,assets,new LocalChannelState(LocalChannelKind.SpecialLobby,true,new(124,2,468,208,0)){SelectionGeneration=id,SpecialChannelId=66});
            store.Accounts.Add(account.Account,new(account,assets));return p;
        }
        public Task Publish(params IModuleState[] states)=>Session.SubmitAsync(new Publication(states.ToImmutableArray()));
    }
    private sealed record Publication(ImmutableArray<IModuleState> StateChanges) : SessionCommand;
    private sealed record Published(ImmutableArray<IModuleState> StateChanges) : IModuleOutcome {public string Status=>"Published";}
    private sealed class Publisher : ICommandExecutor
    {public ValueTask<CommandEffect> ExecuteAsync(SessionCommand c,CommandContext context,CancellationToken token)=>c is Publication p
        ?ValueTask.FromResult(new CommandEffect("Test",new Published(p.StateChanges))):new FoundationExecutor().ExecuteAsync(c,context,token);}
    internal static LocalItemTemplate Material=>new(490014021,LocalItemKind.Stackable,65,120,ushort.MaxValue,999,0,1,ushort.MaxValue,new('A',64)){PvfGiftItem=true};
    internal sealed class Catalog(LocalDungeonDefinition? definition=null) : ILocalEvildomChallengeCatalog
    {
        public LocalDungeonDefinition Definition {get;}=definition??LocalDungeonCatalog.ParseDefinition(400000105,Resource,
            id=>id==100?"[monster]\n42 1 0 100 200 0 1 1 `[fixed]` `[normal]`\n[/monster]\n":
                "[monster]\n407000556 1 0 100 200 0 1 1 `[fixed]` `[boss]`\n[/monster]\n",_=>true,mainline:true)!;
    }
    private sealed class Quests : ILocalQuestCatalog
    {public ImmutableArray<LocalQuestDefinition> All=>[];public LocalQuestDefinition? Get(ushort id)=>null;public uint ExperienceReward(LocalQuestDefinition q,byte l)=>0;}
    internal sealed class ManualClock : TimeProvider
    {
        private long _now;
        public override long TimestampFrequency=>1000;
        public override long GetTimestamp()=>_now;
        public override DateTimeOffset GetUtcNow()=>new DateTimeOffset(2026,11,13,12,0,0,TimeSpan.Zero).AddMilliseconds(_now);
        public void Advance(TimeSpan time)=>_now+=checked((long)time.TotalMilliseconds);
    }
    internal sealed class MemoryStore : ILocalEntryStore,ILocalAssetsStore,ILocalEvildomChallengeStore
    {
        public Dictionary<string,LocalPartyDungeonMemberResult> Accounts {get;}=[];public int Commits {get;private set;}
        public int Validations {get;private set;}
        public Exception? CommitError {get;set;}public Action? Prepared {get;set;}
        public Task ValidateLocalCharacterAsync(LocalAccountSnapshot e,CancellationToken token)
        {token.ThrowIfCancellationRequested();Validations++;var actual=Accounts[e.Account].Account;if(actual.OwnerGuid!=e.OwnerGuid||actual.Epoch!=e.Epoch||actual.Selected?.Id!=e.Selected?.Id||actual.Selected?.Revision!=e.Selected?.Revision)throw new LocalEntryLeaseException();return Task.CompletedTask;}
        public async Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot e,CancellationToken token)
        {await ValidateLocalCharacterAsync(e,token);return Accounts[e.Account].Assets;}
        public ValueTask<IPreparedLocalPartyDungeonWrite> PrepareEntryAsync(ImmutableArray<LocalEvildomChallengeEntryMember> members,CancellationToken token)
        {LocalEvildomChallengeEntryRules.ValidateMembers(members);return Prepare(members.Select(m=>(m.Expected,m.Before,m.Expected.Selected!,m.Assets)).ToArray());}
        public ImmutableArray<LocalEvildomChallengeCombatMember> LastCombat {get;private set;}
        public ValueTask<IPreparedLocalPartyDungeonWrite> PrepareLifeAsync(LocalEvildomChallengeLifeMember member,CancellationToken token)
        {member.Validate();return Prepare([(member.Expected,member.Before,member.Character,member.Assets)]);}
        public ValueTask<IPreparedLocalPartyDungeonWrite> PrepareReturnAsync(ImmutableArray<LocalEvildomChallengeLifeMember> members,CancellationToken token)
        {foreach(var member in members)member.Validate();return Prepare(members.Select(m=>(m.Expected,m.Before,m.Character,m.Assets)).ToArray());}
        public ValueTask<IPreparedLocalPartyDungeonWrite> PrepareCombatAsync(ImmutableArray<LocalEvildomChallengeCombatMember> members,CancellationToken token)
        {LocalEvildomChallengeCombatMember.ValidateMembers(members);LastCombat=members;return Prepare(members.Select(m=>(m.Expected,m.Before,m.Character,m.Assets)).ToArray());}
        private ValueTask<IPreparedLocalPartyDungeonWrite> Prepare((LocalAccountSnapshot Account,LocalAssetsSnapshot Before,LocalCharacter Character,LocalAssetsSnapshot Planned)[] members)
        {
            var results=members.Select(m=>
            {
                long revision=m.Before.Revision+1;
                var assets=LocalItemRules.WithItems(m.Planned,LocalItemRules.All(m.Planned).Select(i=>i.InstanceId==Guid.Empty?i with {InstanceId=Guid.NewGuid()}:i)) with {Revision=revision};
                var grants=LocalAssetMutations.Granted(m.Before,assets);
                assets=assets with {Receipts=assets.Receipts.ToImmutableDictionary(p=>p.Key,p=>p.Value.Revision==0?p.Value with {Revision=revision,Grants=p.Value.MetadataOnly?[]:grants}:p.Value)};
                return new LocalPartyDungeonMemberResult(LocalAssetsRules.ProposedGameplayAccount(m.Account,m.Before,m.Character,assets),assets);
            }).ToImmutableArray();Prepared?.Invoke();return ValueTask.FromResult<IPreparedLocalPartyDungeonWrite>(new Write(this,results));
        }
        private sealed class Write(MemoryStore store,ImmutableArray<LocalPartyDungeonMemberResult> members) : IPreparedLocalPartyDungeonWrite
        {public ImmutableArray<LocalPartyDungeonMemberResult> ProposedMembers=>members;public void Commit(){if(store.CommitError is {} e)throw e;foreach(var m in members)store.Accounts[m.Account.Account]=m;store.Commits++;}public void Dispose(){}}
        public Task InitializeLocalEntryAsync(CancellationToken token)=>throw new NotSupportedException();
        public Task<LocalAccountSnapshot> ReadLocalEntryAsync(Guid owner,long epoch,CancellationToken token)=>Task.FromResult(Accounts.Values.Single(a=>a.Account.OwnerGuid==owner&&a.Account.Epoch==epoch).Account);
        public ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid owner,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareCreateAsync(LocalAccountSnapshot e,string n,LocalCharacterTemplate t,uint c,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareSaveAsync(LocalAccountSnapshot e,LocalAccountSnapshot n,bool r,CancellationToken token)=>throw new NotSupportedException();
        public Task ReleaseOwnerAsync(Guid owner,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot e,LocalAssetsSnapshot b,LocalAssetsSnapshot n,CancellationToken token)=>throw new InvalidOperationException("CN opened an individual writer");
    }
}
