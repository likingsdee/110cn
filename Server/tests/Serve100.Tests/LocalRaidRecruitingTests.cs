using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class LocalRaidRecruitingTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Prey guide native single create keeps its mode and refuses extra members",GuideCreate);
        yield return("Siroco dedicated Guide and original channel isolate recruitment and current projections",()=>GuideChannelIsolation(6));
        yield return("Ozma dedicated Guide and original channel isolate recruitment and current projections",()=>GuideChannelIsolation(7));
        yield return("Shared raid creators have distinct channel indices and retired indices never alias",Indices);
        yield return("Shared raid real apply approve publishes one roster and per-owner fenced projections",Join);
        yield return("Shared raid pending and approval replays never publish an extra member",Replays);
        yield return("Shared raid rejects nonleaders wrong channels stale epochs and selection bindings",IdentityGuards);
        yield return("Shared raid pending source version and capacity are rechecked at approval",PendingGuards);
        yield return("Shared raid ordinary departure preserves others and leader departure dissolves recruiting",Departure);
        yield return("Shared raid delayed old retirement cannot erase a replacement binding",Retirement);
        yield return("Shared raid changed real subject display invalidates old view until versioned refresh",DisplayRefresh);
        yield return("Shared raid background character revision drift preserves recruiting and party management",RevisionDriftPreservesRecruiting);
        yield return("Shared raid actual player executors check leases and carry shared results without legacy writes",ExecutorFlow);
        yield return("Shared raid dissolved waiting member returns to recruiting without changing durable character",DissolvedWaitingMember);
        yield return("Shared raid exact leader lookup refuses ambiguous UIDs and participant capacity overflow",AmbiguityAndCapacity);
        yield return("Shared raid concurrent creators serialize their channel high water marks",ConcurrentCreators);
        yield return("Shared raid shared singleton cannot activate through old single admission",AdmissionGuard);
        yield return("Shared raid canceled commands never publish and disposal awaits its bounded owner",Cancellation);
        yield return("Shared raid recruiting leader kick and metadata modify enforce bounds and preserve waiting leader",LeaderKickAndModify);
        yield return("Shared raid leader invitation and invitee approval enforce mode capacity and one-way guards",LeaderInvitation);
    }

    private static LocalRaidCreateCommand CreateRequest(byte type=3)=>new(type,[82,65,73,68],0,0,0,7);
    private static async Task Indices()
    {
        await using var f=new Fixture();var a=await f.Player(1,101);var b=await f.Player(2,102);var c=await f.Player(3,103,51);
        var first=await f.Raids.CreateAsync(a,CreateRequest());var second=await f.Raids.CreateAsync(b,CreateRequest());
        Check.Equal(LocalRaidRecruitStatus.Created,first.Status);Check.Equal(LocalRaidRecruitStatus.Created,second.Status);
        Check.Equal((ushort)1,first.Raid!.Index);Check.Equal((ushort)2,second.Raid!.Index);
        Check.True(first.Raid.RaidId!=second.Raid.RaidId);Check.Equal(2,f.Raids.Directory(a).Length);
        var otherChannel=await f.Raids.CreateAsync(c,CreateRequest());Check.Equal((ushort)1,otherChannel.Raid!.Index);
        Check.Equal(1,f.Raids.Directory(c).Length);
        await f.Raids.LeaveAsync(a);var recreated=await f.Raids.CreateAsync(a,CreateRequest());
        Check.Equal((ushort)3,recreated.Raid!.Index);Check.Equal(2,f.Raids.Directory(b).Length);
        Check.Equal((ushort)3,f.Raids.Snapshot.ChannelIndices[50]);
        Check.True(f.Raids.FindRaid(b)!.Members.Single().Identity==b);
    }

    private static async Task Join()
    {
        await using var f=new Fixture();var a=await f.Player(1,101);var b=await f.Player(2,0x8001);
        var made=await f.Raids.CreateAsync(a,CreateRequest());var before=f.Raids.Snapshot;
        var pending=await f.Raids.ApplyAsync(b,a.Uid,0xFFFFFFFF,0xFFFF);
        Check.Equal(LocalRaidRecruitStatus.Applied,pending.Status);Check.True(pending.Changed);
        Check.Equal(0xFFFFFFFFU,pending.Pending!.SummaryRaw);Check.Equal((ushort)0xFFFF,pending.Pending.AuxiliaryRaw);
        Check.Equal(a,pending.Recipients.Single());Check.Equal(1,f.Raids.FindRaid(a)!.Members.Length);
        Check.True(f.Raids.FindRaid(b) is null);
        var joined=await f.Raids.ApproveAsync(a,b.Uid);Check.Equal(LocalRaidRecruitStatus.Approved,joined.Status);
        Check.True(joined.Changed);Check.Equal(2,joined.Raid!.Members.Length);Check.Equal(2,joined.Recipients.Length);
        Check.Equal(1,before.Raids[made.Raid!.RaidId].Members.Length);
        Check.Equal(joined.Raid.RaidId,f.Raids.FindRaid(b)!.RaidId);
        Check.Equal(2,f.Raids.Snapshot.Memberships.Count);Check.Equal(0,f.Raids.Snapshot.Pending.Count);
        foreach(var player in new[]{a,b})
        {
            var projected=f.Raids.Project(player)!;Check.Equal(player.OwnerGuid,projected.Owner);
            Check.Equal(player.Epoch,projected.Epoch);Check.Equal(player.Uid,projected.CharacterId);
            Check.Equal(player.SelectionGeneration,projected.SelectionGeneration);
            Check.Equal(joined.Raid.RaidId,projected.RaidId);Check.Equal(joined.Raid.Version,projected.SharedVersion);
            Check.True(projected.Members.AsSpan().SequenceEqual(new ushort[]{a.Uid,b.Uid}));
            Check.True(projected.Current(player.Session.Snapshot.Get<LocalAccountSnapshot>()!,player.Session.Snapshot.Get<LocalChannelState>()));
            Check.True(player.Session.Snapshot.Get<LocalRaidState>() is null,"A shared publication must not sequentially mutate player owners");
        }
        Check.Equal("PLAYER2",joined.Raid.Members[1].Name);Check.Equal((byte)2,joined.Raid.Members[1].Job);
        Check.Equal((byte)1,joined.Raid.Members[1].GrowType);Check.Equal((byte)100,joined.Raid.Members[1].Level);
    }

    private static async Task Replays()
    {
        await using var f=new Fixture();var a=await f.Player(1,101);var b=await f.Player(2,102);
        var made=await f.Raids.CreateAsync(a,CreateRequest());var same=await f.Raids.CreateAsync(a,CreateRequest());
        Check.Equal(LocalRaidRecruitStatus.CreateReplay,same.Status);Check.True(!same.Changed);Check.Equal(made.Version,same.Version);
        var apply=await f.Raids.ApplyAsync(b,a.Uid,1,2);var replay=await f.Raids.ApplyAsync(b,a.Uid,1,2);
        Check.Equal(LocalRaidRecruitStatus.ApplyReplay,replay.Status);Check.True(!replay.Changed);
        Check.Equal(apply.Pending!.RequestId,replay.Pending!.RequestId);Check.Equal(apply.Version,replay.Version);
        await f.Raids.ApproveAsync(a,b.Uid);var before=f.Raids.Snapshot;
        var approved=await f.Raids.ApproveAsync(a,b.Uid);Check.Equal(LocalRaidRecruitStatus.ApprovalReplay,approved.Status);
        Check.True(!approved.Changed);Check.Equal(0,approved.Recipients.Length);Check.True(ReferenceEquals(before,f.Raids.Snapshot));
        Check.Equal(2,approved.Raid!.Members.Length);
        Check.Equal(LocalRaidRecruitStatus.Rejected,(await f.Raids.CreateAsync(b,CreateRequest())).Status);
        Check.Equal(LocalRaidRecruitStatus.Rejected,(await f.Raids.ApplyAsync(b,a.Uid,0,0)).Status);
    }

    private static async Task IdentityGuards()
    {
        await using var f=new Fixture();var a=await f.Player(1,101);var b=await f.Player(2,102);var other=await f.Player(3,103,51);
        await f.Raids.CreateAsync(a,CreateRequest());
        Check.Equal(LocalRaidRecruitStatus.Rejected,(await f.Raids.ApplyAsync(other,a.Uid,0,0)).Status);
        Check.Equal(LocalRaidRecruitStatus.Rejected,(await f.Raids.ApplyAsync(b,0xFFFF,0,0)).Status);
        await f.Raids.ApplyAsync(b,a.Uid,0,0);
        Check.Equal(LocalRaidRecruitStatus.Rejected,(await f.Raids.ApproveAsync(b,b.Uid)).Status);
        Check.Equal(LocalRaidRecruitStatus.Rejected,(await f.Raids.ApproveAsync(a,0xFFFF)).Status);
        await f.Change(b,epoch:2);
        Check.Equal(LocalRaidRecruitStatus.Rejected,(await f.Raids.ApproveAsync(a,b.Uid)).Status);
        Check.Equal(LocalRaidRecruitStatus.Rejected,(await f.Raids.CreateAsync(b,CreateRequest())).Status);
        Check.Equal(1,f.Raids.Snapshot.Memberships.Count);
        var fresh=await f.Change(b,epoch:3,selection:2,binding:2);
        await f.Raids.ApplyAsync(fresh,a.Uid,0,0);await f.Change(fresh,selection:3,binding:3);
        Check.Equal(LocalRaidRecruitStatus.Rejected,(await f.Raids.ApproveAsync(a,fresh.Uid)).Status);
        Check.True(f.Raids.FindRaid(fresh) is null);Check.Equal(1,f.Raids.Snapshot.Memberships.Count);
    }

    private static async Task PendingGuards()
    {
        await using var f=new Fixture();var a=await f.Player(1,101);var b=await f.Player(2,102);var c=await f.Player(3,103);
        var d=await f.Player(4,104);
        await f.Raids.CreateAsync(a,CreateRequest());
        await f.Raids.ApplyAsync(b,a.Uid,0,0);
        var third=(await f.Raids.ApplyAsync(c,a.Uid,0,0)).Pending!;
        await f.Raids.ApplyAsync(d,a.Uid,0,0);
        Check.Equal(LocalRaidRecruitStatus.Approved,(await f.Raids.ApproveAsync(a,b.Uid)).Status);
        Check.True(f.Raids.IsPendingCurrent(third));
        Check.Equal(LocalRaidRecruitStatus.GroupChanged,(await f.Raids.ManageAsync(a,new(2,b.Uid,11,true))).Status);
        Check.True(f.Raids.IsPendingCurrent(third));
        Check.Equal(LocalRaidRecruitStatus.PartyLeaveReplay,(await f.Raids.LeavePartyAsync(b,new(0))).Status);
        Check.True(f.Raids.IsPendingCurrent(third));
        Check.Equal(LocalRaidRecruitStatus.Approved,(await f.Raids.ApproveAsync(a,d.Uid)).Status);
        f.Catalog.Rules=f.Catalog.Rules with {MaximumMembers=3};
        Check.Equal(LocalRaidRecruitStatus.Rejected,(await f.Raids.ApproveAsync(a,c.Uid)).Status);
        Check.Equal(3,f.Raids.FindRaid(a)!.Members.Length);
        f.Catalog.Rules=f.Catalog.Rules with {MaximumMembers=4,SourceHash=new('B',64)};
        Check.Equal(LocalRaidRecruitStatus.Rejected,(await f.Raids.ApproveAsync(a,c.Uid)).Status);
        Check.True(f.Raids.FindRaid(a) is null);Check.Equal(0,f.Raids.Directory(a).Length);
        f.Catalog.Rules=f.Catalog.Rules with {SourceHash=new('A',64)};
        await f.Change(c,hp:0);
        Check.Equal(LocalRaidRecruitStatus.Rejected,(await f.Raids.ApproveAsync(a,c.Uid)).Status);
        Check.Equal(3,f.Raids.Snapshot.Raids.Single().Value.Members.Length);
    }

    private static async Task Departure()
    {
        await using var f=new Fixture();var a=await f.Player(1,101);var b=await f.Player(2,102);var c=await f.Player(3,103);
        await f.Raids.CreateAsync(a,CreateRequest());await f.Raids.ApplyAsync(b,a.Uid,0,0);await f.Raids.ApproveAsync(a,b.Uid);
        await f.Raids.ApplyAsync(c,a.Uid,0,0);
        var left=await f.Raids.LeaveAsync(b);Check.Equal(LocalRaidRecruitStatus.Left,left.Status);Check.True(left.Changed);
        Check.Equal(a,left.Raid!.Leader);Check.Equal(a,left.Raid.Members.Single().Identity);Check.Equal(2,left.Recipients.Length);
        Check.Equal(LocalRaidPhase.None,f.Raids.Project(b)!.Phase);Check.Equal(0,f.Raids.Snapshot.Pending.Count);
        var replay=await f.Raids.LeaveAsync(b);Check.Equal(LocalRaidRecruitStatus.LeaveReplay,replay.Status);Check.True(!replay.Changed);
        await f.Raids.ApplyAsync(b,a.Uid,0,0);await f.Raids.ApproveAsync(a,b.Uid);
        var dissolved=await f.Raids.LeaveAsync(a);Check.Equal(LocalRaidRecruitStatus.Left,dissolved.Status);
        Check.True(dissolved.Raid is null);Check.Equal(2,dissolved.Recipients.Length);Check.Equal(0,f.Raids.Snapshot.Raids.Count);
        Check.Equal(0,f.Raids.Snapshot.Memberships.Count);Check.Equal(LocalRaidPhase.None,f.Raids.Project(b)!.Phase);
    }

    private static async Task Retirement()
    {
        await using var f=new Fixture();var a=await f.Player(1,101);var b=await f.Player(2,102);
        await f.Raids.CreateAsync(a,CreateRequest());await f.Raids.ApplyAsync(b,a.Uid,0,0);await f.Raids.ApproveAsync(a,b.Uid);
        f.Participants.Players.Remove(b.Session);var retired=await f.Raids.RetireAsync(b);
        Check.Equal(LocalRaidRecruitStatus.Retired,retired.Status);Check.Equal(1,f.Raids.FindRaid(a)!.Members.Length);
        var replacement=await f.Change(b,epoch:2,selection:2,binding:2);
        await f.Raids.ApplyAsync(replacement,a.Uid,3,4);await f.Raids.ApproveAsync(a,replacement.Uid);
        var before=f.Raids.Snapshot;var old=await f.Raids.RetireAsync(b);
        Check.Equal(LocalRaidRecruitStatus.RetireReplay,old.Status);Check.True(!old.Changed);
        Check.True(ReferenceEquals(before,f.Raids.Snapshot));Check.Equal(replacement,f.Raids.FindRaid(a)!.Members[1].Identity);
        f.Participants.Players.Remove(a.Session);await f.Raids.RetireAsync(a);
        Check.Equal(0,f.Raids.Snapshot.Raids.Count);Check.Equal(0,f.Raids.Snapshot.Memberships.Count);
    }

    private static Task AdmissionGuard()
    {
        // Null dependencies are intentional: the shared marker must be checked
        // before the old singleton admission can validate or consume assets.
        var raid=new LocalRaidState(Guid.NewGuid(),1,1,1,Guid.NewGuid(),1,3,LocalRaidMode.Normal,
            LocalRaidPhase.Recruiting,[65],7,1,[1],new('A',64)){SharedVersion=1};
        Check.True(!System.Text.Json.JsonSerializer.Serialize(raid with {SharedVersion=0}).Contains("\"SharedVersion\"",StringComparison.Ordinal));
        Check.True(System.Text.Json.JsonSerializer.Serialize(raid).Contains("\"SharedVersion\"",StringComparison.Ordinal));
        try{LocalRaidAdmissionRules.Plan(new(null!,null!,null!,raid,null!,null!,null!,null!,null!,DateTimeOffset.UtcNow));}
        catch(InvalidDataException error){Check.True(error.Message.Contains("shared",StringComparison.OrdinalIgnoreCase));return Task.CompletedTask;}
        throw new InvalidOperationException("Shared singleton admission was not explicitly refused");
    }

    private static async Task DisplayRefresh()
    {
        await using var f=new Fixture();var a=await f.Player(1,101);var b=await f.Player(2,102);
        var observer=await f.Player(3,103);
        var made=await f.Raids.CreateAsync(a,CreateRequest());await f.Raids.ApplyAsync(b,a.Uid,7,8);
        await f.Raids.CreateAsync(observer,CreateRequest());
        var before=f.Raids.Snapshot;
        await f.Change(a,name:"RENAMED",revision:1);
        Check.True(f.Raids.FindRaid(a) is null,"Old shared display must not be paired with a new real N2 subject");
        Check.True(f.Raids.Directory(a).All(raid=>raid.Leader!=a));
        var refresh=await f.Raids.ListAsync(observer);Check.True(refresh.Changed);Check.True(refresh.Version>made.Version);
        Check.Equal("RENAMED",refresh.Directory.Single(raid=>raid.Leader==a).Members.Single().Name);
        Check.Equal(made.Raid!.RaidId,f.Raids.Project(a,refresh)!.RaidId);
        Check.Equal(f.Raids.FindRaid(observer)!.RaidId,f.Raids.Project(observer,refresh)!.RaidId);
        Check.Equal("PLAYER1",before.Raids[made.Raid!.RaidId].Members.Single().Name);
        var original=before.Pending[b.Account];
        Check.Equal(original.RequestId,f.Raids.Snapshot.Pending[b.Account].RequestId);
        Check.True(f.Raids.IsPendingCurrent(original));
        var replay=await f.Raids.ApplyAsync(b,a.Uid,7,8);
        Check.Equal(LocalRaidRecruitStatus.ApplyReplay,replay.Status);
        var approved=await f.Raids.ApproveAsync(a,b.Uid);
        Check.Equal(LocalRaidRecruitStatus.Approved,approved.Status);Check.Equal("RENAMED",approved.Raid!.Members[0].Name);
        Check.True(!f.Raids.IsPendingCurrent(original));
    }

    private static async Task RevisionDriftPreservesRecruiting()
    {
        await using var f=new Fixture();var a=await f.Player(1,101);var b=await f.Player(2,102);
        var made=await f.Raids.CreateAsync(a,CreateRequest());
        Check.Equal(LocalRaidRecruitStatus.Created,made.Status);
        await f.Raids.ApplyAsync(b,a.Uid,7,8);
        var approved=await f.Raids.ApproveAsync(a,b.Uid);
        Check.Equal(LocalRaidRecruitStatus.Approved,approved.Status);
        // Simulate background ticks (luck/pet/box/ticket purchase) advancing Revision without changing display fields.
        await f.Change(a,revision:5);
        await f.Change(b,revision:9);
        Check.True(f.Raids.FindRaid(a) is not null,"Pure character revision drift must not invalidate recruiting leader view");
        Check.True(f.Raids.FindRaid(b) is not null,"Pure character revision drift must not invalidate recruiting member view");
        var list=await f.Raids.ListAsync(a);
        Check.True(!list.Changed,"Pure character revision drift should not bump shared raid version on refresh");
        var managed=await f.Raids.ManageAsync(a,new LocalRaidManageCommand(2,b.Uid,11,true));
        Check.Equal(LocalRaidRecruitStatus.GroupChanged,managed.Status);
    }

    private static async Task ExecutorFlow()
    {
        await using var f=new Fixture(throughExecutors:true);var a=await f.Player(1,101);var b=await f.Player(2,102);var c=await f.Player(3,103);
        var created=(LocalRaidOutcome)(await a.Session.SubmitAsync(CreateRequest())).Outcome!;
        Check.Equal(LocalRaidStatus.Created,created.Result);Check.True(created.Recruiting is {Changed:true});
        Check.Equal(created.Recruiting!.Raid!.Version,created.Raid!.SharedVersion);Check.Equal((ushort)1,created.Raid.Index);
        var other=(LocalRaidOutcome)(await c.Session.SubmitAsync(CreateRequest())).Outcome!;Check.Equal((ushort)2,other.Raid!.Index);
        var applied=(LocalRaidOutcome)(await b.Session.SubmitAsync(new LocalRaidApplyCommand(a.Uid,0x80000000,0x8000))).Outcome!;
        Check.Equal(LocalRaidStatus.Applied,applied.Result);Check.Equal(0x80000000U,applied.Recruiting!.Pending!.SummaryRaw);
        var before=f.Raids.Snapshot;var lease=f.Store.Accounts[a.OwnerGuid];
        f.Store.Accounts[a.OwnerGuid]=lease with {Selected=lease.Selected! with {Revision=lease.Selected.Revision+1}};
        await Check.ThrowsAsync<LocalEntryLeaseException>(()=>a.Session.SubmitAsync(new LocalRaidApproveCommand(b.Uid)));
        Check.True(ReferenceEquals(before,f.Raids.Snapshot));f.Store.Accounts[a.OwnerGuid]=lease;
        var approved=(LocalRaidOutcome)(await a.Session.SubmitAsync(new LocalRaidApproveCommand(b.Uid))).Outcome!;
        Check.Equal(LocalRaidStatus.Approved,approved.Result);Check.Equal(2,approved.Raid!.Members.Length);
        Check.Equal(approved.Recruiting!.Version,approved.Raid.SharedVersion);
        var refresh=(LocalRaidOutcome)(await b.Session.SubmitAsync(new LocalRaidRefreshCommand())).Outcome!;
        Check.Equal(LocalRaidStatus.List,refresh.Result);Check.Equal(2,refresh.Raid!.Members.Length);
        Check.Equal(2,refresh.Recruiting!.Directory.Length);
        var managed=(LocalRaidOutcome)(await a.Session.SubmitAsync(new LocalRaidManageCommand(2,a.Uid,11,true))).Outcome!;
        Check.Equal(LocalRaidStatus.GroupChanged,managed.Result);Check.True(managed.Party is not {Active:true});
        var invalidParty=(LocalRaidOutcome)(await a.Session.SubmitAsync(new LocalRaidPartyCreateCommand(0,0,[],4,0,0,0,0,0,0,0,true))).Outcome!;
        Check.Equal(LocalRaidStatus.Rejected,invalidParty.Result);
        var unchanged=f.Raids.Snapshot;
        foreach(var blocked in new SessionCommand[]{new LocalRaidCostCommand(0),new LocalRaidStartCommand()})
        {
            var result=(LocalRaidOutcome)(await a.Session.SubmitAsync(blocked)).Outcome!;
            Check.Equal(LocalRaidStatus.Rejected,result.Result);Check.True(result.Reason!.Contains("common owner",StringComparison.Ordinal));
        }
        Check.True(ReferenceEquals(unchanged,f.Raids.Snapshot));
        var left=(LocalRaidOutcome)(await b.Session.SubmitAsync(new LocalRaidLeaveCommand(b.Uid))).Outcome!;
        Check.Equal(LocalRaidStatus.Left,left.Result);Check.Equal(LocalRaidPhase.None,left.Raid!.Phase);
        Check.Equal(1,f.Raids.FindRaid(a)!.Members.Length);Check.True(f.Store.ReadCount>=10);
    }

    private static async Task DissolvedWaitingMember()
    {
        foreach(bool retireLeader in new[]{false,true})
        foreach(bool leaveReplay in new[]{false,true})
        {
            await using var f=new Fixture(throughExecutors:true);var a=await f.Player(1,101);var b=await f.Player(2,102);
            await a.Session.SubmitAsync(CreateRequest());
            await b.Session.SubmitAsync(new LocalRaidApplyCommand(a.Uid,0,0));
            await a.Session.SubmitAsync(new LocalRaidApproveCommand(b.Uid));
            await b.Session.SubmitAsync(new LocalRaidRefreshCommand());
            var account=b.Session.Snapshot.Get<LocalAccountSnapshot>()!;
            var waiting=b.Session.Snapshot.Get<LocalChannelState>()! with {Position=f.Catalog.Rules.WaitingPoint};
            await b.Session.SubmitAsync(new Seed(account,waiting));
            if(retireLeader)await f.Raids.RetireAsync(a);
            else await a.Session.SubmitAsync(new LocalRaidLeaveCommand(a.Uid));
            var cleared=(LocalRaidOutcome)(await b.Session.SubmitAsync(leaveReplay
                ?new LocalRaidLeaveCommand(b.Uid):new LocalRaidRefreshCommand())).Outcome!;
            Check.Equal(leaveReplay?LocalRaidStatus.LeaveReplay:LocalRaidStatus.List,cleared.Result);Check.Equal(LocalRaidPhase.None,cleared.Raid!.Phase);
            Check.True(cleared.Channel is not null,"Dissolved real member is stranded in the waiting area");
            Check.Equal(f.Catalog.Rules.RecruitingPoint,cleared.Channel!.Position);
            Check.Equal(f.Catalog.Rules.RecruitingPoint,b.Session.Snapshot.Get<LocalChannelState>()!.Position);
            Check.True(ReferenceEquals(account,b.Session.Snapshot.Get<LocalAccountSnapshot>()));
            Check.True(ReferenceEquals(account,f.Store.Accounts[b.OwnerGuid]));
            var replay=(LocalRaidOutcome)(await b.Session.SubmitAsync(new LocalRaidRefreshCommand())).Outcome!;
            Check.True(replay.Channel is null,"Repeated refresh must not repeat a scene transition");
        }
    }

    private static async Task AmbiguityAndCapacity()
    {
        await using(var f=new Fixture())
        {
            var a=await f.Player(1,101);var b=await f.Player(2,101);var c=await f.Player(3,103);
            await f.Raids.CreateAsync(a,CreateRequest());await f.Raids.CreateAsync(b,CreateRequest());var before=f.Raids.Snapshot;
            Check.Equal(LocalRaidRecruitStatus.Rejected,(await f.Raids.ApplyAsync(c,101,0,0)).Status);
            Check.True(ReferenceEquals(before,f.Raids.Snapshot));
        }
        await using(var f=new Fixture(maximumParticipants:2))
        {
            var a=await f.Player(1,101);var b=await f.Player(2,102);var c=await f.Player(3,103);
            await f.Raids.CreateAsync(a,CreateRequest());await f.Raids.CreateAsync(b,CreateRequest());
            Check.Equal(LocalRaidRecruitStatus.Rejected,(await f.Raids.CreateAsync(c,CreateRequest())).Status);
            Check.Equal(2,f.Raids.Snapshot.Memberships.Count);
        }
    }

    private static async Task ConcurrentCreators()
    {
        await using var f=new Fixture();var players=new List<LocalPlayerIdentity>();
        for(int n=1;n<=6;n++)players.Add(await f.Player(n,(ushort)(100+n)));
        var outcomes=await Task.WhenAll(players.Select(player=>f.Raids.CreateAsync(player,CreateRequest())));
        Check.True(outcomes.All(outcome=>outcome.Status==LocalRaidRecruitStatus.Created));
        Check.True(outcomes.Select(outcome=>outcome.Raid!.Index).Order().SequenceEqual(new ushort[]{1,2,3,4,5,6}));
        Check.Equal(6,f.Raids.Snapshot.Raids.Count);Check.Equal(6L,f.Raids.Snapshot.Version);
        Check.Equal(6,f.Raids.Directory(players[0]).Length);
    }

    private static async Task LeaderKickAndModify()
    {
        await using var f=new Fixture(throughExecutors:true);
        var leader=await f.Player(1,101);var b=await f.Player(2,102);var c=await f.Player(3,103);var d=await f.Player(4,104);
        await leader.Session.SubmitAsync(CreateRequest());
        foreach(var peer in new[]{b,c})
        {
            await peer.Session.SubmitAsync(new LocalRaidApplyCommand(leader.Uid,1,2));
            await leader.Session.SubmitAsync(new LocalRaidApproveCommand(peer.Uid));
        }
        await b.Session.SubmitAsync(new LocalRaidRefreshCommand());
        await c.Session.SubmitAsync(new LocalRaidRefreshCommand());
        await leader.Session.SubmitAsync(new LocalRaidManageCommand(2,b.Uid,11,true));
        await leader.Session.SubmitAsync(new LocalRaidManageCommand(2,c.Uid,12,true));
        await b.Session.SubmitAsync(new LocalRaidRefreshCommand());
        await c.Session.SubmitAsync(new LocalRaidRefreshCommand());
        await d.Session.SubmitAsync(new LocalRaidApplyCommand(leader.Uid,3,4));
        Check.Equal(1,f.Raids.Snapshot.Pending.Count);

        var beforeModify=f.Raids.Snapshot;
        foreach(var invalid in new SessionCommand[]
        {
            new LocalRaidModifyCommand(6,[78,69,87],5),
            new LocalRaidModifyCommand(3,[],5),
            new LocalRaidModifyCommand(3,[65,0],5),
            new LocalRaidModifyCommand(3,Enumerable.Repeat((byte)65,256).ToImmutableArray(),5),
            new LocalRaidModifyCommand(3,[78,69,87],0),
            new LocalRaidModifyCommand(3,[78,69,87],8),
            new LocalRaidWaitingCommand(0,3)
        })
        {
            var refused=(LocalRaidOutcome)(await leader.Session.SubmitAsync(invalid)).Outcome!;
            Check.Equal(LocalRaidStatus.Rejected,refused.Result);
        }
        Check.Equal(LocalRaidStatus.Rejected,((LocalRaidOutcome)(await b.Session.SubmitAsync(new LocalRaidModifyCommand(3,[78,69,87],5))).Outcome!).Result);
        Check.True(ReferenceEquals(beforeModify,f.Raids.Snapshot));

        var modified=(LocalRaidOutcome)(await leader.Session.SubmitAsync(new LocalRaidModifyCommand(3,[78,69,87],5))).Outcome!;
        Check.Equal(LocalRaidStatus.Modified,modified.Result);
        Check.Bytes([78,69,87],modified.Raid!.TitleBytes.ToArray());
        Check.Equal((byte)5,modified.Raid.RecruitRoles);
        Check.Equal(0,f.Raids.Snapshot.Pending.Count);
        var versionAfterModify=f.Raids.Snapshot;
        var modifyReplay=(LocalRaidOutcome)(await leader.Session.SubmitAsync(new LocalRaidModifyCommand(3,[78,69,87],5))).Outcome!;
        Check.Equal(LocalRaidStatus.ModifyReplay,modifyReplay.Result);
        Check.True(ReferenceEquals(versionAfterModify,f.Raids.Snapshot));

        var leaderAcc=leader.Session.Snapshot.Get<LocalAccountSnapshot>()!;
        var leaderWaiting=leader.Session.Snapshot.Get<LocalChannelState>()! with {Position=f.Catalog.Rules.WaitingPoint};
        await leader.Session.SubmitAsync(new Seed(leaderAcc,leaderWaiting));
        var bAcc=b.Session.Snapshot.Get<LocalAccountSnapshot>()!;
        var bWaiting=b.Session.Snapshot.Get<LocalChannelState>()! with {Position=f.Catalog.Rules.WaitingPoint};
        await b.Session.SubmitAsync(new Seed(bAcc,bWaiting));
        await d.Session.SubmitAsync(new LocalRaidApplyCommand(leader.Uid,5,6));

        var beforeKick=f.Raids.Snapshot;
        Check.Equal(LocalRaidStatus.Rejected,((LocalRaidOutcome)(await b.Session.SubmitAsync(new LocalRaidLeaveCommand(c.Uid))).Outcome!).Result);
        Check.Equal(LocalRaidStatus.Rejected,((LocalRaidOutcome)(await leader.Session.SubmitAsync(new LocalRaidLeaveCommand(d.Uid))).Outcome!).Result);
        Check.Equal(LocalRaidStatus.Rejected,((LocalRaidOutcome)(await leader.Session.SubmitAsync(new LocalRaidLeaveCommand(0))).Outcome!).Result);
        Check.True(ReferenceEquals(beforeKick,f.Raids.Snapshot));

        var kicked=(LocalRaidOutcome)(await leader.Session.SubmitAsync(new LocalRaidLeaveCommand(b.Uid))).Outcome!;
        Check.Equal(LocalRaidStatus.Left,kicked.Result);
        Check.Equal(LocalRaidPhase.Recruiting,kicked.Raid!.Phase);
        Check.True(kicked.Channel is null,"Kick by waiting leader must not send the leader back to recruiting");
        Check.Equal(f.Catalog.Rules.WaitingPoint,leader.Session.Snapshot.Get<LocalChannelState>()!.Position);
        Check.True(!f.Raids.Snapshot.Memberships.ContainsKey(b.Account));
        Check.Equal(0,f.Raids.Snapshot.Pending.Count);
        Check.True(f.Raids.FindRaid(leader)!.Members.Select(m=>m.Identity).SequenceEqual([leader,c]));
        Check.Equal(0,f.Raids.Snapshot.Parties.Count);
        Check.Equal((byte)1,f.Raids.FindRaid(leader)!.Members.Single(m=>m.Identity==c).GroupNumber);

        var bRefreshed=(LocalRaidOutcome)(await b.Session.SubmitAsync(new LocalRaidRefreshCommand())).Outcome!;
        Check.Equal(LocalRaidStatus.List,bRefreshed.Result);
        Check.Equal(LocalRaidPhase.None,bRefreshed.Raid!.Phase);
        Check.Equal(f.Catalog.Rules.RecruitingPoint,bRefreshed.Channel!.Position);
        Check.True(b.Session.Snapshot.Get<LocalRaidSubpartyState>() is not {Active:true});
    }

    private static async Task Cancellation()
    {
        var f=new Fixture();var a=await f.Player(1,101);
        using var canceled=new CancellationTokenSource();canceled.Cancel();var before=f.Raids.Snapshot;
        await Check.ThrowsAsync<OperationCanceledException>(()=>f.Raids.CreateAsync(a,CreateRequest(),canceled.Token));
        Check.True(ReferenceEquals(before,f.Raids.Snapshot));
        await f.DisposeAsync();await f.DisposeAsync();
        Check.True(f.Raids.Completion.IsCompleted);Check.True(a.Session.Completion.IsCompleted);
        await Check.ThrowsAsync<OperationCanceledException>(()=>f.Raids.ListAsync(a));
    }

    private sealed class Catalog:ILocalRaidLobbyCatalog
    {
        public LocalRaidLobbyDefinition Rules=new(3,50,95,8935,new(59,1,820,200,5),new(59,2,900,260,5),767,768,1,4,false,false,new('A',64));
        public ImmutableArray<LocalRaidLobbyDefinition> Lobbies=>[Rules];
        public LocalRaidLobbyDefinition? Get(byte type)=>type==Rules.RaidType?Rules:null;
    }
    private sealed class Participants:ILocalRaidParticipants
    {
        public Dictionary<GameSession,LocalPlayerIdentity> Players {get;}=[];
        public bool TryGetIdentity(GameSession session,out LocalPlayerIdentity identity)=>Players.TryGetValue(session,out identity!);
        public bool TryGetIdentity(Guid sessionId,out LocalPlayerIdentity identity)
        {identity=Players.Values.SingleOrDefault(player=>player.Session.Id==sessionId)!;return identity is not null;}
        public bool IsCurrent(LocalPlayerIdentity identity)=>Players.TryGetValue(identity.Session,out var current)&&current==identity;
        public bool TryFindUid(ushort uid,int channelId,out LocalPlayerIdentity identity)
        {
            var matches=Players.Values.Where(player=>player.Uid==uid&&player.ChannelId==channelId).Take(2).ToArray();
            if(matches.Length==1){identity=matches[0];return true;}
            identity=null!;return false;
        }
    }

    private static async Task LeaderInvitation()
    {
        await using var f=new Fixture();
        var leader=await f.Player(1,101);var invitee=await f.Player(2,102);var stranger=await f.Player(3,103);
        var made=await f.Raids.CreateAsync(leader,CreateRequest());
        Check.Equal(LocalRaidRecruitStatus.Created,made.Status);

        var invited=await f.Raids.ApplyAsync(leader,invitee.Uid,0x11223344,0x5566);
        Check.Equal(LocalRaidRecruitStatus.Applied,invited.Status);Check.True(invited.Changed);
        Check.True(invited.Pending!.IsInvite);Check.Equal(invitee,invited.Pending.Applicant);Check.Equal(leader,invited.Pending.Leader);
        Check.Equal(invitee,invited.Recipients.Single());

        var replay=await f.Raids.ApplyAsync(leader,invitee.Uid,0x11223344,0x5566);
        Check.Equal(LocalRaidRecruitStatus.ApplyReplay,replay.Status);Check.True(!replay.Changed);
        Check.Equal(invited.Pending.RequestId,replay.Pending!.RequestId);

        // Leader cannot unilaterally force-approve their own outgoing invitation, nor can a bystander accept it.
        Check.Equal(LocalRaidRecruitStatus.Rejected,(await f.Raids.ApproveAsync(leader,invitee.Uid)).Status);
        Check.Equal(LocalRaidRecruitStatus.Rejected,(await f.Raids.ApproveAsync(stranger,leader.Uid)).Status);

        var accepted=await f.Raids.ApproveAsync(invitee,leader.Uid);
        Check.Equal(LocalRaidRecruitStatus.Approved,accepted.Status);Check.True(accepted.Changed);
        Check.Equal(2,accepted.Raid!.Members.Length);Check.Equal(made.Raid!.RaidId,f.Raids.FindRaid(invitee)!.RaidId);
        Check.Equal(0,f.Raids.Snapshot.Pending.Count);

        var acceptReplay=await f.Raids.ApproveAsync(invitee,leader.Uid);
        Check.Equal(LocalRaidRecruitStatus.ApprovalReplay,acceptReplay.Status);Check.True(!acceptReplay.Changed);

        // Non-leader member cannot invite, and leader cannot invite someone already in a raid.
        Check.Equal(LocalRaidRecruitStatus.Rejected,(await f.Raids.ApplyAsync(invitee,stranger.Uid,0,0)).Status);
        Check.Equal(LocalRaidRecruitStatus.Rejected,(await f.Raids.ApplyAsync(leader,invitee.Uid,0,0)).Status);

        // Guide mode leader cannot invite extra players.
        f.Catalog.Rules=f.Catalog.Rules with {HasSingleCost=true,SingleEntryCosts=[new(10309342,1)]};
        var guideLeader=await f.Player(4,104);
        Check.Equal(LocalRaidRecruitStatus.Created,(await f.Raids.CreateAsync(guideLeader,new(3,[71,85,73,68,69],1,0,0,7))).Status);
        Check.Equal(LocalRaidRecruitStatus.Rejected,(await f.Raids.ApplyAsync(guideLeader,stranger.Uid,0,0)).Status);
    }
    private sealed record Seed(LocalAccountSnapshot Account,LocalChannelState Channel):SessionCommand;
    private sealed record Seeded(Seed Seed):IModuleOutcome
    {
        public string Status=>"Seeded";
        public ImmutableArray<IModuleState> StateChanges=>[Seed.Account,Seed.Channel];
    }
    private sealed class SeedExecutor:ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {token.ThrowIfCancellationRequested();return command is Seed seed?ValueTask.FromResult(new CommandEffect("Seed",new Seeded(seed))):throw new NotSupportedException();}
    }
    private sealed class Fixture:IAsyncDisposable
    {
        public readonly Catalog Catalog=new();public readonly Participants Participants=new();
        public readonly LocalRaidRecruiting Raids;
        public readonly LeaseReader Store=new();
        private readonly bool _throughExecutors;
        private readonly List<GameSession> _owners=[];
        public Fixture(bool throughExecutors=false,int maximumParticipants=16)
        {_throughExecutors=throughExecutors;Raids=new(Catalog,Participants,maximumParticipants,8);}
        public async Task<LocalPlayerIdentity> Player(int accountNumber,ushort uid,int channelId=50,LocalChannelKind kind=LocalChannelKind.Prey)
        {
            ICommandExecutor seed=new SeedExecutor();
            var session=new GameSession(8,_throughExecutors?new LocalRaidExecutor(Store,Catalog,seed,null,Raids):seed);_owners.Add(session);
            var stats=new LocalCharacterStats(ImmutableDictionary<string,long>.Empty);
            var character=new LocalCharacter(uid,0,"PLAYER"+accountNumber,2,100,0,0,stats,59,1,820,200,5,0,new('A',64))
                {Gameplay=new([],new(0,0,0,1,156,156,0,100,100),LocalQuestState.Empty with {Cleared=LocalQuestState.Empty.Cleared.Add(Catalog.Rules.RequiredQuest,1)},true)};
            var account=new LocalAccountSnapshot("cloud:"+accountNumber,session.Id,1,LocalEntryPhase.TownReady,[character],character);
            Store.Accounts[session.Id]=account;
            var channel=new LocalChannelState(kind,true,Catalog.Rules.RecruitingPoint){SelectionGeneration=1};
            await session.SubmitAsync(new Seed(account,channel));
            var identity=new LocalPlayerIdentity(session,account.Account,session.Id,1,uid,1,channelId,LocalRaidLobbyRules.ChannelType(kind),1);
            Participants.Players.Add(session,identity);return identity;
        }
        public async Task<LocalPlayerIdentity> Change(LocalPlayerIdentity old,long? epoch=null,long? selection=null,long? binding=null,uint? hp=null,
            string? name=null,long? revision=null)
        {
            var snapshot=old.Session.Snapshot;var account=snapshot.Get<LocalAccountSnapshot>()!;var channel=snapshot.Get<LocalChannelState>()!;
            var character=account.Selected!;
            character=character with {Name=name??character.Name,Revision=revision??character.Revision};
            if(hp is {} nextHp)character=character with {Gameplay=character.Gameplay with {Progression=character.Gameplay.Progression with {Hp=nextHp}}};
            account=account with {Epoch=epoch??account.Epoch,Selected=character,Characters=[character]};
            channel=channel with {SelectionGeneration=selection??channel.SelectionGeneration};
            Store.Accounts[old.OwnerGuid]=account;
            await old.Session.SubmitAsync(new Seed(account,channel));
            var next=old with {Epoch=account.Epoch,SelectionGeneration=channel.SelectionGeneration,BindingGeneration=binding??old.BindingGeneration};
            Participants.Players[old.Session]=next;return next;
        }
        public async ValueTask DisposeAsync(){await Raids.DisposeAsync();foreach(var owner in _owners)await owner.DisposeAsync();}
    }
    private sealed class LeaseReader:ILocalEntryStore
    {
        public Dictionary<Guid,LocalAccountSnapshot> Accounts=[];public int ReadCount;
        public Task InitializeLocalEntryAsync(CancellationToken token)=>Task.CompletedTask;
        public Task<LocalAccountSnapshot> ReadLocalEntryAsync(Guid owner,long epoch,CancellationToken token)
        {token.ThrowIfCancellationRequested();ReadCount++;var account=Accounts[owner];if(account.Epoch!=epoch)throw new LocalEntryLeaseException();return Task.FromResult(account);}
        public ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid owner,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareCreateAsync(LocalAccountSnapshot expected,string name,LocalCharacterTemplate template,uint created,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareSaveAsync(LocalAccountSnapshot expected,LocalAccountSnapshot next,bool releaseOwner,CancellationToken token)=>throw new NotSupportedException();
        public Task ReleaseOwnerAsync(Guid owner,CancellationToken token)=>Task.CompletedTask;
    }
}
