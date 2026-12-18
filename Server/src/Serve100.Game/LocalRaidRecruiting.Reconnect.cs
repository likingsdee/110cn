using System.Collections.Immutable;

namespace Serve100.Game;

public sealed partial class LocalRaidRecruiting
{
    public LocalRaidDisconnectedSlotView? FindDisconnectedSlot(string account,DateTimeOffset nowUtc)
    {
        if(string.IsNullOrEmpty(account))return null;
        var state=Snapshot;
        long? nowTick=_runtimeServices?.Time.GetTimestamp();
        foreach(var runtime in state.Runtimes.Values)
        {
            if(runtime.Phase!=LocalRaidSharedRuntimePhase.Running)continue;
            if(!runtime.DisconnectedMembers.TryGetValue(account,out var slot))continue;
            if(slot.DeadlineUtc<=nowUtc||nowTick is {} tick&&slot.DeadlineTick<=tick)continue;
            if(!state.Raids.TryGetValue(runtime.RaidId,out var raid))continue;
            long remainingSeconds=Math.Max(1L,(long)Math.Ceiling((slot.DeadlineUtc-nowUtc).TotalSeconds));
            if(nowTick is {} currentTick&&runtime.Origin.TimestampFrequency>0)
            {
                long tickSeconds=Math.Max(1L,(long)Math.Ceiling((double)(slot.DeadlineTick-currentTick)/runtime.Origin.TimestampFrequency));
                remainingSeconds=Math.Min(remainingSeconds,tickSeconds);
            }
            ushort wireRemain=(ushort)Math.Min(ushort.MaxValue,remainingSeconds);
            return new(raid.RaidId,raid.Index,raid.ChannelId,raid.ChannelType,raid.RaidType,wireRemain);
        }
        return null;
    }

    public Task<LocalRaidSharedRuntimeOutcome> RejoinRuntimeAsync(LocalPlayerIdentity player,
        uint? expectedWireRaidId=null,CancellationToken token=default)
        =>SubmitRuntime(new(RuntimeOperation.Rejoin,Player:player,ExpectedWireRaidId:expectedWireRaidId),token);

    public Task<LocalRaidSharedRuntimeOutcome> SkipPhaseBreakAsync(LocalPlayerIdentity leader,CancellationToken token=default)
        =>SubmitRuntime(new(RuntimeOperation.SkipPhaseBreak,Player:leader),token);

    private bool SupportsDisconnectWindow(LocalRaidRecruitingState state,LocalPlayerIdentity actor,LocalRaidSharedRuntime runtime)
    {
        if(runtime.Phase!=LocalRaidSharedRuntimePhase.Running||_runtimeServices is null
            ||runtime.Reservation.Program.Common.DisconnectedMemberWaitTimeRaw<=0
            ||!state.Raids.TryGetValue(runtime.RaidId,out var raid)
            ||raid.Members.SingleOrDefault(member=>member.Identity==actor) is not {} row)return false;
        long now=_runtimeServices.Time.GetTimestamp();
        var utc=_runtimeServices.Time.GetUtcNow();
        long deadline=checked(now+(long)runtime.Reservation.Program.Common.DisconnectedMemberWaitTimeRaw*runtime.Origin.TimestampFrequency);
        var probe=runtime with {DisconnectedMembers=runtime.DisconnectedMembers.SetItem(actor.Account,
            new(actor,actor.Uid,row.GroupNumber,row.PreySlotCode,now,deadline,utc,
                utc.AddSeconds(runtime.Reservation.Program.Common.DisconnectedMemberWaitTimeRaw)))};
        return _runtimeServices.NextDue(probe) is {} due&&due<=deadline;
    }

