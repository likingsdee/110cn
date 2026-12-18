namespace Serve100.Game;

public static class LocalFastJarService
{
    public const byte Slot=7,PurchaseType=107;
    public const uint Commodity=100882,Template=2682206,Price=160;
    public const string SourceHash="7C4130D4C946A3D83E43AB8AAC8A74A6D66B6B28CC3C69B29122999184F5D17E";
    // Slot7 changes native animation/quantity UI. Its PVF value60 is not a daily
    // allowance and must not be decremented by the server as slot6 usage is.
    public static bool Matches(LocalCashOffer offer)
        =>offer.Commodity==Commodity&&offer.TemplateId==Template&&offer.Gold==0&&offer.Cera==Price
            &&offer.Premium==new LocalPremiumOffer(PurchaseType,LocalPremiumRules.Duration,SourceHash);
    public static LocalAccountPremium Extend(LocalAccountPremium before,LocalPremiumOffer offer,DateTimeOffset now)
    {
        if(offer.Type!=PurchaseType||offer.Seconds!=LocalPremiumRules.Duration||offer.ResourceHash!=SourceHash||now.ToUnixTimeSeconds()<=0)
            throw new InvalidDataException("Fast jar service purchase differs from its verified source");
        // Same explicit90CN reference renewal policy as the other service slots.
        long expiry=checked(Math.Max(now.ToUnixTimeSeconds(),before.Services.Get(Slot))+offer.Seconds);
        var next=before with {Services=before.Services.With(Slot,expiry)};
        LocalCharacterServiceRules.Validate(next.Services,LocalServiceUsage.Empty);return next;
    }
}
