using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class WatcherLifecycleTests
{
    private static Task PrionEntry()=>PrionEntry(false);
    private static async Task PrionEntry(bool mysql)
    {
        await using var h=await Harness.Create(mysql);
        await h.Fixture.Save(LocalPrionPotionRules.Activate(h.Account.Selected!,DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
        await h.Fund((h.Stone,54));
        await using var session=new GameSession(8,new FoundationExecutor());
        var frames=new List<ushort>();
        var route=new RouteContext(session,(raw,_)=>{
            frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient).Opcode);
            return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask);
        async Task CheckPresentation(ushort opcode,LocalDungeonOutcome outcome)
        {
            frames.Clear();
            await LocalDungeonFlow.SendAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode,1,false,[],[]),outcome,route,default);
            Check.True(frames.Contains(opcode)&&frames.Contains(2086)&&!frames.Contains(LocalServerNoticePackets.Opcode),
                $"Prion C{opcode} projection: {string.Join(",",frames)}");
        }
        var selector=await h.Commit(new LocalDungeonSelectCommand(0));
        Check.Equal(LocalDungeonStatus.SelectorOpened,selector.Result);
        await CheckPresentation(15,selector);
        string before=await h.Fixture.ReadFactsAsync(),memory=h.Memory();
        var prepared=await h.Entry().ExecuteAsync(Enter(),h.Context(),default);
        Check.True(prepared.Prepared is not null);prepared.Prepared!.Dispose();
        Check.Equal(before,await h.Fixture.ReadFactsAsync());Check.Equal(memory,h.Memory());
        async Task Sql(string sql)
        {
            if(mysql){await h.Fixture.ExecuteMySqlAsync(sql);return;}
            await using var db=new SqliteConnection("Data Source="+h.Fixture.File);await db.OpenAsync();
            using var command=db.CreateCommand();command.CommandText=sql;await command.ExecuteNonQueryAsync();
        }
        await Sql(mysql?"CREATE TRIGGER fail_prion_entry BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='prion entry rollback'"
            :"CREATE TRIGGER fail_prion_entry BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'prion entry rollback'); END");
        try
        {
            try{Check.Equal(LocalDungeonStatus.Rejected,(await h.Commit(Enter())).Result);}
            catch(LocalEntryPersistenceException){}
        }
        finally{await Sql("DROP TRIGGER fail_prion_entry");}
        Check.Equal(before,await h.Fixture.ReadFactsAsync());Check.Equal(memory,h.Memory());
        Check.Equal((byte)5,h.Account.Selected!.Gameplay.PrionPotion!.Remaining);Check.Equal(54u,h.Count(h.Stone.TemplateId));
        ushort fatigue=h.Account.Selected.Gameplay.Progression.Fatigue;
        var entry=await h.Commit(Enter());
        Check.Equal(LocalDungeonStatus.EntryStarted,entry.Result);
        await CheckPresentation(16,entry);
        Check.True(h.Run.Definition!.WatcherReward!.PrionBoost);Check.Equal((byte)4,h.Account.Selected!.Gameplay.PrionPotion!.Remaining);
        Check.Equal(27u,h.Count(h.Stone.TemplateId));Check.Equal((ushort)(fatigue-8),h.Account.Selected.Gameplay.Progression.Fatigue);
        LocalWatcherRules.RequireEntry(h.Assets,h.Run);
        var input=JsonSerializer.Deserialize<LocalWatcherEntryInput>(h.Assets.Receipts[LocalWatcherRules.EntryKey(h.Run.RunId)].Input)!;
        Check.Equal((byte)5,input.Prion!.Before);Check.Equal((byte)4,input.Prion.After);
        Check.Throws<InvalidDataException>(()=>LocalWatcherRules.RequireEntry(h.Assets,h.Run with {PartyMemberCount=2}));
        string committed=await h.Fixture.ReadFactsAsync();int draws=h.Equipment.Calls;
        Check.Equal(LocalDungeonStatus.EntryReplay,(await h.Commit(Enter())).Result);Check.Equal(draws,h.Equipment.Calls);
        Check.Equal(committed,await h.Fixture.ReadFactsAsync());await h.Reconnect();
        Check.Equal((byte)4,h.Account.Selected!.Gameplay.PrionPotion!.Remaining);
    }
}
