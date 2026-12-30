using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Serve100.Game;

public sealed record Client110MonsterGradeRequirement(int CurrentGrade, int PieceNo, int RequiredCount);

public sealed record Client110MonsterDefinition(
    int No,
    int GroupNo,
    int DropDataNo,
    ImmutableArray<Client110MonsterGradeRequirement> Grades,
    ImmutableHashSet<uint> MonsterCodes,
    ImmutableHashSet<uint> DungeonIds)
{
    public int MaxGrade => Grades.IsDefaultOrEmpty ? 0 : Grades.Max(g => g.CurrentGrade);

    public Client110MonsterGradeRequirement? RequirementForGrade(int grade)
    {
        foreach (var req in Grades)
        {
            if (req.CurrentGrade == grade)
                return req;
        }
        return null;
    }
}

public sealed record Client110MonsterRefineOutcome(int GradeDelta, int Weight);

public sealed record Client110MonsterPieceDefinition(
    int No,
    int Grade,
    int CollectionNo,
    ImmutableArray<uint> LinkedStackableIds,
    uint RefineBoosterId,
    uint RefineFailDummyId,
    uint RefineSuccessDummyId,
    uint RefineGreatSuccessDummyId,
    uint RefineSuperSuccessDummyId,
    int RefineReturnCostRate,
    int RefineCost,
    int DecomposeReturnRate,
    int DecomposeCost,
    ImmutableArray<Client110MonsterRefineOutcome> RefineWeights);

public sealed record Client110MonsterGroupRewardStep(ushort Step, int RequiredStars, uint ItemId, uint Count);

public sealed record Client110MonsterGroupDefinition(
    int GroupNo,
    int RewardNo,
    ImmutableArray<int> CollectionNos,
    ImmutableArray<Client110MonsterGroupRewardStep> Rewards);

public sealed record Client110MonsterDropCandidate(int CollectionNo, int PieceNo, uint StackableId, int Weight);

public sealed record Client110MonsterDropTable(
    uint BoosterId,
    uint FailDummyId,
    int TotalWeight,
    ImmutableArray<Client110MonsterDropCandidate> Candidates);

public sealed record Client110MonsterDropEntry(uint BoosterId, uint FailDummyId);

public sealed record Client110BakalPieceReward(int DrawCount, Client110MonsterDropTable Pool)
{
    public ImmutableArray<int> Draw(Func<int, int> roll)
    {
        var pieces = ImmutableArray.CreateBuilder<int>(DrawCount);
        for (int i = 0; i < DrawCount; i++)
        {
            var hit = Client110MonsterCollectionRules.RollDungeonDrop(Pool, roll)
                ?? throw new InvalidDataException("Invalid Bakal monster piece pool");
            pieces.Add(hit.PieceNo);
        }
        return pieces.MoveToImmutable();
    }
}

