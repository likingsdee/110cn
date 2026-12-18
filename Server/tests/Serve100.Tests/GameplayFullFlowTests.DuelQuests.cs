using System.Buffers.Binary;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class GameplayFullFlowTests
{
    private static async Task DuelQuestProjection()
    {
        await using var f=await Fixture.CreateMySql(duelChannels:true);ushort id;
        using(var town=await f.Open())
        {
            await LocalEntryTests.List(town);id=await LocalEntryTests.Create(town,"DUELQUEST",2);
            await SelectTown(f,town,id,3);
            await LocalEntryTests.Send(town,31,Convert.FromHexString("1F00490C"),6);
            Check.Bytes(Convert.FromHexString("01490C0100000000"),(await LocalEntryTests.ReadExpected(town,1,31,6)).Body);
            await QuestProjection(town,6,FirstQuest,1,false);
        }
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        // Only the isolated test database: retain a genuinely accepted task while
        // raising the character to the native duel-channel admission level.
        Check.Equal(1,await f.ExecuteMySqlAsync("UPDATE local_entry_characters SET level=100 WHERE id=@id",("@id",id)));
        string saved=await f.ReadCharacterFactsAsync(),items=await f.ReadItemFactsAsync();
        foreach(var (channel,bootstrap) in new[]{(251,(ushort)120),(252,(ushort)143)})
        {
            using var duel=await f.Open(channel);
            await LocalEntryTests.Send(duel,4,[0,0],2);await LocalEntryTests.ReadExpected(duel,1,4,2);
            await LocalEntryTests.ReadExpected(duel,0,1378,2);
            await LocalEntryTests.Send(duel,bootstrap,bootstrap==120?[]:Convert.FromHexString("002400000001"),3);
            // Queue a second sync as a barrier: the missing projection fails on
            // its ACK immediately instead of waiting for a socket timeout.
            await LocalEntryTests.Send(duel,120,[],4);
            await LocalEntryTests.ReadExpected(duel,1,bootstrap,3);var initial=await Until(duel,3,41);
            Check.Equal((byte)10,initial.Single(p=>p.Opcode==24).Body[0]);
            await QuestProjection(duel,3,FirstQuest,1,false);
            await LocalEntryTests.ReadExpected(duel,0,376,3);
            await LocalEntryTests.ReadExpected(duel,0,19,3);
            Check.True(f.Character.Gameplay.DuelSkills is not null);
            if(channel==251)saved=await f.ReadCharacterFactsAsync(); // One-time build copy, not a quest mutation.
            await LocalEntryTests.ReadExpected(duel,1,120,4);
            Check.Equal((byte)1,(await LocalEntryTests.ReadExpected(duel,0,2,4)).Body[0]);
            Check.Equal(LocalEntryPhase.Selected,f.Account.Phase);
            Check.True(f.Owner.Snapshot.Get<LocalChannelState>()!.Ready);
            Check.True(f.Character.Gameplay.Quests.Active.ContainsKey(FirstQuest));
            // A visible task must not open the town mutation path in a duel.
            await LocalEntryTests.Send(duel,32,Id(FirstQuest),5);
            Check.Bytes([0,7,0],(await LocalEntryTests.ReadExpected(duel,1,32,5)).Body);
            await LocalEntryTests.Send(duel,143,Convert.FromHexString("002400000001"),6);
            await LocalEntryTests.ReadExpected(duel,1,143,6);
            Check.Equal((byte)1,(await LocalEntryTests.ReadExpected(duel,0,2,6)).Body[0]);
            await LocalEntryTests.Send(duel,3,[1],7);await LocalEntryTests.ReadExpected(duel,1,3,7);
            Check.Equal(saved,await f.ReadCharacterFactsAsync());Check.Equal(items,await f.ReadItemFactsAsync());
            duel.Dispose();await Check.Eventually(()=>f.Server.ActiveConnections==0);
        }
        using var returned=await f.Open();await LocalEntryTests.List(returned);
        var restored=await SelectTown(f,returned,id,8);var active=restored.Single(p=>p.Opcode==561).Body;
        Check.Equal(1U,BinaryPrimitives.ReadUInt32LittleEndian(active));
        Check.Equal(FirstQuest,BinaryPrimitives.ReadUInt16LittleEndian(active.AsSpan(4)));
        Check.Equal(1U,BinaryPrimitives.ReadUInt32LittleEndian(active.AsSpan(6)));
        Check.Equal(saved,await f.ReadCharacterFactsAsync());Check.Equal(items,await f.ReadItemFactsAsync());
    }
}
