namespace Serve100.Tests;

internal static partial class TownTransitionTests
{
    private static async Task EpisodeNpcRoundTrip()
    {
        await using var f=await Fixture.Create(townRoutes:TownEpisodeTests.Catalog());ushort id;
        using(var first=await Open(f)){id=await CreateReady(first,"EPISODENPC");}
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        await SeedTownCharacter(f,id,100,new(22,4,640,230,5),3779,6420);
        async Task EnterSaved(System.Net.Sockets.Socket client,ushort town,ushort area,ushort x,ushort y)
        {
            await LocalEntryTests.List(client);await EnterTown(client,2,id,state:0);
            await AssertReturnPoint(f,new(town,area,640,230,5));
            await LocalEntryTests.Send(client,1418,[],698);await ReadRoomReturn(client,698,id,640,230,town:town,area:area);
        }
        using(var client=await Open(f))
        {
            await EnterSaved(client,22,4,640,230);
            byte[] body=Convert.FromHexString(TownEpisodeTests.EnterBody);
            byte[] ordinary=(byte[])body.Clone();Array.Clear(ordinary,16,4);
            await RefusedTownChange(f,client,ordinary,700);
            byte[] unknown=(byte[])body.Clone();unknown[16]++;
            await RefusedTownChange(f,client,unknown,702);
            await LocalEntryTests.Send(client,36,body,704);await ReadAreaAndTown(client,704,id,82,0,383,240,5);
            await AssertCharacter(f,82,0,383,240,5,3);int commits=f.Boundary.SuccessfulSaveCommits;
            string rows=await CharacterRows(f.Database);
            await LocalEntryTests.Send(client,36,body,705);await ReadAreaAndTown(client,705,id,82,0,383,240,5);
            Check.Equal(commits,f.Boundary.SuccessfulSaveCommits);Check.Equal(rows,await CharacterRows(f.Database));
            await Heartbeat(client,706);
            // Preserve both movement forms and the NPC return in an admitted
            // episode. Closed saved maps are recovered at selection below.
            await LocalEntryTests.Send(client,35,Convert.FromHexString("3B003C01056800"),711);await Heartbeat(client,712);
            await AssertCharacter(f,82,0,59,316,5,4);await AssertSpeed(f,104);
            await LocalEntryTests.Send(client,623,MotionBody(380,245,8,123),713);await Heartbeat(client,714);
            await AssertCharacter(f,82,0,380,245,5,5);await AssertSpeed(f,123);
            await AssertCharacter(f,82,0,380,245,5,5);
            byte[] returnBody=Convert.FromHexString(TownEpisodeTests.ObservedReturnBody);
            byte[] forged=(byte[])returnBody.Clone();forged[7]--;
            await RefusedTownChange(f,client,forged,715);
            await LocalEntryTests.Send(client,36,returnBody,707);
            await ReadAreaAndTown(client,707,id,22,4,657,254,5);await AssertCharacter(f,22,4,657,254,5,6);
            commits=f.Boundary.SuccessfulSaveCommits;rows=await CharacterRows(f.Database);
            await LocalEntryTests.Send(client,36,returnBody,717);
            await ReadAreaAndTown(client,717,id,22,4,657,254,5);
            Check.Equal(commits,f.Boundary.SuccessfulSaveCommits);Check.Equal(rows,await CharacterRows(f.Database));
            await Heartbeat(client,710);
        }
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        // A legacy save after quest6423 must never expose the closed map in
        // ACK4. Selection enters Seria and retains the qualified regional exit.
        await SeedTownCharacter(f,id,100,new(82,0,383,240,5),3779,6420,6423);
        using(var client=await Open(f))
        {
            await EnterSaved(client,22,4,640,230);
            await AssertCharacter(f,22,4,640,230,5,8);
            Check.Equal((byte)1,f.State.Selected!.Gameplay.Quests.Cleared[6423]);
            await RefusedTownChange(f,client,Convert.FromHexString(TownEpisodeTests.EnterBody),708);
            await Heartbeat(client,718);
        }
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        using(var client=await Open(f))
        {
            await EnterSaved(client,22,4,657,254);
            await AssertCharacter(f,22,4,640,230,5,10);await Heartbeat(client,719);
        }
    }
}
