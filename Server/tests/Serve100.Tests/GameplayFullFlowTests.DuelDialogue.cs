using System.Buffers.Binary;
using System.Net.Sockets;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class GameplayFullFlowTests
{
    private static async Task DuelQuestDialogue()
    {
        var aisha=LocalQuestCatalog.Parse(2670,LocalGameplayRulesTests.MeetNpc) with
            {Data=[157],MinimumLevel=50,MaximumLevel=100,GoldAward=55};
        var sizki=aisha with {Id=2671,Data=[323],Required=[[2670]]};
        var unrelated=aisha with {Id=3100};
        var catalog=new LocalGameplayRulesTests.QuestCatalog(aisha,sizki,unrelated);
        await using var f=await Fixture.CreateMySql(duelChannels:true,questCatalog:catalog);ushort id;
        using(var seed=await f.Open())
        {
            await LocalEntryTests.List(seed);id=await LocalEntryTests.Create(seed,"DUELNPC",2);
            await SelectTown(f,seed,id,3);
        }
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        await f.ExecuteMySqlAsync("UPDATE local_entry_characters SET level=50");
        using(var town=await f.Open())
        {
            await LocalEntryTests.List(town);await SelectTown(f,town,id,3);
            await LocalEntryTests.Send(town,31,Id(2670),6);await LocalEntryTests.ReadExpected(town,1,31,6);await Tasks(town,6,1);
            await Refuse(town,33,Convert.FromHexString("21006E0A0000"),7);
        }
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        using(var free=await f.Open(251))
        {
            await Lobby(free);await Refuse(free,33,Convert.FromHexString("21006E0A0000"),7);
        }
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        using var duel=await f.Open(252);await Lobby(duel);
        var point=LocalTownRules.Point(f.Character);var channel=f.Owner.Snapshot.Get<LocalChannelState>()!;
        // Scene eligibility uses the channel projection, never a forged saved
        // town or a permissive Selected phase. All these execute the real gate.
        var executor=new LocalQuestsExecutor(f.AssetsStore,catalog,new LocalGameplayRulesTests.ProgressionCatalog(),_=>null,new FoundationExecutor());
        async Task RejectState(IModuleState state)
        {
            string before=await f.ReadCharacterFactsAsync();var snapshot=f.Owner.Snapshot;
            var changed=snapshot with {Modules=snapshot.Modules!.SetItem(state.GetType(),state)};
            var effect=await executor.ExecuteAsync(new LocalQuestTriggerCommand(2670,0,0),new(f.Account.OwnerGuid,changed),f.Token);
            Check.True(effect.Prepared is null);Check.Equal(LocalGameplayStatus.Rejected,((LocalGameplayOutcome)effect.Outcome!).Result);
            Check.Equal(before,await f.ReadCharacterFactsAsync());
        }
        await RejectState(channel with {Ready=false});
        await RejectState(channel with {Position=channel.Position! with {Area=4}});
        await RejectState(channel with {Position=channel.Position! with {Town=38}});
        await RejectState(f.Account with {Phase=LocalEntryPhase.TownReady});
        await RejectState(LocalArcadeState.Empty with {Closed=false});
        Check.True(LocalQuestDuelDialogue.Supported(sizki));
        Check.True(LocalQuestDuelDialogue.Supported(sizki with {Id=2675}));
        Check.True(!LocalQuestDuelDialogue.Supported(aisha with {Data=[323]}));
        Check.True(!LocalQuestDuelDialogue.Supported(unrelated));
        Check.True(LocalQuestDuelDialogue.AtNpc(sizki,channel with {Position=channel.Position! with {Area=4}}));
        Check.True(!LocalQuestDuelDialogue.AtNpc(sizki,channel));
        await Refuse(duel,31,Id(3100),8);
        await Refuse(duel,32,Id(2670),9);
        await Refuse(duel,33,Convert.FromHexString("21006E0A0100"),10);
        await Refuse(duel,34,Convert.FromHexString("22006E0AFFFF0100FFFF"),11);
        // The scene initialization's native accept callback remains ACK-only.
        await LocalEntryTests.Send(duel,31,Id(2670),12);await LocalEntryTests.ReadExpected(duel,1,31,12);
        await LocalEntryTests.Send(duel,31,Id(2670),13);await DuelBarrier(14);
        await f.ExecuteMySqlAsync("CREATE TRIGGER fail_dialogue BEFORE UPDATE ON local_entry_characters FOR EACH ROW BEGIN IF NEW.gameplay_json<>OLD.gameplay_json THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='dialogue rollback'; END IF; END");
        await Refuse(duel,33,Convert.FromHexString("21006E0A0000"),15);
        await f.ExecuteMySqlAsync("DROP TRIGGER fail_dialogue");
        await LocalEntryTests.Send(duel,33,Convert.FromHexString("21006E0A0000"),16);
        Check.Bytes(Convert.FromHexString("016E0A00000000"),(await LocalEntryTests.ReadExpected(duel,1,33,16)).Body);await Tasks(duel,16,0);
        string progressed=await f.ReadCharacterFactsAsync();
        await LocalEntryTests.Send(duel,33,Convert.FromHexString("21006E0A0000"),17);await DuelBarrier(18);
        Check.Equal(progressed,await f.ReadCharacterFactsAsync());
        await f.ExecuteMySqlAsync("CREATE TRIGGER fail_reward BEFORE INSERT ON local_character_receipt_appends FOR EACH ROW BEGIN IF OCTET_LENGTH(NEW.receipts_json)>2 THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='reward rollback'; END IF; END");
        await Refuse(duel,34,Convert.FromHexString("22006E0AFFFF0100FFFF"),19);
        await f.ExecuteMySqlAsync("DROP TRIGGER fail_reward");
        await Claim(20);string committed=await f.ReadCharacterFactsAsync(),items=await f.ReadItemFactsAsync();
        Check.Equal(55L,f.Assets.Gold);Check.Equal(250UL,f.Character.Gameplay.Progression.Experience);
        Check.Equal(point,LocalTownRules.Point(f.Character));Check.Equal(channel,f.Owner.Snapshot.Get<LocalChannelState>()!);
        Check.Equal(LocalEntryPhase.Selected,f.Account.Phase);
        await Claim(21);Check.Equal(committed,await f.ReadCharacterFactsAsync());Check.Equal(items,await f.ReadItemFactsAsync());
        Check.Equal(1,f.Assets.Receipts.Keys.Count(k=>k=="quest:2670"));
        // The next dialogue may be accepted before walking to its NPC, but
        // cannot be confirmed in Aisha's area.
        await LocalEntryTests.Send(duel,31,Id(2671),22);await LocalEntryTests.ReadExpected(duel,1,31,22);
        foreach(ushort opcode in new ushort[]{561,21,356})await LocalEntryTests.ReadExpected(duel,0,opcode,opcode==356?(ushort)0:(ushort)22);
        await Refuse(duel,33,Convert.FromHexString("21006F0A0000"),23);
        var old=new CommandContext(f.Account.OwnerGuid,f.Owner.Snapshot);
        duel.Dispose();await Check.Eventually(()=>f.Server.ActiveConnections==0);
        using var returned=await f.Open();await LocalEntryTests.List(returned);
        await SelectTown(f,returned,id,25,new Dictionary<ushort,byte>{{2670,1}},55);
        Check.Equal(1,f.Character.Gameplay.Quests.Cleared[2670]);Check.True(f.Character.Gameplay.Quests.Active.ContainsKey(2671));
        Check.Equal(55L,f.Assets.Gold);Check.Equal(point,LocalTownRules.Point(f.Character));
        var expired=await executor.ExecuteAsync(new LocalQuestCompleteCommand(2670),old,f.Token);
        Check.True(expired.Prepared is null);Check.Equal(LocalGameplayStatus.LeaseLost,((LocalGameplayOutcome)expired.Outcome!).Result);

        async Task Lobby(Socket socket)
        {
            await LocalEntryTests.Send(socket,4,[0,0],2);await LocalEntryTests.ReadExpected(socket,1,4,2);await LocalEntryTests.ReadExpected(socket,0,1378,2);
            await Refuse(socket,33,Convert.FromHexString("21006E0A0000"),3);
            await LocalEntryTests.Send(socket,120,[],4);await LocalEntryTests.ReadExpected(socket,1,120,4);await Until(socket,4,41);await Tasks(socket,4,1);
            await LocalEntryTests.ReadExpected(socket,0,376,4);
            await LocalEntryTests.ReadExpected(socket,0,19,4);
        }
        async Task Refuse(Socket socket,ushort op,byte[] body,ushort sequence)
        {
            string before=await f.ReadCharacterFactsAsync();await LocalEntryTests.Send(socket,op,body,sequence);
            Check.Bytes([0,7,0],(await LocalEntryTests.ReadExpected(socket,1,op,sequence)).Body);Check.Equal(before,await f.ReadCharacterFactsAsync());
        }
        async Task Tasks(Socket socket,ushort sequence,uint? remaining)
        {
            var active=(await LocalEntryTests.ReadExpected(socket,0,561,sequence)).Body;
            Check.Equal(remaining.HasValue?1U:0U,BinaryPrimitives.ReadUInt32LittleEndian(active));
            if(remaining.HasValue){Check.Equal((ushort)2670,BinaryPrimitives.ReadUInt16LittleEndian(active.AsSpan(4)));Check.Equal(remaining.Value,BinaryPrimitives.ReadUInt32LittleEndian(active.AsSpan(6)));}
            var available=Available((await LocalEntryTests.ReadExpected(socket,0,21,sequence)).Body);
            Check.Equal(!remaining.HasValue,available.Contains(2671));
            AssertCleared(await LocalEntryTests.ReadExpected(socket,0,356,0),false,remaining.HasValue?null:new Dictionary<ushort,byte>{{2670,1}});
        }
        async Task DuelBarrier(ushort sequence)
        {await Barrier(duel,sequence);await LocalEntryTests.ReadExpected(duel,0,2,sequence);}
        async Task Claim(ushort sequence)
        {
            await LocalEntryTests.Send(duel,34,Convert.FromHexString("22006E0AFFFF0100FFFF"),sequence);
            Check.Bytes(Convert.FromHexString("016E0A00FA000000000000"),(await LocalEntryTests.ReadExpected(duel,1,34,sequence)).Body);
            await Tasks(duel,sequence,null);
            foreach(ushort opcode in new ushort[]{19,2,13,14,53,413,13})
            {var packet=await LocalEntryTests.ReadExpected(duel,0,opcode,sequence);if(opcode==413)Check.Bytes(new byte[13],packet.Body);}
        }
    }
}
