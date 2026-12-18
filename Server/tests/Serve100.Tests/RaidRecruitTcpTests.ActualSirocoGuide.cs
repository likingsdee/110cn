using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class RaidRecruitTcpTests
{
    // Native create/start/first entry/terminal use signed TLS. Intermediate room
    // inputs use the same player's dispatcher, actual PVF and isolated SQL store.
    // Death reports are client delegated, not a claim of independent combat HP.
    private enum OzmaFirstRoomExit { Retreat, FallenRetreat, Wipe }
    private static async Task CheckOzmaGuideActiveReconnect(Fixture f,Peer leader,LocalRaidLobbyDefinition lobby,
        LocalRaidSharedRuntime runtime,uint raidId,ILocalRaidSourceRewardCatalog rewards)
    {
        string account=PartyAccounts[0];
        var oldOwner=f.Owner(account);
        leader.Disconnect();
        await oldOwner.Completion.WaitAsync(f.Token);
        await f.Until(()=>f.Recruiting.Snapshot.Runtimes[runtime.RaidId].DisconnectedMembers.ContainsKey(account));

        leader=await f.OpenReady(account);
        var slot=(await leader.Wait(p=>p.Class==0&&p.Opcode==823)).Packet;
        Check.Equal(raidId,BinaryPrimitives.ReadUInt32LittleEndian(slot.Body));
        Check.Equal(lobby.RecruitingPoint,f.Owner(account).Snapshot.Get<LocalChannelState>()?.Position);
        int mark=leader.Mark;
        await leader.Send(660,new PacketWriter().U32(raidId).Bytes(),610);
        Check.Bytes([1],(await leader.Wait(p=>p.Class==1&&p.Opcode==660&&p.Sequence==610,mark)).Packet.Body);
        await leader.Wait(p=>p.Class==0&&p.Opcode==578&&p.Body.Length>8
            &&BinaryPrimitives.ReadUInt32LittleEndian(p.Body)==raidId
            &&BinaryPrimitives.ReadUInt32LittleEndian(p.Body.AsSpan(4))==0,mark);
        await Waiting(f,leader,611);
        await Waiting(f,leader,612);
        Check.Equal(lobby.SingleWaitingPoint??lobby.WaitingPoint,f.Owner(account).Snapshot.Get<LocalChannelState>()?.Position);
        Check.Equal(runtime.RaidId,SharedTcpRuntime(f).RaidId);
        await SharedTcpStock(f,1,2,1);

        mark=leader.Mark;
        await leader.Send(657,new PacketWriter().U16(f.Uid(account)).Bytes(),613);
        Check.Bytes([1,0],(await leader.Wait(p=>p.Class==1&&p.Opcode==657&&p.Sequence==613,mark)).Packet.Body);
        await leader.Wait(p=>p.Class==0&&p.Opcode==24&&p.Body[0]==lobby.RecruitingPoint.Town
            &&p.Body[1]==lobby.RecruitingPoint.Area,mark);
        Check.True(!f.Recruiting.Snapshot.Memberships.ContainsKey(account));
        Check.True(f.Recruiting.FindDisconnectedSlot(account,DateTimeOffset.UtcNow) is null);
        mark=leader.Mark;
        await leader.Send(656,new PacketWriter().U8(7).U32(4).Raw("RAID"u8).U8(1).U8(0).U8(0).U8(5).Bytes(),614);
        var created=(await leader.Wait(p=>p.Class==1&&p.Opcode==656&&p.Sequence==614,mark)).Packet;
        Check.Equal((byte)1,created.Body[0]);
        uint replacementId=BinaryPrimitives.ReadUInt32LittleEndian(created.Body.AsSpan(1));
        Check.True(replacementId!=raidId);
        await leader.OwnRaid(replacementId,1,mark,guide:true);
        await Waiting(f,leader,615);

        using var clock=f.SharedTcp!.CreateClock(f.Recruiting,f.Delivery,f.Store,rewards);
        await clock.StartAsync(f.Token);
        try
        {
            await f.Until(()=>!f.Recruiting.Snapshot.Runtimes.ContainsKey(runtime.RaidId));
            Check.Equal(1L,f.Scalar($"SELECT COUNT(*) FROM local_raid_attempts WHERE raid_id='{runtime.RaidId:N}' AND state=1 AND close_manifest IS NOT NULL"));
        }
        finally {await clock.StopAsync(CancellationToken.None);}
        await SharedTcpStart(leader,616,true);
        await SharedTcpStock(f,1,1,2);
    }

    private static async Task ActualRaidRun(byte raidType,int channel,LocalRaidMode mode,
        Func<Fixture,Peer,PreyClock,ushort,Task>? verifyThrone=null,bool reconnectAtFinal=false,
        OzmaFirstRoomExit firstRoomExit=OzmaFirstRoomExit.Retreat,bool? timeoutAfterReturn=null,bool reconnectFromDungeon=false)
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var stream=File.OpenRead(config.PvfPath);
        string hash=Convert.ToHexString(SHA256.HashData(stream));
        var archive=new StageArchiveIdentity(hash,stream.Length);
        using var pvf=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath,sourceSha256:hash,stableSource:true);
        var resources=new LocalRaidResourceCatalog(pvf);resources.Prepare();
        var stages=new LocalRaidStageCatalog(pvf,resources,archive);stages.Prepare();
        var layouts=new LocalRaidDungeonCatalog(pvf,resources,stages);layouts.Prepare();
        var products=new LocalRaidSharedSourceCatalog(pvf,stages.AllPrograms,archive,layouts);
        var rewards=LocalRaidSourceRewardCatalog.CreateSourceRewardV1(pvf,resources,stages,new LocalPvfGiftBoxCatalog(pvf));rewards.Prepare();
        var clock=new PreyClock();
        var source=new LocalRaidSharedSourceServices(stages,layouts,products.Forms,products.Gates,clock,
            ozmaNative:products.OzmaNative,ozmaPersonal:products.OzmaPersonal);
        var lobbies=new LocalRaidLobbyCatalog(pvf,resources);lobbies.Prepare();
        var towns=new LocalTownRoutes(pvf);towns.Prepare();
        bool ozma=raidType==7;
        byte normalChannel=ozma?(byte)76:(byte)67;
        var lobby=lobbies.Get(raidType)!;
        bool guide=mode==LocalRaidMode.Guide;
        uint ticket=LocalRaidModeRules.Lobby(lobby,mode).NormalEntryCosts.Single().Item;
        await using var setup=new SharedTcpSource(raidType,ticket){ActualSource=source,ActualRewards=rewards,ActualLobbies=lobbies,ActualTowns=towns,SeedRevivalCoin=ozma&&!guide};
        await using var f=await Fixture.Create(raidType,sharedTcp:setup,channel:channel);
        Peer leader;
        if(channel!=normalChannel)
        {
            string leaderAccount=PartyAccounts[0];
            int normalPort=await f.NativeDirectoryPort(leaderAccount,normalChannel);
            var normal=await f.OpenReady(leaderAccount,directoryPort:normalPort,expectedChannel:normalChannel);
            var previousOwner=f.Owner(leaderAccount);
            var previous=f.Account(leaderAccount);
            Check.Equal(ozma?LocalChannelKind.Ozma:LocalChannelKind.Siroco,previousOwner.Snapshot.Get<LocalChannelState>()!.Kind);
            Check.Equal(lobby.RecruitingPoint,previousOwner.Snapshot.Get<LocalChannelState>()!.Position);
            int guidePort=await f.NativeDirectoryPort(leaderAccount,checked((byte)channel));
            Check.True(guidePort!=normalPort);
            normal.Disconnect();
            await previousOwner.Completion.WaitAsync(f.Token);
            leader=await f.OpenReady(leaderAccount,directoryPort:guidePort);
            var current=f.Account(leaderAccount);
            Check.Equal(previous.Account,current.Account);
            Check.Equal(previous.Selected!.Id,current.Selected!.Id);
            Check.True(previous.OwnerGuid!=current.OwnerGuid && current.Epoch>previous.Epoch);
            Check.Equal(ozma?LocalChannelKind.OzmaGuide:LocalChannelKind.SirocoGuide,f.Owner(leaderAccount).Snapshot.Get<LocalChannelState>()!.Kind);
        }
        else leader=(await ReadyParty(f,1)).Single();
        Check.Equal(lobby.RecruitingPoint,f.Owner(PartyAccounts[0]).Snapshot.Get<LocalChannelState>()?.Position);
        if(channel!=normalChannel)
        {
            ushort request=10;
            foreach(var (single,subtype) in new (byte,byte)[]{(0,0),(1,3)})
            {
                int before=leader.Mark;
                await leader.Send(656,new PacketWriter().U8(raidType).U32(4).Raw("MODE"u8).U8(single).U8(0).U8(subtype).U8(5).Bytes(),request);
                var denied=await leader.Wait(p=>p.Class==1&&p.Opcode==656&&p.Sequence==request,before);
                Check.Equal((byte)0,denied.Packet.Body[0]);request++;
            }
            Check.True(f.Recruiting.Snapshot.Raids.IsEmpty);await SharedTcpStock(f,1,3,0);
        }
        int mark=leader.Mark;
        await leader.Send(656,new PacketWriter().U8(raidType).U32(4).Raw("RAID"u8).U8(guide?(byte)1:(byte)0).U8(0).U8(0).U8(5).Bytes(),20);
        var made=(await leader.Wait(p=>p.Class==1&&p.Opcode==656&&p.Sequence==20,mark)).Packet;
        Check.Equal((byte)1,made.Body[0]);uint raidId=BinaryPrimitives.ReadUInt32LittleEndian(made.Body.AsSpan(1));
        Check.Equal(channel,(int)((raidId>>16)&255));
        await leader.OwnRaid(raidId,1,mark,guide:guide);
        if(!guide&&!ozma)await Manage(leader,0,f.Uid(PartyAccounts[0]),1,60,true);
        await Waiting(f,leader,80);
        Check.Equal(lobby.WaitingPoint,f.Owner(PartyAccounts[0]).Snapshot.Get<LocalChannelState>()?.Position);
        int openingMark=leader.Mark;
        await SharedTcpStart(leader,81,true);
        await AssertOpeningCountdown(leader,Runtime(),openingMark,81);
        if(guide)
        {
            var assigned=Runtime().Reservation.Parties.Single();
            await NativePartyCreate(leader,2,540,false);
            await NativePartyCreate(leader,1,541,true);
            await NativePartyCreate(leader,1,542,true);
            Check.Equal(assigned.PartyId,Runtime().Reservation.Parties.Single().PartyId);
        }
        if(guide&&!ozma)
        {
            ushort uid=f.Uid(PartyAccounts[0]);
            await leader.Wait(p=>p.Class==0&&p.Opcode==LocalRaidStagePackets.ParticipationOpcode
                &&RaidPhase2HostProjectionTests.ReadParticipation(p.Body).Any(row=>row.Dungeon==100000387
                    &&row.Kind==0&&row.Members is [var occupant]&&occupant==uid),openingMark);
        }
        await SharedTcpStart(leader,82,true);await SharedTcpStock(f,1,2,1);
        if(Runtime().Mechanics.SharedSource!.StartAtTick is {} start)
            while(clock.Tick<start)await Advance(Math.Min(start,source.NextDue(Runtime())!.Value));
        Check.True(Runtime().Mechanics.SharedSource!.PreparationStarted);
        if(timeoutAfterReturn is {} inWaitingRoom)
        {
            await CheckStageTimeout(f,leader,clock,layouts,rewards,inWaitingRoom);
            return;
        }
        if(ozma&&verifyThrone is null)
        {
            var runtime=SharedTcpRuntime(f);
            Check.Equal(mode,runtime.Reservation.Program.Mode);
            Check.Equal((byte)1,runtime.Reservation.Parties.Single().GroupNumber);
            Check.Equal((byte)1,runtime.Reservation.Raid.Members.Single().GroupNumber);
            Check.Equal(guide?490021190u:490021188u,runtime.Admission!.Members.Single().TicketBefore.Template.TemplateId);
            Check.Equal((byte)0,runtime.Stage.Scope.StageIndex);
            uint first=checked((uint)runtime.Stage.Dungeons.Where(row=>row.Value==StageDungeonState.Open).Min(row=>row.Key.Value));
            Check.True(layouts.TryGet(raidType,mode,0,first,out var map));
            Check.Equal(guide?(byte)0:(byte)4,map.Layout.Difficulty);
            int enterMark=leader.Mark;
            await SharedTcpEnter(f,leader,first,85,map.Layout.Difficulty);
            var info=(await leader.Wait(p=>p.Class==0&&p.Opcode==28,enterMark)).Packet;
            Check.Equal(36,info.Body.Length);
            Check.Equal(first,BinaryPrimitives.ReadUInt32LittleEndian(info.Body));
            Check.Equal((byte)0,info.Body[4]);
            await SharedTcpLoad(leader,87);
            if(reconnectFromDungeon)
            {
                await CheckOzmaGuideActiveReconnect(f,leader,lobby,runtime,raidId,rewards);
                return;
            }
            if(!guide&&firstRoomExit==OzmaFirstRoomExit.Retreat)
                await CheckOzmaAreaRevival(f,leader,layouts,stages);
            int before=leader.Mark;
            await leader.Send(72,[1,0,1],604);
            var invalid=await leader.Wait(p=>p.Class==1&&p.Opcode==72&&p.Sequence==604,before);
            Check.Equal((byte)0,invalid.Packet.Body[0]);
            Check.True(Run().Occupies&&!Run().Cleared);
            if(firstRoomExit!=OzmaFirstRoomExit.Retreat)
            {
                var uid=Run().Leader.Uid;
                await leader.Send(40,new PacketWriter().U16(50).U16(50).U16(uid).Bytes(),605);
                await f.Until(()=>Run().Members.Single().Life==LocalRaidSharedMemberLife.Dead);
                long commandsBefore=f.Owner(PartyAccounts[0]).Snapshot.ProcessedCommands;
                await leader.Send(42,[],606);
                await f.Until(()=>f.Owner(PartyAccounts[0]).Snapshot.ProcessedCommands>commandsBefore);
                Check.True(Run().Occupies);
            }
            if(firstRoomExit==OzmaFirstRoomExit.Wipe)
            {
                long deadline=Run().Members.Single().DeathAtTick!.Value+20*clock.TimestampFrequency;
                await Advance(deadline-1);
                Check.True(Run().Occupies);
                await Advance(deadline);
                f.Delivery.Publish();
            }
            else
            {
                await leader.Send(72,[1,2,1],607);
                var left=await leader.Wait(p=>p.Class==1&&p.Opcode==72&&p.Sequence==607,before);
                Check.Bytes([1,1,2],left.Packet.Body);
            }
            var waiting=runtime.Reservation.Lobby.WaitingPoint;
            await leader.Wait(p=>p.Class==0&&p.Opcode==24&&p.Body[0]==waiting.Town&&p.Body[1]==waiting.Area,before);
            await leader.Send(35,new PacketWriter().U16(waiting.X).U16(waiting.Y).U8(waiting.Direction).U16(135).Bytes(),608);
            await leader.Wait(p=>p.Class==0&&p.Opcode==120&&p.Sequence==608,before);
            Check.True(!Runtime().Runs.Values.Any(r=>r.Occupies)&&Runtime().CompletedPhases.IsEmpty);
            Check.True(!leader.History().Any(row=>row.Index>=before&&row.Packet.Class==0&&row.Packet.Opcode is 587 or 588));
            await SharedTcpStock(f,1,2,1);
            return;
        }
        Check.True(f.Recruiting.TryGetIdentity(f.Owner(PartyAccounts[0]).Id,out var player));
        LocalRaidSharedRuntime Runtime()=>SharedTcpRuntime(f);
        LocalRaidSharedRun Run()=>Runtime().Runs.Values.Single();
        LocalRaidSharedRunFence Fence()
        {
            var runtime=Runtime();var run=Run();
            return new(runtime.RaidId,runtime.Generation,runtime.Stage.Scope.PhaseGeneration,run.PartyId,run.RunId,
                run.RoomGeneration,runtime.Stage.Scope.SourceIdentity,run.Prepared.Layout.ResourceHash);
        }
        ushort sequence=90;
        async Task Input(LocalRaidSharedRuntimeInput input)
        {
            var effect=await player.Session.SubmitAsync(new LocalRaidSharedForwardCommand(input),f.Token);
            var outcome=((LocalRaidSharedForwardOutcome)effect.Outcome!).Shared;
            Check.True(outcome.Result!=LocalRaidSharedRuntimeStatus.Rejected,$"{input.GetType().Name}: {outcome.Reason}");
        }
        async Task Advance(long tick)
        {
            clock.Tick=tick;var result=await f.Recruiting.AdvanceRuntimeClockAsync(Runtime().RaidId,f.Token);
            Check.True(result.Result!=LocalRaidSharedRuntimeStatus.Rejected,result.Reason??"Clock rejected");
        }
        async Task Clear(uint dungeon,bool tcp=false,uint? stopAtMap=null,Action? afterSelect=null)
        {
            int sceneStart=leader.Mark;
            Check.Equal(StageDungeonState.Open,Runtime().Stage.Dungeons[new((int)dungeon)]);
            // Use the difficulty declared by the actual Guide DGN.
            if(tcp)
            {
                Check.True(layouts.TryGet(raidType,mode,Runtime().Stage.Scope.StageIndex,dungeon,out var layout));
                await SharedTcpEnter(f,leader,dungeon,++sequence,layout.Layout.Difficulty,afterSelect:afterSelect);
                sequence++;
            }
            else {
                await Input(new LocalRaidSharedSelectInput(Runtime().RaidId,Runtime().Generation,dungeon,++sequence));
                await Input(new LocalRaidSharedEnterInput(Fence(),++sequence));
            }
            foreach(var room in PreyBossPath(Run().Prepared.Layout))
            {
                if(Run().Room!=room)await Input(new LocalRaidSharedMoveInput(Fence(),room.X,room.Y,++sequence));
                await Input(new LocalRaidSharedLoadedInput(Fence(),++sequence));
                if(room.MapId==stopAtMap)return;
                if(dungeon==400001552||dungeon==100000401&&room.X==Run().Prepared.Layout.BossX&&room.Y==Run().Prepared.Layout.BossY)
                {
                    f.Delivery.Publish();
                    await leader.Wait(p=>p.Class==0&&p.Opcode==29&&p.Body.Length>=18
                        &&BinaryPrimitives.ReadUInt32LittleEndian(p.Body.AsSpan(14))==room.MapId,sceneStart);
                }
                var run=Run();int first=LocalDungeonNavigation.ActorBase(new(player.OwnerGuid,player.Epoch,player.Uid,
                    LocalDungeonPhase.Ready,-1,[],run.Prepared.Layout,run.Seed){Room=room,RunId=run.RunId,ActorFirst=run.ActorFirst});
                for(int i=0;i<room.Monsters.Length;i++)
                {
                    if(!room.Monsters[i].BlocksRoom&&!(ozma&&room.Monsters[i] is {Type:3,Dummy:true}))continue;
                    if(room.Monsters[i].Code==LocalRaidSirocoModeSource.Controller(LocalRaidMode.Guide))
                    {
                        Check.Equal(100000411U,dungeon);Check.Equal(100001690U,room.MapId);
                        f.Delivery.Publish();
                        await leader.Wait(p=>p.Class==0&&p.Opcode==29&&p.Body.Length>=18
                            &&BinaryPrimitives.ReadUInt32LittleEndian(p.Body.AsSpan(14))==room.MapId,sceneStart);
                        byte[] body=new byte[74];
                        BinaryPrimitives.WriteUInt32LittleEndian(body,checked((uint)(first+i)));BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),player.Uid);
                        await leader.Send(39,body,++sequence);
                        await f.Until(()=>Run().PendingSirocoTerminal is not null);
                        Check.True(!Run().Cleared&&!Runtime().Stage.Cleared);
                        uint remaining=checked((uint)Runtime().Stage.Symbols[226]);
                        await leader.Send(654,new PacketWriter().U32(227).U32(remaining/2).U8(0).Bytes(),++sequence);
                        await f.Until(()=>Runtime().Stage.Symbols.GetValueOrDefault(227)==remaining/2);
                        Check.True(!Run().Cleared&&!Runtime().Stage.Cleared);
                        await leader.Send(654,new PacketWriter().U32(227).U32(remaining).U8(0).Bytes(),++sequence);
                        await f.Until(()=>Runtime().Stage.Cleared);
                        break;
                    }
                    ushort actor=checked((ushort)(first+i));byte[] death=new byte[74];
                    BinaryPrimitives.WriteUInt32LittleEndian(death,actor);BinaryPrimitives.WriteUInt16LittleEndian(death.AsSpan(4),player.Uid);
                    var report=new LocalRaidSharedDeathReport(player.Uid,[..death]);
                    if(!room.Monsters[i].BlocksRoom&&!LocalRaidOzmaModeRules.IsDeclaredGuideBossDeath(Runtime().Reservation.Program,run,actor,report))continue;
                    await Input(new LocalRaidSharedMonsterDeathInput(Fence(),actor,++sequence){Report=report});
                    if(Runtime().Stage.Cleared||Run().Cleared)break;
                }
            }
            if(!Runtime().Stage.Cleared){Check.True(Run().Cleared,$"Actual dungeon {dungeon} did not clear");await Input(new LocalRaidSharedReturnInput(Fence(),++sequence));}
        }
        async Task Settle(byte phase)
        {
            var runtime=Runtime();Check.True(runtime.Stage.Cleared&&LocalRaidSharedSettlementGate.Pending(runtime));
            var request=new LocalRaidRewardCompletionRequest(runtime,phase);
            using var write=await f.Store.PrepareSharedRaidCompletionAsync(request,f.Token);
            var proof=LocalRaidSharedCommittedReward.Commit(request,rewards,write);
            Check.True(proof.Completion.Members.Single().Eligible,"Actual Guide participant failed its minimum clears");
            var recovered=await LocalRaidSharedCommittedReward.ResolveAsync(request,rewards,f.Store,f.Token);
            Check.Equal(proof.Completion.Manifest,recovered!.Completion.Manifest);
            var member=recovered.Completion.Members.Single();
            var channels=proof.Completion.Members.Single().Reward.GrantChannels;
            Check.Equal(member.Reward.Grants.Length,channels.Length);
            Check.True(member.Reward.GrantChannels.SequenceEqual(channels));
            foreach(var excluded in new[]{member with {Eligible=false},member with {DailyRewardAlreadyEarned=true}})
            {
                var absent=LocalRaidSharedFrames.SettlementFrames(runtime,runtime.Reservation.Raid,phase,recovered.Completion with {Members=[excluded]});
                Check.True(absent.Select(frame=>frame.Opcode).SequenceEqual(new ushort[]{588}));
            }
            var result=await f.Recruiting.ConfirmRuntimeRewardAsync(runtime.RaidId,recovered,f.Token);
            Check.True(result.Result!=LocalRaidSharedRuntimeStatus.Rejected,result.Reason??"Settlement rejected");
        }
        Check.Equal(LocalRaidMode.Guide,Runtime().Reservation.Program.Mode);

        if(ozma)
        {
            await Clear(400001553);
            await Clear(400001552,tcp:true,afterSelect:()=>
            {
                var runtime=Runtime();
                long? due=source.NextDue(runtime);
                Check.True(due is {} tick&&tick>=clock.Tick&&tick<runtime.Mechanics.SharedSource!.PhaseDeadlineTick,
                    "The second Ozma Guide dungeon must be selected before a non-terminal clock event becomes due");
                clock.Tick=due!.Value;
            });
        }
        else
        {
            await Clear(100000387,true);await Clear(100000394);await Clear(100000397);await Clear(100000401);
        }
        int transitionStart=leader.Mark;
        var deliveryGate=LocalRevivalModule.ProjectionGate(player.Session);
        await deliveryGate.WaitAsync(f.Token);
        try
        {
            await Settle(0);
            await Advance(Runtime().Mechanics.SharedSource!.NextPhaseAtTick!.Value);
        }
        finally {deliveryGate.Release();}
        f.Delivery.Publish();
        await ConfirmTown(transitionStart,Runtime().Reservation.Lobby.WaitingPoint);
        var nextPhase=await leader.Wait(p=>p.Class==0&&p.Opcode==574&&p.Body.SequenceEqual(new byte[]{2,1}),transitionStart);
        var cardFrame=await leader.Wait(p=>p.Class==0&&p.Opcode==587,nextPhase.Index);
        var notices=leader.History().Where(row=>row.Index>nextPhase.Index&&row.Index<=cardFrame.Index&&row.Packet.Class==0)
            .Select(row=>row.Packet).Where(packet=>packet.Opcode is 587 or 588).ToArray();
        Check.True(notices.Select(packet=>packet.Opcode).SequenceEqual(new ushort[]{588,587}),"Guide phase-two State(2,1) clear must precede phase-one result and cards");
        Check.Equal((byte)0,notices[0].Body[0]);
        Check.Equal((byte)0,notices[0].Body[1]);
        CheckCards(notices[1],3,Runtime().SettledCompletions[0].Members.Single().Reward.Grants);
        Check.Equal((byte)1,Runtime().Stage.Scope.StageIndex);
        int finalStart;
        if(verifyThrone is not null)
        {
            int callbackMark=leader.Mark;
            var settled=Runtime().SettledCompletions[0];
            var beforeRefresh=f.Account(PartyAccounts[0]);
            byte[] townRefresh=Convert.FromHexString("6200000002FD020501016200000002000000000000");
            foreach(byte direction in new byte[]{1,0})
            {
                await leader.Send(72,[1,2,1],++sequence);
                var exit=await leader.Wait(p=>p.Class==1&&p.Opcode==72&&p.Sequence==sequence,callbackMark);
                Check.Bytes([1,1,2],exit.Packet.Body);
                townRefresh[9]=direction;
                await leader.Send(36,townRefresh,++sequence);
                var reply=await leader.Wait(p=>p.Sequence==sequence&&(p.Class==0&&p.Opcode==24||p.Class==1&&p.Opcode==36),callbackMark);
                Check.Equal((ushort)24,reply.Packet.Opcode);
                var point=player.Session.Snapshot.Get<LocalChannelState>()!.Position;
                Check.Equal(new LocalTownPoint(98,2,765,261,direction),point);
            }
            foreach(var field in new[]{(Offset:4,Value:(byte)1),(Offset:6,Value:(byte)100),(Offset:14,Value:(byte)1)})
            {
                byte[] invalid=(byte[])townRefresh.Clone();
                invalid[field.Offset]=field.Value;
                await leader.Send(36,invalid,++sequence);
                await leader.Wait(p=>p.Class==1&&p.Opcode==36&&p.Sequence==sequence,callbackMark);
            }
            var afterRefresh=f.Account(PartyAccounts[0]);
            Check.Equal(beforeRefresh.Selected!.Revision,afterRefresh.Selected!.Revision);
            Check.Equal(beforeRefresh.AssetRevision,afterRefresh.AssetRevision);
            Check.True(Runtime().Runs.IsEmpty&&Runtime().SettledCompletions.Count==1&&Runtime().SettledCompletions[0]==settled);
            Check.True(!leader.History().Any(row=>row.Index>=callbackMark&&row.Packet.Class==0&&row.Packet.Opcode is 587 or 588));
            await Clear(400001555,stopAtMap:400004368);
            Check.Equal(400004368U,Run().Room.MapId);
            await leader.Send(36,townRefresh,++sequence);
            await leader.Wait(p=>p.Class==1&&p.Opcode==36&&p.Sequence==sequence,callbackMark);
            Check.True(Run().Occupies&&!Run().Cleared);
            await Input(new LocalRaidSharedSourceSymbolInput(Fence(),234,100,0,++sequence));
            Check.Equal(100,Runtime().Stage.Symbols[234]);
            finalStart=leader.Mark;
            await verifyThrone(f,leader,clock,++sequence);
            if(!Runtime().Stage.Cleared)return;
        }
        else
        {
            foreach(uint dungeon in new uint[]{100000403,100000409,100000414,100000416})await Clear(dungeon);
            finalStart=leader.Mark;
            await Clear(100000411);
        }
        Check.Equal(LocalRaidSharedRuntimePhase.Ended,Runtime().Phase);await Settle(1);
        var finalCompletion=Runtime().SettledCompletions[1];
        var destination=Runtime().Reservation.Lobby.RecruitingPoint;
        f.Delivery.Publish();
        if(reconnectAtFinal)
        {
            await leader.Wait(p=>p.Class==0&&p.Opcode==24&&p.Body[0]==destination.Town&&p.Body[1]==destination.Area,finalStart);
            var oldOwner=player.Session;
            leader.Disconnect();
            await oldOwner.Completion.WaitAsync(f.Token);
            int port=await f.NativeDirectoryPort(PartyAccounts[0],checked((byte)channel));
            leader=await f.OpenReady(PartyAccounts[0],directoryPort:port);
            Check.True(f.Recruiting.TryGetIdentity(f.Owner(PartyAccounts[0]).Id,out player));
            finalStart=0;
            await leader.Send(35,new PacketWriter().U16(destination.X).U16(destination.Y).U8(destination.Direction).U16(135).Bytes(),++sequence);
        }
        else await ConfirmTown(finalStart,destination);
        var removed=await leader.Wait(p=>p.Class==0&&p.Opcode==578&&BinaryPrimitives.ReadUInt32LittleEndian(p.Body.AsSpan(4))==1,finalStart);
        var terminal=leader.History().Where(row=>row.Index>=finalStart&&row.Index<=removed.Index&&row.Packet.Class==0).ToArray();
        var returns=terminal.Where(row=>row.Packet.Opcode==24&&row.Packet.Body[0]==destination.Town&&row.Packet.Body[1]==destination.Area).ToArray();
        Check.True(reconnectAtFinal||returns.Length==1,$"Expected one return to {destination.Town}/{destination.Area}. Received "+string.Join(",",terminal.Where(row=>row.Packet.Opcode is 24 or 587 or 588 or 578).Select(row=>$"{row.Packet.Opcode}:{Convert.ToHexString(row.Packet.Body.AsSpan(0,2))}")));
        int returnIndex=reconnectAtFinal?finalStart:returns.Single().Index;
        var result=terminal.Single(row=>row.Packet.Opcode==588&&row.Packet.Body[0]==0&&row.Packet.Body[1]==1);
        var finalCards=terminal.Where(row=>row.Packet.Opcode==587).ToArray();
        var finalReward=finalCompletion.Members.Single().Reward;
        Check.True(result.Index>returnIndex&&finalCards.All(row=>row.Index>result.Index&&row.Index<removed.Index));
        Check.Equal(2,finalCards.Length);
        CheckCards(finalCards[0].Packet,0,finalReward.Grants.Where((_,i)=>finalReward.GrantChannels[i]=="party_card"));
        CheckCards(finalCards[1].Packet,3,finalReward.Grants.Where((_,i)=>finalReward.GrantChannels[i]=="squad_item"));
        int selectionStart=leader.Mark;
        if(reconnectAtFinal)
            await leader.Send(35,new PacketWriter().U16(destination.X).U16(destination.Y).U8(destination.Direction).U16(135).Bytes(),++sequence);
        await leader.Send(652,new byte[]{0,0},++sequence);
        var selected=await leader.Wait(p=>p.Class==1&&p.Opcode==652&&p.Sequence==sequence,selectionStart);
        Check.Bytes(new byte[]{1},selected.Packet.Body);
        Check.True(!leader.History().Any(row=>row.Index>=selectionStart&&row.Index<=selected.Index&&row.Packet.Class==0&&row.Packet.Opcode is 587 or 588));
        async Task ConfirmTown(int startIndex,LocalTownPoint point)
        {
            var arrived=await leader.Wait(p=>p.Class==0&&p.Opcode==24&&p.Body[0]==point.Town&&p.Body[1]==point.Area,startIndex);
            ushort movement=++sequence;
            await leader.Send(35,new PacketWriter().U16(point.X).U16(point.Y).U8(point.Direction).U16(135).Bytes(),movement);
            var ready=await leader.Wait(p=>p.Class==0&&p.Opcode==120&&p.Sequence==movement,arrived.Index);
            Check.True(!leader.History().Any(row=>row.Index>=startIndex&&row.Index<ready.Index&&row.Packet.Class==0&&row.Packet.Opcode is 587 or 588),
                "Guide rewards must reach the client after its native C35 town scene restoration");
        }
        void CheckCards(WirePacket packet,byte rewardKind,IEnumerable<LocalAssetGrant> grants)
        {
            var reader=new PacketReader(packet.Body);
            Check.Equal(rewardKind,reader.U8());
            Check.Equal((byte)1,reader.U8());Check.Equal(player.Uid,reader.U16());
            reader.U8();reader.Block(255);reader.U8();
            var expected=grants.ToArray();
            Check.True(expected.Length>0);Check.Equal((byte)expected.Length,reader.U8());
            foreach(var grant in expected)
            {
                reader.U8();Check.Equal(grant.Template.TemplateId,reader.U32());Check.Equal((ushort)grant.Count,reader.U16());
                reader.U8();reader.U32();reader.U32();
            }
            reader.End();
        }
        var account=await f.Store.ReadLocalEntryAsync(player.OwnerGuid,player.Epoch,f.Token);
        var assets=await f.Store.ReadAssetsAsync(account,f.Token);
        var entitlements=await f.Store.ReadSharedRaidRewardsAsync(account,f.Token);Check.Equal(1,entitlements.Length);
        Check.True(entitlements[0].Completions.Select(row=>row.StageIndex).Order().SequenceEqual(new byte[]{0,1}));
        Check.True(entitlements[0].Completions.All(row=>row.Mode==LocalRaidMode.Guide));
        foreach(byte phase in new byte[]{0,1})
        {
            var entitlement=(await f.Store.ReadSharedRaidRewardsAsync(account,f.Token)).Single();
            var claim=LocalRaidRewardRules.Claim(account,assets,entitlement,phase);
            using(var write=await f.Store.PrepareSharedRaidRewardClaimAsync(claim,f.Token)){write.Commit();account=write.ProposedAccount;}
            assets=await f.Store.ReadAssetsAsync(account,f.Token);Check.True(assets.Receipts.ContainsKey(claim.ReceiptKey));
            var replay=LocalRaidRewardRules.Claim(account,assets,entitlement,phase);
            using(var write=await f.Store.PrepareSharedRaidRewardClaimAsync(replay,f.Token))
            {write.Commit();account=write.ProposedAccount;Check.True(LocalItemRules.SameAssets(assets,write.ProposedAssets));}
        }
        Check.Equal(0,(await f.Store.ReadSharedRaidRewardsAsync(account,f.Token)).Length);
        await SharedTcpStock(f,1,2,1);await f.AssertNoOrphanedCharactersAsync();
    }
}