public sealed record Client110MonsterCollectionCatalog(
    ImmutableDictionary<int, Client110MonsterDefinition> Monsters,
    ImmutableDictionary<int, Client110MonsterPieceDefinition> Pieces,
    ImmutableDictionary<int, ImmutableArray<Client110MonsterPieceDefinition>> PiecesByCollection,
    ImmutableDictionary<uint, int> StackableToPieceNo,
    ImmutableDictionary<int, Client110MonsterGroupDefinition> Groups,
    ImmutableDictionary<(uint DungeonId, uint MonsterCode), ImmutableArray<int>> DungeonMonsterToCollections,
    ImmutableDictionary<(int DropDataNo, uint DungeonId, byte Difficulty), Client110MonsterDropEntry> DropEntries,
    ImmutableDictionary<(int DropDataNo, uint DungeonId, byte Difficulty), Client110MonsterDropTable> DropTables)
{
    public const int MaxPieceQuantity = 99999;
    public Client110BakalPieceReward? BakalReward { get; init; }

    public static Client110MonsterCollectionCatalog Empty { get; } = new(
        ImmutableDictionary<int, Client110MonsterDefinition>.Empty,
        ImmutableDictionary<int, Client110MonsterPieceDefinition>.Empty,
        ImmutableDictionary<int, ImmutableArray<Client110MonsterPieceDefinition>>.Empty,
        ImmutableDictionary<uint, int>.Empty,
        ImmutableDictionary<int, Client110MonsterGroupDefinition>.Empty,
        ImmutableDictionary<(uint DungeonId, uint MonsterCode), ImmutableArray<int>>.Empty,
        ImmutableDictionary<(int DropDataNo, uint DungeonId, byte Difficulty), Client110MonsterDropEntry>.Empty,
        ImmutableDictionary<(int DropDataNo, uint DungeonId, byte Difficulty), Client110MonsterDropTable>.Empty);

    public Client110MonsterPieceDefinition? FindPieceByGrade(int collectionNo, int grade)
    {
        if (!PiecesByCollection.TryGetValue(collectionNo, out var list))
            return null;
        foreach (var p in list)
        {
            if (p.Grade == grade)
                return p;
        }
        return null;
    }

    public Client110MonsterDropEntry? FindDropEntry(int dropDataNo, uint dungeonId, byte difficulty)
    {
        if (DropEntries.TryGetValue((dropDataNo, dungeonId, difficulty), out var exact))
            return exact;
        if (difficulty != 0 && DropEntries.TryGetValue((dropDataNo, dungeonId, 0), out var fallback))
            return fallback;
        return null;
    }

    public Client110MonsterDropTable? ResolveDropTable(int dropDataNo, uint dungeonId, byte difficulty)
    {
        if (DropTables.TryGetValue((dropDataNo, dungeonId, difficulty), out var exact))
            return exact;
        if (difficulty != 0 && DropTables.TryGetValue((dropDataNo, dungeonId, 0), out var fallback))
            return fallback;
        return null;
    }
}

public sealed record Client110MonsterCollectionProgress(
    int Grade,
    ImmutableSortedDictionary<int, int> Pieces)
{
    public static Client110MonsterCollectionProgress Empty { get; } = new(0, ImmutableSortedDictionary<int, int>.Empty);
}

public sealed record Client110MonsterCollectionState
{
    public static Client110MonsterCollectionState Empty { get; } = new();
    public ImmutableSortedDictionary<int, Client110MonsterCollectionProgress> Monsters { get; init; } =
        ImmutableSortedDictionary<int, Client110MonsterCollectionProgress>.Empty;
    public ImmutableSortedDictionary<int, ImmutableSortedSet<ushort>> ClaimedGroupRewards { get; init; } =
        ImmutableSortedDictionary<int, ImmutableSortedSet<ushort>>.Empty;

    public Client110MonsterCollectionProgress GetMonster(int collectionNo)
        => Monsters.TryGetValue(collectionNo, out var p) ? p : Client110MonsterCollectionProgress.Empty;

    public ImmutableSortedSet<ushort> GetClaimedSteps(int groupNo)
        => ClaimedGroupRewards.TryGetValue(groupNo, out var set) ? set : ImmutableSortedSet<ushort>.Empty;

    public int TotalGroupStars(Client110MonsterGroupDefinition group)
    {
        int total = 0;
        foreach (int colNo in group.CollectionNos)
        {
            if (Monsters.TryGetValue(colNo, out var p))
                total += Math.Max(0, p.Grade);
        }
        return total;
    }
}

public sealed record Client110MonsterPieceDelta(int CollectionNo, int PieceNo, int DeltaCount, byte SourceType);

