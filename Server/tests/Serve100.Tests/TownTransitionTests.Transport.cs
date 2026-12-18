using Serve100.Game;

namespace Serve100.Tests;

internal static partial class TownTransitionTests
{
    private static async Task AirshipReservedDestination()
    {
        await using var fixture = await Fixture.Create(townRoutes: TownRouteCatalogTests.TransportRoutes());
        ushort id;
        using (var initial = await Open(fixture))
            id = await CreateReady(initial, "AIRSHIP");
        await Check.Eventually(() => fixture.Server.ActiveConnections == 0);

        var ship = new LocalTownPoint(76, 0, 814, 354, 5);
        await SeedTownCharacter(fixture, id, 100, ship, TownRouteCatalogTests.TransportQuests);
        using var client = await Open(fixture);
        await LocalEntryTests.List(client);
        await EnterTown(client, 2, id, state: 0);
        await LocalEntryTests.Send(client, 1418, [], 738);
        await ReadRoomReturn(client, 738, id, ship.X, ship.Y, town: ship.Town, area: ship.Area);

        byte[] request = TownBody(town: unchecked((uint)-2), area: unchecked((byte)-2),
            x: 0, y: 0, previousTown: ship.Town, previousArea: (byte)ship.Area);
        long revision = fixture.State.Selected!.Revision;
        await RefusedTownChange(fixture, client, request, 740);
        await AssertCharacter(fixture, ship.Town, ship.Area, ship.X, ship.Y, ship.Direction, revision);

        byte[] destination = TownBody(town: 40, area: 4, x: 460, y: 250, previousTown: 76, previousArea: 0);
        await LocalEntryTests.Send(client, 36, destination, 742);
        await ReadAreaAndTown(client, 742, id, 40, 4, 460, 250, 5);
        await RefusedTownChange(fixture, client, request, 744);
        await AssertCharacter(fixture, 40, 4, 460, 250, 5, revision + 1);
    }

    private static async Task TransportMenuRoundTrip()
    {
        await using var f=await Fixture.Create(townRoutes:TownRouteCatalogTests.TransportRoutes());ushort id;
        using(var initial=await Open(f)){id=await CreateReady(initial,"TRANSPORT");}
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        foreach(var target in new[]{new LocalTownPoint(40,4,460,250,5),new(6,0,2782,230,5),new(6,5,271,247,5),new(80,1,379,258,5)})
        {
            await SeedTownCharacter(f,id,100,new(76,0,617,403,5),TownRouteCatalogTests.TransportQuests);long revision;
            using(var client=await Open(f))
            {
                await LocalEntryTests.List(client);await EnterTown(client,2,id,state:0);
                await AssertReturnPoint(f,new(76,0,617,403,5));
                await LocalEntryTests.Send(client,1418,[],738);await ReadRoomReturn(client,738,id,617,403,town:76,area:0);
                revision=f.State.Selected!.Revision;
                byte[] body=TownBody(town:target.Town,area:(byte)target.Area,x:target.X,y:target.Y,previousTown:76,previousArea:0);
                var wrong=(byte[])body.Clone();wrong[10]=77;await RefusedTownChange(f,client,wrong,740);
                var wrongPoint=(byte[])body.Clone();wrongPoint[5]++;await RefusedTownChange(f,client,wrongPoint,742);
                await LocalEntryTests.Send(client,36,body,744);await ReadAreaAndTown(client,744,id,target.Town,target.Area,target.X,target.Y,5);
                await AssertCharacter(f,target.Town,target.Area,target.X,target.Y,5,++revision);await AssertReturnPoint(f,target);
                int commits=f.Boundary.SuccessfulSaveCommits;
                await LocalEntryTests.Send(client,36,body,746);await ReadAreaAndTown(client,746,id,target.Town,target.Area,target.X,target.Y,5);
                Check.Equal(commits,f.Boundary.SuccessfulSaveCommits);await Heartbeat(client,748);
            }
            await Check.Eventually(()=>f.Server.ActiveConnections==0);
            using(var client=await Open(f))
            {
                await LocalEntryTests.List(client);await EnterTown(client,2,id,state:0);
                await AssertCharacter(f,38,1,450,234,5,++revision);await AssertReturnPoint(f,target);
                await LocalEntryTests.Send(client,1418,[],749);await ReadRoomReturn(client,749,id,target.X,target.Y,town:target.Town,area:target.Area);
                await AssertCharacter(f,target.Town,target.Area,target.X,target.Y,5,++revision);await Heartbeat(client,750);
            }
            await Check.Eventually(()=>f.Server.ActiveConnections==0);
        }
    }
}
