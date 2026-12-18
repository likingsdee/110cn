using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class QuestGoldRewardTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Quest gold uses catalog reward at the pre-award level and the final level carrying limit",RewardLevel);
        yield return("Quest joint gold freezes each claim level and shares the final cap without replaying awards",JointClaims);
        yield return("Quest satisfied delivery child retains dynamic gold for its own claim before the parent",SatisfiedChild);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {yield return("Quest actual4873 PVF dynamic gold credits101 once through MySQL and survives reconnect",ActualResources);}

    private static async Task ActualResources()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),
            Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json"));
        var quests=new LocalQuestCatalog(resources);quests.Prepare([3145,4873]);
        var q=quests.Get(4873)!;Check.True(q.UnsupportedReason is null,q.UnsupportedReason??"Actual4873 is unsupported");
        Check.Equal(LocalQuestKind.MeetNpc,q.Kind);Check.Equal((byte)1,q.MinimumLevel);Check.True(q.Rewards.IsEmpty);
        Check.True(q.Required.Single().SequenceEqual(new ushort[]{3145}));
        await using var f=await QuestCinematicTests.Fixture.CreateMySql(catalog:quests);
        var c=f.Account.Selected!;
        // The tutorial is already complete at this isolated fixture boundary.
        await f.Save(c with {Level=1,Gameplay=c.Gameplay with {Progression=c.Gameplay.Progression with {Experience=0},
            Quests=LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(3145,1)}}});
        long before=f.Assets.Gold;
        await f.Apply(new LocalQuestAcceptCommand(q.Id),LocalGameplayStatus.Accepted);
        await f.Apply(new LocalQuestTriggerCommand(q.Id,0,0),LocalGameplayStatus.Progressed);
        string ready=await f.ReadFactsAsync();
        await f.ExecuteMySqlAsync("""
            CREATE TRIGGER fail_quest_gold BEFORE UPDATE ON local_entry_characters FOR EACH ROW
                SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic quest gold rollback'
            """);
        try{await f.Reject(new LocalQuestCompleteCommand(q.Id),LocalGameplayStatus.PersistenceFailure);}
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER fail_quest_gold");}
        Check.Equal(ready,await f.ReadFactsAsync());Check.Equal(before,f.Assets.Gold);
        Check.True(f.Account.Selected!.Gameplay.Quests.Active.ContainsKey(q.Id));
        Check.True(!f.Assets.Receipts.ContainsKey("quest:"+q.Id));
        await f.Apply(new LocalQuestCompleteCommand(q.Id),LocalGameplayStatus.Completed);
        Check.Equal(before+101,f.Assets.Gold);Check.Equal(101u,Receipt(f,q.Id).GoldAward);Check.Equal(0u,Receipt(f,q.Id).DiscardedGoldAward);
        string claimed=await f.ReadFactsAsync();
        await f.Apply(new LocalQuestCompleteCommand(q.Id),LocalGameplayStatus.Completed);
        await f.Reconnect(Guid.NewGuid());await f.Apply(new LocalQuestCompleteCommand(q.Id),LocalGameplayStatus.Completed);
        Check.Equal(claimed,await f.ReadFactsAsync());Check.Equal(before+101,f.Assets.Gold);
    }

    private sealed class Catalog(LocalQuestDefinition[] definitions,Func<LocalQuestDefinition,byte,uint> gold,
        Func<LocalQuestDefinition,uint> experience):ILocalQuestCatalog
    {
        public readonly List<(ushort Quest,byte Level)> GoldCalls=[];
        public ImmutableArray<LocalQuestDefinition> All=>definitions.ToImmutableArray();
        public LocalQuestDefinition? Get(ushort id)=>definitions.SingleOrDefault(q=>q.Id==id);
        public uint ExperienceReward(LocalQuestDefinition quest,byte playerLevel)=>experience(quest);
        public uint GoldReward(LocalQuestDefinition quest,byte playerLevel)
        {GoldCalls.Add((quest.Id,playerLevel));return gold(quest,playerLevel);}
    }
    private sealed class CarryPolicy(long level23):ILocalAssetCarryPolicy
    {
        public long GoldCarryLimit(byte level)=>level==22?100:level==23?level23:3000;
        public long ItemWeight(uint templateId)=>0;
    }
    private static LocalQuestCompletionReceipt Receipt(QuestCinematicTests.Fixture f,ushort id)
        =>JsonSerializer.Deserialize<LocalQuestCompletionReceipt>(f.Assets.Receipts["quest:"+id].Result)!;
    private static async Task<QuestCinematicTests.Fixture> Create(string name,ILocalQuestCatalog catalog,long level23Limit)
    {
        await using var seed=await QuestCinematicTests.Fixture.Create(name,catalog:catalog);
        var store=new SqliteStateStore(seed.File,new CarryPolicy(level23Limit));
        return new(){EntryStore=store,AssetsStore=store,File=seed.File,Account=seed.Account,
            Assets=await store.ReadAssetsAsync(seed.Account,default),Catalog=catalog};
    }

    private static async Task RewardLevel()
    {
        var q=LocalQuestCatalog.Parse(7000,LocalGameplayRulesTests.MeetNpc);Check.Equal(0u,q.GoldAward);
        var catalog=new Catalog([q],(_,level)=>level==22?2268u:8000u,_=>2200);
        await using var f=await Create("GOLD-LEVEL",catalog,5000);
        await f.Apply(new LocalQuestAcceptCommand(q.Id),LocalGameplayStatus.Accepted);
        await f.Apply(new LocalQuestTriggerCommand(q.Id,0,0),LocalGameplayStatus.Progressed);
        await f.Apply(new LocalQuestCompleteCommand(q.Id),LocalGameplayStatus.Completed);
        Check.Equal((byte)23,f.Account.Selected!.Level);Check.Equal(2268L,f.Assets.Gold);
        Check.True(catalog.GoldCalls.SequenceEqual(new (ushort,byte)[]{(q.Id,22)}));
        Check.Equal(2268u,Receipt(f,q.Id).GoldAward);Check.Equal(0u,Receipt(f,q.Id).DiscardedGoldAward);
        string claimed=await f.ReadFactsAsync();catalog.GoldCalls.Clear();
        await f.Apply(new LocalQuestCompleteCommand(q.Id),LocalGameplayStatus.Completed);
        await f.Reconnect(Guid.NewGuid());await f.Apply(new LocalQuestCompleteCommand(q.Id),LocalGameplayStatus.Completed);
        Check.Equal(claimed,await f.ReadFactsAsync());Check.Equal(0,catalog.GoldCalls.Count);
    }

    private static async Task JointClaims()
    {
        var first=LocalQuestCatalog.Parse(3613,LocalGameplayRulesTests.MeetNpc.Replace("[normal]","[sub]")
            .Replace("100\n[/int data]","41\n[/int data]")+"[main quest]\n3286\n");
        var last=LocalQuestCatalog.Parse(3614,LocalGameplayRulesTests.MeetNpc.Replace("[normal]","[sub]")
            .Replace("100\n[/int data]","40\n[/int data]")+"[main quest]\n3286\n");
        var parent=LocalQuestCatalog.Parse(3286,LocalGameplayRulesTests.MeetNpc.Replace("[normal]","[epic]").Replace("meet npc","quest clear")
            .Replace("[sub type]\n-1","[sub type]\n2").Replace("100\n[/int data]","3613 3614\n[/int data]"));
        Check.True(new[]{first,last,parent}.All(q=>q.GoldAward==0));
        var catalog=new Catalog([parent,first,last],(q,level)=>q.Id==3614?(level==22?2268u:8000u):q.Id==3286?(level==23?1000u:9000u):0u,
            q=>q.Id==3614?2200u:q.Id==3286?100u:0u);
        await using var f=await Create("GOLD-JOINT",catalog,500);
        await f.Apply(new LocalQuestAcceptCommand(parent.Id),LocalGameplayStatus.Accepted);
        await f.Apply(new LocalQuestAcceptCommand(first.Id),LocalGameplayStatus.Accepted);
        await f.Apply(new LocalQuestTriggerCommand(first.Id,0,0),LocalGameplayStatus.Progressed);
        await f.Apply(new LocalQuestCompleteCommand(first.Id),LocalGameplayStatus.Completed);
        await f.Apply(new LocalQuestAcceptCommand(last.Id),LocalGameplayStatus.Accepted);
        await f.Apply(new LocalQuestTriggerCommand(last.Id,0,0),LocalGameplayStatus.Progressed);
        catalog.GoldCalls.Clear();await f.Apply(new LocalQuestCompleteCommand(parent.Id),LocalGameplayStatus.Completed);
        Check.Equal((byte)24,f.Account.Selected!.Level);Check.Equal(3000L,f.Assets.Gold);
        Check.True(catalog.GoldCalls.SequenceEqual(new (ushort,byte)[]{(last.Id,22),(parent.Id,23)}));
        Check.Equal(2268u,Receipt(f,last.Id).GoldAward);Check.Equal(0u,Receipt(f,last.Id).DiscardedGoldAward);
        Check.Equal(732u,Receipt(f,parent.Id).GoldAward);Check.Equal(268u,Receipt(f,parent.Id).DiscardedGoldAward);
        Check.Equal(f.Assets.Receipts["quest:3614"].Revision,f.Assets.Receipts["quest:3286"].Revision);
        string claimed=await f.ReadFactsAsync();catalog.GoldCalls.Clear();
        await f.Apply(new LocalQuestCompleteCommand(parent.Id),LocalGameplayStatus.Completed);
        await f.Reconnect(Guid.NewGuid());await f.Apply(new LocalQuestCompleteCommand(parent.Id),LocalGameplayStatus.Completed);
        Check.Equal(claimed,await f.ReadFactsAsync());Check.Equal(0,catalog.GoldCalls.Count);
    }

    private static async Task SatisfiedChild()
    {
        // Typed synthetic objective: an empty collection is satisfied without inventing a battle fact.
        var child=LocalQuestCatalog.Parse(7011,LocalGameplayRulesTests.MeetNpc) with
            {Kind=LocalQuestKind.Seeking,Grade="sub",Data=[],Parent=7010};
        var parent=LocalQuestCatalog.Parse(7010,LocalGameplayRulesTests.MeetNpc) with
            {Kind=LocalQuestKind.QuestClear,Grade="epic",Subtype=2,Data=[7011],Children=[7011]};
        Check.Equal(0u,child.GoldAward);Check.True(child.Materials.IsEmpty&&child.Rewards.IsEmpty);
        var catalog=new Catalog([parent,child],(q,_)=>q.Id==child.Id?2268u:1000u,_=>0u);
        await using var f=await QuestCinematicTests.Fixture.Create("GOLD-CHILD",catalog:catalog);
        await f.Apply(new LocalQuestAcceptCommand(parent.Id),LocalGameplayStatus.Accepted);
        await f.Apply(new LocalQuestAcceptCommand(child.Id),LocalGameplayStatus.Accepted);
        var ready=f.Account.Selected!;Check.Equal(0u,LocalQuestsRules.Remaining(ready,f.Assets,child,catalog));
        var kept=LocalQuestsRules.AutoCompleteSatisfiedTownChildren(ready,f.Assets,parent,catalog);
        Check.True(ReferenceEquals(ready,kept));Check.True(kept.Gameplay.Quests.Active.ContainsKey(child.Id));
        Check.True(!kept.Gameplay.Quests.Cleared.ContainsKey(child.Id));
        await f.Reject(new LocalQuestCompleteCommand(parent.Id));
        long before=f.Assets.Gold;catalog.GoldCalls.Clear();
        await f.Apply(new LocalQuestCompleteCommand(child.Id),LocalGameplayStatus.Completed);
        Check.Equal(before+2268,f.Assets.Gold);
        await f.Apply(new LocalQuestCompleteCommand(parent.Id),LocalGameplayStatus.Completed);
        Check.Equal(before+3268,f.Assets.Gold);
        Check.True(catalog.GoldCalls.SequenceEqual(new (ushort,byte)[]{(child.Id,22),(parent.Id,22)}));
        var childReceipt=Receipt(f,child.Id);var parentReceipt=Receipt(f,parent.Id);
        Check.Equal(child.Id,childReceipt.QuestId);Check.Equal(child.Hash,childReceipt.ObjectiveHash);
        Check.Equal(parent.Id,parentReceipt.QuestId);Check.Equal(parent.Hash,parentReceipt.ObjectiveHash);
        Check.Equal(2268u,childReceipt.GoldAward);Check.Equal(1000u,parentReceipt.GoldAward);
        Check.Equal(0u,childReceipt.DiscardedGoldAward);Check.Equal(0u,parentReceipt.DiscardedGoldAward);
        Check.True(f.Assets.Receipts["quest:7011"].Revision<f.Assets.Receipts["quest:7010"].Revision);
        string claimed=await f.ReadFactsAsync();catalog.GoldCalls.Clear();
        await f.Apply(new LocalQuestCompleteCommand(child.Id),LocalGameplayStatus.Completed);
        await f.Apply(new LocalQuestCompleteCommand(parent.Id),LocalGameplayStatus.Completed);
        await f.Reconnect(Guid.NewGuid());
        await f.Apply(new LocalQuestCompleteCommand(child.Id),LocalGameplayStatus.Completed);
        await f.Apply(new LocalQuestCompleteCommand(parent.Id),LocalGameplayStatus.Completed);
        Check.Equal(claimed,await f.ReadFactsAsync());Check.Equal(before+3268,f.Assets.Gold);Check.Equal(0,catalog.GoldCalls.Count);
    }
}