public sealed record Client110MonsterCollectionSyncCommand() : SessionCommand;
public sealed record Client110MonsterCollectionConvertCommand(byte Mode, int CollectionNo, int PieceNo, int Count) : SessionCommand;
public sealed record Client110MonsterCollectionUpgradeCommand(int CollectionNo) : SessionCommand;
public sealed record Client110MonsterCollectionGroupRewardCommand(int GroupNo, int RewardStep) : SessionCommand;
public sealed record Client110MonsterPieceUseItemCommand(ushort Slot, uint Action) : SessionCommand;
public sealed record Client110MonsterPieceGrantCommand(int PieceNo, int Count, byte SourceType = 3) : SessionCommand;

public sealed record Client110MonsterCollectionOutcome(
    ushort Error,
    Client110MonsterCollectionState State,
    int UpdatedCollectionNo = 0,
    int UpdatedGroupNo = 0,
    byte ConversionResultFlag = 0,
    int ReturnedPieceCount = 0,
    ImmutableArray<Client110MonsterPieceDelta> PieceDeltas = default,
    int FailedPieceNo = 0,
    int FailedPieceCount = 0,
    LocalAccountSnapshot? Account = null,
    LocalAssetsSnapshot? BeforeAssets = null,
    LocalAssetsSnapshot? Assets = null,
    bool SentByMail = false,
    string? Reason = null) : IModuleOutcome
{
    public ImmutableArray<(int PieceNo, int Count)> OverflowPieces { get; init; } = [];
    public string Status => Error == 0 ? "Applied" : "Rejected";
    public ImmutableArray<IModuleState> StateChanges => Account is not null && Assets is not null ? [Account, Assets] : [];
}

public static class Client110MonsterCollectionRules
{
    public static int RollRefineDelta(Client110MonsterPieceDefinition piece, Func<int, int>? roll = null)
    {
        if (piece.RefineWeights.IsDefaultOrEmpty)
            return 1;
        int total = 0;
        foreach (var w in piece.RefineWeights)
            if (w.Weight > 0) total += w.Weight;
        if (total <= 0)
            return 1;
        int pick = roll is not null ? Math.Clamp(roll(total), 0, total - 1) : RandomNumberGenerator.GetInt32(total);
        int acc = 0;
        foreach (var w in piece.RefineWeights)
        {
            if (w.Weight <= 0) continue;
            acc += w.Weight;
            if (pick < acc)
                return w.GradeDelta;
        }
        return 0;
    }

    public static Client110MonsterDropCandidate? RollDungeonDrop(Client110MonsterDropTable table, Func<int, int>? roll = null)
    {
        if (table.TotalWeight <= 0 || table.Candidates.IsDefaultOrEmpty)
            return null;
        int pick = roll is not null ? Math.Clamp(roll(table.TotalWeight), 0, table.TotalWeight - 1) : RandomNumberGenerator.GetInt32(table.TotalWeight);
        int acc = 0;
        foreach (var c in table.Candidates)
        {
            if (c.Weight <= 0) continue;
            acc += c.Weight;
            if (pick < acc)
                return c;
        }
        return null;
    }

