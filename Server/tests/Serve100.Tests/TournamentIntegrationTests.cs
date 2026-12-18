using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class GameplayFullFlowTests
{
    private sealed class TournamentCatalog : ILocalDungeonCatalog
    {
        public ImmutableArray<uint> Available(int gate,byte level)=>gate==16&&level>=75?[123U,124U]:[];
        public LocalDungeonDefinition? Get(int gate,uint id,byte level)=>Available(gate,level).Contains(id)?TournamentGameplayTests.Definition(id):null;
    }
    private sealed class TournamentItems : ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id)=>id is 3329 or 3323
            ?new(id,LocalItemKind.Stackable,104,135,ushort.MaxValue,999,0,1,ushort.MaxValue,new('B',64)):null;
    }
    private static async Task TournamentTcp()
    {
        await using var f=await Fixture.CreateMySql(tournament:true,questCatalog:new LocalGameplayRulesTests.QuestCatalog());
        using var created=await f.Open();await LocalEntryTests.List(created);ushort id=await LocalEntryTests.Create(created,"TOURTCP",2);
        created.Dispose();await Check.Eventually(()=>f.Server.ActiveConnections==0);
        LocalAccountSnapshot seed;
        using(var login=await f.EntryStore.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();seed=login.Proposed;}
        using(var select=await f.EntryStore.PrepareSaveAsync(seed,seed with {Phase=LocalEntryPhase.TownReady,Selected=seed.Characters.Single()},false,default))
        {select.Commit();seed=select.Proposed;}
        var initial=await f.AssetsStore.ReadAssetsAsync(seed,default);
        var character=seed.Selected! with {Level=75,Gameplay=seed.Selected!.Gameplay with
            {Progression=seed.Selected.Gameplay.Progression with {Fatigue=0}}};
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(seed,initial,character,initial,default))
        {write.Commit();seed=write.ProposedAccount;}
        await f.EntryStore.ReleaseOwnerAsync(seed.OwnerGuid,default);
        using var socket=await f.Open();await LocalEntryTests.List(socket);await SelectTown(f,socket,id,5);
        await Entrance(f,socket,8);
        ushort seq=10;
        await LocalEntryTests.Send(socket,15,new byte[4],seq);Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,15,seq)).Body);
        foreach(ushort op in new ushort[]{36,5,27})await LocalEntryTests.ReadExpected(socket,0,op,seq);
        var enter=EnterBody(123);enter[4]=2;await LocalEntryTests.Send(socket,16,enter,++seq);
        foreach(var (cls,op) in new (byte,ushort)[]{(0,9),(1,16),(0,5),(0,2),(0,2),(0,372),(0,373),(0,36),(0,2),(0,9),(0,120)})
        {
            var packet=await LocalEntryTests.ReadExpected(socket,cls,op,seq);
            if(op==372)Information(packet.Body);
            if(op==373)
            {
                Check.Equal(15,packet.Body.Length);Check.Bytes([0,0],packet.Body[..2]);
                Check.Equal(f.Run.Seed,BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(2)));
                Check.Bytes([0,1],packet.Body[6..8]);Check.Equal(95265U,BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(8)));
                Check.Bytes([0,0,0],packet.Body[12..]);
            }
        }
        Check.Equal((ushort)0,f.Character.Gameplay.Progression.Fatigue);Check.Equal(4,f.Run.Definition!.Start.Monsters.Length);
        await Loaded(socket,++seq);Check.True(!f.Run.DungeonCleared);
        await LocalEntryTests.Send(socket,449,[],++seq);
        Check.Bytes([0,4,0,0,0,0,0,0,0,0,0],(await LocalEntryTests.ReadExpected(socket,1,449,seq)).Body);
        await LocalEntryTests.Send(socket,450,[0,0],++seq);Check.Bytes([0,4,0],(await LocalEntryTests.ReadExpected(socket,1,450,seq)).Body);
        ushort first=f.Run.ActorFirst;
        for(int i=0;i<4;i++)
        {
            if(i<3)await RejectDeath(f,socket,Death((uint)(first+i+1),id),++seq);
            if(i==3)
            {
                await Trigger(true);await RejectDeath(f,socket,Death((uint)(first+i),id),++seq);await Trigger(false);
                Check.True(!f.Run.DungeonCleared);Check.Equal(3,f.Run.DeadActors.Count);
            }
            await LocalEntryTests.Send(socket,39,Death((uint)(first+i),id),++seq);await DeathNotice(socket,seq,checked((ushort)(first+i)));
            if(i==3)
                Check.Bytes(Convert.FromHexString("00000000000002010D0000010000000000010D000001000000000000"),
                    (await LocalEntryTests.ReadExpected(socket,0,374,seq)).Body);
            await Barrier(socket,++seq);Check.Equal(i+1,f.Run.DeadActors.Count);Check.Equal(i==3,f.Run.DungeonCleared);
        }
        string cleared=await f.ReadCharacterFactsAsync();
        await LocalEntryTests.Send(socket,39,Death((uint)(first+3),id),++seq);await DeathNotice(socket,seq,checked((ushort)(first+3)));
        await Barrier(socket,++seq);Check.Equal(cleared,await f.ReadCharacterFactsAsync());
        await LocalEntryTests.Send(socket,72,[1,2,1],++seq);
        Check.Bytes([0,4,0,0],(await LocalEntryTests.ReadExpected(socket,1,72,seq)).Body);
        await LocalEntryTests.Send(socket,449,[],++seq);Check.Bytes([1,0,0,0,0,0,0,0,0],(await LocalEntryTests.ReadExpected(socket,1,449,seq)).Body);
        await LocalEntryTests.Send(socket,450,[1,0],++seq);Check.Bytes([0,4,0],(await LocalEntryTests.ReadExpected(socket,1,450,seq)).Body);
        await Trigger(true);await LocalEntryTests.Send(socket,450,[0,1],++seq);
        Check.Bytes([0,4,0],(await LocalEntryTests.ReadExpected(socket,1,450,seq)).Body);await Trigger(false);
        Check.Equal(cleared,await f.ReadCharacterFactsAsync());Check.True(f.Assets.Items.IsEmpty);
        await Claim(++seq);var material=f.Assets.Items.Single();Check.Equal(3329U,material.Template.TemplateId);Check.Equal(1U,material.Count);
        string items=await f.ReadItemFactsAsync(),claimed=await f.ReadCharacterFactsAsync();await Claim(++seq);
        Check.Equal(items,await f.ReadItemFactsAsync());Check.Equal(claimed,await f.ReadCharacterFactsAsync());
        await LocalEntryTests.Send(socket,450,[0,0],++seq);Check.Bytes([0,4,0],(await LocalEntryTests.ReadExpected(socket,1,450,seq)).Body);
        Check.Equal(items,await f.ReadItemFactsAsync());await Barrier(socket,++seq);
        await LocalEntryTests.Send(socket,72,[1,0,1],++seq);
        Check.Bytes([0,4,0,0],(await LocalEntryTests.ReadExpected(socket,1,72,seq)).Body);
        await LocalEntryTests.Send(socket,72,[2,2,1],++seq);
        Check.Bytes([1,2,2],(await LocalEntryTests.ReadExpected(socket,1,72,seq)).Body);
        Check.Equal(claimed,await f.ReadCharacterFactsAsync());
        await Exit(++seq);Check.Equal(LocalDungeonPhase.Idle,f.Run.Phase);string returned=await f.ReadCharacterFactsAsync();
        await Exit(++seq);Check.Equal(returned,await f.ReadCharacterFactsAsync());Check.Equal(items,await f.ReadItemFactsAsync());
        socket.Dispose();await Check.Eventually(()=>f.Server.ActiveConnections==0);
        using var reconnect=await f.Open();await LocalEntryTests.List(reconnect);await SelectTown(f,reconnect,id,100);
        Check.Equal(LocalDungeonPhase.Idle,f.Run.Phase);Check.Equal(material.InstanceId,f.Assets.Items.Single().InstanceId);
        await LocalEntryTests.Send(reconnect,450,[0,1],104);Check.Bytes([0,4,0],(await LocalEntryTests.ReadExpected(reconnect,1,450,104)).Body);
        Check.Equal(items,await f.ReadItemFactsAsync());
        async Task Exit(ushort sequence)
        {
            await LocalEntryTests.Send(socket,72,[1,2,1],sequence);
            Check.Bytes([1,1,2],(await LocalEntryTests.ReadExpected(socket,1,72,sequence)).Body);
            await LocalEntryTests.ReadExpected(socket,0,23,sequence);await LocalEntryTests.ReadExpected(socket,0,24,sequence);
        }
        async Task Claim(ushort sequence)
        {
            await LocalEntryTests.Send(socket,450,[0,1],sequence);
            var bag=(await LocalEntryTests.ReadExpected(socket,0,13,sequence)).Body;
            ushort count=BinaryPrimitives.ReadUInt16LittleEndian(bag.AsSpan(3));Check.Equal(5+count*153,bag.Length);
            var rows=Enumerable.Range(0,count).Select(i=>bag.AsSpan(5+i*153,119).ToArray()).ToArray();
            Check.Equal(1,rows.Count(row=>BinaryPrimitives.ReadUInt32LittleEndian(row.AsSpan(2))==3329));
            Check.Bytes([1,2,255,0,0],(await LocalEntryTests.ReadExpected(socket,1,450,sequence)).Body);
        }
        Task<int> Trigger(bool enabled)=>f.ExecuteMySqlAsync(enabled
            ?"CREATE TRIGGER tournament_tcp_failure BEFORE INSERT ON local_character_receipt_appends FOR EACH ROW BEGIN IF OCTET_LENGTH(NEW.receipts_json)>2 THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='tournament tcp failure'; END IF; END"
            :"DROP TRIGGER tournament_tcp_failure");
        void Information(byte[] body)
        {
            Check.Equal(260,body.Length);Check.Equal(123U,BinaryPrimitives.ReadUInt32LittleEndian(body));Check.Equal((byte)2,body[4]);Check.Equal((byte)1,body[5]);
            int at=6;
            for(int round=0;round<4;round++)
            {
                Check.Equal((byte)0,body[at++]);int count=16>>round;Check.Equal((byte)count,body[at++]);
                for(int i=0;i<count;i++)
                {
                    Check.Equal((byte)0,body[at++]);uint code=BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(at));at+=4;
                    Check.Equal(i==0?0U:f.Run.Definition!.Tournament!.Bracket[(i+1)*(1<<round)-2].Code,code);
                    Check.Equal((ushort)0,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(at)));at+=2;
                }
            }
            for(int i=0;i<4;i++)
            {
                Check.Equal((byte)0,body[at++]);Check.Equal((ushort)(f.Run.ActorFirst+i),BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(at)));at+=2;
                Check.Equal(f.Run.Definition!.Start.Monsters[i].Code,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(at)));at+=4;
                Check.Equal((byte)75,body[at++]);Check.Equal((byte)0,body[at++]);
            }
            Check.Equal(body.Length,at);
        }
    }
}
