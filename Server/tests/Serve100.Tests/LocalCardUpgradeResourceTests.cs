using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class LocalCardUpgradeResourceTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Card upgrade actual100 qualifies ordinary and event cards and commits a material-only recipe",ActualCards);
        yield return ("Card upgrade actual100 prepares existing acquisition templates",LocalCardUpgradeTemplateTests.ExistingAcquisitionTemplates);
        yield return ("Card upgrade C595 MySQL rolls back when target or material expires before commit",LocalCardUpgradeDeadlineTests.MySql);
    }

    public static Task TargetStages()
    {
        static string Stage(int level,string effect) => $"[enchant index]\n{level}\n{effect}[/enchant index]\n";
        static string Table(params string[] stages) => "[enchant table]\n"+string.Concat(stages)+"[/enchant table]\n";
        const string effect = "[physical attack]\n10\n";
        string first = Stage(0,effect), second = Stage(1,effect);
        Check.True(LocalCardUpgradeCatalog.TargetLevels(new(Table(first,second))).SequenceEqual(new byte[] {0,1}));
        foreach (string malformed in new[] {Table(first,Stage(2,effect)),Table(second,first),
                     Table(first,Stage(1,"")),Table(first,second)+Table(first),Table(second)})
            Check.True(LocalCardUpgradeCatalog.TargetLevels(new(malformed)).IsEmpty);
        string material = "[item category]\n`monster card` `monster card only upgrade material`\n[/item category]\n";
        Check.True(LocalCardUpgradeCatalog.TargetLevels(new(material+Table(first,second))).SequenceEqual(new byte[] {0}));
        return Task.CompletedTask;
    }

    private static async Task ActualCards()
    {
        using var configuration = EffectiveConfiguration.Load(Program.Root);
        using var resources = new PvfResourceProvider(configuration.PvfPath, configuration.ClientProfilePath);
        var catalog = new LocalCardUpgradeCatalog(resources);
        const uint targetId = 490013779, viking = 490015860, becky = 490021186;
        foreach (uint id in new uint[] {10305193, targetId, 490010668})
            Check.True(catalog.Find(id)?.Levels.SequenceEqual(new byte[] {0,1}) == true, $"Card {id} should upgrade from 0 to 1");
        foreach (uint id in new uint[] {viking, becky})
            Check.True(catalog.Find(id) is {Rarity:6} material && !material.Levels.Contains((byte)1), $"Card {id} should be a legendary material");
        Check.True(catalog.Find(2600479) is null);

        // Reuse the complete templates already granted by the GM/old acquisition path.
        var templates = new LocalPvfItemTemplates(resources);
        var ids = new uint[] {targetId, viking, becky};
        foreach (uint id in ids) templates.PrepareGm(id);
        await using var fixture = await LocalGmGameTests.NewMySql();
        var grants = ids.Select(id => LocalGiftBoxRules.Grant(templates.GetGm(id)!,
            id == viking ? 2u : 1u, DateTimeOffset.UtcNow)).ToImmutableArray();
        var seeded = LocalAssetMutations.PlanChange(fixture.Account,fixture.Assets,[],grants,new());
        await fixture.Save(fixture.Account.Selected!,seeded);
        var before = fixture.Assets;
        var target = before.Items.Single(row => row.Template.TemplateId == targetId);
        var a = before.Items.Single(row => row.Template.TemplateId == viking);
        var b = before.Items.Single(row => row.Template.TemplateId == becky);
        var command = new LocalCardUpgradeCommand(36,target.Slot,[a.Slot,b.Slot,a.Slot]);
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var plan = LocalCardUpgradeRules.Plan(fixture.Account,before,command,catalog,now,
            () => throw new Exception("Three legendary materials guarantee the upgrade"));
        Check.True(plan.Upgraded);
        Check.Throws<InvalidDataException>(() => LocalCardUpgradeRules.Plan(fixture.Account,before,
            new(37,a.Slot,[b.Slot]),catalog,now,() => 0));
        using (var write = await fixture.AssetsStore.PrepareCardUpgradeAsync(fixture.Account,before,plan,default))
        {
            write.Commit();
            fixture.Account = write.ProposedAccount;
            fixture.Assets = write.ProposedAssets;
        }
        var result = fixture.Assets.Items.Single(row => ids.Contains(row.Template.TemplateId));
        Check.Equal(target.InstanceId,result.InstanceId);
        Check.Equal(target.Template,result.Template);
        Check.Equal(target.Attributes with {EnchantUpgradeCount=1},result.Attributes);
        Check.Equal((byte)1,result.Raw119[18]);
        Check.Equal(before.Gold,fixture.Assets.Gold);
        await fixture.ColdUnchanged(fixture.Assets);
    }
}
