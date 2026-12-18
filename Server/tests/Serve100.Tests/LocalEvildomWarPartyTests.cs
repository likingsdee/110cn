using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static class LocalEvildomWarPartyTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Evildom type5 identity grants only qualified selections in native channel54",Identity);
        yield return ("Evildom shared party preserves four real members and rejects ordinary settings",Members);
        yield return ("Evildom channels keep separate native towns and their real area2 entrances",ChannelEntrances);
        yield return ("Evildom CN challenge uses ordinary wire parties under its separate channel66 scope",ChallengeIdentity);
    }
    private static Task ChannelEntrances()
    {
        var ordinary=LocalSpecialChannelRules.Find(54)!;var challenge=LocalSpecialChannelRules.Find(66)!;
        Check.Equal((ushort)67,ordinary.Town);Check.True(ordinary.AllowsArea(2));
        Check.Equal((ushort)124,challenge.Town);Check.True(challenge.AllowsArea(2));
        Check.True(!ordinary.AllowsArea(3)&&!challenge.AllowsArea(3));
        return Task.CompletedTask;
    }
    private static async Task ChallengeIdentity()
    {
        await using var world=new LocalPartyWorld();await using var a=await Player.Ready(1);await using var b=await Player.Ready(2);
        foreach(var player in new[]{a,b})
            await player.Modules(player.Account,player.Channel with {SpecialChannelId=66,Position=new(124,1,891,291,0)});
        Check.True(LocalPartyIdentity.Capture(a.Session,66) is null);
        Check.True(LocalPartyIdentity.CaptureEvildom(a.Session,66) is null);
        var first=LocalPartyIdentity.CaptureEvildomChallenge(a.Session,66)??throw new InvalidOperationException("Missing current CN challenge identity");
        var second=LocalPartyIdentity.CaptureEvildomChallenge(b.Session,66)??throw new InvalidOperationException("Missing current CN challenge peer identity");
        Check.Equal((byte)0,first.SemiRaidType);
        Check.True(first.EvildomChallenge);
        var settings=LocalPartyPreferences.Default with {EvildomChallenge=true};
        Check.True((await world.SetAsync(first,settings)).Accepted);
        Check.True(!(await world.SetAsync(first,LocalPartyPreferences.Default)).Accepted);
        Check.True((await world.InviteAsync(first,second,0)).Accepted);
        Check.True((await world.AnswerAsync(second,first.Character,true)).Accepted);
        Check.Equal(2,world.For(first)!.Members.Length);
        await b.Modules(b.Account,b.Channel);
        Check.True(!second.IsCurrent(false));
        Check.True(LocalPartyIdentity.CaptureEvildomChallenge(b.Session,54) is null);
    }
    private static async Task Identity()
    {
        await using var player=await Player.Ready(1);
        Check.True(LocalPartyIdentity.Capture(player.Session,54) is null,"Ordinary capture granted a special channel");
        var identity=LocalPartyIdentity.CaptureEvildom(player.Session,54);
        Check.True(identity is not null);Check.Equal((byte)5,identity!.SemiRaidType);
        Check.True(identity.IsCurrent());
        var original=player.Account;
        await player.Modules(original with {Selected=original.Selected! with {Level=94}});
        Check.True(!identity.IsCurrent());
        await player.Modules(original,player.Channel with {SpecialChannelId=66});
        Check.True(LocalPartyIdentity.CaptureEvildom(player.Session,54) is null);
        Check.True(LocalPartyIdentity.CaptureEvildom(player.Session,66) is null,"CN challenge cannot inherit the type54 semiraid owner");
        await player.Modules(original with {Selected=original.Selected! with {Level=99}});
        Check.True(LocalPartyIdentity.CaptureEvildom(player.Session,66) is null);
        await player.Modules(original,player.Channel with {SpecialChannelId=54,Ready=false});
        Check.True(LocalPartyIdentity.CaptureEvildom(player.Session,54) is null);
        await player.Modules(original,player.Channel with {SpecialChannelId=54,Ready=true,SelectionGeneration=2});
        Check.True(!identity.IsCurrent(false));
    }
    private static async Task Members()
    {
        await using var world=new LocalPartyWorld();
        await using var a=await Player.Ready(1);await using var b=await Player.Ready(2);
        await using var c=await Player.Ready(3);await using var d=await Player.Ready(4);
        var leader=LocalPartyIdentity.CaptureEvildom(a.Session,54)!;
        var settings=LocalPartyPreferences.Default with {Difficulty=5,SemiRaidType=5,SemiRaidMode=0};
        Check.True((await world.SetAsync(leader,settings)).Accepted);
        Check.True(!(await world.SetAsync(leader,LocalPartyPreferences.Default)).Accepted);
        foreach(var member in new[]{b,c,d})
        {
            var next=LocalPartyIdentity.CaptureEvildom(member.Session,54)!;
            Check.True((await world.InviteAsync(leader,next,0)).Accepted);
            Check.True((await world.AnswerAsync(next,leader.Character,true)).Accepted);
        }
        var roster=world.For(leader)!;Check.Equal(4,roster.Members.Length);
        Check.Equal((byte)5,roster.Settings.SemiRaidType);Check.Equal((ushort)0,roster.Settings.SemiRaidMode);
        Check.True(roster.Members.Select(m=>m.Identity.Character).SequenceEqual(new ushort[]{1,2,3,4}));
        Check.True(!(await world.SetAsync(leader,settings with {SemiRaidMode=2,Capacity=1})).Accepted);
    }
    private sealed record Publish(ImmutableArray<IModuleState> States) : SessionCommand;
    private sealed record Published(ImmutableArray<IModuleState> StateChanges) : IModuleOutcome {public string Status=>"Published";}
    private sealed class Executor : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {token.ThrowIfCancellationRequested();return ValueTask.FromResult(new CommandEffect("TestEvildomPlayer",new Published(((Publish)command).States)));}
    }
    private sealed class Player(GameSession session,LocalAccountSnapshot account,LocalChannelState channel) : IAsyncDisposable
    {
        public GameSession Session {get;}=session;
        public LocalAccountSnapshot Account {get;}=account;
        public LocalChannelState Channel {get;}=channel;
        public Task Modules(params IModuleState[] states)=>Session.SubmitAsync(new Publish(states.ToImmutableArray()));
        public static async Task<Player> Ready(ushort id)
        {
            var session=new GameSession(16,new Executor());
            var character=new LocalCharacter(id,0,"evildom"+id,0,100,0,1,new(ImmutableDictionary<string,long>.Empty),1,0,10,10,0,0,"")
                {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalGameplayProfile.Empty.Progression with {Hp=100}}};
            var account=new LocalAccountSnapshot("cloud:"+id,session.Id,1,LocalEntryPhase.Selected,[character],character);
            var channel=new LocalChannelState(LocalChannelKind.SpecialLobby,true,new(67,1,891,291,0))
                {SelectionGeneration=1,SpecialChannelId=54};
            var player=new Player(session,account,channel);await player.Modules(account,channel);return player;
        }
        public ValueTask DisposeAsync()=>Session.DisposeAsync();
    }
}
