using System.Collections.Immutable;
using MySqlConnector;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

// Synthetic templates and isolated MySQL schemas; no resource archive or player data is read.
internal static class CommonInventoryTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Common45 frozen permission stack compatibility capacity and signed quantity policy",Rules);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Common45 shared account CAS complete combined bag debit reward and committed recovery",SharedTransaction);
        yield return("Common45 abandoned cancelled and SQL fault prepared writes roll back both containers",Rollback);
        yield return("Common45 owner cancellation and uncertain commit retain original error and recover durable facts",OwnerBoundary);
    }
    private static LocalItemTemplate Common=>new(498,LocalItemKind.Stackable,121,176,ushort.MaxValue,100,0,1,ushort.MaxValue,new string('A',64))
        {AccountCommonInventory=true};
    private static LocalItemTemplate Bag=>Common with {TemplateId=499,AccountCommonInventory=false};
    private static LocalItemAsset Item(LocalItemTemplate template,uint count,ushort slot=0)=>new(Guid.NewGuid(),template,count,
        template.AccountCommonInventory?(byte)45:(byte)0,template.AccountCommonInventory?slot:template.FirstBagSlot,new(0,0),new byte[119].ToImmutableArray(),[]);
    private static LocalAccountSnapshot Account()
    {
        var character=new LocalCharacter(1,0,"Synthetic",0,100,1,0,new(ImmutableDictionary<string,long>.Empty),135,0,454,207,5,0,new string('A',64));
        return new("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character);
    }
    private static LocalAssetsSnapshot Assets(LocalAccountSnapshot account,params LocalItemAsset[] items)=>new(account.OwnerGuid,account.Epoch,
        account.Selected!.Id,account.Selected.Revision,[]){Items=items.ToImmutableArray(),AccountRevision=account.AssetRevision};
    private static Task Rules()
    {
        var account=Account();var before=Assets(account,Item(Common,98));
        var next=LocalAssetsRules.PlanGrant(account,before,new LocalAssetGrant(Common,5,new(0,0)));
        Check.Equal((uint)100,next.Items.Single(i=>i.Slot==0).Count);Check.Equal((uint)3,next.Items.Single(i=>i.Slot==1).Count);
        Check.Equal(before.Items[0].InstanceId,next.Items.Single(i=>i.Slot==0).InstanceId);
        Check.True(next.Items.All(i=>i.Location==45),"Common grant escaped native45");
        foreach(var template in new[]{Common with {Kind=LocalItemKind.Weapon},Common with {FateCollection=true}})
            Check.True(!LocalItemRules.ValidTemplate(template),"Invalid common permission accepted");
        foreach(var row in new[]{before.Items[0] with {Location=0,Slot=121},before.Items[0] with {Location=12},before.Items[0] with {Slot=50},before.Items[0] with {Count=0}})
            Check.Throws<InvalidDataException>(()=>LocalItemRules.Validate(row,before));
        var big=Common with {StackLimit=uint.MaxValue};var cap=Assets(account,Item(big,int.MaxValue));
        var extra=LocalAssetsRules.PlanGrant(account,cap,new LocalAssetGrant(big,1,new(0,0)));
        Check.Equal((uint)int.MaxValue,extra.Items.Single(i=>i.Slot==0).Count);Check.Equal((uint)1,extra.Items.Single(i=>i.Slot==1).Count);
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.PlanGrant(account,cap,new LocalAssetGrant(big,(uint)int.MaxValue+1,new(0,0))));
        Check.Throws<InvalidDataException>(()=>LocalItemRules.Validate(cap.Items[0] with {Count=(uint)int.MaxValue+1},cap));
        var full=Assets(account,Enumerable.Range(0,50).Select(i=>Item(Common,100,(ushort)i)).ToArray());
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.PlanGrant(account,full,new LocalAssetGrant(Common,1,new(0,0))));
        var raw=new byte[119];raw[51]=23;
        foreach(var incompatible in new[]{before.Items[0] with {Attributes=new(1,0)},before.Items[0] with {Raw119=raw.ToImmutableArray()},before.Items[0] with {Detail=[1]}})
        {
            var state=Assets(account,incompatible);var granted=LocalAssetsRules.PlanGrant(account,state,new LocalAssetGrant(Common,1,new(0,0)));
            Check.Equal(2,granted.Items.Length);Check.True(LocalItemRules.Same(incompatible,granted.Items.Single(i=>i.InstanceId==incompatible.InstanceId)),"Incompatible common stack rewritten");
        }
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(account,before,new(1,45,0,498,1,0,121,0,0,uint.MaxValue,0,0)));
        return Task.CompletedTask;
    }
    private static async Task<long> Scalar(MySqlConnection db,string sql)
    {
        using var command=db.CreateCommand();command.CommandText=sql;
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }
    private static async Task Sql(MySqlConnection db,string sql)
    {
        using var command=db.CreateCommand();command.CommandText=sql;await command.ExecuteNonQueryAsync();
    }
    private static async Task<LocalAccountSnapshot> Seed(MySqlStateStore store)
    {
        LocalAccountSnapshot account;
        using(var write=await store.PrepareLoginAsync(Guid.NewGuid(),default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){write.Commit();account=write.Proposed;}
        for(int i=0;i<2;i++)using(var write=await store.PrepareCreateAsync(account,"Common"+(char)('A'+i),new(0,new(ImmutableDictionary<string,long>.Empty),new string('A',64)),1,default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Selected=account.Characters[0],Phase=LocalEntryPhase.TownReady},false,default)){write.Commit();account=write.Proposed;}
        return account;
    }
    private static async Task<(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets)> Write(MySqlStateStore store,LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAssetsSnapshot next)
    {
        using var write=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,next,default);
        Check.True(LocalAssetsRules.MatchesMaterialization(before,next,write.ProposedAssets),"Prepared Common45 differs from plan");
        write.Commit();return(write.ProposedAccount,write.ProposedAssets);
    }
    private static async Task SharedTransaction()
    {
        await using var database=await MySqlTestDatabase.CreateAsync();
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        var store=new MySqlStateStore(lease);var account=await Seed(store);var before=await store.ReadAssetsAsync(account,default);
        var seeded=await Write(store,account,before,LocalAssetsRules.PlanGrant(account,before,new LocalAssetGrant(Bag,4,new(0,0))));account=seeded.Account;before=seeded.Assets;
        var bag=before.Items.Single();var planned=LocalAssetsRules.PlanChange(account,before,[new(bag.InstanceId,1,bag)],[new(Common,7,new(0,0))],new(),new("common:combined","bag:1","shared:7"));
        var committed=await Write(store,account,before,planned);var stale=account;account=committed.Account;before=committed.Assets;
        Check.Equal(1L,account.AssetRevision);Check.Equal((uint)3,before.Items.Single(i=>i.Location==0).Count);
        var common=before.Items.Single(i=>i.Location==45);Check.True(common.InstanceId!=Guid.Empty,"Common45 UID was not committed");
        Check.Equal(common.InstanceId,before.Receipts["common:combined"].Grants.Single().InstanceId);
        await using(var db=await database.Factory.OpenAsync(default))
        {
            Check.Equal(1L,await Scalar(db,"SELECT COUNT(*) FROM local_item_assets WHERE location=45 AND character_id IS NULL"));
            Check.Equal(1L,await Scalar(db,"SELECT asset_revision FROM local_entry_accounts"));
        }
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var rejected=await store.PrepareGameplayChangeAsync(stale,seeded.Assets,stale.Selected!,planned,default);});
        foreach(var forged in new[]{common with {Location=0,Slot=122},common with {Template=common.Template with {AccountCommonInventory=false},Location=0,Slot=122},common with {InstanceId=bag.InstanceId}})
            await Check.ThrowsAsync<InvalidDataException>(async()=>{using var rejected=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,before with {Items=before.Items.Where(i=>i.Location!=45).Append(forged).ToImmutableArray()},default);});
        // Commit has no reply path here. A replacement owner must restore exactly the persisted shared UID/count.
        var old=account;using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
        using(var select=await store.PrepareSaveAsync(account,account with {Selected=account.Characters[1],Phase=LocalEntryPhase.TownReady},false,default)){select.Commit();account=select.Proposed;}
        var second=await store.ReadAssetsAsync(account,default);Check.True(LocalItemRules.Same(common,second.Items.Single()),"Other role did not read shared Common45");
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>await store.ReadAssetsAsync(old,default));
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var rejected=await store.PrepareGameplayChangeAsync(old,before,old.Selected!,before,default);});
        var updated=await Write(store,account,second,LocalAssetsRules.PlanGrant(account,second,new LocalAssetGrant(Common,2,new(0,0))));
        Check.Equal(2L,updated.Account.AssetRevision);Check.Equal(common.InstanceId,updated.Assets.Items.Single().InstanceId);Check.Equal((uint)9,updated.Assets.Items.Single().Count);
        var debit=await Write(store,updated.Account,updated.Assets,LocalAssetsRules.Consume(updated.Account,updated.Assets,new LocalAssetDebit(common.InstanceId,1,updated.Assets.Items.Single())));
        Check.Equal(3L,debit.Account.AssetRevision);Check.Equal(common.InstanceId,debit.Assets.Items.Single().InstanceId);Check.Equal((uint)8,debit.Assets.Items.Single().Count);
    }
    private static async Task Rollback()
    {
        await using var database=await MySqlTestDatabase.CreateAsync();
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        var store=new MySqlStateStore(lease);var account=await Seed(store);var before=await store.ReadAssetsAsync(account,default);
        var seed=await Write(store,account,before,LocalAssetsRules.PlanGrant(account,before,new LocalAssetGrant(Bag,2,new(0,0))));account=seed.Account;before=seed.Assets;
        var bag=before.Items.Single();var next=LocalAssetsRules.PlanChange(account,before,[new(bag.InstanceId,1,bag)],[new(Common,5,new(0,0))],new(3),new("common:rollback","bag:1","common:5"));
        using(var abandoned=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,next,default))
            Check.Equal(before.AccountRevision+1,abandoned.ProposedAssets.AccountRevision);
        Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(account,default)),"Abandoned prepare changed shared or bag state");
        using(var cts=new CancellationTokenSource())
        {
            // Pre-cancel reaches the real store token and must leave the joint plan uncommitted.
            cts.Cancel();await Check.ThrowsAsync<OperationCanceledException>(async()=>{using var write=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,next,cts.Token);});
        }
        await using var db=await database.Factory.OpenAsync(default);
        await Sql(db,"""
            CREATE TRIGGER fail_common BEFORE INSERT ON local_item_assets FOR EACH ROW
            BEGIN IF NEW.location=45 THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='common SQL fault'; END IF; END
            """);
        await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var write=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,next,default);});
        Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(account,default)),"SQL fault leaked bag debit shared grant wallet or receipt");
        Check.Equal(0L,await Scalar(db,"SELECT asset_revision FROM local_entry_accounts"));
        Check.Equal(1L,await Scalar(db,"SELECT revision FROM local_entry_characters WHERE id=1"));
        await Sql(db,"DROP TRIGGER fail_common");

        await using var held=await db.BeginTransactionAsync();
        using(var rowLock=db.CreateCommand())
        {
            rowLock.Transaction=held;rowLock.CommandText="SELECT epoch FROM local_entry_accounts WHERE account='local' FOR UPDATE";
            Check.Equal(account.Epoch,Convert.ToInt64(await rowLock.ExecuteScalarAsync()));
        }
        using(var noChangeDeadline=new CancellationTokenSource(TimeSpan.FromSeconds(5)))
        using(var unchanged=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,before,noChangeDeadline.Token))
        {Check.Equal(before.Revision,unchanged.ProposedAssets.Revision);unchanged.Commit();}
        // A real changed plan must wait for that same account row. The lock
        // stays held through cancellation, then the exact plan can be retried.
        using(var blockedDeadline=new CancellationTokenSource(TimeSpan.FromSeconds(2)))
            await Check.ThrowsAsync<OperationCanceledException>(async()=>
            {using var blocked=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,next,blockedDeadline.Token);});
        await held.RollbackAsync();
        Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(account,default)));
        var retried=await Write(store,account,before,next);
        Check.Equal(1L,retried.Account.AssetRevision);
        Check.Equal(5U,retried.Assets.Items.Single(row=>row.Location==45).Count);
    }
    private sealed record Bootstrap : SessionCommand;
    private sealed record CombinedGrant : SessionCommand;
    private sealed class CommonCommitFault : InvalidOperationException;
    private sealed class OwnerExecutor(MySqlStateStore store,int mode) : ICommandExecutor
    {
        public TaskCompletionSource Prepared {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int CommitCalls,DisposeCalls;
        public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            if(command is Bootstrap)
            {
                LocalAccountSnapshot account;
                using(var login=await store.PrepareLoginAsync(context.SessionId,token)){login.Commit();account=login.Proposed;}
                using(var select=await store.PrepareSaveAsync(account,account with {Selected=account.Characters[0],Phase=LocalEntryPhase.TownReady},false,token)){select.Commit();account=select.Proposed;}
                var assets=await store.ReadAssetsAsync(account,token);
                return new("CommonBootstrap",new LocalAssetsOutcome(LocalAssetsStatus.Projected,account,assets,Apply:true,ApplyAccount:true));
            }
            var before=context.Snapshot.Get<LocalAssetsSnapshot>()!;var owner=context.Snapshot.Get<LocalAccountSnapshot>()!;
            var bag=before.Items.Single(i=>i.Location==0);
            var next=LocalAssetsRules.PlanChange(owner,before,[new(bag.InstanceId,1,bag)],[new(Common,5,new(0,0))],new(),new("common:owner","bag:1","common:5"));
            var write=await store.PrepareGameplayChangeAsync(owner,before,owner.Selected!,next,token);
            try
            {
                var effect=new OwnerPrepared(this,write,mode);Prepared.TrySetResult();
                // Deliberately noncooperative late return exercises the owner's final commit guard.
                if(mode==0)await Release.Task.WaitAsync(TimeSpan.FromSeconds(10));
                return new("CommonOwner",Prepared:effect);
            }
            catch{write.Dispose();throw;}
        }
    }
    private sealed class OwnerPrepared(OwnerExecutor owner,IPreparedLocalAssetsWrite write,int mode) : IPreparedCommandEffect
    {
        private int _disposed;
        public CommandEffect Success {get;}=new("CommonOwner",new LocalAssetsOutcome(LocalAssetsStatus.Moved,write.ProposedAccount,write.ProposedAssets,Apply:true,ApplyAccount:true));
        public CommandEffect? Commit()
        {
            owner.CommitCalls++;
            if(mode==1)throw new CommonCommitFault();
            write.Commit();if(mode==2)throw new CommonCommitFault();return null;
        }
        public void Dispose(){if(Interlocked.Exchange(ref _disposed,1)==0){owner.DisposeCalls++;write.Dispose();}}
    }
    private static async Task OwnerBoundary()
    {
        foreach(int mode in new[]{0,1,2})
        {
            await using var database=await MySqlTestDatabase.CreateAsync();
            await using var lease=await MySqlLocalEntryTests.Activate(database);
            var store=new MySqlStateStore(lease);var account=await Seed(store);var before=await store.ReadAssetsAsync(account,default);
            _=await Write(store,account,before,LocalAssetsRules.PlanGrant(account,before,new LocalAssetGrant(Bag,2,new(0,0))));
            var executor=new OwnerExecutor(store,mode);await using var session=new GameSession(1,executor);
            await session.SubmitAsync(new Bootstrap());var snapshot=session.Snapshot;var owner=snapshot.Get<LocalAccountSnapshot>()!;var assets=snapshot.Get<LocalAssetsSnapshot>()!;
            var pending=session.SubmitAsync(new CombinedGrant());
            if(mode==0)
            {
                try{await executor.Prepared.Task.WaitAsync(TimeSpan.FromSeconds(10));session.Cancel();}
                finally{executor.Release.TrySetResult();}
                await Check.ThrowsAsync<OperationCanceledException>(async()=>await pending);
            }
            else
            {
                Exception? original=null;try{await pending;}catch(Exception ex){original=ex;}
                Check.True(original is CommonCommitFault,"Uncertain Common45 COMMIT lost original exception");
                Check.True(ReferenceEquals(original,session.UncertainCommit!.Cause),"Uncertain commit evidence differs");
            }
            await session.Completion.WaitAsync(TimeSpan.FromSeconds(10));Check.Equal(mode==0?0:1,executor.CommitCalls);Check.Equal(1,executor.DisposeCalls);
            Check.True(LocalItemRules.SameAssets(assets,session.Snapshot.Get<LocalAssetsSnapshot>()!),"Cancelled/uncertain owner published assets");
            Check.Equal(owner.AssetRevision,session.Snapshot.Get<LocalAccountSnapshot>()!.AssetRevision);
            await using(var db=await database.Factory.OpenAsync(default))
            {
                Check.Equal(mode==2?1L:0L,await Scalar(db,"SELECT asset_revision FROM local_entry_accounts"));
                Check.Equal(mode==2?1L:2L,await Scalar(db,"SELECT count FROM local_item_assets WHERE location=0"));
                Check.Equal(mode==2?5L:0L,await Scalar(db,"SELECT COALESCE(SUM(count),0) FROM local_item_assets WHERE location=45"));
            }
            var cold=new MySqlStateStore(lease);
            LocalAccountSnapshot recovered;
            using(var login=await cold.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();recovered=login.Proposed;}
            using(var select=await cold.PrepareSaveAsync(recovered,recovered with {Selected=recovered.Characters[1],Phase=LocalEntryPhase.TownReady},false,default)){select.Commit();recovered=select.Proposed;}
            var restored=await cold.ReadAssetsAsync(recovered,default);Check.Equal(mode==2?1:0,restored.Items.Length);
            if(mode==2){Check.Equal((uint)5,restored.Items.Single().Count);Check.True(restored.Items.Single().InstanceId!=Guid.Empty,"Committed shared UID lost on reconnect");}
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var released=await cold.PrepareLoginAsync(Guid.NewGuid(),deadline.Token);
            Check.Equal(2,released.Proposed.Characters.Length);
        }
    }
}
