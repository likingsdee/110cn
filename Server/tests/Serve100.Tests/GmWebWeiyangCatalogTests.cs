using Serve100.Host;
using Serve100.Game;
using Serve100.Infrastructure.Storage;
using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;

namespace Serve100.Tests;

internal static class GmWebWeiyangCatalogTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("GM Weiyang legacy cache retains ordinary search without enabling custom grants", Legacy);
        yield return ("GM Weiyang metadata loads from bound cache without decoding PVF", RoundTrip);
        yield return ("GM Weiyang malformed metadata cannot replace a valid catalog", Invalid);
        yield return ("GM Weiyang HTTP intent freezes options and rejects invalid custom shape", Requests);
        yield return ("GM Weiyang operator journals full custom intent and verifies aggregate receipt hash", Operator);
    }

    private static string Root()
    {
        string root = Path.Combine(Program.Work, "gm-weiyang-cache-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root); return root;
    }
    private static readonly string Hash = new('A', 64);
    private static GmWebItem Item => new(400410171, "稀有辟邪玉", "equipment", "odd", 1, 2, "equipment/odd.equ");
    private static GmWebWeiyangTemplate Template => new(400410171, "稀有辟邪玉", 0, 2,
        [new(0, "辟邪玉词条", [new(6, "skill attack bonus amplify", "技能攻击力增幅", -30, 30)])], Hash);

    private static async Task Legacy()
    {
        string root = Root(), pvf = Path.Combine(root, "missing.pvf"), cache = Path.Combine(root, "cache.json");
        await GmWebCatalog.WriteCacheAsync(cache, pvf, null, Hash, [Item], default);
        var catalog = new GmWebCatalog(); await catalog.LoadAsync(pvf, null, Hash, default, cache);
        Check.True(catalog.Ready); Check.True(!catalog.WeiyangReady); Check.Equal(0, catalog.WeiyangTemplates.Count);
        Check.Equal(Item, catalog.Items.Single()); Check.True(!File.Exists(pvf));
    }
    private static async Task RoundTrip()
    {
        string root = Root(), pvf = Path.Combine(root, "missing.pvf"), cache = Path.Combine(root, "cache.json");
        await GmWebCatalog.WriteCacheAsync(cache, pvf, null, Hash, [Item], default, [Template]);
        var catalog = new GmWebCatalog(); await catalog.LoadAsync(pvf, null, Hash, default, cache);
        Check.True(catalog.Ready, catalog.Error ?? "catalog unavailable"); Check.True(catalog.WeiyangReady);
        var actual = catalog.WeiyangTemplates.Single(); Check.Equal(Template.TemplateId, actual.TemplateId);
        Check.Equal(Template.Slots[0].Options[0], actual.Slots[0].Options[0]); Check.True(!File.Exists(pvf));
    }
    private static async Task Invalid()
    {
        string root = Root(), pvf = Path.Combine(root, "missing.pvf"), cache = Path.Combine(root, "cache.json");
        await GmWebCatalog.WriteCacheAsync(cache, pvf, null, Hash, [Item], default, [Template]);
        byte[] original = await File.ReadAllBytesAsync(cache);
        var bad = new[]
        {
            Template with { Slots = [] },
            Template with { SubType = 2 },
            Template with { Slots = [Template.Slots[0] with { MountingId = 1 }] },
            Template with { Slots = [Template.Slots[0] with { Options = [new(6,"wrong-key","错误",1,2)] }] },
            Template with { Slots = [Template.Slots[0] with { Options = [new(6,"skill attack bonus amplify","错误",1,128)] }] }
        };
        foreach (var template in bad)
        {
            await Check.ThrowsAsync<InvalidDataException>(() => GmWebCatalog.WriteCacheAsync(cache, pvf, null, Hash,
                [Item], default, [template]));
            byte[] current = await File.ReadAllBytesAsync(cache);
            Check.True(original.SequenceEqual(current));
        }
    }

    private static Task Requests()
    {
        var request = new GmWebGrantRequest(1, 400410171, 2, Guid.NewGuid(), "source")
            { Weiyang = new(new(new(6, 3, 0))) };
        Check.True(GmWebCommand.WeiyangRequestError(request, [Template]) is null);
        foreach (var invalid in new[] { request with { Count = 101 }, request with { Weiyang = null },
            request with { TemplateId = 999 }, request with { Weiyang = new(new(new(6, 0, 0))) },
            request with { Weiyang = new(new(new(6, 31, 0))) },
            request with { Weiyang = new(new(new(6, 3, 1))) },
            request with { Weiyang = new(new(new(6, 3, 0), new(6, 3, 0))) } })
            Check.True(GmWebCommand.WeiyangRequestError(invalid, [Template]) is not null);
        string root = Root(); GmWebCommand.FreezeRequest(root, request);
        GmWebCommand.FreezeRequest(root, JsonSerializer.Deserialize<GmWebGrantRequest>(JsonSerializer.Serialize(request))!);
        Check.Throws<InvalidDataException>(() => GmWebCommand.FreezeRequest(root,
            request with { Weiyang = new(new(new(6, 4, 0))) }));
        Check.True(!JsonSerializer.Serialize(request with { Weiyang = null }).Contains("Weiyang", StringComparison.Ordinal));
        return Task.CompletedTask;
    }

    private sealed class Offline(LocalGmWeiyangMailRules rules) : ILocalGmOfflineGrantStore
    {
        public bool Busy = true;
        public int Calls;
        public Task<LocalGmOfflineGrantResult> GrantWalletAsync(LocalGmWalletGrantCommand command, CancellationToken token)
            => throw new NotSupportedException();
        public Task<LocalGmOfflineGrantResult> GrantMailAsync(LocalGmMailGrantCommand command, LocalItemTemplate? template,
            CancellationToken token)
        {
            Calls++;
            if (Busy) return Task.FromResult(new LocalGmOfflineGrantResult(LocalGmOfflineGrantStatus.Busy));
            var character = new LocalCharacter(command.Character, 0, "TARGET", 0, 100, 1, 1,
                new(ImmutableDictionary<string, long>.Empty), 38, 1, 0, 0, 0, 0, Hash);
            var account = LocalAccountSnapshot.Empty(Guid.Empty, command.Account) with { Selected = character, Characters = [character] };
            string key = $"gm-mail:{command.OperationId:N}";
            var audit = new LocalGmMailAuditResult(123, command.TemplateId, command.Count, rules.ResourceHash(command));
            var assets = new LocalAssetsSnapshot(Guid.Empty, 0, command.Character, 1, [])
                { Receipts = ImmutableDictionary<string, LocalRewardReceipt>.Empty.Add(key, new(key, "frozen", JsonSerializer.Serialize(audit))) };
            return Task.FromResult(new LocalGmOfflineGrantResult(LocalGmOfflineGrantStatus.Granted, account, assets, ReadBack: true));
        }
    }
    private static async Task Operator()
    {
        var catalog = new WeiyangOddPlannerTests.Fixture();
        var rules = new LocalGmWeiyangMailRules(catalog, new LocalGmWeiyangMailTests.AssetCatalog(catalog));
        var store = new Offline(rules); string root = Root(); Guid database = Guid.NewGuid();
        using var service = new LocalGmOperatorService(root, new([], operatorAllAccounts: true),
            NullLogger<LocalGmOperatorService>.Instance, databaseId: database, offline: store, weiyangMail: rules);
        var command = LocalGmWeiyangMailTests.Intent(count: 2);
        Check.Equal("Queued", (await service.GrantMailAsync(command, default)).Status);
        var outbox = new LocalGmMailOutbox(root, database); var queued = outbox.Read(command.OperationId)!;
        Check.Equal(command, queued.Intent); Check.Equal(rules.ResourceHash(command), queued.ResourceHash);
        Check.True(queued.ResourceHash != rules.Template(command.TemplateId).ResourceHash);
        store.Busy = false;
        var reply = await service.GrantMailAsync(queued.Intent, default);
        Check.Equal("Granted", reply.Status); Check.True(reply.ReadBack); Check.Equal(123L, reply.MailGrant!.MailId);
        Check.Equal("Replay", (await service.GrantMailAsync(command, default)).Status);
        Check.Equal("Rejected", (await service.GrantMailAsync(command with
            { Weiyang = new(command.Weiyang!.State with { First = new(6, -2, 0) }) }, default)).Status);
        Check.Equal(2, store.Calls);
    }
}
