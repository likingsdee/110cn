using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalQuestAcceptItem(ushort Slot,uint Template,uint Count);

// The accepted quest and these ordinary quest-bag grants share the gameplay
// transaction. Already-active acceptance never calls Plan. On a fresh acceptance
// fill only the declared missing quantity, retaining existing stacks and identities.
public static class LocalQuestAcceptanceItems
{
    public static LocalAssetsSnapshot Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter accepted,LocalQuestDefinition quest,Func<uint,LocalItemTemplate?> items)
    {
        if(quest.AcceptItems.IsDefaultOrEmpty)return before;
        if(!before.Current(account)||account.Selected is not {} prior||accepted.Id!=prior.Id
            ||prior.Gameplay.Quests.Active.ContainsKey(quest.Id)||!accepted.Gameplay.Quests.Active.ContainsKey(quest.Id))
            throw new InvalidDataException("Acceptance items require a newly accepted quest on the current owner");
        if(quest.UnsupportedReason is not null||quest.Kind!=LocalQuestKind.Seeking||quest.AcceptItems.Length>31
            ||quest.AcceptItems.Select(i=>i.Template).Distinct().Count()!=quest.AcceptItems.Length)
            throw new InvalidDataException("Acceptance items require bounded unique collection materials");
        var grants=ImmutableArray.CreateBuilder<LocalAssetGrant>();
        foreach(var item in quest.AcceptItems)
        {
            if(item.Template==0||item.Count==0||!quest.Materials.Any(m=>m.Template==item.Template&&m.Count>=item.Count))
                throw new InvalidDataException("Acceptance item is not a required collection material");
            var template=items(item.Template)??throw new InvalidDataException("Acceptance item template is unprepared");
            if(template.TemplateId!=item.Template||template.Kind!=LocalItemKind.Stackable
                ||template.FirstBagSlot!=177||template.LastBagSlot!=232||template.AccountCommonInventory
                ||template.ResourceExpiration is not null||!LocalItemRules.ValidTemplate(template))
                throw new InvalidDataException("Acceptance item requires an ordinary unexpired quest-bag template");
            ulong held=LocalItemRules.All(before).Where(i=>i.Location==0&&i.Template.TemplateId==item.Template)
                .Aggregate(0UL,(sum,i)=>checked(sum+i.Count));
            if(held<item.Count)grants.Add(new(template,checked((uint)(item.Count-held)),new(0,0)));
        }
        return grants.Count==0?before:LocalAssetsRules.PlanChange(account,before,[],grants.ToImmutable(),new(),nextCharacter:accepted);
    }

    // CMD31 consumes absolute counts, not the granted delta. Project materialized
    // inventory only, including existing stacks when an acceptance is replayed.
    public static ImmutableArray<LocalQuestAcceptItem> Project(LocalQuestDefinition quest,LocalAssetsSnapshot assets)
    {
        if(quest.AcceptItems.IsDefaultOrEmpty)return [];
        var ids=quest.AcceptItems.Select(i=>i.Template).ToHashSet();
        var rows=LocalItemRules.All(assets).Where(i=>i.Location==0&&ids.Contains(i.Template.TemplateId)).OrderBy(i=>i.Slot).ToArray();
        if(rows.Length>56||rows.Any(i=>i.InstanceId==Guid.Empty||i.Slot is <177 or >232||i.Count==0
            ||i.Template.Kind!=LocalItemKind.Stackable||i.Template.ResourceExpiration is not null||i.Attributes.ExpiresAt is not null))
            throw new InvalidDataException("Acceptance projection requires committed ordinary quest items");
        return rows.Select(i=>new LocalQuestAcceptItem(i.Slot,i.Template.TemplateId,i.Count)).ToImmutableArray();
    }
}
