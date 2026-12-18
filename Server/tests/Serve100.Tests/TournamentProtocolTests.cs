using Serve100.Protocol;

namespace Serve100.Tests;

internal static class TournamentProtocolTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {yield return("Tournament independent372373374 vectors and449450 card widths",Wire);}
    private static Task Wire()
    {
        IReadOnlyList<LocalTournamentWireDisplay>[] display=Enumerable.Range(0,4).Select(round=>
            (IReadOnlyList<LocalTournamentWireDisplay>)Enumerable.Range(0,16>>round)
                .Select(i=>new LocalTournamentWireDisplay(i==0?0U:checked((uint)(1000+i)),checked((ushort)i))).ToArray()).ToArray();
        LocalTournamentWireOpponent[] opponents=[new(402,1001,75,0),new(403,1002,75,0),new(404,1003,75,0),new(405,1004,75,0)];
        string displayHex=string.Concat(new[]{16,8,4,2}.Select(count=>"00"+count.ToString("X2")+
            string.Concat(Enumerable.Range(0,count).Select(i=>"00"+Convert.ToHexString(BitConverter.GetBytes(i==0?0U:(uint)(1000+i)))
                +Convert.ToHexString(BitConverter.GetBytes((ushort)i))))));
        byte[] expected=Convert.FromHexString("7B0000000201"+displayHex
            +"009201E90300004B00"+"009301EA0300004B00"+"009401EB0300004B00"+"009501EC0300004B00");
        Check.Bytes(expected,LocalTournamentPackets.Info(123,2,display,opponents));
        Check.Equal(260,expected.Length);
        Check.Bytes(Convert.FromHexString("000078563412000121740100000000"),LocalTournamentPackets.Map(95265,0x12345678));
        Check.Bytes(Convert.FromHexString("00000000000002010D0000010000000000010D000001000000000000"),LocalTournamentPackets.ClearReward(3329));
        Check.Bytes(new byte[]{1,0,0,0,0,0,0,0,0},LocalTournamentPackets.CardsAccepted());
        Check.Bytes(new byte[]{0,4,0,0,0,0,0,0,0,0,0},LocalTournamentPackets.CardsRejected(4));
        Check.Bytes(new byte[]{1,2,0,255,0},LocalTournamentPackets.ClaimAccepted(0));
        Check.Bytes(new byte[]{1,2,255,0,0},LocalTournamentPackets.ClaimAccepted(1));
        LocalTournamentPackets.ReadCards([]);Check.Throws<ProtocolException>(()=>LocalTournamentPackets.ReadCards([0]));
        Check.Equal(((byte)0,(byte)1),LocalTournamentPackets.ReadClaim([0,1]));
        foreach(int length in new[]{0,1,3,15})Check.Throws<ProtocolException>(()=>LocalTournamentPackets.ReadClaim(new byte[length]));
        Check.Throws<ProtocolException>(()=>LocalTournamentPackets.Info(123,0,display,opponents));
        Check.Throws<ProtocolException>(()=>LocalTournamentPackets.Info(123,2,display,opponents[..3]));
        Check.Throws<ProtocolException>(()=>LocalTournamentPackets.ClaimAccepted(2));
        Check.Throws<ProtocolException>(()=>LocalTournamentPackets.Map(1,0));
        return Task.CompletedTask;
    }
}
