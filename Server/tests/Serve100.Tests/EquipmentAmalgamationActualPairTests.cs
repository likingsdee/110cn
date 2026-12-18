using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class EquipmentAmalgamationActualPairTests
{
    private const uint Donor=400150172,Target=100150753,GoldCube=10312876,Soul=10309021;

    internal static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Equipment Ozma actual100 merchant fusion wear separation and refusion preserve the same resource option",ActualPair);
        yield return ("Equipment Ozma actual100 portable texture preserves legacy and prepared film variants without accepting conflicting metadata",ActualTexture);
    }

    private static Task ActualPair()
    {
        string pvf=Environment.GetEnvironmentVariable("SERVE100_SELECTION_PVF_PATH")??Path.Combine(Program.Root,"Data","Pvf","Script.pvf");
        using var provider=new PvfResourceProvider(pvf,Path.Combine(Path.GetDirectoryName(Path.GetFullPath(pvf))!,"Client100Profile.json"));
        var commerce=new LocalCommerceCatalog(provider);commerce.Prepare();
        var catalog=new LocalEquipmentCraftCatalog(provider,commerce);catalog.Prepare([Donor,Target]);
        var items=new LocalPvfItemTemplates(provider);items.Prepare([Donor,Target,GoldCube,Soul]);
        items.RegisterOzmaFilmVariants(catalog,[Donor]);
        var quote=catalog.QuoteAmalgamation(Donor,Target);
        Check.Equal((byte)4,quote.Group);Check.Equal(2,quote.Materials.Count);
        Check.Equal(50u,quote.Materials[GoldCube]);Check.Equal(10u,quote.Materials[Soul]);
        Check.Equal(100,(int)items.Get(Target)!.MinimumLevel);
        Check.Equal((ushort)15,items.Get(Donor)!.WornSlot);Check.Equal((ushort)15,items.Get(Target)!.WornSlot);

        // Actual ChestTown phase1 places the Ozma chalice100000817 at1465,184;
        // it stays hidden until the independent12422 completion show rule.
        // Progress and owned instances below are private Game vectors; no
        // player database, running client or live network is involved.
        var character=TownRouteCatalogTests.Character(100,12124,12394,12422) with{Town=80,Area=0,X=1465,Y=184};
        character=character with{Gameplay=character.Gameplay with{Initialized=true,Progression=character.Gameplay.Progression with{Hp=100}}};
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character);
        var empty=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,character.Id,character.Revision,[]);
        var seeded=LocalAssetMutations.PlanGrant(account,empty,
            LocalGiftBoxRules.Grant(items.Get(Donor)!,1,DateTimeOffset.UnixEpoch,123457),
            LocalGiftBoxRules.Grant(items.Get(Target)!,1,DateTimeOffset.UnixEpoch,234567),
            LocalGiftBoxRules.Grant(items.Get(GoldCube)!,100,DateTimeOffset.UnixEpoch),
            LocalGiftBoxRules.Grant(items.Get(Soul)!,20,DateTimeOffset.UnixEpoch));
        var state=EquipmentSelectionTests.Match(account,Materialize(seeded));
        LocalItemAsset Item(uint id)=>LocalItemRules.All(state.Assets).Single(row=>row.Template.TemplateId==id);
        void Move(uint id,bool wear)
        {
            var row=Item(id);
            ushort slot=wear?row.Template.WornSlot:Enumerable.Range(9,56).Select(at=>(ushort)at)
                .First(at=>!LocalItemRules.All(state.Assets).Any(other=>other.Location==0&&other.Slot==at));
            var plan=LocalAssetsRules.PlanContainerMove(state.Account,state.Assets,
                new(1,row.Location,row.Slot,id,1,wear?(byte)3:(byte)0,slot,0,0,uint.MaxValue,0,0));
            state=new(LocalAssetsRules.ProposedAccount(state.Account,state.Assets,plan.Next),plan.Next);
        }
        void Accept(LocalEquipmentCraftPlan plan)
            =>state=EquipmentSelectionTests.Commit(state,plan with{Assets=Materialize(plan.Assets)});
        LocalEquipmentCraftCommand FuseRequest()
            =>new(1738,LocalEquipmentCraftMethod.Amalgamation,0,Item(Target).Slot,Target,SourceSlot:Item(Donor).Slot)
                {MaterialTemplateId=Donor};

        // Real counted equip/unequip establishes the ordinary unsealed state
        // required by fusion for both the material and the retained target.
        foreach(uint id in new[]{Donor,Target}){Move(id,true);Move(id,false);Check.Equal((byte)0,Item(id).Attributes.Binding);}
        byte option=Item(Donor).Raw119[114];Check.True(option is >=1 and <=3);
        Guid targetUid=Item(Target).InstanceId;
        catalog.RequireAccess(state.Account.Selected!,FuseRequest() with{Mode=4});
        var hiddenChalice=state.Account.Selected! with{Gameplay=state.Account.Selected!.Gameplay with
            {Quests=state.Account.Selected.Gameplay.Quests with{Cleared=state.Account.Selected.Gameplay.Quests.Cleared.Remove(12422)}}};
        Check.Throws<InvalidDataException>(()=>catalog.RequireAccess(hiddenChalice,FuseRequest() with{Mode=4}));
        var unrelated=state.Account.Selected! with{Town=38,Area=0};
        Check.Throws<InvalidDataException>(()=>catalog.RequireAccess(unrelated,FuseRequest() with{Mode=4}));
        var beforePhase=state.Account.Selected! with{Gameplay=state.Account.Selected!.Gameplay with
            {Quests=state.Account.Selected.Gameplay.Quests with{Cleared=state.Account.Selected.Gameplay.Quests.Cleared.Remove(12394)}}};
        Check.Throws<InvalidDataException>(()=>catalog.RequireAccess(beforePhase,FuseRequest() with{Mode=4}));

        var fusion=LocalEquipmentCraftRules.Plan(state.Account,state.Assets,FuseRequest(),catalog,items,0);
        Check.True(fusion.Result.Succeeded);Accept(fusion);
        Check.Equal(targetUid,Item(Target).InstanceId);Check.Equal(option,Item(Target).Raw119[114]);
        Check.Equal(50u,Item(GoldCube).Count);Check.Equal(10u,Item(Soul).Count);
        AssertInventory(state.Assets,Item(Target),option);
        Move(Target,true);
        var worn=Item(Target);Check.Equal((byte)3,worn.Location);Check.Equal((ushort)15,worn.Slot);
        var wornCore=LocalAssetsPackets.ItemRow(LocalAssetsModule.ItemView(worn));
        Check.True(LocalAssetsModule.WornPacket(state.Assets).AsSpan().IndexOf(wornCore)>=0);
        AssertCore(wornCore,option);
        var actor=LocalEquipmentPackets.ActorRow(LocalAssetsModule.EquipmentView(worn));
        byte[] actorTail=new PacketWriter(30).U32(5).Raw([option,0,0,0,0]).U32(0).U32(1).U8(4).U32(Donor).U32(4).U32(0).Bytes();
        Check.Bytes(actorTail,actor[^30..]);
        var view=LocalEntryModule.View(state.Account.Selected!);
        Check.True(LocalEntryPackets.Mode1(view,true).AsSpan().IndexOf(actor)>=0);
        Check.True(LocalEntryPackets.Mode3(view).AsSpan().IndexOf(actor)>=0);

        Move(Target,false);
        var separation=LocalEquipmentCraftRules.Plan(state.Account,state.Assets,
            new(1739,LocalEquipmentCraftMethod.AmalgamationSeparate,0,Item(Target).Slot,Target),catalog,items,0,999);
        Check.True(separation.Result.Succeeded);Accept(separation);
        Check.Equal(targetUid,Item(Target).InstanceId);Check.True(Item(Target).Attributes.Amalgamation is null);
        Check.Bytes(new byte[5],Item(Target).Raw119.AsSpan(114,5).ToArray());
        Check.Equal(option,Item(Donor).Raw119[114]);
        var refusion=LocalEquipmentCraftRules.Plan(state.Account,state.Assets,FuseRequest(),catalog,items,0);
        Check.True(refusion.Result.Succeeded);Accept(refusion);
        Check.Equal(targetUid,Item(Target).InstanceId);Check.Equal(option,Item(Target).Raw119[114]);
        Check.True(LocalItemRules.All(state.Assets).All(row=>row.Template.TemplateId!=GoldCube&&row.Template.TemplateId!=Soul));
        AssertInventory(state.Assets,Item(Target),option);
        return Task.CompletedTask;
    }

    private static LocalAssetsSnapshot Materialize(LocalAssetsSnapshot assets)=>LocalItemRules.WithItems(assets,
        LocalItemRules.All(assets).Select(row=>row.InstanceId==Guid.Empty?row with{InstanceId=Guid.NewGuid()}:row));

    private static Task ActualTexture()
    {
        const uint light=400170164,voucher=490709546;
        string pvf=Environment.GetEnvironmentVariable("SERVE100_SELECTION_PVF_PATH")??Path.Combine(Program.Root,"Data","Pvf","Script.pvf");
        using var provider=new PvfResourceProvider(pvf,Path.Combine(Path.GetDirectoryName(Path.GetFullPath(pvf))!,"Client100Profile.json"));
        var catalog=new LocalEquipmentCraftCatalog(provider);catalog.Prepare([Donor,light,voucher]);
        var items=new LocalPvfItemTemplates(provider);items.Prepare([Donor,light,voucher]);
        items.RegisterOzmaFilmVariants(catalog,[Donor,light]);
        Check.Equal(light,catalog.FindTexture(Donor)!.Outputs[2]);
        var prepared=items.Get(Donor)!;Check.True(prepared.OzmaFilmVariants is not null);
        Check.Equal(prepared.OzmaFilmVariants,items.Get(light)!.OzmaFilmVariants);
        var character=TownRouteCatalogTests.Character(100) with{Town=38,Area=0};
        character=character with{Gameplay=character.Gameplay with{Initialized=true,Progression=character.Gameplay.Progression with{Hp=100}}};
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character);
        var empty=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,character.Id,character.Revision,[]){Gold=123456};
        var vouchers=Materialize(LocalAssetMutations.PlanGrant(account,empty,
            LocalGiftBoxRules.Grant(items.Get(voucher)!,2,DateTimeOffset.UtcNow)));
        var uid=Guid.ParseExact("1b5a8bcbe0c34ddf91d26e8a94283745","N");
        LocalItemAsset Source(LocalItemTemplate template,byte option)
        {
            var raw=new byte[119];raw[114]=option;
            return new(uid,template,1,0,9,new(123456,21),raw.ToImmutableArray(),[]);
        }
        LocalAssetsSnapshot Before(LocalItemAsset row)=>LocalItemRules.WithItems(vouchers,LocalItemRules.All(vouchers).Append(row));
        var command=new LocalEquipmentCraftCommand(1538,LocalEquipmentCraftMethod.Texture,0,9,Donor,Selection:2)
            {PortableTemplateId=(int)voucher};
        foreach(var source in new[]{Source(prepared with{OzmaFilmVariants=null},0),
            Source(prepared with{OzmaFilmVariants=null},2),Source(prepared,3)})
        {
            var before=Before(source);
            var first=LocalEquipmentCraftRules.Plan(account,before,command,catalog,items,0);
            var repeated=LocalEquipmentCraftRules.Plan(account,before,command,catalog,items,0);
            Check.True(first.Result.Succeeded);Check.True(LocalItemRules.SameAssets(first.Assets,repeated.Assets));
            var changed=LocalItemRules.All(first.Assets).Single(row=>row.InstanceId==uid);
            Check.Equal(light,changed.Template.TemplateId);Check.Equal(uid,changed.InstanceId);Check.Equal(source.Slot,changed.Slot);
            Check.Equal(source.Attributes,changed.Attributes);Check.Equal(vouchers.Gold,first.Assets.Gold);
            Check.Equal(1u,LocalItemRules.All(first.Assets).Single(row=>row.Template.TemplateId==voucher).Count);
            Check.True(changed.Raw119[114] is >=1 and <=3,"A legacy empty film must acquire one stable legal option during texture conversion");
            if(source.Raw119[114]!=0)Check.Equal(source.Raw119[114],changed.Raw119[114]);
            Check.Bytes(new byte[4],changed.Raw119.AsSpan(115,4).ToArray());
            Check.Equal(items.Get(light)!.OzmaFilmVariants,changed.Template.OzmaFilmVariants);
        }
        // The existing byte2 is valid in both declarations; rejection must
        // concern the conflicting frozen option list rather than that byte.
        var conflicting=Source(prepared with{OzmaFilmVariants=new(1,2,4)},2);
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(account,Before(conflicting),command,catalog,items,0));
        return Task.CompletedTask;
    }

    private static void AssertInventory(LocalAssetsSnapshot assets,LocalItemAsset row,byte option)
    {
        byte[] core=LocalAssetsPackets.ItemRow(LocalAssetsModule.ItemView(row));AssertCore(core,option);
        Check.True(LocalAssetsModule.BagPacket(assets).AsSpan().IndexOf(core)>=0);
        Check.Bytes(core,LocalAssetsPackets.OrdinaryBagUpdate(null,[LocalAssetsModule.ItemView(row)]).AsSpan(3,153).ToArray());
    }
    private static void AssertCore(byte[] core,byte option)
    {
        Check.Equal(153,core.Length);Check.Equal(option,core[114]);Check.Bytes(new byte[4],core.AsSpan(115,4).ToArray());
        Check.Equal(4,core[123]&4);Check.Equal(Donor,BinaryPrimitives.ReadUInt32LittleEndian(core.AsSpan(124)));
    }
}
