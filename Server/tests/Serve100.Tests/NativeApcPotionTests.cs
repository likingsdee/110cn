using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class NativeApcPotionTests
{
    internal static string ResourceText=>Text;
    private static string CraftedText=>Text.Replace("5409 60 60","5405 25 25")
        .Replace("[icon mark]\n`item/IconMark.img` 34\n[usable expired item]\n","");
    private static string Text=>PotionTests.Text("[summon apc]\n5409 60 60 900000 1\n[expert type]\n`[doll_controller]`\n[sub type]\n2\n[icon mark]\n`item/IconMark.img` 34\n[usable expired item]\n",
        "[cooltime group]\n100\n").Replace("`[waste]` 4","`[waste]` 0").Replace("10000\n","900000\n");
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Native APC potion complete No28 resource rejects mixed effects and unknown summon contracts",Resources);
        yield return("Crafted dolls preserve fixed-level APC data and require a resolvable native actor",CraftedResources);
        yield return("Crafted alchemy recovery and status items use existing self-effect grammar",AlchemyRecoveryResources);
        yield return("Crafted doll shared ordinary C44 gives a personal refusal without debit peer callback or scene mutation",PartyRefusal);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Native APC potion loaded dungeon SQL rollback debit cooldown replay and reconnect",()=>Storage(8008));
        yield return("Crafted doll solo SQL rollback debit cooldown replay reconnect and shared scene refusal",()=>Storage(2600029));
        yield return("Native APC summon committed source binds death attribution rollback expiry replay and room transitions",SummonCombat);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Native APC potion actual8008 registers summon5409 with complete fifteen minute resource",Actual);
        yield return("Actual craft outputs register all 42 APC dolls and 16 ordinary alchemy recovery items",ActualCraftedProducts);
    }
    private static Task Resources()
    {
        var template=PotionTests.Template(8008);var definition=LocalPvfPotionCatalog.Parse(template,Text);
        Check.Equal(new LocalPotionNativeApcSummon(5409,60,900000,1),definition.NativeApcSummon!);
        Check.Equal(900000u,definition.CooldownMilliseconds);Check.Equal(100u,definition.CooldownGroup!.Value);
        var catalog=new LocalPvfPotionCatalog();Check.True(catalog.Prepare(template,Text));Check.Equal(definition,catalog.GetPotion(8008)!);
        foreach(string bad in new[]{Text.Replace("5409 60 60 900000 1","5409 1 60 900000 1"),Text.Replace("5409","5410"),
            Text.Replace("900000 1","900000 0"),Text.Replace("900000 1","900000 2"),Text.Replace("900000 1","900000"),
            Text.Replace("[sub type]\n2","[sub type]\n1"),Text.Replace("`[doll_controller]`","`[alchemist]`"),
            Text.Replace("`[waste]` 0","`[waste]` 4"),Text.Replace("[cooltime group]\n100","[cooltime group]\n0"),
            Text+"[summon apc]\n5409 60 60 900000 1\n",Text+"[usable expired item]\n",
            Text+"[hp recovery]\n`+` 180 1000 `myself`\n",Text+"[need material]\n3033 1\n[/need material]\n",
            Text+"[action usable dungeon]\n31\n[/action usable dungeon]\n",Text.Replace("[usable expired item]\n","[usable expired item]\n1\n")})
            Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(template,bad));
        Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(template with {ResourceExpiration=1},Text));
        Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(template,PotionTests.Text()+"[expert type]\n`[doll_controller]`\n"));
        return Task.CompletedTask;
    }
    private static Task CraftedResources()
    {
        const uint doll=2600029;
        var template=PotionTests.Template(doll);
        var catalog=new LocalPvfPotionCatalog(actor=>actor==5405);
        Check.True(catalog.Prepare(template,CraftedText));
        Check.Equal(new LocalPotionNativeApcSummon(5405,25,900000,1),catalog.GetPotion(doll)!.NativeApcSummon!);
        Check.True(!new LocalPvfPotionCatalog().Prepare(template,CraftedText));
        Check.True(!new LocalPvfPotionCatalog(actor=>actor==5409).Prepare(template,CraftedText));
        Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(PotionTests.Template(2600154),CraftedText));
        Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(template,CraftedText.Replace("25 25","25 26")));
        Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(template,CraftedText.Replace("900000 1","900000 2")));
        Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(template,CraftedText.Replace("[cool time]\n900000","[cool time]\n300000")));
        return Task.CompletedTask;
    }
    private static Task AlchemyRecoveryResources()
    {
        const string marker="[expert type]\n`[alchemist]`\n";
        string hp=PotionTests.Text().Replace("`[waste]` 4","`[waste]` 0")+marker;
        Check.Equal(180m,LocalPvfPotionCatalog.Parse(PotionTests.Template(2600008),hp).Hp!.Amount);
        string cure=PotionTests.Text("[active status recovery]\n`any` 70 `myself`\n")
            .Replace("`[waste]` 4","`[waste]` 0")+marker;
        Check.Equal(70u,LocalPvfPotionCatalog.Parse(PotionTests.Template(2600257),cure).NativeAnyStatusRecoveryLevel!.Value);
        Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(PotionTests.Template(2600011),hp));
        Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(PotionTests.Template(2600008),hp.Replace("`myself`","`party`")));
        Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(PotionTests.Template(2600008),hp+"[effect maintenance]\n1 1 1 0\n"));
        return Task.CompletedTask;
    }
    private static async Task Storage(uint item)
    {
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();var template=PotionTests.Template(item);
        var granted=LocalAssetsRules.PlanGrant(f.Account,f.Assets,[new LocalAssetGrant(template,2,new(0,0))]);
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,granted,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var source=LocalItemRules.All(f.Assets).Single(i=>i.Template.TemplateId==item);
        var request=new LocalPotionUseCommand(500,source.Slot,0,1234,item);
        var catalog=new LocalPvfPotionCatalog(actor=>actor is 5405 or 5409);Check.True(catalog.Prepare(template,item==8008?Text:CraftedText));
        long now=1_000_000;var executor=new LocalPotionExecutor(f.AssetsStore,catalog,new FoundationExecutor(),()=>now,true);
        var room=new LocalDungeonRoom(0,0,91311,[]);
        var run=new LocalDungeonState(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,LocalDungeonPhase.Ready,11,[],new(31,1,0,0,0,room))
            {RunId=Guid.NewGuid(),Room=room,InitializedRooms=System.Collections.Immutable.ImmutableHashSet.Create(((byte)0,(byte)0))};
        CommandContext Context(LocalDungeonState? state)
        {
            var context=f.Context();return state is null?context:context with {Snapshot=context.Snapshot with
                {Modules=context.Snapshot.Modules!.SetItem(typeof(LocalDungeonState),state)}};
        }
        string facts=await f.ReadFactsAsync();var before=f.Assets;
        foreach(var state in new LocalDungeonState?[]{null,run with {Phase=LocalDungeonPhase.Loading},run with {Owner=Guid.NewGuid()},
            run with {SharedPartyGeneration=Guid.NewGuid()},
            run with {Epoch=run.Epoch+1},run with {InCinematicLayer=true},run with {Death=new(0,0,0,0,"")}})
        {
            var rejected=await executor.ExecuteAsync(request,Context(state),default);
            using var uncommitted=rejected.Prepared;
            Check.True(rejected.Prepared is null);Check.Equal(LocalPotionStatus.Rejected,((LocalPotionOutcome)rejected.Outcome!).Result);
            Check.Equal(facts,await f.ReadFactsAsync());
        }
        var disabled=new LocalPotionExecutor(f.AssetsStore,catalog,new FoundationExecutor(),()=>now);
        Check.Equal(LocalPotionStatus.Rejected,((LocalPotionOutcome)(await disabled.ExecuteAsync(request,Context(run),default)).Outcome!).Result);
        var definition=catalog.GetPotion(item)!;
        Check.Throws<InvalidDataException>(()=>LocalPotionRules.Plan(f.Account,f.Assets,request,
            definition with {NativeApcSummon=definition.NativeApcSummon! with {NativeFlag=0}},now));
        var discarded=await executor.ExecuteAsync(request,Context(run),default);Check.True(discarded.Prepared is not null);discarded.Prepared!.Dispose();
        Check.Equal(facts,await f.ReadFactsAsync());
        await f.ExecuteMySqlAsync("CREATE TRIGGER reject_apc BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='apc rollback'");
        try
        {
            var effect=await executor.ExecuteAsync(request,Context(run),default);using var prepared=effect.Prepared;
            var result=(LocalPotionOutcome)(prepared is null?effect:prepared.Commit()??prepared.Success).Outcome!;
            Check.Equal(LocalPotionStatus.PersistenceFailure,result.Result);Check.Equal(facts,await f.ReadFactsAsync());
            Check.True(LocalItemRules.SameAssets(before,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
        }
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER reject_apc");}
        var saved=await executor.ExecuteAsync(request,Context(run),default);LocalPotionOutcome used;
        using(var prepared=saved.Prepared!){Check.True(prepared is not null);used=(LocalPotionOutcome)(prepared!.Commit()??prepared.Success).Outcome!;}
        Check.Equal(LocalPotionStatus.Used,used.Result);f.Account=used.Account;f.Assets=used.Assets!;
        Check.Equal(1u,LocalItemRules.All(f.Assets).Single(i=>i.InstanceId==source.InstanceId).Count);
        Check.Equal(1_900_000L,f.Account.Selected!.Gameplay.PotionCooldowns["group:100"]);
        var replay=Context(run);replay=replay with {Snapshot=replay.Snapshot with {Modules=replay.Snapshot.Modules!.SetItem(typeof(LocalPotionReplay),used.Replay!)}};
        Check.Equal(LocalPotionStatus.Replay,((LocalPotionOutcome)(await executor.ExecuteAsync(request,replay,default)).Outcome!).Result);
        var blocked=await executor.ExecuteAsync(request with {Sequence=501},Context(run),default);
        Check.Equal(LocalPotionStatus.Rejected,((LocalPotionOutcome)blocked.Outcome!).Result);
        await f.Reconnect(Guid.NewGuid());
        run=run with {Owner=f.Account.OwnerGuid,Epoch=f.Account.Epoch,RunId=Guid.NewGuid()};
        Check.Equal(LocalPotionStatus.Rejected,((LocalPotionOutcome)(await executor.ExecuteAsync(request,Context(run),default)).Outcome!).Result);
        now=1_900_000;
        var last=await executor.ExecuteAsync(request with {Sequence=502},Context(run),default);
        using(var prepared=last.Prepared!){Check.True(prepared is not null);used=(LocalPotionOutcome)(prepared!.Commit()??prepared.Success).Outcome!;}
        Check.True(!LocalItemRules.All(used.Assets!).Any(i=>i.InstanceId==source.InstanceId));
    }
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var items=new LocalPvfItemTemplates(provider);items.Prepare([8008]);
        var definition=items.GetPotion(8008);Check.True(definition is not null);
        Check.Equal(new LocalPotionNativeApcSummon(5409,60,900000,1),definition!.NativeApcSummon!);
        Check.Equal(900000u,definition.CooldownMilliseconds);Check.Equal(100u,definition.CooldownGroup!.Value);
        Check.True(definition.AcquisitionTemplate!.ResourceExpiration is null);
        var aics=provider.ReadIndex("aicharacter",1024*1024);Check.True(aics.Entries.ContainsKey(5409));
        Check.True(provider.ReadText(aics.Entries[5409],1024*1024).Length>0);
        return Task.CompletedTask;
    }
    private static Task ActualCraftedProducts()
    {
        uint[] dolls=[..Enumerable.Range(2600029,25).Select(id=>(uint)id),..Enumerable.Range(2600258,8).Select(id=>(uint)id),
            ..Enumerable.Range(2600578,5).Select(id=>(uint)id),10015717,10015719,10015720,10015721];
        uint[] recovery=[1110,1111,1116,1117,2600008,2600009,2600023,2600024,2600028,2600253,2600254,2600257,2600553,2600554,2600559,2600560];
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var recipes=new LocalExpertJobCatalog(provider);
        recipes.PrepareTemplates();
        var items=new LocalPvfItemTemplates(provider);
        items.RegisterGiftTemplates(recipes.PreparedTemplates.Where(t=>dolls.Contains(t.TemplateId)||recovery.Contains(t.TemplateId)));
        var aics=provider.ReadIndex("aicharacter",1024*1024).Entries;
        foreach(uint id in dolls)
        {
            var definition=items.GetPotion(id)??throw new InvalidOperationException($"Missing crafted APC potion {id}");
            var apc=definition.NativeApcSummon??throw new InvalidOperationException($"Missing native summon {id}");
            Check.Equal(900000u,definition.CooldownMilliseconds);
            Check.Equal(100u,definition.CooldownGroup!.Value);
            Check.True(aics.ContainsKey(apc.ActorCode));
            Check.True(provider.ReadText(aics[apc.ActorCode],1024*1024).Length>0);
        }
        Check.Equal(new LocalPotionNativeApcSummon(5405,25,900000,1),items.GetPotion(2600029)!.NativeApcSummon!);
        Check.Equal(new LocalPotionNativeApcSummon(5409,70,900000,1),items.GetPotion(2600261)!.NativeApcSummon!);
        Check.Equal(new LocalPotionNativeApcSummon(1303,85,900000,1),items.GetPotion(10015717)!.NativeApcSummon!);
        foreach(uint id in recovery)
        {
            var definition=items.GetPotion(id)??throw new InvalidOperationException($"Missing crafted recovery potion {id}");
            Check.True(definition.Hp is not null||definition.Mp is not null||definition.NativeAnyStatusRecoveryLevel is not null);
        }
        return Task.CompletedTask;
    }
    internal static async Task RejectSharedProjection(GameSession session)
    {
        var snapshot=session.Snapshot;var account=snapshot.Get<LocalAccountSnapshot>()!;
        var shared=snapshot.Get<LocalRaidSharedPlayerProjection>()!;
        Check.True(shared.Active&&shared.Current(account,snapshot.Get<LocalChannelState>()));
        Check.True(snapshot.Get<LocalDungeonState>() is {SharedPartyGeneration:var generation}&&generation==Guid.Empty);
        var catalog=new LocalPvfPotionCatalog();Check.True(catalog.Prepare(PotionTests.Template(8008),Text));
        var executor=new LocalPotionExecutor(new SharedReadStore(snapshot.Get<LocalAssetsSnapshot>()!),catalog,new FoundationExecutor(),clientDelegatedCombatEnabled:true);
        var effect=await executor.ExecuteAsync(new LocalPotionUseCommand(500,65,0,1234,8008),new(session.Id,snapshot),default);
        using var uncommitted=effect.Prepared;
        Check.True(effect.Prepared is null&&effect.Outcome is LocalPotionOutcome {Result:LocalPotionStatus.Rejected,
            Reason:"Shared dungeon summons require the common scene owner"});
        Check.True(effect.Outcome!.StateChanges.IsEmpty);Check.True(ReferenceEquals(shared,session.Snapshot.Get<LocalRaidSharedPlayerProjection>()));
    }
    private sealed class SharedReadStore(LocalAssetsSnapshot stock):ILocalAssetsStore
    {
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot account,CancellationToken token)=>Task.FromResult(stock);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
            LocalAssetsSnapshot next,CancellationToken token)=>throw new InvalidOperationException("Shared summon must not prepare a write");
    }
}
