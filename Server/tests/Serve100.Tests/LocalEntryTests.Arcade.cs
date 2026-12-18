using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalEntryTests
{
    private static async Task DuelRoomExits()
    {
        // Synthetic scripts use the production catalog parser, with each direction
        // declared independently. No player database or client assets are used.
        string Area(int id,string map)=>$"[area]\n{id} `{map}.map`\n[permission]\n[need level]\n50\n[/permission]\n`[normal]`\n[/area]\n";
        var routes=LocalTownRoutes.ParseCatalog(new Dictionary<ushort,string>
        {
            [10]=Area(0,"gate")+Area(1,"pub")+Area(4,"gym"),
            [38]="[area]\n0 `outdoor.map`\n`[normal]`\n[/area]\n[area]\n1 `room.map`\n`[gate]` 450 234\n[/area]\n"
        },new Dictionary<string,string>
        {
            ["map/gate.map"]="[town movable area]\n0 0 30 100 10 1\n[/town movable area]",
            ["map/pub.map"]="[town movable area]\n19 378 30 100 10 0 709 173 160 30 10 4\n[/town movable area]",
            ["map/gym.map"]="[town movable area]\n500 330 150 40 10 1\n[/town movable area]",
            ["map/outdoor.map"]="[town movable area]\n0 0 10 10 38 1\n[/town movable area]",
            ["map/room.map"]="[town movable area]\n858 103 30 300 38 0 433 311 0 0 -1 -1\n[/town movable area]"
        });
        LeaseReadGateStore? observed=null;
        await using var f=await Fixture.Create(duelChannels:true,towns:routes,storeFactory:s=>observed=new(s),arcadeCatalog:new SyntheticArcadeCatalog());
        ushort id=await SeedArcadeCharacter(f,"DUELEXIT");
        using var client=await OpenArcadeCharacter(f,id);
        var owner=f.GameSessions.Last();var account=owner.Snapshot.Get<LocalAccountSnapshot>()!;
        string rows=DatabaseRows(f.Database);int writes=observed!.PreparedWrites;
        byte[] Change(byte from,byte to,ushort x=790,ushort y=220)
        {
            byte[] body=Convert.FromHexString("0A000000011603DC00050A00000004000000000000");
            body[4]=to;body[14]=from;
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(5),x);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(7),y);
            return body;
        }
        async Task Transfer(byte[] body,ushort sequence)
        {
            await Send(client,36,body,sequence);
            var area=await ReadExpected(client,0,23,sequence);
            var town=await ReadExpected(client,0,24,sequence);
            Check.Equal((byte)10,town.Body[0]);Check.Equal(body[4],town.Body[1]);
            Check.Equal(id,BinaryPrimitives.ReadUInt16LittleEndian(town.Body.AsSpan(4)));
            Check.Bytes(body.AsSpan(5,4).ToArray(),town.Body.AsSpan(6,4).ToArray());
            Check.Equal((ushort)body[4],owner.Snapshot.Get<LocalChannelState>()!.Position!.Area);
        }
        async Task Reject(byte[] body,ushort sequence)
        {
            var before=owner.Snapshot.Get<LocalChannelState>();
            await Send(client,36,body,sequence);
            Check.Equal((byte)0,(await ReadExpected(client,1,36,sequence)).Body[0]);
            Check.True(ReferenceEquals(before,owner.Snapshot.Get<LocalChannelState>()));
        }
        var exit=Change(4,1);
        foreach(int offset in new[]{0,4,10,14,19,20})
        {
            var invalid=(byte[])exit.Clone();invalid[offset]=offset is 0 or 10?(byte)38:offset==20?(byte)5:(byte)2;
            await Reject(invalid,20);
        }
        await Transfer(exit,21);await Transfer(exit,21); // Retry after the source area changed.
        await Transfer(Change(1,0,474,234),22);
        await Reject(exit,23); // Stale replay after a later transition cannot teleport back.
        await Transfer(Change(0,1),24);
        await Transfer(Change(1,4,560,310),25); // Ordinary door, not exact button coordinates.
        await Transfer(Change(4,1),26);
        await Transfer(Change(1,4,550,300),27); // Button still works after leaving the gym.
        await Send(client,50,ArcadeCreateVector(0),28);await ReadExpected(client,1,50,28);await ReadExpected(client,0,41,28);
        await Reject(exit,29); // Battle owner must leave its room before town navigation.
        Check.True(ReferenceEquals(account,owner.Snapshot.Get<LocalAccountSnapshot>()));
        Check.Equal(rows,DatabaseRows(f.Database));Check.Equal(writes,observed.PreparedWrites);
    }

    private static async Task DuelArcadeEntrance()
    {
        LeaseReadGateStore? observed=null;
        await using var f=await Fixture.Create(duelChannels:true,towns:new SyntheticDuelRoutes(),storeFactory:s=>observed=new(s));
        ushort id;
        using(var seed=await Open(f))
        {
            await List(seed);id=await Create(seed,"ARCADEENTRY",2);
            await Send(seed,3,[1],3);await ReadExpected(seed,1,3,3);
        }
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        Sql(f.Database,"UPDATE local_entry_characters SET level=100 WHERE id="+id);
        using var client=await Client(f.Server.GameChannelPort(252));
        await ReadExpected(client,1,1,0);
        await Send(client,4,[0,0],1);await ReadExpected(client,1,4,1);await ReadExpected(client,0,1378,1);
        // Native Arcade button: town10/area4/x550/y300/facing5, origin10/0,
        // zero ordinary-transition fields. Keep this vector independent of writers.
        byte[] request=Convert.FromHexString("0A0000000426022C01050A00000000000000000000");
        await Send(client,36,request,2);
        Check.Bytes([0,0,0,10,0,0,0,4],(await ReadExpected(client,1,36,2)).Body);
        await Send(client,120,[],3);await ReadDuelInitialization(client,3,id,0);
        var owner=f.GameSessions.Last();var account=owner.Snapshot.Get<LocalAccountSnapshot>()!;
        string rows=DatabaseRows(f.Database);int writes=observed!.PreparedWrites;
        foreach(ushort sequence in new ushort[]{4,4})
        {
            await Send(client,36,request,sequence);
            var area=await ReadExpected(client,0,23,sequence);
            var town=await ReadExpected(client,0,24,sequence);
            Check.Equal((byte)10,town.Body[0]);Check.Equal((byte)4,town.Body[1]);
            Check.Equal(id,BinaryPrimitives.ReadUInt16LittleEndian(town.Body.AsSpan(4)));
            Check.Equal((ushort)550,BinaryPrimitives.ReadUInt16LittleEndian(town.Body.AsSpan(6)));
            Check.Equal((ushort)300,BinaryPrimitives.ReadUInt16LittleEndian(town.Body.AsSpan(8)));
            Check.Equal(LocalDuelEntryRules.ArcadeEntrance,owner.Snapshot.Get<LocalChannelState>()!.Position!);
        }
        foreach(var (offset,value) in new[]{(0,(byte)38),(4,(byte)0),(5,(byte)0),(9,(byte)7),(10,(byte)38),(14,(byte)2),(19,(byte)5)})
        {
            byte[] invalid=(byte[])request.Clone();invalid[offset]=value;
            await Send(client,36,invalid,5);
            var rejected=await ReadExpected(client,1,36,5);Check.Equal((byte)0,rejected.Body[0]);
            Check.Equal(LocalDuelEntryRules.ArcadeEntrance,owner.Snapshot.Get<LocalChannelState>()!.Position!);
        }
        await Send(client,120,[],6);await ReadExpected(client,1,120,6);await ReadExpected(client,0,2,6);
        Check.True(ReferenceEquals(account,owner.Snapshot.Get<LocalAccountSnapshot>()));
        Check.Equal(rows,DatabaseRows(f.Database));Check.Equal(writes,observed.PreparedWrites);
    }
}