    private CommandEffect DisconnectRuntimeMember(LocalRaidRecruitingState state,LocalPlayerIdentity actor,LocalRaidSharedRuntime runtime)
    {
        var raid=state.Raids[runtime.RaidId];
        var memberRow=raid.Members.Single(member=>member.Identity==actor);
        if(runtime.DisconnectedMembers.TryGetValue(actor.Account,out var existing)&&existing.LastIdentity==actor)
            return Effect(state,null,LocalRaidRecruitStatus.RetireReplay,actor,raid);
        long nowTick=_runtimeServices!.Time.GetTimestamp();
        var nowUtc=_runtimeServices.Time.GetUtcNow();
        int waitSeconds=runtime.Reservation.Program.Common.DisconnectedMemberWaitTimeRaw;
        long deadlineTick=checked(nowTick+(long)waitSeconds*runtime.Origin.TimestampFrequency);
        var deadlineUtc=nowUtc.AddSeconds(waitSeconds);
        var slot=new LocalRaidDisconnectedMember(actor,actor.Uid,memberRow.GroupNumber,memberRow.PreySlotCode,
            nowTick,deadlineTick,nowUtc,deadlineUtc);

        var nextRuntime=runtime;
        foreach(var run in runtime.Runs.Values)
        {
            if(!run.Members.Any(member=>member.Identity==actor&&member.Life!=LocalRaidSharedMemberLife.Exited))continue;
            var members=run.Members.Select(member=>member.Identity==actor
                ?member with {Life=LocalRaidSharedMemberLife.Exited}:member).ToImmutableArray();
            var nextPhase=ResolveActiveRunPhase(run,members);
            var updatedRun=run with
            {
                Members=members,
                Phase=nextPhase,
                PendingSirocoTerminal=nextPhase==LocalDungeonPhase.Idle?null:run.PendingSirocoTerminal
            };
            updatedRun=SurvivingRunLeader(nextRuntime,updatedRun);
            if(run.Entered&&!run.Cleared&&!nextRuntime.Stage.Cleared&&nextRuntime.Mechanics.SharedSource is {} returnSource)
            {
                var updatedSource=LocalRaidSharedSourceServices.RecordRetryCooldown(nextRuntime.Reservation.Program,
                    nextRuntime.Stage.Scope.StageIndex,run.Prepared.Dungeon,[actor.Uid],nowTick,
                    _runtimeServices.Time.TimestampFrequency,returnSource);
                if(!ReferenceEquals(updatedSource,returnSource))
                    nextRuntime=nextRuntime with {Mechanics=nextRuntime.Mechanics with {SharedSource=updatedSource}};
            }
            nextRuntime=PlanRuntime(nextRuntime,LocalRaidSharedRuntimeEventKind.Retire,run,updatedRun,actor);
            if(nextRuntime.Phase==LocalRaidSharedRuntimePhase.Ended)break;
        }

        if(nextRuntime.Phase!=LocalRaidSharedRuntimePhase.Ended)
            nextRuntime=nextRuntime with {DisconnectedMembers=nextRuntime.DisconnectedMembers.SetItem(actor.Account,slot)};
        else
            nextRuntime=nextRuntime with {DisconnectedMembers=ImmutableDictionary<string,LocalRaidDisconnectedMember>.Empty};

        var disconnectEvent=new LocalRaidSharedRuntimeEvent(nextRuntime.NextCursor,LocalRaidSharedRuntimeEventKind.MemberDisconnected,
            null,actor,null,[])
        {
            RunsAfter=nextRuntime.Runs.Values.OrderBy(r=>r.PartyIndex).ToImmutableArray(),
            PhaseGeneration=nextRuntime.Stage.Scope.PhaseGeneration
        };
        var history=nextRuntime.History.Add(disconnectEvent);
        if(history.Length>256)history=history.RemoveAt(0);
        nextRuntime=nextRuntime with {History=history,NextCursor=checked(nextRuntime.NextCursor+1)};

        var memberships=state.Memberships.Remove(actor.Account);
        var pending=state.Pending.RemoveRange(state.Pending.Where(pair=>pair.Value.Applicant==actor||pair.Value.Leader==actor).Select(pair=>pair.Key));
        var workingRaid=raid with
        {
            Phase=nextRuntime.Phase==LocalRaidSharedRuntimePhase.Ended
                ?nextRuntime.Stage.Cleared?LocalRaidPhase.Cleared:LocalRaidPhase.Failed
                :LocalRaidPhase.Running,
            Version=state.Version+1
        };
        var parties=state.Parties;
        foreach(var party in parties.Values.Where(p=>p.RaidId==raid.RaidId&&p.PreyBoardingSide!=0))
            parties=RemovePartyMember(parties,party,actor,workingRaid,workingRaid.Version);
        var workingState=state with {Raids=state.Raids.SetItem(raid.RaidId,workingRaid),Memberships=memberships,Pending=pending,Parties=parties};
        nextRuntime=ReconcilePersonalScenes(state,nextRuntime,state.ChannelRuntimeActorIndices,out var personalActors,workingState);
        nextRuntime=nextRuntime with {Version=runtime.Version+1};
        var next=workingState with
        {
            Version=state.Version+1,
            Runtimes=state.Runtimes.SetItem(runtime.RaidId,nextRuntime),
            ChannelRuntimeActorIndices=personalActors
        };
        if(nextRuntime.Phase==LocalRaidSharedRuntimePhase.Ended)next=ReleaseEndedRaid(next,nextRuntime);
        var onlineRecipients=workingRaid.Members.Where(member=>!nextRuntime.DisconnectedMembers.ContainsKey(member.Identity.Account))
            .Select(member=>member.Identity).ToImmutableArray();
        return Effect(state,next,LocalRaidRecruitStatus.Retired,actor,next.Raids.GetValueOrDefault(runtime.RaidId),
            recipients:onlineRecipients,previous:raid,validate:[]);
    }

