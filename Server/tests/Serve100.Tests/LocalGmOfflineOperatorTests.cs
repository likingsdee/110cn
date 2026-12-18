using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class LocalGmOfflineOperatorTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("Offline GM operator confirms durable wallet and mail without a login", Delivery);
        yield return ("Offline GM operator retains busy and uncertain requests with original identity", Uncertain);
        yield return ("Offline GM pump reaches later requests behind busy accounts", Pump);
        yield return ("Offline GM batch mail grants preserve order across accounts, replay idempotently and keep outbox index in sync", BatchAndOutboxIndex);
    }

    private sealed class Store : ILocalGmOfflineGrantStore
    {
        public int Calls;
        public bool Busy;
        public bool ReadBack = true;
        public bool ThrowReadBack;
        public Guid? BusyThrough;
        public Task<LocalGmOfflineGrantResult> GrantWalletAsync(LocalGmWalletGrantCommand command, CancellationToken token)
            => Reply(command.Account, command.Character, command.OperationId, command.CeraAmount,
                $"gm-wallet:{command.OperationId:N}", JsonSerializer.Serialize(new LocalGmWalletAuditResult(0,
                    command.CeraAmount, 0, command.GoldAmount, Guid.NewGuid(), 1, 0, 0, Guid.NewGuid())), token);
        public Task<LocalGmOfflineGrantResult> GrantMailAsync(LocalGmMailGrantCommand command, LocalItemTemplate? template,
            CancellationToken token)
            => Reply(command.Account, command.Character, command.OperationId, 0, $"gm-mail:{command.OperationId:N}",
                JsonSerializer.Serialize(new LocalGmMailAuditResult(1, command.TemplateId, command.Count,
                    template?.ResourceHash ?? LocalGmOfflineGrantRules.GoldOnlyResourceHash) { Gold = command.Gold }), token);
        private Task<LocalGmOfflineGrantResult> Reply(string name, ushort character, Guid operation, long cera,
            string key, string result, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Interlocked.Increment(ref Calls);
            if (ThrowReadBack) throw new InvalidDataException("Committed receipt cold read is malformed");
            if (Busy || BusyThrough is { } last && operation.CompareTo(last) <= 0)
                return Task.FromResult(new LocalGmOfflineGrantResult(LocalGmOfflineGrantStatus.Busy));
            var target = new LocalCharacter(character, 0, "TARGET", 0, 100, 1, 1,
                new(ImmutableDictionary<string, long>.Empty), 38, 1, 0, 0, 0, 0, new('A', 64));
            var account = LocalAccountSnapshot.Empty(Guid.Empty, name) with { Characters = [target], Selected = target };
            var assets = new LocalAssetsSnapshot(Guid.Empty, 0, character, 1, []) { Cera = cera, AccountRevision = 1,
                Receipts = ImmutableDictionary<string, LocalRewardReceipt>.Empty.Add(key, new(key, "frozen", result)) };
            return Task.FromResult(new LocalGmOfflineGrantResult(LocalGmOfflineGrantStatus.Granted, account, assets, ReadBack: ReadBack));
        }
    }

    private static string Root() => Path.Combine(Program.Work, "offline-gm-host-" + Guid.NewGuid().ToString("N"));
    private static LocalGmWalletGrantCommand Wallet(Guid? operation = null)
        => new("cloud:7", 1, 100, 0, operation ?? Guid.Parse("31570001" + Guid.NewGuid().ToString("D")[8..]), "Offline GM test");

    private static async Task Delivery()
    {
        string root = Root(); Guid database = Guid.NewGuid(); var store = new Store();
        using var resources = new PvfResourceProvider(GmItemCatalogTests.Write("offline-host-mail"));
        var items = new LocalPvfItemTemplates(resources);
        using var service = new LocalGmOperatorService(root, new([], operatorAllAccounts: true),
            NullLogger<LocalGmOperatorService>.Instance, items, database, store);
        var wallet = Wallet(); var outbox = new LocalGmWalletOutbox(root, database); outbox.Enqueue(wallet);
        var credited = await service.GrantWalletAsync(wallet, default);
        Check.Equal("Granted", credited.Status); Check.True(credited.ReadBack); Check.Equal(100L, credited.CurrentCera);
        Check.True(credited.WalletGrant is not null); Check.Equal("Delivered", outbox.Read(wallet.OperationId)!.State);
        Check.Equal("Replay", (await service.GrantWalletAsync(wallet, default)).Status);
        Check.Equal("Rejected", (await service.GrantWalletAsync(wallet with { CeraAmount = 101 }, default)).Status);
        Check.Equal(1, store.Calls);
        var mail = new LocalGmMailGrantCommand("cloud:7", 1, 110, 3, Guid.NewGuid(), "Offline GM test");
        var delivered = await service.GrantMailAsync(mail, default);
        Check.Equal("Granted", delivered.Status); Check.True(delivered.ReadBack); Check.Equal(1L, delivered.MailGrant!.MailId);
        var mailOutbox = new LocalGmMailOutbox(root, database);
        Check.Equal("Delivered", mailOutbox.Read(mail.OperationId)!.State);
        Check.Equal("Replay", (await service.GrantMailAsync(mail, default)).Status);
        Check.Equal("Rejected", (await service.GrantMailAsync(mail with { Count = 4 }, default)).Status);
        Check.Equal(2, store.Calls);
    }

    private static async Task Uncertain()
    {
        string root = Root(); Guid database = Guid.NewGuid(); var store = new Store { Busy = true };
        using var resources = new PvfResourceProvider(GmItemCatalogTests.Write("offline-host-uncertain"));
        var items = new LocalPvfItemTemplates(resources);
        using var service = new LocalGmOperatorService(root, new([], operatorAllAccounts: true),
            NullLogger<LocalGmOperatorService>.Instance, items, database, store);
        var wallet = Wallet(); var outbox = new LocalGmWalletOutbox(root, database); outbox.Enqueue(wallet);
        Check.Equal("Queued", (await service.GrantWalletAsync(wallet, default)).Status);
        store.Busy = false; store.ReadBack = false;
        Check.Equal("Unconfirmed", (await service.GrantWalletAsync(wallet, default)).Status);
        Check.Equal("Queued", outbox.Read(wallet.OperationId)!.State);
        store.ReadBack = true;
        Check.Equal("Granted", (await service.GrantWalletAsync(wallet, default)).Status);
        Check.Equal(wallet, outbox.Read(wallet.OperationId)!.Intent);
        store.ThrowReadBack = true;
        var mail = new LocalGmMailGrantCommand("cloud:7", 1, 110, 3, Guid.NewGuid(), "Offline GM test");
        Check.Equal("Unconfirmed", (await service.GrantMailAsync(mail, default)).Status);
        var mailOutbox = new LocalGmMailOutbox(root, database);
        Check.Equal("Queued", mailOutbox.Read(mail.OperationId)!.State);
        store.ThrowReadBack = false;
        Check.Equal("Granted", (await service.GrantMailAsync(mail, default)).Status);
    }

    private static async Task Pump()
    {
        string root = Root(); Guid database = Guid.NewGuid(); var store = new Store();
        var outbox = new LocalGmWalletOutbox(root, database);
        var commands = Enumerable.Range(0, 20).Select(_ => Wallet()).OrderBy(x => x.OperationId).ToArray();
        store.BusyThrough = commands[15].OperationId;
        foreach (var command in commands) outbox.Enqueue(command);
        using var service = new LocalGmOperatorService(root, new([], operatorAllAccounts: true),
            NullLogger<LocalGmOperatorService>.Instance, databaseId: database, offline: store);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        await service.StartAsync(deadline.Token);
        try
        {
            while (outbox.Read(commands[^1].OperationId)!.State == "Queued")
                await Task.Delay(50, deadline.Token);
            Check.Equal("Delivered", outbox.Read(commands[^1].OperationId)!.State);
            Check.Equal("Queued", outbox.Read(commands[0].OperationId)!.State);
        }
        finally { await service.StopAsync(CancellationToken.None); }
    }

    private static async Task BatchAndOutboxIndex()
    {
        string root = Root(); Guid database = Guid.NewGuid(); var store = new Store();
        using var resources = new PvfResourceProvider(GmItemCatalogTests.Write("offline-host-batch"));
        var items = new LocalPvfItemTemplates(resources);
        using var service = new LocalGmOperatorService(root, new([], operatorAllAccounts: true),
            NullLogger<LocalGmOperatorService>.Instance, items, database, store);
        var batch = new LocalGmMailGrantCommand[]
        {
            new("cloud:1", 1, 110, 2, Guid.NewGuid(), "Batch item 1"),
            new("cloud:2", 2, 110, 3, Guid.NewGuid(), "Batch item 2"),
            new("cloud:1", 1, 110, 4, Guid.NewGuid(), "Batch item 3"),
            new("cloud:3", 3, 110, 5, Guid.NewGuid(), "Batch item 4")
        };
        var first = await service.GrantMailBatchAsync(new(batch), default);
        Check.Equal(4, first.Replies.Length);
        for (int i = 0; i < batch.Length; i++)
        {
            Check.Equal(batch[i].OperationId, first.Replies[i].OperationId);
            Check.Equal("Granted", first.Replies[i].Status);
            Check.True(first.Replies[i].ReadBack);
        }
        Check.Equal(4, store.Calls);
        // Replaying the exact batch must return Replay without touching the store again.
        var replay = await service.GrantMailBatchAsync(new(batch), default);
        for (int i = 0; i < batch.Length; i++)
            Check.Equal("Replay", replay.Replies[i].Status);
        Check.Equal(4, store.Calls);
        // Verify LocalGmMailOutbox index tracks terminal entries and still picks up newly added external files.
        var outbox = new LocalGmMailOutbox(root, database);
        Check.Equal(0, outbox.Pending().Count());
        var external = new LocalGmMailGrantCommand("cloud:4", 4, 110, 1, Guid.NewGuid(), "External queued");
        new LocalGmMailOutbox(root, database).Enqueue(external, items.GetGm(110)!.ResourceHash);
        Check.Equal(1, outbox.Pending().Count());
        Check.Equal(external.OperationId, outbox.Pending().Single().Intent.OperationId);
    }
}
