using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class QuestDungeonCompletionTests
{
    private const string LightSword="[usable job]\n`[swordman]` `[demonic swordman]` `[at swordman]`\n[/usable job]\n[minimum level]\n25\n[equipment type]\n`[weapon]` 23\n[durability]\n48\n[attach type]\n`[free]`\n[required job skill]\n`[swordman]` 33 `[demonic swordman]` 33 `[at swordman]` 95\n[/required job skill]\n";
    private static async Task RewardWeaponPermissions()
    {
        LocalItemRequirementToken[] native=[new(3,0,"[required job skill]"),new(6,0,"[swordman]"),new(0,33),
            new(6,0,"[demonic swordman]"),new(0,33),new(6,0,"[at swordman]"),new(0,95),new(3,0,"[/required job skill]")];
        var lightSword=LocalPvfItemTemplates.Parse(101040193,true,LightSword,new('A',64),native);
        Check.Equal(LocalItemKind.Weapon,lightSword.Kind);Check.True(lightSword.WeaponQualification.Verified);
        Check.True(lightSword.WeaponQualification.Jobs.SequenceEqual(new LocalWeaponJobSkill[]{new(0,33),new(9,33),new(11,95)}));
        Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(101040193,true,LightSword,new('A',64)));
        foreach(string text in new[]{LightSword.Replace("33","34"),LightSword.Replace("95","33"),
            LightSword.Replace("[at swordman]` 95","[at swordman]` 95 `[fighter]` 34"),
            LightSword.Replace("25","1"),LightSword+"[required skill]\n33\n",LightSword+"[expiry]\n1\n",
            LightSword[..LightSword.IndexOf("[required job skill]",StringComparison.Ordinal)]})
            Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(101040193,true,text,new('A',64),native));
        Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(101040194,true,LightSword,new('A',64)));
        Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(101040193,false,LightSword,new('A',64)));
        foreach(var rule in new (uint Item,string Jobs,int Skill,int Type,int Durability)[]{
            (402030091,"`[fighter]` `[at fighter]`",34,19,48),
            (106040494,"`[mage]` `[at mage]` `[creator mage]`",91,19,45),
            (409040106,"`[thief]`",83,17,45)})
        {
            string text=$"[usable job]\n{rule.Jobs}\n[/usable job]\n[minimum level]\n5\n[equipment type]\n`[weapon]` {rule.Type}\n[durability]\n{rule.Durability}\n[attach type]\n`[free]`\n[required skill]\n{rule.Skill}\n";
            var template=LocalPvfItemTemplates.Parse(rule.Item,true,text,new('B',64));
            Check.Equal(LocalItemKind.Weapon,template.Kind);Check.Equal((byte)5,template.MinimumLevel);
            Check.Equal((ushort)rule.Durability,template.MaximumDurability);
            foreach(string invalid in new[]{text.Replace($"\n{rule.Skill}\n","\n1\n"),text.Replace("\n5\n","\n1\n"),
                text.Replace(rule.Jobs,"`[all]`"),text.Replace("`[free]`","`[trade]`"),
                text.Replace($"`[weapon]` {rule.Type}","`[weapon]` 0"),text.Replace($"[durability]\n{rule.Durability}","[durability]\n1"),
                text+"[required skill]\n1\n",text+"[usable period]\n1\n",text[..text.IndexOf("[required skill]",StringComparison.Ordinal)]})
                Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(rule.Item,true,invalid,new('B',64)));
            Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(rule.Item,false,text,new('B',64)));
            Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(rule.Item+1,true,text,new('B',64)));
        }
        await using var f=await Fixture.Create("rewardrules");var c=f.Account.Selected!;
        foreach(var rule in new (uint Item,byte Job,ushort Skill)[]{(101040193,0,33),(101040193,9,33),(101040193,11,95),
            (102030225,1,34),(102030225,7,34),(106040148,3,91),(106040148,8,91),(106040148,10,91),(109040035,6,83),
            (402030091,1,34),(402030091,7,34),(106040494,3,91),(106040494,8,91),(106040494,10,91),(409040106,6,83)})
        {
            var wearer=c with {Job=rule.Job,Gameplay=c.Gameplay with {Skills=[]}};
            Check.True(!LocalQuestRewardWeapons.CanEquip(rule.Item,wearer));
            Check.True(!LocalQuestRewardWeapons.CanEquip(rule.Item,wearer with {Gameplay=wearer.Gameplay with {Skills=[new(rule.Skill,0,255)]}}));
            Check.True(LocalQuestRewardWeapons.CanEquip(rule.Item,wearer with {Gameplay=wearer.Gameplay with {Skills=[new(rule.Skill,1,255)]}}));
            Check.True(!LocalQuestRewardWeapons.CanEquip(rule.Item,wearer with {Job=15,Gameplay=wearer.Gameplay with {Skills=[new(rule.Skill,1,255)]}}));
        }
    }
    private static async Task StarterReward()
    {
        using var provider=new PvfResourceProvider(Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),
            Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json"));
        var catalog=new LocalQuestCatalog(provider);catalog.Prepare([3145]);var q=catalog.Get(3145)!;
        Check.True(q.UnsupportedReason is null&&q.Kind==LocalQuestKind.ClearMap&&q.Data.SequenceEqual(new[]{76126}));
        var items=new LocalPvfItemTemplates(provider);items.Prepare(catalog.RewardTemplateIds);
        foreach(uint id in catalog.RewardTemplateIds)Check.True(items.Get(id) is not null,"Starter reward template missing: "+id);
        await using var f=await Fixture.Create("starterreward",job:7);
        // Actual resource rewards and objective, synthetic progression: this regression isolates acquisition.
        f.Catalog=new LocalGameplayRulesTests.QuestCatalog(q){Award=0};f.Items=items.Get;
        var c=f.Account.Selected! with {Level=3,Gameplay=f.Account.Selected!.Gameplay with
            {Skills=[],Progression=f.Account.Selected!.Gameplay.Progression with {GrowType=2},Quests=LocalQuestState.Empty}};
        c=LocalQuestsRules.Accept(c,f.Assets,q,f.Catalog);
        var expected=LocalQuestsRules.Rewards(c,q);Check.True(expected.Any(r=>r.Template==402030091));
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,c,f.Assets,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        Rejected(await f.Execute(new LocalQuestCompleteCommand(3145)));await f.Kill();
        var before=f.Assets;long revision=f.Account.Selected!.Revision;
        var pending=await f.Execute(new LocalQuestCompleteCommand(3145));Check.True(pending.Prepared is not null);pending.Prepared!.Dispose();
        await Sql(f.Database,"CREATE TRIGGER starter_reward_failure BEFORE INSERT ON local_weapon_assets FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='reward rollback'");
        try{Rejected(await f.Execute(new LocalQuestCompleteCommand(3145)),LocalGameplayStatus.PersistenceFailure);}
        finally{await Sql(f.Database,"DROP TRIGGER starter_reward_failure");}
        await f.Reload();Check.Equal(revision,f.Account.Selected!.Revision);Check.True(LocalItemRules.SameAssets(before,f.Assets));
        Check.True(!f.Account.Selected.Gameplay.Quests.Cleared.ContainsKey(3145));
        f.Adopt(Commit(await f.Execute(new LocalQuestCompleteCommand(3145))));
        Check.Equal((byte)1,f.Account.Selected!.Gameplay.Quests.Cleared[3145]);
        Check.True(!f.Account.Selected.Gameplay.Quests.Active.ContainsKey(3145));
        Check.Equal(expected.Length,f.Assets.Receipts["quest:3145"].Grants.Length);
        foreach(var reward in expected)Check.True(f.Assets.Receipts["quest:3145"].Grants.Any(g=>g.TemplateId==reward.Template&&g.Granted==reward.Count));
        var glove=f.Assets.Weapons.Single();Check.Equal(402030091U,glove.Weapon.TemplateId);
        var awarded=f.Assets;await f.Reconnect();f.Adopt(Commit(await f.Execute(new LocalQuestCompleteCommand(3145))));
        Check.True(LocalItemRules.SameAssets(awarded,f.Assets));Check.Equal(glove.Weapon.InstanceId,f.Assets.Weapons.Single().Weapon.InstanceId);
        var move=new LocalAssetMove(1,0,glove.Slot,glove.Weapon.TemplateId,1,3,12,0,0,uint.MaxValue,0,0);
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(f.Account,f.Assets,move));
        var eligible=f.Account.Selected! with {Level=5};
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(f.Account with {Selected=eligible},f.Assets,move));
        eligible=eligible with {Gameplay=eligible.Gameplay with {Skills=[new(34,1,255)]}};
        var equipped=LocalAssetsRules.Plan(f.Account with {Selected=eligible},f.Assets,move);
        Check.Equal(glove.Weapon.InstanceId,equipped.Next.Equipped!.InstanceId);
    }
    private static async Task CaptiveReward()
    {
        using var provider=new PvfResourceProvider(Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),
            Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json"));
        var catalog=new LocalQuestCatalog(provider);catalog.Prepare([3198]);var q=catalog.Get(3198)!;
        Check.True(q.UnsupportedReason is null&&q.Kind==LocalQuestKind.ClearMap&&q.Data.SequenceEqual(new[]{53364}));
        var items=new LocalPvfItemTemplates(provider);items.Prepare(catalog.RewardTemplateIds);
        foreach(uint id in catalog.RewardTemplateIds)Check.True(items.Get(id) is not null);
        await using var f=await Fixture.Create("captivereward");f.Catalog=new LocalGameplayRulesTests.QuestCatalog(q,Objective with {Id=3197});
        var c=f.Account.Selected! with {Level=33,Gameplay=f.Account.Selected!.Gameplay with
            {Skills=[],Progression=f.Account.Selected!.Gameplay.Progression with {GrowType=1},
                Quests=LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(3197,1)}}};
        c=LocalQuestsRules.Accept(c,f.Assets,q,f.Catalog);
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,c,f.Assets,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var room=new LocalDungeonRoom(0,0,53364,[new(1,1,3)]);
        f.Run=f.Run with {Room=room,Definition=new(21,24,1,0,0,room){Rooms=[room],ResourceHash=new('A',64),QuestConnections=[3198]}};
        var executor=new LocalQuestsExecutor(f.Store,f.Catalog,new LocalGameplayRulesTests.ProgressionCatalog(),items.Get,new FoundationExecutor());
        ValueTask<CommandEffect> Claim()=>executor.ExecuteAsync(new LocalQuestCompleteCommand(3198),f.Context(),default);
        Rejected(await Claim());await f.Kill();
        Check.Equal(0U,LocalQuestsRules.Remaining(f.Account.Selected!,f.Assets,q,f.Catalog));
        var before=f.Assets;long revision=f.Account.Selected!.Revision;
        var pending=await Claim();Check.True(pending.Prepared is not null);pending.Prepared!.Dispose();
        await Sql(f.Database,"CREATE TRIGGER captive_reward_failure BEFORE INSERT ON local_weapon_assets FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='reward rollback'");
        try{Rejected(await Claim(),LocalGameplayStatus.PersistenceFailure);}
        finally{await Sql(f.Database,"DROP TRIGGER captive_reward_failure");}
        await f.Reload();Check.Equal(revision,f.Account.Selected!.Revision);Check.True(LocalItemRules.SameAssets(before,f.Assets));
        f.Adopt(Commit(await Claim()));
        var sword=f.Assets.Weapons.Single();Check.Equal(101040193U,sword.Weapon.TemplateId);
        Check.Equal((byte)1,f.Account.Selected!.Gameplay.Quests.Cleared[3198]);
        Check.True(!f.Account.Selected.Gameplay.Quests.Active.ContainsKey(3198));
        Check.True(f.Assets.Receipts.ContainsKey("quest:3198"));
        await f.Reconnect();f.Adopt(Commit(await Claim()));
        Check.Equal(1,f.Assets.Weapons.Length);Check.Equal(sword.Weapon.InstanceId,f.Assets.Weapons.Single().Weapon.InstanceId);
        var move=new LocalAssetMove(1,0,sword.Slot,sword.Weapon.TemplateId,1,3,12,0,0,uint.MaxValue,0,0);
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(f.Account,f.Assets,move));
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(f.Account,f.Assets,move with
            {SourceList=3,SourceSlot=12,SourceTemplate=0,DestinationList=0,DestinationSlot=sword.Slot,DestinationTemplate=sword.Weapon.TemplateId,Count=0}));
        // Moving into storage is permitted without the wear skill, retaining the UID.
        var storage=LocalAssetsRules.Plan(f.Account,f.Assets,move with {DestinationList=2,DestinationSlot=0});
        Check.Equal(sword.Weapon.InstanceId,storage.Next.Weapons.Single().Weapon.InstanceId);
        c=f.Account.Selected! with {Gameplay=f.Account.Selected!.Gameplay with {Skills=[new(33,1,255)]}};
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,c,f.Assets,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var equipped=LocalAssetsRules.Plan(f.Account,f.Assets,move);
        using(var write=await f.Store.PrepareAssetsAsync(f.Account,f.Assets,equipped.Next,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        await f.Reload();Check.Equal(sword.Weapon.InstanceId,f.Assets.Equipped!.InstanceId);
    }
}
