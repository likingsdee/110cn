using Serve100.Protocol;

namespace Serve100.Tests;

internal static class WatcherProtocolTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Watcher and Terminal Guide C16 admit the shared native mode and reject foreign modes and options",EntryOptions);
        yield return("Watcher native2086 signed gauge2087 actor rows and2088 fourteen-byte intruders",Vectors);
    }

    private static Task EntryOptions()
    {
        // Actual ordinary Watcher request observed on 2026-11-12, before admission.
        var request=RequestParser.Enter(Convert.FromHexString("CFEAF5050000000100FFFF00000000000000000000"));
        Check.Equal(100002511u,request.Dungeon);Check.Equal((byte)1,request.Field7);
        Check.True(LocalDungeonPackets.SupportedOptions(request),"Ordinary Watcher native mode must reach admission");
        Check.True(LocalDungeonPackets.SupportedOptions(request with {Field7=0}));
        var terminal=RequestParser.Enter(Convert.FromHexString("D0EAF5050000000100FFFF00000000000000000000"));
        Check.True(LocalDungeonPackets.SupportedOptions(terminal),"Terminal Guide native mode must reach admission");
        Check.True(LocalDungeonPackets.SupportedOptions(terminal with {Field7=0}));
        foreach(var target in new[]{request,terminal})
        foreach(var invalid in new[]{target with {Dungeon=3},
            target with {Dungeon=100002576},target with {Difficulty=1},target with {Field5=1},
            target with {Field7=2},target with {Field8=1},target with {Field9=1},
            target with {Field11=1},target with {Field15=1},target with {Flag=1},target with {NativeExtension=1}})
            Check.True(!LocalDungeonPackets.SupportedOptions(invalid));
        return Task.CompletedTask;
    }

    private static Task Vectors()
    {
        // Independent vectors from C1B callbacks002138A0/00213960/00213AA0.
        Check.Bytes(Convert.FromHexString("A0860100"),LocalWatcherPackets.Gauge(100000));
        Check.Bytes(Convert.FromHexString("FFFFFFFF"),LocalWatcherPackets.Gauge(-1));
        Check.Bytes(Convert.FromHexString("01001100A0860100"),LocalWatcherPackets.SyncGauge([new(17,100000)]));
        Check.Bytes(Convert.FromHexString("0000"),LocalWatcherPackets.SyncGauge([]));
        Check.Bytes(Convert.FromHexString("010D697F069201000000000000CDAB"),
            LocalWatcherPackets.Invaders([new(109013261,402,0,0xabcd)]));
        Check.Bytes(Convert.FromHexString("00"),LocalWatcherPackets.Invaders([]));
        Check.Throws<ProtocolException>(()=>LocalWatcherPackets.SyncGauge(new LocalWatcherGaugeWire[short.MaxValue+1]));
        Check.Throws<ProtocolException>(()=>LocalWatcherPackets.Invaders(new LocalWatcherInvaderWire[byte.MaxValue+1]));
        return Task.CompletedTask;
    }
}