    private CommandEffect LeaveActiveRuntime(LocalRaidRecruitingState state,LocalPlayerIdentity actor,LocalRaidSharedRuntime runtime)
    {
        if(!_participants.IsCurrent(actor))return Reject(state,actor,"Runtime leave requires its exact current binding");
        if(!state.Raids.TryGetValue(runtime.RaidId,out var raid))
            return RetireActiveRuntime(state,actor,runtime,retirement:false);
        bool hasOtherSurvivor=raid.Members.Any(member=>member.Identity!=actor
            &&!runtime.RetiredBindings.Contains(member.Identity));
        var onlineSurvivors=raid.Members.Where(member=>member.Identity!=actor
            &&!runtime.RetiredBindings.Contains(member.Identity)
            &&!runtime.DisconnectedMembers.ContainsKey(member.Identity.Account)
            &&_participants.IsCurrent(member.Identity)).ToArray();
        var nextLeader=raid.Leader==actor
            ?(onlineSurvivors.Length>0?onlineSurvivors[0].Identity:null)
            :raid.Leader;
        if(!hasOtherSurvivor||nextLeader is null)
            return RetireActiveRuntime(state,actor,runtime,retirement:false);

        long nowTick=_runtimeServices!.Time.GetTimestamp();
        var nextRuntime=runtime with {RetiredBindings=runtime.RetiredBindings.Add(actor)};
        foreach(var run in runtime.Runs.Values)
        {
            if(!run.Members.Any(member=>member.Identity==actor&&member.Life!=LocalRaidSharedMemberLife.Exited))continue;
            var members=run.Members.Select(member=>member.Identity==actor
                ?member with {Life=LocalRaidSharedMemberLife.Exited}:member).ToImmutableArray();
            var nextPhase=ResolveActiveRunPhase(run,members);
            var updatedRun=run with
            {
                Members=members,
                Phase=nextPhase,
                PendingSirocoTerminal=nextPhase==LocalDungeonPhase.Idle?null:run.PendingSirocoTerminal
            };
            updatedRun=SurvivingRunLeader(nextRuntime,updatedRun);
            if(run.Entered&&!run.Cleared&&!nextRuntime.Stage.Cleared&&nextRuntime.Mechanics.SharedSource is {} returnSource)
            {
                var updatedSource=LocalRaidSharedSourceServices.RecordRetryCooldown(nextRuntime.Reservation.Program,
                    nextRuntime.Stage.Scope.StageIndex,run.Prepared.Dungeon,[actor.Uid],nowTick,
                    _runtimeServices.Time.TimestampFrequency,returnSource);
                if(!ReferenceEquals(updatedSource,returnSource))
                    nextRuntime=nextRuntime with {Mechanics=nextRuntime.Mechanics with {SharedSource=updatedSource}};
            }
            nextRuntime=PlanRuntime(nextRuntime,LocalRaidSharedRuntimeEventKind.Retire,run,updatedRun,actor);
            if(nextRuntime.Phase==LocalRaidSharedRuntimePhase.Ended)break;
        }

        long version=state.Version+1;
        var nextRaid=raid with {Version=version,Leader=nextLeader,Members=raid.Members.RemoveAll(member=>member.Identity==actor)};
        var parties=state.Parties;
        foreach(var party in state.Parties.Values.Where(party=>party.RaidId==raid.RaidId))
            parties=RemovePartyMember(parties,party,actor,nextRaid,version);
        var memberships=state.Memberships.Remove(actor.Account);
        var pending=state.Pending.RemoveRange(state.Pending.Where(pair=>pair.Value.Applicant==actor||pair.Value.Leader==actor).Select(pair=>pair.Key));
        if(nextRuntime.Phase==LocalRaidSharedRuntimePhase.Ended)
            nextRuntime=nextRuntime with {DisconnectedMembers=ImmutableDictionary<string,LocalRaidDisconnectedMember>.Empty};
        var bindings=state.RuntimeProjectionBindings.GetValueOrDefault(actor)==raid.RaidId
            ?state.RuntimeProjectionBindings.Remove(actor):state.RuntimeProjectionBindings;
        var workingState=state with {Raids=state.Raids.SetItem(raid.RaidId,nextRaid),Parties=parties,Memberships=memberships,Pending=pending,
            RuntimeProjectionBindings=bindings};
        nextRuntime=ReconcilePersonalScenes(state,nextRuntime,state.ChannelRuntimeActorIndices,out var personalActors,workingState);
        nextRuntime=nextRuntime with {Version=runtime.Version+1};
        var next=workingState with
        {
            Version=version,
            Runtimes=state.Runtimes.SetItem(runtime.RaidId,nextRuntime),
            ChannelRuntimeActorIndices=personalActors
        };
        if(nextRuntime.Phase==LocalRaidSharedRuntimePhase.Ended)next=ReleaseEndedRaid(next,nextRuntime);
        var recipients=raid.Members.Where(member=>!nextRuntime.DisconnectedMembers.ContainsKey(member.Identity.Account))
            .Select(member=>member.Identity).ToImmutableArray();
        return Effect(state,next,LocalRaidRecruitStatus.Left,actor,next.Raids.GetValueOrDefault(runtime.RaidId),
            recipients:recipients,previous:raid,validate:[]);
    }

