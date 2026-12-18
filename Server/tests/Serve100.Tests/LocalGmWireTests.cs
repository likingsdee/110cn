using System.Text;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalGmWireTests
{
    internal static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("GM local bridge independent bytes and bounded ASCII grammar",()=>
        {
            byte[] bytes=Convert.FromHexString("0D0000002F2F6974656D20313030312032");
            Check.Equal("//item 1001 2",LocalGmPackets.Read(bytes));
            Check.Bytes(bytes,LocalGmPackets.Text("//item 1001 2"));
            foreach(byte[] malformed in new[]{Array.Empty<byte>(),new byte[4],Convert.FromHexString("020000002F"),Convert.FromHexString("020000002F00"),Convert.FromHexString("020000002FFE")})
                Check.Throws<ProtocolException>(()=>LocalGmPackets.Read(malformed));
            Check.Throws<ProtocolException>(()=>LocalGmPackets.Text(new string('x',257)));
            Check.Throws<ProtocolException>(()=>LocalGmPackets.Text("//item 中文"));
            Check.Equal(new string('x',256),LocalGmPackets.Read(LocalGmPackets.Text(new string('x',256))));
            return Task.CompletedTask;
        });
        yield return("GM permission configuration starts disabled and grants only exact local account",()=>
        {
            var options=new LocalEntryOptions();options.Validate(false,new ServerOptions());
            Check.True(!new LocalGmPolicy(options.GmAccounts).CanUse(LocalAccountSnapshot.LocalAccount));
            options.GmAccounts=["local"];options.Validate(false,new ServerOptions());
            Check.True(new LocalGmPolicy(options.GmAccounts).CanUse("local"));
            Check.True(!new LocalGmPolicy(options.GmAccounts).CanUse("LOCAL"));
            options.GmAccounts=["someone-else"];Check.Throws<InvalidOperationException>(()=>options.Validate(false,new ServerOptions()));
            return Task.CompletedTask;
        });
    }
}
