using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class Level100CapsuleResourceTests
{
    private const uint CapsuleId=490016725;
    private const string Hash="0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF";
    private const string Original="[name]\n`Synthetic DPL capsule`\n[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[trade]`\n[minimum level]\n1\n[maximum level]\n85\n[stackable type]\n`[etc]` 0\n[stack limit]\n1\n[action type]\n`[jumping lv]`\n[/action type]\n[increase status type]\n`[levelUpByTable]` 1 85 100\n[/increase status type]\n[action usable place]\n`[seria room]`\n[/action usable place]\n[expiration date]\n`2030-11-30 06:00:00`\n[display exp up result level]\n1\n[display new area ui]\n0\n";
    private static string Derived=>Original.Replace("[maximum level]\n85","[maximum level]\n99",StringComparison.Ordinal)
        .Replace("[levelUpByTable]` 1 85 100","[levelUpByTable]` 1 99 100",StringComparison.Ordinal)+"[price]\n1\n[value]\n1\n[cool time]\n1000\n";

    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Level100 capsule resources bind native193 original85 and derived99 ranges and reject action scene and unknown rules",Definitions);
        yield return("Level100 capsule bounded gift dependency preparation exposes a frozen intact capsule without unrelated archive roots",Dependencies);
        yield return("Level capsule family freezes target85 95 96 100 professions purchase costs and relative deadlines",FamilyDefinitions);
        yield return("Client110 capsule catalog prepares parameterized targets and validates native metadata",Client110Definitions);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Level capsule actual PVF all19 exposes18 definitions retains scene8 restriction and rejects malformed action",ActualFamily);
    }

    private static Task Definitions()
    {
        foreach(var row in new[]{(Text:Original,Maximum:(byte)85,Cooldown:0u),(Text:Derived,Maximum:(byte)99,Cooldown:1000u)})
        {
            var template=LocalPvfGiftItemTemplates.Parse(CapsuleId,false,row.Text,Hash);
            var parsed=LocalLevel100CapsuleResources.Parse(template,row.Text);
            Check.True(parsed.UnsupportedReason is null);Check.True(ReferenceEquals(template,parsed.Template));
            Check.Equal(193u,parsed.NativeAction);Check.Equal((byte)100,parsed.TargetLevel);Check.Equal(row.Maximum,parsed.MaximumLevel);
            Check.Equal(row.Cooldown,parsed.CooldownMilliseconds);Check.True(parsed.UsablePlaces.SequenceEqual(new[]{"seria room"}));
            Check.True(parsed.Template.PvfGiftItem);Check.Equal(LocalItemKind.Stackable,parsed.Template.Kind);
            Check.Equal((byte)1,parsed.Template.MinimumLevel);Check.Equal(1u,parsed.Template.StackLimit);
            Check.Equal(1922220000L,parsed.Template.ResourceExpiration!.Value);Check.Equal(Hash,parsed.Template.ResourceHash);
        }
        var valid=LocalPvfGiftItemTemplates.Parse(CapsuleId,false,Original,Hash);
        foreach(string invalid in new[]{
            Original.Replace("[jumping lv]","[level up ticket]",StringComparison.Ordinal),
            Original.Replace("[maximum level]\n85","[maximum level]\n99",StringComparison.Ordinal),
            Original.Replace("[maximum level]\n85","[maximum level]\n100",StringComparison.Ordinal),
            Original.Replace("[levelUpByTable]` 1 85 100","[levelUpByTable]` 1 85 85",StringComparison.Ordinal),
            Original.Replace("[levelUpByTable]` 1 85 100","[levelUpByTable]` 2 85 100",StringComparison.Ordinal),
            Original.Replace("[seria room]","[village]",StringComparison.Ordinal),
            Original.Replace("[minimum level]\n1","[minimum level]\n0",StringComparison.Ordinal),
            Original+"[maximum level]\n99\n"})
            Check.Throws<InvalidDataException>(()=>LocalLevel100CapsuleResources.Parse(valid,invalid));
        Check.Equal(490021617u,LocalLevel100CapsuleResources.Parse(valid with {TemplateId=490021617},Original).Template.TemplateId);
        Check.Throws<InvalidDataException>(()=>LocalLevel100CapsuleResources.Parse(valid with {PvfGiftItem=false},Original));
        var unknown=LocalLevel100CapsuleResources.Parse(valid,Original+"[unverified growth permission]\n1\n");
        Check.True(unknown.UnsupportedReason is not null,"Unknown capsule rule must remain unavailable to the owner");
        return Task.CompletedTask;
    }

    private static Task FamilyDefinitions()
    {
        foreach(var row in new (uint Id,byte Minimum,byte Maximum,byte TableMinimum,byte Target,string Jobs)[]{
            (490704508,1,17,1,85,"`[all]`"),(490704541,85,94,85,95,"`[all]`"),
            (490708220,50,95,1,96,"`[at gunner]`"),(490021617,1,85,1,100,"`[all]`")})
        {
            string text=Original.Replace("[minimum level]\n1","[minimum level]\n"+row.Minimum,StringComparison.Ordinal)
                .Replace("[maximum level]\n85","[maximum level]\n"+row.Maximum,StringComparison.Ordinal)
                .Replace("[levelUpByTable]` 1 85 100",$"[levelUpByTable]` {row.TableMinimum} {row.Maximum} {row.Target}",StringComparison.Ordinal)
                .Replace("`[all]`",row.Jobs,StringComparison.Ordinal)
                .Replace("[expiration date]\n`2030-11-30 06:00:00`\n","[usable period]\n15\n",StringComparison.Ordinal)
                +"[need material]\n490705400 2\n[/need material]\n[daily purchase limit]\n`account` 2\n"
                +"[item category]\n`event`\n[/item category]\n[impossible contents]\n`ban redeemitem` `hardcore mode`\n[/impossible contents]\n[cooltime group]\n0\n";
            var template=LocalPvfGiftItemTemplates.Parse(row.Id,false,text,Hash);var parsed=LocalLevel100CapsuleResources.Parse(template,text);
            Check.True(parsed.UnsupportedReason is null);Check.Equal(row.Target,parsed.TargetLevel);Check.Equal(row.Maximum,parsed.MaximumLevel);
            var restricted=LocalLevel100CapsuleResources.Parse(template,text.Replace("[seria room]`","[seria room]` `[dont use assult]`",StringComparison.Ordinal));
            Check.True(restricted.ForbidScene8);Check.True(restricted.UsablePlaces.SequenceEqual(new[]{"seria room"}));Check.True(!parsed.ForbidScene8);
            Check.Equal(row.Minimum,parsed.Template.MinimumLevel);Check.Equal(1296000u,parsed.Template.RelativeLifetimeSeconds);
            Check.True(parsed.Template.ResourceExpiration is null);Check.Equal(0u,parsed.CooldownGroup!.Value);
            Check.Equal(row.Id==490708220?(ushort)(1<<5):ushort.MaxValue,parsed.Template.UsableJobs);
            Check.Throws<InvalidDataException>(()=>LocalLevel100CapsuleResources.Parse(template with {RelativeLifetimeSeconds=86400},text));
            foreach(string bad in new[]{text.Replace("[seria room]`","[seria room]` `[unknown place]`",StringComparison.Ordinal),
                text.Replace("[/action type]","[action type]",StringComparison.Ordinal),
                text.Replace("[/increase status type]\n","",StringComparison.Ordinal),
                text.Replace("`event`","`disible limit dungeon`",StringComparison.Ordinal),
                text.Replace("490705400 2","490705400 0",StringComparison.Ordinal),
                text.Replace("`account` 2","`account` 0",StringComparison.Ordinal)})
                Check.Throws<InvalidDataException>(()=>LocalLevel100CapsuleResources.Parse(template,bad));
        }
        const uint unknownId=9_200_001;
        var unknownResources=new CommerceResourceTexts(new Dictionary<string,string>
            {{"stackable/unknown.stk",Original+"[unverified growth reward]\n100\n"}},
            new Dictionary<string,IReadOnlyDictionary<long,string>>{{"stackable",new Dictionary<long,string>{{unknownId,"stackable/unknown.stk"}}},
                {"equipment",new Dictionary<long,string>()}});
        var unknown=new LocalPvfGiftBoxCatalog(unknownResources);unknown.Prepare([unknownId]);
        Check.True(unknown.Templates.ContainsKey(unknownId));Check.True(unknown.GetLevelCapsule(unknownId) is null);
        Check.True(unknown.UnavailableReasons.ContainsKey(unknownId));
        return Task.CompletedTask;
    }

    private static Task Client110Definitions()
    {
        const uint to110=10337228, tableOnlyMaximum=490027237, to100=490711777;
        string target110=Original.Replace("[minimum level]\n1","[minimum level]\n100",StringComparison.Ordinal)
            .Replace("[maximum level]\n85","[maximum level]\n109",StringComparison.Ordinal)
            .Replace("[jumping lv]`","[jumping lv]` 110",StringComparison.Ordinal)
            .Replace("[levelUpByTable]` 1 85 100","[levelUpByTable]` 100 109 110",StringComparison.Ordinal)
            +"[icon marks]\n`item/IconMark.img` 34\n[/icon marks]\n";
        string implicitMaximum=target110.Replace("[maximum level]\n109\n","",StringComparison.Ordinal);
        string purchase=Derived+"[need material]\n490711733 100\n[/need material]\n[purchase limit]\n`account` `accumulate` 1\n[/purchase limit]\n";
        var scripts=new Dictionary<long,string>{{to110,target110},{tableOnlyMaximum,implicitMaximum},{to100,purchase},
            {9001,target110.Replace("[jumping lv]` 110","[jumping lv]` 109",StringComparison.Ordinal)},
            {9002,target110.Replace("[/icon marks]\n","",StringComparison.Ordinal)},
            {9003,purchase.Replace("`accumulate` 1","`accumulate` 0",StringComparison.Ordinal)},
            {9004,target110+"[unusable after login safe mode]\n"}};
        var index=scripts.Keys.ToDictionary(id=>id,id=>$"stackable/{id}.stk");
        var texts=scripts.ToDictionary(pair=>index[pair.Key],pair=>pair.Value);
        var indices=new Dictionary<string,IReadOnlyDictionary<long,string>>{{"stackable",index},{"equipment",new Dictionary<long,string>()}};
        var catalog=new LocalPvfGiftBoxCatalog(new CommerceResourceTexts(texts,indices,ResourceBudgetPolicy.Client110));
        catalog.Prepare(scripts.Keys.Select(id=>(uint)id));

        var explicitRange=catalog.GetLevelCapsule(to110)??throw new InvalidDataException("Parameterized capsule was not prepared");
        Check.Equal((byte)100,explicitRange.Template.MinimumLevel);
        Check.Equal((byte)109,explicitRange.MaximumLevel);
        Check.Equal((byte)110,explicitRange.TargetLevel);
        Check.Equal((byte)109,catalog.GetLevelCapsule(tableOnlyMaximum)!.MaximumLevel);
        Check.Equal((byte)100,catalog.GetLevelCapsule(to100)!.TargetLevel);
        foreach(uint rejected in new uint[]{9001,9002,9003,9004})
        {
            Check.True(catalog.GetLevelCapsule(rejected) is null);
            Check.True(catalog.UnavailableReasons.ContainsKey(rejected));
        }

        var legacy=new LocalPvfGiftBoxCatalog(new CommerceResourceTexts(texts,indices));
        legacy.Prepare([to110]);
        Check.True(legacy.GetLevelCapsule(to110) is null);
        return Task.CompletedTask;
    }

    private static Task ActualFamily()
    {
        using var effective=EffectiveConfiguration.Load(Program.Root);using var provider=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath);
        var expected=new (uint Id,byte Minimum,byte Maximum,byte Target,ushort Jobs)[]{
            (490016725,1,99,100,ushort.MaxValue),(490017807,80,95,96,ushort.MaxValue),(490021617,1,85,100,ushort.MaxValue),
            (490704508,1,17,85,ushort.MaxValue),(490704541,85,94,95,ushort.MaxValue),(490705505,1,85,95,ushort.MaxValue),
            (490705633,1,85,95,ushort.MaxValue),(490707237,1,20,95,ushort.MaxValue),(490017380,1,85,100,ushort.MaxValue),
            (490020132,80,95,96,ushort.MaxValue),(490022571,80,95,96,ushort.MaxValue),(490023260,80,95,96,ushort.MaxValue),
            (490708220,50,95,96,1<<5),(490709666,1,20,95,ushort.MaxValue),
            (490708329,50,95,96,1<<12),(490708748,50,95,96,1<<13),(490708886,50,95,96,1<<15),(490708927,50,95,96,(1<<9)|(1<<10))};
        uint[] blocked=[10314785];
        var roots=expected.Select(r=>r.Id).Concat(blocked).ToArray();var catalog=new LocalPvfGiftBoxCatalog(provider);catalog.Prepare(roots);
        Check.Equal(18,catalog.LevelCapsules.Count);Check.Equal(1,catalog.UnavailableReasons.Count);
        foreach(var row in expected)
        {
            var parsed=catalog.GetLevelCapsule(row.Id)??throw new InvalidDataException("Verified level capsule did not prepare: "+row.Id);
            Check.True(parsed.UnsupportedReason is null);Check.Equal(row.Target,parsed.TargetLevel);Check.Equal(row.Minimum,parsed.Template.MinimumLevel);
            Check.Equal(row.Maximum,parsed.MaximumLevel);Check.Equal(row.Jobs,parsed.Template.UsableJobs);
            Check.Equal(row.Id is 490708329 or 490708748 or 490708886 or 490708927,parsed.ForbidScene8);
            Check.Equal(0u,parsed.CooldownMilliseconds);Check.True(parsed.CooldownGroup is null);
            Check.True(parsed.UsablePlaces.SequenceEqual(new[]{"seria room"}));Check.True(parsed.Template.PvfGiftItem);
        }
        foreach(uint id in blocked){Check.True(catalog.GetLevelCapsule(id) is null);Check.True(catalog.UnavailableReasons.ContainsKey(id));}
        Check.True(ReferenceEquals(catalog.GetLevelCapsule(CapsuleId),catalog.Level100Capsule));
        Check.Equal(3,catalog.LevelCapsules.Values.Count(d=>d.Template.RelativeLifetimeSeconds==1296000));
        Check.Equal(14,catalog.LevelCapsules.Values.Count(d=>d.Template.ResourceExpiration is not null));
        Check.True(catalog.GetLevelCapsule(490021617)!.Template.ResourceExpiration is null);
        return Task.CompletedTask;
    }

    private static Task Dependencies()
    {
        const uint boxId=4_900_001,unrelatedId=4_900_002;
        string box="[usable job]\n`[all]`\n[/usable job]\n[minimum level]\n1\n[stackable type]\n`[booster]` 0\n[stack limit]\n100\n[attach type]\n`[trade]`\n[booster info]\n[etc]\n1 490016725 10000 1\n[/etc]\n[/booster info]\n";
        foreach(string text in new[]{Original,Derived})
        {
            var texts=new Dictionary<string,string>{{"stackable/box.stk",box},{"stackable/capsule.stk",text},
                {"stackable/unrelated.stk","[invalid unopened resource]\n"}};
            var index=new Dictionary<long,string>{{boxId,"stackable/box.stk"},{CapsuleId,"stackable/capsule.stk"},{unrelatedId,"stackable/unrelated.stk"}};
            var resources=new CommerceResourceTexts(texts,new Dictionary<string,IReadOnlyDictionary<long,string>>
                {{"stackable",index},{"equipment",new Dictionary<long,string>()}});
            var catalog=new LocalPvfGiftBoxCatalog(resources);catalog.Prepare([boxId]);
            var capsule=catalog.Level100Capsule??throw new InvalidOperationException("Gift dependency did not expose its capsule definition");
            Check.True(capsule.UnsupportedReason is null);Check.Equal(text==Original?(byte)85:(byte)99,capsule.MaximumLevel);
            Check.Equal(2,catalog.Templates.Count);Check.True(!catalog.Templates.ContainsKey(unrelatedId));
            Check.Equal(0,catalog.UnavailableReasons.Count);Check.Equal(0,catalog.Tickets.Count);
            var definition=catalog.Get(boxId)!;var reward=definition.RandomPools.Single().Entries.Single().Reward;
            Check.Equal(CapsuleId,reward.TemplateId);Check.Equal(1u,reward.Count);Check.True(reward.UnavailableReason is null);
            Check.True(ReferenceEquals(capsule.Template,reward.Template));
            catalog.Prepare([boxId,CapsuleId]);Check.True(ReferenceEquals(capsule,catalog.Level100Capsule));
            Check.Equal(2,catalog.Templates.Count);Check.Equal(1,catalog.Definitions.Count());
        }
        return Task.CompletedTask;
    }
}
