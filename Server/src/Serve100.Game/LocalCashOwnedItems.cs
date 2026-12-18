namespace Serve100.Game;

/// <summary>Native cash eligibility based on intact items in the buyer's bag or personal cargo.</summary>
public static class LocalCashOwnedItems
{
    public static void RequirePurchase(LocalAssetsSnapshot before,LocalCashOffer offer)
    {
        var excluded=offer.OwnedItemExclusions;
        if(excluded.IsDefault || excluded.Length>255 || excluded.Any(id=>id is 0 or >int.MaxValue)
            || excluded.Distinct().Count()!=excluded.Length)
            throw new InvalidDataException("Cash owned-item exclusion group is invalid");
        if(excluded.IsEmpty)return;
        // Native02BF7D55 calls03B20610 on list0/list2. That lookup compares only
        // template identity, without consulting count, expiry, binding or use eligibility.
        if(LocalItemRules.All(before).Any(row=>(row.Location is 0 or 2)&&excluded.Contains(row.Template.TemplateId)))
            throw new InvalidDataException("Cash product excludes an item already in the character bag or cargo");
    }
}