    private static uint WireRaidId(LocalSharedRaid raid)=>((uint)checked((byte)raid.ChannelId)<<16)|raid.Index;

    private CommandEffect RuntimeRejoin(LocalRaidRecruitingState state,LocalPlayerIdentity player,uint? expectedWireRaidId)
    {
        if(state.Memberships.TryGetValue(player.Account,out var bound)&&bound.Identity==player
            &&state.Runtimes.TryGetValue(bound.RaidId,out var alreadyRuntime)&&alreadyRuntime.Phase==LocalRaidSharedRuntimePhase.Running
            &&state.Raids.TryGetValue(bound.RaidId,out var alreadyRaid))
        {
            if(expectedWireRaidId is not null&&expectedWireRaidId.Value!=WireRaidId(alreadyRaid))
                throw RuntimeBad("Expected wire raid identity does not match the active membership");
            if(!RuntimeQualified(state,player,alreadyRuntime,allowDead:true))
                throw RuntimeBad("Current online binding is no longer qualified for runtime replay");
            return RuntimeEffect(state,null,LocalRaidSharedRuntimeStatus.RejoinReplay,alreadyRuntime,
                alreadyRuntime.RunFor(player),actor:player);
        }
        if(state.Memberships.ContainsKey(player.Account))
            throw RuntimeBad("Account already owns a different raid membership");
        var matches=state.Runtimes.Values.Where(candidate=>candidate.Phase==LocalRaidSharedRuntimePhase.Running
            &&candidate.DisconnectedMembers.ContainsKey(player.Account)).Take(2).ToArray();
        if(matches.Length!=1)throw RuntimeBad("No active disconnected raid slot exists for this account");
        var runtime=matches[0];
        var slot=runtime.DisconnectedMembers[player.Account];
        if(slot.Uid!=player.Uid)throw RuntimeBad("Disconnected raid slot belongs to a different character UID");
        if(!state.Raids.TryGetValue(runtime.RaidId,out var raid))
            throw RuntimeBad("Disconnected raid roster is no longer active");
        if(expectedWireRaidId is not null&&expectedWireRaidId.Value!=WireRaidId(raid))
            throw RuntimeBad("Expected wire raid identity differs from the reserved raid");

        long nowTick=_runtimeServices!.Time.GetTimestamp();
        var nowUtc=_runtimeServices.Time.GetUtcNow();
        if(nowTick>=slot.DeadlineTick||nowUtc>=slot.DeadlineUtc)
            throw RuntimeBad("Disconnected raid slot wait window has expired");
        if(!_participants.IsCurrent(player)||!StructuralIdentity(player)||runtime.RetiredBindings.Contains(player))
            throw RuntimeBad("Rejoin requires a current active participant identity");
        var snapshot=player.Session.Snapshot;
        var account=snapshot.Get<LocalAccountSnapshot>();
        var channel=snapshot.Get<LocalChannelState>();
        if(!snapshot.Active||account?.Selected is not {} character||!LocalEntryRules.Owns(account,player.OwnerGuid)
            ||account.Account!=player.Account||account.Epoch!=player.Epoch||character.Id!=player.Uid
            ||account.Phase!=LocalEntryPhase.TownReady
            ||channel is not {Ready:true,Position:{}}||channel.SelectionGeneration!=player.SelectionGeneration
            ||LocalRaidLobbyRules.ChannelType(channel.Kind)!=raid.ChannelType
            ||player.ChannelId!=raid.ChannelId||player.ChannelType!=raid.ChannelType
            ||_catalog.Get(raid.RaidType)?.SourceHash!=runtime.Reservation.Lobby.SourceHash
            ||StageRuntimeKernel.SourceIdentity(_runtimeServices.GetProgram(runtime.Stage.Scope.RaidType,runtime.Reservation.Raid.Mode))!=runtime.Stage.Scope.SourceIdentity
            ||!LocalRaidLobbyRules.Eligible(character,runtime.Reservation.Lobby,channel.RelaxedClient110Admission)
            ||snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle}
            ||snapshot.Get<LocalTownRecovery>()?.Current(account)==true
            ||snapshot.Get<LocalFateState>()?.Current(account)==true
            ||snapshot.Get<LocalArcadeState>() is {Closed:false} arcade&&arcade.BelongsTo(account))
            throw RuntimeBad("Rejoining player does not meet current channel, TownReady or eligibility fences");

