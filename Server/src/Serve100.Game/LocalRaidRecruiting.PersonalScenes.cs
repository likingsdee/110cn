using System.Collections.Immutable;
using System.Text;
using System.Security.Cryptography;

namespace Serve100.Game;

public sealed partial class LocalRaidRecruiting
{
    private static LocalRaidSharedRunFence PersonalParentFence(LocalRaidSharedRuntime runtime,LocalRaidSharedRun run)
        =>new(runtime.RaidId,runtime.Generation,runtime.Stage.Scope.PhaseGeneration,run.PartyId,run.RunId,run.RoomGeneration,
            runtime.Stage.Scope.SourceIdentity,run.Prepared.Layout.ResourceHash);
    private static Guid PersonalOperation(LocalRaidSharedRuntime runtime,LocalRaidSharedRun run,LocalRaidSharedRunMember member,long generation,string kind)
        =>new(SHA256.HashData(Encoding.UTF8.GetBytes(runtime.Stage.Scope.SourceIdentity+":"+runtime.RaidId+":"+runtime.Generation+":"+
            run.RunId+":"+member.Identity.OwnerGuid+":"+member.Identity.Epoch+":"+member.Identity.Uid+":"+generation+":"+kind)).AsSpan(0,16));
    private static LocalRaidSharedRuntime AppendPersonalEvent(LocalRaidSharedRuntime runtime,LocalPlayerIdentity? actor,
        ImmutableArray<LocalRaidSharedSourceEffect> effects,bool force=false,LocalRaidSharedPersonalScene? scene=null,LocalRaidSharedDeathReport? nativeDeathReport=null)
    {
        if(effects.IsEmpty&&!force)return runtime;
        var history=runtime.History.Add(new LocalRaidSharedRuntimeEvent(runtime.NextCursor,LocalRaidSharedRuntimeEventKind.PersonalScene,null,actor,null,[])
            {SourceEffects=effects,RunsAfter=runtime.Runs.Values.OrderBy(run=>run.PartyIndex).ToImmutableArray(),PhaseGeneration=runtime.Stage.Scope.PhaseGeneration,
                PersonalScene=scene,NativeDeathReport=nativeDeathReport});
        if(history.Length>256)history=history.RemoveAt(0);
        return runtime with {History=history,NextCursor=checked(runtime.NextCursor+1)};
    }
    private long? NextPersonalSceneDue(LocalRaidSharedRuntime runtime)
    {
        var due=runtime.Runs.Values.SelectMany(run=>run.Members).Select(member=>member.PersonalScene).Where(scene=>scene is {Active:true}).Select(scene=>scene!.DeadlineTick).ToArray();
        return due.Length==0?null:due.Min();
    }
    private LocalRaidSharedRuntime ReconcilePersonalScenes(LocalRaidRecruitingState before,LocalRaidSharedRuntime runtime,
        ImmutableDictionary<int,int> incomingActors,out ImmutableDictionary<int,int> actorIndices,LocalRaidRecruitingState? currentState=null)
    {
        actorIndices=incomingActors;if(runtime.Stage.Scope.RaidType!=7)return runtime;
        var qualificationState=currentState??before;
        var effects=ImmutableArray.CreateBuilder<LocalRaidSharedSourceEffect>();var runs=runtime.Runs;
        var binding=(_runtimeServices as ILocalRaidSharedPersonalSceneServices)?.GetPersonalBindings(runtime.Reservation.Program);
        long tick=_runtimeServices!.Time.GetTimestamp();long frequency=runtime.Origin.TimestampFrequency;
        if(tick<runtime.Stage.ClockTick)throw RuntimeBad("Personal scene clock regressed");
        if(binding is not null&&binding.SourceIdentity!=runtime.Stage.Scope.SourceIdentity)throw RuntimeBad("Personal scene source binding changed");
        foreach(var oldRun in runs.Values.ToArray())
        {
            var members=oldRun.Members.ToBuilder();
            for(int index=0;index<members.Count;index++)
            {
                var member=members[index];var scene=member.PersonalScene;
                if(scene is {Active:true})
                {
                    string? reason=runtime.Phase!=LocalRaidSharedRuntimePhase.Running||oldRun.Cleared||!oldRun.Occupies?"parent-ended"
                        :member.Life==LocalRaidSharedMemberLife.Exited?"member-exited"
                        :runtime.RetiredBindings.Contains(member.Identity)||!_participants.IsCurrent(member.Identity)?"retired-binding"
                        :scene.Fence.Parent!=PersonalParentFence(runtime,oldRun)?"parent-scene-changed"
                        :member.Life==LocalRaidSharedMemberLife.Dead?"member-death"
                        :scene.Kind==LocalRaidSharedPersonalSceneKind.Counter&&runtime.Stage.Symbols.GetValueOrDefault(255)!=1?"counter-ended"
                        :tick>=scene.DeadlineTick?"source-timeout":null;
                    if(reason is not null)
                    {
                        if(reason=="source-timeout"&&scene.Kind!=LocalRaidSharedPersonalSceneKind.Counter&&member.Life==LocalRaidSharedMemberLife.Ready)
                        {
                            member=member with {Life=LocalRaidSharedMemberLife.Dead,DeathAtTick=tick,DeathCycle=checked(member.DeathCycle+1)};
                            effects.Add(new LocalRaidSharedPlayerDeathEffect(runtime.Stage.Scope,scene.EnterOperation,scene.Fence.Parent,
                                LocalRaidSharedAdmissionRules.Identity(member.Identity),tick,member.DeathCycle,"ozma-personal-ego-timeout"));
                        }
                        scene=scene with {Phase=reason is "parent-ended" or "member-exited" or "parent-scene-changed" or "retired-binding"?LocalRaidSharedPersonalScenePhase.Retired:LocalRaidSharedPersonalScenePhase.Returned,
                            Version=checked(scene.Version+1),MercyUntilTick=checked(tick+scene.MercyDurationTicks)};
                        member=member with {PersonalScene=scene};effects.Add(new LocalRaidSharedPersonalSceneReturnedEffect(runtime.Stage.Scope,scene.EnterOperation,scene,reason));
                    }
                }
                if(runtime.Phase==LocalRaidSharedRuntimePhase.Running&&oldRun.Entered&&!oldRun.Cleared&&oldRun.Phase==LocalDungeonPhase.Ready
                    &&member.Life==LocalRaidSharedMemberLife.Ready&&member.PersonalScene?.Active!=true
                    &&member.PersonalScene?.AwaitingParentLoad!=true
                    &&(member.PersonalScene is null||tick>=member.PersonalScene.MercyUntilTick)&&!PendingRevival(runtime)&&RuntimeQualified(qualificationState,member.Identity,runtime))
                {
                    bool zero=runtime.Mechanics.Sanity is {} sanity&&sanity.Members.TryGetValue(member.Identity.Uid,out var gauge)&&gauge.Current==0;
                    bool counter=LocalRaidSharedSourceServices.OzmaBossRun(oldRun)&&runtime.Stage.Symbols.GetValueOrDefault(255)==1;
                    var stamp=runtime.Mechanics.SharedSource?.OzmaDomain?.CounterStartedAt;
                    string cause=zero?"sanity-zero":"counter:"+stamp?.Tick+":"+stamp?.UnixSeconds;
                    // Counter's exact source activation stamp prevents a returned member from re-entering the same pattern.
                    long generation=checked((member.PersonalScene?.Fence.Generation??0)+1);
                    var operation=PersonalOperation(runtime,oldRun,member,counter&&!zero?0:generation,cause);
                    if((zero||counter)&&member.PersonalScene?.EnterOperation!=operation)
                    {
                        if(binding is null)throw RuntimeBad("Personal ego source requires its actual prepared indexed-mob/map binding");
                        var kind=zero?runtime.Stage.Symbols.GetValueOrDefault(248)==1?LocalRaidSharedPersonalSceneKind.SpecialEgo:LocalRaidSharedPersonalSceneKind.NormalEgo:LocalRaidSharedPersonalSceneKind.Counter;
                        var prepared=binding.Get(oldRun,kind,member.Slot);var room=prepared.BaseRoom;
                        if(prepared.Victim is {} victim&&!room.Monsters.Any(monster=>monster.Code==victim.Code))room=room with {Monsters=room.Monsters.Add(victim)};
                        int count=checked(room.Monsters.Length+room.Companions.Length);int first=Math.Max(402,actorIndices.GetValueOrDefault(runtime.Reservation.Raid.ChannelId,402));
                        var forbidden=before.Memberships.Values.Where(value=>value.Identity.ChannelId==runtime.Reservation.Raid.ChannelId)
                            .Select(value=>(uint)value.Identity.Uid).Concat(room.PassiveObjectCodes).Distinct().Order();
                        foreach(uint key in forbidden)if(key>=(uint)first&&key<(long)first+count)first=checked((int)key+1);
                        int high=checked(first+count);if(high>ushort.MaxValue)throw RuntimeBad("Channel actor space exhausted before personal scene allocation");
                        long deadline;
                        if(kind==LocalRaidSharedPersonalSceneKind.Counter)
                        {if(stamp is null||!runtime.Stage.Timers.TryGetValue(new(StageTimerFamily.Ordinary,26,100000610),out var timer)||timer.DueTick<=tick)throw RuntimeBad("Counter personal scene requires its actual current source timer");deadline=timer.DueTick;}
                        else deadline=checked(tick+(long)(kind==LocalRaidSharedPersonalSceneKind.SpecialEgo?binding.SpecialSeconds:binding.NormalSeconds)*frequency);
                        var fence=new LocalRaidSharedPersonalSceneFence(PersonalParentFence(runtime,oldRun),operation,generation,LocalRaidSharedAdmissionRules.Identity(member.Identity));
                        scene=new(fence,1,operation,kind,LocalRaidSharedPersonalScenePhase.Loading,oldRun.Room,prepared.BaseRoom,room,
                            count==0?(ushort)0:checked((ushort)first),count==0?0:high,ImmutableHashSet<ushort>.Empty,tick,deadline,0,prepared.SpawnX,prepared.SpawnY,binding.Identity)
                            {MercyDurationTicks=checked((long)binding.MercyMilliseconds*frequency/1000),ClearSanityAmount=kind==LocalRaidSharedPersonalSceneKind.Counter?0:binding.ClearSanity};
                        member=member with {PersonalScene=scene};
                        if(count>0)actorIndices=actorIndices.SetItem(runtime.Reservation.Raid.ChannelId,high);
                        effects.Add(new LocalRaidSharedPersonalSceneEnteredEffect(runtime.Stage.Scope,operation,scene));
                    }
                }
                members[index]=member;
            }
            if(!members.SequenceEqual(oldRun.Members))runs=runs.SetItem(oldRun.PartyId,oldRun with {Members=members.ToImmutable()});
        }
        // A phase factory may retire all old runs at once. Preserve exact cleanup effects for their actual personal recipients.
        foreach(var prior in before.Runtimes.GetValueOrDefault(runtime.RaidId)?.Runs.Values??[])
            foreach(var member in prior.Members.Where(member=>member.PersonalScene is {Active:true}))
                if(!runs.TryGetValue(prior.PartyId,out var retained)||retained.RunId!=prior.RunId)
                {var scene=member.PersonalScene! with {Phase=LocalRaidSharedPersonalScenePhase.Retired,Version=checked(member.PersonalScene!.Version+1)};
                    effects.Add(new LocalRaidSharedPersonalSceneReturnedEffect(runtime.Stage.Scope,scene.EnterOperation,scene,"parent-ended"));}
        return AppendPersonalEvent(runtime with {Runs=runs},null,effects.ToImmutable());
    }
    private CommandEffect RuntimePersonalSceneInput(LocalRaidRecruitingState state,LocalRaidSharedRuntime runtime,LocalRaidSharedRun run,
        LocalPlayerIdentity actor,LocalRaidSharedRunMember member,LocalRaidSharedPersonalSceneInput input)
    {
        var scene=member.PersonalScene??throw RuntimeBad("No actual member personal scene");
        if(input.Report is not null&&input.Action!=LocalRaidSharedPersonalSceneAction.MonsterDeath)throw RuntimeBad("A native death body belongs only to personal MonsterDeath");
        if(input.Fence!=scene.Fence||input.Fence.Parent!=PersonalParentFence(runtime,run)||input.Fence.Member!=LocalRaidSharedAdmissionRules.Identity(actor)
            ||!scene.Active||member.Life!=LocalRaidSharedMemberLife.Ready||!RuntimeQualified(state,actor,runtime))throw RuntimeBad("Personal scene identity generation source or member life changed");
        long tick=_runtimeServices!.Time.GetTimestamp();if(tick>=scene.DeadlineTick)throw RuntimeBad("Personal source deadline has passed");
        var effects=ImmutableArray.CreateBuilder<LocalRaidSharedSourceEffect>();var mechanics=runtime.Mechanics;
        switch(input.Action)
        {
            case LocalRaidSharedPersonalSceneAction.Loaded:
                if(scene.Phase==LocalRaidSharedPersonalScenePhase.Ready)return RuntimeEffect(state,null,LocalRaidSharedRuntimeStatus.LoadReplay,runtime,run,actor:actor);
                scene=scene with {Phase=LocalRaidSharedPersonalScenePhase.Ready,Version=checked(scene.Version+1)};break;
            case LocalRaidSharedPersonalSceneAction.MonsterDeath:
                if(input.Report is {} report)
                {
                    var bytes=report.CompleteBody;
                    if(bytes.IsDefault||bytes.Length<74||bytes.Length!=74+14*bytes[30]
                        ||System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan())!=input.Actor
                        ||System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan().Slice(4))!=report.Owner)
                        throw RuntimeBad("Personal native death report differs from its exact actor or complete raw grammar");
                }
                if(scene.Phase!=LocalRaidSharedPersonalScenePhase.Ready)throw RuntimeBad("Personal death target requires this member's loaded scene");
                int ordinal=input.Actor-scene.ActorFirst;
                if(ordinal<0||ordinal>=scene.Room.Monsters.Length||scene.Room.Monsters[ordinal].Dummy)throw RuntimeBad("Personal target is not this exact real generated actor");
                if(scene.DeadActors.Contains(input.Actor))return RuntimeEffect(state,null,LocalRaidSharedRuntimeStatus.DeathReplay,runtime,run,actor:actor);
                scene=scene with {Version=checked(scene.Version+1),DeadActors=scene.DeadActors.Add(input.Actor)};
                if(scene.Kind!=LocalRaidSharedPersonalSceneKind.Counter&&scene.Room.Monsters.Select((monster,index)=>(monster,index)).Where(row=>!row.monster.Dummy&&row.monster.BlocksRoom)
                    .All(row=>scene.DeadActors.Contains(checked((ushort)(scene.ActorFirst+row.index)))))
                {
                    var sanity=mechanics.Sanity??throw RuntimeBad("No current sanity roster for the actual ego member");
                    var advanced=new OzmaSanityPlanner().Plan(OzmaSanityDefinition.Freeze(runtime.Reservation.Program),sanity,
                        new(runtime.Stage.Scope,sanity.Version,scene.EnterOperation,tick,mechanics.Members,[]),OzmaSanityPolicy.LocalSeconds(runtime.Origin.TimestampFrequency));
                    var gauge=advanced.After.Members[actor.Uid];var after=gauge with {Current=Math.Min(gauge.Max,checked(gauge.Current+scene.ClearSanityAmount))};
                    mechanics=mechanics with {Sanity=advanced.After with {Members=advanced.After.Members.SetItem(actor.Uid,after)}};
                    scene=scene with {Phase=LocalRaidSharedPersonalScenePhase.Returned,MercyUntilTick=checked(tick+scene.MercyDurationTicks)};
                    effects.Add(new LocalRaidSharedPersonalSanityEffect(runtime.Stage.Scope,scene.EnterOperation,scene.Fence,gauge,after));
                    effects.Add(new LocalRaidSharedPersonalSceneReturnedEffect(runtime.Stage.Scope,scene.EnterOperation,scene,"source-victim-cleared"));
                }
                break;
            case LocalRaidSharedPersonalSceneAction.PlayerDeath:
                if(scene.Phase!=LocalRaidSharedPersonalScenePhase.Ready)throw RuntimeBad("Personal player death requires its loaded scene");
                member=member with {Life=LocalRaidSharedMemberLife.Dead,DeathAtTick=tick,DeathCycle=checked(member.DeathCycle+1)};
                effects.Add(new LocalRaidSharedPlayerDeathEffect(runtime.Stage.Scope,scene.EnterOperation,scene.Fence.Parent,
                    LocalRaidSharedAdmissionRules.Identity(actor),tick,member.DeathCycle,"native-personal-self-death"));
                scene=scene with {Phase=LocalRaidSharedPersonalScenePhase.Returned,Version=checked(scene.Version+1),MercyUntilTick=checked(tick+scene.MercyDurationTicks)};
                effects.Add(new LocalRaidSharedPersonalSceneReturnedEffect(runtime.Stage.Scope,scene.EnterOperation,scene,"member-death"));break;
            default:throw RuntimeBad("Unsupported closed personal scene action");
        }
        member=member with {PersonalScene=scene};run=run with {Members=run.Members.Select(row=>row.Identity==actor?member:row).ToImmutableArray()};
        runtime=AppendPersonalEvent(runtime with {Mechanics=mechanics,Runs=runtime.Runs.SetItem(run.PartyId,run)},actor,effects.ToImmutable(),force:true,scene:scene,nativeDeathReport:input.Report);
        return PublishRuntime(state,runtime,input.Action==LocalRaidSharedPersonalSceneAction.Loaded?LocalRaidSharedRuntimeStatus.Loaded:
            input.Action==LocalRaidSharedPersonalSceneAction.PlayerDeath?LocalRaidSharedRuntimeStatus.PlayerDied:LocalRaidSharedRuntimeStatus.MonsterDied,run,actor);
    }
    private bool ValidPersonalScenePublication(LocalRaidRecruitingState before,LocalRaidRecruitingState next)
    {
        var actors=new HashSet<(int,ushort)>();var scenes=new HashSet<Guid>();
        foreach(var runtime in next.Runtimes.Values)
            foreach(var run in runtime.Runs.Values.Where(run=>run.Entered))
                for(int actor=run.ActorFirst;actor<run.ActorHighWater;actor++)if(!actors.Add((runtime.Reservation.Raid.ChannelId,(ushort)actor)))return false;
        foreach(var runtime in next.Runtimes.Values)
            foreach(var run in runtime.Runs.Values)
                foreach(var member in run.Members)
                {
                    var previous=before.Runtimes.GetValueOrDefault(runtime.RaidId)?.Runs.GetValueOrDefault(run.PartyId);
                    var old=previous?.RunId==run.RunId?previous.Members.SingleOrDefault(value=>value.Identity==member.Identity)?.PersonalScene:null;
                    if(member.PersonalScene is not {} scene){if(old is not null)return false;continue;}
                    var fence=scene.Fence;int count=scene.Room.Monsters.Length+scene.Room.Companions.Length;
                    if(fence.SceneId==Guid.Empty||scene.EnterOperation!=fence.SceneId||!scenes.Add(fence.SceneId)||fence.Generation<=0||scene.Version<=0
                        ||fence.Member!=LocalRaidSharedAdmissionRules.Identity(member.Identity)||fence.Parent.RaidId!=runtime.RaidId
                        ||fence.Parent.RuntimeGeneration!=runtime.Generation||fence.Parent.PartyId!=run.PartyId||fence.Parent.RunId!=run.RunId
                        ||fence.Parent.SourceIdentity!=runtime.Stage.Scope.SourceIdentity||fence.Parent.LayoutHash!=run.Prepared.Layout.ResourceHash
                        ||fence.Parent.PhaseGeneration!=runtime.Stage.Scope.PhaseGeneration||fence.Parent.RoomGeneration>run.RoomGeneration
                        ||scene.EnteredAtTick<run.StartedAtTick||scene.DeadlineTick<=scene.EnteredAtTick||scene.MercyDurationTicks<0||scene.ClearSanityAmount<0
                        ||!SourceIdentity(scene.BindingIdentity)||scene.Room.MapId!=scene.BaseRoom.MapId||scene.Room.X!=scene.BaseRoom.X||scene.Room.Y!=scene.BaseRoom.Y
                        ||!scene.Room.Companions.SequenceEqual(scene.BaseRoom.Companions)||scene.Room.Monsters.Length<scene.BaseRoom.Monsters.Length
                        ||scene.Room.Monsters.Length>scene.BaseRoom.Monsters.Length+1
                        ||!scene.Room.Monsters.Take(scene.BaseRoom.Monsters.Length).SequenceEqual(scene.BaseRoom.Monsters)
                        ||!LocalDungeonNavigation.Scenes(LocalDungeonNavigation.OrderedRooms(run.Prepared.Layout)).Contains(scene.BaseRoom)
                        ||scene.Active&&(member.Life!=LocalRaidSharedMemberLife.Ready||!run.Occupies||run.Cleared
                            ||runtime.Phase!=LocalRaidSharedRuntimePhase.Running||fence.Parent!=PersonalParentFence(runtime,run))
                        ||count==0&&(scene.ActorFirst!=0||scene.ActorHighWater!=0||!scene.DeadActors.IsEmpty)
                        ||count>0&&(scene.ActorFirst<402||scene.ActorHighWater!=scene.ActorFirst+count
                            ||scene.ActorHighWater>next.ChannelRuntimeActorIndices.GetValueOrDefault(runtime.Reservation.Raid.ChannelId))
                        ||scene.DeadActors.Any(actor=>actor<scene.ActorFirst||actor>=scene.ActorFirst+scene.Room.Monsters.Length))return false;
                    if(scene.Room.Monsters.Length>scene.BaseRoom.Monsters.Length)
                    {
                        var fields=OzmaSanityDefinition.Freeze(runtime.Reservation.Program).Fields;
                        string tag=scene.Kind==LocalRaidSharedPersonalSceneKind.SpecialEgo?"SPECIAL EGO IN VICTIM MONSTER INDEX":"EGO IN VICTIM MONSTER INDEX";
                        if(scene.Kind==LocalRaidSharedPersonalSceneKind.Counter||scene.Room.Monsters[^1].Code!=(uint)fields[tag][0]||scene.Room.Monsters[^1].Dummy)return false;
                    }
                    if(old is not null&&old.Fence.SceneId==fence.SceneId)
                    {
                        if(old.Fence!=fence||old.ActorFirst!=scene.ActorFirst||old.ActorHighWater!=scene.ActorHighWater||old.Room!=scene.Room
                            ||old.BaseRoom!=scene.BaseRoom||old.BindingIdentity!=scene.BindingIdentity||old.EnteredAtTick!=scene.EnteredAtTick
                            ||old.DeadlineTick!=scene.DeadlineTick||old.MercyDurationTicks!=scene.MercyDurationTicks||old.ClearSanityAmount!=scene.ClearSanityAmount
                            ||scene.Version<old.Version||old.ParentLoaded&&!scene.ParentLoaded
                            ||!old.DeadActors.IsSubsetOf(scene.DeadActors)||!old.Active&&scene.Active)return false;
                    }
                    else if(old is not null&&fence.Generation<=old.Fence.Generation||count>0&&(old is null||old.Fence.SceneId!=fence.SceneId)
                        &&scene.ActorFirst<before.ChannelRuntimeActorIndices.GetValueOrDefault(runtime.Reservation.Raid.ChannelId,402))return false;
                    if(count>0)for(int actor=scene.ActorFirst;actor<scene.ActorHighWater;actor++)
                        if(!actors.Add((runtime.Reservation.Raid.ChannelId,(ushort)actor)))return false;
                }
        return true;
    }
}
