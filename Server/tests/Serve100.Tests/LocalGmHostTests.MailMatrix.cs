using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class LocalGmHostTests
{
    private static async Task OfflineMail()
    {
        string root = Path.Combine(Program.Work, "offline-mail-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "config"));
        string pvf = GmItemCatalogTests.Write("offline-mail-resource");
        using var resources = new PvfResourceProvider(pvf);
        var items = new LocalPvfItemTemplates(resources);
        await using var session = await MailOwner.New(fixture => new LocalGmExecutor(fixture.AssetsStore,
            new LocalGameplayRulesTests.QuestCatalog(), items.GetGm, new(["local"]), new FoundationExecutor()));
        var f = session.Fixture;
        var owner = session.Owner;
        var database = f.Database!;
        Guid databaseId = await MailDatabaseId(f);
        var intent = new LocalGmMailGrantCommand("local", f.Account.Selected!.Id, 110, 3, Guid.NewGuid(), "Offline delivery test");
        var roles = await new MySqlCharacterDirectory(database.Factory, databaseId).ReadAsync(default, intent.Character);
        Check.Equal(CharacterDirectoryStatus.Ready, roles.Status);
        Check.Equal(intent.Character, roles.Characters.Single().CharacterId);
        Check.Equal(f.Account.Selected.Name, roles.Characters.Single().Name);
        string before = await Facts(f);
        var (configuration, _, instance) = await MySqlTestDatabase.LoadProfileAsync();
        var connection = new MySqlConnectionStringBuilder(configuration) { Database = database.Schema };
        await using (var db = await f.OpenMySqlAsync())
        {
            var verified = new MySqlConnectionStringBuilder(db.ConnectionString);
            string server = connection.Server.Equals("localhost", StringComparison.OrdinalIgnoreCase) ? "127.0.0.1" : connection.Server;
            Check.True(instance == database.Factory.ServerUuid && connection.Port == database.Factory.Port
                && server == verified.Server && connection.UserID == verified.UserID,
                "The child profile differs from the verified restricted MySQL fixture");
        }
        string secretVariable = "S9A1_TEST_GM_HOST_" + Guid.NewGuid().ToString("N");
        await File.WriteAllTextAsync(Path.Combine(root, "config", "server.json"), JsonSerializer.Serialize(new
        {
            Gameplay = new { GmAccounts = new[] { "local" } }, Resources = new { Pvf = pvf },
            Storage = new { Provider = "MySql", MySql = new
            {
                Database = database.Schema, DatabaseId = databaseId.ToString("D"), ServerUuid = instance.ToString("D"),
                ConnectionStringEnvironmentVariable = secretVariable
            } }
        }));
        var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string key in start.Environment.Keys.Where(k => k.StartsWith(EffectiveConfiguration.EnvironmentPrefix, StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment[secretVariable] = connection.ConnectionString;
        foreach (string arg in new[] { typeof(LocalGmOperatorService).Assembly.Location, "--root", root, "--database-id", databaseId.ToString("D"), "--gm-mail", intent.OperationId.ToString(),
            "--account", "local", "--character", intent.Character.ToString(), "--template", "110", "--count", "3", "--reason", intent.Reason }) start.ArgumentList.Add(arg);
        using (var process = Process.Start(start)!)
        {
            var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            try { await process.WaitForExitAsync(timeout.Token); }
            catch { if (!process.HasExited) process.Kill(true); await process.WaitForExitAsync(); throw; }
            string output = await stdout;
            string errors = await stderr;
            foreach (string secret in new[] { connection.ConnectionString, connection.Password }.Where(value => value.Length != 0))
                Check.True(!output.Contains(secret, StringComparison.Ordinal) && !errors.Contains(secret, StringComparison.Ordinal),
                    "The GM mail CLI exposed a fixture credential");
            Check.Equal(0, process.ExitCode);
            var reply = JsonSerializer.Deserialize<LocalGmOperatorReply>(output)!;
            Check.Equal("Queued", reply.Status); Check.True(reply.ReadBack); Check.Equal(intent.OperationId, reply.OperationId);
        }
        start.Environment.Remove(secretVariable);
        var outbox = new LocalGmMailOutbox(root, databaseId);
        string intentPath = Path.Combine(root, "runtime", "gm-mail-outbox", databaseId.ToString("N"), intent.OperationId.ToString("N") + ".json");
        string queuedBytes = await File.ReadAllTextAsync(intentPath);
        var queued = outbox.Pending().Single();
        Check.Equal(intent, queued.Intent);
        Check.Equal(databaseId, queued.DatabaseId);
        Check.True(new LocalGmMailOutbox(root).Read(intent.OperationId) is null);
        string hash = outbox.Read(intent.OperationId)!.ResourceHash;
        Check.Equal("Queued", new LocalGmMailOutbox(root, databaseId).Enqueue(intent, hash).State);
        Check.Throws<InvalidDataException>(() => outbox.Enqueue(intent with { Count = 4 }, hash));
        Check.Throws<InvalidDataException>(() => outbox.Enqueue(intent, new string('F',64)));
        Check.Equal(before, await Facts(f));
        var cold = await ColdStore(f);
        Check.Equal(0, (await cold.ReadLocalEntryAsync(owner.Id, f.Account.Epoch, default)).Selected!.Gameplay.Mailbox.Mails.Length);
        using var service = new LocalGmOperatorService(root, new(["local"]), NullLogger<LocalGmOperatorService>.Instance, items, databaseId);
        service.Register(owner); await service.StartAsync(default);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            while (outbox.Read(intent.OperationId)?.State != "Delivered") await Task.Delay(100, timeout.Token);
            Check.Equal(1, owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Mailbox.Mails.Length);
            Check.Equal("Replay", (await LocalGmOperatorService.CallMailAsync(root, intent, timeout.Token, databaseId)).Status);
            Check.True(!outbox.Pending().Any());
        }
        finally { await service.StopAsync(default); }
        cold = await ColdStore(f);
        var stored = await cold.ReadLocalEntryAsync(owner.Id, f.Account.Epoch, default);
        var delivered = stored.Selected!.Gameplay.Mailbox.Mails.Single();
        var attachment = delivered.Attachments.Single().Asset;
        Check.True(attachment.InstanceId != Guid.Empty);
        Check.Equal(intent.TemplateId, attachment.Template.TemplateId);
        Check.Equal(intent.Count, attachment.Count);
        var assets = await cold.ReadAssetsAsync(stored, default);
        Check.True(assets.Receipts.ContainsKey($"gm-mail:{intent.OperationId:N}"));
        string committed = await Facts(f);
        // Simulate a crash after player COMMIT and before the outbox completion rename.
        await File.WriteAllTextAsync(intentPath, queuedBytes);
        using var restarted = new LocalGmOperatorService(root, new(["local"]), NullLogger<LocalGmOperatorService>.Instance, items, databaseId);
        restarted.Register(owner); await restarted.StartAsync(default);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            while (new LocalGmMailOutbox(root, databaseId).Read(intent.OperationId)?.State != "Delivered") await Task.Delay(100, timeout.Token);
            Check.Equal(1, owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Mailbox.Mails.Length);
            Check.Equal(committed, await Facts(f));
        }
        finally { await restarted.StopAsync(default); }
    }

    private static async Task ActualMailMatrix()
    {
        using var effective = EffectiveConfiguration.Load(Program.Root);
        using var resources = new PvfResourceProvider(effective.PvfPath, effective.ClientProfilePath);
        var items = new LocalPvfItemTemplates(resources);
        var commerce = new LocalCommerceCatalog(resources);
        var carry = new LocalPlayerMailPolicy(resources, items); carry.Prepare([]);
        await using var session = await MailOwner.New(fixture =>
            new LocalCommerceExecutor(fixture.AssetsStore, commerce, items,
                new LocalGmExecutor(fixture.AssetsStore, new LocalGameplayRulesTests.QuestCatalog(), items.GetGm, new(["local"]), new FoundationExecutor(),
                    specialItems: commerce.FindGmSpecialItem)),
            capacity: 16, carrying: carry, weight: 1_000_000_000);
        var f = session.Fixture;
        var owner = session.Owner;
        Guid databaseId = await MailDatabaseId(f);
        string root = Path.Combine(Program.Work, "actual-mail-pipe");
        using var service = new LocalGmOperatorService(root, new(["local"]), NullLogger<LocalGmOperatorService>.Instance, items, databaseId, commerce: commerce);
        service.Register(owner); await service.StartAsync(default);
        var shared = new uint[] { 3033, 3034, 3035, 3036, 3037, 3262, 10100115, 10100116, 10099773, 10099774, 10099775, 10158124 };
        var ordinary = new uint[] { 3330, 490701707, 607, 3600, 10600191, 90000, 2050, 26001, 33900, 24 };
        var ids = new Dictionary<uint, Guid>(); ushort seq = 1;
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        try
        {
            foreach (uint id in shared.Concat(shared).Concat(ordinary))
            {
                bool material = Array.IndexOf(shared, id) >= 0;
                uint count = material ? 2U : 1U;
                var intent = new LocalGmMailGrantCommand("local", f.Account.Selected!.Id, id, count, Guid.NewGuid(), "Actual PVF mail matrix");
                var sent = await LocalGmOperatorService.CallMailAsync(root, intent, timeout.Token, databaseId);
                Check.True(sent.Status == "Granted" && sent.ReadBack, $"Mail {id}: {sent.Status} {sent.Reason}");
                if (id == 10600191)
                {
                    // 符文直达专用 list=46 容器，不进入普通邮箱或消耗品栏。
                    Check.Equal(0L, sent.MailGrant!.MailId);
                    var runeAccount = owner.Snapshot.Get<LocalAccountSnapshot>()!;
                    var stone = runeAccount.Selected!.Gameplay.SpecialAssets.Items.Single(r => r.Template.TemplateId == id);
                    Check.Equal((byte)46, stone.Location);
                    Check.True(stone.Slot is >= 80 and <= 319);
                    Check.True(stone.InstanceId != Guid.Empty && LocalSpecialAssetsRules.DetailIdentity(stone) != Guid.Empty);
                    var runeCold = await ColdStore(f, carry);
                    var runeSaved = await runeCold.ReadLocalEntryAsync(owner.Id, runeAccount.Epoch, timeout.Token);
                    Check.True(LocalSpecialAssetsRules.Same(stone, runeSaved.Selected!.Gameplay.SpecialAssets.Items.Single(r => r.Template.TemplateId == id)));
                    var runeAssets = await runeCold.ReadAssetsAsync(runeSaved, timeout.Token);
                    Check.True(LocalItemRules.All(runeAssets).All(r => r.Template.TemplateId != id));
                    Check.Equal("Replay", (await LocalGmOperatorService.CallMailAsync(root, intent, timeout.Token, databaseId)).Status);
                    continue;
                }
                var mail = owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Mailbox.Mails.Single(m => m.MailId == sent.MailGrant!.MailId);
                var attachment = mail.Attachments.Single(); Check.Equal(id, attachment.Asset.Template.TemplateId);
                Check.Equal(count, attachment.Asset.Count); Check.True(attachment.Asset.InstanceId != Guid.Empty);
                Check.Equal("Replay", (await LocalGmOperatorService.CallMailAsync(root, intent, timeout.Token, databaseId)).Status);
                var claim = (await owner.SubmitAsync(new LocalMailClaimCommand(seq++, [attachment.ClaimId]), timeout.Token)).Outcome as LocalCommerceOutcome;
                Check.True(claim?.Result == LocalCommerceStatus.MailClaimed, $"Claim {id}: {claim?.Reason}");
                var account = owner.Snapshot.Get<LocalAccountSnapshot>()!;
                var cold = await ColdStore(f, carry);
                var saved = await cold.ReadLocalEntryAsync(owner.Id, account.Epoch, timeout.Token);
                var assets = await cold.ReadAssetsAsync(saved, timeout.Token);
                var row = LocalItemRules.All(assets).Single(r => r.Template.TemplateId == id);
                if (material)
                {
                    Check.Equal((ushort)(363 + Array.IndexOf(shared, id)), row.Slot);
                    Check.Equal(ids.ContainsKey(id) ? 4U : 2U, row.Count);
                    if (ids.TryGetValue(id, out var prior)) Check.Equal(prior, row.InstanceId);
                    else { ids.Add(id, row.InstanceId); Check.Equal(attachment.Asset.InstanceId, row.InstanceId); }
                }
                else Check.Equal(attachment.Asset.InstanceId, row.InstanceId);
                Check.Equal("Replay", (await LocalGmOperatorService.CallMailAsync(root, intent, timeout.Token, databaseId)).Status);
                var remove = (await owner.SubmitAsync(new LocalMailChangeCommand(seq++, [mail.MailId], 0), timeout.Token)).Outcome as LocalCommerceOutcome;
                Check.Equal(LocalCommerceStatus.MailChanged, remove!.Result);
            }
            foreach (uint id in new uint[] { 106530427, 100330962, 400960001, 2147483647 })
            {
                int before = owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Mailbox.Mails.Length;
                var rejected = await LocalGmOperatorService.CallMailAsync(root, new("local", f.Account.Selected!.Id, id, 1, Guid.NewGuid(), "Unsupported mail"), timeout.Token, databaseId);
                Check.Equal("Rejected", rejected.Status);
                Check.Equal(before, owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Mailbox.Mails.Length);
            }
            f.Account = owner.Snapshot.Get<LocalAccountSnapshot>()!; f.Assets = owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        }
        finally { await service.StopAsync(default); }
        await owner.DisposeAsync();
        using (var roster = await f.EntryStore.PrepareSaveAsync(f.Account, f.Account with { Selected = null, Phase = LocalEntryPhase.CharacterList }, false, default))
        { roster.Commit(); f.Account = roster.Proposed; }
        var template = new LocalEntryTests.SyntheticTemplates().Get(0)!;
        using (var create = await f.EntryStore.PrepareCreateAsync(f.Account, "MailBuddy", template, 1, default)) { create.Commit(); f.Account = create.Proposed; }
        using (var select = await f.EntryStore.PrepareSaveAsync(f.Account, f.Account with { Selected = f.Account.Characters.Last(), Phase = LocalEntryPhase.TownReady }, false, default))
        { select.Commit(); f.Account = select.Proposed; }
        var other = await (await ColdStore(f, carry)).ReadAssetsAsync(f.Account, default);
        foreach (var pair in ids) { var row = other.Items.Single(r => r.Template.TemplateId == pair.Key); Check.Equal(pair.Value, row.InstanceId); Check.Equal(4U, row.Count); }
    }
}
