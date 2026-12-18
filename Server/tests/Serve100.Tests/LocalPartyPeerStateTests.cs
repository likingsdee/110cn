using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static class LocalPartyPeerStateTests
{
    private static readonly LocalPartyPeerEndpoint Endpoint=new(0x0101A8C0,0x086433C6,7000,2,1200);
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Party peer registration validates unselected owner and selected character without persistence",OwnerAndCharacter);
        yield return("Party peer registration replay preserves peer reference version and empty effect",Replay);
        yield return("Party peer registration refuses invalid addresses port and MTU without publishing or saving",InvalidEndpoints);
        yield return("Party peer registration rejects retired owners and preserves validation exceptions without publication",OwnerFailures);
        yield return("Party peer registration cancellation prevents late validated publication and leaves its owner usable",Cancellation);
        yield return("Party peer registration remains valid for a new character selection on the same owner session",Reselection);
    }

    private static async Task OwnerAndCharacter()
    {
        await using var fixture=await Fixture.Create(selected:false);
        var registered=await fixture.Register();
        Check.Equal("Registered",registered.Status);Check.Equal(1,fixture.Store.OwnerChecks);Check.Equal(0,fixture.Store.CharacterChecks);
        Check.Equal(0,fixture.Store.Reads);Check.Equal(0,fixture.Store.Writes);
        var peer=fixture.Session.Snapshot.Get<LocalPartyPeerState>()!;
        Check.Equal(fixture.Session.Id,peer.Owner);Check.Equal(fixture.Account.Epoch,peer.Epoch);Check.Equal(1L,peer.Version);
        Check.Equal(Endpoint,peer.Endpoint);
        await fixture.Select(1,1);
        var updated=await fixture.Register(Endpoint with {Port=7001});
        Check.Equal("Registered",updated.Status);Check.Equal(1,fixture.Store.OwnerChecks);Check.Equal(1,fixture.Store.CharacterChecks);
        Check.Equal(0,fixture.Store.Reads);Check.Equal(0,fixture.Store.Writes);
        Check.Equal(2L,fixture.Session.Snapshot.Get<LocalPartyPeerState>()!.Version);
    }

    private static async Task Replay()
    {
        await using var fixture=await Fixture.Create();
        await fixture.Register();var peer=fixture.Session.Snapshot.Get<LocalPartyPeerState>()!;
        var before=fixture.Session.Snapshot.Get<LocalAccountSnapshot>();
        var replay=await fixture.Register();var outcome=(LocalPartyPeerOutcome)replay.Outcome!;
        Check.True(outcome.Accepted&&!outcome.Changed&&outcome.StateChanges.IsEmpty);
        Check.True(ReferenceEquals(peer,outcome.Peer));Check.True(ReferenceEquals(peer,fixture.Session.Snapshot.Get<LocalPartyPeerState>()));
        Check.True(ReferenceEquals(before,fixture.Session.Snapshot.Get<LocalAccountSnapshot>()));
        Check.Equal(1L,peer.Version);Check.Equal(2,fixture.Store.CharacterChecks);Check.Equal(0,fixture.Store.Writes);
    }

    private static async Task InvalidEndpoints()
    {
        await using var fixture=await Fixture.Create();
        var invalid=new[]{Endpoint with {InnerAddress=0},Endpoint with {OuterAddress=0},
            Endpoint with {InnerAddress=0x010203E0},Endpoint with {OuterAddress=uint.MaxValue},
            Endpoint with {Port=0},Endpoint with {Mtu=67},Endpoint with {Mtu=65508}};
        foreach(var endpoint in invalid)
        {
            var result=await fixture.Register(endpoint);var rejected=(LocalPartyPeerOutcome)result.Outcome!;
            Check.True(!rejected.Accepted&&!rejected.Changed&&rejected.Peer is null&&rejected.StateChanges.IsEmpty);
            Check.True(fixture.Session.Snapshot.Get<LocalPartyPeerState>() is null);
        }
        await fixture.Register();var original=fixture.Session.Snapshot.Get<LocalPartyPeerState>()!;
        foreach(var endpoint in invalid)
        {
            Check.Equal("Rejected",(await fixture.Register(endpoint)).Status);
            Check.True(ReferenceEquals(original,fixture.Session.Snapshot.Get<LocalPartyPeerState>()));
        }
        Check.Equal(0,fixture.Store.Reads);Check.Equal(0,fixture.Store.Writes);
        Check.Equal(invalid.Length*2+1,fixture.Store.CharacterChecks);
    }

    private static async Task OwnerFailures()
    {
        await using var fixture=await Fixture.Create();
        var account=fixture.Account;
        foreach(var error in new Exception[]{new LocalEntryLeaseException(),new IOException("peer validation unavailable")})
        {
            fixture.Store.Validation=()=>Task.FromException(error);
            Exception? observed=null;
            try {await fixture.Register();}catch(Exception actual){observed=actual;}
            Check.True(ReferenceEquals(error,observed));
            Check.True(fixture.Session.Snapshot.Get<LocalPartyPeerState>() is null);
            Check.True(ReferenceEquals(account,fixture.Session.Snapshot.Get<LocalAccountSnapshot>()));
            Check.Equal(0,fixture.Store.Writes);
        }
        fixture.Store.Validation=null;
        await fixture.Publish(account with {OwnerGuid=Guid.NewGuid()});
        int validations=fixture.Store.CharacterChecks;
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{await fixture.Register();});
        Check.Equal(validations,fixture.Store.CharacterChecks);
        Check.True(fixture.Session.Snapshot.Get<LocalPartyPeerState>() is null);
    }

    private static async Task Cancellation()
    {
        await using var fixture=await Fixture.Create();
        var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Store.Validation=async()=>{entered.TrySetResult();await release.Task;};
        using var cancellation=CancellationTokenSource.CreateLinkedTokenSource(fixture.Token);
        var pending=fixture.Session.SubmitAsync(new LocalPartyPeerRegisterCommand(Endpoint),cancellation.Token);
        try
        {
            await entered.Task.WaitAsync(fixture.Token);cancellation.Cancel();
            await Check.ThrowsAsync<OperationCanceledException>(async()=>{await pending;});
        }
        finally {release.TrySetResult();}
        await fixture.Session.SubmitAsync(new ObserveFrameCommand("peer-after-cancel"),fixture.Token);
        Check.True(fixture.Session.Snapshot.Active);Check.True(fixture.Session.Snapshot.Get<LocalPartyPeerState>() is null);
        Check.Equal(0,fixture.Store.Writes);Check.Equal(1,fixture.Store.CharacterChecks);
        fixture.Store.Validation=null;Check.Equal("Registered",(await fixture.Register()).Status);
    }

    private static async Task Reselection()
    {
        await using var fixture=await Fixture.Create();
        await fixture.Register();var peer=fixture.Session.Snapshot.Get<LocalPartyPeerState>()!;
        var previous=LocalPartyIdentity.CaptureSelection(fixture.Session,19)!;
        Check.True(LocalPartyPeerState.Ready(previous));
        await fixture.Select(2,2);
        var current=LocalPartyIdentity.CaptureSelection(fixture.Session,19)!;
        Check.True(!LocalPartyPeerState.Ready(previous));Check.True(LocalPartyPeerState.Ready(current));
        Check.True(previous.Owner==current.Owner&&previous.Epoch==current.Epoch&&previous.Character!=current.Character);
        var replay=(LocalPartyPeerOutcome)(await fixture.Register()).Outcome!;
        Check.True(replay.Accepted&&!replay.Changed);Check.True(ReferenceEquals(peer,replay.Peer));Check.Equal(1L,peer.Version);
        Check.Equal(0,fixture.Store.OwnerChecks);Check.Equal(2,fixture.Store.CharacterChecks);Check.Equal(0,fixture.Store.Writes);
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly CancellationTokenSource _deadline=new(TimeSpan.FromSeconds(5));
        public readonly Store Store=new();
        public GameSession Session {get;}
        public CancellationToken Token=>_deadline.Token;
        public LocalAccountSnapshot Account=>Session.Snapshot.Get<LocalAccountSnapshot>()!;
        private Fixture()=>Session=new(8,new Publisher(new LocalEntryExecutor(Store,new Templates())));
        public static async Task<Fixture> Create(bool selected=true)
        {
            var fixture=new Fixture();
            try
            {
                LocalCharacter Character(ushort id)=>new(id,checked((byte)(id-1)),"PeerMember"+id,0,10,0,1,
                    new(ImmutableDictionary<string,long>.Empty),38,0,400,300,0,0,new string('A',64));
                var first=Character(1);var second=Character(2);
                var account=new LocalAccountSnapshot("cloud:1000",fixture.Session.Id,7,
                    selected?LocalEntryPhase.TownReady:LocalEntryPhase.CharacterList,[first,second],selected?first:null);
                await fixture.Publish(account,new LocalChannelState(LocalChannelKind.Town){SelectionGeneration=selected?1:0});
                return fixture;
            }
            catch {await fixture.DisposeAsync();throw;}
        }
        public Task Publish(params IModuleState[] states)=>Session.SubmitAsync(new PublishCommand(states.ToImmutableArray()),Token);
        public Task Select(ushort id,long generation)=>Publish(Account with {Phase=LocalEntryPhase.TownReady,
            Selected=Account.Characters.Single(character=>character.Id==id)},new LocalChannelState(LocalChannelKind.Town){SelectionGeneration=generation});
        public Task<SessionResult> Register(LocalPartyPeerEndpoint? endpoint=null)
            =>Session.SubmitAsync(new LocalPartyPeerRegisterCommand(endpoint??Endpoint),Token);
        public async ValueTask DisposeAsync(){try{await Session.DisposeAsync();}finally{_deadline.Dispose();}}
    }
    private sealed class Templates : ILocalCharacterTemplates {public LocalCharacterTemplate? Get(byte job)=>null;}
    private sealed record PublishCommand(ImmutableArray<IModuleState> States) : SessionCommand;
    private sealed record Published(ImmutableArray<IModuleState> StateChanges) : IModuleOutcome {public string Status=>"Published";}
    private sealed class Publisher(ICommandExecutor inner) : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is PublishCommand seed?ValueTask.FromResult(new CommandEffect("PeerTestSeed",new Published(seed.States)))
                :inner.ExecuteAsync(command,context,token);
    }
    private sealed class Store : ILocalEntryStore
    {
        public int OwnerChecks,CharacterChecks,Reads,Writes;
        public Func<Task>? Validation;
        public Task ValidateLocalOwnerAsync(LocalAccountSnapshot expected,CancellationToken token)
        {OwnerChecks++;return Validation?.Invoke()??Task.CompletedTask;}
        public Task ValidateLocalCharacterAsync(LocalAccountSnapshot expected,CancellationToken token)
        {CharacterChecks++;return Validation?.Invoke()??Task.CompletedTask;}
        public Task InitializeLocalEntryAsync(CancellationToken token)=>Task.CompletedTask;
        public Task<LocalAccountSnapshot> ReadLocalEntryAsync(Guid owner,long epoch,CancellationToken token)
        {Reads++;throw new InvalidOperationException("Peer registration must use the owner or character validation path");}
        public ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid owner,CancellationToken token)=>Write();
        public ValueTask<IPreparedLocalEntryWrite> PrepareCreateAsync(LocalAccountSnapshot expected,string name,LocalCharacterTemplate template,uint created,CancellationToken token)=>Write();
        public ValueTask<IPreparedLocalEntryWrite> PrepareSaveAsync(LocalAccountSnapshot expected,LocalAccountSnapshot next,bool releaseOwner,CancellationToken token)=>Write();
        public Task ReleaseOwnerAsync(Guid owner,CancellationToken token){Writes++;throw new InvalidOperationException("Peer registration cannot release its owner");}
        private ValueTask<IPreparedLocalEntryWrite> Write(){Writes++;throw new InvalidOperationException("Peer registration cannot open a prepared writer");}
    }
}
