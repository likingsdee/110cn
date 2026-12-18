using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalEpicDesignTests
{
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Actual May2021 epic-design785 complete218 rows215 source limits31 permanent outputs preserve full instances",Actual);
    }
    private static Task Actual()
    {
        using var provider=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        VerifyActual(provider);return Task.CompletedTask;
    }
    internal static object VerifyActual(PvfResourceProvider provider)
    {
        var catalog=new LocalEpicDesignCatalog(provider);var definition=catalog.PrepareAll(490708785);
        Check.Equal(218,definition.MappingRows);Check.Equal(215,definition.Replacements.Count);Check.Equal(31,definition.Replacements.Values.Distinct().Count());
        Check.True(definition.Source.ResourceExpiration>Now);
        var(fixture,_,_)=Fixture();
        var sourceGrant=LocalGiftBoxRules.Grant(definition.Source,1,DateTimeOffset.FromUnixTimeSeconds(Now));
        var source=new LocalItemAsset(Guid.NewGuid(),definition.Source,1,0,65,sourceGrant.Attributes,sourceGrant.Raw119,[]);
        var targets=new List<object>();
        foreach(var pair in definition.Replacements.OrderBy(x=>x.Key))
        {
            var input=catalog.Target(pair.Key)!;var output=catalog.Target(pair.Value)!;
            var raw=Core(pair.Key,9,new(123456789,1,12));
            var old=new LocalItemAsset(Guid.NewGuid(),input.Template,1,0,9,new(123456789,1,12),raw.ToImmutableArray(),[0x45,0x50,0x49,0x43,0xFF]);
            var before=new LocalAssetsSnapshot(fixture.OwnerGuid,1,1,0,[]){Items=[source,old]};
            var plan=LocalEpicDesignRules.Plan(fixture,before,Request(),catalog,Now);
            var result=plan.Assets.Items.Single();
            Check.Equal(pair.Value,result.Template.TemplateId);Check.Equal(old.InstanceId,result.InstanceId);Check.Equal(old.Attributes,result.Attributes);
            Check.Bytes(ReplacedCore(old,pair.Value),result.Raw119.ToArray());Check.True(LocalItemRules.Bytes(old.Detail,result.Detail));
            Check.True(result.Template.ResourceExpiration is null&&result.Template.RelativeLifetimeSeconds==0&&result.Attributes.ExpiresAt is null);
            LocalEpicDesignRules.ValidatePlan(fixture,before,plan);
            targets.Add(new{Input=pair.Key,Output=pair.Value,InputAttach=input.AttachType,OutputAttach=output.AttachType,InputMaximumDurability=input.Template.MaximumDurability,
                OutputMaximumDurability=output.Template.MaximumDurability,OutputPermanent=result.Template.ResourceExpiration is null&&result.Template.RelativeLifetimeSeconds==0});
        }
        var socketCombination=NativeSocketCombination(provider,catalog,fixture,source,definition);
        return new{Source=definition.Source.TemplateId,definition.MappingRows,UniqueInputs=definition.Replacements.Count,UniqueOutputs=31,definition.Source.ResourceExpiration,
            Targets=targets,NativeSocketCombination=socketCombination,FusionInstance="NOT_OBSERVED; opaque nonempty suffix is a preservation fixture"};
    }
    private static object NativeSocketCombination(PvfResourceProvider provider,LocalEpicDesignCatalog catalog,LocalAccountSnapshot account,
        LocalItemAsset source,LocalEpicDesignDefinition definition)
    {
        var sockets=new LocalEmblemSocketCatalog(provider);
        var input=definition.Replacements.Keys.Order().Select(id=>catalog.Target(id)!).First(x=>x.Template.WornSlot==14);
        var types=sockets.EquipmentSocketTypes(14);Check.Equal(2,types.Length);
        uint emblem=Enumerable.Range(2500000,30005).Select(id=>(uint)id)
            .Where(id=>id is >=2500000 and <=2500004 or >=2510000 and <=2510004 or >=2520000 and <=2520004 or >=2530000 and <=2530004)
            .First(id=>LocalEmblemRules.Matches(types[0],sockets.EmblemColor(id)));
        var indices=provider.ReadCommerceIndex("stackable").Entries;
        LocalItemTemplate Material(uint id)=>LocalPvfGiftItemTemplates.Parse(id,false,provider.ReadCommerceText(indices[id]),provider.Probe(indices[id]).Sha256);
        var device=Material(LocalEquipmentSocketRules.MaterialTemplate);var gem=Material(emblem);
        var attributes=new LocalItemAttributes(123456789,1,12);var raw=Core(input.Template.TemplateId,9,attributes);Array.Clear(raw,60,9);
        var gear=new LocalItemAsset(Guid.NewGuid(),input.Template,1,0,9,attributes,raw.ToImmutableArray(),[0x45,0x50,0x49,0x43,0xFF]);
        LocalItemAsset Item(LocalItemTemplate template,ushort slot)
        {
            var grant=LocalGiftBoxRules.Grant(template,1,DateTimeOffset.FromUnixTimeSeconds(Now));
            return new(Guid.NewGuid(),template,1,0,slot,grant.Attributes,grant.Raw119,[]);
        }
        var assets=new LocalAssetsSnapshot(account.OwnerGuid,1,1,0,[]){Items=[source,gear,Item(device,66),Item(gem,289)]};
        var opened=LocalEquipmentSocketRules.Plan(account,assets,new(1,9,0,66),sockets,Now);
        var embedded=LocalEquipmentEmblemRules.Plan(account,opened.Assets,new(2,9,0,[new(289,0,0)]),sockets,Now);
        var full=embedded.Assets.Items.Single(x=>x.InstanceId==gear.InstanceId);Check.Equal((byte)2,full.Raw119[60]);
        Check.Equal(emblem,System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(full.Raw119.AsSpan(61,4)));
        var converted=LocalEpicDesignRules.Plan(account,embedded.Assets,Request(),catalog,Now);
        var result=converted.Assets.Items.Single();Check.Equal(full.InstanceId,result.InstanceId);
        Check.Bytes(ReplacedCore(full,definition.Replacements[input.Template.TemplateId]),result.Raw119.ToArray());
        Check.True(LocalItemRules.Bytes(full.Detail,result.Detail));LocalEpicDesignRules.ValidatePlan(account,embedded.Assets,converted);
        return new{Input=input.Template.TemplateId,Output=result.Template.TemplateId,SocketCount=result.Raw119[60],Emblem=emblem,CoreCreatedBy="LocalEquipmentSocketRules + LocalEquipmentEmblemRules with actual PVF",DetailBytes=result.Detail.Length};
    }
}
