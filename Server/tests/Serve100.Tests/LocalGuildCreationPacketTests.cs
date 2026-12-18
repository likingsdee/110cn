using System.Text;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalGuildCreationPacketTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Native100 guild creation authentication requests preserve introduction server and exact tails",Requests);
        yield return("Native100 guild creation invitation result and cancellation match independent complete vectors",Notifications);
    }
    private static Task Requests()
    {
        var introduction=LocalGuildCreationPackets.Read(731,Convert.FromHexString("0400000048690D0A"));
        Check.Equal((ushort)731,introduction.Opcode);Check.Equal("Hi\r\n",introduction.Introduction);
        var invited=LocalGuildCreationPackets.Read(733,Convert.FromHexString("0103000000426F62"));
        Check.Equal((byte)1,invited.Server);Check.Equal("Bob",invited.Name);
        Check.True(LocalGuildCreationPackets.Read(734,[1]).Accepted);
        Check.True(!LocalGuildCreationPackets.Read(734,[0]).Accepted);
        Check.Equal((ushort)735,LocalGuildCreationPackets.Read(735,[]).Opcode);
        foreach(var body in new byte[][]{[],[1,0,0],[2,0,0,0,65],[1,0,0,0,65,0]})
            Check.Throws<ProtocolException>(()=>LocalGuildCreationPackets.Read(731,body));
        foreach(var body in new byte[][]{[],[1],[0,0,0,0,0],[250,0,0,0,0],[1,1,0,0,0],[1,0,0,0,0,0]})
            Check.Throws<ProtocolException>(()=>LocalGuildCreationPackets.Read(733,body));
        foreach(var body in new byte[][]{[],[2],[1,0]})Check.Throws<ProtocolException>(()=>LocalGuildCreationPackets.Read(734,body));
        Check.Throws<ProtocolException>(()=>LocalGuildCreationPackets.Read(735,[0]));
        Check.Throws<ProtocolException>(()=>LocalGuildCreationPackets.Read(732,[]));
        Check.Throws<ProtocolException>(()=>LocalGuildCreationPackets.Read(731,[1,0,0,0,0x81]));
        Check.Throws<ProtocolException>(()=>LocalGuildCreationPackets.Read(731,[1,0,0,0,0]));
        var maximum=new PacketWriter().Block(Encoding.ASCII.GetBytes(new string('x',255))).Bytes();
        Check.Equal(255,LocalGuildCreationPackets.Read(731,maximum).Introduction.Length);
        Check.Throws<ProtocolException>(()=>LocalGuildCreationPackets.Read(731,new PacketWriter().Block(new byte[256]).Bytes()));
        return Task.CompletedTask;
    }
    private static Task Notifications()
    {
        // N672 consumer342FCF0: DSTR/U8/DSTR/DSTR; each string reader capacity256.
        Check.Bytes(Convert.FromHexString("050000004775696C640103000000426F620400000048690D0A"),
            LocalGuildCreationPackets.Invitation("Guild",1,"Bob","Hi\r\n"));
        Check.Bytes(Convert.FromHexString("02000000B9AB0102000000C0EE0400000041420D0A"),
            LocalGuildCreationPackets.Invitation("公",1,"李","AB\r\n"));
        Check.Bytes([1],LocalGuildCreationPackets.Result(true));Check.Bytes([0],LocalGuildCreationPackets.Result(false));
        Check.Bytes([],LocalGuildCreationPackets.Ended());
        Check.Throws<ProtocolException>(()=>LocalGuildCreationPackets.Invitation("Guild",0,"Bob","Hi"));
        Check.Throws<ProtocolException>(()=>LocalGuildCreationPackets.Invitation("Guild",250,"Bob","Hi"));
        Check.Throws<ProtocolException>(()=>LocalGuildCreationPackets.Invitation("Guild",1,"Bob\0","Hi"));
        Check.Throws<ProtocolException>(()=>LocalGuildCreationPackets.Invitation("Guild",1,"Bob",new string('x',256)));
        Check.Throws<ProtocolException>(()=>LocalGuildCreationPackets.Invitation("Guild",1,"Bob","\uD800"));
        Check.Equal(268,LocalGuildCreationPackets.Invitation("G",1,"B",new string('x',253)).Length);
        return Task.CompletedTask;
    }
}
