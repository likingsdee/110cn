using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalFateRewardBoxDefinition(ImmutableDictionary<uint,LocalFateBoxRule> Boxes,
    string ResourceHash,bool ArchivedEventReactivated);
public interface ILocalFateRewardBoxCatalog { LocalFateRewardBoxDefinition? Definition { get; } }

public static class LocalFateRewardBoxRules
{
    // Each booster has one frozen candidate. Its native weight need not use a
    // common denominator; acquisition does not perform the reward's later use.
    public static readonly ImmutableDictionary<uint,(uint Reward,uint Count)> Products=
        new Dictionary<uint,(uint,uint)>{[490023504]=(490023505,1),[490023506]=(10319615,50),
            [490023507]=(490023508,1)}.ToImmutableDictionary();
    public static void ValidateDefinition(LocalFateRewardBoxDefinition definition)
    {
        if(definition.ResourceHash is not {Length:64} || !definition.ResourceHash.All(Uri.IsHexDigit)
            || !definition.ArchivedEventReactivated || definition.Boxes is null || definition.Boxes.Count!=Products.Count)
            throw new InvalidDataException("Frozen activity reward box definition is incomplete");
        foreach(var pair in definition.Boxes)
        {
            var rule=pair.Value;
            if(rule is null || rule.Source is null || rule.Reward is null || !Products.TryGetValue(pair.Key,out var expected) || rule.Source.TemplateId!=pair.Key
                || rule.Reward.TemplateId!=expected.Reward || rule.RewardCount!=expected.Count
                || rule.RewardAttachType!=(expected.Reward==490023505?(byte)5:(byte)1)
                || !Ordinary(rule.Source,65,120) || !Ordinary(rule.Reward,expected.Reward==10319615?(ushort)121:(ushort)65,
                    expected.Reward==10319615?(ushort)176:(ushort)120))
                throw new InvalidDataException("Unsupported frozen activity reward box rule");
        }
        static bool Ordinary(LocalItemTemplate template,ushort first,ushort last)=>LocalItemRules.ValidTemplate(template)
            && template.Kind==LocalItemKind.Stackable && !template.AccountCommonInventory && !template.FateCollection
            && template.FirstBagSlot==first && template.LastBagSlot==last && template.MinimumLevel==1
            && template.UsableJobs==ushort.MaxValue;
    }
    public static (LocalAssetsSnapshot Next,LocalFateBoxRule Rule,uint Granted) Plan(LocalAccountSnapshot account,
        LocalAssetsSnapshot before,LocalFateRewardBoxDefinition definition,LocalFateBoxCommand command)
    {
        ValidateDefinition(definition);
        return LocalFateBoxRules.Plan(account,before,definition.Boxes,definition.ResourceHash,definition.ArchivedEventReactivated,command,false);
    }
}