    public static (Client110MonsterCollectionState Next, byte ResultFlag, int ReturnedCount, ImmutableArray<Client110MonsterPieceDelta> Deltas)
        ApplyConversion(
            Client110MonsterCollectionCatalog catalog,
            Client110MonsterCollectionState state,
            byte mode,
            int collectionNo,
            int pieceNo,
            int count,
            Func<int, int>? roll = null)
    {
        if (count <= 0 || count > 9999)
            throw new LocalMonsterCollectionRefusal(3, "Invalid conversion count");
        if (!catalog.Monsters.ContainsKey(collectionNo))
            throw new LocalMonsterCollectionRefusal(3, $"Unknown monster collection {collectionNo}");
        if (!catalog.Pieces.TryGetValue(pieceNo, out var piece) || piece.CollectionNo != collectionNo)
            throw new LocalMonsterCollectionRefusal(3, $"Piece {pieceNo} does not belong to collection {collectionNo}");

        var progress = state.GetMonster(collectionNo);
        int owned = progress.Pieces.TryGetValue(pieceNo, out int curQty) ? curQty : 0;

        if (mode == 1) // Refine
        {
            if (piece.RefineCost <= 0 || piece.Grade >= 5)
                throw new LocalMonsterCollectionRefusal(3, $"Piece {pieceNo} cannot be refined");
            int totalCost = checked(piece.RefineCost * count);
            if (owned < totalCost)
                throw new LocalMonsterCollectionRefusal(0x72, $"Insufficient piece {pieceNo}: have {owned}, need {totalCost}");

            var pieces = progress.Pieces.SetItem(pieceNo, owned - totalCost);
            var gainedByPiece = new Dictionary<int, int>();
            int returned = 0;
            byte bestFlag = 1; // 1=failed, 2=success(+1), 3=great(+2), 4=super(+3)

            for (int i = 0; i < count; i++)
            {
                int deltaGrade = RollRefineDelta(piece, roll);
                if (deltaGrade <= 0)
                {
                    int ret = piece.RefineReturnCostRate > 0
                        ? Math.Max(0, piece.RefineCost * piece.RefineReturnCostRate / 100)
                        : 0;
                    returned += ret;
                }
                else
                {
                    int targetGrade = Math.Min(5, piece.Grade + deltaGrade);
                    var targetPiece = catalog.FindPieceByGrade(collectionNo, targetGrade)
                        ?? catalog.FindPieceByGrade(collectionNo, piece.Grade + 1)
                        ?? piece;
                    gainedByPiece[targetPiece.No] = gainedByPiece.TryGetValue(targetPiece.No, out int g) ? g + 1 : 1;
                    byte flag = (byte)(deltaGrade >= 3 ? 4 : deltaGrade == 2 ? 3 : 2);
                    if (flag > bestFlag) bestFlag = flag;
                }
            }

            if (returned > 0)
            {
                int cur = pieces.TryGetValue(pieceNo, out int v) ? v : 0;
                pieces = pieces.SetItem(pieceNo, Math.Min(Client110MonsterCollectionCatalog.MaxPieceQuantity, cur + returned));
            }

            var deltas = ImmutableArray.CreateBuilder<Client110MonsterPieceDelta>();
            foreach (var (targetPieceNo, addQty) in gainedByPiece.OrderBy(kv => kv.Key))
            {
                int cur = pieces.TryGetValue(targetPieceNo, out int v) ? v : 0;
                int actualAdd = Math.Min(addQty, Client110MonsterCollectionCatalog.MaxPieceQuantity - cur);
                if (actualAdd > 0)
                {
                    pieces = pieces.SetItem(targetPieceNo, cur + actualAdd);
                    deltas.Add(new(collectionNo, targetPieceNo, actualAdd, 1));
                }
            }

            var nextProgress = progress with { Pieces = pieces };
            return (state with { Monsters = state.Monsters.SetItem(collectionNo, nextProgress) }, bestFlag, returned, deltas.ToImmutable());
        }

        if (mode == 2) // Decompose
        {
            if (piece.DecomposeCost <= 0 || piece.DecomposeReturnRate <= 0 || piece.Grade <= 1)
                throw new LocalMonsterCollectionRefusal(3, $"Piece {pieceNo} cannot be decomposed");
            var lowerPiece = catalog.FindPieceByGrade(collectionNo, piece.Grade - 1)
                ?? throw new LocalMonsterCollectionRefusal(3, $"Lower grade piece not found for {pieceNo}");
            int totalCost = checked(piece.DecomposeCost * count);
            if (owned < totalCost)
                throw new LocalMonsterCollectionRefusal(0x72, $"Insufficient piece {pieceNo}: have {owned}, need {totalCost}");

            int gainQty = Math.Max(1, count * piece.DecomposeReturnRate / 100);
            var pieces = progress.Pieces.SetItem(pieceNo, owned - totalCost);
            int curLower = pieces.TryGetValue(lowerPiece.No, out int lv) ? lv : 0;
            int actualAdd = Math.Min(gainQty, Client110MonsterCollectionCatalog.MaxPieceQuantity - curLower);
            if (actualAdd <= 0)
                throw new LocalMonsterCollectionRefusal(3, $"Lower piece {lowerPiece.No} reached capacity");
            pieces = pieces.SetItem(lowerPiece.No, curLower + actualAdd);

            var nextProgress = progress with { Pieces = pieces };
            return (state with { Monsters = state.Monsters.SetItem(collectionNo, nextProgress) }, 2, 0, [new(collectionNo, lowerPiece.No, actualAdd, 2)]);
        }

        throw new LocalMonsterCollectionRefusal(3, $"Unsupported conversion mode {mode}");
    }

