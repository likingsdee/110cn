using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using Serve100.Game;

namespace Serve100.Tests;

internal static class EquipmentSelectionCoreTests
{
    private static readonly string Hash=new('A',64);
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Equipment selection scalar metadata survives cold JSON without changing identity or core",RoundTrip);
        yield return("Equipment selection rejects invalid source type hash zero lanes and incomplete core or detail",RejectsMalformedState);
        yield return("Equipment selection metadata cannot enter through ordinary new asset acquisition",AcquisitionGates);
        yield return("Equipment selection absent metadata preserves legacy opaque core and detail",LegacyOpaque);
        yield return("Equipment selection helpers change only validated typed metadata and preserve every core byte",CoreHelpers);
        yield return("Equipment selection permits later ordinary crafting without claiming opaque raw bytes",OrdinaryCrafting);
    }
    private static LocalItemTemplate Template()=>new(100001,LocalItemKind.Equipment,9,64,14,1,45,100,ushort.MaxValue,Hash)
        {WornSlotIsNative=true};
    private static LocalItemAsset Item()=>new(Guid.NewGuid(),Template(),1,0,9,new(123456,45),new byte[119].ToImmutableArray(),[]);
    private static LocalAssetsSnapshot Snapshot(LocalItemAsset row)=>new(Guid.NewGuid(),1,1,0,[]){Items=[row]};
    // Saved JSON makes the optional-field RED compile before the model exists.
    private static LocalItemAttributes Saved(LocalItemAttributes attributes,int first=1,int second=2,int third=0,int fourth=4,string? hash=null)
    {
        var json=JsonNode.Parse(JsonSerializer.Serialize(attributes))!.AsObject();
        json["Selection"]=new JsonObject{["First"]=first,["Second"]=second,["Third"]=third,["Fourth"]=fourth,["SourceHash"]=hash??Hash};
        return JsonSerializer.Deserialize<LocalItemAttributes>(json.ToJsonString())!;
    }
    private static Task RoundTrip()
    {
        var row=Item();row=row with {Attributes=Saved(row.Attributes)};
        using var json=JsonDocument.Parse(JsonSerializer.Serialize(row.Attributes));
        Check.True(json.RootElement.TryGetProperty("Selection",out var state),"Saved equipment selection metadata was discarded");
        Check.Equal(1,state.GetProperty("First").GetInt32());Check.Equal(2,state.GetProperty("Second").GetInt32());
        Check.Equal(0,state.GetProperty("Third").GetInt32());Check.Equal(4,state.GetProperty("Fourth").GetInt32());
        Check.Equal(Hash,state.GetProperty("SourceHash").GetString()!);
        LocalItemRules.Validate(row,Snapshot(row));
        var restored=JsonSerializer.Deserialize<LocalItemAsset>(JsonSerializer.Serialize(row))!;
        Check.Equal(row.Attributes,restored.Attributes);Check.True(LocalItemRules.Same(row,restored));
        Check.Equal(row.InstanceId,restored.InstanceId);Check.Bytes(row.Raw119.ToArray(),restored.Raw119.ToArray());
        Check.Bytes(row.Detail.ToArray(),restored.Detail.ToArray());return Task.CompletedTask;
    }
    private static Task RejectsMalformedState()
    {
        var row=Item();row=row with {Attributes=Saved(row.Attributes)};
        foreach(var invalid in new[]{
            row with {Attributes=Saved(row.Attributes,first:0,second:0,third:0,fourth:0)},
            row with {Attributes=Saved(row.Attributes,hash:"bad")},
            row with {Attributes=Saved(row.Attributes,hash:new string('G',64))},
            row with {Attributes=Saved(row.Attributes,hash:new string('B',64))},
            row with {Attributes=Saved(row.Attributes,hash:Hash.ToLowerInvariant())},
            row with {Template=row.Template with {Kind=LocalItemKind.Stackable}},
            row with {Template=row.Template with {WornSlotIsNative=false}},
            row with {Template=row.Template with {MinimumLevel=99}},
            row with {Template=row.Template with {MinimumLevel=101}},
            row with {Raw119=new byte[118].ToImmutableArray()},
            row with {Raw119=new byte[120].ToImmutableArray()},
            row with {Raw119=default},row with {Detail=[0xAA]},row with {Detail=[1,2,3,4,5,6]},row with {Detail=default}})
            Check.Throws<InvalidDataException>(()=>LocalItemRules.Validate(invalid,Snapshot(invalid)));
        foreach(int lane in new[]{-1,256})
            Check.Throws<JsonException>(()=>Saved(row.Attributes,first:lane));
        return Task.CompletedTask;
    }
    private static Task AcquisitionGates()
    {
        var row=Item();Check.True(LocalItemRules.OrdinaryNew(row));
        var selected=row with {Attributes=Saved(row.Attributes)};
        Check.True(!LocalItemRules.OrdinaryNew(selected),"An already selected typed instance must not pass the ordinary new-item whitelist");
        Check.True(!LocalItemRules.SupportedNew(selected));return Task.CompletedTask;
    }
    private static Task LegacyOpaque()
    {
        var row=Item();var raw=Enumerable.Range(0,119).Select(i=>checked((byte)i)).ToImmutableArray();
        row=row with {Raw119=raw,Detail=[0xAA,0xBB]};LocalItemRules.Validate(row,Snapshot(row));
        using var json=JsonDocument.Parse(JsonSerializer.Serialize(row.Attributes));
        Check.True(!json.RootElement.TryGetProperty("Selection",out _));
        var restored=JsonSerializer.Deserialize<LocalItemAsset>(JsonSerializer.Serialize(row))!;
        Check.True(LocalItemRules.Same(row,restored));LocalItemRules.Validate(restored,Snapshot(restored));
        Check.Bytes(raw.ToArray(),restored.Raw119.ToArray());Check.Bytes(new byte[]{0xAA,0xBB},restored.Detail.ToArray());
        return Task.CompletedTask;
    }
    private static Task OrdinaryCrafting()
    {
        var row=Item();row=row with {Attributes=Saved(row.Attributes)};
        Check.True(LocalEquipmentCraftRules.Ordinary(row));
        var reinforced=LocalEquipmentCraftRules.WithAttributes(row,row.Attributes with {Reinforcement=7});
        Check.True(LocalEquipmentCraftRules.Ordinary(reinforced));
        Check.Equal(row.Attributes,reinforced.Attributes with {Reinforcement=0});Check.Equal(row.InstanceId,reinforced.InstanceId);
        Check.Bytes(row.Raw119.ToArray(),reinforced.Raw119.SetItem(10,0).ToArray());
        Check.True(!LocalEquipmentCraftRules.Ordinary(row with {Raw119=row.Raw119.SetItem(101,0xA5)}),
            "Selection must not take ownership of a legacy opaque core lane");
        Check.True(!LocalEquipmentCraftRules.Ordinary(row with {Detail=[1]}));
        Check.True(!LocalEquipmentCraftRules.Ordinary(row with {Attributes=Saved(row.Attributes,hash:new string('B',64))}));
        var weapon=row with {Template=new(row.Template.TemplateId,LocalItemKind.Weapon,9,64,12,1,45,100,ushort.MaxValue,Hash)
            {WeaponQualification=LocalWeaponQualification.None}};
        LocalItemRules.Validate(weapon,Snapshot(weapon));Check.True(LocalEquipmentCraftRules.Ordinary(weapon));
        return Task.CompletedTask;
    }
    private static Task CoreHelpers()
    {
        var row=Item();var raw=row.Raw119.SetItem(97,0xA5).SetItem(101,0x5A).SetItem(114,0x7E);
        row=row with {Raw119=raw};var state=new LocalEquipmentSelectionState(1,0,3,4,Hash);
        var selected=LocalEquipmentSelectionCore.WithState(row,state);
        Check.True(LocalItemRules.Same(row with {Attributes=row.Attributes with {Selection=state}},selected));
        Check.Bytes(raw.ToArray(),selected.Raw119.ToArray());Check.Bytes(row.Detail.ToArray(),selected.Detail.ToArray());
        Check.True(LocalItemRules.Same(row,LocalEquipmentSelectionCore.WithoutState(selected)));
        Check.True(LocalItemRules.Same(row,LocalEquipmentSelectionCore.WithState(selected,null)));
        Check.True(ReferenceEquals(row,LocalEquipmentSelectionCore.WithoutState(row)));
        var opaque=row with {Detail=[0xAA,0xBB]};
        Check.True(ReferenceEquals(opaque,LocalEquipmentSelectionCore.WithoutState(opaque)));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentSelectionCore.WithState(opaque,state));
        var knownDetail=Item() with {Detail=[1,2,3,4,5]};
        var savedDetail=LocalEquipmentSelectionCore.WithState(knownDetail,state);
        Check.Bytes(new byte[]{1,2,3,4,5},savedDetail.Detail.ToArray());
        Check.True(LocalItemRules.Same(knownDetail,LocalEquipmentSelectionCore.WithoutState(savedDetail)));
        Check.True(!LocalEquipmentCraftRules.Ordinary(savedDetail));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentSelectionCore.WithState(row,state with {First=0,Third=0,Fourth=0}));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentSelectionCore.WithState(row,state with {SourceHash=null!}));
        var invalid=selected with {Attributes=selected.Attributes with {Selection=state with {SourceHash=new string('B',64)}}};
        Check.Throws<InvalidDataException>(()=>LocalEquipmentSelectionCore.WithoutState(invalid));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentSelectionCore.WithState(invalid,state));
        return Task.CompletedTask;
    }
}
