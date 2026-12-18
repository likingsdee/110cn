using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class GameplayFullFlowTests
{
    private static async Task AwakeningTcp()
    {
        var quest=LocalQuestCatalog.Parse(6423,LocalGameplayRulesTests.MeetNpc) with
        {MinimumLevel=100,MaximumLevel=100,Job=0,Grow=1,AdvancementChain=4,AwakeningAward=new(0,1,3),
            CascadeClear=[6413],SkillEffects=[new(0,10,true,false)]};
        var quests=new LocalGameplayRulesTests.QuestCatalog(quest){Award=0};
        await using var f=await Fixture.CreateMySql(skillCatalog:new LocalGameplayRulesTests.AwakeningSkills(),questCatalog:quests);
        using var created=await f.Open();await LocalEntryTests.List(created);ushort id=await LocalEntryTests.Create(created,"AWAKETCP",2);
        created.Dispose();await Check.Eventually(()=>f.Server.ActiveConnections==0);
        LocalAccountSnapshot seed;
        using(var login=await f.EntryStore.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();seed=login.Proposed;}
        using(var select=await f.EntryStore.PrepareSaveAsync(seed,seed with {Phase=LocalEntryPhase.TownReady,Selected=seed.Characters.Single()},false,default))
        {select.Commit();seed=select.Proposed;}
        var assets=await f.AssetsStore.ReadAssetsAsync(seed,default);
        var character=seed.Selected! with {Level=100,Gameplay=seed.Selected!.Gameplay with
            {Skills=[new(10,3,8),new(12,1,0),new(13,1,1)],Progression=seed.Selected.Gameplay.Progression with
                {GrowType=0x21,Experience=5317313722UL,Sp=100}}};
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(seed,assets,character,assets,default))
        {write.Commit();seed=write.ProposedAccount;}
        await f.EntryStore.ReleaseOwnerAsync(seed.OwnerGuid,default);
        using var socket=await f.Open();await LocalEntryTests.List(socket);await SelectTown(f,socket,id,6);
        await LocalEntryTests.Send(socket,31,[0x17,0x19],10);
        await LocalEntryTests.ReadExpected(socket,1,31,10);await Tasks(10);
        await LocalEntryTests.Send(socket,33,[33,0,0x17,0x19,0,0],11);
        await LocalEntryTests.ReadExpected(socket,1,33,11);await Tasks(11);
        byte[] claim=[34,0,0x17,0x19,255,255,1,0,255,255];
        await LocalEntryTests.Send(socket,34,claim,12);await Completed(12);
        Check.Equal((byte)0x31,f.Character.Gameplay.Progression.GrowType);
        Check.Equal((ushort)112,f.Character.Gameplay.Progression.Sp);
        Check.Equal((byte)1,f.Character.Gameplay.Quests.Cleared[6413]);
        Check.Equal(4,f.Character.Gameplay.Skills.Length);
        string facts=await f.ReadCharacterFactsAsync();long revision=f.Character.Revision;
        await LocalEntryTests.Send(socket,34,claim,13);await Completed(13);
        Check.Equal(facts,await f.ReadCharacterFactsAsync());Check.Equal(revision,f.Character.Revision);
        socket.Dispose();await Check.Eventually(()=>f.Server.ActiveConnections==0);
        using var reconnect=await f.Open();await LocalEntryTests.List(reconnect);
        await SelectTown(f,reconnect,id,20,new Dictionary<ushort,byte>{{6413,1},{6423,1}});
        Check.Equal((byte)0x31,f.Character.Gameplay.Progression.GrowType);Check.Equal((ushort)112,f.Character.Gameplay.Progression.Sp);
        async Task Tasks(ushort sequence)
        {foreach(ushort opcode in new ushort[]{561,21,356})await LocalEntryTests.ReadExpected(socket,0,opcode,opcode==356?(ushort)0:sequence);}
        async Task Completed(ushort sequence)
        {
            var actor=await LocalEntryTests.ReadExpected(socket,0,2,sequence);Check.Equal((byte)0,actor.Body[0]);
            LocalEntryTests.WalkActor(actor.Body,0);await LocalEntryTests.ReadExpected(socket,0,19,sequence);
            // Independent native kind2 header and two complete skill-slot presets.
            byte[] expected=Convert.FromHexString("011719000000000000020304080A0003000C0001010D0001020E000104080A0003000C0001010D0001020E0001");
            Check.Bytes(expected,(await LocalEntryTests.ReadExpected(socket,1,34,sequence)).Body);
            await Tasks(sequence);
            foreach(ushort opcode in new ushort[]{13,14,53,413,13})
            {var packet=await LocalEntryTests.ReadExpected(socket,0,opcode,sequence);if(opcode==413)Check.Bytes(new byte[13],packet.Body);}
        }
    }
}
