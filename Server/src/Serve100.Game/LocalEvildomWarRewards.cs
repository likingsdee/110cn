using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Serve100.Game;

public interface ILocalEvildomWarRewardCatalog
{
    LocalEvildomWarRewardTable Prepare(LocalEvildomWarModeDefinition mode,LocalCharacter character,DateTimeOffset now);
}
public sealed record LocalEvildomWarRewardRow(int Group,int Row,byte Card,bool Expand,int ItemId,uint Count,ulong Weight,LocalGiftBoxReward? Direct)
{
    public LocalGiftBoxDefinition? Container {get;init;}
}
public sealed record LocalEvildomWarRewardTable(ushort Mode,string ResourceHash,ImmutableArray<LocalEvildomWarRewardRow> Rows);
public sealed record LocalEvildomWarRewardItem(byte Card,uint ItemId,uint Count);
public sealed record LocalEvildomWarRewardCard(int Group,int Row,byte Card,bool Expand,int ItemId,uint Count,ulong Weight,ulong TotalWeight,ulong Draw)
{
    public ImmutableArray<LocalEvildomWarRewardItem> Items {get;init;}=[];
}
public sealed record LocalEvildomWarRewardBundle(string Policy,ushort Mode,string ResourceHash,DateTimeOffset FrozenAt,
    ImmutableArray<LocalEvildomWarRewardCard> Cards,ImmutableArray<LocalAssetGrant> Grants,
    ImmutableArray<LocalSpecialAssetGrant> Specials,LocalWalletChange Wallet)
{
    private sealed record Qualification(LocalEvildomWarRewardBundle Source,LocalCharacter Character);
    private Qualification? _qualification;
    internal static LocalEvildomWarRewardBundle Freeze(LocalEvildomWarRewardBundle source,LocalCharacter character)
        =>source with {_qualification=new(source,character)};
    internal void RequireFrozen(LocalCharacter character)
    {
        var source=_qualification?.Source;
        if(source is null||!ReferenceEquals(_qualification!.Character,character)||source.Policy!=Policy||source.Mode!=Mode
            ||source.ResourceHash!=ResourceHash||source.FrozenAt!=FrozenAt||source.Cards!=Cards||source.Grants!=Grants
            ||source.Specials!=Specials||source.Wallet!=Wallet)
            throw new InvalidDataException("Evildom admission requires the unchanged complete Game-frozen reward source");
    }
}

