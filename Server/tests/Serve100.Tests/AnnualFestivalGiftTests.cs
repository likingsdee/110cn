using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Host;

namespace Serve100.Tests;

internal static class AnnualFestivalGiftTests
{
    private static readonly DateTimeOffset Now=DateTimeOffset.Parse("2026-11-11T12:00:00+08:00");
    private const string Common="[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n";
    private const string Deadline="[expiration date]\n`2030-09-02 06:00:00`\n";
    private const string Models="[avatar type select]\n7 0 0 1000 0 0 0 30 0 0 2000 0 0 0 0 0 0 4000 0 0 0 0 0 0 4400 0 0 2 `[M socket]` `[M socket]`\n[/avatar type select]\n";
    internal const string LotteryPresentation="[lottery ani type]\n4\n[lottery ani info]\n28 8 `UI/Event/PackageAniBooster/PackageBox/00_newyear_box.ani` `UI/Event/PackageAniBooster/PackageBox/01_start_newyear_A.ani` `UI/Event/PackageAniBooster/PackageBox/01_start_newyear_B.ani` `UI/Event/PackageAniBooster/PackageBox/02_loop_newyear_A.ani` `UI/Event/PackageAniBooster/PackageBox/02_loop_newyear_B.ani`\n[/lottery ani info]\n[lottery jackpot]\n820102\n[/lottery jackpot]\n[booster message show item]\n820102\n[/booster message show item]\n[confirm to use item]\n`Opened %s and received %s`\n";
    private static string Hash(string text)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    private static LocalItemTemplate Template(uint id,string text)=>LocalPvfGiftItemTemplates.Parse(id,false,text,Hash(text));

    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Annual festival intact fixed package preserves nested boxes trade facts expiry and incomplete reward refusal",IntactPackage);
        yield return("Annual festival forge8 and amplification9 tickets acquire intact without executing their effect",Tickets);
        yield return("Annual festival skin base and slotted models preserve their distinct complete avatar details",SkinModels);
        yield return("Annual festival lottery presentation preserves the complete pool and rejects unsupported presentation rules",Lottery);
        yield return("Annual festival permanent character skin-storage tokens retain their own source expiry and ordinary core",SkinStorage);
        yield return("Annual festival permanent background exchange source retains its full ordinary acquisition contract",()=>ExchangeActions(true));
        yield return("Annual festival aura-emblem exchange source retains its full ordinary acquisition contract",()=>ExchangeActions(false));
        yield return("Annual festival epic-design first-purchase reward acquires intact transformation metadata",EpicDesign);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Actual 2021 spring May and summer gift sources prepare every complete reward and detail",Actual);
        yield return("Actual 2021 May background and autumn aura-emblem exchange sources preserve complete acquisition",ActualExchangeActions);
    }
    private static Task EpicDesign()
    {
        string source=Common+"[attach type]\n`[account]`\n[stackable type]\n`[etc]` 0\n"+Deadline
            +"[item period change amalgamation copy]\n[action type]\n`[equipment item period change]` 1001 2001 1002 2002\n[/action type]\n"
            +"[stackable action limit indexes]\n1001 1 1002 1\n[/stackable action limit indexes]\n[maintain socket stat]\n[hide booster info]\n1\n";
        var template=Template(820501,source);
        Check.Equal(LocalItemKind.Stackable,template.Kind);Check.True(template.PvfGiftItem);
        var grant=LocalGiftBoxRules.Grant(template,1,Now);
        Check.Equal(119,grant.Raw119.Length);Check.Equal(template.ResourceExpiration!.Value,grant.Attributes.ExpiresAt!.Value);
        foreach(string invalid in new[]{source.Replace("[maintain socket stat]\n","[maintain socket stat]\n1\n"),
            source.Replace("1001 2001 1002 2002","1001 2001 1002"),source.Replace("1001 1 1002 1","1001 1 9999 1"),
            source.Replace("[item period change amalgamation copy]\n","[item period change amalgamation copy]\n1\n"),
            source.Replace("`[etc]` 0","`[etc]` 1"),source.Replace("[hide booster info]\n1","[hide booster info]\n2")})
            Check.Throws<InvalidDataException>(()=>Template(820501,invalid));
        return Task.CompletedTask;
    }
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var gifts=new LocalPvfGiftBoxCatalog(resources);
        gifts.Prepare(new uint[]{490708020,490708021,490708666,490709151,490709152,490709585}
            .Concat(Enumerable.Range(490708001,10).Select(id=>(uint)id)).Append(490708019u)
            .Concat(Enumerable.Range(490708660,6).Select(id=>(uint)id)).Append(490709188u)
            .Concat(Enumerable.Range(490709642,10).Select(id=>(uint)id)).Append(490709629u));
        VerifyComplete(gifts);
        return Task.CompletedTask;
    }
    private static Task ActualExchangeActions()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var index=resources.ReadCommerceIndex("stackable").Entries;
        foreach(uint id in new uint[]{490708649,490709660})
        {
            string path=index[id],text=resources.ReadCommerceText(path),hash=resources.Probe(path).Sha256;
            var template=LocalPvfGiftItemTemplates.Parse(id,false,text,hash,shopProductSource:true);
            var grant=LocalGiftBoxRules.Grant(template,1,Now);
            Check.Equal(hash,template.ResourceHash);Check.Equal((ushort)65,template.FirstBagSlot);Check.True(template.PvfGiftItem);
            Check.Equal(template.ResourceExpiration,grant.Attributes.ExpiresAt);Check.Equal(119,grant.Raw119.Length);Check.True(grant.Detail.IsDefaultOrEmpty);
        }
        return Task.CompletedTask;
    }
    internal static void VerifyComplete(LocalPvfGiftBoxCatalog gifts)
    {
        foreach(var (id,count) in new (uint,int)[]{(490708020,12),(490708021,13),(490708666,12),(490709151,10),(490709152,10)})
        {
            var definition=gifts.Get(id);Check.True(definition is not null,gifts.UnavailableReasons.GetValueOrDefault(id)??"Annual root is absent");
            Check.Equal((ushort)510,definition!.RequestOpcode);Check.Equal(count,definition.Categories.Single().Rewards.Length);
            Check.Equal(id,definition.Template.TemplateId);Check.True(definition.Template.CashPackage);
        }
        foreach(var definition in gifts.Definitions)
        {
            foreach(var category in definition.Categories)
                if(category.Rewards.IsEmpty)
                {
                    // Spring's weapon-avatar selector contains empty native job/color placeholders.
                    Check.Equal(490707981u,definition.Template.TemplateId);
                    Check.Equal("Gift selection category has no supported reward syntax",category.UnavailableReason);
                }
                else Check.True(category.UnavailableReason is null,$"Box {definition.Template.TemplateId}: {category.UnavailableReason}");
            foreach(var pool in definition.RandomPools)
                Check.True(pool.UnavailableReason is null,$"Box {definition.Template.TemplateId}: {pool.UnavailableReason}");
            var rewards=definition.Categories.SelectMany(category=>category.Rewards)
                .Concat(definition.RandomPools.SelectMany(pool=>pool.Entries).Where(entry=>entry.Weight>0).Select(entry=>entry.Reward))
                .Concat(definition.Usage?.AccumulatedRewards.SelectMany(reward=>reward.Rewards)??[]);
            foreach(var reward in rewards)
            {
                Check.True(reward.UnavailableReason is null,$"Box {definition.Template.TemplateId} reward {reward.TemplateId}: {reward.UnavailableReason}");
                Check.True(reward.Template is not null||reward.SpecialProduct is not null||reward.Wallet is not null,$"Incomplete reward {reward.TemplateId}");
            }
        }
        foreach(var template in gifts.Templates.Values)
        {
            var grant=LocalGiftBoxRules.Grant(template,1,Now,123);Check.Equal(119,grant.Raw119.Length);
            Check.Equal(template,grant.Template);Check.Equal((int)(grant.Attributes.ExpiresAt??0),BinaryPrimitives.ReadInt32LittleEndian(grant.Raw119.AsSpan(56,4)));
        }
        foreach(var product in gifts.SpecialProducts)
        {
            byte ability=product.Abilities.Keys.FirstOrDefault();
            var grant=LocalGiftSpecialRewards.Create(product,ability,Now,123);Check.Equal(153,grant.Core153.Length);
            Check.Equal(product.Template,grant.Template);
            if(product.Template.Kind==LocalSpecialItemKind.Avatar)
            {
                Check.True(grant.Avatar is not null);Check.Equal(product.Template.InitialAvatarSocketCount==0?0:30,grant.Avatar!.Sockets.Length);
            }
            else if(product.Template.Kind==LocalSpecialItemKind.Pet)Check.True(grant.Pet is not null);
            else Check.True(grant.Artifact is not null);
        }
    }

    private static Task IntactPackage()
    {
        string sourceText=Common+Deadline+"[stackable type]\n`[usable cera package]` 0\n[attach type]\n`[account]`\n[package data]\n820101 1 820102 3\n[/package data]\n";
        string nestedText=Common+Deadline+"[stackable type]\n`[booster selection]` 0\n[attach type]\n`[account]`\n";
        string materialText=Common+Deadline+"[stackable type]\n`[material]` 0\n[trade limit]\n1 `[account]`\n[stack limit]\n1000\n";
        var source=Template(820100,sourceText);var nested=Template(820101,nestedText);var material=Template(820102,materialText);
        LocalGiftBoxDefinition Parse(bool incomplete=false)=>LocalPvfGiftBoxCatalog.Parse(source,sourceText,(id,count,reason)=>
            new(id,count,id==820101?nested:incomplete?null:material,reason??(incomplete&&id==820102?"unsupported special detail":null)));
        var character=new LocalCharacter(1,0,"GIFT",0,100,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,source.ResourceHash);
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character,0);
        var grant=LocalGiftBoxRules.Grant(source,1,Now);
        var row=new LocalItemAsset(Guid.NewGuid(),source,1,0,65,grant.Attributes,grant.Raw119,[]);
        var before=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,character.Id,character.Revision,[]){Items=[row]};
        var after=LocalGiftBoxRules.Plan(account,before,65,[],Parse(),Now);
        Check.Equal((ushort)510,Parse().RequestOpcode);Check.Equal(2,after.Rewards.Length);
        Check.Equal(nested,after.Assets.Items.Single(item=>item.Template.TemplateId==820101).Template);
        var paid=after.Assets.Items.Single(item=>item.Template.TemplateId==820102);
        Check.Equal(3u,paid.Count);Check.True(paid.Template.AccountAfterFirstTrade);Check.True(LocalItemRules.OrdinaryNew(paid));
        Check.Equal(nested.ResourceExpiration,after.Assets.Items.Single(item=>item.Template.TemplateId==820101).Attributes.ExpiresAt);
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Plan(account,before,65,[],Parse(true),Now));
        Check.True(LocalItemRules.Same(row,before.Items.Single()));
        Check.Throws<InvalidDataException>(()=>Template(820102,materialText+"[seal count]\n2\n"));
        return Task.CompletedTask;
    }

    private static Task Tickets()
    {
        string Basis(string field,string value)=>Common+Deadline+"[stackable type]\n`[etc]` 1\n[trade limit]\n1 `[account]`\n[stack limit]\n1000\n["+field+"]\n"+value+"\n[action usable place]\n`[village]` `[seria room]`\n[/action usable place]\n";
        foreach(var (field,value) in new[]{("equipment separate reinforcement ticket","8 100 `fixed` -1"),("equipment amplify reinforcement ticket","9 100 `fixed` -1")})
        {
            string text=Basis(field,value);var template=Template(820103,text);var grant=LocalGiftBoxRules.Grant(template,2,Now);
            Check.Equal(Hash(text),template.ResourceHash);Check.Equal(2u,grant.Count);Check.Equal((ushort)65,template.FirstBagSlot);
            Check.True(template.AccountAfterFirstTrade);Check.Equal(119,grant.Raw119.Length);Check.Equal((byte)0,grant.Attributes.Reinforcement);
            Check.Equal((byte)0,grant.Attributes.Forge);Check.Equal((byte)0,grant.Attributes.AmplificationType);
            Check.Equal(template.ResourceExpiration,grant.Attributes.ExpiresAt);
            foreach(string invalid in new[]{value.Replace("100","101"),value.Replace("`fixed`","`random`"),value.Replace("-1","0")})
                Check.Throws<InvalidDataException>(()=>Template(820103,Basis(field,invalid)));
            Check.Throws<InvalidDataException>(()=>Template(820103,text+"[equipment reinforcement ticket]\n12 100 `fixed` -1\n"));
        }
        Check.Throws<InvalidDataException>(()=>Template(820103,Basis("equipment separate reinforcement ticket","9 100 `fixed` -1")));
        return Task.CompletedTask;
    }

    private static Task SkinModels()
    {
        string text=Common+"[equipment type]\n`[skin avatar]` 0\n[attach type]\n`[trade]`\n[avatar emblem socket num]\n2\n"+Models;
        var plain=LocalPvfGiftSpecialResources.Parse(820104,text,Hash(text),3);
        var slotted=LocalPvfGiftSpecialResources.Parse(820104,text,Hash(text),4);
        Check.Equal((ushort)8,plain.Template.WornSlot);Check.Equal((byte)0,plain.Template.InitialAvatarSocketCount);
        Check.Equal((byte)2,slotted.Template.InitialAvatarSocketCount);Check.Equal((ushort)0xFFEF,slotted.Template.InitialAvatarSocketType);
        var baseGrant=LocalGiftSpecialRewards.Create(plain,0,Now,123);var socketGrant=LocalGiftSpecialRewards.Create(slotted,0,Now,123);
        Check.Equal(0,baseGrant.Avatar!.Sockets.Length);Check.Equal(30,socketGrant.Avatar!.Sockets.Length);
        Check.Bytes(Convert.FromHexString("EFFFFFFFFFFFEFFFFFFFFFFF000000000000000000000000000000000000"),socketGrant.Avatar.Sockets.ToArray());
        Check.Equal(153,socketGrant.Core153.Length);Check.Equal((byte)0,socketGrant.Attributes.Binding);
        Check.Throws<InvalidDataException>(()=>LocalPvfGiftSpecialResources.Parse(820104,text.Replace("\n2\n","\n3\n"),Hash(text),3));
        Check.Throws<InvalidDataException>(()=>LocalPvfGiftSpecialResources.Parse(820104,text.Replace("[M socket]","[unknown socket]"),Hash(text),3));
        return Task.CompletedTask;
    }

    private static Task Lottery()
    {
        string source=Common+Deadline+"[stackable type]\n`[booster]` 0\n[booster info]\n[etc]\n1 820101 700 1 820102 300 2\n[/etc]\n[/booster info]\n";
        var template=Template(820105,source);
        LocalGiftBoxDefinition Parse(string suffix)=>LocalPvfGiftBoxCatalog.Parse(template,source+suffix,(id,count,reason)=>new(id,count,Template(id,Common+"[stackable type]\n`[material]` 0\n"),reason));
        var parsed=Parse(LotteryPresentation);Check.True(parsed.RandomUse);Check.Equal(2,parsed.RandomPools.Single().Entries.Length);
        Check.Equal(700UL,parsed.RandomPools.Single().Entries[0].Weight);Check.Equal(2u,parsed.RandomPools.Single().Entries[1].Reward.Count);
        foreach(string invalid in new[]{LotteryPresentation.Replace("[lottery ani type]\n4","[lottery ani type]\n5"),
            LotteryPresentation.Replace("820102\n[/lottery jackpot]","999999\n[/lottery jackpot]"),
            LotteryPresentation.Replace("[/lottery ani info]\n",""),LotteryPresentation+"[lottery ani type]\n4\n",
            LotteryPresentation+"[unverified reward rule]\n1\n"})
            Check.Throws<InvalidDataException>(()=>Parse(invalid));
        return Task.CompletedTask;
    }

    private static Task SkinStorage()
    {
        string text=Common+Deadline+"[stackable type]\n`[waste]` 0\n[attach type]\n`[account]`\n[weight]\n1\n[action type]\n`[add skin storage]` 400000035\n[/action type]\n[action target]\n`[character]`\n[action usable place]\n`[village]`\n[/action usable place]\n[action expiration info]\n`[unlimit]`\n";
        var template=Template(820106,text);var grant=LocalGiftBoxRules.Grant(template,1,Now);
        Check.Equal((ushort)65,template.FirstBagSlot);Check.True(template.PvfGiftItem);
        Check.Equal(template.ResourceExpiration,grant.Attributes.ExpiresAt);Check.Equal(Hash(text),template.ResourceHash);
        Check.Equal(119,grant.Raw119.Length);Check.True(grant.Detail.IsDefaultOrEmpty);
        foreach(string invalid in new[]{text.Replace("[unlimit]","[period]"),text.Replace("[character]","[account]"),
            text.Replace("400000035","-1"),text.Replace("400000035","400000035 1"),
            text.Replace("[/action type]\n",""),text+"[action expiration info]\n`[unlimit]`\n",
            text+"[unverified instance field]\n1\n"})
            Check.Throws<InvalidDataException>(()=>Template(820106,invalid));
        return Task.CompletedTask;
    }

    private static Task ExchangeActions(bool visualBackground)
    {
        string background=Common+Deadline+"[attach type]\n`[account]`\n[stackable type]\n`[waste]` 0\n[action type]\n`[change bg select character]` 1 3\n[/action type]\n[action expiration info]\n`[unlimit]`\n[item category]\n`event`\n[/item category]\n[action usable place]\n`[village]`\n[/action usable place]\n[need material]\n820109 20\n[/need material]\n[purchase limit]\n`account` `accumulate` 1\n[/purchase limit]\n";
        string emblem=Common+Deadline+"[attach type]\n`[account]`\n[stackable type]\n`[etc]` 1\n[cool time]\n1000\n[action type]\n`[emblem move]`\n[/action type]\n[action usable place]\n`[seria room]` `[village]` `[dont use assult]`\n[/action usable place]\n[need material]\n820109 150\n[/need material]\n[daily purchase limit]\n`account` 2\n";
        foreach(string source in visualBackground?new[]{background}:new[]{emblem})
        {
            var template=Template(820107,source);var grant=LocalGiftBoxRules.Grant(template,1,Now);
            Check.True(template.PvfGiftItem);Check.Equal((ushort)65,template.FirstBagSlot);Check.Equal(Hash(source),template.ResourceHash);
            Check.Equal(template.ResourceExpiration,grant.Attributes.ExpiresAt);Check.Equal(119,grant.Raw119.Length);Check.True(grant.Detail.IsDefaultOrEmpty);
            Check.Throws<InvalidDataException>(()=>Template(820107,source.Replace("[/action type]\n","")));
            Check.Throws<InvalidDataException>(()=>Template(820107,source+"[unverified special detail]\n1\n"));
            Check.Throws<InvalidDataException>(()=>Template(820107,source.Replace("[account]","[trade]")));
        }
        foreach(string invalid in new[]{background.Replace("`[unlimit]`","`[period]` 30"),background.Replace("`[change bg select character]` 1 3","`[change bg select character]` 2 3"),
            background+"[action target]\n`[account]`\n",emblem.Replace("`[emblem move]`","`[emblem move]` 1"),emblem.Replace("[cool time]\n1000","[cool time]\n1001"),
            emblem.Replace("`[etc]` 1","`[etc]` 0")})
            Check.Throws<InvalidDataException>(()=>Template(820107,invalid));
        return Task.CompletedTask;
    }
}
