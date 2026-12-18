using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static class WeiyangAttributeTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Weiyang carrying uses only worn real inventory weight and prepared native column scaling",Scaling);
        yield return ("Weiyang carrying enforces signed jade limits without changing character base stats",Limits);
        yield return ("Weiyang carrying reuses catalog for character growth and recalculates after jade movement",Changes);
    }
    private sealed class Catalog:ILocalWeiyangOddCatalog,ILocalAssetCarryPolicy
    {
        public bool Missing;public readonly LocalWeiyangOddSource Source=new("synthetic.etc",new('A',64));
        public long GoldCarryLimit(byte level)=>uint.MaxValue;public long ItemWeight(uint id)=>1000;
        public LocalWeiyangOddOptionDefinition? GetOption(string key,string slot)=>!Missing&&key=="inventory max weight"&&slot=="[real]"?new(key,slot,[-5,5,0,0,1000,300001157,0],Source):null;
        public LocalWeiyangOddTemplate? GetTemplate(uint id)=>null;public LocalWeiyangOddOptionResources GetOptionResources()=>throw new NotSupportedException();
        public LocalWeiyangOddFloorPool? GetFloorPool(int floor)=>throw new NotSupportedException();public LocalWeiyangOddCompoundResources GetCompoundResources()=>throw new NotSupportedException();
        public LocalWeiyangOddSealResources GetSealResources()=>throw new NotSupportedException();public LocalWeiyangOddDisjointResources GetDisjointResources()=>throw new NotSupportedException();
    }
    private sealed class Fixture
    {
        public readonly Catalog Catalog=new();public readonly LocalAccountSnapshot Account;public LocalAssetsSnapshot Assets;
        public Fixture(int value=2)
        {
            var character=new LocalCharacter(1,0,"未央",0,100,0,0,new(ImmutableDictionary<string,long>.Empty.Add("inventory_limit",1000)),125,0,500,330,0,0,new('A',64));
            var owner=Guid.NewGuid();Account=new("local",owner,1,LocalEntryPhase.TownReady,[character],character);
            var odd=new LocalItemTemplate(100,LocalItemKind.WeiyangOdd,0,99,ushort.MaxValue,1,0,1,ushort.MaxValue,new('A',64))
                {WeaponQualification=LocalWeaponQualification.None,Weiyang=new(0,2,"[sealing]")};
            var stack=new LocalItemTemplate(11,LocalItemKind.Stackable,121,176,ushort.MaxValue,1000,0,1,ushort.MaxValue,new('A',64));
            Assets=new(owner,1,1,0,[]){BagExpansion=0,Items=[new(Guid.NewGuid(),odd,1,47,200,new(1,0){WeiyangOdd=new(null,new(49,value,0))},ImmutableArray.Create(new byte[119]),[]),
                new(Guid.NewGuid(),stack,2,0,121,new(0,0),ImmutableArray.Create(new byte[119]),[])]};
            Assets=Assets with {CarryLimits=new(Catalog,LocalAssetCarryingRules.MaximumWeight(character,Assets,Catalog),Catalog)};
        }
    }
    private static Task Scaling()
    {
        var f=new Fixture();Check.Equal(2000L,LocalWeiyangAttributeRules.InventoryWeightBonus(f.Assets,f.Catalog));
        Check.Equal(3000L,LocalAssetCarryingRules.MaximumWeight(f.Account.Selected!,f.Assets));
        Check.Throws<InvalidDataException>(()=>LocalWeiyangAttributeRules.InventoryWeightBonus(f.Assets,null));
        f.Catalog.Missing=true;Check.Throws<InvalidDataException>(()=>LocalWeiyangAttributeRules.InventoryWeightBonus(f.Assets,f.Catalog));f.Catalog.Missing=false;
        var bag=f.Assets with {Items=f.Assets.Items.SetItem(0,f.Assets.Items[0] with {Slot=0})};Check.Equal(0L,LocalWeiyangAttributeRules.InventoryWeightBonus(bag,null));
        var other=f.Assets with {Items=f.Assets.Items.SetItem(0,f.Assets.Items[0] with {Attributes=new(1,0){WeiyangOdd=new(new(19,1,0))}})};
        Check.Equal(0L,LocalWeiyangAttributeRules.InventoryWeightBonus(other,null));return Task.CompletedTask;
    }
    private static Task Limits()
    {
        var f=new Fixture();var next=f.Assets with {Items=f.Assets.Items.SetItem(1,f.Assets.Items[1] with {Count=3})};
        LocalAssetCarryingRules.ValidateTransition(f.Account,f.Assets,next);
        var tooHeavy=next with {Items=next.Items.SetItem(1,next.Items[1] with {Count=4})};
        Check.Throws<InvalidDataException>(()=>LocalAssetCarryingRules.ValidateTransition(f.Account,f.Assets,tooHeavy));
        Check.Equal(1000L,f.Account.Selected!.Stats.Get("inventory_limit"));
        var negative=new Fixture(-1);Check.Equal(-1000L,LocalWeiyangAttributeRules.InventoryWeightBonus(negative.Assets,negative.Catalog));
        Check.Equal(0L,LocalAssetCarryingRules.MaximumWeight(negative.Account.Selected!,negative.Assets));
        Check.Throws<InvalidDataException>(()=>LocalAssetCarryingRules.ValidateTransition(negative.Account,negative.Assets,negative.Assets with {Items=negative.Assets.Items.SetItem(1,negative.Assets.Items[1] with {Count=3})}));
        LocalAssetCarryingRules.ValidateTransition(negative.Account,negative.Assets,negative.Assets with {Items=negative.Assets.Items.SetItem(1,negative.Assets.Items[1] with {Count=1})});return Task.CompletedTask;
    }
    private static Task Changes()
    {
        var f=new Fixture();var grown=f.Account.Selected! with {Stats=new(f.Account.Selected!.Stats.Values.SetItem("inventory_limit",2000))};
        var next=f.Assets with {Items=f.Assets.Items.SetItem(1,f.Assets.Items[1] with {Count=4})};
        LocalAssetCarryingRules.ValidateTransition(f.Account,f.Assets,next,grown);
        Check.Equal(4000L,LocalAssetCarryingRules.MaximumWeight(grown,next));
        var unequipped=f.Assets with {Items=f.Assets.Items.SetItem(0,f.Assets.Items[0] with {Slot=0})};
        Check.Equal(1000L,LocalAssetCarryingRules.MaximumWeight(f.Account.Selected!,unequipped));
        var changed=f.Assets with {Items=f.Assets.Items.SetItem(0,f.Assets.Items[0] with {Attributes=new(1,0){WeiyangOdd=new(new(49,5,0))}}),BagExpansion=8};
        Check.Equal(16000L,LocalAssetCarryingRules.MaximumWeight(f.Account.Selected!,changed));return Task.CompletedTask;
    }
}
