using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class LocalRaidPhase2RuntimeTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Phase2 SkipPhaseBreak enforces leader reward-settlement waiting-area and empty-run fences then advances phase",()=>SkipPhaseBreakValidationAndAdvancement(false));
        yield return("Normal Prey clock advances settled phase only after online members gather",()=>SkipPhaseBreakValidationAndAdvancement(true));
        yield return("Phase2 300s disconnect window preserves slot transfers run leader distinguishes active leave and rejoins atomically",DisconnectWindowRejoinAndActiveLeave);
        yield return("Phase2 disconnect timeout transfers raid leader to online survivor or ends with AllMembersExited",DisconnectTimeoutLeaderTransferAndAllExited);
    }

    private static async Task SkipPhaseBreakValidationAndAdvancement(bool automatic)
    {
        await using var env=new Phase2Harness(3,ordinaryPhaseBreakSeconds:60);
        var p0=await env.AddPlayer(1,channelId:50);
        var p1=await env.AddPlayer(2,channelId:50);
        await env.JoinNormal([p0,p1]);
        Check.Equal(LocalRaidRecruitStatus.GroupChanged,(await env.Raids.ManageAsync(p0,new(2,p0.Uid,11,true))).Status);
        Check.Equal(LocalRaidRecruitStatus.GroupChanged,(await env.Raids.ManageAsync(p0,new(2,p1.Uid,12,true))).Status);
        p0=await env.MoveWaiting(p0,true);
        p1=await env.MoveWaiting(p1,true);

        var activated=await env.ReleaseOpeningCountdown(await env.Activate(p0,p1));
        await env.Board(p0,4);await env.Board(p1,4);
        ushort seq0=1,seq1=1;

        var sel=await env.Raids.SubmitRuntimeAsync(p0,new LocalRaidSharedSelectInput(activated.Runtime!.RaidId,activated.Runtime.Generation,101,seq0++));
        var ent=await env.Raids.SubmitRuntimeAsync(p0,new LocalRaidSharedEnterInput(Fence(sel.Runtime!,sel.Run!),seq0++));
        var ld0=await env.Raids.SubmitRuntimeAsync(p0,new LocalRaidSharedLoadedInput(Fence(ent.Runtime!,ent.Run!),seq0++));
        var rdy=await env.Raids.SubmitRuntimeAsync(p1,new LocalRaidSharedLoadedInput(Fence(ld0.Runtime!,ld0.Run!),seq1++));
        var cleared=await env.Raids.SubmitRuntimeAsync(p0,
            new LocalRaidSharedMonsterDeathInput(Fence(rdy.Runtime!,rdy.Run!),rdy.Run!.ActorFirst,seq0++)
            {
                Report=DeathReport(rdy.Run.ActorFirst,p0.Uid)
            });
        Check.True(cleared.Runtime!.Stage.Cleared);
        Check.True(cleared.Runtime.Mechanics.SharedSource?.NextPhaseAtTick is not null);

        Check.Equal(LocalRaidSharedRuntimeStatus.Rejected,(await env.Raids.SkipPhaseBreakAsync(p0)).Result);

        var raidId=cleared.Runtime.RaidId;
        if(automatic)Check.Equal((byte)0,(await env.Raids.AdvanceRuntimeClockAsync(raidId)).Runtime!.Stage.Scope.StageIndex);
        var settled=await env.SettleReward(cleared.Runtime,0);
        Check.Equal(LocalRaidSharedRuntimeStatus.RewardSettled,settled.Result);

        Check.Equal(LocalRaidSharedRuntimeStatus.Rejected,(await env.Raids.SkipPhaseBreakAsync(p1)).Result);

        p1=await env.MoveWaiting(p1,false);
        Check.Equal(LocalRaidSharedRuntimeStatus.Rejected,(await env.Raids.SkipPhaseBreakAsync(p0)).Result);

        if(automatic)Check.Equal((byte)0,(await env.Raids.AdvanceRuntimeClockAsync(raidId)).Runtime!.Stage.Scope.StageIndex);
        p1=await env.MoveWaiting(p1,true);
        var skipped=automatic?await env.Raids.AdvanceRuntimeClockAsync(raidId):await env.Raids.SkipPhaseBreakAsync(p0);
        Check.Equal(automatic?LocalRaidSharedRuntimeStatus.ClockAdvanced:LocalRaidSharedRuntimeStatus.PhaseBreakSkipped,skipped.Result);
        Check.Equal((byte)1,skipped.Runtime!.Stage.Scope.StageIndex);
        Check.True(skipped.Runtime.Mechanics.SharedSource!.NextPhaseAtTick is null);
        Check.Equal(automatic?LocalRaidSharedRuntimeEventKind.Clock:LocalRaidSharedRuntimeEventKind.PhaseBreakSkipped,skipped.Runtime.History[^1].Kind);
        Check.Equal(LocalRaidSharedRuntimeStatus.Rejected,(await env.Raids.SkipPhaseBreakAsync(p0)).Result);
    }

    private static async Task DisconnectWindowRejoinAndActiveLeave()
    {
        await using var env=new Phase2Harness(3,ordinaryPhaseBreakSeconds:30,disconnectWaitSeconds:300);
        var p0=await env.AddPlayer(1,channelId:50);
        var p1=await env.AddPlayer(2,channelId:50);
        var p2=await env.AddPlayer(3,channelId:50);
        await env.JoinNormal([p0,p1,p2]);
        await env.Raids.ManageAsync(p0,new(2,p0.Uid,11,true));
        await env.Raids.ManageAsync(p0,new(2,p1.Uid,12,true));
        await env.Raids.ManageAsync(p0,new(2,p2.Uid,21,true));
        p0=await env.MoveWaiting(p0,true);
        p1=await env.MoveWaiting(p1,true);
        p2=await env.MoveWaiting(p2,true);

        var activated=await env.ReleaseOpeningCountdown(await env.Activate(p0,p1,p2));
        var originalReservation=activated.Runtime!.Reservation;
        await env.Board(p0,4);await env.Board(p1,4);
        ushort seq0=1,seq1=1;

        var sel=await env.Raids.SubmitRuntimeAsync(p0,new LocalRaidSharedSelectInput(activated.Runtime.RaidId,activated.Runtime.Generation,101,seq0++));
        var ent=await env.Raids.SubmitRuntimeAsync(p0,new LocalRaidSharedEnterInput(Fence(sel.Runtime!,sel.Run!),seq0++));
        var ld0=await env.Raids.SubmitRuntimeAsync(p0,new LocalRaidSharedLoadedInput(Fence(ent.Runtime!,ent.Run!),seq0++));
        var rdy=await env.Raids.SubmitRuntimeAsync(p1,new LocalRaidSharedLoadedInput(Fence(ld0.Runtime!,ld0.Run!),seq1++));
        Check.Equal(p0,rdy.Run!.Leader);

        env.Participants.Players.Remove(p0.Session);
        var retiredOutcome=await env.Raids.RetireAsync(p0);
        Check.Equal(LocalRaidRecruitStatus.Retired,retiredOutcome.Status);
        Check.Equal(LocalRaidRecruitStatus.RetireReplay,(await env.Raids.RetireAsync(p0)).Status);

        var snapAfterDisc=env.Raids.Snapshot;
        var rtAfterDisc=snapAfterDisc.Runtimes[activated.Runtime.RaidId];
        var raidAfterDisc=snapAfterDisc.Raids[activated.Runtime.RaidId];
        Check.Equal(LocalRaidSharedRuntimePhase.Running,rtAfterDisc.Phase);
        Check.Equal(3,raidAfterDisc.Members.Length);
        Check.True(!snapAfterDisc.Memberships.ContainsKey(p0.Account));
        Check.True(rtAfterDisc.DisconnectedMembers.ContainsKey(p0.Account));
        Check.Equal(LocalRaidSharedRuntimeEventKind.MemberDisconnected,rtAfterDisc.History[^1].Kind);
        Check.Equal(p0,rtAfterDisc.History[^1].Actor);

        var runAfterDisc=rtAfterDisc.Runs[rdy.Run.PartyId];
        Check.Equal(LocalRaidSharedMemberLife.Exited,runAfterDisc.Members.Single(m=>m.Identity==p0).Life);
        Check.Equal(p1,runAfterDisc.Leader);

        env.Clock.AdvanceSeconds(40);
        var slotView=env.Raids.FindDisconnectedSlot(p0.Account,env.Clock.GetUtcNow());
        Check.True(slotView is not null);
        Check.Equal(raidAfterDisc.RaidId,slotView!.RaidId);
        Check.Equal(raidAfterDisc.Index,slotView.RaidIndex);
        Check.Equal((ushort)260,slotView.RemainSeconds);

        var p1Returned=await env.Raids.SubmitRuntimeAsync(p1,new LocalRaidSharedReturnInput(Fence(rtAfterDisc,runAfterDisc),seq1++));
        Check.Equal(LocalRaidSharedRuntimeStatus.Returned,p1Returned.Result);
        Check.Equal(LocalDungeonPhase.Idle,p1Returned.Run!.Phase);
        await env.Board(p1,3);

        var p2Left=await env.Raids.LeaveAsync(p2,p2.Uid);
        Check.Equal(LocalRaidRecruitStatus.Left,p2Left.Status);
        var snapAfterLeave=env.Raids.Snapshot;
        Check.True(!snapAfterLeave.Memberships.ContainsKey(p2.Account));
        Check.True(!snapAfterLeave.Runtimes[activated.Runtime.RaidId].DisconnectedMembers.ContainsKey(p2.Account));
        Check.True(snapAfterLeave.Runtimes[activated.Runtime.RaidId].RetiredBindings.Contains(p2));
        Check.Equal(2,snapAfterLeave.Raids[activated.Runtime.RaidId].Members.Length);

        var wrongUidIdentity=await env.ReconnectPlayer(1,uidOverride:999,epoch:2,revision:9,channelId:50);
        Check.Equal(LocalRaidSharedRuntimeStatus.Rejected,(await env.Raids.RejoinRuntimeAsync(wrongUidIdentity)).Result);
        env.Participants.Players.Remove(wrongUidIdentity.Session);

        var p0Reconnected=await env.ReconnectPlayer(1,uidOverride:p0.Uid,epoch:3,revision:10,waiting:true,channelId:50);
        Check.Equal(LocalRaidSharedRuntimeStatus.Rejected,
            (await env.Raids.RejoinRuntimeAsync(p0Reconnected,expectedWireRaidId:0x0001_FFFFU)).Result);

        uint validWireId=((uint)raidAfterDisc.ChannelId<<16)|raidAfterDisc.Index;
        Check.Equal(LocalRaidSharedRuntimeStatus.Rejected,
            (await env.Raids.RejoinRuntimeAsync(p0Reconnected,expectedWireRaidId:validWireId^(1U<<16))).Result);
        var rejoined=await env.Raids.RejoinRuntimeAsync(p0Reconnected,expectedWireRaidId:validWireId);
        Check.Equal(LocalRaidSharedRuntimeStatus.Rejoined,rejoined.Result);
        Check.Equal(LocalRaidSharedRuntimeStatus.RejoinReplay,
            (await env.Raids.RejoinRuntimeAsync(p0Reconnected,expectedWireRaidId:validWireId)).Result);

        Check.True(ReferenceEquals(originalReservation,rejoined.Runtime!.Reservation));
        Check.True(rejoined.Runtime.DisconnectedMembers.IsEmpty);
        Check.Equal(LocalRaidSharedRuntimeEventKind.MemberRejoined,rejoined.Runtime.History[^1].Kind);
        Check.Equal(p0Reconnected,rejoined.Raid!.Leader);
        Check.True(rejoined.Party is null);
        Check.Equal(p0Reconnected,env.Raids.Snapshot.Memberships[p0.Account].Identity);
        Check.True(rejoined.Recipients.Contains(p0Reconnected));
        Check.True(rejoined.Recipients.Contains(p1));

        await env.Board(p0Reconnected,4);await env.Board(p1,4);
        ushort newSeq0=1;
        var sel2=await env.Raids.SubmitRuntimeAsync(p0Reconnected,
            new LocalRaidSharedSelectInput(rejoined.Runtime.RaidId,rejoined.Runtime.Generation,101,newSeq0++));
        Check.Equal(LocalRaidSharedRuntimeStatus.Selected,sel2.Result);
        var ent2=await env.Raids.SubmitRuntimeAsync(p0Reconnected,
            new LocalRaidSharedEnterInput(Fence(sel2.Runtime!,sel2.Run!),newSeq0++));
        var ld2a=await env.Raids.SubmitRuntimeAsync(p0Reconnected,
            new LocalRaidSharedLoadedInput(Fence(ent2.Runtime!,ent2.Run!),newSeq0++));
        var ld2b=await env.Raids.SubmitRuntimeAsync(p1,
            new LocalRaidSharedLoadedInput(Fence(ld2a.Runtime!,ld2a.Run!),seq1++));
        Check.True(ld2b.Run is not null,ld2b.Reason??"Rejoined party did not finish loading");
        var clr2=await env.Raids.SubmitRuntimeAsync(p0Reconnected,
            new LocalRaidSharedMonsterDeathInput(Fence(ld2b.Runtime!,ld2b.Run!),ld2b.Run!.ActorFirst,newSeq0++)
            {
                Report=DeathReport(ld2b.Run.ActorFirst,p0Reconnected.Uid)
            });
        Check.Equal(LocalRaidSharedRuntimeStatus.MonsterDied,clr2.Result);
        Check.True(clr2.Runtime!.Stage.Cleared);

        var rewardSettled=await env.SettleReward(clr2.Runtime,0);
        Check.Equal(LocalRaidSharedRuntimeStatus.RewardSettled,rewardSettled.Result);
        Check.Equal(1U,rewardSettled.Runtime!.CompletedPhases[0].Participation.Clears(p0Reconnected.Uid,0,false));
    }

    private static async Task DisconnectTimeoutLeaderTransferAndAllExited()
    {
        await using(var env=new Phase2Harness(3,disconnectWaitSeconds:300))
        {
            var p0=await env.AddPlayer(1,channelId:50);
            var p1=await env.AddPlayer(2,channelId:50);
            await env.JoinNormal([p0,p1]);
            await env.Raids.ManageAsync(p0,new(2,p0.Uid,11,true));
            await env.Raids.ManageAsync(p0,new(2,p1.Uid,12,true));
            p0=await env.MoveWaiting(p0,true);
            p1=await env.MoveWaiting(p1,true);
            var activated=await env.ReleaseOpeningCountdown(await env.Activate(p0,p1));
            var raidId=activated.Runtime!.RaidId;

            env.Participants.Players.Remove(p0.Session);
            Check.Equal(LocalRaidRecruitStatus.Retired,(await env.Raids.RetireAsync(p0)).Status);

            env.Clock.AdvanceSeconds(299);
            Check.Equal(LocalRaidSharedRuntimeStatus.ClockSkipped,(await env.Raids.AdvanceRuntimeClockAsync(raidId)).Result);

            env.Clock.AdvanceSeconds(1);
            var expired=await env.Raids.AdvanceRuntimeClockAsync(raidId);
            Check.Equal(LocalRaidSharedRuntimeStatus.ClockAdvanced,expired.Result);
            Check.Equal(LocalRaidSharedRuntimePhase.Running,expired.Runtime!.Phase);
            Check.True(expired.Runtime.DisconnectedMembers.IsEmpty);
            Check.True(expired.Runtime.RetiredBindings.Contains(p0));
            Check.Equal(p1,expired.Raid!.Leader);
            Check.Equal(1,expired.Raid.Members.Length);
            Check.True(expired.Party is null);
            await env.Board(p1,4);

            var sel=await env.Raids.SubmitRuntimeAsync(p1,new LocalRaidSharedSelectInput(raidId,expired.Runtime.Generation,101,1));
            Check.Equal(LocalRaidSharedRuntimeStatus.Selected,sel.Result);
        }

        await using(var soloEnv=new Phase2Harness(3,disconnectWaitSeconds:300))
        {
            var solo=await soloEnv.AddPlayer(1,channelId:50);
            Check.Equal(LocalRaidRecruitStatus.Created,
                (await soloEnv.Raids.CreateAsync(solo,new(3,[83],1,0,0,0))).Status);
            solo=await soloEnv.MoveWaiting(solo,true);
            var activated=await soloEnv.Activate(solo);
            var raidId=activated.Runtime!.RaidId;

            soloEnv.Participants.Players.Remove(solo.Session);
            Check.Equal(LocalRaidRecruitStatus.Retired,(await soloEnv.Raids.RetireAsync(solo)).Status);
            Check.Equal(LocalRaidSharedRuntimePhase.Running,soloEnv.Raids.Snapshot.Runtimes[raidId].Phase);

            soloEnv.Clock.AdvanceSeconds(300);
            var ended=await soloEnv.Raids.AdvanceRuntimeClockAsync(raidId);
            Check.Equal(LocalRaidSharedRuntimeStatus.ClockAdvanced,ended.Result);
            Check.Equal(LocalRaidSharedRuntimePhase.Ended,ended.Runtime!.Phase);
            Check.True(ended.Runtime.DisconnectedMembers.IsEmpty);
            Check.True(ended.Runtime.History[^1].SourceEffects.OfType<LocalRaidSharedEndedEffect>()
                .Any(e=>e.Reason==LocalRaidSharedEndReason.AllMembersExited));
            Check.Equal(0,soloEnv.Raids.Snapshot.Raids.Count);
            Check.Equal(0,soloEnv.Raids.Snapshot.Parties.Count);
            Check.Equal(0,soloEnv.Raids.Snapshot.Memberships.Count);
        }
    }

    private static LocalRaidSharedDeathReport DeathReport(ushort actor,ushort owner)
    {
        var bytes=new byte[74];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes,actor);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4),owner);
        return new(owner,bytes.ToImmutableArray());
    }

    private static LocalRaidSharedRunFence Fence(LocalRaidSharedRuntime runtime,LocalRaidSharedRun run)
        =>new(runtime.RaidId,runtime.Generation,runtime.Stage.Scope.PhaseGeneration,run.PartyId,run.RunId,
            run.RoomGeneration,runtime.Stage.Scope.SourceIdentity,run.Prepared.Layout.ResourceHash);

    private static LocalAssetsSnapshot MakeStackAssets(Guid owner,ushort uid,long revision,params (uint Id,uint Count)[] items)
    {
        var list=items.Select((item,idx)=>new LocalItemAsset(
            Guid.NewGuid(),
            new(item.Id,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,1,new('C',64)),
            item.Count,0,checked((ushort)(65+idx)),new(0,0),new byte[119].ToImmutableArray(),[])).ToImmutableArray();
        return new LocalAssetsSnapshot(owner,1,uid,revision,[]){Items=list};
    }

    private sealed class PreparedSharedWrite(LocalRaidSharedAdmissionReceipt receipt):IPreparedLocalRaidSharedAdmissionWrite
    {
        public LocalRaidSharedAdmissionReceipt Receipt=>receipt;
        public bool Replay=>false;
        public ImmutableArray<LocalRaidSharedAdmissionPreparedMember> Members=>[];
        public void Commit(){}
        public void Dispose(){}
    }

    private sealed class PreparedRewardWrite(LocalRaidRewardCompletion completion):IPreparedLocalRaidRewardCompletion
    {
        public LocalRaidRewardCompletion Completion=>completion;
        public bool Replay=>false;
        public void Commit(){}
        public void Dispose(){}
    }

    private sealed class Phase2Clock:TimeProvider
    {
        public long Tick=1_000;
        public override long TimestampFrequency=>1_000;
        public override long GetTimestamp()=>Tick;
        public override DateTimeOffset GetUtcNow()=>new DateTimeOffset(2026,11,18,0,0,0,TimeSpan.Zero).AddMilliseconds(Tick);
        public void AdvanceSeconds(int seconds)=>Tick+=(long)seconds*TimestampFrequency;
    }

    private sealed class Phase2LobbyCatalog:ILocalRaidLobbyCatalog
    {
        public LocalRaidLobbyDefinition Rules=null!;
        public ImmutableArray<LocalRaidLobbyDefinition> Lobbies=>[Rules];
        public LocalRaidLobbyDefinition? Get(byte raidType)=>raidType==Rules.RaidType?Rules:null;
    }

    private sealed class Phase2Participants:ILocalRaidParticipants
    {
        public Dictionary<GameSession,LocalPlayerIdentity> Players {get;}=[];
        public bool TryGetIdentity(GameSession session,out LocalPlayerIdentity identity)=>Players.TryGetValue(session,out identity!);
        public bool TryGetIdentity(Guid sessionId,out LocalPlayerIdentity identity)
        {
            identity=Players.Values.SingleOrDefault(p=>p.Session.Id==sessionId)!;
            return identity is not null;
        }
        public bool IsCurrent(LocalPlayerIdentity identity)=>Players.TryGetValue(identity.Session,out var current)&&current==identity;
    }

    private sealed class Phase2Store:ILocalEntryStore
    {
        public Dictionary<Guid,LocalAccountSnapshot> Accounts {get;}=[];
        public Task InitializeLocalEntryAsync(CancellationToken token)=>Task.CompletedTask;
        public Task<LocalAccountSnapshot> ReadLocalEntryAsync(Guid owner,long epoch,CancellationToken token)
        {
            var acc=Accounts[owner];
            if(acc.Epoch!=epoch)throw new LocalEntryLeaseException();
            return Task.FromResult(acc);
        }
        public ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid owner,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareCreateAsync(LocalAccountSnapshot expected,string name,LocalCharacterTemplate template,uint created,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareSaveAsync(LocalAccountSnapshot expected,LocalAccountSnapshot next,bool releaseOwner,CancellationToken token)=>throw new NotSupportedException();
        public Task ReleaseOwnerAsync(Guid owner,CancellationToken token)=>Task.CompletedTask;
    }

    private sealed record Seed(LocalAccountSnapshot Account,LocalChannelState Channel):SessionCommand;
    private sealed record Seeded(Seed Seed):IModuleOutcome
    {
        public string Status=>"Seeded";
        public ImmutableArray<IModuleState> StateChanges=>[Seed.Account,Seed.Channel];
    }

    private sealed class SeedExecutor(Phase2Store store):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            _=store;
            return command is Seed seed
                ?ValueTask.FromResult(new CommandEffect("Seed",new Seeded(seed)))
                :throw new NotSupportedException();
        }
    }

    private sealed class Phase2SourceCatalog:ILocalRaidStageCatalog,ILocalRaidDungeonCatalog,ILocalRaidSourceRewardCatalog
    {
        public readonly Dictionary<(byte RaidType,LocalRaidMode Mode),StageProgram> Programs=[];
        public readonly Dictionary<(byte RaidType,LocalRaidMode Mode,byte Stage,uint Id),LocalRaidDungeonDefinition> Dungeons=[];
        public readonly Dictionary<(byte RaidType,LocalRaidMode Mode),LocalRaidRewardSource> Rewards=[];
        private readonly LocalGiftBoxDefinition _booster=new(
            new(9001,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,1,new('D',64)),0,[])
        {
            RandomUse=true,
            RandomPools=[new(1,[new(100,new(7001,2,new(7001,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,1,new('E',64))))])]
        };

        public bool TryGetOrdinary(byte raidType,out StageProgram program)=>Programs.TryGetValue((raidType,LocalRaidMode.Normal),out program!);
        public bool TryGet(byte raidType,LocalRaidMode mode,out StageProgram program)=>Programs.TryGetValue((raidType,mode),out program!);
        public bool TryGetOrdinary(byte raidType,byte stageIndex,uint dungeon,out LocalRaidDungeonDefinition definition)
            =>Dungeons.TryGetValue((raidType,LocalRaidMode.Normal,stageIndex,dungeon),out definition!);
        public bool TryGet(byte raidType,LocalRaidMode mode,byte stageIndex,uint dungeon,out LocalRaidDungeonDefinition definition)
            =>Dungeons.TryGetValue((raidType,mode,stageIndex,dungeon),out definition!);

        public LocalRaidRewardSource Get(byte raidType)=>Rewards[(raidType,LocalRaidMode.Normal)];
        public LocalRaidRewardSource Get(byte raidType,LocalRaidMode mode)=>Rewards[(raidType,mode)];
        public LocalGiftBoxDefinition GetBooster(uint template)=>template==9001?_booster:throw new InvalidDataException("Unknown test booster");
    }

    private sealed class Phase2Harness:IAsyncDisposable
    {
        public readonly byte RaidType;
        public readonly LocalChannelKind ChannelKind;
        public readonly Phase2Clock Clock=new();
        public readonly Phase2LobbyCatalog Catalog=new();
        public readonly Phase2Participants Participants=new();
        public readonly Phase2Store Store=new();
        public readonly Phase2SourceCatalog Sources=new();
        public readonly LocalRaidSharedSourceServices Services;
        public readonly LocalRaidRecruiting Raids;
        private readonly List<GameSession> _sessions=[];

        public Phase2Harness(byte raidType,int ordinaryPhaseBreakSeconds=10,int singlePhaseBreakSeconds=10,int disconnectWaitSeconds=300)
        {
            RaidType=raidType;
            ChannelKind=raidType switch {3=>LocalChannelKind.Prey,6=>LocalChannelKind.Siroco,_=>LocalChannelKind.Ozma};
            byte channelType=raidType switch {3=>(byte)50,6=>(byte)67,_=>(byte)76};
            ushort town=raidType switch {3=>(ushort)59,6=>(ushort)83,_=>(ushort)98};
            Catalog.Rules=new LocalRaidLobbyDefinition(raidType,channelType,95,8935,
                new(town,1,820,200,5),new(town,2,900,260,5),767,768,1,12,true,false,new('A',64))
            {
                MaximumParties=3,
                HasSingleCost=true,
                NormalEntryCosts=[new(501,1)],
                SingleEntryCosts=[new(601,1)]
            };

            BuildSources(raidType,ordinaryPhaseBreakSeconds,singlePhaseBreakSeconds,disconnectWaitSeconds);
            Services=new LocalRaidSharedSourceServices(Sources,Sources,_=>null,_=>null,Clock);
            Raids=new LocalRaidRecruiting(Catalog,Participants,64,8,Services);
        }

        private void BuildSources(byte raidType,int ordinaryBreak,int singleBreak,int disconnectWait)
        {
            var archive=new StageArchiveIdentity(new('5',64),4096);
            var atOrd=new StageSourceSpan($"raid-{raidType}-ord.etc",1,200,new('1',64));
            var atSng=new StageSourceSpan($"raid-{raidType}-sng.etc",1,200,new('2',64));
            var resOrd=new StageResourceIdentity(atOrd.ResourcePath,new('3',64),new('4',64),atOrd.ResourcePath+".sym",new('6',64),new('7',64)){Archive=archive};
            var resSng=new StageResourceIdentity(atSng.ResourcePath,new('8',64),new('9',64),atSng.ResourcePath+".sym",new('A',64),new('B',64)){Archive=archive};

            StageRawRow Raw(StageSourceSpan span,string tag,params int[] vals)
                =>new(tag,vals.Select(v=>(StageRawAtom)new StageRawInteger(v,v.ToString(),1)).ToImmutableArray(),span);

            LocalRaidDungeonDefinition MakeDgn(LocalRaidMode mode,byte modeStage,uint id,uint mapId,uint monsterCode,char hashChar)
            {
                var room=new LocalDungeonRoom(0,0,mapId,[new(monsterCode,100,3)]);
                var layout=new LocalDungeonDefinition(id,95,0,0,0,room)
                {
                    Rooms=[room],
                    ResourceHash=new(hashChar,64),
                    UsesOrdinaryRewards=false,
                    UsesOrdinaryMonsterDrops=false,
                    DisableExperience=true,
                    EntryFatigueCost=0,
                    RoomFatigueCost=0
                };
                return new(raidType,modeStage,id,new((char)(hashChar+1),64),layout,null){Mode=mode,CoinLimit=2};
            }

            var hp0=new StageSymbol(50,"DGN0 HP");
            var hp1=new StageSymbol(51,"DGN1 HP");
            var singleType=new StageSymbol(129,"SINGLE RAID TYPE");
            var speed=new StageSymbol(202,"SLENIKON SPEED");
            var syms=ImmutableDictionary<string,StageSymbol>.Empty.Add(hp0.Name,hp0).Add(hp1.Name,hp1).Add(singleType.Name,singleType).Add(speed.Name,speed);

            StageProgram BuildGeneric(LocalRaidMode mode,StageResourceIdentity res,StageSourceSpan span,uint d0,uint d1,int phaseBreak)
            {
                var r0=new StageRule(0,new StageDungeonEvent(StageDungeonEventKind.Cleared,new((int)d0),span),[],[new StageClearPhase(span)],span);
                var stg0=new StageDefinition(0,"p0",new("f.img",0),null,
                    [new(new((int)d0),null,new(hp0,1),StageDungeonState.Open,1,null,null,null,null,span)],[],[],[r0],[],[],[],span);
                var r1=new StageRule(0,new StageDungeonEvent(StageDungeonEventKind.Cleared,new((int)d1),span),[],[new StageClearPhase(span)],span);
                var stg1=new StageDefinition(1,"p1",new("f.img",0),null,
                    [new(new((int)d1),null,new(hp1,1),StageDungeonState.Open,1,null,null,null,null,span)],[],[],[r1],[],[],[],span);
                var prelude=raidType==3
                    ?ImmutableArray.Create(Raw(span,"DIE IMPRISON TIME",20,20,20,20,20))
                    :ImmutableArray.Create(Raw(span,"REVIVAL TIME",20,20));
                var common=new StageCommonConfiguration(2,[1800,1800],3600,phaseBreak,0,[0,0,0,0],null,
                    mode==LocalRaidMode.Guide?1:12,mode==LocalRaidMode.Guide?1:3,1,
                    [Catalog.Rules.WaitingPoint.Town,2],disconnectWait,prelude);
                return new StageProgram(raidType,res,syms,common,new(null,[],[],[],[],[]),[stg0,stg1],[])
                {
                    Mode=mode,
                    ModeEntryCosts=mode==LocalRaidMode.Guide?[new(601,1)]:null
                };
            }

            Sources.Programs[(raidType,LocalRaidMode.Normal)]=BuildGeneric(LocalRaidMode.Normal,resOrd,atOrd,101,102,ordinaryBreak);
            Sources.Programs[(raidType,LocalRaidMode.Guide)]=BuildGeneric(LocalRaidMode.Guide,resSng,atSng,400001301,400001302,singleBreak);

            Sources.Dungeons[(raidType,LocalRaidMode.Normal,0,101)]=MakeDgn(LocalRaidMode.Normal,0,101,1001,2001,'1');
            Sources.Dungeons[(raidType,LocalRaidMode.Normal,1,102)]=MakeDgn(LocalRaidMode.Normal,1,102,1002,2002,'3');
            Sources.Dungeons[(raidType,LocalRaidMode.Guide,0,400001301)]=MakeDgn(LocalRaidMode.Guide,0,400001301,2001,3001,'5');
            Sources.Dungeons[(raidType,LocalRaidMode.Guide,1,400001302)]=MakeDgn(LocalRaidMode.Guide,1,400001302,2002,3002,'7');

            foreach(var mode in new[]{LocalRaidMode.Normal,LocalRaidMode.Guide})
            {
                var prog=Sources.Programs[(raidType,mode)];
                var pool=new LocalRaidRewardPool("pool-"+mode,LocalRaidRewardAudience.EveryEligibleMember,
                    [new(0,"card",-1,100,9001,[],"row-src")]);
                Sources.Rewards[(raidType,mode)]=new LocalRaidRewardSource(
                    raidType,prog.Source,$"reward-{raidType}-{mode}",
                    new("reset-v1","synthetic-evidence",2,2,6,DayOfWeek.Thursday,true,false),
                    [
                        new(0,1,LocalRaidRewardCountScope.CurrentPhase,[],[],[pool],"phase0-ev"),
                        new(1,1,LocalRaidRewardCountScope.CurrentPhase,[],[],[pool],"phase1-ev")
                    ],
                    null){Mode=mode};
            }
        }

        public async Task<LocalPlayerIdentity> AddPlayer(int number,int channelId=67)
        {
            var session=new GameSession(8,new LocalRaidExecutor(Store,Catalog,new SeedExecutor(Store),null,Raids));
            _sessions.Add(session);
            ushort uid=checked((ushort)(200+number));
            var character=new LocalCharacter(uid,0,"P"+number,2,100,0,1,new(ImmutableDictionary<string,long>.Empty),
                Catalog.Rules.RecruitingPoint.Town,1,820,200,5,0,new('A',64))
            {
                Gameplay=new([],new(0,0,0,1,156,156,0,100,100),
                    LocalQuestState.Empty with {Cleared=LocalQuestState.Empty.Cleared.Add(Catalog.Rules.RequiredQuest,1)},true)
            };
            var account=new LocalAccountSnapshot("cloud:"+number,session.Id,1,LocalEntryPhase.TownReady,[character],character);
            var channel=new LocalChannelState(ChannelKind,true,Catalog.Rules.RecruitingPoint){SelectionGeneration=1};
            Store.Accounts[session.Id]=account;
            await session.SubmitAsync(new Seed(account,channel));
            var identity=new LocalPlayerIdentity(session,account.Account,session.Id,1,uid,1,channelId,Catalog.Rules.ChannelType,1);
            Participants.Players[session]=identity;
            return identity;
        }

        public async Task<LocalPlayerIdentity> ReconnectPlayer(int number,ushort uidOverride,long epoch,long revision,bool waiting=true,int channelId=67)
        {
            var session=new GameSession(8,new LocalRaidExecutor(Store,Catalog,new SeedExecutor(Store),null,Raids));
            _sessions.Add(session);
            var point=waiting?Catalog.Rules.WaitingPoint:Catalog.Rules.RecruitingPoint;
            var character=new LocalCharacter(uidOverride,0,"P"+number,2,100,0,revision,new(ImmutableDictionary<string,long>.Empty),
                point.Town,point.Area,point.X,point.Y,5,0,new('A',64))
            {
                Gameplay=new([],new(0,0,0,1,156,156,0,100,100),
                    LocalQuestState.Empty with {Cleared=LocalQuestState.Empty.Cleared.Add(Catalog.Rules.RequiredQuest,1)},true)
            };
            var account=new LocalAccountSnapshot("cloud:"+number,session.Id,epoch,LocalEntryPhase.TownReady,[character],character);
            var channel=new LocalChannelState(ChannelKind,true,point){SelectionGeneration=2};
            Store.Accounts[session.Id]=account;
            await session.SubmitAsync(new Seed(account,channel));
            var identity=new LocalPlayerIdentity(session,account.Account,session.Id,epoch,uidOverride,2,channelId,Catalog.Rules.ChannelType,1);
            Participants.Players[session]=identity;
            return identity;
        }

        public async Task JoinNormal(IReadOnlyList<LocalPlayerIdentity> players)
        {
            Check.Equal(LocalRaidRecruitStatus.Created,
                (await Raids.CreateAsync(players[0],new(RaidType,[82],0,0,0,7))).Status);
            foreach(var p in players.Skip(1))
            {
                Check.Equal(LocalRaidRecruitStatus.Applied,(await Raids.ApplyAsync(p,players[0].Uid,0,0)).Status);
                Check.Equal(LocalRaidRecruitStatus.Approved,(await Raids.ApproveAsync(players[0],p.Uid)).Status);
            }
        }

        public async Task Board(LocalPlayerIdentity player,ushort area)
        {
            var snap=player.Session.Snapshot;
            await player.Session.SubmitAsync(new Seed(snap.Get<LocalAccountSnapshot>()!,
                snap.Get<LocalChannelState>()! with {Position=new(59,area,800,200,5)}));
            var result=await Raids.RefreshPreyBoardingAsync(player);
            Check.True(result.Result!=LocalRaidSharedRuntimeStatus.Rejected,result.Reason??"Boarding rejected");
        }

        public async Task<LocalPlayerIdentity> MoveWaiting(LocalPlayerIdentity player,bool waiting)
        {
            var snap=player.Session.Snapshot;
            var acc=snap.Get<LocalAccountSnapshot>()!;
            var chan=snap.Get<LocalChannelState>()! with {Position=waiting?Catalog.Rules.WaitingPoint:Catalog.Rules.RecruitingPoint};
            await player.Session.SubmitAsync(new Seed(acc,chan));
            return player;
        }

        public async Task<LocalRaidSharedRuntimeOutcome> Activate(params LocalPlayerIdentity[] members)
        {
            var reserved=await Raids.ReserveRuntimeAsync(members[0],Guid.NewGuid());
            Check.True(reserved.Result==LocalRaidSharedRuntimeStatus.Reserved,$"Reserve failed: {reserved.Result} ({reserved.Reason})");
            var res=reserved.Reservation!;
            uint ticketId=res.Raid.Mode==LocalRaidMode.Guide?601U:501U;
            var memberInputs=members.Select(m=>
            {
                var acc=m.Session.Snapshot.Get<LocalAccountSnapshot>()!;
                var chan=m.Session.Snapshot.Get<LocalChannelState>()!;
                return new LocalRaidSharedAdmissionMember(m,acc,MakeStackAssets(m.OwnerGuid,m.Uid,acc.Selected!.Revision,(ticketId,3)),chan);
            }).ToImmutableArray();
            var req=new LocalRaidSharedAdmissionRequest(res.Raid,res.Parties,res.Lobby,res.Program,
                res.InitializationImage,memberInputs);
            var plan=LocalRaidSharedAdmissionRules.Plan(req);
            using var write=new PreparedSharedWrite(plan.Receipt);
            var proof=LocalRaidSharedCommittedAdmission.Commit(req,write);
            var activated=await Raids.FinalizeRuntimeAsync(res.ReservationId,proof);
            Check.True(activated.Result==LocalRaidSharedRuntimeStatus.Activated,$"Finalize failed: {activated.Result} ({activated.Reason})");
            return activated;
        }

        public async Task<LocalRaidSharedRuntimeOutcome> ReleaseOpeningCountdown(LocalRaidSharedRuntimeOutcome activated)
        {
            if(activated.Runtime!.Mechanics.SharedSource is {PreparationStarted:false,StartAtTick:not null})
            {
                var clock=await Raids.AdvanceRuntimeClockAsync(activated.Runtime.RaidId);
                Check.True(clock.Result==LocalRaidSharedRuntimeStatus.ClockAdvanced,$"Opening clock failed: {clock.Result} ({clock.Reason})");
                return clock;
            }
            return activated;
        }

        public async Task<LocalRaidSharedRuntimeOutcome> SettleReward(LocalRaidSharedRuntime runtime,byte stageIndex)
        {
            var req=new LocalRaidRewardCompletionRequest(runtime,stageIndex);
            var completion=LocalRaidRewardRules.Complete(req,Sources);
            using var write=new PreparedRewardWrite(completion);
            var proof=LocalRaidSharedCommittedReward.Commit(req,Sources,write);
            return await Raids.ConfirmRuntimeRewardAsync(runtime.RaidId,proof);
        }

        public async ValueTask DisposeAsync()
        {
            await Raids.DisposeAsync();
            foreach(var s in _sessions)await s.DisposeAsync();
        }
    }
}
