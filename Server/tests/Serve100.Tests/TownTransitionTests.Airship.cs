using Serve100.Game;

namespace Serve100.Tests;

internal static partial class TownTransitionTests
{
    private static async Task AirshipRoomRoundTrip()
    {
        await using var fixture = await Fixture.Create(townRoutes: TownRouteCatalogTests.AirshipRoomRoutes()); ushort id;
        using (var initial = await Open(fixture)) { id = await CreateReady(initial, "AIRRETURN"); }
        await Check.Eventually(() => fixture.Server.ActiveConnections == 0);
        foreach (var origin in new[] { new LocalTownPoint(76, 0, 592, 396, 7), new LocalTownPoint(76, 0, 2258, 295, 1) })
        {
            await SeedTownCharacter(fixture, id, 100, origin, 12121); long revision;
            using (var client = await Open(fixture))
            {
                await LocalEntryTests.List(client); await EnterTown(client, 2, id, state: 0);
                await AssertReturnPoint(fixture, origin);
                await LocalEntryTests.Send(client,1418,[],718);
                await ReadRoomReturn(client,718,id,origin.X,origin.Y,town:76,area:0,direction:origin.Direction);
                await LocalEntryTests.Send(client,35,LocalEntryTests.Position(origin.X,origin.Y,origin.Direction,100),719);await Heartbeat(client,733);
                revision = fixture.State.Selected!.Revision;
                // Actual button request observed on2026-10-16; account and framing are synthetic.
                byte[] body = Convert.FromHexString("2600000001C201D200054C00000000000000000000");
                var wrongSource = (byte[])body.Clone(); wrongSource[10] = 77;
                await RefusedTownChange(fixture, client, wrongSource, 720);
                var wrongKind = (byte[])body.Clone(); wrongKind[20] = 5;
                await RefusedTownChange(fixture, client, wrongKind, 722);
                await LocalEntryTests.Send(client, 36, body, 724);
                await ReadAreaAndTown(client, 724, id, 38, 1, 450, 210, 5);
                await AssertCharacter(fixture, 38, 1, 450, 210, 5, ++revision); await AssertReturnPoint(fixture,origin);
                int commits = fixture.Boundary.SuccessfulSaveCommits;
                await LocalEntryTests.Send(client, 36, body, 726);
                await ReadAreaAndTown(client, 726, id, 38, 1, 450, 210, 5);
                Check.Equal(commits, fixture.Boundary.SuccessfulSaveCommits); await AssertReturnPoint(fixture,origin);
                await Heartbeat(client, 728);
            }
            await Check.Eventually(() => fixture.Server.ActiveConnections == 0);
            using (var client = await Open(fixture))
            {
                await LocalEntryTests.List(client); await EnterTown(client, 2, id, state: 0);
                await AssertReturnPoint(fixture,origin);
                revision++; // Login centers the room while preserving its valid captain-menu origin.
                await LocalEntryTests.Send(client, 1418, [], 730);
                await ReadRoomReturn(client, 730, id, origin.X,origin.Y, town: 76, area: 0,direction:origin.Direction);
                await AssertCharacter(fixture, 76, 0, origin.X,origin.Y,origin.Direction, ++revision);
                await Heartbeat(client, 732);
            }
            await Check.Eventually(() => fixture.Server.ActiveConnections == 0);
        }
    }
}