    public static Client110MonsterCollectionOutcome ApplyBakalReward(
        Client110MonsterCollectionCatalog catalog,
        Client110MonsterCollectionState state,
        ImmutableArray<int> pieces)
    {
        if (catalog.BakalReward is not { } reward || pieces.IsDefaultOrEmpty || pieces.Length != reward.DrawCount)
            throw new InvalidDataException("Invalid Bakal monster piece count");
        var deltas = ImmutableArray.CreateBuilder<Client110MonsterPieceDelta>();
        var failures = ImmutableArray.CreateBuilder<(int PieceNo, int Count)>();
        foreach (var group in pieces.GroupBy(p => p))
        {
            if (!reward.Pool.Candidates.Any(c => c.PieceNo == group.Key))
                throw new InvalidDataException("Invalid Bakal monster piece");
            var (next, added, overflow, colNo) = ApplyGrantPiece(catalog, state, group.Key, group.Count());
            state = next;
            if (added > 0) deltas.Add(new(colNo, group.Key, added, 3));
            if (overflow > 0) failures.Add((group.Key, overflow));
        }
        return new Client110MonsterCollectionOutcome(0, state, PieceDeltas: deltas.ToImmutable())
            { OverflowPieces = failures.ToImmutable() };
    }

    public static Client110MonsterCollectionState ApplyUpgrade(
        Client110MonsterCollectionCatalog catalog,
        Client110MonsterCollectionState state,
        int collectionNo)
    {
        if (!catalog.Monsters.TryGetValue(collectionNo, out var monster))
            throw new LocalMonsterCollectionRefusal(3, $"Unknown monster collection {collectionNo}");
        var progress = state.GetMonster(collectionNo);
        var req = monster.RequirementForGrade(progress.Grade);
        if (req is null || req.PieceNo <= 0 || req.RequiredCount <= 0)
            throw new LocalMonsterCollectionRefusal(3, $"Monster collection {collectionNo} is already at max grade {progress.Grade}");

        int owned = progress.Pieces.TryGetValue(req.PieceNo, out int cur) ? cur : 0;
        if (owned < req.RequiredCount)
            throw new LocalMonsterCollectionRefusal(0x72, $"Insufficient piece {req.PieceNo}: have {owned}, need {req.RequiredCount}");

        var nextPieces = progress.Pieces.SetItem(req.PieceNo, owned - req.RequiredCount);
        var nextProgress = new Client110MonsterCollectionProgress(progress.Grade + 1, nextPieces);
        return state with { Monsters = state.Monsters.SetItem(collectionNo, nextProgress) };
    }

    public static (Client110MonsterCollectionState Next, int Added, int Overflow, int CollectionNo) ApplyGrantPiece(
        Client110MonsterCollectionCatalog catalog,
        Client110MonsterCollectionState state,
        int pieceNo,
        int count)
    {
        if (count <= 0)
            throw new LocalMonsterCollectionRefusal(3, "Invalid piece grant count");
        if (!catalog.Pieces.TryGetValue(pieceNo, out var piece))
            throw new LocalMonsterCollectionRefusal(3, $"Unknown monster piece {pieceNo}");
        var progress = state.GetMonster(piece.CollectionNo);
        int owned = progress.Pieces.TryGetValue(pieceNo, out int cur) ? cur : 0;
        int space = Math.Max(0, Client110MonsterCollectionCatalog.MaxPieceQuantity - owned);
        int added = Math.Min(count, space);
        int overflow = count - added;
        if (added == 0)
            return (state, 0, overflow, piece.CollectionNo);
        var nextPieces = progress.Pieces.SetItem(pieceNo, owned + added);
        var nextProgress = progress with { Pieces = nextPieces };
        return (state with { Monsters = state.Monsters.SetItem(piece.CollectionNo, nextProgress) }, added, overflow, piece.CollectionNo);
    }

