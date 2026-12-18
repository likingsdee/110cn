using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class MySqlLocalEntryTests
{
    private static async Task PureMotion()
    {
        await using var fixture=await MySqlTestDatabase.CreateAsync();
        await using var lease=await Activate(fixture);var store=new MySqlStateStore(lease);
        var account=await Roster(store,Guid.NewGuid());
        account=Commit(await store.PrepareCreateAsync(account,"MOTION",Template,100,default));
        account=Commit(await store.PrepareSaveAsync(account,account with
            {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,default));
        await using var db=await fixture.Factory.OpenAsync(default);using var sql=db.CreateCommand();
        async Task Execute(string text){sql.CommandText=text;await sql.ExecuteNonQueryAsync();}
        LocalAccountSnapshot Move(LocalAccountSnapshot before)
        {
            var moved=before.Selected! with {X=(ushort)(before.Selected!.X+1),Y=(ushort)(before.Selected.Y+1),WireTail=123,Revision=before.Selected.Revision+1};
            return before with {Selected=moved,Characters=before.Characters.Select(c=>c.Id==moved.Id?moved:c).ToImmutableArray()};
        }
        // Position reports cannot needlessly acquire an account UPDATE or run its triggers.
        await Execute("CREATE TRIGGER no_motion_account_write BEFORE UPDATE ON local_entry_accounts FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='motion rewrote account'");
        using(var discarded=await store.PrepareSaveAsync(account,Move(account),false,default)) { }
        Check.Equal(JsonSerializer.Serialize(account.Selected),JsonSerializer.Serialize((await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default)).Selected));
        var old=account;account=Commit(await store.PrepareSaveAsync(account,Move(account),false,default));
        Check.Equal(JsonSerializer.Serialize(Move(old).Selected),JsonSerializer.Serialize(account.Selected));
        Check.Equal(JsonSerializer.Serialize(account.Selected),JsonSerializer.Serialize((await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default)).Selected));
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>
        {using var stale=await store.PrepareSaveAsync(old,Move(old),false,default);});
        await Execute("CREATE TRIGGER corrupt_motion BEFORE UPDATE ON local_entry_characters FOR EACH ROW SET NEW.x=NEW.x+1");
        await Check.ThrowsAsync<InvalidDataException>(async()=>
        {using var altered=await store.PrepareSaveAsync(account,Move(account),false,default);altered.Commit();});
        await Execute("DROP TRIGGER corrupt_motion");
        Check.Equal(JsonSerializer.Serialize(account.Selected),JsonSerializer.Serialize((await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default)).Selected));
        var renamed=account.Selected! with {Name="FORGED"};
        var forged=account with {Selected=renamed,Characters=account.Characters.Select(c=>c.Id==renamed.Id?renamed:c).ToImmutableArray()};
        await Check.ThrowsAsync<InvalidDataException>(async()=>
        {using var rejected=await store.PrepareSaveAsync(forged,Move(forged),false,default);});
        await Execute("DROP TRIGGER no_motion_account_write");
        // Shared facts remain fenced even when an external edit omits its revision bump.
        await Execute("UPDATE local_entry_accounts SET cera=cera+1 WHERE account='local'");
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>
        {using var stale=await store.PrepareSaveAsync(account,Move(account),false,default);});
        account=await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
        _=Commit(await store.PrepareLoginAsync(Guid.NewGuid(),default));
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>
        {using var stale=await store.PrepareSaveAsync(account,Move(account),false,default);});
    }
}
