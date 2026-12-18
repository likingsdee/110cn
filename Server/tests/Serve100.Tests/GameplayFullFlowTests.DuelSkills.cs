using System.Net.Sockets;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class GameplayFullFlowTests
{
    private static async Task DuelSkillAutoTcp()
    {
        await using var f=await Fixture.CreateMySql(initialTp:3,duelChannels:true);ushort id;byte[]? learnedSnapshot=null,duelActor=null;
        using(var town=await f.Open())
        {
            await LocalEntryTests.List(town);id=await LocalEntryTests.Create(town,"DUELSKILL",2);
            await SelectTown(f,town,id,3);await Learn(town,6);
        }
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        await f.ExecuteMySqlAsync("UPDATE local_entry_characters SET level=50");
        var executor=new LocalSkillsExecutor(f.AssetsStore,new LocalGameplayRulesTests.SkillsCatalog(),
            new LocalGameplayRulesTests.ProgressionCatalog(),new FoundationExecutor());
        CommandContext? old=null;string saved="";
        foreach(int channelId in new[]{251,252})
        {
            using var duel=await f.Open(channelId);
            await LocalEntryTests.Send(duel,4,[0,0],2);await LocalEntryTests.ReadExpected(duel,1,4,2);
            await LocalEntryTests.ReadExpected(duel,0,1378,2);
            // Selected alone is not enough. A refused reset releases the UI's
            // busy flag with the current snapshot and never refunds SP.
            string before=await f.ReadCharacterFactsAsync();
            await Reset(duel,[0,1],[0,7,0],3);Check.Equal(before,await f.ReadCharacterFactsAsync());
            if(channelId==251)
            {
                Check.True(f.Character.Gameplay.DuelSkills is null);
                await f.ExecuteMySqlAsync("CREATE TRIGGER fail_duel_copy BEFORE UPDATE ON local_entry_characters FOR EACH ROW BEGIN IF NEW.gameplay_json<>OLD.gameplay_json THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='migration rollback'; END IF; END");
                var failure=await executor.ExecuteAsync(new LocalGameplayInitializeCommand(),new(f.Account.OwnerGuid,f.Owner.Snapshot),f.Token);
                Check.True(failure.Prepared is null);Check.Equal(LocalGameplayStatus.PersistenceFailure,((LocalGameplayOutcome)failure.Outcome!).Result);
                Check.Equal(before,await f.ReadCharacterFactsAsync());Check.True(f.Character.Gameplay.DuelSkills is null);
                await f.ExecuteMySqlAsync("DROP TRIGGER fail_duel_copy");
            }
            await LocalEntryTests.Send(duel,120,[],4);await LocalEntryTests.ReadExpected(duel,1,120,4);
            var initial=await Until(duel,4,41);
            duelActor=initial.Single(p=>p.Opcode==2 && p.Body[0]==1).Body;
            foreach(ushort op in new ushort[]{561,21,356,376,19})
            {
                var packet=await LocalEntryTests.ReadExpected(duel,0,op,op==356?(ushort)0:(ushort)4);
                if(op==19)Check.Bytes(learnedSnapshot!,packet.Body);
            }
            await LobbyBarrier(duel,5);
            Check.Equal(LocalEntryPhase.Selected,f.Account.Phase);
            var point=LocalTownRules.Point(f.Character);var channel=f.Owner.Snapshot.Get<LocalChannelState>()!;
            await Denied(channel with {Ready=false});
            await Denied(channel with {Kind=LocalChannelKind.Town});
            await Denied(channel with {Position=channel.Position! with {Town=38}});
            await Denied(LocalArcadeState.Empty with {Closed=false});
            await Denied(LocalDungeonState.Empty with {Phase=LocalDungeonPhase.Selecting});
            await Denied(f.Account with {Selected=f.Character with {Level=49}});
            await f.ExecuteMySqlAsync("CREATE TRIGGER fail_duel_skill BEFORE UPDATE ON local_entry_characters FOR EACH ROW BEGIN IF NEW.gameplay_json<>OLD.gameplay_json THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='duel skill rollback'; END IF; END");
            before=await f.ReadCharacterFactsAsync();
            await Reset(duel,[0,1],[0,7,0],6);Check.Equal(before,await f.ReadCharacterFactsAsync());
            await f.ExecuteMySqlAsync("DROP TRIGGER fail_duel_skill");
            await Reset(duel,[0,1],[1,0,1],7);
            Check.Equal((ushort)13,f.Character.Gameplay.DuelSkills!.Sp);Check.Equal((ushort)3,f.Character.Gameplay.DuelSkills.Tp);
            Check.Equal((ushort)3,f.Character.Gameplay.Progression.Sp);
            Check.Equal((byte)1,f.Character.Gameplay.Skills.Single(s=>s.Id==10).Level);
            string reset=await f.ReadCharacterFactsAsync();
            await Reset(duel,[1,1],[1,1,1],8);Check.Equal(reset,await f.ReadCharacterFactsAsync());
            // The native special training mode is a different skill contract;
            // opening the lobby must not silently reinterpret it as ordinary.
            await Reset(duel,[0,3],[0,19,0],9);Check.Equal(reset,await f.ReadCharacterFactsAsync());
            await f.ExecuteMySqlAsync("CREATE TRIGGER fail_duel_learn BEFORE UPDATE ON local_entry_characters FOR EACH ROW BEGIN IF NEW.gameplay_json<>OLD.gameplay_json THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='duel learning rollback'; END IF; END");
            await LocalEntryTests.Send(duel,29,Convert.FromHexString("00010A00000101"),10);
            Check.Bytes([0,7,0],(await LocalEntryTests.ReadExpected(duel,1,29,10)).Body);
            Check.Equal(reset,await f.ReadCharacterFactsAsync());await f.ExecuteMySqlAsync("DROP TRIGGER fail_duel_learn");
            await Learn(duel,11);saved=await f.ReadCharacterFactsAsync();
            await LocalEntryTests.Send(duel,29,Convert.FromHexString("00010A00000101"),12);
            Check.Bytes([0,18,0],(await LocalEntryTests.ReadExpected(duel,1,29,12)).Body);
            await LobbyBarrier(duel,13);Check.Equal(saved,await f.ReadCharacterFactsAsync());
            Check.Equal(point,LocalTownRules.Point(f.Character));Check.Equal(channel,f.Owner.Snapshot.Get<LocalChannelState>()!);
            old=new(f.Account.OwnerGuid,f.Owner.Snapshot);
            duel.Dispose();await Check.Eventually(()=>f.Server.ActiveConnections==0);
        }
        using var returned=await f.Open();await LocalEntryTests.List(returned);await SelectTown(f,returned,id,20);
        Check.Equal(saved,await f.ReadCharacterFactsAsync());Check.Equal((ushort)3,f.Character.Gameplay.Progression.Sp);
        Check.Equal((byte)1,f.Character.Gameplay.Skills.Single(s=>s.Id==10).Level);
        var expired=await executor.ExecuteAsync(new LocalSkillResetCommand(0,1),old!.Value,f.Token);
        Check.True(expired.Prepared is null);Check.Equal(LocalGameplayStatus.LeaseLost,((LocalGameplayOutcome)expired.Outcome!).Result);
        Check.Equal(saved,await f.ReadCharacterFactsAsync());
        // Change the ordinary build after the copy; it must never seed PvP again.
        await Reset(returned,[0,0],[1,0,0],23);
        await Move(returned,0,12,24);
        Check.Equal((ushort)13,f.Character.Gameplay.Progression.Sp);
        Check.Equal((ushort)3,f.Character.Gameplay.DuelSkills!.Sp);
        Check.Equal((ushort)1,f.Character.Gameplay.DuelSkills.Skills.Single(s=>s.Id==10).Slot);
        returned.Dispose();await Check.Eventually(()=>f.Server.ActiveConnections==0);
        using(var duel=await f.Open(252))
        {
            await EnterDuel(duel,30,learnedSnapshot!);
            await f.ExecuteMySqlAsync("CREATE TRIGGER fail_duel_slot BEFORE UPDATE ON local_entry_characters FOR EACH ROW BEGIN IF NEW.gameplay_json<>OLD.gameplay_json THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='slot rollback'; END IF; END");
            string before=await f.ReadCharacterFactsAsync();
            await Move(duel,1,13,32,false);Check.Equal(before,await f.ReadCharacterFactsAsync());
            await f.ExecuteMySqlAsync("DROP TRIGGER fail_duel_slot");
            await Move(duel,1,13,33);
            Check.Equal((ushort)13,f.Character.Gameplay.DuelSkills!.Skills.Single(s=>s.Id==10).Slot);
            Check.Equal((ushort)12,f.Character.Gameplay.Skills.Single(s=>s.Id==12).Slot);
            Check.Equal(1,f.Character.Gameplay.Skills.Length);saved=await f.ReadCharacterFactsAsync();
        }
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        using(var duel=await f.Open(251))
        {
            await EnterDuel(duel,40,Convert.FromHexString("2E00000008131214080310031A06080D100A18011A060800100C18011214080310031A06080D100A18011A060800100C1801"));
            Check.Equal(saved,await f.ReadCharacterFactsAsync());
        }
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        using var ordinary=await f.Open();await LocalEntryTests.List(ordinary);
        var restored=await SelectTown(f,ordinary,id,50);
        Check.Bytes(Convert.FromHexString("1E0000000813120C080D10031A06080C100C1801120C080D10031A06080C100C1801"),restored.Single(p=>p.Opcode==19).Body);
        Check.Equal(saved,await f.ReadCharacterFactsAsync());

        async Task EnterDuel(Socket socket,ushort sequence,byte[] expected)
        {
            await LocalEntryTests.Send(socket,4,[0,0],sequence);await LocalEntryTests.ReadExpected(socket,1,4,sequence);
            await LocalEntryTests.ReadExpected(socket,0,1378,sequence);
            sequence++;await LocalEntryTests.Send(socket,120,[],sequence);await LocalEntryTests.ReadExpected(socket,1,120,sequence);
            var packets=await Until(socket,sequence,41);
            Check.Bytes(duelActor!,packets.Single(p=>p.Opcode==2 && p.Body[0]==1).Body);
            foreach(ushort op in new ushort[]{561,21,356,376,19})
            {
                var packet=await LocalEntryTests.ReadExpected(socket,0,op,op==356?(ushort)0:sequence);
                if(op==19)Check.Bytes(expected,packet.Body);
            }
        }
        static async Task Move(Socket socket,byte from,byte to,ushort sequence,bool success=true)
        {
            await LocalEntryTests.Send(socket,28,[0,from,to,255,255,255,255,0,0,0,0,0],sequence);
            Check.Bytes(success?new byte[]{1,0,from,to}:new byte[]{0,7,0},(await LocalEntryTests.ReadExpected(socket,1,28,sequence)).Body);
        }

        async Task Denied(IModuleState state)
        {
            string before=await f.ReadCharacterFactsAsync();var snapshot=f.Owner.Snapshot;
            var changed=snapshot with {Modules=snapshot.Modules!.SetItem(state.GetType(),state)};
            foreach(SessionCommand command in new SessionCommand[]{new LocalSkillResetCommand(0,1),new LocalSkillTrainCommand(new(0,1,[new(10,1,false)]))})
            {
                var effect=await executor.ExecuteAsync(command,new(f.Account.OwnerGuid,changed),f.Token);
                Check.True(effect.Prepared is null);Check.Equal(LocalGameplayStatus.Rejected,((LocalGameplayOutcome)effect.Outcome!).Result);
            }
            Check.Equal(before,await f.ReadCharacterFactsAsync());
        }
        async Task Learn(Socket socket,ushort sequence)
        {
            await LocalEntryTests.Send(socket,29,Convert.FromHexString("00010A00000101"),sequence);
            Check.Bytes(Convert.FromHexString("01000300030001010A00010001"),(await LocalEntryTests.ReadExpected(socket,1,29,sequence)).Body);
            learnedSnapshot=(await LocalEntryTests.ReadExpected(socket,0,19,sequence)).Body;
        }
        static async Task Reset(Socket socket,byte[] body,byte[] expected,ushort sequence)
        {
            await LocalEntryTests.Send(socket,483,body,sequence);
            var snapshot=await LocalEntryTests.ReadExpected(socket,0,19,sequence);
            if(expected[0]==1)AssertSkills(snapshot.Body,13,3);
            Check.Bytes(expected,(await LocalEntryTests.ReadExpected(socket,1,483,sequence)).Body);
        }
        static async Task LobbyBarrier(Socket socket,ushort sequence)
        {await Barrier(socket,sequence);await LocalEntryTests.ReadExpected(socket,0,2,sequence);}
    }
}
