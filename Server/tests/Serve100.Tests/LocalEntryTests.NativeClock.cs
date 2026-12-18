using System.Buffers.Binary;
using System.Net.Sockets;
using System.Security.Cryptography;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalEntryTests
{
    private static Task NativeClockVectors()
    {
        byte[] material=Enumerable.Range(0,334).Select(i=>(byte)i).ToArray();
        foreach(ushort invalid in new ushort[]{0,256,501,ushort.MaxValue})
            Check.Throws<ProtocolException>(()=>LocalChannelInformationPackets.Create(invalid,1800000000,material));
        Check.Throws<ProtocolException>(()=>LocalChannelInformationPackets.Create(19,0,material));
        Check.Throws<ProtocolException>(()=>LocalChannelInformationPackets.Create(19,(long)int.MaxValue+1,material));
        Check.Throws<ProtocolException>(()=>LocalChannelInformationPackets.Create(19,1800000000,material.AsSpan(1)));
        var character=new LocalCharacterView(7,"CLOCK",0,100,0,0,new byte[92],true)
            {NameTag=new(490700001,1922997600)};
        foreach(byte channel in new byte[]{19,251,252,63})
        {
            byte[] body=LocalChannelInformationPackets.Create(channel,1800000000,material);
            var numbers=ReadClock(body,out var readMaterial);
            Check.Equal((ulong)channel,numbers[8]);Check.Equal(1800000000UL,numbers[11]);Check.Bytes(material,readMaterial);
            foreach(var build in new Func<LocalCharacterView,byte[]>[]{LocalEntryPackets.Mode0,c=>LocalEntryPackets.Mode1(c,true),LocalEntryPackets.Mode3})
            {
                byte[] legacy=build(character),bound=build(character with {ServerGroup=0,Channel=channel});
                Check.Equal((byte)0,bound[3]);Check.Equal(channel,bound[4]);
                // Only identity changes; preserve every byte of the base actor projection.
                bound[4]=0;Check.Bytes(legacy,bound);
            }
            foreach(bool native in new[]{false,true})
            foreach(var build in new Func<LocalCharacterView,bool,byte[]>[]{LocalEntryPackets.ActorDisplayRemove,LocalEntryPackets.ActorDisplayAdd})
            {
                byte[] party=build(character with {Channel=channel},native),legacy=build(character,native);
                Check.Equal((byte)0,party[6]);Check.Equal(channel,party[7]);party[7]=0;Check.Bytes(legacy,party);
            }
            foreach(var build in new Func<ushort,byte,byte,byte[]>[]{LocalPartyPackets.Self,LocalPartyPackets.Remove})
            {
                byte[] party=build(7,0,channel),legacy=build(7,0,0);
                Check.Equal((byte)0,party[6]);Check.Equal(channel,party[7]);party[7]=0;Check.Bytes(legacy,party);
            }
        }
        return Task.CompletedTask;
    }

    private static async Task NativeClockConnections()
    {
        await using var f=await Fixture.Create(duelChannels:true,oculusChannels:true,nativeChannelInformation:true,towns:new SyntheticDuelRoutes());
        var materials=new HashSet<string>();
        using(var seed=await OpenNative(19))
        {
            await List(seed);await Create(seed,"CLOCK",2);
            await Send(seed,3,[1],3);await ReadExpected(seed,1,3,3);
        }
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        Sql(f.Database,"UPDATE local_entry_characters SET level=100");
        foreach(int channel in new[]{19,251,252,63,19})
        {
            using var client=await OpenNative(channel);
            // Roster requests and repetitions must never reinitialize time or identity.
            await List(client);await List(client);
            if(channel!=63)
            {
                await Send(client,4,[0,0],2);await ReadExpected(client,1,4,2);await ReadExpected(client,0,1378,2);
                await Send(client,120,[],3);
                bool appearance=false,attributes=false,loaded=false;
                for(int count=0;count<30 && !loaded;count++)
                {
                    var packet=await Read(client);
                    Check.True(!(packet.Class==0&&packet.Opcode==1),"Clock repeated during scene initialization");
                    if(channel==19)Check.True(packet.Class!=0||packet.Opcode!=9,"Solo login must not create or dissolve a party");
                    else if(packet.Class==0&&packet.Opcode==9)
                    {Check.Equal(12,packet.Body.Length);Check.Equal((byte)channel,packet.Body[7]);Check.Equal((byte)3,packet.Body[9]);}
                    loaded=packet.Class==0&&packet.Opcode==24;
                    if(packet.Class!=0||packet.Opcode!=2||packet.Body[0] is not (0 or 1 or 3))continue;
                    Check.Equal((byte)0,packet.Body[3]);Check.Equal((byte)channel,packet.Body[4]);
                    appearance|=packet.Body[0]==0;attributes|=packet.Body[0]==1;
                }
                Check.True(appearance&&attributes&&loaded,"Native actors must share N1 identity without party notices");
                await Send(client,120,[],4);
                bool ready=false;
                for(int count=0;count<30&&!ready;count++)
                {
                    var packet=await Read(client);
                    Check.True(!(packet.Class==0&&packet.Opcode==1),"Clock repeated during scene ready");
                    Check.True(packet.Class!=0||packet.Opcode!=9,"Solo ready must not change party membership");
                    if(packet.Class==0&&packet.Opcode==2&&packet.Body[0]==1)
                    {Check.Equal((byte)0,packet.Body[3]);Check.Equal((byte)channel,packet.Body[4]);ready=true;}
                }
                Check.True(ready);
            }
        }
        Check.Equal(6,materials.Count);

        async Task<Socket> OpenNative(int channel)
        {
            long before=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var socket=await Client(f.Server.GameChannelPort(channel));
            var notification=await ReadExpected(socket,0,1,0);
            var fields=ReadClock(notification.Body,out var material);
            Check.Equal((ulong)channel,fields[8]);Check.Equal(0UL,fields[7]);
            Check.True((long)fields[11]>=before&&(long)fields[11]<=DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            Check.True(materials.Add(Convert.ToHexString(SHA256.HashData(material))));
            await Send(socket,1,[7,8,9],0);
            var login=await ReadExpected(socket,1,1,0);
            Check.Equal(channel switch {19=>(byte)1,251=>(byte)13,252=>(byte)8,_=>(byte)63},login.Body[3]);
            return socket;
        }
    }

    // Independent protobuf consumer: no production parser or production expected frame.
    internal static Dictionary<uint,ulong> ReadClock(byte[] body,out byte[] material)
    {
        Check.Equal(body.Length-4,BinaryPrimitives.ReadInt32LittleEndian(body));
        int offset=4;var numbers=new Dictionary<uint,ulong>();material=[];
        while(offset<body.Length)
        {
            uint tag=checked((uint)ReadVarint()),field=tag>>3;
            if((tag&7)==0)numbers.Add(field,ReadVarint());
            else
            {
                Check.Equal(2u,tag&7);int length=checked((int)ReadVarint());
                Check.True(length<=body.Length-offset);
                if(field==3)material=body.AsSpan(offset,length).ToArray();
                offset+=length;
            }
        }
        Check.Equal(334,material.Length);Check.Equal(1UL,numbers[2]);
        Check.Equal(0UL,numbers[30002]);Check.Equal(1931UL,numbers[30004]);Check.Equal(2120UL,numbers[30005]);
        return numbers;
        ulong ReadVarint()
        {
            ulong value=0;
            for(int shift=0;shift<64;shift+=7)
            {Check.True(offset<body.Length);byte b=body[offset++];value|=(ulong)(b&127)<<shift;if(b<128)return value;}
            throw new InvalidDataException("Overlong test protobuf");
        }
    }
}
