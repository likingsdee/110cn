using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class LocalEvildomWarRuntimeTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Evildom runtime admits all five modes using the real frozen roster and one common transaction",StartModes);
        yield return ("Evildom runtime refuses incomplete rosters wrong scope recruit area fatigue and replaced leases",StartRefusals);
        yield return ("Evildom runtime freezes countdown and starts the monotonic challenge once after five seconds",Countdown);
        yield return ("Evildom runtime freezes one scene actor allocation and replays selection and entry without charging again",Entry);
        yield return ("Evildom runtime releases a room only after every real member loads and never turns Loaded into a clear",Loading);
        yield return ("Evildom runtime enforces committed blocking-room facts for doors and declared warps",Movement);
        yield return ("Evildom retreat retains the challenge clock and admits a fresh scene without another admission",Retreat);
        yield return ("Evildom close disconnect and obsolete-scene timeout reclaim only the bound challenge owners",Cleanup);
        yield return ("Evildom command timeout roster drift lease drift and projection tampering close the canonical cohort",Drift);
        yield return ("Evildom admission cancellation rollback and unknown commit never publish partial players",TransactionFailures);
        yield return ("Evildom concurrent start commits admission once and cancelled reservations release every queue",ConcurrentStart);
        yield return ("Evildom projection proof rejects stale scenes resources and reselection while solo executors cannot mutate it",ProofAndGuard);
        yield return ("Evildom personal commands cross the shared guard only for the current proved scene and keep typed failures",PersonalActions);
        yield return ("Verified shared room reaches inventory crystal pet and premium service owners",PersonalServiceOwners);
        yield return ("Evildom shared guard retains typed rejections for personal containers sockets sort and activity requests",PersonalRejectedActions);
        yield return ("Evildom resource preflight refuses incomplete topology or ordinary reward flags before any admission debit",ResourceRefusals);
        yield return ("Evildom final movie claims the frozen complete reward once and then returns to the lobby",()=>RewardClaim());
        yield return ("Evildom completed final scene retains a dead follower's reward through premature return and old death clocks",()=>RewardClaim(true));
        yield return ("Evildom personal death and coin revival preserve the live cohort and dead members receive committed kills",PlayerLifecycle);
        yield return ("Evildom missing combat preparation refuses admission before charging any member",MissingCombat);
        yield return ("Evildom script actor zero removal is an observation without kill clear or reward facts",ScriptRemoval);
        yield return ("Evildom object confirmation acknowledges a real spawn without creating clear or reward facts",ObjectConfirmation);
        yield return ("Evildom combat crossing the challenge deadline closes the cohort without a partial death",CombatExpiry);
        yield return ("Evildom destroy-object reports commit the actual wide objective without boss substitution",()=>ObjectCombat());
        yield return ("Evildom four member object clear recovers a dead follower in the same committed return",()=>ObjectCombat(true));
        yield return ("Evildom shared combat retains actual reporter body and commits all real members once",Combat);
        yield return ("Evildom received scene scope cannot apply to a later room or scene",StaleSceneScope);
        yield return ("Evildom stale identity commands cannot close a newer selection's admitted challenge",StaleIdentity);
    }

    private static async Task StartModes()
    {
        foreach(ushort mode in new ushort[]{0,1,2,4,6})
        {
            await using var f=await Fixture.Create(mode);
            var result=await f.Start();Check.True(result.Accepted,result.Reason??"start failed");
            Check.Equal("Countdown",result.Status);Check.Equal(f.Players.Count,result.Members.Length);
            Check.Equal(1,f.Store.Commits);Check.Equal(1,f.Store.Prepares);
            var runtime=f.Coordinator.For(f.Leader)!;Check.Equal(LocalEvildomWarPhase.Countdown,runtime.Phase);
            Check.True(runtime.Progress is null);Check.True(runtime.ChallengeId!=Guid.Empty);
            foreach(var player in f.Players)
            {
                Check.Equal((ushort)70,player.Account.Selected!.Gameplay.Progression.Fatigue);
                Check.Equal(LocalEntryPhase.Selected,player.Account.Phase);
                Check.True(player.Session.Snapshot.Get<LocalEvildomWarMemberState>()!.Current(player.Account,player.Channel));
                Check.True(!player.Identity.IsCurrent());Check.True(player.Identity.IsCurrent(false));
            }
            var replay=await f.Start();Check.True(replay.Accepted);Check.Equal("StartReplay",replay.Status);
            Check.Equal(runtime.ChallengeId,f.Coordinator.For(f.Leader)!.ChallengeId);Check.Equal(1,f.Store.Commits);
            Check.True(!(await f.World.SetAsync(f.Leader,f.Settings with {OptionsRaw=1})).Accepted);
            f.Clock.Advance(TimeSpan.FromSeconds(5));Check.True((await f.Tick()).Accepted);
            Check.True((await f.Select()).Accepted);Check.True((await f.Enter()).Accepted);await f.Load();
            var entered=f.Coordinator.For(f.Leader)!;
            uint actual=entered.Progress!.Dungeons.Single(d=>d.DungeonId==5417).ActualDungeonId;
            Check.True(entered.Run.Definition==f.Resources.Mode.Dungeons.Append(f.Resources.Mode.HiddenDungeon).Single(d=>d.DungeonId==actual).Dungeon);
            Check.Equal(1,f.Store.Commits);
        }
    }

    private static async Task StartRefusals()
    {
        await using(var f=await Fixture.Create(0,3))
        {Check.True(!(await f.Start()).Accepted);Check.Equal(0,f.Store.Prepares);}
        await using(var f=await Fixture.Create(2))
        {
            await f.Players[0].Publish(f.Players[0].Channel with {Position=new(67,1,891,291,0)});
            Check.True(!(await f.Start()).Accepted);Check.Equal(0,f.Store.Prepares);
        }
        await using(var f=await Fixture.Create(2))
        {
            await f.Players[0].Change(c=>c with {Gameplay=c.Gameplay with {Progression=c.Gameplay.Progression with {Fatigue=29}}},f.Store);
            Check.True(!(await f.Start()).Accepted);Check.Equal(0,f.Store.Prepares);
        }
        await using(var f=await Fixture.Create(4))
        {
            await f.Players[0].Change(c=>c with {Level=99},f.Store);
            Check.True(!(await f.Start()).Accepted);Check.Equal(0,f.Store.Prepares);
        }
        await using(var f=await Fixture.Create(2))
        {
            var identity=f.Leader;await f.Players[0].Publish(f.Players[0].Channel with {SelectionGeneration=2});
            Check.True(!(await f.Coordinator.ExecuteAsync(identity,new LocalEvildomWarStartCommand())).Accepted);
            Check.Equal(0,f.Store.Prepares);
        }
        await using(var f=await Fixture.Create(0))
        {Check.True(!(await f.Coordinator.ExecuteAsync(f.Players[1].Identity,new LocalEvildomWarStartCommand())).Accepted);Check.Equal(0,f.Store.Prepares);}
        await using(var f=await Fixture.Create(2))
        {
            var account=f.Players[0].Account;f.Store.Accounts[account.Account]=f.Store.Accounts[account.Account] with {Account=account with {Epoch=2}};
            Check.True(!(await f.Start()).Accepted);Check.Equal(0,f.Store.Prepares);Check.True(!f.Players[0].Session.Snapshot.Active);
        }
    }

    private static async Task Countdown()
    {
        await using var f=await Fixture.Create(0);Check.True((await f.Start()).Accepted);
        var runtime=f.Coordinator.For(f.Leader)!;
        Check.True(!(await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonSelectCommand(5417))).Accepted);
        f.Clock.Advance(TimeSpan.FromMilliseconds(4999));
        var early=await f.Tick();Check.True(early.Accepted);Check.Equal("Countdown",early.Status);
        f.Clock.Advance(TimeSpan.FromMilliseconds(1));var running=await f.Tick();Check.True(running.Accepted);Check.Equal("Running",running.Status);
        var progress=f.Coordinator.For(f.Leader)!.Progress!;Check.Equal(runtime.ChallengeId,progress.ChallengeId);
        Check.Equal(f.Clock.GetTimestamp(),progress.StartedAtTimestamp);
        f.Clock.Advance(TimeSpan.FromSeconds(2));Check.True((await f.Tick()).Accepted);
        Check.Equal(progress.StartedAtTimestamp,f.Coordinator.For(f.Leader)!.Progress!.StartedAtTimestamp);
        Check.Equal(1,f.Store.Commits);
        Check.True(!(await f.Coordinator.ExecuteAsync(f.Leader,new LocalEvildomWarClockCommand(Guid.NewGuid()))).Accepted);
    }

    private static async Task Entry()
    {
        await using var f=await Fixture.Create(0);await f.Run();
        Check.True(!(await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonSelectCommand(5416))).Accepted);
        var selection=await f.Select();Check.True(selection.Accepted,selection.Reason??"selection failed");
        Check.True(selection.Members.All(m=>m.Outcome is LocalDungeonOutcome {Result:LocalDungeonStatus.SelectorOpened}));
        Check.Equal(4,f.Coordinator.For(f.Leader)!.Run.Permissions.Length);
        var replay=await f.Select();Check.True(replay.Accepted);Check.Equal("SelectReplay",replay.Status);
        f.PeersReady=false;Check.True(!(await f.Enter()).Accepted);f.PeersReady=true;
        Check.True(!(await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonEnterCommand(5418,true,0))).Accepted);
        Check.True(!(await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonEnterCommand(5417,true,0){Difficulty=5})).Accepted);
        var entry=await f.Enter();Check.True(entry.Accepted,entry.Reason??"entry failed");
        Check.Equal("EntryStarted",entry.Status);var runtime=f.Coordinator.For(f.Leader)!;
        Check.True(runtime.Run.RunId!=Guid.Empty);Check.Equal((ushort)5000,runtime.Run.ActorFirst);
        foreach(var p in f.Players)
        {
            var run=p.Session.Snapshot.Get<LocalDungeonState>()!;Check.True(run.Current(p.Account));
            Check.Equal(runtime.Run.RunId,run.RunId);Check.Equal(runtime.Seed,run.Seed);
            Check.Equal(runtime.Run.ActorFirst,run.ActorFirst);Check.Equal(p.Account.OwnerGuid,run.Owner);
            Check.Equal(p.Account.Epoch,run.Epoch);Check.Equal(p.Account.Selected!.Id,run.CharacterId);
            Check.Equal(p.Identity.SelectionGeneration,run.EvildomWarProof!.SelectionGeneration);
            Check.Equal(5001,p.Session.Snapshot.Get<LocalDungeonActorSpace>()!.NextActor);
        }
        var again=await f.Enter();Check.True(again.Accepted);Check.Equal("EntryReplay",again.Status);
        Check.Equal(runtime.Run.RunId,f.Coordinator.For(f.Leader)!.Run.RunId);Check.Equal(1,f.Store.Commits);
        Check.True(!(await f.Select()).Accepted);
    }

    private static async Task Loading()
    {
        await using var f=await Fixture.Create(0);await f.Run();await f.Select();Check.True((await f.Enter()).Accepted);
        for(int i=0;i<3;i++)
        {
            var pending=await f.Coordinator.ExecuteAsync(f.Players[i].Identity,new LocalDungeonLoadedCommand());
            Check.True(pending.Accepted&&!pending.LoadingReleased);Check.Equal(1,pending.Members.Length);
            Check.Equal(LocalDungeonPhase.Loading,f.Coordinator.For(f.Leader)!.Run.Phase);
        }
        var repeated=await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonLoadedCommand());Check.True(!repeated.LoadingReleased);
        var released=await f.Coordinator.ExecuteAsync(f.Players[3].Identity,new LocalDungeonLoadedCommand());
        Check.True(released.Accepted&&released.LoadingReleased);Check.Equal(4,released.Members.Length);
        Check.True(f.Players.All(p=>p.Session.Snapshot.Get<LocalDungeonState>()!.Phase==LocalDungeonPhase.Ready));
        Check.True(f.Coordinator.For(f.Leader)!.Run.ClearedRooms.IsEmpty);Check.True(!f.Coordinator.For(f.Leader)!.Run.DungeonCleared);
        Check.True(!(await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonCinematicClearCommand())).Accepted);
        Check.True((await f.Coordinator.ExecuteAsync(f.Players[2].Identity,new LocalDungeonSceneControlCommand(1,3))).Accepted);
        Check.True(f.Coordinator.For(f.Leader)!.Run.ClearedRooms.IsEmpty);Check.Equal(1,f.Store.Commits);
    }

    private static async Task Movement()
    {
        foreach(bool blocking in new[]{false,true})
        {
            await using var f=await Fixture.Create(0);f.Resources.SetRooms(blocking);
            await f.Run();await f.Select();await f.Enter();
            Check.True(!(await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonMoveCommand(1,0))).Accepted);
            await f.Load();
            Check.True(!(await f.Coordinator.ExecuteAsync(f.Players[1].Identity,new LocalDungeonMoveCommand(1,0))).Accepted);
            Check.Equal(!blocking,(await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonMoveCommand(3,3))).Accepted);
            if(!blocking)
            {await f.Load();Check.True((await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonMoveCommand(0,0))).Accepted);await f.Load();}
            var move=await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonMoveCommand(1,0));Check.Equal(!blocking,move.Accepted);
            if(!blocking)
            {
                Check.Equal("RoomStarted",move.Status);Check.Equal(4,move.Members.Length);
                var replay=await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonMoveCommand(1,0));Check.True(replay.Accepted);Check.Equal("RoomReplay",replay.Status);
                await f.Load();Check.True((await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonMoveCommand(3,3))).Accepted,"declared warp rejected");
                Check.Equal(1,f.Store.Commits);Check.True(f.Players.All(p=>p.Account.Selected!.Gameplay.Progression.Fatigue==70));
            }
        }
    }

    private static async Task Retreat()
    {
        await using var f=await Fixture.Create(2);await f.Run();await f.Select();await f.Enter();await f.Load();
        var before=f.Coordinator.For(f.Leader)!;var scene=before.Run.RunId;
        f.Clock.Advance(TimeSpan.FromSeconds(20));
        var retreat=await f.Coordinator.ExecuteAsync(f.Leader,new LocalEvildomWarRetreatCommand(scene));Check.True(retreat.Accepted);
        Check.Equal("Retreated",retreat.Status);var after=f.Coordinator.For(f.Leader)!;
        Check.Equal(before.Progress!.StartedAtTimestamp,after.Progress!.StartedAtTimestamp);Check.True(after.Progress.SelectedDungeon is null);
        Check.Equal(LocalDungeonPhase.Idle,f.Players[0].Session.Snapshot.Get<LocalDungeonState>()!.Phase);
        Check.True(f.Players[0].Session.Snapshot.Get<LocalEvildomWarMemberState>()!.Current(f.Players[0].Account,f.Players[0].Channel));
        Check.Equal("RetreatReplay",(await f.Coordinator.ExecuteAsync(f.Leader,new LocalEvildomWarRetreatCommand(scene))).Status);
        await f.Select();Check.True((await f.Enter()).Accepted);var entered=f.Coordinator.For(f.Leader)!;
        Check.True(entered.Run.RunId!=scene);Check.True(entered.Run.ActorFirst>before.Run.ActorFirst);
        Check.True(!(await f.Coordinator.ExecuteAsync(f.Leader,new LocalEvildomWarRetreatCommand(scene))).Accepted);
        Check.Equal(2,entered.Progress!.UsedScenes.Count);Check.Equal(1,f.Store.Commits);
    }

    private static async Task Cleanup()
    {
        await using(var f=await Fixture.Create(0))
        {
            await f.Run();await f.Select();await f.Enter();var runtime=f.Coordinator.For(f.Leader)!;
            f.Clock.Advance(TimeSpan.FromSeconds(44));Check.Equal(0,(await f.Coordinator.ExpireAsync(runtime.Run.RunId,runtime.RoomGeneration)).Members.Length);
            f.Clock.Advance(TimeSpan.FromSeconds(1));Check.Equal(0,(await f.Coordinator.ExpireAsync(runtime.Run.RunId,runtime.RoomGeneration+1)).Members.Length);
            var expired=await f.Coordinator.ExpireAsync(runtime.Run.RunId,runtime.RoomGeneration);Check.Equal("LoadingExpired",expired.Status);
            Check.Equal(4,expired.Members.Length);Check.True(!f.Coordinator.Contains(f.Leader.Session.Id));
            Check.True(f.Players.All(p=>p.Session.Snapshot.Get<LocalEvildomWarMemberState>()==LocalEvildomWarMemberState.Empty));
            Check.True(f.Players.All(p=>p.Session.Snapshot.Get<LocalDungeonState>()==LocalDungeonState.Empty));Check.Equal(1,f.Store.Commits);
            Check.Equal("CloseReplay",(await f.Coordinator.CloseAsync(f.Leader.Session.Id)).Status);
        }
        await using(var f=await Fixture.Create(0))
        {
            await f.Run();await f.Select();await f.Enter();f.Players[2].Session.Cancel();
            var closed=await f.Coordinator.CloseAsync(f.Players[2].Session.Id);Check.Equal(3,closed.Members.Length);
            Check.True(!f.Coordinator.Contains(f.Leader.Session.Id));Check.Equal(1,f.Store.Commits);
            Check.True(f.Players.Where(p=>p.Session.Snapshot.Active).All(p=>p.Identity.IsCurrent()));
        }
        await using(var f=await Fixture.Create(2))
        {
            await f.Run();await f.Select();await f.Enter();var runtime=f.Coordinator.For(f.Leader)!;
            await f.Coordinator.ExecuteAsync(f.Leader,new LocalEvildomWarRetreatCommand(runtime.Run.RunId));await f.Select();await f.Enter();
            f.Clock.Advance(TimeSpan.FromSeconds(45));
            Check.Equal(0,(await f.Coordinator.ExpireAsync(runtime.Run.RunId,runtime.RoomGeneration)).Members.Length);
            Check.True(f.Coordinator.Contains(f.Leader.Session.Id));
        }
    }

    private static async Task Drift()
    {
        await using(var f=await Fixture.Create(0))
        {
            await f.Run();await f.Select();await f.Enter();f.Clock.Advance(TimeSpan.FromSeconds(45));
            var expired=await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonLoadedCommand());
            Check.True(!expired.Accepted);Check.Equal("LoadingExpired",expired.Status);Check.Equal(4,expired.Members.Length);
            Check.True(!f.Coordinator.Contains(f.Leader.Session.Id));
        }
        await using(var f=await Fixture.Create(2))
        {
            await f.Run();f.Clock.Advance(TimeSpan.FromSeconds(f.Resources.Rules.LimitTimeSeconds));
            var obsolete=await f.Coordinator.ExecuteAsync(f.Leader,new LocalEvildomWarClockCommand(Guid.NewGuid()));
            Check.True(!obsolete.Accepted);Check.Equal(0,obsolete.Members.Length);Check.True(f.Coordinator.Contains(f.Leader.Session.Id));
            var ended=await f.Tick();Check.Equal("ChallengeExpired",ended.Status);Check.True(!f.Coordinator.Contains(f.Leader.Session.Id));
        }
        await using(var f=await Fixture.Create(0))
        {
            await f.Run();await f.Select();await f.Enter();await f.World.CloseAsync(f.Players[2].Session.Id);
            var drift=await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonLoadedCommand());
            Check.True(!drift.Accepted);Check.Equal("CohortChanged",drift.Status);Check.Equal(4,drift.Members.Length);
            Check.True(!f.Coordinator.Contains(f.Leader.Session.Id));
        }
        await using(var f=await Fixture.Create(0))
        {
            await f.Run();await f.Select();await f.Enter();var peer=f.Players[2];var saved=f.Store.Accounts[peer.Account.Account];
            f.Store.Accounts[peer.Account.Account]=saved with {Account=saved.Account with {Epoch=2}};
            var replaced=await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonLoadedCommand());Check.True(!replaced.Accepted);
            Check.Equal("PeerLeaseLost",replaced.Status);Check.True(!peer.Session.Snapshot.Active);Check.Equal(3,replaced.Members.Length);
            Check.True(!f.Coordinator.Contains(f.Leader.Session.Id));
        }
        await using(var f=await Fixture.Create(0))
        {
            await f.Run();await f.Select();await f.Enter();var peer=f.Players[2];
            await peer.Publish(peer.Session.Snapshot.Get<LocalDungeonState>()! with {Seed=999});
            var tampered=await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonLoadedCommand());Check.True(!tampered.Accepted);
            Check.Equal("ProjectionChanged",tampered.Status);Check.True(!f.Coordinator.Contains(f.Leader.Session.Id));
        }
    }

    private static async Task TransactionFailures()
    {
        await using(var f=await Fixture.Create(0))
        {
            using var cancel=new CancellationTokenSource();f.Store.Prepared=()=>cancel.Cancel();
            await Check.ThrowsAsync<OperationCanceledException>(()=>f.Coordinator.ExecuteAsync(f.Leader,new LocalEvildomWarStartCommand(),cancel.Token));
            Check.Equal(0,f.Store.Commits);Check.True(!f.Coordinator.Contains(f.Leader.Session.Id));
            Check.True(f.Players.All(p=>p.Account.Selected!.Gameplay.Progression.Fatigue==100));
            f.Store.Prepared=null;Check.True((await f.Start()).Accepted);
        }
        await using(var f=await Fixture.Create(0))
        {
            f.Store.CommitError=new LocalEntryPersistenceException("KnownRollback",new IOException("Injected rollback"));
            Check.True(!(await f.Start()).Accepted);Check.Equal(0,f.Store.Commits);Check.True(!f.Coordinator.Contains(f.Leader.Session.Id));
            Check.True(f.Players.All(p=>p.Session.Snapshot.Active&&p.Account.Selected!.Gameplay.Progression.Fatigue==100));
            f.Store.CommitError=null;Check.True((await f.Start()).Accepted);
        }
        await using(var f=await Fixture.Create(0))
        {
            var error=new IOException("Injected uncertain COMMIT");f.Store.CommitError=error;
            try{await f.Start();throw new InvalidOperationException("Unknown commit was swallowed");}
            catch(IOException actual){Check.True(ReferenceEquals(error,actual));}
            Check.True(f.Players.All(p=>!p.Session.Snapshot.Active&&p.Session.UncertainCommit?.Cause==error));
            Check.True(f.Players.All(p=>p.Account.Selected!.Gameplay.Progression.Fatigue==100));Check.Equal(0,f.Store.Commits);
        }
    }

    private static async Task ConcurrentStart()
    {
        await using var f=await Fixture.Create(0);using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var held=await f.Players[2].Session.ReserveAsync();using var cancel=new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        await Check.ThrowsAsync<OperationCanceledException>(()=>f.Coordinator.ExecuteAsync(f.Leader,new LocalEvildomWarStartCommand(),cancel.Token));
        await held.DisposeAsync();Check.Equal(0,f.Store.Prepares);
        var results=await Task.WhenAll(f.Coordinator.ExecuteAsync(f.Leader,new LocalEvildomWarStartCommand(),deadline.Token),
            f.Coordinator.ExecuteAsync(f.Leader,new LocalEvildomWarStartCommand(),deadline.Token));
        Check.True(results.All(r=>r.Accepted));Check.Equal(1,results.Count(r=>r.Status=="Countdown"));
        Check.Equal(1,results.Count(r=>r.Status=="StartReplay"));Check.Equal(1,f.Store.Commits);
        Check.True((await f.World.PruneAsync()).Accepted);
    }

    private static async Task ProofAndGuard()
    {
        await using var f=await Fixture.Create(2);await f.Run();await f.Select();await f.Enter();await f.Load();
        var player=f.Players[0];var run=player.Session.Snapshot.Get<LocalDungeonState>()!;var proof=run.EvildomWarProof!;
        foreach(var changed in new[]{proof with {Owner=Guid.NewGuid()},proof with {Epoch=2},proof with {CharacterId=3},
            proof with {ChallengeId=Guid.Empty},proof with {SceneRunId=Guid.NewGuid()},proof with {ResourceHash=new('F',64)}})
            Check.True(!(run with {EvildomWarProof=changed}).Current(player.Account));
        var guarded=new LocalPartyDungeonGuardExecutor(new UnexpectedExecutor());
        foreach(SessionCommand command in new SessionCommand[]{new LocalDungeonLoadedCommand(),new LocalDungeonMoveCommand(1,0),
            new LocalDungeonReturnCommand(),new LocalDungeonSelectCommand(5417)})
        {
            var effect=await guarded.ExecuteAsync(command,new(player.Session.Id,player.Session.Snapshot),default);
            Check.Equal("Rejected",effect.Outcome!.Status);Check.True(effect.Outcome.StateChanges.IsEmpty);
        }
        var marker=player.Session.Snapshot.Get<LocalEvildomWarMemberState>()!;
        var selectedAgain=player.Channel with {SelectionGeneration=player.Channel.SelectionGeneration+1};
        Check.True(!marker.Current(player.Account,selectedAgain));await player.Publish(selectedAgain,LocalDungeonState.Empty);
        Check.True(player.Identity.IsCurrent());
        var closed=await f.Coordinator.CloseAsync(player.Session.Id);Check.Equal(0,closed.Members.Length);
        Check.True(player.Identity.IsCurrent());Check.True(!f.Coordinator.Contains(player.Session.Id));
    }

    private static async Task ResourceRefusals()
    {
        foreach(int broken in new[]{0,1,2,3})
        {
            await using var f=await Fixture.Create(2);var mode=f.Resources.Mode;var source=mode.Dungeons[1];
            f.Resources.Mode=broken switch
            {
                0=>mode with {Dungeons=mode.Dungeons.RemoveAt(2)},
                1=>mode with {Dungeons=mode.Dungeons.SetItem(1,source with {RawFlag=1})},
                2=>mode with {Dungeons=mode.Dungeons.SetItem(1,source with {Dungeon=source.Dungeon with {UsesOrdinaryRewards=true}})},
                _=>mode with {Dungeons=mode.Dungeons.SetItem(1,source with {Dungeon=source.Dungeon with {Rooms=[source.Dungeon.Start,source.Dungeon.Start with {MapId=777}]}})}
            };
            var start=await f.Start();Check.True(!start.Accepted,"Malformed challenge resources were charged");
            Check.Equal(0,f.Store.Prepares);Check.Equal(0,f.Store.Commits);Check.True(!f.Coordinator.Contains(f.Leader.Session.Id));
            Check.Equal((ushort)100,f.Players[0].Account.Selected!.Gameplay.Progression.Fatigue);
        }
    }
    private static async Task RewardClaim(bool deadFollower=false)
    {
        var rewards=new RewardCatalog();await using var f=await Fixture.Create(deadFollower?(ushort)0:(ushort)2,rewardCatalog:rewards);
        if(deadFollower)foreach(var player in f.Players)await player.Change(c=>c with {Stats=new(ImmutableDictionary<string,long>.Empty.Add("hp_max",100).Add("mp_max",100))},f.Store);
        LocalEvildomWarDungeonDefinition Scene(LocalEvildomWarDungeonDefinition d)
        {var room=new LocalDungeonRoom(0,0,d.DungeonId,[new(42,95,3)]);return d with {Dungeon=d.Dungeon with {Start=room,Rooms=[room]}};}
        var rules=f.Resources.Mode.Rules with {RewardGroups=[new(0,[ImmutableArray.Create(0,0,100,3,10000)])]};
        f.Resources.Mode=f.Resources.Mode with {Rules=rules,RewardGroupIds=[0],Dungeons=f.Resources.Mode.Dungeons.Select(Scene).ToImmutableArray(),HiddenDungeon=Scene(f.Resources.Mode.HiddenDungeon)};
        await f.Run();Check.Equal(f.Players.Count,rewards.Calls);
        foreach(var kind in new[]{LocalEvildomWarDungeonAttribute.Key,LocalEvildomWarDungeonAttribute.Seal,LocalEvildomWarDungeonAttribute.Final})
        {
            var route=f.Coordinator.For(f.Leader)!.Progress!.Dungeons.Single(row=>row.Attribute==kind);
            Check.True((await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonSelectCommand(route.DungeonId))).Accepted);
            Check.True((await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonEnterCommand(route.DungeonId,true,0))).Accepted);await f.Load();
            if(deadFollower&&kind==LocalEvildomWarDungeonAttribute.Final)
                Check.True((await f.Coordinator.ExecuteAsync(f.Players[1].Identity,new LocalPlayerDeathCommand(10,20,f.Players[1].Identity.Character))).Accepted);
            ushort actor=LocalDungeonNavigation.ActorBase(f.Coordinator.For(f.Leader)!.Run);
            byte[] body=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(body,actor);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),f.Leader.Character);
            if(kind==LocalEvildomWarDungeonAttribute.Final)
            {
                f.Store.CommitError=new LocalEntryPersistenceException("final-reward",new IOException("rollback"));
                Check.True(!(await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonDeathCommand(actor,f.Leader.Character,body.ToImmutableArray()))).Accepted);
                Check.True(!f.Players[0].Session.Snapshot.Get<LocalAssetsSnapshot>()!.Items.Any());
                Check.True(!f.Coordinator.For(f.Leader)!.Progress!.Completed);f.Store.CommitError=null;
            }
            Check.True((await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonDeathCommand(actor,f.Leader.Character,body.ToImmutableArray()))).Accepted);
        }
        var complete=f.Coordinator.For(f.Leader)!;Check.True(complete.Progress!.Completed);
        if(deadFollower)
        {
            f.Clock.Advance(TimeSpan.FromSeconds(10));
            Check.True((await f.Coordinator.ExecuteAsync(f.Leader,new LocalEvildomWarClockCommand(complete.ChallengeId))).Accepted);
            Check.Equal(complete.Run.RunId,f.Coordinator.For(f.Leader)!.Run.RunId);
            foreach(var premature in new SessionCommand[]{new LocalEvildomWarRetreatCommand(complete.Run.RunId),new LocalDungeonReturnCommand(),new LocalDungeonSelectionReturnCommand()})
                Check.True(!(await f.Coordinator.ExecuteAsync(f.Leader,premature)).Accepted);
            Check.Equal(complete.Run.RunId,f.Coordinator.For(f.Leader)!.Run.RunId);
        }
        Check.Equal(3U,f.Players[0].Session.Snapshot.Get<LocalAssetsSnapshot>()!.Items.Single(row=>row.Template.TemplateId==100).Count);
        Check.True(f.Players.All(player=>player.Session.Snapshot.Get<LocalAssetsSnapshot>()!.Receipts.ContainsKey(LocalEvildomWarRewardClaimRules.Key(complete.ChallengeId))));
        int committedWrites=f.Store.Commits;f.Store.CommitError=new LocalEntryPersistenceException("movie-display",new IOException("A display must never open a writer"));
        var result=await f.Coordinator.ExecuteAsync(f.Leader,new LocalEvildomWarRewardClaimCommand());Check.True(result.Accepted,result.Reason??result.Status);
        Check.Equal(committedWrites,f.Store.Commits);f.Store.CommitError=null;
        Check.Equal("Rewards",result.Status);Check.Equal(f.Players.Count,rewards.Calls);
        var assets=f.Players[0].Session.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.Equal(3U,assets.Items.Single(row=>row.Template.TemplateId==100).Count);Check.True(assets.Items.Single().InstanceId!=Guid.Empty);
        int writes=f.Store.Commits;Check.True((await f.Coordinator.ExecuteAsync(f.Leader,new LocalEvildomWarRewardClaimCommand())).Accepted);Check.Equal(writes,f.Store.Commits);
        Check.True((await f.Coordinator.ExecuteAsync(f.Leader,new LocalEvildomWarRetreatCommand(complete.Run.RunId))).Accepted);
        Check.True(!f.Coordinator.Contains(f.Leader.Session.Id));Check.Equal((ushort)70,f.Players[0].Account.Selected!.Gameplay.Progression.Fatigue);
    }
    internal sealed class RewardCatalog : ILocalEvildomWarRewardCatalog
    {
        public int Calls {get;private set;}
        public LocalEvildomWarRewardTable Prepare(LocalEvildomWarModeDefinition mode,LocalCharacter character,DateTimeOffset now)
        {Calls++;return new(mode.Mode,mode.SourceHash,[new(0,0,0,false,100,3,10000,new(100,1,new(100,LocalItemKind.Stackable,65,120,ushort.MaxValue,999,0,1,ushort.MaxValue,new('A',64)){PvfGiftItem=true}))]);}
    }

    private static async Task PlayerLifecycle()
    {
        await using var f=await Fixture.Create(0);f.Resources.SetRooms(true);
        foreach(var player in f.Players)await player.Change(c=>c with {Stats=new(ImmutableDictionary<string,long>.Empty.Add("hp_max",100).Add("mp_max",100))},f.Store);
        var target=f.Players[1];var initial=f.Store.Accounts[target.Account.Account];
        f.Store.Accounts[target.Account.Account]=initial with {Assets=initial.Assets with {Coin=3}};await target.Publish(f.Store.Accounts[target.Account.Account].Assets);
        await f.Run();await f.Select();await f.Enter();await f.Load();
        var before=f.Coordinator.For(f.Leader)!;var command=new LocalPlayerDeathCommand(10,20,target.Account.Selected!.Id);
        f.Store.CommitError=new LocalEntryPersistenceException("death",new IOException("rollback"));
        Check.True(!(await f.Coordinator.ExecuteAsync(target.Identity,command)).Accepted);Check.Equal(100U,target.Account.Selected!.Gameplay.Progression.Hp);
        f.Store.CommitError=null;var dead=await f.Coordinator.ExecuteAsync(target.Identity,command);Check.True(dead.Accepted,dead.Reason??dead.Status);
        Check.Equal(0U,target.Account.Selected!.Gameplay.Progression.Hp);Check.True(target.Session.Snapshot.Get<LocalDungeonState>()!.Death is not null);
        long started=target.Session.Snapshot.Get<LocalDungeonState>()!.Death!.Started;int writes=f.Store.Commits;
        Check.True((await f.Coordinator.ExecuteAsync(target.Identity,command)).Accepted);Check.Equal(writes,f.Store.Commits);
        Check.Equal(started,target.Session.Snapshot.Get<LocalDungeonState>()!.Death!.Started);
        Check.True(!(await f.Coordinator.ExecuteAsync(target.Identity,new LocalCoinRevivalCommand(f.Leader.Character))).Accepted);
        ushort actor=LocalDungeonNavigation.ActorBase(before.Run);var body=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(body,actor);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),f.Leader.Character);
        var report=new LocalDungeonDeathCommand(actor,f.Leader.Character,body.ToImmutableArray());
        Check.True(!(await f.Coordinator.ExecuteAsync(target.Identity,report)).Accepted);
        var killed=await f.Coordinator.ExecuteAsync(f.Leader,report);Check.True(killed.Accepted,killed.Reason??killed.Status);
        Check.Equal(0U,target.Account.Selected!.Gameplay.Progression.Hp);Check.True(target.Session.Snapshot.Get<LocalDungeonState>()!.DeadActors.Contains(actor));
        var revived=await f.Coordinator.ExecuteAsync(target.Identity,new LocalCoinRevivalCommand(target.Identity.Character));Check.True(revived.Accepted,revived.Reason??revived.Status);
        Check.Equal(2L,target.Session.Snapshot.Get<LocalAssetsSnapshot>()!.Coin);Check.True(target.Session.Snapshot.Get<LocalDungeonState>()!.Death is null);
        Check.Equal(checked((uint)target.Account.Selected!.Stats.Get("hp_max")),target.Account.Selected.Gameplay.Progression.Hp);
        writes=f.Store.Commits;Check.True((await f.Coordinator.ExecuteAsync(target.Identity,new LocalCoinRevivalCommand(target.Identity.Character))).Accepted);Check.Equal(writes,f.Store.Commits);
        Check.True((await f.Coordinator.ExecuteAsync(target.Identity,command)).Accepted);f.Clock.Advance(TimeSpan.FromSeconds(10));
        var timeout=await f.Coordinator.ExecuteAsync(f.Leader,new LocalEvildomWarClockCommand(before.ChallengeId));Check.True(timeout.Accepted,timeout.Reason??timeout.Status);
        Check.Equal(LocalDungeonPhase.Ready,timeout.Runtime!.Run.Phase);
        Check.True(!(await f.Coordinator.ExecuteAsync(target.Identity,new LocalEvildomWarFailCommand())).Accepted);
        Check.True(!(await f.Coordinator.ExecuteAsync(target.Identity,new LocalCoinRevivalCommand(target.Identity.Character))).Accepted);
        var leader=f.Players.Single(p=>p.Identity==f.Leader);
        Check.True((await f.Coordinator.ExecuteAsync(f.Leader,new LocalPlayerDeathCommand(1,2,f.Leader.Character))).Accepted);
        Check.True(!(await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonReturnCommand())).Accepted);
        var survivors=f.Players.Where(p=>p!=target&&p!=leader).ToArray();
        var moved=await f.Coordinator.ExecuteAsync(survivors[0].Identity,new LocalDungeonMoveCommand(1,0));
        Check.True(moved.Accepted,moved.Reason??"survivor could not lead the room with two dead members");
        foreach(var p in survivors)Check.True((await f.Coordinator.ExecuteAsync(p.Identity,new LocalDungeonLoadedCommand())).Accepted);
        Check.Equal(LocalDungeonPhase.Ready,f.Coordinator.For(f.Leader)!.Run.Phase);
        Check.True(target.Session.Snapshot.Get<LocalDungeonState>()!.Death is not null);
        ushort nextActor=LocalDungeonNavigation.ActorBase(f.Coordinator.For(f.Leader)!.Run);
        BinaryPrimitives.WriteUInt32LittleEndian(body,nextActor);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),survivors[0].Identity.Character);
        var nextKill=await f.Coordinator.ExecuteAsync(survivors[0].Identity,new LocalDungeonDeathCommand(nextActor,survivors[0].Identity.Character,[..body]));
        Check.True(nextKill.Accepted,nextKill.Reason??"fallen member blocked a survivor's next-room kill");
        f.Clock.Advance(TimeSpan.FromSeconds(10));
        foreach(var p in survivors)
            Check.True((await f.Coordinator.ExecuteAsync(p.Identity,new LocalPlayerDeathCommand(1,2,p.Identity.Character))).Accepted);
        Check.Equal(LocalDungeonPhase.Ready,(await f.Tick()).Runtime!.Run.Phase);
        f.Clock.Advance(TimeSpan.FromSeconds(10));timeout=await f.Tick();
        Check.Equal("Retreated",timeout.Status);Check.Equal(LocalDungeonPhase.Idle,timeout.Runtime!.Run.Phase);
        Check.Equal(before.Progress!.StartedAtTimestamp,timeout.Runtime.Progress!.StartedAtTimestamp);
        Check.Equal((ushort)70,target.Account.Selected.Gameplay.Progression.Fatigue);Check.Equal(2L,target.Session.Snapshot.Get<LocalAssetsSnapshot>()!.Coin);
        Check.True(target.Account.Selected.Gameplay.Progression.Hp>0);Check.True(f.Players.All(p=>p.Session.Snapshot.Get<LocalDungeonState>()!.Phase==LocalDungeonPhase.Idle));
    }
    private static async Task MissingCombat()
    {
        await using var f=await Fixture.Create(2,combatReady:false);var before=f.Players[0].Account;
        Check.True(!(await f.Start()).Accepted);Check.Equal(0,f.Store.Prepares);Check.Equal(0,f.Store.Commits);
        Check.True(ReferenceEquals(before,f.Players[0].Account));Check.True(!f.Coordinator.Contains(f.Leader.Session.Id));
    }
    private static async Task ScriptRemoval()
    {
        await using var f=await Fixture.Create(2);await f.Run();await f.Select();await f.Enter();await f.Load();
        var before=f.Coordinator.For(f.Leader)!;int writes=f.Store.Commits;
        var body=new byte[74];BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),ushort.MaxValue);
        var result=await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonDeathCommand(0,ushort.MaxValue,body.ToImmutableArray()));
        Check.True(result.Accepted,result.Reason??result.Status);Check.Equal(0,result.Members.Length);Check.Equal(writes,f.Store.Commits);
        Check.True(ReferenceEquals(before,f.Coordinator.For(f.Leader)));Check.True(!before.Run.DungeonCleared);
    }
    private static async Task ObjectConfirmation()
    {
        await using var f=await Fixture.Create(2);
        LocalEvildomWarDungeonDefinition Scene(LocalEvildomWarDungeonDefinition d)
        {var room=new LocalDungeonRoom(0,0,d.DungeonId,[new(42,95,3)]);return d with {Dungeon=d.Dungeon with {Start=room,Rooms=[room]}};}
        f.Resources.Mode=f.Resources.Mode with {Dungeons=f.Resources.Mode.Dungeons.Select(Scene).ToImmutableArray(),HiddenDungeon=Scene(f.Resources.Mode.HiddenDungeon)};
        await f.Run();await f.Select();await f.Enter();await f.Load();var run=f.Coordinator.For(f.Leader)!.Run;
        ushort actor=LocalDungeonNavigation.ActorBase(run);var confirmation=new byte[39];BinaryPrimitives.WriteUInt16LittleEndian(confirmation,f.Leader.Character);
        BinaryPrimitives.WriteUInt16LittleEndian(confirmation.AsSpan(2),actor);
        var query=new LocalDungeonBossConfirmationCommand(actor,f.Leader.Character,confirmation.ToImmutableArray());int writes=f.Store.Commits;
        Check.True((await f.Coordinator.ExecuteAsync(f.Leader,query)).Accepted);Check.Equal(writes,f.Store.Commits);Check.True(!f.Coordinator.For(f.Leader)!.Run.DungeonCleared);
        var body=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(body,actor);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),f.Leader.Character);
        Check.True((await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonDeathCommand(actor,f.Leader.Character,body.ToImmutableArray()))).Accepted);
        var cleared=f.Coordinator.For(f.Leader)!;Check.Equal(LocalDungeonPhase.Idle,cleared.Run.Phase);writes=f.Store.Commits;
        Check.True((await f.Coordinator.ExecuteAsync(f.Leader,query)).Accepted);Check.Equal(writes,f.Store.Commits);
        Check.True(ReferenceEquals(cleared,f.Coordinator.For(f.Leader)));
        Check.True(!(await f.Coordinator.ExecuteAsync(f.Leader,query with {Actor=unchecked((ushort)(actor+1))})).Accepted);
    }

    private static async Task CombatExpiry()
    {
        await using var f=await Fixture.Create(2);
        LocalEvildomWarDungeonDefinition Scene(LocalEvildomWarDungeonDefinition d)
        {var room=new LocalDungeonRoom(0,0,d.DungeonId,[new(42,95,3)]);return d with {Dungeon=d.Dungeon with {Start=room,Rooms=[room]}};}
        f.Resources.Mode=f.Resources.Mode with {Dungeons=f.Resources.Mode.Dungeons.Select(Scene).ToImmutableArray(),HiddenDungeon=Scene(f.Resources.Mode.HiddenDungeon)};
        await f.Run();await f.Select();await f.Enter();await f.Load();f.Clock.Advance(TimeSpan.FromSeconds(2999));
        ushort actor=LocalDungeonNavigation.ActorBase(f.Coordinator.For(f.Leader)!.Run);
        byte[] body=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(body,actor);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),f.Leader.Character);
        f.Store.AssetsRead=()=>{f.Store.AssetsRead=null;f.Clock.Advance(TimeSpan.FromSeconds(2));};
        var result=await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonDeathCommand(actor,f.Leader.Character,body.ToImmutableArray()));
        Check.True(!result.Accepted);Check.Equal("ChallengeExpired",result.Status);Check.Equal(1,f.Store.Commits);
        Check.True(!f.Coordinator.Contains(f.Leader.Session.Id));Check.Equal(LocalDungeonPhase.Idle,f.Players[0].Session.Snapshot.Get<LocalDungeonState>()!.Phase);
    }

    private static async Task ObjectCombat(bool deadFollower=false)
    {
        await using var f=await Fixture.Create(0);
        if(deadFollower)foreach(var player in f.Players)await player.Change(c=>c with {Stats=new(ImmutableDictionary<string,long>.Empty.Add("hp_max",100).Add("mp_max",100))},f.Store);
        LocalEvildomWarDungeonDefinition Scene(LocalEvildomWarDungeonDefinition d)
        {
            var room=new LocalDungeonRoom(0,0,d.DungeonId,[new(42,95,3)]){PassiveObjectCodes=[109049759]};
            return d with {Dungeon=d.Dungeon with {Start=room,Rooms=[room],BossX=0,BossY=0,EvildomClearCondition=new(true,109049759,1)}};
        }
        f.Resources.Mode=f.Resources.Mode with {Dungeons=f.Resources.Mode.Dungeons.Select(Scene).ToImmutableArray(),HiddenDungeon=Scene(f.Resources.Mode.HiddenDungeon)};
        await f.Run();await f.Select();await f.Enter();await f.Load();
        var run=f.Coordinator.For(f.Leader)!.Run;ushort actor=LocalDungeonNavigation.ActorBase(run);
        byte[] body=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(body,actor);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),f.Leader.Character);
        Check.True((await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonDeathCommand(actor,f.Leader.Character,body.ToImmutableArray()))).Accepted);
        Check.True(!f.Coordinator.For(f.Leader)!.Run.DungeonCleared);Check.Equal(2,f.Store.Commits);
        if(deadFollower)Check.True((await f.Coordinator.ExecuteAsync(f.Players[1].Identity,new LocalPlayerDeathCommand(10,20,f.Players[1].Identity.Character))).Accepted);
        int beforeClear=f.Store.Commits;
        BinaryPrimitives.WriteUInt32LittleEndian(body,109049759);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),ushort.MaxValue);
        var report=new LocalDungeonDeathCommand(109049759,ushort.MaxValue,body.ToImmutableArray());
        body[10]=1;Check.True(!(await f.Coordinator.ExecuteAsync(f.Leader,report with {CompleteBody=body.ToImmutableArray()})).Accepted);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),f.Leader.Character);
        Check.True(!(await f.Coordinator.ExecuteAsync(f.Leader,report with {ReportedOwnerKey=f.Leader.Character,CompleteBody=body.ToImmutableArray()})).Accepted,
            "A wide objective cannot borrow a player-owned monster death source");
        f.Store.CommitError=new LocalEntryPersistenceException("object-clear",new IOException("rollback"));
        Check.True(!(await f.Coordinator.ExecuteAsync(f.Leader,report)).Accepted);Check.Equal(beforeClear,f.Store.Commits);
        Check.True(!f.Coordinator.For(f.Leader)!.Run.DungeonCleared);f.Store.CommitError=null;
        var result=await f.Coordinator.ExecuteAsync(f.Leader,report);Check.True(result.Accepted,result.Reason??result.Status);
        Check.Equal(LocalDungeonPhase.Idle,result.Runtime!.Run.Phase);Check.Equal(beforeClear+1,f.Store.Commits);
        if(deadFollower)Check.Equal(100U,f.Players[1].Account.Selected!.Gameplay.Progression.Hp);
        foreach(var projection in result.Members)Check.True(((LocalEvildomWarSceneClearOutcome)projection.Outcome).Combat.Run.DeadPassiveObjects.Contains((0,0,109049759)));
        Check.True(!(await f.Coordinator.ExecuteAsync(f.Leader,report)).Accepted);Check.Equal(beforeClear+1,f.Store.Commits);
    }

    private static async Task Combat()
    {
        await using var f=await Fixture.Create(0);
        LocalEvildomWarDungeonDefinition Scene(LocalEvildomWarDungeonDefinition d)
        {
            var room=new LocalDungeonRoom(0,0,d.DungeonId,[new(42,95,3)]);
            return d with {Dungeon=d.Dungeon with {Start=room,Rooms=[room],BossX=0,BossY=0}};
        }
        f.Resources.Mode=f.Resources.Mode with {Dungeons=f.Resources.Mode.Dungeons.Select(Scene).ToImmutableArray(),HiddenDungeon=Scene(f.Resources.Mode.HiddenDungeon)};
        await f.Run();await f.Select();await f.Enter();await f.Load();
        ushort actor=LocalDungeonNavigation.ActorBase(f.Coordinator.For(f.Leader)!.Run);
        byte[] bytes=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(bytes,actor);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4),f.Players[1].Account.Selected!.Id);
        var report=new LocalDungeonDeathCommand(actor,f.Players[1].Account.Selected!.Id,bytes.ToImmutableArray());
        var rejected=await f.Coordinator.ExecuteAsync(f.Players[1].Identity,report with {ReportedOwnerKey=500});
        Check.True(!rejected.Accepted);Check.Equal(1,f.Store.Commits);
        var result=await f.Coordinator.ExecuteAsync(f.Players[1].Identity,report);Check.True(result.Accepted,result.Reason??result.Status);
        Check.Equal(2,f.Store.Commits);Check.Equal(4,result.Members.Length);
        foreach(var player in f.Players)
        {
            Check.Equal(LocalDungeonPhase.Idle,player.Session.Snapshot.Get<LocalDungeonState>()!.Phase);
            var run=((LocalEvildomWarSceneClearOutcome)result.Members.Single(m=>m.Identity.Session==player.Session).Outcome).Combat.Run;
            Check.True(run.DeadActors.Contains(actor));Check.True(run.DungeonCleared);
            var assets=player.Session.Snapshot.Get<LocalAssetsSnapshot>()!;
            var receipt=assets.Receipts[LocalDungeonCombatRules.DeathKey(run,run.Scene!,actor)];
            var input=System.Text.Json.JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(receipt.Input)!;
            Check.Equal(Convert.ToBase64String(bytes),input.Body);Check.True(input.EvildomParty is not null);
            Check.True(LocalDungeonCombatRules.ReadCommittedDeath(player.Account,assets,run,run.Scene!,actor).DungeonCleared);
        }
        Check.True(!(await f.Coordinator.ExecuteAsync(f.Players[1].Identity,report)).Accepted);Check.Equal(2,f.Store.Commits);
    }

    private static async Task StaleSceneScope()
    {
        await using var f=await Fixture.Create(2);await f.Run();await f.Select();await f.Enter();await f.Load();
        var before=f.Coordinator.For(f.Leader)!;
        var old=new LocalEvildomWarSceneScope(before.ChallengeId,before.Run.RunId,before.RoomGeneration);
        Check.True((await f.Coordinator.ExecuteAsync(f.Leader,new LocalEvildomWarRetreatCommand(before.Run.RunId))).Accepted);
        await f.Select();await f.Enter();var next=f.Coordinator.For(f.Leader)!;
        Check.True(!(await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonLoadedCommand(),default,old)).Accepted);
        Check.True(!(await f.Coordinator.ExecuteAsync(f.Leader,new LocalEvildomWarRetreatCommand(),default,old)).Accepted);
        Check.True(ReferenceEquals(next,f.Coordinator.For(f.Leader)));Check.Equal(0,next.Loaded.Count);
        await f.Load();Check.Equal(LocalDungeonPhase.Ready,f.Coordinator.For(f.Leader)!.Run.Phase);
    }

    private static async Task StaleIdentity()
    {
        await using var f=await Fixture.Create(2);var stale=f.Leader;
        await f.World.CloseAsync(stale.Session.Id);var player=f.Players[0];
        await player.Publish(player.Channel with {SelectionGeneration=player.Channel.SelectionGeneration+1});
        Check.True((await f.World.SetAsync(f.Leader,f.Settings)).Accepted);Check.True((await f.Start()).Accepted);
        var current=f.Coordinator.For(f.Leader)!;
        var rejected=await f.Coordinator.ExecuteAsync(stale,new LocalEvildomWarStartCommand());Check.True(!rejected.Accepted);
        Check.Equal(0,rejected.Members.Length);Check.True(ReferenceEquals(current,f.Coordinator.For(f.Leader)));
        Check.True(player.Session.Snapshot.Get<LocalEvildomWarMemberState>()!.Current(player.Account,player.Channel));
        Check.Equal(1,f.Store.Commits);
    }
    private sealed class UnexpectedExecutor : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>throw new InvalidOperationException("A shared projection escaped to the individual executor");
    }

    internal sealed class Fixture : IAsyncDisposable
    {
        public LocalPartyWorld World {get;}=new();
        public MemoryStore Store {get;}=new();
        public Catalog Resources {get;}
        public ManualClock Clock {get;}=new();
        public List<Player> Players {get;}=[];
        public bool PeersReady {get;set;}=true;
        public LocalPartyPreferences Settings {get;}
        public LocalPartyIdentity Leader=>Players[0].Identity;
        public LocalEvildomWarCoordinator Coordinator {get;}
        private Fixture(ushort mode,ILocalEvildomWarRewardCatalog? rewardCatalog=null,bool combatReady=true)
        {
            Resources=new(mode);Settings=LocalPartyPreferences.Default with {Capacity=Resources.Mode.MemberCount,Difficulty=5,SemiRaidType=5,SemiRaidMode=mode};
            Coordinator=new(World,Store,Store,Store,Resources,Clock,_=>PeersReady,
                combatReady?new(new CombatQuests(),new CombatProgression(),new CombatExperience()):null,rewardCatalog);
        }
        public static async Task<Fixture> Create(ushort mode,int? count=null,ILocalEvildomWarRewardCatalog? rewardCatalog=null,bool combatReady=true)
        {
            var f=new Fixture(mode,rewardCatalog,combatReady);
            for(ushort i=1;i<=(count??f.Resources.Mode.MemberCount);i++)f.Players.Add(await Player.Create(i,f.Store));
            Check.True((await f.World.SetAsync(f.Leader,f.Settings)).Accepted);
            foreach(var player in f.Players.Skip(1))
            {Check.True((await f.World.InviteAsync(f.Leader,player.Identity,0)).Accepted);Check.True((await f.World.AnswerAsync(player.Identity,f.Leader.Character,true)).Accepted);}
            return f;
        }
        public Task<LocalEvildomWarResult> Start()=>Coordinator.ExecuteAsync(Leader,new LocalEvildomWarStartCommand());
        public Task<LocalEvildomWarResult> Tick()=>Coordinator.ExecuteAsync(Leader,new LocalEvildomWarClockCommand(Coordinator.For(Leader)!.ChallengeId));
        public async Task Run(){Check.True((await Start()).Accepted);Clock.Advance(TimeSpan.FromSeconds(5));Check.True((await Tick()).Accepted);}
        public Task<LocalEvildomWarResult> Select()=>Coordinator.ExecuteAsync(Leader,new LocalDungeonSelectCommand(5417));
        public Task<LocalEvildomWarResult> Enter()=>Coordinator.ExecuteAsync(Leader,new LocalDungeonEnterCommand(5417,true,0));
        public async Task Load(){foreach(var p in Players)Check.True((await Coordinator.ExecuteAsync(p.Identity,new LocalDungeonLoadedCommand())).Accepted);}
        public async ValueTask DisposeAsync(){foreach(var player in Players)await player.Session.DisposeAsync();await World.DisposeAsync();}
    }
    internal sealed class Player(GameSession session)
    {
        public GameSession Session {get;}=session;
        public LocalAccountSnapshot Account=>Session.Snapshot.Get<LocalAccountSnapshot>()!;
        public LocalChannelState Channel=>Session.Snapshot.Get<LocalChannelState>()!;
        public LocalPartyIdentity Identity=>LocalPartyIdentity.CaptureEvildom(Session,54,false)!;
        public static async Task<Player> Create(ushort id,MemoryStore store)
        {
            var session=new GameSession(16,new Publisher());var player=new Player(session);
            var source=LocalEvildomWarAdmissionTests.Source(id);var character=source.Account.Selected!;
            var account=source.Account with {OwnerGuid=session.Id};var assets=source.Assets with {Owner=session.Id};
            await player.Publish(account,assets,new LocalChannelState(LocalChannelKind.SpecialLobby,true,new(67,2,468,208,0))
                {SelectionGeneration=id,SpecialChannelId=54},new LocalDungeonActorSpace(session.Id,id==2?5000:402));
            store.Accounts.Add(account.Account,new(account,assets));return player;
        }
        public Task Publish(params IModuleState[] states)=>Session.SubmitAsync(new PublishCommand(states.ToImmutableArray()));
        public async Task Change(Func<LocalCharacter,LocalCharacter> change,MemoryStore store)
        {var c=change(Account.Selected!);var account=Account with {Selected=c,Characters=[c]};store.Accounts[account.Account]=store.Accounts[account.Account] with {Account=account};await Publish(account);}
    }
    private sealed record PublishCommand(ImmutableArray<IModuleState> StateChanges) : SessionCommand;
    private sealed record Published(ImmutableArray<IModuleState> StateChanges) : IModuleOutcome {public string Status=>"Published";}
    private sealed class Publisher : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {token.ThrowIfCancellationRequested();return ValueTask.FromResult(new CommandEffect("TestPublish",new Published(((PublishCommand)command).StateChanges)));}
    }
    internal sealed class Catalog(ushort mode) : ILocalEvildomWarCatalog
    {
        public LocalEvildomWarModeDefinition Mode {get;set;}=Prepare(mode);
        public ImmutableArray<LocalEvildomWarModeDefinition> Modes=>[Mode];
        public LocalEvildomWarModeDefinition? Get(ushort value)=>value==Mode.Mode?Mode:null;
        public LocalEvildomWarRules Rules=>Mode.Rules;
        private static LocalEvildomWarModeDefinition Prepare(ushort mode)
        {
            var source=LocalEvildomWarAdmissionTests.Mode(mode);
            LocalEvildomWarDungeonDefinition Frozen(LocalEvildomWarDungeonDefinition d)=>d with
                {Dungeon=d.Dungeon with {EntryFatigueCost=0,RoomFatigueCost=0,UsesOrdinaryRewards=false,UsesOrdinaryMonsterDrops=false}};
            return source with {Dungeons=source.Dungeons.Select(Frozen).ToImmutableArray(),HiddenDungeon=Frozen(source.HiddenDungeon)};
        }
        public void SetRooms(bool blocking)
        {
            var source=Mode.Dungeons.Single(d=>d.DungeonId==5417);
            var start=new LocalDungeonRoom(0,0,1001,[new(200,100,0,blocking)]);
            var middle=new LocalDungeonRoom(1,0,1002,[new(201,100,0,false)]);var last=new LocalDungeonRoom(3,3,1003,[]);
            var definition=source.Dungeon with {Start=start,Rooms=[start,middle,last],Warps=[new(0,0,3,3),new(3,3,0,0),new(1,0,3,3)]};
            Mode=Mode with {Dungeons=Mode.Dungeons.SetItem(Mode.Dungeons.IndexOf(source),source with {Dungeon=definition}),
                HiddenDungeon=Mode.HiddenDungeon with {Dungeon=definition with {Id=Mode.HiddenDungeon.DungeonId}}};
        }
    }
    internal sealed class ManualClock : TimeProvider
    {
        private long _now;
        public override long TimestampFrequency=>TimeSpan.TicksPerSecond;
        public override long GetTimestamp()=>_now;
        public override DateTimeOffset GetUtcNow()=>LocalEvildomWarAdmissionTests.Now.ToUniversalTime()+TimeSpan.FromTicks(_now);
        public void Advance(TimeSpan interval)=>_now+=interval.Ticks;
    }
    internal sealed class CombatQuests : ILocalQuestCatalog
    {
        public ImmutableArray<LocalQuestDefinition> All=>[];
        public LocalQuestDefinition? Get(ushort id)=>null;
        public uint ExperienceReward(LocalQuestDefinition quest,byte level)=>0;
    }
    internal sealed class CombatProgression : ILocalProgressionCatalog
    {
        public long ThresholdForNext(byte level)=>long.MaxValue;
        public ushort SkillPointsAtLevel(byte level)=>0;
        public LocalCharacterStats Growth(byte job,byte level,byte growType,LocalCharacterStats saved)=>saved;
    }
    internal sealed class CombatExperience : ILocalDungeonExperienceCatalog
    {
        public string Hash=>new('E',64);
        public uint Reward(uint monsterLevel,uint playerLevel,uint type,decimal multiplier)=>25;
    }

    internal sealed class MemoryStore : ILocalEntryStore,ILocalAssetsStore,ILocalEvildomWarStore
    {
        public Dictionary<string,LocalPartyDungeonMemberResult> Accounts {get;}=[];
        public int Prepares {get;private set;}
        public int Commits {get;private set;}
        public Exception? CommitError {get;set;}
        public Action? Prepared {get;set;}
        public Action? AssetsRead {get;set;}
        public Task ValidateLocalCharacterAsync(LocalAccountSnapshot expected,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if(!Accounts.TryGetValue(expected.Account,out var actual)||actual.Account.OwnerGuid!=expected.OwnerGuid
                ||actual.Account.Epoch!=expected.Epoch||actual.Account.Phase!=expected.Phase||actual.Account.Selected?.Id!=expected.Selected?.Id
                ||actual.Account.Selected?.Revision!=expected.Selected?.Revision)throw new LocalEntryLeaseException();
            return Task.CompletedTask;
        }
        public async Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)
        {await ValidateLocalCharacterAsync(expected,token);AssetsRead?.Invoke();return Accounts[expected.Account].Assets;}
        public ValueTask<IPreparedLocalPartyDungeonWrite> PrepareAdmissionAsync(ImmutableArray<LocalEvildomWarAdmissionMember> members,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();LocalEvildomWarAdmissionRules.ValidateMembers(members);Prepares++;
            var proposed=members.Select(m=>
            {
                long revision=m.Before.Revision+1;
                var assets=m.Plan.Assets with {Revision=revision,Receipts=m.Plan.Assets.Receipts.ToImmutableDictionary(p=>p.Key,p=>p.Value.Revision==0?p.Value with {Revision=revision}:p.Value)};
                return new LocalPartyDungeonMemberResult(LocalAssetsRules.ProposedGameplayAccount(m.Expected,m.Before,m.Plan.Character,assets),assets);
            }).ToImmutableArray();Prepared?.Invoke();
            return ValueTask.FromResult<IPreparedLocalPartyDungeonWrite>(new Write(this,proposed));
        }
        public ValueTask<IPreparedLocalPartyDungeonWrite> PrepareCombatAsync(ImmutableArray<LocalEvildomWarCombatMember> members,CancellationToken token)
        {
            LocalEvildomWarCombatRules.ValidateMembers(members);Prepares++;
            var proposed=members.Select(plan=>Materialize(plan.Expected,plan.Before,plan.Character,plan.Assets)).ToImmutableArray();
            Prepared?.Invoke();return ValueTask.FromResult<IPreparedLocalPartyDungeonWrite>(new Write(this,proposed));
        }
        public ValueTask<IPreparedLocalPartyDungeonWrite> PrepareLifecycleAsync(ImmutableArray<LocalEvildomWarLifeMember> members,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();foreach(var member in members)member.Validate();Prepares++;
            var proposed=members.Select(m=>
            {
                long revision=m.Before.Revision+1;
                var assets=m.Assets with {Revision=revision,Receipts=m.Assets.Receipts.ToImmutableDictionary(p=>p.Key,p=>p.Value.Revision==0?p.Value with {Revision=revision}:p.Value)};
                return new LocalPartyDungeonMemberResult(LocalAssetsRules.ProposedGameplayAccount(m.Expected,m.Before,m.Character,assets),assets);
            }).ToImmutableArray();Prepared?.Invoke();return ValueTask.FromResult<IPreparedLocalPartyDungeonWrite>(new Write(this,proposed));
        }
        public ValueTask<IPreparedLocalPartyDungeonWrite> PrepareRewardClaimsAsync(ImmutableArray<LocalEvildomWarRewardClaimMember> members,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();LocalEvildomWarRewardClaimRules.ValidateMembers(members);Prepares++;
            var proposed=members.Select(plan=>Materialize(plan.Expected,plan.Before,plan.Character,plan.Assets)).ToImmutableArray();
            Prepared?.Invoke();return ValueTask.FromResult<IPreparedLocalPartyDungeonWrite>(new Write(this,proposed));
        }
        private static LocalPartyDungeonMemberResult Materialize(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot planned)
        {
                long revision=before.Revision+1;
                var assets=LocalItemRules.WithItems(planned,LocalItemRules.All(planned)
                    .Select(row=>row.InstanceId==Guid.Empty?row with {InstanceId=Guid.NewGuid()}:row)) with {Revision=revision};
                var grants=LocalAssetMutations.Granted(before,assets);
                assets=LocalReceiptChanges.MapNewReceipts(before,assets,receipt=>receipt with
                    {Revision=revision,Grants=LocalReceiptChanges.MaterializedGrants(receipt,assets,grants),PlannedGrants=default});
                var materializedCharacter=character with {Gameplay=character.Gameplay.MaterializePendingAssets(Guid.NewGuid).MaterializeSpecialAssets(Guid.NewGuid,()=>1)};
                assets=LocalReceiptChanges.MapNewReceipts(before,assets,receipt=>receipt.SpecialGrants.IsDefault?receipt:receipt with
                    {SpecialGrants=LocalSpecialReceiptRules.Materialize(receipt.SpecialGrants,character.Gameplay,materializedCharacter.Gameplay)});
                return new LocalPartyDungeonMemberResult(LocalAssetsRules.ProposedGameplayAccount(expected,before,materializedCharacter,assets),assets);
        }
        private sealed class Write(MemoryStore store,ImmutableArray<LocalPartyDungeonMemberResult> members) : IPreparedLocalPartyDungeonWrite
        {
            public ImmutableArray<LocalPartyDungeonMemberResult> ProposedMembers=>members;
            public void Commit(){if(store.CommitError is {} error)throw error;foreach(var m in members)store.Accounts[m.Account.Account]=m;store.Commits++;}
            public void Dispose() { }
        }
        public Task InitializeLocalEntryAsync(CancellationToken token)=>throw new NotSupportedException();
        public Task<LocalAccountSnapshot> ReadLocalEntryAsync(Guid owner,long epoch,CancellationToken token)=>Task.FromResult(Accounts.Values.Single(a=>a.Account.OwnerGuid==owner&&a.Account.Epoch==epoch).Account);
        public ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid owner,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareCreateAsync(LocalAccountSnapshot expected,string name,LocalCharacterTemplate template,uint created,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareSaveAsync(LocalAccountSnapshot expected,LocalAccountSnapshot next,bool releaseOwner,CancellationToken token)=>throw new NotSupportedException();
        public Task ReleaseOwnerAsync(Guid owner,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)=>throw new InvalidOperationException("Shared runtime opened an individual writer");
    }
}
