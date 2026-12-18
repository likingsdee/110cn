using System.Collections.Concurrent;
using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record Client110DnlBuilding(
    uint BuildingId,
    uint PosX,
    uint PosY,
    uint Level = 1,
    uint Field10 = 0,
    uint Field14 = 0,
    byte IsStored = 0);

public sealed record Client110DnlDecoration(
    uint DecoId,
    uint PosX,
    uint PosY,
    uint ExtraParam = 0);

public sealed record Client110DnlPlot(byte PlotIndex, byte CropId, byte SubState = 0);

public sealed record Client110DungeonAndLifeState
{
    public static readonly Client110DungeonAndLifeState Empty = new();

    public uint FarmScore { get; init; }
    public uint AppearanceSlot0 { get; init; }
    public uint AppearanceSlot1 { get; init; }
    public uint AppearanceSlot2 { get; init; }
    public ImmutableArray<Client110DnlBuilding> Buildings { get; init; } = [];
    public ImmutableArray<Client110DnlDecoration> Decorations { get; init; } = [];
    public ImmutableArray<byte> RemovedTrees { get; init; } = [];
    public byte FieldLevel { get; init; }
    public ImmutableArray<Client110DnlPlot> Plots { get; init; } = [];
    public uint FieldAttr34 { get; init; }
    public uint FarmGold { get; init; }
    public uint PlayPoint { get; init; }
}

public interface IClient110DungeonAndLifeStore
{
    Task<Client110DungeonAndLifeState> ReadAsync(string account, CancellationToken token);
    Task<Client110DungeonAndLifeState> MutateAsync(
        string account,
        Func<Client110DungeonAndLifeState, Client110DungeonAndLifeState> mutate,
        CancellationToken token);
}

public sealed class InMemoryClient110DungeonAndLifeStore : IClient110DungeonAndLifeStore
{
    private readonly ConcurrentDictionary<string, Client110DungeonAndLifeState> _states = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    public Task<Client110DungeonAndLifeState> ReadAsync(string account, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Task.FromResult(_states.GetValueOrDefault(account, Client110DungeonAndLifeState.Empty));
    }

    public Task<Client110DungeonAndLifeState> MutateAsync(
        string account,
        Func<Client110DungeonAndLifeState, Client110DungeonAndLifeState> mutate,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (_gate)
        {
            var current = _states.GetValueOrDefault(account, Client110DungeonAndLifeState.Empty);
            var next = mutate(current);
            _states[account] = next;
            return Task.FromResult(next);
        }
    }
}

public static class Client110DungeonAndLifeRules
{
    public const int MaxBuildings = 64;
    public const int MaxDecorations = 256;
    public const uint UnchangedAppearanceSlot = 0xFFFFu;

