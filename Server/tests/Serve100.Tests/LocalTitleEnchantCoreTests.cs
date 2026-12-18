using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalTitleEnchantCoreTests
{
    private static readonly string Hash=new('A',64),TableHash=new('B',64);
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Title enchant typed state survives JSON and projects independent native table option bytes",RoundTrip);
        yield return("Title enchant typed validation rejects wrong title identity malformed pair hash and core mismatch",RejectsMalformedState);
        yield return("Title enchant state cannot bypass ordinary or special acquisition safety gates",AcquisitionGates);
        yield return("Title enchant absent metadata preserves existing opaque item cores without reinterpretation",LegacyOpaque);
        yield return("Title enchant core helpers replace only the pair and strip only validated typed state",CoreHelpers);
    }
    private static LocalItemTemplate Title()=>new(400330359,LocalItemKind.Equipment,9,64,13,1,45,1,ushort.MaxValue,Hash)
        {WornSlotIsNative=true};
    private static LocalItemAsset Item()=>new(Guid.NewGuid(),Title(),1,0,9,new(123456,45),new byte[119].ToImmutableArray(),[]);
    private static LocalAssetsSnapshot Snapshot(LocalItemAsset row)=>new(Guid.NewGuid(),1,1,0,[]){Items=[row]};
    // Use saved JSON at the compatibility boundary so the RED compiles before
    // the optional state model exists. These are independent known wire keys.
    private static LocalItemAttributes Saved(LocalItemAttributes attributes,int table=10012,int option=0x3456,string? hash=null)
    {
        var json=JsonNode.Parse(JsonSerializer.Serialize(attributes))!.AsObject();
        json["TitleEnchant"]=new JsonObject{["TableId"]=table,["OptionId"]=option,["TableHash"]=hash??TableHash};
        return JsonSerializer.Deserialize<LocalItemAttributes>(json.ToJsonString())!;
    }
    private static ImmutableArray<byte> Core()
    {
        var raw=new byte[119];Convert.FromHexString("1C275634").CopyTo(raw,97);return raw.ToImmutableArray();
    }
    private static Task RoundTrip()
    {
        var row=Item();row=row with {Attributes=Saved(row.Attributes),Raw119=Core()};
        using var json=JsonDocument.Parse(JsonSerializer.Serialize(row.Attributes));
        Check.True(json.RootElement.TryGetProperty("TitleEnchant",out var state),"Saved title enchant metadata was discarded");
        Check.Equal(10012,state.GetProperty("TableId").GetInt32());Check.Equal(0x3456,state.GetProperty("OptionId").GetInt32());
        Check.Equal(TableHash,state.GetProperty("TableHash").GetString()!);
        LocalItemRules.Validate(row,Snapshot(row));
        byte[] projected=LocalAssetsPackets.ItemRow(LocalAssetsModule.ItemView(row));
        Check.Bytes(Convert.FromHexString("1C275634"),projected.AsSpan(97,4).ToArray());
        Check.Equal((ushort)10012,BinaryPrimitives.ReadUInt16LittleEndian(projected.AsSpan(97,2)));
        Check.Equal((ushort)0x3456,BinaryPrimitives.ReadUInt16LittleEndian(projected.AsSpan(99,2)));
        var restored=JsonSerializer.Deserialize<LocalItemAttributes>(JsonSerializer.Serialize(row.Attributes))!;
        Check.Equal(row.Attributes,restored);return Task.CompletedTask;
    }
    private static Task RejectsMalformedState()
    {
        var row=Item();row=row with {Attributes=Saved(row.Attributes),Raw119=Core()};
        foreach(var invalid in new[]{row with {Attributes=Saved(row.Attributes,table:0)},row with {Attributes=Saved(row.Attributes,option:0)},
            row with {Attributes=Saved(row.Attributes,hash:"bad")},row with {Attributes=Saved(row.Attributes,hash:new string('G',64))},
            row with {Template=row.Template with {WornSlot=14}},row with {Template=row.Template with {WornSlotIsNative=false}},
            row with {Template=row.Template with {Kind=LocalItemKind.Weapon,WornSlot=12}},
            row with {Raw119=row.Raw119.SetItem(97,0)},row with {Raw119=row.Raw119.SetItem(99,0)}})
            Check.Throws<InvalidDataException>(()=>LocalItemRules.Validate(invalid,Snapshot(invalid)));
        return Task.CompletedTask;
    }
    private static Task AcquisitionGates()
    {
        var ordinary=Item();Check.True(LocalItemRules.OrdinaryNew(ordinary));
        Check.True(!LocalItemRules.OrdinaryNew(ordinary with {Attributes=Saved(ordinary.Attributes)}),
            "A typed title enchant with an empty core must not pass the new-item whitelist");
        var avatar=new LocalSpecialAsset(Guid.Empty,SpecialAssetsTests.Template(LocalSpecialItemKind.Avatar),1,0,
            new(123456,37),new byte[153].ToImmutableArray(),Avatar:new(Guid.Empty,[],[],0));
        var empty=LocalGameplayProfile.Empty;
        LocalSpecialAssetsRules.ValidateSpecialTransition(empty,empty with {SpecialAssets=new([avatar])});
        var forged=avatar with {Attributes=Saved(avatar.Attributes)};
        Check.Throws<InvalidDataException>(()=>LocalSpecialAssetsRules.ValidateSpecialTransition(empty,empty with {SpecialAssets=new([forged])}));
        return Task.CompletedTask;
    }
    private static Task LegacyOpaque()
    {
        var old=Item();old=old with {Template=old.Template with {WornSlot=14},Raw119=Core(),Detail=[0xAA,0xBB]};
        LocalItemRules.Validate(old,Snapshot(old));
        using var json=JsonDocument.Parse(JsonSerializer.Serialize(old.Attributes));
        Check.True(!json.RootElement.TryGetProperty("TitleEnchant",out _));
        var restored=JsonSerializer.Deserialize<LocalItemAsset>(JsonSerializer.Serialize(old))!;
        Check.True(LocalItemRules.Same(old,restored));LocalItemRules.Validate(restored,Snapshot(restored));
        Check.Bytes(Convert.FromHexString("1C275634"),restored.Raw119.AsSpan(97,4).ToArray());
        return Task.CompletedTask;
    }
    private static Task CoreHelpers()
    {
        var source=Item();var raw=source.Raw119.ToArray();raw[96]=0xA5;raw[101]=0x5A;
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(14),7002);raw[18]=2;
        source=source with {Attributes=source.Attributes with {Enchantment=7002,EnchantUpgradeCount=2},
            Raw119=raw.ToImmutableArray(),Detail=[0xAA,0xBB]};
        var state=new LocalTitleEnchantState(10012,0x3456,TableHash);
        var changed=LocalTitleEnchantCore.WithState(source,state);
        var expected=raw.ToArray();Convert.FromHexString("1C275634").CopyTo(expected,97);
        Check.True(LocalItemRules.Same(source with {Attributes=source.Attributes with {TitleEnchant=state},Raw119=expected.ToImmutableArray()},changed));
        Check.Equal(97,LocalTitleEnchantCore.TableOffset);Check.Equal(99,LocalTitleEnchantCore.OptionOffset);
        Check.True(LocalItemRules.Same(source,LocalTitleEnchantCore.WithoutState(changed)));
        var legacy=source with {Raw119=expected.ToImmutableArray()};
        Check.True(ReferenceEquals(legacy,LocalTitleEnchantCore.WithoutState(legacy)),"Untyped opaque pair bytes must remain untouched");
        var corrupt=changed with {Raw119=changed.Raw119.SetItem(97,0)};
        Check.Throws<InvalidDataException>(()=>LocalTitleEnchantCore.WithoutState(corrupt));
        Check.Throws<InvalidDataException>(()=>LocalTitleEnchantCore.WithState(corrupt,state));
        Check.Throws<InvalidDataException>(()=>LocalTitleEnchantCore.WithState(source,state with {OptionId=0}));
        Check.Throws<InvalidDataException>(()=>LocalTitleEnchantCore.WithState(source,state with {TableHash=null!}));
        Check.Throws<InvalidDataException>(()=>LocalTitleEnchantCore.WithState(source with {Raw119=new byte[118].ToImmutableArray()},state));
        return Task.CompletedTask;
    }
}
