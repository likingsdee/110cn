using System.Collections.Immutable;
using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class CargoTransportTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Cargo transport native549 route and independent wire vectors",Routes);
        yield return("Cargo transport preserves equipment UID core detail and consumes the resource quantity atomically",Rules);
        yield return("Cargo transport rejects full cargo locked forbidden mismatched and insufficient sources",Rejects);
        yield return("Cargo transport daily and shared cooldown facts commit with the equipment transfer",Usage);
        yield return("Cargo transport reports material shortage only for absent or insufficient stones",FailureMessages);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Cargo transport MySQL complete transfer rollback stale owner replay and reconnect",Storage);
        yield return("Cargo transport parsed purchased stone bound epic completes same-account character vault round trip",CargoTransportRoundTripTests.Run);
    }
    private static Task Routes()
    {
        var module=typeof(LocalAssetsModule).Assembly.GetType("Serve100.Host.LocalCargoTransportModule");
        Check.True(module is not null);
        var routes=(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>>)module!.GetMethod("Routes")!.Invoke(null,new object?[]{null})!;
        Check.Equal(1,routes.Count(route=>route.Key.Opcode==549));
        var parsed=LocalCargoTransportPackets.Read(Convert.FromHexString("410009000000000000"));
        Check.Equal((ushort)65,parsed.StoneSlot);Check.Equal((ushort)9,parsed.EquipmentSlot);Check.True(!parsed.Creature);
        Check.Bytes(Convert.FromHexString("01410009000400020000"),LocalCargoTransportPackets.Accepted(65,9,4,2));
        Check.Bytes([0,4,0],LocalCargoTransportPackets.Rejected(4));
        foreach(int length in new[]{0,1,4,8,10})Check.Throws<ProtocolException>(()=>LocalCargoTransportPackets.Read(new byte[length]));
        Check.Throws<ProtocolException>(()=>LocalCargoTransportPackets.Accepted(65,9,65536,0));
        return Task.CompletedTask;
    }
    internal sealed class Catalog:ILocalCargoTransportCatalog
    {
        internal readonly LocalItemTemplate Stone=new(400,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,new('A',64));
        internal readonly LocalItemTemplate Target=new(500,LocalItemKind.Equipment,9,64,14,1,50,20,ushort.MaxValue,new('B',64)){WornSlotIsNative=true};
        internal int DailyLimit=-1;internal uint Cooldown;internal bool SourceAvailable=true;
        public LocalCargoTransportSource? Source(uint id)=>id==400&&SourceAvailable?new(Stone,1,[],true,true){DailyLimit=DailyLimit,CooldownMilliseconds=Cooldown}:null;
        public LocalCargoTransportEquipment? Equipment(uint id)=>id==500?new(id,Target.ResourceHash,"coat",4,20,false,false,false):null;
        public LocalCargoTransportDefinition? Definition(int type)=>type==1?new(1,new('C',64),[new(1,100,2)],
            ImmutableDictionary<byte,uint>.Empty.Add(4,3),ImmutableHashSet.Create("coat"),[],[],[],true,true):null;
    }
    private static (LocalAccountSnapshot Account,LocalAssetsSnapshot Assets,Catalog Catalog) Seed()
    {
        var (account,empty)=AvatarServiceTestSeed.Empty();var catalog=new Catalog();
        var assets=LocalAssetsRules.PlanGrant(account,empty,LocalGiftBoxRules.Grant(catalog.Stone,10,DateTimeOffset.UtcNow),
            LocalGiftBoxRules.Grant(catalog.Target,1,DateTimeOffset.UtcNow));
        assets=LocalItemRules.WithItems(assets,LocalItemRules.All(assets).Select(row=>row with {InstanceId=Guid.NewGuid(),
            Slot=row.Template.TemplateId==400?(ushort)65:(ushort)9}));
        var target=LocalItemRules.All(assets).Single(row=>row.Template.TemplateId==500);
        byte[] raw=target.Raw119.ToArray();raw[10]=12;raw[87]=5;raw[13]=1;
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(14),700);
        target=target with {Attributes=target.Attributes with {Reinforcement=12,Forge=5,Binding=1,Enchantment=700},
            Raw119=raw.ToImmutableArray(),Detail=[1,2,3,4,5]};
        assets=LocalItemRules.WithItems(assets,LocalItemRules.All(assets).Select(row=>row.InstanceId==target.InstanceId?target:row))
            with {AccountCargoCapacity=2,Gold=12345,Cera=678};
        account=account with {Cera=assets.Cera};
        return(account,assets,catalog);
    }
    private static Task Rules()
    {
        var (account,before,catalog)=Seed();var request=new LocalCargoTransportCommand(1,65,9);
        var target=LocalItemRules.All(before).Single(row=>row.Slot==9);
        var plan=LocalCargoTransportRules.Plan(account,before,request,catalog,DateTimeOffset.UtcNow,Guid.NewGuid());
        var moved=LocalItemRules.All(plan.Assets).Single(row=>row.InstanceId==target.InstanceId);
        Check.True(LocalItemRules.Same(target,moved with {Location=target.Location,Slot=target.Slot}));
        Check.Equal((byte)12,moved.Location);Check.Equal((ushort)0,moved.Slot);Check.Equal(6u,plan.Consumed);Check.Equal(4u,plan.Remaining);
        Check.Equal(4u,LocalItemRules.All(plan.Assets).Single(row=>row.Template.TemplateId==400).Count);
        Check.Equal(before.Gold,plan.Assets.Gold);Check.Equal(before.Cera,plan.Assets.Cera);
        Check.Equal(1,plan.Assets.Receipts.Count);LocalCargoTransportRules.ValidatePlan(account,before,plan);
        Check.Throws<InvalidDataException>(()=>LocalCargoTransportRules.ValidatePlan(account,before,plan with {Assets=plan.Assets with {Gold=0}}));
        Check.Throws<InvalidDataException>(()=>LocalCargoTransportRules.ValidatePlan(account,before,plan with {Remaining=5}));
        var large=LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(row=>row.InstanceId==target.InstanceId
            ?row with {Detail=ImmutableArray.CreateRange(new byte[65536])}:row));
        var intact=LocalCargoTransportRules.Plan(account,large,request,catalog,DateTimeOffset.UtcNow,Guid.NewGuid());
        Check.Equal(65536,LocalItemRules.All(intact.Assets).Single(row=>row.InstanceId==target.InstanceId).Detail.Length);
        LocalCargoTransportRules.ValidatePlan(account,large,intact);
        return Task.CompletedTask;
    }
    private static Task Rejects()
    {
        var (account,before,catalog)=Seed();var request=new LocalCargoTransportCommand(2,65,9);
        void Rejected(LocalAssetsSnapshot assets,byte error,LocalCargoTransportCommand? command=null)
        {
            try{LocalCargoTransportRules.Plan(account,assets,command??request,catalog,DateTimeOffset.UtcNow,Guid.NewGuid());throw new InvalidOperationException("Expected cargo transport rejection");}
            catch(LocalCargoTransportException ex){Check.Equal(error,ex.Error);}
        }
        Rejected(before with {AccountCargoCapacity=0},4);
        var blocker=LocalItemRules.All(before).Single(row=>row.Slot==9) with {InstanceId=Guid.NewGuid(),Location=12,Slot=0};
        Rejected(LocalItemRules.WithItems(before,LocalItemRules.All(before).Append(blocker)) with {AccountCargoCapacity=1},4);
        foreach(var attrs in new[]{new LocalItemAttributes(1,1,Locked:true),new LocalItemAttributes(1,1){BanTransportStone=true}})
            Rejected(LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(row=>row.Slot==9?row with {Attributes=attrs}:row)),attrs.Locked?(byte)214:(byte)7);
        Rejected(LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(row=>row.Template.TemplateId==400?row with {Count=5}:row)),22);
        Rejected(before,7,request with {Creature=true});
        Rejected(before,7,request with {TargetCharacterSlot=1});
        Rejected(before,17,request with {EquipmentSlot=10});
        Rejected(before,22,request with {StoneSlot=66});
        return Task.CompletedTask;
    }
    private static Task Usage()
    {
        var (account,before,catalog)=Seed();catalog.DailyLimit=1;catalog.Cooldown=1000;
        var second=LocalItemRules.All(before).Single(row=>row.Template.TemplateId==500) with {InstanceId=Guid.NewGuid(),Slot=10};
        before=LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(row=>row.Template.TemplateId==400?row with {Count=20}:row).Append(second));
        var now=DateTimeOffset.UtcNow;var plan=LocalCargoTransportRules.Plan(account,before,new(1,65,9),catalog,now,Guid.NewGuid());
        Check.Equal(1u,plan.Character.Gameplay.CargoTransportUses[400].Count);
        Check.Equal(now.ToUnixTimeMilliseconds()+1000,plan.Character.Gameplay.PotionCooldowns["item:400"]);
        LocalCargoTransportRules.ValidatePlan(account,before,plan);
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.ValidateGameplayPlan(account,before,plan.Character,plan.Assets));
        account=account with {Selected=plan.Character,Characters=[plan.Character]};
        try{LocalCargoTransportRules.Plan(account,plan.Assets,new(2,65,10),catalog,now.AddMilliseconds(500),Guid.NewGuid());throw new InvalidOperationException("Expected cooldown rejection");}
        catch(LocalCargoTransportException ex){Check.Equal((byte)7,ex.Error);}
        try{LocalCargoTransportRules.Plan(account,plan.Assets,new(2,65,10),catalog,now.AddSeconds(2),Guid.NewGuid());throw new InvalidOperationException("Expected daily rejection");}
        catch(LocalCargoTransportException ex){Check.Equal((byte)7,ex.Error);}
        var tomorrow=LocalCargoTransportRules.Plan(account,plan.Assets,new(3,65,10),catalog,now.AddDays(1),Guid.NewGuid());
        Check.Equal(1u,tomorrow.Character.Gameplay.CargoTransportUses[400].Count);Check.Equal((ushort)1,tomorrow.DestinationSlot);
        return Task.CompletedTask;
    }
    private sealed class SourceCatalog(Catalog inner,LocalCargoTransportSource? source):ILocalCargoTransportCatalog
    {
        public LocalCargoTransportSource? Source(uint id)=>source;
        public LocalCargoTransportEquipment? Equipment(uint id)=>inner.Equipment(id);
        public LocalCargoTransportDefinition? Definition(int type)=>inner.Definition(type);
    }
    private static Task FailureMessages()
    {
        var(account,before,catalog)=Seed();var now=DateTimeOffset.UtcNow;
        var stone=LocalItemRules.All(before).Single(row=>row.Template.TemplateId==400);
        void Reject(byte error,ILocalCargoTransportCatalog resource,LocalItemAsset? item=null,LocalAccountSnapshot? owner=null,ushort slot=65)
        {
            var assets=item is null?before:LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(row=>row.InstanceId==stone.InstanceId?item:row));
            try{LocalCargoTransportRules.Plan(owner??account,assets,new(1,slot,9),resource,now,Guid.NewGuid());throw new InvalidOperationException("Expected cargo rejection");}
            catch(LocalCargoTransportException ex){Check.Equal(error,ex.Error);Check.Bytes([0,error,0],LocalCargoTransportPackets.Rejected(ex.Error));}
            Check.Equal(10u,stone.Count);Check.Equal(0,before.Receipts.Count);
        }
        Reject(22,catalog,slot:66);Reject(22,catalog,stone with {Count=5});
        Reject(7,new SourceCatalog(catalog,null));
        Reject(7,new SourceCatalog(catalog,catalog.Source(400)! with {Template=catalog.Stone with {ResourceHash=new('D',64)}}));
        Reject(7,catalog,stone with {Attributes=stone.Attributes with {Locked=true}});
        var expiredTemplate=catalog.Stone with {PvfGiftItem=true,ResourceExpiration=now.AddSeconds(-1).ToUnixTimeSeconds()};
        var expiredRaw=stone.Raw119.ToArray();BinaryPrimitives.WriteInt32LittleEndian(expiredRaw.AsSpan(56),checked((int)expiredTemplate.ResourceExpiration!.Value));
        var expired=stone with {Template=expiredTemplate,Attributes=stone.Attributes with {ExpiresAt=expiredTemplate.ResourceExpiration},Raw119=expiredRaw.ToImmutableArray()};
        Reject(7,new SourceCatalog(catalog,catalog.Source(400)! with {Template=expiredTemplate}),expired);
        var large=stone with {Template=stone.Template with {StackLimit=uint.MaxValue},Count=70000};
        Reject(7,new SourceCatalog(catalog,catalog.Source(400)! with {Template=large.Template}),large);
        catalog.DailyLimit=1;
        LocalAccountSnapshot WithUses(ImmutableDictionary<uint,LocalCargoTransportUse> uses)
        {var character=account.Selected! with {Gameplay=account.Selected.Gameplay with {CargoTransportUses=uses}};return account with {Selected=character,Characters=[character]};}
        Reject(7,catalog,owner:WithUses(ImmutableDictionary<uint,LocalCargoTransportUse>.Empty.Add(400,new(-1,0))));
        Reject(7,catalog,owner:WithUses(ImmutableDictionary<uint,LocalCargoTransportUse>.Empty.Add(400,new(LocalProgressionRules.DayKey(now),1))));
        var full=Enumerable.Range(1,4096).Where(id=>id!=400).Append(5000).ToImmutableDictionary(id=>(uint)id,_=>new LocalCargoTransportUse(0,0));
        Reject(7,catalog,owner:WithUses(full));
        return Task.CompletedTask;
    }
    private static async Task Storage()
    {
        await using var fixture=await QuestCinematicTests.Fixture.CreateMySql();var catalog=new Catalog();
        await fixture.ExecuteMySqlAsync("UPDATE local_entry_accounts SET cargo_capacity=2");
        fixture.Assets=await fixture.AssetsStore.ReadAssetsAsync(fixture.Account,default);
        var grant=LocalAssetsRules.PlanGrant(fixture.Account,fixture.Assets,LocalGiftBoxRules.Grant(catalog.Stone,10,DateTimeOffset.UtcNow),
            LocalGiftBoxRules.Grant(catalog.Target,1,DateTimeOffset.UtcNow));
        using(var write=await fixture.AssetsStore.PrepareGameplayChangeAsync(fixture.Account,fixture.Assets,fixture.Account.Selected!,grant,default))
        {write.Commit();fixture.Account=write.ProposedAccount;fixture.Assets=write.ProposedAssets;}
        var before=fixture.Assets;var staleAccount=fixture.Account;var target=LocalItemRules.All(before).Single(row=>row.Template.TemplateId==500);
        var stone=LocalItemRules.All(before).Single(row=>row.Template.TemplateId==400);
        var request=new LocalCargoTransportCommand(10,stone.Slot,target.Slot);
        var plan=LocalCargoTransportRules.Plan(fixture.Account,before,request,catalog,DateTimeOffset.UtcNow,Guid.NewGuid());
        string facts=await fixture.ReadFactsAsync();
        await fixture.ExecuteMySqlAsync("CREATE TRIGGER reject_transport BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='transport rollback'");
        try{await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var write=await fixture.AssetsStore.PrepareCargoTransportAsync(fixture.Account,before,plan,default);write.Commit();});}
        finally{await fixture.ExecuteMySqlAsync("DROP TRIGGER reject_transport");}
        Check.Equal(facts,await fixture.ReadFactsAsync());
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var forged=await fixture.AssetsStore.PrepareCargoTransportAsync(fixture.Account,before,plan with {Assets=plan.Assets with {Gold=1}},default);});
        using(var write=await fixture.AssetsStore.PrepareCargoTransportAsync(fixture.Account,before,plan,default))
        {write.Commit();fixture.Account=write.ProposedAccount;fixture.Assets=write.ProposedAssets;}
        var after=fixture.Assets;
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var stale=await fixture.AssetsStore.PrepareCargoTransportAsync(staleAccount,before,plan,default);});
        await fixture.Reconnect(Guid.NewGuid());var cold=await fixture.ColdMySqlStoreAsync();
        var saved=await cold.ReadAssetsAsync(fixture.Account,default);
        var moved=LocalItemRules.All(saved).Single(row=>row.InstanceId==target.InstanceId);
        Check.Equal((byte)12,moved.Location);Check.Equal((ushort)0,moved.Slot);Check.Equal(4u,LocalItemRules.All(saved).Single(row=>row.InstanceId==stone.InstanceId).Count);
        Check.True(LocalItemRules.Same(target,moved with {Location=target.Location,Slot=target.Slot}));Check.Equal(after.Receipts.Count,saved.Receipts.Count);
    }
}
