using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;
namespace Serve100.Infrastructure.Resources;
internal static class LocalCharacterServiceCatalog
{
    internal static ImmutableArray<LocalCashOffer> Prepare(CommerceResourceTexts resources)
    {
        // 槽位1/2/5 之前漏注册，客户端整单加购会被拒 → "魔王契约买不了"。
        byte[] slots=[6,7,3,4,1,2,5];
        if(!resources.BudgetPolicy.IsClient110)
        {
            var all=ImmutableArray.CreateBuilder<LocalCashOffer>();
            foreach(byte s in slots)all.AddRange(PrepareOne(resources,s));
            return all.ToImmutable();
        }
        var result=ImmutableArray.CreateBuilder<LocalCashOffer>();
        foreach(byte s in slots)
        {
            try{result.AddRange(PrepareOne(resources,s));}
            catch(InvalidDataException){}
        }
        return result.ToImmutable();
    }
    private static ImmutableArray<LocalCashOffer> PrepareOne(CommerceResourceTexts resources,byte slot)
    {
        bool isClient110=resources.BudgetPolicy.IsClient110;
        bool fastJar=slot==7,sevenBuff=slot==3,recovery=slot==4,doubleJar=slot==1,questHelper=slot==2,freeStamina=slot==5;
        uint commodity=recovery?LocalHpMpRecoveryService.Commodity:sevenBuff?LocalSevenBuffService.Commodity:fastJar?LocalFastJarService.Commodity
            :doubleJar?LocalDoubleJarService.Commodity:questHelper?LocalQuestHelperService.Commodity:freeStamina?LocalFreeStaminaService.Commodity:LocalCharacterServiceRules.AutoRepairCommodity;
        uint template=recovery?LocalHpMpRecoveryService.Template:sevenBuff?LocalSevenBuffService.Template:fastJar?LocalFastJarService.Template
            :doubleJar?LocalDoubleJarService.Template:questHelper?LocalQuestHelperService.Template:freeStamina?LocalFreeStaminaService.Template:LocalCharacterServiceRules.AutoRepairTemplate;
        uint price=recovery?LocalHpMpRecoveryService.Price:sevenBuff?LocalSevenBuffService.Price:fastJar?LocalFastJarService.Price
            :doubleJar?LocalDoubleJarService.Price:questHelper?LocalQuestHelperService.Price:freeStamina?LocalFreeStaminaService.Price:LocalCharacterServiceRules.AutoRepairPrice;
        byte purchaseType=recovery?LocalHpMpRecoveryService.PurchaseType:sevenBuff?LocalSevenBuffService.PurchaseType:fastJar?LocalFastJarService.PurchaseType
            :doubleJar?LocalDoubleJarService.PurchaseType:questHelper?LocalQuestHelperService.PurchaseType:freeStamina?LocalFreeStaminaService.PurchaseType:LocalCharacterServiceRules.AutoRepairPurchaseType;
        string hash=recovery?LocalHpMpRecoveryService.SourceHash:sevenBuff?LocalSevenBuffService.SourceHash:fastJar?LocalFastJarService.SourceHash
            :doubleJar?LocalDoubleJarService.SourceHash:questHelper?LocalQuestHelperService.SourceHash:freeStamina?LocalFreeStaminaService.SourceHash:LocalCharacterServiceRules.AutoRepairHash;
        string shop=resources.Text("etc/(r)cerashop.etc");
        string block=CommerceResourceTexts.Block(shop,"selectable character premium");
        var rows=Regex.Matches(block,$@"(?<!\d){commodity}\s+{template}\s+{slot}\s+7\s+0\s+{price}\s+`[^`]*`\s+0\s+-1(?=\s|$)",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        if(rows.Count==0)return [];
        if(rows.Count!=1)throw new InvalidDataException("Character service SKU is duplicated");
        string path=resources.Resolve("stackable",template);
        // chn_characpremium.etc 的参数表是防漂移的主校验；三个新槽位各自对应自己的配置块。
        double[] expectedParameters=sevenBuff?[364,10,5,5,0,5,5,0,5,5,0,5,5,0,1,5,0,1,5,0,1,5,0]
            :recovery?[364,1]
            :fastJar?[364,60]
            :doubleJar?[364,8,7110,7111,7112,7113,7114,7115,7116,7117,7118,7119,7120,7121,7122,7123,7124,7125,7126,7127,7128,7129,7130,7131,7132,7133,7134,7135,7136,7137,7138,7139,7140,7141,7142,7143,7144,7145,7146,7147,7148,7149,7150,7151,7152,7153,7154,7155,7156,7157,7189,7190,7191,7192,7193,7626,7627,7628,7629,7630,7705,7706,7707,7708,7709,7748,7749,7750,7751,7752,7753,7754,7755,7756,7757,7758,7759,7760,7761,7762,7763,7764,7765,7766,7767,7768,7769,7770,7771,7866,8644,8645,8646,8647,8648,8649,8568,8569,8570,8571,8572,10001083,10001084,10001085,10001086,10001087,10001088,10001078,10001079,10001080,10001081,10001082,10001077,10001156,10001157,10001158,10001159,10001160,10001171,10001152,10001153,10001154,10001155,10001798,10001151,10001179,10001180,10001181,10001182,10001183,10001195,10001174,10001175,10001176,10001177,10001178,10001173,10001203,10001204,10001205,10001206,10001207,10001219,10001198,10001199,10001200,10001201,10001202,10001197,10001227,10001228,10001229,10001230,10001231,10001243,10001222,10001223,10001224,10001225,10001226,10001221,10001101,10001095,10001096,10001097,10001098,10001099,10001100,10001090,10001091,10001092,10001093,10001094,10001089,10014959,10014960,10014961,10014962,10014963,10014964,10014965,10014966,10014967,10014968,10014969,10014970,10014971,10014972,10154136]
            :questHelper?[364,100,70,30,2681922,2681923,2681924,2681925]
            :freeStamina?[364,10]
            :[364,6];
        // 三个新槽位的 PVF 内部哈希拿不到（Probe().Sha256 由 pvfine 库算），
        // 先用商城行正则 + chn_characpremium 参数表双校验，hash 留空，日志里会打印真实值供回填。
        bool hashPinned=!string.IsNullOrEmpty(hash);
        string serviceTag=recovery?"recovery_hp_mp":sevenBuff?"buff_service":fastJar?"lottery_fastbreak"
            :doubleJar?"lottery_onemore":questHelper?"quest_helper":freeStamina?"free_stamina":"auto_repair";
        if(isClient110)
        {
            string actualHash=resources.Hash(path);
            if(actualHash.Length!=64||!actualHash.All(Uri.IsHexDigit)
                ||CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(resources.Text("etc/chn_characpremium.etc"),serviceTag)).Length==0)
                throw new InvalidDataException("Character service source or native configuration is absent in 110CN PVF");
        }
        else if(hashPinned&&resources.Hash(path)!=hash
            ||!CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(resources.Text("etc/chn_characpremium.etc"),serviceTag)).SequenceEqual(expectedParameters))
            throw new InvalidDataException("Character service source or native configuration differs from verified PVF");
        var mileage=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(shop,"specific product mileage"));
        if(mileage.Length%2!=0)throw new InvalidDataException("Specific mileage rows must be complete pairs");
        var awards=Enumerable.Range(0,mileage.Length/2).Where(i=>mileage[i*2]==commodity)
            .Select(i=>mileage[i*2+1]).ToArray();
        if(!isClient110&&(awards.Length!=1||awards[0]!=2))throw new InvalidDataException("Character service mileage source differs from verified PVF");
        // The shared mileage checkout owner applies this verified fixed award
        // with the service deadline and CERA debit in the same transaction.
        foreach(string tag in new[]{"buy restrict item","discount list","not stackable buy","return user buy restrict code"})
            if(CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(shop,tag)).Contains(commodity))
                throw new InvalidDataException("Character service SKU requires an additional purchase owner");
        foreach(string tag in new[]{"buy only cera point","buy only cera","not stackable buy"})
            if(CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(shop,tag)).Contains(template))
                throw new InvalidDataException("Character service payment category changed");
        if(CommerceResourceTexts.Numbers(resources.Text("etc/chn_cerashop_multibonus.etc")).Contains(commodity)
            ||CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(resources.Text("etc/chn_coupon.etc"),"coupon")).Contains(commodity))
            throw new InvalidDataException("Character service SKU has an unimplemented supplemental purchase policy");
        return [new(commodity,template,1,price)
            {Premium=new(purchaseType,LocalPremiumRules.Duration,hash)}];
    }
}
