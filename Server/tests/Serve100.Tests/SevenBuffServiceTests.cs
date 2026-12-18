using System.Collections.Immutable;
using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;
using Serve100.Infrastructure.Resources;
namespace Serve100.Tests;
internal static class SevenBuffServiceTests
{
    private sealed class Catalog:ILocalCommerceCatalog
    {
        public LocalCashOffer ResolveCash(LocalCharacter c,uint id)=>id==100541?Offer():throw new InvalidDataException();
        public LocalNpcOffer ResolveNpc(LocalCharacter c,uint n,uint s,uint t)=>throw new InvalidDataException();
        public uint SalePrice(uint t)=>throw new InvalidDataException();
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint t,Random? r=null)=>throw new InvalidDataException();
        public void RequireNpc(LocalCharacter c,uint n)=>throw new InvalidDataException();
    }
    private static LocalCashOffer Offer()=>new(100541,2681933,1,200)
        {Premium=new(103,604800,LocalSevenBuffService.SourceHash)};
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Seven buffs native76 byte notification and authoritative entry quota boundaries",Rules);
        yield return("Seven buffs purchase and usage SQL rollback proof expiry and cold reconnect",Storage);
        yield return("Seven buffs committed send failure and per-run replay retain exactly one use",Handler);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual100 seven buff100541 source complete parameters payment and slot3",Actual);}
    private static byte[] Body(){var body=new byte[76];body[0]=1;body[2]=3;return body;}
    private static LocalDungeonState Run(LocalAccountSnapshot account)
    {
        var room=new LocalDungeonRoom(0,0,76126,[new(1,5,0)]);
        return new(account.OwnerGuid,account.Epoch,account.Selected!.Id,LocalDungeonPhase.Loading,2,[3u],
            new LocalDungeonDefinition(3,1,1,2,0,room)){RunId=Guid.NewGuid(),Room=room};
    }
    private static async Task<(QuestCinematicTests.Fixture F,DateTimeOffset Now)> Create()
    {
        var f=await QuestCinematicTests.Fixture.Create("seven-buff");var now=DateTimeOffset.UtcNow;
        var funded=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(Cera:1000));
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,funded,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var catalog=new Catalog();var purchase=new LocalPremiumPurchase([new(100541,0,255,255)],now);
        var planned=LocalPremiumRules.Plan(f.Account,f.Assets,purchase,catalog);string facts=f.Facts();
        f.Sql("CREATE TRIGGER fail_seven_purchase BEFORE INSERT ON local_account_character_services WHEN NEW.slot=3 BEGIN SELECT RAISE(ABORT,'seven purchase'); END");
        await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var w=await f.Store.PreparePremiumAsync(f.Account,f.Assets,planned,purchase,catalog,default);w.Commit();});
        Check.Equal(facts,f.Facts());f.Sql("DROP TRIGGER fail_seven_purchase");
        using(var write=await f.Store.PreparePremiumAsync(f.Account,f.Assets,planned,purchase,catalog,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        Check.Equal(800L,f.Assets.Cera);Check.Equal(now.AddDays(7).ToUnixTimeSeconds(),f.Account.Premium.Services.Slot3);
        return(f,now);
    }
    private static async Task Rules()
    {
        byte[] body=Body();LocalSevenBuffPackets.ReadApplied(body);
        var hpReport=Body();hpReport[2]=4;Check.True(!LocalSevenBuffPackets.ReadKnownReport(hpReport));
        hpReport[0]=4;Check.True(!LocalSevenBuffPackets.ReadKnownReport(hpReport));
        Check.Bytes([0,0,0,0],LocalSevenBuffPackets.Unsupported());
        foreach(var bad in new[]{body[..^1],[..body,(byte)0],body.Select((x,i)=>i==4?(byte)1:x).ToArray(),body.Select((x,i)=>i==2?(byte)4:x).ToArray()})
            Check.Throws<ProtocolException>(()=>LocalSevenBuffPackets.ReadApplied(bad));
        var(f,now)=await Create();var run=Run(f.Account);var plan=LocalSevenBuffRules.Plan(f.Account,f.Assets,run,now);
        Check.Equal((byte)1,plan.Character.Gameplay.CharacterServices.Slot3);Check.True(ReferenceEquals(f.Assets,plan.Assets));
        Check.Equal(f.Account.Selected!.Stats,plan.Character.Stats);
        Check.Equal((byte)1,LocalSevenBuffRules.Plan(f.Account,f.Assets,run with {Phase=LocalDungeonPhase.Ready},now).Character.Gameplay.CharacterServices.Slot3);
        // ch69 Weiyang special-lobby solo run keeps Account.Phase=Selected with non-null WeiyangEntry and must allow C897 seven-buff.
        var weiyangSoloAccount=f.Account with {Phase=LocalEntryPhase.Selected};
        var weiyangSoloRun=run with {WeiyangEntry=new LocalWeiyangRunEntry(null!,null!,0,now,"weiyang-solo"){ChannelEntrance=new LocalTownPoint(126,2,500,300,0)}};
        Check.Equal((byte)1,LocalSevenBuffRules.Plan(weiyangSoloAccount,f.Assets,weiyangSoloRun,now).Character.Gameplay.CharacterServices.Slot3);
        Check.Throws<InvalidDataException>(()=>LocalSevenBuffRules.Plan(weiyangSoloAccount,f.Assets,run,now));
        foreach(var bad in new[]{run with {Phase=LocalDungeonPhase.Selecting},run with {RunId=Guid.Empty},run with {Epoch=run.Epoch+1},run with {DungeonCleared=true}})
            Check.Throws<InvalidDataException>(()=>LocalSevenBuffRules.Plan(f.Account,f.Assets,bad,now));
        Check.Throws<InvalidDataException>(()=>LocalSevenBuffRules.Plan(f.Account,f.Assets,run,now.AddDays(7)));
        var exhausted=f.Account.Selected! with {Gameplay=f.Account.Selected!.Gameplay with {CharacterServices=new(LocalProgressionRules.DayKey(now),Slot3:10)}};
        Check.Throws<InvalidDataException>(()=>LocalCharacterServiceRules.Consume(f.Account,exhausted,3,10,now));
        Check.Equal((byte)1,LocalCharacterServiceRules.Consume(f.Account,exhausted,3,10,now.AddDays(1)).Slot3);
        Check.Throws<InvalidDataException>(()=>LocalPremiumRules.RequireOffer(Offer() with {Cera=160}));
    }
    private static async Task Storage()
    {
        var(f,now)=await Create();var run=Run(f.Account);var plan=LocalSevenBuffRules.Plan(f.Account,f.Assets,run,now);string facts=f.Facts();
        using(var abort=await f.Store.PrepareSevenBuffAsync(f.Account,f.Assets,plan,default)){}
        Check.Equal(facts,f.Facts());
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,plan.Character,plan.Assets,default);});
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var write=await f.Store.PrepareSevenBuffAsync(f.Account,f.Assets,plan with {Assets=plan.Assets with {Gold=1}},default);});
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var write=await f.Store.PrepareSevenBuffAsync(f.Account,f.Assets,plan with {Character=plan.Character with {Gameplay=plan.Character.Gameplay with {CharacterServices=plan.Character.Gameplay.CharacterServices with {Slot3=2}}}},default);});
        f.Sql("CREATE TRIGGER fail_seven_use BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'seven use'); END");
        await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var write=await f.Store.PrepareSevenBuffAsync(f.Account,f.Assets,plan,default);write.Commit();});
        Check.Equal(facts,f.Facts());f.Sql("DROP TRIGGER fail_seven_use");
        var stale=f.Account;var old=f.Assets;
        using(var write=await f.Store.PrepareSevenBuffAsync(f.Account,f.Assets,plan,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        Check.Equal(800L,f.Assets.Cera);Check.Equal(old.Gold,f.Assets.Gold);Check.True(LocalItemRules.All(old).SequenceEqual(LocalItemRules.All(f.Assets)));
        await f.Reconnect(Guid.NewGuid());Check.Equal((byte)1,f.Account.Selected!.Gameplay.CharacterServices.Slot3);
        Check.Equal(now.AddDays(7).ToUnixTimeSeconds(),f.Account.Premium.Services.Slot3);
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{await f.Store.ReadAssetsAsync(stale,default);});
    }
    private sealed record Boot(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets,LocalDungeonState Run):IModuleOutcome
    {public string Status=>"Boot";public ImmutableArray<IModuleState> StateChanges=>[Account,Assets,Run];}
    private sealed class Bootstrap(QuestCinematicTests.Fixture fixture,ICommandExecutor inner):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"SevenBoot"}?ValueTask.FromResult(new CommandEffect("SevenBoot",new Boot(fixture.Account,fixture.Assets,Run(fixture.Account))))
                :command is ObserveFrameCommand {Name:"SevenNextRun"}?ValueTask.FromResult(new CommandEffect("SevenNextRun",new Boot(context.Snapshot.Get<LocalAccountSnapshot>()!,context.Snapshot.Get<LocalAssetsSnapshot>()!,Run(context.Snapshot.Get<LocalAccountSnapshot>()!))))
                :inner.ExecuteAsync(command,context,token);
    }
    private static async Task Handler()
    {
        var(f,now)=await Create();await using var owner=new GameSession(8,new Bootstrap(f,new LocalSevenBuffExecutor(f.Store,new FoundationExecutor(),()=>now)));
        await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("SevenBoot"));
        bool fail=true;var frames=new List<WirePacket>();var context=new RouteContext(owner,(raw,_)=>
        {if(fail){fail=false;throw new IOException("committed send failure");}frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        var handler=LocalCharacterServiceModule.Routes(LocalSevenBuffModule.Routes()).Single().Value;
        WirePacket Packet(ushort seq)=>PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,897,seq,Body()),TransportKind.Game,PacketDirection.ClientToServer);
        await Check.ThrowsAsync<IOException>(async()=>await handler.HandleAsync(Packet(1),context,default));
        Check.Equal((byte)1,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.CharacterServices.Slot3);
        string facts=f.Facts();await handler.HandleAsync(Packet(2),context,default);Check.Equal(facts,f.Facts());
        Check.Equal((byte)1,frames.Single().Class);Check.Equal((ushort)897,frames.Single().Opcode);Check.Equal(77,frames.Single().Body.Length);
        Check.Equal((byte)1,frames.Single().Body[5+3*9+8]);
        await owner.SubmitAsync(new ObserveFrameCommand("SevenNextRun"));frames.Clear();await handler.HandleAsync(Packet(3),context,default);
        Check.Equal((byte)2,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.CharacterServices.Slot3);
        facts=f.Facts();
        foreach(byte action in new byte[]{1,4})
        {
            var hp=Body();hp[0]=action;hp[2]=4;frames.Clear();
            var request=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,897,4,hp),TransportKind.Game,PacketDirection.ClientToServer);
            await handler.HandleAsync(request,context,default);
            Check.Bytes([0,0,0,0],frames.Single().Body);Check.Equal(facts,f.Facts());
            Check.Equal((byte)2,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.CharacterServices.Slot3);
        }
    }
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalCommerceCatalog(provider);catalog.Prepare();
        var character=new LocalCharacter(1,0,"seven",0,100,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"");
        var offer=catalog.ResolveCash(character,100541);LocalPremiumRules.RequireOffer(offer);Check.Equal(Offer(),offer);
        Check.Equal(0u,LocalServerActivities.InactivePurchaseMileage(2,LocalServerActivities.Current.Where(id=>id!=266).ToImmutableArray()));return Task.CompletedTask;
    }
}
