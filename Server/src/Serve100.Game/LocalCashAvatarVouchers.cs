using System.Collections.Immutable;

namespace Serve100.Game;

public static partial class LocalCashAvatarRules
{
    // Native avatar-gift types 1..6 and 9: ordinary/advanced 7d,30d,permanent;
    // rare permanent. Each reviewed PVF source keeps its own binding and expiry.
    public static ImmutableDictionary<uint,uint> VoucherSources {get;}=new Dictionary<uint,uint>
    {
        [2681588]=2681588,[2681589]=2681589,[2681590]=2681590,
        [2681591]=2681591,[2681592]=2681592,[2681593]=2681593,[2681594]=2681594,
        [490706018]=RareVoucher,[490706686]=RareVoucher,[490706917]=AdvancedVoucher,
        [490707387]=AdvancedVoucher,[490707388]=RareVoucher,[490707392]=AdvancedVoucher,
        [490707419]=RareVoucher,[490707553]=RareVoucher,[490707554]=AdvancedVoucher,
        [490708102]=RareVoucher,[490708255]=AdvancedVoucher,[490708256]=RareVoucher,
        [490708337]=RareVoucher,[490708554]=RareVoucher,[490708825]=AdvancedVoucher,
        [490708837]=RareVoucher,[490709346]=AdvancedVoucher
    }.ToImmutableDictionary();
    public static uint VoucherFamily(uint id)=>VoucherSources.GetValueOrDefault(id);
    internal static byte VoucherModel(uint family)=>family switch
    {2681588 or 2681591=>1,2681589 or 2681592=>2,2681590 or 2681593 or 2681594=>3,_=>0};
    public static uint ProductVoucher(byte grade,byte model)=>grade switch
    {1 when model is >=1 and <=3=>2681587u+model,2 when model is >=1 and <=3=>2681590u+model,
        3 when model==3=>RareVoucher,_=>0};
    private static bool VoucherSourcePeriod(LocalItemTemplate source)
        => !source.DailyDeletion && source.WeeklyDeletionDay is null && !source.FatigueTimeMonthlyDeletion
            && (source.TemplateId is 490707419 or TimedRareVoucher
                ? source.AccountAfterFirstTrade && source.StackLimit==1 && source.RelativeLifetimeSeconds==30*86400u
                    && source.ResourceExpiration is null
                : !source.AccountAfterFirstTrade && source.RelativeLifetimeSeconds==0 && source.ResourceExpiration is null or >0);
}
