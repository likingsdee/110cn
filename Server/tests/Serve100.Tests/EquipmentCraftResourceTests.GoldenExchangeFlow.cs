using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class EquipmentCraftResourceTests
{
    private static Task ActualGoldenExchangeFlow()
    {
        const uint boxId=490021465,belt=400230176,stone=400350507,thought=490021192,soul=10158124;
        string pvf=Environment.GetEnvironmentVariable("SERVE100_SELECTION_PVF_PATH")??Path.Combine(Program.Root,"Data","Pvf","Script.pvf");
        using var resources=new PvfResourceProvider(pvf,Path.Combine(Path.GetDirectoryName(Path.GetFullPath(pvf))!,"Client100Profile.json"));
        var commerce=new LocalCommerceCatalog(resources);commerce.Prepare();
        var catalog=new LocalEquipmentCraftCatalog(resources,commerce);catalog.Prepare([]);
        uint[] films=[belt,stone,400240156,400260192,400220163];
        var templates=new LocalPvfItemTemplates(resources);templates.Prepare([..films,thought,soul]);
        templates.RegisterOzmaFilmVariants(catalog,films);
        var boxes=new LocalPvfGiftBoxCatalog(resources);boxes.Prepare([boxId]);
        var box=boxes.Get(boxId)??throw new InvalidDataException("Missing condensed chaos quest box");
        var character=TownRouteCatalogTests.Character(100,12124,12394,12422) with {Town=40,Area=1};
        character=character with {Gameplay=character.Gameplay with {Initialized=true,Progression=character.Gameplay.Progression with {Hp=100}}};
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character);
        var empty=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,character.Id,character.Revision,[]){Gold=1000};
        var now=DateTimeOffset.UnixEpoch;
        LocalItemTemplate Payment(uint id)=>templates.Get(id)??throw new InvalidDataException($"Missing prepared exchange payment {id}");
        var seeded=Materialize(LocalAssetMutations.PlanChange(account,empty,[],[LocalGiftBoxRules.Grant(box.Template,1,now),
            LocalGiftBoxRules.Grant(Payment(thought),146,now),LocalGiftBoxRules.Grant(Payment(soul),2,now)],new()));
        LocalAssetsSnapshot Open(uint id)
        {
            var category=box.Categories.Single(row=>row.Rewards.Any(reward=>reward.TemplateId==id));
            return Materialize(LocalGiftBoxRules.Plan(account,seeded,EpicExchangeTests.Item(seeded,boxId).Slot,
                [new(id,0)],box,now,category.Index,category.SubIndex).Assets);
        }
        var before=Open(belt);
        var source=EpicExchangeTests.Item(before,belt);
        var request=new LocalEquipmentCraftCommand(16,LocalEquipmentCraftMethod.EpicExchange,0,source.Slot,belt,Mode:5){MaterialTemplateId=stone};
        var raid=new LocalChannelTownScene(account.OwnerGuid,account.Epoch,character.Id,new(98,1,429,166,5))
            {Kind=LocalChannelKind.Ozma,ChannelId=76,SelectionGeneration=1};
        catalog.RequireAccess(raid.TownCharacter(account),request);
        catalog.RequireAccess(character with {Town=80,Area=0},request);
        var hidden=TownRouteCatalogTests.Character(100,12124,12394) with {Town=80,Area=0};
        Check.Throws<InvalidDataException>(()=>catalog.RequireAccess(hidden,request));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(account,before,request,catalog,templates,998));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(account,before,request,catalog,templates,998,townScene:raid with {Position=raid.Position with {Area=2}}));
        Check.Throws<InvalidDataException>(()=>catalog.RequireAccess(raid.TownCharacter(account),request with {Mode=3}));
        Check.Throws<InvalidDataException>(()=>catalog.RequireAccess(character with {Town=81,Area=1},request));

        // Recreate the reported choices in separately seeded inventories, including
        // the same shoes in two bag positions. These are constructed game requests.
        foreach(var (slot,from,to) in new (ushort,uint,uint)[]{(41,belt,stone),(28,400240156,stone),
            (26,400260192,stone),(10,400240156,400220163),(30,400260192,stone)})
        {
            var acquired=Open(from);
            var positioned=LocalItemRules.WithItems(acquired,LocalItemRules.All(acquired).Select(row=>row.Template.TemplateId==from?row with {Slot=slot}:row));
            var chosen=request with {Slot=slot,TemplateId=from,MaterialTemplateId=to};
            var paid=LocalEquipmentCraftRules.Plan(account,positioned,chosen,catalog,templates,998,townScene:raid).Assets;
            Check.True(EpicExchangeTests.Item(paid,to).Attributes.EpicExchangeInstance);
            Check.Equal(73u,EpicExchangeTests.Item(paid,thought).Count);Check.Equal(1u,EpicExchangeTests.Item(paid,soul).Count);
        }
        foreach(bool historicalTemplate in new[]{false,true})
        {
            var assets=historicalTemplate?LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(row=>row.InstanceId==source.InstanceId
                ?row with {Template=row.Template with {OzmaFilmVariants=null}}:row)):before;
            var converted=LocalEquipmentCraftRules.Plan(account,assets,request,catalog,templates,998,townScene:raid);
            LocalEquipmentCraftRules.ValidateTransition(account,assets,character,converted.Assets,catalog,templates,raid);
            var committed=EquipmentSelectionTests.Commit(EquipmentSelectionTests.Match(account,assets),converted with {Assets=Materialize(converted.Assets)});
            var after=committed.Assets;var output=EpicExchangeTests.Item(after,stone);
            Check.True(output.InstanceId!=source.InstanceId&&LocalItemRules.All(after).All(row=>row.InstanceId!=source.InstanceId));
            Check.Equal(999u,output.Attributes.QualitySeed);Check.Equal(empty.Gold,after.Gold);
            Check.Equal(73u,EpicExchangeTests.Item(after,thought).Count);Check.Equal(1u,EpicExchangeTests.Item(after,soul).Count);
            Check.True(output.Attributes.EpicExchangeInstance&&output.Attributes.DisjointRestricted&&output.Attributes.BanTransportStone);
            byte[] core=LocalAssetsPackets.ItemRow(LocalAssetsModule.ItemView(output));
            Check.Equal(1,core[119]&1);Check.Equal(1,core[123]&1);Check.Equal((byte)1,core[109]);
            Check.True(core[114] is >=1 and <=3);Check.Equal(output.Raw119[114],core[114]);
            var reverse=request with {Sequence=17,Slot=output.Slot,TemplateId=stone,MaterialTemplateId=belt};
            var twice=LocalEquipmentCraftRules.Plan(committed.Account,after,reverse,catalog,templates,99,townScene:raid).Assets;
            Check.Equal(belt,LocalItemRules.All(twice).Single().Template.TemplateId);Check.Equal(empty.Gold,twice.Gold);
        }
        return Task.CompletedTask;

        static LocalAssetsSnapshot Materialize(LocalAssetsSnapshot state)=>LocalItemRules.WithItems(state,
            LocalItemRules.All(state).Select(row=>row.InstanceId==Guid.Empty?row with {InstanceId=Guid.NewGuid()}:row));
    }
}