    public static (Client110MonsterCollectionState Next, Client110MonsterGroupRewardStep Step) ApplyGroupReward(
        Client110MonsterCollectionCatalog catalog,
        Client110MonsterCollectionState state,
        int groupNo,
        int rewardStep)
    {
        if (rewardStep is < 1 or > ushort.MaxValue)
            throw new LocalMonsterCollectionRefusal(3, $"Invalid reward step {rewardStep}");
        if (!catalog.Groups.TryGetValue(groupNo, out var group))
            throw new LocalMonsterCollectionRefusal(3, $"Unknown monster collection group {groupNo}");
        ushort stepKey = checked((ushort)rewardStep);
        var step = group.Rewards.FirstOrDefault(r => r.Step == stepKey)
            ?? throw new LocalMonsterCollectionRefusal(3, $"Unknown reward step {rewardStep} in group {groupNo}");
        var claimed = state.GetClaimedSteps(groupNo);
        if (claimed.Contains(stepKey))
            throw new LocalMonsterCollectionRefusal(0xd6, $"Group {groupNo} reward step {rewardStep} already claimed");
        int stars = state.TotalGroupStars(group);
        if (stars < step.RequiredStars)
            throw new LocalMonsterCollectionRefusal(3, $"Group {groupNo} has {stars} stars, requires {step.RequiredStars}");
        var nextState = state with { ClaimedGroupRewards = state.ClaimedGroupRewards.SetItem(groupNo, claimed.Add(stepKey)) };
        return (nextState, step);
    }
}

public interface IClient110BakalRewardStore
{
    ValueTask<(IPreparedLocalAssetsWrite Write, Client110MonsterCollectionOutcome Pieces)> PrepareBakalRewardAsync(
        LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalCharacter character, LocalAssetsSnapshot next,
        ImmutableArray<int> pieces, LocalContractGrantProof? contract, LocalChannelTownScene? scene, CancellationToken token);
}

public interface IClient110MonsterCollectionStore
{
    Task<Client110MonsterCollectionState> ReadMonsterCollectionAsync(LocalAccountSnapshot expected, CancellationToken token);
    ValueTask<IPreparedCommandEffect> PrepareMonsterCollectionConvertAsync(LocalAccountSnapshot expected, Client110MonsterCollectionConvertCommand request, CancellationToken token);
    ValueTask<IPreparedCommandEffect> PrepareMonsterCollectionUpgradeAsync(LocalAccountSnapshot expected, Client110MonsterCollectionUpgradeCommand request, CancellationToken token);
    ValueTask<IPreparedCommandEffect> PrepareMonsterCollectionGroupRewardAsync(LocalAccountSnapshot expected, Client110MonsterCollectionGroupRewardCommand request, CancellationToken token);
    ValueTask<IPreparedCommandEffect> PrepareMonsterPieceUseItemAsync(LocalAccountSnapshot expected, Client110MonsterPieceUseItemCommand request, CancellationToken token);
    ValueTask<IPreparedCommandEffect> PrepareMonsterPieceGrantAsync(LocalAccountSnapshot expected, Client110MonsterPieceGrantCommand request, CancellationToken token);
}

