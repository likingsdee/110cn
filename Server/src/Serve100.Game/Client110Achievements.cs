using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public enum Client110AchievementCondition { JobLevel, DungeonClear, QuestClear }

public sealed record Client110AchievementReward(int Kind, uint ItemId, uint Count);

public sealed record Client110AchievementTier(int Stage, int Threshold, int Points)
{
    public ImmutableArray<Client110AchievementReward> Rewards { get; init; } = [];
}

public sealed record Client110AchievementDefinition(int Id, int Category, int Subcategory,
    Client110AchievementCondition Condition, ImmutableHashSet<uint> Targets, ImmutableArray<Client110AchievementTier> Tiers);

public sealed record Client110AchievementCategory(int Id, int Parent, ImmutableArray<Client110AchievementTier> Tiers);

public sealed record Client110AchievementEntry(int Id, int Stage, int Progress);

public sealed record Client110AchievementProjection(int Points, ImmutableArray<Client110AchievementEntry> Categories,
    ImmutableArray<Client110AchievementEntry> Entries);

public sealed record Client110AchievementState
{
    public string CatalogHash { get; init; } = "";
    public ImmutableDictionary<int, int> Progress { get; init; } = ImmutableDictionary<int, int>.Empty;
    public ImmutableDictionary<int, int> ClaimedStages { get; init; } = ImmutableDictionary<int, int>.Empty;
}

public sealed class Client110AchievementCatalogChangedException()
    : Exception("The achievement catalog changed and requires an explicit migration");

public interface IClient110AchievementStore
{
    Task<Client110AchievementProjection> ReadClient110AchievementsAsync(LocalAccountSnapshot account, CancellationToken token);
    ValueTask<IPreparedCommandEffect> PrepareClient110AchievementProjectionAsync(LocalAccountSnapshot account, Client110AchievementProjectCommand request, CancellationToken token);
}

