using System.Buffers.Binary;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class LocalEntryTests
{
    private static async Task DuelPracticeLobby()
    {
        // Real reported button body; its title is opaque, not an admission key.
        byte[] request=Convert.FromHexString("000C000000BEF6B6B7B3A1C1B7CFB0D6D00000000100");
        foreach(ushort channel in new ushort[]{252,251})
        {
            LeaseReadGateStore? observed=null;
            await using var f=await Fixture.Create(duelChannels:true,towns:new SyntheticDuelRoutes(),
                storeFactory:s=>observed=new(s),arcadeCatalog:new SyntheticArcadeCatalog());
            ushort id=await SeedArcadeCharacter(f,"PRACTICE");
            using var client=await Client(f.Server.GameChannelPort(channel));
            await ReadExpected(client,1,1,0);
            await Send(client,4,[0,0],1);await ReadExpected(client,1,4,1);await ReadExpected(client,0,1378,1);
            // A selected but not ready lobby must still reject.
            await Send(client,50,request,2);Check.Bytes([0,0,0],(await ReadExpected(client,1,50,2)).Body);
            await Send(client,120,[],3);await ReadDuelInitialization(client,3,id,0);
            var owner=f.GameSessions.Last();var account=owner.Snapshot.Get<LocalAccountSnapshot>()!;
            var lobby=owner.Snapshot.Get<LocalChannelState>();
            string rows=DatabaseRows(f.Database);int writes=observed!.PreparedWrites;
            // Opening practice must not also admit AI battles from the main lobby.
            await Send(client,50,ArcadeCreateVector(0),4);Check.Bytes([0,0,0],(await ReadExpected(client,1,50,4)).Body);
            ushort sequence=10;
            for(ushort room=1;room<=2;room++)
            {
                await Send(client,50,request,sequence);
                Check.Bytes([1],(await ReadExpected(client,1,50,sequence)).Body);
                byte[] expected=ArcadeRoomVector(room,id);expected[13]=6;
                Check.Bytes(expected,(await ReadExpected(client,0,41,sequence)).Body);
                var run=owner.Snapshot.Get<LocalArcadeState>()!;
                Check.Equal((ushort)0,run.TrainingQuestId);Check.Equal((byte)0,run.PracticeIndex);
                Check.True(!run.TrainingQualified&&!run.Finished&&run.Definition.Opponents.IsEmpty);
                await Send(client,50,request,++sequence);Check.Bytes([1],(await ReadExpected(client,1,50,sequence)).Body);
                await ArcadeBarrier(client,++sequence);Check.True(ReferenceEquals(run,owner.Snapshot.Get<LocalArcadeState>()));
                await Send(client,1279,ArcadeReportVector(0,1201,5,1),++sequence);
                await ArcadeBarrier(client,++sequence);Check.True(ReferenceEquals(run,owner.Snapshot.Get<LocalArcadeState>()));
                // Both first leave and its retry must restore the original lobby.
                for(int repeat=0;repeat<2;repeat++)
                {
                    await Send(client,52,[0,254],++sequence);
                    byte[] removed=[0,0,0,0,0x74,0xC3,6,0,0,0,0];
                    BinaryPrimitives.WriteUInt16LittleEndian(removed,room);
                    if(repeat==0)
                    {
                        byte[] wait=removed.ToArray();wait[2]=1;
                        Check.Bytes(wait,(await ReadExpected(client,0,42,sequence)).Body);
                    }
                    byte[] leave=[0,0,6,1,0,255,255,255];BinaryPrimitives.WriteUInt16LittleEndian(leave,room);
                    Check.Bytes(leave,(await ReadExpected(client,0,43,sequence)).Body);
                    Check.Bytes(removed,(await ReadExpected(client,0,42,sequence)).Body);
                    byte[] area=Convert.FromHexString("00000A00000000DA01EA000500");
                    byte[] town=Convert.FromHexString("0A0001000000DA01EA000500");
                    BinaryPrimitives.WriteUInt16LittleEndian(area,id);
                    BinaryPrimitives.WriteUInt16LittleEndian(town.AsSpan(4),id);
                    Check.Bytes(area,(await ReadExpected(client,0,23,sequence)).Body);
                    Check.Bytes(town,(await ReadExpected(client,0,24,sequence)).Body);
                    await ArcadeBarrier(client,++sequence);Check.True(owner.Snapshot.Get<LocalArcadeState>()!.Closed);
                }
                Check.True(ReferenceEquals(account,owner.Snapshot.Get<LocalAccountSnapshot>()));
                Check.True(ReferenceEquals(lobby,owner.Snapshot.Get<LocalChannelState>()));
                Check.Equal(rows,DatabaseRows(f.Database));Check.Equal(writes,observed.PreparedWrites);sequence++;
            }
        }
    }
}
