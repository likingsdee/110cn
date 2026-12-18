using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class LocalGmHostTests
{
    private sealed class MailOwner(GameSession owner, LocalGmGameTests.Fixture fixture) : IAsyncDisposable
    {
        public GameSession Owner { get; } = owner;
        public LocalGmGameTests.Fixture Fixture { get; } = fixture;

        public static async Task<MailOwner> New(Func<LocalGmGameTests.Fixture, ICommandExecutor> inner,
            int capacity = 8, ILocalAssetCarryPolicy? carrying = null, long weight = 1000,
            Func<LocalGmGameTests.Fixture, Task>? seed = null)
        {
            var executor = new DelegatingExecutor();
            var owner = new GameSession(capacity, executor);
            LocalGmGameTests.Fixture? fixture = null;
            try
            {
                fixture = await LocalGmGameTests.NewMySql(owner.Id, carrying, weight);
                if (seed is not null) await seed(fixture);
                executor.Fixture = fixture;
                executor.Inner = inner(fixture);
                await owner.SubmitAsync(new BootstrapSeed());
                return new MailOwner(owner, fixture);
            }
            catch
            {
                try { await owner.DisposeAsync(); }
                finally { if (fixture is not null) await fixture.DisposeAsync(); }
                throw;
            }
        }

        public async ValueTask DisposeAsync()
        {
            try { await Owner.DisposeAsync(); }
            finally { await Fixture.DisposeAsync(); }
        }
    }

    private static async Task MailOutsideTown()
    {
        string root = Path.Combine(Program.Work, "gm-mail-outside-town");
        using var resources = new PvfResourceProvider(GmItemCatalogTests.Write("gm-mail-outside-town-resource"));
        var items = new LocalPvfItemTemplates(resources);
        var policy = new LocalGmPolicy([], operatorAllAccounts: true);
        async Task Seed(LocalGmGameTests.Fixture fixture, bool selector)
        {
            var original = fixture.Account.Selected!;
            using (var list = await fixture.EntryStore.PrepareSaveAsync(fixture.Account,
                fixture.Account with { Phase = LocalEntryPhase.CharacterList, Selected = null }, false, default))
            { list.Commit(); fixture.Account = list.Proposed; }
            var template = new LocalEntryTests.SyntheticTemplates().Get(0)! with { Gameplay = original.Gameplay };
            using (var created = await fixture.EntryStore.PrepareCreateAsync(fixture.Account,"OtherGmRole",template,2,default))
            { created.Commit(); fixture.Account = created.Proposed; }
            if (selector) return;
            using var selected = await fixture.EntryStore.PrepareSaveAsync(fixture.Account,
                fixture.Account with { Phase = LocalEntryPhase.TownReady, Selected = fixture.Account.Characters.Single(c => c.Id == original.Id) }, false, default);
            selected.Commit(); fixture.Account = selected.Proposed;
            fixture.Assets = await fixture.AssetsStore.ReadAssetsAsync(fixture.Account, default);
            fixture.Run = LocalDungeonState.Empty with { Owner=fixture.Account.OwnerGuid, Epoch=fixture.Account.Epoch,
                CharacterId=original.Id, Phase=LocalDungeonPhase.Ready, RunId=Guid.NewGuid() };
        }
        foreach (bool selector in new[] { false, true })
        {
            await using var session = await MailOwner.New(f => new LocalGmExecutor(f.AssetsStore,
                new LocalGameplayRulesTests.QuestCatalog(), items.GetGm, policy, new FoundationExecutor()), seed: f => Seed(f, selector));
            var fixture = session.Fixture;
            var takeover = new DelegatingExecutor { Fixture = fixture, Inner = new LocalGmExecutor(fixture.AssetsStore,
                new LocalGameplayRulesTests.QuestCatalog(), items.GetGm, policy, new FoundationExecutor()) };
            await using var nextOwner = new GameSession(8, takeover);
            var owner = session.Owner;
            var prior = owner.Snapshot.Get<LocalAccountSnapshot>()!;
            if (selector)
            {
                using (var login = await fixture.EntryStore.PrepareLoginAsync(nextOwner.Id, prior.Account, default))
                { login.Commit(); fixture.Account = login.Proposed; }
                using (var list = await fixture.EntryStore.PrepareSaveAsync(fixture.Account,
                    fixture.Account with { Phase = LocalEntryPhase.CharacterList }, false, default))
                { list.Commit(); fixture.Account = list.Proposed; }
                await nextOwner.SubmitAsync(new BootstrapSeed());
                owner = nextOwner;
                Check.True(fixture.Account.Epoch > prior.Epoch);
            }
            var database = await MailDatabaseId(fixture);
            using var service = new LocalGmOperatorService(root, policy, NullLogger<LocalGmOperatorService>.Instance,
                items, database, (ILocalGmOfflineGrantStore)fixture.EntryStore);
            if (selector) service.Register(session.Owner);
            service.Register(owner);
            var expected = owner.Snapshot.Get<LocalAccountSnapshot>()!;
            var ids = selector ? new[] { expected.Characters[1].Id } : new[] { expected.Selected!.Id, expected.Characters[1].Id };
            foreach (var id in ids)
            {
                var intent = new LocalGmMailGrantCommand(expected.Account,id,110,3,Guid.NewGuid(),"Out of town mail");
                var selectedAssets = owner.Snapshot.Get<LocalAssetsSnapshot>();
                if (selector)
                {
                    await LocalGmGameTests.ExecuteMySql(fixture, """
                        CREATE TRIGGER block_roster_mail BEFORE UPDATE ON local_entry_characters
                        FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'forced mail rollback'
                        """);
                    var failed = await service.GrantMailAsync(intent, default);
                    Check.Equal("Queued", failed.Status);
                    Check.True(ReferenceEquals(expected, owner.Snapshot.Get<LocalAccountSnapshot>()));
                    var original = await (await ColdStore(fixture)).ReadLocalEntryAsync(owner.Id, expected.Epoch, default);
                    Check.Equal(0, original.Characters.Single(c => c.Id == id).Gameplay.Mailbox.Mails.Length);
                    await LocalGmGameTests.ExecuteMySql(fixture,"DROP TRIGGER block_roster_mail");
                }
                var sent = await service.GrantMailAsync(intent, default);
                Check.True(sent.Status == "Granted" && sent.ReadBack, sent.Status + ": " + sent.Reason);
                var replay = await service.GrantMailAsync(intent, default);
                Check.Equal("Replay", replay.Status); Check.Equal(sent.MailGrant, replay.MailGrant);
                var snapshot = owner.Snapshot.Get<LocalAccountSnapshot>()!;
                Check.Equal(expected.Selected?.Id, snapshot.Selected?.Id); Check.Equal(expected.Phase, snapshot.Phase);
                Check.Equal(expected.OwnerGuid, snapshot.OwnerGuid); Check.Equal(expected.Epoch, snapshot.Epoch);
                Check.Equal(expected.AssetRevision, snapshot.AssetRevision);
                if (expected.Selected?.Id != id)
                    Check.True(ReferenceEquals(selectedAssets, owner.Snapshot.Get<LocalAssetsSnapshot>()));
                Check.True(ReferenceEquals(fixture.Run, owner.Snapshot.Get<LocalDungeonState>()));
                var cold = await ColdStore(fixture);
                var stored = await cold.ReadLocalEntryAsync(owner.Id, expected.Epoch, default);
                Check.Equal(expected.Selected?.Id, stored.Selected?.Id); Check.Equal(expected.Phase, stored.Phase);
                var mail = stored.Characters.Single(c => c.Id == id).Gameplay.Mailbox.Mails.Single();
                Check.Equal(sent.MailGrant!.MailId, mail.MailId);
                Check.True(mail.Attachments.Single().Asset.InstanceId != Guid.Empty);
                Check.Equal(3U, mail.Attachments.Single().Asset.Count);
            }
            if (selector) Check.True(ReferenceEquals(prior, session.Owner.Snapshot.Get<LocalAccountSnapshot>()));
        }
    }

    private static async Task<Guid> MailDatabaseId(LocalGmGameTests.Fixture fixture)
    {
        await using var db = await fixture.OpenMySqlAsync();
        var state = await MySqlSchemaMigrations.ReadStateAsync(db, null, "", default)
            ?? throw new InvalidDataException("The disposable mail fixture has no storage identity");
        Check.Equal(MySqlStoragePhase.Active, state.Phase);
        Check.True(state.WriteAdmissionOpened);
        return state.DatabaseId;
    }

    private static async Task LauncherMail()
    {
        string root = Path.Combine(Program.Work, "gm-mail-pipe"); Directory.CreateDirectory(root);
        using var resources = new PvfResourceProvider(GmItemCatalogTests.Write("gm-mail-resource"));
        var items = new LocalPvfItemTemplates(resources);
        var policy = new LocalGmPolicy(["local"]);
        await using var session = await MailOwner.New(fixture =>
            new LocalCommerceExecutor(fixture.AssetsStore, new LocalCommerceCatalog(resources), items,
                new LocalGmExecutor(fixture.AssetsStore, new LocalGameplayRulesTests.QuestCatalog(), items.GetGm, policy, new FoundationExecutor())));
        var fixture = session.Fixture;
        var owner = session.Owner;
        Guid databaseId = await MailDatabaseId(fixture);
        using var service = new LocalGmOperatorService(root, policy, NullLogger<LocalGmOperatorService>.Instance, items, databaseId);
        service.Register(owner);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await service.StartAsync(deadline.Token);
        try
        {
            var intent = new LocalGmMailGrantCommand("local", fixture.Account.Selected!.Id, 110, 3, Guid.NewGuid(), "Launcher mail test");
            var wrong = await LocalGmOperatorService.CallMailAsync(root, intent with { Character = checked((ushort)(intent.Character + 1)), OperationId = Guid.NewGuid() }, deadline.Token, databaseId);
            Check.Equal("Queued", wrong.Status); // Another/offline target must never be delivered to the selected owner.
            Check.Equal(0, owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Mailbox.Mails.Length);
            var sent = await LocalGmOperatorService.CallMailAsync(root, intent, deadline.Token, databaseId);
            Check.True(sent.Status == "Granted", sent.Status + ": " + sent.Reason); Check.True(sent.ReadBack);
            Check.Equal(110U, sent.MailGrant!.TemplateId); Check.Equal(3U, sent.MailGrant.Count);
            var replay = await LocalGmOperatorService.CallMailAsync(root, intent, deadline.Token, databaseId);
            Check.Equal("Replay", replay.Status); Check.True(replay.ReadBack); Check.Equal(sent.MailGrant, replay.MailGrant);
            var conflict = await LocalGmOperatorService.CallMailAsync(root, intent with { Count = 4 }, deadline.Token, databaseId);
            Check.Equal("Rejected", conflict.Status);
            var current = owner.Snapshot.Get<LocalAccountSnapshot>()!;
            var cold = await ColdStore(fixture);
            var stored = await cold.ReadLocalEntryAsync(owner.Id, current.Epoch, deadline.Token);
            var mail = stored.Selected!.Gameplay.Mailbox.Mails.Single();
            Check.Equal(sent.MailGrant.MailId, mail.MailId);
            var attachment = mail.Attachments.Single().Asset;
            Check.True(attachment.InstanceId != Guid.Empty); Check.Equal(110U, attachment.Template.TemplateId); Check.Equal(3U, attachment.Count);
            var assets = await cold.ReadAssetsAsync(stored, deadline.Token);
            Check.True(assets.Receipts.ContainsKey($"gm-mail:{intent.OperationId:N}"));
            var claimed = (await owner.SubmitAsync(new LocalMailClaimCommand(1, [mail.Attachments.Single().ClaimId]), deadline.Token)).Outcome as LocalCommerceOutcome;
            Check.True(claimed?.Result == LocalCommerceStatus.MailClaimed, claimed?.Reason ?? "Mail claim failed");
            cold = await ColdStore(fixture);
            current = await cold.ReadLocalEntryAsync(owner.Id, current.Epoch, deadline.Token);
            assets = await cold.ReadAssetsAsync(current, deadline.Token);
            var received = LocalItemRules.All(assets).Single(i => i.InstanceId == attachment.InstanceId);
            Check.Equal(3U, received.Count);
            Check.True(current.Selected!.Gameplay.Mailbox.Mails.Single().Attachments.Single().Claimed);
            Check.Equal("Replay", (await LocalGmOperatorService.CallMailAsync(root, intent, deadline.Token, databaseId)).Status);
            Check.Equal(1, owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Mailbox.Mails.Length);
        }
        finally { await service.StopAsync(CancellationToken.None); }
    }
}
