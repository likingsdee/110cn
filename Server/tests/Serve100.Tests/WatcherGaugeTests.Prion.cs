using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class WatcherGaugeTests
{
    private const uint PrionItem=490709690;
    private const string PrionText="""
        [name]
        `Synthetic Prion potion`
        [grade]
        1
        [rarity]
        3
        [usable job]
        `[all]`
        [/usable job]
        [attach type]
        `[account]`
        [minimum level]
        100
        [cool time]
        60000
        [icon]
        `Item/stackable/consumption_cn.img` 1899
        [stackable type]
        `[expert town potion]` 0
        [move wav]
        `POTION_TOUCH`
        [expiration date]
        `2030-01-13 06:00:00`
        [cooltime maintenance]
        1 1 1
        [cooltime group]
        490709559
        [stack limit]
        1000
        [action usable place]
        `[village]` `[seria room]`
        [/action usable place]
        [impossible contents]
        `ban redeemitem`
        [/impossible contents]
        """;
    private static LocalItemTemplate PrionTemplate(uint id=PrionItem,string text=PrionText)
        =>LocalPvfGiftItemTemplates.Parse(id,false,text,Hash);
    private static Task PrionResource()
    {
        var template=PrionTemplate();
        var parsed=LocalPvfPotionCatalog.Parse(template,PrionText);
        Check.Equal(60000u,parsed.CooldownMilliseconds);
        Check.Equal(490709559u,parsed.CooldownGroup!.Value);
        Check.Equal((byte)100,parsed.MinimumLevel);
        Check.Equal((byte)5,parsed.PrionEntries);
        Check.True(LocalItemRules.SameBoxSourceTemplate(template,parsed.AcquisitionTemplate!));
        var catalog=new LocalPvfPotionCatalog();Check.True(catalog.Prepare(template,PrionText));
        foreach(string bad in new[]{PrionText.Replace("[expert town potion]","[waste]"),
            PrionText.Replace("60000","0"),PrionText.Replace("1 1 1","0 1 1"),
            PrionText.Replace("`[village]` `[seria room]`","`[dungeon]`"),
            PrionText.Replace("[/action usable place]",""),PrionText+"\n[hp recovery]\n`+` 1 0 `myself`\n"})
            Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(template,bad));
        return Task.CompletedTask;
    }
    private static async Task<QuestCinematicTests.Fixture> PrionFixture(Guid? owner=null,bool mysql=false)
    {
        var f=mysql?await QuestCinematicTests.Fixture.CreateMySql(owner):await QuestCinematicTests.Fixture.Create("prion-potion",owner);
        try
        {
            await f.Save(f.Account.Selected! with {Level=100});
            var next=LocalAssetsRules.PlanGrant(f.Account,f.Assets,
                [LocalGiftBoxRules.Grant(PrionTemplate(),3,DateTimeOffset.Parse("2026-11-13T10:00:00Z"))]);
            using var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default);
            write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;return f;
        }
        catch{await f.DisposeAsync();throw;}
    }
    private static LocalItemAsset PrionSource(LocalAssetsSnapshot assets)=>LocalItemRules.All(assets).Single(i=>i.Template.TemplateId==PrionItem);
    private static LocalPotionUseCommand PrionRequest(LocalItemAsset source)=>new(345,source.Slot,0,0x01020304,PrionItem);
    private static async Task PrionPlanning()
    {
        await using var f=await PrionFixture();var source=PrionSource(f.Assets);var request=PrionRequest(source);
        var definition=LocalPvfPotionCatalog.Parse(PrionTemplate(),PrionText);
        long now=DateTimeOffset.Parse("2026-11-13T21:59:59Z").ToUnixTimeMilliseconds();
        var plan=LocalPotionRules.Plan(f.Account,f.Assets,request,definition,now);
        Check.Equal((byte)5,LocalPrionPotionRules.Remaining(plan.Character.Gameplay,now/1000));
        Check.Equal((byte)0,LocalPrionPotionRules.Remaining(plan.Character.Gameplay,now/1000+1));
        Check.Equal(now/1000+1,plan.Character.Gameplay.PrionPotion!.ResetAt);
        Check.Equal(now+60000,plan.Character.Gameplay.PotionCooldowns["group:490709559"]);
        Check.Equal(source.InstanceId,PrionSource(plan.Assets).InstanceId);Check.Equal(2u,PrionSource(plan.Assets).Count);
        Check.Equal(source.Attributes,PrionSource(plan.Assets).Attributes);Check.Equal(f.Account.Selected!.Stats,plan.Character.Stats);
        Check.Equal(f.Account.Selected.Gameplay.Progression,plan.Character.Gameplay.Progression);
        Check.Throws<InvalidDataException>(()=>LocalPrionPotionRules.Activate(plan.Character,now/1000));
        Check.Throws<InvalidDataException>(()=>LocalPotionRules.Plan(f.Account with {Selected=f.Account.Selected with {Level=99}},f.Assets,request,definition,now));
        Check.Throws<InvalidDataException>(()=>LocalPotionRules.Plan(f.Account with {Phase=LocalEntryPhase.TownLoading},f.Assets,request,definition,now));
        Check.Throws<InvalidDataException>(()=>LocalPotionRules.Plan(f.Account,Replace(f.Assets,source with {Attributes=source.Attributes with {Locked=true}}),request,definition,now));
        Check.Throws<InvalidDataException>(()=>LocalPotionRules.Plan(f.Account,f.Assets,request,definition with {PrionEntries=0},now));
        Check.Throws<InvalidDataException>(()=>LocalPotionRules.Plan(f.Account,f.Assets,request,definition with {Hp=new(false,1,0)},now));
        Check.True(!JsonSerializer.Serialize(LocalGameplayProfile.Empty).Contains("PrionPotion",StringComparison.Ordinal));
        var saved=JsonSerializer.Deserialize<LocalGameplayProfile>(JsonSerializer.Serialize(plan.Character.Gameplay))!;
        Check.Equal(plan.Character.Gameplay.PrionPotion!,saved.PrionPotion!);
        foreach(uint dungeon in new[]{1u,LocalWatcherRules.EndGuide})
        {
            var unused=LocalPrionPotionRules.Admit(plan.Character,dungeon,true,now/1000,false);
            Check.Equal(plan.Character,unused.Character);Check.True(unused.Debit is null);
        }
        Check.True(LocalPrionPotionRules.Admit(plan.Character,LocalWatcherRules.Dungeon,false,now/1000,false).Debit is null);
        var next=plan.Character;
        for(int left=4;left>=0;left--)
        {
            var entry=LocalPrionPotionRules.Admit(next,LocalWatcherRules.Dungeon,true,now/1000,true);next=entry.Character;
            Check.Equal((byte)left,entry.Debit!.After);Check.Equal((byte)left,LocalPrionPotionRules.Remaining(next.Gameplay,now/1000));
        }
        Check.Throws<InvalidDataException>(()=>LocalPrionPotionRules.Admit(next,LocalWatcherRules.Dungeon,true,now/1000,true));
    }
    private static Task PrionPersistence()=>PrionPersistence(false);
    private static async Task PrionPersistence(bool mysql)
    {
        await using var f=await PrionFixture(mysql:mysql);var catalog=new LocalPvfPotionCatalog();Check.True(catalog.Prepare(PrionTemplate(),PrionText));
        var request=PrionRequest(PrionSource(f.Assets));long now=DateTimeOffset.Parse("2026-11-13T10:00:00Z").ToUnixTimeMilliseconds();
        var executor=new LocalPotionExecutor(f.AssetsStore,catalog,new FoundationExecutor(),()=>now);
        async Task Sql(string sql)
        {
            if(mysql){await f.ExecuteMySqlAsync(sql);return;}
            await using var db=new SqliteConnection("Data Source="+f.File);await db.OpenAsync();
            using var command=db.CreateCommand();command.CommandText=sql;await command.ExecuteNonQueryAsync();
        }
        string before=await f.ReadFactsAsync();
        await Sql(mysql?"CREATE TRIGGER fail_prion BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='prion rollback'"
            :"CREATE TRIGGER fail_prion BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'prion rollback'); END");
        try
        {
            var failure=await executor.ExecuteAsync(request,f.Context(),default);using var write=failure.Prepared;
            var outcome=(LocalPotionOutcome)(write is null?failure:write.Commit()??write.Success).Outcome!;
            Check.Equal(LocalPotionStatus.PersistenceFailure,outcome.Result);Check.Equal(before,await f.ReadFactsAsync());
        }
        finally{await Sql("DROP TRIGGER fail_prion");}
        var effect=await executor.ExecuteAsync(request,f.Context(),default);using(var write=effect.Prepared!)
        {
            Check.Equal(before,await f.ReadFactsAsync());var used=(LocalPotionOutcome)(write.Commit()??write.Success).Outcome!;
            Check.Equal(LocalPotionStatus.Used,used.Result);f.Account=used.Account;f.Assets=used.Assets!;
            var context=f.Context() with {Snapshot=f.Context().Snapshot with {Modules=f.Context().Snapshot.Modules!.SetItem(typeof(LocalPotionReplay),used.Replay!)}};
            Check.Equal(LocalPotionStatus.Replay,((LocalPotionOutcome)(await executor.ExecuteAsync(request,context,default)).Outcome!).Result);
        }
        Check.Equal(2u,PrionSource(f.Assets).Count);Check.Equal((byte)5,LocalPrionPotionRules.Remaining(f.Account.Selected!.Gameplay,now/1000));
        string committed=await f.ReadFactsAsync();await f.Reconnect(Guid.NewGuid());
        Check.Equal((byte)5,LocalPrionPotionRules.Remaining(f.Account.Selected!.Gameplay,now/1000));Check.Equal(2u,PrionSource(f.Assets).Count);
        Check.Equal(LocalPotionStatus.Rejected,((LocalPotionOutcome)(await executor.ExecuteAsync(request,f.Context(),default)).Outcome!).Result);
        Check.Equal(committed,await f.ReadFactsAsync());
    }
    private static async Task PrionHost()
    {
        var boot=new Boot();await using var owner=new GameSession(8,boot);await using var f=await PrionFixture(owner.Id);boot.F=f;
        var catalog=new LocalPvfPotionCatalog();Check.True(catalog.Prepare(PrionTemplate(),PrionText));
        boot.Executor=new LocalPotionExecutor(f.AssetsStore,catalog,new FoundationExecutor());
        await owner.SubmitAsync(new ObserveFrameCommand("PrionBoot"));var request=PrionRequest(PrionSource(f.Assets));
        var frames=new List<WirePacket>();var context=new RouteContext(owner,(raw,_)=>
        {frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        var body=new PacketWriter().U16(request.Slot).U8(0).U32(request.NativeReference).U32(PrionItem).U32(0).Bytes();
        var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,44,request.Sequence,body),TransportKind.Game,PacketDirection.ClientToServer);
        var clock=new PrionClock();
        var handler=LocalPrionBuffModule.Routes(LocalPotionModule.Routes(),clock).Single().Value;
        await handler.HandleAsync(packet,context,default);
        Check.True(frames.Select(row=>row.Opcode).SequenceEqual(new ushort[]{44,14,473}));Check.Equal((byte)1,frames[0].Body[0]);
        Check.Bytes(Convert.FromHexString("0132050000050000000000000000000000"),frames[2].Body);
        Check.Equal((byte)5,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.PrionPotion!.Remaining);
        frames.Clear();await handler.HandleAsync(packet,context,default);
        Check.True(frames.Select(row=>row.Opcode).SequenceEqual(new ushort[]{44,14}));Check.Equal((byte)0,frames[0].Body[0]);
        Check.Equal(2u,PrionSource(owner.Snapshot.Get<LocalAssetsSnapshot>()!).Count);
        // A new connection has no projection history and must restore the saved count.
        handler=LocalPrionBuffModule.Routes(LocalPotionModule.Routes(),clock).Single().Value;
        frames.Clear();await handler.HandleAsync(packet,context,default);
        Check.Bytes(Convert.FromHexString("0132050000050000000000000000000000"),frames.Single(row=>row.Opcode==473).Body);
        clock.Now=DateTimeOffset.FromUnixTimeSeconds(owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.PrionPotion!.ResetAt);
        frames.Clear();await handler.HandleAsync(packet,context,default);
        Check.Bytes(Convert.FromHexString("0132050000"),frames.Single(row=>row.Opcode==474).Body);
        frames.Clear();await handler.HandleAsync(packet,context,default);
        Check.True(frames.All(row=>row.Opcode is not (473 or 474)));
    }
    private sealed class PrionClock:TimeProvider
    {
        public DateTimeOffset Now=DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow()=>Now;
    }
    private static Task ActualPrionResources()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var items=new LocalPvfItemTemplates(resources);uint[] ids=[490709559,490709690,490709751];items.Prepare(ids);
        foreach(uint id in ids)
        {
            var template=items.Get(id);Check.True(template is not null,"Prion acquisition unavailable: "+id);
            var potion=items.GetPotion(id);Check.True(potion is not null,"Prion use unavailable: "+id);
            Check.Equal((byte)5,potion!.PrionEntries);Check.Equal(60000u,potion.CooldownMilliseconds);
            Check.Equal(490709559u,potion.CooldownGroup!.Value);
            Check.True(LocalItemRules.SameBoxSourceTemplate(template!,potion.AcquisitionTemplate!));
            Check.Equal(id==490709559,template!.FatigueTimeMonthlyDeletion);
            if(id!=490709559)Check.True(template.ResourceExpiration is >0);
        }
        return Task.CompletedTask;
    }
    private static async Task ActualWisdomBuffResource()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var items=new LocalPvfItemTemplates(resources);items.Prepare([490708540u]);
        var template=items.Get(490708540);Check.True(template is not null,"Wisdom buff acquisition unavailable");
        var potion=items.GetPotion(490708540);Check.True(potion is not null,"Wisdom buff use unavailable");
        Check.Equal((byte)96,potion!.MinimumLevel);
        Check.Equal(60000u,potion.CooldownMilliseconds);
        Check.Equal(1000u,template!.StackLimit);
        Check.True(LocalItemRules.SameBoxSourceTemplate(template,potion.AcquisitionTemplate!));
        Check.True(LocalServerActivities.ClientVisibility.Contains((ushort)2284),"Wisdom buff PVF usable event is absent from N108");
        Check.True(!LocalServerActivities.Current.Contains((ushort)2284),"Wisdom visibility must not activate unrelated event items");
        Check.Equal((ushort)473,LocalWatcherPackets.WisdomBuff(5).Opcode);
        Check.Bytes(Convert.FromHexString("0115050000050000000000000000000000"),LocalWatcherPackets.WisdomBuff(5).Body);
        Check.Bytes(Convert.FromHexString("0115050000"),LocalWatcherPackets.WisdomBuff(0).Body);
        await using var f=await PrionFixture();
        long now=DateTimeOffset.Parse("2026-11-15T10:00:00Z").ToUnixTimeMilliseconds();
        var granted=LocalAssetsRules.PlanGrant(f.Account,f.Assets,[LocalGiftBoxRules.Grant(template,2,DateTimeOffset.FromUnixTimeMilliseconds(now))]);
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,granted,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var source=LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==490708540);
        Check.True(source.Location==0&&source.Count==2&&source.Template.FirstBagSlot==65&&source.InstanceId!=Guid.Empty,
            $"Wisdom source placement {source.Location}/{source.Slot}/{source.Template.FirstBagSlot}/{source.Count}");
        Check.True(LocalItemQuickSlots.OpenInventory(source,f.Assets),"Wisdom source is not in the open inventory");
        Check.True(source.Attributes.ExpiresAt>now/1000&&source.Template.ResourceExpiration>now/1000,
            $"Wisdom source expiry {source.Attributes.ExpiresAt}/{source.Template.ResourceExpiration}/{now/1000}");
        Check.True(source.Template.ResourceHash==potion.ResourceHash&&source.Detail.IsEmpty&&LocalItemRules.OrdinaryNew(source),
            $"Wisdom source core {source.Template.ResourceHash==potion.ResourceHash}/{source.Detail.IsEmpty}/{LocalItemRules.OrdinaryNew(source)}");
        var request=new LocalPotionUseCommand(345,source.Slot,0,0x01020304,490708540);
        var used=LocalPotionRules.Plan(f.Account,f.Assets,request,potion,now);
        Check.Equal((byte)5,LocalWisdomBuffPotionRules.Remaining(used.Character.Gameplay,now/1000));
        Check.Equal((byte)0,LocalWisdomBuffPotionRules.Remaining(used.Character.Gameplay,used.Character.Gameplay.WisdomBuffPotion!.ResetAt));
        Check.Equal(1u,LocalItemRules.All(used.Assets).Single(row=>row.InstanceId==source.InstanceId).Count);
        Check.Throws<InvalidDataException>(()=>LocalPotionRules.Plan(f.Account with {Selected=used.Character},used.Assets,request,potion,now+60000));
        Check.Throws<InvalidDataException>(()=>LocalPotionRules.Plan(f.Account with {Selected=f.Account.Selected! with {Level=95}},f.Assets,request,potion,now));
        Check.Throws<InvalidDataException>(()=>LocalPotionRules.Plan(f.Account with {Phase=LocalEntryPhase.TownLoading},f.Assets,request,potion,now));
        var party=LocalWisdomBuffPotionRules.Admit(used.Character,LocalWisdomRules.Dungeon,false,now/1000,false);
        Check.True(party.Debit is null);Check.Equal(used.Character,party.Character);
        var solo=LocalWisdomBuffPotionRules.Admit(used.Character,LocalWisdomRules.Dungeon,true,now/1000,true);
        Check.Equal((byte)4,solo.Debit!.After);
        Check.Equal((byte)4,LocalWisdomBuffPotionRules.Remaining(solo.Character.Gameplay,now/1000));
        Check.Equal(used.Character.Gameplay.WisdomBuffPotion,
            JsonSerializer.Deserialize<LocalGameplayProfile>(JsonSerializer.Serialize(used.Character.Gameplay))!.WisdomBuffPotion);
    }

    private static async Task CraftedWisdomTracker()
    {
        const uint item=LocalWisdomBuffPotionRules.TrackingItem;
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var items=new LocalPvfItemTemplates(resources);items.Prepare([item]);
        var definition=items.GetPotion(item)??throw new InvalidDataException("Missing matched Wisdom tracking potion");
        var template=items.Get(item)!;
        Check.Equal((byte)5,definition.WisdomEntries);
        Check.Equal(800u,definition.CooldownGroup!.Value);
        Check.Equal(10000u,definition.CooldownMilliseconds);
        string sourceText=resources.ReadText("stackable/10320001/10320043.stk",65536);
        Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(template,sourceText.Replace("1800000","1800001")));

        await using var f=await QuestCinematicTests.Fixture.Create("wisdom-tracker");
        var towns=new ExperienceItemProtocolTests.Towns();
        var time=DateTimeOffset.Parse("2026-11-15T10:00:00Z");long now=time.ToUnixTimeMilliseconds();long seconds=time.ToUnixTimeSeconds();
        var grants=LocalAssetsRules.PlanGrant(f.Account,f.Assets,LocalGiftBoxRules.Grant(template,2,time));
        using(var w=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,grants,default))
        {w.Commit();f.Account=w.ProposedAccount;f.Assets=w.ProposedAssets;}
        var source=LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==item);
        var request=new LocalPotionUseCommand(67,source.Slot,0,0x01020304,item);
        var character=f.Account.Selected!;
        Check.Throws<InvalidDataException>(()=>LocalPotionRules.Plan(f.Account with {Selected=character with {Town=38}},
            f.Assets,request,definition,now,towns:towns));
        var executor=new LocalPotionExecutor(f.AssetsStore,items,new FoundationExecutor(),()=>now,towns:towns);
        string facts=await f.ReadFactsAsync();
        f.Sql("CREATE TRIGGER fail_tracker BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'synthetic tracker rollback'); END");
        try
        {
            var failed=await executor.ExecuteAsync(request,f.Context(),default);
            Check.True(failed.Prepared is null);
            Check.Equal(LocalPotionStatus.PersistenceFailure,((LocalPotionOutcome)failed.Outcome!).Result);
        }
        finally{f.Sql("DROP TRIGGER fail_tracker");}
        Check.Equal(facts,await f.ReadFactsAsync());
        var applied=await executor.ExecuteAsync(request,f.Context(),default);
        using(var prepared=applied.Prepared!)
        {
            Check.True(prepared is not null&&prepared.Commit() is null);
            var outcome=(LocalPotionOutcome)prepared!.Success.Outcome!;
            Check.Equal(LocalPotionStatus.Used,outcome.Result);
            f.Account=outcome.Account;f.Assets=outcome.Assets!;
        }
        Check.Equal(1u,LocalItemRules.All(f.Assets).Single(row=>row.InstanceId==source.InstanceId).Count);
        await f.Reconnect(Guid.NewGuid());
        var saved=f.Account.Selected!.Gameplay;
        Check.Equal(item,saved.WisdomBuffPotion!.SourceTemplate);
        Check.Equal(seconds+1800,saved.WisdomBuffPotion.ResetAt);
        Check.Equal(now+10000,saved.PotionCooldowns["group:800"]);
        Check.Equal((byte)5,LocalWisdomBuffPotionRules.Remaining(saved,seconds+1799));
        Check.Equal((byte)0,LocalWisdomBuffPotionRules.Remaining(saved,seconds+1800));
        Check.Throws<InvalidDataException>(()=>LocalPotionRules.Plan(f.Account,f.Assets,request,definition,now+10000,towns:towns));
        var admitted=f.Account.Selected!;
        Check.True(LocalWisdomBuffPotionRules.Admit(admitted,LocalWisdomRules.Dungeon,false,seconds,false).Debit is null);
        for(byte before=5;before>0;before--)
        {
            var step=LocalWisdomBuffPotionRules.Admit(admitted,LocalWisdomRules.Dungeon,true,seconds+1799,true);
            Check.Equal(item,step.Debit!.SourceTemplate);
            Check.Equal(before,step.Debit.Before);
            Check.Equal((byte)(before-1),step.Debit.After);
            admitted=step.Character;
        }
        Check.True(LocalWisdomBuffPotionRules.Admit(admitted,LocalWisdomRules.Dungeon,true,seconds+1799,false).Debit is null);
        var refreshed=LocalPotionRules.Plan(f.Account,f.Assets,request,definition,now+1800000,towns:towns);
        Check.Equal(seconds+3600,refreshed.Character.Gameplay.WisdomBuffPotion!.ResetAt);
        Check.True(LocalItemRules.All(refreshed.Assets).All(row=>row.InstanceId!=source.InstanceId));
    }
}
