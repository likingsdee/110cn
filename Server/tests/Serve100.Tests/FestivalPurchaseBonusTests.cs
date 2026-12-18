using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class FestivalPurchaseBonusTests
{
    private const uint Campaign=1,Counter=0x40000001,Source=900101,FirstReward=900201,SecondReward=900202,Coupon=900301,Plain=900401;
    private static readonly DateTimeOffset Now=DateTimeOffset.Parse("2026-11-11T10:00:00+08:00");
    private static readonly long End=DateTimeOffset.Parse("2030-01-01T00:00:00+08:00").ToUnixTimeSeconds();
    private static LocalItemTemplate Item(uint id)=>new(id,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,new string('A',64))
        {PvfGiftItem=true};
    private sealed class Items:ILocalItemTemplates
    {
        public uint Missing {get;init;}
        public uint Expired {get;init;}
        public LocalItemTemplate? Get(uint id)=>id==Missing?null:id switch
        {
            Source=>Item(id) with {CashPackage=true,ResourceExpiration=End},
            FirstReward=>Item(id) with {InitialSealed=true,RelativeLifetimeSeconds=86400,ResourceExpiration=id==Expired?Now.ToUnixTimeSeconds():End},
            SecondReward=>Item(id) with {ResourceExpiration=id==Expired?Now.ToUnixTimeSeconds():End},
            Coupon or Plain=>Item(id),_=>null
        };
    }
    private static LocalFestivalPurchaseBonusDefinition Definition=>new(Campaign,
        [new(2,[new(FirstReward,1)]),new(3,[new(SecondReward,2)])]){Tail=new(4,[new(FirstReward,3)])};
    private sealed class Catalog(LocalFestivalPurchaseBonusDefinition? definition,bool discounted=false):ILocalCommerceCatalog
    {
        public IReadOnlySet<uint> AccountPurchaseCodes {get;init;}=ImmutableHashSet<uint>.Empty;
        public LocalCashOffer ResolveCash(LocalCharacter character,uint commodity)=>commodity switch
        {
            71=>new(71,Source,2,100){FestivalBonus=definition},
            72 when discounted=>new(72,Source,1,50){OriginalCommodity=71,RequiredCouponTemplates=[new Items().Get(Coupon)!],FestivalBonus=definition},
            73=>new(73,Plain,1,7),_=>throw new InvalidDataException("Unknown synthetic festival offer")
        };
        public LocalNpcOffer ResolveNpc(LocalCharacter c,uint n,uint s,uint t)=>throw new InvalidDataException();
        public uint SalePrice(uint t)=>throw new InvalidDataException();
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint t,Random? r=null)=>throw new InvalidDataException();
        public void RequireNpc(LocalCharacter c,uint n)=>throw new InvalidDataException();
    }
    private static (LocalAccountSnapshot Account,LocalAssetsSnapshot Before) Inputs(uint? count=null)
    {
        var character=new LocalCharacter(1,0,"Festival",0,22,1,1,new(ImmutableDictionary<string,long>.Empty),39,0,0,0,0,0,"");
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character){Cera=1000};
        var before=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,character.Id,character.Revision,[]){Cera=1000};
        if(count is {} used)before=before with {CashPurchases=before.CashPurchases.Add(Counter,new(1,used))};
        return(account,before);
    }
    private static LocalCashBuySelection Line(uint sku)=>new(sku,0,255,0);
    private static uint Count(LocalAssetsSnapshot assets,uint id)=>checked((uint)LocalItemRules.All(assets).Where(row=>row.Template.TemplateId==id).Sum(row=>(long)row.Count));
    private static LocalItemAsset Owned(LocalItemTemplate item,uint count,ushort slot)
    {
        var grant=LocalGiftBoxRules.Grant(item,count,Now);
        return new(Guid.NewGuid(),item,count,0,slot,grant.Attributes,grant.Raw119,[]);
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Festival purchase bonus remains optional for existing cash offers",OptionalDefinition);
        yield return("Festival purchase cart shares account thresholds across discounted and normal rows with complete reward cores",MixedCart);
        yield return("Festival purchase lifetime counter exceeds native byte limits and rejects corrupt state or overflow",Counters);
        yield return("Festival purchase rejects missing expired rewards insufficient money and full capacity without changing input",Rejects);
        yield return("Festival purchase without campaign preserves previous cart contents payments and counters",NoCampaign);
        yield return("Festival purchase prepared revalidation rejects altered reward tables missing boxes and counters",Revalidation);
        yield return("Festival purchase counters occupy only the exact reserved account namespace",CounterNamespace);
        yield return("Festival purchase history stays out of native purchased codes and recognizes only valid reserved keys",Projection);
    }
    private static Task OptionalDefinition()
    {
        var property=typeof(LocalCashOffer).GetProperty("FestivalBonus");
        Check.True(property is not null,"Cash offers need the optional festival purchase bonus definition");
        Check.True(property!.GetValue(new LocalCashOffer(1,10,1,7)) is null);
        return Task.CompletedTask;
    }
    private static Task MixedCart()
    {
        var(account,initial)=Inputs(1);var items=new Items();
        var before=initial with {Items=[Owned(items.Get(Coupon)!,1,65)],CashPurchases=initial.CashPurchases
            .Add(0x40000002,new(1,300)).Add(10,new(1,1)).Add(0x8000000a,new(1,2))};
        var coupon=Line(72) with {CouponTemplate=Coupon,CouponSlot=65};
        var plan=LocalCashCartRules.Plan(account,before,[Line(71),coupon,Line(73),Line(71)],Now,new Catalog(Definition,true),items,null);
        Check.Equal(743L,plan.Assets.Cera);Check.Equal(new LocalCashPurchaseCount(1,4),plan.Assets.CashPurchases[Counter]);
        Check.Equal(5u,Count(plan.Assets,Source));Check.Equal(1u,Count(plan.Assets,Plain));Check.Equal(0u,Count(plan.Assets,Coupon));
        Check.Equal(4u,Count(plan.Assets,FirstReward));Check.Equal(2u,Count(plan.Assets,SecondReward));
        foreach(var key in new uint[]{0x40000002,10,0x8000000a})Check.Equal(before.CashPurchases[key],plan.Assets.CashPurchases[key]);
        var complete=LocalItemRules.All(plan.Assets).Single(row=>row.Template.TemplateId==FirstReward);
        Check.Equal(Now.AddDays(1).ToUnixTimeSeconds(),complete.Attributes.ExpiresAt!.Value);
        Check.Equal((byte)1,complete.Attributes.Binding);Check.Equal((byte)1,complete.Raw119[13]);
        Check.Equal(complete.Attributes.ExpiresAt.Value,(long)BinaryPrimitives.ReadInt32LittleEndian(complete.Raw119.AsSpan()[56..]));
        Check.True(LocalItemRules.OrdinaryNew(complete));Check.True(plan.QualitySeeds.IsEmpty);
        Check.Equal(1000L,before.Cera);Check.Equal(1u,before.CashPurchases[Counter].Count);Check.Equal(1u,Count(before,Coupon));
        return Task.CompletedTask;
    }
    private static Task Counters()
    {
        var(account,before)=Inputs(255);var definition=new LocalFestivalPurchaseBonusDefinition(Campaign,[]){Tail=new(256,[new(FirstReward,1)])};
        var plan=LocalCashCartRules.Plan(account,before,[Line(71),Line(71)],Now,new Catalog(definition),new Items(),null);
        Check.Equal(new LocalCashPurchaseCount(1,257),plan.Assets.CashPurchases[Counter]);Check.Equal(2u,Count(plan.Assets,FirstReward));
        foreach(var corrupt in new LocalCashPurchaseCount[]{new(0,1),new(2,1),new(1,0)})
            Check.Throws<InvalidDataException>(()=>LocalCashCartRules.Plan(account,before with {CashPurchases=before.CashPurchases.SetItem(Counter,corrupt)},[Line(71)],Now,new Catalog(definition),new Items(),null));
        Check.Throws<OverflowException>(()=>LocalCashCartRules.Plan(account,before with {CashPurchases=before.CashPurchases.SetItem(Counter,new(1,uint.MaxValue))},[Line(71)],Now,new Catalog(definition),new Items(),null));
        foreach(var invalid in new LocalFestivalPurchaseBonusDefinition[]{new(0,[]),new(65536,[]),new(Campaign,default),new(Campaign,[new(0,[new(FirstReward,1)])]),
            new(Campaign,[new(1,[new(FirstReward,0)])]),new(Campaign,[new(1,[new(FirstReward,1)]),new(1,[new(SecondReward,1)])])})
            Check.Throws<InvalidDataException>(()=>LocalCashCartRules.Plan(account,before,[Line(71)],Now,new Catalog(invalid),new Items(),null));
        return Task.CompletedTask;
    }
    private static Task Rejects()
    {
        var(account,before)=Inputs(1);
        foreach(var items in new Items[]{new(){Missing=FirstReward},new(){Expired=FirstReward}})
            Check.Throws<InvalidDataException>(()=>LocalCashCartRules.Plan(account,before,[Line(71)],Now,new Catalog(Definition),items,null));
        Check.Throws<InvalidDataException>(()=>LocalCashCartRules.Plan(account with {Cera=99},before with {Cera=99},[Line(71)],Now,new Catalog(Definition),new Items(),null));
        var slots=Enumerable.Range(3,6).Concat(Enumerable.Range(65,56)).ToArray();
        var full=before with {Items=slots.Select((slot,index)=>Owned(index==0?new Items().Get(Source)!:Item((uint)(910000+index)),1,checked((ushort)slot))).ToImmutableArray()};
        Check.Throws<InvalidDataException>(()=>LocalCashCartRules.Plan(account,full,[Line(71)],Now,new Catalog(Definition),new Items(),null));
        Check.Equal(1000L,before.Cera);Check.Equal(1u,before.CashPurchases[Counter].Count);Check.True(before.Items.IsEmpty);
        Check.Equal(1u,Count(full,Source));Check.Equal(1u,full.CashPurchases[Counter].Count);
        return Task.CompletedTask;
    }
    private static Task NoCampaign()
    {
        var(account,before)=Inputs(255);
        var plan=LocalCashCartRules.Plan(account,before,[Line(71),Line(73)],Now,new Catalog(null),new Items(),null);
        Check.Equal(893L,plan.Assets.Cera);Check.Equal(2u,Count(plan.Assets,Source));Check.Equal(1u,Count(plan.Assets,Plain));
        Check.Equal(0u,Count(plan.Assets,FirstReward));Check.Equal(0u,Count(plan.Assets,SecondReward));
        Check.True(LocalItemRules.SameCashPurchases(before,plan.Assets));Check.True(plan.QualitySeeds.IsEmpty);
        return Task.CompletedTask;
    }
    private static Task Revalidation()
    {
        var(account,before)=Inputs(1);var lines=ImmutableArray.Create(Line(71));var items=new Items();var catalog=new Catalog(Definition);
        var plan=LocalCashCartRules.Plan(account,before,lines,Now,catalog,items,null);
        var proof=new LocalPremiumPurchase(lines,Now){QualitySeeds=plan.QualitySeeds};
        void Validate(LocalAssetsSnapshot actual,ILocalCommerceCatalog? current=null)=>LocalPremiumRules.ValidatePlan(account,before,
            plan.Character,actual,proof,current??catalog,templates:items);
        Validate(plan.Assets);
        Check.Throws<InvalidDataException>(()=>Validate(plan.Assets with {Items=plan.Assets.Items.Where(row=>row.Template.TemplateId!=FirstReward).ToImmutableArray()}));
        Check.Throws<InvalidDataException>(()=>Validate(plan.Assets with {CashPurchases=before.CashPurchases}));
        Check.Throws<InvalidDataException>(()=>Validate(plan.Assets with {Cera=before.Cera}));
        var changed=Definition with {Thresholds=[new(2,[new(FirstReward,9)]),new(3,[new(SecondReward,2)])]};
        Check.Throws<InvalidDataException>(()=>Validate(plan.Assets,new Catalog(changed)));
        Check.Throws<InvalidDataException>(()=>Validate(plan.Assets,new Catalog(null)));
        return Task.CompletedTask;
    }
    private static Task CounterNamespace()
    {
        Check.Equal(Counter,LocalFestivalPurchaseBonusRules.Counter(Campaign));
        Check.Equal(0x4000ffffu,LocalFestivalPurchaseBonusRules.Counter(65535));
        foreach(uint id in new uint[]{0x40000001,0x40000010,0x4000ffff})Check.True(LocalFestivalPurchaseBonusRules.IsCounter(id));
        foreach(uint id in new uint[]{0,1,65535,0x40000000,0x40010000,0x80000001,uint.MaxValue})Check.True(!LocalFestivalPurchaseBonusRules.IsCounter(id));
        Check.Throws<InvalidDataException>(()=>LocalFestivalPurchaseBonusRules.Counter(0));
        Check.Throws<InvalidDataException>(()=>LocalFestivalPurchaseBonusRules.Counter(65536));
        return Task.CompletedTask;
    }
    private sealed record SetProjection(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):SessionCommand;
    private sealed record ProjectionState(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {
        public string Status=>"FestivalProjection";
        public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];
    }
    private sealed class ProjectionExecutor:ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            var set=(SetProjection)command;
            return ValueTask.FromResult(new CommandEffect("projection",new ProjectionState(set.Account with {OwnerGuid=context.SessionId},
                set.Assets with {Owner=context.SessionId})));
        }
    }
    private sealed class ProjectionHandler:IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
            =>ValueTask.FromResult(new RouteResult("captured"));
    }
    private static async Task Projection()
    {
        var(account,before)=Inputs(300);
        before=before with {CashPurchases=before.CashPurchases.Add(10,new(1,1)).Add(0x8000000a,new(1,2))
            .Add(0x40000000,new(1,1)).Add(0x40010000,new(1,1)).Add(123,new(1,1))};
        var catalog=new Catalog(Definition){AccountPurchaseCodes=ImmutableHashSet.Create(10u,Counter)};
        var key=new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,64);
        var handler=LocalCommerceModule.WithCatalog([new(key,new ProjectionHandler())],catalog).Single().Value;
        var frames=new List<WirePacket>();var diagnostics=new List<(string,string?)>();
        ValueTask Send(byte[] bytes,CancellationToken token)
        {frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;}
        await using var owner=new GameSession(8,new ProjectionExecutor());
        await owner.SubmitAsync(new SetProjection(account,before));
        var context=new RouteContext(owner,Send,(name,detail)=>{diagnostics.Add((name,detail));return ValueTask.CompletedTask;});
        var packet=new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,64,1,false,[],[]);
        await handler.HandleAsync(packet,context,default);
        Check.Equal(1,frames.Count);Check.Equal((ushort)68,frames[0].Opcode);Check.Bytes(LocalCommercePackets.PurchasedCodes([10u]),frames[0].Body);
        var unknown=diagnostics.Single(row=>row.Item1=="LocalCashPurchaseLimitsUnrecognized");
        using var detail=JsonDocument.Parse(unknown.Item2!);
        Check.True(detail.RootElement.GetProperty("Restrictions").EnumerateArray().Select(value=>value.GetUInt32())
            .SequenceEqual(new uint[]{123,0x40000000,0x40010000}));
        var limits=LocalCommerceModule.CashLimitsPacket(before,new Dictionary<uint,uint>{{10,1}},Now);
        Check.Equal(16,limits.Length);Check.Equal(10u,BinaryPrimitives.ReadUInt32LittleEndian(limits.AsSpan(4)));
    }
}
