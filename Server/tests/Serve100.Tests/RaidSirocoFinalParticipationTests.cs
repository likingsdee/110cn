using System.Collections.Immutable;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

// Actual GameSession queue/publication and production counter predicates with synthetic
// prepared metadata/source effects. TerminalFixture supplies a real sealed source witness;
// this is neither an observed native fight nor a committed admission/SQLite test.
internal static partial class RaidMechanicsTests
{
    public static IEnumerable<(string,Func<Task>)> SharedFinalParticipationCases()
    {
        yield return("Shared Siroco final credits ready and dead sibling participants once without clearing their runs",async()=>
        {
            await using var f=new SharedFinalFixture();await using var owner=new GameSession(8,new SharedFinalCounter());
            await owner.SubmitAsync(f.Command());var counted=owner.Snapshot.Get<SharedFinalCount>()!.Runtime;
            foreach(ushort uid in new ushort[]{23,31,32,41})Check.Equal(1U,counted.Participation.Clears(uid,1,false));
            foreach(ushort uid in new ushort[]{33,34})Check.Equal(0U,counted.Participation.Clears(uid,1,false));
            Check.Equal(3,counted.Participation.ClearedRuns.Count);
            var reporter=counted.Participation.ClearEvidence.Single(pair=>pair.Key.RunId==f.Proposed.RunId).Value;
            Check.Equal(LocalRaidSharedClearBasis.SourceQualifiedSirocoTerminal,reporter.Basis);
            Check.Equal(f.Proposed.SourceQualifiedTerminal,reporter.SharedTerminalWitness);
            Check.Equal(f.Report,reporter.NativeDeathReport);
            foreach(var run in f.Before.Runs.Values.Where(run=>run.RunId!=f.Proposed.RunId))
            {
                var after=counted.Runs[run.PartyId];Check.True(!after.Cleared);Check.True(after.DeadActors.SetEquals(run.DeadActors));
                var evidence=counted.Participation.ClearEvidence[new(f.Before.Stage.Scope.PhaseGeneration,run.RunId)];
                Check.Equal(LocalRaidSharedClearBasis.SharedSirocoFinalParticipationV1,evidence.Basis);
                Check.True(ReferenceEquals(f.Proposed.SourceQualifiedTerminal,evidence.SharedTerminalWitness));
                Check.True(evidence.NativeDeathReport is null&&evidence.SourceClearProof.IsEmpty);
                Check.Equal("SharedSirocoFinalParticipationV1",evidence.SharedTerminalSuccess!.Policy);
                string json=JsonSerializer.Serialize(evidence);
                Check.True(json.Contains("SharedSirocoFinalParticipationV1",StringComparison.Ordinal));
                Check.True(json.Contains(evidence.SharedTerminalWitness!.BodySha256,StringComparison.Ordinal));
                Check.True(!json.Contains("\"History\"",StringComparison.Ordinal)&&!json.Contains("\"Runtime\"",StringComparison.Ordinal));
            }
            await owner.SubmitAsync(f.Command());var replay=owner.Snapshot.Get<SharedFinalCount>()!.Runtime;
            Check.Equal(2L,owner.Snapshot.ProcessedCommands);Check.Equal(3,replay.Participation.ClearedRuns.Count);
            foreach(var pair in counted.Participation.ClearEvidence)
                Check.True(ReferenceEquals(pair.Value,replay.Participation.ClearEvidence[pair.Key]));
            Check.Equal(1,replay.Stage.Symbols[226]);
        });
        yield return("Shared Siroco final contribution requires actual entry live participation and source phase success",async()=>
        {
            await using var f=new SharedFinalFixture();
            var no231=f.Command() with {After=f.After with {Stage=f.After.Stage with {Symbols=f.After.Stage.Symbols.SetItem(231,0)}}};
            var noPhase=f.Command() with {Effects=f.Effects.Where(effect=>effect is not LocalRaidSharedPhaseEffect).ToImmutableArray()};
            var noTerminal=f.Command() with {Proposed=f.Proposed with {SourceQualifiedTerminal=null}};
            var absent=f.Before with {Runs=f.Before.Runs.ToImmutableDictionary(pair=>pair.Key,pair=>pair.Value.RunId==f.Proposed.RunId?pair.Value:
                pair.Value.Prepared.Dungeon==100000270?pair.Value with {Entered=false}:pair.Value with
                    {Members=pair.Value.Members.Select(member=>member with {Life=LocalRaidSharedMemberLife.Loading}).ToImmutableArray()})};
            foreach(var command in new[]{no231,noPhase,noTerminal,f.Command() with {Before=absent}})
            {
                await using var owner=new GameSession(8,new SharedFinalCounter());await owner.SubmitAsync(command);
                var runtime=owner.Snapshot.Get<SharedFinalCount>()!.Runtime;
                Check.Equal(1,runtime.Participation.ClearedRuns.Count);Check.Equal(1U,runtime.Participation.Clears(23,1,false));
                Check.Equal(0U,runtime.Participation.Clears(31,1,false));Check.Equal(0U,runtime.Participation.Clears(41,1,false));
            }
        });
        yield return("Shared Siroco contribution rejects fake sibling clears deaths stale witness and forged evidence",async()=>
        {
            await using var f=new SharedFinalFixture();var sibling=f.Before.Runs.Values.First(run=>run.RunId!=f.Proposed.RunId);
            var clear=f.Command() with {After=f.After with {Runs=f.After.Runs.SetItem(sibling.PartyId,f.After.Runs[sibling.PartyId] with {Cleared=true})}};
            var death=f.Command() with {After=f.After with {Runs=f.After.Runs.SetItem(sibling.PartyId,f.After.Runs[sibling.PartyId] with
                {DeadActors=ImmutableHashSet.Create(sibling.ActorFirst)})}};
            var stale=f.Command() with {Before=f.Before with {Stage=f.Before.Stage with {Version=f.Before.Stage.Version+1}}};
            foreach(var command in new[]{clear,death,stale})
            {
                await using var owner=new GameSession(8,new SharedFinalCounter());bool rejected=false;
                try{await owner.SubmitAsync(command);}catch(InvalidDataException){rejected=true;}
                Check.True(rejected);Check.Equal(0L,owner.Snapshot.ProcessedCommands);Check.True(owner.Snapshot.Get<SharedFinalCount>() is null);
            }
            await using var validOwner=new GameSession(8,new SharedFinalCounter());await validOwner.SubmitAsync(f.Command());
            var counted=validOwner.Snapshot.Get<SharedFinalCount>()!.Runtime;
            var key=new LocalRaidSharedClearKey(f.Before.Stage.Scope.PhaseGeneration,sibling.RunId);
            var evidence=counted.Participation.ClearEvidence[key];
            foreach(var forged in new[]{evidence with {SharedTerminalWitness=null},evidence with {NativeDeathReport=f.Report},
                evidence with {SharedTerminalSuccess=evidence.SharedTerminalSuccess! with {SharedHpAtTerminal=0}}})
            {
                var changed=counted with {Participation=counted.Participation with {ClearEvidence=counted.Participation.ClearEvidence.SetItem(key,forged)}};
                Check.True(!SharedFinalInvoke<bool>("ValidParticipation",f.Before,changed));
            }
        });
    }
    private static T SharedFinalInvoke<T>(string method,params object?[] arguments)
    {
        try{return (T)typeof(LocalRaidRecruiting).GetMethod(method,BindingFlags.NonPublic|BindingFlags.Static)!.Invoke(null,arguments)!;}
        catch(TargetInvocationException error)when(error.InnerException is not null)
        {ExceptionDispatchInfo.Capture(error.InnerException).Throw();throw;}
    }
    private sealed record SharedFinalCommand(LocalRaidSharedRuntime Before,LocalRaidSharedRuntime After,LocalRaidSharedRun Proposed,
        ImmutableArray<LocalRaidSharedSourceEffect> Effects,LocalRaidSharedDeathReport Report):SessionCommand;
    private sealed record SharedFinalCount(LocalRaidSharedRuntime Runtime):IModuleState;
    private sealed record SharedFinalCounted(LocalRaidSharedRuntime Runtime):IModuleOutcome
    {public string Status=>"Counted";public ImmutableArray<IModuleState> StateChanges=>[new SharedFinalCount(Runtime)];}
    private sealed class SharedFinalCounter:ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();var c=(SharedFinalCommand)command;
            var before=c.Before with {Participation=context.Snapshot.Get<SharedFinalCount>()?.Runtime.Participation??c.Before.Participation};
            var counted=SharedFinalInvoke<LocalRaidSharedRuntime>("CountParticipation",before,c.After,c.Proposed,c.Effects,c.Report,(ushort?)23,10L,true);
            if(!SharedFinalInvoke<bool>("ValidParticipation",before,counted))throw new InvalidDataException("Synthetic participation publication failed its actual predicate");
            return ValueTask.FromResult(new CommandEffect("SharedFinalParticipation",new SharedFinalCounted(counted)));
        }
    }
    private sealed class SharedFinalFixture:IAsyncDisposable
    {
        private readonly TerminalFixture terminal=new();private readonly List<GameSession> players=[];
        public LocalRaidSharedRuntime Before {get;}public LocalRaidSharedRuntime After {get;}public LocalRaidSharedRun Proposed {get;}
        public ImmutableArray<LocalRaidSharedSourceEffect> Effects {get;}public LocalRaidSharedDeathReport Report {get;}
        public SharedFinalFixture()
        {
            var first=terminal.Run;
            LocalRaidSharedRunMember Member(ushort uid,byte slot,LocalRaidSharedMemberLife life)
            {
                var player=new GameSession(8,new TerminalIdle());players.Add(player);
                return new(new(player,"synthetic:"+uid,player.Id,1,uid,1,67,67,1),slot,life);
            }
            LocalRaidSharedRun Sibling(uint dungeon,ushort actor,ImmutableArray<LocalRaidSharedRunMember> members)
            {
                var room=first.Room with {MapId=dungeon==100000270?100000864U:100000866U};
                return first with {PartyId=Guid.NewGuid(),PartyIndex=(ushort)(actor-401),GroupNumber=(byte)(actor-401),RunId=Guid.NewGuid(),
                    Leader=members[0].Identity,Members=members,Prepared=first.Prepared with {Dungeon=dungeon,Layout=first.Prepared.Layout with
                        {Id=dungeon,Start=room,Rooms=[room]}},Room=room,ActorFirst=actor,ActorHighWater=actor+1};
            }
            var second=Sibling(100000270,403,[Member(31,0,LocalRaidSharedMemberLife.Ready),Member(32,1,LocalRaidSharedMemberLife.Dead),
                Member(33,2,LocalRaidSharedMemberLife.Loading),Member(34,3,LocalRaidSharedMemberLife.Exited)]);
            var third=Sibling(100000271,404,[Member(41,0,LocalRaidSharedMemberLife.Ready)]);
            var runs=new[]{first,second,third};var identities=runs.SelectMany(run=>run.Members).Select(member=>member.Identity).ToImmutableArray();
            var roster=identities.Select(identity=>new LocalSharedRaidMember(identity,"synthetic",0,0,100,1,0,Guid.NewGuid(),1)).ToImmutableArray();
            var terminalRuntime=terminal.Context.Runtime??throw new InvalidDataException("The source fixture requires its actual runtime");
            Before=terminalRuntime with {Reservation=terminalRuntime.Reservation with {Raid=terminalRuntime.Reservation.Raid with
                {Members=roster}},Runs=runs.ToImmutableDictionary(run=>run.PartyId),Mechanics=terminal.Context.Mechanics with {Members=identities.Select(id=>id.Uid).ToImmutableArray()}};
            var input=terminal.Input(0x12345678U,7777);Report=input.Report;
            var witness=terminal.Services.QualifySirocoTerminal(terminal.Context with {Runtime=Before,Mechanics=Before.Mechanics},input);
            Proposed=first with {Cleared=true,SourceQualifiedTerminal=witness};
            After=Before with {Version=Before.Version+1,Phase=LocalRaidSharedRuntimePhase.Ended,Stage=Before.Stage with
                {Cleared=true,Version=Before.Stage.Version+2,Symbols=Before.Stage.Symbols.SetItem(231,1)},
                Runs=runs.ToImmutableDictionary(run=>run.PartyId,run=>(run.RunId==first.RunId?Proposed:run) with
                    {Phase=LocalDungeonPhase.Idle,Members=run.Members.Select(member=>member with {Life=LocalRaidSharedMemberLife.Exited}).ToImmutableArray()})};
            Effects=runs.Select(run=>(LocalRaidSharedSourceEffect)new LocalRaidSharedKickEffect(Before.Stage.Scope,Guid.NewGuid(),new((int)run.Prepared.Dungeon),
                StageKickPolicy.NoPenalty,[new(Before.RaidId,Before.Generation,Before.Stage.Scope.PhaseGeneration,run.PartyId,run.RunId,run.RoomGeneration,
                    Before.Stage.Scope.SourceIdentity,run.Prepared.Layout.ResourceHash)])).Append(new LocalRaidSharedPhaseEffect(Before.Stage.Scope,Guid.NewGuid(),null,10))
                .Append(new LocalRaidSharedEndedEffect(Before.Stage.Scope,Guid.NewGuid(),LocalRaidSharedEndReason.Completed)).ToImmutableArray();
        }
        public SharedFinalCommand Command()=>new(Before,After,Proposed,Effects,Report);
        public async ValueTask DisposeAsync(){foreach(var player in players)await player.DisposeAsync();await terminal.DisposeAsync();}
    }
}
internal static class RaidSirocoFinalParticipationTests
{public static IEnumerable<(string,Func<Task>)> Cases()=>RaidMechanicsTests.SharedFinalParticipationCases();}
