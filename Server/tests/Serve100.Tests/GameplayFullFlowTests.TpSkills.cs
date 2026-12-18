
namespace Serve100.Tests;

internal static partial class GameplayFullFlowTests
{
    private static async Task TpSkillsTcp()
    {
        await using var f=await Fixture.CreateMySql(initialTp:3,skillCatalog:new LocalGameplayRulesTests.TpSkillsCatalog());
        using var socket=await f.Open();await LocalEntryTests.List(socket);
        ushort id=await LocalEntryTests.Create(socket,"TPLEARN",2);
        await SelectTown(f,socket,id,3);await Barrier(socket,5);
        string original=await f.ReadCharacterFactsAsync();
        await f.ExecuteMySqlAsync("CREATE TRIGGER fail_tp BEFORE UPDATE ON local_entry_characters FOR EACH ROW BEGIN IF NEW.gameplay_json<>OLD.gameplay_json THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic TP failure'; END IF; END");
        await SendLearn(6);Check.Bytes([0,7,0],(await LocalEntryTests.ReadExpected(socket,1,29,6)).Body);await Barrier(socket,7);
        Check.Equal(original,await f.ReadCharacterFactsAsync());
        await f.ExecuteMySqlAsync("DROP TRIGGER fail_tp");
        await SendLearn(8);
        // 13 SP - 10; 3 TP - (1+2). New active slot0 and passive slot102.
        Check.Bytes(Convert.FromHexString("01000300000002000A000100661400020001"),(await LocalEntryTests.ReadExpected(socket,1,29,8)).Body);
        await LocalEntryTests.ReadExpected(socket,0,19,8);await Barrier(socket,9);
        Check.Equal((ushort)0,f.Character.Gameplay.Progression.Tp);string learned=await f.ReadCharacterFactsAsync();
        await LocalEntryTests.Send(socket,29,Convert.FromHexString("00011400000100"),10);
        Check.Bytes([0,18,0],(await LocalEntryTests.ReadExpected(socket,1,29,10)).Body);await Barrier(socket,11);
        Check.Equal(learned,await f.ReadCharacterFactsAsync());
        socket.Dispose();await Check.Eventually(()=>f.Server.ActiveConnections==0);
        using var reconnect=await f.Open();await LocalEntryTests.List(reconnect);await SelectTown(f,reconnect,id,12);await Barrier(reconnect,14);
        Check.Equal(learned,await f.ReadCharacterFactsAsync());
        Check.Equal((byte)2,f.Character.Gameplay.Skills.Single(s=>s.Id==20).Level);
        await LocalEntryTests.Send(reconnect,483,[0,1],15);
        await LocalEntryTests.ReadExpected(reconnect,0,19,15);
        Check.Bytes([1,0,1],(await LocalEntryTests.ReadExpected(reconnect,1,483,15)).Body);await Barrier(reconnect,16);
        Check.Equal((ushort)13,f.Character.Gameplay.Progression.Sp);Check.Equal((ushort)3,f.Character.Gameplay.Progression.Tp);
        Check.True(f.Character.Gameplay.Skills.IsEmpty);
        var revision=f.Character.Revision;
        await LocalEntryTests.Send(reconnect,483,[0,1],17);
        await LocalEntryTests.ReadExpected(reconnect,0,19,17);await LocalEntryTests.ReadExpected(reconnect,1,483,17);await Barrier(reconnect,18);
        Check.Equal(revision,f.Character.Revision);Check.Equal((ushort)3,f.Character.Gameplay.Progression.Tp);

        Task SendLearn(ushort seq)=>LocalEntryTests.Send(socket,29,Convert.FromHexString("00020A0000011400000201"),seq);
    }
}