public sealed record Client110AchievementCatalog(ImmutableArray<Client110AchievementDefinition> Definitions,
    ImmutableArray<Client110AchievementCategory> Categories)
{
    public string ResourceHash { get; init; } = "";

    public Client110AchievementState Observe(Client110AchievementState state, LocalAccountSnapshot account,
        LocalCharacter? next = null, IReadOnlyList<uint>? settled = null, IReadOnlySet<uint>? cleared = null)
    {
        ImmutableDictionary<int, int> progress = state.Progress;
        foreach (var row in Definitions)
        {
            int previous = progress.GetValueOrDefault(row.Id);
            int value = row.Condition switch
            {
                Client110AchievementCondition.JobLevel => Math.Max(
                    account.Characters.Where(character => row.Targets.Contains(character.Job)).Select(character => (int)character.Level).DefaultIfEmpty().Max(),
                    next is not null && row.Targets.Contains(next.Job) ? next.Level : 0),
                Client110AchievementCondition.DungeonClear when settled is not null =>
                    checked(previous + settled.Count(row.Targets.Contains)),
                Client110AchievementCondition.QuestClear when cleared is not null && row.Targets.Overlaps(cleared) => 1,
                _ => previous
            };
            value = Math.Min(value, row.Tiers[^1].Threshold);
            if (value > previous)
                progress = progress.SetItem(row.Id, value);
        }
        return ReferenceEquals(progress, state.Progress) ? state : state with { Progress = progress };
    }

    public (Client110AchievementState State, ImmutableArray<Client110AchievementReward> Rewards) Claim(
        Client110AchievementState state, LocalAccountSnapshot account, int kind, int selector)
    {
        var before = Project(state, account);
        var claimed = state.ClaimedStages;
        var rewards = ImmutableArray.CreateBuilder<Client110AchievementReward>();
        foreach (var definition in Definitions.Where(row => kind == 1 && row.Subcategory == selector || kind == 2 && row.Id == selector))
        {
            int completed = claimed.GetValueOrDefault(definition.Id);
            int amount = state.Progress.GetValueOrDefault(definition.Id);
            foreach (var tier in definition.Tiers.Skip(completed).TakeWhile(row => row.Threshold <= amount))
            {
                claimed = claimed.SetItem(definition.Id, tier.Stage);
                rewards.AddRange(tier.Rewards);
            }
        }
        if (ReferenceEquals(claimed, state.ClaimedStages))
            throw new InvalidDataException("There is no earned achievement stage to claim");

        var updated = state with { ClaimedStages = claimed };
        var after = Project(updated, account);
        foreach (var category in Categories)
        {
            int first = before.Categories.Single(row => row.Id == category.Id).Stage;
            int last = after.Categories.Single(row => row.Id == category.Id).Stage;
            foreach (var tier in category.Tiers.Where(tier => tier.Stage >= first && tier.Stage < last))
                rewards.AddRange(tier.Rewards);
        }
        return (updated, rewards.ToImmutable());
    }

    public Client110AchievementProjection Project(Client110AchievementState state, LocalAccountSnapshot account)
    {
        var progress = Observe(state, account).Progress;
        var totals = new Dictionary<int, int>();
        var entries = ImmutableArray.CreateBuilder<Client110AchievementEntry>(Definitions.Length);
        int score = 0;
        foreach (var row in Definitions)
        {
            int amount = progress.GetValueOrDefault(row.Id);
            int completed = state.ClaimedStages.GetValueOrDefault(row.Id);
            if (completed < 0 || completed > row.Tiers.Length)
                throw new InvalidDataException("Invalid persisted achievement stage");
            int points = row.Tiers.Take(completed).Sum(tier => tier.Points);
            score = checked(score + points);
            totals[row.Category] = checked(totals.GetValueOrDefault(row.Category) + points);
            totals[row.Subcategory] = checked(totals.GetValueOrDefault(row.Subcategory) + points);
            entries.Add(new(row.Id, completed + 1, amount));
        }
        return new(score, Categories.Select(category =>
        {
            int points = category.Parent == 0 && category.Id == 1 ? score : totals.GetValueOrDefault(category.Id);
            return new Client110AchievementEntry(category.Id, 1 + category.Tiers.Count(tier => points >= tier.Threshold), points);
        }).ToImmutableArray(), entries.ToImmutable());
    }

    public static HashSet<uint> NewQuests(LocalCharacter previous, LocalCharacter next, LocalAssetsSnapshot before, LocalAssetsSnapshot after)
    {
        if (before.Receipts == after.Receipts)
            return [];
        var completed = new HashSet<uint>();
        foreach (var receipt in LocalReceiptChanges.NewReceipts(before, after))
        {
            if (receipt.Revision == 0 && receipt.Key.StartsWith("quest:", StringComparison.Ordinal)
                && JsonSerializer.Deserialize<LocalQuestCompletionReceipt>(receipt.Result) is { } result
                && receipt.Key == LocalExpertJobRules.QuestCompletionKey(next.Gameplay, result.QuestId)
                && previous.Gameplay.Quests.Cleared.GetValueOrDefault(result.QuestId) == 0
                && next.Gameplay.Quests.Cleared.GetValueOrDefault(result.QuestId) > 0)
                completed.Add(result.QuestId);
        }
        return completed;
    }

    public static IReadOnlyList<uint> NewSettlements(LocalAccountSnapshot account, LocalAssetsSnapshot before, LocalAssetsSnapshot after)
    {
        if (before.Receipts == after.Receipts)
            return [];
        var dungeons = new List<uint>();
        foreach (var receipt in LocalReceiptChanges.NewReceipts(before, after))
        {
            if (receipt.Revision != 0 || !receipt.Key.StartsWith("dungeon-settlement:v1:", StringComparison.Ordinal)
                || !receipt.Key.EndsWith(":result", StringComparison.Ordinal))
                continue;
            if (JsonSerializer.Deserialize<LocalDungeonSettlementReceiptInput>(receipt.Input) is { } input
                && input.Owner == account.OwnerGuid && input.Epoch == account.Epoch && input.CharacterId == before.CharacterId
                && receipt.Key == $"dungeon-settlement:v1:{input.Owner:N}:{input.Epoch}:{input.CharacterId}:{input.RunId:N}:result"
                && JsonSerializer.Deserialize<LocalDungeonSettlementReceiptResult>(receipt.Result) is not null)
                dungeons.Add(input.Dungeon);
        }
        return dungeons;
    }
}

public sealed record Client110AchievementProjectCommand(int Kind = 0, int Selector = 0) : SessionCommand;

public sealed record Client110AchievementOutcome(Client110AchievementProjection? Projection, string? Reason = null,
    LocalAccountSnapshot? Account = null, LocalAssetsSnapshot? Assets = null) : IModuleOutcome
{
    public string Status => Projection is not null ? "Applied" : "Rejected";
    public ImmutableArray<IModuleState> StateChanges => Account is not null && Assets is not null ? [Account, Assets] : [];
}

public sealed class Client110AchievementExecutor(IClient110AchievementStore store, ICommandExecutor inner) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
    {
        if (command is not Client110AchievementProjectCommand request)
            return await inner.ExecuteAsync(command, context, token);
        if (context.Snapshot.Get<LocalAccountSnapshot>() is not { Phase: LocalEntryPhase.TownReady, Selected: not null } account
            || !LocalEntryRules.Owns(account, context.SessionId)
            || request.Kind != 0 && !Client110ReturnRules.CanInteract(account, context.Snapshot))
            return Reject("Achievement account lease is unavailable");
        try
        {
            var prepared = await store.PrepareClient110AchievementProjectionAsync(account, request, token);
            return new("Client110Achievement", Prepared: prepared);
        }
        catch (LocalEntryLeaseException) { return Reject("Achievement account lease changed"); }
        catch (LocalEntryPersistenceException error) { return Reject(error.Phase); }
        catch (InvalidDataException error) { return Reject(error.Message); }
        catch (Client110AchievementCatalogChangedException error) { return Reject(error.Message); }
    }

    private static CommandEffect Reject(string reason) => new("Client110Achievement", new Client110AchievementOutcome(null, reason));
}
