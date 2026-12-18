using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class Client110LostLandQuestTests
{
    private const ushort QuestId = 13610;
    private const uint DungeonId = 4000;
    private const uint Medeia = 59807;
    private const uint TargetMap = 11224;
    private const int Gate = 101;
    private static string PvfPath => Environment.GetEnvironmentVariable("DNF110_PVF_PATH") ?? @"C:\Games\110CN\110CN\Script.pvf";
    private static string ProfilePath => Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH")
        ?? @"C:\Games\110CN\analysis-20261123\startup-recovery\resource-material-scan-20261123-192026\Client110Profile.json";

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        if (File.Exists(PvfPath) && File.Exists(ProfilePath))
            yield return ("110CN actual quest 13610 reaches Medeia through the native Lost Land doors", FollowNativeDoors);
    }

    private static async Task FollowNativeDoors()
    {
        string cache = Path.Combine(Program.Work, "cache-lost-land-" + Guid.NewGuid().ToString("N"));
        string sourceHash;
        using (var archive = File.OpenRead(PvfPath))
            sourceHash = Convert.ToHexString(SHA256.HashData(archive));
        using var provider = new PvfResourceProvider(PvfPath, ProfilePath, cache, sourceHash,
            budgetPolicy: ResourceBudgetPolicy.Client110);
        var quests = new LocalQuestCatalog(provider);
        quests.Prepare([13610, 13613]);
        var towns = new LocalTownRoutes(provider);
        Check.Equal(Gate, towns.DungeonGate(40, 0).GetValueOrDefault());
        var catalog = new LocalDungeonCatalog(provider, quests);
        var quest = quests.Get(QuestId)!;
        Check.True(quest is { Kind: LocalQuestKind.HuntEnemy, UnsupportedReason: null });
        await using var fixture = await QuestCinematicTests.Fixture.Create("110-lost-land-13610", catalog: quests);
        await fixture.Position(40, 0, 657, 242);
        var character = fixture.Account.Selected! with { Level = quest.MinimumLevel };
        await fixture.Save(character with
        {
            Gameplay = character.Gameplay with
            {
                Quests = LocalQuestState.Empty with { Cleared = ImmutableDictionary<ushort, byte>.Empty.Add(13613, 1) }
            }
        });
        await fixture.Apply(new LocalQuestAcceptCommand(QuestId), LocalGameplayStatus.Accepted);
        var selected = catalog.GetForCharacter(Gate, DungeonId, fixture.Account.Selected!, 0, [], 0);
        Check.True(selected is { MazeIndex: 0, EntryFatigueCost: 0, RoomFatigueCost: 0, AllowMoveWithLivingMonsters: true });
        Check.Equal(11200u, selected!.Start.MapId);
        Check.Equal(((byte)1, (byte)9), (selected.BossX, selected.BossY));
        provider.FlushPreparationCache();
        using (var warmProvider = new PvfResourceProvider(PvfPath, ProfilePath, cache, sourceHash,
            budgetPolicy: ResourceBudgetPolicy.Client110))
        {
            var warmQuests = new LocalQuestCatalog(warmProvider);
            warmQuests.Prepare([13610, 13613]);
            long hitsBefore = warmProvider.PreparationCacheInfo.Hits;
            var warmCatalog = new LocalDungeonCatalog(warmProvider, warmQuests);
            var warmed = warmCatalog.GetForCharacter(Gate, DungeonId, fixture.Account.Selected!, 0, [], 0);
            Check.True(warmed is { EntryFatigueCost: 0, RoomFatigueCost: 0 });
            Check.Equal(86, warmed!.Rooms.Length);
            Check.Equal(selected.ResourceHash, warmed.ResourceHash);
            Check.True(warmProvider.PreparationCacheInfo.Hits > hitsBefore, "The second catalog did not use the flushed preparation cache");
        }

        var progression = new LocalProgressionCatalog(provider);
        progression.Prepare([0]);
        var navigation = new LocalDungeonExecutor(fixture.EntryStore, towns, catalog,
            new FoundationExecutor(), fixture.AssetsStore, quests, true);
        var combat = new LocalDungeonCombatExecutor(fixture.AssetsStore, quests, progression,
            new ZeroExperience(), new FoundationExecutor(), enabled: true);
        var items = new LocalPvfItemTemplates(provider);
        var claim = new LocalQuestsExecutor(fixture.AssetsStore, quests, progression, items.Get,
            new FoundationExecutor(), delegatedCombat: true);
        LocalDungeonState run = LocalDungeonState.Empty;
        CommandContext Context() => new(fixture.Account.OwnerGuid, new(true, 0, null,
            ImmutableDictionary<Type, IModuleState>.Empty.Add(typeof(LocalAccountSnapshot), fixture.Account)
                .Add(typeof(LocalAssetsSnapshot), fixture.Assets).Add(typeof(LocalDungeonState), run)));
        IModuleOutcome Apply(CommandEffect effect)
        {
            using var prepared = effect.Prepared;
            Check.True(prepared?.Commit() is null);
            var outcome = (prepared?.Success ?? effect).Outcome!;
            foreach (var state in outcome.StateChanges)
            {
                if (state is LocalDungeonState changedRun) run = changedRun;
                if (state is LocalAccountSnapshot account) fixture.Account = account;
                if (state is LocalAssetsSnapshot assets) fixture.Assets = assets;
            }
            return outcome;
        }
        async Task Navigate(SessionCommand command, LocalDungeonStatus expected)
        {
            var outcome = (LocalDungeonOutcome)Apply(await navigation.ExecuteAsync(command, Context(), default));
            Check.True(outcome.Result == expected, $"{command}: expected {expected}, got {outcome.Result} ({outcome.Reason})");
        }
        uint Remaining() => LocalQuestsRules.Remaining(fixture.Account.Selected!, fixture.Assets, quest, quests, inDungeon: true);
        var fatigue = fixture.Account.Selected!.Gameplay.Progression.Fatigue;
        await Navigate(new LocalDungeonSelectCommand(DungeonId), LocalDungeonStatus.SelectorOpened);
        await Navigate(new LocalDungeonEnterCommand(DungeonId, true, QuestId), LocalDungeonStatus.EntryStarted);
        await Navigate(new LocalDungeonLoadedCommand(), LocalDungeonStatus.Loaded);
        Check.Equal(11200u, run.Scene!.MapId);
        var runId = run.RunId;
        var startTime = run.StartedAtTimestamp;
        Check.True(startTime > 0);
        Check.Equal(1u, Remaining());
        await Navigate(new LocalDungeonMoveCommand(2, 0), LocalDungeonStatus.Rejected);
        Check.Equal(11200u, run.Scene.MapId);
        (byte X, byte Y)[] doors =
        [
            (8, 6), (8, 7), (7, 7), (6, 7), (6, 6), (5, 6), (5, 5), (4, 5),
            (4, 4), (4, 3), (4, 2), (4, 1), (4, 0), (3, 0), (2, 0)
        ];
        foreach (var door in doors)
        {
            await Navigate(new LocalDungeonMoveCommand(door.X, door.Y), LocalDungeonStatus.RoomStarted);
            await Navigate(new LocalDungeonLoadedCommand(), LocalDungeonStatus.Loaded);
            Check.Equal(door, (run.Scene!.X, run.Scene.Y));
            Check.Equal(runId, run.RunId);
            Check.Equal(startTime, run.StartedAtTimestamp);
            Check.Equal(fatigue, fixture.Account.Selected!.Gameplay.Progression.Fatigue);
            Check.True(!run.DungeonCleared);
            Check.Equal(1u, Remaining());
        }

        var room = run.Scene!;
        Check.Equal(TargetMap, room.MapId);
        int index = room.Monsters.IndexOf(room.Monsters.Single(actor => actor.Code == Medeia));
        uint actorId = checked((uint)(LocalDungeonNavigation.ActorBase(run with { Room = room }) + index));
        ushort owner = fixture.Account.Selected!.Id;
        byte[] body = new byte[74];
        BinaryPrimitives.WriteUInt32LittleEndian(body, actorId);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4), owner);
        var death = new LocalDungeonDeathCommand(actorId, owner, body.ToImmutableArray());
        var killed = (LocalDungeonCombatOutcome)Apply(await combat.ExecuteAsync(death, Context(), default));
        Check.True(killed.Result == LocalDungeonCombatStatus.Accepted && killed.QuestChanged, killed.Reason ?? "Medeia did not progress the quest");
        Check.True(!killed.DungeonClearCommitted);
        Check.Equal(startTime, run.StartedAtTimestamp);
        Check.Equal(0u, Remaining());
        var repeated = await combat.ExecuteAsync(death, Context(), default);
        using var replay = repeated.Prepared;
        Check.True(replay is null);
        Check.Equal(0u, Remaining());

        var completed = (LocalGameplayOutcome)Apply(await claim.ExecuteAsync(new LocalQuestCompleteCommand(QuestId), Context(), default));
        Check.True(completed.Result == LocalGameplayStatus.Completed, completed.Reason ?? "Q13610 turn-in failed");
        Check.Equal((byte)1, fixture.Account.Selected!.Gameplay.Quests.Cleared.GetValueOrDefault(QuestId));
    }

    private sealed class ZeroExperience : ILocalDungeonExperienceCatalog
    {
        public string Hash { get; } = new('A', 64);
        public uint Reward(uint monsterLevel, uint characterLevel, uint type, decimal multiplier) => 0;
    }
}
