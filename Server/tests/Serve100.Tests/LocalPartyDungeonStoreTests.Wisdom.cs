using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class LocalPartyDungeonStoreTests
{
    private static async Task WisdomPartyCosts()
    {
        await using var first=new GameSession(16,new LocalPartyDungeonCoordinatorTests.Publisher());
        await using var second=new GameSession(16,new LocalPartyDungeonCoordinatorTests.Publisher());
        await using var f=await Fixture.Create([first.Id,second.Id]);
        await using var world=new LocalPartyWorld();
        var players=new List<LocalPartyDungeonCoordinatorTests.Player>();
        var stone=LocalPartyDungeonCoordinatorTests.WisdomTemplate(LocalWisdomRules.Ticket);
        var pass=LocalPartyDungeonCoordinatorTests.WisdomTemplate(LocalPartyDungeonCoordinatorTests.WisdomFixturePass);
        foreach(var session in new[]{first,second})
        {
            var original=f.Members.Single(m=>m.Account.OwnerGuid==session.Id);var selected=original.Account.Selected!;
            var character=selected with {Level=session==first?(byte)96:(byte)100,Gameplay=selected.Gameplay with
            {
                Quests=LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(12177,1)},
                Progression=selected.Gameplay.Progression with {Fatigue=156,FatigueDay=LocalProgressionRules.DayKey(DateTimeOffset.UtcNow)}
            }};
            ImmutableArray<LocalAssetGrant> items=session==first?[new(stone,18,new(0,0))]
                :[new(stone,24,new(0,0)),new(pass,1,new(0,0))];
            var beforeAssets=original.Assets??throw new InvalidDataException("Missing test inventory");
            var funded=LocalAssetsRules.PlanChange(original.Account,beforeAssets,[],items,new());
            using var write=await f.Store.PrepareGameplayChangeAsync(original.Account,beforeAssets,character,funded,f.Token);
            write.Commit();var player=new LocalPartyDungeonCoordinatorTests.Player(session);
            await player.Publish(write.ProposedAccount,write.ProposedAssets,new LocalChannelState(LocalChannelKind.Town){SelectionGeneration=1});
            players.Add(player);
        }
        var a=players[0];var b=players[1];
        Check.True((await world.InviteAsync(a.Identity,b.Identity,1)).Accepted);
        Check.True((await world.AnswerAsync(b.Identity,a.Identity.Character,true)).Accepted);
        var towns=new LocalPartyDungeonCoordinatorTests.PartyWisdomTowns();
        var catalog=new LocalPartyDungeonCoordinatorTests.PartyWisdomCatalog();
        var coordinator=new LocalPartyDungeonCoordinator(world,f.Store,f.Store,f.Store,towns,catalog,
            peerReady:_=>true,guildEventPlannerFactory:(assets,_)=>new LocalDungeonExecutor(f.Store,towns,catalog,new FoundationExecutor(),assets,clientDelegatedCombat:true));
        var selector=await coordinator.ExecuteAsync(a.Identity,new LocalDungeonSelectCommand(0),f.Token);
        Check.True(selector.Accepted,selector.Reason??"Wisdom selector failed");
        var enter=new LocalDungeonEnterCommand(LocalWisdomRules.Dungeon,true,0);
        string before=await f.Facts();
        await f.Sql($"CREATE TRIGGER fail_wisdom_follower BEFORE UPDATE ON local_entry_characters FOR EACH ROW BEGIN IF OLD.id={b.Identity.Character} THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='party rollback'; END IF; END");
        try
        {
            Check.True(!(await coordinator.ExecuteAsync(a.Identity,enter,f.Token)).Accepted);
            Check.Equal(before,await f.Facts());
        }
        finally{await f.Sql("DROP TRIGGER fail_wisdom_follower");}
        var entered=await coordinator.ExecuteAsync(a.Identity,enter,f.Token);Check.True(entered.Accepted,entered.Reason??"Wisdom admission failed");
        string committed=await f.Facts();
        Check.True((await coordinator.ExecuteAsync(a.Identity,enter,f.Token)).Accepted);
        Check.Equal(committed,await f.Facts());
        var cold=f.Cold();
        foreach(var player in players)
        {
            var account=await cold.ReadLocalEntryAsync(player.Session.Id,player.Account.Epoch,f.Token);
            Check.Equal((ushort)148,account.Selected!.Gameplay.Progression.Fatigue);
            var assets=await cold.ReadAssetsAsync(account,f.Token);
            var run=player.Session.Snapshot.Get<LocalDungeonState>()!;LocalWisdomRules.RequireEntry(assets,run);
            var key=LocalWisdomRules.EntryKey(run.RunId);
            var invoice=JsonSerializer.Deserialize<LocalWisdomEntryInput>(assets.Receipts[key].Input)!;
            Check.Equal(player==a?stone.TemplateId:pass.TemplateId,invoice.Debits.Single().Expected!.Template.TemplateId);
            Check.Equal(player==a?18U:1U,invoice.Debits.Single().Count);
            Check.Equal(player==a?0L:24L,LocalItemRules.All(assets).Where(i=>i.Template.TemplateId==stone.TemplateId).Sum(i=>(long)i.Count));
        }
    }
}
