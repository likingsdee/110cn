using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record Client110ItemDictionaryBookmarkState
{
    public const int MaximumPerCategory = 100;
    public static Client110ItemDictionaryBookmarkState Empty { get; } = new();

    public ImmutableSortedDictionary<short, ImmutableArray<uint>> Categories { get; init; } =
        ImmutableSortedDictionary<short, ImmutableArray<uint>>.Empty;

    public Client110ItemDictionaryBookmarkState Apply(byte operation, short category, uint itemId)
    {
        var current = Categories.TryGetValue(category, out var existing) ? existing : ImmutableArray<uint>.Empty;
        switch (operation)
        {
            case 1: // Add
                if (itemId == 0 || current.Contains(itemId) || current.Length >= MaximumPerCategory)
                    return this;
                return this with { Categories = Categories.SetItem(category, current.Add(itemId)) };
            case 2: // Remove
                if (itemId == 0 || !current.Contains(itemId))
                    return this;
                var removed = current.Remove(itemId);
                return removed.IsEmpty
                    ? this with { Categories = Categories.Remove(category) }
                    : this with { Categories = Categories.SetItem(category, removed) };
            case 4: // Clear category
                return Categories.ContainsKey(category)
                    ? this with { Categories = Categories.Remove(category) }
                    : this;
            default:
                return this;
        }
    }
}

public sealed record Client110ItemDictionaryBookmarkSyncCommand() : SessionCommand;
public sealed record Client110ItemDictionaryBookmarkCommand(byte Operation, byte Category, uint ItemId, byte Flag) : SessionCommand;

public sealed record Client110ItemDictionaryBookmarkOutcome(
    ushort Error,
    Client110ItemDictionaryBookmarkState State,
    string? Reason = null) : IModuleOutcome
{
    public string Status => Error == 0 ? "Applied" : "Rejected";
    public ImmutableArray<IModuleState> StateChanges => [];
}

public interface IClient110ItemDictionaryBookmarkStore
{
    Task<Client110ItemDictionaryBookmarkState> ReadItemDictionaryBookmarksAsync(LocalAccountSnapshot expected, CancellationToken token);
    Task<Client110ItemDictionaryBookmarkState> UpdateItemDictionaryBookmarksAsync(LocalAccountSnapshot expected, byte operation, short category, uint itemId, CancellationToken token);
}

public sealed class Client110ItemDictionaryBookmarkExecutor(
    IClient110ItemDictionaryBookmarkStore store,
    ICommandExecutor inner) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
    {
        if (command is not (Client110ItemDictionaryBookmarkSyncCommand or Client110ItemDictionaryBookmarkCommand))
            return await inner.ExecuteAsync(command, context, token);

        var account = context.Snapshot.Get<LocalAccountSnapshot>() ?? LocalAccountSnapshot.Empty(context.SessionId);
        if (!LocalEntryRules.Owns(account, context.SessionId))
            throw new LocalEntryLeaseException();
        if (account.Selected is null)
            return new("Client110ItemDictionaryBookmark", new Client110ItemDictionaryBookmarkOutcome(3, Client110ItemDictionaryBookmarkState.Empty, "No character selected"));

        try
        {
            var state = command switch
            {
                Client110ItemDictionaryBookmarkSyncCommand => await store.ReadItemDictionaryBookmarksAsync(account, token),
                Client110ItemDictionaryBookmarkCommand req when req.Operation == 3 => await store.ReadItemDictionaryBookmarksAsync(account, token),
                Client110ItemDictionaryBookmarkCommand req => await store.UpdateItemDictionaryBookmarksAsync(account, req.Operation, req.Category, req.ItemId, token),
                _ => Client110ItemDictionaryBookmarkState.Empty
            };
            return new("Client110ItemDictionaryBookmark", new Client110ItemDictionaryBookmarkOutcome(0, state));
        }
        catch (LocalEntryPersistenceException error)
        {
            return new("Client110ItemDictionaryBookmark", new Client110ItemDictionaryBookmarkOutcome(3, Client110ItemDictionaryBookmarkState.Empty, error.Message));
        }
    }
}
