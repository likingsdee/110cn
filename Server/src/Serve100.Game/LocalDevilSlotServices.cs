using System.Collections.Immutable;

namespace Serve100.Game;

// 魔王之契约（PVF etc/(r)cerashop.etc [selectable character premium]）里之前漏掉的三个可购槽位。
// 客户端是把整个契约面板一次加购的，少注册一个商品整单就被拒，表现为"魔王契约买不了"。
//   槽位1 双倍袖珍罐服务  commodity 100539 / template 2681931 / 200 点券
//   槽位2 任务助手        commodity 100540 / template 2681932 / 160 点券
//   槽位5 免费解除虚弱状态 commodity 100538 / template 2681930 / 160 点券
// PurchaseType 是购物车内部分类号，不会作为 N66/PVF 类型发给客户端；103/104/106/107 已占用，这里用 101/102/105。
public static class LocalDoubleJarService
{
    public const byte Slot=1,PurchaseType=101;
    public const uint Commodity=100539,Template=2681931,Price=200;
    public const string SourceHash="";
    public static bool Matches(LocalCashOffer offer)=>offer.Commodity==Commodity&&offer.TemplateId==Template&&offer.Gold==0&&offer.Cera==Price
        &&offer.Premium==new LocalPremiumOffer(PurchaseType,LocalPremiumRules.Duration,SourceHash);
    public static LocalAccountPremium Extend(LocalAccountPremium before,LocalPremiumOffer offer,DateTimeOffset now)
    {
        if(offer!=new LocalPremiumOffer(PurchaseType,LocalPremiumRules.Duration,SourceHash)||now.ToUnixTimeSeconds()<=0)
            throw new InvalidDataException("Double jar entitlement differs from its verified source");
        var next=before with {Services=before.Services.With(Slot,checked(Math.Max(before.Services.Get(Slot),now.ToUnixTimeSeconds())+offer.Seconds))};
        LocalPremiumRules.Validate(next);return next;
    }
}

public static class LocalQuestHelperService
{
    public const byte Slot=2,PurchaseType=102;
    public const uint Commodity=100540,Template=2681932,Price=160;
    public const string SourceHash="";
    public static bool Matches(LocalCashOffer offer)=>offer.Commodity==Commodity&&offer.TemplateId==Template&&offer.Gold==0&&offer.Cera==Price
        &&offer.Premium==new LocalPremiumOffer(PurchaseType,LocalPremiumRules.Duration,SourceHash);
    public static LocalAccountPremium Extend(LocalAccountPremium before,LocalPremiumOffer offer,DateTimeOffset now)
    {
        if(offer!=new LocalPremiumOffer(PurchaseType,LocalPremiumRules.Duration,SourceHash)||now.ToUnixTimeSeconds()<=0)
            throw new InvalidDataException("Quest helper entitlement differs from its verified source");
        var next=before with {Services=before.Services.With(Slot,checked(Math.Max(before.Services.Get(Slot),now.ToUnixTimeSeconds())+offer.Seconds))};
        LocalPremiumRules.Validate(next);return next;
    }
}

public static class LocalFreeStaminaService
{
    public const byte Slot=5,PurchaseType=105;
    public const uint Commodity=100538,Template=2681930,Price=160;
    public const string SourceHash="";
    public static bool Matches(LocalCashOffer offer)=>offer.Commodity==Commodity&&offer.TemplateId==Template&&offer.Gold==0&&offer.Cera==Price
        &&offer.Premium==new LocalPremiumOffer(PurchaseType,LocalPremiumRules.Duration,SourceHash);
    public static LocalAccountPremium Extend(LocalAccountPremium before,LocalPremiumOffer offer,DateTimeOffset now)
    {
        if(offer!=new LocalPremiumOffer(PurchaseType,LocalPremiumRules.Duration,SourceHash)||now.ToUnixTimeSeconds()<=0)
            throw new InvalidDataException("Free stamina entitlement differs from its verified source");
        var next=before with {Services=before.Services.With(Slot,checked(Math.Max(before.Services.Get(Slot),now.ToUnixTimeSeconds())+offer.Seconds))};
        LocalPremiumRules.Validate(next);return next;
    }
}
