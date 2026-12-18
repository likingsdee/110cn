using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalGmHostTests
{
    private static async Task TeleportPotion()
    {
        await using var h=await Harness.New(new LocalGmPolicy(["local"]),seed:LocalTeleportTests.Seed,
            teleports:new LocalTeleportTests.Catalog(),teleportTowns:new LocalTeleportTests.Towns());
        using var socket=await h.Connect();byte[] body=Convert.FromHexString("03008B833F1D0027000000004602B10001");
        byte[] unsupported=body.ToArray();unsupported[^1]=2;
        await CounterTests.Write(socket,PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,237,129,unsupported));
        Check.Bytes([0,0,0],(await LocalEntryTests.ReadExpected(socket,1,237,129)).Body);
        await LocalEntryTests.ReadExpected(socket,0,LocalServerNoticePackets.Opcode,129);
        Check.Equal(0,h.Store.PreparedWrites);Check.Equal(2U,h.Owner.Snapshot.Get<LocalAssetsSnapshot>()!.Items.Single().Count);
        async Task ReadSuccess()
        {
            var ack=await LocalEntryTests.ReadExpected(socket,1,237,130);Check.Bytes([1],ack.Body);
            var area=await LocalEntryTests.ReadExpected(socket,0,23,130);
            Check.Equal(39U,BinaryPrimitives.ReadUInt32LittleEndian(area.Body.AsSpan(2)));
            Check.Equal((ushort)582,BinaryPrimitives.ReadUInt16LittleEndian(area.Body.AsSpan(7)));
            await LocalEntryTests.ReadExpected(socket,0,24,130);
        }
        await CounterTests.Write(socket,PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,237,130,body));
        await Check.Eventually(()=>h.Sink.Traces.Any(t=>t.Opcode==237&&t.Payload?.Sequence==130&&t.Outcome=="DispatchCompleted"));
        Check.True(h.Sink.Traces.Any(t=>t.Opcode==237&&t.Outcome=="LocalTeleportUsed"),string.Join(" | ",h.Sink.Traces.Where(t=>t.Opcode==237).Select(t=>t.Outcome+":"+t.Detail)));
        await ReadSuccess();
        await Check.Eventually(()=>h.Sink.Traces.Any(t=>t.Opcode==237&&t.Outcome=="LocalTeleportUsed"));
        var before=h.Owner.Snapshot.Get<LocalAssetsSnapshot>()!;Check.Equal(1U,before.Items.Single().Count);Check.Equal(1,h.Store.PreparedWrites);
        await CounterTests.Write(socket,PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,237,130,body));await ReadSuccess();
        Check.Equal(1,h.Store.PreparedWrites);Check.True(LocalItemRules.SameAssets(before,h.Owner.Snapshot.Get<LocalAssetsSnapshot>()!));
        await CounterTests.Write(socket,PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,237,131,body[..16]));
        var rejected=await LocalEntryTests.ReadExpected(socket,1,237,131);Check.Bytes([0,0,0],rejected.Body);
        await LocalEntryTests.ReadExpected(socket,0,LocalServerNoticePackets.Opcode,131);await NoReply(socket);
        Check.Equal(1,h.Store.PreparedWrites);var account=h.Owner.Snapshot.Get<LocalAccountSnapshot>()!;
        var cold=await ColdStore(h.Fixture);
        var saved=await cold.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
        Check.Equal(LocalTeleportTests.Arrival,LocalTownRules.Point(saved.Selected!));
        Check.Equal(1U,(await cold.ReadAssetsAsync(saved,default)).Items.Single().Count);
    }
    private static async Task TeleportAura()
    {
        await using var h=await Harness.New(new LocalGmPolicy(["local"]),seed:LocalAuraTeleportTests.Seed,
            teleports:new LocalAuraTeleportTests.Catalog(),teleportTowns:new LocalTeleportTests.Towns());
        using var socket=await h.Connect();var body=Convert.FromHexString("0000000000000027000000004602B10003");
        for(int replay=0;replay<2;replay++)
        {
            await CounterTests.Write(socket,PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,237,132,body));
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,237,132)).Body);
            await LocalEntryTests.ReadExpected(socket,0,23,132);await LocalEntryTests.ReadExpected(socket,0,24,132);
            Check.Equal(1,h.Store.PreparedWrites);Check.Equal(2u,h.Owner.Snapshot.Get<LocalAssetsSnapshot>()!.Items.Single().Count);
        }
        var account=h.Owner.Snapshot.Get<LocalAccountSnapshot>()!;
        Check.Equal(LocalTeleportTests.Arrival,LocalTownRules.Point(account.Selected!));Check.True(account.Selected!.Gameplay.AuraTeleportUsedAt>0);
        var cold=await ColdStore(h.Fixture);var saved=await cold.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
        Check.Equal(account.Selected.Gameplay.AuraTeleportUsedAt,saved.Selected!.Gameplay.AuraTeleportUsedAt);
        Check.Equal(2u,(await cold.ReadAssetsAsync(saved,default)).Items.Single().Count);
    }
}
