using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalExpertJobShopProof : LocalSocialTransferProof
{
    internal LocalExpertJobShopProof(LocalExpertJobShopState shop,LocalExpertJobCommand request,long? nativeRequestPosition,
        ILocalExpertJobCatalog catalog,ILocalItemTemplates templates,ILocalEquipmentCraftCatalog equipment,ILocalCommerceCatalog commerce,
        int seed,long at,ImmutableArray<LocalItemAsset> inputs,string? keeperTutorialReceipt=null,ILocalClient110GrowthCatalog? growth110=null)
    {
        Shop=shop;Request=request;NativeRequestPosition=nativeRequestPosition;
        Catalog=catalog;Templates=templates;Equipment=equipment;Commerce=commerce;
        Seed=seed;At=at;Inputs=inputs;KeeperTutorialReceipt=keeperTutorialReceipt;Growth110=growth110;
    }

    public LocalExpertJobShopState Shop {get;}
    public LocalExpertJobCommand Request {get;}
    public string? KeeperTutorialReceipt {get;}
    private long? NativeRequestPosition {get;}
    private ILocalExpertJobCatalog Catalog {get;}
    private ILocalItemTemplates Templates {get;}
    private ILocalEquipmentCraftCatalog Equipment {get;}
    private ILocalCommerceCatalog Commerce {get;}
    private ILocalClient110GrowthCatalog? Growth110 {get;}
    private int Seed {get;}
    private long At {get;}
    private ImmutableArray<LocalItemAsset> Inputs {get;}

    public void RequireUnexpired(LocalSocialTransferPlan plan,long now)
    {
        if(!ReferenceEquals(plan.Proof,this)||Inputs.Any(row=>row.Attributes.ExpiresAt<=now||row.Template.ResourceExpiration<=now))
            throw new InvalidDataException("Expert shop source or target expired before commit");
    }

    public override void Validate(LocalSocialTransferPlan plan,ILocalPlayerMailPolicy policy)
    {
        var replayed=LocalExpertJobShopRules.Plan(plan.Sender,plan.Recipient,Request,Shop,Catalog,Templates,Equipment,Commerce,Seed,At,NativeRequestPosition,Growth110).Transfer;
        var other=(LocalExpertJobShopProof)replayed.Proof;
        if(!ReferenceEquals(plan.Proof,this)||KeeperTutorialReceipt!=other.KeeperTutorialReceipt||!SameChange(replayed.SenderNext,plan.SenderNext)
            ||!SameChange(replayed.RecipientNext,plan.RecipientNext)
            ||Inputs.Length!=other.Inputs.Length||!Inputs.Zip(other.Inputs).All(pair=>LocalItemRules.Same(pair.First,pair.Second)))
            throw new InvalidDataException("Expert shop differs from its exact service, payment or receipt");
        ValidateCarry(plan.Sender,plan.SenderNext,policy);
        ValidateCarry(plan.Recipient,plan.RecipientNext,policy);
    }

    public override void ValidateMaterialized(LocalSocialTransferPlan plan,IPreparedLocalSocialTransferWrite prepared)
    {
        if(!ReferenceEquals(plan.Proof,this))throw new InvalidDataException("Expert shop transfer proof differs from its plan");
        var originals=LocalItemRules.All(plan.Sender.Assets!).Concat(LocalItemRules.All(plan.Recipient.Assets!)).Select(row=>row.InstanceId).ToHashSet();
        var finalIds=new HashSet<Guid>();
        Check(plan.Sender,plan.SenderNext,prepared.ProposedSender,prepared.ProposedSenderCharacter,originals,finalIds);
        Check(plan.Recipient,plan.RecipientNext,prepared.ProposedRecipient,prepared.ProposedRecipientCharacter,originals,finalIds);
    }

    private static bool SameChange(LocalSocialCharacterChange first,LocalSocialCharacterChange second)
        =>first.AccountCera==second.AccountCera&&first.Assets is {} a&&second.Assets is {} b
            &&SameAssetVersion(a,b)&&LocalPlayerTradeRules.SameChange(first,second);

    private static bool SameAssetVersion(LocalAssetsSnapshot a,LocalAssetsSnapshot b)
        =>a.Owner==b.Owner&&a.Epoch==b.Epoch&&a.CharacterId==b.CharacterId&&a.Revision==b.Revision
            &&a.LastMove==b.LastMove;

    private static void ValidateCarry(LocalSocialParticipant participant,LocalSocialCharacterChange change,ILocalAssetCarryPolicy policy)
    {
        var old=participant.Assets!;
        var limits=new LocalAssetCarryLimits(policy,LocalAssetCarryingRules.MaximumWeight(participant.Account.Selected!,old),
            old.CarryLimits?.WeiyangOddCatalog);
        LocalAssetCarryingRules.ValidateTransition(participant.Account,old with {CarryLimits=limits},change.Assets!,change.Character);
    }

    private static void Check(LocalSocialParticipant before,LocalSocialCharacterChange planned,LocalSocialParticipant actual,
        LocalCharacter actualCharacter,HashSet<Guid> originals,HashSet<Guid> finalIds)
    {
        var original=before.Assets!;
        var assets=actual.Assets??throw new InvalidDataException("Expert shop omitted committed inventory");
        var committed=LocalItemRules.All(assets);
        if(committed.Any(row=>row.InstanceId==Guid.Empty||!finalIds.Add(row.InstanceId)))
            throw new InvalidDataException("Expert shop materialization duplicates an asset identity");
        var requested=planned.Assets!;
        var materialized=LocalItemRules.WithItems(requested,LocalItemRules.All(requested).Select(row=>
        {
            if(row.InstanceId!=Guid.Empty)return row;
            var replacement=committed.SingleOrDefault(item=>item.Location==row.Location&&item.Slot==row.Slot)
                ??throw new InvalidDataException("Expert shop materialization omitted a planned product");
            if(originals.Contains(replacement.InstanceId))throw new InvalidDataException("Expert shop product reused an existing UID");
            return row with {InstanceId=replacement.InstanceId};
        })) with {Revision=checked(original.Revision+1)};
        materialized=MaterializeAssets(original,materialized);
        var expectedAccount=LocalAssetsRules.ProposedGameplayAccount(before.Account,original,planned.Character,materialized);
        if(!SameAssetVersion(materialized,assets)||!LocalItemRules.SameAssets(materialized,assets)
            ||!LocalAssetsRules.SameAccountFacts(expectedAccount,actual.Account)
            ||!LocalAssetsRules.SameAccountFacts(expectedAccount,actual.Account with {Selected=actualCharacter}))
            throw new InvalidDataException("Expert shop materialization changed the prepared owners, assets or receipts");
    }

    public static LocalAssetsSnapshot MaterializeAssets(LocalAssetsSnapshot before,LocalAssetsSnapshot after)
    {
        var grants=LocalAssetMutations.Granted(before,after);
        long accountRevision=checked(before.AccountRevision+(LocalItemRules.SameSharedAssets(before,after)?0:1));
        return LocalReceiptChanges.MapNewReceipts(before,after,receipt=>receipt with {Revision=after.Revision,Grants=grants})
            with {AccountRevision=accountRevision};
    }
}
