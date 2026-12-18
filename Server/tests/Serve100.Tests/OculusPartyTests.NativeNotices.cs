using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class OculusPartyTests
{
    private static async Task NativePartyProfileTcp()
    {
        foreach(ushort mode in new ushort[]{2,6})
        {
            await using var f=await Fixture.Create(network:true,nativePartyNotices:true,nativeChannelInformation:true,mySql:true);
            var socket=await f.Open();await f.EnterTcp(socket);
            string before=await f.ReadMySqlImageAsync();
            byte[] expected=Convert.FromHexString("01000F2701000000000000000000000000000001000000000500000006020000000000000000000000000000010001000000000000000000000000000000000000000600000000000000");
            expected[7]=63;expected[29]=(byte)mode;
            Guid? id=null;
            foreach(ushort sequence in new ushort[]{10,11})
            {
                await LocalEntryTests.Send(socket,12,mode==2?GuideCreate:SoloCreate,sequence);
                Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,12,sequence)).Body);
                var notice=await LocalEntryTests.ReadExpected(socket,0,9,sequence);
                Check.Bytes(expected,notice.Body);Check.Equal(74,notice.Body.Length);
                id??=f.Party.PartyId;Check.Equal(id.Value,f.Party.PartyId);Check.Equal(1,f.Party.Members.Length);
                if(sequence==10)
                    await File.WriteAllTextAsync(Path.Combine(Program.Work,$"native-party-notice-mode{mode}.json"),
                        JsonSerializer.Serialize(new{Synthetic=true,Mode=mode,BodyHex=Convert.ToHexString(notice.Body)}));
            }
            await Transfer(socket,Wait,12,2);
            await LocalEntryTests.Send(socket,1736,[],13);
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,1736,13)).Body);
            var armed=await LocalEntryTests.ReadExpected(socket,0,1771,13);
            Check.Equal((byte)1,armed.Body[0]);Check.Equal(LocalOculusPhase.Starting,f.Party.Phase);
            Check.Equal(before,await f.ReadMySqlImageAsync());
            await LocalEntryTests.Send(socket,1735,[],14);
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,1735,14)).Body);
            Check.Equal((byte)5,(await LocalEntryTests.ReadExpected(socket,0,1771,14)).Body[0]);
            await LocalEntryTests.Send(socket,7,[],15);
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,7,15)).Body);
            await LocalEntryTests.ReadExpected(socket,0,2,15);await f.EnterTcp(socket,20);
            await LocalEntryTests.Send(socket,1736,[],23);
            Check.Bytes([0,0,0],(await LocalEntryTests.ReadExpected(socket,1,1736,23)).Body);
            await ReadFailureNotice(socket,23,"请先创建洞察之眼队伍。");
            await Barrier(socket,24);Check.Equal(before,await f.ReadMySqlImageAsync());
            Check.Equal(0,f.Sink.Count("ConnectionFailure"));
        }
    }
}
