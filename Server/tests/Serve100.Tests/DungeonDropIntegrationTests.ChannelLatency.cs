using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Serve100.Protocol;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class DungeonDropIntegrationTests
{
    internal const string LargeHistoryEntryCase="Large history selection and channel round trip read permanent receipts once per entry";

    // The laboratory channel uses an area-zero spawn independent of the persisted town.
    private sealed class BenchmarkTownRoutes(ILocalTownRoutes town):ILocalTownRoutes
    {
        public LocalTownPoint? ChannelEntry(ushort id,LocalCharacter character)=>id==67?new(67,0,474,234,5):null;
        public bool IsRoom(ushort id,ushort area)=>town.IsRoom(id,area);
        public bool AllowsPosition(ushort id,ushort area,byte level,ushort x,ushort y)=>id==67?
            area==0&&x==474&&y==234:town.AllowsPosition(id,area,level,x,y);
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>town.AllowsTransition(from,to,level);
        public LocalTownPoint? RoomExit(ushort id,ushort area,byte level)=>town.RoomExit(id,area,level);
        public LocalTownPoint? RoomEntry(LocalCharacter character)=>town.RoomEntry(character);
    }

    private static async Task LargeHistoryChannelEntry()
    {
        const int chunks=21441,resultCharacters=8250;
        await using var f=await Fixture.Create(generalLatencyBenchmark:true,channelEntryBenchmark:true);
        using var first=await f.Open();
        await LocalEntryTests.List(first);
        ushort id=await LocalEntryTests.Create(first,"LARGEHISTORY",2);
        await SeedBurstProfile(f,id);
        await SeedPacedRichProfile(f,id);
        string input=new('I',1200),result=new('R',resultCharacters);
        var history=Enumerable.Range(1,chunks).Select(i=>new LocalRewardReceipt($"channel-entry:{i}",input,result,1)).ToArray();
        int bytes=await SeedPacedHistory(f,id,"{}"u8.ToArray(),history);
        Check.True(bytes>190*1024*1024&&bytes<201*1024*1024);
        await using(var db=await f.Database.Factory.OpenAsync(f.Token))
        {
            using var update=db.CreateCommand();
            update.CommandText="UPDATE local_entry_characters SET level=100 WHERE id=@id";
            update.Parameters.AddWithValue("@id",id);Check.Equal(1,await update.ExecuteNonQueryAsync(f.Token));
        }
        using var measures=new GeneralLatencyMeasurements("large-history-channel",bytes,chunks,resultCharacters);
        await Enter(first,"initial-town",19);
        first.Dispose();
        await Switch("switch-to-special-lobby",54);
        await Switch("return-to-town",19);
        measures.Complete=true;
        foreach(var sample in measures.Samples)
            Check.True(sample.HistoryScans<=1,$"{sample.Operation} read full character history {sample.HistoryScans} times");

        async Task Switch(string name,int channel)
        {
            var timer=Stopwatch.StartNew();
            using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
            using var directory=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
            await directory.ConnectAsync(IPAddress.Loopback,f.Server.ChannelPort,f.Token);
            await CounterTests.Write(directory,PacketCodec.EncodeChannel(PacketDirection.ClientToServer,11,new byte[32]));
            var keyPacket=await LocalEntryTests.Read(directory,TransportKind.Channel);
            Check.Equal((ushort)12,keyPacket.Opcode);
            string key=Encoding.ASCII.GetString(keyPacket.Body.AsSpan(4)).TrimEnd('\0');
            await CounterTests.Write(directory,PacketCodec.EncodeChannel(PacketDirection.ClientToServer,17,new byte[24]));
            var reply=await LocalEntryTests.Read(directory,TransportKind.Channel);
            Check.Equal((ushort)18,reply.Opcode);
            byte[] entries=ChannelProtection.Unprotect(reply.Body,key);
            int length=checked((int)BinaryPrimitives.ReadUInt32LittleEndian(entries.AsSpan(8)));
            int row=Enumerable.Range(0,length).Single(i=>Encoding.ASCII.GetString(entries,12+i*48,20).TrimEnd('\0')=="#ch."+channel);
            int port=checked((int)BinaryPrimitives.ReadUInt32LittleEndian(entries.AsSpan(12+48*row+44)));
            Check.Equal(f.Server.GameChannelPort(channel),port);
            await socket.ConnectAsync(IPAddress.Loopback,port,f.Token);
            var login=await LocalEntryTests.ReadExpected(socket,1,1,0);
            Check.Equal((byte)(channel==19?1:54),login.Body[3]);
            Check.Equal((uint)port,BinaryPrimitives.ReadUInt32LittleEndian(login.Body.AsSpan(22)));
            await LocalEntryTests.List(socket);
            f.Sessions.RemoveAll(session=>session.Completion.IsCompleted);
            await Enter(socket,name,channel);
            Console.WriteLine($"CHANNEL_CONNECT_TO_READY {name} {timer.Elapsed.TotalMilliseconds:F2} ms");
        }

        async Task Enter(Socket socket,string name,int channel)
        {
            await measures.Measure(name,"same-store",4,3,async sample=>
            {
                await sample.Send(socket,4,[0,0],3);
                var ack=await sample.Expected(socket,1,4,3);
                Check.Equal(id,BinaryPrimitives.ReadUInt16LittleEndian(ack.Body.AsSpan(9)));
                sample.FollowupOpcode=120;sample.FollowupSentMs=measures.ElapsedMs;
                await sample.Send(socket,120,[],4);await sample.Send(socket,120,[],5);
                // C63 is processed after both projections. Its ACK and wallet reply form
                // an ordered barrier even when successive lobby syncs send actor data.
                await sample.Send(socket,63,[],6);
                int syncs=0;bool count=false,bag=false,gauge=false;
                for(int i=0;i<180;i++)
                {
                    var packet=await sample.Read(socket,TimeSpan.FromSeconds(75));
                    if(packet.Class==1&&packet.Opcode==63&&packet.Sequence==6)break;
                    if(packet.Class==1&&packet.Opcode==120)syncs++;
                    if(packet.Class==0&&packet.Opcode==1734)count=true;
                    if(packet.Class==0&&packet.Opcode==13)bag=true;
                    if(packet.Class==0&&packet.Opcode==1929)gauge=true;
                    Check.True(i<179,"Channel projection did not reach the account-info barrier");
                }
                await sample.Expected(socket,0,53,6);
                sample.FollowupReplyMs=measures.ElapsedMs;
                Check.Equal(2,syncs);Check.True(count&&bag);if(channel==19)Check.True(gauge);
            });
            var state=f.Owner.Snapshot.Get<LocalChannelState>()!;
            Check.True(channel==19?f.Account.Phase==LocalEntryPhase.TownReady:state.Ready&&state.SpecialChannelId==54&&state.Position?.Town==67);
            Check.Equal(id,(ushort)f.Character.Id);
            Check.Equal(chunks,f.Assets.Receipts.Count);
            Check.Equal(result,f.Assets.Receipts[$"channel-entry:{chunks}"].Result);
        }
    }
}
