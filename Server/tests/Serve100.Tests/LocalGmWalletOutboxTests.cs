using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class LocalGmWalletOutboxTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("Wallet durable outbox validates intent and recovers exact scoped terminal result", Recovery);
        yield return ("Wallet durable outbox bounds pending count and disk entry bytes", Bounds);
        yield return ("Wallet operator returns saved confirmed result without an online owner", Terminal);
        yield return ("Wallet same-user operator IPC permits authorized account and denies unauthorized account", Pipe);
    }
    public static IEnumerable<(string, Func<Task>)> MySqlCases()
    {
        yield return ("MySQL cloud wallet queue verifies target and recovers owner COMMIT exactly once after restart", Delivery);
    }
    private static string Root() => Path.Combine(Program.Work, "wallet-outbox-" + Guid.NewGuid().ToString("N"));
    private static LocalGmWalletGrantCommand Intent(string account = "cloud:7", ushort character = 1)
    {
        byte[] bytes = Guid.NewGuid().ToByteArray();
        BinaryPrimitives.WriteUInt16LittleEndian(bytes, character); bytes[2] = 0x57; bytes[3] = 0x31;
        return new(account, character, 12345, 0, new Guid(bytes), "Synthetic operator recharge");
    }
    private static string PathFor(string root, Guid database, Guid operation) => Path.Combine(root, "runtime", "gm-wallet-outbox",
        database.ToString("N"), operation.ToString("N") + ".json");
    private static Task Recovery()
    {
        string root = Root(); Guid database = Guid.NewGuid(), other = Guid.NewGuid();
        var outbox = new LocalGmWalletOutbox(root, database); var intent = Intent();
        foreach (var bad in new[] { intent with { Account = "other" }, intent with { Character = 2 },
            intent with { OperationId = Guid.NewGuid() }, intent with { CeraAmount = -1 }, intent with { GoldAmount = (long)int.MaxValue + 1 },
            intent with { CeraAmount = 0 }, intent with { Reason = "bad\nreason" }, intent with { Reason = new string('a', 257) } })
            Check.Throws<InvalidDataException>(() => outbox.Enqueue(bad));
        var queued = outbox.Enqueue(intent);
        Check.Equal(database, queued.DatabaseId); Check.Equal(intent, outbox.Pending().Single().Intent);
        Check.Equal(queued, new LocalGmWalletOutbox(root, database).Enqueue(intent));
        foreach (var conflict in new[] { intent with { Account = "cloud:8" }, intent with { CeraAmount = 1 }, intent with { GoldAmount = 1 }, intent with { Reason = "changed" } })
            Check.Throws<InvalidDataException>(() => outbox.Enqueue(conflict));
        Check.True(new LocalGmWalletOutbox(root, other).Read(intent.OperationId) is null);
        Directory.CreateDirectory(Path.GetDirectoryName(PathFor(root, other, intent.OperationId))!);
        File.Copy(PathFor(root, database, intent.OperationId), PathFor(root, other, intent.OperationId));
        Check.Throws<InvalidDataException>(() => new LocalGmWalletOutbox(root, other).Read(intent.OperationId));
        outbox.Complete(intent, "Delivered", "confirmed result");
        Check.Equal("confirmed result", new LocalGmWalletOutbox(root, database).Read(intent.OperationId)!.Result);
        Check.True(!outbox.Pending().Any());
        Check.Throws<InvalidDataException>(() => outbox.Complete(intent with { CeraAmount = 1 }, "Delivered", "confirmed result"));
        Check.Throws<InvalidDataException>(() => outbox.Complete(intent, "Rejected", "changed terminal result"));
        Check.True(!Directory.EnumerateFiles(Path.GetDirectoryName(PathFor(root, database, intent.OperationId))!, "*.tmp").Any());
        return Task.CompletedTask;
    }
    private static Task Bounds()
    {
        string root = Root(); Guid database = Guid.NewGuid(); var outbox = new LocalGmWalletOutbox(root, database); var first = Intent();
        outbox.Enqueue(first);
        Check.Throws<InvalidDataException>(() => outbox.Complete(first, "Delivered", new string('x', 16384)));
        Check.Equal("Queued", outbox.Read(first.OperationId)!.State);
        for (int i = 1; i < 1000; i++)
        {
            var next = Intent();
            File.WriteAllBytes(PathFor(root, database, next.OperationId), JsonSerializer.SerializeToUtf8Bytes(
                new LocalGmWalletOutbox.Entry(next, "Queued", DateTimeOffset.UtcNow, DatabaseId: database)));
        }
        Check.Throws<InvalidDataException>(() => outbox.Enqueue(Intent()));
        outbox.Complete(first, "Rejected", "synthetic rejected result");
        Check.Equal("Queued", outbox.Enqueue(Intent()).State);
        var huge = Intent(); File.WriteAllText(PathFor(root, database, huge.OperationId), new string('x', 16385));
        Check.Throws<InvalidDataException>(() => outbox.Read(huge.OperationId));
        return Task.CompletedTask;
    }
    private static async Task Terminal()
    {
        string root = Root(); Guid database = Guid.NewGuid(); var intent = Intent(); var outbox = new LocalGmWalletOutbox(root, database);
        var result = new LocalGmWalletAuditResult(0, intent.CeraAmount, 0, 0, Guid.NewGuid(), 1, 0, 0, Guid.NewGuid());
        var delivered = new LocalGmOperatorReply("Granted", intent.OperationId, CurrentCera: intent.CeraAmount, CharacterRevision: 1,
            AccountRevision: 1, ReadBack: true, WalletGrant: result);
        outbox.Enqueue(intent); outbox.Complete(intent, "Delivered", JsonSerializer.Serialize(delivered));
        using var service = new LocalGmOperatorService(root, new([], operatorAllAccounts: true), NullLogger<LocalGmOperatorService>.Instance, databaseId: database);
        var actual = await service.GrantWalletAsync(intent, default);
        Check.Equal(delivered with { Status = "Replay" }, actual);
        using var explicitAccount = new LocalGmOperatorService(root, new(["cloud:7"]), NullLogger<LocalGmOperatorService>.Instance, databaseId: database);
        Check.Equal(actual, await explicitAccount.GrantWalletAsync(intent, default));
        Check.Equal("Rejected", (await service.GrantWalletAsync(intent with { CeraAmount = 1 }, default)).Status);
        using var forbidden = new LocalGmOperatorService(root, new([]), NullLogger<LocalGmOperatorService>.Instance, databaseId: database);
        Check.Equal("Forbidden", (await forbidden.GrantWalletAsync(intent, default)).Status);
        var blocked = Intent(); outbox.Enqueue(blocked);
        Check.Equal("Forbidden", (await forbidden.GrantWalletAsync(blocked, default)).Status);
        Check.Equal("Rejected", outbox.Read(blocked.OperationId)!.State);
    }
    private static async Task Pipe()
    {
        string root = Root(); Guid database = Guid.NewGuid(); using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var service = new LocalGmOperatorService(root, new(["local"]), NullLogger<LocalGmOperatorService>.Instance, databaseId: database);
        await service.StartAsync(timeout.Token);
        try
        {
            Check.Equal("Rejected", (await LocalGmOperatorService.CallWalletAsync(root, Intent("local"), timeout.Token, database)).Status);
            Check.Equal("Forbidden", (await LocalGmOperatorService.CallWalletAsync(root, Intent("cloud:7"), timeout.Token, database)).Status);
            var mail = new LocalGmMailGrantCommand("local", 1, 110, 1, Guid.NewGuid(), "Synthetic IPC scope test");
            Check.Equal("NotConnected", (await LocalGmOperatorService.CallMailAsync(root, mail, timeout.Token, Guid.NewGuid())).Status);
        }
        finally { await service.StopAsync(CancellationToken.None); }
    }
    private sealed record Seed : SessionCommand;
    private sealed record SeedResult(LocalAccountSnapshot Account, LocalAssetsSnapshot Assets) : IModuleOutcome
    { public string Status => "WalletSeed"; public ImmutableArray<IModuleState> StateChanges => [Account, Assets]; }
    private sealed class Executor : ICommandExecutor
    {
        public LocalGmGameTests.Fixture Fixture = null!;
        public string? RejectReason;
        public bool RejectWalletReadback;
        public bool MalformedMailReadback;
        public Func<uint, LocalItemTemplate?>? Items;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
            => command is Seed ? ValueTask.FromResult(new CommandEffect("WalletSeed", new SeedResult(Fixture.Account, Fixture.Assets)))
                : RejectReason is not null ? ValueTask.FromResult(new CommandEffect("LocalGm",
                    new LocalGmOutcome(LocalGmStatus.Rejected, context.Snapshot.Get<LocalAccountSnapshot>()!,
                        context.Snapshot.Get<LocalAssetsSnapshot>(), Reason: RejectReason)))
                : RejectWalletReadback && command is LocalGmWalletGrantCommand wallet
                    && context.Snapshot.Get<LocalAssetsSnapshot>()!.Receipts.ContainsKey($"gm-wallet:{wallet.OperationId:N}")
                    ? ValueTask.FromResult(new CommandEffect("LocalGm", new LocalGmOutcome(LocalGmStatus.Rejected,
                        context.Snapshot.Get<LocalAccountSnapshot>()!, context.Snapshot.Get<LocalAssetsSnapshot>(),
                        Reason: "Operator wallet grants require a ready town owner")))
                : MalformedMailReadback && command is LocalGmMailGrantCommand mail
                    && context.Snapshot.Get<LocalAssetsSnapshot>()!.Receipts.ContainsKey($"gm-mail:{mail.OperationId:N}")
                    ? ValueTask.FromResult(new CommandEffect("UnexpectedReadback"))
                : (Items is null ? Fixture.Executor(policy: new([], operatorAllAccounts: true))
                    : new LocalGmExecutor(Fixture.AssetsStore, new LocalGameplayRulesTests.QuestCatalog(), Items,
                        new([], operatorAllAccounts: true), new FoundationExecutor())).ExecuteAsync(command, context, token);
    }
    private static async Task Delivery()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40)); var token = timeout.Token;
        var executor = new Executor(); await using var owner = new GameSession(8, executor);
        await using var fixture = executor.Fixture = await LocalGmGameTests.NewMySql(owner.Id, accountName: "cloud:7");
        long beforeCera = fixture.Assets.Cera;
        Guid database;
        await using (var db = await fixture.Database!.Factory.OpenAsync(token))
            database = (await MySqlSchemaMigrations.ReadStateAsync(db, null, "", token))!.DatabaseId;
        string root = Root(); Directory.CreateDirectory(Path.Combine(root, "config"));
        var (configuration, _, _) = await MySqlTestDatabase.LoadProfileAsync(token);
        const string secret = "S9A1_MYSQL_WALLET_OUTBOX_FIXTURE";
        string? previous = Environment.GetEnvironmentVariable(secret);
        Environment.SetEnvironmentVariable(secret, new MySqlConnector.MySqlConnectionStringBuilder(configuration) { Database = fixture.Database.Schema }.ConnectionString);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "config", "server.json"), JsonSerializer.Serialize(new
            {
                Storage = new { Provider = "MySql", MySql = new { Database = fixture.Database.Schema, ServerUuid = fixture.Database.Factory.ServerUuid,
                    DatabaseId = database, ConnectionStringEnvironmentVariable = secret } }
            }), token);
            var intent = Intent(character: fixture.Account.Selected!.Id); var outbox = new LocalGmWalletOutbox(root, database);
            using (var initial = new LocalGmOperatorService(root, new([], operatorAllAccounts: true), NullLogger<LocalGmOperatorService>.Instance, databaseId: database))
            {
                Check.Equal("Rejected", (await initial.GrantWalletAsync(intent with { Account = "cloud:8" }, token)).Status);
                Check.True(outbox.Read(intent.OperationId) is null);
                var queued = await initial.GrantWalletAsync(intent, token); Check.Equal("Queued", queued.Status); Check.True(queued.ReadBack);
                Check.Equal("Rejected", (await initial.GrantWalletAsync(intent with { CeraAmount = 1 }, token)).Status);
            }
            Check.Equal(beforeCera, fixture.Assets.Cera);
            byte[] queuedBytes = await File.ReadAllBytesAsync(PathFor(root, database, intent.OperationId), token);
            await owner.SubmitAsync(new Seed(), token);
            using (var service = new LocalGmOperatorService(root, new([], operatorAllAccounts: true), NullLogger<LocalGmOperatorService>.Instance, databaseId: database))
            {
                service.Register(owner);
                // A scene/selection change after host eligibility checks cannot terminate a durable delivery.
                foreach (string transient in new[] { "Operator wallet grants require a ready town owner", "Operator target is not the currently selected account and character" })
                {
                    executor.RejectReason = transient;
                    Check.Equal("Queued", (await service.GrantWalletAsync(intent, token)).Status);
                    Check.Equal("Queued", outbox.Read(intent.OperationId)!.State);
                }
                executor.RejectReason = null;
                await service.StartAsync(token);
                try { while (outbox.Read(intent.OperationId)?.State != "Delivered") await Task.Delay(50, token); }
                finally { await service.StopAsync(CancellationToken.None); }
            }
            var account = owner.Snapshot.Get<LocalAccountSnapshot>()!;
            var assets = await fixture.ReadColdAssets(account, token);
            Check.Equal(beforeCera + intent.CeraAmount, assets.Cera); Check.Equal(1, assets.Receipts.Count);
            // Crash after owner COMMIT but before outbox terminal replacement: the original intent must replay.
            await File.WriteAllBytesAsync(PathFor(root, database, intent.OperationId), queuedBytes, token);
            using (var restarted = new LocalGmOperatorService(root, new([], operatorAllAccounts: true), NullLogger<LocalGmOperatorService>.Instance, databaseId: database))
            {
                restarted.Register(owner); await restarted.StartAsync(token);
                try { while (outbox.Read(intent.OperationId)?.State != "Delivered") await Task.Delay(50, token); }
                finally { await restarted.StopAsync(CancellationToken.None); }
            }
            var after = await fixture.ReadColdAssets(owner.Snapshot.Get<LocalAccountSnapshot>()!, token);
            Check.True(LocalItemRules.SameAssets(assets, after)); Check.Equal(assets.Revision, after.Revision);
            using var offline = new LocalGmOperatorService(root, new([], operatorAllAccounts: true), NullLogger<LocalGmOperatorService>.Instance, databaseId: database);
            var replay = await offline.GrantWalletAsync(intent, token);
            Check.Equal("Replay", replay.Status); Check.True(replay.ReadBack && replay.WalletGrant is not null);
            Check.Equal(beforeCera + intent.CeraAmount, replay.CurrentCera);

            // The first owner grant commits; an incomplete second read must preserve uncertainty, not claim queued-only work or rejection.
            var uncertain = Intent(character: intent.Character);
            using var readback = new LocalGmOperatorService(root, new([], operatorAllAccounts: true),
                NullLogger<LocalGmOperatorService>.Instance, databaseId: database);
            readback.Register(owner); executor.RejectWalletReadback = true;
            var unconfirmed = await readback.GrantWalletAsync(uncertain, token);
            Check.Equal("Unconfirmed", unconfirmed.Status); Check.True(!unconfirmed.ReadBack);
            Check.Equal("Queued", outbox.Read(uncertain.OperationId)!.State);
            executor.RejectWalletReadback = false;
            Check.Equal("Replay", (await readback.GrantWalletAsync(uncertain, token)).Status);
            Check.Equal(beforeCera + intent.CeraAmount + uncertain.CeraAmount,
                (await fixture.ReadColdAssets(owner.Snapshot.Get<LocalAccountSnapshot>()!, token)).Cera);

            using var resources = new PvfResourceProvider(GmItemCatalogTests.Write("mail-readback-uncertainty"));
            var items = new LocalPvfItemTemplates(resources); items.PrepareGm(110); executor.Items = items.GetGm;
            var mail = new LocalGmMailGrantCommand("cloud:7", intent.Character, 110, 1, Guid.NewGuid(), "Synthetic uncertain mail readback");
            var mailOutbox = new LocalGmMailOutbox(root, database); mailOutbox.Enqueue(mail, items.GetGm(110)!.ResourceHash);
            using var mailService = new LocalGmOperatorService(root, new([], operatorAllAccounts: true),
                NullLogger<LocalGmOperatorService>.Instance, items, database);
            mailService.Register(owner); executor.MalformedMailReadback = true;
            unconfirmed = await mailService.GrantMailAsync(mail, token);
            Check.Equal("Unconfirmed", unconfirmed.Status); Check.True(!unconfirmed.ReadBack);
            Check.Equal("Queued", mailOutbox.Read(mail.OperationId)!.State);
            executor.MalformedMailReadback = false;
            Check.Equal("Replay", (await mailService.GrantMailAsync(mail, token)).Status);
            Check.Equal(1, owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Mailbox.Mails.Length);
        }
        finally { Environment.SetEnvironmentVariable(secret, previous); }
    }
}
