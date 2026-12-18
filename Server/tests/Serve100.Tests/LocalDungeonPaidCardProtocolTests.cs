using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using Serve100.Protocol;

namespace Serve100.Tests;

// Independent synthetic vectors from native0337D340 and033D3CEA field widths.
// No private client bytes, PVF or player data are loaded; UI is not observed.
internal static class LocalDungeonPaidCardProtocolTests
{
    private const string RewardHex="01FF00020000000044332211785634120100000000FFFF0000FFFF0000FFFF0000FFFF0000FFFF0000FFFF0000FFFF0000";
    // CRCs were fixed with an independent bit-at-a-time polynomial4DB89129
    // calculation, including the native sequence and direction header bytes.
    private const string FrameHex="0147004100000044147086341200000001FF00020000000044332211785634120100000000FFFF0000FFFF0000FFFF0000FFFF0000FFFF0000FFFF0000FFFF0000";
    private const string RequestHex="0147000F0000009A4155CF34120100";
    private static readonly LocalDungeonCardRewardView[] MixedRewards=[new(0,0x11223344),new(0x12345678,1)];

    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Dungeon paid card cost preserves the complete native35 reward vectors and kind1/2 tail",Cost);
        yield return("Dungeon paid card independent gold item rows consume all eight native71 groups",RewardRows);
        yield return("Dungeon paid card signed count sentinel quantity bounds retain empty and free vectors",Bounds);
        yield return("Dungeon paid card generic failure keeps status0 error0 and complete35B unclaimed owner tail",Rejected);
        yield return("Dungeon paid card independent CRC frame split merge and corruption",Codec);
        yield return("Dungeon paid card protocol real loopback TCP preserves request sequence and complete nonempty replies",Tcp);
    }

    private static Task Cost()
    {
        foreach(uint freeGold in new uint[]{0,0x11223344})
        foreach(uint cost in new uint[]{0,0x55667788,uint.MaxValue})
        {
            // Fixed native offsets; adding the free gold row shifts the entire
            // original tail by8. Only its paid-cost field changes this round.
            const int shift=8;
            var expected=new byte[261+shift];expected[139]=1;expected[195+shift]=1;
            BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(143),20);
            BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(147),30);
            BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(151),40);
            BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(197+shift),100);
            expected[159]=1;
            BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(164),freeGold);
            BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(167+shift),cost);
            byte[] actual=LocalDungeonSettlementPackets.ClearReward(10,20,30,40,freeGold,cost);
            Check.Bytes(expected,actual);
            if(cost==0)Check.Bytes(expected,LocalDungeonSettlementPackets.ClearReward(10,20,30,40,freeGold));
        }
        return Task.CompletedTask;
    }

    private static Task RewardRows()
    {
        foreach(bool freeRevealed in new[]{false,true})
        {
            byte[] expected=Convert.FromHexString(RewardHex);expected[1]=freeRevealed?(byte)0:(byte)255;
            byte[] actual=LocalDungeonSettlementPackets.PaidCard(freeRevealed,MixedRewards);
            Check.Bytes(expected,actual);Check.Equal(49,actual.Length);
            Consume(actual,freeRevealed,MixedRewards);
        }
        LocalDungeonCardRewardView[] wide=[new(0,uint.MaxValue),new(uint.MaxValue-1,0xA1B2C3D4)];
        byte[] wideActual=LocalDungeonSettlementPackets.PaidCard(true,wide);
        Check.Bytes(Convert.FromHexString("FFFFFFFFFEFFFFFFD4C3B2A1"),wideActual[8..20]);
        Consume(wideActual,true,wide);
        return Task.CompletedTask;
    }

    private static Task Bounds()
    {
        foreach(bool free in new[]{false,true})
        {
            byte[] empty=Convert.FromHexString("01FF000000FFFF0000FFFF0000FFFF0000FFFF0000FFFF0000FFFF0000FFFF0000");
            empty[1]=free?(byte)0:(byte)255;
            Check.Bytes(empty,LocalDungeonSettlementPackets.PaidCard(free,[]));
            Check.Bytes(empty,LocalDungeonSettlementPackets.EmptyPaidCard(free));
            byte[] freeVector=Convert.FromHexString("0100FF0000FFFF0000FFFF0000FFFF0000FFFF0000FFFF0000FFFF0000FFFF0000");
            freeVector[2]=free?(byte)0:(byte)255;
            Check.Bytes(freeVector,LocalDungeonSettlementPackets.FreeCard(free));
        }
        var maximum=Enumerable.Repeat(new LocalDungeonCardRewardView(0,1),127).ToArray();
        byte[] body=LocalDungeonSettlementPackets.PaidCard(false,maximum);
        Check.Equal(1049,body.Length);Check.Equal((byte)127,body[3]);Consume(body,false,maximum);
        Check.Throws<ProtocolException>(()=>LocalDungeonSettlementPackets.PaidCard(false,[..maximum,new(0,1)]));
        Check.Throws<ProtocolException>(()=>LocalDungeonSettlementPackets.PaidCard(false,[new(uint.MaxValue,1)]));
        Check.Throws<ProtocolException>(()=>LocalDungeonSettlementPackets.PaidCard(false,[new(0,0)]));
        Check.Throws<ProtocolException>(()=>LocalDungeonSettlementPackets.PaidCard(false,[new(0x12345678,0)]));
        Check.Throws<ProtocolException>(()=>LocalDungeonSettlementPackets.PaidCard(false,[null!]));
        Check.Throws<ArgumentNullException>(()=>LocalDungeonSettlementPackets.PaidCard(false,null!));
        return Task.CompletedTask;
    }

    private static Task Codec()
    {
        byte[] expected=Convert.FromHexString(FrameHex);
        byte[] actual=PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,71,0x1234,
            LocalDungeonSettlementPackets.PaidCard(false,MixedRewards));
        Check.Bytes(expected,actual);
        var decoded=PacketCodec.Decode(expected,TransportKind.Game,PacketDirection.ServerToClient);
        Check.Equal((byte)1,decoded.Class);Check.Equal((ushort)71,decoded.Opcode);
        Check.Equal((ushort)0x1234,decoded.Sequence);Check.True(!decoded.Compressed);
        Check.Bytes(Convert.FromHexString(RewardHex),decoded.Body);Consume(decoded.Body,false,MixedRewards);
        foreach(int chunk in new[]{1,7,expected.Length*2})
        {
            byte[] stream=[..expected,..expected];var accumulator=new FrameAccumulator(TransportKind.Game,PacketDirection.ServerToClient);
            var frames=new List<byte[]>();
            for(int at=0;at<stream.Length;at+=chunk)frames.AddRange(accumulator.Push(stream.AsSpan(at,Math.Min(chunk,stream.Length-at))));
            accumulator.Complete();Check.Equal(2,frames.Count);foreach(byte[] frame in frames)Check.Bytes(expected,frame);
        }
        byte[] bad=expected.ToArray();bad[20]^=1;
        Check.Throws<ProtocolException>(()=>PacketCodec.Decode(bad,TransportKind.Game,PacketDirection.ServerToClient));
        var truncated=new FrameAccumulator(TransportKind.Game,PacketDirection.ServerToClient);
        truncated.Push(expected.AsSpan(0,expected.Length-1));Check.Throws<ProtocolException>(truncated.Complete);
        return Task.CompletedTask;
    }

    private static Task Rejected()
    {
        const string failureHex="000000FFFF0000FFFF0000FFFF0000FFFF0000FFFF0000FFFF0000FFFF0000FFFF0000";
        const string failureFrameHex="014700330000000686EF9D3412000000000000FFFF0000FFFF0000FFFF0000FFFF0000FFFF0000FFFF0000FFFF0000FFFF0000";
        foreach(bool freeRevealed in new[]{false,true})
        {
            byte[] expected=Convert.FromHexString(failureHex);expected[3]=freeRevealed?(byte)0:(byte)255;
            byte[] actual=LocalDungeonSettlementPackets.PaidCardRejected(freeRevealed);
            Check.Bytes(expected,actual);Check.Equal(35,actual.Length);
            // Native common status reader consumes the error only on status0,
            // then ACK71 consumes the same complete owner groups as on success.
            using var reader=new BinaryReader(new MemoryStream(actual));
            Check.Equal((byte)0,reader.ReadByte());Check.Equal((ushort)0,reader.ReadUInt16());
            for(int member=0;member<8;member++)
            {
                Check.Equal(member==0&&freeRevealed?(byte)0:(byte)255,reader.ReadByte());
                Check.Equal((byte)255,reader.ReadByte());Check.Equal((sbyte)0,reader.ReadSByte());
                Check.Equal((byte)0,reader.ReadByte());
            }
            Check.Equal(reader.BaseStream.Length,reader.BaseStream.Position);
        }
        byte[] frame=Convert.FromHexString(failureFrameHex);
        Check.Bytes(frame,PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,71,0x1234,
            LocalDungeonSettlementPackets.PaidCardRejected()));
        var decoded=PacketCodec.Decode(frame,TransportKind.Game,PacketDirection.ServerToClient);
        Check.Equal((byte)1,decoded.Class);Check.Equal((ushort)71,decoded.Opcode);Check.Equal((ushort)0x1234,decoded.Sequence);
        Check.Bytes(Convert.FromHexString(failureHex),decoded.Body);Check.True(decoded.Body[0]==0);
        return Task.CompletedTask;
    }

    private static async Task Tcp()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        CancellationToken token=deadline.Token;
        var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();
        try
        {
            using var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
            await client.ConnectAsync((IPEndPoint)listener.LocalEndpoint,token);
            using Socket server=await listener.AcceptSocketAsync(token);server.NoDelay=true;
            byte[] request=Convert.FromHexString(RequestHex);
            var requests=new FrameAccumulator(TransportKind.Game,PacketDirection.ClientToServer);
            await Send(client,request.AsMemory(0,3),token);
            byte[] prefix=new byte[3];int received=await server.ReceiveAsync(prefix,SocketFlags.None,token);
            Check.True(received>0);Check.Equal(0,requests.Push(prefix.AsSpan(0,received)).Count);
            await Send(client,request.AsMemory(3),token);
            byte[] receivedRequest=(await Read(server,requests,1,token))[0];requests.Complete();Check.Bytes(request,receivedRequest);
            var selected=PacketCodec.Decode(receivedRequest,TransportKind.Game,PacketDirection.ClientToServer);
            var card=LocalDungeonSettlementPackets.ReadCard(selected.Body);Check.True(card.Paid);Check.Equal((byte)0,card.Member);
            byte[] reply=PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,71,selected.Sequence,
                LocalDungeonSettlementPackets.PaidCard(false,MixedRewards));
            await Send(server,new byte[]{reply[0]},token);
            var replies=new FrameAccumulator(TransportKind.Game,PacketDirection.ServerToClient);
            byte[] first=new byte[1];Check.Equal(1,await client.ReceiveAsync(first,SocketFlags.None,token));
            Check.Equal(0,replies.Push(first).Count);
            byte[] combined=[..reply[1..],..reply];await Send(server,combined,token);
            var frames=await Read(client,replies,2,token);replies.Complete();
            foreach(byte[] frame in frames)
            {
                Check.Bytes(Convert.FromHexString(FrameHex),frame);
                Consume(PacketCodec.Decode(frame,TransportKind.Game,PacketDirection.ServerToClient).Body,false,MixedRewards);
            }
        }
        finally{listener.Stop();}
    }

    private static async Task Send(Socket socket,ReadOnlyMemory<byte> bytes,CancellationToken token)
    {
        while(!bytes.IsEmpty)
        {
            int sent=await socket.SendAsync(bytes,SocketFlags.None,token);
            if(sent==0)throw new IOException("Protocol loopback send closed");bytes=bytes[sent..];
        }
    }
    private static async Task<List<byte[]>> Read(Socket socket,FrameAccumulator accumulator,int count,CancellationToken token)
    {
        var frames=new List<byte[]>();byte[] buffer=new byte[2048];
        while(frames.Count<count)
        {
            int received=await socket.ReceiveAsync(buffer,SocketFlags.None,token);
            if(received==0)throw new IOException("Protocol loopback receive closed");
            frames.AddRange(accumulator.Push(buffer.AsSpan(0,received)));
        }
        Check.Equal(count,frames.Count);return frames;
    }

    private static void Consume(byte[] body,bool freeRevealed,IReadOnlyList<LocalDungeonCardRewardView> expected)
    {
        // Independent native-shaped reader: no production DTO/parser is used.
        using var reader=new BinaryReader(new MemoryStream(body));Check.Equal((byte)1,reader.ReadByte());
        for(int member=0;member<8;member++)
        {
            Check.Equal(member==0&&freeRevealed?(byte)0:(byte)255,reader.ReadByte());
            Check.Equal(member==0?(byte)0:(byte)255,reader.ReadByte());
            int count=reader.ReadSByte();Check.True(count>=0);Check.Equal(member==0?expected.Count:0,count);
            for(int item=0;item<count;item++)
            {Check.Equal(expected[item].TemplateId,reader.ReadUInt32());Check.Equal(expected[item].Quantity,reader.ReadUInt32());}
            Check.Equal((byte)0,reader.ReadByte());
        }
        Check.Equal(reader.BaseStream.Length,reader.BaseStream.Position);
    }
}
