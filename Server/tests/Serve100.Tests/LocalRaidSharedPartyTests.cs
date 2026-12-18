using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class LocalRaidSharedPartyTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Prey ship side parties use arrival order capacity departures and independent formations",LocalRaidPhase2RuntimeTests.PreySideParties);
        yield return("Prey minimap publishes member seats and locations",LocalRaidPhase2RuntimeTests.PreyMemberMap);
        yield return("Shared parties actual four account executor group assignments",FourExecutors);
        yield return("Shared parties reject fifth raw UID truncation cross raid and nonleader",Guards);
        yield return("Shared parties channel unique high water indices are independent and never reused",Indices);
        yield return("Shared parties moves replays and Prey slots preserve actual party and survivor slots",StableSlots);
        yield return("Shared parties native automatic C12 and C11 only confirm exact waiting facts",Automatic);
        yield return("Shared parties C13 leaves only caller and preserves raid membership and surviving party",PartyLeave);
        yield return("Shared parties raid departure retirement and old binding preserve survivors atomically",Departure);
        yield return("Shared parties display refresh preserves groups slots and party identity",Display);
        yield return("Shared parties actual executor durable lease fences every new dispatch",Leases);
        yield return("Shared parties prepared publication rejects malformed structure and survivor transition",PublicationGuard);
        yield return("Shared parties C13 eligibility source and missing identity reject with typed outcomes",TypedLeaveRejects);
        yield return("Shared parties wrapper preserves ordinary and Oculus C13 behavior",CompatibleLeave);
    }
    private static async Task FourExecutors()
    {
        await using var f=new Fixture();var players=new List<LocalPlayerIdentity>();
        for(int n=1;n<=4;n++)players.Add(await f.Player(n));
        await f.Join(players);
        foreach(var player in players)
        {
            var result=(LocalRaidOutcome)(await players[0].Session.SubmitAsync(new LocalRaidManageCommand(0,player.Uid,1,true))).Outcome!;
            Check.Equal(LocalRaidStatus.GroupChanged,result.Result);
        }
        Check.Equal(4,f.Raids.FindRaid(players[0])!.Members.Count(member=>member.GroupNumber==1));
        var party=f.Raids.Snapshot.Parties.Values.Single();Check.Equal(4,party.Members.Length);
        var beforeRead=f.Raids.Snapshot;
        foreach(var player in players)Check.True(ReferenceEquals(party,f.Raids.FindParty(player)));
        Check.True(ReferenceEquals(beforeRead,f.Raids.Snapshot));
        Check.True(party.Members.Select(member=>member.Identity).ToHashSet().SetEquals(players));
        Check.True(party.Members.Select(member=>member.Slot).SequenceEqual(new byte[]{0,1,2,3}));
        Check.Equal(players[0],party.Leader);
        foreach(var player in players)
        {
            var refresh=(LocalRaidOutcome)(await player.Session.SubmitAsync(new LocalRaidRefreshCommand())).Outcome!;
            Check.Equal(party.PartyId,refresh.Party!.PartyId);Check.Equal(party.Index,refresh.Party.Index);
            Check.Equal(party.Version,refresh.Party.SharedVersion);Check.Equal(4,refresh.Party.Members.Length);
            Check.True(refresh.Party.Current(refresh.Account,player.Session.Snapshot.Get<LocalChannelState>(),refresh.Raid));
        }
    }
    private static async Task<LocalPlayerIdentity[]> Roster(Fixture f,int count,int first=1)
    {
        var players=new List<LocalPlayerIdentity>();for(int n=first;n<first+count;n++)players.Add(await f.Player(n));
        await f.Join(players);return players.ToArray();
    }
    private static Task<LocalRaidRecruitingOutcome> Assign(Fixture f,LocalPlayerIdentity leader,LocalPlayerIdentity target,uint value)
        =>f.Raids.ManageAsync(leader,new(f.Catalog.Rules.RaidType==3?2U:0U,target.Uid,value,true));
    private static async Task Guards()
    {
        await using var f=new Fixture();var players=await Roster(f,5);var outsider=await f.Player(6);await f.Join([outsider]);
        foreach(var player in players.Take(4))Check.Equal(LocalRaidRecruitStatus.GroupChanged,(await Assign(f,players[0],player,1)).Status);
        var before=f.Raids.Snapshot;
        foreach(var command in new[]{new LocalRaidManageCommand(0,players[4].Uid,1,true),
            new(0,0x10000U+players[1].Uid,2,true),new(0,outsider.Uid,1,true),new(0,0,1,true),
            new(0,players[0].Uid,9,true),new(1,players[0].Uid,1,true),new(0,players[0].Uid,1,false)})
            Check.Equal(LocalRaidRecruitStatus.Rejected,(await f.Raids.ManageAsync(players[0],command)).Status);
        Check.Equal(LocalRaidRecruitStatus.Rejected,(await Assign(f,players[1],players[1],2)).Status);
        Check.True(ReferenceEquals(before,f.Raids.Snapshot));Check.Equal(5,f.Raids.FindRaid(players[0])!.Members.Length);
        Check.Equal(LocalRaidRecruitStatus.GroupChanged,(await Assign(f,players[0],players[4],8)).Status);
        Check.Equal((byte)8,f.Raids.FindRaid(players[4])!.Members.Single(member=>member.Identity==players[4]).GroupNumber);
        f.Catalog.Rules=f.Catalog.Rules with {SourceHash=new('B',64)};
        Check.Equal(LocalRaidRecruitStatus.Rejected,(await Assign(f,players[0],players[4],2)).Status);
    }
    private static async Task Indices()
    {
        await using var f=new Fixture();var a=await f.Player(1);var b=await f.Player(2);var c=await f.Player(3,68);
        foreach(var player in new[]{a,b,c}){await f.Join([player]);await Assign(f,player,player,1);}
        var pa=f.Raids.ProjectParty(a)!;var pb=f.Raids.ProjectParty(b)!;var pc=f.Raids.ProjectParty(c)!;
        Check.Equal((ushort)1,pa.Index);Check.Equal((ushort)2,pb.Index);Check.Equal((ushort)1,pc.Index);
        Check.True(pa.PartyId!=pb.PartyId);Check.Equal((ushort)2,f.Raids.Snapshot.ChannelPartyIndices[67]);
        await Assign(f,a,a,0);Check.True(f.Raids.ProjectParty(a) is null);await Assign(f,a,a,1);
        Check.Equal((ushort)3,f.Raids.ProjectParty(a)!.Index);Check.True(pa.PartyId!=f.Raids.ProjectParty(a)!.PartyId);
        Check.Equal((ushort)1,f.Raids.FindRaid(a)!.Index);Check.Equal((ushort)2,f.Raids.Snapshot.ChannelIndices[67]);
    }
    private static async Task StableSlots()
    {
        await using(var f=new Fixture())
        {
            var p=await Roster(f,4);foreach(var player in p)await Assign(f,p[0],player,1);
            var original=f.Raids.Snapshot.Parties.Values.Single();var before=f.Raids.Snapshot;
            var replay=await Assign(f,p[0],p[2],1);Check.Equal(LocalRaidRecruitStatus.GroupReplay,replay.Status);
            Check.True(ReferenceEquals(before,f.Raids.Snapshot));Check.Equal(original.PartyId,replay.Parties.Single().PartyId);
            var moved=await Assign(f,p[0],p[1],2);var survivor=moved.Parties.Single(party=>party.PartyId==original.PartyId);
            Check.Equal(2,moved.Parties.Length);Check.Equal(original.PartyId,survivor.PartyId);Check.Equal(original.Index,survivor.Index);
            Check.True(survivor.Members.Select(member=>member.Slot).SequenceEqual(new byte[]{0,2,3}));
            Check.Equal(original.PartyId,moved.PreviousParties.Single().PartyId);Check.Equal(moved.Version,survivor.Version);
            Check.Equal(4,moved.Raid!.Members.Length);Check.Equal((byte)2,moved.Raid.Members.Single(member=>member.Identity==p[1]).GroupNumber);
            await Assign(f,p[0],p[1],1);var restored=f.Raids.ProjectParty(p[1])!;
            Check.Equal(original.PartyId,restored.PartyId);Check.Equal((byte)1,restored.Members.Single(member=>member.Identity==p[1]).Slot);
            Check.Equal(1,f.Raids.Snapshot.Parties.Count);
        }
        await using(var f=new Fixture(3))
        {
            var p=await Roster(f,3);await Assign(f,p[0],p[0],13);await Assign(f,p[0],p[1],11);
            Check.True(f.Raids.Snapshot.Parties.IsEmpty);
            var before=f.Raids.Snapshot;Check.Equal(LocalRaidRecruitStatus.Rejected,(await Assign(f,p[0],p[2],11)).Status);
            Check.True(ReferenceEquals(before,f.Raids.Snapshot));
            await Assign(f,p[0],p[2],14);await Assign(f,p[0],p[1],12);
            Check.True(f.Raids.Snapshot.Parties.IsEmpty);
            Check.True(f.Raids.FindRaid(p[0])!.Members.Select(row=>row.PreySlotCode).SequenceEqual(new byte[]{13,12,14}));
        }
    }
    private static LocalRaidPartyCreateCommand AutoCreate(byte group=1)=>new(0,0,System.Text.Encoding.ASCII.GetBytes("Party : "+group).ToImmutableArray(),4,uint.MaxValue,5,0,0,0,0,7,true);
    private static async Task Automatic()
    {
        await using var f=new Fixture();var p=await Roster(f,3);await Assign(f,p[0],p[0],1);
        Check.Equal(LocalRaidRecruitStatus.Rejected,(await f.Raids.CreatePartyAsync(p[0],AutoCreate())).Status);
        p[0]=await f.Change(p[0],waiting:true);var before=f.Raids.Snapshot;var party=f.Raids.ProjectParty(p[0])!;
        for(int n=0;n<3;n++)
        {
            var result=(LocalRaidOutcome)(await p[0].Session.SubmitAsync(AutoCreate())).Outcome!;
            Check.Equal(LocalRaidStatus.PartyReplay,result.Result);Check.Equal(party.PartyId,result.Party!.PartyId);
            Check.Equal(party.SharedVersion,result.Party.SharedVersion);
        }
        Check.True(ReferenceEquals(before,f.Raids.Snapshot));
        foreach(var invalid in new[]{AutoCreate() with {Dungeon=0},AutoCreate() with {OptionsRaw=0},AutoCreate() with {DetailRaw6=1},
            AutoCreate() with {TitleStyle=1},AutoCreate() with {TitleBytes=[65]},AutoCreate() with {Capacity=1}})
            Check.Equal(LocalRaidRecruitStatus.Rejected,(await f.Raids.CreatePartyAsync(p[0],invalid)).Status);
        await Assign(f,p[0],p[2],1);await Assign(f,p[0],p[1],1);
        p[1]=await f.Change(p[1],waiting:true);p[2]=await f.Change(p[2],waiting:true);
        before=f.Raids.Snapshot;var own=f.Raids.ProjectParty(p[1])!;
        Check.Equal((byte)2,own.Members.Single(member=>member.Identity==p[1]).Slot);
        Check.Equal(LocalRaidRecruitStatus.Rejected,(await f.Raids.CreatePartyAsync(p[0],AutoCreate())).Status);
        Check.Equal(LocalRaidRecruitStatus.Rejected,(await f.Raids.AutoConfirmAsync(p[0],new(p[0].Uid))).Status);
        Check.Equal(LocalRaidRecruitStatus.Rejected,(await f.Raids.AutoConfirmAsync(p[1],new(p[2].Uid))).Status);
        for(int n=0;n<3;n++)
        {
            var result=(LocalRaidOutcome)(await p[1].Session.SubmitAsync(new LocalRaidPartyAutoConfirmCommand(p[0].Uid))).Outcome!;
            Check.Equal(LocalRaidStatus.PartyReplay,result.Result);Check.Equal(LocalRaidRecruitStatus.PartyConfirmed,result.Recruiting!.Status);
            Check.Equal(own.PartyId,result.Party!.PartyId);Check.Equal(3,result.Party.Members.Length);
        }
        Check.True(ReferenceEquals(before,f.Raids.Snapshot));
        await Assign(f,p[0],p[0],0); // first roster member now p1, despite its physical slot2.
        var fact=f.Raids.Snapshot.Parties.Values.Single();Check.Equal(p[1],fact.Leader);
        Check.Equal(LocalRaidRecruitStatus.PartyConfirmed,(await f.Raids.AutoConfirmAsync(p[2],new(p[1].Uid))).Status);
        Check.Equal((byte)1,fact.Members.Single(member=>member.Identity==p[2]).Slot);
        Check.Equal((byte)2,fact.Members.Single(member=>member.Identity==p[1]).Slot);
        await using var prey=new Fixture(3);var q=await Roster(prey,1);await Assign(prey,q[0],q[0],11);q[0]=await prey.Change(q[0],waiting:true);
        Check.Equal(LocalRaidRecruitStatus.Rejected,(await prey.Raids.CreatePartyAsync(q[0],AutoCreate())).Status);
        Check.Equal(LocalRaidRecruitStatus.Rejected,(await prey.Raids.AutoConfirmAsync(q[0],new(q[0].Uid))).Status);
    }
    private static async Task PartyLeave()
    {
        await using var f=new Fixture();var p=await Roster(f,3);foreach(var player in p)await Assign(f,p[0],player,1);
        var old=f.Raids.Snapshot.Parties.Values.Single();var before=f.Raids.Snapshot;
        var rejected=(LocalPartyLeaveOutcome)(await p[1].Session.SubmitAsync(new LocalPartyLeaveCommand(1))).Outcome!;
        Check.True(!rejected.Accepted);Check.True(ReferenceEquals(before,f.Raids.Snapshot));
        var leave=(LocalPartyLeaveOutcome)(await p[1].Session.SubmitAsync(new LocalPartyLeaveCommand(0))).Outcome!;
        Check.True(leave.Accepted);Check.Equal(old.Index,leave.PartyIndex!.Value);Check.True(leave.Recruiting is {Changed:true});
        var party=leave.Recruiting!.Parties.Single();Check.Equal(old.PartyId,party.PartyId);Check.Equal(2,party.Members.Length);
        Check.True(party.Members.Select(member=>member.Slot).SequenceEqual(new byte[]{0,2}));
        Check.Equal(3,leave.Raid!.Members.Length);Check.Equal((byte)0,leave.Raid.GroupNumber);
        Check.Equal(3,f.Raids.Snapshot.Memberships.Count);Check.True(f.Raids.ProjectParty(p[1]) is null);
        var replay=(LocalPartyLeaveOutcome)(await p[1].Session.SubmitAsync(new LocalPartyLeaveCommand(0))).Outcome!;
        Check.True(replay.Accepted);Check.True(!replay.Recruiting!.Changed);Check.True(replay.PartyIndex is null);
        await p[0].Session.SubmitAsync(new LocalPartyLeaveCommand(0));party=f.Raids.Snapshot.Parties.Values.Single();
        Check.Equal(p[2],party.Leader);Check.Equal((byte)2,party.Members.Single().Slot);Check.Equal(old.PartyId,party.PartyId);
        await p[2].Session.SubmitAsync(new LocalPartyLeaveCommand(0));Check.Equal(0,f.Raids.Snapshot.Parties.Count);
        Check.Equal(3,f.Raids.FindRaid(p[0])!.Members.Length);Check.Equal(old.Index,f.Raids.Snapshot.ChannelPartyIndices[67]);
    }
    private static async Task Departure()
    {
        await using var f=new Fixture();var p=await Roster(f,3);foreach(var player in p)await Assign(f,p[0],player,1);
        var oldParty=f.Raids.Snapshot.Parties.Values.Single();var oldIdentity=p[1];
        f.Participants.Players.Remove(p[1].Session);var removed=await f.Raids.RetireAsync(p[1]);
        Check.Equal(2,removed.Raid!.Members.Length);Check.Equal(oldParty.PartyId,removed.Parties.Single().PartyId);
        Check.True(removed.Parties.Single().Members.Select(member=>member.Slot).SequenceEqual(new byte[]{0,2}));
        Check.True(!f.Raids.Snapshot.Memberships.ContainsKey(oldIdentity.Account));
        p[1]=await f.Change(oldIdentity,epoch:2,binding:2);
        await p[1].Session.SubmitAsync(new LocalRaidApplyCommand(p[0].Uid,0,0));
        await p[0].Session.SubmitAsync(new LocalRaidApproveCommand(p[1].Uid));await Assign(f,p[0],p[1],1);
        var before=f.Raids.Snapshot;var replay=await f.Raids.RetireAsync(oldIdentity);
        Check.Equal(LocalRaidRecruitStatus.RetireReplay,replay.Status);Check.True(ReferenceEquals(before,f.Raids.Snapshot));
        Check.Equal(LocalRaidRecruitStatus.Rejected,(await f.Raids.ManageAsync(oldIdentity,new(0,p[1].Uid,0,true))).Status);
        Check.Equal(LocalRaidRecruitStatus.Rejected,(await f.Raids.LeavePartyAsync(oldIdentity,new(0))).Status);
        await p[2].Session.SubmitAsync(new LocalRaidLeaveCommand(p[2].Uid));
        Check.Equal(2,f.Raids.Snapshot.Memberships.Count);Check.Equal(2,f.Raids.Snapshot.Parties.Values.Single().Members.Length);
        f.Participants.Players.Remove(p[0].Session);var dissolved=await f.Raids.RetireAsync(p[0]);
        Check.Equal(0,f.Raids.Snapshot.Parties.Count);Check.Equal(0,f.Raids.Snapshot.Memberships.Count);
        Check.Equal(oldParty.PartyId,dissolved.PreviousParties.Single().PartyId);
    }
    private static async Task Display()
    {
        await using var f=new Fixture();var p=await Roster(f,3);foreach(var player in p)await Assign(f,p[0],player,1);
        var party=f.Raids.Snapshot.Parties.Values.Single();await f.Change(p[1],name:"UPDATED",revision:1);
        Check.True(f.Raids.ProjectParty(p[1]) is null);var refreshed=await f.Raids.ListAsync(p[0]);
        var projected=f.Raids.ProjectParty(p[1],refreshed)!;
        Check.Equal(party.PartyId,projected.PartyId);Check.Equal(party.Index,projected.Index);Check.Equal(party.Version,projected.SharedVersion);
        Check.True(projected.Members.SequenceEqual(party.Members));Check.Equal(0,refreshed.PreviousParties.Length);
        Check.True(refreshed.Raid!.Members.All(member=>member.GroupNumber==1));
        Check.Equal("UPDATED",refreshed.Raid.Members.Single(member=>member.Identity==p[1]).Name);
        Check.Equal(LocalRaidRecruitStatus.GroupReplay,(await Assign(f,p[0],p[1],1)).Status);
    }
    private static async Task Leases()
    {
        await using var f=new Fixture();var p=await Roster(f,2);await Assign(f,p[0],p[0],1);await Assign(f,p[0],p[1],1);
        var before=f.Raids.Snapshot;var account=f.Store.Accounts[p[1].OwnerGuid];
        f.Store.Accounts[p[1].OwnerGuid]=account with {Selected=account.Selected! with {Revision=1}};
        foreach(var command in new SessionCommand[]{new LocalRaidManageCommand(0,p[1].Uid,2,true),AutoCreate(),
            new LocalRaidPartyAutoConfirmCommand(p[0].Uid),new LocalPartyLeaveCommand(0)})
            await Check.ThrowsAsync<LocalEntryLeaseException>(()=>p[1].Session.SubmitAsync(command));
        Check.True(ReferenceEquals(before,f.Raids.Snapshot));f.Store.Accounts[p[1].OwnerGuid]=account;
        var old=p[1];p[1]=await f.Change(p[1],epoch:2,binding:2);
        Check.Equal(LocalRaidRecruitStatus.Rejected,(await f.Raids.AutoConfirmAsync(old,new(p[0].Uid))).Status);
        Check.Equal(LocalRaidRecruitStatus.Rejected,(await f.Raids.CreatePartyAsync(old,AutoCreate())).Status);
    }
    private sealed record InjectPublication:SessionCommand;
    private sealed record SeedShared(LocalRaidRecruitingState State):SessionCommand;
    private sealed record SharedSeeded(LocalRaidRecruitingState State):IModuleOutcome
    {
        public string Status=>"Seeded";public ImmutableArray<IModuleState> StateChanges=>[State];
    }
    private sealed class InjectExecutor(CommandEffect effect):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>ValueTask.FromResult(command is SeedShared seed?new CommandEffect("Seed",new SharedSeeded(seed.State)):effect);
    }
    private static CommandEffect Publication(LocalRaidRecruiting owner,LocalRaidRecruitingState before,LocalRaidRecruitingState next,LocalPlayerIdentity observer)
    {
        // Invoke the actual effect factory, including its prepared commit predicate, without a production injection API.
        var method=typeof(LocalRaidRecruiting).GetMethod("Effect",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!;
        var values=method.GetParameters().Select(parameter=>parameter.ParameterType.IsValueType?Activator.CreateInstance(parameter.ParameterType):null).ToArray();
        values[0]=before;values[1]=next;values[2]=LocalRaidRecruitStatus.GroupChanged;values[3]=observer;
        return (CommandEffect)method.Invoke(owner,values)!;
    }
    private static async Task PublicationGuard()
    {
        await using var f=new Fixture();var p=await Roster(f,3);foreach(var player in p)await Assign(f,p[0],player,1);
        var observer=await f.Player(10);var before=f.Raids.Snapshot;var party=before.Parties.Values.Single();var raid=before.Raids.Values.Single();
        var valid=before with {Version=before.Version+1};
        var malformed=new List<LocalRaidRecruitingState>
        {
            valid with {Parties=valid.Parties.Clear()},
            valid with {ChannelPartyIndices=valid.ChannelPartyIndices.SetItem(party.ChannelId,0)},
            valid with {Parties=valid.Parties.SetItem(party.PartyId,party with {SourceHash=new('B',64)})},
            valid with {Parties=valid.Parties.SetItem(party.PartyId,party with {Members=party.Members.SetItem(1,party.Members[1] with {Slot=0})})},
            valid with {Parties=valid.Parties.SetItem(party.PartyId,party with {Leader=p[2]})},
            valid with {Parties=valid.Parties.Remove(party.PartyId).Add(Guid.NewGuid(),party)},
            valid with {Parties=valid.Parties.SetItem(party.PartyId,party with {Index=2}),ChannelPartyIndices=valid.ChannelPartyIndices.SetItem(party.ChannelId,2)},
            valid with {Parties=valid.Parties.SetItem(party.PartyId,party with {Members=party.Members.Select(member=>member with {Slot=(byte)(3-member.Slot)}).ToImmutableArray(),Version=valid.Version})},
            valid with {Raids=valid.Raids.SetItem(raid.RaidId,raid with {Members=raid.Members.SetItem(1,raid.Members[1] with {GroupNumber=2})})},
            valid with {Parties=valid.Parties.SetItem(party.PartyId,party with {Version=valid.Version})}
        };
        var replacement=party with {PartyId=Guid.NewGuid(),Index=2,Version=valid.Version};
        malformed.Add(valid with {Parties=valid.Parties.Remove(party.PartyId).Add(replacement.PartyId,replacement),
            ChannelPartyIndices=valid.ChannelPartyIndices.SetItem(party.ChannelId,2)});
        var duplicate=party with {PartyId=Guid.NewGuid(),Index=2,Version=valid.Version};
        malformed.Add(valid with {Parties=valid.Parties.Add(duplicate.PartyId,duplicate),ChannelPartyIndices=valid.ChannelPartyIndices.SetItem(party.ChannelId,2)});
        malformed.Add(valid with {Parties=valid.Parties.Add(duplicate.PartyId,duplicate with {Index=party.Index})});
        malformed.Add(valid with {Parties=valid.Parties.SetItem(party.PartyId,party with {Members=party.Members.RemoveAt(1)})});
        malformed.Add(valid with {Parties=valid.Parties.SetItem(party.PartyId,party with {ChannelId=999})});
        malformed.Add(valid with {Raids=valid.Raids.SetItem(raid.RaidId,raid with {Members=raid.Members.Select(member=>member with {GroupNumber=9}).ToImmutableArray()}),
            Parties=valid.Parties.SetItem(party.PartyId,party with {GroupNumber=9,TitleBytes=System.Text.Encoding.ASCII.GetBytes("Party : 9").ToImmutableArray()})});
        foreach(var candidate in malformed)
        {
            await using var owner=new GameSession(8,new InjectExecutor(Publication(f.Raids,before,candidate,observer)));
            await owner.SubmitAsync(new SeedShared(before));
            var rejected=await owner.SubmitAsync(new InjectPublication());
            Check.Equal("Rejected",rejected.Status);Check.True(ReferenceEquals(before,owner.Snapshot.Get<LocalRaidRecruitingState>()));
        }
        // Structural validation must not require the disconnected identity to qualify during an exact retirement.
        f.Participants.Players.Remove(p[1].Session);var retired=await f.Raids.RetireAsync(p[1]);
        Check.Equal(LocalRaidRecruitStatus.Retired,retired.Status);Check.Equal(2,retired.Parties.Single().Members.Length);
        await using var prey=new Fixture(3);var q=await Roster(prey,2);await Assign(prey,q[0],q[0],11);await Assign(prey,q[0],q[1],12);
        var preyBefore=prey.Raids.Snapshot;var preyRaid=preyBefore.Raids.Values.Single();var preyObserver=await prey.Player(10);
        var invalid=preyRaid with {Members=preyRaid.Members.SetItem(1,preyRaid.Members[1] with {PreySlotCode=11}),Version=preyBefore.Version+1};
        var wrongPrey=preyBefore with {Version=preyBefore.Version+1,Raids=preyBefore.Raids.SetItem(invalid.RaidId,invalid)};
        await using var preyOwner=new GameSession(8,new InjectExecutor(Publication(prey.Raids,preyBefore,wrongPrey,preyObserver)));
        await preyOwner.SubmitAsync(new SeedShared(preyBefore));
        Check.Equal("Rejected",(await preyOwner.SubmitAsync(new InjectPublication())).Status);
        Check.True(ReferenceEquals(preyBefore,preyOwner.Snapshot.Get<LocalRaidRecruitingState>()));
    }
    private static async Task TypedLeaveRejects()
    {
        foreach(string reason in new[]{"phase","hp","ready","area","source","identity"})
        {
            await using var f=new Fixture();var p=(await Roster(f,1))[0];await Assign(f,p,p,1);
            var account=p.Session.Snapshot.Get<LocalAccountSnapshot>()!;var channel=p.Session.Snapshot.Get<LocalChannelState>()!;
            switch(reason)
            {
                case "phase":account=account with {Phase=LocalEntryPhase.TownLoading};break;
                case "hp":
                    var actor=account.Selected!;actor=actor with {Gameplay=actor.Gameplay with {Progression=actor.Gameplay.Progression with {Hp=0}}};
                    account=account with {Selected=actor,Characters=[actor]};break;
                case "ready":channel=channel with {Ready=false};break;
                case "area":channel=channel with {Position=new(83,3,0,0,5)};break;
                case "source":f.Catalog.Rules=f.Catalog.Rules with {SourceHash=new('B',64)};break;
                case "identity":f.Participants.Players.Remove(p.Session);break;
            }
            f.Store.Accounts[p.OwnerGuid]=account;await p.Session.SubmitAsync(new Seed(account,channel));
            var before=f.Raids.Snapshot;var result=(LocalPartyLeaveOutcome)(await p.Session.SubmitAsync(new LocalPartyLeaveCommand(0))).Outcome!;
            Check.True(!result.Accepted,reason);Check.True(!string.IsNullOrEmpty(result.Reason),reason);
            Check.True(result.StateChanges.IsEmpty,reason);Check.True(ReferenceEquals(before,f.Raids.Snapshot),reason);
        }
    }
    private sealed class OculusCatalog:ILocalOculusCatalog
    {
        private readonly LocalOculusModeDefinition _mode=new(0,null!,new()
        {
            PlayTimeSeconds=1,NeedFatigue=0,DailyEntryLimit=1,WeeklyEntryLimit=1,WeeklyBossRewardLimit=1,MinimumMembers=1,
            RecruitingArea=new(81,1,900,200),WaitingArea=new(81,2,900,200),ShopNpcId=1,ShopOpenMonsterId=1,
            BossMonsterId=1,LuiseMonsterId=1,RoseberyRonMonsterId=1,NayuPassiveObjectId=1,QuestClearCondition=1
        },null!){ClearMapId=1,ClearMapRawValue=0,SpawnPlanKind="test",SourceDungeonEntryFatigue=0,SourceCoinLimit=0,SourceHash=new('A',64)};
        public ImmutableArray<LocalOculusModeDefinition> Modes=>[_mode];
        public LocalOculusModeDefinition? Get(ushort mode)=>mode==0?_mode:null;
    }
    private static async Task CompatibleLeave()
    {
        await using var f=new Fixture();var p=await f.Player(1);var account=p.Session.Snapshot.Get<LocalAccountSnapshot>()!;
        var ordinaryChannel=new LocalChannelState(LocalChannelKind.Town,true,new(2,1,0,0,5)){SelectionGeneration=1};
        var ordinary=new LocalOrdinaryPartyState(p.OwnerGuid,p.Epoch,p.Uid,p.SelectionGeneration,0,0,[],4,0,0,0);
        await p.Session.SubmitAsync(new SeedModules([ordinaryChannel,ordinary]));
        var left=(LocalPartyLeaveOutcome)(await p.Session.SubmitAsync(new LocalPartyLeaveCommand(0))).Outcome!;
        Check.True(left.Accepted);Check.True(left.Ordinary is {Active:false});Check.True(left.Recruiting is null);
        Check.Equal(p.Uid,left.PartyIndex!.Value);Check.True(p.Session.Snapshot.Get<LocalOrdinaryPartyState>() is {Active:false});
        var channel=new LocalChannelState(LocalChannelKind.Oculus,true,new(81,2,900,200,5)){SelectionGeneration=1};
        var oculus=new LocalOculusState(p.OwnerGuid,p.Epoch,p.Uid,p.SelectionGeneration,Guid.NewGuid(),7,0,LocalOculusPhase.Recruiting,0,[],0,new('A',64)){Members=[p.Uid]};
        await p.Session.SubmitAsync(new SeedModules([channel,oculus]));
        left=(LocalPartyLeaveOutcome)(await p.Session.SubmitAsync(new LocalPartyLeaveCommand(0))).Outcome!;
        Check.True(left.Accepted);Check.True(left.Recruiting is null);Check.Equal((ushort)7,left.PartyIndex!.Value);
        Check.True(left.Retired is {Phase:LocalOculusPhase.None,PartyIndex:7});Check.Equal((byte)1,left.Channel!.Position!.Area);
        Check.Equal(LocalOculusPhase.None,p.Session.Snapshot.Get<LocalOculusState>()!.Phase);
        var replay=(LocalPartyLeaveOutcome)(await p.Session.SubmitAsync(new LocalPartyLeaveCommand(0))).Outcome!;
        Check.True(replay.Accepted);Check.True(replay.StateChanges.IsEmpty);Check.Equal((ushort)7,replay.PartyIndex!.Value);
        oculus=oculus with {Phase=LocalOculusPhase.Running};await p.Session.SubmitAsync(new SeedModules([channel,oculus]));
        var blocked=(LocalPartyLeaveOutcome)(await p.Session.SubmitAsync(new LocalPartyLeaveCommand(0))).Outcome!;
        Check.True(!blocked.Accepted);Check.True(blocked.StateChanges.IsEmpty);Check.True(blocked.Recruiting is null);
        Check.True(ReferenceEquals(oculus,p.Session.Snapshot.Get<LocalOculusState>()));
        Check.True(ReferenceEquals(account,p.Session.Snapshot.Get<LocalAccountSnapshot>()));Check.Equal(0,f.Raids.Snapshot.Parties.Count);
    }
    private sealed class Catalog:ILocalRaidLobbyCatalog
    {
        public LocalRaidLobbyDefinition Rules=new(6,67,95,8935,new(83,1,820,200,5),new(83,2,900,260,5),767,768,1,16,false,false,new('A',64)){MaximumParties=8};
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
    }
    private sealed record Seed(LocalAccountSnapshot Account,LocalChannelState Channel):SessionCommand;
    private sealed record SeedModules(ImmutableArray<IModuleState> Modules):SessionCommand;
    private sealed record ModulesSeeded(ImmutableArray<IModuleState> Modules):IModuleOutcome
    {public string Status=>"Seeded";public ImmutableArray<IModuleState> StateChanges=>Modules;}
    private sealed record Seeded(Seed Seed):IModuleOutcome
    {
        public string Status=>"Seeded";
        public ImmutableArray<IModuleState> StateChanges=>[Seed.Account,Seed.Channel];
    }
    private sealed class SeedExecutor(LeaseReader store):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if(command is LocalPartyLeaveCommand leave)return LocalPartyLeave.ExecuteAsync(store,new OculusCatalog(),leave,context,token);
            return command is Seed seed?ValueTask.FromResult(new CommandEffect("Seed",new Seeded(seed)))
                :command is SeedModules modules?ValueTask.FromResult(new CommandEffect("Seed",new ModulesSeeded(modules.Modules))):throw new NotSupportedException();
        }
    }
    private sealed class Fixture:IAsyncDisposable
    {
        public readonly Catalog Catalog=new();public readonly Participants Participants=new();
        public readonly LocalRaidRecruiting Raids;public readonly LeaseReader Store=new();
        private readonly List<GameSession> _owners=[];
        public Fixture(byte type=6,ILocalRaidSharedRuntimeServices? runtimeServices=null)
        {
            if(type==3)Catalog.Rules=Catalog.Rules with {RaidType=3,ChannelType=50,RecruitingPoint=new(59,1,820,200,5),WaitingPoint=new(59,2,900,260,5)};
            Raids=new(Catalog,Participants,64,8,runtimeServices);
        }
        public async Task<LocalPlayerIdentity> Player(int number,int channelId=67)
        {
            var session=new GameSession(8,new LocalRaidExecutor(Store,Catalog,new SeedExecutor(Store),null,Raids));_owners.Add(session);
            ushort uid=checked((ushort)(100+number));
            var character=new LocalCharacter(uid,0,"PLAYER"+number,2,100,0,0,new(ImmutableDictionary<string,long>.Empty),83,1,820,200,5,0,new('A',64))
                {Gameplay=new([],new(0,0,0,1,156,156,0,100,100),LocalQuestState.Empty with {Cleared=LocalQuestState.Empty.Cleared.Add(8935,1)},true)};
            var account=new LocalAccountSnapshot("cloud:"+number,session.Id,1,LocalEntryPhase.TownReady,[character],character);
            var channel=new LocalChannelState(Catalog.Rules.RaidType==3?LocalChannelKind.Prey:LocalChannelKind.Siroco,true,Catalog.Rules.RecruitingPoint){SelectionGeneration=1};
            Store.Accounts[session.Id]=account;await session.SubmitAsync(new Seed(account,channel));
            var identity=new LocalPlayerIdentity(session,account.Account,session.Id,1,uid,1,channelId,Catalog.Rules.ChannelType,1);
            Participants.Players.Add(session,identity);return identity;
        }
        public async Task Join(IReadOnlyList<LocalPlayerIdentity> players)
        {
            await players[0].Session.SubmitAsync(new LocalRaidCreateCommand(Catalog.Rules.RaidType,[82],0,0,0,7));
            foreach(var player in players.Skip(1))
            {
                await player.Session.SubmitAsync(new LocalRaidApplyCommand(players[0].Uid,0,0));
                await players[0].Session.SubmitAsync(new LocalRaidApproveCommand(player.Uid));
            }
        }
        public async Task<LocalPlayerIdentity> Change(LocalPlayerIdentity old,bool waiting=false,long? epoch=null,long? binding=null,string? name=null,long? revision=null)
        {
            var snapshot=old.Session.Snapshot;var account=snapshot.Get<LocalAccountSnapshot>()!;var channel=snapshot.Get<LocalChannelState>()!;
            var character=account.Selected! with {Name=name??account.Selected!.Name,Revision=revision??account.Selected!.Revision};
            account=account with {Epoch=epoch??account.Epoch,Selected=character,Characters=[character]};
            channel=channel with {Position=waiting?Catalog.Rules.WaitingPoint:channel.Position};
            Store.Accounts[old.OwnerGuid]=account;await old.Session.SubmitAsync(new Seed(account,channel));
            var next=old with {Epoch=account.Epoch,BindingGeneration=binding??old.BindingGeneration};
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
