using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class EmblemResourceTests
{
    private static Task SocketOpeningDevices()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalEmblemSocketCatalog(provider);
        var index=provider.ReadCommerceIndex("stackable").Entries;
        LocalItemTemplate Material(uint id)=>LocalPvfGiftItemTemplates.Parse(id,false,
            provider.ReadCommerceText(index[id]),provider.Probe(index[id]).Sha256);
        var seasonal=Material(490709680);
        var ordinary=Material(LocalEquipmentSocketRules.MaterialTemplate);
        Check.True(catalog.IsEquipmentSocketDevice(ordinary));
        Check.True(catalog.IsEquipmentSocketDevice(seasonal));
        Check.True(!catalog.IsEquipmentSocketDevice(seasonal with {ResourceHash=new string('A',64)}));
        Check.True(!catalog.IsEquipmentSocketDevice(seasonal with {TemplateId=490708780}));
        var buyer=TownRouteCatalogTests.Character(100);
        buyer=buyer with {Gameplay=buyer.Gameplay with {Initialized=true,Progression=buyer.Gameplay.Progression with {Hp=100}}};
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[buyer],buyer);
        const long now=1794614400;
        var grant=LocalGiftBoxRules.Grant(seasonal,12,DateTimeOffset.FromUnixTimeSeconds(now));
        var material=new LocalItemAsset(Guid.NewGuid(),seasonal,12,0,89,grant.Attributes,grant.Raw119,[]);
        var target=new LocalItemTemplate(700001,LocalItemKind.Equipment,9,64,22,1,45,1,ushort.MaxValue,SyntheticHash)
            { WornSlotIsNative=true };
        var gear=new LocalItemAsset(Guid.NewGuid(),target,1,0,12,new(1234567u,45),new byte[119].ToImmutableArray(),[]);
        var platinum=Material(10001269);
        Check.Equal((ushort)289,platinum.FirstBagSlot);
        Check.Equal((ushort)360,platinum.LastBagSlot);
        var emblems=LocalGiftBoxRules.Grant(platinum,2,DateTimeOffset.FromUnixTimeSeconds(now));
        var source=new LocalItemAsset(Guid.NewGuid(),platinum,2,0,289,emblems.Attributes,emblems.Raw119,[]);
        var bag=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,buyer.Id,0,[]){Items=[gear,material,source]};
        var request=new LocalEquipmentSocketCommand(1,12,100250756,89);
        var plan=LocalEquipmentSocketRules.Plan(account,bag,request,catalog,now);
        LocalEquipmentSocketRules.ValidatePlan(account,bag,plan);
        var raw=plan.Assets.Items.Single(r=>r.InstanceId==gear.InstanceId).Raw119;
        Check.Equal((byte)1,raw[60]);
        Check.Equal(-1,BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(61,4)));
        Check.Equal(0,BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(65,4)));
        Check.Equal(11u,plan.Assets.Items.Single(r=>r.InstanceId==material.InstanceId).Count);
        Check.Throws<InvalidDataException>(()=>LocalEquipmentSocketRules.Plan(account,plan.Assets,request,catalog,now));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentSocketRules.Plan(account,bag,request,catalog,seasonal.ResourceExpiration!.Value));
        var inlay=LocalEquipmentEmblemRules.Plan(account,plan.Assets,new(2,12,request.TargetReference,[new(289,123,0)]),catalog,now);
        LocalEquipmentEmblemRules.ValidatePlan(account,plan.Assets,inlay);
        var inlaid=inlay.Assets.Items.Single(row=>row.InstanceId==gear.InstanceId).Raw119;
        Check.Equal(10001269,BinaryPrimitives.ReadInt32LittleEndian(inlaid.AsSpan(61,4)));
        Check.Equal(0,BinaryPrimitives.ReadInt32LittleEndian(inlaid.AsSpan(65,4)));
        Check.Equal(1u,inlay.Assets.Items.Single(row=>row.InstanceId==source.InstanceId).Count);
        Check.Equal(new LocalEmblemRemaining(289,1),inlay.Remaining.Single());
        return Task.CompletedTask;
    }
}
