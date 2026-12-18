using System.Text.RegularExpressions;

namespace Serve100.Infrastructure.Resources;

internal static class LocalCrystalContractResources
{
    // The selected hidden equipment is interpreted by the original client.
    // Gate the entitlement against all six real rules, not only the shop label.
    internal static void Require(CommerceResourceTexts resources)
    {
        string effects=resources.Text("etc/premiumserviceeffect.etc");
        var parts=Regex.Matches(effects,@"(?s)\[type\]\s*97\s+(.*?)(?=\[type\]|\z)",
            RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        if(parts.Count!=1||!CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(parts[0].Groups[1].Value,"add selectAble equipment list"))
            .SequenceEqual(new double[]{3033,100300084,3034,100300087,3035,100300086,3036,100300085,3037,100300088,3262,100300089}))
            throw new InvalidDataException("Crystal contract selectable effect mapping differs from the verified client resource");
        (uint Id,string Hash)[] rules=[
            (100300084,"5BC00386C533B2B98F13AFD3CF366DDBB27B61E98DE2BB6EE7B1DBB94AFF3815"),
            (100300087,"5EE585EB7FB1F24AC76339634A7764EDCDF421FD6579E19C5904F3545D653F15"),
            (100300086,"F0C294F8F7F1D90557554B5D3ADE0C17DA700354AB6F6310A854740E1B503FDF"),
            (100300085,"A2913C0A6D698771CECEB47984B6468BF05F07DEA6A6ACD665BA07EA89878B20"),
            (100300088,"CC2337880B4E8C96362A8BBEA36EF1BDB583AB49687615F6795934A53C726459"),
            (100300089,"BDAEC34B0735AAFFCC886AA35B442C657F909324A3FAE2F6797BF6EE5DC0C9A2")];
        foreach(var rule in rules)
            if(resources.Hash(resources.Resolve("equipment",rule.Id))!=rule.Hash)
                throw new InvalidDataException("Crystal contract effect source changed");
    }
}
