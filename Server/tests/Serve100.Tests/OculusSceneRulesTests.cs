using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static class OculusSceneRulesTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()=>[];
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Oculus retained scenes redraw ordinary actors and remove only committed named source indices across two continuations",Continuations);
        yield return("Oculus scene rules reject forged histories bindings definitions receipts dead players and exhausted identities",Refusals);
        yield return("Oculus scene rules resolve four floor starts without claiming a native warp and retain legacy proof helpers",FloorBoundaries);
    }

    private sealed class Fixture(OculusPartyTests.Fixture inner,LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalOculusModeDefinition mode,LocalOculusState party,LocalDungeonState run,LocalDungeonActorSpace actors):IAsyncDisposable
    {
        public OculusPartyTests.Fixture Inner {get;}=inner;
        public LocalAccountSnapshot Account {get;private set;}=account;
        public LocalAssetsSnapshot Assets {get;private set;}=assets;
        public LocalOculusModeDefinition Mode {get;}=mode;
        public LocalOculusState Party {get;set;}=party;
        public LocalDungeonState Run {get;set;}=run;
        public LocalDungeonActorSpace Actors {get;set;}=actors;
        public static async Task<Fixture> Create()
        {
            var inner=await OculusPartyTests.Fixture.Create(mySql:true);
            try
            {
                await inner.EnterOwner();var account=inner.Account;var assets=await inner.AssetsStore.ReadAssetsAsync(account,inner.Token);
                var start=new LocalDungeonRoom(0,0,200,[new(10,100,0),new(70,100,0),new(70,100,0),new(11,100,0)]);
                LocalDungeonRoom[] rooms=[start,new(5,0,201,[]),new(6,0,202,[new(20,100,0),new(71,100,0),new(20,100,0)]),
                    new(0,3,203,[new(30,100,0)]),new(5,3,204,[new(40,100,0)])];
                var original=inner.Catalog.Get(2)!;
                var definition=original.Dungeon with {Start=start,Rooms=rooms.ToImmutableArray(),BossX=5,BossY=3,
                    ResourceHash=new('F',64),DisableExperience=true,DisableDrops=true,DisableClearReward=true};
                var mode=original with {Dungeon=definition,StartMaps=[new(0,0),new(5,0),new(0,3),new(5,3)],
                    Rules=original.Rules with {GrimSeekers=[new(70,2514),new(71,2715)],KillTimeoverBonuses=[new(70,20)]}};
                var character=account.Selected!;
                var party=new LocalOculusState(account.OwnerGuid,account.Epoch,character.Id,1,Guid.NewGuid(),1,2,
                    LocalOculusPhase.Starting,0,[],0,mode.SourceHash){Members=[character.Id]};
                var allocation=new LocalDungeonActorSpace(account.OwnerGuid).Reserve(account.OwnerGuid,definition);
                var run=new LocalDungeonState(account.OwnerGuid,account.Epoch,character.Id,LocalDungeonPhase.Loading,-63,
                    [definition.Id],definition,7){RunId=party.PartyId,ActorFirst=allocation.First,Room=start,StartedAtTimestamp=1000,RewardLevel=100};
                var scenes=LocalOculusSceneRules.Start(run);
                var plan=LocalOculusEntryRules.Plan(account,assets,party,mode,run,inner.Clock);
                using(var write=await inner.AssetsStore.PrepareGameplayChangeAsync(account,assets,plan.Character,plan.Assets,inner.Token))
                {write.Commit();account=write.ProposedAccount;assets=write.ProposedAssets;}
                party=party with {Phase=LocalOculusPhase.Running,Scenes=scenes,Ritual=LocalOculusRitualRules.Start(mode,1000,1000)};
                var result=new Fixture(inner,account,assets,mode,party,run,allocation.Next);result.LoadAt(0,0);return result;
            }
            catch{await inner.DisposeAsync();throw;}
        }
        // A pure rules fixture places an already confirmed room. It does not
        // issue C45 or prove any original-client inter-floor warp request.
        public void LoadAt(byte x,byte y)
        {
            var room=LocalDungeonNavigation.OrderedRooms(Run.Definition!).Single(value=>value.X==x&&value.Y==y);
            Run=Run with {Room=room,Phase=LocalDungeonPhase.Ready,Visited=Run.Visited.Add((x,y)),
                InitializedRooms=Run.InitializedRooms.Add((x,y))};
        }
        public async Task Kill(int index)
        {
            ushort actor=checked((ushort)(LocalDungeonNavigation.ActorBase(Run)+index));byte[] body=new byte[88];
            BinaryPrimitives.WriteUInt32LittleEndian(body,actor);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),Account.Selected!.Id);body[30]=1;
            var snapshot=new SessionSnapshot(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
                .Add(typeof(LocalAccountSnapshot),Account).Add(typeof(LocalAssetsSnapshot),Assets).Add(typeof(LocalDungeonState),Run));
            var combat=new LocalDungeonCombatExecutor(Inner.AssetsStore,new LocalGameplayRulesTests.QuestCatalog(),
                new LocalGameplayRulesTests.ProgressionCatalog(),new NoExperience(),new Unused(),true);
            var effect=await combat.ExecuteAsync(new LocalDungeonDeathCommand(actor,Account.Selected!.Id,body.ToImmutableArray()),
                new(Account.OwnerGuid,snapshot),Inner.Token);
            using var prepared=effect.Prepared??throw new InvalidOperationException("Scene fixture death was not prepared");
            var outcome=(LocalDungeonCombatOutcome)prepared.Success.Outcome!;Check.Equal(LocalDungeonCombatStatus.Accepted,outcome.Result);
            Check.True(prepared.Commit() is null);Account=outcome.Account;Assets=outcome.Assets!;Run=outcome.Run;
        }
        public void Park()=>Party=Party with {Scenes=Party.Scenes! with {Parked=Run,ResumeSelected=true}};
        public LocalOculusResumePlan Continue()
        {
            Park();var result=LocalOculusSceneRules.Resume(Account,Assets,Party,Mode,Run,Actors);
            Party=Party with {Scenes=result.Scenes};Run=result.Run;Actors=result.Actors;return result;
        }
        public ValueTask DisposeAsync()=>Inner.DisposeAsync();
    }
    private sealed class NoExperience:ILocalDungeonExperienceCatalog
    {public string Hash=>new('E',64);public uint Reward(uint monsterLevel,uint playerLevel,uint type,decimal multiplier)=>0;}
    private sealed class Unused:ICommandExecutor
    {public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)=>throw new InvalidOperationException("Unexpected scene fixture fallback");}

    private static async Task Continuations()
    {
        await using var f=await Fixture.Create();var admission=f.Party.Scenes!.Admission;
        await f.Kill(1);await f.Kill(0);f.LoadAt(6,0);await f.Kill(0);await f.Kill(1);
        f.Run=f.Run with {DeathCycle=7,NextGroundSlot=9};var parked=f.Run;
        long revision=f.Assets.Revision;int receiptCount=f.Assets.Receipts.Count;ushort fatigue=f.Account.Selected!.Gameplay.Progression.Fatigue;
        var first=f.Continue();Check.Equal(2U,first.Scenes.Generation);Check.Equal(1,first.Scenes.Previous.Length);
        Check.Equal(admission,first.Scenes.Admission);Check.Equal(parked,first.Scenes.Previous[0].Run);
        Check.True(first.Scenes.Parked is null&&!first.Scenes.ResumeSelected);
        Check.Equal(parked.RunId,first.Run.RunId);Check.Equal(parked.Seed,first.Run.Seed);Check.Equal(parked.StartedAtTimestamp,first.Run.StartedAtTimestamp);
        Check.Equal(parked.DeathCycle,first.Run.DeathCycle);Check.Equal(parked.NextGroundSlot,first.Run.NextGroundSlot);
        Check.True(first.Run.MonsterExperienceTotals.SequenceEqual(parked.MonsterExperienceTotals));
        Check.Equal((byte)5,first.Run.Room!.X);Check.Equal((byte)0,first.Run.Room!.Y);Check.Equal(201U,first.Run.Room!.MapId);
        Check.Equal((byte)0,first.Run.Definition!.Start.X);Check.Equal((byte)0,first.Run.Definition!.Start.Y);
        Check.True(first.Run.Definition!.Start.Monsters.Select(monster=>monster.Code).SequenceEqual(new uint[]{10,70,11}));
        Check.True(first.Scenes.Bindings.Where(binding=>binding.X==0&&binding.Y==0).Select(binding=>binding.SourceIndex).SequenceEqual(new[]{0,2,3}));
        Check.True(first.Run.Definition!.ResourceHash!=f.Mode.Dungeon.ResourceHash&&first.Run.Definition.ResourceHash.Length==64);
        Check.True(first.Run.ActorFirst>parked.ActorFirst&&first.Run.DeadActors.IsEmpty&&first.Run.DeadPassiveObjects.IsEmpty
            &&first.Run.GroundDrops.IsEmpty&&first.Run.InitializedRooms.IsEmpty&&first.Run.InitializedLayers.IsEmpty);
        Check.True(first.Run.ClearedRooms.Contains((5,0)));Check.Equal(LocalDungeonPhase.Loading,first.Run.Phase);
        Check.Equal(revision,f.Assets.Revision);Check.Equal(receiptCount,f.Assets.Receipts.Count);Check.Equal(fatigue,f.Account.Selected!.Gameplay.Progression.Fatigue);
        LocalOculusSceneRules.Validate(f.Account,f.Assets,f.Party,f.Mode,f.Run);
        foreach(var source in LocalOculusSceneRules.Sources(f.Party,f.Run).Where(source=>!source.DeadActors.IsEmpty))
            foreach(var room in LocalDungeonNavigation.OrderedRooms(source.Definition!))
                foreach(ushort actor in source.DeadActors.Where(actor=>actor>=LocalDungeonNavigation.ActorBase(source with {Room=room})
                    &&actor<LocalDungeonNavigation.ActorBase(source with {Room=room})+room.Monsters.Length))
                    _=LocalDungeonCombatRules.ReadCommittedDeath(f.Account,f.Assets,source,room,actor);
        // The identical-code survivor is source index2, not the old dead index1.
        f.LoadAt(0,0);await f.Kill(1);var second=f.Continue();Check.Equal(3U,second.Scenes.Generation);
        Check.Equal(2,second.Scenes.Previous.Length);Check.True(second.Run.Definition!.Start.Monsters.Select(monster=>monster.Code).SequenceEqual(new uint[]{10,11}));
        Check.True(second.Scenes.Bindings.Where(binding=>binding.X==0&&binding.Y==0).Select(binding=>binding.SourceIndex).SequenceEqual(new[]{0,3}));
        Check.True(second.Run.Definition!.ResourceHash!=first.Run.Definition!.ResourceHash&&second.Run.ActorFirst>first.Run.ActorFirst);
        Check.Equal(3,LocalOculusSceneRules.Sources(f.Party,f.Run).Count());Check.Equal(admission,LocalOculusSceneRules.Admission(f.Party,f.Run));
        Check.Equal(revision+1,f.Assets.Revision);Check.Equal(fatigue,f.Account.Selected!.Gameplay.Progression.Fatigue);
    }

    private static async Task Refusals()
    {
        await using var f=await Fixture.Create();await f.Kill(1);f.Continue();f.LoadAt(5,0);f.Park();
        var party=f.Party;var run=f.Run;var scenes=party.Scenes!;
        void Reject(LocalOculusState value,LocalDungeonState? current=null,LocalAssetsSnapshot? assets=null)
            =>Check.Throws<InvalidDataException>(()=>LocalOculusSceneRules.Validate(f.Account,assets??f.Assets,value,f.Mode,current??run));
        Reject(party,run with {Seed=run.Seed+1});Reject(party,run with {StartedAtTimestamp=run.StartedAtTimestamp+1});
        Reject(party,run with {ActorFirst=scenes.Admission.ActorFirst});
        Reject(party,run with {Definition=run.Definition! with {DisableDrops=false}});
        Reject(party,run with {Room=run.Room! with {MapId=999}});
        Reject(party with {Scenes=scenes with {Bindings=scenes.Bindings.SetItem(0,scenes.Bindings[0] with {SourceIndex=1})}});
        Reject(party with {Scenes=scenes with {Generation=1,Previous=[]}});
        var old=scenes.Previous[0];
        Reject(party with {Scenes=scenes with {Previous=[old with {Run=old.Run with {DeadActors=ImmutableHashSet<ushort>.Empty}}]}});
        string key=LocalDungeonCombatRules.DeathKey(old.Run,old.Run.Definition!.Start,checked((ushort)(old.Run.ActorFirst+1)));
        Reject(party,assets:f.Assets with {Receipts=f.Assets.Receipts.Remove(key)});
        Reject(party with {Scenes=scenes with {Generation=130,Previous=Enumerable.Repeat(old,129).ToImmutableArray()}});
        void ResumeReject(LocalOculusState value,LocalOculusModeDefinition? mode=null,LocalDungeonActorSpace? actors=null,LocalAccountSnapshot? account=null)
            =>Check.Throws<InvalidDataException>(()=>LocalOculusSceneRules.Resume(account??f.Account,f.Assets,value,mode??f.Mode,run,actors??f.Actors));
        ResumeReject(party with {Scenes=scenes with {ResumeSelected=false}});
        ResumeReject(party,f.Mode with {StartMaps=[]});
        ResumeReject(party,f.Mode with {StartMaps=[new(5,0),new(6,0)]});
        ResumeReject(party,f.Mode with {StartMaps=[new(7,0)]});
        ResumeReject(party,actors:f.Actors with {Owner=Guid.NewGuid()});
        ResumeReject(party,actors:f.Actors with {NextActor=ushort.MaxValue-1});
        var character=f.Account.Selected!;
        ResumeReject(party,account:f.Account with {Selected=character with {Gameplay=character.Gameplay with {Progression=character.Gameplay.Progression with {Hp=0}}}});
        var dead=run with {Death=new(1,2,0,1234,"synthetic-player-death")};
        Check.Throws<InvalidDataException>(()=>LocalOculusSceneRules.Resume(f.Account,f.Assets,party with {Scenes=scenes with {Parked=dead}},f.Mode,dead,f.Actors));
        Check.Throws<InvalidDataException>(()=>LocalOculusSceneRules.Start(run));
        // Merely possessing the old admission does not authorize an ended run.
        var ended=f.Assets with {Receipts=f.Assets.Receipts.Add(LocalOculusEntryRules.EndKey(run.RunId),
            new(LocalOculusEntryRules.EndKey(run.RunId),"{}","ended",Revision:f.Assets.Revision))};
        Reject(party,assets:ended);
    }

    private static async Task FloorBoundaries()
    {
        await using var f=await Fixture.Create();
        foreach(var point in new (byte X,byte Y)[]{(0,0),(6,0),(0,3),(5,3)})
        {
            f.LoadAt(point.X,point.Y);var original=f.Run;byte floor=new LocalOculusGridPosition(point.X,point.Y).Floor;
            var plan=f.Continue();var expected=f.Mode.StartMaps.Single(start=>start.Floor==floor);
            Check.Equal(expected.X,plan.Run.Room!.X);Check.Equal(expected.Y,plan.Run.Room!.Y);
            Check.Equal(original.RunId,plan.Run.RunId);Check.Equal(original.Seed,plan.Run.Seed);
        }
        Check.Equal(5U,f.Party.Scenes!.Generation);
        var active=f.Run;f.LoadAt(active.Room!.X,active.Room!.Y);f.Park();
        Check.Equal(f.Run,LocalOculusSceneRules.EffectiveRun(f.Party,LocalDungeonState.Empty));
        Check.Equal(active,LocalOculusSceneRules.EffectiveRun(null,active));Check.True(LocalOculusSceneRules.EffectiveRun(null,null) is null);
        Check.True(LocalOculusSceneRules.EffectiveRun(null,LocalDungeonState.Empty) is null);
        var admission=f.Party.Scenes!.Admission;var legacy=f.Party with {Scenes=null};
        LocalOculusSceneRules.Validate(f.Account,f.Assets,legacy,f.Mode,admission);
        Check.Equal(admission,LocalOculusSceneRules.Admission(legacy,admission));Check.Equal(1,LocalOculusSceneRules.Sources(legacy,admission).Count());
    }
}
