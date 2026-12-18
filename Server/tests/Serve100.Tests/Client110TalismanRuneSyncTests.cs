using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class Client110TalismanRuneSyncTests
{
    internal static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN Mode1 and Mode3 encode 9-slot equipped rune vector (320..328) with 0xFFFFFFFF empty sentinels and U8(0) when empty",
            Mode1AndMode3EncodeEquippedRunesVector);
        yield return ("LocalSpecialAssetsModule.Decorate projects 320..328 RuneStone rows into EquippedRunes without altering 100-cap Mode1 bytes",
            DecorateProjectsEquippedRunesAndKeeps100CapZeroRegression);
        yield return ("110CN C1651/C1652 equip/unequip rune emits N13(46), N14(3), ACK and N1317 fame update",
            RuneSocketC1651AndC1652EmitFameAndFullRefresh);
        yield return ("110CN C20 sort list=46 emits both N13(46) and N14(3) worn talisman refresh",
            SortList46EmitsN13AndN14WornRefresh);
        yield return ("110CN ProjectSpecialContainers110Async emits empty N13(46) and 3-slot delete N14(3) for rune-less characters",
            EmptyRuneCharacterStillReceivesDeleteN14ForWornTalismans);
    }

    private static readonly string HashA = new('A', 64);

    private static LocalCharacterView BaseHero()
    {
        byte[] stats = new byte[LocalEntryPackets.StatsBytes];
        stats[84] = 100;
        return new LocalCharacterView(11, "RuneHero110", 0, 110, 1, 1700000000, stats, TutorialDone: true)
        {
            ServerGroup = 1,
            Channel = 19
        };
    }

    private static LocalSpecialTemplate TalismanTemplate(uint id, uint skillIndex = 237)
        => new(id, LocalSpecialItemKind.RuneTotem, 34, 0, 95, 1, HashA)
        {
            Rune = new LocalRuneTemplate(0, 1, 3, 2, skillIndex)
        };

    private static LocalSpecialTemplate RuneStoneTemplate(uint id, byte camp, uint skillIndex = 237)
        => new(id, LocalSpecialItemKind.RuneStone, 320, 0, 100, 1, HashA)
        {
            RuneStone = new LocalRuneStoneTemplate(0, 1 << 1, 3, camp, skillIndex)
        };

    private static LocalSpecialAsset MakeTalisman(LocalSpecialTemplate tpl, byte loc, ushort slot, byte c1, byte c2, byte c3)
    {
        byte[] core = new byte[153];
        BinaryPrimitives.WriteUInt16LittleEndian(core, slot);
        BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(2), tpl.TemplateId);
        BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(6), 123456u);
        core[114] = c1;
        core[115] = c2;
        core[116] = c3;
        return new LocalSpecialAsset(Guid.NewGuid(), tpl, loc, slot, new LocalItemAttributes(123456u, 0), [.. core])
        {
            Rune = new LocalRuneDetail(Guid.NewGuid()) { First = c1, Second = c2, Third = c3 }
        };
    }

    private static LocalSpecialAsset MakeRuneStone(LocalSpecialTemplate tpl, ushort slot)
    {
        byte[] core = new byte[153];
        BinaryPrimitives.WriteUInt16LittleEndian(core, slot);
        BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(2), tpl.TemplateId);
        BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(6), 1u);
        return new LocalSpecialAsset(Guid.NewGuid(), tpl, 46, slot, new LocalItemAttributes(1u, 0), [.. core])
        {
            RuneStone = new LocalRuneStoneDetail(Guid.NewGuid())
        };
    }

    private static Task Mode1AndMode3EncodeEquippedRunesVector()
    {
        var emptyHero = BaseHero();
        byte[] mode1Empty = Client110EntryPackets.Mode1(emptyHero);
        byte[] mode3Empty = Client110EntryPackets.Mode3(emptyHero);

        // 9-slot all-zero / all-0xFFFFFFFF collapses to identical U8(0) bytes as emptyHero.
        byte[] mode1AllEmptySlots = Client110EntryPackets.Mode1(emptyHero with
        {
            EquippedRunes = [0, uint.MaxValue, 0, 0, uint.MaxValue, 0, 0, 0, 0]
        });
        Check.Bytes(mode1Empty, mode1AllEmptySlots);

        // Invalid length rejected.
        Check.Throws<ProtocolException>(() => Client110EntryPackets.Mode1(emptyHero with { EquippedRunes = [10613071u] }));
        Check.Throws<ProtocolException>(() => Client110EntryPackets.Mode3(emptyHero with { EquippedRunes = [10613071u, 10613072u] }));

        // Populated 9-slot vector adds exactly 9 * 4 = 36 bytes right after U32(0) and before Raw(8) + U8(jadeCount).
        uint[] runes9 = [10613071u, 0u, 10613073u, uint.MaxValue, 10613074u, 0u, 0u, 0u, 10613075u];
        var withRunes = emptyHero with { EquippedRunes = runes9 };
        byte[] mode1Runes = Client110EntryPackets.Mode1(withRunes);
        byte[] mode3Runes = Client110EntryPackets.Mode3(withRunes);

        Check.Equal(mode1Empty.Length + 36, mode1Runes.Length);
        Check.Equal(mode3Empty.Length + 36, mode3Runes.Length);

        // Find exact U8(9) + 9*U32 needle in both Mode1 and Mode3 bodies.
        var expectedWriter = new PacketWriter(41).U32(0).U8(9);
        foreach (uint tid in runes9)
            expectedWriter.U32(tid == 0 ? uint.MaxValue : tid);
        byte[] expectedSegment = expectedWriter.Bytes();

        int idx1 = mode1Runes.AsSpan().IndexOf(expectedSegment);
        int idx3 = mode3Runes.AsSpan().IndexOf(expectedSegment);
        Check.True(idx1 > 0, "Mode1 must contain U32(0) + U8(9) + 9*U32 equipped rune vector");
        Check.True(idx3 > 0, "Mode3 must contain U32(0) + U8(9) + 9*U32 equipped rune vector");
        // Verify the 8 zero bytes + jadeCount(0) immediately follow.
        Check.True(mode1Runes.AsSpan(idx1 + expectedSegment.Length, 9).IndexOfAnyExcept((byte)0) < 0,
            "Mode1 8B tail + jadeCount(0) must follow rune vector");
        Check.True(mode3Runes.AsSpan(idx3 + expectedSegment.Length, 9).IndexOfAnyExcept((byte)0) < 0,
            "Mode3 8B tail + jadeCount(0) must follow rune vector");
        return Task.CompletedTask;
    }

    private static LocalCharacter MakeHeroCharacter(ushort id, string name, params LocalSpecialAsset[] specialItems)
    {
        var template = new LocalEntryTests.SyntheticTemplates().Get(0)!;
        return new LocalCharacter(id, 0, name, 0, 110, 1700000000, 1, template.Stats, 38, 0, 450, 234, 5, 0, template.SourceHash)
        {
            Gameplay = LocalGameplayProfile.Empty with
            {
                Initialized = true,
                Progression = LocalProgressionState.Empty with { GrowType = 0x11, Hp = 100, Mp = 80 },
                SpecialAssets = new LocalSpecialAssetsState([.. specialItems])
            }
        };
    }

    private static Task DecorateProjectsEquippedRunesAndKeeps100CapZeroRegression()
    {
        var tal = MakeTalisman(TalismanTemplate(100401063), 3, 34, 1, 2, 3);
        var r0 = MakeRuneStone(RuneStoneTemplate(10613071, 1), 320);
        var r2 = MakeRuneStone(RuneStoneTemplate(10613073, 3), 322);
        var bagR = MakeRuneStone(RuneStoneTemplate(10613072, 2), 80);

        var character = MakeHeroCharacter(11, "RuneHero110", tal, r0, r2, bagR);

        var basic = BaseHero();
        var decorated = LocalSpecialAssetsModule.Decorate(character, basic);

        Check.Equal(9, decorated.EquippedRunes.Count);
        Check.Equal(10613071u, decorated.EquippedRunes[0]);
        Check.Equal(uint.MaxValue, decorated.EquippedRunes[1]);
        Check.Equal(10613073u, decorated.EquippedRunes[2]);
        for (int i = 3; i < 9; i++)
            Check.Equal(uint.MaxValue, decorated.EquippedRunes[i]);

        // 100-cap LocalEntryPackets.Mode1/Mode3 must remain byte-identical regardless of EquippedRunes.
        var withoutRunes = decorated with { EquippedRunes = [] };
        Check.Bytes(LocalEntryPackets.Mode1(withoutRunes, full: true), LocalEntryPackets.Mode1(decorated, full: true));
        Check.Bytes(LocalEntryPackets.Mode3(withoutRunes), LocalEntryPackets.Mode3(decorated));
        return Task.CompletedTask;
    }

    private static async Task RuneSocketC1651AndC1652EmitFameAndFullRefresh()
    {
        var tal = MakeTalisman(TalismanTemplate(100401063), 3, 34, 1, 2, 3);
        var bagRune = MakeRuneStone(RuneStoneTemplate(10613071, 1), 80);
        var (routes, session, sent) = await CreateSpecialAssetsHarnessAsync(tal, bagRune);
        await using (session)
        {
            // C1651 equip slot 80 -> socket 320
            byte[] equipBody = new PacketWriter(8).U16(320).U16(80).U32(10613071u).Bytes();
            await DispatchAsync(routes, session, sent, 1651, equipBody);

            var opsEquip = sent.Select(p => (p.Class, p.Opcode)).ToArray();
            Check.Equal(4, opsEquip.Length);
            Check.Equal((0, 13), opsEquip[0]); // N13(46)
            Check.Equal((byte)46, sent[0].Body[0]);
            Check.Equal((0, 14), opsEquip[1]); // N14(3) worn talismans
            Check.Equal((byte)3, sent[1].Body[0]);
            Check.Equal((1, 1651), opsEquip[2]); // ACK1651
            Check.Equal((byte)1, sent[2].Body[0]);
            Check.Equal((0, (int)Client110EntryPackets.FameUpdateNoticeOpcode), opsEquip[3]); // N1317 Fame

            // C1652 unequip socket 320
            sent.Clear();
            byte[] unequipBody = new PacketWriter(2).U16(320).Bytes();
            await DispatchAsync(routes, session, sent, 1652, unequipBody);

            var opsUnequip = sent.Select(p => (p.Class, p.Opcode)).ToArray();
            Check.Equal(4, opsUnequip.Length);
            Check.Equal((0, 13), opsUnequip[0]);
            Check.Equal((0, 14), opsUnequip[1]);
            Check.Equal((1, 1652), opsUnequip[2]);
            Check.Equal((byte)1, sent[2].Body[0]);
            Check.Equal((0, (int)Client110EntryPackets.FameUpdateNoticeOpcode), opsUnequip[3]);
        }
    }

    private static async Task SortList46EmitsN13AndN14WornRefresh()
    {
        var tal = MakeTalisman(TalismanTemplate(100401063), 3, 34, 1, 2, 3);
        var sockRune = MakeRuneStone(RuneStoneTemplate(10613071, 1), 320);
        var bagRune = MakeRuneStone(RuneStoneTemplate(10613072, 2), 81);
        var (routes, session, sent) = await CreateSpecialAssetsHarnessAsync(tal, sockRune, bagRune);
        await using (session)
        {
            // C20 sort list=46
            var writer = new PacketWriter(8 + 320 * 2).U8(46).U8(18).U16(320);
            for (ushort i = 0; i < 320; i++)
                writer.U16(i == 80 ? (ushort)81 : i == 81 ? (ushort)80 : i);
            await DispatchAsync(routes, session, sent, Client110AssetsPackets.SortCommandOpcode, writer.Bytes());

            var n13 = sent.Single(p => p.Class == 0 && p.Opcode == 13 && p.Body[0] == 46);
            var n14 = sent.Single(p => p.Class == 0 && p.Opcode == 14 && p.Body[0] == 3);
            var ack20 = sent.Single(p => p.Class == 1 && p.Opcode == Client110AssetsPackets.SortCommandOpcode);
            Check.True(sent.IndexOf(n13) < sent.IndexOf(n14), "N13(46) must precede N14(3) on list=46 sort");
            Check.True(sent.IndexOf(n14) < sent.IndexOf(ack20), "N14(3) must precede ACK20");
            Check.Equal(3 + 3 * Client110AssetsPackets.ItemRowBytes, n14.Body.Length);
        }
    }

    private static async Task EmptyRuneCharacterStillReceivesDeleteN14ForWornTalismans()
    {
        var character = MakeHeroCharacter(22, "NoRuneHero");
        await using var session = new GameSession(8, new RuneTestExecutor());
        var owner = session.Id;
        var account = new LocalAccountSnapshot("local", owner, 1, LocalEntryPhase.TownLoading, [character], character);
        var assets = new LocalAssetsSnapshot(owner, 1, character.Id, character.Revision, ImmutableArray<LocalWeaponAsset>.Empty);
        await session.SubmitAsync(new SeedStateCommand(account, assets), CancellationToken.None);

        var sent = new List<WirePacket>();
        var ctx = new RouteContext(
            session,
            (bytes, _) => { sent.Add(PacketCodec.Decode(bytes, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
            (_, _) => ValueTask.CompletedTask)
        { Client110Bridge = true };

        await Client110MallGiftModule.ProjectAllSpecialAssetsAsync(ctx, 1, account, assets, CancellationToken.None, includeOrdinary: false);

        var runeBag = sent.Single(p => p.Class == 0 && p.Opcode == 13 && p.Body[0] == 46);
        Check.Equal((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(runeBag.Body.AsSpan(1, 2)));

        var runeWorn = sent.Single(p => p.Class == 0 && p.Opcode == 14 && p.Body[0] == 3
            && p.Body.Length == 3 + 3 * Client110AssetsPackets.ItemRowBytes
            && BinaryPrimitives.ReadUInt16LittleEndian(p.Body.AsSpan(3, 2)) == 34);
        Check.Equal(uint.MaxValue, BinaryPrimitives.ReadUInt32LittleEndian(runeWorn.Body.AsSpan(3 + 2, 4)));
        Check.Equal(uint.MaxValue, BinaryPrimitives.ReadUInt32LittleEndian(runeWorn.Body.AsSpan(3 + 188 + 2, 4)));
        Check.Equal(uint.MaxValue, BinaryPrimitives.ReadUInt32LittleEndian(runeWorn.Body.AsSpan(3 + 376 + 2, 4)));
    }

    private static async Task<(IReadOnlyDictionary<RouteKey, IFrameHandler> Routes, GameSession Session, List<WirePacket> Sent)>
        CreateSpecialAssetsHarnessAsync(params LocalSpecialAsset[] specialItems)
    {
        var session = new GameSession(16, new RuneTestExecutor());
        var owner = session.Id;
        var character = MakeHeroCharacter(11, "RuneHero110", specialItems);
        var account = new LocalAccountSnapshot("local", owner, 1, LocalEntryPhase.TownReady, [character], character);
        var assets = new LocalAssetsSnapshot(owner, 1, character.Id, character.Revision, ImmutableArray<LocalWeaponAsset>.Empty);
        await session.SubmitAsync(new SeedStateCommand(account, assets), CancellationToken.None);
        var sent = new List<WirePacket>();
        var routes = Client110AssetsSkillsModule.CommandRoutes().ToDictionary(k => k.Key, k => k.Value);
        return (routes, session, sent);
    }

    private static async Task DispatchAsync(
        IReadOnlyDictionary<RouteKey, IFrameHandler> routes,
        GameSession session,
        List<WirePacket> sent,
        ushort opcode,
        byte[] body)
    {
        var key = new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode);
        var handler = routes[key];
        var ctx = new RouteContext(
            session,
            (bytes, _) => { sent.Add(PacketCodec.Decode(bytes, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
            (_, _) => ValueTask.CompletedTask)
        { Client110Bridge = true };
        var packet = PacketCodec.Decode(
            PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, opcode, 1, body),
            TransportKind.Game, PacketDirection.ClientToServer);
        await handler.HandleAsync(packet, ctx, CancellationToken.None);
    }

    private sealed record SeedStateCommand(LocalAccountSnapshot Account, LocalAssetsSnapshot Assets) : SessionCommand;

    private sealed class RuneTestExecutor : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
        {
            switch (command)
            {
                case SeedStateCommand seed:
                    return ValueTask.FromResult(new CommandEffect("Seed", new SeedOutcome(seed.Account, seed.Assets)));
                case LocalRuneSocketCommand runeCmd:
                {
                    var account = context.Snapshot.Get<LocalAccountSnapshot>()!;
                    var assets = context.Snapshot.Get<LocalAssetsSnapshot>()!;
                    var selected = account.Selected!;
                    var moveReq = LocalRuneStoneRules.Request(selected.Gameplay, runeCmd);
                    var (nextProfile, moveResult) = LocalRuneStoneRules.Plan(account, selected.Gameplay, moveReq);
                    var nextChar = selected with { Revision = selected.Revision + 1, Gameplay = nextProfile };
                    var nextAccount = account with
                    {
                        Selected = nextChar,
                        Characters = account.Characters.Select(c => c.Id == nextChar.Id ? nextChar : c).ToImmutableArray()
                    };
                    var outcome = new LocalSpecialAssetsOutcome(LocalSpecialAssetsStatus.Moved, nextAccount, assets, Move: moveResult, Apply: true);
                    return ValueTask.FromResult(new CommandEffect("LocalSpecialAssets", outcome));
                }
                case LocalClient110PermutationSortCommand:
                {
                    var account = context.Snapshot.Get<LocalAccountSnapshot>()!;
                    var assets = context.Snapshot.Get<LocalAssetsSnapshot>()!;
                    var outcome = new LocalAssetsOutcome(LocalAssetsStatus.Projected, account, assets);
                    return ValueTask.FromResult(new CommandEffect("LocalAssets", outcome));
                }
                default:
                    throw new NotSupportedException(command.GetType().Name);
            }
        }
    }

    private sealed record SeedOutcome(LocalAccountSnapshot Account, LocalAssetsSnapshot Assets) : IModuleOutcome
    {
        public string Status => "Seeded";
        public ImmutableArray<IModuleState> StateChanges => [Account, Assets];
    }
}
