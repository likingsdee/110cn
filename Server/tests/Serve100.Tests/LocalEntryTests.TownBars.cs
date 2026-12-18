using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalEntryTests
{
    private static Task TownBarProjection()
    {
        // Independently traced native37509A5 -> info+43C -> town HUD36811FB.
        // This byte is fifteen bytes from the complete Mode0 body's end, after
        // the variable name/wear/pet prefix. It is not the 92-byte actor HP/MP.
        var stats=LocalEntryPackets.Stats(new(100,80,10,11,12,13,0,0,0,0,1000,0,0,100,0,0,0,0,0));
        var actor=new LocalCharacterView(513,"队伍测试",0,100,1,1,stats,true);
        // Native raw[10] -> info+4DC is the reservation flag consumed by
        // 039F845D before opening the class ticket window. The 71-byte block
        // begins at body5. Level is carried separately after name/job/grow.
        foreach(byte level in new byte[]{1,50,51,100})
            Check.Equal((byte)0,LocalEntryPackets.Mode0(actor with {Level=level})[15]);
        byte[] zeroStats=stats.ToArray();zeroStats[84]=0;
        byte[] before=LocalEntryPackets.Mode0(actor with {Stats=zeroStats});
        foreach(byte percent in new byte[]{0,1,37,99,100})
        {
            byte[] changed=stats.ToArray();changed[84]=percent;
            var view=actor with {Stats=changed};byte[] body=LocalEntryPackets.Mode0(view);
            Check.Equal(before.Length,body.Length);Check.Equal(percent,body[^15]);
            byte[] independent=before.ToArray();independent[^15]=percent;Check.Bytes(independent,body);
            Check.Bytes(changed,view.Stats);Check.Equal((byte)0,body[0]);
            var decoded=WalkActor(body,0);Check.Equal(actor.Id,decoded.Id);
            byte[] mode1=LocalEntryPackets.Mode1(view),mode3=LocalEntryPackets.Mode3(view);
            Check.Bytes(changed,mode1.AsSpan(35,92).ToArray());Check.Bytes(changed,mode3.AsSpan(27,92).ToArray());
        }
        foreach(byte invalid in new byte[]{101,255})
        {
            byte[] changed=stats.ToArray();changed[84]=invalid;
            Check.Throws<ProtocolException>(()=>LocalEntryPackets.Mode0(actor with {Stats=changed}));
        }
        Check.Bytes(stats,actor.Stats);
        return Task.CompletedTask;
    }
}
