namespace Serve100.Game;

public static partial class LocalEvildomWarRewardRules
{
    private readonly record struct RewardBag(byte List,ushort First,ushort Last);
    private sealed class CapacityBound
    {
        public Dictionary<RewardBag,ulong> Slots {get;}=[];
        public long Gold {get;set;}
        public long Coin {get;set;}
        public long Weight {get;set;}
        public ulong PresentationItems {get;set;}
        public void Add(CapacityBound value,ulong times=1)
        {
            foreach(var pair in value.Slots)Slots[pair.Key]=checked(Slots.GetValueOrDefault(pair.Key)+pair.Value*times);
            Gold=checked(Gold+value.Gold*checked((long)times));Coin=checked(Coin+value.Coin*checked((long)times));
            Weight=checked(Weight+value.Weight*checked((long)times));PresentationItems=checked(PresentationItems+value.PresentationItems*times);
        }
        public void Max(CapacityBound value)
        {
            foreach(var pair in value.Slots)Slots[pair.Key]=Math.Max(Slots.GetValueOrDefault(pair.Key),pair.Value);
            Gold=Math.Max(Gold,value.Gold);Coin=Math.Max(Coin,value.Coin);
            Weight=Math.Max(Weight,value.Weight);PresentationItems=Math.Max(PresentationItems,value.PresentationItems);
        }
    }

    // Capacity is reserved before any lottery draw. Fresh-slot upper bounds do
    // not rely on a lucky stack merge or on choosing a smaller positive branch.
    private static void RequireCompleteCapacity(LocalEvildomWarRewardTable table,LocalAccountSnapshot account,LocalAssetsSnapshot assets,DateTimeOffset now)
    {
        LocalAssetsRules.Validate(assets,account);
        if(table.Rows.IsDefaultOrEmpty)throw new InvalidDataException("Evildom reward capacity has no complete source table");
        var character=account.Selected!;var total=new CapacityBound();
        CapacityBound Measure(LocalSystemRewardMaterialization value)
        {
            var bound=new CapacityBound{Gold=value.Wallet.Gold,Coin=value.Wallet.Coin,PresentationItems=checked((ulong)value.Grants.Length+(ulong)value.Specials.Length)};
            foreach(var grant in value.Grants)
            {
                var template=grant.Template;var bag=new RewardBag(LocalItemRules.BagLocation(template),LocalItemRules.BagFirstSlot(template),LocalItemRules.BagLastSlot(template,assets));
                ulong stack=template.Kind==LocalItemKind.Stackable?LocalItemRules.StackCapacity(template):1;
                if(stack==0)throw new InvalidDataException("Evildom reward has no valid complete stack capacity");
                bound.Slots[bag]=checked(bound.Slots.GetValueOrDefault(bag)+((ulong)grant.Count+stack-1)/stack);
                if(bag.List==0&&assets.CarryLimits is {} limits)
                {
                    long unit=limits.Policy.ItemWeight(template.TemplateId);
                    if(unit<0)throw new InvalidDataException("Evildom reward has a negative prepared item weight");
                    bound.Weight=checked(bound.Weight+unit*grant.Count);
                }
            }
            foreach(var grant in value.Specials)
            {
                var native=LocalSpecialAssetsRules.Bag(grant.Template.Kind,character.Gameplay.SpecialAssets.AvatarExpansion);
                var bag=new RewardBag(native.List,native.First,native.Last);bound.Slots[bag]=checked(bound.Slots.GetValueOrDefault(bag)+1);
            }
            return bound;
        }
        foreach(var group in table.Rows.GroupBy(row=>(row.Group,row.Card)))
        {
            var maximum=new CapacityBound();
            foreach(var row in group.Where(row=>row.Weight>0))
            {
                if(row.ItemId==-1&&row.Count==0)continue;
                if(row.ItemId<=0||row.Count is 0 or >4096)throw new InvalidDataException("Evildom positive capacity branch is malformed");
                CapacityBound branch;
                if(!row.Expand)
                {
                    if(row.Direct is null||row.Direct.TemplateId!=(uint)row.ItemId)throw new InvalidDataException("Evildom capacity source item is unavailable");
                    branch=Measure(LocalGiftBoxRules.MaterializeSystemRewards(character,[row.Direct with {Count=row.Count}],now,probe:true));
                }
                else
                {
                    var box=Container(row,character);branch=new();
                    if(!box.RandomUse)branch=Measure(LocalGiftBoxRules.MaterializeSystemRewards(character,Fixed(box,row.Count),now,box,probe:true));
                    else foreach(var pool in Pools(box,character))
                    {
                        if(pool.UnavailableReason is not null||pool.DrawCount is <1 or >255||pool.Entries.IsDefaultOrEmpty||!pool.Entries.Any(entry=>entry.Weight>0))
                            throw new InvalidDataException("Evildom random capacity pool is unavailable");
                        var draw=new CapacityBound();
                        foreach(var entry in pool.Entries.Where(entry=>entry.Weight>0))
                            draw.Max(Measure(LocalGiftBoxRules.MaterializeSystemRewards(character,[entry.Reward],now,box,probe:true)));
                        branch.Add(draw,checked(row.Count*(ulong)pool.DrawCount));
                    }
                }
                maximum.Max(branch);
            }
            total.Add(maximum);
        }
        if(total.PresentationItems>64)throw new InvalidDataException("Evildom possible complete reward exceeds its native item presentation");
        if(total.Weight>0)
        {
            long maximum=LocalAssetCarryingRules.MaximumWeight(character,assets);
            if(maximum<0||checked(LocalAssetCarryingRules.Weight(assets)+total.Weight)>maximum)
                throw new InvalidDataException("Evildom admission needs carrying capacity for its heaviest complete reward outcome");
        }
        var occupied=LocalItemRules.All(assets).Select(row=>(row.Location,row.Slot))
            .Concat(character.Gameplay.SpecialAssets.Items.Select(row=>(row.Location,row.Slot))).ToHashSet();
        // Earliest-ending ranges first also protects overlapping native bags.
        foreach(var pair in total.Slots.OrderBy(pair=>pair.Key.Last).ThenBy(pair=>pair.Key.First))
        {
            var bag=pair.Key;var free=Enumerable.Range(bag.First,bag.Last-bag.First+1).Select(slot=>(ushort)slot)
                .Where(slot=>!occupied.Contains((bag.List,slot))).ToArray();
            if(pair.Value>(ulong)free.Length)throw new InvalidDataException("Evildom admission needs free slots for every possible complete reward outcome");
            foreach(ushort slot in free.Take(checked((int)pair.Value)))occupied.Add((bag.List,slot));
        }
        _=LocalAssetMutations.PlanChange(account,assets,[],[],new(Gold:total.Gold,Coin:total.Coin));
    }
}
