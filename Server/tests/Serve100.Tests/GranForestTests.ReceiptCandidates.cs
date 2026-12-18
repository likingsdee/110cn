using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class GranForestTests
{
    private static IEnumerable<(string,Func<Task>)> ReceiptCandidateCases()
    {
        yield return("Dungeon count forwards only its original owner receipt candidate across coordinate revisions",CountReceiptCandidate);
        yield return("Dungeon count publishes freshly read receipts and preserves only an unchanged immediate move replay",CountReceiptPublication);
        yield return("Dungeon room count uses only confirmed receipts and refreshes on a miss",LoadedRoomCount);
        yield return("Dungeon entry room load and first visit forward the original owner receipt candidate",EntryReceiptCandidates);
        yield return("Dungeon selector read refreshes only its original asset module without reopening the selector",SelectorReceiptPublication);
        yield return("Dungeon selector rejects refreshed wear inconsistent with its published account before asset publication",SelectorReceiptMismatch);
        yield return("Dungeon pending confirmation and deferred result publish only verified assets before settlement exists",PendingReceiptPublication);
    }

    private static Task PendingReceiptPublication()
    {
        var account=ReceiptCandidateAccount(Guid.NewGuid());var assets=ReceiptCandidateAssets(account);
        foreach(var status in new[]{LocalDungeonSettlementStatus.PendingConfirmation,LocalDungeonSettlementStatus.ResultDeferred})
        foreach(bool apply in new[]{false,true})
        {
            var outcome=new LocalDungeonSettlementOutcome(status,account,LocalDungeonState.Empty,null,assets,Apply:apply);
            Check.True(ReferenceEquals(assets,outcome.StateChanges.OfType<LocalAssetsSnapshot>().Single()));
            Check.Equal(1,outcome.StateChanges.Length);
        }
        foreach(var status in new[]{LocalDungeonSettlementStatus.Rejected,LocalDungeonSettlementStatus.LeaseLost,LocalDungeonSettlementStatus.PersistenceFailure})
            Check.True(new LocalDungeonSettlementOutcome(status,account,LocalDungeonState.Empty,null,assets).StateChanges.IsEmpty);
        return Task.CompletedTask;
    }

    private static LocalAccountSnapshot ReceiptCandidateAccount(Guid owner)
    {
        var template=new InitializedTemplates().Get(0)!;
        var character=new LocalCharacter(1,0,"MEMO",0,1,100,9,template.Stats,38,2,1085,249,5,0,template.SourceHash)
            {Gameplay=template.Gameplay};
        return new(LocalAccountSnapshot.LocalAccount,owner,1,LocalEntryPhase.TownReady,[character],character);
    }

    private static LocalAssetsSnapshot ReceiptCandidateAssets(LocalAccountSnapshot account)=>
        new(account.OwnerGuid,account.Epoch,account.Selected!.Id,account.Selected.Revision,[]);

    private static CommandContext ReceiptCandidateContext(LocalAccountSnapshot account,LocalAssetsSnapshot? assets,
        LocalDungeonState? run=null)
    {
        var modules=ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),account);
        if(assets is not null)modules=modules.Add(typeof(LocalAssetsSnapshot),assets);
        if(run is not null)modules=modules.Add(typeof(LocalDungeonState),run);
        return new(account.OwnerGuid,new(true,0,null,modules));
    }

    private static async Task CountReceiptCandidate()
    {
        var account=ReceiptCandidateAccount(Guid.NewGuid());var assets=ReceiptCandidateAssets(account);
        var store=new ReceiptCandidateStore {ReadResult=assets};
        var executor=new LocalDungeonSpecialRewardCountExecutor(store,new ReceiptCountCatalog(),new FoundationExecutor());
        foreach(var previous in new LocalAssetsSnapshot?[]{assets,assets with {Revision=assets.Revision-1},
            assets with {Owner=Guid.NewGuid()},assets with {Epoch=assets.Epoch+1},assets with {CharacterId=2},null})
        {
            await executor.ExecuteAsync(new LocalDungeonSpecialRewardCountCommand(),ReceiptCandidateContext(account,previous),default);
            bool sameOwner=previous is not null&&previous.Owner==account.OwnerGuid&&previous.Epoch==account.Epoch
                &&previous.CharacterId==account.Selected!.Id;
            Check.True(ReferenceEquals(sameOwner?previous:null,store.LastCandidate),
                "Count must pass its own owner receipt candidate even when only coordinates advanced its revision");
        }
        Check.Equal(6,store.Reads);
    }

    private static async Task LoadedRoomCount()
    {
        var account=ReceiptCandidateAccount(Guid.NewGuid());
        var assets=ReceiptCandidateAssets(account);
        var store=new ReceiptCandidateStore {ReadResult=assets,CountReceiptsCurrent=true};
        var executor=new LocalDungeonSpecialRewardCountExecutor(store,new ReceiptCountCatalog(),new FoundationExecutor());
        var load=new LocalDungeonSpecialRewardCountCommand {AfterRoomLoad=true};
        var context=ReceiptCandidateContext(account,assets);
        var warm=(LocalDungeonSpecialRewardCountOutcome)(await executor.ExecuteAsync(load,context,default)).Outcome!;
        Check.Equal(0,store.Reads);
        Check.True(warm.StateChanges.IsEmpty,"A receipt-only query must not publish the bag");
        store.CountReceiptsCurrent=false;
        var cold=(LocalDungeonSpecialRewardCountOutcome)(await executor.ExecuteAsync(load,context,default)).Outcome!;
        Check.Equal(1,store.Reads);
        Check.True(ReferenceEquals(assets,cold.Assets));
        Check.True(warm.Rows.SequenceEqual(cold.Rows));
        store.CountReceiptsCurrent=true;
        await executor.ExecuteAsync(load,ReceiptCandidateContext(account,assets with {Revision=assets.Revision-1}),default);
        await executor.ExecuteAsync(load,ReceiptCandidateContext(account,assets with {Owner=Guid.NewGuid()}),default);
        await executor.ExecuteAsync(new LocalDungeonSpecialRewardCountCommand(),context,default);
        Check.Equal(4,store.Reads);
        Check.Equal(2,store.ReceiptChecks);
    }

    private static async Task CountReceiptPublication()
    {
        var account=ReceiptCandidateAccount(Guid.NewGuid());var assets=ReceiptCandidateAssets(account);
        const string marker="PRIVATE_RECEIPT_HISTORY_MUST_NOT_ENTER_COUNT_LOG";
        var receipts=assets.Receipts.Add("history:publication",new("history:publication",marker,"unchanged",1));
        var fresh=assets with {Receipts=receipts,ReceiptStoreSnapshot=new ReceiptCandidateSeal(receipts)};
        var store=new ReceiptCandidateStore {ReadResult=fresh};
        var executor=new LocalDungeonSpecialRewardCountExecutor(store,new ReceiptCountCatalog(),new FoundationExecutor());
        var effect=await executor.ExecuteAsync(new LocalDungeonSpecialRewardCountCommand(),ReceiptCandidateContext(account,null),default);
        Check.True(effect.Prepared is null,"A count read must not acquire a gameplay write");
        var published=effect.Outcome!.StateChanges.OfType<LocalAssetsSnapshot>().SingleOrDefault();
        Check.True(ReferenceEquals(fresh,published),"The first cold count must publish its newly validated receipt snapshot to the original owner");
        Check.True(!JsonSerializer.Serialize(effect.Outcome,effect.Outcome.GetType()).Contains(marker,StringComparison.Ordinal),
            "A count outcome must not serialize its private receipt history into diagnostics");

        var movement=new LocalAssetMove(10,0,9,100,1,0,10,0,0,0,0,0);
        var replay=new LocalAssetMoveReceipt(movement,new(0,9,1,0,10),assets.Revision);
        var previous=fresh with {LastMove=replay};
        effect=await executor.ExecuteAsync(new LocalDungeonSpecialRewardCountCommand(),ReceiptCandidateContext(account,previous),default);
        published=effect.Outcome!.StateChanges.OfType<LocalAssetsSnapshot>().Single();
        Check.Equal(replay,published.LastMove);
        var advanced=account.Selected! with {Revision=account.Selected.Revision+1};
        var movedAccount=account with {Selected=advanced,Characters=[advanced]};
        store.ReadResult=fresh with {Revision=advanced.Revision};
        effect=await executor.ExecuteAsync(new LocalDungeonSpecialRewardCountCommand(),ReceiptCandidateContext(movedAccount,previous),default);
        published=effect.Outcome!.StateChanges.OfType<LocalAssetsSnapshot>().Single();
        Check.True(published.LastMove is null,"A coordinate revision must not revive an older immediate inventory replay");

        store.ReadResult=fresh with {Gold=1};
        effect=await executor.ExecuteAsync(new LocalDungeonSpecialRewardCountCommand(),ReceiptCandidateContext(account,previous),default);
        published=effect.Outcome!.StateChanges.OfType<LocalAssetsSnapshot>().Single();
        Check.True(published.LastMove is null,"A refreshed durable wallet must invalidate an older immediate inventory replay");
    }

    private static async Task EntryReceiptCandidates()
    {
        var account=ReceiptCandidateAccount(Guid.NewGuid());var assets=ReceiptCandidateAssets(account) with {Revision=8};
        var entryStore=new ReceiptEntryStore();var store=new ReceiptCandidateStore {StopAtRead=true};
        var start=new LocalDungeonRoom(0,1,58548,[]);var next=new LocalDungeonRoom(1,1,58549,[]);
        var definition=new LocalDungeonDefinition(3,1,0,1,1,start){Rooms=[start,next]};
        var catalog=new EmptyNavigationCatalog(definition);
        var executor=new LocalDungeonExecutor(entryStore,Routes(),catalog,new FoundationExecutor(),store,new ReceiptEmptyQuests(),true);
        var selecting=new LocalDungeonState(account.OwnerGuid,account.Epoch,1,LocalDungeonPhase.Selecting,2,[3]);
        var loading=selecting with {Phase=LocalDungeonPhase.Loading,Definition=definition,RunId=Guid.NewGuid(),Room=start,
            ActorFirst=402,Visited=ImmutableHashSet.Create(((byte)0,(byte)1))};
        foreach(var (command,run) in new (SessionCommand,LocalDungeonState)[]{
            (new LocalDungeonEnterCommand(3,true,0),selecting),
            (new LocalDungeonLoadedCommand(),loading),
            (new LocalDungeonMoveCommand(1,1),loading with {Phase=LocalDungeonPhase.Ready,
                ClearedRooms=ImmutableHashSet.Create(((byte)0,(byte)1))})})
        {
            await Check.ThrowsAsync<ReceiptCandidateReadReached>(()=>executor.ExecuteAsync(command,
                ReceiptCandidateContext(account,assets,run),default).AsTask());
            Check.True(ReferenceEquals(assets,store.LastCandidate),"Each necessary dungeon read must retain the original owner's receipt candidate");
        }
        Check.Equal(3,store.Reads);Check.Equal(3,entryStore.Fences);
    }

    private static async Task SelectorReceiptPublication()
    {
        var account=ReceiptCandidateAccount(Guid.NewGuid());
        var character=account.Selected! with {Town=40,Area=7};account=account with {Selected=character,Characters=[character]};
        var previous=ReceiptCandidateAssets(account) with {Revision=8};var fresh=previous with {Revision=9};
        var store=new ReceiptCandidateStore {ReadResult=fresh};
        var executor=new LocalDungeonExecutor(new ReceiptEntryStore(),new GhentTowns(LocalWisdomRules.Gate),
            new ReceiptWisdomCatalog(),new FoundationExecutor(),store);
        var opened=(LocalDungeonOutcome)(await executor.ExecuteAsync(new LocalDungeonSelectCommand(0),
            ReceiptCandidateContext(account,previous),default)).Outcome!;
        Check.Equal(LocalDungeonStatus.SelectorOpened,opened.Result);Check.Equal(18U,opened.RequiredEntryTickets);
        Check.True(ReferenceEquals(previous,store.LastCandidate));
        Check.True(ReferenceEquals(fresh,opened.StateChanges.OfType<LocalAssetsSnapshot>().Single()));
        var acknowledged=(LocalDungeonOutcome)(await executor.ExecuteAsync(new LocalDungeonSelectCommand(LocalWisdomRules.Dungeon),
            ReceiptCandidateContext(account,fresh,opened.Run),default)).Outcome!;
        Check.Equal(LocalDungeonStatus.SelectorAcknowledged,acknowledged.Result);Check.True(!acknowledged.Apply);
        Check.Equal(1,acknowledged.StateChanges.Length);Check.True(ReferenceEquals(fresh,acknowledged.StateChanges[0]));
        Check.True(ReferenceEquals(fresh,store.LastCandidate));Check.Equal(2,store.Reads);
        Check.True((acknowledged with {RefreshAssets=false}).StateChanges.IsEmpty,"Asset refresh must be an explicit opt-in for existing read-only outcomes");
        Check.True((acknowledged with {Result=LocalDungeonStatus.Rejected}).StateChanges.IsEmpty,"Rejected flows must not publish a refreshed snapshot");
    }

    private static async Task SelectorReceiptMismatch()
    {
        var account=ReceiptCandidateAccount(Guid.NewGuid());
        var template=new LocalItemTemplate(500,LocalItemKind.Equipment,9,64,14,1,45,1,1,new string('A',64)){WornSlotIsNative=true};
        var worn=new LocalItemAsset(Guid.NewGuid(),template,1,3,14,new(123,45),ImmutableArray.CreateRange(new byte[119]),[]);
        var character=account.Selected! with {Town=40,Area=7,Worn=[worn]};account=account with {Selected=character,Characters=[character]};
        var previous=ReceiptCandidateAssets(account) with {Items=[worn]};
        var store=new ReceiptCandidateStore();
        var executor=new LocalDungeonExecutor(new ReceiptEntryStore(),new GhentTowns(LocalWisdomRules.Gate),
            new ReceiptWisdomCatalog(),new FoundationExecutor(),store);
        await using var owner=new GameSession(8,new ReceiptSeedExecutor(executor));
        await owner.SubmitAsync(new ReceiptSeedCommand(account,previous));
        var before=owner.Snapshot;account=before.Get<LocalAccountSnapshot>()!;previous=before.Get<LocalAssetsSnapshot>()!;
        // This models a complete, internally consistent database read whose wear
        // changed without its revision. It cannot replace the still-published wearer.
        store.ReadResult=previous with {Items=[worn with {Location=0,Slot=9}]};
        var durableCharacter=account.Selected! with {Worn=[]};
        LocalAssetsRules.Validate(store.ReadResult,account with {Selected=durableCharacter,Characters=[durableCharacter]});
        await Check.ThrowsAsync<InvalidDataException>(()=>owner.SubmitAsync(new LocalDungeonSelectCommand(0)));
        Check.True(ReferenceEquals(before.Modules,owner.Snapshot.Modules),"A failed read validation must not publish account, assets or selector state");
        Check.True(owner.Snapshot.Active);Check.Equal(1,store.Reads);
    }

    private sealed record ReceiptCandidateSeal(ImmutableDictionary<string,LocalRewardReceipt> Receipts):ILocalReceiptStoreSnapshot;
    private sealed record ReceiptSeedCommand(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):SessionCommand;
    private sealed record ReceiptSeedOutcome(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {
        public string Status=>"Seeded";
        public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];
    }
    private sealed class ReceiptSeedExecutor(ICommandExecutor inner):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ReceiptSeedCommand seed
                ?ValueTask.FromResult(new CommandEffect("ReceiptSeed",new ReceiptSeedOutcome(seed.Account with {OwnerGuid=context.SessionId},seed.Assets with {Owner=context.SessionId})))
                :inner.ExecuteAsync(command,context,token);
    }
    private sealed class ReceiptCandidateReadReached:Exception { }
    private sealed class ReceiptCandidateStore:ILocalAssetsStore
    {
        public LocalAssetsSnapshot ReadResult {get;set;}=null!;
        public LocalAssetsSnapshot? LastCandidate {get;private set;}
        public int Reads {get;private set;}
        public bool StopAtRead {get;init;}
        public bool CountReceiptsCurrent {get;set;}
        public int ReceiptChecks {get;private set;}
        public Task<bool> AreDungeonCountReceiptsCurrentAsync(LocalAccountSnapshot account,LocalAssetsSnapshot previous,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();ReceiptChecks++;
            return Task.FromResult(CountReceiptsCurrent);
        }
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot account,CancellationToken token)=>ReadAssetsAsync(account,null,token);
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot account,LocalAssetsSnapshot? previous,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();Reads++;LastCandidate=previous;
            if(StopAtRead)throw new ReceiptCandidateReadReached();
            return Task.FromResult(ReadResult);
        }
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
            LocalAssetsSnapshot next,CancellationToken token)=>throw new InvalidOperationException("Count must remain a pure read");
    }
    private sealed class ReceiptCountCatalog:ILocalDungeonSpecialRewardCatalog
    {
        public byte GhentDailyLimit=>6;
        public LocalDungeonSpecialRewardPlan? Plan(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run,DateTimeOffset now)
            =>throw new InvalidOperationException("A count must not plan a reward");
    }
    private sealed class ReceiptEmptyQuests:ILocalQuestCatalog
    {
        public LocalQuestDefinition? Get(ushort id)=>null;
        public ImmutableArray<LocalQuestDefinition> All=>[];
        public uint ExperienceReward(LocalQuestDefinition quest,byte level)=>0;
    }
    private sealed class ReceiptWisdomCatalog:ILocalDungeonCatalog
    {
        public ImmutableArray<uint> Available(int gate,byte level)=>gate==LocalWisdomRules.Gate?[LocalWisdomRules.Dungeon]:[];
        public LocalDungeonDefinition? Get(int gate,uint id,byte level)=>Available(gate,level).Contains(id)
            ?new(id,1,0,0,0,new(0,0,1,[])){EntryTicketCount=18}:null;
    }
    private sealed class ReceiptEntryStore:ILocalEntryStore
    {
        public int Fences {get;private set;}
        public Task ValidateLocalCharacterAsync(LocalAccountSnapshot expected,CancellationToken token){token.ThrowIfCancellationRequested();Fences++;return Task.CompletedTask;}
        public Task InitializeLocalEntryAsync(CancellationToken token)=>throw new NotSupportedException();
        public Task<LocalAccountSnapshot> ReadLocalEntryAsync(Guid owner,long epoch,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid owner,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareCreateAsync(LocalAccountSnapshot expected,string name,LocalCharacterTemplate template,uint created,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareSaveAsync(LocalAccountSnapshot expected,LocalAccountSnapshot next,bool release,CancellationToken token)=>throw new NotSupportedException();
        public Task ReleaseOwnerAsync(Guid owner,CancellationToken token)=>throw new NotSupportedException();
    }
}
