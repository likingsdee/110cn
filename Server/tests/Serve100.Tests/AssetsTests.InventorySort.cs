using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class AssetsTests
{
    private static Task GoldenBookStacks()
    {
        var account=Account(null);
        // Existing assets and durable receipts keep the stack limit captured from the server PVF.
        var template=new LocalItemTemplate(10147774,LocalItemKind.Stackable,65,120,ushort.MaxValue,1,0,1,1,new('A',64));
        var saved=System.Text.Json.JsonSerializer.Serialize(template);
        Check.Equal(1U,System.Text.Json.JsonDocument.Parse(saved).RootElement.GetProperty("StackLimit").GetUInt32());
        Check.Equal(1000U,System.Text.Json.JsonSerializer.Deserialize<LocalItemTemplate>(saved)!.StackLimit);
        LocalItemAsset Book(ushort slot,uint count=1)=>new(Guid.NewGuid(),template,count,0,slot,
            new(0,0,Binding:1,ExpiresAt:2000000000),Raw(),[]);
        var first=Book(66,999);var second=Book(70,2);var third=Book(71);
        var other=Book(72) with{Template=template with{TemplateId=8238,StackLimit=1000}};
        var expiry=Book(73) with{Attributes=first.Attributes with{ExpiresAt=2000000001}};
        var locked=Book(75) with{Attributes=first.Attributes with{Locked=true}};
        var bound=Book(76) with{Attributes=first.Attributes with{Binding=0}};
        var detail=Book(77) with{Detail=[1]};
        var opaque=Book(78) with{Raw119=first.Raw119.SetItem(70,1)};
        var quick=Book(3);
        var before=new LocalAssetsSnapshot(account.OwnerGuid,1,1,0,[]){Items=[first,second,third,other,expiry,locked,bound,detail,opaque,quick]};
        var after=LocalInventorySortRules.Plan(account,before,new(2,0));
        var byId=after.Items.ToDictionary(x=>x.InstanceId);
        Check.Equal(1000U,byId[first.InstanceId].Count);
        Check.Equal(2U,byId[second.InstanceId].Count);
        Check.True(!byId.ContainsKey(third.InstanceId));
        foreach(var row in new[]{other,expiry,locked,bound,detail,opaque,quick})
            Check.True(LocalItemRules.Same(row with{Slot=byId[row.InstanceId].Slot},byId[row.InstanceId]));
        Check.Equal(locked.Slot,byId[locked.InstanceId].Slot);Check.Equal(quick.Slot,byId[quick.InstanceId].Slot);
        var updated=LocalAssetsRules.ProposedGameplayAccount(account,before,account.Selected!,after);
        Check.True(ReferenceEquals(after,LocalInventorySortRules.Plan(updated,after,new(2,0))));
        return Task.CompletedTask;
    }

    private static Task InventorySortRules()
    {
        var account=Account(null);
        var template=new LocalItemTemplate(123,LocalItemKind.Stackable,65,120,ushort.MaxValue,100,0,1,1,new('A',64));
        LocalItemAsset Stack(ushort slot,uint count=1,bool locked=false)=>new(Guid.NewGuid(),template,count,0,slot,
            new(0,0,Binding:1,ExpiresAt:2000000000,Locked:locked),Raw(),[1,2,3]);
        var quick=Stack(3,2);var locked=Stack(66,4,true);var a=Stack(78,6);var b=Stack(95,8);
        var cargo=Stack(20) with {Location=2};
        var weapon=new LocalWeaponAsset(Weapon(),0,45,Raw());
        var before=new LocalAssetsSnapshot(account.OwnerGuid,1,1,0,[weapon]){Items=[quick,locked,a,b,cargo]};
        var next=LocalInventorySortRules.Plan(account,before,new(2,0));
        Check.Equal(1L,next.Revision);Check.Equal(before.Gold,next.Gold);
        foreach(var row in LocalItemRules.All(before))
        {
            ushort expected=row.InstanceId==a.InstanceId?(ushort)65:row.InstanceId==b.InstanceId?(ushort)67:row.Slot;
            Check.True(LocalItemRules.Same(row with {Slot=expected},LocalItemRules.All(next).Single(x=>x.InstanceId==row.InstanceId)));
        }
        var nextAccount=LocalAssetsRules.ProposedGameplayAccount(account,before,account.Selected!,next);
        Check.True(ReferenceEquals(next,LocalInventorySortRules.Plan(nextAccount,next,new(2,0))));
        foreach(var command in new[]{new LocalInventorySortCommand(99,0),new(2,1),new(2,uint.MaxValue)})
            Check.Throws<InvalidDataException>(()=>LocalInventorySortRules.Plan(account,before,command));
        Check.Equal((ushort)78,before.Items.Single(x=>x.InstanceId==a.InstanceId).Slot);
        // Sparse weapons use their original full UID/core/attributes, with no template recreation.
        var equipment=LocalInventorySortRules.Plan(account,before,new(1,0));
        Check.Equal((ushort)9,equipment.Weapons.Single().Slot);
        Check.Equal(weapon.Weapon,equipment.Weapons.Single().Weapon);
        Check.Bytes(weapon.Raw119.ToArray(),equipment.Weapons.Single().Raw119.ToArray());
        var empty=before with {Weapons=[],Items=[]};
        Check.True(ReferenceEquals(empty,LocalInventorySortRules.Plan(account,empty,new(1,0))));
        var cargoLock=Stack(1,4,true) with {Location=2};var otherCargo=Stack(34,9) with {Location=2};
        var sharedCargo=Stack(4,5) with {Location=12};
        var personal=before with {Weapons=[weapon with {Location=2,Slot=100}],Items=[quick,locked,cargo,cargoLock,otherCargo,b,sharedCargo],AccountCargoCapacity=8};
        var sorted=LocalInventorySortRules.Plan(account,personal,new(20,0){List=2});
        foreach(var row in LocalItemRules.All(personal))
        {
            ushort destination=row.InstanceId==cargo.InstanceId?(ushort)2:row.InstanceId==otherCargo.InstanceId?(ushort)3:
                row.InstanceId==weapon.Weapon.InstanceId?(ushort)0:row.Slot;
            Check.True(LocalItemRules.Same(row with {Slot=destination},LocalItemRules.All(sorted).Single(x=>x.InstanceId==row.InstanceId)));
        }
        Check.Equal(personal.AccountRevision,sorted.AccountRevision);Check.Equal(personal.Gold,sorted.Gold);Check.Equal(personal.Cera,sorted.Cera);
        var sortedAccount=LocalAssetsRules.ProposedGameplayAccount(account,personal,account.Selected!,sorted);
        Check.True(ReferenceEquals(sorted,LocalInventorySortRules.Plan(sortedAccount,sorted,new(20,0){List=2})));
        foreach(var request in new[]{new LocalInventorySortCommand(1,0){List=2},new(20,1){List=2},new(20,1){List=12}})
            Check.Throws<InvalidDataException>(()=>LocalInventorySortRules.Plan(account,personal,request));
        Check.True(ReferenceEquals(empty,LocalInventorySortRules.Plan(account,empty,new(20,0){List=2})));
        Check.Throws<InvalidDataException>(()=>LocalInventorySortRules.Plan(account,empty with {PersonalCargoCapacity=0},new(20,0){List=2}));
        var accountSort=new LocalInventorySortCommand(20,0){List=12};
        Check.Throws<InvalidDataException>(()=>LocalInventorySortRules.Plan(account,empty,accountSort));
        var later=Stack(0) with {Location=12,Template=template with {TemplateId=200}};
        var fixedRow=Stack(1,2,true) with {Location=12};
        var earlier=Stack(2) with {Location=12};
        var packed=personal with {Items=[cargo,later,fixedRow,earlier]};
        var sharedSorted=LocalInventorySortRules.Plan(account,packed,accountSort);
        foreach(var row in LocalItemRules.All(packed))
        {
            ushort destination=row.InstanceId==earlier.InstanceId?(ushort)0:row.InstanceId==later.InstanceId?(ushort)2:row.Slot;
            Check.True(LocalItemRules.Same(row with {Slot=destination},LocalItemRules.All(sharedSorted).Single(x=>x.InstanceId==row.InstanceId)));
        }
        return Task.CompletedTask;
    }

    private static Task Client110SpecialAndWeiyangSortLock()
    {
        var avatarTpl=SpecialAssetsTests.Template(LocalSpecialItemKind.Avatar,0,417560066);
        var avatar=new LocalSpecialAsset(Guid.NewGuid(),avatarTpl,1,1,new(12345,35),new byte[153].ToImmutableArray(),
            new LocalAvatarDetail(Guid.NewGuid(),[],[],0));
        var avatar2=new LocalSpecialAsset(Guid.NewGuid(),avatarTpl,1,2,new(12346,35),new byte[153].ToImmutableArray(),
            new LocalAvatarDetail(Guid.NewGuid(),[],[],0));
        var account=Account(null);
        var character=account.Selected! with
        {
            Gameplay=account.Selected!.Gameplay with
            {
                SpecialAssets=new([avatar,avatar2])
            }
        };
        account=account with {Characters=[character],Selected=character};
        var petSupplyTpl=new LocalItemTemplate(10327000,LocalItemKind.Stackable,216,271,ushort.MaxValue,1000,0,1,ushort.MaxValue,new('B',64)){PetConsumable=true};
        var petSupplyItem=new LocalItemAsset(Guid.NewGuid(),petSupplyTpl,5,7,216,new(0,0),new byte[119].ToImmutableArray(),[]);
        var before=new LocalAssetsSnapshot(account.OwnerGuid,1,1,0,[]){Items=[petSupplyItem]};

        // list=1 时装栏整理锁定与解锁 + ValidateSpecialTransition 豁免
        var lockedChar=LocalInventorySortRules.PlanClient110SpecialBagSortLock(account,before,new(1,1,true));
        var lockedAvatar=lockedChar.Gameplay.SpecialAssets.Items.Single(x=>x.InstanceId==avatar.InstanceId);
        Check.Equal((byte)1,lockedAvatar.Core153[LocalInventorySortRules.Client110BagSortLockOffset]);
        LocalSpecialAssetsRules.ValidateSpecialTransition(character.Gameplay,lockedChar.Gameplay);

        // 置换整理跳过已整理锁定的时装槽位 1，仅移动未锁定槽位 2 -> 0
        var lockedAccount=account with {Characters=[lockedChar],Selected=lockedChar};
        var sortedChar=LocalInventorySortRules.PlanClient110SpecialPermutation(lockedAccount,before,new(1,0,[2,1,0]));
        Check.Equal((ushort)1,sortedChar.Gameplay.SpecialAssets.Items.Single(x=>x.InstanceId==avatar.InstanceId).Slot);
        Check.Equal((ushort)0,sortedChar.Gameplay.SpecialAssets.Items.Single(x=>x.InstanceId==avatar2.InstanceId).Slot);

        // 解锁后恢复 0
        var unlockedChar=LocalInventorySortRules.PlanClient110SpecialBagSortLock(lockedAccount,before,new(1,1,false));
        Check.Equal((byte)0,unlockedChar.Gameplay.SpecialAssets.Items.Single(x=>x.InstanceId==avatar.InstanceId).Core153[LocalInventorySortRules.Client110BagSortLockOffset]);

        // list=7 宠物饲料区（slot>=216）整理锁定走 Raw119[0x60]
        var lockedSupply=LocalInventorySortRules.PlanClient110BagSortLock(before,new(7,216,true));
        Check.Equal((byte)1,lockedSupply.Items.Single(x=>x.InstanceId==petSupplyItem.InstanceId).Raw119[LocalInventorySortRules.Client110BagSortLockOffset]);
        return Task.CompletedTask;
    }
}
