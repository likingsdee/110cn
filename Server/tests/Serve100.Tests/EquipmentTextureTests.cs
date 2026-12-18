using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class EquipmentTextureTests
{
    internal const uint Source=EquipmentCraftTests.Armor,Output=7121,Voucher=490709546,SecondVoucher=490019379,
        SirocoFilm=7200,OzmaFilm=7300;
    private static readonly string Hash=new('A',64);
    internal sealed class Catalog(ushort town=39):ILocalItemTemplates,ILocalEquipmentCraftCatalog
    {
        public bool Denied {get;set;}
        public bool Mythology {get;set;}
        public bool IncompatibleMythology {get;set;}
        public bool IncompatibleOzmaVariants {get;set;}
        public bool UnsupportedAmalgamationGroup {get;set;}
        public LocalEquipmentTextureMythologyDefinition? FindTextureMythology(uint id)=>!Mythology||id is not (Source or Output)?null:
            new(Get(id)! with {MythologyHash=id==Source?Hash:new('B',64),MythologyOptions=4},
                IncompatibleMythology&&id==Output?new('D',64):new('C',64));
        public int VoucherMaximumLevel {get;set;}=100;
        public LocalEquipmentPortableDefinition? FindPortableDevice(uint id)=>id is Voucher or SecondVoucher
            ?new(id,LocalEquipmentCraftMethod.Texture,1,VoucherMaximumLevel,Hash):null;
        public bool SharedSoul {get;set;}
        public ushort OutputMaximumDurability {get;set;}=50;
        public LocalItemTemplate? Get(uint id)=>Base(id) is {} template&&Mythology&&id is Source or Output?template with {MinimumLevel=100}:Base(id);
        private LocalItemTemplate? Base(uint id)=>id is Voucher or SecondVoucher
            ?new(id,LocalItemKind.Stackable,65,120,ushort.MaxValue,uint.MaxValue,0,1,ushort.MaxValue,Hash)
                {PvfGiftItem=true,ResourceExpiration=id==Voucher?1894485600:null}
            :id==Source
            ?new EquipmentCraftTests.Templates().Get(Source)! with {WeaponQualification=LocalWeaponQualification.None}
            :id is >=7121 and <=7124
            ?new EquipmentCraftTests.Templates().Get(Source)! with {TemplateId=id,MaximumDurability=OutputMaximumDurability,WeaponQualification=LocalWeaponQualification.None}
            :id is >=SirocoFilm and <=SirocoFilm+4
            ?new EquipmentCraftTests.Templates().Get(Source)! with {TemplateId=id,MinimumLevel=100,WeaponQualification=LocalWeaponQualification.None}
            :id is >=OzmaFilm and <=OzmaFilm+4
            ?new EquipmentCraftTests.Templates().Get(Source)! with {TemplateId=id,MinimumLevel=100,WeaponQualification=LocalWeaponQualification.None,OzmaFilmVariants=LocalOzmaFilmVariants.From(OzmaFilmOptions(id))}
            :id==10099775
                ?new(id,LocalItemKind.Stackable,121,176,ushort.MaxValue,10000,0,1,ushort.MaxValue,Hash):new EquipmentCraftTests.Templates().Get(id);
        public LocalEquipmentTextureDefinition? FindTexture(uint id)=>id==Source||id is >=7121 and <=7124
            ?new(id,[Source,7121,7122,7123,7124],Hash)
            :id is >=SirocoFilm and <=SirocoFilm+4
            ?new(id,[SirocoFilm,SirocoFilm+1,SirocoFilm+2,SirocoFilm+3,SirocoFilm+4],Hash)
            :id is >=OzmaFilm and <=OzmaFilm+4
            ?new(id,[OzmaFilm,OzmaFilm+1,OzmaFilm+2,OzmaFilm+3,OzmaFilm+4],Hash):null;
        public ImmutableArray<byte> OzmaFilmOptions(uint sourceTemplate)=>sourceTemplate is >=OzmaFilm and <=OzmaFilm+4
            ?IncompatibleOzmaVariants&&sourceTemplate==OzmaFilm+1?[1,2,4]:[1,2,3]:[];
        public LocalAmalgamationQuote QuoteAmalgamation(uint sourceTemplate,uint targetTemplate)
        {
            if(sourceTemplate is >=SirocoFilm and <=SirocoFilm+4 && (targetTemplate==Source||targetTemplate is >=7121 and <=7124))
                return new(UnsupportedAmalgamationGroup?(byte)3:(byte)2,ImmutableDictionary<uint,uint>.Empty,[new(1,100)],[],Hash);
            if(sourceTemplate is >=OzmaFilm and <=OzmaFilm+4 && (targetTemplate==Source||targetTemplate is >=7121 and <=7124))
                return new(4,ImmutableDictionary<uint,uint>.Empty,[new(1,100)],[],Hash);
            throw new InvalidDataException("Synthetic amalgamation pair is unsupported");
        }
        public LocalEquipmentTextureCost QuoteTexture(byte texture)=>new(100,
            ImmutableDictionary<uint,uint>.Empty.Add(EquipmentCraftTests.Material,2).Add(SharedSoul?10099775u:EquipmentCraftTests.Bead,1),Hash);
        public LocalEquipmentCraftEquipmentDefinition? FindEquipment(uint id)=>id==Source||id is >=7121 and <=7124
            ?new(id,Hash,"[shoes]",17,100,1,4):null;
        public LocalEquipmentEnchantDefinition? FindEnchant(uint id)=>null;
        public LocalEquipmentCraftQuote QuoteUpgrade(LocalEquipmentCraftEquipmentDefinition equipment,byte level,LocalEquipmentCraftMethod method)=>throw new NotSupportedException();
        public LocalEquipmentCraftQuote QuoteForge(LocalEquipmentCraftEquipmentDefinition equipment,byte level)=>throw new NotSupportedException();
        public void RequireAccess(LocalCharacter character,LocalEquipmentCraftCommand command)
        {if(command.Method==LocalEquipmentCraftMethod.Texture&&command.PortableTemplateId is (int)Voucher or (int)SecondVoucher)return;
            if(Denied||character.Town!=town||character.Area!=0)throw new InvalidDataException("Synthetic texture merchant is absent or hidden");}
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Equipment texture portable native template ID consumes one voucher without gold materials or NPC",Portable);
        yield return("Equipment texture conversion keeps complete UID core detail and atomically consumes all costs",Plan);
        yield return("Equipment texture mythology keeps all variants and rejects incompatible profiles",Mythology);
        yield return("Equipment texture converts fused Siroco and Ozma armor together preserving identity options and separation",Amalgamated);
        yield return("Equipment texture accepts legacy unknown qualification non-490709546 voucher and returns native error codes",LegacyAndErrors);
        yield return("Equipment texture refuses same type missing costs hidden merchant locked stale expired and portable sources",Rejections);
        yield return("Equipment texture resource directional five outputs costs and strict malformed boundaries",Resources);
        yield return("Equipment texture SQLite rejects forged generic writes rolls back and reconnects with the same UID",Storage);
    }
    internal static LocalEquipmentCraftCommand Request(LocalAssetsSnapshot before,ushort sequence=1538)=>new(sequence,
        LocalEquipmentCraftMethod.Texture,0,LocalItemRules.All(before).Single(row=>row.Template.TemplateId==Source).Slot,0,Selection:1);
    internal static LocalItemAsset Item(LocalAssetsSnapshot assets,uint id)=>LocalItemRules.All(assets).Single(row=>row.Template.TemplateId==id);
    private static LocalAssetsSnapshot Replace(LocalAssetsSnapshot before,Func<LocalItemAsset,LocalItemAsset> mutation)
        =>LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(row=>row.Template.TemplateId==Source?mutation(row):row));
    private static async Task Portable()
    {
        await using var f=await EquipmentCraftTests.Seed("texture-portable");var catalog=new Catalog();
        var granted=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[LocalGiftBoxRules.Grant(catalog.Get(Voucher)!,2,DateTimeOffset.UtcNow)],new());
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,granted,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var before=f.Assets with {Gold=0};
        before=LocalItemRules.WithItems(before,LocalItemRules.All(before).Where(row=>row.Template.TemplateId is Source or Voucher));
        var account=f.Account with {Selected=f.Account.Selected! with {Town=78,Area=0,X=1231,Y=349}};
        var request=Request(before) with {PortableTemplateId=checked((int)Voucher)};
        var plan=LocalEquipmentCraftRules.Plan(account,before,request,catalog,catalog,0);
        Check.Equal(0L,plan.Assets.Gold);Check.Equal(1u,Item(plan.Assets,Voucher).Count);
        Check.Equal(Item(before,Voucher).InstanceId,Item(plan.Assets,Voucher).InstanceId);
        Check.Equal(Item(before,Source).InstanceId,Item(plan.Assets,Output).InstanceId);
        LocalEquipmentCraftRules.ValidateTransition(account,before,account.Selected!,plan.Assets,catalog,catalog);
        var forged=LocalItemRules.WithItems(plan.Assets,LocalItemRules.All(plan.Assets).Select(row=>row.Template.TemplateId==Voucher?row with {Count=2}:row));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.ValidateTransition(account,before,account.Selected!,forged,catalog,catalog));
        foreach(var change in new Func<LocalItemAsset,LocalItemAsset>[]
        {
            row=>row with {Attributes=row.Attributes with {Locked=true}},
            row=>row with {Attributes=row.Attributes with {ExpiresAt=1}},
            row=>row with {Template=row.Template with {ResourceExpiration=1}},
            row=>row with {Template=row.Template with {ResourceHash=new('B',64)}},
            row=>row with {Location=1,Slot=65},row=>row with {Detail=[1]},
        })
        {
            var invalid=LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(row=>row.Template.TemplateId==Voucher?change(row):row));
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(account,invalid,request,catalog,catalog,0));
        }
        var absent=LocalItemRules.WithItems(before,LocalItemRules.All(before).Where(row=>row.Template.TemplateId!=Voucher));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(account,absent,request,catalog,catalog,0));
        foreach(int invalid in new[]{-2,65,checked((int)Voucher+1)})
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(account,before,request with {PortableTemplateId=invalid},catalog,catalog,0));
        catalog.VoucherMaximumLevel=0;
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(account,before,request,catalog,catalog,0));
    }
    private static async Task Plan()
    {
        await using var f=await EquipmentCraftTests.Seed("texture-plan");var catalog=new Catalog();
        var before=Replace(f.Assets,row=>LocalEquipmentCraftRules.WithAttributes(row with {Detail=[11,22,33,44,55],Raw119=row.Raw119.SetItem(81,99)},
            row.Attributes with {Reinforcement=12,Forge=3,AmplificationType=2,AmplificationValue=321,Enchantment=12345,EnchantUpgradeCount=2}));
        var original=Item(before,Source);var request=Request(before);
        var plan=LocalEquipmentCraftRules.Plan(f.Account,before,request,catalog,catalog,99999);var changed=Item(plan.Assets,Output);
        var raw=original.Raw119.ToArray();BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(2),Output);
        Check.True(LocalItemRules.Same(original with {Template=catalog.Get(Output)!,Raw119=raw.ToImmutableArray()},changed));
        Check.Equal(before.Gold-100,plan.Assets.Gold);Check.Equal(18u,Item(plan.Assets,EquipmentCraftTests.Material).Count);
        Check.Equal(2u,Item(plan.Assets,EquipmentCraftTests.Bead).Count);
        Check.True(LocalItemRules.Same(Item(before,EquipmentCraftTests.Weapon),Item(plan.Assets,EquipmentCraftTests.Weapon)));
        LocalEquipmentCraftRules.ValidateTransition(f.Account,before,f.Account.Selected!,plan.Assets,catalog,catalog);
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.ValidateTransition(f.Account,before,f.Account.Selected!,
            plan.Assets with {Gold=plan.Assets.Gold+1},catalog,catalog));
        catalog.SharedSoul=true;
        LocalSharedMaterialRules.TrySlot(10099775,out ushort sharedSlot);
        var soul=new LocalItemAsset(Guid.NewGuid(),catalog.Get(10099775)!,3,0,sharedSlot,new(0,0),new byte[119].ToImmutableArray(),[]);
        var shared=LocalItemRules.WithItems(before,LocalItemRules.All(before).Append(soul));
        var sharedPlan=LocalEquipmentCraftRules.Plan(f.Account,shared,request,catalog,catalog,0);
        Check.Equal(2u,Item(sharedPlan.Assets,10099775).Count);Check.Equal(3u,Item(sharedPlan.Assets,EquipmentCraftTests.Bead).Count);
        catalog.SharedSoul=false;catalog.OutputMaximumDurability=21;
        foreach(ushort current in new ushort[]{48,10})
        {
            var input=Replace(before,row=>row with {Attributes=row.Attributes with {Durability=current}});
            var prior=Item(input,Source);var converted=Item(LocalEquipmentCraftRules.Plan(f.Account,input,request,catalog,catalog,0).Assets,Output);
            ushort expected=current>21?(ushort)21:current;
            var expectedCore=prior.Raw119.ToArray();BinaryPrimitives.WriteUInt32LittleEndian(expectedCore.AsSpan(2),Output);
            if(current>21)BinaryPrimitives.WriteUInt16LittleEndian(expectedCore.AsSpan(11),expected);
            Check.True(LocalItemRules.Same(prior with {Template=catalog.Get(Output)!,Attributes=prior.Attributes with {Durability=expected},Raw119=expectedCore.ToImmutableArray()},converted));
            Check.Equal(expected,converted.Attributes.Durability);Check.Equal(prior.InstanceId,converted.InstanceId);
        }
    }
    private static async Task Mythology()
    {
        await using var f=await EquipmentCraftTests.Seed("texture-mythology");var catalog=new Catalog{Mythology=true};
        var before=Replace(f.Assets,row=>row with {Template=catalog.FindTextureMythology(Source)!.Template,
            Attributes=row.Attributes with {Mythology=new(Hash,4,2,3,4,5)},
            Raw119=row.Raw119.SetItem(114,2).SetItem(115,3).SetItem(116,4).SetItem(117,5)});
        var source=Item(before,Source);var request=Request(before);
        var plan=LocalEquipmentCraftRules.Plan(f.Account,before,request,catalog,catalog,0);
        var output=Item(plan.Assets,Output);
        Check.Equal(source.InstanceId,output.InstanceId);Check.Equal(catalog.FindTextureMythology(Output)!.Template,output.Template);
        Check.Equal(source.Attributes.Mythology! with {SourceHash=new('B',64)},output.Attributes.Mythology!);
        Check.Bytes(source.Raw119.AsSpan(114,5).ToArray(),output.Raw119.AsSpan(114,5).ToArray());
        LocalMythologyRules.Validate(output);Check.Equal(before.Gold-100,plan.Assets.Gold);
        LocalEquipmentCraftRules.ValidateTransition(f.Account,before,f.Account.Selected!,plan.Assets,catalog,catalog);
        catalog.IncompatibleMythology=true;
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,before,request,catalog,catalog,0));
        catalog.IncompatibleMythology=false;
        foreach(var invalid in new[]{Replace(before,row=>row with {Raw119=row.Raw119.SetItem(114,7)}),
            Replace(before,row=>row with {Attributes=row.Attributes with {Mythology=null}})})
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,invalid,request,catalog,catalog,0));
    }
    private static async Task Amalgamated()
    {
        await using var f=await EquipmentCraftTests.Seed("texture-amalgamated");var catalog=new Catalog();
        var beforeSiroco=Replace(f.Assets,row=>LocalEquipmentCraftRules.WithAttributes(
            row with {Raw119=row.Raw119.SetItem(0x72,7).SetItem(0x73,9)},
            row.Attributes with {Reinforcement=11,AmplificationType=1,AmplificationValue=120,Amalgamation=new(SirocoFilm)}));
        var sirocoOriginal=Item(beforeSiroco,Source);
        var sirocoPlan=LocalEquipmentCraftRules.Plan(f.Account,beforeSiroco,Request(beforeSiroco),catalog,catalog,0);
        var sirocoChanged=Item(sirocoPlan.Assets,Output);
        Check.Equal(sirocoOriginal.InstanceId,sirocoChanged.InstanceId);
        Check.Equal(new LocalAmalgamationState(SirocoFilm+1),sirocoChanged.Attributes.Amalgamation);
        Check.Equal((byte)11,sirocoChanged.Attributes.Reinforcement);
        Check.Equal((ushort)120,sirocoChanged.Attributes.AmplificationValue);
        Check.Bytes([7,9,0,0,0],sirocoChanged.Raw119.AsSpan(0x72,5).ToArray());
        LocalEquipmentCraftRules.ValidateTransition(f.Account,beforeSiroco,f.Account.Selected!,sirocoPlan.Assets,catalog,catalog);
        var afterSiroco=sirocoPlan.Assets with {Revision=sirocoPlan.Assets.Revision+1};
        var afterSirocoAccount=f.Account with {Selected=f.Account.Selected! with {Revision=afterSiroco.Revision},Characters=[f.Account.Selected! with {Revision=afterSiroco.Revision}]};
        var separatedSiroco=LocalEquipmentCraftRules.Plan(afterSirocoAccount,afterSiroco,
            new(1739,LocalEquipmentCraftMethod.AmalgamationSeparate,0,sirocoChanged.Slot,Output),catalog,catalog,0);
        Check.Equal(SirocoFilm+1,separatedSiroco.Result.MaterialId);
        Check.True(Item(separatedSiroco.Assets,Output).Attributes.Amalgamation is null);
        Check.Equal(SirocoFilm+1,Item(separatedSiroco.Assets,SirocoFilm+1).Template.TemplateId);

        foreach(byte initialOption in new byte[]{2,0})
        {
            var beforeOzma=Replace(f.Assets,row=>row with
            {
                Attributes=row.Attributes with {Amalgamation=new(OzmaFilm)},
                Raw119=row.Raw119.SetItem(0x72,initialOption)
            });
            var ozmaOriginal=Item(beforeOzma,Source);
            var ozmaPlan=LocalEquipmentCraftRules.Plan(f.Account,beforeOzma,Request(beforeOzma),catalog,catalog,0);
            var repeated=LocalEquipmentCraftRules.Plan(f.Account,beforeOzma,Request(beforeOzma),catalog,catalog,0);
            Check.True(LocalItemRules.SameAssets(ozmaPlan.Assets,repeated.Assets));
            var ozmaChanged=Item(ozmaPlan.Assets,Output);
            Check.Equal(ozmaOriginal.InstanceId,ozmaChanged.InstanceId);
            Check.Equal(new LocalAmalgamationState(OzmaFilm+1),ozmaChanged.Attributes.Amalgamation);
            if(initialOption!=0)Check.Equal(initialOption,ozmaChanged.Raw119[0x72]);
            else Check.True(ozmaChanged.Raw119[0x72] is >=1 and <=3);
            Check.Bytes([0,0,0,0],ozmaChanged.Raw119.AsSpan(0x73,4).ToArray());
            LocalEquipmentCraftRules.ValidateTransition(f.Account,beforeOzma,f.Account.Selected!,ozmaPlan.Assets,catalog,catalog);
            var afterOzma=ozmaPlan.Assets with {Revision=ozmaPlan.Assets.Revision+1};
            var afterOzmaAccount=f.Account with {Selected=f.Account.Selected! with {Revision=afterOzma.Revision},Characters=[f.Account.Selected! with {Revision=afterOzma.Revision}]};
            var separatedOzma=LocalEquipmentCraftRules.Plan(afterOzmaAccount,afterOzma,
                new(1739,LocalEquipmentCraftMethod.AmalgamationSeparate,0,ozmaChanged.Slot,Output),catalog,catalog,0);
            Check.Equal(OzmaFilm+1,separatedOzma.Result.MaterialId);
            Check.Equal(ozmaChanged.Raw119[0x72],Item(separatedOzma.Assets,OzmaFilm+1).Raw119[0x72]);
        }

        // Reject scent amalgamation, unsupported groups, and incompatible Ozma variant lists.
        var scent=Replace(f.Assets,row=>row with {Attributes=row.Attributes with {Amalgamation=new(LocalAmalgamationCore.ScentTemplateId)}});
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,scent,Request(scent),catalog,catalog,0));
        catalog.UnsupportedAmalgamationGroup=true;
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,beforeSiroco,Request(beforeSiroco),catalog,catalog,0));
        catalog.UnsupportedAmalgamationGroup=false;
        catalog.IncompatibleOzmaVariants=true;
        var ozmaIncompatible=Replace(f.Assets,row=>row with {Attributes=row.Attributes with {Amalgamation=new(OzmaFilm)},Raw119=row.Raw119.SetItem(0x72,2)});
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,ozmaIncompatible,Request(ozmaIncompatible),catalog,catalog,0));
        catalog.IncompatibleOzmaVariants=false;
    }
    private static async Task LegacyAndErrors()
    {
        await using var f=await EquipmentCraftTests.Seed("texture-legacy-errors");var catalog=new Catalog();
        var legacyBefore=Replace(f.Assets,row=>row with {Template=row.Template with {WeaponQualification=LocalWeaponQualification.Unknown}});
        var legacyPlan=LocalEquipmentCraftRules.Plan(f.Account,legacyBefore,Request(legacyBefore),catalog,catalog,0);
        var legacyChanged=Item(legacyPlan.Assets,Output);
        Check.Equal(Item(legacyBefore,Source).InstanceId,legacyChanged.InstanceId);
        Check.Equal(LocalWeaponQualification.None,legacyChanged.Template.WeaponQualification);
        LocalEquipmentCraftRules.ValidateTransition(f.Account,legacyBefore,f.Account.Selected!,legacyPlan.Assets,catalog,catalog);

        var granted=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[LocalGiftBoxRules.Grant(catalog.Get(SecondVoucher)!,1,DateTimeOffset.UtcNow)],new());
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,granted,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var portableBefore=f.Assets with {Gold=0};
        var portablePlan=LocalEquipmentCraftRules.Plan(f.Account with {Selected=f.Account.Selected! with {Town=78,Area=0}},
            portableBefore,Request(portableBefore) with {PortableTemplateId=checked((int)SecondVoucher)},catalog,catalog,0);
        Check.Equal(0L,portablePlan.Assets.Gold);
        Check.True(LocalItemRules.All(portablePlan.Assets).All(row=>row.Template.TemplateId!=SecondVoucher));
        Check.Equal(Item(portableBefore,Source).InstanceId,Item(portablePlan.Assets,Output).InstanceId);

        static ushort NativeError(Action action)
        {
            try{action();throw new InvalidOperationException("Expected craft rejection");}
            catch(InvalidDataException ex){return (ushort)ex.Data[LocalEquipmentCraftRules.NativeErrorKey]!;}
        }
        var locked=Replace(f.Assets,row=>row with {Attributes=row.Attributes with {Locked=true}});
        Check.Equal((ushort)214,NativeError(()=>LocalEquipmentCraftRules.Plan(f.Account,locked,Request(locked),catalog,catalog,0)));
        Check.Equal((ushort)22,NativeError(()=>LocalEquipmentCraftRules.Plan(f.Account,f.Assets with {Gold=99},Request(f.Assets),catalog,catalog,0)));
        var noMaterial=LocalItemRules.WithItems(f.Assets,LocalItemRules.All(f.Assets).Where(row=>row.Template.TemplateId!=EquipmentCraftTests.Bead));
        Check.Equal((ushort)22,NativeError(()=>LocalEquipmentCraftRules.Plan(f.Account,noMaterial,Request(noMaterial),catalog,catalog,0)));
    }
    private static async Task Rejections()
    {
        await using var f=await EquipmentCraftTests.Seed("texture-refusals");var catalog=new Catalog();var before=f.Assets;var request=Request(before);
        foreach(var command in new[]{request with {Selection=0},request with {Selection=5},request with {PortableTemplateId=65},
            request with {List=3},request with {TemplateId=99},request with {SourceSlot=65}})
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,before,command,catalog,catalog,0));
        foreach(var mutation in new Func<LocalItemAsset,LocalItemAsset>[]
        {
            row=>row with {Attributes=row.Attributes with {Locked=true}},row=>row with {Attributes=row.Attributes with {Binding=1}},
            row=>row with {Attributes=row.Attributes with {ExpiresAt=1}},row=>row with {Template=row.Template with {ResourceHash=new('B',64)}},
            row=>row with {Raw119=row.Raw119.SetItem(19,2)},row=>row with {Detail=[1,2]},
        })Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,Replace(before,mutation),request,catalog,catalog,0));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,before with {Gold=99},request,catalog,catalog,0));
        var missing=LocalItemRules.WithItems(before,LocalItemRules.All(before).Where(row=>row.Template.TemplateId!=EquipmentCraftTests.Bead));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,missing,request,catalog,catalog,0));
        foreach(var template in new[]{catalog.Get(EquipmentCraftTests.Material)! with {ResourceHash=new('B',64)},
            catalog.Get(EquipmentCraftTests.Material)! with {PvfGiftItem=true,ResourceExpiration=long.MaxValue}})
        {
            var stale=LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(row=>row.Template.TemplateId==EquipmentCraftTests.Material?row with {Template=template}:row));
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,stale,request,catalog,catalog,0));
        }
        catalog.Denied=true;Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,before,request,catalog,catalog,0));
        Check.True(LocalItemRules.SameAssets(before,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
    }
    private static Task Resources()
    {
        const string group="[group]\n[input]\n100\n[output]\n100 101 102 103 104\n[/output]\n[/group]\n";
        string costs=string.Concat(Enumerable.Range(0,5).Select(index=>$"[cost]\n[texture]\n{index}\n[material]\n0 500000 {3137+index} 80 10099775 1\n[/material]\n[/cost]\n"));
        string text=group+costs;var parsed=LocalEquipmentCraftCatalog.ParseTextureRules(text,Hash);
        const string shop="[NPC]\n29\n[type]\n`[weapon shop]`\n[sell info]\n[tab]\n`texture`\n[item list]\n3137 3141\n[/item list]\n[/tab]\n[tab]\n`ordinary`\n[item list]\n99\n[/item list]\n[/tab]\n[/sell info]\n[hide tab list]\n0\n[/hide tab list]\n";
        Check.True(LocalPvfNpcShopCatalog.ParseProducts(shop,0).SetEquals([99L]));
        Check.True(LocalPvfNpcShopCatalog.ParseProducts(shop,0,0).SetEquals([3137L,3141L,99L]));
        Check.Throws<InvalidDataException>(()=>LocalPvfNpcShopCatalog.ParseProducts(shop,0,2));
        Check.Equal(101u,parsed.Groups[100].Outputs[1]);Check.Equal(500000L,parsed.Costs[0].Gold);
        Check.Equal(80u,parsed.Costs[0].Materials[3137]);Check.Equal(1u,parsed.Costs[0].Materials[10099775]);
        foreach(string invalid in new[]{text+group,text.Replace("100 101 102 103 104","100 101 101 103 104"),
            text.Replace("100 101 102 103 104","100 101 102 103"),text.Replace("0 500000 3137 80","0 500000 3137 0"),
            text.Replace("[texture]\n4","[texture]\n3"),text+"[unknown]\n1\n",text.Replace("[/group]","")})
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftCatalog.ParseTextureRules(invalid,Hash));
        foreach(var(id,groupName) in new[]{(3137u,"cloth stuff"),(3141u,"animal stuff"),(3146u,"animal stuff"),(3160u,"mineral stuff")})
        {
            string material=$"[minimum level]\n1\n[usable job]\n`[all]`\n[attach type]\n`[free]`\n[stackable type]\n`[material]` 1\n[item group name]\n`{groupName}`\n";
            Check.Equal(id,LocalPvfItemTemplates.Parse(id,false,material,Hash).TemplateId);
            Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(id,false,material.Replace(groupName,"wrong group"),Hash));
        }
        return Task.CompletedTask;
    }
    internal static Task ActualPortable()
    {
        uint[] allVouchers=
        [
            490014786,490016695,490017305,490017347,490018630,490019379,490019422,490019667,
            490019824,490019847,490020155,490020362,490020366,490020438,490020547,490021216,
            490021252,490021674,490021922,490022105,490022986,490023534,490709384,490709546
        ];
        using var effective=Serve100.Host.EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath);
        var commerce=new LocalCommerceCatalog(provider);commerce.Prepare();
        var catalog=new LocalEquipmentCraftCatalog(provider,commerce);catalog.Prepare(LocalEquipmentCraftCatalog.TicketTemplateIds.Concat(allVouchers));
        var voucher=catalog.FindPortableDevice(Voucher)??throw new InvalidDataException("Logged portable texture template is unavailable");
        Check.Equal(LocalEquipmentCraftMethod.Texture,voucher.Method);Check.Equal(1,voucher.MinimumTargetLevel);Check.Equal(100,voucher.MaximumTargetLevel);
        var items=new LocalPvfItemTemplates(provider);items.Prepare(catalog.TemplateIds.Concat(allVouchers));
        var item=items.Get(Voucher)??throw new InvalidDataException("Portable texture acquisition template is unavailable");
        Check.Equal(voucher.ResourceHash,item.ResourceHash);Check.True(item.PvfGiftItem);Check.True(item.ResourceExpiration>DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        Check.Equal(item,LocalPvfItemTemplates.ParseGm(Voucher,false,provider.ReadCommerceText("stackable/cash/chn_490709546.stk"),voucher.ResourceHash)!);
        foreach(uint id in allVouchers)
        {
            var device=catalog.FindPortableDevice(id)??throw new InvalidDataException("Portable texture device missing: "+id);
            Check.Equal(LocalEquipmentCraftMethod.Texture,device.Method);Check.Equal(1,device.MinimumTargetLevel);Check.Equal(100,device.MaximumTargetLevel);
            var template=items.Get(id)??throw new InvalidDataException("Portable texture template missing: "+id);
            Check.Equal(device.ResourceHash,template.ResourceHash);Check.Equal(LocalItemKind.Stackable,template.Kind);
        }
        var airship=TownRouteCatalogTests.Character(100,12173,12196) with {Town=78,Area=0,X=1231,Y=349};
        var command=new LocalEquipmentCraftCommand(1538,LocalEquipmentCraftMethod.Texture,0,10,0,Selection:1){PortableTemplateId=checked((int)Voucher)};
        catalog.RequireAccess(airship,command);
        catalog.RequireAccess(airship,command with {PortableTemplateId=490022986});
        Check.Throws<InvalidDataException>(()=>catalog.RequireAccess(airship,command with {PortableTemplateId=-1}));
        Check.Throws<InvalidDataException>(()=>commerce.ResolveNpc(airship,29,49,3137));

        // Real PVF fused Ozma armor converts both base armor and film synchronously with a non-490709546 voucher.
        const uint ozmaBase=100150753,ozmaFilm=400150172;
        uint altVoucher=allVouchers.First(id=>id!=Voucher&&(items.Get(id)!.ResourceExpiration is null||items.Get(id)!.ResourceExpiration>DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
        catalog.Prepare([ozmaBase,ozmaFilm]);
        items.Prepare(catalog.FindTexture(ozmaBase)!.Outputs.Concat(catalog.FindTexture(ozmaFilm)!.Outputs));
        items.RegisterOzmaFilmVariants(catalog,catalog.FindTexture(ozmaFilm)!.Outputs);
        var character=airship with {Gameplay=airship.Gameplay with {Initialized=true,Progression=airship.Gameplay.Progression with {Hp=100}}};
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character);
        var empty=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,character.Id,character.Revision,[]);
        var seeded=LocalAssetMutations.PlanGrant(account,empty,
            LocalGiftBoxRules.Grant(items.Get(ozmaBase)!,1,DateTimeOffset.UtcNow,123456),
            LocalGiftBoxRules.Grant(items.Get(altVoucher)!,1,DateTimeOffset.UtcNow));
        seeded=LocalItemRules.WithItems(seeded,LocalItemRules.All(seeded).Select(row=>row.InstanceId==Guid.Empty?row with {InstanceId=Guid.NewGuid()}:row));
        var fusedBase=LocalItemRules.All(seeded).Single(row=>row.Template.TemplateId==ozmaBase);
        var raw=fusedBase.Raw119.ToArray();raw[0x72]=catalog.OzmaFilmOptions(ozmaFilm)[1];
        var before=LocalItemRules.WithItems(seeded,LocalItemRules.All(seeded).Select(row=>row.InstanceId==fusedBase.InstanceId
            ?row with {Attributes=row.Attributes with {Amalgamation=new(ozmaFilm)},Raw119=raw.ToImmutableArray()}:row));
        byte targetSelection=Enumerable.Range(0,5).Select(i=>(byte)i).First(i=>catalog.FindTexture(ozmaBase)!.Outputs[i]!=ozmaBase);
        var fusedPlan=LocalEquipmentCraftRules.Plan(account,before,
            new(1538,LocalEquipmentCraftMethod.Texture,0,fusedBase.Slot,ozmaBase,Selection:targetSelection){PortableTemplateId=checked((int)altVoucher)},
            catalog,items,0);
        uint expectedBase=catalog.FindTexture(ozmaBase)!.Outputs[targetSelection];
        uint expectedFilm=catalog.FindTexture(ozmaFilm)!.Outputs[targetSelection];
        var converted=LocalItemRules.All(fusedPlan.Assets).Single(row=>row.InstanceId==fusedBase.InstanceId);
        Check.Equal(expectedBase,converted.Template.TemplateId);
        Check.Equal(new LocalAmalgamationState(expectedFilm),converted.Attributes.Amalgamation);
        Check.Equal(raw[0x72],converted.Raw119[0x72]);
        Check.True(LocalItemRules.All(fusedPlan.Assets).All(row=>row.Template.TemplateId!=altVoucher));
        return Task.CompletedTask;
    }
    internal static async Task ActualMythology()
    {
        string pvf=Environment.GetEnvironmentVariable("SERVE100_SELECTION_PVF_PATH")??Path.Combine(Program.Root,"Data","Pvf","Script.pvf");
        using var provider=new PvfResourceProvider(pvf,Path.Combine(Path.GetDirectoryName(pvf)!,"Client100Profile.json"));
        var items=new LocalPvfItemTemplates(provider);var mythology=new LocalOculusBossEquipmentCatalog(provider,items);mythology.Prepare();
        var catalog=new LocalEquipmentCraftCatalog(provider);catalog.Prepare([Voucher]);items.Prepare(catalog.TemplateIds);
        catalog.PrepareTextureMythology(items,mythology);
        uint[] family=[100050914,100060787,100070728,100080751,100090553];
        foreach(uint id in family)
        {
            var profile=catalog.FindTextureMythology(id)!;Check.True(profile is not null);
            Check.Equal(catalog.FindTextureMythology(family[0])!.OptionsHash,profile!.OptionsHash);
            Check.True(catalog.FindTexture(id)!.Outputs.SequenceEqual(family));
        }
        await using var f=await EquipmentCraftTests.Seed("texture-real-mythology");
        var template=catalog.FindTextureMythology(100070728)!.Template;
        var state=mythology.CreateMythology(template,_=>0)!;
        var granted=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[
            new(template,1,new(123,template.MaximumDurability){Mythology=state},LocalMythologyRules.Raw(state)),
            LocalGiftBoxRules.Grant(items.Get(Voucher)!,1,DateTimeOffset.UtcNow)],new());
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,granted,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var before=f.Assets;var source=Item(before,100070728);
        var command=new LocalEquipmentCraftCommand(1538,LocalEquipmentCraftMethod.Texture,0,source.Slot,0,Selection:0){PortableTemplateId=(int)Voucher};
        var plan=LocalEquipmentCraftRules.Plan(f.Account,before,command,catalog,items,0);
        f.Sql("CREATE TRIGGER reject_real_mythology BEFORE UPDATE ON local_item_assets BEGIN SELECT RAISE(ABORT,'mythology rollback'); END");
        try{await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var write=await f.AssetsStore.PrepareEquipmentCraftAsync(f.Account,before,plan.Assets,catalog,items,default);write.Commit();});}
        finally{f.Sql("DROP TRIGGER reject_real_mythology");}
        Check.True(LocalItemRules.SameAssets(before,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
        using(var write=await f.AssetsStore.PrepareEquipmentCraftAsync(f.Account,before,plan.Assets,catalog,items,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var changed=Item(f.Assets,family[0]);Check.Equal(source.InstanceId,changed.InstanceId);
        Check.Bytes(state.Bytes(),changed.Attributes.Mythology!.Bytes());Check.Equal((ushort)28,changed.Attributes.Durability);
        Check.Equal(before.Gold,f.Assets.Gold);Check.True(LocalItemRules.All(f.Assets).All(row=>row.Template.TemplateId!=Voucher));
        await f.Reconnect(Guid.NewGuid());Check.True(LocalItemRules.Same(changed,Item(f.Assets,family[0])));
    }
    internal static void ActualResources(PvfResourceProvider provider,LocalCommerceCatalog commerce,LocalEquipmentCraftCatalog catalog)
    {
        const string path="etc/equipmenttexturechange.etc";
        var parsed=LocalEquipmentCraftCatalog.ParseTextureRules(provider.ReadCommerceText(path),provider.Probe(path).Sha256);
        Check.Equal(2790,parsed.Groups.Count);Check.Equal(5,parsed.Costs.Count);
        uint[] materialIds=[3137,3141,3146,3160,3150];
        for(byte texture=0;texture<5;texture++)
        {
            var cost=catalog.QuoteTexture(texture);Check.Equal(500000L,cost.Gold);Check.Equal(2,cost.Materials.Count);
            Check.Equal(80u,cost.Materials[materialIds[texture]]);Check.Equal(1u,cost.Materials[10099775]);
        }
        foreach(var row in parsed.Groups.Values)
            Check.True(catalog.FindTexture(row.TemplateId)!.Outputs.SequenceEqual(row.Outputs));
        var templates=new LocalPvfItemTemplates(provider);templates.Prepare(catalog.TemplateIds);
        var missing=parsed.Groups.Values.SelectMany(row=>row.Outputs).Distinct().Where(id=>templates.Get(id) is null).ToArray();
        Check.True(missing.Length==0,"Texture output acquisition is unavailable: "+string.Join(',',missing.Take(16)));
        // Ordinary acquisition templates do not carry the separately owned mythology profile.
        // Test actual resource rarity, rather than mistaking an absent enrichment for no mythics.
        var mythology=parsed.Groups.Keys.Where(id=>templates.Get(id) is {} template&&templates.IsMythology(template)).ToArray();
        Check.True(mythology.Contains(100070728u),"Texture table must retain the native mythology armor inputs");
        foreach(uint id in materialIds.Append(10099775u))Check.True(templates.Get(id) is not null,"Texture material is unavailable: "+id);
        var buyer=TownRouteCatalogTests.Character(100,3156,3159,3160,3161,3194) with {Town=40,Area=3};
        commerce.RequireCraft(buyer,LocalEquipmentCraftMethod.Texture,29);
        foreach(var(id,payment) in new[]{(3137u,3030u),(3141u,3028u),(3146u,3142u),(3160u,3156u),(3150u,3027u)})
        {
            var offer=commerce.ResolveNpc(buyer,29,49,id);var purchase=offer.Purchase??throw new InvalidDataException("Texture material purchase has no complete payment contract");
            Check.Equal(1400u,offer.UnitPrice);Check.Equal(payment,purchase.Payments.Single().Template.TemplateId);Check.Equal(1u,purchase.Payments.Single().Count);
        }
        Check.Throws<InvalidDataException>(()=>commerce.RequireCraft(buyer with {Town=38,Area=0},LocalEquipmentCraftMethod.Texture,29));
    }
    private static async Task Storage()
    {
        await using var f=await EquipmentCraftTests.Seed("texture-storage");var catalog=new Catalog();var before=f.Assets;
        var request=Request(before);var plan=LocalEquipmentCraftRules.Plan(f.Account,before,request,catalog,catalog,0).Assets;
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var ignored=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,before,f.Account.Selected!,plan,default);});
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var ignored=await f.AssetsStore.PrepareEquipmentCraftAsync(f.Account,before,plan with {Gold=plan.Gold+1},catalog,catalog,default);});
        f.Sql("CREATE TRIGGER reject_texture BEFORE UPDATE ON local_item_assets BEGIN SELECT RAISE(ABORT,'texture rollback'); END");
        try{await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var write=await f.AssetsStore.PrepareEquipmentCraftAsync(f.Account,before,plan,catalog,catalog,default);write.Commit();});}
        finally{f.Sql("DROP TRIGGER reject_texture");}
        Check.True(LocalItemRules.SameAssets(before,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
        using(var write=await f.AssetsStore.PrepareEquipmentCraftAsync(f.Account,before,plan,catalog,catalog,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var saved=f.Assets;await f.Reconnect(Guid.NewGuid());Check.True(LocalItemRules.SameAssets(saved with {Epoch=f.Assets.Epoch},f.Assets));
        Check.Equal(Item(before,Source).InstanceId,Item(f.Assets,Output).InstanceId);Check.Equal(before.Gold-100,f.Assets.Gold);
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var ignored=await f.AssetsStore.PrepareEquipmentCraftAsync(f.Account,before,plan,catalog,catalog,default);});
    }
}
