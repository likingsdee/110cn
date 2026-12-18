using System.Collections.Immutable;
using System.Diagnostics;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class LocalRaidSharedPartyTests
{
    private static async Task RuntimeSnapshotReadBudget()
    {
        var source=new RuntimeSource();
        await using var f=new Fixture(runtimeServices:source);
        f.Catalog.Rules=f.Catalog.Rules with {NormalEntryCosts=[new(501,1)]};
        var store=new MultiAccountMemoryStore();
        var towns=new SyntheticRaidTowns();
        var entry=new LocalEntryExecutor(store,null!,towns,null,null,f.Catalog);
        var executor=new LocalRaidSharedPlayerExecutor(store,store,f.Raids,
            new LocalRaidExecutor(store,f.Catalog,new SeedOrInnerExecutor(entry),null,f.Raids),towns,f.Catalog);
        await using var session=new GameSession(8,executor);
        var character=new LocalCharacter(101,0,"LEADER",2,100,0,0,
            new(ImmutableDictionary<string,long>.Empty.Add("hp_max",100).Add("mp_max",80)),83,1,820,200,5,0,new('A',64))
            {Gameplay=new([],new(0,0,0,1,156,156,0,100,80),
                LocalQuestState.Empty with {Cleared=LocalQuestState.Empty.Cleared.Add(8935,1)},true)};
        var account=new LocalAccountSnapshot("cloud:1",session.Id,1,LocalEntryPhase.TownReady,[character],character);
        var assets=new LocalAssetsSnapshot(session.Id,1,101,0,[]);
        store.Put(account,assets);
        var channel=new LocalChannelState(LocalChannelKind.Siroco,true,f.Catalog.Rules.RecruitingPoint){SelectionGeneration=1};
        await session.SubmitAsync(new SeedModules([account,assets,channel,LocalDungeonState.Empty]));
        var leader=new LocalPlayerIdentity(session,account.Account,session.Id,1,101,1,67,67,1);
        f.Participants.Players[session]=leader;
        await session.SubmitAsync(new LocalRaidCreateCommand(6,[82],0,0,0,7));
        await Assign(f,leader,leader,1);
        await session.SubmitAsync(new SeedModules([channel with {Position=f.Catalog.Rules.WaitingPoint}]));
        await RuntimeActivate(f,leader);
        ushort sequence=1;
        var r=(await f.Raids.ReadRuntimeAsync(leader)).Runtime!;
        var selected=await Forward(new LocalRaidSharedSelectInput(r.RaidId,r.Generation,101,sequence++));
        var entered=await Forward(new LocalRaidSharedEnterInput(RuntimeFence(selected.Runtime!,selected.Run!),sequence++));
        var loaded=await Forward(new LocalRaidSharedLoadedInput(RuntimeFence(entered.Runtime!,entered.Run!),sequence++));
        await Sync();
        var before=(store.EntryReads,store.AssetReads,store.CharacterChecks,store.RevisionChecks);
        long started=Stopwatch.GetTimestamp();
        var moved=await Forward(new LocalRaidSharedMoveInput(RuntimeFence(loaded.Runtime!,loaded.Run!),1,0,sequence++));
        Check.Equal(LocalRaidSharedRuntimeStatus.Moved,moved.Result);
        await Sync();
        double moveMs=Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        var afterMove=(store.EntryReads,store.AssetReads,store.CharacterChecks,store.RevisionChecks);
        var ready=await Forward(new LocalRaidSharedLoadedInput(RuntimeFence(moved.Runtime!,moved.Run!),sequence++));
        await Sync();
        var beforeDeath=(store.EntryReads,store.AssetReads,store.CharacterChecks,store.RevisionChecks);
        started=Stopwatch.GetTimestamp();
        var dead=await Forward(new LocalRaidSharedMonsterDeathInput(RuntimeFence(ready.Runtime!,ready.Run!),ready.Run!.ActorFirst,sequence++));
        Check.Equal(LocalRaidSharedRuntimeStatus.MonsterDied,dead.Result);
        await Sync();
        double deathMs=Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        Console.WriteLine($"Shared read budget move={moveMs:F3}ms entry={afterMove.EntryReads-before.EntryReads} assets={afterMove.AssetReads-before.AssetReads} characterChecks={afterMove.CharacterChecks-before.CharacterChecks} revisionChecks={afterMove.RevisionChecks-before.RevisionChecks}; death={deathMs:F3}ms entry={store.EntryReads-beforeDeath.EntryReads} assets={store.AssetReads-beforeDeath.AssetReads} characterChecks={store.CharacterChecks-beforeDeath.CharacterChecks} revisionChecks={store.RevisionChecks-beforeDeath.RevisionChecks}");
        Check.Equal(before.EntryReads,afterMove.EntryReads);
        Check.Equal(before.AssetReads,afterMove.AssetReads);
        Check.Equal(beforeDeath.EntryReads,store.EntryReads);
        Check.Equal(beforeDeath.AssetReads,store.AssetReads);
        Check.Equal(1,afterMove.CharacterChecks-before.CharacterChecks);
        Check.Equal(1,afterMove.RevisionChecks-before.RevisionChecks);
        Check.True(session.Snapshot.Get<LocalDungeonState>()!.DungeonCleared);

        // Out-of-owner account and character changes must reload real committed facts.
        var walletAccount=account with {AssetRevision=1,Cera=17};
        store.Put(walletAccount,assets with {AccountRevision=1,Cera=17});
        await session.SubmitAsync(new SeedModules([session.Snapshot.Get<LocalRaidSharedPlayerProjection>()! with {SharedVersion=-1}]));
        var wallet=await Sync();
        Check.Equal(17L,wallet.Account.Cera);Check.Equal(17L,wallet.Assets!.Cera);
        int reloaded=store.EntryReads;
        var changed=character with {Revision=1,Gameplay=character.Gameplay with {Progression=character.Gameplay.Progression with {Hp=37}}};
        var changedAccount=walletAccount with {Characters=[changed],Selected=changed};
        store.Put(changedAccount,assets with {Revision=1,AccountRevision=1,Cera=17});
        await session.SubmitAsync(new SeedModules([session.Snapshot.Get<LocalRaidSharedPlayerProjection>()! with {SharedVersion=-1}]));
        var changedSync=await Sync();
        Check.Equal(37U,changedSync.Account.Selected!.Gameplay.Progression.Hp);
        Check.Equal(reloaded+1,store.EntryReads);

        // A dispatch still validates the durable selected revision even when the mirror is unchanged.
        store.Put(changedAccount with {Epoch=2},assets with {Epoch=2,Revision=1,AccountRevision=1});
        bool fenced=false;
        try{await Forward(new LocalRaidSharedReturnInput(RuntimeFence(dead.Runtime!,dead.Run!),sequence++));}
        catch(LocalEntryLeaseException){fenced=true;}
        Check.True(fenced);

        async Task<LocalRaidSharedRuntimeOutcome> Forward(LocalRaidSharedRuntimeInput input)
            =>((LocalRaidSharedForwardOutcome)(await session.SubmitAsync(new LocalRaidSharedForwardCommand(input))).Outcome!).Shared;
        async Task<LocalRaidSharedSyncOutcome> Sync()
            =>(LocalRaidSharedSyncOutcome)(await session.SubmitAsync(new LocalRaidSharedSyncCommand())).Outcome!;
    }
}
