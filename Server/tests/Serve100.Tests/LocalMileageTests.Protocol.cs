using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalMileageTests
{
    private sealed class MileageProjectionOwner:ICommandExecutor
    {
        public LocalMileageItemOutcome Result=null!;
        public LocalMileageItemCommand? Last;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {Last=(LocalMileageItemCommand)command;return ValueTask.FromResult(new CommandEffect("Mileage",Result));}
    }
    private sealed class MileageOriginal:IFrameHandler
    {
        public int Calls;
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {Calls++;return ValueTask.FromResult(new RouteResult("Original"));}
    }
    private static async Task HostProjection()
    {
        byte[] visibility=LocalFatePackets.EventVisibility108(LocalServerActivities.Current);
        Check.Equal(108,visibility.Length);Check.Equal((byte)7,visibility[0]);Check.Equal((byte)0,visibility[1]);
        Check.Throws<ProtocolException>(()=>LocalFatePackets.EventVisibility108(new ushort[]{4171,59999}));
        var owner=new MileageProjectionOwner();await using var session=new GameSession(8,owner);var account=LocalAccountSnapshot.Empty(session.Id);
        var assets=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,1,0,[]){Mileage=new(600,7,3)};
        owner.Result=new(LocalMileageItemStatus.Used,account,assets);
        var original=new MileageOriginal();var handler=LocalMileageModule.Routes([new(new(TransportKind.Game,PacketDirection.ClientToServer,1,507),original)]).Single().Value;
        var frames=new List<WirePacket>();var context=new RouteContext(session,(raw,_)=>
        {frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        byte[] body=Convert.FromHexString("41000000000000480000000000000000000000");
        WirePacket Packet(byte[] bytes)=>PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,507,321,bytes),TransportKind.Game,PacketDirection.ClientToServer);
        await handler.HandleAsync(Packet(body),context,default);
        Check.Equal(new LocalMileageItemCommand(321,65,0),owner.Last!);Check.True(frames.Select(frame=>frame.Opcode).SequenceEqual(new ushort[]{507,413,14}));
        Check.Bytes(Convert.FromHexString("0141000048000000"),frames[0].Body);Check.Bytes(LocalMileagePackets.Snapshot(600,7,3),frames[1].Body);Check.ConsumableSlot(frames[2].Body,65,uint.MaxValue,0);
        owner.Result=owner.Result with {Result=LocalMileageItemStatus.Replay};frames.Clear();await handler.HandleAsync(Packet(body),context,default);
        Check.Equal(3,frames.Count);Check.Bytes(Convert.FromHexString("00000041000048000000"),frames[0].Body);
        foreach(var status in new[]{LocalMileageItemStatus.Rejected,LocalMileageItemStatus.PersistenceFailure})
        {owner.Result=owner.Result with {Result=status};frames.Clear();await handler.HandleAsync(Packet(body),context,default);Check.Equal(1,frames.Count);Check.Bytes(Convert.FromHexString("00000041000048000000"),frames[0].Body);}
        owner.Result=owner.Result with {Result=LocalMileageItemStatus.LeaseLost};frames.Clear();await Check.ThrowsAsync<ProtocolException>(async()=>await handler.HandleAsync(Packet(body),context,default));Check.Equal(0,frames.Count);
        var other=body.ToArray();other[7]=58;await handler.HandleAsync(Packet(other),context,default);Check.Equal(1,original.Calls);
        byte[] page=new PacketWriter().U8(1).U8(0).U8(1).U8(0).U8(0).U8(255).U8(255).U32(1000258).U16(0).U32(0).U16(0).Bytes();
        var row=LocalCommercePackets.ReadCashSelections(page).Single();Check.True(row.MileagePage);Check.Equal(1000258u,row.Commodity);
        Check.Throws<ProtocolException>(()=>LocalCommercePackets.ReadCashCart(page));page[0]=2;Check.Throws<ProtocolException>(()=>LocalCommercePackets.ReadCashSelections(page));
    }
}
