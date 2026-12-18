using System.Collections.Immutable;
using Microsoft.Extensions.Configuration;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class BattlePassTests
{
    private static readonly LocalBattlePassDefinition Definition=new(new string('A',64),490705043,490705044,70289,
        Enumerable.Range(1,100).ToImmutableDictionary(i=>i,i=>ImmutableArray.Create(new LocalBattlePassReward(10,1,0),new LocalBattlePassReward(10,2,1))),
        Enumerable.Range(1,100).Select(i=>i==100?0:1000).ToImmutableArray())
        {Schedule=new(1,int.MaxValue)};
    private sealed class Items:ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id)=>id==10?new(10,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,new string('B',64)):null;
    }
    private sealed class Catalog:ILocalCommerceCatalog
    {
        public LocalCashOffer ResolveCash(LocalCharacter c,uint id)=>id switch
        {105659=>new(id,490705043,1,4900){BattlePass=new(Definition,false)},105660=>new(id,490705044,1,15900){BattlePass=new(Definition,true)},_=>throw new InvalidDataException()};
        public LocalNpcOffer ResolveNpc(LocalCharacter c,uint n,uint s,uint t)=>throw new InvalidDataException();
        public uint SalePrice(uint t)=>throw new InvalidDataException();
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint t,Random? r=null)=>throw new InvalidDataException();
        public void RequireNpc(LocalCharacter c,uint n)=>throw new InvalidDataException();
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Battle Pass native claim capture and info reward word boundaries",Wire);
        yield return("Battle Pass permanent config and explicit dated window survive reload",ConfiguredSeason);
        yield return("Battle Pass permanent season preserves claims through SQLite reconnect and calendar refresh",PermanentClaims);
        foreach(var test in BattlePassChannelTownTests.Cases())yield return test;
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Battle Pass account purchase dependency and complete MySQL rollback reconnect",Purchase);
        yield return("Battle Pass purchased mall codes survive reconnect without resetting unrelated products",PurchaseVisibility);
        yield return("Battle Pass reward account claim atomicity duplicate forged plan and reconnect",Claim);
        yield return("Battle Pass owner route publishes committed claim and retries state after send failure",Route);
        yield return("Battle Pass rejected claims show native text without changing rewards or disguising success",ClaimFailureFeedback);
        yield return("Battle Pass approved maximum bonus consumes one threshold atomically and keeps remainder",MaximumBonus);
        foreach(var test in BattlePassChannelTownTests.MySqlCases())yield return test;
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual100 Battle Pass SKU prices PVF level rewards and native template ownership",Actual);}
    private static Task ConfiguredSeason()
    {
        using var environment=new InputPreflightTests.IsolatedEnvironment();
        string root=Path.Combine(Program.Work,"battlepass-season-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root,"config"));
        File.Copy(Path.Combine(Program.Root,"config/server.json"),Path.Combine(root,"config/server.json"));
        File.Copy(Path.Combine(Program.Root,"config/local.example.json"),Path.Combine(root,"config/local.json"));
        var start=new DateTimeOffset(2026,11,11,0,0,0,TimeSpan.FromHours(8));
        var expected=LocalBattlePassSchedule.Permanent;
        for(int restart=0;restart<2;restart++)
        {
            using var effective=EffectiveConfiguration.Load(root);
            var schedule=effective.Settings.GetSection("Gameplay").Get<LocalEntryOptions>()!.BattlePassSchedule();
            Check.Equal(expected,schedule);
            Check.True(schedule.Active(start));Check.True(schedule.Active(start.AddYears(50)));
            Check.True(schedule.ActivityEndsAt is null);
        }
        // A custom deployment with neither date stays disabled; a partial pair
        // cannot silently inherit a rolling season or accept purchases.
        Check.Equal(LocalBattlePassSchedule.Disabled,new LocalEntryOptions().BattlePassSchedule());
        Check.Throws<InvalidOperationException>(()=>new LocalEntryOptions{BattlePassStartsAt=start}.BattlePassSchedule());
        Check.Throws<InvalidOperationException>(()=>new LocalEntryOptions{BattlePassEndsAt=start.AddDays(30)}.BattlePassSchedule());
        Check.Throws<InvalidOperationException>(()=>new LocalEntryOptions{BattlePassAlwaysOpen=true,BattlePassEndsAt=start}.BattlePassSchedule());
        var dated=new LocalEntryOptions{BattlePassStartsAt=start,BattlePassEndsAt=start.AddDays(30)}.BattlePassSchedule();
        Check.True(!dated.Active(start.AddSeconds(-1)));Check.True(dated.Active(start));
        Check.True(dated.Active(start.AddDays(30).AddSeconds(-1)));Check.True(!dated.Active(start.AddDays(30)));
        Check.Equal((uint)start.AddDays(30).ToUnixTimeSeconds(),dated.ActivityEndsAt!.Value);
        Check.Throws<InvalidDataException>(()=>(LocalBattlePassSchedule.Permanent with {EndsAt=123}).Validate());
        Check.Throws<InvalidDataException>(()=>new LocalBattlePassSchedule(1,(long)int.MaxValue+1).Validate());
        var wire=LocalFatePackets.EventVisibility108(new ushort[]{4171,2520},expected.ActivityEndsAt);
        Check.Equal(33,wire.Length);Check.Equal((byte)0,wire[^1]);
        Check.Equal((ushort)2520,System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(wire.AsSpan(17,2)));
        var boundary=new LocalBattlePassSchedule(1,int.MaxValue);
        Check.True(boundary.Active(DateTimeOffset.FromUnixTimeSeconds(int.MaxValue-1)));
        Check.True(!boundary.Active(DateTimeOffset.FromUnixTimeSeconds(int.MaxValue)));
        Check.True(expected.Active(DateTimeOffset.FromUnixTimeSeconds((long)int.MaxValue+1)));
        // Exercise the deployed merge chain, not only options constructed in memory.
        var legacy=System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(root,"config/server.json")))!;
        legacy["Gameplay"]!["BattlePassAlwaysOpen"]=false;
        legacy["Gameplay"]!["BattlePassStartsAt"]=start.ToString("O");
        legacy["Gameplay"]!["BattlePassEndsAt"]=start.AddDays(30).ToString("O");
        File.WriteAllText(Path.Combine(root,"config/server.json"),legacy.ToJsonString());
        File.WriteAllText(Path.Combine(root,"config/local.json"),
            """{"Gameplay":{"BattlePassAlwaysOpen":true,"BattlePassStartsAt":null,"BattlePassEndsAt":null}}""");
        LocalEntryOptions LoadOptions()
        {
            using var effective=EffectiveConfiguration.Load(root);
            return effective.Settings.GetSection("Gameplay").Get<LocalEntryOptions>()!;
        }
        var cleared=LoadOptions();Check.True(cleared.BattlePassStartsAt is null&&cleared.BattlePassEndsAt is null);
        Check.Equal(expected,cleared.BattlePassSchedule());
        const string prefix="SERVE100_NEXT_Gameplay__";
        Environment.SetEnvironmentVariable(prefix+"BattlePassStartsAt",start.ToString("O"));
        try { _=LoadOptions().BattlePassSchedule();throw new Exception("Residual environment date was accepted"); }
        catch(InvalidOperationException ex){Check.True(ex.Message.Contains("Permanent Battle Pass requires both date overrides to be absent",StringComparison.Ordinal));}
        Environment.SetEnvironmentVariable(prefix+"BattlePassAlwaysOpen","false");
        Environment.SetEnvironmentVariable(prefix+"BattlePassEndsAt",start.AddDays(30).ToString("O"));
        Check.Equal(dated,LoadOptions().BattlePassSchedule());
        foreach(string field in new[]{"BattlePassAlwaysOpen","BattlePassStartsAt","BattlePassEndsAt"})
            Environment.SetEnvironmentVariable(prefix+field,null);
        Check.Equal(expected,LoadOptions().BattlePassSchedule());
        return Task.CompletedTask;
    }
    private static async Task PermanentClaims()
    {
        await using var f=await QuestCinematicTests.Fixture.Create("battlepass-permanent");
        var definition=Definition with {Schedule=LocalBattlePassSchedule.Permanent};var items=new Items();
        var now=new DateTimeOffset(2026,11,11,12,0,0,TimeSpan.Zero);
        var request=new LocalBattlePassClaim(0,0,1);
        var plan=LocalBattlePassRules.Claim(f.Account,f.Assets,request,definition,items,now);
        using(var write=await f.Store.PrepareBattlePassClaimAsync(f.Account,f.Assets,plan,items,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var saved=f.Account.Premium.BattlePass;var uid=f.Assets.Items.Single().InstanceId;
        for(int login=0;login<2;login++)
        {
            await f.Reconnect(Guid.NewGuid());
            Check.Equal(saved,f.Account.Premium.BattlePass);Check.Equal(uid,f.Assets.Items.Single().InstanceId);
            Check.Equal(1U,f.Assets.Items.Single().Count);
            Check.Throws<InvalidDataException>(()=>LocalBattlePassRules.Claim(f.Account,f.Assets,request,definition,items,now.AddYears(50)));
        }
        var missions=BattlePassMissionTests.Definition() with {Schedule=LocalBattlePassSchedule.Permanent};
        var current=LocalBattlePassMissionRules.Refresh(saved,missions,now,new Random(1));
        current=LocalBattlePassMissionRules.Apply(current,missions,new(11,1),now);
        var restored=System.Text.Json.JsonSerializer.Deserialize<LocalBattlePassState>(System.Text.Json.JsonSerializer.Serialize(current))!;
        Check.Equal(current,LocalBattlePassMissionRules.Refresh(restored,missions,now,new Random(99)));
        foreach(var at in new[]{now.AddDays(1),now.AddDays(7),now.AddYears(50)})
        {
            var next=LocalBattlePassMissionRules.Refresh(restored,missions,at,new Random(2));
            LocalBattlePassMissionRules.Validate(next.MissionState);
            LocalBattlePassMissionRules.ValidateRefresh(restored,next,missions,at);
            Check.Equal(next,LocalBattlePassMissionRules.Refresh(next,missions,at,new Random(3)));
            Check.Equal(saved.Season,next.Season);Check.Equal(saved.Claims,next.Claims);
            Check.Equal(saved.Level,next.Level);Check.Equal(saved.Experience,next.Experience);
            Check.True(current.MissionState.Season.SequenceEqual(next.MissionState.Season));
        }
        Check.Throws<InvalidDataException>(()=>LocalBattlePassMissionRules.Validate(restored.MissionState with {DailyPeriod=long.MaxValue}));
        Check.Throws<InvalidDataException>(()=>LocalBattlePassMissionRules.Validate(restored.MissionState with {WeeklyPeriod=long.MaxValue}));
        Check.Throws<InvalidDataException>(()=>LocalBattlePassRules.Bind(saved,definition with {ResourceHash=new string('C',64)}));
        // Persist a post-2038 refresh through the actual SQLite prepared writer,
        // then reload the account and assets under a new owner twice.
        var future=now.AddYears(50);
        var refresh=LocalBattlePassMissionRules.PlanRefresh(f.Account,f.Assets,missions,future,false,new Random(7));
        using(var write=await f.Store.PrepareBattlePassMissionAsync(f.Account,f.Assets,refresh,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var futureSaved=f.Account.Premium.BattlePass;
        Check.True(futureSaved.MissionState.DailyPeriod>int.MaxValue&&futureSaved.MissionState.WeeklyPeriod>int.MaxValue);
        for(int login=0;login<2;login++)
        {
            await f.Reconnect(Guid.NewGuid());
            Check.Equal(futureSaved,f.Account.Premium.BattlePass);Check.Equal(futureSaved,f.Assets.Premium.BattlePass);
            LocalBattlePassMissionRules.Validate(f.Account.Premium.BattlePass.MissionState);
            Check.Equal(futureSaved,LocalBattlePassMissionRules.Refresh(f.Account.Premium.BattlePass,missions,future,new Random(99)));
            Check.True(LocalBattlePassRules.Claimed(f.Account.Premium.BattlePass,1,0));
            Check.Equal(uid,f.Assets.Items.Single().InstanceId);Check.Equal(1U,f.Assets.Items.Single().Count);
            Check.Throws<InvalidDataException>(()=>LocalBattlePassRules.Claim(f.Account,f.Assets,request,definition,items,future));
        }
    }
    private static async Task MaximumBonus()
    {
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();
        var definition=Definition with {MaximumBonus=new(10000,10,1,1964,1965)};
        var state=LocalBattlePassState.Empty with {Season=definition.ResourceHash,Level=100,Experience=25000};
        byte[] stateBytes=System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(state);
        await f.ExecuteMySqlAsync("INSERT INTO local_account_battle_pass(account,state_json) VALUES('local',0x"+Convert.ToHexString(stateBytes)+")");
        await f.Reconnect(Guid.NewGuid());var items=new Items();var request=new LocalBattlePassClaim(2,0,100);
        var plan=LocalBattlePassRules.Claim(f.Account,f.Assets,request,definition,items,DateTimeOffset.UtcNow);
        Check.Equal(15000,plan.Assets.Premium.BattlePass.Experience);
        Check.True(!plan.Assets.Premium.BattlePass.Advanced);Check.Equal(1U,plan.Assets.Items.Single().Count);
        Check.Throws<InvalidDataException>(()=>LocalBattlePassRules.ValidatePlan(f.Account,f.Assets,
            plan with {Assets=plan.Assets with {Premium=plan.Assets.Premium with {BattlePass=state with {Experience=5000}}}},items));
        string original=await f.ReadFactsAsync();
        await f.ExecuteMySqlAsync("CREATE TRIGGER fail_bonus BEFORE UPDATE ON local_account_battle_pass FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='bonus rollback'");
        try{using var failed=await f.AssetsStore.PrepareBattlePassClaimAsync(f.Account,f.Assets,plan,items,default);throw new InvalidOperationException("Expected rollback");}
        catch(LocalEntryPersistenceException){}
        Check.Equal(original,await f.ReadFactsAsync());await f.ExecuteMySqlAsync("DROP TRIGGER fail_bonus");
        for(int i=0;i<2;i++)
        {
            plan=LocalBattlePassRules.Claim(f.Account,f.Assets,request,definition,items,DateTimeOffset.UtcNow);
            using var write=await f.AssetsStore.PrepareBattlePassClaimAsync(f.Account,f.Assets,plan,items,default);
            write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;
        }
        await f.Reconnect(Guid.NewGuid());Check.Equal(5000,f.Assets.Premium.BattlePass.Experience);
        Check.Equal(2U,f.Assets.Items.Single().Count);
        Check.Throws<InvalidDataException>(()=>LocalBattlePassRules.Claim(f.Account,f.Assets,request,definition,items,DateTimeOffset.UtcNow));
    }
    private static Task Wire()
    {
        var start=new DateTimeOffset(2026,10,19,2,0,0,TimeSpan.FromHours(8));
        var schedule=new LocalBattlePassSchedule(start.ToUnixTimeSeconds(),start.AddDays(30).ToUnixTimeSeconds());
        schedule.Validate();Check.True(!schedule.Active(start.AddSeconds(-1)));Check.True(schedule.Active(start));
        Check.True(schedule.Active(start.AddDays(30).AddSeconds(-1)));Check.True(!schedule.Active(start.AddDays(30)));
        Check.Throws<InvalidDataException>(()=>new LocalBattlePassSchedule(123,123).Validate());
        Check.Throws<InvalidDataException>(()=>LocalBattlePassSchedule.Disabled.RequireActive(start));
        var eventBody=LocalFatePackets.EventVisibility108(new ushort[]{4171,2520},checked((uint)schedule.EndsAt));
        Check.Equal(83,eventBody.Length);Check.Equal((byte)1,eventBody[32]);
        Check.Bytes(new byte[]{0xD8,0x09},eventBody.AsSpan(33,2).ToArray());
        Check.Equal((uint)schedule.EndsAt,System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(eventBody.AsSpan(35,4)));
        Check.True(eventBody.AsSpan(39).ToArray().All(b=>b==0));
        Check.Throws<ProtocolException>(()=>LocalFatePackets.EventVisibility108(new ushort[]{4171},100));
        Check.Equal(((byte)0,(byte)0,1),LocalBattlePassPackets.ReadClaim(Convert.FromHexString("0000E69D00000000C8F4074501000001000000")));
        Check.Equal(((byte)1,(byte)0,1),LocalBattlePassPackets.ReadClaim(Convert.FromHexString("4031C8960000000000822C3100010001000000")));
        Check.Bytes(Convert.FromHexString("010000003200000000000000000000000000000000"),LocalBattlePassPackets.Info(true,50,0));
        Check.Throws<ProtocolException>(()=>LocalBattlePassPackets.ReadClaim(new byte[18]));
        Check.Throws<ProtocolException>(()=>LocalBattlePassPackets.ReadClaim(new byte[19]));
        var bits=new byte[28];bits[1]=128;bits[2]=1;bits[26]=8;
        var state=new LocalBattlePassState(new string('A',64),Claims:Convert.ToHexString(bits));
        Check.True(LocalBattlePassRules.Claimed(state,16,0));Check.True(LocalBattlePassRules.Claimed(state,17,0));
        Check.True(LocalBattlePassRules.Claimed(state,100,1));Check.True(!LocalBattlePassRules.Claimed(state,99,1));
        Check.Bytes(bits,LocalBattlePassPackets.Rewards(state.Claims));
        Check.Bytes(Convert.FromHexString("0002009112010092120100"),LocalBattlePassPackets.PurchasedCodes([70289,70290]));
        Check.Throws<ProtocolException>(()=>LocalBattlePassPackets.PurchasedCodes([70289,70289]));
        Check.Throws<ProtocolException>(()=>LocalBattlePassPackets.PurchasedCodes([0]));
        return Task.CompletedTask;
    }
    private static async Task<LocalCommerceOutcome> Buy(QuestCinematicTests.Fixture f,uint sku)
    {
        var executor=new LocalCommerceExecutor(f.AssetsStore,new Catalog(),new Items(),new FoundationExecutor());
        var effect=await executor.ExecuteAsync(new LocalCashBuyCommand(1,sku),f.Context(),default);
        using var prepared=effect.Prepared;var result=(LocalCommerceOutcome)(prepared?.Commit()??prepared?.Success??effect).Outcome!;
        if(result.Apply){f.Account=result.Account;f.Assets=result.Assets!;}return result;
    }
    private static async Task Purchase()
    {
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();
        await f.ExecuteMySqlAsync("UPDATE local_entry_accounts SET cera=100000");await f.Reconnect(Guid.NewGuid());
        string initial=await f.ReadFactsAsync();long balance=f.Assets.Cera;
        await f.ExecuteMySqlAsync("CREATE TRIGGER fail_pass BEFORE INSERT ON local_account_battle_pass FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='pass rollback'");
        Check.Equal(LocalCommerceStatus.PersistenceFailure,(await Buy(f,105659)).Result);Check.Equal(initial,await f.ReadFactsAsync());
        Check.Equal(balance,(await f.EntryStore.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default)).Cera);
        await f.ExecuteMySqlAsync("DROP TRIGGER fail_pass");
        Check.Equal(LocalCommerceStatus.CashBought,(await Buy(f,105659)).Result);Check.True(f.Account.Premium.BattlePass.Certificate);
        Check.Equal(balance-4900,f.Assets.Cera);Check.Equal(1,f.Account.Premium.BattlePass.Level);Check.True(f.Assets.Items.IsEmpty);
        Check.Equal(LocalCommerceStatus.Rejected,(await Buy(f,105659)).Result);
        await f.Reconnect(Guid.NewGuid());Check.True(f.Account.Premium.BattlePass.Advanced);
        Check.Equal(LocalCommerceStatus.CashBought,(await Buy(f,105660)).Result);Check.Equal(50,f.Account.Premium.BattlePass.Level);
        Check.Equal(balance-20800,f.Assets.Cera);Check.Equal(LocalCommerceStatus.Rejected,(await Buy(f,105660)).Result);
        Check.Equal(LocalCommerceStatus.Rejected,(await Buy(f,105659)).Result);
        var direct=LocalBattlePassRules.Buy(LocalAccountPremium.Empty,new Catalog().ResolveCash(f.Account.Selected!,105660));
        Check.True(direct.BattlePass.Deluxe&&!direct.BattlePass.Certificate);Check.Equal(50,direct.BattlePass.Level);
        Check.Throws<InvalidDataException>(()=>LocalBattlePassRules.Buy(direct,new Catalog().ResolveCash(f.Account.Selected!,105659)));
    }
    private sealed class VisibilityInner:IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
            =>ValueTask.FromResult(new RouteResult("VisibilityFixture"));
    }
    private static async Task PurchaseVisibility()
    {
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();
        await f.ExecuteMySqlAsync("UPDATE local_entry_accounts SET cera=100000");
        await using var session=new GameSession(8,new SetExecutor());
        await f.Reconnect(session.Id);await session.SubmitAsync(new SetState(f.Account,f.Assets));
        var key=new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,120);
        var handler=LocalBattlePassModule.Routes([new(key,new VisibilityInner())],()=>Definition).Single(r=>r.Key==key).Value;
        var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,120,1,[]),TransportKind.Game,PacketDirection.ClientToServer);
        var frames=new List<WirePacket>();bool fail=false;
        ValueTask Send(byte[] bytes,CancellationToken token)
        {
            var frame=PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient);
            if(fail&&frame.Opcode==68)throw new IOException("Visibility send failure");
            frames.Add(frame);return ValueTask.CompletedTask;
        }
        var context=new RouteContext(session,Send,(_,_)=>ValueTask.CompletedTask);
        await handler.HandleAsync(packet,context,default);Check.True(frames.All(p=>p.Opcode!=68));frames.Clear();
        Check.Equal(LocalCommerceStatus.CashBought,(await Buy(f,105659)).Result);
        await session.SubmitAsync(new SetState(f.Account,f.Assets));
        await handler.HandleAsync(packet,context,default);
        Check.Bytes(Convert.FromHexString("00010092120100"),frames.Single(p=>p.Opcode==68).Body);frames.Clear();
        await handler.HandleAsync(packet,context,default);Check.True(frames.All(p=>p.Opcode!=68));
        Check.Equal(LocalCommerceStatus.CashBought,(await Buy(f,105660)).Result);
        await session.SubmitAsync(new SetState(f.Account,f.Assets));frames.Clear();
        await handler.HandleAsync(packet,context,default);
        // Upgrade appends only the newly exhausted deluxe code.
        Check.Bytes(Convert.FromHexString("00010091120100"),frames.Single(p=>p.Opcode==68).Body);
        await using var reconnected=new GameSession(8,new SetExecutor());
        await f.Reconnect(reconnected.Id);await reconnected.SubmitAsync(new SetState(f.Account,f.Assets));
        var nextContext=new RouteContext(reconnected,Send,(_,_)=>ValueTask.CompletedTask);
        string facts=await f.ReadFactsAsync();frames.Clear();fail=true;
        await Check.ThrowsAsync<IOException>(async()=>await handler.HandleAsync(packet,nextContext,default));
        fail=false;await handler.HandleAsync(packet,nextContext,default);
        Check.Bytes(Convert.FromHexString("0002009112010092120100"),frames.Single(p=>p.Opcode==68).Body);
        Check.Equal(facts,await f.ReadFactsAsync());frames.Clear();
        await handler.HandleAsync(packet,nextContext,default);Check.True(frames.All(p=>p.Opcode!=68));
        Check.Equal(LocalCommerceStatus.Rejected,(await Buy(f,105660)).Result);Check.Equal(facts,await f.ReadFactsAsync());
    }
    private static async Task Claim()
    {
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();
        var items=new Items();
        // One remaining stack unit admits a single reward, but not two levels.
        // The rejected batch must not change the original items or claim bits.
        var premium=f.Assets.Premium with {BattlePass=LocalBattlePassState.Empty with {Season=Definition.ResourceHash,Level=2}};
        var template=items.Get(10)!;
        int slots=LocalItemRules.BagLastSlot(template,f.Assets)-template.FirstBagSlot+1;
        var positions=Enumerable.Range(template.FirstBagSlot,slots).Concat(Enumerable.Range(3,6));
        var almostFull=f.Assets with {Premium=premium,Items=positions.Select(slot=>
            new LocalItemAsset(Guid.NewGuid(),template,slot==65?999U:1000U,0,checked((ushort)slot),new(0,0),new byte[119].ToImmutableArray(),[])).ToImmutableArray()};
        var capacityAccount=f.Account with {Premium=premium};
        try{LocalBattlePassRules.Claim(capacityAccount,almostFull,new(1,0,2),Definition,items,DateTimeOffset.UtcNow);throw new InvalidOperationException("Expected batch capacity rejection");}
        catch(InvalidDataException ex){Check.Equal("Asset destination category is full",ex.Message);}
        Check.Equal(999U,almostFull.Items[0].Count);Check.True(!LocalBattlePassRules.Claimed(almostFull.Premium.BattlePass,1,0));
        var single=LocalBattlePassRules.Claim(capacityAccount,almostFull,new(0,0,1),Definition,items,DateTimeOffset.UtcNow);
        Check.Equal(1000U,single.Assets.Items.Single(i=>i.Slot==65).Count);
        var plan=LocalBattlePassRules.Claim(f.Account,f.Assets,new(0,0,1),Definition,items,DateTimeOffset.UtcNow);
        Check.Throws<InvalidDataException>(()=>LocalBattlePassRules.Claim(f.Account,f.Assets,new(0,1,1),Definition,items,DateTimeOffset.UtcNow));
        Check.Throws<InvalidDataException>(()=>LocalBattlePassRules.Claim(f.Account,f.Assets,new(0,0,2),Definition,items,DateTimeOffset.UtcNow));
        Check.Throws<InvalidDataException>(()=>LocalBattlePassRules.ValidatePlan(f.Account,f.Assets,plan with {Assets=plan.Assets with {Cera=plan.Assets.Cera+1}},items));
        string initial=await f.ReadFactsAsync();await f.ExecuteMySqlAsync("CREATE TRIGGER fail_pass_claim BEFORE INSERT ON local_account_battle_pass FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='claim rollback'");
        try{using var rejected=await f.AssetsStore.PrepareBattlePassClaimAsync(f.Account,f.Assets,plan,items,default);throw new InvalidOperationException("Expected rollback");}
        catch(LocalEntryPersistenceException){ }
        Check.Equal(initial,await f.ReadFactsAsync());await f.ExecuteMySqlAsync("DROP TRIGGER fail_pass_claim");
        using(var write=await f.AssetsStore.PrepareBattlePassClaimAsync(f.Account,f.Assets,plan,items,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        Check.Equal(1U,f.Assets.Items.Single().Count);Check.True(LocalBattlePassRules.Claimed(f.Account.Premium.BattlePass,1,0));
        var uid=f.Assets.Items.Single().InstanceId;await f.Reconnect(Guid.NewGuid());Check.Equal(uid,f.Assets.Items.Single().InstanceId);
        Check.Throws<InvalidDataException>(()=>LocalBattlePassRules.Claim(f.Account,f.Assets,new(1,0,1),Definition,items,DateTimeOffset.UtcNow));
        await f.ExecuteMySqlAsync("UPDATE local_entry_accounts SET cera=100000");await f.Reconnect(Guid.NewGuid());
        Check.Equal(LocalCommerceStatus.CashBought,(await Buy(f,105660)).Result);
        Check.Throws<InvalidDataException>(()=>LocalBattlePassRules.Claim(f.Account,f.Assets,new(2,1,50),Definition,items,DateTimeOffset.UtcNow));
        var all=LocalBattlePassRules.Claim(f.Account,f.Assets,new(1,1,50),Definition,items,DateTimeOffset.UtcNow);
        using(var write=await f.AssetsStore.PrepareBattlePassClaimAsync(f.Account,f.Assets,all,items,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        Check.Equal(150U,f.Assets.Items.Single().Count);
        Check.True(Enumerable.Range(1,50).All(level=>LocalBattlePassRules.Claimed(f.Account.Premium.BattlePass,level,0)
            &&LocalBattlePassRules.Claimed(f.Account.Premium.BattlePass,level,1)));
        await f.Reconnect(Guid.NewGuid());
        Check.Throws<InvalidDataException>(()=>LocalBattlePassRules.Claim(f.Account,f.Assets,new(1,1,50),Definition,items,DateTimeOffset.UtcNow));
    }
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalCommerceCatalog(resources);catalog.Prepare();var pass=catalog.BattlePass!;
        Check.True(pass is not null);Check.Equal(100,pass!.Experience.Length);Check.Equal(1000,pass.Experience[0]);Check.Equal(100,pass.Rewards.Count);
        Check.Equal(84,pass.Missions.Count);Check.Equal(121,pass.DailyMissionRows.Length);
        Check.Equal(18,pass.WeeklyMissionRows.Length);Check.Equal(30,pass.SeasonMissionIds.Length);
        Check.Equal(1,pass.WeeklyMissionRows.Count(row=>row.Distinct().Count()!=6));
        var c=new LocalCharacter(1,0,"pass",0,1,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"");
        Check.Equal(4900U,catalog.ResolveCash(c,105659).Cera);Check.Equal(15900U,catalog.ResolveCash(c,105660).Cera);
        Check.True(!catalog.TemplateIds.Contains(pass.Certificate)&&!catalog.TemplateIds.Contains(pass.Package));
        Check.True(catalog.BattlePassRewardTemplates.Any(t=>t.TemplateId==490709465));
        Check.True(pass.Rewards.Values.SelectMany(r=>r).Select(r=>r.Template).Append(pass.MaximumBonus!.Template).Distinct().Order()
            .SequenceEqual(catalog.BattlePassRewardTemplates.Select(t=>t.TemplateId).Order()));
        foreach(uint id in new uint[]{490709500,490709501,490709502,490709516,490709517,490709518,490709549})
        {
            var reward=catalog.BattlePassRewardTemplates.Single(t=>t.TemplateId==id);
            Check.Equal(LocalItemKind.Stackable,reward.Kind);Check.Equal((ushort)65,reward.FirstBagSlot);
            Check.Equal(new DateTimeOffset(2030,1,13,6,0,0,TimeSpan.FromHours(8)).ToUnixTimeSeconds(),reward.ResourceExpiration!.Value);
        }
        var index=resources.ReadIndex("stackable",1024*1024);
        foreach(uint id in new uint[]{490709500,490709516})
        {
            string path=index.Entries[id],text=resources.ReadText(path,1024*1024),hash=resources.Probe(path).Sha256;
            // The reinforcement ticket also supports ordinary acquisition;
            // the other reward still requires its Battle Pass owner.
            if(id==490709500)Check.Equal(id,LocalPvfGiftItemTemplates.Parse(id,false,text,hash).TemplateId);
            else Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(id,false,text,hash));
            Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(id,false,text+"\n[unknown instance attribute]\n1\n",hash,battlePassSource:true));
        }
        return Task.CompletedTask;
    }
    private sealed record SetState(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):SessionCommand;
    private sealed record StateOutcome(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {
        public string Status=>"fixture";
        public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];
    }
    private sealed class SetExecutor:ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            var set=(SetState)command;
            return ValueTask.FromResult(new CommandEffect("fixture",new StateOutcome(set.Account,set.Assets)));
        }
    }
    private static async Task Route()
    {
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();
        await using var session=new GameSession(8,new LocalBattlePassExecutor(f.AssetsStore,Definition,new Items(),new SetExecutor()));
        await f.Reconnect(session.Id);await session.SubmitAsync(new SetState(f.Account,f.Assets));
        var handler=LocalBattlePassModule.Routes([],()=>Definition).Single(r=>r.Key.Opcode==1768).Value;
        var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,1768,1,
            Convert.FromHexString("0000E69D00000000C8F4074501000001000000")),TransportKind.Game,PacketDirection.ClientToServer);
        var frames=new List<WirePacket>();bool fail=true;
        ValueTask Send(byte[] bytes,CancellationToken token)
        {
            if(fail)throw new IOException("Committed claim send failure");
            frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;
        }
        var context=new RouteContext(session,Send,(_,_)=>ValueTask.CompletedTask);
        try{await handler.HandleAsync(packet,context,default);throw new InvalidOperationException("Expected send failure");}
        catch(IOException){ }
        Check.True(LocalBattlePassRules.Claimed(session.Snapshot.Get<LocalAccountSnapshot>()!.Premium.BattlePass,1,0));
        fail=false;await handler.HandleAsync(packet,context,default);
        Check.True(frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{1768,488,1850,1852}));
        Check.Bytes(new byte[]{0,0,0},frames[0].Body);Check.Equal((byte)1,frames[3].Body[0]);
        // The first rejected retry populated the projection cache. A subsequent
        // rejection must still restore the native claim buttons, without grants.
        frames.Clear();
        var allPacket=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,1768,2,
            Convert.FromHexString("4031C8960000000000822C3100010001000000")),TransportKind.Game,PacketDirection.ClientToServer);
        await handler.HandleAsync(allPacket,context,default);
        Check.True(frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{1768,488,1850,1852}));
        Check.Bytes(new byte[]{0,0,0},frames[0].Body);Check.Equal((byte)1,frames[3].Body[0]);
        await f.Reconnect(Guid.NewGuid());Check.Equal(1U,f.Assets.Items.Single().Count);
    }

    private sealed class FeedbackExecutor:ICommandExecutor
    {
        public string Status="Rejected";
        public string? Reason;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            if(command is SetState set)return ValueTask.FromResult(new CommandEffect("fixture",new StateOutcome(set.Account,set.Assets)));
            return ValueTask.FromResult(new CommandEffect("LocalBattlePass",new LocalBattlePassOutcome(Status,
                context.Snapshot.Get<LocalAccountSnapshot>()!,context.Snapshot.Get<LocalAssetsSnapshot>(),Reason)));
        }
    }
    private static async Task ClaimFailureFeedback()
    {
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();
        var executor=new FeedbackExecutor();
        await using var session=new GameSession(8,executor);
        await f.Reconnect(session.Id);await session.SubmitAsync(new SetState(f.Account,f.Assets));
        var handler=LocalBattlePassModule.Routes([],()=>Definition).Single(r=>r.Key.Opcode==1768).Value;
        var frames=new List<WirePacket>();var context=new RouteContext(session,(bytes,_)=>
        {frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        var body=Convert.FromHexString("4031C8960000000000822C3100010001000000");
        WirePacket Packet(byte[] data)=>PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,1768,3,data),TransportKind.Game,PacketDirection.ClientToServer);
        string original=await f.ReadFactsAsync();
        foreach(var (reason,text) in new[]{
            ("Asset destination category is full","物品栏对应分类空间不足，请整理背包后再领取。"),
            ("Battle Pass reward qualification is not met","尚未达到奖励等级，或未获得对应的高级探险家资格。"),
            ("Battle Pass reward already claimed or absent","奖励已经领取，或当前没有可领取的奖励。"),
            ("Carried inventory weight would exceed the character limit","领取后会超过角色负重上限。"),
            ("Commit rolled back","保存失败，本次领取已回滚。"),
            ("PrepareWrite","奖励保存失败，请稍后再试。"),
            ("Explicit server rejection","暂时无法领取该奖励。")})
        {
            executor.Reason=reason;executor.Status=reason is "Commit rolled back" or "PrepareWrite"?"PersistenceFailure":"Rejected";frames.Clear();
            var result=await handler.HandleAsync(Packet(body),context,default);Check.Equal(reason,result.Detail);
            Check.True(frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{1768,488,1850,1852}));
            var notice=frames[1];Check.Equal((byte)0,notice.Class);Check.Equal((byte)0,notice.Body[0]);
            Check.Equal(notice.Body.Length-5,(int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(notice.Body.AsSpan(1)));
            Check.Equal("探险记领奖失败："+text,System.Text.Encoding.GetEncoding(936).GetString(notice.Body,5,notice.Body.Length-5));
            Check.Equal(original,await f.ReadFactsAsync());Check.True(!LocalBattlePassRules.Claimed(session.Snapshot.Get<LocalAccountSnapshot>()!.Premium.BattlePass,1,0));
        }
        frames.Clear();await handler.HandleAsync(Packet([]),context,default);
        Check.True(frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{1768,488}));
        executor.Status="Claimed";executor.Reason=null;frames.Clear();await handler.HandleAsync(Packet(body),context,default);
        Check.True(frames.All(p=>p.Opcode!=488));Check.Bytes(new byte[]{1},frames.Single(p=>p.Opcode==1768).Body);
        executor.Status="LeaseLost";frames.Clear();
        try{await handler.HandleAsync(Packet(body),context,default);throw new InvalidOperationException("Expected retired owner");}
        catch(ProtocolException){}
        Check.Equal(0,frames.Count);
        Check.Bytes(Convert.FromHexString("0004000000B4EDCEF3"),LocalServerNoticePackets.Announcement("错误"));
        Check.Throws<ProtocolException>(()=>LocalServerNoticePackets.Announcement("x\0y"));
        Check.Throws<ProtocolException>(()=>LocalServerNoticePackets.Announcement(new string('x',513)));
    }
}
