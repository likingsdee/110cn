using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class AssetsTests
{
    private static CommandContext MoveContext(LocalAccountSnapshot account,LocalAssetsSnapshot? assets)
    {
        var states=ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),account);
        if(assets is not null)states=states.Add(typeof(LocalAssetsSnapshot),assets);
        return new(account.OwnerGuid,new(true,0,null,states));
    }

    private static async Task SelectedSpecialLobbyMove()
    {
        var baseAccount=Account(Weapon());
        var character=baseAccount.Selected! with {Level=100,Gameplay=baseAccount.Selected.Gameplay with
            {Initialized=true,Progression=baseAccount.Selected.Gameplay.Progression with {Hp=100}}};
        var account=baseAccount with {Phase=LocalEntryPhase.Selected,Selected=character,Characters=[character]};
        var assets=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,character.Id,character.Revision,[new(Weapon(),3,12,Raw())]);
        var store=new MoveReadStore(account,assets);var executor=new LocalAssetsExecutor(store,new FoundationExecutor());
        var channel=new LocalChannelState(LocalChannelKind.SpecialLobby,true,new(126,0,500,330,5)){SpecialChannelId=69};
        var states=ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),account)
            .Add(typeof(LocalAssetsSnapshot),assets).Add(typeof(LocalChannelState),channel);
        var effect=await executor.ExecuteAsync(new LocalAssetsMoveCommand(
            Move(30,source:3,from:12,sourceTemplate:Template,destination:0,to:9,destinationTemplate:0)),
            new(account.OwnerGuid,new(true,0,null,states)),default);
        using var prepared=effect.Prepared;
        var outcome=(LocalAssetsOutcome)(prepared is null?effect:prepared.Commit()??prepared.Success).Outcome!;
        Check.True(outcome.Result==LocalAssetsStatus.Moved,outcome.Reason??"no reason");
        Check.True(store.Scene is not null);
    }

    internal static async Task VerifySharedEquipmentMove(SessionSnapshot scene)
    {
        var original=scene.Get<LocalAccountSnapshot>()!;
        var character=original.Selected! with {Weapon=Weapon()};
        var account=original with {Selected=character,Characters=[character]};
        var assets=scene.Get<LocalAssetsSnapshot>()! with {Weapons=[new(Weapon(),3,12,Raw())]};
        var store=new MoveReadStore(account,assets);
        var executor=new LocalPartyDungeonGuardExecutor(new LocalAssetsExecutor(store,new FoundationExecutor()));
        var request=new LocalAssetsMoveCommand(Move(source:3,from:12,sourceTemplate:Template,destination:0,to:9,destinationTemplate:0));
        async Task<LocalAssetsOutcome> Execute()
        {
            var current=scene with {Modules=scene.Modules!.SetItem(typeof(LocalAccountSnapshot),account).SetItem(typeof(LocalAssetsSnapshot),assets)};
            var effect=await executor.ExecuteAsync(request,new(account.OwnerGuid,current),default);
            using var prepared=effect.Prepared;
            return (LocalAssetsOutcome)(prepared is null?effect:prepared.Commit()??prepared.Success).Outcome!;
        }
        var moved=await Execute();
        Check.True(moved.Result==LocalAssetsStatus.Moved,moved.Reason??moved.Status);
        account=moved.Account;assets=moved.Assets!;
        Check.Equal(LocalEntryPhase.Selected,account.Phase);
        Check.True(store.Scene is null&&assets.Weapons.Single() is {Location:0,Slot:9});
        Check.Equal(LocalAssetsStatus.Replayed,(await Execute()).Result);
    }

    private static async Task MoveOwnerSnapshotReads()
    {
        var account=Account(Weapon());
        var assets=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,account.Selected!.Id,account.Selected.Revision,
            [new(Weapon(),3,12,Raw())]);
        var store=new MoveReadStore(account,assets);var executor=new LocalAssetsExecutor(store,new FoundationExecutor());
        async Task<LocalAssetsOutcome> Run(SessionCommand command,LocalAssetsSnapshot? previous)
        {
            var effect=await executor.ExecuteAsync(command,MoveContext(account,previous),default);
            using var prepared=effect.Prepared;
            var applied=prepared is null?effect:prepared.Commit()??prepared.Success;
            var outcome=(LocalAssetsOutcome)applied.Outcome!;
            if(outcome.Apply){account=outcome.Account;assets=outcome.Assets!;}
            return outcome;
        }
        LocalAssetMove Next(ushort sequence)=>assets.Equipped is null
            ?Move(sequence,sourceTemplate:Template,destinationTemplate:0):Move(sequence);

        Check.Equal(LocalAssetsStatus.Moved,(await Run(new LocalAssetsMoveCommand(Next(30)),null)).Result);
        Check.Equal(1,store.Reads);
        var request=Next(31);
        Check.Equal(LocalAssetsStatus.Moved,(await Run(new LocalAssetsMoveCommand(request),assets)).Result);
        Check.Equal(1,store.Reads); // A new move is fenced by its existing write transaction.
        Check.Equal(LocalAssetsStatus.Replayed,(await Run(new LocalAssetsMoveCommand(request),assets)).Result);
        Check.Equal(2,store.Reads); // A replay still recovers the actual durable state.
        Check.True(ReferenceEquals(assets,store.Candidate)||ReferenceEquals(assets.Receipts,store.Candidate?.Receipts));
        Check.Equal(LocalAssetsStatus.Projected,(await Run(new LocalAssetsReadCommand(),assets)).Result);
        Check.Equal(3,store.Reads);

        foreach(var stale in new[]{assets with {Revision=assets.Revision-1},assets with {AccountRevision=assets.AccountRevision+1}})
        {
            Check.Equal(LocalAssetsStatus.Moved,(await Run(new LocalAssetsMoveCommand(Next((ushort)(32+store.Reads))),stale)).Result);
            Check.True(ReferenceEquals(stale,store.Candidate),"A same-owner cold read lost its receipt candidate.");
        }
        Check.Equal(5,store.Reads);
        foreach(var foreign in new[]{assets with {Owner=Guid.NewGuid()},assets with {Epoch=assets.Epoch+1},
            assets with {CharacterId=checked((ushort)(assets.CharacterId+1))}})
        {
            Check.Equal(LocalAssetsStatus.Moved,(await Run(new LocalAssetsMoveCommand(Next((ushort)(32+store.Reads))),foreign)).Result);
            Check.True(store.Candidate is null,"A receipt candidate crossed an owner, epoch or character boundary.");
        }
        Check.Equal(8,store.Reads);
    }

    private static async Task EntryAssetReadCandidates()
    {
        var account=Account(Weapon());
        var assets=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,account.Selected!.Id,account.Selected.Revision,[new(Weapon(),3,12,Raw())]);
        var store=new MoveReadStore(account,assets){RejectRead=true};
        var end=new FoundationExecutor();
        var skills=new LocalSkillsExecutor(store,new LocalGameplayRulesTests.SkillsCatalog(),new LocalGameplayRulesTests.ProgressionCatalog(),end);
        var pass=new LocalBattlePassExecutor(store,BattlePassMissionTests.Definition(),new CommerceIntegrationTests.Items(),end);
        (ICommandExecutor Executor,SessionCommand Command)[] reads=[
            (skills,new LocalGameplayInitializeCommand()),(skills,new LocalAutomaticAwakeningRecoverCommand()),
            (pass,new LocalBattlePassMissionRefreshCommand(true)),(new LocalSpecialAssetsExecutor(store,end),new LocalSpecialAssetsReadCommand())];
        foreach(var (executor,command) in reads)
        {
            foreach(var published in new[]{assets,assets with {Revision=assets.Revision+1},assets with {Epoch=assets.Epoch+1},
                assets with {Owner=Guid.NewGuid()},assets with {CharacterId=checked((ushort)(assets.CharacterId+1))}})
            {
                var count=store.Reads;
                await executor.ExecuteAsync(command,MoveContext(account,published),default);
                Check.Equal(count+1,store.Reads);
                Check.True(ReferenceEquals(published.BelongsTo(account)?published:null,store.Candidate),
                    $"Wrong receipt candidate for {command.GetType().Name}");
            }
        }
    }
    private sealed class MoveReadStore(LocalAccountSnapshot account,LocalAssetsSnapshot assets) : ILocalAssetsStore
    {
        public bool RejectRead {get;init;}
        public int Reads {get;private set;}
        public LocalAssetsSnapshot? Candidate {get;private set;}
        public LocalChannelTownScene? Scene {get;private set;}
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)
            =>ReadAssetsAsync(expected,null,token);
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot? previous,CancellationToken token)
        {Reads++;Candidate=previous;if(RejectRead)throw new LocalEntryLeaseException();return Task.FromResult(assets with {LastMove=null});}
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
            LocalAssetsSnapshot next,CancellationToken token)
        {
            if(!LocalAssetsRules.SameAccountFacts(account,expected)||!LocalItemRules.SameAssets(assets,before))throw new LocalEntryLeaseException();
            var proposed=LocalAssetsRules.ProposedGameplayAccount(expected,before,expected.Selected! with {Weapon=next.Equipped},next);
            return ValueTask.FromResult<IPreparedLocalAssetsWrite>(new MoveReadWrite(proposed,next,()=>{account=proposed;assets=next;}));
        }
        public ValueTask<IPreparedLocalAssetsWrite> PrepareTownSceneGameplayChangeAsync(LocalAccountSnapshot expected,
            LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,LocalChannelTownScene scene,CancellationToken token)
        {
            Scene=scene;
            return PrepareAssetsAsync(expected,before,next,token);
        }
    }
    private sealed class MoveReadWrite(LocalAccountSnapshot account,LocalAssetsSnapshot assets,Action commit) : IPreparedLocalAssetsWrite
    {
        public LocalAccountSnapshot ProposedAccount=>account;
        public LocalAssetsSnapshot ProposedAssets=>assets;
        public void Commit()=>commit();
        public void Dispose(){}
    }

    private static async Task MoveOwnerSnapshotFences()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(60));var token=deadline.Token;
        await using var database=await MySqlTestDatabase.CreateAsync(token);
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        var store=new MySqlStateStore(lease);await Seed(database.Factory,lease);
        var account=await Select(store,Guid.NewGuid());var before=await store.ReadAssetsAsync(account,token);
        var executor=new LocalAssetsExecutor(store,new FoundationExecutor());
        async Task Reject()
        {
            var effect=await executor.ExecuteAsync(new LocalAssetsMoveCommand(Move()),MoveContext(account,before),token);
            using var prepared=effect.Prepared;
            Check.True(effect.Prepared is null,"A stale owner snapshot reached a prepared success.");
            Check.Equal(LocalAssetsStatus.LeaseLost,((LocalAssetsOutcome)effect.Outcome!).Result);
        }
        await Sql(database.Factory,"UPDATE local_entry_characters SET revision=revision+1 WHERE id="+account.Selected!.Id);
        await Reject();
        await Sql(database.Factory,"UPDATE local_entry_characters SET revision=revision-1 WHERE id="+account.Selected.Id);
        await Sql(database.Factory,"UPDATE local_weapon_assets SET raw119=REPEAT(CHAR(0),119)");
        await Reject();
        await using(var db=await database.Factory.OpenAsync(token))
        {
            using var restore=db.CreateCommand();restore.CommandText="UPDATE local_weapon_assets SET raw119=@raw";
            restore.Parameters.AddWithValue("@raw",Raw().ToArray());Check.Equal(1,await restore.ExecuteNonQueryAsync(token));
        }
        Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(account,token)));
        await Select(store,Guid.NewGuid());
        await Reject();
    }
}
