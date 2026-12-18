using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class RaidProtocolTests
{
    private delegate object CreateReader(ReadOnlySpan<byte> body);
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Raid create 656 decodes the recovered native fields without assuming UTF8",CreatePublicContract);
        yield return("Raid search native C825 padding and N743 empty boundaries",RecruitSearchWire);
        foreach(var test in WireCases())yield return test;
        foreach(var test in SymbolRequestCases())yield return test;
        foreach(var test in LocalRaidPhase2ProtocolTests.Cases())yield return test;
    }
    private static Task RecruitSearchWire()
    {
        byte[] raw=Convert.FromHexString("0021000000050000010783504A02000000B9A5");
        var query=LocalRaidPackets.ReadSearch(raw);
        Check.Equal(33U,query.Offset);Check.Equal((byte)5,query.SortRaw);Check.Equal((byte)7,query.Roles);
        Check.Bytes([0xB9,0xA5],query.Title);Check.Bytes(new byte[12],LocalRaidPackets.SearchResults(0,[]));
        for(int i=0;i<raw.Length;i++)
        {int length=i;Check.Throws<ProtocolException>(()=>LocalRaidPackets.ReadSearch(raw.AsSpan(0,length)));}
        Check.Throws<ProtocolException>(()=>LocalRaidPackets.ReadSearch([..raw,0]));
        Check.Throws<ProtocolException>(()=>LocalRaidPackets.ReadSearch([1,0]));
        Check.Throws<ProtocolException>(()=>LocalRaidPackets.ReadSearch([2]));
        return Task.CompletedTask;
    }
    private static Task CreatePublicContract()
    {
        // This independent vector is synthetic. Its order comes from the pinned
        // C1 sender, rather than the production writer or captured player data.
        byte[] vector=Convert.FromHexString("03010000004100000007");
        var type=typeof(LocalPartyCreatePackets).Assembly.GetType("Serve100.Protocol.LocalRaidPackets");
        Check.True(type is not null,"Native raid create656 decoder is absent");
        var method=type!.GetMethod("ReadCreate",[typeof(ReadOnlySpan<byte>)]);
        Check.True(method is not null,"Native raid create656 entry point is absent");
        var read=method!.CreateDelegate<CreateReader>();
        var request=read(vector);var shape=request.GetType();
        Check.Equal((byte)3,(byte)shape.GetProperty("RaidType")!.GetValue(request)!);
        Check.Bytes(new byte[]{0x41},(byte[])shape.GetProperty("TitleBytes")!.GetValue(request)!);
        Check.Equal((byte)0,(byte)shape.GetProperty("SingleRaw")!.GetValue(request)!);
        Check.Equal((byte)0,(byte)shape.GetProperty("HardRaw")!.GetValue(request)!);
        Check.Equal((byte)0,(byte)shape.GetProperty("SingleSubtypeRaw")!.GetValue(request)!);
        Check.Equal((byte)7,(byte)shape.GetProperty("RecruitRolesRaw")!.GetValue(request)!);
        return Task.CompletedTask;
    }
}
