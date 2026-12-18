using System.Collections.Immutable;
using System.Globalization;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

internal static class LocalPvfCashPackageUse
{
    internal static ImmutableArray<LocalCashPackageOffer> Prepare(CommerceResourceTexts resources)
    {
        var offers=ImmutableArray.CreateBuilder<LocalCashPackageOffer>();
        foreach(uint source in new uint[]{490709749,490709585})
            if(Prepare(resources,source) is {} offer)offers.Add(offer);
        return offers.ToImmutable();
    }
    private static LocalCashPackageOffer? Prepare(CommerceResourceTexts resources,uint source)
    {
        string? path=resources.TryResolve("stackable",source);if(path is null)return null;
        string definition=resources.Text(path);
        var contents=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(definition,"package data"));
        double[] expected=source==490709749?[490709750,1,490709751,2,490709752,1]:
            [490709620,1,490709621,1,490709622,1,490709623,1,490709624,1,490709625,1,
                490709626,1,490709627,1,490709628,5,490709586,1];
        if(!contents.SequenceEqual(expected))
            throw new InvalidDataException("Autumn package reward list differs from the supported complete acquisition contract");
        var grants=ImmutableArray.CreateBuilder<LocalCashPackageContent>();
        for(int i=0;i<contents.Length;i+=2)
        {
            uint id=checked((uint)contents[i]);string? rewardPath=resources.TryResolve("stackable",id);
            if(rewardPath is null)return null;
            grants.Add(new(ParseReward(id,resources.Text(rewardPath),resources.Hash(rewardPath)),checked((uint)contents[i+1])));
        }
        return new(LocalPvfCashPackageTemplates.Parse(source,definition,resources.Hash(path)),grants.ToImmutable());
    }

    internal static bool IsSupportedReward(uint id)=>id is 490709750 or 490709751 or 490709752 or 490709586 or >=490709620 and <=490709628;
    internal static LocalItemTemplate ParseReward(uint id,string definition,string hash)
    {
        definition=definition.Replace("\r","");
        string type=id switch {490709750=>"`[waste]` 0",490709751 or 490709752=>"`[expert town potion]` 0",
            >=490709620 and <=490709627=>"`[booster selection]` 0",490709628=>"`[material]` 0",490709586=>"`[coupon]` 81 0",
            _=>throw new InvalidDataException("Unsupported cash package reward")};
        if(CommerceResourceTexts.Section(definition,"stackable type").Trim()!=type
            || CommerceResourceTexts.Section(definition,"attach type").Trim()!="`[account]`"
            || CommerceResourceTexts.Section(definition,"usable job").Trim()!="`[all]`")
            throw new InvalidDataException("Cash package reward type or account binding differs");
        string raw=CommerceResourceTexts.Section(definition,"expiration date").Trim().Trim('`');
        long? expiry=null;
        if(raw.Length!=0)
        {
            if(!DateTime.TryParseExact(raw,"yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture,DateTimeStyles.None,out var date))
                throw new InvalidDataException("Cash package reward absolute expiry is absent");
            expiry=new DateTimeOffset(DateTime.SpecifyKind(date,DateTimeKind.Unspecified),TimeSpan.FromHours(8)).ToUnixTimeSeconds();
        }
        else if(System.Text.RegularExpressions.Regex.IsMatch(definition,@"(?im)^\[expiration date\][ \t]*$"))
            throw new InvalidDataException("Cash package reward absolute expiry is absent");
        if(expiry.HasValue)LocalFixedExpirationPolicy.MarkFixedExpirationTemplate(id);
        if(LocalFixedExpirationPolicy.DisableFixedExpirations)expiry=null;
        double level=CommerceResourceTexts.Number(definition,"minimum level",1),limit=CommerceResourceTexts.Number(definition,"stack limit",uint.MaxValue);
        if(level is <1 or >255 || level!=Math.Truncate(level) || limit is <1 or >uint.MaxValue || limit!=Math.Truncate(limit))
            throw new InvalidDataException("Cash package reward level or stack limit is invalid");
        // Intact selection boxes and coupons are consumables; the flower-basket
        // credential is a material. Opening the outer box chooses no child reward.
        ushort first=id==490709628?(ushort)121:(ushort)65,last=id==490709628?(ushort)176:(ushort)120;
        var template=new LocalItemTemplate(id,LocalItemKind.Stackable,first,last,ushort.MaxValue,(uint)limit,0,(byte)level,ushort.MaxValue,hash)
            {CashPackageReward=true,ResourceExpiration=expiry};
        if(!LocalItemRules.ValidTemplate(template))throw new InvalidDataException("Cash package reward template is invalid");
        return template;
    }
}
