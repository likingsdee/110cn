using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class NativePercentPotionTests
{
    private static string Text(uint id)=>PotionTests.Text("",id==1085?"":"[finish point price]\n"+(id==6500?"30":"20")+"\n[cooltime group]\n"+(id==6500?"1":"2")+"\n")
        .Replace("`[waste]` 4",id==1085?"`[waste]` 0":"`[waste]` 1",StringComparison.Ordinal)
        .Replace("[cool time]\n10000",id==1085?"[cool time]\n0":"[cool time]\n10000",StringComparison.Ordinal);

    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Native percent recovery exact resource family and extra-effect refusal",Resources);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Native percent float order atomic debit rollback replay and reconnect",Storage);
    }

    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Native percent matching PVF 1085 6500 6501 registers complete use",ActualResources);
    }
    private static Task Resources()
    {
        foreach(uint id in new uint[]{1085,6500,6501})
        {
            var template=PotionTests.Template(id);var parsed=LocalPvfPotionCatalog.Parse(template,Text(id));
            var recovery=id==6500?parsed.Hp!:parsed.Mp!;
            Check.True(id==6500?parsed.Mp is null:parsed.Hp is null);
            Check.True(recovery.NativeFloatPercent&&recovery.NativeMultiplyThenScale&&recovery.Percent);
            Check.Equal(id==6500,recovery.NativeWideMaximum);Check.Equal(id==1085?30m:50m,recovery.Amount);
            Check.Equal(100u,recovery.DurationMilliseconds);
            if(id!=1085)
            {
                var ordinary=LocalPvfItemTemplates.Parse(id,false,Text(id),template.ResourceHash);
                Check.Equal(((ushort)65,(ushort)120),(ordinary.FirstBagSlot,ordinary.LastBagSlot));
                Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(6502,false,Text(id),template.ResourceHash));
            }
            foreach(string extra in new[]{"[hp recovery]\n`%` 10 100 `myself`\n","[mp recovery]\n`%` 10 100 `myself`\n","[action type]\n`[level up]`\n[/action type]\n"})
                Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(template,Text(id)+extra));
            Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(template,Text(id).Replace(id==1085?"`[waste]` 0":"`[waste]` 1","`[waste]` 4",StringComparison.Ordinal)));
        }
        Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(PotionTests.Template(1086),Text(1085)));
        foreach(string price in new[]{"31","-30","30\n[finish point price]\n30"})
            Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(PotionTests.Template(6500),Text(6500).Replace("[finish point price]\n30","[finish point price]\n"+price,StringComparison.Ordinal)));
        return Task.CompletedTask;
    }
    private static async Task Storage()
    {
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();var character=f.Account.Selected!;
        await f.Save(character with {Stats=character.Stats with {Values=character.Stats.Values.SetItem("hp_max",10000006).SetItem("mp_max",10000006)},
            Gameplay=character.Gameplay with {Progression=character.Gameplay.Progression with {Hp=1,Mp=2}}});
        var catalog=new LocalPvfPotionCatalog();
        var grants=new List<LocalAssetGrant>();
        foreach(uint id in new uint[]{1085,6500,6501})
        {var template=PotionTests.Template(id);Check.True(catalog.Prepare(template,Text(id)));grants.Add(new(template,3,new(0,0)));}
        var next=LocalAssetsRules.PlanGrant(f.Account,f.Assets,grants.ToArray());
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var source=LocalItemRules.All(f.Assets).Single(i=>i.Template.TemplateId==1085);
        var request=new LocalPotionUseCommand(701,source.Slot,0,0x12345678,1085);
        var executor=new LocalPotionExecutor(f.AssetsStore,catalog,new FoundationExecutor(),()=>1_000_000);
        string facts=await f.ReadFactsAsync();var assets=f.Assets;
        await f.ExecuteMySqlAsync("CREATE TRIGGER reject_native_percent BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='native percent rollback'");
        try
        {
            var failed=await executor.ExecuteAsync(request,f.Context(),default);Check.True(failed.Prepared is null);
            Check.Equal(LocalPotionStatus.PersistenceFailure,((LocalPotionOutcome)failed.Outcome!).Result);
            Check.Equal(facts,await f.ReadFactsAsync());Check.True(LocalItemRules.SameAssets(assets,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
        }
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER reject_native_percent");}
        var effect=await executor.ExecuteAsync(request,f.Context(),default);Check.True(effect.Prepared is not null);
        LocalPotionOutcome used;
        using(var prepared=effect.Prepared!)used=(LocalPotionOutcome)(prepared.Commit()??prepared.Success).Outcome!;
        f.Account=used.Account;f.Assets=used.Assets!;Check.Equal(LocalPotionStatus.Used,used.Result);
        // RVA035B4D3F..4D5D: f32(max)*f32(30), then f32(0.01).
        // max10000006 -> product300000192 -> scaled3000001.75 -> I32=3000001.
        // Multiplication by f32(0.3) instead gives3000002 and is incorrect here.
        Check.Equal(3000003u,f.Account.Selected!.Gameplay.Progression.Mp);Check.Equal(1u,f.Account.Selected.Gameplay.Progression.Hp);
        Check.True(f.Account.Selected.Gameplay.PotionCooldowns.IsEmpty);
        var remaining=LocalItemRules.All(f.Assets).Single(i=>i.Template.TemplateId==1085);
        Check.Equal(source.InstanceId,remaining.InstanceId);Check.Equal(2u,remaining.Count);
        var replayContext=f.Context();replayContext=replayContext with {Snapshot=replayContext.Snapshot with
            {Modules=replayContext.Snapshot.Modules!.SetItem(typeof(LocalPotionReplay),used.Replay!)}};
        var replay=await executor.ExecuteAsync(request,replayContext,default);
        Check.True(replay.Prepared is null);Check.Equal(LocalPotionStatus.Replay,((LocalPotionOutcome)replay.Outcome!).Result);
        await f.Reconnect(Guid.NewGuid());Check.Equal(3000003u,f.Account.Selected!.Gameplay.Progression.Mp);
        Check.Equal(2u,LocalItemRules.All(f.Assets).Single(i=>i.Template.TemplateId==1085).Count);
        foreach(uint id in new uint[]{6500,6501})
        {
            var item=LocalItemRules.All(f.Assets).Single(i=>i.Template.TemplateId==id);
            var command=request with {Sequence=(ushort)(id+1),Slot=item.Slot,TemplateId=id};
            var plan=LocalPotionRules.Plan(f.Account,f.Assets,command,catalog.GetPotion(id)!,1_000_000);
            Check.Equal(1_010_000L,plan.Character.Gameplay.PotionCooldowns[id==6500?"group:1":"group:2"]);
            if(id==6500){Check.Equal(5000004u,plan.Character.Gameplay.Progression.Hp);Check.Equal(3000003u,plan.Character.Gameplay.Progression.Mp);}
            else{Check.Equal(1u,plan.Character.Gameplay.Progression.Hp);Check.Equal(8000006u,plan.Character.Gameplay.Progression.Mp);}
            Check.Throws<InvalidDataException>(()=>LocalPotionRules.Plan(f.Account with {Selected=plan.Character},plan.Assets,command,catalog.GetPotion(id)!,1_000_001));
        }
    }
    private static Task ActualResources()
    {
        using var effective=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath);
        var items=new LocalPvfItemTemplates(provider);items.Prepare([1085,6500,6501]);
        foreach(uint id in new uint[]{1085,6500,6501})
        {
            var template=items.Get(id);var definition=items.GetPotion(id);
            Check.True(template is not null&&definition is not null,"Native percent actual resource missing: "+id);
            Check.Equal(template!.ResourceHash,definition!.ResourceHash);
            Check.Equal(id==1085?0u:10000u,definition.CooldownMilliseconds);
            Check.Equal(id==1085?(uint?)null:id==6500?1u:2u,definition.CooldownGroup);
            Check.True((id==6500?definition.Hp!:definition.Mp!).NativeMultiplyThenScale);
        }
        return Task.CompletedTask;
    }
}
