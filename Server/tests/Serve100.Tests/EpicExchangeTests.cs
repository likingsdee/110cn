using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class EpicExchangeTests
{
    internal const uint Source=EquipmentCraftTests.Armor,Output=7121;
    internal static readonly string Hash=new('A',64);
    internal sealed class Catalog(ushort town=39):ILocalItemTemplates,ILocalEquipmentCraftCatalog
    {
        public bool Denied {get;set;}
        public LocalEpicExchangeDefinition Definition {get;set;}=new(ImmutableHashSet.Create(Source,Output),0,
            ImmutableDictionary<uint,uint>.Empty.Add(EquipmentCraftTests.Material,2).Add(EquipmentCraftTests.Bead,1),Hash);
        public LocalItemTemplate? Get(uint id)=>id==Output?new EquipmentCraftTests.Templates().Get(Source)! with {TemplateId=id}:new EquipmentCraftTests.Templates().Get(id);
        public LocalEpicExchangeDefinition? FindEpicExchange()=>Definition;
        public LocalEquipmentCraftEquipmentDefinition? FindEquipment(uint id)=>null;
        public LocalEquipmentEnchantDefinition? FindEnchant(uint id)=>null;
        public LocalEquipmentCraftQuote QuoteUpgrade(LocalEquipmentCraftEquipmentDefinition equipment,byte level,LocalEquipmentCraftMethod method)=>throw new NotSupportedException();
        public LocalEquipmentCraftQuote QuoteForge(LocalEquipmentCraftEquipmentDefinition equipment,byte level)=>throw new NotSupportedException();
        public void RequireAccess(LocalCharacter character,LocalEquipmentCraftCommand command)
        {if(Denied||character.Town!=town||character.Area!=0)throw new InvalidDataException("Synthetic soul exchange NPC is absent or hidden");}
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Soul exchange native acquisition flags survive inventory and commerce projection",Projection);
        yield return ("Soul exchange exact native request and ACK reject malformed boundaries",Packets);
        yield return ("Soul exchange costs pool and features reject ambiguous resource rows",Resources);
        yield return ("Soul exchange exact purified box acquisition grants eligibility without widening other restricted gifts",SourceContract);
        yield return ("Soul exchange consumes marked source resets upgrades and freezes quality with exact costs",Plan);
        yield return ("Soul exchange rejects ordinary stale locked fused opaque sources and invalid targets costs or access",Rejections);
    }
    internal static LocalItemAsset Item(LocalAssetsSnapshot assets,uint id)=>LocalItemRules.All(assets).Single(row=>row.Template.TemplateId==id);
    internal static LocalAssetsSnapshot Mark(LocalAssetsSnapshot assets)=>Replace(assets,row=>row with {Attributes=row.Attributes with
        {EpicExchangeInstance=true,DisjointRestricted=true,BanTransportStone=true}});
    private static LocalAssetsSnapshot Replace(LocalAssetsSnapshot assets,Func<LocalItemAsset,LocalItemAsset> mutate)
        =>LocalItemRules.WithItems(assets,LocalItemRules.All(assets).Select(row=>row.Template.TemplateId==Source?mutate(row):row));
    internal static LocalEquipmentCraftCommand Request(LocalAssetsSnapshot assets)=>new(1561,LocalEquipmentCraftMethod.EpicExchange,0,Item(assets,Source).Slot,Source,Mode:3){MaterialTemplateId=Output};
    private static async Task Projection()
    {
        await using var f=await EquipmentCraftTests.Seed("soul-projection");var source=Item(f.Assets,Source);
        var marked=Item(Mark(f.Assets),Source);
        byte[] row=LocalAssetsPackets.ItemRow(LocalAssetsModule.ItemView(marked));
        Check.Equal(153,row.Length);Check.Equal((byte)1,row[119]);Check.Equal((byte)1,row[109]);Check.Equal((byte)1,(byte)(row[123]&1));
        var ordinary=LocalAssetsPackets.ItemRow(LocalAssetsModule.ItemView(source));Check.Equal((byte)0,ordinary[119]);
        var commerce=LocalEquipmentSelectionPackets.NativeRow(LocalEquipmentSelectionPackets.CommerceView(LocalAssetsModule.ItemView(marked)));
        Check.Bytes(row,commerce);
        var fused=LocalAssetsModule.ItemView(marked) with {FusionSource=123};var combined=LocalAssetsPackets.ItemRow(fused);
        Check.Equal((byte)5,combined[123]);
    }
    private static Task Packets()
    {
        byte[] body=Convert.FromHexString("0A0000002252F6059FDFF70503000000");var request=LocalEpicExchangePackets.Read(body);
        Check.Equal((ushort)10,request.Slot);Check.Equal(100028962u,request.SourceTemplateId);Check.Equal(100130719u,request.TargetTemplateId);Check.Equal(3u,request.Mode);
        Check.Bytes([1,3,0,0,0],LocalEpicExchangePackets.Succeeded());Check.Bytes([0,19,0,3,0,0,0],LocalEpicExchangePackets.Rejected(19));
        foreach(var bad in new[]{body[..15],body.Concat(new byte[4]).ToArray(),new PacketWriter().U32(0x1000A).U32(1).U32(2).U32(3).Bytes(),
            new PacketWriter().U32(10).U32(0).U32(2).U32(3).Bytes(),new PacketWriter().U32(10).U32(1).U32(2).U32(4).Bytes()})
            Check.Throws<ProtocolException>(()=>LocalEpicExchangePackets.Read(bad));
        return Task.CompletedTask;
    }
    private static Task Resources()
    {
        const string cost="[regular exchange]\n[ability group]\n3\n[required item]\n10313061 70 10158124 1\n[/required item]\n[require default gold]\n0\n[exchanged item feature]\n`ban transport stone` `set disjoint instance type`\n[/exchanged item feature]\n[/ability group]\n[/regular exchange]";
        const string group="[ability group]\n[index]\n3\n[list]\n100050882 100100783\n[/list]\n[/ability group]";
        var parsed=LocalEquipmentCraftCatalog.ParseEpicExchange(cost,group,Hash,Hash);
        Check.Equal(2,parsed.Equipment.Count);Check.Equal(70u,parsed.Materials[10313061]);Check.Equal(1u,parsed.Materials[10158124]);Check.Equal(0L,parsed.Gold);
        foreach(string bad in new[]{cost.Replace("70","-1"),cost.Replace("70","0"),cost.Replace("10313061 70","10158124 70"),cost.Replace("ban transport stone","unknown"),cost.Replace("3\n[required","4\n[required"),cost.Replace("[/required item]","[/required item]\n[unknown]\n0")})
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftCatalog.ParseEpicExchange(bad,group,Hash,Hash));
        foreach(string bad in new[]{group+"\n"+group,group.Replace("100100783","100050882"),group.Replace("100100783","0"),group.Replace("[list]","[unknown]\n0\n[list]")})
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftCatalog.ParseEpicExchange(cost,bad,Hash,Hash));
        return Task.CompletedTask;
    }
    private static Task SourceContract()
    {
        var source=new EquipmentCraftTests.Templates().Get(EquipmentCraftTests.Bead)! with {TemplateId=10313457,PvfGiftItem=true};
        const string body="[stackable type]\n`[booster selection]` 0\n[set disjoint instance type]\n[set ban transport stone]\n[booster selection num]\n1\n[booster select category]\n0 0\n[equipment]\n7102 1\n[/equipment]\n[/booster select category]";
        LocalGiftBoxDefinition Parse(LocalItemTemplate template,string text)=>LocalPvfGiftBoxCatalog.Parse(template,text,
            (id,count,reason)=>new(id,count,new EquipmentCraftTests.Templates().Get(id),reason));
        Check.True(Parse(source,body).SetEpicExchangeInstanceType);
        Check.True(!Parse(source with {TemplateId=10313458},body).SetEpicExchangeInstanceType);
        foreach(string bad in new[]{body.Replace("[set ban transport stone]\n",""),body.Replace("[set disjoint instance type]\n",""),
            body.Replace("selection num]\n1","selection num]\n2"),body.Replace("7102 1","7101 1"),body.Replace("7102 1","7102 2")})
            Check.Throws<InvalidDataException>(()=>Parse(source,bad));
        return Task.CompletedTask;
    }
    private static async Task Plan()
    {
        await using var f=await EquipmentCraftTests.Seed("soul-plan");var catalog=new Catalog();
        var before=Replace(Mark(f.Assets),row=>LocalEquipmentCraftRules.WithAttributes(row,row.Attributes with
            {Reinforcement=12,Forge=3,AmplificationType=2,AmplificationValue=321,Enchantment=12345,EnchantUpgradeCount=2}));
        var plan=LocalEquipmentCraftRules.Plan(f.Account,before,Request(before),catalog,catalog,54321);var result=Item(plan.Assets,Output);
        Check.True(LocalItemRules.All(plan.Assets).All(row=>row.Template.TemplateId!=Source));Check.Equal(Guid.Empty,result.InstanceId);
        Check.Equal(54322u,result.Attributes.QualitySeed);Check.Equal((byte)0,result.Attributes.Reinforcement);Check.Equal((byte)0,result.Attributes.Forge);
        Check.Equal((byte)0,result.Attributes.AmplificationType);Check.Equal(0u,result.Attributes.Enchantment);
        Check.True(result.Attributes.EpicExchangeInstance&&result.Attributes.DisjointRestricted&&result.Attributes.BanTransportStone);
        Check.Equal(before.Gold,plan.Assets.Gold);Check.Equal(18u,Item(plan.Assets,EquipmentCraftTests.Material).Count);Check.Equal(2u,Item(plan.Assets,EquipmentCraftTests.Bead).Count);
        LocalEquipmentCraftRules.ValidateTransition(f.Account,before,f.Account.Selected!,plan.Assets,catalog,catalog);
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.ValidateTransition(f.Account,before,f.Account.Selected!,plan.Assets with {Gold=before.Gold+1},catalog,catalog));
        catalog.Definition=catalog.Definition with {Materials=catalog.Definition.Materials.SetItem(EquipmentCraftTests.Material,3)};
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.ValidateTransition(f.Account,before,f.Account.Selected!,plan.Assets,catalog,catalog));
    }
    private static async Task Rejections()
    {
        await using var f=await EquipmentCraftTests.Seed("soul-reject");var catalog=new Catalog();var before=Mark(f.Assets);var request=Request(before);
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,f.Assets,request,catalog,catalog,0));
        foreach(var mutate in new Func<LocalItemAsset,LocalItemAsset>[] {
            row=>row with {Attributes=row.Attributes with {Locked=true}},row=>row with {Attributes=row.Attributes with {Binding=1}},
            row=>row with {Attributes=row.Attributes with {ExpiresAt=1}},row=>row with {Attributes=row.Attributes with {Amalgamation=new(100100843)}},row=>row with {Template=row.Template with {ResourceHash=new('B',64)}},
            row=>row with {Raw119=row.Raw119.SetItem(80,33)},row=>row with {Detail=[1]},row=>row with {Location=1,Slot=0}})
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,Replace(before,mutate),request,catalog,catalog,0));
        foreach(var bad in new[]{request with {Mode=4},request with {TemplateId=Output},request with {MaterialTemplateId=Source},request with {MaterialTemplateId=EquipmentCraftTests.Weapon},request with {List=3},request with {SourceSlot=0}})
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,before,bad,catalog,catalog,0));
        var missing=LocalItemRules.WithItems(before,LocalItemRules.All(before).Where(row=>row.Template.TemplateId!=EquipmentCraftTests.Bead));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,missing,request,catalog,catalog,0));
        catalog.Denied=true;Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,before,request,catalog,catalog,0));
    }
    internal static async Task Actual()
    {
        string root=Program.ExternalFixtures;
        using var provider=new PvfResourceProvider(Path.Combine(root,"Script.pvf"),Path.Combine(root,"Client100Profile.json"));
        var commerce=new LocalCommerceCatalog(provider);commerce.Prepare();
        var catalog=new LocalEquipmentCraftCatalog(provider,commerce);catalog.Prepare([]);
        ActualResources(provider,catalog);
        var character=TownRouteCatalogTests.Character(100) with {Town=81,Area=1};
        commerce.RequireCraft(character,LocalEquipmentCraftMethod.EpicExchange,-1);
        Check.Throws<InvalidDataException>(()=>commerce.RequireCraft(character with {Town=38,Area=0},LocalEquipmentCraftMethod.EpicExchange,-1));
        Check.Throws<InvalidDataException>(()=>commerce.RequireCraft(character with {Level=99},LocalEquipmentCraftMethod.EpicExchange,-1));
        foreach(var branch in new[]{Enumerable.Range(12301,12),Enumerable.Range(12313,11).Append(12312)})
        {
            var cleared=branch.Concat(new[]{3159,6352,12151,12159,12167}).ToImmutableDictionary(id=>(ushort)id,_=>(byte)1);
            var lobby=character with {Town=40,Area=3,Gameplay=character.Gameplay with {Quests=character.Gameplay.Quests with {Cleared=cleared}}};
            commerce.RequireCraft(lobby,LocalEquipmentCraftMethod.EpicExchange,-1);
            var beforeReturn=lobby with {Gameplay=lobby.Gameplay with {Quests=lobby.Gameplay.Quests with {Cleared=cleared.Remove(12312)}}};
            Check.Throws<InvalidDataException>(()=>commerce.RequireCraft(beforeReturn,LocalEquipmentCraftMethod.EpicExchange,-1));
        }
        var templates=new LocalPvfItemTemplates(provider);templates.Prepare(catalog.TemplateIds);
        await using var f=await EquipmentCraftTests.Seed("soul-actual");
        var account=f.Account with {Selected=f.Account.Selected! with {Level=100,Town=81,Area=1}};
        var gifts=new LocalPvfGiftBoxCatalog(provider);gifts.Prepare([10313457]);
        var gift=gifts.Get(10313457)??throw new InvalidDataException(gifts.UnavailableReasons.GetValueOrDefault(10313457u)??"Purified soul box is unavailable");
        Check.True(gift.SetEpicExchangeInstanceType,"Actual purified soul box must grant the native exchange eligibility");
        Check.True(gift.SetDisjointInstanceType&&gift.SetBanTransportStone);
        Check.True(catalog.FindEpicExchange()!.Equipment.SetEquals(gift.Categories.SelectMany(category=>category.Rewards).Select(reward=>reward.TemplateId)));
        var source=LocalGiftBoxRules.Grant(gift.Template,1,DateTimeOffset.UnixEpoch);
        var debits=LocalItemRules.All(f.Assets).Select(row=>new LocalAssetDebit(row.InstanceId,row.Count,row)).ToImmutableArray();
        var seeded=LocalAssetMutations.PlanChange(account,f.Assets,debits,[source,
            LocalGiftBoxRules.Grant(templates.Get(10313061)!,70,DateTimeOffset.UnixEpoch),
            LocalGiftBoxRules.Grant(templates.Get(10158124)!,1,DateTimeOffset.UnixEpoch)],new());
        var boxBefore=LocalItemRules.WithItems(seeded,LocalItemRules.All(seeded).Select(row=>row with {InstanceId=Guid.NewGuid()}));
        var category=gift.Categories.First(row=>row.Rewards.Any(reward=>reward.TemplateId==100050882));
        var opened=LocalGiftBoxRules.Plan(account,boxBefore,Item(boxBefore,10313457).Slot,[new(100050882,0)],gift,DateTimeOffset.UnixEpoch,category.Index,category.SubIndex).Assets;
        var before=LocalItemRules.WithItems(opened,LocalItemRules.All(opened).Select(row=>row.InstanceId==Guid.Empty?row with {InstanceId=Guid.NewGuid()}:row));
        var acquired=Item(before,100050882);Check.True(acquired.Attributes.EpicExchangeInstance);
        Check.Equal((byte)1,LocalAssetsPackets.ItemRow(LocalAssetsModule.ItemView(acquired))[119]);
        var request=new LocalEquipmentCraftCommand(1561,LocalEquipmentCraftMethod.EpicExchange,0,Item(before,100050882).Slot,100050882,Mode:3){MaterialTemplateId=100100783};
        foreach(uint target in catalog.FindEpicExchange()!.Equipment.Where(id=>id!=100050882))
        {
            var plan=LocalEquipmentCraftRules.Plan(account,before,request with {MaterialTemplateId=target},catalog,templates,998);
            var output=Item(plan.Assets,target);Check.Equal(999u,output.Attributes.QualitySeed);Check.True(output.Attributes.EpicExchangeInstance);
            Check.Equal(1,LocalItemRules.All(plan.Assets).Length); // Both exact material stacks are exhausted.
            LocalEquipmentCraftRules.ValidateTransition(account,before,account.Selected!,plan.Assets,catalog,templates);
        }
    }
    internal static void ActualResources(PvfResourceProvider provider,LocalEquipmentCraftCatalog catalog)
    {
        var definition=catalog.FindEpicExchange()??throw new InvalidDataException("Missing group3");
        Check.Equal(0L,definition.Gold);Check.Equal(2,definition.Materials.Count);Check.Equal(70u,definition.Materials[10313061]);Check.Equal(1u,definition.Materials[10158124]);
        Check.True(definition.Equipment.Contains(100050882));Check.True(definition.Equipment.Contains(100100783));Check.True(!definition.Equipment.Contains(100100843));
        var templates=new LocalPvfItemTemplates(provider);templates.Prepare(catalog.TemplateIds);
        foreach(uint id in definition.Materials.Keys)Check.True(templates.Get(id) is not null,"Missing soul payment "+id);
        foreach(uint id in definition.Equipment)
        {var template=templates.Get(id)!;Check.True(template is not null,"Missing soul result "+id);Check.Equal(LocalItemKind.Equipment,template!.Kind);Check.True(!template.InitialSealed);Check.True(template.MythologyHash is null);}
    }
}
