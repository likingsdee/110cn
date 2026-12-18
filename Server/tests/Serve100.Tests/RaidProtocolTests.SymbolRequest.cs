using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class RaidProtocolTests
{
    private static CreateReader SymbolReader()
    {
        var method=typeof(LocalRaidPackets).GetMethod("ReadSymbol",[typeof(ReadOnlySpan<byte>)]);
        Check.True(method is not null,"Matching C654 strict decoder is absent");
        return method!.CreateDelegate<CreateReader>();
    }
    private static IEnumerable<(string,Func<Task>)> SymbolRequestCases()
    {
        yield return("Raid symbol 654 keeps exact unsigned fields and three proven modes",()=>
        {
            // Independent synthetic vectors from the frozen C1 sender widths.
            // Parsing is not permission to set a key, actor HP or raid state.
            var read=SymbolReader();var opcode=typeof(LocalRaidPackets).GetField("SymbolRequestOpcode");
            Check.True(opcode is not null);Check.Equal((ushort)654,(ushort)opcode!.GetRawConstantValue()!);
            foreach(var (hex,key,value,mode) in new (string,uint,uint,byte)[]
            {
                ("CB0000000100000000",203,1,0),("C70000000000008001",199,0x80000000,1),
                ("FFFFFFFFFFFFFFFF02",uint.MaxValue,uint.MaxValue,2),("000000000000000000",0,0,0),
                ("E40000001027000000",228,10000,0)
            })
            {
                var request=read(Convert.FromHexString(hex));var shape=request.GetType();
                Check.Equal(key,(uint)shape.GetProperty("KeyRaw")!.GetValue(request)!);
                Check.Equal(value,(uint)shape.GetProperty("ValueRaw")!.GetValue(request)!);
                Check.Equal(mode,(byte)shape.GetProperty("ModeRaw")!.GetValue(request)!);
            }
            return Task.CompletedTask;
        });
        yield return("Raid symbol 654 rejects every truncated width and trailing bytes",()=>
        {
            var read=SymbolReader();byte[] body=Convert.FromHexString("CB0000000100000000");
            for(int n=0;n<9;n++){int length=n;Check.Throws<ProtocolException>(()=>read(body.AsSpan(0,length)));}
            Check.Throws<ProtocolException>(()=>read([..body,0]));
            Check.Throws<ProtocolException>(()=>read(new byte[1024]));
            return Task.CompletedTask;
        });
        yield return("Raid symbol 654 rejects modes outside the matching sender enum",()=>
        {
            var read=SymbolReader();
            foreach(byte mode in new byte[]{3,4,127,128,255})
                Check.Throws<ProtocolException>(()=>read(new byte[]{0xCB,0,0,0,1,0,0,0,mode}));
            return Task.CompletedTask;
        });
    }
}
