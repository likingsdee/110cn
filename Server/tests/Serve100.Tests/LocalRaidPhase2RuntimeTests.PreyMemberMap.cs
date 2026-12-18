using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;

namespace Serve100.Tests;

internal static partial class LocalRaidPhase2RuntimeTests
{
    internal static async Task PreySideParties()
    {
        await using var f=new Phase2Harness(3);
        var p=new LocalPlayerIdentity[8];
        for(int i=0;i<p.Length;i++)p[i]=await f.AddPlayer(i+1,50);
        await f.JoinNormal(p);
        for(int i=0;i<p.Length;i++)
            await f.Raids.ManageAsync(p[0],new(2,p[i].Uid,(uint)((i/4+1)*10+i%4+1),true));
        Check.True(f.Raids.Snapshot.Parties.IsEmpty);
        foreach(var member in p)await f.MoveWaiting(member,true);
        var active=await f.ReleaseOpeningCountdown(await f.Activate(p));
        Check.True(active.Parties.IsEmpty&&active.Reservation!.Parties.IsEmpty);
        await f.Board(p[5],4);await f.Board(p[1],5);
        Check.True(f.Raids.Snapshot.Parties.IsEmpty);
        await f.Board(p[0],4);await f.Board(p[6],5);
        var tail=f.Raids.PreyCombatParty(p[0])!;
        var head=f.Raids.PreyCombatParty(p[6])!;
        Check.True(tail.PartyId!=head.PartyId&&tail.Leader==p[5]&&head.Leader==p[1]);
        var markedRaid=f.Raids.Snapshot.Raids[tail.RaidId];
        Check.Equal((byte)1,LocalRaidRecruiting.PreyMarkerSlot(markedRaid,tail.Leader));
        Check.Equal((byte)0,LocalRaidRecruiting.PreyMarkerSlot(markedRaid,head.Leader));
        await f.Board(p[2],4);await f.Board(p[3],4);await f.Board(p[4],4);
        Check.True(f.Raids.PreyCombatParty(p[4]) is null);
        Check.Equal(4,f.Raids.PreyCombatParty(p[2])!.Members.Length);
        await f.Board(p[7],4);
        var second=f.Raids.PreyCombatParty(p[4])!;
        Check.True(second.PartyId!=tail.PartyId&&second.Leader==p[4]);
        var beforeDeparture=p[0].Session.Snapshot;
        await p[0].Session.SubmitAsync(new Seed(beforeDeparture.Get<LocalAccountSnapshot>()!,
            beforeDeparture.Get<LocalChannelState>()! with {Position=new(59,3,800,200,5)}));
        Check.True(f.Raids.PreyCombatParty(p[5]) is null);
        await f.Raids.RefreshPreyBoardingAsync(p[0]);await f.Board(p[4],5);
        Check.True(f.Raids.PreyCombatParty(p[0]) is null);
        Check.Equal(tail.PartyId,f.Raids.PreyCombatParty(p[7])!.PartyId);
        Check.Equal(head.PartyId,f.Raids.PreyCombatParty(p[4])!.PartyId);
        Check.Equal(3,f.Raids.PreyCombatParty(p[4])!.Members.Length);
        Check.True(f.Raids.Snapshot.Raids[tail.RaidId].Members.Select(row=>row.PreySlotCode)
            .SequenceEqual(new byte[]{11,12,13,14,21,22,23,24}));
        var rt=active.Runtime!;
        var select=await f.Raids.SubmitRuntimeAsync(p[5],new LocalRaidSharedSelectInput(rt.RaidId,rt.Generation,101,1));
        Check.Equal(LocalRaidSharedRuntimeStatus.Selected,select.Result);
        var entered=await f.Raids.SubmitRuntimeAsync(p[5],new LocalRaidSharedEnterInput(Fence(select.Runtime!,select.Run!),2));
        Check.Equal(LocalRaidSharedRuntimeStatus.Entered,entered.Result);
        Check.True(entered.Run!.Members.Select(row=>row.Identity).SequenceEqual(f.Raids.PreyCombatParty(p[5])!.Members.Select(row=>row.Identity)));
        await f.Board(p[5],3);await f.Board(p[0],4);
        Check.Equal(tail.PartyId,f.Raids.PreyCombatParty(p[5])!.PartyId);
        Check.True(f.Raids.PreyCombatParty(p[0]) is null);
    }

