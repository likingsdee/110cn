using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class SharedMaterialSourcesTests
{
    private static async Task QuestLegacyTemplate()
    {
        var f=await New("quest3181");
        // Same persisted shape as the reported 633-unit stack. Current resource
        // preparation adds verified-empty weapon metadata to this nonweapon.
        var template=LocalPvfItemTemplates.Parse(3037,false,
            "[stackable type]\n`[material]` 2\n[minimum level]\n1\n[usable job]\n`[all]`\n[attach type]\n`[free]`\n[item group name]\n`cube stuff`\n",
            "5A55D9FA7BA1D8C8AB6A6B3104FE1FE52E5351E4F761D971FCD5154520CE0675");
        Check.True(template.WeaponQualification.Equals(LocalWeaponQualification.None));
        var legacy=template with {WeaponQualification=LocalWeaponQualification.Unknown};
        await f.Save(f.Account.Selected!,f.Assets with {Items=[new(Guid.Empty,legacy,633,0,367,new(0,0),ImmutableArray.CreateRange(new byte[119]),[])]});
        var original=f.Assets.Items.Single();
        var quest=LocalQuestCatalog.Parse(3181,LocalGameplayRulesTests.MeetNpc+
            "[reward type]\n`[item]`\n[reward int data]\n3037 30\n[/reward int data]\n");
        var catalog=new LocalGameplayRulesTests.QuestCatalog(quest);
        var executor=new LocalQuestsExecutor(f.Store,catalog,new LocalGameplayRulesTests.ProgressionCatalog(),id=>id==3037?template:null,new FoundationExecutor());
        Check.Equal(LocalGameplayStatus.Accepted,((LocalGameplayOutcome)await Execute(f,executor,new LocalQuestAcceptCommand(3181))).Result);
        Check.Equal(LocalGameplayStatus.Progressed,((LocalGameplayOutcome)await Execute(f,executor,new LocalQuestTriggerCommand(3181,0,0))).Result);
        long accountRevision=f.Account.AssetRevision;
        var completed=(LocalGameplayOutcome)await Execute(f,executor,new LocalQuestCompleteCommand(3181));
        Check.True(completed.Result==LocalGameplayStatus.Completed,completed.Reason??completed.Result.ToString());
        var actual=f.Assets.Items.Single();Check.Equal(663U,actual.Count);Check.Equal((ushort)367,actual.Slot);
        Check.True(LocalItemRules.Same(original,actual with {Count=original.Count}));
        Check.Equal(accountRevision+1,f.Account.AssetRevision);Check.True(!f.Account.Selected!.Gameplay.Quests.Active.ContainsKey(3181));
        Check.Equal((byte)1,f.Account.Selected.Gameplay.Quests.Cleared[3181]);
        var grant=f.Assets.Receipts["quest:3181"].Grants.Single();
        Check.Equal(original.InstanceId,grant.InstanceId);Check.Equal(3037U,grant.TemplateId);Check.Equal((ushort)367,grant.Slot);Check.Equal(30U,grant.Granted);
        await f.ColdUnchanged(f.Assets);
        var reopened=new SqliteStateStore(f.Path);
        f.Account=await reopened.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        f.Assets=await reopened.ReadAssetsAsync(f.Account,default);var saved=f.Assets;
        executor=new LocalQuestsExecutor(reopened,catalog,new LocalGameplayRulesTests.ProgressionCatalog(),id=>id==3037?template:null,new FoundationExecutor());
        var replay=(LocalGameplayOutcome)await Execute(f,executor,new LocalQuestCompleteCommand(3181));
        Check.Equal(LocalGameplayStatus.Completed,replay.Result);Check.True(LocalItemRules.SameAssets(saved,f.Assets));
        Check.Equal(accountRevision+1,f.Account.AssetRevision);await f.ColdUnchanged(saved);
    }
}
