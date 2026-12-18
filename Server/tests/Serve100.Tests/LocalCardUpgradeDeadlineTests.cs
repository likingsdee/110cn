using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;
using static Serve100.Tests.LocalGmGameTests;

namespace Serve100.Tests;

internal static class LocalCardUpgradeDeadlineTests
{
    private const uint Target = 10307423, Material = 490015860;
    private const string Hash = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const long Deadline = 2_000_000_000;

    public static async Task MySql()
    {
        await CrossingDeadline(Target);
        await CrossingDeadline(Material);
    }

    private static async Task CrossingDeadline(uint expiring)
    {
        var owner = new LocalCardUpgradeTests.SessionOwner();
        await using var session = new GameSession(8, owner);
        await using var fixture = await NewMySql(session.Id);
        LocalItemTemplate Template(uint id) => new(id, LocalItemKind.Stackable, 233, 288,
            ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, Hash)
        {
            MonsterCard = true,
            PvfGiftItem = true,
            ResourceExpiration = id == expiring ? Deadline : Deadline + 10
        };
        LocalAssetGrant Grant(uint id, uint count)
        {
            var template = Template(id);
            var raw = new byte[119];
            BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(56, 4), (int)template.ResourceExpiration!.Value);
            return new(template, count, new(0, 0, ExpiresAt: template.ResourceExpiration), raw.ToImmutableArray());
        }
        var seed = LocalAssetMutations.PlanChange(fixture.Account, fixture.Assets, [],
            [Grant(Target, 1), Grant(Material, 2)], new(Gold: 8000));
        await fixture.Save(fixture.Account.Selected!, seed);
        var before = fixture.Assets;
        var target = before.Items.Single(row => row.Template.TemplateId == Target);
        var material = before.Items.Single(row => row.Template.TemplateId == Material);
        Check.Equal(Deadline, before.Items.Single(row => row.Template.TemplateId == expiring).Attributes.ExpiresAt!.Value);
        int rolls = 0;
        bool cross = true;
        var clock = new ManualClock { Now = Deadline - 1 };
        var store = new DeadlineStore(new MySqlStateStore(fixture.Lease!, clock),
            () => { if (cross) clock.Now = Deadline; });
        owner.Executor = new LocalCardUpgradeExecutor(store, new Catalog(), new FoundationExecutor(),
            () => { rolls++; return 0; }, () => Deadline - 1);
        owner.Seed = new(fixture.Account, before);
        await session.SubmitAsync(new ObserveFrameCommand("CardUpgradeDeadlineBoot"));
        var frames = new List<WirePacket>();
        var context = new RouteContext(session, (data, _) =>
        {
            frames.Add(PacketCodec.Decode(data, TransportKind.Game, PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask) with { NativeRequestIsNew = true };
        var route = LocalCardUpgradeModule.Routes().Single().Value;
        byte[] body = [0, (byte)target.Slot, (byte)(target.Slot >> 8), 1, 0, (byte)material.Slot, (byte)(material.Slot >> 8)];
        WirePacket Packet(ushort sequence) => PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,
            1, 595, sequence, body), TransportKind.Game, PacketDirection.ClientToServer);

        var rejected = await route.HandleAsync(Packet(41), context, default);
        Check.Equal("LocalCardUpgradeRejected", rejected.Outcome);
        Check.Bytes([0, 22, 0], frames.Single().Body);
        Check.Equal(before.Revision, session.Snapshot.Get<LocalAssetsSnapshot>()!.Revision);
        Check.Equal(1, rolls);
        await fixture.ColdUnchanged(before);

        cross = false;
        clock.Now = Deadline - 1;
        frames.Clear();
        var success = await route.HandleAsync(Packet(42), context, default);
        Check.Equal("LocalCardUpgradeUpgraded", success.Outcome);
        Check.Equal(2, rolls);
        var after = session.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.Equal(1u, after.Items.Single(row => row.Template.TemplateId == Material).Count);
        Check.Equal((byte)1, after.Items.Single(row => row.Template.TemplateId == Target).Attributes.EnchantUpgradeCount);
        Check.Equal(before.Gold, after.Gold);
        fixture.Account = session.Snapshot.Get<LocalAccountSnapshot>()!;
        await fixture.ColdUnchanged(after);
    }

    private sealed class ManualClock : TimeProvider
    {
        public long Now { get; set; }
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.FromUnixTimeSeconds(Now);
    }

    private sealed class DeadlineStore(ILocalAssetsStore inner, Action afterPrepare) : ILocalAssetsStore
    {
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected, CancellationToken token) =>
            inner.ReadAssetsAsync(expected, token);

        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,
            LocalAssetsSnapshot before, LocalAssetsSnapshot next, CancellationToken token) =>
            inner.PrepareAssetsAsync(expected, before, next, token);

        public async ValueTask<IPreparedLocalAssetsWrite> PrepareCardUpgradeAsync(LocalAccountSnapshot expected,
            LocalAssetsSnapshot before, LocalCardUpgradePlan plan, CancellationToken token)
        {
            var write = await inner.PrepareCardUpgradeAsync(expected, before, plan, token);
            afterPrepare();
            return write;
        }
    }

    private sealed class Catalog : ILocalCardUpgradeCatalog
    {
        public LocalCardUpgradeDefinition? Find(uint id) =>
            id == Target ? new(3, [0, 1], Hash) : id == Material ? new(3, [0], Hash) : null;
        public byte Chance(byte rarity, int materials) => 40;
    }
}
