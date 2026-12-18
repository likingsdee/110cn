using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class RaidRecruitTcpTests
{
    private static async Task CheckOzmaThroneReturn(Fixture f,Peer leader,PreyClock clock,bool wipe)
    {
        var runtime=SharedTcpRuntime(f);
        var waiting=runtime.Reservation.Lobby.WaitingPoint;
        var run=runtime.Runs.Values.Single();
        Check.Equal((byte)1,runtime.Stage.Scope.StageIndex);
        Check.Equal(9900,runtime.Stage.Symbols[302]);
        int before=leader.Mark;
        if(wipe)
        {
            await leader.Send(40,new PacketWriter().U16(50).U16(50).U16(run.Leader.Uid).Bytes(),701);
            await f.Until(()=>SharedTcpRuntime(f).Runs[run.PartyId].Members.Single().Life==LocalRaidSharedMemberLife.Dead);
            var dead=SharedTcpRuntime(f).Runs[run.PartyId];
            long deadline=dead.Members.Single().DeathAtTick!.Value+20*clock.TimestampFrequency;
            clock.Tick=deadline-1;
            var early=await f.Recruiting.AdvanceRuntimeClockAsync(runtime.RaidId,f.Token);
            Check.True(early.Result!=LocalRaidSharedRuntimeStatus.Rejected,early.Reason??"Early clock rejected");
            Check.True(SharedTcpRuntime(f).Runs[run.PartyId].Occupies);
            await leader.Send(72,[1,2,1],702);
            var denied=await leader.Wait(p=>p.Class==1&&p.Opcode==72&&p.Sequence==702,before);
            Check.Equal((byte)0,denied.Packet.Body[0]);
            clock.Tick=deadline;
            var expired=await f.Recruiting.AdvanceRuntimeClockAsync(runtime.RaidId,f.Token);
            Check.True(expired.Result!=LocalRaidSharedRuntimeStatus.Rejected,expired.Reason??"Expiry clock rejected");
            f.Delivery.Publish();
            var replay=await f.Recruiting.AdvanceRuntimeClockAsync(runtime.RaidId,f.Token);
            Check.True(!replay.Changed);
        }
        else
        {
            await leader.Send(72,[1,2,1],703);
            var left=await leader.Wait(p=>p.Class==1&&p.Opcode==72&&p.Sequence==703,before);
            Check.Bytes([1,1,2],left.Packet.Body);
        }
        await leader.Wait(p=>p.Class==0&&p.Opcode==24&&p.Body[0]==waiting.Town&&p.Body[1]==waiting.Area,before);
        await leader.Send(35,new PacketWriter().U16(waiting.X).U16(waiting.Y).U8(waiting.Direction).U16(135).Bytes(),704);
        await leader.Wait(p=>p.Class==0&&p.Opcode==120&&p.Sequence==704,before);
        await leader.Send(72,[1,2,1],705);
        await leader.Wait(p=>p.Class==1&&p.Opcode==72&&p.Sequence==705,before);
        var after=SharedTcpRuntime(f);
        Check.True(after.Phase==LocalRaidSharedRuntimePhase.Running&&!after.Stage.Cleared&&!after.Runs[run.PartyId].Occupies);
        Check.True(after.CompletedPhases.Keys.SequenceEqual(new byte[]{0}));
        Check.Equal(0,after.Stage.Symbols[234]);
        Check.Equal(10000,after.Stage.Symbols[302]);
        var output=leader.History().Where(row=>row.Index>=before&&row.Packet.Class==0).Select(row=>row.Packet).ToArray();
        Check.Equal(1,output.Count(p=>p.Opcode==24&&p.Body[0]==waiting.Town&&p.Body[1]==waiting.Area));
        Check.True(!output.Any(p=>p.Opcode is 587 or 588));
        await SharedTcpStock(f,1,2,1);
    }
}
