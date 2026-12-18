using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static class LocalPartyWorldTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Party world joins two through four real members in stable slots", JoinFour);
        yield return ("Party settings preserve members and enforce leader and capacity", Settings);
        yield return ("Party capacity shrink preserves a sparse two member roster's slot bounds", ()=>StableSlotCapacity(false));
        yield return ("Party capacity shrink cannot exclude the sole surviving high slot", ()=>StableSlotCapacity(true));
        yield return ("Party invitation replay preserves the original thirty second deadline", ExpiryAndReplay);
        yield return ("Party decline consumes only the precisely matched invitation", DeclineAndMatch);
        yield return ("Party application requires the actual leader and joins the existing party", Application);
        yield return ("Party owner rejects self cross channel stale and occupied invitations", InviteRejections);
        yield return ("Party disconnect elects the lowest surviving slot and never reuses ids", Disconnect);
        yield return ("Party kick requires the leader and removes only the target stable slot", Kick);
        yield return ("Party selection and owner replacement retire only the old identity", IdentityReplacement);
        yield return ("Party concurrent accepts cannot overfill the last place", ConcurrentAccepts);
        yield return ("Party recruitment preserves available seats and cancels on authority change", VersionFence);
        yield return ("Party pruning deltas survive rejected requests", PruneEvents);
        yield return ("Party identity ignores movement revision but fences ordinary readiness", IdentityReadiness);
        yield return ("Party owner bounds party and invitation counts", CapacityBounds);
        yield return ("Party cancelled commands cannot publish and shutdown rejects new work", Cancellation);
        yield return ("Party queued cancellation waits for the owner decision without publishing", QueuedCancellation);
        yield return ("Party cancellation during planning discards the effect and preserves pending capacity", PlanningCancellation);
        yield return ("Party admission rejects dungeon and Fate entry after ready identity capture becomes unavailable", SharedAdmission);
        yield return ("Party admission without a roster delegates the complete command context", SoloAdmission);
        yield return ("Raid party identity admits only qualified Exile and Purgatory lobbies and fences reselection", RaidIdentity);
        yield return ("Raid party settings keep native type mode and endpoint scopes without creating ordinary teams", RaidSettings);
        yield return ("Party scope union preserves ordinary Evildom CN Exile and Purgatory modes capacities and invitation isolation", ScopeUnion);
    }

    private static async Task ScopeUnion()
    {
        await using var world=new LocalPartyWorld();var players=new List<Player>();
        var scopes=new List<(int Channel,LocalPartyIdentity Leader,LocalPartyIdentity Peer,LocalPartyPreferences Normal)>();
        try
        {
            foreach(int channel in new[]{1,54,66,72,73})
            {
                var pair=new List<LocalPartyIdentity>();
                for(int member=0;member<2;member++)
                {
                    var player=await Player.Ready(players.Count+1,channel);players.Add(player);
                    if(channel!=1)
                    {
                        var definition=LocalSpecialChannelRules.Find((ushort)channel)!;
                        await player.Change((account,_)=>
                        {
                            var cleared=ImmutableDictionary<ushort,byte>.Empty;
                            if(definition.RequiredQuest!=0)cleared=cleared.Add(definition.RequiredQuest,1);
                            var character=account.Selected! with {Gameplay=account.Selected.Gameplay with {Initialized=true,
                                Progression=account.Selected.Gameplay.Progression with {Hp=100},Quests=LocalQuestState.Empty with {Cleared=cleared}}};
                            return(account with {Phase=LocalEntryPhase.Selected,Selected=character,Characters=[character]},
                                new(LocalChannelKind.SpecialLobby,true,new(definition.Town,2,500,200,5))
                                    {SpecialChannelId=(ushort)channel,SelectionGeneration=1});
                        });
                    }
                    var identity=channel switch
                    {
                        54=>LocalPartyIdentity.CaptureEvildom(player.Session,channel),
                        66=>LocalPartyIdentity.CaptureEvildomChallenge(player.Session,channel),
                        _=>LocalPartyIdentity.Capture(player.Session,channel)
                    };
                    Check.True(identity is not null,$"Missing current scope identity for channel{channel}");pair.Add(identity!);
                    Check.Equal(channel is 72 or 73?(ushort)channel:(ushort)0,identity!.RaidChannel);
                    if(channel is 54 or 66)
                    {
                        Check.True(LocalPartyIdentity.Capture(player.Session,channel) is null,"Special Evildom scope acquired generic dungeon authority");
                        Check.True(LocalPartyIdentity.CaptureSelection(player.Session,channel) is null);
                    }
                    else Check.Equal(identity,LocalPartyIdentity.CaptureSelection(player.Session,channel));
                }
                byte type=channel switch {54=>5,72=>7,73=>8,_=>0};
                var normal=LocalPartyPreferences.Default with {SemiRaidType=type,EvildomChallenge=channel==66,Difficulty=type==0?(byte)0:(byte)5};
                if(channel is 54 or 72 or 73)
                    Check.True(!(await world.InviteAsync(pair[0],pair[1],0)).Accepted,"A raid invitation bypassed explicit mode creation");
                ushort[] modes=channel switch {54=>[0,1,2,4,6],72=>[0,2,6],73=>[0,2,5,6],_=>[0]};
                foreach(ushort mode in modes)
                {
                    byte capacity=channel==54&&mode is 0 or 1||mode==0?(byte)4:(byte)1;
                    var settings=normal with {SemiRaidMode=mode,Capacity=capacity};
                    var accepted=await world.SetAsync(pair[0],settings);Check.True(accepted.Accepted,accepted.Reason??"Union rejected a native mode");
                    Check.Equal(settings,accepted.Roster!.Settings);
                    if(channel!=1)Check.True(!(await world.SetAsync(pair[0],settings with {Capacity=capacity==4?(byte)1:(byte)4})).Accepted);
                }
                Check.True(!(await world.SetAsync(pair[0],normal with {SemiRaidMode=99})).Accepted);
                if(channel==1)
                    foreach(byte capacity in new byte[]{1,2,3,4})Check.True((await world.SetAsync(pair[0],normal with {Capacity=capacity})).Accepted);
                Check.True((await world.SetAsync(pair[0],normal)).Accepted);scopes.Add((channel,pair[0],pair[1],normal));
            }
            foreach(var scope in scopes)
            {
                foreach(var other in scopes.Where(other=>other.Channel!=scope.Channel))
                {
                    Check.True(!(await world.SetAsync(scope.Leader,other.Normal)).Accepted,"A prepared party type crossed its gameplay scope");
                    Check.True(!(await world.InviteAsync(scope.Leader,other.Peer,0)).Accepted,"An invitation crossed native channel scopes");
                }
                var invited=await world.InviteAsync(scope.Leader,scope.Peer,0);Check.True(invited.Accepted,invited.Reason??"Same-scope invitation rejected");
                var joined=await world.AnswerAsync(scope.Peer,scope.Leader.Character,true);Check.True(joined.Accepted,joined.Reason??"Same-scope answer rejected");
                Check.Equal(2,joined.Roster!.Members.Length);Check.Equal(scope.Normal,joined.Roster.Settings);
            }
        }
        finally{foreach(var player in players)await player.DisposeAsync();}
    }

    private static async Task RaidIdentity()
    {
        foreach(ushort channel in new ushort[]{72,73})
        {
            await using var player=await Player.Ready(channel,channel);
            var definition=LocalSpecialChannelRules.Find(channel)!;
            await player.Change((account,_)=>
            {
                var character=account.Selected! with {Gameplay=account.Selected.Gameplay with {Initialized=true,
                    Quests=LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(definition.RequiredQuest,1)}}};
                return(account with {Phase=LocalEntryPhase.Selected,Selected=character,Characters=[character]},
                    new(LocalChannelKind.SpecialLobby,true,new(definition.Town,1,500,200,5))
                        {SpecialChannelId=channel,SelectionGeneration=1});
            });
            var captured=LocalPartyIdentity.Capture(player.Session,channel);
            Check.True(captured is not null,"Qualified native raid lobby must have a real party identity");
            Check.True(LocalPartyIdentity.Capture(player.Session,channel+1) is null,"A lobby cannot impersonate another endpoint");
            await player.Modules(new LocalDungeonState(player.Session.Id,1,channel,LocalDungeonPhase.Selecting,-channel,[]));
            Check.True(!captured!.IsCurrent());Check.True(captured.IsCurrent(false));
            Check.True(LocalPartyIdentity.Capture(player.Session,channel) is null);
            await player.Modules(LocalDungeonState.Empty);
            await player.Change((account,state)=>(account,state with {SelectionGeneration=2}));
            Check.True(!captured.IsCurrent(false),"Reselecting the same character retires old party membership");
            var fresh=LocalPartyIdentity.Capture(player.Session,channel);Check.True(fresh is not null);
            await player.Change((account,state)=>(account,state with {SpecialChannelId=69}));
            Check.True(!fresh!.IsCurrent(false));
            Check.True(LocalPartyIdentity.Capture(player.Session,69) is null,"Other special lobbies do not gain raid party authority");
        }
    }

    private static async Task RaidSettings()
    {
        await using var world=new LocalPartyWorld();
        await using var player=await Player.Ready(72,72);await using var ordinary=await Player.Ready(1);
        var definition=LocalSpecialChannelRules.Find(72)!;
        await player.Change((account,_)=>
        {
            var character=account.Selected! with {Gameplay=account.Selected.Gameplay with {Initialized=true,
                Quests=LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(definition.RequiredQuest,1)}}};
            return(account with {Phase=LocalEntryPhase.Selected,Selected=character,Characters=[character]},
                new(LocalChannelKind.SpecialLobby,true,new(definition.Town,1,500,200,5)) {SpecialChannelId=72,SelectionGeneration=1});
        });
        var identity=LocalPartyIdentity.Capture(player.Session,72)!;
        var guide=LocalPartyPreferences.Default with {SemiRaidType=7,SemiRaidMode=2,Capacity=1,Difficulty=5};
        Check.True(!(await world.SetAsync(identity,LocalPartyPreferences.Default)).Accepted);
        Check.True(!(await world.SetAsync(ordinary.Identity,guide)).Accepted);
        Check.True(!(await world.SetAsync(identity,guide with {SemiRaidType=8})).Accepted);
        var created=await world.SetAsync(identity,guide);Check.True(created.Accepted);
        Check.True((await world.SetAsync(identity,guide with {TitleBytes=[]})).Replayed);
        var changed=await world.SetAsync(identity,guide with {SemiRaidMode=6});
        Check.True(changed.Accepted&&!changed.Replayed);Check.Equal(created.Roster!.Version+1,changed.Roster!.Version);
        Check.Equal((ushort)6,changed.Roster.Settings.SemiRaidMode);
        foreach(var invalid in new[]{guide with {SemiRaidMode=5},guide with {Capacity=4},guide with {Dungeon=100000382},
            guide with {Difficulty=4},guide with {DetailRaw6=1},guide with {DetailRaw8=1}})
            Check.True(!(await world.SetAsync(identity,invalid)).Accepted);
    }

    private static async Task JoinFour()
    {
        await using var world=new LocalPartyWorld();
        await using var a=await Player.Ready(1);await using var b=await Player.Ready(2);
        await using var c=await Player.Ready(3);await using var d=await Player.Ready(4);
        var first=await Join(world,a,b);Check.Equal(2,first.Members.Length);Check.Equal(a.Session.Id,first.Leader);
        var id=first.Id;var generation=first.Generation;
        await Join(world,a,c);var final=await Join(world,a,d);
        Check.Equal(4,final.Members.Length);Check.Equal(id,final.Id);Check.Equal(generation,final.Generation);
        Check.True(final.Members.Select(m=>m.Slot).SequenceEqual(new byte[]{0,1,2,3}));
        Check.True(final.Members.Select(m=>m.Identity.Session.Id).Distinct().Count()==4);
        var replay=await world.AnswerAsync(d.Identity,a.Identity.Character,true);
        Check.True(replay.Accepted&&replay.Replayed&&replay.Events.IsEmpty&&ReferenceEquals(final,world.For(a.Identity)));
    }

    private static async Task Settings()
    {
        await using var world=new LocalPartyWorld();await using var a=await Player.Ready(1);await using var b=await Player.Ready(2);
        var created=await world.SetAsync(a.Identity,LocalPartyPreferences.Default);Check.True(created.Accepted);
        var same=await world.SetAsync(a.Identity,LocalPartyPreferences.Default with {TitleBytes=ImmutableArray.Create<byte>()});
        Check.True(same.Accepted&&same.Replayed);Check.True(ReferenceEquals(created.Roster,same.Roster));
        var joined=await Join(world,a,b);var setting=LocalPartyPreferences.Default with {TitleBytes=[65,66],Capacity=3,Dungeon=42,DetailRaw6=12};
        var changed=await world.SetAsync(a.Identity,setting);Check.True(changed.Accepted);Check.Equal(joined.Version+1,changed.Roster!.Version);
        Check.True(changed.Roster.Members.SequenceEqual(joined.Members));
        var replay=await world.SetAsync(a.Identity,setting with {TitleBytes=[65,66]});
        Check.True(replay.Replayed);Check.True(ReferenceEquals(changed.Roster,replay.Roster));
        Check.Equal(1,changed.StateChanges.Length);Check.True(replay.StateChanges.IsEmpty);
        Check.True(!await Accepted(world.SetAsync(b.Identity,setting)));
        Check.True(!await Accepted(world.SetAsync(a.Identity,setting with {Capacity=1})));
        foreach(var invalid in new[]{setting with {TitleStyle=1},setting with {TitleBytes=new byte[64].ToImmutableArray()},
            setting with {KindRaw=2},setting with {Capacity=0},setting with {Difficulty=6},setting with {DetailRaw8=2},setting with {OptionsRaw=8}})
            Check.True(!await Accepted(world.SetAsync(a.Identity,invalid)));
        Check.True(ReferenceEquals(changed.Roster,world.For(a.Identity)));
    }

    private static async Task ExpiryAndReplay()
    {
        var clock=new ManualClock();await using var world=new LocalPartyWorld(timeProvider:clock);
        await using var a=await Player.Ready(1);await using var b=await Player.Ready(2);
        var invitation=await world.InviteAsync(a.Identity,b.Identity,99);Check.True(invitation.Accepted);Check.True(world.Pending(invitation.Invitation!));
        Check.True(!world.Pending(invitation.Invitation! with {}),"A copied invitation passed the exact publication guard");
        clock.Advance(TimeSpan.FromSeconds(29));var duplicate=await world.InviteAsync(a.Identity,b.Identity,99);
        Check.True(duplicate.Accepted&&duplicate.Replayed);Check.True(ReferenceEquals(invitation.Invitation,duplicate.Invitation));
        Check.True(!await Accepted(world.InviteAsync(a.Identity,b.Identity,100)),"Different request replaced pending");
        clock.Advance(TimeSpan.FromSeconds(1));Check.True(!world.Pending(invitation.Invitation!));
        Check.True(!await Accepted(world.AnswerAsync(b.Identity,a.Identity.Character,true)));Check.True(world.For(a.Identity)==null);
        Check.True((await world.InviteAsync(a.Identity,b.Identity,99)).Accepted);
    }

    private static async Task StableSlotCapacity(bool soleSurvivor)
    {
        await using var world=new LocalPartyWorld();await using var a=await Player.Ready(1);await using var b=await Player.Ready(2);
        await using var c=await Player.Ready(3);await using var d=await Player.Ready(4);
        await Join(world,a,b);await Join(world,a,c);await Join(world,a,d);
        await world.LeaveAsync(b.Identity);await world.LeaveAsync(c.Identity);
        if(soleSurvivor)await world.LeaveAsync(a.Identity);
        var leader=soleSurvivor?d:a;var before=world.For(leader.Identity)!;
        Check.Equal((byte)3,before.Members.Single(m=>m.Identity==d.Identity).Slot);
        var shrink=await world.SetAsync(leader.Identity,LocalPartyPreferences.Default with {Capacity=(byte)before.Members.Length});
        Check.True(!shrink.Accepted,"Capacity shrink admitted an occupied slot outside the native member row bounds");
        Check.True(shrink.Events.IsEmpty&&shrink.StateChanges.IsEmpty);
        Check.True(ReferenceEquals(before,world.For(leader.Identity)),"Rejected shrink changed the roster or its version");
        if(soleSurvivor)return;
        Check.True(!await Accepted(world.SetAsync(a.Identity,LocalPartyPreferences.Default with {Capacity=3})));
        Check.True((await world.KickAsync(a.Identity,3)).Accepted);
        var allowed=await world.SetAsync(a.Identity,LocalPartyPreferences.Default with {Capacity=2});Check.True(allowed.Accepted);
        var joined=await Join(world,a,b);Check.Equal((byte)1,joined.Members.Single(m=>m.Identity==b.Identity).Slot);
        Check.True(joined.Members.All(m=>m.Slot<joined.Settings.Capacity));
    }

    private static async Task DeclineAndMatch()
    {
        await using var world=new LocalPartyWorld();await using var a=await Player.Ready(1);await using var b=await Player.Ready(2);
        await using var c=await Player.Ready(3);
        var pending=await world.InviteAsync(a.Identity,b.Identity,9);Check.True(pending.Accepted);
        Check.True(!await Accepted(world.AnswerAsync(b.Identity,c.Identity.Character,false)));Check.True(world.Pending(pending.Invitation!));
        var declined=await world.AnswerAsync(b.Identity,a.Identity.Character,false);Check.True(declined.Accepted);
        Check.True(!world.Pending(pending.Invitation!));Check.True(world.For(a.Identity)==null&&world.For(b.Identity)==null);
        Check.True(!await Accepted(world.AnswerAsync(b.Identity,a.Identity.Character,true)));
    }

    private static async Task Application()
    {
        await using var world=new LocalPartyWorld();await using var a=await Player.Ready(1);await using var b=await Player.Ready(2);
        await using var c=await Player.Ready(3);var party=await Join(world,a,b);
        Check.True(!await Accepted(world.InviteAsync(c.Identity,b.Identity,1)),"Application to nonleader accepted");
        Check.True(!await Accepted(world.InviteAsync(b.Identity,c.Identity,1)),"Nonleader recruited a member");
        var apply=await world.InviteAsync(c.Identity,a.Identity,1);Check.True(apply.Accepted);
        var accepted=await world.AnswerAsync(a.Identity,c.Identity.Character,true);Check.True(accepted.Accepted);
        Check.Equal(party.Id,accepted.Roster!.Id);Check.Equal(a.Session.Id,accepted.Roster.Leader);Check.Equal(3,accepted.Roster.Members.Length);
        await using var d=await Player.Ready(4);
        var waiting=await world.InviteAsync(d.Identity,a.Identity,2);
        var duplicate=await world.AnswerAsync(a.Identity,c.Identity.Character,true);
        Check.True(duplicate.Accepted&&duplicate.Replayed&&duplicate.Events.IsEmpty&&world.Pending(waiting.Invitation!));
        Check.True((await world.AnswerAsync(a.Identity,d.Identity.Character,true)).Accepted);
    }

    private static async Task InviteRejections()
    {
        await using var world=new LocalPartyWorld();await using var a=await Player.Ready(1);await using var b=await Player.Ready(2);
        await using var c=await Player.Ready(3);await using var elsewhere=await Player.Ready(4,channel:2);
        Check.True(!await Accepted(world.InviteAsync(a.Identity,a.Identity,1)));
        Check.True(!await Accepted(world.InviteAsync(a.Identity,elsewhere.Identity,1)));
        Check.True(!await Accepted(world.InviteAsync(a.Identity,b.Identity with {Epoch=2},1)));
        Check.True((await world.InviteAsync(a.Identity,b.Identity,1)).Accepted);
        Check.True(!await Accepted(world.InviteAsync(c.Identity,b.Identity,1)));
        await world.AnswerAsync(b.Identity,a.Identity.Character,true);
        await world.SetAsync(c.Identity,LocalPartyPreferences.Default);
        Check.True(!await Accepted(world.InviteAsync(a.Identity,c.Identity,1)),"Two parties merged");
        await world.SetAsync(a.Identity,LocalPartyPreferences.Default with {Capacity=2});
        await using var d=await Player.Ready(5);Check.True(!await Accepted(world.InviteAsync(a.Identity,d.Identity,1)));
    }

    private static async Task Disconnect()
    {
        await using var world=new LocalPartyWorld();await using var a=await Player.Ready(1);await using var b=await Player.Ready(2);
        await using var c=await Player.Ready(3);await Join(world,a,b);var original=await Join(world,a,c);
        var removed=await world.CloseAsync(a.Session.Id);Check.True(removed.Events.Length==1);
        var party=world.For(b.Identity)!;Check.Equal(original.Id,party.Id);Check.Equal(original.Generation,party.Generation);
        Check.Equal(original.Version+1,party.Version);Check.Equal(b.Session.Id,party.Leader);
        Check.True(party.Members.Select(m=>m.Slot).SequenceEqual(new byte[]{1,2}));
        await using var d=await Player.Ready(4);var next=await Join(world,b,d);Check.Equal((byte)0,next.Members.Single(m=>m.Identity==d.Identity).Slot);
        Check.Equal(b.Session.Id,next.Leader);await world.CloseAsync(b.Session.Id);Check.Equal(d.Session.Id,world.For(d.Identity)!.Leader);
        await world.LeaveAsync(d.Identity);var last=await world.LeaveAsync(c.Identity);Check.True(last.Events.Single().After==null);
        var recreate=await world.SetAsync(a.Identity,LocalPartyPreferences.Default);Check.True(recreate.Roster!.Id>original.Id);
    }

    private static async Task IdentityReplacement()
    {
        await using var world=new LocalPartyWorld();await using var a=await Player.Ready(1);await using var b=await Player.Ready(2);
        await using var c=await Player.Ready(3);var old=a.Identity;await Join(world,a,b);
        var pending=await world.InviteAsync(a.Identity,c.Identity,1);Check.True(pending.Accepted);
        await a.Change((account,channel)=>(account,channel with {SelectionGeneration=channel.SelectionGeneration+1}));
        var prune=await world.PruneAsync();Check.True(prune.Events.Length==1);Check.True(!old.IsCurrent(false));
        Check.True(!world.Pending(pending.Invitation!));Check.True(!await Accepted(world.AnswerAsync(c.Identity,old.Character,true)));
        Check.True(world.For(a.Identity)==null);Check.Equal(b.Session.Id,world.For(b.Identity)!.Leader);
        Check.True(!await Accepted(world.LeaveAsync(old)));Check.True((await world.SetAsync(a.Identity,LocalPartyPreferences.Default)).Accepted);
        a.Session.Cancel();await using var replacement=await Player.Ready(1);
        var created=await world.SetAsync(replacement.Identity,LocalPartyPreferences.Default);Check.True(created.Accepted);
        var fresh=await world.InviteAsync(replacement.Identity,c.Identity,2);Check.True(fresh.Accepted);
        await world.CloseAsync(a.Session.Id);Check.True(ReferenceEquals(created.Roster,world.For(replacement.Identity)));
        Check.True(world.Pending(fresh.Invitation!));
        Check.True(!await Accepted(world.InviteAsync(old,b.Identity,1)));
    }

    private static async Task Kick()
    {
        await using var world=new LocalPartyWorld();await using var a=await Player.Ready(1);await using var b=await Player.Ready(2);
        await using var c=await Player.Ready(3);await using var d=await Player.Ready(4);await Join(world,a,b);var original=await Join(world,a,c);
        var pending=await world.InviteAsync(a.Identity,d.Identity,1);Check.True(pending.Accepted);
        Check.True(!await Accepted(world.KickAsync(b.Identity,2)),"A member kicked another member");
        Check.True(!await Accepted(world.KickAsync(a.Identity,0)),"The leader kicked itself");
        Check.True(!await Accepted(world.KickAsync(a.Identity,3)),"Unknown slot was accepted");
        var kicked=await world.KickAsync(a.Identity,1);Check.True(kicked.Accepted);Check.Equal(1,kicked.Events.Length);
        Check.Equal(original.Id,kicked.Roster!.Id);Check.Equal(original.Generation,kicked.Roster.Generation);
        Check.Equal(original.Version+1,kicked.Roster.Version);Check.Equal(a.Session.Id,kicked.Roster.Leader);
        Check.True(kicked.Roster.Members.Select(m=>m.Slot).SequenceEqual(new byte[]{0,2}));
        Check.True(world.For(b.Identity)==null);Check.True(world.Pending(pending.Invitation!));
        var final=await world.KickAsync(a.Identity,2);Check.True(final.Accepted);Check.Equal(1,final.Roster!.Members.Length);
        Check.True(!await Accepted(world.KickAsync(a.Identity,2)));
    }

    private static async Task ConcurrentAccepts()
    {
        await using var world=new LocalPartyWorld();await using var a=await Player.Ready(1);await using var b=await Player.Ready(2);
        await using var c=await Player.Ready(3);await using var d=await Player.Ready(4);await Join(world,a,b);
        await world.SetAsync(a.Identity,LocalPartyPreferences.Default with {Capacity=3});
        Check.True((await world.InviteAsync(a.Identity,c.Identity,1)).Accepted);Check.True((await world.InviteAsync(a.Identity,d.Identity,2)).Accepted);
        var results=await Task.WhenAll(world.AnswerAsync(c.Identity,a.Identity.Character,true),world.AnswerAsync(d.Identity,a.Identity.Character,true));
        Check.Equal(1,results.Count(r=>r.Accepted));Check.Equal(3,world.For(a.Identity)!.Members.Length);
    }

    private static async Task VersionFence()
    {
        await using var world=new LocalPartyWorld();await using var a=await Player.Ready(1);await using var b=await Player.Ready(2);
        await using var c=await Player.Ready(3);await using var d=await Player.Ready(4);
        await world.SetAsync(a.Identity,LocalPartyPreferences.Default);
        var pending=await world.InviteAsync(a.Identity,b.Identity,1);
        var second=await world.InviteAsync(a.Identity,c.Identity,2);
        await world.SetAsync(a.Identity,LocalPartyPreferences.Default with {TitleBytes=[65],Capacity=3});
        Check.True(world.Pending(pending.Invitation!));
        Check.True(await Accepted(world.AnswerAsync(b.Identity,a.Identity.Character,true)));
        Check.True(world.Pending(second.Invitation!));
        Check.True(await Accepted(world.AnswerAsync(c.Identity,a.Identity.Character,true)));
        await world.LeaveAsync(c.Identity);
        pending=await world.InviteAsync(a.Identity,d.Identity,3);
        var old=world.For(a.Identity)!;
        Check.True(await Accepted(world.TransferLeaderAsync(a.Identity,old,old.Members.Single(m=>m.Identity==b.Identity))));
        Check.True(!world.Pending(pending.Invitation!));
        Check.True(!await Accepted(world.AnswerAsync(d.Identity,a.Identity.Character,true)));
        await world.LeaveAsync(a.Identity);
        var solo=await world.InviteAsync(a.Identity,c.Identity,4);
        await Join(world,a,d);
        Check.True(world.Pending(solo.Invitation!));
        await world.CloseAsync(a.Session.Id);
        await world.SetAsync(a.Identity,LocalPartyPreferences.Default);
        Check.True(!world.Pending(solo.Invitation!));
        Check.True(!await Accepted(world.AnswerAsync(c.Identity,a.Identity.Character,true)));
    }

    private static async Task PruneEvents()
    {
        await using var world=new LocalPartyWorld();await using var a=await Player.Ready(1);await using var b=await Player.Ready(2);
        await Join(world,a,b);a.Session.Cancel();
        var rejected=await world.SetAsync(a.Identity,LocalPartyPreferences.Default);
        Check.True(!rejected.Accepted);Check.Equal(1,rejected.Events.Length);Check.Equal(b.Session.Id,rejected.Events.Single().After!.Leader);
        Check.Equal(1,rejected.StateChanges.Length);
        b.Session.Cancel();var closed=await world.CloseAsync(Guid.NewGuid());Check.Equal(1,closed.Events.Length);Check.True(closed.Events.Single().After==null);
    }

    private static async Task IdentityReadiness()
    {
        await using var world=new LocalPartyWorld();await using var a=await Player.Ready(1);var identity=a.Identity;
        Check.True(LocalPartyIdentity.Capture(a.Session,1)!=null);await world.SetAsync(identity,LocalPartyPreferences.Default);
        await a.Change((account,channel)=>(account with {Selected=account.Selected! with {Revision=99,X=100}},channel));
        Check.True(identity.IsCurrent());Check.True((await world.PruneAsync()).Events.IsEmpty);
        await a.Change((account,channel)=>(account,channel with {Ready=false}));
        Check.True(identity.IsCurrent()&&identity.IsCurrent(false),"Ordinary TownReady incorrectly required the special-channel Ready flag");
        Check.True(LocalPartyIdentity.Capture(a.Session,1)!=null);
        await a.Change((account,channel)=>(account with {Phase=LocalEntryPhase.TownLoading},channel));
        Check.True(!identity.IsCurrent()&&identity.IsCurrent(false),"A loading ordinary town admitted a party operation");
        Check.True(LocalPartyIdentity.Capture(a.Session,1)==null);
        await a.Change((account,channel)=>(account with {Phase=LocalEntryPhase.TownReady},channel));
        await a.Modules(LocalDungeonState.Empty with {Phase=LocalDungeonPhase.Selecting});
        Check.True(!identity.IsCurrent()&&identity.IsCurrent(false));Check.True(LocalPartyIdentity.Capture(a.Session,1)==null);
        Check.True((await world.PruneAsync()).Events.IsEmpty);Check.True(world.For(identity)!=null);
        Check.True(!await Accepted(world.SetAsync(identity,LocalPartyPreferences.Default)));
        await a.Modules(LocalDungeonState.Empty,new LocalTownRecovery(a.Session.Id,1,identity.Character,Guid.NewGuid()));Check.True(!identity.IsCurrent());
        await a.Modules(LocalTownRecovery.Empty,new LocalFateState(a.Session.Id,1,identity.Character,Guid.NewGuid(),[]) {Authorized=true});Check.True(!identity.IsCurrent());
        await a.Modules(LocalFateState.Empty,LocalArcadeState.Empty with {Owner=a.Session.Id,Epoch=1,CharacterId=identity.Character,Closed=false});Check.True(!identity.IsCurrent());
        await a.Modules(LocalArcadeState.Empty);await a.Change((account,channel)=>(account,channel with {Kind=LocalChannelKind.FreeDuel}));
        Check.True(!identity.IsCurrent(false));Check.Equal(1,(await world.PruneAsync()).Events.Length);
        await a.Change((account,channel)=>(account with {Phase=LocalEntryPhase.Exited},channel with {Kind=LocalChannelKind.Town}));
        Check.True(!identity.IsCurrent(false));Check.True(LocalPartyIdentity.Capture(a.Session,1)==null);
    }

    private static async Task CapacityBounds()
    {
        await using var world=new LocalPartyWorld(1);await using var a=await Player.Ready(1);await using var b=await Player.Ready(2);
        await using var c=await Player.Ready(3);await using var d=await Player.Ready(4);
        Check.True((await world.InviteAsync(a.Identity,b.Identity,1)).Accepted);
        Check.True(!await Accepted(world.InviteAsync(c.Identity,d.Identity,2)));
        await world.AnswerAsync(b.Identity,a.Identity.Character,true);
        Check.True(!await Accepted(world.SetAsync(c.Identity,LocalPartyPreferences.Default)));
        await world.CloseAsync(a.Session.Id);await world.CloseAsync(b.Session.Id);
        Check.True((await world.SetAsync(c.Identity,LocalPartyPreferences.Default)).Accepted);
    }

    private static async Task Cancellation()
    {
        var world=new LocalPartyWorld();await using var a=await Player.Ready(1);
        using var cancellation=new CancellationTokenSource();cancellation.Cancel();
        await Check.ThrowsAsync<OperationCanceledException>(async()=>await world.SetAsync(a.Identity,LocalPartyPreferences.Default,cancellation.Token));
        Check.True(world.For(a.Identity)==null);await world.DisposeAsync();await world.DisposeAsync();
        await Check.ThrowsAsync<OperationCanceledException>(async()=>await world.PruneAsync());
    }

    private static async Task QueuedCancellation()
    {
        var clock=new BlockingClock();await using var world=new LocalPartyWorld(1,clock);
        await using var a=await Player.Ready(1);await using var b=await Player.Ready(2);await using var c=await Player.Ready(3);
        var before=await Join(world,a,b);using var pause=clock.PauseNextTimestamp();
        var blocker=world.InviteAsync(a.Identity,c.Identity,1);await pause.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        using var cancellation=new CancellationTokenSource();
        var queued=world.KickAsync(a.Identity,1,cancellation.Token);
        var waitingForCapacity=world.SetAsync(a.Identity,LocalPartyPreferences.Default with {TitleBytes=[65]},cancellation.Token);
        cancellation.Cancel();await Task.Delay(50);
        Check.True(!queued.IsCompleted&&!waitingForCapacity.IsCompleted,"Request cancellation abandoned the owner's eventual decision");
        pause.Release();Check.True((await blocker).Accepted);
        await Check.ThrowsAsync<OperationCanceledException>(async()=>await queued);
        await Check.ThrowsAsync<OperationCanceledException>(async()=>await waitingForCapacity);
        Check.True(ReferenceEquals(before,world.For(a.Identity)));Check.True(world.For(b.Identity)!=null);
        Check.True((await world.SetAsync(a.Identity,LocalPartyPreferences.Default with {TitleBytes=[66]})).Accepted);
    }

    private static async Task PlanningCancellation()
    {
        var clock=new BlockingClock();await using var world=new LocalPartyWorld(1,clock);
        await using var a=await Player.Ready(1);await using var b=await Player.Ready(2);
        var before=(await world.SetAsync(a.Identity,LocalPartyPreferences.Default)).Roster;
        using var cancellation=new CancellationTokenSource();using var pause=clock.PauseNextTimestamp();
        var planning=world.InviteAsync(a.Identity,b.Identity,1,cancellation.Token);
        await pause.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));cancellation.Cancel();await Task.Delay(50);
        Check.True(!planning.IsCompleted,"A request stopped waiting while its owner was still planning");
        pause.Release();await Check.ThrowsAsync<OperationCanceledException>(async()=>await planning);
        Check.True(ReferenceEquals(before,world.For(a.Identity)));
        Check.True((await world.InviteAsync(a.Identity,b.Identity,1)).Accepted,"Cancelled planning retained an unpublished invitation");
    }

    private static async Task SharedAdmission()
    {
        await using var world=new LocalPartyWorld();await using var a=await Player.Ready(1);await using var b=await Player.Ready(2);
        var party=await Join(world,a,b);var identity=a.Identity;var account=a.Session.Snapshot.Get<LocalAccountSnapshot>()!;
        var run=LocalDungeonState.Empty with {Owner=identity.Owner,Epoch=identity.Epoch,CharacterId=identity.Character,Phase=LocalDungeonPhase.Selecting};
        var fate=new LocalFateState(identity.Owner,identity.Epoch,identity.Character,Guid.NewGuid(),[]) {Authorized=true};
        await a.Modules(run,fate);var before=a.Session.Snapshot;var context=new CommandContext(a.Session.Id,before);
        Check.True(LocalPartyIdentity.Capture(a.Session,identity.Channel)==null);
        Check.True(identity.IsCurrent(false)&&world.RequiresSharedAdmission(a.Session.Id));
        var store=new ReadOnlyEntryStore(account);var inner=new RecordingExecutor();
        ICommandExecutor guard=new LocalPartyAdmissionExecutor(store,world,inner);
        using var cancellation=new CancellationTokenSource();var token=cancellation.Token;
        SessionCommand[] commands=[new LocalDungeonSelectCommand(1),new LocalDungeonEnterCommand(1,true,0),new LocalFateAuthorizeCommand()];
        foreach(var command in commands)
        {
            var effect=await guard.ExecuteAsync(command,context,token);
            Check.True(effect.Prepared==null&&effect.Outcome is not null&&effect.Outcome.StateChanges.IsEmpty);
            if(command is LocalFateAuthorizeCommand)
            {
                Check.True(effect.Outcome is LocalFateOutcome {Result:LocalFateStatus.Rejected});
                var outcome=(LocalFateOutcome)effect.Outcome!;
                Check.True(ReferenceEquals(account,outcome.Account)&&ReferenceEquals(run,outcome.Dungeon)&&ReferenceEquals(fate,outcome.Fate));
            }
            else
            {
                Check.True(effect.Outcome is LocalDungeonOutcome {Result:LocalDungeonStatus.Rejected});
                var outcome=(LocalDungeonOutcome)effect.Outcome!;
                Check.True(ReferenceEquals(account,outcome.Account)&&ReferenceEquals(run,outcome.Run));
            }
            Check.True(ReferenceEquals(before,a.Session.Snapshot)&&ReferenceEquals(party,world.For(identity)));
        }
        Check.Equal(3,store.CharacterValidations);Check.Equal(0,store.Reads);Check.Equal(token,store.LastValidationToken);
        Check.Equal(0,inner.Calls.Count);
        await Delegated(new ObserveFrameCommand("unguarded"));Check.Equal(3,store.CharacterValidations);
        Check.True((await world.LeaveAsync(b.Identity)).Accepted);Check.True(!world.RequiresSharedAdmission(a.Session.Id));
        // Selecting/Fate still prevents ready Capture, but the one-member roster must use the normal executor chain.
        Check.True(LocalPartyIdentity.Capture(a.Session,identity.Channel)==null);
        foreach(var command in commands)await Delegated(command);
        Check.Equal(4,inner.Calls.Count);Check.Equal(3,store.CharacterValidations);Check.Equal(0,store.Reads);
        Check.True(ReferenceEquals(before,a.Session.Snapshot));

        async Task Delegated(SessionCommand command)
        {
            var effect=await guard.ExecuteAsync(command,context,token);var call=inner.Calls[^1];
            Check.True(ReferenceEquals(inner.Effect,effect)&&ReferenceEquals(command,call.Command));
            Check.Equal(context.SessionId,call.Context.SessionId);Check.True(ReferenceEquals(context.Snapshot,call.Context.Snapshot));
            Check.Equal(token,call.Token);
        }
    }

    private static async Task SoloAdmission()
    {
        await using var world=new LocalPartyWorld();await using var a=await Player.Ready(1);
        var snapshot=a.Session.Snapshot;var store=new ReadOnlyEntryStore(snapshot.Get<LocalAccountSnapshot>()!);var inner=new RecordingExecutor();
        ICommandExecutor guard=new LocalPartyAdmissionExecutor(store,world,inner);var context=new CommandContext(a.Session.Id,snapshot);
        using var cancellation=new CancellationTokenSource();var token=cancellation.Token;
        SessionCommand[] commands=[new LocalDungeonSelectCommand(7),new LocalDungeonEnterCommand(7,false,9),new LocalFateAuthorizeCommand(),new ObserveFrameCommand("solo")];
        foreach(var command in commands)
        {
            var effect=await guard.ExecuteAsync(command,context,token);var call=inner.Calls[^1];
            Check.True(ReferenceEquals(inner.Effect,effect)&&ReferenceEquals(command,call.Command));
            Check.Equal(a.Session.Id,call.Context.SessionId);Check.True(ReferenceEquals(snapshot,call.Context.Snapshot));
            Check.Equal(token,call.Token);
        }
        Check.Equal(4,inner.Calls.Count);Check.Equal(0,store.CharacterValidations);Check.Equal(0,store.Reads);
        Check.True(ReferenceEquals(snapshot,a.Session.Snapshot));
    }

    private static async Task<LocalPartyRoster> Join(LocalPartyWorld world,Player from,Player to)
    {
        var invitation=await world.InviteAsync(from.Identity,to.Identity,7);Check.True(invitation.Accepted,invitation.Reason??"Invitation rejected");
        var result=await world.AnswerAsync(to.Identity,from.Identity.Character,true);Check.True(result.Accepted,result.Reason??"Accept rejected");
        return result.Roster!;
    }
    private static async Task<bool> Accepted(Task<LocalPartyChange> task)=>(await task).Accepted;

    private sealed class Player(GameSession session,int channel) : IAsyncDisposable
    {
        public GameSession Session {get;}=session;
        public LocalPartyIdentity Identity
        {
            get {var state=Session.Snapshot;var account=state.Get<LocalAccountSnapshot>()!;return new(Session,account.Account,account.OwnerGuid,
                account.Epoch,account.Selected!.Id,state.Get<LocalChannelState>()!.SelectionGeneration,channel);}
        }
        public static async Task<Player> Ready(int id,int channel=1)
        {
            var session=new GameSession(16,new PlayerExecutor());var player=new Player(session,channel);
            var character=new LocalCharacter((ushort)id,0,"player"+id,0,100,0,1,new(ImmutableDictionary<string,long>.Empty),1,0,10,10,0,0,"");
            await player.Modules(new LocalAccountSnapshot("cloud:"+id,session.Id,1,LocalEntryPhase.TownReady,[character],character),
                new LocalChannelState(LocalChannelKind.Town) {SelectionGeneration=1});return player;
        }
        public Task Modules(params IModuleState[] states)=>Session.SubmitAsync(new Publish(states.ToImmutableArray()));
        public Task Change(Func<LocalAccountSnapshot,LocalChannelState,(LocalAccountSnapshot,LocalChannelState)> update)
        {
            var snapshot=Session.Snapshot;var (account,channelState)=update(snapshot.Get<LocalAccountSnapshot>()!,snapshot.Get<LocalChannelState>()!);
            return Modules(account,channelState);
        }
        public ValueTask DisposeAsync()=>Session.DisposeAsync();
    }
    private sealed record Publish(ImmutableArray<IModuleState> States) : SessionCommand;
    private sealed record Published(ImmutableArray<IModuleState> StateChanges) : IModuleOutcome {public string Status=>"Published";}
    private sealed class PlayerExecutor : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {token.ThrowIfCancellationRequested();return ValueTask.FromResult(new CommandEffect("TestPlayer",new Published(((Publish)command).States)));}
    }
    private sealed class ReadOnlyEntryStore(LocalAccountSnapshot account) : ILocalEntryStore
    {
        public int CharacterValidations {get;private set;}
        public int Reads {get;private set;}
        public CancellationToken LastValidationToken {get;private set;}
        public Task ValidateLocalCharacterAsync(LocalAccountSnapshot expected,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();CharacterValidations++;LastValidationToken=token;
            var selected=account.Selected;
            if(expected.Account!=account.Account||expected.OwnerGuid!=account.OwnerGuid||expected.Epoch!=account.Epoch
                ||expected.Phase!=account.Phase||expected.Selected is null||selected is null||expected.Selected.Id!=selected.Id
                ||expected.Selected.Revision!=selected.Revision)throw new LocalEntryLeaseException();
            return Task.CompletedTask;
        }
        public Task<LocalAccountSnapshot> ReadLocalEntryAsync(Guid owner,long epoch,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();Reads++;
            if(owner!=account.OwnerGuid||epoch!=account.Epoch)throw new LocalEntryLeaseException();
            return Task.FromResult(account);
        }
        public Task InitializeLocalEntryAsync(CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid owner,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareCreateAsync(LocalAccountSnapshot expected,string name,LocalCharacterTemplate template,
            uint created,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareSaveAsync(LocalAccountSnapshot expected,LocalAccountSnapshot next,
            bool releaseOwner,CancellationToken token)=>throw new NotSupportedException();
        public Task ReleaseOwnerAsync(Guid owner,CancellationToken token)=>throw new NotSupportedException();
    }
    private sealed record RecordedCommand(SessionCommand Command,CommandContext Context,CancellationToken Token);
    private sealed class RecordingExecutor : ICommandExecutor
    {
        public List<RecordedCommand> Calls {get;}=[];
        public CommandEffect Effect {get;}=new("AdmissionInner",new Published([]));
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();Calls.Add(new(command,context,token));return ValueTask.FromResult(Effect);
        }
    }
    private sealed class ManualClock : TimeProvider
    {
        private long _timestamp;
        public override long TimestampFrequency=>TimeSpan.TicksPerSecond;
        public override long GetTimestamp()=>Interlocked.Read(ref _timestamp);
        public void Advance(TimeSpan value)=>Interlocked.Add(ref _timestamp,value.Ticks);
    }
    private sealed class BlockingClock : TimeProvider
    {
        private TimestampPause? _next;
        public TimestampPause PauseNextTimestamp()
        {
            var pause=new TimestampPause();
            if(Interlocked.CompareExchange(ref _next,pause,null)!=null)throw new InvalidOperationException("Clock already paused");
            return pause;
        }
        public override long GetTimestamp()
        {
            Interlocked.Exchange(ref _next,null)?.Wait();return 0;
        }
    }
    private sealed class TimestampPause : IDisposable
    {
        public TaskCompletionSource Entered {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _released=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Wait()
        {
            Entered.TrySetResult();
            if(!_released.Task.Wait(TimeSpan.FromSeconds(5)))throw new TimeoutException("Party test clock was not released");
        }
        public void Release()=>_released.TrySetResult();
        public void Dispose()=>Release();
    }
}
