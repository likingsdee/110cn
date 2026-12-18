using System.Collections.Immutable;
namespace Serve100.Game;

public sealed record LocalAccountCargoUpgradeCommand(ushort Seq,bool Open) : LocalCommerceCommand(Seq);
public sealed record LocalAccountCargoStage(ushort Previous,ushort Capacity,uint GoldLimit,uint Material,uint MaterialCount,uint Gold,int Commodity);
public sealed record LocalAccountCargoDefinition(byte RequiredLevel,ImmutableArray<LocalAccountCargoStage> Stages);
public static class LocalAccountCargoUpgradeRules
{
    public static LocalAssetsSnapshot Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,bool open,LocalAccountCargoDefinition definition)
    {
        LocalAssetsRules.Validate(before,account);
        if(open!=(before.AccountCargoCapacity==0))throw new InvalidDataException("Account cargo opening state has changed");
        if(open && account.Selected!.Level<definition.RequiredLevel)throw new InvalidDataException("Account cargo opening level is insufficient");
        var stage=definition.Stages.SingleOrDefault(s=>s.Previous==before.AccountCargoCapacity)
            ??throw new InvalidDataException("Account cargo is already at its maximum stage");
        if(stage.Commodity!=-1)throw new InvalidDataException("Account cargo next stage requires its native cash purchase");
        var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();uint remaining=stage.MaterialCount;
        foreach(var row in LocalItemRules.All(before).Where(r=>r.Location==0 && r.Template.Kind==LocalItemKind.Stackable
            && r.Template.TemplateId==stage.Material && !r.Attributes.Locked
            && !LocalFixedExpirationPolicy.IsExpired(r,DateTimeOffset.UtcNow.ToUnixTimeSeconds())).OrderBy(r=>r.Slot))
        {
            uint count=Math.Min(remaining,row.Count);if(count!=0)debits.Add(new(row.InstanceId,count,row));remaining-=count;if(remaining==0)break;
        }
        if(remaining!=0)throw new InvalidDataException("Account cargo upgrade materials are insufficient");
        if(before.Gold<stage.Gold)throw new InvalidDataException("Account cargo upgrade gold is insufficient");
        return LocalAssetMutations.PlanChange(account,before,debits.ToImmutable(),[],new(Gold:-(long)stage.Gold)) with {AccountCargoCapacity=stage.Capacity};
    }
    public static void Validate(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAssetsSnapshot next,bool open,ILocalCommerceCatalog catalog)
    {
        var planned=Plan(account,before,open,catalog.AccountCargo??throw new InvalidDataException("Account cargo resource is unavailable"));
        if(!LocalItemRules.SameAssets(planned,next))throw new InvalidDataException("Account cargo upgrade differs from its frozen resource and complete payment");
    }
}
