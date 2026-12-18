using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class CashPetSourceTests
{
    private const string Hash="AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private static readonly DateTimeOffset Now=new(2026,10,17,12,0,0,TimeSpan.FromHours(8));
    private static string Text(string type="creature",int subtype=1,string extra="")
        =>"[name]\n`Synthetic ordinary creature consumable`\n[usable job]\n`[all]`\n[/usable job]\n"
            +"[attach type]\n`[trade]`\n[stackable type]\n`["+type+"]` "+subtype+"\n"
            +"[creature minimum level]\n1\n[cool time]\n10000\n[stack limit]\n10\n"+extra;
    private static LocalItemTemplate Parse(string text,uint id=920101)
        =>LocalPvfGiftItemTemplates.Parse(id,false,text,Hash);
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Creature consumable acquisition follows the native pet supplies container across template identities",Resources);
        yield return("Creature source acquisition rejects unsupported subtype and instance metadata",Qualification);
        yield return("Creature source grants retain ordinary stack cores and leave Pet detail untouched",Grants);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual feed rename and creature consumable family prepares complete typed sources",Actual);}
    private static Task Resources()
    {
        foreach(uint id in new uint[]{920101,920102})
        {
            var template=Parse(Text(),id);Check.Equal(id,template.TemplateId);
            Check.Equal(LocalItemKind.Stackable,template.Kind);Check.True(template.PvfGiftItem&&!template.CashPackage);
            Check.True(template.PetConsumable);Check.Equal((ushort)216,template.FirstBagSlot);Check.Equal((ushort)271,template.LastBagSlot);
            Check.Equal(ushort.MaxValue,template.WornSlot);Check.Equal(10u,template.StackLimit);
            Check.Equal((byte)1,template.MinimumLevel);Check.Equal(ushort.MaxValue,template.UsableJobs);
            Check.Equal(Hash,template.ResourceHash);Check.True(LocalItemRules.ValidTemplate(template));
        }
        // Creature qualification is consumed by its use owner; character qualification stays separate.
        Check.Equal((byte)1,Parse(Text().Replace("[creature minimum level]\n1","[creature minimum level]\n99",StringComparison.Ordinal)).MinimumLevel);
        Check.Equal((byte)7,Parse(Text(extra:"[minimum level]\n7\n")).MinimumLevel);
        Check.Equal((byte)1,Parse(Text().Replace("[creature minimum level]\n1\n","",StringComparison.Ordinal)).MinimumLevel);
        Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(920101,false,Text(),Hash));
        return Task.CompletedTask;
    }
    private static Task Qualification()
    {
        foreach(int subtype in new[]{0,2,4,6})Check.Throws<InvalidDataException>(()=>Parse(Text(subtype:subtype)));
        foreach(string field in new[]{"creature serial","creature detail","creature minimum level extra","artifact","socket","seal count","packagable"})
            Check.Throws<InvalidDataException>(()=>Parse(Text(extra:"["+field+"]\n1\n")));
        foreach(string value in new[]{"-1","2147483648","1 2","`unknown`",""})
            Check.Throws<InvalidDataException>(()=>Parse(Text().Replace("[creature minimum level]\n1\n","[creature minimum level]\n"+value+"\n",StringComparison.Ordinal)));
        Check.Throws<InvalidDataException>(()=>Parse(Text(extra:"[creature minimum level]\n1\n")));
        Check.Throws<InvalidDataException>(()=>Parse(Text().Replace("`[trade]`","`[sealing trade]`",StringComparison.Ordinal)));
        Check.Throws<InvalidDataException>(()=>Parse(Text(extra:"[minimum level]\n256\n")));
        return Task.CompletedTask;
    }
    private static (LocalAccountSnapshot Account,LocalAssetsSnapshot Assets) Fixture()
    {
        Guid owner=Guid.NewGuid();var character=new LocalCharacter(1,0,"test",0,1,0,0,
            new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"");
        return(new("local",owner,1,LocalEntryPhase.TownReady,[character],character),new(owner,1,1,0,[]));
    }
    private static void OrdinaryGrant(LocalItemTemplate template,uint count,bool petSupplies=true)
    {
        var f=Fixture();var grant=LocalGiftBoxRules.Grant(template,count,Now);
        Check.Equal(119,grant.Raw119.Length);Check.True(grant.Raw119.All(value=>value==0));
        Check.True(grant.Detail.IsDefaultOrEmpty);Check.Equal(Guid.Empty,grant.PreserveIdentity);
        Check.True(grant.Attributes.ExpiresAt is null);
        var after=LocalAssetsRules.PlanGrant(f.Account,f.Assets,grant);
        Check.Equal(count,checked((uint)after.Items.Sum(row=>(long)row.Count)));
        Check.True(after.Items.All(row=>row.Template==template&&row.Location==(petSupplies?7:0)&&row.Slot>=(petSupplies?216:65)&&row.Slot<=(petSupplies?271:120)
            &&row.Detail.IsEmpty&&row.Raw119.Length==119&&LocalItemRules.OrdinaryNew(row)));
        Check.True(f.Account.Selected!.Gameplay.SpecialAssets.Items.IsEmpty);
    }
    private static Task Grants()
    {
        OrdinaryGrant(Parse(Text()),13);OrdinaryGrant(Parse(Text(type:"feed"),920102),13);
        return Task.CompletedTask;
    }
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        uint[] ids=[24,25,26,2683241];var index=provider.ReadIndex("stackable",1024*1024);
        var gifts=new LocalPvfGiftBoxCatalog(provider);gifts.Prepare(ids);
        var items=new LocalPvfItemTemplates(provider);items.RegisterGiftTemplates(gifts.Templates.Values);items.Prepare(ids);
        foreach(uint id in ids)
        {
            string path=index.Entries[id],text=provider.ReadText(path,1024*1024),hash=provider.Probe(path).Sha256;
            var expected=LocalPvfGiftItemTemplates.Parse(id,false,text,hash);var template=items.Get(id);
            Check.True(template is not null,"Pet ordinary source did not reach prepared item templates: "+id);
            Check.Equal(expected,template!);Check.True(gifts.Templates.ContainsKey(id));
            Check.Equal(LocalItemKind.Stackable,template!.Kind);Check.True(template.PvfGiftItem);
            Check.Equal((byte)1,template.MinimumLevel);Check.Equal(uint.MaxValue,template.StackLimit);
            Check.True(template.ResourceExpiration is null&&template.RelativeLifetimeSeconds==0&&!template.DailyDeletion&&template.WeeklyDeletionDay is null);
            Check.Equal(id is 24 or 25 or 26,template.PetConsumable);OrdinaryGrant(template,id==24?1000u:id==25?3u:1u,id is 24 or 25 or 26);
        }
        return Task.CompletedTask;
    }
}
