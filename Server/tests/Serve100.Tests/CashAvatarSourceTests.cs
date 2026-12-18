using System.Security.Cryptography;
using System.Text;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class CashAvatarSourceTests
{
    private const string Common="[name]\n`Synthetic intact avatar source`\n[usable job]\n`[all]`\n[/usable job]\n[minimum level]\n1\n[attach type]\n`[account]`\n[stack limit]\n10\n";
    private const string Gift="[stackable type]\n`[avatar gift]` 0\n[avatar gift type]\n9\n";
    private const string Ability="[stackable type]\n`[etc]` 0\n[avatar select ability change]\n`[all]` `[all]` 2 1\n";
    private static LocalItemTemplate Parse(string fields,uint id=820201)
    {
        string text=Common+fields;
        return LocalPvfGiftItemTemplates.Parse(id,false,text,Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))));
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Avatar source acquisition validates the native complete resource parameter grammar",Metadata);
        yield return("Avatar source acquisition rejects incomplete tuples mismatched types and new instance metadata",Qualification);
        yield return("Avatar sources grant intact ordinary cores and qualify only verified cash directories",Acquisition);
    }
    private static Task Metadata()
    {
        foreach(int value in new[]{int.MinValue,-1,0,1,9,int.MaxValue})
            Check.Equal(LocalItemKind.Stackable,Parse(Gift.Replace("\n9\n","\n"+value+"\n",StringComparison.Ordinal)).Kind);
        foreach(string job in new[]{"all","swordman","gunner","at mage","gun blader"})
        foreach(string slot in new[]{"all","hat avatar","coat avatar","skin avatar","skill coat"})
        foreach(int grade in new[]{0,1,2,3,4})
            Check.True(Parse("[stackable type]\n`[etc]` 0\n[avatar select ability change]\n`["+job+"]` `["+slot+"]` "+grade+" -1\n").PvfGiftItem);
        foreach(string boolean in new[]{"-2147483648","0","1","2147483647"})
            Check.True(Parse(Ability.Replace("2 1\n","2 "+boolean+"\n",StringComparison.Ordinal)).PvfGiftItem);
        Check.True(Parse(Ability+"[use only with period avatar]\n").PvfGiftItem);
        foreach(string fields in new[]{Gift,Ability})
        foreach(string policy in new[]{CashOrdinaryPurchaseTests.NpcDaily,"[purchase limit]\n`account` `weekly` 1\n[/purchase limit]\n"})
        {
            var source=Parse(fields+CashOrdinaryPurchaseTests.NpcMaterials+policy);
            Check.Equal((byte)1,source.MinimumLevel);Check.Equal(10u,source.StackLimit);
            Check.Equal((ushort)65,source.FirstBagSlot);Check.Equal((ushort)120,source.LastBagSlot);
            Check.True(LocalItemRules.ValidTemplate(source));
        }
        return Task.CompletedTask;
    }
    private static Task Qualification()
    {
        foreach(string value in new[]{"","9 1","2147483648","-2147483649","`nine`"})
            Check.Throws<InvalidDataException>(()=>Parse(Gift.Replace("\n9\n","\n"+value+"\n",StringComparison.Ordinal)));
        foreach(string tuple in new[]{"","`[all]` `[all]` 0","`[all]` `[all]` 2 1 1","`[unknown]` `[all]` 2 1",
            "`[all]` `[unknown avatar]` 2 1","`[all]` `[all]` -1 1","`[all]` `[all]` 5 1",
            "`[all]` `[all]` 4294967296 1","`[all]` `[all]` 2 2147483648","`[all]` `[all]` 2 -2147483649"})
            Check.Throws<InvalidDataException>(()=>Parse(Ability.Replace("`[all]` `[all]` 2 1",tuple,StringComparison.Ordinal)));
        foreach(string fields in new[]{Gift+"[avatar gift type]\n9\n",Gift.Replace("`[avatar gift]` 0","`[avatar gift]` 1",StringComparison.Ordinal),
            Gift.Replace("[avatar gift type]\n9\n","",StringComparison.Ordinal),Gift.Replace("`[avatar gift]`","`[etc]`",StringComparison.Ordinal),
            Gift+"[use only with period avatar]\n",Ability.Replace("`[etc]` 0","`[material]` 0",StringComparison.Ordinal),
            Ability+"[avatar select ability change]\n`[all]` `[all]` 2 1\n",Ability+"[avatar gift type]\n9\n",
            Ability+"[use only with period avatar]\n1\n",Ability+"[use only with period avatar]\n[use only with period avatar]\n",
            Ability+"[avatar instance detail]\n1\n",Gift+"[creature detail]\n1\n"})
            Check.Throws<InvalidDataException>(()=>Parse(fields));
        foreach(string materials in new[]{"[need material]\n10 2\n","[/need material]\n","[need material]\n10 0\n[/need material]\n",
            "[need material]\n10 2 27\n[/need material]\n","[need material]\n10 2\n10 3\n[/need material]\n",
            "[need material]\n10 2\n[/need material]\ntrailing\n","[need material]\n10 2\n[grade]\n1\n[/need material]\n"})
            Check.Throws<InvalidDataException>(()=>Parse(Ability+materials));
        return Task.CompletedTask;
    }
    private static Task Acquisition()
    {
        foreach(string fields in new[]{Gift,Ability,"[stackable type]\n`[unlimited waste]` 0\n[cool time]\n3000\n[cooltime group]\n70\n"})
        {
            var source=Parse(fields);var grant=LocalGiftBoxRules.Grant(source,12,DateTimeOffset.UnixEpoch.AddDays(1));
            Check.True(grant.Detail.IsDefaultOrEmpty&&grant.Raw119.Length==119&&grant.Raw119.All(value=>value==0));
            Check.Equal(Guid.Empty,grant.PreserveIdentity);Check.True(grant.Attributes.ExpiresAt is null);
            // Avatar gift certificates already use the ordinary stackable template.
            Check.Equal(fields!=Gift,source.PvfGiftItem);
            Check.True(!source.CashPackage);Check.Equal(12u,grant.Count);
            Check.Equal(Parse(fields).ResourceHash,source.ResourceHash);Check.Equal(820202u,Parse(fields,820202).TemplateId);
        }
        foreach(string section in new[]{"item etc","item mod or ext","premium"})
        foreach(string fields in new[]{Gift,Ability})
        {
            var catalog=CashOrdinaryPurchaseTests.Catalog(definition:Common+fields,section:section);
            var offer=catalog.ResolveCash(new(1,0,"test",0,1,0,0,new(System.Collections.Immutable.ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,""),CashOrdinaryPurchaseTests.Sku);
            Check.Equal(7u,offer.Cera);Check.Equal(0u,offer.AccountRestriction);Check.Equal(0u,offer.CharacterRestriction);
            Check.Throws<InvalidDataException>(()=>CashOrdinaryPurchaseTests.Catalog(definition:Common+fields,section:section,
                coupon:"[coupon]\n26 700302 700301\n").ResolveCash(
                    new(1,0,"test",0,1,0,0,new(System.Collections.Immutable.ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,""),CashOrdinaryPurchaseTests.Sku));
        }
        foreach(string section in new[]{"item mod or ext","premium"})
            Check.Throws<InvalidDataException>(()=>CashOrdinaryPurchaseTests.Catalog(section:section).ResolveCash(
                new(1,0,"test",0,1,0,0,new(System.Collections.Immutable.ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,""),CashOrdinaryPurchaseTests.Sku));
        // Acquisition is ready, while the owl purchase still requires its permanent and owned gates.
        Check.Throws<InvalidDataException>(()=>CashOrdinaryPurchaseTests.Catalog(section:"item etc",definition:Common+"[stackable type]\n`[unlimited waste]` 0\n").ResolveCash(
            new(1,0,"test",0,1,0,0,new(System.Collections.Immutable.ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,""),CashOrdinaryPurchaseTests.Sku));
        return Task.CompletedTask;
    }
}
