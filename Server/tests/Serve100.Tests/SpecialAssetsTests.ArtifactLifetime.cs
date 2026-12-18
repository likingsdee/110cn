using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class SpecialAssetsTests
{
    private static Task ArtifactLifetime()
    {
        var now=DateTimeOffset.FromUnixTimeSeconds(1794873600);
        foreach(byte color in new byte[]{27,28,29})
        {
            var original=Asset(LocalSpecialItemKind.PetArtifact);
            byte[] raw=original.Core153.ToArray();
            BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(6),original.Attributes.QualitySeed);
            BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(11),45);
            raw[152]=0xA5;
            var row=original with {Template=original.Template with {WornSlot=color},
                Artifact=original.Artifact! with {Color=color},Attributes=original.Attributes with {Durability=45},Core153=raw.ToImmutableArray()};
            string saved=JsonSerializer.Serialize(row);
            var item=LocalSpecialAssetsModule.ItemView(row,now);
            var core=LocalSpecialAssetsPackets.Core(item);
            // Native038EECA7 zero-extends Core0B;03ACAE35 tests its copied signed value >0.
            // 45 and FFFF both select a period. Permanent0 avoids that branch.
            Check.Bytes([0,0],core.AsSpan(11,2).ToArray());
            Check.Equal(row.Attributes.QualitySeed,BinaryPrimitives.ReadUInt32LittleEndian(core.AsSpan(6)));
            Check.Equal(0,BinaryPrimitives.ReadInt32LittleEndian(core.AsSpan(56)));
            Check.Bytes([0,0],LocalSpecialAssetsPackets.PetBag([item]).AsSpan(3+11,2).ToArray());
            var worn=row with {Location=3,Slot=color};
            Check.Bytes([0,0],LocalSpecialAssetsPackets.ArtifactWorn([LocalSpecialAssetsModule.ItemView(worn,now)])
                .AsSpan(3+(color-27)*153+11,2).ToArray());
            var actor=LocalEquipmentPackets.ActorRow(LocalSpecialAssetsModule.EquipmentView(worn,now));
            Check.Bytes([0,0],actor.AsSpan(10,2).ToArray());
            Check.Equal(row.Attributes.QualitySeed,BinaryPrimitives.ReadUInt32LittleEndian(actor.AsSpan(5)));
            Check.Equal(saved,JsonSerializer.Serialize(row));
            // Serialization cold read retains the historical45, unknown tail, identity and detail.
            var cold=JsonSerializer.Deserialize<LocalSpecialAsset>(saved)!;
            Check.Equal(saved,JsonSerializer.Serialize(cold));Check.Equal((ushort)45,cold.Attributes.Durability);
            Check.Bytes(raw,cold.Core153.ToArray());
            Check.Bytes(core,LocalSpecialAssetsPackets.Core(LocalSpecialAssetsModule.ItemView(cold,now.AddDays(2))));
            byte[] conflicted=raw.ToArray();BinaryPrimitives.WriteInt32LittleEndian(conflicted.AsSpan(56),123456);
            foreach(var guarded in new[]{
                row with {Attributes=row.Attributes with {ExpiresAt=now.ToUnixTimeSeconds()+3600}},
                row with {Template=row.Template with {ResourceExpiration=now.ToUnixTimeSeconds()+3600}},
                row with {Template=row.Template with {RelativeLifetimeSeconds=3600}},
                row with {Template=row.Template with {DailyDeletion=true}},
                row with {Template=row.Template with {WeeklyDeletionDay=4}},
                row with {Core153=conflicted.ToImmutableArray()},row with {Artifact=null}})
            {
                Check.Equal((ushort)45,LocalSpecialAssetsModule.ItemView(guarded,now).Durability);
                Check.Equal((ushort)45,LocalSpecialAssetsModule.EquipmentView(guarded with {Slot=color},now).Durability);
            }
            var sentinel=row with {Attributes=row.Attributes with {Durability=ushort.MaxValue}};
            Check.Equal((ushort)0,LocalSpecialAssetsModule.ItemView(sentinel,now).Durability);
        }
        foreach(var kind in new[]{LocalSpecialItemKind.Avatar,LocalSpecialItemKind.Pet})
        {
            var row=Asset(kind);Check.Equal(row.Attributes.Durability,LocalSpecialAssetsModule.ItemView(row,now).Durability);
        }
        var rune=Asset(LocalSpecialItemKind.PetArtifact) with {Template=Template(LocalSpecialItemKind.PetArtifact) with {Kind=LocalSpecialItemKind.RuneStone}};
        Check.Equal(rune.Attributes.Durability,LocalSpecialAssetsModule.ItemView(rune,now).Durability);
        return Task.CompletedTask;
    }
}