    internal static async Task PreyMemberMap()
    {
        await using var f=new Phase2Harness(3);
        LocalPlayerIdentity[] players=[await f.AddPlayer(1,50),await f.AddPlayer(2,50)];
        await f.JoinNormal(players);
        await f.Raids.ManageAsync(players[0],new(2,players[0].Uid,11,true));
        await f.Raids.ManageAsync(players[0],new(2,players[1].Uid,12,true));
        var raid=f.Raids.FindRaid(players[0])!;
        var member=raid.Members.Single(row=>row.Identity==players[1]);
        var running=raid with {Phase=LocalRaidPhase.Running};
        Check.Equal((byte)12,LocalRaidSharedProjection.Member(running,member).Status.Raw78);
        Check.Equal((ushort)2,LocalRaidSharedProjection.Member(running,member).Status.Raw7A);
        Check.Equal(ushort.MaxValue,LocalRaidSharedProjection.Member(raid,member).Status.Raw7A);
        Check.Equal(ushort.MaxValue,LocalRaidSharedProjection.Member(running with {RaidType=6},member).Status.Raw7A);

        foreach(var player in players)await f.MoveWaiting(player,true);
        var start=await f.ReleaseOpeningCountdown(await f.Activate(players));
        Check.Equal((ushort)2,start.Raid!.Members[0].PreyLocation);
        async Task Move(LocalPlayerIdentity player,ushort area,ushort x)
        {
            var account=player.Session.Snapshot.Get<LocalAccountSnapshot>()!;
            var channel=player.Session.Snapshot.Get<LocalChannelState>()!;
            await player.Session.SubmitAsync(new Seed(account,channel with {Position=new(59,area,x,80,5)}));
        }
        foreach(ushort area in new ushort[]{3,4,5})
        {
            await Move(players[0],area,100);
            var tick=await f.Raids.AdvanceRuntimeClockAsync(raid.RaidId);
            Check.True(tick.Changed,tick.Reason??"Missing roster update");
            Check.True(tick.Recipients.ToHashSet().SetEquals(players));
            var snapshot=tick.Raid!;
            var leader=LocalRaidSharedFrames.Metadata(snapshot,0,2).Leader;
            var rows=LocalRaidSharedProjection.Members(snapshot);
            Check.Equal(leader.Status,rows.Single(row=>row.Id==leader.Id).Status);
            Check.Equal((byte)11,leader.Status.Raw78);
            Check.Equal(area,leader.Status.Raw7A);
            Check.Equal((ushort)2,rows.Single(row=>row.Id==players[1].Uid).Status.Raw7A);
            await Move(players[0],area,101);
            var still=await f.Raids.AdvanceRuntimeClockAsync(raid.RaidId);
            Check.True(!still.Changed);
        }

        f.Participants.Players.Remove(players[0].Session);
        await f.Raids.RetireAsync(players[0]);
        var newLeader=await f.ReconnectPlayer(1,players[0].Uid,2,2,true,50);
        var rejoin=await f.Raids.RejoinRuntimeAsync(newLeader);
        Check.Equal(LocalRaidSharedRuntimeStatus.Rejoined,rejoin.Result);
        var restored=LocalRaidSharedFrames.Metadata(rejoin.Raid!,0,2).Leader;
        Check.Equal((byte)11,restored.Status.Raw78);
        Check.Equal((ushort)2,restored.Status.Raw7A);

        await f.Board(newLeader,4);await f.Board(players[1],4);
        var rt=rejoin.Runtime!;
        var selected=await f.Raids.SubmitRuntimeAsync(newLeader,new LocalRaidSharedSelectInput(rt.RaidId,rt.Generation,101,1));
        var entered=await f.Raids.SubmitRuntimeAsync(newLeader,new LocalRaidSharedEnterInput(Fence(selected.Runtime!,selected.Run!),2));
        Check.Equal(LocalRaidSharedRuntimeStatus.Entered,entered.Result);
        var run=entered.Run!;
        var runtime=entered.Runtime!;
        var actor=entered.Raid!.Members.Single(row=>row.Identity==newLeader);
        var town=new LocalChannelState(LocalChannelKind.Prey,true,new(59,4,80,80,5));
        foreach(int area in Enumerable.Range(301,20))
        {
            var placement=new PreyAreaRunBinding(area,new(101),run.PartyId,run.RunId,
                run.Members.Select(row=>row.Identity.Uid).ToImmutableArray());
            var presence=new PreyAreaPresence(runtime.Stage.Scope,1,[placement]);
            var landed=runtime with {Mechanics=runtime.Mechanics with {PreyPresence=presence}};
            Check.Equal((ushort)area,LocalRaidRecruiting.PreyMemberLocation(actor,landed,town));
            var held=landed with {Mechanics=landed.Mechanics with {PreyPresence=presence with
                {Runs=[],PlacementHolds=[new(placement,Guid.NewGuid())]}}};
            Check.Equal((ushort)area,LocalRaidRecruiting.PreyMemberLocation(actor,held,town));
            var left=run with {Members=run.Members.Select(row=>row.Identity==actor.Identity
                ?row with {Life=LocalRaidSharedMemberLife.Exited}:row).ToImmutableArray()};
            var partial=held with {Runs=held.Runs.SetItem(left.PartyId,left)};
            Check.Equal((ushort)4,LocalRaidRecruiting.PreyMemberLocation(actor,partial,town));
            var peer=entered.Raid.Members.Single(row=>row.Identity==players[1]);
            Check.Equal((ushort)area,LocalRaidRecruiting.PreyMemberLocation(peer,partial,town));
        }
    }
}
