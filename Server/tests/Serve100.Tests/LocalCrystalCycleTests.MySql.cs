using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalCrystalCycleTests
{
    internal static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Crystal cycle MySQL prepared rollback exact source host COMMIT N14 no catchup last unit expiry and reconnect",Transaction);
        yield return("Crystal cycle real connection clock commits once and retires owner on failed N14",()=>RuntimeFailure(false));
        yield return("Crystal cycle cancellation-shaped N14 fault retires committed owner without retry",()=>RuntimeFailure(true));
        yield return("Crystal cycle commit expiry and slow prepare commit never bill catchup",SlowAndExpiry);
    }
    private sealed class Harness:ICommandExecutor
    {
        internal ICommandExecutor Inner=new FoundationExecutor();
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is Seed seed?ValueTask.FromResult(new CommandEffect("Seed",new Seeded(seed))):Inner.ExecuteAsync(command,context,token);
    }
    private static async Task Transaction()
    {
        var harness=new Harness();await using var owner=new GameSession(16,harness);
        await using var f=await QuestCinematicTests.Fixture.CreateMySql(owner.Id);var time=new Time();var items=new Items();
        var granted=LocalAssetsRules.PlanGrant(f.Account,f.Assets,LocalCrystalContractRules.Crystals.Select(id=>new LocalAssetGrant(items.Get(id)!,2,new(0,0))).ToArray());
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,granted,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        await f.ExecuteMySqlAsync("INSERT INTO local_account_premium(account,premium_type,expires_at) VALUES('local',97,1800003600)");
        await f.Reconnect(owner.Id);
        var selection=LocalCrystalContractRules.Plan(f.Account,f.Assets,0,0,time.GetUtcNow());
        using(var write=await f.AssetsStore.PrepareCrystalSelectionAsync(f.Account,f.Assets,selection,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var run=Run(f.Account);var clock=new LocalCrystalCycleClock(LocalCrystalCycleRules.Scene(f.Account,run),time.GetTimestamp(),time.GetUtcNow());
        var plan=LocalCrystalCycleRules.Plan(f.Account,f.Assets,run,clock,items,time.GetUtcNow().AddSeconds(30));
        string before=await f.ReadFactsAsync();
        using(var abandoned=await f.AssetsStore.PrepareCrystalCycleAsync(f.Account,f.Assets,plan,items,default)){}
        Check.Equal(before,await f.ReadFactsAsync());Check.Equal(2u,(await f.AssetsStore.ReadAssetsAsync(f.Account,default)).Items.Single(r=>r.Template.TemplateId==3033).Count);
        await Check.ThrowsAsync<InvalidDataException>(async()=>
        {using var forged=await f.AssetsStore.PrepareCrystalCycleAsync(f.Account,f.Assets,plan with {Assets=plan.Assets with {Gold=plan.Assets.Gold+1}},items,default);});
        await f.ExecuteMySqlAsync("CREATE TRIGGER crystal_cycle_failure BEFORE UPDATE ON local_shared_material_assets FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='crystal cycle rollback'");
        await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>
        {using var rejected=await f.AssetsStore.PrepareCrystalCycleAsync(f.Account,f.Assets,plan,items,default);});
        await f.ExecuteMySqlAsync("DROP TRIGGER crystal_cycle_failure");Check.Equal(before,await f.ReadFactsAsync());
        harness.Inner=new LocalPartyDungeonGuardExecutor(new LocalCrystalCycleExecutor(f.AssetsStore,items,new FoundationExecutor(),time));
        await owner.SubmitAsync(new Seed(f.Account,f.Assets,run));
        var frames=new List<WirePacket>();
        var context=new RouteContext(owner,async(raw,token)=>
        {
            var frame=PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient);frames.Add(frame);
            if(frame.Opcode==14)
            {
                var persisted=await f.AssetsStore.ReadAssetsAsync(owner.Snapshot.Get<LocalAccountSnapshot>()!,token);
                Check.True(LocalItemRules.SameAssets(owner.Snapshot.Get<LocalAssetsSnapshot>()!,persisted),"Crystal update preceded the committed balance");
            }
        },(_,_)=>ValueTask.CompletedTask);
        Check.Equal("Started",(await LocalCrystalCycleModule.AdvanceAsync(context,time))!.Status);Check.Equal(0,frames.Count);
        long first=owner.Snapshot.Get<LocalCrystalCycleClock>()!.Timestamp;time.Advance(29999);
        Check.True(await LocalCrystalCycleModule.AdvanceAsync(context,time) is null);Check.Equal(0,frames.Count);
        time.Advance(1);Check.Equal("Consumed",(await LocalCrystalCycleModule.AdvanceAsync(context,time))!.Status);
        Check.Equal(1,frames.Count);Check.Equal((ushort)14,frames[0].Opcode);Check.Equal((byte)0,frames[0].Class);
        Check.Equal(156,frames[0].Body.Length);
        Check.Bytes(new PacketWriter().U8(0).U16(1).U16(363).U32(3033).U32(1).Bytes(),frames[0].Body[..13]);
        Check.Equal(1u,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Items.Single(r=>r.Template.TemplateId==3033).Count);
        Check.Equal("Stale",(await owner.SubmitAsync(new LocalCrystalCycleTickCommand(f.Account.Selected!.Id,first))).Status);
        Check.Equal("Started",(await LocalCrystalCycleModule.AdvanceAsync(context,time))!.Status);
        // A delayed callback consumes once and starts a fresh interval at the observed time.
        time.Advance(300000);Check.Equal("Consumed",(await LocalCrystalCycleModule.AdvanceAsync(context,time))!.Status);
        Check.Equal(2,frames.Count);Check.True(!owner.Snapshot.Get<LocalAssetsSnapshot>()!.Items.Any(r=>r.Template.TemplateId==3033));
        Check.Equal((ushort)14,frames[1].Opcode);Check.Equal(156,frames[1].Body.Length);
        Check.Bytes(new PacketWriter().U8(0).U16(1).U16(363).U32(uint.MaxValue).Bytes(),frames[1].Body[..9]);
        Check.Equal((byte)0,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.CrystalContractSelection);
        Check.True(await LocalCrystalCycleModule.AdvanceAsync(context,time) is null);
        time.Advance(300000);Check.True(await LocalCrystalCycleModule.AdvanceAsync(context,time) is null);Check.Equal(2,frames.Count);
        f.Account=owner.Snapshot.Get<LocalAccountSnapshot>()!;f.Assets=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        foreach(uint other in LocalCrystalContractRules.Crystals.Skip(1))Check.Equal(2u,f.Assets.Items.Single(r=>r.Template.TemplateId==other).Count);
        // Shared PVE proof permits the same personal-only debit, and preserves its shared run.
        selection=LocalCrystalContractRules.Plan(f.Account,f.Assets,0,5,time.GetUtcNow());
        using(var write=await f.AssetsStore.PrepareCrystalSelectionAsync(f.Account,f.Assets,selection,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        run=Run(f.Account) with {SharedPartyGeneration=Guid.NewGuid()};
        await owner.SubmitAsync(new Seed(f.Account,f.Assets,run));
        Check.Equal("Started",(await LocalCrystalCycleModule.AdvanceAsync(context,time))!.Status);time.Advance(30000);
        Check.Equal("Consumed",(await LocalCrystalCycleModule.AdvanceAsync(context,time))!.Status);
        Check.True(ReferenceEquals(run,owner.Snapshot.Get<LocalDungeonState>()));
        Check.Equal("Started",(await LocalCrystalCycleModule.AdvanceAsync(context,time))!.Status);
        time.Advance(3600000);Check.Equal("Stopped",(await LocalCrystalCycleModule.AdvanceAsync(context,time))!.Status);
        Check.Equal((ushort)66,frames[^1].Opcode);Check.Bytes(LocalPremiumPackets.Status(97,0),frames[^1].Body);
        Check.True(frames.All(frame=>frame.Opcode!=889));
        f.Account=owner.Snapshot.Get<LocalAccountSnapshot>()!;f.Assets=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.Equal((byte)5,f.Account.Selected!.Gameplay.CrystalContractSelection);
        await f.Reconnect(Guid.NewGuid());
        var cold=await f.ColdMySqlStoreAsync();var restored=await cold.ReadAssetsAsync(f.Account,default);
        Check.Equal(1u,restored.Items.Single(r=>r.Template.TemplateId==3262).Count);Check.Equal((byte)5,f.Account.Selected!.Gameplay.CrystalContractSelection);
        Check.Equal(1800003600L,f.Account.Premium.CrystalExpiresAt);
    }
    private static async Task RuntimeFailure(bool cancelled)
    {
        var harness=new Harness();await using var owner=new GameSession(16,harness);
        await using var f=await QuestCinematicTests.Fixture.CreateMySql(owner.Id);var time=new Time();var items=new Items();
        var granted=LocalAssetsRules.PlanGrant(f.Account,f.Assets,new LocalAssetGrant(items.Get(3033)!,2,new(0,0)));
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,granted,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        await f.ExecuteMySqlAsync("INSERT INTO local_account_premium(account,premium_type,expires_at) VALUES('local',97,1800003600)");
        await f.Reconnect(owner.Id);var selection=LocalCrystalContractRules.Plan(f.Account,f.Assets,0,0,time.GetUtcNow());
        using(var write=await f.AssetsStore.PrepareCrystalSelectionAsync(f.Account,f.Assets,selection,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        harness.Inner=new LocalCrystalCycleExecutor(f.AssetsStore,items,new FoundationExecutor(),time);
        await owner.SubmitAsync(new Seed(f.Account,f.Assets,Run(f.Account)));
        int sends=0;
        var context=new RouteContext(owner,(raw,_)=>
        {
            Check.Equal((ushort)14,PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient).Opcode);
            Interlocked.Increment(ref sends);
            if(cancelled)throw new OperationCanceledException("Synthetic post-COMMIT N14 cancellation");
            throw new IOException("Synthetic post-COMMIT N14 transport failure");
        },(_,_)=>ValueTask.CompletedTask);
        var lifecycle=new LocalDeathLifecycle(new EmptyLifecycle(),timeProvider:time);
        await lifecycle.OpenedAsync(TransportKind.Game,context,default);
        try
        {
            for(int attempt=0;attempt<40&&owner.Snapshot.Get<LocalCrystalCycleClock>()?.Active!=true;attempt++)await Task.Delay(25);
            Check.True(owner.Snapshot.Get<LocalCrystalCycleClock>()?.Active==true,"Real connection never started the crystal interval");
            Check.Equal(0,sends);time.Advance(30000);
            await owner.Completion.WaitAsync(TimeSpan.FromSeconds(5));Check.True(!owner.Snapshot.Active);Check.Equal(1,sends);
        }
        finally {await lifecycle.ClosedAsync(TransportKind.Game,owner);}
        await f.Reconnect(Guid.NewGuid());var cold=await f.ColdMySqlStoreAsync();var restored=await cold.ReadAssetsAsync(f.Account,default);
        Check.Equal(1u,restored.Items.Single(row=>row.Template.TemplateId==3033).Count);
        Check.Equal((byte)0,f.Account.Selected!.Gameplay.CrystalContractSelection);
        time.Advance(300000);await Task.Delay(300);Check.Equal(1,sends);
    }
    private sealed class DelayedStore(ILocalAssetsStore actual,Time time):ILocalAssetsStore
    {
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot account,CancellationToken token)=>actual.ReadAssetsAsync(account,token);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)
            =>actual.PrepareAssetsAsync(account,before,next,token);
        public async ValueTask<IPreparedLocalAssetsWrite> PrepareCrystalCycleAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCrystalCyclePlan plan,ILocalItemTemplates items,CancellationToken token)
        {
            var write=await actual.PrepareCrystalCycleAsync(account,before,plan,items,token);
            time.Advance(60000);return new Write(write,time);
        }
        private sealed class Write(IPreparedLocalAssetsWrite actual,Time time):IPreparedLocalAssetsWrite
        {
            public LocalAccountSnapshot ProposedAccount=>actual.ProposedAccount;
            public LocalAssetsSnapshot ProposedAssets=>actual.ProposedAssets;
            public void Commit(){actual.Commit();time.Advance(60000);}
            public void Dispose()=>actual.Dispose();
        }
    }
    private static async Task SlowAndExpiry()
    {
        var harness=new Harness();await using var owner=new GameSession(16,harness);
        await using var f=await QuestCinematicTests.Fixture.CreateMySql(owner.Id);var time=new Time();var items=new Items();
        var granted=LocalAssetsRules.PlanGrant(f.Account,f.Assets,new LocalAssetGrant(items.Get(3033)!,2,new(0,0)));
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,granted,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        await f.ExecuteMySqlAsync("INSERT INTO local_account_premium(account,premium_type,expires_at) VALUES('local',97,1800003600)");
        await f.Reconnect(owner.Id);var selection=LocalCrystalContractRules.Plan(f.Account,f.Assets,0,0,time.GetUtcNow());
        using(var write=await f.AssetsStore.PrepareCrystalSelectionAsync(f.Account,f.Assets,selection,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var actual=new LocalCrystalCycleExecutor(f.AssetsStore,items,new FoundationExecutor(),time);harness.Inner=actual;
        var run=Run(f.Account);await owner.SubmitAsync(new Seed(f.Account,f.Assets,run));
        var context=new RouteContext(owner,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask);
        Check.Equal("Started",(await LocalCrystalCycleModule.AdvanceAsync(context,time))!.Status);time.Advance(30000);
        var tick=new LocalCrystalCycleTickCommand(f.Account.Selected!.Id,owner.Snapshot.Get<LocalCrystalCycleClock>()!.Timestamp);
        var effect=await actual.ExecuteAsync(tick,new(owner.Id,owner.Snapshot),default);
        using(var prepared=effect.Prepared!)
        {
            Check.True(prepared is not null);time.Advance(3570000);
            var expired=prepared!.Commit();Check.True(expired is not null,"A cycle committed after premium97 expired");
            Check.Equal("Expired",expired!.Outcome!.Status);Check.True(expired.Outcome.StateChanges.IsEmpty);
        }
        Check.Equal(2u,(await f.AssetsStore.ReadAssetsAsync(f.Account,default)).Items.Single(row=>row.Template.TemplateId==3033).Count);
        time=new Time();harness.Inner=new LocalCrystalCycleExecutor(new DelayedStore(f.AssetsStore,time),items,new FoundationExecutor(),time);
        await owner.SubmitAsync(new Seed(f.Account,f.Assets,run,LocalCrystalCycleClock.Empty));
        Check.Equal("Started",(await LocalCrystalCycleModule.AdvanceAsync(context,time))!.Status);time.Advance(30000);
        Check.Equal("Consumed",(await LocalCrystalCycleModule.AdvanceAsync(context,time))!.Status);
        Check.True(!owner.Snapshot.Get<LocalCrystalCycleClock>()!.Active,"Slow COMMIT retained a billable old deadline");
        Check.Equal("Started",(await LocalCrystalCycleModule.AdvanceAsync(context,time))!.Status);
        Check.Equal(1u,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Items.Single(row=>row.Template.TemplateId==3033).Count);
        time.Advance(29999);Check.True(await LocalCrystalCycleModule.AdvanceAsync(context,time) is null);
    }
}
