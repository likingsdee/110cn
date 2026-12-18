using Serve100.Game;

namespace Serve100.Tests;

internal static partial class OculusPartyTests
{
    private static async Task LeaveTcp()
    {
        await using var f=await Fixture.Create(network:true,nativePartyNotices:true,nativeChannelInformation:true,mySql:true);
        var socket=await f.Open();await f.EnterTcp(socket);
        var client=new OculusRetreatTests.Client(socket);string facts=await f.ReadMySqlImageAsync();
        var created=await client.Request(12,GuideCreate);Check.Equal(2,created.Count);var old=f.Party;
        await client.Request(36,Wait);
        var left=await client.Request(13,new byte[4]);
        Check.True(left.Select(p=>(p.Class,p.Opcode)).SequenceEqual(new (byte,ushort)[]{(1,13),(0,9),(0,23),(0,24)}));
        Check.Bytes([1],left[0].Body);Check.Bytes(Convert.FromHexString("01000F270100003F00030000"),left[1].Body);
        Check.Equal((byte)81,left[3].Body[0]);Check.Equal((byte)1,left[3].Body[1]);
        Check.Equal(LocalOculusPhase.None,f.Party.Phase);Check.True(f.Party.Members.IsEmpty&&f.Party.Scenes is null);
        Check.Equal(old.PartyIndex,f.Party.PartyIndex);Check.Equal(facts,await f.ReadMySqlImageAsync());
        var replay=await client.Request(13,new byte[4]);Check.Equal(2,replay.Count);Check.Bytes(left[1].Body,replay[1].Body);
        var move=await client.Request(35,LocalEntryTests.Position(990,328));Check.Equal(0,move.Count);
        var next=await client.Request(12,GuideCreate);Check.Equal(2,next.Count);
        Check.Equal((ushort)(old.PartyIndex+1),f.Party.PartyIndex);Check.True(f.Party.PartyId!=old.PartyId);
        await client.Request(36,Wait);await client.Request(1736,[]);var armed=f.Party;
        var denied=await client.Request(13,new byte[4]);Check.Equal(2,denied.Count);Check.Bytes([0,0,0],denied[0].Body);
        Check.Equal((ushort)488,denied[1].Opcode);Check.Equal(armed,f.Party);Check.Equal(facts,await f.ReadMySqlImageAsync());
        await client.Request(1735,[]);var afterCancel=await client.Request(13,new byte[4]);Check.Equal(4,afterCancel.Count);
        Check.Equal(LocalOculusPhase.None,f.Party.Phase);Check.Equal(facts,await f.ReadMySqlImageAsync());
    }
}
