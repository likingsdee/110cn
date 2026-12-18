using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class Client110FriendTests
{
    public static IEnumerable<(string Name, Func<Task> Run)> MySqlCases()
    {
        yield return ("110CN friends persist in MySQL across cold read and roll back an uncommitted removal", MySqlPersistenceAsync);
    }

    private static async Task MySqlPersistenceAsync()
    {
        await using var database = await MySqlTestDatabase.CreateAsync();
        await using var lease = await MySqlLocalEntryTests.Activate(database);
        var store = new MySqlStateStore(lease);
        await store.InitializeLocalEntryAsync(default);
        await using var session = new GameSession(16, new LocalClient110FriendExecutor(store, store, store, new SeedExecutor()));
        var owner = await CreateAsync("cloud:200", "Sender", session.Id);
        var target = await CreateAsync("cloud:201", "Friend", Guid.NewGuid());
        var identity = LocalClient110FriendIdentity.From(1, target, target.Selected!);
        await session.SubmitAsync(new Seed(owner, await store.ReadAssetsAsync(owner, default)));
        var added = await session.SubmitAsync(new LocalClient110FriendCommand(LocalClient110FriendAction.Add, 1, "Friend"));
        var result = (LocalClient110FriendOutcome)added.Outcome!;
        Check.Equal(LocalClient110FriendStatus.Added, result.Status);

        await database.Factory.ClearPoolAsync();
        var cold = new MySqlStateStore(lease);
        var saved = await cold.ReadLocalEntryAsync(owner.OwnerGuid, owner.Epoch, default);
        Check.Equal(identity, saved.Selected!.Gameplay.Client110Friends!.Value.Single());
        var targets = await cold.ReadClient110FriendTargetsAsync([identity.Character], default);
        Check.True(identity.Matches(targets.Single().Account, targets.Single().Character, 1));

        var before = await cold.ReadAssetsAsync(saved, default);
        var selected = saved.Selected!;
        var removed = selected with { Gameplay = selected.Gameplay with { Client110Friends = [] } };
        using (var rollback = await cold.PrepareGameplayChangeAsync(saved, before, removed, before, default))
            Check.Equal(0, rollback.ProposedAccount.Selected!.Gameplay.Client110Friends!.Value.Length);

        await database.Factory.ClearPoolAsync();
        cold = new MySqlStateStore(lease);
        var after = await cold.ReadLocalEntryAsync(saved.OwnerGuid, saved.Epoch, default);
        Check.Equal(saved.Selected!.Revision, after.Selected!.Revision);
        Check.Equal(identity, after.Selected.Gameplay.Client110Friends!.Value.Single());

        async Task<LocalAccountSnapshot> CreateAsync(string accountName, string name, Guid sessionId)
        {
            LocalAccountSnapshot account;
            using (var login = await store.PrepareLoginAsync(sessionId, accountName, default))
            {
                login.Commit();
                account = login.Proposed;
            }
            using (var list = await store.PrepareSaveAsync(account, account with { Phase = LocalEntryPhase.CharacterList }, false, default))
            {
                list.Commit();
                account = list.Proposed;
            }
            var template = new LocalEntryTests.SyntheticTemplates().Get(0)! with { SourceHash = new string('A', 64) };
            using (var create = await store.PrepareCreateAsync(account, name, template, 1, default))
            {
                create.Commit();
                account = create.Proposed;
            }
            using var select = await store.PrepareSaveAsync(account,
                account with { Phase = LocalEntryPhase.TownReady, Selected = account.Characters.Single() }, false, default);
            select.Commit();
            return select.Proposed;
        }
    }
}
