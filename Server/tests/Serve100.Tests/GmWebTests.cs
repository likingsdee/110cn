using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class GmWebTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("GM web request freezes source character item and quantity across retries", Freeze);
        yield return ("GM web catalog preserves localized names and equipment metadata", Catalog);
        yield return ("GM prebuilt catalog binds PVF profile and sidecar without opening the full archive", CachedCatalog);
        yield return ("GM operator permissions stay separate from chat and credit requests freeze exact target amount", CreditIdentity);
        yield return ("GM web mail preserves PVF lifetime and binding while rejecting forged attributes", ResourceAttributes);
        foreach (var test in GmWebAdminTests.Cases()) yield return test;
    }
    private static async Task CachedCatalog()
    {
        string root = Path.Combine(Program.Work, "gm-catalog-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string pvf = Path.Combine(root, "Script.pvf"), profile = Path.Combine(root, "profile.json"), cache = Path.Combine(root, "catalog.json");
        await File.WriteAllTextAsync(profile, "synthetic-profile");
        await File.WriteAllTextAsync(Path.Combine(root, "sk.dat"), "synthetic-sidecar");
        string hash = new('A', 64);
        var row = new GmWebItem(110, "测试材料", "stackable", "material", 1, 0, "stackable/test.stk");
        await GmWebCatalog.WriteCacheAsync(cache, pvf, profile, hash, [row], default);
        var catalog = new GmWebCatalog();
        await catalog.LoadAsync(pvf, profile, hash, default, cache);
        Check.True(catalog.Ready, catalog.Error ?? "Prebuilt catalog was not ready");
        Check.Equal(row, catalog.Items.Single());
        Check.Equal(row, catalog.FindItem(110));
        Check.True(catalog.FindItem(999999) is null);
        Check.True(!File.Exists(pvf)); // Cache loading never opens or decodes the archive.
        foreach (string source in new[] { pvf, profile, Path.Combine(root, "sk.dat") })
            await Check.ThrowsAsync<ArgumentException>(() => GmWebCatalog.WriteCacheAsync(source, pvf, profile, hash, [row], default));
        foreach (string mismatch in new[] { "pvf", "profile", "sidecar" })
        {
            await GmWebCatalog.WriteCacheAsync(cache, pvf, profile, hash, [row], default);
            if (mismatch == "profile") await File.AppendAllTextAsync(profile, "changed");
            if (mismatch == "sidecar") await File.AppendAllTextAsync(Path.Combine(root, "sk.dat"), "changed");
            var invalid = new GmWebCatalog();
            await invalid.LoadAsync(pvf, profile, mismatch == "pvf" ? new string('B', 64) : hash, default, cache);
            Check.True(!invalid.Ready && invalid.Error is not null);
        }
        await File.WriteAllTextAsync(cache, "invalid-json");
        var malformed = new GmWebCatalog();
        await malformed.LoadAsync(pvf, profile, hash, default, cache);
        Check.True(!malformed.Ready && malformed.Error is not null);
    }
    public static IEnumerable<(string, Func<Task>)> MySqlCases()
    {
        yield return ("GM web mail MySQL commit exact replay rejection and rollback", Mail);
        foreach (var test in CloudGmGrantTests.Cases()) yield return test;
    }
    public static IEnumerable<(string, Func<Task>)> ActualPvfMySqlCases()
    {
        yield return ("GM web actual PVF level tickets mail five claim and replay on MySQL", ActualLevelTickets);
    }
    private static Task CreditIdentity()
    {
        var policy = new LocalGmPolicy([], operatorAllAccounts: true);
        Check.True(policy.CanOperate("cloud:7") && policy.CanOperate("local"));
        Check.True(!policy.CanUse("cloud:7") && !policy.CanUse("local"));
        Check.True(!policy.CanOperate("cloud:0") && !policy.CanOperate("cloud:07") && !policy.CanOperate("invalid"));
        Check.True(!new LocalGmPolicy([]).CanOperate("cloud:7"));
        Guid id = Guid.Parse("31570007" + Guid.NewGuid().ToString("D")[8..]);
        var request = new GmWebCreditRequest(7, 100, id, "source-a");
        Check.True(GmWebCommand.ValidCredit(request));
        foreach (var invalid in new[] { request with { Amount = 0 }, request with { Amount = -1 },
            request with { Amount = (long)int.MaxValue + 1 }, request with { CharacterId = 8 }, request with { RequestId = Guid.Empty } })
            Check.True(!GmWebCommand.ValidCredit(invalid));
        string root = Path.Combine(Program.Work, "gm-credit-freeze-" + Guid.NewGuid().ToString("N"));
        GmWebCommand.FreezeCredit(root, request);
        GmWebCommand.FreezeCredit(root, request);
        foreach (var changed in new[] { request with { Amount = 101 }, request with { CharacterId = 8 }, request with { SourceIdentity = "source-b" } })
            Check.Throws<InvalidDataException>(() => GmWebCommand.FreezeCredit(root, changed));
        Check.Throws<InvalidDataException>(() => GmWebCommand.FreezeRequest(root, new(7, 110, 1, id, "source-a")));
        return Task.CompletedTask;
    }

    private static Task ResourceAttributes()
    {
        var template = new LocalItemTemplate(110, LocalItemKind.Stackable,65,120,ushort.MaxValue,100,0,1,1,new string('A',64))
            {PvfGiftItem=true, InitialSealed=true, RelativeLifetimeSeconds=3600};
        var grant = LocalGiftBoxRules.Grant(template, 5, DateTimeOffset.FromUnixTimeSeconds(1700000000));
        LocalSystemMailDraft Draft(LocalAssetGrant value) => new("GM", "Test", "Test",0,[value]);
        var empty = LocalMailboxState.Empty;
        var delivered = LocalMailboxRules.Deliver(1,empty,"valid",Draft(grant),1);
        var asset = delivered.Next.Mails.Single().Attachments.Single().Asset;
        Check.Equal(grant.Attributes.ExpiresAt,asset.Attributes.ExpiresAt); Check.Equal((byte)1,asset.Attributes.Binding);
        Check.Throws<InvalidDataException>(()=>LocalMailboxRules.Deliver(1,empty,"expired",Draft(grant),checked((uint)grant.Attributes.ExpiresAt!.Value)));
        foreach(var forged in new[] {grant with {Attributes=grant.Attributes with {Binding=0}},
            grant with {Attributes=grant.Attributes with {ExpiresAt=null}},
            grant with {Attributes=grant.Attributes with {Reinforcement=1}},
            grant with {Attributes=grant.Attributes with {Locked=true}}})
            Check.Throws<InvalidDataException>(()=>LocalMailboxRules.Deliver(1,empty,"bad",Draft(forged),1));
        return Task.CompletedTask;
    }
    private static async Task ActualLevelTickets()
    {
        using var config = EffectiveConfiguration.Load(Program.Root);
        using var resources = new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var templates = new LocalPvfItemTemplates(resources);
        foreach(uint id in new uint[] {490014471,490016597})
        {
            templates.PrepareGm(id);
            var template = templates.GetGm(id) ?? throw new InvalidDataException("Level ticket is unsupported");
            await using var f = await LocalGmGameTests.NewMySql();
            var executor = new LocalGmExecutor(f.AssetsStore,new LocalGameplayRulesTests.QuestCatalog(),templates.GetGm,new LocalGmPolicy(["local"]),new FoundationExecutor());
            var request = new LocalGmMailGrantCommand("local",f.Account.Selected!.Id,id,5,Guid.NewGuid(),"Actual PVF ticket regression");
            async Task<LocalGmOutcome> Run() => (LocalGmOutcome)f.Apply(await executor.ExecuteAsync(request,f.Context,default)).Outcome!;
            var creation = LocalGiftBoxRules.Grant(template,5,DateTimeOffset.UtcNow);
            var result=await Run(); Check.True(result.Result==LocalGmStatus.Granted,result.Result+": "+result.Reason);
            var attachment=f.Account.Selected!.Gameplay.Mailbox.Mails.Single().Attachments.Single();
            Check.Equal(5U,attachment.Asset.Count); Check.Equal(creation.Attributes.Binding,attachment.Asset.Attributes.Binding);
            Check.Equal(creation.Attributes.ExpiresAt,attachment.Asset.Attributes.ExpiresAt);
            await ColdUnchanged(f,f.Assets);
            var claimed=LocalMailboxRules.ClaimIntoInventory(f.Account,f.Assets,[attachment.ClaimId]);
            await f.Save(f.Account.Selected with {Gameplay=f.Account.Selected.Gameplay with {Mailbox=claimed.Claim.Mailbox}},claimed.Assets);
            var saved=f.Assets; Check.Equal(LocalGmStatus.Replay,(await Run()).Result); await ColdUnchanged(f,saved);
            var inventory=LocalItemRules.All(f.Assets).Single(item=>item.Template.TemplateId==id);
            Check.Equal(5U,inventory.Count);Check.Equal(attachment.Asset.InstanceId,inventory.InstanceId);
        }
    }
    private static async Task Freeze()
    {
        string root = Path.Combine(Program.Work, "gm-web-freeze-" + Guid.NewGuid().ToString("N"));
        var input = new GmWebGrantRequest(1, 110, 3, Guid.NewGuid(), "source-a");
        GmWebCommand.FreezeRequest(root, input);
        GmWebCommand.FreezeRequest(root, input);
        foreach (var changed in new[] { input with { CharacterId = 2 }, input with { TemplateId = 120 }, input with { Count = 4 }, input with { SourceIdentity = "source-b" } })
            await Check.ThrowsAsync<InvalidDataException>(() => { GmWebCommand.FreezeRequest(root, changed); return Task.CompletedTask; });
        Check.Equal(1, Directory.GetFiles(Path.Combine(root, "runtime", "gm-web", "requests")).Length);
    }
    private static Task Catalog()
    {
        var row = GmWebCatalog.Parse(120, "equipment", "equipment/test.equ", "[name]\n`测试太刀`\n[minimum level]\n100\n[rarity]\n4\n[equipment type]\n`[weapon]` 0\n");
        Check.Equal("测试太刀", row.Name); Check.Equal(100, row.Level); Check.Equal(4, row.Rarity); Check.Equal("weapon", row.Tag);
        Check.True(GmWebCommand.MailUnsupportedReason(row) is null);
        var odd = row with { ItemId = 400410171, Name = "稀有辟邪玉", Tag = "odd",
            Path = "equipment/character/common/odd/chn_400410171.equ" };
        Check.True(GmWebCommand.MailUnsupportedReason(odd)?.Contains("辟邪玉", StringComparison.Ordinal) == true);
        return Task.CompletedTask;
    }
    private static async Task Mail()
    {
        await using var f = await LocalGmGameTests.NewMySql();
        var request = new LocalGmMailGrantCommand("local", f.Account.Selected!.Id, 110, 3, Guid.NewGuid(), "GM web regression");
        var executor=f.Executor();
        async Task<LocalGmOutcome> Run(LocalGmMailGrantCommand value) => (LocalGmOutcome)f.Apply(await executor.ExecuteAsync(value, f.Context, default)).Outcome!;
        int before = f.Account.Selected.Gameplay.Mailbox.Mails.Length;
        var granted = await Run(request);
        Check.True(granted.Result == LocalGmStatus.Granted, granted.Result + ": " + granted.Reason);
        Check.Equal(before + 1, f.Account.Selected!.Gameplay.Mailbox.Mails.Length);
        var committed = f.Assets;
        Check.Equal(LocalGmStatus.Replay, (await Run(request)).Result);
        Check.Equal(before + 1, f.Account.Selected!.Gameplay.Mailbox.Mails.Length);
        await ColdUnchanged(f,committed);
        // Claim the actual committed attachment into inventory, then replay the grant.
        // Replaying after collection must not restore the mail or add another item.
        var attachment = f.Account.Selected!.Gameplay.Mailbox.Mails.Single().Attachments.Single();
        var claimed = LocalMailboxRules.ClaimIntoInventory(f.Account, f.Assets, [attachment.ClaimId]);
        await f.Save(f.Account.Selected with { Gameplay = f.Account.Selected.Gameplay with { Mailbox = claimed.Claim.Mailbox } }, claimed.Assets);
        var collected = f.Assets;var collectedProfile=f.Account.Selected!.Gameplay;
        await f.EntryStore.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        using(var login=await f.EntryStore.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();f.Account=login.Proposed;}
        using(var select=await f.EntryStore.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.TownReady,Selected=f.Account.Characters.Single()},false,default))
        {select.Commit();f.Account=select.Proposed;}
        f.Assets=await f.ReadColdAssets(f.Account);
        Check.True(LocalItemRules.SameProfile(collectedProfile,f.Account.Selected!.Gameplay));
        Check.Equal(LocalGmStatus.Replay, (await Run(request)).Result);
        await ColdUnchanged(f,collected);
        Check.True(f.Account.Selected!.Gameplay.Mailbox.Mails.Single().Attachments.Single().Claimed);
        var inventory=LocalItemRules.All(f.Assets).Single(row => row.Template.TemplateId == 110);
        Check.Equal(3U,inventory.Count);Check.Equal(attachment.Asset.InstanceId,inventory.InstanceId);
        Check.Equal(LocalGmStatus.Granted, (await Run(request with { OperationId = Guid.NewGuid(), TemplateId = 120, Count = 1 })).Result);
        committed = f.Assets;
        foreach (var wrong in new[] { request with { Count = 4 }, request with { Character = 2 }, request with { Account = "other" },
            request with { OperationId = Guid.NewGuid(), TemplateId = 999 }, request with { OperationId = Guid.NewGuid(), Count = 6 },
            request with { OperationId = Guid.NewGuid(), TemplateId = 120, Count = 2 } })
            Check.Equal(LocalGmStatus.Rejected, (await Run(wrong)).Result);
        await ColdUnchanged(f,committed);
        await using var db = await f.OpenMySqlAsync(); using var sql = db.CreateCommand();
        const string uidRows="SELECT COUNT(*) FROM local_asset_uid_registry";
        sql.CommandText=uidRows;
        long uidCount=Convert.ToInt64(await sql.ExecuteScalarAsync());
        sql.CommandText = """
            CREATE TRIGGER gm_web_fail BEFORE INSERT ON local_character_receipt_appends FOR EACH ROW
            BEGIN
                IF NEW.receipts_json <> _binary '{}' THEN
                    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic GM web receipt rollback';
                END IF;
            END
            """;
        await sql.ExecuteNonQueryAsync();
        var failed=await Run(request with {OperationId=Guid.NewGuid()});
        Check.Equal(LocalGmStatus.PersistenceFailure,failed.Result);
        Check.Equal("AssetsPrepare",failed.Reason);Check.True(!failed.Apply);
        Check.Equal(before + 2, f.Account.Selected!.Gameplay.Mailbox.Mails.Length);
        await ColdUnchanged(f,committed);
        sql.CommandText=uidRows;
        Check.Equal(uidCount,Convert.ToInt64(await sql.ExecuteScalarAsync()));
    }
    private static async Task ColdUnchanged(LocalGmGameTests.Fixture f,LocalAssetsSnapshot assets)
    {
        await f.ColdUnchanged(assets);
        var cold=await new MySqlStateStore(f.Lease!).ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.True(LocalItemRules.SameProfile(f.Account.Selected!.Gameplay,cold.Selected!.Gameplay));
    }
}
