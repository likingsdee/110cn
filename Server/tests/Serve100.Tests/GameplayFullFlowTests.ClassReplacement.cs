using System.Buffers.Binary;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class GameplayFullFlowTests
{
    private static async Task ClassReplacementTcp()
    {
        await using var f=await Fixture.CreateMySql(skillCatalog:new LocalGameplayRulesTests.ClassChangeSkills(),progressionCatalog:new LocalGameplayRulesTests.ReplacementProgression());
        using var created=await f.Open();await LocalEntryTests.List(created);ushort id=await LocalEntryTests.Create(created,"RECLASSWIRE",2);
        await SelectTown(f,created,id,3);created.Dispose();await Check.Eventually(()=>f.Server.ActiveConnections==0);
        // Seed only the fixture's isolated database through its production store.
        LocalAccountSnapshot seed;
        using(var login=await f.EntryStore.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();seed=login.Proposed;}
        using(var select=await f.EntryStore.PrepareSaveAsync(seed,seed with {Phase=LocalEntryPhase.TownReady,Selected=seed.Characters.Single()},false,default)){select.Commit();seed=select.Proposed;}
        var assets=await f.AssetsStore.ReadAssetsAsync(seed,default);
        var character=seed.Selected! with {Gameplay=seed.Selected!.Gameplay with
            {Skills=[new(12,1,0),new(10,2,9)],Progression=seed.Selected.Gameplay.Progression with {GrowType=1,Sp=3,Tp=4}}};
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(seed,assets,character,assets with {Gold=200000},default)){write.Commit();seed=write.ProposedAccount;}
        await f.EntryStore.ReleaseOwnerAsync(seed.OwnerGuid,default);
        using var socket=await f.Open();await LocalEntryTests.List(socket);await SelectTown(f,socket,id,6,expectedGold:200000);
        byte[] request=Convert.FromHexString("00112233445566778899AABBCC0200");
        await LocalEntryTests.Send(socket,777,request,10);await Projection(10,1,200000);
        Check.Equal((byte)2,f.Character.Gameplay.Progression.GrowType);Check.Equal((ushort)23,f.Character.Gameplay.Progression.Sp);
        Check.True(f.Character.Gameplay.Skills.All(s=>s.Id!=10));
        request[13]=1;request[14]=1;await LocalEntryTests.Send(socket,777,request,12);await Projection(12,2,99887);
        Check.Equal((byte)1,f.Character.Gameplay.Progression.GrowType);Check.Equal((byte)1,f.Character.Gameplay.Skills.Single(s=>s.Id==10).Level);
        string committed=await f.ReadCharacterFactsAsync();long revision=f.Character.Revision;
        request[14]=0;await LocalEntryTests.Send(socket,777,request,14);await Projection(14,2,99887);
        Check.Equal(revision,f.Character.Revision);Check.Equal(committed,await f.ReadCharacterFactsAsync());
        request[13]=2;await LocalEntryTests.Send(socket,777,request,16);
        Check.Bytes([1,22,0,0,0,2],(await LocalEntryTests.ReadExpected(socket,1,777,16)).Body);await Barrier(socket,17);
        Check.Equal(committed,await f.ReadCharacterFactsAsync());
        request[14]=2;await LocalEntryTests.Send(socket,777,request,18);
        Check.Bytes([1,7,0,0,0,2],(await LocalEntryTests.ReadExpected(socket,1,777,18)).Body);await Barrier(socket,19);
        Check.Equal(committed,await f.ReadCharacterFactsAsync());
        // The first-class endpoint must still reject replacing an existing branch.
        await LocalEntryTests.Send(socket,1880,request[..14],20);
        Check.Bytes([0,7,0],(await LocalEntryTests.ReadExpected(socket,1,1880,20)).Body);await Barrier(socket,21);
        Check.Equal(committed,await f.ReadCharacterFactsAsync());
        socket.Dispose();await Check.Eventually(()=>f.Server.ActiveConnections==0);
        using var reconnect=await f.Open();await LocalEntryTests.List(reconnect);var restored=await SelectTown(f,reconnect,id,24,expectedGold:99887);
        var replacementState=restored.Single(p=>p.Opcode==1141).Body;Check.Equal(6,replacementState.Length);Check.Equal((byte)2,replacementState[0]);
        Check.Equal(committed,await f.ReadCharacterFactsAsync());Check.Equal((byte)2,f.Character.Gameplay.ClassReplacementCount);
        Check.Equal(99887L,f.Assets.Gold);Check.Equal((ushort)23,f.Character.Gameplay.Progression.Sp);Check.Equal((ushort)4,f.Character.Gameplay.Progression.Tp);
        async Task Projection(ushort sequence,byte count,uint gold)
        {
            var actor=await LocalEntryTests.ReadExpected(socket,0,2,sequence);Check.Equal((byte)0,actor.Body[0]);LocalEntryTests.WalkActor(actor.Body,0);
            var full=await LocalEntryTests.ReadExpected(socket,0,2,sequence);Check.Equal((byte)1,full.Body[0]);LocalEntryTests.WalkActor(full.Body,1);
            await LocalEntryTests.ReadExpected(socket,0,19,sequence);
            foreach(ushort opcode in new ushort[]{561,21,356})await LocalEntryTests.ReadExpected(socket,0,opcode,opcode==356?(ushort)0:sequence);
            var bag=await LocalEntryTests.ReadExpected(socket,0,13,sequence);
            Check.Equal((byte)0,bag.Body[0]);Check.Equal(0U,BinaryPrimitives.ReadUInt32LittleEndian(bag.Body.AsSpan(7)));
            Check.Equal(gold,BinaryPrimitives.ReadUInt32LittleEndian(bag.Body.AsSpan(11)));
            Check.Bytes([1,0,0,0,0,count],(await LocalEntryTests.ReadExpected(socket,1,777,sequence)).Body);
            await Barrier(socket,checked((ushort)(sequence+1)));
            Check.Equal(count,f.Character.Gameplay.ClassReplacementCount);Check.Equal((long)gold,f.Assets.Gold);
        }
    }
}
