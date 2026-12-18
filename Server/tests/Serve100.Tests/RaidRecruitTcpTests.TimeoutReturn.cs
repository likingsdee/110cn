using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class RaidRecruitTcpTests
{
    private static async Task CheckStageTimeout(Fixture f,Peer leader,PreyClock clock,LocalRaidDungeonCatalog layouts,
        ILocalRaidSourceRewardCatalog rewards,bool inWaitingRoom)
    {
        var runtime=SharedTcpRuntime(f);
        uint first=(uint)runtime.Stage.Dungeons.Where(d=>d.Value==StageDungeonState.Open).Min(d=>d.Key.Value);
        Check.True(layouts.TryGet(runtime.Reservation.Raid.RaidType,LocalRaidMode.Normal,0,first,out var scene));
        await SharedTcpEnter(f,leader,first,85,scene.Layout.Difficulty);await SharedTcpLoad(leader,87);
        var waiting=runtime.Reservation.Lobby.WaitingPoint;
        if(inWaitingRoom)
        {
            int before=leader.Mark;await leader.Send(42,[],90);
            await leader.Wait(p=>p.Class==0&&p.Opcode==24&&p.Body[0]==waiting.Town&&p.Body[1]==waiting.Area,before);
            await leader.Send(35,new PacketWriter().U16(waiting.X).U16(waiting.Y).U8(waiting.Direction).U16(135).Bytes(),91);
            await leader.Wait(p=>p.Class==0&&p.Opcode==120&&p.Sequence==91,before);
        }
        var source=runtime.Mechanics.SharedSource!;
        int terminal=leader.Mark;clock.Tick=Math.Min(source.PhaseDeadlineTick,source.TotalDeadlineTick??long.MaxValue);
        var expired=await f.Recruiting.AdvanceRuntimeClockAsync(runtime.RaidId,f.Token);
        Check.Equal(LocalRaidSharedRuntimePhase.Ended,expired.Runtime!.Phase);
        var settled=await new LocalRaidSharedRewardCoordinator(f.Recruiting,f.Store,rewards).SettleAsync(runtime.RaidId,f.Token);
        Check.True(settled?.AttemptCloseManifest is not null&&settled.SettledCompletions.IsEmpty);
        f.Delivery.Publish();
        var home=runtime.Reservation.Lobby.RecruitingPoint;
        await leader.Wait(p=>p.Class==0&&p.Opcode==24&&p.Body[0]==home.Town&&p.Body[1]==home.Area,terminal);
        f.Delivery.Publish();
        var position=f.Owner(PartyAccounts[0]).Snapshot.Get<LocalChannelState>()!.Position;
        Check.True(position==home,$"Expired raid left player at {position} instead of {home}");
        Check.True(!leader.History().Any(row=>row.Index>=terminal&&row.Packet.Class==0&&row.Packet.Opcode==588));
        await leader.Send(35,new PacketWriter().U16(home.X).U16(home.Y).U8(home.Direction).U16(135).Bytes(),92);
        var restored=await leader.Wait(p=>p.Class==0&&p.Opcode==120&&p.Sequence==92,terminal);
        var notification=await leader.Wait(p=>p.Class==0&&p.Opcode==588,restored.Index);
        Check.Equal(LocalRaidStagePackets.ResultFailure,notification.Packet.Body[0]);
        var removal=await leader.Wait(p=>p.Class==0&&p.Opcode==578&&p.Body.Length==8&&p.Body[4]==1,terminal);
        Check.True(notification.Index<removal.Index);
        f.Delivery.Publish();
        // A late room movement after disband must leave the player in the public lobby.
        var owner=f.Owner(PartyAccounts[0]);
        await leader.Send(623,new PacketWriter().U16(ushort.MaxValue).U16(home.Y).U8(8).U16(135).U8(3).U16(0).U8(0).U16(0).Bytes(),93);
        await leader.Send(LocalEntryPackets.PingOpcode,new byte[17],94);
        await leader.Wait(p=>p.Class==1&&p.Opcode==LocalEntryPackets.PingOpcode&&p.Sequence==94,terminal);
        Check.Equal(home,owner.Snapshot.Get<LocalChannelState>()!.Position);
        var moved=home with {X=checked((ushort)(home.X+1))};
        await leader.Send(623,new PacketWriter().U16(moved.X).U16(moved.Y).U8(8).U16(135).U8(3).U16(0).U8(0).U16(0).Bytes(),95);
        await f.Until(()=>owner.Snapshot.Get<LocalChannelState>()!.Position==moved);
        foreach(ushort op in new ushort[]{24,588})
            Check.Equal(1,leader.History().Count(row=>row.Index>=terminal&&row.Packet.Class==0&&row.Packet.Opcode==op));
        Check.Equal(1,leader.History().Count(row=>row.Index>=terminal&&row.Packet.Class==0&&row.Packet.Opcode==578
            &&row.Packet.Body.Length==8&&row.Packet.Body[4]==1));
        Check.True(!leader.History().Any(row=>row.Index>=terminal&&row.Packet.Class==0&&row.Packet.Opcode==587));
    }
}