        var oldMember=raid.Members.SingleOrDefault(member=>member.Identity==slot.LastIdentity&&member.Identity.Uid==player.Uid)
            ??throw RuntimeBad("Disconnected slot no longer matches the retained raid member");
        long nextVersion=state.Version+1;
        var updatedMember=new LocalSharedRaidMember(player,character.Name,character.Job,
            character.Gameplay.Progression.GrowType,character.Level,
            oldMember.GroupNumber,oldMember.PreySlotCode,oldMember.ApprovalId,character.Revision) {PreyLocation=oldMember.PreyLocation};
        var nextLeader=raid.Leader==slot.LastIdentity?player:raid.Leader;
        var nextRaid=raid with
        {
            Version=nextVersion,
            Leader=nextLeader,
            Members=raid.Members.Select(member=>member.Identity==slot.LastIdentity?updatedMember:member).ToImmutableArray()
        };
        var nextParties=state.Parties;
        foreach(var party in state.Parties.Values.Where(party=>party.RaidId==raid.RaidId))
        {
            if(!party.Members.Any(member=>member.Identity==slot.LastIdentity))continue;
            var partyMembers=party.Members.Select(member=>member.Identity==slot.LastIdentity
                ?member with {Identity=player}:member).ToImmutableArray();
            nextParties=nextParties.SetItem(party.PartyId,party with
            {
                Members=partyMembers,
                Leader=PartyLeader(nextRaid,partyMembers),
                Version=nextVersion
            });
        }
        var rejoinEvent=new LocalRaidSharedRuntimeEvent(runtime.NextCursor,LocalRaidSharedRuntimeEventKind.MemberRejoined,
            null,player,null,[])
        {
            RunsAfter=runtime.Runs.Values.OrderBy(r=>r.PartyIndex).ToImmutableArray(),
            PhaseGeneration=runtime.Stage.Scope.PhaseGeneration
        };
        var history=runtime.History.Add(rejoinEvent);
        if(history.Length>256)history=history.RemoveAt(0);
        var nextRuntime=runtime with
        {
            DisconnectedMembers=runtime.DisconnectedMembers.Remove(player.Account),
            History=history,
            NextCursor=checked(runtime.NextCursor+1)
        };
        nextRaid=CapturePreyMemberLocations(nextRaid,nextRuntime);
        var workingState=state with
        {
            Raids=state.Raids.SetItem(raid.RaidId,nextRaid),
            Parties=nextParties,
            Memberships=state.Memberships.SetItem(player.Account,new(player,raid.RaidId,nextVersion)),
            Pending=state.Pending.Remove(player.Account)
        };
        nextRuntime=ReconcilePersonalScenes(state,nextRuntime,state.ChannelRuntimeActorIndices,out var personalActors,workingState);
        nextRuntime=nextRuntime with {Version=runtime.Version+1};
        var next=workingState with
        {
            Version=nextVersion,
            Runtimes=state.Runtimes.SetItem(raid.RaidId,nextRuntime),
            ChannelRuntimeActorIndices=personalActors
        };
        return RuntimeEffect(state,next,LocalRaidSharedRuntimeStatus.Rejoined,nextRuntime,
            validate:()=>RuntimeQualified(next,player,nextRuntime,allowDead:true)&&DisplayCurrent(updatedMember),actor:player);
    }

    private CommandEffect ExpireDisconnectedMembers(LocalRaidRecruitingState state,LocalRaidSharedRuntime runtime,long now)
    {
        var expired=runtime.DisconnectedMembers.Values.Where(member=>member.DeadlineTick<=now)
            .OrderBy(member=>member.DisconnectedAtTick).ThenBy(member=>member.Uid).ToArray();
        var expiredAccounts=expired.Select(member=>member.LastIdentity.Account).ToHashSet(StringComparer.Ordinal);
        var nextDisconnected=runtime.DisconnectedMembers.RemoveRange(expiredAccounts);
        var nextRetired=runtime.RetiredBindings.Union(expired.Select(member=>member.LastIdentity));
        var raid=state.Raids[runtime.RaidId];
        var remainingMembers=raid.Members.Where(member=>!expiredAccounts.Contains(member.Identity.Account)).ToImmutableArray();
        var onlineSurvivors=remainingMembers.Where(member=>!nextDisconnected.ContainsKey(member.Identity.Account)
            &&!nextRetired.Contains(member.Identity)).ToArray();

        bool leaderExpiredWithoutSuccessor=expiredAccounts.Contains(raid.Leader.Account)&&onlineSurvivors.Length==0;
        bool allGone=remainingMembers.IsEmpty||onlineSurvivors.Length==0&&nextDisconnected.IsEmpty;
        if(allGone||leaderExpiredWithoutSuccessor)
        {
            var runs=runtime.Runs;
            foreach(var run in runs.Values.Where(r=>r.Occupies).ToArray())
            {
                runs=runs.SetItem(run.PartyId,run with
                {
                    Phase=LocalDungeonPhase.Idle,
                    PendingSirocoTerminal=null,
                    Members=run.Members.Select(m=>m with {Life=LocalRaidSharedMemberLife.Exited}).ToImmutableArray()
                });
            }
            var mechanics=runtime.Mechanics;
            if(mechanics.SharedSource is {} source)
            {
                mechanics=mechanics with
                {
                    SharedSource=source with
                    {
                        Version=checked(source.Version+1),
                        NextPhaseAtTick=null,
                        StartAtTick=null
                    }
                };
            }
            var endedEffect=new LocalRaidSharedEndedEffect(runtime.Stage.Scope,Guid.NewGuid(),LocalRaidSharedEndReason.AllMembersExited);
            var endEvent=new LocalRaidSharedRuntimeEvent(runtime.NextCursor,LocalRaidSharedRuntimeEventKind.Clock,null,null,null,[])
            {
                SourceEffects=[endedEffect],
                RunsAfter=runs.Values.OrderBy(r=>r.PartyIndex).ToImmutableArray(),
                PhaseGeneration=runtime.Stage.Scope.PhaseGeneration
            };
            var history=runtime.History.Add(endEvent);
            if(history.Length>256)history=history.RemoveAt(0);
            var endedRuntime=runtime with
            {
                Phase=LocalRaidSharedRuntimePhase.Ended,
                Runs=runs,
                Mechanics=mechanics,
                RetiredBindings=nextRetired,
                DisconnectedMembers=ImmutableDictionary<string,LocalRaidDisconnectedMember>.Empty,
                History=history,
                NextCursor=checked(runtime.NextCursor+1)
            };
            return PublishRuntime(state,endedRuntime,LocalRaidSharedRuntimeStatus.ClockAdvanced);
        }

        long nextVersion=state.Version+1;
        var nextLeader=expiredAccounts.Contains(raid.Leader.Account)?onlineSurvivors[0].Identity:raid.Leader;
        var nextRaid=raid with {Version=nextVersion,Leader=nextLeader,Members=remainingMembers};
        var nextParties=state.Parties;
        foreach(var slot in expired)
            foreach(var party in nextParties.Values.Where(party=>party.RaidId==raid.RaidId).ToArray())
                nextParties=RemovePartyMember(nextParties,party,slot.LastIdentity,nextRaid,nextVersion);

        var nextRuntime=runtime with
        {
            DisconnectedMembers=nextDisconnected,
            RetiredBindings=nextRetired
        };
        nextRuntime=PlanRuntime(nextRuntime,LocalRaidSharedRuntimeEventKind.Clock,null,null);
        return PublishRuntime(state,nextRuntime,LocalRaidSharedRuntimeStatus.ClockAdvanced,
            updatedRaid:nextRaid,updatedParties:nextParties);
    }

    private CommandEffect RuntimeSkipPhaseBreak(LocalRaidRecruitingState state,LocalPlayerIdentity leader)
    {
        if(!state.Memberships.TryGetValue(leader.Account,out var membership)||membership.Identity!=leader
            ||!state.Runtimes.TryGetValue(membership.RaidId,out var runtime)
            ||!state.Raids.TryGetValue(membership.RaidId,out var raid))
            throw RuntimeBad("Phase break skip requires an active raid runtime membership");
        if(runtime.Phase!=LocalRaidSharedRuntimePhase.Running||raid.Leader!=leader||!RuntimeQualified(state,leader,runtime))
            throw RuntimeBad("Only the current qualified raid leader may skip the phase break");
        long now=_runtimeServices!.Time.GetTimestamp();
        if(PhaseBreakBlocker(state,runtime,raid,now) is {} reason)throw RuntimeBad(reason);
        var advanced=PlanRuntime(EndPhaseBreakAt(runtime,now),LocalRaidSharedRuntimeEventKind.PhaseBreakSkipped,null,null,actor:leader);
        return PublishRuntime(state,advanced,LocalRaidSharedRuntimeStatus.PhaseBreakSkipped,validate:leader);
    }

    private string? PhaseBreakBlocker(LocalRaidRecruitingState state,LocalRaidSharedRuntime runtime,LocalSharedRaid raid,long now)
    {
        if(!runtime.Stage.Cleared||runtime.Stage.Scope.StageIndex+1>=runtime.Reservation.Program.Common.PhaseMax
            ||runtime.Mechanics.SharedSource is not {NextPhaseAtTick:not null})
            return "Raid is not currently in an advanceable phase break";
        if(LocalRaidSharedSettlementGate.Pending(runtime)||!runtime.SettledRewardPhases.ContainsKey(runtime.Stage.Scope.StageIndex))
            return "Current phase reward settlement must finish before advancing to the next phase";
        if(PendingRevival(runtime)||runtime.Runs.Values.Any(run=>run.Occupies))
            return "All dungeon attempts and revivals must finish before advancing to the next phase";

        var onlineMembers=raid.Members.Where(member=>!runtime.DisconnectedMembers.ContainsKey(member.Identity.Account)
            &&!runtime.RetiredBindings.Contains(member.Identity)).ToArray();
        if(onlineMembers.Length==0)return "At least one online member is required";
        foreach(var member in onlineMembers)
        {
            if(!RuntimeQualified(state,member.Identity,runtime,allowDead:true))
                return "All online members must remain qualified before advancing to the next phase";
            var channel=member.Identity.Session.Snapshot.Get<LocalChannelState>();
            bool inWaitingOrPreyDeck=channel?.Position is {} position
                &&(LocalRaidLobbyRules.SameArea(position,runtime.Reservation.Lobby.WaitingPoint)
                    ||raid.RaidType==3&&position.Town==59&&position.Area is 3 or 4 or 5);
            if(!inWaitingOrPreyDeck)
                return "All online members must gather in the waiting area before advancing to the next phase";
        }

        if(now<runtime.Stage.ClockTick)return "Runtime clock origin moved backwards";
        if(runtime.Mechanics.SharedSource.TotalDeadlineTick is {} totalDeadline&&now>=totalDeadline)
            return "Raid total time limit has already expired";
        return null;
    }

    private static LocalRaidSharedRuntime EndPhaseBreakAt(LocalRaidSharedRuntime runtime,long now)
    {
        return runtime with
        {
            Mechanics=runtime.Mechanics with {SharedSource=runtime.Mechanics.SharedSource! with {NextPhaseAtTick=now}}
        };
    }
}