    public static (Client110DungeonAndLifeState Next, byte IsUpgradeFlag) ApplyBuild(
        Client110DungeonAndLifeState state,
        uint action,
        byte buildCategory,
        uint slot0Id,
        uint slot1Id,
        uint slot2Id,
        uint objectId,
        uint posX,
        uint posY,
        uint oldPosX,
        uint oldPosY)
    {
        if (action is < 1 or > 4 || buildCategory is < 1 or > 3)
            throw new InvalidDataException("Invalid 110CN dungeon-and-life build action or category");

        if (buildCategory == 1)
        {
            var next = state with
            {
                AppearanceSlot0 = slot0Id == UnchangedAppearanceSlot ? state.AppearanceSlot0 : slot0Id,
                AppearanceSlot1 = slot1Id == UnchangedAppearanceSlot ? state.AppearanceSlot1 : slot1Id,
                AppearanceSlot2 = slot2Id == UnchangedAppearanceSlot ? state.AppearanceSlot2 : slot2Id
            };
            return (next, 0);
        }

        if (buildCategory == 2)
        {
            var list = state.Buildings.IsDefault ? [] : state.Buildings.ToList();
            byte isUpgrade = 0;
            switch (action)
            {
                case 1 or 4:
                {
                    int storedIdx = list.FindIndex(b => b.BuildingId == objectId && b.IsStored != 0);
                    if (storedIdx >= 0)
                    {
                        list[storedIdx] = list[storedIdx] with { PosX = posX, PosY = posY, IsStored = 0 };
                    }
                    else
                    {
                        int samePos = list.FindIndex(b => b.BuildingId == objectId && b.PosX == posX && b.PosY == posY && b.IsStored == 0);
                        if (samePos < 0 && list.Count < MaxBuildings)
                            list.Add(new Client110DnlBuilding(objectId, posX, posY, Level: 1, IsStored: 0));
                    }
                    break;
                }
                case 2:
                {
                    if (oldPosX == 0 && oldPosY == 0)
                    {
                        isUpgrade = 1;
                        int idx = list.FindIndex(b => b.BuildingId == objectId && b.PosX == posX && b.PosY == posY && b.IsStored == 0);
                        if (idx < 0)
                            idx = list.FindIndex(b => b.BuildingId == objectId && b.IsStored == 0);
                        if (idx >= 0)
                            list[idx] = list[idx] with { Level = checked(list[idx].Level + 1) };
                        else if (list.Count < MaxBuildings)
                            list.Add(new Client110DnlBuilding(objectId, posX, posY, Level: 2, IsStored: 0));
                    }
                    else
                    {
                        int idx = list.FindIndex(b => b.BuildingId == objectId && b.PosX == oldPosX && b.PosY == oldPosY && b.IsStored == 0);
                        if (idx < 0)
                            idx = list.FindIndex(b => b.BuildingId == objectId && b.IsStored == 0);
                        if (idx >= 0)
                            list[idx] = list[idx] with { PosX = posX, PosY = posY };
                        else if (list.Count < MaxBuildings)
                            list.Add(new Client110DnlBuilding(objectId, posX, posY, Level: 1, IsStored: 0));
                    }
                    break;
                }
                case 3:
                {
                    int idx = list.FindIndex(b => b.BuildingId == objectId && b.PosX == posX && b.PosY == posY && b.IsStored == 0);
                    if (idx < 0)
                        idx = list.FindIndex(b => b.BuildingId == objectId && b.IsStored == 0);
                    if (idx >= 0)
                        list.RemoveAt(idx);
                    break;
                }
            }
            return (state with { Buildings = list.ToImmutableArray() }, isUpgrade);
        }

        // buildCategory == 3 (decorations)
        {
            var list = state.Decorations.IsDefault ? [] : state.Decorations.ToList();
            switch (action)
            {
                case 1 or 4:
                {
                    int samePos = list.FindIndex(d => d.DecoId == objectId && d.PosX == posX && d.PosY == posY);
                    if (samePos < 0 && list.Count < MaxDecorations)
                        list.Add(new Client110DnlDecoration(objectId, posX, posY));
                    break;
                }
                case 2:
                {
                    int idx = list.FindIndex(d => d.DecoId == objectId && d.PosX == oldPosX && d.PosY == oldPosY);
                    if (idx < 0)
                        idx = list.FindIndex(d => d.DecoId == objectId);
                    if (idx >= 0)
                        list[idx] = list[idx] with { PosX = posX, PosY = posY };
                    else if (list.Count < MaxDecorations)
                        list.Add(new Client110DnlDecoration(objectId, posX, posY));
                    break;
                }
                case 3:
                {
                    int idx = list.FindIndex(d => d.DecoId == objectId && d.PosX == posX && d.PosY == posY);
                    if (idx < 0)
                        idx = list.FindIndex(d => d.DecoId == objectId);
                    if (idx >= 0)
                        list.RemoveAt(idx);
                    break;
                }
            }
            return (state with { Decorations = list.ToImmutableArray() }, 0);
        }
    }

    public static Client110DungeonAndLifeState ApplyRemoveTree(Client110DungeonAndLifeState state, byte treeObjectId)
    {
        var trees = state.RemovedTrees.IsDefault ? ImmutableArray<byte>.Empty : state.RemovedTrees;
        if (trees.Contains(treeObjectId))
            return state;
        return state with { RemovedTrees = trees.Add(treeObjectId).Sort() };
    }
}
