using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class LocalEntryTests
{
    private static async Task TownChannelReadyAfterNativeOpening()
    {
        var owner=Guid.NewGuid();
        var character=new LocalCharacter(1,0,"TOWN",0,100,0,1,new(ImmutableDictionary<string,long>.Empty),
            38,1,450,234,5,0,new string('A',64))
            {Gameplay=LocalGameplayProfile.Empty with {Tutorial=new LocalTutorialProgress(0,new string('A',64),new(38,1,450,234,5),Completed:true)}};
        var account=new LocalAccountSnapshot("local",owner,7,LocalEntryPhase.Selected,[character],character);
        var channel=new LocalChannelState(LocalChannelKind.Town);
        var context=new CommandContext(owner,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot),account).Add(typeof(LocalChannelState),channel)));
        var effect=await new LocalEntryExecutor(new PositionStore(account),new NoTemplates()).ExecuteAsync(
            new LocalTownSyncCommand(),context,default);
        using var prepared=effect.Prepared??throw new InvalidOperationException("Completed C120 must prepare town entry");
        var entered=(LocalEntryOutcome)prepared.Success.Outcome!;
        Check.Equal(LocalEntryStatus.TownEntered,entered.Status);
        Check.True(entered.Channel is {Kind:LocalChannelKind.Town,Ready:true});
        Check.Equal(LocalCommercePlacement.Town,LocalDungeonCommerceRules.Placement(entered.State,
            LocalDungeonState.Empty,null,null,entered.Channel));
    }

    private static async Task DuplicatePosition()
    {
        var owner = Guid.NewGuid();
        var character = new LocalCharacter(1, 0, "MOVE", 0, 100, 0, 1,
            new(ImmutableDictionary<string, long>.Empty), 1, 0, 100, 200, 5, 0, new string('A', 64), WireTail: 100);
        var account = new LocalAccountSnapshot("local", owner, 7, LocalEntryPhase.TownReady, [character], character);
        var changedStore = new PositionStore(account);
        var changed = await new LocalEntryExecutor(changedStore, new NoTemplates()).ExecuteAsync(
            new LocalPositionCommand(101, 202, 1), Context(owner, account), default);
        using (var prepared = changed.Prepared ?? throw new InvalidOperationException("A changed position must prepare a write"))
            Check.Equal(LocalEntryStatus.PositionSaved, ((LocalEntryOutcome)prepared.Success.Outcome!).Status);
        Check.Equal(1, changedStore.Saves);

        var moved = character with { X = 101, Y = 202, Revision = 2 };
        var movedAccount = account with { Characters = [moved], Selected = moved };
        var duplicateStore = new PositionStore(movedAccount);
        var duplicate = await new LocalEntryExecutor(duplicateStore, new NoTemplates()).ExecuteAsync(
            new LocalPositionCommand(101, 202, 1), Context(owner, movedAccount), default);
        Check.True(duplicate.Prepared is null);
        Check.Equal(LocalEntryStatus.PositionSaved, ((LocalEntryOutcome)duplicate.Outcome!).Status);
        Check.Equal(0, duplicateStore.Saves);
    }

    private static CommandContext Context(Guid owner, LocalAccountSnapshot account)
        => new(owner, new(true, 0, null,
            ImmutableDictionary<Type, IModuleState>.Empty.Add(typeof(LocalAccountSnapshot), account)));

    private sealed class NoTemplates : ILocalCharacterTemplates
    {
        public LocalCharacterTemplate? Get(byte job) => null;
    }

    private sealed class PositionStore(LocalAccountSnapshot current) : ILocalEntryStore
    {
        public int Saves { get; private set; }

        public Task InitializeLocalEntryAsync(CancellationToken token) => Task.CompletedTask;

        public Task<LocalAccountSnapshot> ReadLocalEntryAsync(Guid owner, long epoch, CancellationToken token)
            => Task.FromResult(current);

        public Task<bool> IsLocalEntryCurrentAsync(LocalAccountSnapshot expected, CancellationToken token)
            => Task.FromResult(true);

        public Task ValidateLocalCharacterAsync(LocalAccountSnapshot expected, CancellationToken token)
        {
            if (expected.OwnerGuid != current.OwnerGuid || expected.Epoch != current.Epoch ||
                expected.Phase != current.Phase || expected.Selected?.Id != current.Selected?.Id ||
                expected.Selected?.Revision != current.Selected?.Revision)
                throw new LocalEntryLeaseException();
            return Task.CompletedTask;
        }

        public ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid owner, CancellationToken token)
            => throw new NotSupportedException();

        public ValueTask<IPreparedLocalEntryWrite> PrepareCreateAsync(LocalAccountSnapshot expected, string name,
            LocalCharacterTemplate template, uint created, CancellationToken token)
            => throw new NotSupportedException();

        public ValueTask<IPreparedLocalEntryWrite> PrepareSaveAsync(LocalAccountSnapshot expected,
            LocalAccountSnapshot next, bool releaseOwner, CancellationToken token)
        {
            Saves++;
            return new(new Write(next));
        }

        public ValueTask<IPreparedLocalEntryWrite> PrepareTownArrivalAsync(LocalAccountSnapshot expected,
            LocalAccountSnapshot next, ImmutableArray<LocalQuestDefinition> definitions, CancellationToken token)
        {
            Saves++;
            return new(new Write(next));
        }

        public Task ReleaseOwnerAsync(Guid owner, CancellationToken token) => Task.CompletedTask;
    }

    private sealed class Write(LocalAccountSnapshot proposed) : IPreparedLocalEntryWrite
    {
        public LocalAccountSnapshot Proposed { get; } = proposed;
        public void Commit() { }
        public void Dispose() { }
    }
}
