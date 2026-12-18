using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;
using Serve100.Infrastructure.Resources;
namespace Serve100.Tests;
internal static class HpMpRecoveryTests
{
    private sealed class Catalog:ILocalCommerceCatalog
    {
        public LocalCashOffer ResolveCash(LocalCharacter c,uint id)=>id==100537?Offer():throw new InvalidDataException();
        public LocalNpcOffer ResolveNpc(LocalCharacter c,uint n,uint s,uint t)=>throw new InvalidDataException();
        public uint SalePrice(uint t)=>throw new InvalidDataException();
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint t,Random? r=null)=>throw new InvalidDataException();
        public void RequireNpc(LocalCharacter c,uint n)=>throw new InvalidDataException();
    }
    private static LocalCashOffer Offer()=>new(100537,2681929,1,160){Premium=new(104,604800,LocalHpMpRecoveryService.SourceHash)};
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("HPMP recovery native report and exact effect owner boundaries",Rules);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("HPMP purchase recovery SQL rollback complete proof and cold restore",Storage);
        yield return("HPMP committed send failure per-run replay and all snapshot projections",Handler);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual100 HPMP100537 source price160 slot4 and once-per-dungeon config",Actual);}
    private static byte[] Body(){var body=new byte[76];body[0]=1;body[2]=4;return body;}
    private static LocalDungeonState Run(LocalAccountSnapshot a)
    {
        var room=new LocalDungeonRoom(0,0,76126,[new(1,5,0)]);
        return new(a.OwnerGuid,a.Epoch,a.Selected!.Id,LocalDungeonPhase.Loading,2,[3u],
            new LocalDungeonDefinition(3,1,1,2,0,room)){RunId=Guid.NewGuid(),Room=room};
    }
    private static async Task<(QuestCinematicTests.Fixture F,DateTimeOffset Now)> Create()
    {
        var f=await QuestCinematicTests.Fixture.CreateMySql();
        try
        {
            var now=DateTimeOffset.UtcNow;
            var funded=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(Cera:1000));
            using(var w=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,funded,default))
            {w.Commit();f.Account=w.ProposedAccount;f.Assets=w.ProposedAssets;}
            var purchase=new LocalPremiumPurchase([new(100537,0,255,255)],now);var catalog=new Catalog();
            var next=LocalPremiumRules.Plan(f.Account,f.Assets,purchase,catalog);string facts=await f.ReadFactsAsync();
            await f.ExecuteMySqlAsync("""
                CREATE TRIGGER fail_recovery_purchase BEFORE INSERT ON local_account_character_services FOR EACH ROW
                BEGIN
                    IF NEW.slot=4 THEN
                        SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='recovery purchase';
                    END IF;
                END
                """);
            try
            {
                await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var w=await f.AssetsStore.PreparePremiumAsync(f.Account,f.Assets,next,purchase,catalog,default);w.Commit();});
                Check.Equal(facts,await f.ReadFactsAsync());
            }
            finally{await f.ExecuteMySqlAsync("DROP TRIGGER fail_recovery_purchase");}
            using(var w=await f.AssetsStore.PreparePremiumAsync(f.Account,f.Assets,next,purchase,catalog,default))
            {w.Commit();f.Account=w.ProposedAccount;f.Assets=w.ProposedAssets;}
            Check.Equal(840L,f.Assets.Cera);Check.Equal(now.AddDays(7).ToUnixTimeSeconds(),f.Account.Premium.Services.Slot4);
            Check.Equal(now.AddDays(14).ToUnixTimeSeconds(),LocalHpMpRecoveryService.Extend(f.Account.Premium,Offer().Premium!,now).Services.Slot4);
            return(f,now);
        }
        catch
        {
            await f.DisposeAsync();
            throw;
        }
    }
    private static Task Rules()
    {
        Check.True(LocalHpMpRecoveryPackets.IsOrdinaryReport(Body()));var other=Body();other[0]=4;
        Check.True(!LocalHpMpRecoveryPackets.IsOrdinaryReport(other));other=Body();other[2]=3;
        Check.True(!LocalHpMpRecoveryPackets.IsOrdinaryReport(other));
        foreach(var bad in new[]{Body()[..^1],[..Body(),(byte)0],Body().Select((x,i)=>i==4?(byte)1:x).ToArray()})
            Check.Throws<ProtocolException>(()=>LocalHpMpRecoveryPackets.IsOrdinaryReport(bad));
        var f=AvatarServiceTestSeed.Empty();
        var now=DateTimeOffset.UtcNow;
        var premium=LocalHpMpRecoveryService.Extend(f.Account.Premium,Offer().Premium!,now);
        f.Account=f.Account with {Premium=premium,Cera=840};
        f.Assets=f.Assets with {Premium=premium,Cera=840};
        var run=Run(f.Account);var plan=LocalHpMpRecoveryRules.Plan(f.Account,f.Assets,run,now);
        Check.Equal((uint)f.Account.Selected!.Stats.Get("hp_max"),plan.Character.Gameplay.Progression.Hp);
        Check.Equal((uint)f.Account.Selected.Stats.Get("mp_max"),plan.Character.Gameplay.Progression.Mp);
        Check.Equal(f.Account.Selected.Gameplay.CharacterServices,plan.Character.Gameplay.CharacterServices);
        foreach(var bad in new[]{run with {Phase=LocalDungeonPhase.Selecting},run with {RunId=Guid.Empty},run with {Epoch=run.Epoch+1},run with {DungeonCleared=true}})
            Check.Throws<InvalidDataException>(()=>LocalHpMpRecoveryRules.Plan(f.Account,f.Assets,bad,now));
        Check.Throws<InvalidDataException>(()=>LocalHpMpRecoveryRules.Plan(f.Account,f.Assets,run,now.AddDays(7)));
        var receipt=new LocalHpMpRecoveryReceipt(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected.Id,run.RunId);
        Check.Equal((byte)1,LocalHpMpRecoveryReceipt.Used(f.Account,run with {Phase=LocalDungeonPhase.Ready},receipt));
        Check.Equal((byte)0,LocalHpMpRecoveryReceipt.Used(f.Account,run with {Phase=LocalDungeonPhase.Idle},receipt));
        Check.Equal((byte)0,LocalHpMpRecoveryReceipt.Used(f.Account,Run(f.Account),receipt));
        Check.Throws<InvalidDataException>(()=>LocalPremiumRules.RequireOffer(Offer() with {Cera=200}));
        return Task.CompletedTask;
    }
    private static async Task Storage()
    {
        var(f,now)=await Create();await using var fixture=f;var c=f.Account.Selected!;
        await f.Save(c with {Gameplay=c.Gameplay with {Progression=c.Gameplay.Progression with {Hp=1,Mp=0}}});
        var plan=LocalHpMpRecoveryRules.Plan(f.Account,f.Assets,Run(f.Account),now);string facts=await f.ReadFactsAsync();
        using(var abort=await f.AssetsStore.PrepareHpMpRecoveryAsync(f.Account,f.Assets,plan,default)){}
        Check.Equal(facts,await f.ReadFactsAsync());
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var w=await f.AssetsStore.PrepareHpMpRecoveryAsync(f.Account,f.Assets,plan with {Assets=plan.Assets with {Cera=1}},default);});
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var w=await f.AssetsStore.PrepareHpMpRecoveryAsync(f.Account,f.Assets,plan with {Character=plan.Character with {Gameplay=plan.Character.Gameplay with {Progression=plan.Character.Gameplay.Progression with {Experience=999}}}},default);});
        await f.ExecuteMySqlAsync("""
            CREATE TRIGGER fail_recovery_use BEFORE UPDATE ON local_entry_characters FOR EACH ROW
                SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='recovery use'
            """);
        try
        {
            await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var w=await f.AssetsStore.PrepareHpMpRecoveryAsync(f.Account,f.Assets,plan,default);w.Commit();});
            Check.Equal(facts,await f.ReadFactsAsync());
        }
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER fail_recovery_use");}
        using(var w=await f.AssetsStore.PrepareHpMpRecoveryAsync(f.Account,f.Assets,plan,default))
        {w.Commit();f.Account=w.ProposedAccount;f.Assets=w.ProposedAssets;}
        Check.Equal(plan.Character.Gameplay.Progression,f.Account.Selected!.Gameplay.Progression);
        var unchanged=LocalHpMpRecoveryRules.Plan(f.Account,f.Assets,plan.Run,now);facts=await f.ReadFactsAsync();long revision=f.Assets.Revision;
        using(var w=await f.AssetsStore.PrepareHpMpRecoveryAsync(f.Account,f.Assets,unchanged,default)){w.Commit();Check.Equal(revision,w.ProposedAssets.Revision);}
        Check.Equal(facts,await f.ReadFactsAsync());var stale=f.Account;
        await f.Reconnect(Guid.NewGuid());Check.Equal(plan.Character.Gameplay.Progression,f.Account.Selected!.Gameplay.Progression);
        Check.Equal(now.AddDays(7).ToUnixTimeSeconds(),f.Account.Premium.Services.Slot4);
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{await f.AssetsStore.ReadAssetsAsync(stale,default);});
    }
    private sealed record Boot(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets,LocalDungeonState Run):IModuleOutcome
    {public string Status=>"Boot";public ImmutableArray<IModuleState> StateChanges=>[Account,Assets,Run];}
    private sealed class Bootstrap(QuestCinematicTests.Fixture f,ICommandExecutor inner):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            if(command is ObserveFrameCommand {Name:"RecoveryBoot"})return ValueTask.FromResult(new CommandEffect("Boot",new Boot(f.Account,f.Assets,Run(f.Account))));
            if(command is ObserveFrameCommand {Name:"RecoveryExit" or "RecoveryNext"} move)
            {
                var a=context.Snapshot.Get<LocalAccountSnapshot>()!;var r=context.Snapshot.Get<LocalDungeonState>()!;
                return ValueTask.FromResult(new CommandEffect("Boot",new Boot(a,context.Snapshot.Get<LocalAssetsSnapshot>()!,move.Name=="RecoveryExit"?r with {Phase=LocalDungeonPhase.Idle}:Run(a))));
            }
            return inner.ExecuteAsync(command,context,token);
        }
    }
    private static async Task Handler()
    {
        var(f,now)=await Create();await using var fixture=f;await using var owner=new GameSession(8,new Bootstrap(f,new LocalHpMpRecoveryExecutor(f.AssetsStore,new FoundationExecutor(),()=>now)));
        await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("RecoveryBoot"));
        bool fail=true;var frames=new List<WirePacket>();var context=new RouteContext(owner,(raw,_)=>
        {if(fail){fail=false;throw new IOException("committed send failure");}frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        var handler=LocalCharacterServiceModule.Routes(LocalHpMpModule.Routes(LocalSevenBuffModule.Routes())).Single().Value;
        WirePacket Packet(byte action=1)=>PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,897,1,Body().Select((x,i)=>i==0?action:x).ToArray()),TransportKind.Game,PacketDirection.ClientToServer);
        await Check.ThrowsAsync<IOException>(async()=>await handler.HandleAsync(Packet(),context,default));
        Check.True(owner.Snapshot.Get<LocalHpMpRecoveryReceipt>() is not null);string facts=await f.ReadFactsAsync();
        await handler.HandleAsync(Packet(),context,default);Check.Equal(facts,await f.ReadFactsAsync());Check.Equal(77,frames.Single().Body.Length);
        Check.Equal((byte)1,frames.Single().Body[49]);
        frames.Clear();await handler.HandleAsync(Packet(4),context,default);Check.Bytes([0,0,0,0],frames.Single().Body);Check.Equal(facts,await f.ReadFactsAsync());
        var a=owner.Snapshot.Get<LocalAccountSnapshot>()!;var r=owner.Snapshot.Get<LocalDungeonState>()!;var receipt=owner.Snapshot.Get<LocalHpMpRecoveryReceipt>();
        Check.Equal((byte)1,LocalCharacterServiceModule.Packet(a.Premium.Services,new(LocalProgressionRules.DayKey(now),Slot4:0),now.AddDays(1),LocalHpMpRecoveryReceipt.Used(a,r,receipt))[49]);
        await owner.SubmitAsync(new ObserveFrameCommand("RecoveryExit"));frames.Clear();await handler.HandleAsync(Packet(),context,default);Check.Bytes([0,0,0,0],frames.Single().Body);
        Check.Equal((byte)0,LocalHpMpRecoveryReceipt.Used(a,owner.Snapshot.Get<LocalDungeonState>(),receipt));
        await owner.SubmitAsync(new ObserveFrameCommand("RecoveryNext"));frames.Clear();await handler.HandleAsync(Packet(),context,default);Check.Equal((byte)1,frames.Single().Body[49]);
        Check.True(owner.Snapshot.Get<LocalHpMpRecoveryReceipt>()!.Run!=receipt!.Run);
    }
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalCommerceCatalog(provider);catalog.Prepare();
        var c=new LocalCharacter(1,0,"recovery",0,100,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"");
        var offer=catalog.ResolveCash(c,100537);LocalPremiumRules.RequireOffer(offer);Check.Equal(Offer(),offer);return Task.CompletedTask;
    }
}
