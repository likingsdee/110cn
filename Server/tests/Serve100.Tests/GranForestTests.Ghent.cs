using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class GranForestTests
{
    private sealed class GhentTowns(int gate=183):ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>false;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>town==40&&area==7;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>AllowsPosition(to.Town,to.Area,level,to.X,to.Y);
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
        public int? DungeonGate(ushort town,ushort area)=>town==40&&area==7?gate:null;
    }
    private static Task GhentEntryLoop()=>FarmingEntryLoop(100000002,183,12121,96,[0,1]);
    private static Task MemoryLandEntryLoop()=>FarmingEntryLoop(100000177,184,12143,98,[1,2]);
    private static async Task LosChestFarmingEntryLoops()
    {
        await FarmingEntryLoop(100000176,184,12143,98,[1,2]);
        foreach(uint dungeon in new uint[]{100000178,100000179,100000180,100000181})
            await FarmingEntryLoop(dungeon,184,12143,100,[2,3]);
    }
    private static async Task FarmingEntryLoop(uint dungeonId,int gate,ushort requiredQuest,byte minimumLevel,byte[] difficulties)
    {
        const string world="[dungeon]\n100000002 [is clear quest] 12121\n[/dungeon]\n";
        const string guide="[dungeon info]\n[dungeon index]\n100000002\n[difficulty]\n0\n[necessary questindex]\n12121\n[fatigue]\n8\n[/dungeon info]\n"
            +"[dungeon info]\n[dungeon index]\n100000002\n[difficulty]\n1\n[necessary questindex]\n12121\n[fatigue]\n8\n[/dungeon info]\n";
        const string dungeon="[minimum required level]\n96\n[basis level]\n135\n[difficulty level]\n1 1 0 0 0\n[use fatigue only start dungeon]\n8\n[/use fatigue only start dungeon]\n"
            +"[maze info]\n[size]\n2 1\n[greed]\n`BBEE`\n[map specification]\n`map` 0 0 100 `boss` 1 0 101\n[/map specification]\n[start map]\n0 0\n[/start map]\n[boss map]\n1 0\n[/boss map]\n";
        ushort guideQuest=dungeonId is >=100000178 and <=100000181?(ushort)12185:requiredQuest;
        uint guideId=LocalDungeonSpecialRewardRules.CounterDungeon(dungeonId);
        string actualWorld=world.Replace("100000002",dungeonId.ToString(),StringComparison.Ordinal).Replace("12121",requiredQuest.ToString(),StringComparison.Ordinal);
        string actualGuide=guide.Replace("[difficulty]\n1","[difficulty]\n"+difficulties[1],StringComparison.Ordinal)
            .Replace("[difficulty]\n0","[difficulty]\n"+difficulties[0],StringComparison.Ordinal)
            .Replace("100000002",guideId.ToString(),StringComparison.Ordinal).Replace("12121",guideQuest.ToString(),StringComparison.Ordinal);
        string actualDungeon=dungeon.Replace("\n96\n","\n"+minimumLevel+"\n",StringComparison.Ordinal);
        actualDungeon=actualDungeon.Replace("1 1 0 0 0",string.Join(" ",Enumerable.Range(0,5).Select(i=>difficulties.Contains((byte)i)?1:0)),StringComparison.Ordinal);
        var catalog=LocalDungeonCatalog.ParseFarmingResources(actualWorld,actualGuide,actualDungeon,id=>id==100?"":"[monster]\n51 1 0 100 200 0 1 1 `[fixed]` `[boss]`\n[/monster]\n",_=>true,dungeonId,gate);
        foreach(byte difficulty in difficulties)
        {
            RollbackAssetsStore? faults=null;
            await using var f=await Fixture.Create(new GhentTowns(gate),catalog,assetsFactory:s=>faults=new(s));
            var seeded=await SeedSky(f.Store,LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.SetItem(requiredQuest,1).SetItem(guideQuest,1)});
            var assets=await f.Store.ReadAssetsAsync(seeded,default);
            using(var write=await f.Store.PrepareGameplayChangeAsync(seeded,assets,seeded.Selected! with {Level=100},assets,default))
            {write.Commit();seeded=write.ProposedAccount;}
            ushort id=seeded.Selected!.Id;await f.Store.ReleaseOwnerAsync(seeded.OwnerGuid,default);
            using var socket=await f.Open();await LocalEntryTests.List(socket);await Ready(socket,3);
            await LocalEntryTests.Send(socket,15,new byte[4],80);await LocalEntryTests.ReadExpected(socket,1,15,80);
            foreach(ushort op in new ushort[]{36,5,27})await LocalEntryTests.ReadExpected(socket,0,op,80);
            byte[] body=Convert.FromHexString("02E1F5050100000000FFFF00000000000000000000");body[4]=difficulty;
            BinaryPrimitives.WriteUInt32LittleEndian(body,dungeonId);
            var before=f.Account;ushort fatigue=before.Selected!.Gameplay.Progression.Fatigue;
            faults!.FailNextCommit=true;
            await LocalEntryTests.Send(socket,16,body,81);Check.Bytes([0,4,0,0],(await LocalEntryTests.ReadExpected(socket,1,16,81)).Body);
            Check.Equal(before,f.Account);Check.True(f.Owner.Snapshot.Get<LocalDungeonActorSpace>() is null);
            await LocalEntryTests.Send(socket,16,body,82);
            foreach(var (cls,op) in new (byte,ushort)[]{(0,9),(1,16),(0,5),(0,2),(0,2),(0,28),(0,29),(0,36),(0,2),(0,9),(0,120)})
            {
                var packet=await LocalEntryTests.ReadExpected(socket,cls,op,82);
                if(op==28){Check.Equal(dungeonId,BinaryPrimitives.ReadUInt32LittleEndian(packet.Body));Check.Equal(difficulty,packet.Body[4]);}
            }
            var run=f.Owner.Snapshot.Get<LocalDungeonState>()!;Check.Equal(difficulty,run.Definition!.Difficulty);
            Check.Equal((ushort)(fatigue-8),f.Account.Selected!.Gameplay.Progression.Fatigue);long revision=f.Account.Selected.Revision;
            await LocalEntryTests.Send(socket,16,body,83);await LocalEntryTests.ReadExpected(socket,1,16,83);
            Check.Equal(run,f.Owner.Snapshot.Get<LocalDungeonState>()!);Check.Equal(revision,f.Account.Selected.Revision);
            await LocalEntryTests.Send(socket,37,new byte[8],84);await Until(socket,0,3);
            byte[] move=new byte[64];move[0]=1;
            await LocalEntryTests.Send(socket,45,move,85);await LocalEntryTests.ReadExpected(socket,1,45,85);
            await LocalEntryTests.ReadExpected(socket,0,29,85);await LocalEntryTests.ReadExpected(socket,0,36,85);
            Check.Equal((ushort)(fatigue-8),f.Account.Selected.Gameplay.Progression.Fatigue);Check.True(f.Account.Selected.Revision>=revision);
            await LocalEntryTests.Send(socket,37,new byte[8],86);await Until(socket,0,3);
            Check.Equal((byte)135,f.Owner.Snapshot.Get<LocalDungeonState>()!.Room!.Monsters.Single().Level);
            socket.Dispose();await Check.Eventually(()=>f.Server.ActiveConnections==0);
            using var reconnect=await f.Open();await LocalEntryTests.List(reconnect,90);await Ready(reconnect,91);
            Check.Equal((ushort)(fatigue-8),f.Account.Selected!.Gameplay.Progression.Fatigue);
            Check.Equal((ushort)40,f.Account.Selected.Town);Check.Equal((ushort)7,f.Account.Selected.Area);
            Check.True(f.Owner.Snapshot.Get<LocalDungeonState>() is null or {Phase:LocalDungeonPhase.Idle});
        }
    }
}
