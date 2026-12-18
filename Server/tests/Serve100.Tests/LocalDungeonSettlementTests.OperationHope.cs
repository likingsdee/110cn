using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private static async Task OperationHopeRewardTransactions()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),
            Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json"));
        var catalog=new LocalOperationHopeRewardCatalog(resources,new LocalPvfItemTemplates(resources));
        catalog.Prepare();
        var missions=LocalOperationHopeRewardCatalog.ReadMissions(resources,[6171,6172,6173,6174,6175,6176,6177,6178,6179]);
        var room=new LocalDungeonRoom(0,0,550059,[new(missions[6].Monster,1,3)]);
        await using var f=await Seed("operation-hope-reward-replay",room,dungeonId:8523);
        f.Run=f.Run with {Gate=77,Seed=(uint)((6UL*(1UL<<32)+8)/9),Definition=f.Run.Definition! with
            {Rooms=[room],Difficulty=2,UsesOrdinaryRewards=false,UsesOrdinaryMonsterDrops=false,
                OperationHope=new(missions.Select(m=>m.Id).ToImmutableArray(),missions,
                    ImmutableDictionary<uint,LocalOperationHopeMap>.Empty,[room.MapId],4,4,26,100)}};
        async Task<LocalDungeonSettlementOutcome> Submit(SessionCommand command)
        {
            var executor=new LocalDungeonSettlementExecutor(f.Store,f.Store,new FoundationExecutor(),operationHopeRewards:catalog);
            return (LocalDungeonSettlementOutcome)f.Apply(await executor.ExecuteAsync(command,f.Context,default)).Outcome!;
        }
        var combat=new LocalDungeonCombatExecutor(f.Store,f.Quests,new LocalGameplayRulesTests.ProgressionCatalog(),new Exp(),
            new FoundationExecutor(),true,operationHopeRewards:catalog);
        ushort actor=f.Run.ActorFirst;
        var death=f.Apply(await combat.ExecuteAsync(Death(actor,f.Account.Selected!.Id),f.Context,default));
        Check.True(((LocalDungeonCombatOutcome)death.Outcome!).DungeonClearCommitted,
            ((LocalDungeonCombatOutcome)death.Outcome!).Reason??"Hope boss did not commit clear");
        Check.Equal(LocalDungeonSettlementStatus.Entered,(await Submit(Confirmation(actor,f.Account.Selected.Id))).Result);
        var result=await Submit(Play());
        Check.True(result.Result==LocalDungeonSettlementStatus.Completed,result.Reason??"Missing result");
        Check.Equal(60U,result.Receipt!.FreeCardReward!.Items.Single(i=>i.Template.TemplateId==10307438).Count);
        Check.Equal(LocalDungeonSettlementStatus.Layout,(await Submit(new LocalDungeonCardLayoutCommand())).Result);
        string resultKey=LocalDungeonSettlementRules.ResultKey(f.Run),freeKey=LocalDungeonSettlementRules.FreeCardKey(f.Run);
        var frozen=f.Assets.Receipts[resultKey];
        var before=f.Account.Selected!.Revision;
        await Sql(f,"CREATE TRIGGER hope_claim_fail BEFORE INSERT ON local_character_receipt_appends FOR EACH ROW BEGIN IF CONVERT(NEW.receipts_json USING utf8mb4) LIKE '%dungeon-free-card%' THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='Hope card rollback'; END IF; END");
        Check.Equal(LocalDungeonSettlementStatus.PersistenceFailure,(await Submit(Free())).Result);
        Check.Equal(before,f.Account.Selected.Revision);
        Check.True(!f.Assets.Receipts.ContainsKey(freeKey));
        await Sql(f,"DROP TRIGGER hope_claim_fail");
        Check.Equal(LocalDungeonSettlementStatus.FreeCard,(await Submit(Free())).Result);
        var revision=f.Account.Selected.Revision;
        Check.Equal(LocalDungeonSettlementStatus.FreeCard,(await Submit(Free())).Result);
        Check.Equal(revision,f.Account.Selected.Revision);
        var cold=await f.Store.ReadAssetsAsync(await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default),default);
        Check.True(LocalDungeonSettlementRules.HasFreeCardClaim(cold,f.Run,result.Receipt));
        Check.Equal(frozen.Result,cold.Receipts[resultKey].Result);
        Check.Equal(60L,cold.Receipts[freeKey].Grants.Where(g=>g.TemplateId==10307438).Sum(g=>(long)g.Granted));
    }

    internal static Task OperationHopeRewardSource()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),
            Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json"));
        var items=new LocalPvfItemTemplates(resources);
        var catalog=new LocalOperationHopeRewardCatalog(resources,items);
        Check.True(catalog.Prepare()>1000);
        var rows=LocalOperationHopeRewardCatalog.ReadMissions(resources,[6171,6172,6173,6174,6175,6176,6177,6178,6179]);
        Check.Equal(9,rows.Length);
        Check.Equal(109006519U,rows[0].Monster);
        Check.Equal(107002892U,rows[^1].Monster);
        Check.True(rows.All(row=>row.Material==10307438&&row.Quantity==60));
        Check.Equal((ushort)0,LocalOperationHopeMission.Select(LocalDungeonState.Empty));
        var room=new LocalDungeonRoom(0,0,550059,[new(rows[6].Monster,95,3)]);
        var layout=new LocalOperationHopeLayout(rows.Select(row=>row.Id).ToImmutableArray(),rows,
            ImmutableDictionary<uint,LocalOperationHopeMap>.Empty,[room.MapId],4,4,26,100);
        var definition=new LocalDungeonDefinition(8523,95,0,0,0,room)
            {OperationHope=layout,Rooms=[room],ResourceHash=new string('B',64),Difficulty=2,UsesOrdinaryRewards=false};
        var character=TownRouteCatalogTests.Character(95,6170);
        var account=LocalAccountSnapshot.Empty(Guid.NewGuid()) with {Epoch=1,Phase=LocalEntryPhase.TownReady,
            Selected=character,Characters=[character],AssetRevision=character.Revision};
        var assets=new LocalAssetsSnapshot(account.OwnerGuid,1,character.Id,character.Revision,[]);
        var run=new LocalDungeonState(account.OwnerGuid,1,character.Id,LocalDungeonPhase.Ready,77,[8523],definition,0)
            {RunId=Guid.NewGuid(),Room=room,DungeonCleared=true,InitializedRooms=[(0,0)]};
        var plan=catalog.PlanCard(account,assets,run);
        Check.Equal(LocalOperationHopeMission.CardPolicy,plan.Policy);
        Check.Equal((ushort)6171,LocalOperationHopeMission.Select(run));
        Check.True(!LocalOperationHopeMission.Completed(run));
        Check.True(plan.Items.Count(item=>item.Template.Kind!=LocalItemKind.Stackable)==1);
        Check.True(plan.Items.Single(item=>item.Template.TemplateId==10307917).Count is 130 or 140 or 200);
        Check.True(plan.Items.All(item=>item.Template.TemplateId!=10307438));
        Check.Equal(JsonSerializer.Serialize(plan),JsonSerializer.Serialize(catalog.PlanCard(account,assets,run)));
        Check.Throws<InvalidDataException>(()=>catalog.PlanCard(account,assets,run with {DungeonCleared=false}));
        uint missionSeed=(uint)((6UL*(1UL<<32)+8)/9);
        var eligible=run with {Seed=missionSeed,DeadActors=[run.ActorFirst]};
        Check.Equal((ushort)6177,LocalOperationHopeMission.Select(eligible));
        Check.True(LocalOperationHopeMission.Completed(eligible));
        Check.Throws<InvalidDataException>(()=>catalog.PlanCard(account,assets,eligible));
        Check.Equal(1,catalog.PlanGround(run,run.ActorFirst,room.Monsters[0],character).Length);
        Check.Equal(2,catalog.PlanGround(run,run.ActorFirst,new(LocalOperationHopeMission.HiddenMonster,95,0),character).Length);
        Check.Equal(0,catalog.PlanGround(run,run.ActorFirst,new(12345,95,0),character).Length);
        return Task.CompletedTask;
    }
}
