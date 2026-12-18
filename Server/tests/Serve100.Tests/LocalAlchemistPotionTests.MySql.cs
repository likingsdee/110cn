using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalAlchemistPotionTests
{
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Sacred Blessing MySQL activation, C40 rollback, one revival and cold read",BlessingMySql);
    }

    private static async Task BlessingMySql()
    {
        const long now=1800000000000L;
        const uint itemId=2600020;
        const string cooldown="group:354";
        const string receiptResult="sacred-blessing;coin:0;hp/mp:one-third";
        await using var fixture=await QuestCinematicTests.Fixture.CreateMySql();
        var account=fixture.Account;
        var storage=fixture.AssetsStore;
        var item=Template(itemId,1);
        var catalog=new LocalPvfPotionCatalog();
        Check.True(catalog.Prepare(item,Text(1200000,1,"[cooltime group]\n354\n[cooltime maintenance]\n1 1 1")));
        var grant=LocalAssetMutations.PlanChange(account,fixture.Assets,[],[new(item,1,new(0,0))],new(Coin:7-fixture.Assets.Coin));
        using(var write=await storage.PrepareGameplayChangeAsync(account,fixture.Assets,account.Selected!,grant,default))
        {
            write.Commit();
            fixture.Account=account=write.ProposedAccount;
            fixture.Assets=write.ProposedAssets;
        }
        var source=fixture.Assets.Items.Single(row=>row.Template.TemplateId==itemId);
        var room=new LocalDungeonRoom(1,1,900,[]);
        var dungeon=new LocalDungeonDefinition(211,1,0,1,1,room);
        var run=new LocalDungeonState(account.OwnerGuid,account.Epoch,account.Selected!.Id,LocalDungeonPhase.Ready,0,[],dungeon)
            {RunId=Guid.NewGuid(),Room=room};
        var potions=new LocalPotionExecutor(storage,catalog,new FoundationExecutor(),()=>now);
        var use=new LocalPotionUseCommand(1,source.Slot,0,1,itemId);
        var fate=new LocalFateState(account.OwnerGuid,account.Epoch,account.Selected.Id,run.RunId,[]){Authorized=true};
        var facts=await fixture.ReadFactsAsync();
        var rejected=await potions.ExecuteAsync(use,Context(run,fate),default);
        Check.True(rejected.Prepared is null);
        Check.Equal(LocalPotionStatus.Rejected,((LocalPotionOutcome)rejected.Outcome!).Result);
        Check.Equal(facts,await fixture.ReadFactsAsync());
        var raid=await potions.ExecuteAsync(use,Context(run with {Gate=LocalRaidDungeonExecutor.Gate(6)}),default);
        Check.True(raid.Prepared is null);
        Check.Equal(LocalPotionStatus.Rejected,((LocalPotionOutcome)raid.Outcome!).Result);
        Check.Equal(facts,await fixture.ReadFactsAsync());
        var used=await potions.ExecuteAsync(use,Context(run),default);
        using(var write=used.Prepared!)
        {
            Check.True(write is not null);
            Check.True(write!.Commit() is null);
            var activated=(LocalPotionOutcome)write.Success.Outcome!;
            Check.Equal(LocalPotionStatus.Used,activated.Result);
            fixture.Account=account=activated.Account;
            fixture.Assets=activated.Assets!;
        }
        var cold=await fixture.ColdMySqlStoreAsync();
        var active=await cold.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
        var blessing=active.Characters.Single().Gameplay.AlchemistBlessing!;
        Check.Equal(new LocalAlchemistBlessing(account.OwnerGuid,account.Epoch,run.RunId,now+1200000),blessing);
        Check.Equal(now+1200000,active.Characters.Single().Gameplay.PotionCooldowns[cooldown]);
        Check.True(!(await cold.ReadAssetsAsync(account,default)).Items.Any(row=>row.InstanceId==source.InstanceId));

        var revival=new LocalRevivalExecutor(storage,new FoundationExecutor(),calendar:new Clock(now+1));
        var packet=LocalRevivalPackets.ReadDeath([17,0,21,0,0,0]);
        var command=new LocalPlayerDeathCommand(packet.X,packet.Y,packet.Related);
        string activeFacts=await fixture.ReadFactsAsync();
        await fixture.ExecuteMySqlAsync("CREATE TRIGGER reject_blessing_revive AFTER UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='blessing rollback'");
        try
        {
            await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>await revival.ExecuteAsync(command,Context(run),default));
            Check.Equal(activeFacts,await fixture.ReadFactsAsync());
            Check.True((await cold.ReadAssetsAsync(account,default)).Receipts.IsEmpty);
            Check.Equal(blessing,(await cold.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default)).Characters.Single().Gameplay.AlchemistBlessing!);
        }
        finally {await fixture.ExecuteMySqlAsync("DROP TRIGGER reject_blessing_revive");}

        var planned=await revival.ExecuteAsync(command,Context(run),default);
        LocalRevivalOutcome revived;
        using(var write=planned.Prepared!)
        {
            Check.True(write is not null);
            Check.True(write!.Commit() is null);
            revived=(LocalRevivalOutcome)write.Success.Outcome!;
        }
        fixture.Account=revived.Account;
        fixture.Assets=revived.Assets!;
        Check.Equal(LocalRevivalStatus.Revived,revived.Result);
        Check.True(revived.BlessedRevival);
        Check.Equal(7L,fixture.Assets.Coin);
        string receipt=$"revive:{run.RunId:N}:1";
        Check.Equal(receiptResult,fixture.Assets.Receipts[receipt].Result);
        var repeated=await revival.ExecuteAsync(new LocalCoinRevivalCommand(account.Selected!.Id),Context(revived.Run),default);
        Check.Equal(LocalRevivalStatus.Replay,((LocalRevivalOutcome)repeated.Outcome!).Result);
        using(var nextDeath=(await revival.ExecuteAsync(command,Context(revived.Run),default)).Prepared!)
        {
            var dead=(LocalRevivalOutcome)nextDeath.Success.Outcome!;
            Check.Equal(LocalRevivalStatus.Dead,dead.Result);
            Check.True(!dead.BlessedRevival);
        }

        await fixture.EntryStore.ReleaseOwnerAsync(account.OwnerGuid,default);
        cold=await fixture.ColdMySqlStoreAsync();
        using(var login=await cold.PrepareLoginAsync(Guid.NewGuid(),default))
        {
            login.Commit();
            account=login.Proposed;
        }
        var character=account.Characters.Single();
        Check.True(character.Gameplay.AlchemistBlessing is null);
        Check.Equal(now+1200000,character.Gameplay.PotionCooldowns[cooldown]);
        Check.Equal(checked((uint)(character.Stats.Get("hp_max")/3)),character.Gameplay.Progression.Hp);
        Check.Equal(checked((uint)(character.Stats.Get("mp_max")/3)),character.Gameplay.Progression.Mp);
        using(var select=await cold.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=character},false,default))
        {
            select.Commit();
            account=select.Proposed;
        }
        var durable=await cold.ReadAssetsAsync(account,default);
        Check.True(!durable.Items.Any(row=>row.InstanceId==source.InstanceId));
        Check.Equal(7L,durable.Coin);
        Check.Equal(receiptResult,durable.Receipts[receipt].Result);

        CommandContext Context(LocalDungeonState current,LocalFateState? fateState=null)
        {
            var context=fixture.Context();
            var modules=context.Snapshot.Modules!.SetItem(typeof(LocalDungeonState),current);
            if(fateState is not null)modules=modules.SetItem(typeof(LocalFateState),fateState);
            return context with {Snapshot=context.Snapshot with
                {Modules=modules}};
        }
    }
}
