using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static class BlackPurgatoryDailyRewardTests
{
    private const string Hash="AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Black Purgatory daily unlimited rewards all four dungeons on every new run and retains rollback replay",Unlimited);
        yield return("Black Purgatory daily C71 requires the complete permanent ordinary result before drawing",RejectsMissingResult);
        yield return("Black Purgatory daily C71 keeps the frozen draw across rollback and commits and replays once",RollbackReplay);
        yield return("Black Purgatory daily automatic card timeout commits once and shares the C71 replay receipt",TimeoutReplay);
        yield return("Black Purgatory daily uncertain reward commit preserves the original exception and retires the owner",UnknownCommit);
    }
    private static async Task Unlimited()
    {
        foreach(uint dungeon in new uint[]{100000522,100000523,100000524,100000525})
        {
            var store=new Store();var catalog=new Catalog();
            await using var owner=new GameSession(8,new LocalBlackPurgatoryDailyRewardExecutor(store,catalog,new Inner(store),
                ()=>DateTimeOffset.Parse("2026-11-13T12:00:00Z"),_=>0,unlimitedChallenges:true));
            for(int i=0;i<3;i++)
            {
                await owner.SubmitAsync(new Initialize(dungeon));store.RollbackCommits=1;
                var failed=(LocalDungeonSettlementOutcome)(await owner.SubmitAsync(new LocalDungeonFreeCardCommand(CompleteBody:[0,0]))).Outcome!;
                Check.Equal(LocalDungeonSettlementStatus.PersistenceFailure,failed.Result);
                var granted=(LocalDungeonSettlementOutcome)(await owner.SubmitAsync(new LocalDungeonFreeCardCommand(CompleteBody:[0,0]))).Outcome!;
                Check.Equal(LocalDungeonSettlementStatus.FreeCard,granted.Result);Check.Equal((uint)((i+1)*2),store.Assets!.Items.Single().Count);
                long revision=store.Assets.Revision;
                await owner.SubmitAsync(new LocalDungeonFreeCardCommand(CompleteBody:[0,0]));Check.Equal(revision,store.Assets.Revision);
                Check.Equal(i+1,catalog.Draws);
            }
        }
    }
    private static async Task RejectsMissingResult()
    {
        var store=new Store {OmitResult=true};var catalog=new Catalog();
        await using var owner=new GameSession(8,new LocalBlackPurgatoryDailyRewardExecutor(store,catalog,new Inner(store),()=>DateTimeOffset.Parse("2026-11-13T12:00:00Z"),_=>0));
        await owner.SubmitAsync(new Initialize());
        var result=await owner.SubmitAsync(new LocalDungeonFreeCardCommand(CompleteBody:[0,0]));
        Check.Equal(LocalDungeonSettlementStatus.Rejected,((LocalDungeonSettlementOutcome)result.Outcome!).Result);
        Check.Equal(0,catalog.Draws);Check.Equal(0,store.Prepares);Check.True(store.Assets!.Items.IsEmpty);
    }
    private static async Task RollbackReplay()
    {
        var store=new Store {RollbackCommits=1};var catalog=new Catalog();
        await using var owner=new GameSession(8,new LocalBlackPurgatoryDailyRewardExecutor(store,catalog,new Inner(store),()=>DateTimeOffset.Parse("2026-11-13T12:00:00Z"),_=>0));
        await owner.SubmitAsync(new Initialize());
        var first=await owner.SubmitAsync(new LocalDungeonFreeCardCommand(CompleteBody:[0,0]));
        var failed=(LocalDungeonSettlementOutcome)first.Outcome!;
        Check.True(failed.Result==LocalDungeonSettlementStatus.PersistenceFailure,$"Expected known rollback, got {failed.Result}: {failed.Reason}");
        Check.Equal(1,catalog.Draws);Check.True(store.Assets!.Items.IsEmpty);Check.Equal(2L,store.Assets.Revision);
        var run=owner.Snapshot.Get<LocalDungeonState>()!;
        var second=await owner.SubmitAsync(new LocalDungeonCardTimeoutCommand(run.RunId,1));
        Check.Equal(LocalDungeonSettlementStatus.FreeCard,((LocalDungeonSettlementOutcome)second.Outcome!).Result);
        Check.Equal(1,catalog.Draws);Check.Equal(2,store.Prepares);Check.Equal(2,store.Commits);
        Check.Equal(3L,store.Assets.Revision);Check.Equal(2U,store.Assets.Items.Single().Count);
        Check.True(store.Assets.Items.Single().InstanceId!=Guid.Empty);
        Check.Equal(4,store.Assets.Receipts.Count);
        var revision=store.Assets.Revision;var identity=store.Assets.Items.Single().InstanceId;
        var third=await owner.SubmitAsync(new LocalDungeonFreeCardCommand(CompleteBody:[0,0]));
        Check.Equal(LocalDungeonSettlementStatus.FreeCard,((LocalDungeonSettlementOutcome)third.Outcome!).Result);
        Check.Equal(1,catalog.Draws);Check.Equal(2,store.Prepares);Check.Equal(revision,store.Assets.Revision);
        Check.Equal(identity,store.Assets.Items.Single().InstanceId);
    }
    private static async Task TimeoutReplay()
    {
        var store=new Store();var catalog=new Catalog();
        await using var owner=new GameSession(8,new LocalBlackPurgatoryDailyRewardExecutor(store,catalog,new Inner(store),()=>DateTimeOffset.Parse("2026-11-13T12:00:00Z"),_=>0));
        await owner.SubmitAsync(new Initialize());
        var run=owner.Snapshot.Get<LocalDungeonState>()!;
        var first=await owner.SubmitAsync(new LocalDungeonCardTimeoutCommand(run.RunId,1));
        Check.Equal(LocalDungeonSettlementStatus.FreeCard,((LocalDungeonSettlementOutcome)first.Outcome!).Result);
        Check.Equal(1,catalog.Draws);Check.Equal(1,store.Prepares);Check.Equal(1,store.Commits);
        var revision=store.Assets!.Revision;var identity=store.Assets.Items.Single().InstanceId;
        var replay=await owner.SubmitAsync(new LocalDungeonFreeCardCommand(CompleteBody:[0,0]));
        Check.Equal(LocalDungeonSettlementStatus.FreeCard,((LocalDungeonSettlementOutcome)replay.Outcome!).Result);
        Check.Equal(1,catalog.Draws);Check.Equal(1,store.Prepares);Check.Equal(revision,store.Assets.Revision);
        Check.Equal(identity,store.Assets.Items.Single().InstanceId);
    }
    private static async Task UnknownCommit()
    {
        var error=new IOException("Daily reward commit outcome unknown");var store=new Store {Unknown=error};var catalog=new Catalog();
        await using var owner=new GameSession(8,new LocalBlackPurgatoryDailyRewardExecutor(store,catalog,new Inner(store),()=>DateTimeOffset.Parse("2026-11-13T12:00:00Z"),_=>0));
        await owner.SubmitAsync(new Initialize());
        try {await owner.SubmitAsync(new LocalDungeonFreeCardCommand(CompleteBody:[0,0]));throw new InvalidOperationException("Unknown commit was hidden");}
        catch(IOException actual){Check.True(ReferenceEquals(error,actual));}
        Check.True(!owner.Snapshot.Active);Check.True(ReferenceEquals(error,owner.UncertainCommit?.Cause));Check.Equal(1,catalog.Draws);
    }
    private sealed record Initialize(uint Dungeon=100000522):SessionCommand;
    private sealed record State(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets,LocalDungeonState Run,LocalDungeonSettlementState Settlement):IModuleOutcome
    {public string Status=>"SyntheticDaily";public ImmutableArray<IModuleState> StateChanges=>[Account,Assets,Run,Settlement];}
    private sealed class Inner(Store store):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            if(command is Initialize initialization)
            {
                var stats=new LocalCharacterStats(new[]{"hp_max","mp_max","strength","vitality","intelligence","spirit",
                    "fire_resistance","water_resistance","dark_resistance","light_resistance","inventory_limit",
                    "hp_regen_speed","mp_regen_speed","move_speed","attack_speed","cast_speed","hit_recovery","jump_power","weight"}
                    .ToImmutableDictionary(key=>key,key=>key=="inventory_limit"?1000000L:100L));
                var profile=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalGameplayProfile.Empty.Progression with {Hp=100,Mp=100}};
                var character=new LocalCharacter(1,0,"DAILY",0,100,1,2,stats,85,1,100,200,5,0,Hash){Gameplay=profile};
                var account=new LocalAccountSnapshot(LocalAccountSnapshot.LocalAccount,context.SessionId,1,LocalEntryPhase.TownReady,[character],character);
                var room=new LocalDungeonRoom(0,0,1,[]);
                var definition=new LocalDungeonDefinition(initialization.Dungeon,100,0,0,0,room)
                    {Rooms=[room],Difficulty=0,SelectableDifficulties=[0,2],UsesOrdinaryRewards=false,ResourceHash=Hash};
                var run=LocalDungeonState.Empty with {Owner=context.SessionId,Epoch=1,CharacterId=1,RunId=Guid.NewGuid(),
                    Phase=LocalDungeonPhase.Ready,Definition=definition,Gate=162,Room=room,DungeonCleared=true,
                    InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0)),ClearedRooms=ImmutableHashSet.Create(((byte)0,(byte)0)),
                    MonsterExperienceTotals=[0,0,0,0],ClearElapsedMilliseconds=123};
                var previous=store.Assets;
                if(store.Account is {} existing){account=existing;character=existing.Selected!;}
                var assets=previous is null?new LocalAssetsSnapshot(context.SessionId,1,1,2,[]):previous with {Revision=previous.Revision+2};
                if(previous is not null)
                {
                    character=character with {Revision=assets.Revision};account=account with {Selected=character,Characters=[character]};
                }
                var entry=LocalDungeonSettlementRules.Proof(account,assets,run,402,[0,0,0,0,0,0]);
                var entryReceipt=new LocalRewardReceipt(LocalDungeonSettlementRules.EntryKey(run),JsonSerializer.Serialize(entry),
                    JsonSerializer.Serialize(new LocalDungeonSettlementReceiptResult(123,0,[0,0,0,0])),assets.Revision-1);
                var resultReceipt=new LocalRewardReceipt(LocalDungeonSettlementRules.ResultKey(run),JsonSerializer.Serialize(entry with {Body=Convert.ToBase64String(new byte[42])}),
                    JsonSerializer.Serialize(new LocalDungeonSettlementReceiptResult(123,0,[0,0,0,0])),assets.Revision);
                assets=assets with {Receipts=assets.Receipts.Add(entryReceipt.Key,entryReceipt)};
                if(!store.OmitResult)assets=assets with {Receipts=assets.Receipts.Add(resultReceipt.Key,resultReceipt)};
                store.Assets=assets;store.Account=account;
                return ValueTask.FromResult(new CommandEffect("SyntheticDaily",new State(account,assets,run,new(context.SessionId,1,1,run.RunId,402,true,true))));
            }
            var owner=context.Snapshot.Get<LocalAccountSnapshot>()!;var current=context.Snapshot.Get<LocalDungeonState>()!;
            var state=context.Snapshot.Get<LocalDungeonSettlementState>()! with {EmptyCardRevealed=true};
            return ValueTask.FromResult(new CommandEffect("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(
                LocalDungeonSettlementStatus.FreeCard,owner,current,state,store.Assets,new(123,0,[0,0,0,0]),true)));
        }
    }
    private sealed class Catalog:ILocalBlackExileRewardCatalog
    {
        public int Draws;
        public ImmutableArray<LocalBlackExileRewardPrepared> Prepared=>[];
        public LocalBlackExileRewardPrepared? Get(uint id)=>null;
        public LocalBlackExileRewardPlan Plan(uint id,int stage,Func<uint,uint> random,DateTimeOffset now)=>throw new InvalidOperationException("Daily must use its actual difficulty");
        public LocalBlackExileRewardPlan Plan(LocalDungeonDefinition dungeon,int stage,Func<uint,uint> random,DateTimeOffset now)
        {
            Draws++;
            var template=new LocalItemTemplate(500,LocalItemKind.Stackable,120,175,ushort.MaxValue,1000000,0,1,ushort.MaxValue,Hash){PvfGiftItem=true};
            var grant=LocalGiftBoxRules.Grant(template,2,now);
            return new(LocalBlackExileRewardRules.Policy,Hash,dungeon.Id,dungeon.Id,1,0,0,1,
                [new(0,100,[grant with {Detail=[]}],[]){SourceColumns=[100,0,dungeon.Difficulty,1,0,1]}]){Difficulty=dungeon.Difficulty};
        }
    }
    private sealed class Store:ILocalAssetsStore
    {
        public bool OmitResult;public int RollbackCommits,Prepares,Commits;public Exception? Unknown;
        public LocalAssetsSnapshot? Assets;public LocalAccountSnapshot? Account;
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)=>Task.FromResult(Assets!);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)
            =>throw new NotSupportedException("Daily uses the shared gameplay transaction");
        public ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,CancellationToken token)
        {
            Prepares++;
            var items=next.Items.Select(item=>item.InstanceId==Guid.Empty?item with {InstanceId=Guid.NewGuid()}:item).ToImmutableArray();
            var actual=next with {Revision=before.Revision+1,Items=items};
            var grants=LocalAssetMutations.Granted(before,actual);
            actual=LocalReceiptChanges.MapNewReceipts(before,actual,receipt=>receipt with {Revision=actual.Revision,Grants=grants});
            var account=LocalAssetsRules.ProposedGameplayAccount(expected,before,character,actual);
            return ValueTask.FromResult<IPreparedLocalAssetsWrite>(new Write(this,account,actual));
        }
        private sealed class Write(Store store,LocalAccountSnapshot account,LocalAssetsSnapshot assets):IPreparedLocalAssetsWrite
        {
            public LocalAccountSnapshot ProposedAccount=>account;public LocalAssetsSnapshot ProposedAssets=>assets;
            public void Commit()
            {
                store.Commits++;
                if(store.Unknown is {} unknown)throw unknown;
                if(store.RollbackCommits>0){store.RollbackCommits--;throw new LocalEntryPersistenceException("Commit",new IOException("Known daily rollback"));}
                store.Account=account;store.Assets=assets;
            }
            public void Dispose(){}
        }
    }
}
