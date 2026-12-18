using Serve100.Protocol;

namespace Serve100.Tests;

internal static class RaidSharedSceneProtocolTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Shared N29 preserves native map grammar and resolves each recipient physical slot",Recipients);
        yield return("Shared cached N29 preserves its shorter branch and rejects foreign slots",Cached);
    }
    private static LocalDungeonWireRun Run()=>new(3,0,3,0,0,1,58548,0x11223344,[]);
    private static Task Recipients()
    {
        // Independent complete native stream: X/Y/mode/seed, two fixed flags,
        // map count/create/map/spawn count, three empty lists, recipient slot.
        string[] expected=["0001004433221102000100000001B4E400000000000000",
            "0001004433221102000100000001B4E400000000000001",
            "0001004433221102000100000001B4E400000000000002",
            "0001004433221102000100000001B4E400000000000003"];
        for(byte slot=0;slot<4;slot++)Check.Bytes(Convert.FromHexString(expected[slot]),LocalDungeonPackets.StartShared(Run(),slot));
        Check.Bytes(Convert.FromHexString("0001004433221102000100000001B4E4000000000000FF"),LocalDungeonPackets.Start(Run()));
        return Task.CompletedTask;
    }
    private static Task Cached()
    {
        var run=Run() with {CreateRoom=false};
        Check.Bytes(Convert.FromHexString("00010044332211020001000000000002"),LocalDungeonPackets.StartShared(run,2));
        Check.Bytes(Convert.FromHexString("000100443322110200010000000000FF"),LocalDungeonPackets.Start(run));
        foreach(byte slot in new byte[]{4,7,254,255})Check.Throws<ProtocolException>(()=>LocalDungeonPackets.StartShared(run,slot));
        return Task.CompletedTask;
    }
}
