using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Serve100.Game;

public static class LocalRuneAssetsRules
{
    // Native list46 allocates329 slots;320..328 belong to equipped rune sockets.
    public const ushort FirstBagSlot=0,LastBagSlot=79,FirstRuneBagSlot=80,LastRuneBagSlot=319;
    public const ushort FirstWornSlot=34,LastWornSlot=36;
    public const int MaximumSpecialAssets=713+320+3+9;
    public static bool NativeBagSlot(LocalSpecialItemKind kind,ushort slot)=>kind switch
    {LocalSpecialItemKind.RuneTotem=>slot<=LastBagSlot,LocalSpecialItemKind.RuneStone=>slot is >=FirstRuneBagSlot and <=LastRuneBagSlot,_=>false};
    private static bool Misplaced(LocalSpecialAsset row)=>row.Location==46&&row.Slot<=LastRuneBagSlot
        &&row.Template.Kind is LocalSpecialItemKind.RuneTotem or LocalSpecialItemKind.RuneStone&&!NativeBagSlot(row.Template.Kind,row.Slot);
    private static bool OrphanSocket(LocalSpecialAsset row,IReadOnlyList<LocalSpecialAsset> rows)
        =>row.Location==46&&row.Slot is >=320 and <=328
            &&!rows.Any(worn=>worn.Location==3&&worn.Slot==FirstWornSlot+(row.Slot-320)/3);
    public static bool NeedsBagRepair(LocalGameplayProfile profile)
    {
        var rows=profile.SpecialAssets.Items;
        return rows.Any(row=>Misplaced(row)||OrphanSocket(row,rows)
            ||row.Template.Kind==LocalSpecialItemKind.RuneTotem&&row.Rune is {} rune
                &&!DistinctCamps(rune.First,rune.Second,rune.Third));
    }
    public static LocalSpecialAsset RepairDuplicateCamps(LocalSpecialAsset row)
    {
        if(row.Template.Kind!=LocalSpecialItemKind.RuneTotem||row.Rune is not {} rune
            ||DistinctCamps(rune.First,rune.Second,rune.Third))return row;
        var seen=new List<byte>(3);
        byte[] reserved=[rune.First,rune.Second,rune.Third];
        byte Unique(byte value)
        {
            if(seen.Contains(value))value=DrawAvailableCamp(reserved.Concat(seen),deterministic:true);
            seen.Add(value);return value;
        }
        byte first=Unique(rune.First),second=Unique(rune.Second),third=Unique(rune.Third);
        return row with {Rune=rune with {First=first,Second=second,Third=third},
            Core153=row.Core153.SetItem(114,first).SetItem(115,second).SetItem(116,third)};
    }
    public static LocalGameplayProfile RepairBagLayout(LocalGameplayProfile before)
    {
        if(!NeedsBagRepair(before))return before;
        LocalSpecialAssetsRules.Validate(before.SpecialAssets);
        var rows=before.SpecialAssets.Items.ToList();
        var occupied=rows.Where(r=>r.Location==46&&!Misplaced(r)).Select(r=>r.Slot).ToHashSet();
        foreach(int index in Enumerable.Range(0,rows.Count).Where(i=>Misplaced(rows[i])).OrderBy(i=>rows[i].Slot))
        {
            var row=rows[index];var bag=LocalSpecialAssetsRules.Bag(row.Template.Kind);
            int free=Enumerable.Range(bag.First,bag.Last-bag.First+1).FirstOrDefault(slot=>!occupied.Contains((ushort)slot),-1);
            if(free<0)throw new InvalidDataException("Saved rune inventory exceeds its native80 talisman or240 rune page capacity; no items were changed");
            rows[index]=row with {Slot=(ushort)free};occupied.Add((ushort)free);
        }
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        foreach(var slot in rows.Where(row=>OrphanSocket(row,rows)).Select(row=>(ushort)(FirstWornSlot+(row.Slot-320)/3)).Distinct().Order().ToArray())
            LocalRuneStoneRules.TryReturnSocketedRunes(rows,slot,now);
        for(int i=0;i<rows.Count;i++)rows[i]=RepairDuplicateCamps(rows[i]);
        // Full bags and locked legacy runes remain readable until the player frees their slots.
        if(rows.SequenceEqual(before.SpecialAssets.Items))return before;
        var next=before with {SpecialAssets=before.SpecialAssets with {Items=rows.ToImmutableArray()}};
        LocalSpecialAssetsRules.ValidateSpecialTransition(before,next);return next;
    }
    public static bool ValidTemplate(LocalSpecialTemplate template)
    {
        var facts=template.Rune;
        return template.Kind==LocalSpecialItemKind.RuneTotem && facts is not null && facts.Job<=16
            && facts.Group is 1 or 2 && facts.Rarity is 2 or 3 && facts.SkillIndex>0
            && (facts.Job is 9 or 10?facts.GrowType==0:facts.GrowType is >=1 and <=5)
            && template.UsableJobs==(facts.Job<16?(ushort)(1<<facts.Job):ushort.MaxValue) && template.WornSlot==34 && template.MaximumDurability==0;
    }
    public static bool Valid(LocalSpecialAsset row)
    {
        return ValidTemplate(row.Template) && row.Attributes.Durability==0 && row.Core153.Length==153
            && row.Rune is {} rune && Camp(rune.First) && Camp(rune.Second) && Camp(rune.Third)
            && row.Core153[114]==rune.First && row.Core153[115]==rune.Second && row.Core153[116]==rune.Third;
    }
    public static bool NewCore(LocalSpecialAsset row)=>Valid(row)
        &&row.Core153.Where((_,i)=>i is not (>=0 and <=9) and not (11 or 12 or 13) and not (>=56 and <=59) and not (>=114 and <=116)).All(b=>b==0);
    public static bool DistinctCamps(byte first,byte second,byte third)
        =>Camp(first)&&Camp(second)&&Camp(third)&&first!=second&&first!=third&&second!=third;
    public static byte DrawAvailableCamp(IEnumerable<byte> excluded,Func<ulong,ulong>? random=null,bool deterministic=false)
    {
        var used=excluded.ToHashSet();
        var available=Enumerable.Range(1,5).Select(value=>(byte)value).Where(value=>!used.Contains(value)).ToArray();
        if(available.Length==0)throw new InvalidDataException("Talisman has no available camp color");
        ulong draw=deterministic?0:random?.Invoke((ulong)available.Length)
            ??(ulong)RandomNumberGenerator.GetInt32(available.Length);
        if(draw>=(ulong)available.Length)throw new InvalidDataException("Talisman socket random source is out of range");
        return available[checked((int)draw)];
    }
    public static LocalSpecialAssetGrant Create(LocalSpecialTemplate template,LocalItemAttributes attributes,ImmutableArray<byte> core,
        LocalGiftBoxRuneSelection? selection,Func<ulong,ulong>? random,bool deterministic)
    {
        if(selection is not null && selection.TemplateId!=template.TemplateId)
            throw new InvalidDataException("Talisman socket selection belongs to a different reward");
        var declared=new byte?[]{selection?.First,selection?.Second,selection?.Third}
            .Where(value=>value is >0).Select(value=>value!.Value).ToArray();
        if(declared.Any(value=>!Camp(value))||declared.Distinct().Count()!=declared.Length)
            throw new InvalidDataException("Talisman requires three different camp colors");
        var chosen=new List<byte>(3);
        byte Resolve(byte? value)
        {
            byte camp=value is null or 0?DrawAvailableCamp(chosen.Concat(declared),random,deterministic):value.Value;
            if(!Camp(camp)||chosen.Contains(camp))throw new InvalidDataException("Talisman requires three different camp colors");
            chosen.Add(camp);return camp;
        }
        var detail=new LocalRuneDetail(Guid.Empty)
            {First=Resolve(selection?.First),Second=Resolve(selection?.Second),Third=Resolve(selection?.Third)};
        // Native038EF026 ->Data+D4; virtual+340 ->038F3D50(index0..2).
        core=core.SetItem(114,detail.First).SetItem(115,detail.Second).SetItem(116,detail.Third);
        var grant=new LocalSpecialAssetGrant(template,attributes,core){Rune=detail};
        var probe=new LocalSpecialAsset(Guid.Empty,template,46,FirstBagSlot,attributes,core){Rune=detail};
        if(!Valid(probe))throw new InvalidDataException("Talisman requires three declared camp colors and complete profession facts");
        return grant;
    }
    private static bool Camp(byte value)=>value is >=1 and <=5;
}