public sealed class Client110MonsterCollectionExecutor(
    IClient110MonsterCollectionStore store,
    ICommandExecutor inner) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
    {
        if (command is Client110MonsterCollectionSyncCommand)
        {
            var account = context.Snapshot.Get<LocalAccountSnapshot>() ?? LocalAccountSnapshot.Empty(context.SessionId);
            if (!LocalEntryRules.Owns(account, context.SessionId))
                throw new LocalEntryLeaseException();
            if (account.Selected is null)
                return new("Client110MonsterCollection", new Client110MonsterCollectionOutcome(3, Client110MonsterCollectionState.Empty, Reason: "No character selected"));
            var state = await store.ReadMonsterCollectionAsync(account, token);
            return new("Client110MonsterCollection", new Client110MonsterCollectionOutcome(0, state));
        }

        if (command is not (Client110MonsterCollectionConvertCommand
            or Client110MonsterCollectionUpgradeCommand
            or Client110MonsterCollectionGroupRewardCommand
            or Client110MonsterPieceUseItemCommand
            or Client110MonsterPieceGrantCommand))
            return await inner.ExecuteAsync(command, context, token);

        var current = context.Snapshot.Get<LocalAccountSnapshot>() ?? LocalAccountSnapshot.Empty(context.SessionId);
        if (!LocalEntryRules.Owns(current, context.SessionId))
            throw new LocalEntryLeaseException();
        if (current.Selected is null)
            return new("Client110MonsterCollection", new Client110MonsterCollectionOutcome(3, Client110MonsterCollectionState.Empty, Reason: "No character selected"));

        // Only account collection data is mutable in a loaded practice room. Inventory and mail stay town-only.
        var run = context.Snapshot.Get<LocalDungeonState>();
        bool practice = command is Client110MonsterCollectionConvertCommand or Client110MonsterCollectionUpgradeCommand
            && run is { Phase: LocalDungeonPhase.Ready, Gate: LocalTrainingRoomRules.Gate }
            && LocalTrainingRoomRules.PartyPractice(run.Definition)
            && (run.SharedPartyGeneration == Guid.Empty || LocalPartyDungeonGuardExecutor.CurrentSharedScene(context.Snapshot, current, run));
        if (command is not Client110MonsterPieceGrantCommand
            && (current.Phase != LocalEntryPhase.TownReady
                || run?.Current(current) == true && !practice
                || context.Snapshot.Get<LocalTownRecovery>()?.Current(current) == true))
        {
            return new("Client110MonsterCollection", new Client110MonsterCollectionOutcome(19, Client110MonsterCollectionState.Empty, Reason: "Town ready required"));
        }

        try
        {
            var prepared = command switch
            {
                Client110MonsterCollectionConvertCommand c => await store.PrepareMonsterCollectionConvertAsync(current, c, token),
                Client110MonsterCollectionUpgradeCommand u => await store.PrepareMonsterCollectionUpgradeAsync(current, u, token),
                Client110MonsterCollectionGroupRewardCommand g => await store.PrepareMonsterCollectionGroupRewardAsync(current, g, token),
                Client110MonsterPieceUseItemCommand use => await store.PrepareMonsterPieceUseItemAsync(current, use, token),
                Client110MonsterPieceGrantCommand grant => await store.PrepareMonsterPieceGrantAsync(current, grant, token),
                _ => throw new InvalidOperationException()
            };
            return new("Client110MonsterCollection", Prepared: prepared);
        }
        catch (LocalMonsterCollectionRefusal refusal)
        {
            return new("Client110MonsterCollection", new Client110MonsterCollectionOutcome(refusal.Error, Client110MonsterCollectionState.Empty, Reason: refusal.Message));
        }
        catch (LocalEntryPersistenceException error)
        {
            return new("Client110MonsterCollection", new Client110MonsterCollectionOutcome(3, Client110MonsterCollectionState.Empty, Reason: error.Message));
        }
    }
}

public sealed class LocalMonsterCollectionRefusal(ushort error, string reason) : Exception(reason)
{
    public ushort Error { get; } = error;
}
