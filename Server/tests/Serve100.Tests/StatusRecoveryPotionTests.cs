using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class StatusRecoveryPotionTests
{
    private static string Text(string cure="`any` 999 `myself`",string extra="")=>
        PotionTests.Text("[active status recovery]\n"+cure+"\n"+extra,"[cooltime group]\n2\n")
            .Replace("`[waste]` 4","`[waste]` 0",StringComparison.Ordinal);
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Self any-status potion complete effect grammar refuses partial effects and lifetime loss",Resources);
        yield return("Self single-status potion nine native enums reject unknown targets repeated effects and unsupported subtypes",SpecificResources);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Self any-status potion MySQL debit cooldown replay rollback and reconnect without invented status state",Storage);
        yield return("Self single-status potion MySQL source rejection atomic debit rollback shared cooldown replay and reconnect",SpecificStorage);
    }

    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Self status potion matching PVF eleven any and thirty-eight single definitions refuses incomplete variants",ActualResources);
    }
    private static Task Resources()
    {
        var template=PotionTests.Template(2660671);
        var pure=LocalPvfPotionCatalog.Parse(template,Text());
        Check.Equal(999u,pure.NativeAnyStatusRecoveryLevel!.Value);Check.True(pure.Hp is null&&pure.Mp is null);
        Check.Equal(2u,pure.CooldownGroup!.Value);Check.Equal(10000u,pure.CooldownMilliseconds);
        var mixed=LocalPvfPotionCatalog.Parse(template,Text(extra:"[hp recovery]\n`%` 30 500 `myself`\n[mp recovery]\n`%` 30 500 `myself`\n"));
        Check.Equal(999u,mixed.NativeAnyStatusRecoveryLevel!.Value);Check.Equal(30m,mixed.Hp!.Amount);
        Check.Equal(30m,mixed.Mp!.Amount);Check.Equal(500u,mixed.Hp.DurationMilliseconds);
        foreach(string cure in new[]{"`any` -1 `myself`","`all` 999 `myself`","`any` 999 `party`","`haste` 999 `myself`",
            "`any` 2147483648 `myself`","`any` 999 `myself` 1",""})
            Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(template,Text(cure)));
        foreach(string extra in new[]{"[stat change]\n`+` 1000 `all activestatus resistance`\n[/stat change]\n",
            "[except status recovery]\n`poison`\n","[active status recovery]\n`any` 65 `myself`\n",
            "[action usable dungeon]\n1\n[/action usable dungeon]\n","[need material]\n3033 1\n[/need material]\n"})
            Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(template,Text(extra:extra)));
        foreach(int subtype in new[]{1,3,4,5,6})
            Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(template,
                Text().Replace("`[waste]` 0","`[waste]` "+subtype,StringComparison.Ordinal)));
        Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(PotionTests.Template(8),Text()));
        string daily=Text(extra:"[daily delete item]\n1\n");
        Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(2660671,false,daily,PotionTests.Hash));
        var complete=LocalPvfGiftItemTemplates.Parse(2660671,false,daily,PotionTests.Hash);
        Check.True(complete.PvfGiftItem&&complete.DailyDeletion);
        Check.Equal(complete,LocalPvfPotionCatalog.Parse(complete,daily).AcquisitionTemplate!);
        return Task.CompletedTask;
    }
    private static readonly (string Name,LocalPotionNativeAbnormalStatus Kind,byte Native)[] SpecificTypes=
    [
        ("freeze",LocalPotionNativeAbnormalStatus.Freeze,1),("poison",LocalPotionNativeAbnormalStatus.Poison,2),
        ("stun",LocalPotionNativeAbnormalStatus.Stun,3),("blind",LocalPotionNativeAbnormalStatus.Blind,5),
        ("stone",LocalPotionNativeAbnormalStatus.Stone,7),("sleep",LocalPotionNativeAbnormalStatus.Sleep,8),
        ("burn",LocalPotionNativeAbnormalStatus.Burn,9),("bleeding",LocalPotionNativeAbnormalStatus.Bleeding,11),
        ("confuse",LocalPotionNativeAbnormalStatus.Confuse,15)
    ];
    private static Task SpecificResources()
    {
        var template=PotionTests.Template(7101);
        foreach(var type in SpecificTypes)
        {
            Check.Equal(type.Native,(byte)type.Kind);
            var parsed=LocalPvfPotionCatalog.Parse(template,Text($"`{type.Name}` 115 `myself`"));
            Check.Equal(new LocalPotionSpecificStatusRecovery(type.Kind,115),parsed.NativeSelfStatusRecovery!);
            Check.True(parsed.NativeAnyStatusRecoveryLevel is null&&parsed.Hp is null&&parsed.Mp is null);
            Check.Equal(2u,parsed.CooldownGroup!.Value);Check.Equal(template,parsed.AcquisitionTemplate!);
        }
        Check.Equal(0u,LocalPvfPotionCatalog.Parse(template,Text("`poison` 0 `myself`")).NativeSelfStatusRecovery!.MaximumLevel);
        Check.Equal((uint)int.MaxValue,LocalPvfPotionCatalog.Parse(template,Text("`poison` 2147483647 `myself`")).NativeSelfStatusRecovery!.MaximumLevel);
        var mixed=LocalPvfPotionCatalog.Parse(template,Text("`poison` 115 `myself`",extra:"[hp recovery]\n`%` 30 500 `myself`\n"));
        Check.Equal(LocalPotionNativeAbnormalStatus.Poison,mixed.NativeSelfStatusRecovery!.Status);Check.Equal(30m,mixed.Hp!.Amount);
        var catalog=new LocalPvfPotionCatalog();Check.True(catalog.Prepare(template,Text("`poison` 115 `myself`")));
        foreach(string type in new[]{"all","slow","curse","lightning","weapon break","haste","bless","element","hold","armor break","unknown"})
            Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(template,Text($"`{type}` 115 `myself`")));
        foreach(string cure in new[]{"`poison` -1 `myself`","`poison` 2147483648 `myself`","`poison` 115 `party`",
            "`poison` 115 `enemy`","`poison` 115 `myself` 1","`poison` 115.5 `myself`","`poison` `myself`"})
            Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(template,Text(cure)));
        foreach(string extra in new[]{"[active status recovery]\n`freeze` 115 `myself`\n","[active status recovery]\n`any` 999 `myself`\n",
            "[stat change]\n`+` 1000 `all activestatus resistance`\n[/stat change]\n","[except status recovery]\n`poison`\n",
            "[action usable dungeon]\n5347\n[/action usable dungeon]\n","[my status]\n`freeze`\n"})
            Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(template,Text("`poison` 115 `myself`",extra)));
        foreach(int subtype in new[]{1,3,4,5,6})
            Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(template,
                Text("`poison` 115 `myself`").Replace("`[waste]` 0","`[waste]` "+subtype,StringComparison.Ordinal)));
        Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(PotionTests.Template(8),Text("`poison` 115 `myself`")));
        Check.True(!catalog.Prepare(PotionTests.Template(7102),Text("`poison` 115 `party`")));Check.True(catalog.GetPotion(7102) is null);
        return Task.CompletedTask;
    }
    private static Task Storage()=>Storage(false);
    private static Task SpecificStorage()=>Storage(true);
    private static async Task Storage(bool specific)
    {
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();
        var template=PotionTests.Template(specific?7101u:2660671u);var before=f.Account.Selected!;
        var granted=LocalAssetsRules.PlanGrant(f.Account,f.Assets,[new LocalAssetGrant(template,2,new(0,0))]);
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,before,granted,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var source=LocalItemRules.All(f.Assets).Single(i=>i.Template.TemplateId==template.TemplateId);
        var request=new LocalPotionUseCommand(710,source.Slot,0,0x01020304,template.TemplateId);
        var catalog=new LocalPvfPotionCatalog();Check.True(catalog.Prepare(template,Text(specific?"`poison` 115 `myself`":"`any` 999 `myself`")));
        long now=1_000_000;var executor=new LocalPotionExecutor(f.AssetsStore,catalog,new FoundationExecutor(),()=>now);
        string facts=await f.ReadFactsAsync();var old=f.Assets;
        if(specific)
        {
            var definition=catalog.GetPotion(template.TemplateId)!;
            foreach(var invalid in new[]{definition with {NativeSelfStatusRecovery=new((LocalPotionNativeAbnormalStatus)0,115)},
                definition with {NativeSelfStatusRecovery=new((LocalPotionNativeAbnormalStatus)18,115)},
                definition with {NativeSelfStatusRecovery=new(LocalPotionNativeAbnormalStatus.Poison,2147483648)},
                definition with {NativeAnyStatusRecoveryLevel=999}})
                Check.Throws<InvalidDataException>(()=>LocalPotionRules.Plan(f.Account,f.Assets,request,invalid,now));
            foreach(var invalid in new[]{request with {Slot=ushort.MaxValue},request with {NativeReference=0},request with {TemplateId=7102}})
            {
                var result=await executor.ExecuteAsync(invalid,f.Context(),default);Check.True(result.Prepared is null);
                Check.Equal(LocalPotionStatus.Rejected,((LocalPotionOutcome)result.Outcome!).Result);
                Check.Equal(facts,await f.ReadFactsAsync());Check.True(LocalItemRules.SameAssets(old,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
            }
        }
        await f.ExecuteMySqlAsync("CREATE TRIGGER reject_status_cure BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='cure rollback'");
        try
        {
            var rejected=await executor.ExecuteAsync(request,f.Context(),default);
            using var prepared=rejected.Prepared;
            var result=(LocalPotionOutcome)(prepared is null?rejected:prepared.Commit()??prepared.Success).Outcome!;
            Check.Equal(LocalPotionStatus.PersistenceFailure,result.Result);Check.Equal(facts,await f.ReadFactsAsync());
            Check.True(LocalItemRules.SameAssets(old,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
        }
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER reject_status_cure");}
        var effect=await executor.ExecuteAsync(request,f.Context(),default);Check.True(effect.Prepared is not null);
        LocalPotionOutcome used;using(var prepared=effect.Prepared!)used=(LocalPotionOutcome)(prepared.Commit()??prepared.Success).Outcome!;
        Check.Equal(LocalPotionStatus.Used,used.Result);f.Account=used.Account;f.Assets=used.Assets!;
        Check.Equal(before.Gameplay.Progression,f.Account.Selected!.Gameplay.Progression);Check.Equal(before.Stats,f.Account.Selected.Stats);
        Check.Equal(before.Gameplay.Quests,f.Account.Selected.Gameplay.Quests);
        Check.Equal(1_010_000L,f.Account.Selected.Gameplay.PotionCooldowns["group:2"]);
        var left=LocalItemRules.All(f.Assets).Single(i=>i.Template.TemplateId==template.TemplateId);
        Check.Equal(source.InstanceId,left.InstanceId);Check.Equal(1u,left.Count);Check.True(f.Assets.Receipts.IsEmpty);
        var context=f.Context();context=context with {Snapshot=context.Snapshot with
            {Modules=context.Snapshot.Modules!.SetItem(typeof(LocalPotionReplay),used.Replay!)}};
        var replay=await executor.ExecuteAsync(request,context,default);
        Check.True(replay.Prepared is null);Check.Equal(LocalPotionStatus.Replay,((LocalPotionOutcome)replay.Outcome!).Result);
        await f.Reconnect(Guid.NewGuid());
        Check.Equal(before.Gameplay.Progression,f.Account.Selected!.Gameplay.Progression);
        Check.Equal(1u,LocalItemRules.All(f.Assets).Single(i=>i.Template.TemplateId==template.TemplateId).Count);
        var blocked=await executor.ExecuteAsync(request with {Sequence=711},f.Context(),default);
        Check.Equal(LocalPotionStatus.Rejected,((LocalPotionOutcome)blocked.Outcome!).Result);
        now=1_010_000;
        var last=await executor.ExecuteAsync(request with {Sequence=712},f.Context(),default);
        using(var prepared=last.Prepared!)used=(LocalPotionOutcome)(prepared.Commit()??prepared.Success).Outcome!;
        Check.Equal(LocalPotionStatus.Used,used.Result);Check.True(!LocalItemRules.All(used.Assets!).Any(i=>i.InstanceId==source.InstanceId));
    }
    private static readonly (uint Id,LocalPotionNativeAbnormalStatus Kind,uint Level,byte Minimum)[] ActualSpecific=
    [
        (1150,LocalPotionNativeAbnormalStatus.Poison,20,1),(1151,LocalPotionNativeAbnormalStatus.Poison,50,15),(1152,LocalPotionNativeAbnormalStatus.Poison,75,35),
        (1153,LocalPotionNativeAbnormalStatus.Freeze,20,1),(1154,LocalPotionNativeAbnormalStatus.Freeze,50,15),(1155,LocalPotionNativeAbnormalStatus.Freeze,75,35),
        (1156,LocalPotionNativeAbnormalStatus.Stun,20,1),(1157,LocalPotionNativeAbnormalStatus.Stun,50,15),(1158,LocalPotionNativeAbnormalStatus.Stun,75,35),
        (1159,LocalPotionNativeAbnormalStatus.Stone,20,1),(1160,LocalPotionNativeAbnormalStatus.Stone,50,15),(1161,LocalPotionNativeAbnormalStatus.Stone,75,35),
        (1162,LocalPotionNativeAbnormalStatus.Blind,20,1),(1163,LocalPotionNativeAbnormalStatus.Blind,50,15),(1164,LocalPotionNativeAbnormalStatus.Blind,75,35),
        (1165,LocalPotionNativeAbnormalStatus.Confuse,20,1),(1166,LocalPotionNativeAbnormalStatus.Confuse,50,15),(1167,LocalPotionNativeAbnormalStatus.Confuse,75,35),
        (1168,LocalPotionNativeAbnormalStatus.Bleeding,20,1),(1169,LocalPotionNativeAbnormalStatus.Bleeding,50,15),(1170,LocalPotionNativeAbnormalStatus.Bleeding,75,35),
        (1180,LocalPotionNativeAbnormalStatus.Burn,20,1),(1181,LocalPotionNativeAbnormalStatus.Burn,50,15),(1182,LocalPotionNativeAbnormalStatus.Burn,75,35),
        (1192,LocalPotionNativeAbnormalStatus.Sleep,20,1),(1193,LocalPotionNativeAbnormalStatus.Sleep,50,15),(1194,LocalPotionNativeAbnormalStatus.Sleep,75,35),
        (2749523,LocalPotionNativeAbnormalStatus.Bleeding,70,1),(2749524,LocalPotionNativeAbnormalStatus.Stone,70,1),
        (10093924,LocalPotionNativeAbnormalStatus.Poison,115,70),(10093925,LocalPotionNativeAbnormalStatus.Freeze,115,70),
        (10093926,LocalPotionNativeAbnormalStatus.Stun,115,70),(10093927,LocalPotionNativeAbnormalStatus.Stone,115,70),
        (10093928,LocalPotionNativeAbnormalStatus.Blind,115,70),(10093929,LocalPotionNativeAbnormalStatus.Confuse,115,70),
        (10093930,LocalPotionNativeAbnormalStatus.Bleeding,115,70),(10093934,LocalPotionNativeAbnormalStatus.Burn,115,70),
        (10093935,LocalPotionNativeAbnormalStatus.Sleep,115,70)
    ];
    private static Task ActualResources()
    {
        using var effective=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath);
        var index=provider.ReadIndex("stackable",1024*1024);var items=new LocalPvfItemTemplates(provider);
        uint[] ids=[2660671,7431,7690,2682609,2682610,2682611,10007420,10007455,10008496,10149134,10304297];
        foreach(uint id in ids)
        {
            string path=index.Entries[id],text=provider.ReadText(path,1024*1024),hash=provider.Probe(path).Sha256;
            LocalItemTemplate template;
            try{template=LocalPvfItemTemplates.Parse(id,false,text,hash);}
            catch(InvalidDataException){template=LocalPvfGiftItemTemplates.Parse(id,false,text,hash);}
            if(template.PvfGiftItem)items.RegisterGiftTemplates([template]);else items.Prepare([id]);
            var definition=items.GetPotion(id);Check.True(definition is not null,$"Actual status recovery not registered: {id}");
            Check.Equal(hash,definition!.ResourceHash);Check.Equal(id,definition.TemplateId);
            Check.True(definition.NativeAnyStatusRecoveryLevel is not null);Check.Equal(template,definition.AcquisitionTemplate!);
            if(id==2660671){Check.Equal(30m,definition.Hp!.Amount);Check.Equal(30m,definition.Mp!.Amount);Check.Equal(999u,definition.NativeAnyStatusRecoveryLevel!.Value);}
        }
        // Reuse the same provider/index/catalog as the eleven any resources.
        // Preparation must register all38 real acquisition/use pairs, not only
        // accept synthetic text after changing the status token to any.
        Check.Equal(38,ActualSpecific.Length);Check.Equal(38,ActualSpecific.Select(x=>x.Id).Distinct().Count());
        items.Prepare(ActualSpecific.Select(x=>x.Id));
        foreach(var expected in ActualSpecific)
        {
            string path=index.Entries[expected.Id],hash=provider.Probe(path).Sha256;
            var template=items.Get(expected.Id);Check.True(template is not null,$"Actual single-status source not prepared: {expected.Id}");
            var definition=items.GetPotion(expected.Id);Check.True(definition is not null,$"Actual single-status use not prepared: {expected.Id}");
            Check.Equal(hash,template!.ResourceHash);Check.Equal(hash,definition!.ResourceHash);Check.Equal(expected.Id,definition.TemplateId);
            Check.Equal(template,definition.AcquisitionTemplate!);Check.Equal(expected.Minimum,definition.MinimumLevel);
            Check.Equal((byte)255,definition.MaximumLevel);Check.Equal(ushort.MaxValue,definition.UsableJobs);
            Check.Equal(new LocalPotionSpecificStatusRecovery(expected.Kind,expected.Level),definition.NativeSelfStatusRecovery!);
            Check.True(definition.NativeAnyStatusRecoveryLevel is null&&definition.Hp is null&&definition.Mp is null);
            Check.Equal(10000u,definition.CooldownMilliseconds);Check.Equal(10u,definition.CooldownGroup!.Value);
            Check.True(!template.PvfGiftItem&&template.ResourceExpiration is null&&template.RelativeLifetimeSeconds==0
                &&!template.DailyDeletion&&template.WeeklyDeletionDay is null);
        }
        foreach(uint id in new uint[]{1005,1008,1009,1010,1050,1051,1052,1053,1054,1089,1094,1137,1239,1240,1241,
            7963,2749641,10095688,10095689,10095690,490700370,490016721,490018316,490020759})
        {
            string path=index.Entries[id],text=provider.ReadText(path,1024*1024),hash=provider.Probe(path).Sha256;
            // Unqualified acquisition or additional effect both remain fail-closed.
            try{var template=LocalPvfGiftItemTemplates.Parse(id,false,text,hash);Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(template,text));}
            catch(InvalidDataException){ }
        }
        return Task.CompletedTask;
    }
}
