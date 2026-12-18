using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class TownTransitionTests
{
    private static async Task SeriaWarpAdditionalTargets()
    {
        var routes=TownRouteCatalogTests.CatalogWarpRoutes();
        var source=new LocalTownPoint(38,1,450,234,5);
        foreach(var row in new (ushort Town,byte Area,ushort X,ushort Y,ushort Width,ushort Height,byte Level,ushort Quest,byte Kind)[]
            {(38,5,530,237,200,80,60,3280,5),(40,4,506,268,200,80,50,3194,5),
             (76,0,1040,320,20,20,95,12121,6),(125,0,500,330,200,80,100,8717,5)})
        {
            var actor=TownRouteCatalogTests.Character(row.Level,row.Quest);
            var target=new LocalTownPoint(row.Town,row.Area,row.X,row.Y,5);
            Check.True(routes.AllowsSeriaWarp(actor,source,target,row.Kind));
            Check.True(routes.AllowsSeriaWarp(actor,source,target with {X=(ushort)(row.X+row.Width-1),Y=(ushort)(row.Y+row.Height-1)},row.Kind));
            Check.True(!routes.AllowsSeriaWarp(actor with {Level=(byte)(row.Level-1)},source,target,row.Kind));
            Check.True(!routes.AllowsSeriaWarp(TownRouteCatalogTests.Character(row.Level),source,target,row.Kind));
            Check.True(!routes.AllowsSeriaWarp(actor,source,target,row.Kind==5?(byte)6:(byte)5));
            Check.True(!routes.AllowsSeriaWarp(actor,source,target with {X=(ushort)(row.X+row.Width)},row.Kind));
            Check.True(!routes.AllowsSeriaWarp(actor,source,target with {Y=(ushort)(row.Y+row.Height)},row.Kind));
            Check.True(!routes.AllowsSeriaWarp(actor,source with {Area=0},target,row.Kind));
            Check.True(!routes.AllowsTransition(actor,source,target));

            await using var fixture=await Fixture.Create(townRoutes:routes);ushort id;
            using(var initial=await Open(fixture)){id=await CreateReady(initial,"MOREWARP");}
            await Check.Eventually(()=>fixture.Server.ActiveConnections==0);
            await SeedTownCharacter(fixture,id,row.Level,new(38,0,650,210,7),row.Quest);
            long revision;
            using(var client=await Open(fixture))
            {
                await LocalEntryTests.List(client);await EnterTown(client,2,id,state:0);
                revision=fixture.State.Selected!.Revision;
                await RefusedTownChange(fixture,client,WarpBody(row.Town,row.Area,row.X,row.Y,row.Kind==5?(byte)6:(byte)5),700);
                await LocalEntryTests.Send(client,36,WarpBody(row.Town,row.Area,row.X,row.Y,row.Kind),702);
                await ReadAreaAndTown(client,702,id,row.Town,row.Area,row.X,row.Y,5);
                await AssertCharacter(fixture,row.Town,row.Area,row.X,row.Y,5,++revision);
                int commits=fixture.Boundary.SuccessfulSaveCommits;
                await LocalEntryTests.Send(client,36,WarpBody(row.Town,row.Area,row.X,row.Y,row.Kind),704);
                await ReadAreaAndTown(client,704,id,row.Town,row.Area,row.X,row.Y,5);
                Check.Equal(commits,fixture.Boundary.SuccessfulSaveCommits);
                await AssertCharacter(fixture,row.Town,row.Area,row.X,row.Y,5,revision);
                await Heartbeat(client,706);
            }
            await Check.Eventually(()=>fixture.Server.ActiveConnections==0);
            using(var client=await Open(fixture))
            {
                await LocalEntryTests.List(client);await EnterTown(client,2,id,state:0);
                await AssertCharacter(fixture,38,1,450,234,5,revision+1);await AssertReturnPoint(fixture,new(38,0,433,311,5));
                await Heartbeat(client,708);
            }
        }
    }
}
