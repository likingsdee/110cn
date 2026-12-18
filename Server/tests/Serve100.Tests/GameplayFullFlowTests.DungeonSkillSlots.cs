using Serve100.Game;

namespace Serve100.Tests;

internal static partial class GameplayFullFlowTests
{
    private static async Task DungeonSkillSlotsTcp()
    {
        await using var f=await Fixture.CreateMySql(skillCatalog:new LocalGameplayRulesTests.SlotSkillsCatalog());
        using var socket=await f.Open();await LocalEntryTests.List(socket);
        ushort id=await LocalEntryTests.Create(socket,"DUNSLOTS",2);await SelectTown(f,socket,id,3);
        await Entrance(f,socket,6);await Enter(f,socket,id,8);
        var run=f.Run;var before=f.Character.Gameplay;string items=await f.ReadItemFactsAsync();
        string durable=await f.ReadCharacterFactsAsync();long revision=f.Character.Revision;
        // A real MySQL failure must neither acknowledge a move nor publish it.
        await f.ExecuteMySqlAsync("CREATE TRIGGER synthetic_dungeon_slot_failure BEFORE UPDATE ON local_entry_characters FOR EACH ROW BEGIN IF NEW.gameplay_json<>OLD.gameplay_json THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic dungeon slot failure'; END IF; END");
        await Send([0,8,14,255,255,255,255,0,212,24,138,224],[0,7,0],12);
        Check.Equal(durable,await f.ReadCharacterFactsAsync());Check.Equal(revision,f.Character.Revision);
        await f.ExecuteMySqlAsync("DROP TRIGGER synthetic_dungeon_slot_failure");
        await Send([0,8,14,255,255,255,255,0,212,24,138,224],[1,0,8,14],14);
        Check.Equal((ushort)14,f.Character.Gameplay.Skills.Single(s=>s.Id==10).Slot);
        await Send([255,14,2,255,255,255,255,0,212,24,138,224],[1,255,14,2],16);
        Check.True(f.Character.Gameplay.Skills.SequenceEqual(new LocalLearnedSkill[]{new(10,2,2),new(11,1,14),new(12,1,102)}));
        Check.True(LocalItemRules.SameProfile(before with {Skills=f.Character.Gameplay.Skills},f.Character.Gameplay));
        Check.Equal(items,await f.ReadItemFactsAsync());Check.Equal(run,f.Run);Check.True(!f.Run.DungeonCleared);
        durable=await f.ReadCharacterFactsAsync();revision=f.Character.Revision;
        await Send([0,102,12,255,255,255,255,0,212,24,138,224],[0,7,0],18);
        Check.Equal(durable,await f.ReadCharacterFactsAsync());Check.Equal(revision,f.Character.Revision);
        string saved=await f.ReadFactsAsync("SELECT stats_json,gameplay_json,gold,coin,(SELECT r.receipts_json FROM local_character_receipts r WHERE r.character_id=local_entry_characters.id),state FROM local_entry_characters");
        socket.Dispose();await Check.Eventually(()=>f.Server.ActiveConnections==0);
        using var reconnected=await f.Open();await LocalEntryTests.List(reconnected);
        var restored=await SelectTown(f,reconnected,id,22);
        // NOTI19 after reconnect contains both display trees with the saved
        // positions and the original skill levels, SP and TP.
        string tree="080D10001A060802100A18021A06080E100B18011A060866100C1801";
        Check.Bytes(Convert.FromHexString("3E0000000813121C"+tree+"121C"+tree),restored.Single(p=>p.Opcode==19).Body);
        // Disconnecting from a dungeon performs its ordinary return save and
        // advances revision; the saved skills and other durable values persist.
        Check.Equal(saved,await f.ReadFactsAsync("SELECT stats_json,gameplay_json,gold,coin,(SELECT r.receipts_json FROM local_character_receipts r WHERE r.character_id=local_entry_characters.id),state FROM local_entry_characters"));
        Check.Equal(items,await f.ReadItemFactsAsync());
        Check.Equal(before.Progression,f.Character.Gameplay.Progression);
        Check.Equal(LocalDungeonPhase.Idle,f.Run.Phase);await Barrier(reconnected,26);
        async Task Send(byte[] request,byte[] ack,ushort seq)
        {
            await LocalEntryTests.Send(socket,28,request,seq);
            Check.Bytes(ack,(await LocalEntryTests.ReadExpected(socket,1,28,seq)).Body);
            // The next packet must be the barrier ACK, with no NOTI19 rebuild
            // that would invalidate the client's just-swapped skill pointers.
            await Barrier(socket,checked((ushort)(seq+1)));Check.Equal(run,f.Run);
        }
    }
}
