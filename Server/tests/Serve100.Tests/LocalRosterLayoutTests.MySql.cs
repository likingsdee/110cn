using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class LocalRosterLayoutTests
{
    private static async Task Persistence()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(60));var token=deadline.Token;
        await using var fixture=await MySqlTestDatabase.CreateAsync(token);
        await using var lease=await MySqlLocalEntryTests.Activate(fixture);
        var store=new MySqlStateStore(lease);var layouts=(ILocalRosterLayoutStore)store;
        var account=await MySqlLocalEntryTests.Roster(store,Guid.NewGuid());
        var templates=new LocalEntryTests.SyntheticTemplates();var template=templates.Get(0)!;
        foreach(string name in new[]{"排序甲乙","排序丙丁","排序戊己","排序庚辛"})
            account=MySqlLocalEntryTests.Commit(await store.PrepareCreateAsync(account,name,template,100,token));
        var drag=new LocalRosterLayoutCommand(0,1,0,3,0,1);
        using(await layouts.PrepareRosterLayoutAsync(account,drag,token)){}
        var saved=await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,token);
        Check.True(saved.Characters.All(c=>c.Revision==0&&c.Gameplay.RosterPosition is null));
        await MySqlCounterTests.ExecuteAsync(fixture.Factory,"""
            CREATE TRIGGER fail_roster BEFORE UPDATE ON local_entry_characters FOR EACH ROW
            BEGIN IF NEW.id=2 THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='test roster rollback'; END IF; END
            """,token);
        await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var rejected=await layouts.PrepareRosterLayoutAsync(account,drag,token);});
        await MySqlCounterTests.ExecuteAsync(fixture.Factory,"DROP TRIGGER fail_roster",token);
        saved=await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,token);
        Check.True(saved.Characters.All(c=>c.Revision==0&&c.Gameplay.RosterPosition is null),"Mid-batch failure must leave every character unchanged");
        account=MySqlLocalEntryTests.Commit(await layouts.PrepareRosterLayoutAsync(account,drag,token));
        Check.True(account.Characters.Select(c=>c.Id).SequenceEqual(new ushort[]{1,2,3,4}));
        // Repeating an already effective directional placement is a pure read.
        // Hold the account writer independently: an unnecessary write admission
        // would wait on this row and miss the bounded cancellation deadline.
        await using(var blocked=await fixture.Factory.OpenAsync(token))
        await using(var transaction=await blocked.BeginTransactionAsync(token))
        {
            using var lockRow=blocked.CreateCommand();lockRow.Transaction=transaction;
            lockRow.CommandText="SELECT account FROM local_entry_accounts WHERE account='local' FOR UPDATE";
            _=await lockRow.ExecuteScalarAsync(token);
            using var readDeadline=CancellationTokenSource.CreateLinkedTokenSource(token);readDeadline.CancelAfter(TimeSpan.FromSeconds(3));
            using var unchanged=await layouts.PrepareRosterLayoutAsync(account,drag,readDeadline.Token);unchanged.Commit();
            Check.True(unchanged.Proposed.Characters.Select(c=>c.Revision).SequenceEqual(account.Characters.Select(c=>c.Revision)));
            await transaction.RollbackAsync(token);
        }
        saved=await new MySqlStateStore(lease).ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,token);
        Check.True(saved.Characters.Select(c=>c.Id).SequenceEqual(new ushort[]{4,2,3,1}));
        account=MySqlLocalEntryTests.Commit(await layouts.PrepareRosterLayoutAsync(account,new(0,0,0,1,1,2),token));
        Check.Equal((ushort)2,account.Characters[1].Id);
        // The next drag and C4 still use the original N2 total-row mapping.
        account=MySqlLocalEntryTests.Commit(await layouts.PrepareRosterLayoutAsync(account,new(0,0,1,2,1,3),token));
        var executor=new LocalEntryExecutor(store,templates);
        CommandContext Context(LocalAccountSnapshot state)=>new(state.OwnerGuid,new(true,0,null,
            ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),state)));
        var selected=await executor.ExecuteAsync(new LocalSelectCommand(1),Context(account),token);
        using(var prepared=selected.Prepared??throw new InvalidOperationException("Selection was not prepared"))
        {
            Check.True(prepared.Commit() is null);
            var outcome=(LocalEntryOutcome)prepared.Success.Outcome!;Check.Equal((ushort)2,outcome.State.Selected!.Id);
            var back=await executor.ExecuteAsync(new LocalReturnCommand(),Context(outcome.State),token);
            using var returned=back.Prepared??throw new InvalidOperationException("Return was not prepared");Check.True(returned.Commit() is null);
            saved=((LocalEntryOutcome)returned.Success.Outcome!).State;
        }
        Check.True(saved.Characters.Select(c=>c.Id).SequenceEqual(new ushort[]{4,3,1,2}),"Returning to N2 uses saved order");
        // Model a still-visible old N2 mapping, then rename its row1 after DB
        // reads have already adopted the saved order. Unknown roots survive.
        await MySqlCounterTests.ExecuteAsync(fixture.Factory,"""
            UPDATE local_entry_characters SET gameplay_json=JSON_SET(CONVERT(gameplay_json USING utf8mb4),
                '$.CharacterRename',JSON_OBJECT('PendingSource',2660698,'GrantedAt',1,'NextAllowedAt',0,'LastChangedAt',0),
                '$.FutureRosterOpaque',JSON_OBJECT('value',17)),revision=revision+1 WHERE id=2
            """,token);
        account=LocalRosterLayoutRules.Align(await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,token),account.Characters);
        var renamed=MySqlLocalEntryTests.Commit(await store.PrepareCharacterRenameAsync(account,new(20,1,account.Characters[1].Name,"布局改名",1),100,token));
        Check.Equal("布局改名",renamed.Characters[1].Name);Check.Equal((ushort)2,renamed.Characters[1].Id);
        await using(var db=await fixture.Factory.OpenAsync(token))
        using(var read=db.CreateCommand())
        {
            read.CommandText="SELECT JSON_EXTRACT(CONVERT(gameplay_json USING utf8mb4),'$.FutureRosterOpaque.value') FROM local_entry_characters WHERE id=2";
            Check.Equal("17",Convert.ToString(await read.ExecuteScalarAsync(token))!);
        }
        var list=await executor.ExecuteAsync(new LocalListCommand(),Context(renamed),token);
        using(var prepared=list.Prepared??throw new InvalidOperationException("List was not prepared"))
        {Check.True(prepared.Commit() is null);saved=((LocalEntryOutcome)prepared.Success.Outcome!).State;}
        Check.True(saved.Characters.Select(c=>c.Id).SequenceEqual(new ushort[]{4,3,1,2}));
        await MySqlCounterTests.ExecuteAsync(fixture.Factory,"UPDATE local_entry_characters SET revision=revision+1 WHERE id=4",token);
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var stale=await layouts.PrepareRosterLayoutAsync(saved,new(0,0,0,0,1,4),token);});
        var latest=await store.ReadLocalEntryAsync(saved.OwnerGuid,saved.Epoch,token);
        Check.True(latest.Characters.Select(c=>c.Gameplay.RosterPosition).SequenceEqual(saved.Characters.Select(c=>c.Gameplay.RosterPosition)));
        _=MySqlLocalEntryTests.Commit(await store.PrepareLoginAsync(Guid.NewGuid(),token));
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var stale=await layouts.PrepareRosterLayoutAsync(latest,new(0,0,0,0,1,4),token);});
    }
}
