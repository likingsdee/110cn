using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
namespace Serve100.Tests;
internal static partial class EquipmentInheritanceTests
{
    internal const uint Source=97101,Target=97102,Voucher=97103;
    private static readonly string Hash=new('A',64);
    private sealed class Catalog(ushort wornSlot=14) : ILocalEquipmentCraftCatalog,ILocalItemTemplates,ILocalEmblemCatalog
    {
        private string EquipmentType=>wornSlot==14?"[coat]":"[support]";
        public ILocalEmblemCatalog InheritanceEmblems=>this;
        public ImmutableArray<ushort> EquipmentSocketTypes(ushort slot)=>slot switch {14=>[4,4],22=>[16],_=>[]};
        public int EmblemColor(uint id)=>id switch {2520000 or 2520001=>4,10001269=>16,_=>0};
        public LocalItemTemplate? Get(uint id)=>id switch {
            Source or Target=>new(id,LocalItemKind.Equipment,9,64,wornSlot,1,wornSlot==14?(ushort)45:(ushort)0,100,ushort.MaxValue,Hash){WornSlotIsNative=true},
            Voucher=>new(id,LocalItemKind.Stackable,65,120,ushort.MaxValue,100,0,1,ushort.MaxValue,Hash),
            2749124=>new(id,LocalItemKind.Stackable,65,120,ushort.MaxValue,100,0,1,ushort.MaxValue,Hash),
            2520000 or 2520001=>new(id,LocalItemKind.Stackable,289,360,ushort.MaxValue,100,0,1,ushort.MaxValue,Hash),
            _=>new EquipmentCraftTests.Templates().Get(id)};
        public LocalEquipmentCraftEquipmentDefinition? FindEquipment(uint id)=>id is Source or Target?new(id,Hash,EquipmentType,(short)wornSlot,100,106,7):null;
        public LocalEquipmentPortableDefinition? FindPortableDevice(uint id)=>id==Voucher?new(id,(LocalEquipmentCraftMethod)21,100,100,Hash):null;
        public LocalEquipmentCraftQuote QuoteInheritance(LocalEquipmentCraftEquipmentDefinition source,LocalEquipmentCraftEquipmentDefinition target)
            =>new(0,EquipmentCraftTests.Material,2,0,1,0,ImmutableDictionary<uint,uint>.Empty){ResourceHash=Hash};
        public void RequireAccess(LocalCharacter character,LocalEquipmentCraftCommand command)
        {if(command.PortableTemplateId==-1&&character.Town!=39)throw new InvalidDataException("Inheritance NPC absent");}
        public LocalEquipmentEnchantDefinition? FindEnchant(uint id)=>null;
        public LocalEquipmentCraftQuote QuoteUpgrade(LocalEquipmentCraftEquipmentDefinition equipment,byte level,LocalEquipmentCraftMethod method)=>throw new NotSupportedException();
        public LocalEquipmentCraftQuote QuoteForge(LocalEquipmentCraftEquipmentDefinition equipment,byte level)=>throw new NotSupportedException();
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Equipment inheritance native1722 has a service route",()=> {
            Check.True(LocalEquipmentCraftModule.Routes().Any(route=>route.Key.Opcode==1722),"Native C1722 inheritance confirmation has no handler");
            return Task.CompletedTask;
        });
        yield return ("Equipment inheritance native packet boundaries and persistent flag projections",Packets);
        yield return ("Equipment inheritance refuses invalid references assets and consumes portable voucher",Rejections);
        yield return ("Equipment inheritance SQLite owner rollback replay and cold read",()=>RoundTrip(false));
        yield return ("Equipment inheritance moves known crafting fields and preserves both instance identities",Plan);
        yield return ("Equipment inheritance transfers opened slots and emblems and replaces the entire socket block",SocketPlans);
    }
    private static LocalItemAsset Item(LocalAssetsSnapshot a,uint id)=>LocalItemRules.All(a).Single(r=>r.Template.TemplateId==id);
    private static LocalEquipmentCraftCommand Request(LocalAssetsSnapshot a,int portable=-1)=>new(1,(LocalEquipmentCraftMethod)21,0,Item(a,Target).Slot,Target,
        SourceSlot:Item(a,Source).Slot){MaterialTemplateId=Source,PortableTemplateId=portable};
    private static async Task<QuestCinematicTests.Fixture> Seed(MySqlTestDatabase? db=null,Catalog? catalog=null)
    {
        var f=await EquipmentCraftTests.Seed("inheritance",database:db);catalog??=new();
        var raw=new byte[119];raw[10]=12;
        var source=catalog.Get(Source)!;var target=catalog.Get(Target)!;
        var next=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[
            new(source,1,new(234567,source.MaximumDurability,Reinforcement:12),raw.ToImmutableArray()),
            new(target,1,new(765432,target.MaximumDurability)),new(catalog.Get(Voucher)!,2,new(0,0))],new());
        using(var w=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default))
        {w.Commit();f.Account=w.ProposedAccount;f.Assets=w.ProposedAssets;}
        return f;
    }
    private static LocalItemAsset Socketed(LocalItemAsset row,byte count,int first,int second)
    {
        var raw=row.Raw119.ToArray();raw[60]=count;
        BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(61),first);
        BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(65),second);
        return row with {Raw119=raw.ToImmutableArray()};
    }
    private static byte[] SocketBytes(LocalItemAsset row)=>row.Raw119.AsSpan(60,9).ToArray();
    private static LocalAssetsSnapshot WithPair(LocalAssetsSnapshot before,LocalItemAsset source,LocalItemAsset target)
        =>LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(row=>row.InstanceId==source.InstanceId?source:row.InstanceId==target.InstanceId?target:row));
    private static async Task SocketPlans()
    {
        var two=new Catalog();
        await using var f=await Seed(catalog:two);
        var before=f.Assets;
        var source=Item(before,Source);var target=Item(before,Target);
        var plain=LocalEquipmentCraftRules.WithAttributes(source,source.Attributes with {Reinforcement=0});
        foreach(var (donor,recipient) in new[]
        {
            (Socketed(plain,2,2520000,-1),target),
            (Socketed(plain,2,2520000,-1),Socketed(target,2,2520001,2520001)),
            (Socketed(plain,2,-1,-1),Socketed(target,2,2520001,-1)),
            (source,Socketed(target,2,2520001,2520001))
        })
        {
            var input=WithPair(before,donor,recipient);
            var plan=LocalEquipmentCraftRules.Plan(f.Account,input,Request(input),two,two,0);
            var actualSource=Item(plan.Assets,Source);var actualTarget=Item(plan.Assets,Target);
            Check.Bytes(new byte[9],SocketBytes(actualSource));
            Check.Bytes(SocketBytes(donor),SocketBytes(actualTarget));
            Check.True(LocalItemRules.Same(Socketed(plain,0,0,0),actualSource));
            var expectedTarget=LocalEquipmentCraftRules.WithAttributes(recipient,
                recipient.Attributes with {Inherited=true,Reinforcement=donor.Attributes.Reinforcement});
            var raw=expectedTarget.Raw119.ToArray();SocketBytes(donor).CopyTo(raw,60);
            Check.True(LocalItemRules.Same(expectedTarget with {Raw119=raw.ToImmutableArray()},actualTarget));
            LocalEquipmentCraftRules.ValidateTransition(f.Account,input,f.Account.Selected!,plan.Assets,two,two);
            if(donor.Raw119[60]>0)
            {
                var forged=WithPair(plan.Assets,Socketed(actualSource,2,2520000,-1),actualTarget);
                Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.ValidateTransition(f.Account,input,f.Account.Selected!,forged,two,two));
            }
        }
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,WithPair(before,plain,Socketed(target,2,2520001,-1)),Request(before),two,two,0));
        foreach(var (count,first,second) in new (byte,int,int)[]{(0,2520000,0),(1,2520000,0),(3,2520000,-1),
            (2,0,-1),(2,-2,-1),(2,10001269,-1),(2,123456,-1)})
        {
            var badSource=WithPair(before,Socketed(source,count,first,second),target);
            var badTarget=WithPair(before,source,Socketed(target,count,first,second));
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,badSource,Request(before),two,two,0));
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,badTarget,Request(before),two,two,0));
        }
        var one=new Catalog(22);await using var g=await Seed(catalog:one);
        var legacy=Socketed(Item(g.Assets,Source),1,10001269,-1);
        var onePair=WithPair(g.Assets,legacy,Socketed(Item(g.Assets,Target),1,-1,0));
        var single=LocalEquipmentCraftRules.Plan(g.Account,onePair,Request(onePair,(int)Voucher),one,one,0);
        Check.Bytes(SocketBytes(legacy),SocketBytes(Item(single.Assets,Target)));
        Check.Bytes(new byte[9],SocketBytes(Item(single.Assets,Source)));
        var hidden=WithPair(g.Assets,legacy,Socketed(Item(g.Assets,Target),1,-1,10001269));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(g.Account,hidden,Request(hidden),one,one,0));
    }
    private static async Task Plan()
    {
        await using var f=await Seed();var c=new Catalog();var before=f.Assets;
        var source=Item(before,Source);var target=Item(before,Target);
        var decorated=LocalEquipmentCraftRules.WithAttributes(source,source.Attributes with {AmplificationType=2,AmplificationValue=321,Enchantment=1234,EnchantUpgradeCount=2});
        before=LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(r=>r.InstanceId==source.InstanceId?decorated:r));
        var plan=LocalEquipmentCraftRules.Plan(f.Account,before,Request(before),c,c,0);
        Check.Equal(source.InstanceId,Item(plan.Assets,Source).InstanceId);Check.Equal(target.InstanceId,Item(plan.Assets,Target).InstanceId);
        Check.Equal((byte)0,Item(plan.Assets,Source).Attributes.Reinforcement);Check.Equal((byte)12,Item(plan.Assets,Target).Attributes.Reinforcement);
        Check.Equal((byte)2,Item(plan.Assets,Target).Attributes.AmplificationType);Check.Equal((ushort)321,Item(plan.Assets,Target).Attributes.AmplificationValue);
        Check.Equal(1234u,Item(plan.Assets,Target).Attributes.Enchantment);Check.Equal(target.Attributes.QualitySeed,Item(plan.Assets,Target).Attributes.QualitySeed);
        Check.Equal(before.Gold,plan.Assets.Gold);Check.Equal(18u,Item(plan.Assets,EquipmentCraftTests.Material).Count);
        LocalEquipmentCraftRules.ValidateTransition(f.Account,before,f.Account.Selected!,plan.Assets,c,c);
    }
}
