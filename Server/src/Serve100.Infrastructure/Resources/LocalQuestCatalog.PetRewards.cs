using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalQuestCatalog
{
    private const ushort DuelGuideQuestId=2675;
    private const uint DuelGuidePetId=63493;

    public LocalGiftSpecialProduct? FindPetReward(ushort questId,uint templateId)
        =>questId==DuelGuideQuestId&&templateId==DuelGuidePetId?_directory.DuelGuidePetReward:null;

    private LocalGiftSpecialProduct? PrepareDuelGuidePetReward(LocalQuestDefinition? quest)
    {
        if(quest is not {Client110Verified:true,UnsupportedReason:null}
            ||!LocalQuestDuelDialogue.Supported(quest)
            ||!quest.Rewards.Concat(quest.RewardRows.Select(row=>row.Item)).Any(row=>row.Template==DuelGuidePetId))
            return null;

        var equipment=resources.ReadCommerceIndex("equipment").Entries;
        if(!equipment.TryGetValue(DuelGuidePetId,out var path))
            return null;

        try
        {
            var product=LocalPvfGiftSpecialResources.Parse(DuelGuidePetId,resources.ReadText(path,1024*1024),
                resources.Probe(path).Sha256,isClient110:true);
            return product.Template.Kind==LocalSpecialItemKind.Pet?product:null;
        }
        catch(InvalidDataException)
        {
            return null;
        }
    }
}
