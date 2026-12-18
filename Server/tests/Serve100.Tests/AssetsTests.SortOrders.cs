using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class AssetsTests
{
    internal sealed class SortCatalog:ILocalInventorySortCatalog
    {
        public Dictionary<uint,LocalInventorySortMetadata> Items {get;}=[];
        public LocalInventorySortMetadata? Get(LocalInventorySortSource source)=>source.ResourceHash==new string('A',64)?Items.GetValueOrDefault(source.TemplateId):null;
    }
    private static Task InventorySortOrders()
    {
        var account=Account(null);var catalog=new SortCatalog();
        LocalItemAsset Row(uint id,ushort first,ushort slot,int grade,string type,byte level=1,ushort part=13,long? expiry=null,ushort? color=null,bool locked=false)
        {
            bool equipment=first==9;catalog.Items[id]=new(grade,type,color);
            var template=new LocalItemTemplate(id,equipment?LocalItemKind.Equipment:LocalItemKind.Stackable,first,(ushort)(first==289?360:first+55),
                equipment?part:ushort.MaxValue,equipment?1u:100, equipment?(ushort)45:(ushort)0,level,ushort.MaxValue,new('A',64)){WornSlotIsNative=equipment};
            return new(Guid.NewGuid(),template,1,0,slot,new(equipment?1234567u:0u,equipment?(ushort)37:(ushort)0,ExpiresAt:expiry,Locked:locked),Raw(),[11,22,33]);
        }
        var gear=new[]{Row(100,9,40,1,"coat",90,14),Row(101,9,41,4,"shoulder",10,13),Row(102,9,42,2,"pants",50,15),Row(103,9,10,9,"shoes",100,16,locked:true)};
        var other=Row(999,65,90,0,"potion");
        foreach(var (order,ids) in new (uint,uint[])[]{(0,[100,101,102]),(1,[101,102,100]),(2,[100,102,101]),(3,[101,100,102])})
            Verify([..gear,other],1,order,ids,9);
        var consumables=new[]{Row(200,65,80,0,"zeta",expiry:null),Row(201,65,90,0,"alpha",expiry:2000000020),Row(202,65,100,0,"alpha",expiry:2000000010)};
        Verify(consumables,2,3,[201,202,200],65);Verify(consumables,2,4,[202,201,200],65);
        var materials=new[]{Row(300,121,140,0,"zeta"),Row(301,121,150,0,"alpha")};Verify(materials,3,6,[301,300],121);
        var professions=new[]{Row(400,233,250,1,"alpha"),Row(401,233,260,4,"zeta")};
        Verify(professions,10,1,[401,400],233);Verify(professions,10,5,[400,401],233);
        var emblems=new[]{Row(2500000,289,350,1,"avatar emblem",color:1),Row(2510000,289,351,3,"avatar emblem",color:2),Row(2520000,289,352,2,"avatar emblem",color:4)};
        Verify(emblems,9,9,[2510000,2520000,2500000],289);Verify(emblems,9,10,[2500000,2510000,2520000],289);
        var before=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,1,0,[]){Items=gear.ToImmutableArray()};
        Check.Throws<InvalidDataException>(()=>LocalInventorySortRules.Plan(account,before,new(1,1)));
        Check.Throws<InvalidDataException>(()=>LocalInventorySortRules.Plan(account,before,new(1,4),catalog));
        var avatar=SpecialAssetsTests.Asset(LocalSpecialItemKind.Avatar,50,500);
        var second=SpecialAssetsTests.Asset(LocalSpecialItemKind.Avatar,60,501) with {Template=SpecialAssetsTests.Template(LocalSpecialItemKind.Avatar,1,501)};
        catalog.Items[500]=new(1,"avatar");catalog.Items[501]=new(4,"avatar");
        var character=account.Selected! with {Gameplay=account.Selected.Gameplay with {SpecialAssets=new([avatar,second])}};
        var specialAccount=account with {Selected=character,Characters=[character]};
        foreach(var (order,firstId) in new (uint,uint)[]{(1,501),(3,500)})
        {
            var sorted=LocalInventorySortRules.PlanSpecial(specialAccount,before with {Items=[]},new(8,order){List=1},catalog);
            Check.Equal(firstId,sorted.Gameplay.SpecialAssets.Items.Single(r=>r.Slot==0).Template.TemplateId);
            foreach(var row in character.Gameplay.SpecialAssets.Items)
            {var actual=sorted.Gameplay.SpecialAssets.Items.Single(r=>r.InstanceId==row.InstanceId);Check.True(LocalSpecialAssetsRules.Same(row with {Slot=actual.Slot},actual));}
        }
        return Task.CompletedTask;
        void Verify(LocalItemAsset[] rows,uint category,uint order,uint[] ids,ushort start)
        {
            var before=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,1,0,[]){Items=rows.ToImmutableArray(),Gold=500,Cera=account.Cera};
            var after=LocalInventorySortRules.Plan(account,before,new(category,order),catalog);
            var movable=after.Items.Where(r=>ids.Contains(r.Template.TemplateId)).OrderBy(r=>r.Slot).ToArray();
            Check.True(ids.SequenceEqual(movable.Select(r=>r.Template.TemplateId)));
            foreach(var row in before.Items)
            {
                var actual=after.Items.Single(r=>r.InstanceId==row.InstanceId);Check.True(LocalItemRules.Same(row with {Slot=actual.Slot},actual));
                if(row.Attributes.Locked||row.Template.FirstBagSlot!=start)Check.Equal(row.Slot,actual.Slot);
            }
            Check.Equal(before.Gold,after.Gold);Check.Equal(before.Cera,after.Cera);
            var next=LocalAssetsRules.ProposedGameplayAccount(account,before,account.Selected!,after);
            Check.True(ReferenceEquals(after,LocalInventorySortRules.Plan(next,after,new(category,order),catalog)));
        }
    }
    private static Task InventorySortMetadata()
    {
        const string equipment="[equipment type]\n`[coat]` 0\n[rarity]\n4\n";
        const string emblem="[stackable type]\n`[avatar emblem]` 0\n[rarity]\n2\n[avatar emblem target type]\n`[A socket]` `[C socket]`\n";
        var texts=new Dictionary<string,string>{{"equipment/1.equ",equipment},{"stackable/1.stk",emblem}};
        var indices=new Dictionary<string,IReadOnlyDictionary<long,string>>{{"equipment",new Dictionary<long,string>{{1,"equipment/1.equ"}}},{"stackable",new Dictionary<long,string>{{1,"stackable/1.stk"}}}};
        var resources=new CommerceResourceTexts(texts,indices);var catalog=new LocalInventorySortCatalog(resources);
        var a=new LocalInventorySortSource(1,true,resources.Hash("equipment/1.equ"));var b=new LocalInventorySortSource(1,false,resources.Hash("stackable/1.stk"));
        Check.True(catalog.Get(a) is null);catalog.Prepare([a,b,a]);
        Check.Equal(new LocalInventorySortMetadata(4,"coat"),catalog.Get(a)!);Check.Equal(new LocalInventorySortMetadata(2,"avatar emblem",5),catalog.Get(b)!);
        Check.True(catalog.Get(a with {ResourceHash=new string('F',64)}) is null);
        Check.Equal(0,LocalInventorySortCatalog.Parse("[stackable type]\n`[material]` 0\n").Grade);
        Check.Equal(5,LocalInventorySortCatalog.Parse(equipment+"[rarity]\n5\n").Grade);
        foreach(string bad in new[]{equipment.Replace("\n4\n","\n10\n"),equipment.Replace("\n4\n","\n-1\n"),"",emblem.Replace("[A socket]","[Z socket]"),emblem.Replace("[C socket]","[A socket]")})
            Check.Throws<InvalidDataException>(()=>LocalInventorySortCatalog.Parse(bad));
        return Task.CompletedTask;
    }
}
