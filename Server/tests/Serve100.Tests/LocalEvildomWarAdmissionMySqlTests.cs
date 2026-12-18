using System.Collections.Immutable;
using System.Reflection;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class LocalEvildomWarAdmissionMySqlTests
{
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Evildom MySQL admission commits five strict one or four real member modes and cold reads complete shared limits",Commit);
        yield return("Evildom MySQL admission discards cancels and rolls back a late SQL failure for the entire group",Rollback);
        yield return("Evildom MySQL admission fences last member owner epoch revision and complete source asset conflicts",Conflicts);
        yield return("Evildom MySQL admission rejects forged partial groups and arbitrary character or asset plans before writing",InvalidPlans);
        yield return("Evildom MySQL admission preserves original unknown COMMIT and reads only actual durable entry facts",UnknownCommit);
        yield return("Evildom MySQL maintenance reset rolls back or commits one append and admits a new challenge without rewriting history",ResetAllowance);
        yield return("Evildom MySQL unlimited admissions preserve bounded and reset history while charging every fresh challenge",UnlimitedAdmissions);
    }
    private static async Task Commit()
    {
        foreach(ushort id in new ushort[]{0,1,2,4,6})
        {
            await using var f=await Fixture.Create();var members=f.Plan(id);
            using var write=await f.Store.PrepareAdmissionAsync(members,f.Token);
            Check.Equal(id is 0 or 1?4:1,write.ProposedMembers.Length);
            for(int i=0;i<members.Length;i++)
            {
                var source=members[i];var actual=write.ProposedMembers[i];
                Check.Equal(LocalEntryPhase.Selected,actual.Account.Phase);Check.Equal((ushort)70,actual.Account.Selected!.Gameplay.Progression.Fatigue);
                Check.Equal(source.Before.Revision+1,actual.Assets.Revision);Check.Equal(3,actual.Assets.Receipts.Count);
                Check.Equal(source.Expected.Account,actual.Account.Account);
                LocalEvildomWarAdmissionRules.ValidateCommitted(actual.Account,actual.Assets,source.Context,source.Mode);
            }
            write.Commit();
            var cold=new MySqlStateStore(f.Lease);
            for(int i=0;i<members.Length;i++)
            {
                var proposed=write.ProposedMembers[i];var actual=await cold.ReadSocialParticipantAsync(proposed.Account,f.Token);
                Check.True(LocalAssetsRules.SameAccountFacts(proposed.Account,actual.Account));Check.True(LocalItemRules.SameAssets(proposed.Assets,actual.Assets!));
                var counts=LocalEvildomWarAdmissionRules.Read(actual.Assets!,LocalEvildomWarAdmissionTests.Now);
                Check.Equal((byte)0,counts.DailyRemaining);Check.Equal((byte)0,counts.WeeklyRemaining);
                LocalEvildomWarAdmissionRules.ValidateCommitted(actual.Account,actual.Assets!,members[i].Context,members[i].Mode);
            }
            string before=await f.Facts();
            await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var stale=await f.Store.PrepareAdmissionAsync(members,f.Token);});
            Check.Equal(before,await f.Facts());
        }
    }
    private static async Task Rollback()
    {
        await using var f=await Fixture.Create();var members=f.Plan();string before=await f.Facts();
        using(var abandoned=await f.Store.PrepareAdmissionAsync(members,f.Token)){}
        Check.Equal(before,await f.Facts());
        await f.Sql($"CREATE TRIGGER fail_evildom_last BEFORE UPDATE ON local_entry_characters FOR EACH ROW BEGIN IF OLD.id={members[^1].Expected.Selected!.Id} THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='evildom rollback'; END IF; END");
        try
        {
            await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var failed=await f.Store.PrepareAdmissionAsync(members,f.Token);});
            Check.Equal(before,await f.Facts());
        }
        finally{await f.Sql("DROP TRIGGER fail_evildom_last");}
        using(var cancellation=CancellationTokenSource.CreateLinkedTokenSource(f.Token))
        using(var prepared=await f.Store.PrepareAdmissionAsync(members,cancellation.Token))
        {cancellation.Cancel();Check.Throws<OperationCanceledException>(()=>prepared.Commit());}
        Check.Equal(before,await f.Facts());
        using(var cancellation=CancellationTokenSource.CreateLinkedTokenSource(f.Token))
        {cancellation.Cancel();await Check.ThrowsAsync<OperationCanceledException>(async()=>{using var canceled=await f.Store.PrepareAdmissionAsync(members,cancellation.Token);});}
        Check.Equal(before,await f.Facts());
    }
    private static async Task Conflicts()
    {
        await using var f=await Fixture.Create();var members=f.Plan();var last=members[^1];
        foreach(var (change,restore) in new[]{
            ($"UPDATE local_entry_accounts SET epoch=epoch+1 WHERE account='{last.Expected.Account}'",$"UPDATE local_entry_accounts SET epoch={last.Expected.Epoch} WHERE account='{last.Expected.Account}'"),
            ($"UPDATE local_entry_accounts SET owner='11111111111111111111111111111111' WHERE account='{last.Expected.Account}'",$"UPDATE local_entry_accounts SET owner='{last.Expected.OwnerGuid:N}' WHERE account='{last.Expected.Account}'"),
            ($"UPDATE local_entry_characters SET revision=revision+1 WHERE id={last.Expected.Selected!.Id}",$"UPDATE local_entry_characters SET revision={last.Before.Revision} WHERE id={last.Expected.Selected!.Id}"),
            ($"UPDATE local_entry_accounts SET asset_revision=asset_revision+1 WHERE account='{last.Expected.Account}'",$"UPDATE local_entry_accounts SET asset_revision={last.Before.AccountRevision} WHERE account='{last.Expected.Account}'"),
            ($"UPDATE local_entry_accounts SET phase={(int)LocalEntryPhase.TownReady} WHERE account='{last.Expected.Account}'",$"UPDATE local_entry_accounts SET phase={(int)LocalEntryPhase.Selected} WHERE account='{last.Expected.Account}'"),
            ($"UPDATE local_entry_characters SET gold=gold+1 WHERE id={last.Expected.Selected!.Id}",$"UPDATE local_entry_characters SET gold=gold-1 WHERE id={last.Expected.Selected!.Id}")})
        {
            await f.Sql(change);string before=await f.Facts();
            await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var stale=await f.Store.PrepareAdmissionAsync(members,f.Token);});
            Check.Equal(before,await f.Facts());await f.Sql(restore);
        }
    }
    private static async Task InvalidPlans()
    {
        await using var f=await Fixture.Create();var members=f.Plan();var first=members[0];var last=members[^1];
        string before=await f.Facts();
        foreach(var invalid in new[]{ImmutableArray<LocalEvildomWarAdmissionMember>.Empty,ImmutableArray.Create(first),members.Add(first),members.SetItem(3,first),
            members.SetItem(3,last with {Context=last.Context with {ChallengeId=Guid.NewGuid()}}),
            members.SetItem(3,last with {Context=last.Context with {PartyVersion=2}}),
            members.SetItem(3,last with {Context=last.Context with {Members=last.Context.Members.Reverse().ToImmutableArray()}}),
            members.SetItem(3,last with {Plan=last.Plan with {Assets=last.Plan.Assets with {Gold=1}}}),
            members.SetItem(3,last with {Plan=last.Plan with {Character=last.Plan.Character with {Level=99}}}),
            members.SetItem(3,last with {Plan=last.Plan with {Assets=last.Plan.Assets with {Receipts=last.Before.Receipts}}})})
        {
            await Check.ThrowsAsync<InvalidDataException>(async()=>{using var rejected=await f.Store.PrepareAdmissionAsync(invalid,f.Token);});
            Check.Equal(before,await f.Facts());
        }
        // Ordinary shared costs must keep their existing town and debit-only contract.
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var ordinary=await f.Store.PreparePartyDungeonAsync(members.Select(m=>new LocalPartyDungeonMemberCommit(m.Expected,m.Before,m.Plan.Character,m.Plan.Assets)).ToImmutableArray(),f.Token);});
        Check.Equal(before,await f.Facts());
    }
    private static async Task UnknownCommit()
    {
        await using var f=await Fixture.Create();var members=f.Plan();using var prepared=await f.Store.PrepareAdmissionAsync(members,f.Token);
        var transaction=(MySqlWriteTransaction)prepared.GetType().GetFields(BindingFlags.Instance|BindingFlags.NonPublic)
            .Single(field=>field.FieldType==typeof(MySqlWriteTransaction)).GetValue(prepared)!;
        transaction.Transaction.Commit();Exception? observed=null;
        try{prepared.Commit();}catch(Exception error){observed=error;}
        Check.True(observed is not null&&observed is not LocalEntryPersistenceException);
        var original=typeof(MySqlWriteTransaction).GetField("_commitFailure",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(transaction);
        Check.True(ReferenceEquals(original,observed));prepared.Dispose();
        var cold=new MySqlStateStore(f.Lease);
        for(int i=0;i<members.Length;i++)
        {
            var saved=await cold.ReadSocialParticipantAsync(prepared.ProposedMembers[i].Account,f.Token);
            Check.True(LocalItemRules.SameAssets(prepared.ProposedMembers[i].Assets,saved.Assets!));
            LocalEvildomWarAdmissionRules.ValidateCommitted(saved.Account,saved.Assets!,members[i].Context,members[i].Mode);
        }
    }
    private static async Task ResetAllowance()
    {
        await using var f=await Fixture.Create();var members=f.Plan(6);
        using var entry=await f.Store.PrepareAdmissionAsync(members,f.Token);entry.Commit();
        var saved=entry.ProposedMembers[0];var before=saved.Assets;var op=Guid.NewGuid();
        var receipt=LocalEvildomWarAdmissionRules.PlanReset(before,op,LocalEvildomWarAdmissionTests.Now,"User requested reset");
        var next=before with {Receipts=before.Receipts.Add(receipt.Key,receipt with {Revision=0})};
        string facts=await f.Facts();
        using(var rolled=await f.Store.PrepareGameplayChangeAsync(saved.Account,before,saved.Account.Selected!,next,f.Token)){}
        Check.Equal(facts,await f.Facts());
        using var write=await f.Store.PrepareGameplayChangeAsync(saved.Account,before,saved.Account.Selected!,next,f.Token);
        write.Commit();var cold=await new MySqlStateStore(f.Lease).ReadSocialParticipantAsync(write.ProposedAccount,f.Token);
        var counts=LocalEvildomWarAdmissionRules.Read(cold.Assets!,LocalEvildomWarAdmissionTests.Now);
        Check.Equal((byte)1,counts.DailyRemaining);Check.Equal((byte)1,counts.WeeklyRemaining);
        Check.True(LocalItemRules.SameProfile(saved.Account.Selected!.Gameplay,cold.Account.Selected!.Gameplay));
        Check.Equal(before.Gold,cold.Assets!.Gold);Check.Equal(before.Coin,cold.Assets.Coin);
        foreach(var old in before.Receipts)Check.True(LocalItemRules.SameReceipt(old.Value,cold.Assets.Receipts[old.Key]));
        Check.Throws<InvalidDataException>(()=>LocalEvildomWarAdmissionRules.PlanReset(cold.Assets,op,LocalEvildomWarAdmissionTests.Now,"User requested reset"));
        var context=members[0].Context with {ChallengeId=Guid.NewGuid()};var mode=members[0].Mode;
        var plan=LocalEvildomWarAdmissionRules.Plan(cold.Account,cold.Assets,context,mode,LocalEvildomWarAdmissionTests.Now);
        using var second=await f.Store.PrepareAdmissionAsync([new(cold.Account,cold.Assets,context,mode,plan)],f.Token);second.Commit();
        var final=await new MySqlStateStore(f.Lease).ReadSocialParticipantAsync(second.ProposedMembers[0].Account,f.Token);
        Check.Equal((byte)0,LocalEvildomWarAdmissionRules.Read(final.Assets!,LocalEvildomWarAdmissionTests.Now).WeeklyRemaining);
        LocalEvildomWarAdmissionRules.ValidateCommitted(final.Account,final.Assets!,members[0].Context,mode);
    }
    private static async Task UnlimitedAdmissions()
    {
        await using var f=await Fixture.Create();var initial=f.Plan(6);
        using var bounded=await f.Store.PrepareAdmissionAsync(initial,f.Token);bounded.Commit();
        var first=bounded.ProposedMembers[0];var operation=Guid.NewGuid();
        var receipt=LocalEvildomWarAdmissionRules.PlanReset(first.Assets,operation,LocalEvildomWarAdmissionTests.Now,"Mixed policy integration");
        var resetAssets=first.Assets with {Receipts=first.Assets.Receipts.Add(receipt.Key,receipt with {Revision=0})};
        using var reset=await f.Store.PrepareGameplayChangeAsync(first.Account,first.Assets,first.Account.Selected!,resetAssets,f.Token);
        reset.Commit();var current=await new MySqlStateStore(f.Lease).ReadSocialParticipantAsync(reset.ProposedAccount,f.Token);
        var history=current.Assets!.Receipts;
        var mode=initial[0].Mode with {Rules=initial[0].Mode.Rules with {UnlimitedChallenges=true}};
        for(int i=0;i<2;i++)
        {
            var context=initial[0].Context with {ChallengeId=Guid.NewGuid()};
            var plan=LocalEvildomWarAdmissionRules.Plan(current.Account,current.Assets!,context,mode,LocalEvildomWarAdmissionTests.Now);
            Check.Equal(LocalEvildomWarAdmissionRules.UnlimitedPolicy,plan.Receipt.Policy);
            using var write=await f.Store.PrepareAdmissionAsync([new(current.Account,current.Assets!,context,mode,plan)],f.Token);
            write.Commit();current=await new MySqlStateStore(f.Lease).ReadSocialParticipantAsync(write.ProposedMembers[0].Account,f.Token);
            var counts=LocalEvildomWarAdmissionRules.Read(current.Assets!,LocalEvildomWarAdmissionTests.Now,true);
            Check.Equal((byte)1,counts.DailyRemaining);Check.Equal((byte)1,counts.WeeklyRemaining);
            foreach(var old in history)Check.True(LocalItemRules.SameReceipt(old.Value,current.Assets!.Receipts[old.Key]));
        }
        Check.Equal((ushort)10,current.Account.Selected!.Gameplay.Progression.Fatigue);
        Check.Throws<InvalidDataException>(()=>LocalEvildomWarAdmissionRules.Plan(current.Account,current.Assets!,
            initial[0].Context with {ChallengeId=Guid.NewGuid()},mode,LocalEvildomWarAdmissionTests.Now));
        LocalEvildomWarAdmissionRules.ValidateCommitted(current.Account,current.Assets!,initial[0].Context,initial[0].Mode);
    }
    internal sealed class Fixture(MySqlTestDatabase database,MySqlWriteLease lease,MySqlStateStore store,
        CancellationTokenSource deadline,ImmutableArray<LocalSocialParticipant> members):IAsyncDisposable
    {
        public MySqlStateStore Store=>store;
        public MySqlWriteLease Lease=>lease;
        public CancellationToken Token=>deadline.Token;
        public static async Task<Fixture> Create()
        {
            var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(90));var token=deadline.Token;
            var database=await MySqlTestDatabase.CreateAsync(token);MySqlWriteLease? lease=null;
            try
            {
                lease=await MySqlLocalEntryTests.Activate(database);var store=new MySqlStateStore(lease);
                var members=ImmutableArray.CreateBuilder<LocalSocialParticipant>(4);
                for(int index=1;index<=4;index++)
                {
                    LocalAccountSnapshot account;
                    using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),$"cloud:{index}",token)){login.Commit();account=login.Proposed;}
                    using(var list=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,token)){list.Commit();account=list.Proposed;}
                    using(var create=await store.PrepareCreateAsync(account,$"EvildomMember{index}",new(0,new(ImmutableDictionary<string,long>.Empty),new string('A',64)),1,token)){create.Commit();account=create.Proposed;}
                    using(var select=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,token)){select.Commit();account=select.Proposed;}
                    var assets=await store.ReadAssetsAsync(account,token);
                    var character=account.Selected! with {Level=100,Gameplay=account.Selected.Gameplay with {Initialized=true,Progression=account.Selected.Gameplay.Progression with {Fatigue=100,FatigueDay=20261113,Hp=100,Mp=100}}};
                    using(var seed=await store.PrepareGameplayChangeAsync(account,assets,character,assets,token)){seed.Commit();account=seed.ProposedAccount;}
                    using(var selected=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.Selected},false,token)){selected.Commit();account=selected.Proposed;}
                    members.Add(new(account,await store.ReadAssetsAsync(account,token)));
                }
                return new(database,lease,store,deadline,members.MoveToImmutable());
            }
            catch{if(lease is not null)await lease.DisposeAsync();await database.DisposeAsync();deadline.Dispose();throw;}
        }
        public ImmutableArray<LocalEvildomWarAdmissionMember> Plan(ushort id=0)
        {
            var mode=LocalEvildomWarAdmissionTests.Mode(id);var selected=members.Take(mode.MemberCount).Reverse().ToImmutableArray();
            var identities=selected.Select((m,i)=>new LocalEvildomWarAdmissionPartyMember(m.Account.Account,m.Account.OwnerGuid,m.Account.Epoch,m.Account.Selected!.Id,i+1)).ToImmutableArray();
            var common=LocalEvildomWarAdmissionTests.Context(selected[0].Account,mode,identities);
            return selected.Select((m,i)=>{var context=common with {SelectionGeneration=i+1};return new LocalEvildomWarAdmissionMember(m.Account,m.Assets!,context,mode,
                LocalEvildomWarAdmissionRules.Plan(m.Account,m.Assets!,context,mode,LocalEvildomWarAdmissionTests.Now));}).ToImmutableArray();
        }
        public async Task Sql(string sql)
        {await using var db=await database.Factory.OpenAsync(Token);using var command=db.CreateCommand();command.CommandText=sql;await command.ExecuteNonQueryAsync(Token);}
        public async Task<string> Facts()
        {
            await using var db=await database.Factory.OpenAsync(Token);using var command=db.CreateCommand();
            command.CommandText="SELECT CONCAT(account,':',HEX(owner),':',epoch,':',phase,':',asset_revision) FROM local_entry_accounts ORDER BY account; SELECT CONCAT(id,':',revision,':',gold,':',HEX(gameplay_json)) FROM local_entry_characters ORDER BY id; SELECT CONCAT(character_id,':',HEX(receipts_json)) FROM local_character_receipts ORDER BY character_id; SELECT CONCAT(character_id,':',append_no,':',HEX(receipts_json)) FROM local_character_receipt_appends ORDER BY character_id,append_no";
            await using var reader=await command.ExecuteReaderAsync(Token);var rows=new List<string>();
            do{while(await reader.ReadAsync(Token))rows.Add(reader.IsDBNull(0)?"<NULL>":reader.GetValue(0) is byte[] raw?Convert.ToHexString(raw):reader.GetString(0));}while(await reader.NextResultAsync(Token));return string.Join("\n",rows);
        }
        public async ValueTask DisposeAsync()
        {try{await lease.DisposeAsync();}finally{try{await database.DisposeAsync();}finally{deadline.Dispose();}}}
    }
}
