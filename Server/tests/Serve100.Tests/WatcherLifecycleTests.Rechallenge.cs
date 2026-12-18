using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class WatcherLifecycleTests
{
    private static async Task RechallengeEligibility()
    {
        foreach(bool terminal in new[]{false,true})
        {
            await using var h=await Harness.Create(endGuide:terminal);
            await h.Fund((h.Pass,2),(h.Reusable,1),(h.Stone,27));
            var character=h.Account.Selected!;var now=DateTimeOffset.UtcNow;
            var pass=LocalItemRules.All(h.Assets).Single(item=>item.Template.TemplateId==h.Pass.TemplateId);
            var reusable=LocalItemRules.All(h.Assets).Single(item=>item.Template.TemplateId==h.Reusable.TemplateId);
            var stone=LocalItemRules.All(h.Assets).Single(item=>item.Template.TemplateId==h.Stone.TemplateId);
            foreach(var (rows,expected) in new (LocalItemAsset[],LocalDungeonRechallengeStatus)[]{
                ([pass],LocalDungeonRechallengeStatus.Allowed),([reusable],LocalDungeonRechallengeStatus.Allowed),
                ([stone],LocalDungeonRechallengeStatus.Allowed),([],LocalDungeonRechallengeStatus.EntryCostUnavailable),
                ([stone with {Count=26}],LocalDungeonRechallengeStatus.EntryCostUnavailable),
                ([pass with {Attributes=pass.Attributes with {Locked=true}}],LocalDungeonRechallengeStatus.EntryCostUnavailable),
                ([pass with {Location=1}],LocalDungeonRechallengeStatus.EntryCostUnavailable)})
            {
                var assets=LocalItemRules.WithItems(h.Assets,rows);string before=JsonSerializer.Serialize(assets);
                Check.Equal(expected,LocalDungeonSettlementRules.Rechallenge(character,assets,h.Definition,now)!.Value);
                Check.Equal(before,JsonSerializer.Serialize(assets));
            }
            var passOnly=LocalItemRules.WithItems(h.Assets,[pass]);
            var exhausted=character with {Gameplay=character.Gameplay with {Progression=character.Gameplay.Progression with {Fatigue=0}}};
            Check.Equal(LocalDungeonRechallengeStatus.FatigueUnavailable,
                LocalDungeonSettlementRules.Rechallenge(exhausted,passOnly,h.Definition,now)!.Value);
            if(terminal)
            {
                var lowGauge=character with {Gameplay=character.Gameplay with {WatcherGauge=99999}};
                Check.Equal(LocalDungeonRechallengeStatus.EntryCostUnavailable,
                    LocalDungeonSettlementRules.Rechallenge(lowGauge,passOnly,h.Definition,now)!.Value);
                Check.Equal(LocalDungeonRechallengeStatus.Allowed,LocalDungeonSettlementRules.Rechallenge(
                    character with {Gameplay=character.Gameplay with {WatcherGauge=100000}},passOnly,h.Definition,now)!.Value);
            }
        }
    }
}
