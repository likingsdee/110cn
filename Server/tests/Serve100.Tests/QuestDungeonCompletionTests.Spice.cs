using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class QuestDungeonCompletionTests
{
    // Exact gameplay fields decoded from stackable/10162001/10162711.stk.
    private const string Spice="""
        [usable job]
        `[all]`
        [/usable job]
        [attach type]
        `[trade]`
        [minimum level]
        0
        [weight]
        0
        [price]
        0
        [cool time]
        1500
        [stackable type]
        `[throw]` 2
        [unlimited waste]
        1
        [int data]
        76328 0 0 450 0 100
        [/int data]
        """;
    private static async Task SpiceReward()
    {
        var item=LocalPvfItemTemplates.Parse(10162711,false,Spice,new('F',64));
        Check.Equal((ushort)65,item.FirstBagSlot);Check.Equal((ushort)120,item.LastBagSlot);
        Check.Equal((byte)1,item.MinimumLevel);Check.Equal(LocalItemKind.Stackable,item.Kind);
        foreach(string invalid in new[]{Spice.Replace("76328","76329",StringComparison.Ordinal),
            Spice.Replace("[throw]","[material]",StringComparison.Ordinal),Spice.Replace("[trade]","[account]",StringComparison.Ordinal),
            Spice+"\n[usable period]\n1\n",Spice+"\n[minimum level]\n0\n",Spice+"\n[stack limit]\n1\n"})
            Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(10162711,false,invalid,new('F',64)));
        Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(10162712,false,Spice,new('F',64)));
        Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(10162711,true,Spice,new('F',64)));
        await using var f=await Fixture.Create("spice");
        var quest=Objective with {Id=3212,Data=[53522],DestinationDungeons=[26],Rewards=[new(10162711,1)],RewardRows=[]};
        f.Catalog=new LocalGameplayRulesTests.QuestCatalog(quest);
        var room=f.Run.Room! with {MapId=53522};
        f.Run=f.Run with {Room=room,Definition=f.Run.Definition! with {Id=26,Start=room,Rooms=[room],QuestConnections=ImmutableHashSet.Create((ushort)3212)}};
        var character=f.Account.Selected! with {Gameplay=f.Account.Selected!.Gameplay with {Quests=LocalQuestState.Empty}};
        character=LocalQuestsRules.Accept(character,f.Assets,quest,f.Catalog);
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,character,f.Assets,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        Rejected(await f.Execute(new LocalQuestCompleteCommand(3212)));await f.Kill();
        var before=f.Account;var assets=f.Assets;
        var missing=await f.Execute(new LocalQuestCompleteCommand(3212));Rejected(missing);
        Check.Equal((ushort)0x7F01,Outcome(missing).Error);Check.Equal(LocalQuestsRules.UnsupportedRewardReason,Outcome(missing).Reason!);
        f.Items=id=>id==10162711?item:null;
        var abandoned=await f.Execute(new LocalQuestCompleteCommand(3212));Check.True(abandoned.Prepared is not null);abandoned.Prepared!.Dispose();
        await f.Reload();Check.Equal(before.Selected!.Revision,f.Account.Selected!.Revision);Check.True(LocalItemRules.SameAssets(assets,f.Assets));
        f.Adopt(Commit(await f.Execute(new LocalQuestCompleteCommand(3212))));
        var granted=f.Assets.Items.Single();Check.Equal(10162711U,granted.Template.TemplateId);Check.Equal(1U,granted.Count);
        var receiptGrant=f.Assets.Receipts["quest:3212"].Grants.Single();
        Check.Equal((byte)0,granted.Location);Check.Equal((ushort)3,granted.Slot);
        Check.Equal(granted.InstanceId,receiptGrant.InstanceId);Check.Equal(granted.Location,receiptGrant.Location);
        Check.Equal(granted.Slot,receiptGrant.Slot);Check.Equal(1U,receiptGrant.Granted);
        Check.True(!f.Account.Selected!.Gameplay.Quests.Active.ContainsKey(3212));Check.Equal((byte)1,f.Account.Selected.Gameplay.Quests.Cleared[3212]);
        var revision=f.Account.Selected.Revision;await f.Reconnect();
        Check.True(LocalItemRules.Same(granted,f.Assets.Items.Single()));
        var replay=await f.Execute(new LocalQuestCompleteCommand(3212));Check.True(replay.Prepared is null);
        Check.Equal(LocalGameplayStatus.Completed,Outcome(replay).Result);Check.Equal(granted.InstanceId,Outcome(replay).Assets!.Items.Single().InstanceId);
        Check.True(LocalItemRules.Same(granted,Outcome(replay).Assets!.Items.Single()));
        Check.Equal(revision,Outcome(replay).Account.Selected!.Revision);
    }
}
