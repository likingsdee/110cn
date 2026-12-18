using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private sealed class ResumeCatalog(LocalDungeonDefinition definition):ILocalDungeonCatalog
    {
        public ImmutableArray<uint> Available(int gate,byte level)=>[definition.Id];
        public LocalDungeonDefinition? Get(int gate,uint id,byte level)=>id==definition.Id?definition:null;
    }
    private sealed class ResumeGold:ILocalDungeonDropCatalog
    {
        public string Hash=>new('C',64);
        public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster)=>[new(17)];
    }
    private static Task OrdinaryCheckpointSkyResources()
    {
        string source=Environment.GetEnvironmentVariable("SERVE100_SELECTION_PVF_PATH")??Path.Combine(Program.Root,"Data/Pvf/Script.pvf");
        using var resources=new PvfResourceProvider(source,Path.Combine(Path.GetDirectoryName(source)!,"Client100Profile.json"));
        var quests=new LocalQuestCatalog(resources);quests.Prepare();var catalog=new LocalDungeonCatalog(resources,quests);
        var actor=TownRouteCatalogTests.Character(100,[3167]);actor=actor with {Gameplay=actor.Gameplay with
            {Initialized=true,Progression=actor.Gameplay.Progression with {Hp=100,Mp=80}}};
        var account=LocalAccountSnapshot.Empty(Guid.NewGuid()) with {Epoch=1,Phase=LocalEntryPhase.TownReady,Selected=actor,Characters=[actor]};
        foreach(uint id in new uint[]{12,15})
        {
            var definition=catalog.GetForCharacter(185,id,actor,0,[],0)??throw new InvalidDataException("Actual ordinary Sky dungeon is unavailable: "+id);
            var room=definition.Rooms.Last();
            var run=new LocalDungeonState(account.OwnerGuid,1,actor.Id,LocalDungeonPhase.Ready,185,[id],definition,123)
                {RunId=Guid.NewGuid(),Room=room,Visited=ImmutableHashSet.Create((room.X,room.Y)),InitializedRooms=ImmutableHashSet.Create((room.X,room.Y))};
            Check.True(LocalDungeonCheckpoint.Supports(run),"ordinary Sky resources must be recoverable");
            var saved=LocalDungeonCheckpoint.Capture(actor,run).Gameplay.DungeonCheckpoint!;
            var restored=saved.Restore(account with {OwnerGuid=Guid.NewGuid(),Epoch=2},catalog);
            Check.Equal(run.RunId,restored.RunId);Check.Equal(room.MapId,restored.Room!.MapId);
            Check.Equal(definition.ResourceHash,restored.Definition!.ResourceHash);Check.True(restored.InitializedRooms.IsEmpty);
            Check.Throws<InvalidDataException>(()=>saved.Restore(account,new ResumeCatalog(definition with {ResourceHash=new('F',64)})));
            Check.True(!LocalDungeonCheckpoint.Supports(run with {PartyMemberCount=2}));
        }
        return Task.CompletedTask;
    }
    private static async Task OrdinaryCheckpointTransactions()
    {
        await using var f=await Seed("ordinary-resume");
        var source=f.Run;var catalog=new ResumeCatalog(source.Definition!);var drops=new ResumeGold();
        async Task Reconnect()
        {
            await f.Store.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
            using(var write=await f.Store.PrepareLoginAsync(Guid.NewGuid(),default)){write.Commit();f.Account=write.Proposed;}
            using(var write=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.TownReady,Selected=f.Account.Characters.Single()},false,default))
            {write.Commit();f.Account=write.Proposed;}
            var cold=await f.ColdStoreAsync();f.Assets=await cold.ReadAssetsAsync(f.Account,default);
            f.Run=LocalDungeonState.Empty;
            var resumeContext=f.Context;
            resumeContext=resumeContext with {Snapshot=resumeContext.Snapshot with {Modules=resumeContext.Snapshot.Modules!
                .SetItem(typeof(LocalChannelState),new LocalChannelState(LocalChannelKind.Town,true))}};
            var resumed=(LocalDungeonOutcome)f.Apply(await new LocalDungeonExecutor(cold,new ExitTowns(),catalog,new FoundationExecutor(),assetsStore:cold)
                .ExecuteAsync(new LocalDungeonResumeCommand(),resumeContext,default)).Outcome!;
            Check.Equal(LocalDungeonStatus.EntryResumed,resumed.Result);
            Check.Equal(source.RunId,f.Run.RunId);Check.Equal(source.Owner,f.Run.FactOwner);
            Check.True(f.Run.InitializedRooms.IsEmpty,"a new client must rebuild its own room cache");
            f.Settlement=null;f.Pending=LocalDungeonPendingConfirmationState.Empty;f.Recovery=null;
            f.Apply(await new LocalDungeonExecutor(f.Store,new ExitTowns(),catalog,new FoundationExecutor(),assetsStore:f.Store)
                .ExecuteAsync(new LocalDungeonLoadedCommand(),f.Context,default));
            Check.Equal(LocalDungeonPhase.Ready,f.Run.Phase);
        }
        f.Apply(await Combat(f,Death(402,f.Account.Selected!.Id),drops:drops));
        var ground=f.Run.GroundDrops.Values.Single();var firstDeath=f.Assets.Receipts[ground.DeathKey];
        await Reconnect();Check.True(f.Run.DeadActors.Contains(402));Check.Equal(1,f.Run.GroundDrops.Count);
        long revision=f.Assets.Revision;ulong experience=f.Account.Selected!.Gameplay.Progression.Experience;
        var replay=(LocalDungeonCombatOutcome)f.Apply(await Combat(f,Death(402,f.Account.Selected!.Id),drops:drops)).Outcome!;
        Check.Equal(LocalDungeonCombatStatus.Replay,replay.Result);Check.Equal(experience,f.Account.Selected.Gameplay.Progression.Experience);
        Check.Equal(revision,f.Assets.Revision);Check.Equal(firstDeath.Input,f.Assets.Receipts[ground.DeathKey].Input);
        var body=new byte[20];BinaryPrimitives.WriteUInt32LittleEndian(body,ground.ObjectKey);
        var pickup=new LocalDungeonPickupCommand(ground.ObjectKey,body.ToImmutableArray());
        var pickups=new LocalDungeonPickupExecutor(f.Store,new FoundationExecutor());
        var checkpoint=f.Account.Selected.Gameplay.DungeonCheckpoint;
        await Sql(f,"CREATE TRIGGER abort_ordinary_pickup BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='Ordinary pickup rollback'");
        Check.Equal(LocalDungeonPickupStatus.Rejected,((LocalDungeonPickupOutcome)f.Apply(await pickups.ExecuteAsync(pickup,f.Context,default)).Outcome!).Result);
        Check.Equal(checkpoint,f.Account.Selected.Gameplay.DungeonCheckpoint);Check.True(f.Run.GroundDrops.ContainsKey(ground.ObjectKey));
        await Sql(f,"DROP TRIGGER abort_ordinary_pickup");
        await Reconnect();Check.True(f.Run.GroundDrops.ContainsKey(ground.ObjectKey));
        Check.Equal(LocalDungeonPickupStatus.Accepted,((LocalDungeonPickupOutcome)f.Apply(await pickups.ExecuteAsync(pickup,f.Context,default)).Outcome!).Result);
        long gold=f.Assets.Gold;await Reconnect();Check.True(f.Run.GroundDrops.IsEmpty);Check.Equal(gold,f.Assets.Gold);
        Check.Equal(LocalDungeonPickupStatus.Replay,((LocalDungeonPickupOutcome)f.Apply(await pickups.ExecuteAsync(pickup,f.Context,default)).Outcome!).Result);
        Check.Equal(gold,f.Assets.Gold);
        await Kill(f,403);Check.True(f.Run.DungeonCleared);
        Check.Equal(LocalDungeonSettlementStatus.Entered,(await Execute(f,Boss(owner:f.Account.Selected!.Id))).Result);
        var rewards=new CardRewards();Check.Equal(LocalDungeonSettlementStatus.Completed,(await Execute(f,Play(),rewards:rewards)).Result);
        await Execute(f,new LocalDungeonCardLayoutCommand());await Execute(f,Free(),rewards:rewards);
        gold=f.Assets.Gold;experience=f.Account.Selected!.Gameplay.Progression.Experience;var freeKey=LocalDungeonSettlementRules.FreeCardKey(f.Run);
        await Reconnect();
        Check.Equal(LocalDungeonSettlementStatus.EntryReplay,(await Execute(f,Boss(owner:f.Account.Selected!.Id))).Result);
        var repeated=Play();var repeatedBody=repeated.CompleteBody.ToArray();repeatedBody[10]=0;
        Check.Equal(LocalDungeonSettlementStatus.ResultReplay,(await Execute(f,new LocalDungeonPlayResultCommand(0,repeatedBody.ToImmutableArray()),rewards:rewards)).Result);
        await Execute(f,new LocalDungeonCardLayoutCommand());await Execute(f,Free(),rewards:rewards);
        Check.Equal(gold,f.Assets.Gold);Check.Equal(experience,f.Account.Selected!.Gameplay.Progression.Experience);
        Check.True(f.Assets.Receipts.ContainsKey(freeKey));
        await Execute(f,ExitCommand(2,1));Check.True(f.Account.Selected.Gameplay.DungeonCheckpoint is null);
    }
}
