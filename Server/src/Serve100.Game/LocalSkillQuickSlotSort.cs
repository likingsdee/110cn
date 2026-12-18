using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalSkillQuickSlotSortCommand(int Parameter,byte Context) : SessionCommand;

public static class LocalSkillQuickSlotSort
{
    // Explicit local stable arrangement. This is the established native Initial
    // shortcut order, not a recovered claim about the original server algorithm.
    private static readonly ushort[] InitialOrder=[0,1,2,6,7,8,9,10,11,3,4,5];
    public static LocalGameplayProfile Arrange(byte job,LocalGameplayProfile profile,ILocalSkillCatalog catalog,int parameter,byte context)
    {
        if(!profile.Initialized || parameter!=0 || context!=0)
            throw new LocalSkillRuleException("This quick-slot sort context has no verified arrangement policy",0);
        LocalSkillsRules.Validate(profile.Skills);
        var definitions=profile.Skills.ToDictionary(row=>row.Id,row=>catalog.Get(job,row.Id)
            ??throw new LocalSkillRuleException("Saved skill is absent from the current job",0));
        bool Restricted(ushort slot)=>LocalSkillsRules.ReservedShortcut(job,slot);
        bool Manual(LocalLearnedSkill row)=>row.Slot is 12 or 13 && !Restricted(row.Slot)&&definitions[row.Id].Active;
        var roots=job==LocalSkillCombinations.Job?catalog.ComboPreset(job):null;
        var planned=roots?.Groups.Select((row,index)=>(row.RootSkillId,Slot:(ushort)index))
            .Where(row=>definitions.ContainsKey(row.RootSkillId)).ToDictionary(row=>row.RootSkillId,row=>row.Slot)
            ??new Dictionary<ushort,ushort>();
        var order=InitialOrder.Where(slot=>!Restricted(slot)).ToArray();
        var positions=order.Select((slot,index)=>(slot,index)).ToDictionary(pair=>pair.slot,pair=>pair.index);
        var active=profile.Skills.Where(row=>definitions[row.Id].Active&&!Manual(row)&&!planned.ContainsKey(row.Id)).ToArray();
        var queue=active.Where(row=>positions.ContainsKey(row.Slot)).OrderBy(row=>positions[row.Slot])
            .Concat(active.Where(row=>!positions.ContainsKey(row.Slot))).ToArray();
        for(int i=0;i<Math.Min(order.Length,queue.Length);i++)planned.Add(queue[i].Id,order[i]);
        // Preserve legal manual Y/Ctrl bindings and all unselected unbound rows.
        foreach(var row in profile.Skills)
            if(!planned.ContainsKey(row.Id) && (Manual(row)||row.Slot>=14))planned.Add(row.Id,row.Slot);
        var used=planned.Values.ToHashSet();
        foreach(var row in profile.Skills.Where(row=>!planned.ContainsKey(row.Id)))
        {
            ushort slot=14;while(slot<=254&&used.Contains(slot))slot++;
            if(slot>254)throw new LocalSkillRuleException("No unbound learned skill position is available",0);
            planned.Add(row.Id,slot);used.Add(slot);
        }
        var next=profile.Skills.Select(row=>row with {Slot=planned[row.Id]}).ToImmutableArray();
        LocalSkillsRules.Validate(next);
        return next.SequenceEqual(profile.Skills)?profile:profile with {Skills=next};
    }
}
