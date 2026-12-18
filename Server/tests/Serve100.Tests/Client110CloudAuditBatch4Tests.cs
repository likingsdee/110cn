using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

/// <summary>
/// 2026-12-01 晚间云服全量巡检批量修复回归（E1–E4）：
/// E1: C1758 回归系统支持 110CN 特殊频道大厅 (SpecialLobbyReady) 交互与投影；
/// E2: C1800/C1805 及全系阿拉德冒险支持 110CN 特殊频道大厅；
/// E3: C16 风暴幽城冒险级 (400002193) 未显式配置时使用 47624 默认动态名望而非 999999；
/// E4: C707 盖波加副本内实验室检修无人机 (NPC 100001968 / Shop 100000784) 合法商店支持。
/// </summary>
internal static class Client110CloudAuditBatch4Tests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 1, 13, 20, 0, TimeSpan.Zero);

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("E1: C1758 return system permits ready 110CN SpecialLobby while still blocking active dungeon and unready channels",
            ReturnSystemSpecialLobbyAsync);
        yield return ("E2: C1800/C1805 Arad runtime, daily and recruitment permit ready 110CN SpecialLobby with 100-cap strictness intact",
            AradSpecialLobbyAsync);
        yield return ("E3: Storm-Called Castle Adventure (400002193) uses 47624 default fame instead of 999999 and honors explicit override",
            StormCastleDefaultAdventureFameAsync);
        yield return ("E4: Code Name Gae Bolg dungeon repair drone (NPC 100001968 / shop 100000784) resolves cleanly on 110CN only",
            GaeBolgRepairDroneShopAsync);
    }

    private static LocalAccountSnapshot BuildSpecialAccount(LocalEntryPhase phase = LocalEntryPhase.Selected)
    {
        var (baseAcc, _) = AvatarServiceTestSeed.Empty();
        var baseChar = baseAcc.Selected!;
        var progression = baseChar.Gameplay.Progression with { Hp = 10000 };
        var character = baseChar with
        {
            Level = 110,
            Town = 38,
            Area = 1,
            X = 561,
            Y = 234,
            Gameplay = baseChar.Gameplay with { Initialized = true, Progression = progression }
        };
        var shop = new LocalAdventureEconomyCatalog(
            40,
            ImmutableDictionary<int, ulong>.Empty,
            1, 1, 1, 1, 1, 100, 1, 1,
            ImmutableDictionary<byte, LocalAdventureShop>.Empty.Add(3, new(99999, true)),
            ImmutableDictionary<(byte, uint), LocalAdventureOffer>.Empty);
        return baseAcc with
        {
            Phase = phase,
            Selected = character,
            Characters = [character],
            Adventure = baseAcc.Adventure with { Name = "AuditClub", Level = 40 },
            AdventureEconomy = shop
        };
    }

    private static SessionSnapshot MakeSnapshot(params IModuleState[] states)
    {
        var builder = ImmutableDictionary.CreateBuilder<Type, IModuleState>();
        foreach (var s in states)
            builder[s.GetType()] = s;
        return new SessionSnapshot(false, 0, null, builder.ToImmutable());
    }

    private static Task ReturnSystemSpecialLobbyAsync()
    {
        var selected = BuildSpecialAccount(LocalEntryPhase.Selected);
        var townReady = selected with { Phase = LocalEntryPhase.TownReady };

        var readyLobby = MakeSnapshot(selected, new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true));
        var unreadyLobby = MakeSnapshot(selected, new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: false));
        var townChanSelected = MakeSnapshot(selected, new LocalChannelState(LocalChannelKind.Town, Ready: true));
        var readyTown = MakeSnapshot(townReady, new LocalChannelState(LocalChannelKind.Town, Ready: true));

        Check.True(Client110ReturnRules.CanInteract(selected, readyLobby),
            "SpecialLobby Ready=true must allow C1758 return interaction");
        Check.True(Client110ReturnRules.CanInteract(townReady, readyTown),
            "Ordinary TownReady must continue to allow C1758 return interaction");
        Check.True(!Client110ReturnRules.CanInteract(selected, unreadyLobby),
            "Unready SpecialLobby must stay rejected");
        Check.True(!Client110ReturnRules.CanInteract(selected, townChanSelected),
            "Ordinary town channel before TownReady must stay rejected");

        var activeRun = new LocalDungeonState(selected.OwnerGuid, selected.Epoch, selected.Selected!.Id, LocalDungeonPhase.Ready, 0, [])
        {
            RunId = Guid.NewGuid()
        };
        var inDungeonLobby = MakeSnapshot(selected, new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true), activeRun);
        Check.True(!Client110ReturnRules.CanInteract(selected, inDungeonLobby),
            "Active dungeon run must still block C1758 interaction");

        return Task.CompletedTask;
    }

    private static Task AradSpecialLobbyAsync()
    {
        var selected = BuildSpecialAccount(LocalEntryPhase.Selected);
        var townReady = selected with { Phase = LocalEntryPhase.TownReady };

        var readyLobby = MakeSnapshot(selected, new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true));
        var unreadyLobby = MakeSnapshot(selected, new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: false));
        var activeRun = new LocalDungeonState(selected.OwnerGuid, selected.Epoch, selected.Selected!.Id, LocalDungeonPhase.Ready, 0, [])
        {
            RunId = Guid.NewGuid()
        };
        var activeRunLobby = MakeSnapshot(selected, new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true), activeRun);

        Check.True(LocalAradDailyRules.IsSpecialLobbyReady(selected, readyLobby));
        Check.True(LocalAradDailyRules.CanUseAradInLobby(selected, readyLobby));
        Check.True(!LocalAradDailyRules.CanUseAradInLobby(selected, unreadyLobby));
        Check.True(!LocalAradDailyRules.CanUseAradInLobby(selected, activeRunLobby));

        var strictCmd = new LocalAradDailyCommand(100, 1, true, FixedNow);
        Check.True(LocalAradDailyRules.Plan(selected, strictCmd) is null,
            "100-cap default Plan must still reject Selected phase when AllowSpecialLobby is false");
        Check.True(LocalAradDailyRules.Plan(townReady, strictCmd) is not null);
        var lobbyPlan = LocalAradDailyRules.Plan(selected, strictCmd with { AllowSpecialLobby = true });
        Check.True(lobbyPlan is not null && lobbyPlan.Award == 100u,
            "SpecialLobby daily claim must plan 100 tokens");

        var emptyCatalog = new LocalAradEconomyCatalog([], [], [], [], [], [], 100, 100, 100, []);
        var roster = new LocalAradRoster([], []);
        var dummyInput = new LocalAradEconomyInput(1802, new LocalAradMember(1, selected.Selected!.Id, 0), 1);
        Check.Throws<LocalAradEconomyRejected>(() =>
            LocalAradRecruitment.Plan(selected, 1000, roster, dummyInput, 1, true, FixedNow, emptyCatalog, [], allowSpecialLobby: false));

        return Task.CompletedTask;
    }

    private static Task StormCastleDefaultAdventureFameAsync()
    {
        Check.Equal(47624u, LocalDungeonCatalog.DefaultClient110StormCastleAdventureFame);

        const string pvfPath = @"C:\Games\110CN\110CN\Script.pvf";
        const string profilePath = @"C:\Games\110CN\analysis-20261123\startup-recovery\resource-material-scan-20261123-192026\Client110Profile.json";
        if (!File.Exists(pvfPath) || !File.Exists(profilePath))
            return Task.CompletedTask;

        using var pvf = new PvfResourceProvider(pvfPath, profilePath, budgetPolicy: ResourceBudgetPolicy.Client110);
        var defaultCatalog = new LocalDungeonCatalog(pvf);
        var character = BuildSpecialAccount(LocalEntryPhase.TownReady).Selected!;
        var defaultAdventure = defaultCatalog.GetForCharacter(340, 400002192u, character, 0, [], 1)
            ?? throw new InvalidOperationException("Missing default Stormy Castle Adventure");
        Check.Equal(400002193u, defaultAdventure.Id);
        Check.Equal((uint?)47624u, defaultAdventure.Client110FameByDifficulty[1]);

        var overrideCatalog = new LocalDungeonCatalog(pvf, client110StormCastleAdventureFame: 55000u);
        var overrideAdventure = overrideCatalog.GetForCharacter(340, 400002192u, character, 0, [], 1)
            ?? throw new InvalidOperationException("Missing override Stormy Castle Adventure");
        Check.Equal((uint?)55000u, overrideAdventure.Client110FameByDifficulty[1]);
        return Task.CompletedTask;
    }

    private static Task GaeBolgRepairDroneShopAsync()
    {
        const string pvfPath = @"C:\Games\110CN\110CN\Script.pvf";
        const string profilePath = @"C:\Games\110CN\analysis-20261123\startup-recovery\resource-material-scan-20261123-192026\Client110Profile.json";
        if (!File.Exists(pvfPath) || !File.Exists(profilePath))
            return Task.CompletedTask;

        var character = BuildSpecialAccount(LocalEntryPhase.TownReady).Selected!;
        var room = new LocalDungeonRoom(0, 0, 100008839, []);
        var gaeBolgDungeon = new LocalDungeonDefinition(100003323u, 1, 0, 0, 0, room)
        {
            Rooms = [room],
            ResourceHash = new('G', 64)
        };
        var otherDungeon = gaeBolgDungeon with { Id = 100003153u };

        using var pvf110 = new PvfResourceProvider(pvfPath, profilePath, budgetPolicy: ResourceBudgetPolicy.Client110);
        var catalog110 = new LocalCommerceCatalog(pvf110);
        catalog110.Prepare();
        var offers = catalog110.DungeonPurchaseOffers(character, gaeBolgDungeon, room, 100001968u);
        Check.Equal(0, offers.Length);
        catalog110.RequireDungeonShop(character, gaeBolgDungeon, room, 100001968u, 100000784u);

        Check.Throws<InvalidDataException>(() => catalog110.DungeonPurchaseOffers(character, otherDungeon, room, 100001968u));
        return Task.CompletedTask;
    }
}