public static partial class LocalEvildomWarRewardRules
{
    public const string Policy="evildom-reward:full-group-card-weights:expand-flag1:v1";
    public static LocalEvildomWarRewardBundle FreezeForAdmission(LocalEvildomWarRewardTable table,LocalAccountSnapshot account,
        LocalAssetsSnapshot assets,DateTimeOffset now,Func<ulong,ulong>? random=null)
    {
        try {RequireCompleteCapacity(table,account,assets,now);}
        catch(OverflowException error){throw new InvalidDataException("Evildom complete reward capacity exceeds the supported limits",error);}
        var bundle=Freeze(table,account.Selected!,now,random);
        LocalEvildomWarRewardClaimRules.ProbeCapacity(account,assets,bundle);return bundle;
    }
    public static LocalEvildomWarRewardBundle Freeze(LocalEvildomWarRewardTable table,LocalCharacter character,DateTimeOffset now,
        Func<ulong,ulong>? random=null)
    {
        if(table.Mode is not (0 or 1 or 2 or 4 or 6)||table.ResourceHash is not {Length:64}||table.ResourceHash.Any(c=>!Uri.IsHexDigit(c))
            ||table.Rows.IsDefaultOrEmpty||table.Rows.Length>256||table.Rows.Select(r=>(r.Group,r.Row)).Distinct().Count()!=table.Rows.Length)
            throw new InvalidDataException("Evildom reward table is incomplete or ambiguous");
        foreach(var row in table.Rows)
        {
            if(row.Group<0||row.Row<0||row.Card>3||row.Weight>long.MaxValue||row.Count>4096)
                throw new InvalidDataException("Evildom reward row exceeds the supported complete grammar");
            if(row.Weight==0)continue;
            if(row.ItemId==-1&&row.Count==0&&!row.Expand&&row.Direct is null&&row.Container is null)continue;
            if(row.ItemId<=0||row.Count==0)throw new InvalidDataException("Evildom positive reward branch has an invalid item or quantity");
            if(!row.Expand)
            {
                if(row.Direct is not {} direct||direct.TemplateId!=(uint)row.ItemId)throw new InvalidDataException("Evildom original item is unavailable");
                _=LocalGiftBoxRules.MaterializeSystemRewards(character,[direct with {Count=row.Count}],now,probe:true);continue;
            }
            var box=Container(row,character);
            if(box.RandomUse)
            {
                var pools=Pools(box,character);
                foreach(var pool in pools)
                {
                    if(pool.DrawCount is <1 or >255||pool.UnavailableReason is not null||pool.Entries.IsDefaultOrEmpty)
                        throw new InvalidDataException(pool.UnavailableReason??"Evildom container draw pool is incomplete");
                    ulong total=0;
                    foreach(var entry in pool.Entries.Where(e=>e.Weight>0))
                    {
                        total=checked(total+entry.Weight);
                        _=LocalGiftBoxRules.MaterializeSystemRewards(character,[entry.Reward],now,box,probe:true);
                    }
                    if(total is 0 or >long.MaxValue)throw new InvalidDataException("Evildom container has no complete positive weight range");
                }
            }
            else _=LocalGiftBoxRules.MaterializeSystemRewards(character,Fixed(box,row.Count),now,box,probe:true);
        }
        var groups=table.Rows.GroupBy(row=>(row.Group,row.Card)).ToArray();
        var totals=groups.Select(group=>group.Aggregate(0UL,(sum,row)=>checked(sum+row.Weight))).ToArray();
        if(totals.Any(total=>total is 0 or >long.MaxValue))throw new InvalidDataException("Evildom card group has no complete cumulative range");
        var cards=ImmutableArray.CreateBuilder<LocalEvildomWarRewardCard>();
        var grants=ImmutableArray.CreateBuilder<LocalAssetGrant>();var specials=ImmutableArray.CreateBuilder<LocalSpecialAssetGrant>();var wallet=new LocalWalletChange();
        for(int index=0;index<groups.Length;index++)
        {
            ulong draw=(random??Below)(totals[index]);if(draw>=totals[index])throw new InvalidDataException("Evildom random draw is outside its complete range");
            ulong cursor=draw;LocalEvildomWarRewardRow? selected=null;
            foreach(var row in groups[index]){if(cursor<row.Weight){selected=row;break;}cursor-=row.Weight;}
            var choice=selected??throw new InvalidDataException("Evildom reward cumulative range lost its selected row");
            var card=new LocalEvildomWarRewardCard(choice.Group,choice.Row,choice.Card,choice.Expand,choice.ItemId,choice.Count,choice.Weight,totals[index],draw);
            if(choice.ItemId==-1){cards.Add(card);continue;}
            ImmutableArray<LocalGiftBoxReward> rewards;LocalGiftBoxDefinition? source=null;
            if(choice.Expand)
            {
                source=Container(choice,character);
                rewards=source.RandomUse?LocalGiftBoxRules.DrawSystemRewards(character,Pools(source,character),now,random,choice.Count):Fixed(source,choice.Count);
            }
            else rewards=[choice.Direct! with {Count=choice.Count}];
            var materialized=LocalGiftBoxRules.MaterializeSystemRewards(character,rewards,now,source,random:random);
            var items=materialized.Grants.Select(grant=>new LocalEvildomWarRewardItem(choice.Card,grant.Template.TemplateId,grant.Count))
                .Concat(materialized.Specials.Select(grant=>new LocalEvildomWarRewardItem(choice.Card,grant.Template.TemplateId,1))).ToImmutableArray();
            cards.Add(card with {Items=items});
            grants.AddRange(materialized.Grants);specials.AddRange(materialized.Specials);
            wallet=wallet with {Gold=checked(wallet.Gold+materialized.Wallet.Gold),Coin=checked(wallet.Coin+materialized.Wallet.Coin)};
        }
        if(grants.Count+specials.Count>64)throw new InvalidDataException("Evildom complete reward exceeds its native sixty-four item presentation");
        return LocalEvildomWarRewardBundle.Freeze(new(Policy,table.Mode,table.ResourceHash,now.ToUniversalTime(),cards.ToImmutable(),grants.ToImmutable(),specials.ToImmutable(),wallet),character);
    }
    public static void Validate(LocalEvildomWarRewardBundle bundle,LocalEvildomWarModeDefinition mode)
    {
        if(bundle.Policy!=Policy||bundle.Mode!=mode.Mode||bundle.ResourceHash!=mode.SourceHash||bundle.FrozenAt.Offset!=TimeSpan.Zero
            ||bundle.Cards.IsDefault||bundle.Grants.IsDefault||bundle.Specials.IsDefault||bundle.Grants.Length+bundle.Specials.Length>64
            ||bundle.Wallet.Gold<0||bundle.Wallet.Coin<0||bundle.Wallet!=new LocalWalletChange(Gold:bundle.Wallet.Gold,Coin:bundle.Wallet.Coin))
            throw new InvalidDataException("Evildom frozen reward does not belong to its complete mode policy");
        var expected=mode.RewardGroupIds.SelectMany(id=>mode.Rules.RewardGroups.Single(group=>group.Id==id).Items
            .Select((row,index)=>(Group:id,Row:index,Raw:row)).GroupBy(row=>row.Raw[0])).ToArray();
        if(bundle.Cards.Length!=expected.Length)throw new InvalidDataException("Evildom reward omitted a complete group/card draw");
        for(int index=0;index<expected.Length;index++)
        {
            var card=bundle.Cards[index];var group=expected[index];var selected=group.SingleOrDefault(row=>row.Row==card.Row);
            ulong total=group.Aggregate(0UL,(sum,row)=>checked(sum+(ulong)row.Raw[4]));
            ulong before=group.TakeWhile(row=>row.Row!=card.Row).Aggregate(0UL,(sum,row)=>checked(sum+(ulong)row.Raw[4]));
            if(selected.Raw.IsDefault||card.Group!=selected.Group||card.Card!=selected.Raw[0]||card.Expand!=(selected.Raw[1]==1)
                ||card.ItemId!=selected.Raw[2]||card.Count!=selected.Raw[3]||card.Weight!=(ulong)selected.Raw[4]||card.TotalWeight!=total
                ||card.Draw<before||card.Draw>=before+card.Weight||card.Items.IsDefault||card.Items.Any(item=>item.Card!=card.Card||item.ItemId==0||item.Count==0)
                ||card.ItemId==-1&&!card.Items.IsEmpty
                ||!card.Expand&&card.ItemId>0&&(card.Items.Length!=1||card.Items[0].ItemId!=(uint)card.ItemId||card.Items[0].Count!=card.Count))
                throw new InvalidDataException("Evildom frozen reward card differs from the original complete weighted source");
        }
        var display=bundle.Cards.SelectMany(card=>card.Items).GroupBy(item=>item.ItemId).ToDictionary(group=>group.Key,group=>group.Sum(item=>(long)item.Count));
        var granted=bundle.Grants.Select(grant=>(Item:grant.Template.TemplateId,Count:grant.Count))
            .Concat(bundle.Specials.Select(grant=>(Item:grant.Template.TemplateId,Count:1U))).GroupBy(item=>item.Item)
            .ToDictionary(group=>group.Key,group=>group.Sum(item=>(long)item.Count));
        if(display.Count!=granted.Count||display.Any(pair=>granted.GetValueOrDefault(pair.Key)!=pair.Value))
            throw new InvalidDataException("Evildom reward presentation differs from its complete frozen acquisitions");
        if(!bundle.Specials.IsEmpty)_=LocalSpecialAssetsRules.PlanGrant(LocalGameplayProfile.Empty,bundle.Specials);
    }
    private static LocalGiftBoxDefinition Container(LocalEvildomWarRewardRow row,LocalCharacter character)
    {
        var box=row.Container??throw new InvalidDataException("Evildom expanded container is unavailable");
        // Automatic reward expansion is not an inventory-use operation, so a
        // plain use cooldown is irrelevant. Stateful limits/bonuses stay closed.
        if(box.Template.TemplateId!=(uint)row.ItemId||box.Usage is {} usage&&(!usage.ConsumeSource||usage.DailyLimit!=0
                ||usage.WeeklyLimit!=0||usage.AccumulatedLimit!=0||!usage.AccumulatedRewards.IsEmpty)
            ||!box.Materials.IsEmpty||box.UsableFrom is not null
            ||!LocalItemRules.PermitsJob(box.Template.UsableJobs,character.Job)
            ||character.Level<box.Template.MinimumLevel||character.Level>box.MaximumLevel)
            throw new InvalidDataException("Evildom expanded container has unsupported use costs, periods or character restrictions");
        return box;
    }
    private static ImmutableArray<LocalGiftBoxRandomPool> Pools(LocalGiftBoxDefinition box,LocalCharacter character)
    {
        var pools=box.RuneRandom is {} rune?LocalRuneGiftRules.Pools(character,rune):box.RandomPools;
        var eligible=pools.Where(pool=>LocalItemRules.PermitsJob(pool.UsableJobs,character.Job)&&character.Level>=pool.MinimumLevel
            &&character.Level<=pool.MaximumLevel&&(pool.GrowType is null||pool.GrowType==(character.Gameplay.Progression.GrowType&15))).ToImmutableArray();
        if(eligible.IsEmpty)throw new InvalidDataException("Evildom container has no matching prepared pool");return eligible;
    }
    private static ImmutableArray<LocalGiftBoxReward> Fixed(LocalGiftBoxDefinition box,uint openings)
    {
        if(box.SelectionCount!=-1||box.Categories is not [{UnavailableReason:null} category]||category.Rewards.IsDefaultOrEmpty)
            throw new InvalidDataException("Evildom automatic expansion requires an unambiguous complete fixed container");
        return category.Rewards.Select(reward=>reward with {Count=checked(reward.Count*openings)}).ToImmutableArray();
    }
    private static ulong Below(ulong upper)
    {
        ulong threshold=unchecked(0UL-upper)%upper;Span<byte> bytes=stackalloc byte[8];ulong value;
        do{RandomNumberGenerator.Fill(bytes);value=System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(bytes);}while(value<threshold);return value%upper;
    }
}

