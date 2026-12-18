using System.Net;
using System.Net.Sockets;
using System.Text;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class RaidCloudTransportTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Raid cloud native identify publishes public IPv4 and both unique UDP listeners reflect the real source",PublicIdentify);
    }

    private static async Task PublicIdentify()
    {
        const string published="203.0.113.7";
        var server=new LocalPartyUdpIdentifyServer(new ServerOptions
        {
            CloudDirectEnabled=true,AdvertisedAddress=published,ChannelPort=0,GamePort=0,
            NativeP2pAddress="127.0.0.1",NativeP2pAdvertisedAddress=published,
            NativeP2pPrimaryPort=0,NativeP2pSecondaryPort=0
        });
        int[] ports=[];
        try
        {
            server.Start();var endpoint=server.Endpoint!;
            Check.Equal(published,endpoint.Address);Check.True(endpoint.PrimaryPort!=endpoint.SecondaryPort);
            ports=[endpoint.PrimaryPort,endpoint.SecondaryPort];
            byte[] information=LocalChannelInformationPackets.Create(67,1800000000,new byte[334],null,
                [endpoint.Address],endpoint.PrimaryPort,endpoint.SecondaryPort);
            // Independently encode protobuf field12(string),13(primary),14(secondary).
            byte[] address=Encoding.ASCII.GetBytes(published);
            byte[] expected=[0x62,(byte)address.Length,..address,0x68,..Varint((uint)ports[0]),0x70,..Varint((uint)ports[1])];
            Check.True(information.AsSpan().IndexOf(expected)>=0);
            Check.True(information.AsSpan().IndexOf(Encoding.ASCII.GetBytes("127.0.0.1"))<0);
            byte[] login=LocalEntryPackets.Login(10067,67,0x10203040,published);
            Check.Bytes([1,1,1,67,1,0x40,0x30,0x20,0x10,11,0,0,0,50,48,51,46,48,46,49,49,51,46,55,0x53,0x27,0,0],login[..28]);
            byte[] guideLogin=LocalEntryPackets.Login(10068,68,0x10203040,published);
            Check.Bytes([1,1,1,68,1,0x40,0x30,0x20,0x10,11,0,0,0,50,48,51,46,48,46,49,49,51,46,55,0x54,0x27,0,0],guideLogin[..28]);
            byte[] ozmaGuideLogin=LocalEntryPackets.Login(10078,78,0x10203040,published);
            Check.Bytes([1,1,1,78,1,0x40,0x30,0x20,0x10,11,0,0,0,50,48,51,46,48,46,49,49,51,46,55,0x5e,0x27,0,0],ozmaGuideLogin[..28]);
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(5));
            using var client=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp);
            client.Bind(new IPEndPoint(IPAddress.Loopback,0));
            ushort sourcePort=checked((ushort)((IPEndPoint)client.LocalEndPoint!).Port);
            foreach(int port in ports)
            {
                using var duplicate=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp){ExclusiveAddressUse=true};
                Check.Throws<SocketException>(()=>duplicate.Bind(new IPEndPoint(IPAddress.Loopback,port)));
                await client.SendToAsync(new byte[]{1},SocketFlags.None,new IPEndPoint(IPAddress.Loopback,port),deadline.Token);
                byte[] reply=new byte[8];var received=await client.ReceiveFromAsync(reply,SocketFlags.None,new IPEndPoint(IPAddress.Any,0),deadline.Token);
                Check.Equal(7,received.ReceivedBytes);Check.Equal(port,((IPEndPoint)received.RemoteEndPoint).Port);
                Check.Bytes([2,1,0,0,127,(byte)sourcePort,(byte)(sourcePort>>8)],reply[..7]);
            }
        }
        finally {await server.DisposeAsync();}
        foreach(int port in ports)
        {
            using var released=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp){ExclusiveAddressUse=true};
            released.Bind(new IPEndPoint(IPAddress.Loopback,port));
        }
    }

    private static byte[] Varint(uint value)
    {
        var bytes=new List<byte>();while(value>=128){bytes.Add((byte)((value&127)|128));value>>=7;}
        bytes.Add((byte)value);return bytes.ToArray();
    }
}
