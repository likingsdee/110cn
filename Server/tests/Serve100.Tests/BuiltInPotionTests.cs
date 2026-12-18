using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class BuiltInPotionTests
{
    private static string Text()=>PotionTests.Text("","[cooltime group]\n2\n")
        .Replace("`[waste]` 4","`[waste]` 0",StringComparison.Ordinal);

    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Built-in Remy8 exact native recovery family excludes other IDs and extra effects",Resources);
    }

    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Built-in Remy8 independent float vector MySQL debit replay and reconnect",NativeFloatAndStorage);
    }

    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Built-in Remy8 matching actual PVF acquisition and native recovery registration",ActualResources);
    }

    private static Task Resources()
    {
        var template=PotionTests.Template(8);var definition=LocalPvfPotionCatalog.Parse(template,Text());
        Check.Equal(8u,definition.TemplateId);Check.Equal(template.ResourceHash,definition.ResourceHash);
        Check.Equal(template.MinimumLevel,definition.MinimumLevel);Check.Equal(template.UsableJobs,definition.UsableJobs);
        Check.Equal(10000u,definition.CooldownMilliseconds);Check.Equal(2u,definition.CooldownGroup!.Value);
        foreach(var effect in new[]{definition.Hp!,definition.Mp!})
        {
            Check.True(effect.Percent&&effect.NativeFloatPercent);Check.Equal(30m,effect.Amount);
            Check.Equal(1000u,effect.DurationMilliseconds);
        }
        Check.True(definition.Hp!.NativeWideMaximum&&!definition.Mp!.NativeWideMaximum);
        var catalog=new LocalPvfPotionCatalog();Check.True(catalog.Prepare(template,Text()));
        Check.Equal(definition,catalog.GetPotion(8)!);
        Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(PotionTests.Template(9),Text()));
        Check.True(!catalog.Prepare(PotionTests.Template(9),Text()));Check.True(catalog.GetPotion(9) is null);
        var nativeMp=LocalPvfPotionCatalog.Parse(PotionTests.Template(1085),Text());
        Check.True(nativeMp.Hp is null&&nativeMp.Mp is {NativeMultiplyThenScale:true});
        Check.True(catalog.Prepare(PotionTests.Template(1085),Text()));
        Check.Equal(nativeMp,catalog.GetPotion(1085)!);
        foreach(string unsupported in new[]{
            Text().Replace("`[waste]` 0","`[waste]` 1",StringComparison.Ordinal),
            Text().Replace("`[waste]` 0","`[waste]` 4",StringComparison.Ordinal),
            Text()+"[hp recovery]\n`%` 30 1000 `myself`\n",
            Text()+"[mp recovery]\n`%` 30 1000 `myself`\n",
            Text()+"[active status recovery]\n`any` 999 `myself`\n",
            Text()+"[stat change]\n`+` 100 `attack speed` 10000\n[/stat change]\n",
            Text()+"[action type]\n`[level up]`\n[/action type]\n"})
            Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(template,unsupported));
        var ordinary=LocalPvfPotionCatalog.Parse(PotionTests.Template(9),
            PotionTests.Text("[hp recovery]\n`%` 30 1000 `myself`\n"));
        Check.True(!ordinary.Hp!.NativeFloatPercent);
        return Task.CompletedTask;
    }

    private static async Task NativeFloatAndStorage()
    {
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();var character=f.Account.Selected!;
        await f.Save(character with {Stats=character.Stats with
            {Values=character.Stats.Values.SetItem("hp_max",16777219).SetItem("mp_max",16777219)},
            Gameplay=character.Gameplay with {Progression=character.Gameplay.Progression with {Hp=1,Mp=2}}});
        var template=PotionTests.Template(8);var ordinaryTemplate=PotionTests.Template(9);
        var next=LocalAssetsRules.PlanGrant(f.Account,f.Assets,
            [new LocalAssetGrant(template,2,new(0,0)),new LocalAssetGrant(ordinaryTemplate,2,new(0,0))]);
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var source=LocalItemRules.All(f.Assets).Single(i=>i.Template.TemplateId==8);
        var ordinarySource=LocalItemRules.All(f.Assets).Single(i=>i.Template.TemplateId==9);
        var request=new LocalPotionUseCommand(601,source.Slot,0,0x01020304,8);
        var catalog=new LocalPvfPotionCatalog();Check.True(catalog.Prepare(template,Text()));
        long now=1_000_000;var executor=new LocalPotionExecutor(f.AssetsStore,catalog,new FoundationExecutor(),()=>now);
        var before=f.Account.Selected!;var originalAssets=f.Assets;

        // Independent native vector from RVA035B5068..509D and raw float bytes
        // 9A99993E: int->float(16777219)=16777220, product=5033166, trunc=5033166.
        // Ordinary PVF decimal 30/100 yields 5033165 and must keep its existing rule.
        var ordinary=LocalPvfPotionCatalog.Parse(ordinaryTemplate,
            PotionTests.Text("[hp recovery]\n`%` 30 1000 `myself`\n[mp recovery]\n`%` 30 1000 `myself`\n"));
        var ordinaryPlan=LocalPotionRules.Plan(f.Account,originalAssets,
            request with {Slot=ordinarySource.Slot,TemplateId=9},ordinary,now);
        Check.Equal(5033166u,ordinaryPlan.Character.Gameplay.Progression.Hp);
        Check.Equal(5033167u,ordinaryPlan.Character.Gameplay.Progression.Mp);
        var wideHp=f.Account with {Selected=before with {Stats=before.Stats with
            {Values=before.Stats.Values.SetItem("hp_max",2_147_483_648L)}}};
        var widePlan=LocalPotionRules.Plan(wideHp,originalAssets,request,catalog.GetPotion(8)!,now);
        Check.Equal(644245121u,widePlan.Character.Gameplay.Progression.Hp);
        var invalidMp=f.Account with {Selected=before with {Stats=before.Stats with
            {Values=before.Stats.Values.SetItem("mp_max",2_147_483_648L)}}};
        Check.Throws<InvalidDataException>(()=>LocalPotionRules.Plan(invalidMp,originalAssets,request,catalog.GetPotion(8)!,now));

        var effect=await executor.ExecuteAsync(request,f.Context(),default);
        Check.True(effect.Prepared is not null);LocalPotionOutcome used;
        using(var prepared=effect.Prepared!)
            used=(LocalPotionOutcome)(prepared.Commit()??prepared.Success).Outcome!;
        Check.Equal(LocalPotionStatus.Used,used.Result);f.Account=used.Account;f.Assets=used.Assets!;
        Check.Equal(5033167u,f.Account.Selected!.Gameplay.Progression.Hp);
        Check.Equal(5033168u,f.Account.Selected.Gameplay.Progression.Mp);
        Check.Equal(before.Gameplay.Quests,f.Account.Selected.Gameplay.Quests);Check.Equal(before.Stats,f.Account.Selected.Stats);
        var remaining=LocalItemRules.All(f.Assets).Single(i=>i.Template.TemplateId==8);
        Check.Equal(source.InstanceId,remaining.InstanceId);Check.Equal(source.Slot,remaining.Slot);Check.Equal(1u,remaining.Count);
        Check.Equal(2u,LocalItemRules.All(f.Assets).Single(i=>i.Template.TemplateId==9).Count);
        Check.Equal(1_010_000L,f.Account.Selected.Gameplay.PotionCooldowns["group:2"]);Check.True(f.Assets.Receipts.IsEmpty);

        var replayContext=f.Context();replayContext=replayContext with {Snapshot=replayContext.Snapshot with
            {Modules=replayContext.Snapshot.Modules!.SetItem(typeof(LocalPotionReplay),used.Replay!)}};
        string facts=await f.ReadFactsAsync();var replay=await executor.ExecuteAsync(request,replayContext,default);
        Check.True(replay.Prepared is null);Check.Equal(LocalPotionStatus.Replay,((LocalPotionOutcome)replay.Outcome!).Result);
        Check.Equal(facts,await f.ReadFactsAsync());
        await f.Reconnect(Guid.NewGuid());
        Check.Equal(5033167u,f.Account.Selected!.Gameplay.Progression.Hp);
        Check.Equal(5033168u,f.Account.Selected.Gameplay.Progression.Mp);
        Check.Equal(1u,LocalItemRules.All(f.Assets).Single(i=>i.Template.TemplateId==8).Count);
        var rejected=await executor.ExecuteAsync(request with {Sequence=602},f.Context(),default);
        Check.True(rejected.Prepared is null);Check.Equal(LocalPotionStatus.Rejected,((LocalPotionOutcome)rejected.Outcome!).Result);
        var saved=await f.AssetsStore.ReadAssetsAsync(f.Account,default);Check.True(LocalItemRules.SameAssets(f.Assets,saved));
    }

    private static Task ActualResources()
    {
        using var effective=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath);
        var items=new LocalPvfItemTemplates(provider);items.Prepare([8]);
        var template=items.Get(8);Check.True(template is not null,"Actual PVF Remy8 acquisition was not registered");
        var definition=items.GetPotion(8);Check.True(definition is not null,"Actual PVF Remy8 native use was not registered");
        Check.Equal(template!.ResourceHash,definition!.ResourceHash);Check.Equal(10000u,definition.CooldownMilliseconds);
        Check.Equal(2u,definition.CooldownGroup!.Value);
        Check.Equal(30m,definition.Hp!.Amount);Check.Equal(30m,definition.Mp!.Amount);
        Check.True(definition.Hp.NativeFloatPercent&&definition.Mp.NativeFloatPercent);
        Check.True(definition.Hp.NativeWideMaximum&&!definition.Mp.NativeWideMaximum);
        Check.Equal(1000u,definition.Hp.DurationMilliseconds);Check.Equal(1000u,definition.Mp.DurationMilliseconds);
        return Task.CompletedTask;
    }
}
