using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class RaidRecruitTcpTests
{
    private static async Task ActualOzmaGuideWarpTcp(Fixture f,Peer leader,ushort startSequence)
    {
        var party=SharedTcpRuntime(f).Runs.Values.Single(r=>r.Occupies).PartyId;
        LocalRaidSharedRun Run()=>SharedTcpRuntime(f).Runs[party];
        ushort seq=startSequence;
        var first=Run();
        Check.Equal(400004368U,first.Room.MapId);
        Check.True(SharedTcpRuntime(f).Stage.Symbols[302]>5000);
        async Task Move(byte x,bool accepted,uint expectedMap)
        {
            var payload=new byte[64];payload[0]=x;
            int mark=leader.Mark;ushort request=seq++;
            await leader.Send(45,payload,request);
            var reply=await leader.Wait(p=>p.Class==1&&p.Opcode==45&&p.Sequence==request,mark);
            Check.Equal(accepted?(byte)1:(byte)0,reply.Packet.Body[0]);
            if(accepted)
            {
                await leader.Wait(p=>p.Class==0&&p.Opcode==29&&p.Body.Length>=18
                    &&BinaryPrimitives.ReadUInt32LittleEndian(p.Body.AsSpan(14))==expectedMap,mark);
                await SharedTcpLoad(leader,seq++);
            }
            Check.Equal(expectedMap,Run().Room.MapId);
        }
        await Move(3,false,400004368);
        await leader.Send(654,new PacketWriter().U32(234).U32(5000).U8(0).Bytes(),seq++);
        await f.Until(()=>SharedTcpRuntime(f).Stage.Symbols[302]==5000);
        await leader.Send(654,new PacketWriter().U32(234).U32(10000).U8(0).Bytes(),seq++);
        await f.Until(()=>SharedTcpRuntime(f).Stage.Symbols[302]==1);
        await Move(3,true,400004369);
        Check.True(first.DeadActors.SetEquals(Run().DeadActors));
        await Move(4,false,400004369);
        var room=Run();
        var mirror=new LocalDungeonState(room.Leader.OwnerGuid,room.Leader.Epoch,room.Leader.Uid,LocalDungeonPhase.Ready,-1,[],room.Prepared.Layout,room.Seed)
            {Room=room.Room,RunId=room.RunId,ActorFirst=room.ActorFirst};
        var astaroth=checked((ushort)(LocalDungeonNavigation.ActorBase(mirror)+room.Room.Monsters.IndexOf(room.Room.Monsters.Single(m=>m.Code==109012564))));
        await SharedTcpDeath(leader,astaroth,room.Leader.Uid,seq++);
        await f.Until(()=>Run().DeadActors.Contains(astaroth));
        await Move(4,true,400004370);
        Check.True(Run().DeadActors.SetEquals(first.DeadActors.Add(astaroth)));
        Check.True(!Run().Cleared&&!SharedTcpRuntime(f).Stage.Cleared);
        Check.Equal(1,SharedTcpRuntime(f).Stage.Symbols[302]);
        var last=Run();
        int firstActor=LocalDungeonNavigation.ActorBase(mirror with {Room=last.Room});
        var boss=last.Room.Monsters.Single(monster=>monster is {Code:109010898,Dummy:false,Type:3});
        var mechanic=last.Room.Monsters.First(monster=>monster.Type!=3);
        ushort bossActor=checked((ushort)(firstActor+last.Room.Monsters.IndexOf(boss)));
        ushort mechanicActor=checked((ushort)(firstActor+last.Room.Monsters.IndexOf(mechanic)));
        async Task Confirm(ushort actor,byte[] expected)
        {
            int mark=leader.Mark;ushort request=seq++;
            var body=new byte[39];
            BinaryPrimitives.WriteUInt16LittleEndian(body,last.Leader.Uid);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2),actor);
            await leader.Send(117,body,request);
            var reply=await leader.Wait(p=>p.Class==0&&p.Opcode==115&&p.Sequence==request,mark);
            var stage=SharedTcpRuntime(f).Stage;
            Check.True(expected.SequenceEqual(reply.Packet.Body),$"C117 actor {actor}: expected N115 {Convert.ToHexString(expected)}, got {Convert.ToHexString(reply.Packet.Body)}; HP={stage.Symbols.GetValueOrDefault(302)}, final={stage.Symbols.GetValueOrDefault(240)}, deathless={stage.Symbols.GetValueOrDefault(242)}");
        }
        await Confirm(bossActor,LocalDungeonSettlementPackets.ConfirmationRejected());
        await leader.Send(654,new PacketWriter().U32(234).U32(10000).U8(0).Bytes(),seq++);
        await f.Until(()=>SharedTcpRuntime(f).Stage.Symbols[302]==0);
        await Confirm(mechanicActor,LocalDungeonSettlementPackets.ConfirmationRejected());
        await Confirm(bossActor,LocalDungeonSettlementPackets.ObjectConfirmed(bossActor));
        await Confirm(bossActor,LocalDungeonSettlementPackets.ObjectConfirmed(bossActor));
        Check.True(!Run().DeadActors.Contains(bossActor)&&!Run().Cleared&&!SharedTcpRuntime(f).Stage.Cleared);
        await SharedTcpDeath(leader,mechanicActor,last.Leader.Uid,seq++);
        Check.True(!Run().Cleared&&!SharedTcpRuntime(f).Stage.Cleared);
        await SharedTcpDeath(leader,bossActor,last.Leader.Uid,seq++);
        await f.Until(()=>SharedTcpRuntime(f).Phase==LocalRaidSharedRuntimePhase.Ended);
    }
}
