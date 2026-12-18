using Serve100.Game;
using Serve100.Host;
using System.Net.Sockets;

namespace Serve100.Tests;

internal static partial class GameplayFullFlowTests
{
    // C331 saves the complete desired command list. Wire rows are
    // U16 skill id + U8 key count + key codes; ACK is class1/331 with
    // body 0x01 + the normalized committed list (0x01 0x00 when empty).
    private static async Task SkillCommandsTcp()
    {
        await using var f=await Fixture.CreateMySql(skillCatalog:new LocalGameplayRulesTests.SlotSkillsCatalog());
        ushort id;
        byte[] Row10=Convert.FromHexString("0A0003080808"),Row11=Convert.FromHexString("0B00020303");
        byte[] one=Convert.FromHexString("010A0003080808");
        byte[] two=Convert.FromHexString("020A00030808080B00020303");
        byte[] Ack(params byte[][] rows)=>new byte[]{1,(byte)rows.Length}.Concat(rows.SelectMany(row=>row)).ToArray();
        using(var socket=await f.Open())
        {
            await LocalEntryTests.List(socket);id=await LocalEntryTests.Create(socket,"CMDWIRE",2);
            await SelectTown(f,socket,id,3);
            Check.True(f.Character.Gameplay.Skills.Any(s=>s.Id==10)&&f.Character.Gameplay.Skills.Any(s=>s.Id==11));
            // A full-list save commits exactly the listed rows and ACKs that list.
            await SaveCommands(socket,5,one,Ack(Row10));
            Check.Equal(1,f.Character.Gameplay.SkillCommands!.Count);
            Check.True(f.Character.Gameplay.SkillCommands[10].SequenceEqual(new byte[]{8,8,8}));
            // Repeating the committed list is a no-write replay with the same ACK.
            string facts=await f.ReadCharacterFactsAsync();long revision=f.Character.Revision;
            await SaveCommands(socket,7,one,Ack(Row10));
            Check.Equal(facts,await f.ReadCharacterFactsAsync());Check.Equal(revision,f.Character.Revision);
            // Replacing the list drops skills absent from the new request.
            await SaveCommands(socket,9,two,Ack(Row10,Row11));
            Check.Equal(2,f.Character.Gameplay.SkillCommands!.Count);
            // Duplicate skill ids are rejected with the failure byte only; the
            // committed profile and its revision stay unchanged (retryable).
            byte[] duplicate=Convert.FromHexString("020A00030808080A00020909");
            string duplicateFacts=await f.ReadCharacterFactsAsync();long duplicateRevision=f.Character.Revision;
            await SaveCommands(socket,11,duplicate,[0]);
            Check.Equal(duplicateFacts,await f.ReadCharacterFactsAsync());Check.Equal(duplicateRevision,f.Character.Revision);
            Check.Equal(2,f.Character.Gameplay.SkillCommands!.Count);
            // Unlearned skills are refused the same way.
            await SaveCommands(socket,13,Convert.FromHexString("01630003030303"),[0]);
            Check.Equal(2,f.Character.Gameplay.SkillCommands!.Count);
            // A failed persistence commits nothing, keeps the ACK refused, and an
            // identical retry after removing the fault succeeds with the same list.
            await f.ExecuteMySqlAsync("CREATE TRIGGER skill_command_failure BEFORE UPDATE ON local_entry_characters FOR EACH ROW BEGIN IF NEW.gameplay_json<>OLD.gameplay_json THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='skill command failure'; END IF; END");
            await SaveCommands(socket,15,one,[0]);
            Check.Equal(2,f.Character.Gameplay.SkillCommands!.Count);
            Check.Equal(duplicateFacts,await f.ReadCharacterFactsAsync());Check.Equal(duplicateRevision,f.Character.Revision);
            await f.ExecuteMySqlAsync("DROP TRIGGER skill_command_failure");
            await SaveCommands(socket,17,one,Ack(Row10));
            Check.Equal(1,f.Character.Gameplay.SkillCommands!.Count);
            // N19 carries the committed codes on both ordinary skill pages, while
            // the duel projection keeps the duel pages free of ordinary commands.
            string ordinaryTree=Convert.ToHexString(LocalSkillsModule.SkillsBody(LocalSkillBuilds.Display(f.Character,false))).ToUpperInvariant();
            Check.Equal(2,ordinaryTree.Split("2203").Length-1);
            string duelTree=Convert.ToHexString(LocalSkillsModule.SkillsBody(LocalSkillBuilds.Display(f.Character,true))).ToUpperInvariant();
            Check.True(!duelTree.Contains("2203",StringComparison.Ordinal));
            // Empty-key rows normalize out of the committed list (delete one id).
            await SaveCommands(socket,19,Convert.FromHexString("020A00030808080B0000"),Ack(Row10));
            Check.True(!f.Character.Gameplay.SkillCommands!.ContainsKey(11));
            await Barrier(socket,21);
        }
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        // Relogin: both native skill pages of N19 carry the committed key codes;
        // there is no separate login C331 replay frame.
        using(var socket=await f.Open())
        {
            await LocalEntryTests.List(socket);
            var packets=await SelectTown(f,socket,id,30);
            string tree=Convert.ToHexString(packets.Single(p=>p.Opcode==19).Body).ToUpperInvariant();
            Check.Equal(2,tree.Split("1A0B0808100A18022203080808").Length-1);
            // The empty list clears every custom command and ACKs 0x01 0x00.
            await SaveCommands(socket,32,new byte[]{0},Ack());
            Check.Equal(0,f.Character.Gameplay.SkillCommands!.Count);
            // Repeating the clear is an Unchanged ACK, not a second write.
            string clearedFacts=await f.ReadCharacterFactsAsync();
            await SaveCommands(socket,34,new byte[]{0},Ack());
            Check.Equal(clearedFacts,await f.ReadCharacterFactsAsync());
            await Barrier(socket,36);
        }
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        // With no committed custom commands the N19 rows keep the original
        // three-field layout (no extra int list) on both pages.
        using(var socket=await f.Open())
        {
            await LocalEntryTests.List(socket);
            var packets=await SelectTown(f,socket,id,40);
            string tree=Convert.ToHexString(packets.Single(p=>p.Opcode==19).Body);
            Check.True(!tree.Contains("2203",StringComparison.OrdinalIgnoreCase));
        }
    }
    private static async Task SaveCommands(Socket socket,ushort sequence,byte[] request,byte[] expected)
    {
        await LocalEntryTests.Send(socket,331,request,sequence);
        Check.Bytes(expected,(await LocalEntryTests.ReadExpected(socket,1,331,sequence)).Body);
    }
}