public sealed record LocalSystemRewardMaterialization(ImmutableArray<LocalAssetGrant> Grants,ImmutableArray<LocalSpecialAssetGrant> Specials,LocalWalletChange Wallet);
public static partial class LocalGiftBoxRules
{
    // These pure adapters reuse the real gift lottery and complete instance
    // constructors without creating a fictitious inventory source or debit.
    public static ImmutableArray<LocalGiftBoxReward> DrawSystemRewards(LocalCharacter character,ImmutableArray<LocalGiftBoxRandomPool> pools,
        DateTimeOffset now,Func<ulong,ulong>? random=null,uint openings=1)=>Draw(character,pools,now,random,openCount:openings);
    public static LocalSystemRewardMaterialization MaterializeSystemRewards(LocalCharacter character,ImmutableArray<LocalGiftBoxReward> rewards,
        DateTimeOffset now,LocalGiftBoxDefinition? source=null,bool probe=false,Func<ulong,ulong>? random=null)
    {
        if(rewards.IsDefaultOrEmpty||rewards.Length>4096)throw new InvalidDataException("System reward materialization is incomplete");
        if(source is not null)RequireRestrictedEquipment(source,rewards);
        var grants=ImmutableArray.CreateBuilder<LocalAssetGrant>();var specials=ImmutableArray.CreateBuilder<LocalSpecialAssetGrant>();var wallet=new LocalWalletChange();
        foreach(var reward in rewards)
        {
            if(reward.UnavailableReason is {} reason||reward.Count==0)throw new InvalidDataException(reward.UnavailableReason??"System reward quantity is empty");
            if(reward.Wallet is {} balance)
            {
                if(!ValidWalletReward(reward,balance))throw new InvalidDataException("System wallet reward lacks its verified source");
                wallet=wallet with {Gold=checked(wallet.Gold+balance.Gold),Coin=checked(wallet.Coin+balance.Coin)};
            }
            else if(reward.SpecialProduct is {} product)
            {
                var bag=LocalSpecialAssetsRules.Bag(product.Template.Kind,character.Gameplay.SpecialAssets.AvatarExpansion);
                if(product.Template.TemplateId!=reward.TemplateId||reward.Count>bag.Last-bag.First+1||!RandomSpecialAbility(reward,product))
                    throw new InvalidDataException("System special reward lacks complete legal instance options");
                byte ability=product.Template.Kind==LocalSpecialItemKind.Avatar?reward.FixedAbility??product.Abilities.Keys.Single():(byte)0;
                for(uint count=0;count<reward.Count;count++)specials.Add(LocalGiftSpecialRewards.Create(product,ability,now,probe?1U:null,random:probe?_=>0:random));
            }
            else if(reward.Template is {} template&&template.TemplateId==reward.TemplateId)
            {
                if(template.Kind==LocalItemKind.Stackable)grants.Add(Grant(template,reward.Count,now,probe?1U:null));
                else
                {
                    if(reward.Count>56)throw new InvalidDataException("System equipment quantity exceeds the complete native bag");
                    for(uint count=0;count<reward.Count;count++)
                    {
                        var grant=Grant(template,1,now,probe?1U:null);
                        if(source?.SetEpicExchangeInstanceType==true)grant=grant with {Attributes=grant.Attributes with {EpicExchangeInstance=true}};
                        if(source?.SetDisjointInstanceType==true||source?.SetBanTransportStone==true)
                            grant=grant with {Attributes=grant.Attributes with {DisjointRestricted=source.SetDisjointInstanceType,BanTransportStone=source.SetBanTransportStone}};
                        byte upgrade=DrawUpgrade(reward,probe?_=>0:random);
                        if(upgrade!=0)grant=grant with {Attributes=grant.Attributes with {Reinforcement=upgrade},Raw119=grant.Raw119.SetItem(10,upgrade)};
                        grants.Add(grant);
                    }
                }
            }
            else throw new InvalidDataException("System reward requires an unsupported complete acquisition source");
        }
        // Pending grants are persisted inside the admission lottery. The asset
        // owner already treats absent ordinary detail as empty; write that
        // canonical form so ImmutableArray's default cannot break the receipt.
        return new(grants.Select(grant=>grant.Detail.IsDefault?grant with {Detail=[]}:grant).ToImmutableArray(),specials.ToImmutable(),wallet);
    }
}
