using System.Buffers.Binary;
using System.Security.Cryptography;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class RaidRecruitTcpTests
{
    private static async Task AssertOpeningCountdown(Peer leader,LocalRaidSharedRuntime runtime,int mark,ushort sequence)
    {
        var source=runtime.Mechanics.SharedSource!;
        Check.True(!source.PreparationStarted&&source.StartAtTick is not null,"Committed admission must open the PVF preparation window");
        uint seconds=checked((uint)runtime.Reservation.Program.Common.StartDelayTimeRaw);
        Check.True(seconds>0);
        var ack=await leader.Wait(p=>p.Class==1&&p.Opcode==658&&p.Sequence==sequence,mark);
        var preparing=await leader.Wait(p=>p.Class==0&&p.Opcode==574&&p.Body.SequenceEqual(new byte[]{1,0}),ack.Index+1);
        int timerMark=(await leader.Wait(p=>p.Class==0&&p.Opcode==581&&p.Body.Length==0,preparing.Index+1)).Index+1;
        var timer=await leader.Wait(p=>p.Class==0&&p.Opcode==583&&p.Body[0]==7,timerMark);
        Check.Equal(99999U,BinaryPrimitives.ReadUInt32LittleEndian(timer.Packet.Body.AsSpan(1)));
        Check.Equal(seconds,BinaryPrimitives.ReadUInt32LittleEndian(timer.Packet.Body.AsSpan(9)));
        var remaining=await leader.Wait(p=>p.Class==0&&p.Opcode==584&&p.Body[0]==1,timer.Index+1);
        Check.Equal(seconds,BinaryPrimitives.ReadUInt32LittleEndian(remaining.Packet.Body.AsSpan(1)));
        Check.True(!leader.History().Any(row=>row.Index>preparing.Index&&row.Index<remaining.Index
            &&row.Packet.Class==0&&row.Packet.Opcode is 570 or 572),"Initialization lists preceded opening countdown");
        await SharedTcpStart(leader,60000,true);
        uint dungeon=checked((uint)runtime.Stage.Dungeons.OrderByDescending(row=>row.Value==StageDungeonState.Open).First().Key.Value);
        await leader.Send(15,new Serve100.Protocol.PacketWriter().U32(dungeon).Bytes(),60001);
        var denied=await leader.Wait(p=>p.Class==1&&p.Opcode==15&&p.Sequence==60001,remaining.Index+1);
        Check.Equal((byte)0,denied.Packet.Body[0]);
        Check.Equal(1,leader.History().Count(row=>row.Index>=mark&&row.Packet.Class==0&&row.Packet.Opcode==581));
    }
    // NPC start, boarding, the deck gate and the first dungeon entry use TLS.
    // Later room inputs use the player dispatcher with real PVF rooms and an isolated MySQL ledger.
    private static Task ActualPreyClear()=>ActualPreyClearMode(LocalRaidMode.Normal);
    private static async Task ActualPreyClearMode(LocalRaidMode mode,bool boardingParty=false)
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var stream=File.OpenRead(config.PvfPath);
        string hash=Convert.ToHexString(SHA256.HashData(stream));
        using var pvf=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath,sourceSha256:hash,stableSource:true);
        var resources=new LocalRaidResourceCatalog(pvf);resources.Prepare();
        var stages=new LocalRaidStageCatalog(pvf,resources,new(hash,stream.Length));stages.Prepare();
        var layouts=new LocalRaidDungeonCatalog(pvf,resources,stages);layouts.Prepare();
        var rewards=LocalRaidSourceRewardCatalog.CreateSourceRewardV1(pvf,resources,stages,new LocalPvfGiftBoxCatalog(pvf));rewards.Prepare();
        var clock=new PreyClock();
        var source=new LocalRaidSharedSourceServices(stages,layouts,_=>null,_=>null,clock);
        var program=source.GetProgram(3,mode);
        var areas=PreyAreaSpawnDefinition.Freeze(program,PreyDungeonTypeBindings.Freeze(program));
        var lobbies=new LocalRaidLobbyCatalog(pvf,resources);lobbies.Prepare();
        uint ticket=LocalRaidModeRules.Lobby(lobbies.Get(3)!,mode).NormalEntryCosts.Single().Item;
        var towns=new LocalTownRoutes(pvf);towns.Prepare();
        await using var setup=new SharedTcpSource(3,ticket){ActualSource=source,ActualRewards=rewards,ActualLobbies=lobbies,ActualTowns=towns};
        await using var f=await Fixture.Create(3,sharedTcp:setup);
        if(boardingParty)
        {
            await CheckPreyBoardingParty(f,source,clock);
            return;
        }
        var peers=await ReadyParty(f,1);var leader=peers.Single();
        await RecruitParty(f,peers,"PREY",mode);await Waiting(f,leader,80);
        if(mode==LocalRaidMode.Guide)
        {
            async Task Sql(string text)
            {
                using var db=await f.Database.Factory.OpenAsync(f.Token);using var command=db.CreateCommand();
                command.CommandText=text;await command.ExecuteNonQueryAsync(f.Token);
            }
            await Sql("CREATE TRIGGER reject_guide BEFORE INSERT ON local_raid_attempts FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='Guide admission rollback'");
            try{await SharedTcpStart(leader,79,false);await SharedTcpStock(f,1,3,0);}
            finally{await Sql("DROP TRIGGER reject_guide");}
            Check.True(f.Recruiting.Snapshot.Runtimes.IsEmpty);
        }
        int openingMark=leader.Mark;
        await SharedTcpStart(leader,81,true);
        await AssertOpeningCountdown(leader,SharedTcpRuntime(f),openingMark,81);
        await SharedTcpStock(f,1,2,1);
        Check.True(f.Recruiting.TryGetIdentity(f.Owner(PartyAccounts[0]).Id,out var player));
        LocalRaidSharedRuntime Runtime()=>SharedTcpRuntime(f);
        Check.Equal(mode,Runtime().Reservation.Raid.Mode);Check.Equal(mode,Runtime().Reservation.Program.Mode);
        Check.Equal(mode,Runtime().Admission!.Mode);
        Check.Equal(ticket,Runtime().Admission!.Members.Single().TicketBefore.Template.TemplateId);
        var admittedAccount=await f.Store.ReadLocalEntryAsync(player.OwnerGuid,player.Epoch,f.Token);
        var admittedAssets=await f.Store.ReadAssetsAsync(admittedAccount,f.Token);
        var input=admittedAssets.Receipts[LocalRaidSharedAdmissionRules.Key(Runtime().Stage.Scope)].Input;
        Check.Equal(mode,LocalRaidSharedAdmissionRules.DecodeDurableReceipt(input).Receipt.Mode);
        LocalRaidSharedRun Run()=>Runtime().Runs.Values.Single();
        LocalRaidSharedRunFence Fence()
        {
            var runtime=Runtime();var run=Run();
            return new(runtime.RaidId,runtime.Generation,runtime.Stage.Scope.PhaseGeneration,run.PartyId,run.RunId,
                run.RoomGeneration,runtime.Stage.Scope.SourceIdentity,run.Prepared.Layout.ResourceHash);
        }
        async Task Advance(long tick)
        {
            clock.Tick=tick;
            var advanced=await f.Recruiting.AdvanceRuntimeClockAsync(Runtime().RaidId,f.Token);
            Check.True(advanced.Result!=LocalRaidSharedRuntimeStatus.Rejected,advanced.Reason??"Shared clock rejected");
        }
        ushort sequence=90;
        async Task Input(LocalRaidSharedRuntimeInput input)
        {
            var effect=await player.Session.SubmitAsync(new LocalRaidSharedForwardCommand(input),f.Token);
            var outcome=((LocalRaidSharedForwardOutcome)effect.Outcome!).Shared;
            Check.True(outcome.Result!=LocalRaidSharedRuntimeStatus.Rejected,$"{input.GetType().Name}: {outcome.Reason}");
        }
        async Task Clear(uint dungeon,bool enterOverTcp=false)
        {
            if(mode==LocalRaidMode.Normal)
            {
                await LocalRaidSharedModule.SynchronizeAsync(player.Session,f.Token);
                if(player.Session.Snapshot.Get<LocalRaidSharedTownRecovery>() is {Restored:false} recovery)
                {
                    var deck=recovery.Point;
                    await leader.Send(35,new Serve100.Protocol.PacketWriter().U16(deck.X).U16(deck.Y).U8(deck.Direction).U16(135).Bytes(),++sequence);
                    await f.Until(()=>player.Session.Snapshot.Get<LocalRaidSharedTownRecovery>()?.Restored==true);
                }
                var placement=Runtime().Mechanics.PreyAreas!.Areas.Values.Single(slot=>(uint)slot.Dungeon==dungeon);
                byte side=placement.TypeRaw is 5 or 6||dungeon==LocalRaidModeRules.PreyBoss(mode)?(byte)5:(byte)4;
                var here=player.Session.Snapshot.Get<LocalChannelState>()!.Position!;
                if(here.Area!=side)
                {
                    Check.Equal((ushort)3,here.Area);
                    if(side==5){await Walk(3,1480,160);await Cross(3,5,1240);}
                    else {await Walk(3,790,160);await Cross(3,4,1070);}
                }
            }
            if(enterOverTcp)
            {
                int scene=leader.Mark;
                await SharedTcpEnter(f,leader,dungeon,++sequence);sequence++;
                await leader.Wait(p=>p.Class==0&&p.Opcode==28,scene);
                await leader.Wait(p=>p.Class==0&&p.Opcode==29,scene);
            }
            else
            {
                await Input(new LocalRaidSharedSelectInput(Runtime().RaidId,Runtime().Generation,dungeon,++sequence));
                await Input(new LocalRaidSharedEnterInput(Fence(),++sequence));
            }
            if(mode==LocalRaidMode.Normal)await LocalRaidSharedModule.SynchronizeAsync(player.Session,f.Token);
            foreach(var room in PreyBossPath(Run().Prepared.Layout))
            {
                await Advance(source.NextDue(Runtime())!.Value);
                if(Run().Room!=room)await Input(new LocalRaidSharedMoveInput(Fence(),room.X,room.Y,++sequence));
                await Input(new LocalRaidSharedLoadedInput(Fence(),++sequence));
                if(dungeon==LocalRaidModeRules.PreyBoss(mode)&&room.MapId==LocalRaidModeRules.PreyBossMap(mode))
                {
                    if(mode==LocalRaidMode.Guide)
                    {
                        await Input(new LocalRaidSharedSourceSymbolInput(Fence(),215,1,0,++sequence));
                        Check.True(Runtime().History.SelectMany(value=>value.SourceEffects).OfType<LocalRaidSharedPreyDebuffEffect>()
                            .Any(effect=>effect.Targets.Any(target=>target.RunId==Run().RunId)));
                    }
                    await Input(new LocalRaidSharedSourceSymbolInput(Fence(),212,0,0,++sequence));
                }
                var run=Run();int first=LocalDungeonNavigation.ActorBase(new(player.OwnerGuid,player.Epoch,player.Uid,
                    LocalDungeonPhase.Ready,-1,[],run.Prepared.Layout,run.Seed){Room=room,RunId=run.RunId,ActorFirst=run.ActorFirst});
                for(int i=0;i<room.Monsters.Length;i++)
                {
                    if(!room.Monsters[i].BlocksRoom)continue;
                    ushort actor=checked((ushort)(first+i));byte[] body=new byte[74];
                    BinaryPrimitives.WriteUInt32LittleEndian(body,actor);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),player.Uid);
                    await Input(new LocalRaidSharedMonsterDeathInput(Fence(),actor,++sequence){Report=new(player.Uid,[..body])});
                    if(Runtime().Stage.Cleared||Run().Cleared)break;
                }
            }
            if(!Runtime().Stage.Cleared)
            {
                Check.True(Run().Cleared);
                await Input(new LocalRaidSharedReturnInput(Fence(),++sequence));
            }
        }
        async Task Settle(byte phase)
        {
            var runtime=Runtime();Check.True(runtime.Stage.Cleared&&LocalRaidSharedSettlementGate.Pending(runtime));
            var request=new LocalRaidRewardCompletionRequest(runtime,phase);
            using var write=await f.Store.PrepareSharedRaidCompletionAsync(request,f.Token);
            var proof=LocalRaidSharedCommittedReward.Commit(request,rewards,write);
            Check.Equal(phase==1,proof.Completion.Members.Single().Eligible);Check.Equal(mode,proof.Completion.Mode);
            var confirmed=await f.Recruiting.ConfirmRuntimeRewardAsync(runtime.RaidId,proof,f.Token);
            Check.True(confirmed.Result!=LocalRaidSharedRuntimeStatus.Rejected,confirmed.Reason??"Settlement rejected");
        }
        long start=Runtime().Mechanics.SharedSource!.StartAtTick!.Value;
        int boarding=leader.Mark;
        bool manual=mode==LocalRaidMode.Normal;
        var board=Convert.FromHexString("3B000000038C04B000053B00000002000000000000");
        if(manual)
        {
            await leader.Send(36,board,++sequence);
            var area=await leader.Wait(p=>p.Class==0&&p.Opcode==23,boarding);
            await leader.Wait(p=>p.Class==0&&p.Opcode==24&&p.Body[0]==59&&p.Body[1]==3,area.Index+1);
            Check.True(!Runtime().Mechanics.SharedSource!.PreparationStarted&&clock.Tick<start);
            Check.True(!leader.History().Any(row=>row.Index>=boarding&&row.Packet.Class==0&&row.Packet.Opcode==574
                &&row.Packet.Body.SequenceEqual(new byte[]{2,0})));
            int mapUpdate=leader.Mark;
            await Advance(clock.Tick);
            f.Delivery.Publish();
            var roster=await leader.Wait(p=>p.Class==0&&p.Opcode==578&&p.Body.Length>=9
                &&BinaryPrimitives.ReadUInt32LittleEndian(p.Body.AsSpan(4))==3,mapUpdate);
            var reader=new Serve100.Protocol.PacketReader(roster.Packet.Body);
            reader.U32();Check.Equal(3U,reader.U32());Check.Equal((byte)1,reader.U8());
            var member=ReadMember(ref reader,3);
            Check.Equal(player.Uid,member.Uid);Check.Equal((byte)11,member.Slot);reader.End();
            await leader.Send(36,board,++sequence);
        }
        while(clock.Tick<start)await Advance(Math.Min(start,source.NextDue(Runtime())!.Value));
        Check.True(Runtime().Mechanics.SharedSource!.PreparationStarted);Check.Equal(0,Runtime().Stage.Symbols[140]);
        f.Delivery.Publish();
        var phase=await leader.Wait(p=>p.Class==0&&p.Opcode==574&&p.Body.SequenceEqual(new byte[]{2,0}),boarding);
        if(!manual)await leader.Wait(p=>p.Class==0&&p.Opcode==24&&p.Body[0]==59&&p.Body[1]==3,phase.Index+1);
        async Task Walk(byte area,ushort x,ushort y)
        {
            var original=player.Session.Snapshot;var originalRuntime=Runtime();
            string Detail()
            {
                var snapshot=player.Session.Snapshot;var mirror=snapshot.Get<LocalRaidSharedPlayerProjection>();
                var current=f.Recruiting.Snapshot.Runtimes.Values.SingleOrDefault();
                return System.Text.Json.JsonSerializer.Serialize(new {Mode=mode,Expected=new {area,x,y},snapshot.Active,
                    BeforeChannel=original.Get<LocalChannelState>(),Channel=snapshot.Get<LocalChannelState>(),
                    RaidPhase=snapshot.Get<LocalRaidState>()?.Phase,AccountPhase=snapshot.Get<LocalAccountSnapshot>()?.Phase,
                    MirrorDeck=mirror?.Runtime?.OpenPreyDeck,MirrorVersion=mirror?.Runtime?.Version,
                    OriginalDeck=originalRuntime.OpenPreyDeck,ActualDeck=current?.OpenPreyDeck,ActualVersion=current?.Version,
                    Outcomes=f.Log.MotionOutcomes,Details=f.Log.MotionDetails,
                    Recent=leader.History().TakeLast(16).Select(row=>new {row.Packet.Class,row.Packet.Opcode,row.Packet.Sequence})});
            }
            bool AtTarget()=>player.Session.Snapshot.Get<LocalChannelState>()?.Position is {Town:59} point&&point.Area==area&&point.X==x&&point.Y==y;
            await leader.Send(623,new Serve100.Protocol.PacketWriter().U16(x).U16(y).U8(8).U16(135).U8(3).U16(0).U8(0).U16(0).Bytes(),++sequence);
            try{await f.Until(()=>AtTarget()||!player.Session.Snapshot.Active);}
            catch(OperationCanceledException){Console.WriteLine(Detail());throw;}
            Check.True(AtTarget(),"C623 position failed: "+Detail());
        }
        async Task Cross(byte from,byte to,ushort x)
        {
            int crossing=leader.Mark;
            await leader.Send(36,new Serve100.Protocol.PacketWriter().U32(59).U8(to).U16(x).U16(160).U8(5).U32(59).U8(from).Raw(new byte[6]).Bytes(),++sequence);
            await leader.Wait(p=>p.Class==0&&p.Opcode==24&&p.Body[0]==59&&p.Body[1]==to,crossing);
        }
        await Walk(3,1480,160);
        await Cross(3,5,1240);
        if(manual)await leader.Send(36,board,++sequence);
        await Walk(5,1010,145);
        Check.Equal(1,leader.History().Count(row=>row.Index>=boarding&&row.Packet.Class==0&&row.Packet.Opcode==24
            &&row.Packet.Body[0]==59&&row.Packet.Body[1]==3));
        await Walk(5,1280,160);await Cross(5,3,1440);
        await Walk(3,790,160);await Cross(3,4,1070);await Walk(4,760,140);
        bool first=true;
        if(mode==LocalRaidMode.Guide)
        {
            await Clear(291100382,enterOverTcp:true);first=false;
            var tower=areas.Dungeons[0].Single(row=>row.Role==PreyAreaRole.MagicTower
                &&row.SingleType==LocalRaidModeRules.PreyGuideRoute(Runtime().Origin.OwnerSeed));
            var internalTimer=new StageTimerKey(StageTimerFamily.Ordinary,500,tower.Id.Value);
            Check.True(Runtime().Mechanics.PreyAreas!.Reservations.ContainsKey(tower.Id.Value));
            Check.True(Runtime().Stage.Symbols[tower.Id.Value==291100388?220:222]>0);
            await Advance(Runtime().Stage.Timers[internalTimer].DueTick);
            Check.True(Runtime().Mechanics.PreyAreas!.Areas.Values.Any(area=>area.Dungeon==tower.Id.Value));
            Check.True(!Runtime().Stage.Timers.ContainsKey(internalTimer));
            Check.True(player.Session.Snapshot.Active);
            await Clear(checked((uint)tower.Id.Value));
            Check.True(!Runtime().Stage.Timers.ContainsKey(internalTimer));
            int towerKey=tower.Id.Value==291100388?220:222;
            Check.Equal(0,Runtime().Stage.Symbols[towerKey]);Check.Equal(0,Runtime().Stage.Symbols[towerKey+1]);
            Check.True(Runtime().History.SelectMany(value=>value.Plans.Concat(value.SourceEffects.OfType<LocalRaidSharedVmStepEffect>().Select(step=>step.Plan)))
                .SelectMany(plan=>plan.OrderedRequests).OfType<StageTimerResetRequest>().Any(reset=>reset.Key==internalTimer));
            Check.True(player.Session.Snapshot.Active);
        }
        foreach(var shrine in areas.Dungeons[0].Where(row=>row.Role==PreyAreaRole.Sanctuary
            &&(mode!=LocalRaidMode.Guide||row.SingleType==LocalRaidModeRules.PreyGuideRoute(Runtime().Origin.OwnerSeed))))
        {
            await Clear(checked((uint)shrine.Id.Value),enterOverTcp:first);
            first=false;
        }
        int transitionStart=leader.Mark;
        var deliveryGate=LocalRevivalModule.ProjectionGate(player.Session);
        await deliveryGate.WaitAsync(f.Token);
        try
        {
            await Settle(0);
            await Advance(mode==LocalRaidMode.Normal?clock.Tick:Runtime().Mechanics.SharedSource!.NextPhaseAtTick!.Value);
        }
        finally {deliveryGate.Release();}
        Check.Equal((byte)1,Runtime().Stage.Scope.StageIndex);
        f.Delivery.Publish();
        var nextPhase=await leader.Wait(p=>p.Class==0&&p.Opcode==574&&p.Body.SequenceEqual(new byte[]{2,1}),transitionStart);
        Check.True(leader.History().Any(row=>row.Index>=transitionStart&&row.Index<nextPhase.Index
            &&row.Packet.Class==0&&row.Packet.Opcode==587&&row.Packet.Body[0]==0),
            "Prey phase-one settlement must reach existing members before the next phase opens");
        if(mode==LocalRaidMode.Guide)
        {
            var bossId=new StageDungeonId((int)LocalRaidModeRules.PreyBoss(mode));
            Check.Equal(StageDungeonState.Closed,Runtime().Stage.Dungeons[bossId]);
            var refused=await player.Session.SubmitAsync(new LocalRaidSharedForwardCommand(
                new LocalRaidSharedSelectInput(Runtime().RaidId,Runtime().Generation,(uint)bossId.Value,++sequence)),f.Token);
            Check.Equal(LocalRaidSharedRuntimeStatus.Rejected,((LocalRaidSharedForwardOutcome)refused.Outcome!).Shared.Result);
            await Clear(291100394); // exact source ON CLEAR opens Guide Isys
            Check.Equal(StageDungeonState.Open,Runtime().Stage.Dungeons[bossId]);
        }
        int finalStart=leader.Mark;
        await Clear(LocalRaidModeRules.PreyBoss(mode));Check.Equal(LocalRaidSharedRuntimePhase.Ended,Runtime().Phase);
        await Settle(1);
        f.Delivery.Publish();
        var removed=await leader.Wait(p=>p.Class==0&&p.Opcode==578&&p.Body.Length>=8
            &&BinaryPrimitives.ReadUInt32LittleEndian(p.Body.AsSpan(4))==1,finalStart);
        var destination=Runtime().Reservation.Lobby.RecruitingPoint;
        var terminal=leader.History().Where(row=>row.Index>=finalStart&&row.Index<=removed.Index&&row.Packet.Class==0).ToArray();
        var returned=terminal.Single(row=>row.Packet.Opcode==24&&row.Packet.Body[0]==destination.Town&&row.Packet.Body[1]==destination.Area);
        var result=terminal.Single(row=>row.Packet.Opcode==588&&row.Packet.Body[0]==0&&row.Packet.Body[1]==1);
        var cards=terminal.Single(row=>row.Packet.Opcode==587&&row.Packet.Body[0]==1);
        Check.True(returned.Index<result.Index&&result.Index<cards.Index&&cards.Index<removed.Index,
            "Prey final return must precede the result and cards while the raid object is still available");
        var account=await f.Store.ReadLocalEntryAsync(player.OwnerGuid,player.Epoch,f.Token);
        var assets=await f.Store.ReadAssetsAsync(account,f.Token);
        var entitlement=(await f.Store.ReadSharedRaidRewardsAsync(account,f.Token)).Single();
        var claim=LocalRaidRewardRules.Claim(account,assets,entitlement,1);
        using(var write=await f.Store.PrepareSharedRaidRewardClaimAsync(claim,f.Token))
        {write.Commit();account=write.ProposedAccount;}
        var saved=await f.Store.ReadAssetsAsync(account,f.Token);
        Check.True(saved.Receipts.ContainsKey(claim.ReceiptKey));
        Check.Equal(0,(await f.Store.ReadSharedRaidRewardsAsync(account,f.Token)).Length);
        if(mode==LocalRaidMode.Guide)
        {
            await f.OpenReady(PartyAccounts[0]);var current=f.Account(PartyAccounts[0]);
            Check.True(current.OwnerGuid!=account.OwnerGuid);Check.Equal(account.Selected!.Id,current.Selected!.Id);
            var restored=await f.Store.ReadAssetsAsync(current,f.Token);
            Check.Equal(saved.Gold,restored.Gold);Check.Equal(saved.Items.Length,restored.Items.Length);
            foreach(var item in saved.Items)Check.True(LocalItemRules.Same(item,restored.Items.Single(value=>value.InstanceId==item.InstanceId)));
            Check.Equal(saved.Receipts[claim.ReceiptKey],restored.Receipts[claim.ReceiptKey]);
            Check.Equal(0,(await f.Store.ReadSharedRaidRewardsAsync(current,f.Token)).Length);
            await Check.ThrowsAsync<LocalEntryLeaseException>(()=>f.Store.ValidateLocalCharacterAsync(account,f.Token));
        }
    }
    private sealed class PreyClock:TimeProvider
    {
        private readonly DateTimeOffset _start=DateTimeOffset.UtcNow;
        public long Tick {get;set;}=1;
        public override long TimestampFrequency=>1000;
        public override long GetTimestamp()=>Tick;
        public override DateTimeOffset GetUtcNow()=>_start.AddMilliseconds(Tick);
    }
    private static IReadOnlyList<LocalDungeonRoom> PreyBossPath(LocalDungeonDefinition layout)
    {
        var rooms=LocalDungeonNavigation.OrderedRooms(layout);
        var queue=new Queue<LocalDungeonRoom[]>();queue.Enqueue([layout.Start]);
        var seen=new HashSet<(byte,byte)>();
        while(queue.TryDequeue(out var path))
        {
            var room=path[^1];if(!seen.Add((room.X,room.Y)))continue;
            if(room.X==layout.BossX&&room.Y==layout.BossY)return path;
            foreach(var (dx,dy,exit,entry) in new[]{(1,0,1,4),(0,-1,2,8),(-1,0,4,1),(0,1,8,2)})
            {
                var next=rooms.SingleOrDefault(row=>row.X==room.X+dx&&row.Y==room.Y+dy);
                if(next!=null&&(room.Gates&exit)!=0&&(next.Gates&entry)!=0)queue.Enqueue([..path,next]);
            }
        }
        throw new InvalidDataException($"No connected path to the boss of {layout.Id}");
    }
}
