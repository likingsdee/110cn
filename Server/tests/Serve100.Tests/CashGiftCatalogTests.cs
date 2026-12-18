using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class CashGiftCatalogTests
{
    internal const uint Sku=700101,OtherSku=700102,Box=810001,OtherBox=810002,Permanent=810010,Timed=810011;
    internal const string Rows="700101 810001 1 0 0 7 `one` 0 0\n700102 810002 1 0 0 9 `other` 0 0";
    internal const string Policies="940 700101 101 2 1\n941 700102 101 1 1";
    private const string Common="[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[account]`\n";
    internal static string Definition(uint id)=>Common+(id is Box or OtherBox
        ?"[stackable type]\n`[booster]` 0\n[stack limit]\n1\n"+(id==Box?"[usable period]\n15\n":"[expiration date]\n`2030-12-31 06:00:00`\n")
            +"[booster info]\n[etc]\n1 810010 60000 1 810011 40000 1\n[/etc]\n[/booster info]\n"
        :"[stackable type]\n`[etc]` 0\n[stack limit]\n1\n"+(id==Timed?"[usable period]\n30\n":""));
    internal static LocalCommerceCatalog Catalog(string rows=Rows,string policies=Policies,string suffix="",string bonus="",string coupon="",string? boxDefinition=null,bool prepare=true)
        =>CommerceTests.FixtureCatalog(cashServices:true,change:(texts,indices)=>
        {
            texts["etc/(r)cerashop.etc"]+="\n[item event second category]\n"+rows+"\n[/item event second category]\n";
            // Merge the fixture's existing restriction block, retaining restriction310 unchanged.
            texts["etc/(r)cerashop.etc"]=texts["etc/(r)cerashop.etc"].Replace("[/buy restrict item]",policies+"\n[/buy restrict item]")+suffix;
            texts["etc/chn_cerashop_multibonus.etc"]+=bonus;
            if(coupon.Length!=0)texts["etc/chn_coupon.etc"]=coupon;
            foreach(uint id in new[]{Box,OtherBox,Permanent,Timed})
            {
                string path="stackable/cash-gift-"+id+".stk";
                texts[path]=id==Box&&boxDefinition is not null?boxDefinition:Definition(id);
                ((Dictionary<long,string>)indices["stackable"])[id]=path;
            }
        },prepare:prepare);
    internal sealed class Items(LocalCommerceCatalog catalog) : ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id)
        {
            if(catalog.FindGiftBox(id) is {} box)return box.Template;
            if(id is Permanent or Timed)
            {
                string definition=Definition(id);
                return LocalPvfGiftItemTemplates.Parse(id,false,definition,Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(definition))));
            }
            return new CommerceIntegrationTests.Items().Get(id);
        }
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Cash weekly gift structural catalog complete rewards and unsupported policy rejection",Resources);
        yield return("Cash weekly limits full851 counts future period and unknown retained history",Limits);
        yield return("Cash route catalog constructed before resource preparation reads the published limit snapshot",LatePreparation);
    }
    private static LocalCharacter Character=>new(1,0,"test",0,1,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"");
    private static Task Resources()
    {
        // 成长/晶契约道具用 [contract] 0；开包按普通主背包堆叠物取得，再折算账号特权。
        string contract="[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[trade]`\n[stackable type]\n`[contract]` 0\n[stack limit]\n1\n";
        var contractTemplate=LocalPvfGiftItemTemplates.Parse(810020,false,contract,new string('D',64));
        Check.Equal(LocalItemKind.Stackable,contractTemplate.Kind);
        Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(810021,false,contract.Replace("`[contract]` 0","`[contract]` 1"),new string('D',64)));
        var catalog=Catalog();var offer=catalog.ResolveCash(Character,Sku);
        Check.Equal(Box,offer.TemplateId);Check.Equal(7u,offer.Cera);Check.Equal(940u,offer.AccountRestriction);Check.Equal(2u,offer.AccountLimit);
        Check.Equal(310u,catalog.ResolveCash(Character,106036).AccountRestriction);
        Check.Equal(1u,catalog.CashPurchaseLimits[310]);Check.Equal(2u,catalog.CashPurchaseLimits[940]);
        Check.True(catalog.TemplateIds.Contains(Box)&&catalog.TemplateIds.Contains(Permanent)&&catalog.TemplateIds.Contains(Timed));
        Check.Equal(1296000u,catalog.FindGiftBox(Box)!.Template.RelativeLifetimeSeconds);
        Check.Equal((ushort)160,catalog.FindGiftBox(Box)!.RequestOpcode);
        // This is a parsed class, so another SKU with the same native shape is independently qualified.
        var renamed=Catalog(rows:Rows.Replace("700101","700103"),policies:Policies.Replace("700101","700103"));
        Check.Equal(Box,renamed.ResolveCash(Character,700103).TemplateId);
        Check.Equal(Box,Catalog(rows:Rows.Replace("7 `one` 0 0","7 `one` 1 0")).ResolveCash(Character,Sku).TemplateId);
        foreach(var altered in new[]{Rows.Replace("7 `one` 0 0","7 `one` 99 0"),Rows.Replace("7 `one` 0 0","7 `one` 0 1"),
            Rows.Replace("1 0 0 7","1 1 0 7"),Rows.Replace("1 0 0 7","1 0 1 7"),Rows.Replace("1 0 0 7","1 0 0 0")})
            Check.Throws<InvalidDataException>(()=>Catalog(rows:altered).ResolveCash(Character,Sku));
        foreach(string altered in new[]{Policies.Replace("940 700101 101 2 1","940 700101 102 2 1"),
            Policies.Replace("940 700101 101 2 1",""),
            Policies.Replace("940 700101 101 2 1","940 700101 101 2 0"),Policies.Replace("940 700101 101 2 1","940 700101 101 0 1"),
            Policies.Replace("940 700101 101 2 1","940 700101 101 256 1"),Policies+"\n942 700101 101 2 1",Policies+"\n940 799999 101 2 1"})
            Check.Throws<InvalidDataException>(()=>Catalog(policies:altered).ResolveCash(Character,Sku));
        foreach(string suffix in new[]{"[discount list]\n700101 1\n[/discount list]\n","[buy only cera point]\n810001\n[/buy only cera point]\n"})
            Check.Throws<InvalidDataException>(()=>Catalog(suffix:suffix).ResolveCash(Character,Sku));
        Check.Throws<InvalidDataException>(()=>Catalog(bonus:"\n700101 14 1\n").ResolveCash(Character,Sku));
        Check.Throws<InvalidDataException>(()=>Catalog(coupon:"[coupon]\n1 2 700101\n[/coupon]\n").ResolveCash(Character,Sku));
        var incomplete=Catalog(boxDefinition:Definition(Box).Replace("810011","999999"));
        Check.Equal(Box,incomplete.ResolveCash(Character,Sku).TemplateId);
        Check.True(incomplete.TemplateIds.Contains(Box)&&!incomplete.TemplateIds.Contains(999999u));
        Check.True(incomplete.FindGiftBox(Box)!.RandomPools.SelectMany(p=>p.Entries).Any(r=>r.Reward.UnavailableReason is not null));
        Check.Throws<InvalidDataException>(()=>Catalog(rows:Rows+"\n700101 810001 1 0 0 7 `duplicate` 0 0"));
        Check.Throws<InvalidDataException>(()=>Catalog(rows:Rows+"\ntruncated"));
        return Task.CompletedTask;
    }
    internal static Task Actual()
    {
        using var configuration=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(configuration.PvfPath,configuration.ClientProfilePath);
        var catalog=new LocalCommerceCatalog(provider);catalog.Prepare();
        var offer=catalog.ResolveCash(Character,105700);Check.Equal(490705653u,offer.TemplateId);
        Check.Equal(388u,offer.Cera);Check.Equal(140u,offer.AccountRestriction);Check.Equal(1u,offer.AccountLimit);
        foreach(uint sku in new uint[]{105697,105698,105948,105949,105950})Check.True(catalog.ResolveCash(Character,sku).AccountRestriction!=0);
        var items=new LocalPvfItemTemplates(provider);items.Prepare(catalog.TemplateIds);
        catalog.PrepareGiftBoxes(catalog.TemplateIds,items);
        Check.Equal(1296000u,items.Get(490705653)!.RelativeLifetimeSeconds);
        var rewards=catalog.FindGiftBox(490705653)!.RandomPools.Single().Entries.Select(e=>e.Reward).ToArray();
        Check.True(rewards.Select(r=>r.TemplateId).SequenceEqual(new uint[]{21,899,490704046,490705657}));
        Check.True(rewards.All(r=>r.Template is not null&&r.UnavailableReason is null));
        Check.Equal(2592000u,rewards.Single(r=>r.TemplateId==490705657).Template!.RelativeLifetimeSeconds);
        return Task.CompletedTask;
    }
    private sealed class CaptureHandler : IFrameHandler
    {
        public IReadOnlyDictionary<uint,uint>? Limits;
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {Limits=context.CashPurchaseLimits;return ValueTask.FromResult(new RouteResult("captured"));}
    }
    private sealed class NoopExecutor : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>ValueTask.FromResult(new CommandEffect("unused"));
    }
    private static async Task LatePreparation()
    {
        var catalog=Catalog(prepare:false);var capture=new CaptureHandler();
        var key=new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,64);
        var route=LocalCommerceModule.WithCatalog([new(key,capture)],catalog).Single();
        Check.Equal(0,catalog.CashPurchaseLimits.Count);catalog.Prepare();
        await using var owner=new GameSession(1,new NoopExecutor());
        var context=new RouteContext(owner,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask);
        await route.Value.HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,64,1,false,[],[]),context,default);
        Check.Equal(2u,capture.Limits![940]);Check.Equal(1u,capture.Limits[310]);
    }
    private static Task Limits()
    {
        var now=new DateTimeOffset(2026,10,17,12,0,0,TimeSpan.FromHours(8));long start=LocalCashPurchaseLimits.WeekStart(now);
        var limits=Catalog().CashPurchaseLimits;
        var assets=new LocalAssetsSnapshot(Guid.Empty,0,1,0,[]){CashPurchases=ImmutableDictionary<uint,LocalCashPurchaseCount>.Empty
            .Add(310,new(start,1)).Add(940,new(start,1)).Add(999,new(start,7))};
        byte[] body=LocalCommerceModule.CashLimitsPacket(assets,limits,now);
        Check.Equal(40,body.Length);Check.Equal(3u,BinaryPrimitives.ReadUInt32LittleEndian(body));
        foreach(var (index,id,remaining) in new[]{(0,310u,0u),(1,940u,1u),(2,941u,1u)})
        {
            int at=4+12*index;Check.Equal(id,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(at)));
            Check.Equal(checked((uint)(start+604800)),BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(at+4)));
            Check.Equal(remaining,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(at+8)));
        }
        Check.Equal(7u,assets.CashPurchases[999].Count);
        var previous=assets with {CashPurchases=assets.CashPurchases.SetItem(940,new(start-604800,2))};
        Check.Equal(2u,BinaryPrimitives.ReadUInt32LittleEndian(LocalCommerceModule.CashLimitsPacket(previous,limits,now).AsSpan(24)));
        var future=assets with {CashPurchases=assets.CashPurchases.SetItem(940,new(start+604800,1))};
        Check.Equal(0u,BinaryPrimitives.ReadUInt32LittleEndian(LocalCommerceModule.CashLimitsPacket(future,limits,now).AsSpan(24)));
        Check.Equal(16,LocalCommerceModule.CashLimitsPacket(assets,now:now).Length);
        Check.Throws<ProtocolException>(()=>LocalCommerceModule.CashLimitsPacket(assets,new Dictionary<uint,uint>{{940,256}},now));
        return Task.CompletedTask;
    }
}
