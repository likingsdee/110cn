using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCatalog
{
    internal const int NightmareCloisterGate = 398;

    private static readonly uint[] Client110NightmareCloisterDungeonIds =
    [
        400002169u, 400002170u, 400002171u, 400002172u, 400002173u,
        400002174u, 400002175u, 400002176u, 400002177u
    ];

    private ImmutableDictionary<uint, LocalDungeonDefinition> PrepareNightmareCloister(
        ResourceIndex dungeons,
        ResourceIndex maps,
        ResourceIndex monsters,
        LocalMonsterObjectTypes objectTypes,
        int scriptBudget)
    {
        var builder = ImmutableDictionary.CreateBuilder<uint, LocalDungeonDefinition>();
        foreach (uint id in Client110NightmareCloisterDungeonIds)
        {
            if (!dungeons.Entries.TryGetValue(id, out var dgnPath))
                continue;
            try
            {
                string dgnText = NormalizeBakalGreedGrid(resources.ReadText(dgnPath, scriptBudget));
                var parsed = ParseDefinition(
                    id,
                    dgnText,
                    mapId => maps.Entries.TryGetValue(mapId, out var mapPath)
                        ? resources.ReadText(mapPath, scriptBudget)
                        : throw new InvalidDataException($"NightmareCloister map {mapId} is missing"),
                    code => monsters.Entries.ContainsKey(code),
                    mazeIndex: 0,
                    mainline: true,
                    objectTypes: objectTypes.Lookup,
                    optionalRank: true,
                    isClient110: true);
                if (parsed is null)
                    continue;

                var bound = parsed with
                {
                    MinimumLevel = 110,
                    Difficulty = 0,
                    SelectableDifficulties = [0],
                    EntryFatigueCost = 0,
                    RoomFatigueCost = 0,
                    DisableDrops = true,
                    DisableClearReward = true,
                    DisableExperience = true,
                    UsesOrdinaryRewards = false,
                    UsesOrdinaryMonsterDrops = false,
                    ExperienceMultiplier = 0,
                    MaximumPartyMembers = 1
                };
                LocalDungeonNavigation.OrderedRooms(bound);
                builder[id] = bound;
            }
            catch (Exception ex) when (ex is FileNotFoundException or InvalidDataException or OverflowException)
            {
                // 若当前 PVF 未打噩梦回廊索引补丁，静默跳过，不阻断启动
            }
        }
        return builder.ToImmutable();
    }
}
