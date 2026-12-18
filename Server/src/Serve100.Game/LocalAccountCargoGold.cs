namespace Serve100.Game;

public sealed record LocalAccountCargoGoldCommand(ushort Seq,bool Deposit,uint Amount) : LocalCommerceCommand(Seq);

public static class LocalAccountCargoGoldRules
{
    public static LocalAssetsSnapshot Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalAccountCargoGoldCommand command,LocalAccountCargoDefinition definition)
    {
        LocalAssetsRules.Validate(before,account);
        if(before.AccountCargoCapacity==0)throw new InvalidDataException("Account cargo is not open");
        var stage=definition.Stages.SingleOrDefault(s=>s.Capacity==before.AccountCargoCapacity)
            ??throw new InvalidDataException("Account cargo gold limit is unavailable");
        if(command.Amount==0 || command.Amount>int.MaxValue)throw new InvalidDataException("Account cargo transfer amount is invalid");
        long amount=command.Amount;
        if(command.Deposit)
        {
            if(before.Gold<amount)throw new InvalidDataException("Account cargo deposit gold is insufficient");
            if(before.AccountCargoGold+amount>Math.Min((long)stage.GoldLimit,int.MaxValue))
                throw new InvalidDataException("Account cargo gold limit exceeded");
        }
        else if(before.AccountCargoGold<amount)throw new InvalidDataException("Account cargo withdrawal gold is insufficient");
        var next=before with {Gold=before.Gold+(command.Deposit?-amount:amount),
            AccountCargoGold=before.AccountCargoGold+(command.Deposit?amount:-amount)};
        if(next.Gold>uint.MaxValue)throw new InvalidDataException("Carried gold would exceed the prepared level limit");
        LocalAssetCarryingRules.ValidateTransition(account,before,next);
        LocalAssetsRules.Validate(next,account with {AccountCargoGold=next.AccountCargoGold});
        return next;
    }
    public static void Validate(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAssetsSnapshot next,
        LocalAccountCargoGoldCommand command,ILocalCommerceCatalog catalog)
    {
        var planned=Plan(account,before,command,catalog.AccountCargo??throw new InvalidDataException("Account cargo resource is unavailable"));
        if(!LocalItemRules.SameAssets(planned,next))
            throw new InvalidDataException("Account cargo transfer must conserve gold and preserve all other asset facts");
    }
}
