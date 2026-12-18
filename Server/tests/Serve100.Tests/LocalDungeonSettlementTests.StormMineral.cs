using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private static async Task StormMineralTransactions()
    {
        var room=new LocalDungeonRoom(0,0,901,[new(11,5,0),new(12,5,3)]);
        await using var f=await Seed("storm-iolite",room,dungeonId:100000003);
        f.Run=f.Run with {Gate=182,RequestedDungeon=100000003,Definition=f.Run.Definition! with {Difficulty=4}};
        var admission=new LocalStormLaneEntryInput(LocalStormLaneRules.Policy,f.Run.CharacterId,f.Run.RunId,100000003,100000003,f.Run.Seed,f.Run.Definition!.ResourceHash);
        await SaveAssets(f,LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(),
            new(LocalStormLaneRules.EntryKey(f.Run.RunId),JsonSerializer.Serialize(admission),"admitted")));
        var drops=DungeonDropResourceTests.StormMaterialCatalog(f.Run.Definition);
        f.Apply(await Combat(f,Death(402,f.Account.Selected!.Id),drops:drops));
        var report=Death(403,f.Account.Selected!.Id);long revision=f.Assets.Revision;
        await Sql(f,"CREATE TRIGGER abort_storm_iolite BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='Iolite death rollback'");
        Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,report,drops:drops)).Outcome!).Result);
        Check.Equal(revision,f.Assets.Revision);Check.True(!f.Run.DeadActors.Contains(403));
        await Sql(f,"DROP TRIGGER abort_storm_iolite");
        var killed=(LocalDungeonCombatOutcome)f.Apply(await Combat(f,report,drops:drops)).Outcome!;
        Check.True(killed.Result==LocalDungeonCombatStatus.Accepted,killed.Reason??killed.Status);
        var material=killed.Drops.Single(drop=>drop.Reward.Template?.TemplateId==10312876);
        Check.Equal(1U,material.Reward.ItemCount);revision=f.Assets.Revision;
        Check.Equal(LocalDungeonCombatStatus.Replay,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,report,drops:drops)).Outcome!).Result);
        Check.Equal(revision,f.Assets.Revision);
        var body=new byte[20];BinaryPrimitives.WriteUInt32LittleEndian(body,material.ObjectKey);
        var pickup=new LocalDungeonPickupCommand(material.ObjectKey,body.ToImmutableArray());
        var executor=new LocalDungeonPickupExecutor(f.Store,new FoundationExecutor());
        async Task<LocalDungeonPickupOutcome> Pick()=> (LocalDungeonPickupOutcome)f.Apply(await executor.ExecuteAsync(pickup,f.Context,default)).Outcome!;
        await Sql(f,"CREATE TRIGGER abort_storm_pickup BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='Iolite pickup rollback'");
        Check.Equal(LocalDungeonPickupStatus.Rejected,(await Pick()).Result);Check.Equal(revision,f.Assets.Revision);
        Check.True(f.Run.GroundDrops.ContainsKey(material.ObjectKey));
        await Sql(f,"DROP TRIGGER abort_storm_pickup");
        Check.Equal(LocalDungeonPickupStatus.Accepted,(await Pick()).Result);revision=f.Assets.Revision;
        var item=LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==10312876);Check.Equal(1U,item.Count);
        Check.Equal(LocalDungeonPickupStatus.Replay,(await Pick()).Result);Check.Equal(revision,f.Assets.Revision);
        var cold=await (await f.ColdStoreAsync()).ReadAssetsAsync(f.Account,default);
        Check.Equal(item.InstanceId,LocalItemRules.All(cold).Single(row=>row.Template.TemplateId==10312876).InstanceId);
        Check.Equal(1U,LocalItemRules.All(cold).Single(row=>row.Template.TemplateId==10312876).Count);
    }
}
