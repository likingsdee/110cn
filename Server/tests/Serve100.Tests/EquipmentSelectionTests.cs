using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static class EquipmentSelectionTests
{
    internal static readonly string Hash=new('A',64),TargetHash=new('B',64),CostHash=new('C',64);
    internal const uint Pants=900016,Weapon=900012,TransferPants=900116,TransferWeapon=900112,Remodel=900222,
        Material=910001,Coupon=910002;
    internal static readonly ushort[] WearSlots=[12,14,15,16,17,18,19,20,21,22,23,25];
    internal static readonly Templates Items=new();
    internal sealed record State(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets);
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Selection weighted boundaries charge once and keep the candidate separate from the active item",WeightedCandidates);
        yield return("Selection apply needs the exact committed candidate receipt and current owner revision scene and instance",ApplyProof);
        yield return("Selection applies the last paid candidate once across online luck ticks",()=>EquipmentSelectionTransactionTests.ApplyAfterLuck());
        yield return("Selection native lobby applies the last paid candidate once across online luck ticks",()=>EquipmentSelectionTransactionTests.ApplyAfterLuck(nativeLobby:true));
        yield return("Selection maximum requires a prior active result and uses sparse same-group maximum identities",MaximumAndVoucher);
        yield return("Selection maximum consumes an unexpired dated voucher and rejects expired or locked sources",DatedVoucher);
        yield return("Selection group replacement preserves grade and consumes its exact material source",GroupReplacement);
        yield return("Selection transfer maps destination ability identities and authorizes exactly both changed instances",Transfer);
        yield return("Selection eternal transfer preserves the exact shared-list ability among same-group same-grade alternatives",EternalTransfer);
        yield return("Selection armor texture change remaps its applied ability and resource owner while preserving the equipment UID",TextureSelection);
        yield return("Selection refuses incomplete gear invalid scope locked opaque stale or unaffordable sources",Rejections);
        yield return("Remodel selection draws available lanes independently while preserving its known five-byte detail",RemodelLanes);
    }
    internal sealed class Templates(long? couponExpiration=null):ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id)
        {
            if(id is Material or Coupon)return new(id,LocalItemKind.Stackable,id==Coupon?(ushort)65:(ushort)121,
                id==Coupon?(ushort)120:(ushort)176,ushort.MaxValue,10000,0,1,ushort.MaxValue,Hash)
                {PvfGiftItem=id==Coupon&&couponExpiration is not null,ResourceExpiration=id==Coupon?couponExpiration:null};
            ushort slot=Slot(id);if(slot==0)return null;
            return new(id,slot==12?LocalItemKind.Weapon:LocalItemKind.Equipment,9,64,slot,1,45,100,ushort.MaxValue,
                id is TransferPants or TransferWeapon?TargetHash:Hash)
                {WornSlotIsNative=slot!=12,WeaponQualification=LocalWeaponQualification.None};
        }
    }
    private static ushort Slot(uint id)=>id switch
    {
        TransferPants=>16,TransferWeapon=>12,Remodel=>22,
        _=>id>=900000&&id<=900025&&WearSlots.Contains((ushort)(id-900000))?(ushort)(id-900000):(ushort)0
    };
    private static string EquipmentType(ushort slot)=>slot switch{12=>"[weapon]",16=>"[pants]",21=>"[ring]",22=>"[support]",_=>"[coat]"};
    internal sealed class Catalog:ILocalEquipmentCraftCatalog
    {
        private readonly uint _coupon;
        private readonly bool _requireSingle;
        private readonly string _couponHash;
        internal readonly Dictionary<uint,LocalEquipmentSelectionDefinition> Definitions=[];
        internal readonly Dictionary<uint,int> Rarities=[];
        public Catalog(uint coupon=Coupon,bool requireSingle=true,string? couponHash=null)
        {
            _coupon=coupon;_requireSingle=requireSingle;_couponHash=couponHash??Hash;
            foreach(uint id in new[]{Weapon,Pants,900021u,900022u,TransferPants,TransferWeapon,Remodel})
            {
                var template=Items.Get(id)!;bool target=id is TransferPants or TransferWeapon;
                var lanes=id==Remodel?ImmutableArray.Create(Lane(0),Lane(1,"remodel",6),Lane(2,"remodel",7))
                    :ImmutableArray.Create(Lane(0,target:target));
                Definitions[id]=new(id,template.ResourceHash,id==Remodel?"remodel":"change epic",EquipmentType(template.WornSlot),
                    template.Kind==LocalItemKind.Weapon?"ssword":"armor",100,4,"[trade]",lanes);
            }
        }
        private static LocalEquipmentSelectionLane Lane(byte ordinal,string? condition=null,int level=0,bool target=false)
        {
            byte Id(int value)=>checked((byte)(value+(target?100:ordinal)));
            LocalEquipmentSelectionOption Option(byte group,byte grade,int id,int weight)=>new(group,grade,Id(id),weight,CostHash,$"g{group} grade{grade}","Synthetic selection option");
            return new(ordinal,checked((ushort)(1+ordinal+(target?100:0))),Id(100),condition,level,
                [Option(1,0,100,0),Option(1,1,11,200000),Option(1,3,41,300000),Option(1,5,97,0),
                 Option(2,1,17,200000),Option(2,3,65,300000),Option(2,5,83,0)]);
        }
        public LocalEquipmentSelectionDefinition? FindSelection(uint id)=>Definitions.GetValueOrDefault(id);
        public LocalEquipmentSelectionBlessingDefinition? FindSelectionBlessing(uint id)=>id==_coupon?new(id,_couponHash,_requireSingle):null;
        public LocalEquipmentSelectionCost QuoteSelection(LocalEquipmentSelectionDefinition definition,byte operation,byte mode,uint coupon=0)
        {
            return (operation,mode) switch
            {
                (0,0)=>new(100,ImmutableDictionary<uint,uint>.Empty.Add(Material,2),CostHash),
                (0,1)=>new(300,ImmutableDictionary<uint,uint>.Empty.Add(Material,3),CostHash),
                (0,2) when coupon==_coupon=>new(0,ImmutableDictionary<uint,uint>.Empty.Add(_coupon,1),CostHash),
                (1,0)=>new(0,ImmutableDictionary<uint,uint>.Empty,CostHash),
                (2,0)=>new(80,ImmutableDictionary<uint,uint>.Empty.Add(Material,1),CostHash),
                (3,0)=>new(50,ImmutableDictionary<uint,uint>.Empty.Add(Material,1),CostHash),
                _=>throw new InvalidDataException("Synthetic selection price unavailable")
            };
        }
        public void RequireSelectionAccess(LocalCharacter character){}
        public LocalEquipmentCraftEquipmentDefinition? FindEquipment(uint id)=>Items.Get(id) is {Kind:not LocalItemKind.Stackable} item
            ?new(id,item.ResourceHash,EquipmentType(item.WornSlot),checked((short)item.WornSlot),100,106,Rarities.GetValueOrDefault(id,4))
                {CanRemodel=id==Remodel,RemodelGroup=id==Remodel?1:0}:null;
        public LocalEquipmentEnchantDefinition? FindEnchant(uint id)=>null;
        public LocalEquipmentCraftQuote QuoteUpgrade(LocalEquipmentCraftEquipmentDefinition equipment,byte level,LocalEquipmentCraftMethod method)=>throw new NotSupportedException();
        public LocalEquipmentCraftQuote QuoteForge(LocalEquipmentCraftEquipmentDefinition equipment,byte level)=>throw new NotSupportedException();
        public void RequireAccess(LocalCharacter character,LocalEquipmentCraftCommand command){}
    }
    internal static State Fixture()
    {
        var character=new LocalCharacter(1,0,"SelectTest",0,100,0,5,new(ImmutableDictionary<string,long>.Empty),38,0,450,234,0,0,Hash)
            {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {Hp=100}}};
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character);
        var rows=WearSlots.Select(slot=>Asset(900000u+slot,3,slot)).ToList();
        rows.Add(Asset(TransferPants,0,9));rows.Add(Asset(TransferWeapon,0,10));
        rows.Add(LocalEquipmentCraftRules.WithAttributes(Asset(Remodel,0,11),new(123456,45,7)) with {Detail=[1,2,3,4,5]});
        rows.Add(Asset(Material,0,121,100));rows.Add(Asset(Coupon,0,65));
        var assets=LocalItemRules.WithItems(new(account.OwnerGuid,account.Epoch,character.Id,character.Revision,[]){Gold=10000},rows);
        return Match(account,assets);
    }
    internal static LocalItemAsset Asset(uint id,byte list,ushort slot,uint count=1)=>new(Guid.NewGuid(),Items.Get(id)!,count,list,slot,
        new(id is Material or Coupon?0u:123456u,id is Material or Coupon?(ushort)0:(ushort)45),new byte[119].ToImmutableArray(),[]);
    internal static State Match(LocalAccountSnapshot account,LocalAssetsSnapshot assets)
    {
        var selected=account.Selected! with {Weapon=assets.Equipped,Worn=assets.Worn};
        return new(account with {Selected=selected,Characters=account.Characters.Select(c=>c.Id==selected.Id?selected:c).ToImmutableArray()},assets);
    }
    internal static LocalItemAsset Item(LocalAssetsSnapshot assets,uint id)=>LocalItemRules.All(assets).Single(row=>row.Template.TemplateId==id);
    internal static State Change(State state,uint id,Func<LocalItemAsset,LocalItemAsset> change)
        =>Match(state.Account,LocalItemRules.WithItems(state.Assets,LocalItemRules.All(state.Assets).Select(row=>row.Template.TemplateId==id?change(row):row)));
    internal static State Active(State state,uint id,byte first)=>Change(state,id,row=>LocalEquipmentSelectionCore.WithState(row,new(first,0,0,0,row.Template.ResourceHash)));
    internal static LocalEquipmentCraftCommand Command(LocalAssetsSnapshot assets,uint id=Pants,byte operation=0,byte mode=0,int roll=0)
    {
        var row=Item(assets,id);return new(1,LocalEquipmentCraftMethod.Selection,row.Location,row.Slot,id,Mode:mode)
            {SelectionOperation=operation,SelectionRolls=new(roll,0,0,0)};
    }
    internal static LocalEquipmentCraftPlan Plan(State state,LocalEquipmentCraftCommand command,Catalog? catalog=null,int? draw=null)
        =>LocalEquipmentCraftRules.Plan(state.Account,state.Assets,command,catalog??new Catalog(),Items,draw??command.SelectionRolls?.First??0);
    internal static State Commit(State before,LocalEquipmentCraftPlan plan)
    {
        long revision=checked(before.Assets.Revision+1);
        var next=plan.Assets with {Revision=revision,Receipts=plan.Assets.Receipts.ToImmutableDictionary(pair=>pair.Key,pair=>
            before.Assets.Receipts.ContainsKey(pair.Key)?pair.Value:pair.Value with {Revision=revision})};
        return new(LocalAssetsRules.ProposedGameplayAccount(before.Account,before.Assets,before.Account.Selected!,next),next);
    }
    internal static LocalEquipmentSelectionPending Pending(State paid,LocalEquipmentCraftPlan plan)
    {
        var result=plan.Result.SelectionResult!;var row=LocalItemRules.All(paid.Assets).Single(row=>row.InstanceId==result.InstanceId);
        return new(paid.Account.OwnerGuid,paid.Account.Epoch,paid.Assets.CharacterId,paid.Assets.Revision,paid.Assets.AccountRevision,
            row.InstanceId,row.Location,row.Slot,row.Template.TemplateId,result.Candidate,LocalEquipmentCraftRules.SelectionScene(paid.Account),
            $"equipment-craft:{paid.Assets.CharacterId}:{paid.Assets.Revision}");
    }
    private static Task WeightedCandidates()
    {
        var before=Fixture();var original=Item(before.Assets,Pants);
        foreach(var (roll,ability) in new[]{(0,11),(199999,11),(200000,41),(499999,41),(500000,17),(699999,17),(700000,65),(999999,65)})
        {
            var plan=Plan(before,Command(before.Assets,roll:roll));var result=plan.Result.SelectionResult!;
            Check.True(LocalItemRules.SameAssets(plan.Assets,Plan(before,Command(before.Assets,roll:roll)).Assets));
            Check.True(result.Pending);Check.True(result.Active is null);Check.Equal((byte)ability,result.Candidate!.First);
            Check.True(LocalItemRules.Same(original,Item(plan.Assets,Pants)));Check.Equal(before.Assets.Gold-100,plan.Assets.Gold);
            Check.Equal(98u,Item(plan.Assets,Material).Count);Check.Equal(1,plan.Assets.Receipts.Count);
            _=LocalEquipmentCraftRules.ValidateTransition(before.Account,before.Assets,before.Account.Selected!,plan.Assets,new Catalog(),Items);
            var cold=JsonSerializer.Deserialize<LocalAssetsSnapshot>(JsonSerializer.Serialize(plan.Assets))!;
            Check.True(LocalItemRules.SameAssets(plan.Assets,cold));
        }
        return Task.CompletedTask;
    }
    private static Task ApplyProof()
    {
        var before=Active(Active(Fixture(),Pants,11),Weapon,17);var generated=Plan(before,Command(before.Assets,roll:200000));
        Check.Equal((byte)11,Item(generated.Assets,Pants).Attributes.Selection!.First);
        var paid=Commit(before,generated);var pending=Pending(paid,generated);
        var apply=Command(paid.Assets,operation:1) with {SelectionPending=pending};var applied=Plan(paid,apply);
        Check.Equal((byte)41,Item(applied.Assets,Pants).Attributes.Selection!.First);Check.True(!applied.Result.SelectionResult!.Pending);
        var target=Item(paid.Assets,Pants).InstanceId;
        foreach(var untouched in LocalItemRules.All(paid.Assets).Where(row=>row.InstanceId!=target))
            Check.True(LocalItemRules.Same(untouched,LocalItemRules.All(applied.Assets).Single(row=>row.InstanceId==untouched.InstanceId)),
                "Applying selection must preserve every unrelated item, including existing selection state");
        Check.Equal(paid.Assets.Gold,applied.Assets.Gold);Check.Equal(Item(paid.Assets,Material).Count,Item(applied.Assets,Material).Count);
        foreach(var bad in new[]{pending with {Owner=Guid.NewGuid()},pending with {Epoch=pending.Epoch+1},
            pending with {CharacterId=2},pending with {Revision=pending.Revision-1},pending with {AccountRevision=pending.AccountRevision+1},
            pending with {InstanceId=Guid.NewGuid()},pending with {List=0},pending with {Slot=17},pending with {TemplateId=Weapon},
            pending with {Scene="other scene"},pending with {ReceiptKey="equipment-craft:1:0"},
            pending with {Candidate=pending.Candidate! with {First=65}}})
            Check.Throws<InvalidDataException>(()=>Plan(paid,apply with {SelectionPending=bad}));
        Check.Throws<InvalidDataException>(()=>Plan(paid,apply with {SelectionPending=null}));
        var noReceipt=paid with {Assets=paid.Assets with {Receipts=ImmutableDictionary<string,LocalRewardReceipt>.Empty}};
        Check.Throws<InvalidDataException>(()=>Plan(noReceipt,apply));
        var receipt=paid.Assets.Receipts[pending.ReceiptKey];var paidResult=JsonSerializer.Deserialize<LocalEquipmentCraftResult>(receipt.Result)!;
        var forged=paid with {Assets=paid.Assets with {Receipts=paid.Assets.Receipts.SetItem(receipt.Key,receipt with
            {Result=JsonSerializer.Serialize(paidResult with {SelectionResult=paidResult.SelectionResult! with {Candidate=pending.Candidate! with {First=65}}})})}};
        Check.Throws<InvalidDataException>(()=>Plan(forged,apply));
        var committed=Commit(paid,applied);Check.Throws<InvalidDataException>(()=>Plan(committed,apply));
        var next=Plan(paid,Command(paid.Assets,roll:700000));
        Check.Equal((byte)65,next.Result.SelectionResult!.Candidate!.First);Check.Equal(paid.Assets.Gold-100,next.Assets.Gold);
        Check.Equal((byte)11,Item(next.Assets,Pants).Attributes.Selection!.First);
        return Task.CompletedTask;
    }
    private static Task MaximumAndVoucher()
    {
        var empty=Fixture();
        foreach(byte mode in new byte[]{1,2})Check.Throws<InvalidDataException>(()=>Plan(empty,Command(empty.Assets,mode:mode)));
        var before=Active(empty,Pants,11);var master=Plan(before,Command(before.Assets,mode:1));
        Check.Equal((byte)97,Item(master.Assets,Pants).Attributes.Selection!.First);Check.Equal(before.Assets.Gold-300,master.Assets.Gold);
        Check.Equal(97u,Item(master.Assets,Material).Count);Check.True(!master.Result.SelectionResult!.Pending);
        Check.True(!string.IsNullOrWhiteSpace(master.Result.SelectionResult.Notice));
        var coupon=Plan(before,Command(before.Assets,mode:2));Check.Equal((byte)97,Item(coupon.Assets,Pants).Attributes.Selection!.First);
        Check.Equal(before.Assets.Gold,coupon.Assets.Gold);Check.True(!LocalItemRules.All(coupon.Assets).Any(row=>row.Template.TemplateId==Coupon));
        Check.Equal(Item(before.Assets,Material).Count,Item(coupon.Assets,Material).Count);
        var bag=Change(Active(before,TransferPants,111),TransferPants,row=>row with {Slot=9});
        Check.Equal((byte)197,Item(Plan(bag,Command(bag.Assets,TransferPants,mode:2)).Assets,TransferPants).Attributes.Selection!.First);
        foreach(var invalid in new[]{Change(before,Coupon,row=>row with {Count=2}),Change(before,Coupon,row=>row with {Attributes=row.Attributes with {Locked=true}})})
            Check.Throws<InvalidDataException>(()=>Plan(invalid,Command(invalid.Assets,mode:2)));
        var maximum=Active(before,Pants,97);Check.Throws<InvalidDataException>(()=>Plan(maximum,Command(maximum.Assets,mode:1)));
        return Task.CompletedTask;
    }
    private static Task DatedVoucher()
    {
        var initial=Active(Fixture(),Pants,11);
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        foreach(long expiry in new[]{now+3600,now-1})
        {
            var templates=new Templates(expiry);
            var before=Change(initial,Coupon,row=>
            {
                var raw=row.Raw119.ToArray();System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(56),checked((int)expiry));
                return row with {Template=templates.Get(Coupon)!,Attributes=row.Attributes with {ExpiresAt=expiry},Raw119=raw.ToImmutableArray()};
            });
            Check.True(LocalItemRules.OrdinaryNew(Item(before.Assets,Coupon)));
            var command=Command(before.Assets,mode:2);var catalog=new Catalog();
            if(expiry<now)
            {
                Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(before.Account,before.Assets,command,catalog,templates,0));
                continue;
            }
            var plan=LocalEquipmentCraftRules.Plan(before.Account,before.Assets,command,catalog,templates,0);
            Check.Equal((byte)97,Item(plan.Assets,Pants).Attributes.Selection!.First);
            Check.Equal(before.Assets.Gold,plan.Assets.Gold);
            Check.True(!LocalItemRules.All(plan.Assets).Any(x=>x.Template.TemplateId==Coupon));
            LocalEquipmentCraftRules.ValidateTransition(before.Account,before.Assets,before.Account.Selected!,plan.Assets,catalog,templates);
            var locked=Change(before,Coupon,row=>row with {Attributes=row.Attributes with {Locked=true}});
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(locked.Account,locked.Assets,command,catalog,templates,0));
        }
        return Task.CompletedTask;
    }
    private static Task GroupReplacement()
    {
        var before=Change(Active(Fixture(),Pants,41),Pants,row=>row with {Location=0,Slot=12});
        var command=Command(before.Assets,operation:2) with {Selection=65,SourceSlot=121};
        var plan=Plan(before,command);Check.Equal((byte)65,Item(plan.Assets,Pants).Attributes.Selection!.First);
        Check.Equal(before.Assets.Gold-80,plan.Assets.Gold);Check.Equal(99u,Item(plan.Assets,Material).Count);
        foreach(var invalid in new[]{command with {Selection=17},command with {Selection=41},command with {Selection=100},
            command with {Selection=255},command with {SourceSlot=122}})
            Check.Throws<InvalidDataException>(()=>Plan(before,invalid));
        return Task.CompletedTask;
    }
    private sealed class TextureCatalog(Catalog inner):ILocalEquipmentCraftCatalog
    {
        public LocalEquipmentSelectionDefinition? FindSelection(uint id)=>inner.FindSelection(id);
        public LocalEquipmentCraftEquipmentDefinition? FindEquipment(uint id)=>inner.FindEquipment(id);
        public LocalEquipmentEnchantDefinition? FindEnchant(uint id)=>null;
        public LocalEquipmentTextureDefinition? FindTexture(uint id)=>id==Pants?new(id,[Pants,TransferPants,Pants,Pants,Pants],CostHash):null;
        public LocalEquipmentTextureCost QuoteTexture(byte texture)=>new(100,ImmutableDictionary<uint,uint>.Empty.Add(Material,1),CostHash);
        public LocalEquipmentCraftQuote QuoteUpgrade(LocalEquipmentCraftEquipmentDefinition equipment,byte level,LocalEquipmentCraftMethod method)=>throw new NotSupportedException();
        public LocalEquipmentCraftQuote QuoteForge(LocalEquipmentCraftEquipmentDefinition equipment,byte level)=>throw new NotSupportedException();
        public void RequireAccess(LocalCharacter character,LocalEquipmentCraftCommand command){}
    }
    private static Task TextureSelection()
    {
        var before=Change(Active(Fixture(),Pants,41),Pants,row=>row with {Location=0,Slot=12});
        var source=Item(before.Assets,Pants);
        var command=new LocalEquipmentCraftCommand(1538,LocalEquipmentCraftMethod.Texture,0,source.Slot,Pants,Selection:1);
        var plan=LocalEquipmentCraftRules.Plan(before.Account,before.Assets,command,new TextureCatalog(new Catalog()),Items,0);
        var converted=LocalItemRules.All(plan.Assets).Single(row=>row.InstanceId==source.InstanceId);
        Check.Equal(TransferPants,converted.Template.TemplateId);Check.Equal((byte)141,converted.Attributes.Selection!.First);
        Check.Equal(TargetHash,converted.Attributes.Selection.SourceHash);Check.Equal(source.InstanceId,converted.InstanceId);
        Check.Bytes(source.Raw119.AsSpan()[6..].ToArray(),converted.Raw119.AsSpan()[6..].ToArray());
        Check.Equal(before.Assets.Gold-100,plan.Assets.Gold);
        LocalEquipmentCraftRules.ValidateTransition(before.Account,before.Assets,before.Account.Selected!,plan.Assets,new TextureCatalog(new Catalog()),Items);
        return Task.CompletedTask;
    }
    private static Task EternalTransfer()
    {
        // The actual eternal list1000 has several distinct abilities at the
        // same group and grade. Its globally shared list gives each ID meaning.
        var before=Active(Fixture(),Pants,65);var catalog=new Catalog();
        var shared=catalog.Definitions[Pants].Lanes[0] with {ListId=1000,
            Options=catalog.Definitions[Pants].Lanes[0].Options.Select(option=>option with {Group=1}).ToImmutableArray()};
        catalog.Definitions[Pants]=catalog.Definitions[Pants] with {Type="spring festival",Lanes=[shared]};
        catalog.Definitions[TransferPants]=catalog.Definitions[TransferPants] with {Type="spring festival",Lanes=[shared]};
        var plan=Plan(before,Command(before.Assets,operation:3) with {SourceList=0,SourceSlot=9},catalog);
        Check.Equal((byte)65,Item(plan.Assets,TransferPants).Attributes.Selection!.First);
        Check.True(Item(plan.Assets,Pants).Attributes.Selection is null);
        Check.Equal(before.Assets.Gold-50,plan.Assets.Gold);
        return Task.CompletedTask;
    }
    private static Task Transfer()
    {
        var before=Active(Fixture(),Pants,41);var source=Item(before.Assets,Pants);var target=Item(before.Assets,TransferPants);
        var command=Command(before.Assets,operation:3) with {SourceList=target.Location,SourceSlot=target.Slot};var catalog=new Catalog();
        var plan=Plan(before,command,catalog);var moved=Item(plan.Assets,TransferPants);
        Check.True(Item(plan.Assets,Pants).Attributes.Selection is null);Check.Equal((byte)141,moved.Attributes.Selection!.First);
        Check.Equal(TargetHash,moved.Attributes.Selection.SourceHash);Check.Equal(target.InstanceId,moved.InstanceId);
        Check.True(LocalItemRules.Same(source with {Attributes=source.Attributes with {Selection=null}},Item(plan.Assets,Pants)));
        Check.True(LocalItemRules.Same(target with {Attributes=target.Attributes with {Selection=moved.Attributes.Selection}},moved));
        var allowed=LocalEquipmentCraftRules.ValidateTransition(before.Account,before.Assets,before.Account.Selected!,plan.Assets,catalog,Items);
        Check.Equal(2,allowed.Count);Check.True(allowed.Contains(source.InstanceId)&&allowed.Contains(target.InstanceId));
        LocalAssetsRules.ValidateGameplayPlan(before.Account,before.Assets,before.Account.Selected!,plan.Assets,craftCatalog:catalog,craftTemplates:Items);
        var bag=Change(before,Pants,row=>row with {Location=0,Slot=12});
        bag=Match(bag.Account,LocalItemRules.WithItems(bag.Assets,LocalItemRules.All(bag.Assets).Where(row=>row.Template.TemplateId!=900014)));
        var bagPlan=Plan(bag,Command(bag.Assets,operation:3) with {SourceList=0,SourceSlot=9});
        Check.Equal((byte)141,Item(bagPlan.Assets,TransferPants).Attributes.Selection!.First);
        var forged=LocalItemRules.WithItems(plan.Assets,LocalItemRules.All(plan.Assets).Select(row=>row.InstanceId==target.InstanceId
            ?LocalEquipmentCraftRules.WithAttributes(row,row.Attributes with {Reinforcement=7}):row));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.ValidateTransition(before.Account,before.Assets,before.Account.Selected!,forged,catalog,Items));
        var stale=Change(before,TransferPants,row=>row with {InstanceId=Guid.NewGuid()});
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.ValidateTransition(stale.Account,stale.Assets,stale.Account.Selected!,plan.Assets,catalog,Items));
        catalog.Definitions[TransferPants]=catalog.Definitions[TransferPants] with {Type="spring festival"};
        Check.Throws<InvalidDataException>(()=>Plan(before,command,catalog));
        var weapons=Active(before,Weapon,41);var wrongWeapon=new Catalog();
        wrongWeapon.Definitions[TransferWeapon]=wrongWeapon.Definitions[TransferWeapon] with {WeaponType="katana"};
        var weaponCommand=Command(weapons.Assets,Weapon,3) with {SourceList=0,SourceSlot=10};
        Check.Throws<InvalidDataException>(()=>Plan(weapons,weaponCommand,wrongWeapon));
        return Task.CompletedTask;
    }
    private static Task Rejections()
    {
        var before=Fixture();
        foreach(var invalid in new[]{Change(before,Material,row=>row with {Count=1}),before with {Assets=before.Assets with {Gold=99}},
            Change(before,Pants,row=>row with {Attributes=row.Attributes with {Locked=true}}),
            Change(before,Pants,row=>row with {Raw119=row.Raw119.SetItem(101,1)}),Change(before,Pants,row=>row with {Detail=[1]}),
            Change(before,Pants,row=>row with {Location=2,Slot=0}),Change(before,Pants,row=>row with {Template=row.Template with {MinimumLevel=99}})})
            Check.Throws<InvalidDataException>(()=>Plan(invalid,Command(invalid.Assets)));
        var missing=Match(before.Account,LocalItemRules.WithItems(before.Assets,LocalItemRules.All(before.Assets).Where(row=>row.Template.TemplateId!=900014)));
        Check.Throws<InvalidDataException>(()=>Plan(missing,Command(missing.Assets)));
        Check.Throws<InvalidDataException>(()=>Plan(before,Command(before.Assets,900014)));
        var wrongRarity=new Catalog();wrongRarity.Rarities[900014]=2;
        Check.Throws<InvalidDataException>(()=>Plan(before,Command(before.Assets),wrongRarity));
        var supportedRarities=new Catalog();supportedRarities.Rarities[900014]=6;supportedRarities.Rarities[900015]=7;
        Check.True(Plan(before,Command(before.Assets),supportedRarities).Result.Succeeded);
        foreach(var invalid in new[]{Command(before.Assets) with {TemplateId=Weapon},Command(before.Assets,roll:-1),Command(before.Assets,roll:1000000),
            Command(before.Assets) with {SelectionRolls=new(0,1000000,0,0)},Command(before.Assets) with {SelectionRolls=null}})
            Check.Throws<InvalidDataException>(()=>Plan(before,invalid));
        Check.Throws<InvalidDataException>(()=>Plan(before,Command(before.Assets),draw:1));
        var retired=before with {Assets=before.Assets with {Owner=Guid.NewGuid()}};
        Check.Throws<LocalEntryLeaseException>(()=>Plan(retired,Command(retired.Assets)));
        return Task.CompletedTask;
    }
    private static Task RemodelLanes()
    {
        var before=Fixture();var command=Command(before.Assets,Remodel) with {SelectionRolls=new(0,500000,999999,0)};
        var plan=Plan(before,command);var candidate=plan.Result.SelectionResult!.Candidate!;
        Check.Equal((byte)11,candidate.First);Check.Equal((byte)18,candidate.Second);Check.Equal((byte)67,candidate.Third);Check.Equal((byte)0,candidate.Fourth);
        Check.True(LocalItemRules.Same(Item(before.Assets,Remodel),Item(plan.Assets,Remodel)));
        var six=Change(before,Remodel,row=>LocalEquipmentCraftRules.WithAttributes(row,row.Attributes with {Reinforcement=6}));
        var lower=Plan(six,Command(six.Assets,Remodel) with {SelectionRolls=new(0,500000,999999,0)}).Result.SelectionResult!.Candidate!;
        Check.Equal((byte)18,lower.Second);Check.Equal((byte)0,lower.Third);
        Check.Bytes(new byte[]{1,2,3,4,5},Item(plan.Assets,Remodel).Detail.ToArray());
        var paid=Commit(before,plan);var applied=Plan(paid,Command(paid.Assets,Remodel,1) with {SelectionPending=Pending(paid,plan)});
        Check.Equal(candidate,Item(applied.Assets,Remodel).Attributes.Selection!);
        Check.Bytes(new byte[]{1,2,3,4,5},Item(applied.Assets,Remodel).Detail.ToArray());
        return Task.CompletedTask;
    }
}
