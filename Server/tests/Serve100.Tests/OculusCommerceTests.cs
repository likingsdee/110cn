using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

// Formal admission and deaths use the real serial owner and isolated MySQL.
// Cross-floor permission probes below are pure loaded-scene vectors, not a
// claim that the native four-floor allocator or N1770 display has been tested.
internal static class OculusCommerceTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()=>[];
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Oculus rescued merchant guide and single purchases freeze full expiry fee and UID with SQL rollback replay and cold read",Purchases);
        yield return("Oculus rescued merchant purchases all six stat products with the exact wallet UID and weekly deletion deadline",StatPurchases);
        yield return("Oculus merchant formal rescue scene lifetime and native quadrant gates run before cached purchase replay",Permissions);
        yield return("Oculus merchant retained rescue survives one formal retreat continuation but not another admission or ended ritual",RetainedRescue);
        yield return("Oculus real TCP rejects unrescued buying then projects the committed Nayu recovery core and wallet without disconnect",NativePurchase);
    }

    private static readonly DateTimeOffset Boundary=new(2026,10,22,6,0,0,TimeSpan.FromHours(8));
    private static uint Item(ushort mode)=>mode==2?490015880U:10312870U;
    private static uint Npc(ushort mode)=>mode==2?400001123U:100000277U;
    private static uint Shop(ushort mode)=>mode==2?400000105U:100000075U;
    private static LocalNpcBuyCommand Buy(ushort mode,ushort sequence=801,uint count=2)=>new(sequence,Item(mode),count,Npc(mode),Shop(mode));
    internal static LocalDungeonState Run(OculusPartyTests.Fixture f)=>f.Owner.Snapshot.Get<LocalDungeonState>()!;
    private sealed class Items:ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id)=>id is 10312870 or 490015880
            ?new(id,LocalItemKind.Stackable,65,120,ushort.MaxValue,5,0,1,ushort.MaxValue,new('A',64))
                {PvfGiftItem=true,WeeklyDeletionDay=4}
            :PotionTests.OculusStatCases.Any(row=>row.Id==id)
                ?LocalPvfGiftItemTemplates.Parse(id,false,PotionTests.OculusStatText(id),PotionTests.Hash):null;
    }
    internal sealed class Clock:TimeProvider
    {
        public long Timestamp {get;set;}=1000;
        public override long TimestampFrequency=>1000;
        public override long GetTimestamp()=>Timestamp;
    }
    private sealed class TownProbe:ILocalCommerceCatalog
    {
        public int Calls {get;private set;}
        public LocalNpcOffer ResolveNpc(LocalCharacter character,uint npc,uint shop,uint template)
        {Calls++;return new(template,1,false);}
        public void RequireSale(LocalCharacter character,uint npc,uint shop)=>Calls++;
        public void RequireNpc(LocalCharacter character,uint npc)=>Calls++;
        public LocalCashOffer ResolveCash(LocalCharacter character,uint commodity)=>throw new InvalidDataException("No cash fixture");
        public uint SalePrice(uint template)=>0;
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint template,Random? random=null)=>throw new InvalidDataException("No disassembly fixture");
    }
    internal sealed record Fixture(OculusPartyTests.Fixture Inner,Clock Clock,Func<LocalCommerceExecutor> Executor):IAsyncDisposable
    {public LocalCommerceExecutor Commerce=>Executor();public ValueTask DisposeAsync()=>Inner.DisposeAsync();}

    internal sealed class RepairOffers(ILocalCommerceCatalog inner):ILocalCommerceCatalog
    {
        public void RequireDungeonShop(LocalCharacter c,LocalDungeonDefinition d,LocalDungeonRoom r,uint npc,uint shop)=>inner.RequireDungeonShop(c,d,r,npc,shop);
        public LocalNpcOffer ResolveDungeonNpc(LocalCharacter c,LocalDungeonDefinition d,LocalDungeonRoom r,uint npc,uint shop,uint item)=>inner.ResolveDungeonNpc(c,d,r,npc,shop,item);
        public LocalEquipmentRepairDefinition? FindRepair(uint id)=>new EquipmentRepairTests.Catalog().FindRepair(id);
        public void RequireRepair(LocalCharacter c,uint context)=>throw new InvalidDataException("No ordinary town repair in the Oculus fixture");
        public LocalNpcOffer ResolveNpc(LocalCharacter c,uint npc,uint shop,uint item)=>inner.ResolveNpc(c,npc,shop,item);
        public LocalCashOffer ResolveCash(LocalCharacter c,uint item)=>inner.ResolveCash(c,item);
        public uint SalePrice(uint item)=>inner.SalePrice(item);
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint item,Random? random=null)=>inner.DisassemblyRewards(item,random);
        public void RequireNpc(LocalCharacter c,uint npc)=>inner.RequireNpc(c,npc);
    }

    internal static async Task<Fixture> Create(ushort mode=2,bool network=false,bool damagedEquipment=false,bool mySql=false)
    {
        var clock=new Clock();
        var f=await OculusPartyTests.Fixture.Create(network:network,admission:true,sceneRooms:true,delegatedCombat:true,
            monotonicClock:clock,gold:50000,commerce:network,mySql:mySql);
        try
        {
            f.Clock=Boundary.AddSeconds(-1);
            f.Catalog.Modes=f.Catalog.Modes.Select(value=>
            {
                // One named rescue source and another room in that quadrant.
                // The four coordinates only exercise declared scene identity.
                ImmutableArray<LocalDungeonRoom> rooms=[new(0,0,100,[new(71,100,0),new(70,100,2)],1),
                    new(1,0,104,[new(72,100,0)],4),new(5,0,101,[new(73,100,0)],0),new(5,3,103,[new(50,100,3)],0)];
                var definition=value.Dungeon with {Start=rooms[0],Rooms=rooms};
                return value with {Dungeon=definition,Rules=value.Rules with {ShopNpcId=Npc(value.Mode),Kaiju=[new(70,0),new(80,0)]}};
            }).ToImmutableArray();
            LocalCommerceExecutor? commerce=null;
            var resources=OculusCommerceResourceTests.Fixture();resources.Prepare();
            ILocalCommerceCatalog offers=damagedEquipment?new RepairOffers(resources):resources;
            f.WrapGameplay=inner=>commerce=new(f.AssetsStore,offers,new Items(),inner,clock:()=>f.Clock,oculus:f.Catalog,timeProvider:clock);
            if(damagedEquipment)
            {
                var seedOwner=await f.EnterOwner();var account=f.Account;await seedOwner.DisposeAsync();
                // The independent fixture owner is stopped before seeding with
                // the production asset factory, then a fresh owner cold-loads.
                var before=await f.AssetsStore.ReadAssetsAsync(account,f.Token);
                var next=LocalAssetMutations.PlanChange(account,before,[],[new(EquipmentRepairTests.Template(20),1,new(123,10))],new());
                using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(account,before,account.Selected!,next,f.Token))write.Commit();
                await f.EntryStore.ReleaseOwnerAsync(seedOwner.Id,f.Token);
            }
            if(!network){await f.EnterOwner();await Ready(f,mode);}
            return new(f,clock,()=>commerce!);
        }
        catch{await f.DisposeAsync();throw;}
    }
    private static async Task Ready(OculusPartyTests.Fixture f,ushort mode)
    {
        var owner=f.Owner;uint dungeon=f.Catalog.Get(mode)!.Dungeon.Id;
        Check.Equal(LocalOculusStatus.Created,((LocalOculusOutcome)(await owner.SubmitAsync(new LocalOculusCreateCommand(mode,8,[65],7,true),f.Token)).Outcome!).Result);
        Check.Equal(LocalEntryStatus.OculusAreaChanged,((LocalEntryOutcome)(await owner.SubmitAsync(new LocalTownChangeCommand(81,2,700,260,5,81,1),f.Token)).Outcome!).Status);
        Check.Equal(LocalOculusStatus.StartArmed,((LocalOculusOutcome)(await owner.SubmitAsync(new LocalOculusStartCommand(),f.Token)).Outcome!).Result);
        Check.Equal(LocalDungeonStatus.SelectorAcknowledged,((LocalDungeonOutcome)(await owner.SubmitAsync(new LocalDungeonSelectCommand(dungeon),f.Token)).Outcome!).Result);
        Check.Equal(LocalDungeonStatus.EntryStarted,((LocalDungeonOutcome)(await owner.SubmitAsync(new LocalDungeonEnterCommand(dungeon,true,0){Difficulty=4},f.Token)).Outcome!).Result);
        Check.Equal(LocalDungeonStatus.Loaded,((LocalDungeonOutcome)(await owner.SubmitAsync(new LocalDungeonLoadedCommand(),f.Token)).Outcome!).Result);
    }
    internal static async Task KillRescue(OculusPartyTests.Fixture f)
    {
        var run=Run(f);var body=RescueDeath(run,f.Account.Selected!.Id);
        uint actor=BinaryPrimitives.ReadUInt32LittleEndian(body);
        var result=(LocalDungeonCombatOutcome)(await f.Owner.SubmitAsync(new LocalDungeonDeathCommand(actor,f.Account.Selected.Id,body.ToImmutableArray()),f.Token)).Outcome!;
        Check.Equal(LocalDungeonCombatStatus.Accepted,result.Result);Check.True(result.Apply);
        Check.True(!result.Run.DungeonCleared&&!result.Run.ClearedRooms.Contains((0,0)));
    }
    internal static byte[] RescueDeath(LocalDungeonState run,ushort character)
    {
        int index=Enumerable.Range(0,run.Room!.Monsters.Length).Single(index=>run.Room.Monsters[index].Code==70);
        ushort actor=checked((ushort)(LocalDungeonNavigation.ActorBase(run)+index));byte[] body=new byte[88];
        BinaryPrimitives.WriteUInt32LittleEndian(body,actor);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),character);body[30]=1;return body;
    }
    private static async Task<LocalCommerceOutcome> Execute(OculusPartyTests.Fixture f,LocalNpcBuyCommand request)
        =>(LocalCommerceOutcome)(await f.Owner.SubmitAsync(request,f.Token)).Outcome!;
    private static async Task<LocalAssetsSnapshot> Assets(OculusPartyTests.Fixture f)=>await f.AssetsStore.ReadAssetsAsync(f.Account,f.Token);
    private static void Same(LocalAssetsSnapshot expected,LocalAssetsSnapshot actual)
    {Check.True(LocalItemRules.SameAssets(expected,actual));Check.Equal(expected.Revision,actual.Revision);Check.Equal(expected.AccountRevision,actual.AccountRevision);}

    private static async Task Purchases()
    {
        foreach(ushort mode in new ushort[]{2,6})
        {
            await using var fixture=await Create(mode,mySql:true);var f=fixture.Inner;var request=Buy(mode);var initial=await Assets(f);
            Check.Equal(LocalCommerceStatus.Rejected,(await Execute(f,request)).Result);Same(initial,await Assets(f));
            await KillRescue(f);var rescuedRun=Run(f);var party=f.Party;var before=await Assets(f);
            await f.ExecuteMySqlAsync("""
                CREATE TRIGGER reject_nayu BEFORE INSERT ON local_item_assets FOR EACH ROW
                SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='Nayu rollback'
                """);
            try
            {
                var failed=await Execute(f,request);Check.Equal(LocalCommerceStatus.PersistenceFailure,failed.Result);
                Check.True(failed.StateChanges.IsEmpty);Same(before,await Assets(f));Check.Equal(rescuedRun,Run(f));Check.Equal(party,f.Party);
            }
            finally{await f.ExecuteMySqlAsync("DROP TRIGGER reject_nayu");}
            var bought=await Execute(f,request);Check.Equal(LocalCommerceStatus.Bought,bought.Result);Check.Equal(before.Gold-10000,bought.Assets!.Gold);
            var item=bought.Assets.Items.Single(value=>value.Template.TemplateId==Item(mode));
            Check.Equal(2U,item.Count);Check.True(item.InstanceId!=Guid.Empty);Check.Equal(Boundary.ToUnixTimeSeconds(),item.Attributes.ExpiresAt!.Value);
            Check.Equal(Boundary.ToUnixTimeSeconds(),(long)BinaryPrimitives.ReadInt32LittleEndian(item.Raw119.AsSpan(56,4)));
            Check.Equal(rescuedRun,Run(f));Check.Equal(party,f.Party);Same(bought.Assets,await Assets(f));
            Check.Equal(LocalCommerceStatus.Replayed,(await Execute(f,request)).Result);Same(bought.Assets,await Assets(f));
            // Independent cold store sees the original UID, fee and expiry.
            var cold=await f.ColdMySqlStoreAsync();
            Same(bought.Assets,await cold.ReadAssetsAsync(f.Account,f.Token));
        }
    }

    private static async Task StatPurchases()
    {
        foreach(ushort mode in new ushort[]{2,6})
        {
            await using var fixture=await Create(mode,mySql:true);var f=fixture.Inner;await KillRescue(f);
            ushort sequence=850;
            foreach(var product in PotionTests.OculusStatCases.Where(row=>(row.Id>=400000000)==(mode==2)))
            {
                var before=await Assets(f);var request=Buy(mode,sequence++,1) with {Template=product.Id};
                var result=await Execute(f,request);Check.Equal(LocalCommerceStatus.Bought,result.Result);
                var after=result.Assets!;Check.Equal(before.Gold-5000,after.Gold);
                var item=after.Items.Single(row=>row.Template.TemplateId==product.Id);
                Check.Equal(1U,item.Count);Check.True(item.InstanceId!=Guid.Empty);Check.Equal(5U,item.Template.StackLimit);
                Check.Equal(product.Minimum,item.Template.MinimumLevel);Check.Equal((byte)4,item.Template.WeeklyDeletionDay!.Value);
                Check.Equal(Boundary.ToUnixTimeSeconds(),item.Attributes.ExpiresAt!.Value);
                Check.Equal(Boundary.ToUnixTimeSeconds(),(long)BinaryPrimitives.ReadInt32LittleEndian(item.Raw119.AsSpan(56,4)));
                Check.Equal(LocalCommerceStatus.Replayed,(await Execute(f,request)).Result);Same(after,await Assets(f));
                var cold=await f.ColdMySqlStoreAsync();Same(after,await cold.ReadAssetsAsync(f.Account,f.Token));
            }
        }
    }

    private static async Task Permissions()
    {
        await using var fixture=await Create(mySql:true);var f=fixture.Inner;await KillRescue(f);
        Check.Equal(LocalCommerceStatus.Bought,(await Execute(f,Buy(2))).Result);
        var snapshot=f.Owner.Snapshot;var account=f.Account;var run=Run(f);var party=f.Party;var before=await Assets(f);
        CommandContext Context(params IModuleState[] changes)=>new(f.Owner.Id,snapshot with
            {Modules=changes.Aggregate(snapshot.Modules!,(modules,value)=>modules.SetItem(value.GetType(),value))});
        async Task Reject(CommandContext context,LocalNpcBuyCommand? request=null)
        {
            var result=await fixture.Commerce.ExecuteAsync(request??Buy(2),context,f.Token);
            Check.True(result.Prepared is null);Check.True(result.Outcome is LocalCommerceOutcome {Result:LocalCommerceStatus.Rejected});
            Same(before,await Assets(f));Check.Equal(run,Run(f));Check.Equal(party,f.Party);
        }
        await Reject(Context(party with {Scenes=null}));
        await Reject(Context(party with {PartyId=Guid.NewGuid()}));
        await Reject(Context(party with {Phase=LocalOculusPhase.Failed}));
        await Reject(Context(party with {SourceHash=new('F',64)}));
        await Reject(Context(party with {Scenes=party.Scenes! with {Parked=run}}));
        await Reject(Context(party with {SelectionGeneration=party.SelectionGeneration+1}));
        await Reject(Context(run with {Phase=LocalDungeonPhase.Loading}));
        await Reject(Context(run with {InitializedRooms=ImmutableHashSet<(byte,byte)>.Empty}));
        await Reject(Context(run with {DeadActors=ImmutableHashSet<ushort>.Empty}));
        await Reject(Context(run with {DungeonCleared=true}));
        await Reject(Context(LocalDungeonState.Empty));
        await Reject(Context(new LocalTownRecovery(account.OwnerGuid,account.Epoch,account.Selected!.Id,run.RunId)));
        await Reject(Context(snapshot.Get<LocalChannelState>()! with {Kind=LocalChannelKind.Town}));
        // A saved ordinary town must not authorize the recruiting/waiting
        // projection or C15 selector. Probe calls detect the old short circuit.
        var probe=new TownProbe();var lobbyCommerce=new LocalCommerceExecutor(f.AssetsStore,probe,new Items(),new FoundationExecutor(),oculus:f.Catalog,timeProvider:fixture.Clock);
        foreach(var selected in new[]{LocalDungeonState.Empty,run with {Phase=LocalDungeonPhase.Selecting}})
            foreach(var phase in new[]{LocalOculusPhase.Recruiting,LocalOculusPhase.Starting})
                foreach(var request in new LocalCommerceCommand[]{new LocalNpcBuyCommand(900,10,1,1,2),new LocalSellCommand(901,1,2,[new(0,65,1)])})
                {
                    var effect=await lobbyCommerce.ExecuteAsync(request,Context(selected,party with {Phase=phase}),f.Token);
                    Check.True(effect.Prepared is null);Check.True(effect.Outcome is LocalCommerceOutcome {Result:LocalCommerceStatus.Rejected});
                    Check.Equal(0,probe.Calls);Same(before,await Assets(f));
                }
        foreach(var request in new[]{Buy(2) with {Npc=100000277},Buy(2) with {Shop=100000075},Buy(2) with {Template=10312870}})
            await Reject(Context(),request);
        // Loaded-scene permission only; these vectors do not publish movement.
        LocalDungeonState At(byte x,byte y)
        {
            var room=LocalDungeonNavigation.OrderedRooms(run.Definition!).Single(value=>value.X==x&&value.Y==y);
            return run with {Room=room,Visited=run.Visited.Add((x,y)),InitializedRooms=run.InitializedRooms.Add((x,y))};
        }
        await Reject(Context(At(1,0)));
        var other=At(5,0);
        Check.Equal(other.Room!,LocalOculusCommerceRules.RequireRoom(account,before,snapshot.Get<LocalChannelState>(),party,other,null,
            f.Catalog,fixture.Clock.Timestamp,fixture.Clock.TimestampFrequency));
        fixture.Clock.Timestamp=1201000;await Reject(Context());
    }

    private static async Task RetainedRescue()
    {
        await using var fixture=await Create(mySql:true);var f=fixture.Inner;await KillRescue(f);var original=Run(f);
        var retreat=(LocalOculusOutcome)(await f.Owner.SubmitAsync(new LocalDungeonSettlementExitCommand(1,2,[1,2,1]),f.Token)).Outcome!;
        Check.Equal(LocalOculusStatus.Retreated,retreat.Result);
        Check.True(((LocalTownRecoveryOutcome)(await f.Owner.SubmitAsync(new LocalTownRecoveryConfirmedCommand(),f.Token)).Outcome!).Restored);
        Check.Equal(LocalDungeonStatus.SelectorAcknowledged,((LocalDungeonOutcome)(await f.Owner.SubmitAsync(new LocalDungeonSelectCommand(400000389),f.Token)).Outcome!).Result);
        Check.Equal(LocalDungeonStatus.EntryResumed,((LocalDungeonOutcome)(await f.Owner.SubmitAsync(new LocalDungeonEnterCommand(400000389,true,0){Difficulty=4},f.Token)).Outcome!).Result);
        Check.Equal(LocalDungeonStatus.Loaded,((LocalDungeonOutcome)(await f.Owner.SubmitAsync(new LocalDungeonLoadedCommand(),f.Token)).Outcome!).Result);
        Check.Equal(original.RunId,Run(f).RunId);Check.True(Run(f).Room!.Monsters.All(monster=>monster.Code!=70));
        Check.Equal(1,f.Party.Scenes!.Previous.Length);Check.Equal(LocalCommerceStatus.Bought,(await Execute(f,Buy(2))).Result);
        var before=await Assets(f);var run=Run(f);var snapshot=f.Owner.Snapshot;
        var changed=f.Party with {PartyId=Guid.NewGuid()};
        var effect=await fixture.Commerce.ExecuteAsync(Buy(2),new(f.Owner.Id,snapshot with {Modules=snapshot.Modules!.SetItem(typeof(LocalOculusState),changed)}),f.Token);
        Check.True(effect.Outcome is LocalCommerceOutcome {Result:LocalCommerceStatus.Rejected});Same(before,await Assets(f));
        fixture.Clock.Timestamp=1201000;
        effect=await fixture.Commerce.ExecuteAsync(Buy(2),new(f.Owner.Id,snapshot),f.Token);
        Check.True(effect.Outcome is LocalCommerceOutcome {Result:LocalCommerceStatus.Rejected});Same(before,await Assets(f));Check.Equal(run,Run(f));
    }

    private static async Task NativePurchase()
    {
        await using var fixture=await Create(network:true,mySql:true);var f=fixture.Inner;var socket=await f.Open();
        var client=new OculusRetreatTests.Client(socket);await OculusRetreatTests.NativeReady(f,socket,client);
        byte[] request=new byte[17];BinaryPrimitives.WriteUInt32LittleEndian(request,490015880);
        BinaryPrimitives.WriteUInt32LittleEndian(request.AsSpan(4),2);BinaryPrimitives.WriteUInt32LittleEndian(request.AsSpan(8),400000105);
        BinaryPrimitives.WriteUInt32LittleEndian(request.AsSpan(12),400001123);
        var before=await Assets(f);var denied=await client.Request(21,request);
        Check.Equal(2,denied.Count);Check.Equal((byte)1,denied[0].Class);Check.Equal((ushort)21,denied[0].Opcode);Check.Bytes([0,0,0],denied[0].Body);Check.Equal((ushort)488,denied[1].Opcode);Same(before,await Assets(f));
        var death=await client.Request(39,RescueDeath(Run(f),f.Account.Selected!.Id));
        Check.True(death.Any(packet=>packet.Class==0&&packet.Opcode==38));
        var bought=await client.Request(21,request);var ack=bought.Single(packet=>packet.Class==1&&packet.Opcode==21);
        Check.Equal((byte)1,ack.Body[0]);Check.Equal(40000U,BinaryPrimitives.ReadUInt32LittleEndian(ack.Body.AsSpan(1,4)));
        var assets=await Assets(f);Check.Equal(40000L,assets.Gold);var item=assets.Items.Single(value=>value.Template.TemplateId==490015880);
        Check.Equal(2U,item.Count);Check.Equal(Boundary.ToUnixTimeSeconds(),item.Attributes.ExpiresAt!.Value);
        Check.True(bought.Select(packet=>(packet.Class,packet.Opcode)).SequenceEqual(new (byte,ushort)[]{(1,21),(0,13)}));
        Check.Equal(171,ack.Body.Length);var core=item.Raw119.ToArray();BinaryPrimitives.WriteUInt16LittleEndian(core,item.Slot);
        // The stored extension core is not a complete wire row. Its native
        // header must contain the actual current instance slot and quantity.
        BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(2),item.Template.TemplateId);
        BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(6),item.Count);
        BinaryPrimitives.WriteUInt16LittleEndian(core.AsSpan(11),item.Attributes.Durability);
        Check.Bytes(core,ack.Body.AsSpan(17,119).ToArray());
        Same(assets,await f.AssetsStore.ReadAssetsAsync(f.Account,f.Token));Check.Equal(0,f.Sink.Count("ConnectionFailure"));
    }
}
