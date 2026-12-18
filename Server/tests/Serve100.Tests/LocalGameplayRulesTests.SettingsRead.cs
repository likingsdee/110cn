using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class LocalGameplayRulesTests
{
    private sealed class SettingsStore:ILocalAssetsStore,ILocalEntryStore
    {
        public LocalAccountSnapshot Account=null!;
        public LocalAssetsSnapshot Assets=null!;
        public int Reads,Fences,Writes;
        public bool Current=true,Stale;
        public Task<bool> IsLocalEntryCurrentAsync(LocalAccountSnapshot expected,CancellationToken token)
        {Fences++;return Task.FromResult(Current);}
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)
        {Reads++;if(Stale)throw new LocalEntryLeaseException();return Task.FromResult(Assets);}
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot a,LocalAssetsSnapshot b,LocalAssetsSnapshot n,CancellationToken t)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot a,LocalAssetsSnapshot b,LocalCharacter c,LocalAssetsSnapshot n,CancellationToken t)
        {Writes++;throw new LocalEntryPersistenceException("SettingsTestRollback",new IOException("Synthetic rollback"));}
        public Task InitializeLocalEntryAsync(CancellationToken t)=>Task.CompletedTask;
        public Task<LocalAccountSnapshot> ReadLocalEntryAsync(Guid o,long e,CancellationToken t)=>Task.FromResult(Account);
        public ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid o,CancellationToken t)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareCreateAsync(LocalAccountSnapshot a,string n,LocalCharacterTemplate c,uint d,CancellationToken t)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareSaveAsync(LocalAccountSnapshot a,LocalAccountSnapshot n,bool r,CancellationToken t)=>throw new NotSupportedException();
        public Task ReleaseOwnerAsync(Guid o,CancellationToken t)=>Task.CompletedTask;
    }
    private static async Task SkillSettingsReadScope()
    {
        var owner=Guid.NewGuid();
        var profile=SlotProfile() with {CommandLocks=Locks(10),SkillCommands=ImmutableDictionary<ushort,ImmutableArray<byte>>.Empty.Add(10,[8]),
            QuestNotifications=[3145],SkippedCinematics=[7]};
        var character=new LocalCharacter(1,0,"Settings",0,10,0,1,new(ImmutableDictionary<string,long>.Empty),38,0,100,100,0,0,new string('A',64)){Gameplay=profile};
        var account=new LocalAccountSnapshot("cloud:91",owner,1,LocalEntryPhase.TownReady,[character],character);
        var store=new SettingsStore{Account=account,Assets=new(owner,1,1,1,[])};
        var executor=new LocalSkillsExecutor(store,new SlotSkillsCatalog(),new ProgressionCatalog(),new FoundationExecutor());
        SessionCommand[] same=[new LocalSkillCommandLockCommand(Locks(10)),new LocalSkillCommandSaveCommand([new(10,[8])]),
            new LocalQuestNotificationsCommand([3145]),new LocalCinematicSkipCommand(7)];
        foreach(var command in same)
        {
            var effect=await executor.ExecuteAsync(command,Context(account,store.Assets),default);
            Check.Equal(LocalGameplayStatus.Unchanged,((LocalGameplayOutcome)effect.Outcome!).Result);
            Check.True(effect.Prepared is null);
        }
        Check.Equal(same.Length,store.Fences);Check.Equal(0,store.Reads);Check.Equal(0,store.Writes);
        // A legacy store may decline the optimization without changing acceptance.
        store.Current=false;
        var fallback=await executor.ExecuteAsync(same[0],Context(account,store.Assets),default);
        Check.Equal(LocalGameplayStatus.Unchanged,((LocalGameplayOutcome)fallback.Outcome!).Result);Check.Equal(1,store.Reads);
        store.Current=false;store.Stale=true;
        var stale=await executor.ExecuteAsync(same[0],Context(account,store.Assets),default);
        Check.Equal(LocalGameplayStatus.LeaseLost,((LocalGameplayOutcome)stale.Outcome!).Result);Check.Equal(2,store.Reads);
        store.Stale=false;store.Current=true;
        var changed=await executor.ExecuteAsync(new LocalSkillCommandLockCommand(Locks(11)),Context(account,store.Assets),default);
        Check.Equal(LocalGameplayStatus.PersistenceFailure,((LocalGameplayOutcome)changed.Outcome!).Result);
        Check.Equal(3,store.Reads);Check.Equal(1,store.Writes);
        var both=character with{Level=50,Gameplay=LocalSkillBuilds.InitializeDuel(profile)};
        var duel=account with{Selected=both,Characters=[both]};
        var context=Context(duel,store.Assets);
        context=context with{Snapshot=context.Snapshot with{Modules=context.Snapshot.Modules!.SetItem(typeof(LocalChannelState),
            new LocalChannelState(LocalChannelKind.FreeDuel,true,new(10,0,500,300,5)))}};
        var locked=await executor.ExecuteAsync(same[0],context,default);
        Check.Equal(LocalGameplayStatus.Unchanged,((LocalGameplayOutcome)locked.Outcome!).Result);Check.Equal(3,store.Reads);
        var denied=await executor.ExecuteAsync(same[1],context,default);
        Check.Equal(LocalGameplayStatus.Rejected,((LocalGameplayOutcome)denied.Outcome!).Result);Check.Equal(4,store.Reads);
        Console.WriteLine($"Skill settings: {same.Length+1} identical ordinary/duel settings required 0 asset reads; stale/unsupported fence and changed values retained full reads");
    }
}
