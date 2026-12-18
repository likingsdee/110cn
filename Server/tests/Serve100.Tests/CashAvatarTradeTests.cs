using MySqlConnector;
using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class CashAvatarTradeTests
{
    internal const uint Commodity=780301,TemplateId=830301;
    private const string Rows="[avatar]\n780301 830301 3 0 0 -1\n[/avatar]\n";
    internal static string Definition(string attach="avatar trade")=>
        "[equipment type]\n`[hat avatar]` 0\n[attach type]\n`["+attach+"]`\n"
        +"[usable job]\n`[swordman]`\n[/usable job]\n[minimum level]\n1\n"
        +"[avatar type select]\n7 0 0 3 0 0 0\n30 0 0 5 0 0 0\n0 0 0 7 0 0 0\n0 0 0 9 0 0 2 `[A socket]` `[A socket]`\n[/avatar type select]\n"
        +"[avatar select ability]\n0 `[MAGICAL_ATTACK]` `+` 45 2 `[HP MAX]` `+` 280\n[/avatar select ability]\n";
    internal static string Hash(string text)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    internal static LocalCashAvatarCatalog Catalog(string? definition=null,string rows=Rows)
    {
        string text=definition??Definition();
        return LocalCashAvatarCatalog.Parse(rows,new Dictionary<uint,(string Definition,string Hash)>{{TemplateId,(text,Hash(text))}},"");
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Cash avatar-trade MySQL permanent acquisition preserves complete unsealed source identity selected ability rollback replay and reconnect",CommerceIntegrationTests.CashAvatarTradeStorage);
        yield return("Cash avatar vouchers TCP64 and MySQL atomic rollback, stale owner, replay and cold reconnect",()=>CommerceIntegrationTests.CashAvatarVoucherStorage());
        yield return("Cash avatar timed 490708102 vouchers TCP64 and MySQL atomic rollback stale owner replay cold reconnect",()=>CommerceIntegrationTests.CashAvatarVoucherStorage(490708102));
        yield return("Cash avatar event 490708554 vouchers TCP64 and MySQL atomic rollback replay remaining count and final removal",()=>CommerceIntegrationTests.CashAvatarVoucherStorage(490708554));
        yield return("Cash avatar ordinary 7day voucher TCP64 MySQL rollback replay expiry and reconnect",()=>CommerceIntegrationTests.CashAvatarVoucherStorage(2681588));
        yield return("Cash avatar advanced 30day voucher TCP64 MySQL rollback replay expiry and reconnect",()=>CommerceIntegrationTests.CashAvatarVoucherStorage(2681592));
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Cash avatar-trade permanent resource keeps native attach1 template qualification and rejects unrelated bindings",Resources);
        yield return("Cash avatar compact PVF price models preserve the selected full CERA quote",CompactPriceModels);
        yield return("Cash avatar voucher native C64 vector and period exchange grammar",NativePurchaseFlag);
        yield return("Cash avatar vouchers qualify exact sources and product models, aggregate real stacks and never fall back to CERA",CashAvatarVoucherTests.Rules);
        yield return("Cash avatar native repeated ability blocks replace prior tables and identical shared cases accept while conflicting and malformed cases refuse",RepeatedAbilityCase);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Actual all4711 avatar-trade permanent SKUs resolve their complete PVF prices jobs and selected abilities",Actual);
        yield return("Actual PVF cash avatar vouchers and advanced and rare permanent offers",CashAvatarVoucherTests.Actual);
    }
    private static Task Resources()
    {
        var character=new LocalCharacter(1,0,"AVATARTRADE",0,1,0,0,new CommerceIntegrationTests.Characters().Get(0)!.Stats,38,0,0,0,0,0,"");
        foreach(string attach in new[]{"trade","avatar trade"})
        {
            string text=Definition(attach);var catalog=Catalog(text);Check.Equal(1,catalog.Prepare());
            var offer=catalog.Resolve(character,Commodity,0,2,3);Check.Equal(7u,offer.Cera);
            Check.Equal(LocalPvfSpecialTemplates.Parse(TemplateId,text,Hash(text)),offer.Template);
            // The resource owns avatar-trade qualification. Attach1 is not a sealed/bound core flag.
            var special=LocalPvfGiftSpecialResources.Parse(TemplateId,text,Hash(text),model:3);Check.Equal((byte)1,special.AttachType);
            var grant=LocalCashAvatarRules.Grant(offer,1234567);Check.Equal(153,grant.Core153.Length);
            Check.Equal((byte)0,grant.Attributes.Binding);Check.Equal((byte)0,grant.Core153[13]);Check.True(grant.Attributes.ExpiresAt is null);
            Check.Equal(0u,BinaryPrimitives.ReadUInt32LittleEndian(grant.Core153.AsSpan(56,4)));Check.Equal((ushort)2,grant.Attributes.Durability);
            Check.Equal((ushort)2,BinaryPrimitives.ReadUInt16LittleEndian(grant.Core153.AsSpan(11,2)));
            Check.Throws<InvalidDataException>(()=>catalog.Resolve(character,Commodity,0,1,3));
            Check.Throws<InvalidDataException>(()=>catalog.Resolve(character with {Job=1},Commodity,0,2,3));
            Check.Throws<InvalidDataException>(()=>catalog.Resolve(character,Commodity,1,2,3));
            foreach(byte model in new byte[]{0,1,2,4})Check.Throws<InvalidDataException>(()=>catalog.Resolve(character,Commodity,0,2,model));
        }
        foreach(string attach in new[]{"free","account","sealing","sealing trade","trade delete","avatar trade unknown"})
        {
            var rejected=Catalog(Definition(attach));Check.Equal(0,rejected.Prepare());
            Check.Throws<InvalidDataException>(()=>rejected.Resolve(character,Commodity,0,2,3));
        }
        foreach(string invalid in new[]{Definition()+"[attach type]\n`[trade]`\n",
            Definition().Replace("0 0 0 7 0 0 0","7 0 0 7 0 0 0",StringComparison.Ordinal),
            Definition().Replace("0 0 0 7 0 0 0","0 1 0 7 0 0 0",StringComparison.Ordinal),
            Definition().Replace("0 0 0 7 0 0 0","0 0 0 7 0 0 2 `[A socket]` `[A socket]`",StringComparison.Ordinal)})
            Check.Equal(0,Catalog(invalid).Prepare());
        foreach(string policy in new[]{"[buy restrict item]\n1 780301 101 1 1\n[/buy restrict item]\n",
            "[discount list]\n780301 50\n[/discount list]\n","[buy only cera point]\n830301\n[/buy only cera point]\n"})
            Check.Equal(0,Catalog(rows:Rows+policy).Prepare());
        return Task.CompletedTask;
    }
    private static Task RepeatedAbilityCase()
    {
        string text=Definition();int start=text.IndexOf("[avatar select ability]",StringComparison.Ordinal);
        string basis=text[..start],shared="[ability case]\n450\n0 `[HP MAX]` `+` 280 2 `[MP MAX]` `+` 280\n[/ability case]\n"
            +"[ability case]\n451\n1 `[HP MAX]` `+` 100\n[/ability case]\n";
        var character=new LocalCharacter(1,0,"REPEATEDCASE",0,1,0,0,new CommerceIntegrationTests.Characters().Get(0)!.Stats,38,0,0,0,0,0,"");
        LocalCashAvatarCatalog Parse(string definition)=>LocalCashAvatarCatalog.Parse(Rows,
            new Dictionary<uint,(string Definition,string Hash)>{{TemplateId,(definition,Hash(definition))}},shared);
        foreach(string declarations in new[]{"[ability case index]\n450\n","[ability case index]\n450\n[ability case index]\n450\n"})
        {
            var catalog=Parse(basis+declarations);Check.Equal(1,catalog.Prepare());
            foreach(byte ability in new byte[]{0,2})Check.Equal(ability,catalog.Resolve(character,Commodity,0,ability,3).AbilityId);
            Check.Throws<InvalidDataException>(()=>catalog.Resolve(character,Commodity,0,1,3));
        }
        foreach(string invalid in new[]{"[ability case index]\n450\n[ability case index]\n451\n",
            "[ability case index]\n450\n[ability case index]\n\n","[ability case index]\n450 450\n",
            "[ability case index]\n999\n[ability case index]\n999\n",
            "[ability case index]\n450\n[avatar select ability]\n0 `[HP MAX]` `+` 280\n[/avatar select ability]\n"})
        {
            var catalog=Parse(basis+invalid);Check.Equal(0,catalog.Prepare());
            Check.Throws<InvalidDataException>(()=>catalog.Resolve(character,Commodity,0,0,3));
        }
        string earlier="[avatar select ability]\n0 `[HP MAX]` `+` 280 2 `[MP MAX]` `+` 280\n[/avatar select ability]\n";
        string later="[avatar select ability]\n7 `[HP MAX]` `+` 100\n[/avatar select ability]\n";
        var replaced=Parse(basis+earlier+later);Check.Equal(1,replaced.Prepare());
        Check.Equal((byte)7,replaced.Resolve(character,Commodity,0,7,3).AbilityId);
        foreach(byte discarded in new byte[]{0,2})Check.Throws<InvalidDataException>(()=>replaced.Resolve(character,Commodity,0,discarded,3));
        Check.Equal(1,Parse(basis+earlier+earlier).Prepare());
        Check.Equal(0,Parse(basis+"[avatar select ability]\n\n[/avatar select ability]\n"+later).Prepare());
        Check.Equal(0,Parse(basis+earlier.Replace("`+`","`unknown`",StringComparison.Ordinal)+later).Prepare());
        string complete="[avatar select ability]\n0 `[HP MAX]` `+` 280 2 `[MP MAX]` `+` 280";
        var nativeNone=Parse(basis+complete+" 3\n");Check.Equal(1,nativeNone.Prepare());
        foreach(byte id in new byte[]{0,2,3})Check.Equal(id,nativeNone.Resolve(character,Commodity,0,id,3).AbilityId);
        Check.Equal((ushort)3,BinaryPrimitives.ReadUInt16LittleEndian(LocalCashAvatarRules.Grant(nativeNone.Resolve(character,Commodity,0,3,3),1234567).Core153.AsSpan(11,2)));
        foreach(string invalid in new[]{complete+" 3\n[/avatar select ability]\n",complete+" 3 4\n",complete+" 2\n",complete+" 255\n",
            "[avatar select ability]\n3\n",complete+" `unknown` 3\n",complete+" 3\n[name2]\n`after table`\n"})
            Check.Equal(0,Parse(basis+invalid).Prepare());
        var repeatedMinimum=Parse(basis+"[minimum level]\n1\n"+earlier);Check.Equal(1,repeatedMinimum.Prepare());
        Check.Equal((byte)1,repeatedMinimum.Resolve(character,Commodity,0,0,3).Template.MinimumLevel);
        foreach(string level in new[]{"2","","0","256","1 1","invalid"})
            Check.Equal(0,Parse(basis+"[minimum level]\n"+level+"\n"+earlier).Prepare());
        // GiftResourceScript trims the field: a complete final skill's level has no trailing whitespace.
        // Native05342DF1/05342E5B reads both skill integers before inserting the selected ID.
        foreach(string table in new[]{"3 `[SKILL_LEVEL]` `[swordman]` 5 1",
            "0 `[HP MAX]` `+` 400 3 `[SKILL_LEVEL]` `[swordman]` 5 1",
            "0 `[SKILL_LEVEL]` `[common]` 175 1 3 `[SKILL_LEVEL]` `[swordman]` 5 1"})
        {
            var finalSkill=Parse(basis+"[avatar select ability]\n"+table+"\n[/avatar select ability]\n[effect part set index]\n130\n");
            Check.Equal(1,finalSkill.Prepare());var offer=finalSkill.Resolve(character,Commodity,0,3,3);
            Check.Equal((ushort)3,BinaryPrimitives.ReadUInt16LittleEndian(LocalCashAvatarRules.Grant(offer,1234567).Core153.AsSpan(11,2)));
            Check.Throws<InvalidDataException>(()=>finalSkill.Resolve(character with {Job=1},Commodity,0,3,3));
        }
        foreach(string invalid in new[]{"3 `[SKILL_LEVEL]` `[swordman]` 5","3 `[SKILL_LEVEL]` `[swordman]` 5 1 2",
            "3 `[SKILL_LEVEL]` `[swordman]` 5 1 unknown","3 `[HP MAX]` `+` 400 1"})
            Check.Equal(0,Parse(basis+"[avatar select ability]\n"+invalid+"\n[/avatar select ability]\n").Prepare());
        return Task.CompletedTask;
    }
    private static Task CompactPriceModels()
    {
        const string models="7 0 0 3 0 0 0 30 0 0 5 0 0 0 0 0 0 7 0 0 0 0 0 0 9 0 0 2 `[A socket]` `[A socket]`";
        string text=Regex.Replace(Definition(),"(?<=\\[avatar type select\\]\\n)[\\s\\S]+?(?=\\n\\[/avatar type select\\])",models);
        var character=new LocalCharacter(1,0,"COMPACTMODEL",0,1,0,0,new CommerceIntegrationTests.Characters().Get(0)!.Stats,38,0,0,0,0,0,"");
        var offer=Catalog(text).Resolve(character,Commodity,0,2,3);
        Check.Equal(7u,offer.Cera);
        Check.Equal(0u,offer.Template.RelativeLifetimeSeconds);
        foreach(string invalid in new[]{models+" 0 0 0 1",models.Replace("0 0 0 7 0 0 0","0 0 0 7 0 0 0 `[A socket]`",StringComparison.Ordinal)})
            Check.Equal(0,Catalog(text.Replace(models,invalid,StringComparison.Ordinal)).Prepare());
        return Task.CompletedTask;
    }
    private static Task NativePurchaseFlag()
    {
        byte[] body=Convert.FromHexString("000001000102039F4F03000000000000000000");
        var row=LocalCommercePackets.ReadCashSelections(body).Single();
        Check.Equal(216991u,row.Commodity);Check.Equal((byte)1,row.AvatarFlag);
        Check.Equal((byte)2,row.AbilityId);Check.Equal((byte)3,row.PurchaseModel);
        Check.Equal(0u,row.CouponTemplate);Check.Equal((ushort)0,row.CouponSlot);
        foreach(byte model in new byte[]{1,2})
        {
            var period=body.ToArray();period[6]=model;
            Check.Equal(model,LocalCommercePackets.ReadCashSelections(period).Single().PurchaseModel);
        }
        foreach(var change in new (int Offset,byte Value)[]{(0,1),(1,1),(3,1),(4,2),(5,255),(6,0),(6,4),(11,1),(12,1),(17,65)})
        {
            byte[] wrong=body.ToArray();wrong[change.Offset]=change.Value;
            Check.Throws<ProtocolException>(()=>LocalCommercePackets.ReadCashSelections(wrong));
        }
        Check.Throws<ProtocolException>(()=>LocalCommercePackets.ReadCashSelections(body[..^1]));
        Check.Throws<ProtocolException>(()=>LocalCommercePackets.ReadCashSelections([..body,0]));
        body[3]=1;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(13),2681593);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(17),65);
        Check.Throws<ProtocolException>(()=>LocalCommercePackets.ReadCashSelections(body));
        return Task.CompletedTask;
    }
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        var definitions=new Dictionary<uint,(string Definition,string Hash)>();
        var expected=new List<(uint Commodity,uint Template,uint Cera,byte Job,byte Ability)>();LocalCashAvatarCatalog catalog;
        ImmutableDictionary<byte,ushort> repeatedAbilities=ImmutableDictionary<byte,ushort>.Empty;
        var repeatedInline=new HashSet<uint>();var differingInline=new HashSet<uint>();
        var repeatedMinimum=new HashSet<uint>();
        uint[] tailTemplates=[2688214,2688215,2688216,2688217];var tailSkus=new List<(uint Sku,uint Template,byte Model)>();
        using(var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath))
        {
            var resources=new CommerceResourceTexts(provider);string cerashop=resources.Text("etc/(r)cerashop.etc"),abilityData=resources.Text("skill/abilitydatas.dat");
            var cases=LocalCashAvatarCatalog.ParseAbilityCases(abilityData);
            string avatars=CommerceResourceTexts.Block(cerashop,"avatar");
            var rows=Regex.Matches(avatars,@"\G\s*(\d+)\s+(\d+)\s+(-?\d+)\s+(-?\d+)\s+(-?\d+)\s+(-?\d+)",RegexOptions.CultureInvariant);
            Check.True(rows.Count>38000);Check.True(string.IsNullOrWhiteSpace(avatars[(rows[^1].Index+rows[^1].Length)..]));
            foreach(Match row in rows)
                if(uint.TryParse(row.Groups[2].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint id)&&tailTemplates.Contains(id))
                    tailSkus.Add((uint.Parse(row.Groups[1].Value,CultureInfo.InvariantCulture),id,byte.Parse(row.Groups[3].Value,CultureInfo.InvariantCulture)));
            foreach(Match row in rows)
            {
                if(row.Groups[3].Value!="3"||row.Groups[4].Value is not ("0" or "1")||row.Groups[5].Value!="0"||row.Groups[6].Value!="-1")continue;
                uint id=uint.Parse(row.Groups[2].Value,CultureInfo.InvariantCulture);
                if(!definitions.TryGetValue(id,out var source))
                {
                    string path=resources.Resolve("equipment",id);source=(resources.Text(path),resources.Hash(path));definitions.Add(id,source);
                }
                if(CommerceResourceTexts.Section(source.Definition,"attach type").Trim()!="`[avatar trade]`")continue;
                var prices=Regex.Matches(CommerceResourceTexts.Block(source.Definition,"avatar type select"),
                    @"\G\s*(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)(?:\s+`\[[^\]]+\]`)*",RegexOptions.CultureInvariant);
                Check.True(prices.Count>=3);var permanent=prices[2];
                foreach(int field in new[]{1,2,3,5,6,7})Check.Equal("0",permanent.Groups[field].Value);
                var template=LocalPvfSpecialTemplates.Parse(id,source.Definition,source.Hash);
                var levels=new GiftResourceScript(source.Definition).Fields.Where(f=>f.Name=="minimum level").ToArray();
                if(levels.Length>1)
                {repeatedMinimum.Add(id);Check.Equal(2,levels.Length);Check.True(levels.All(f=>f.Value=="1"));Check.Equal((byte)1,template.MinimumLevel);}
                var abilities=LocalCashAvatarCatalog.ParseSelectedAbilities(source.Definition,cases);
                var inline=new GiftResourceScript(source.Definition).Fields.Where(f=>f.Name=="avatar select ability").ToArray();
                if(inline.Length>1)
                {
                    repeatedInline.Add(id);if(inline.Select(f=>f.Value).Distinct(StringComparer.Ordinal).Count()>1)differingInline.Add(id);
                    var last=LocalCashAvatarCatalog.ParseSelectedAbilities("[avatar select ability]\n"+inline[^1].Value+"\n[/avatar select ability]\n",cases);
                    Check.True(abilities.OrderBy(x=>x.Key).SequenceEqual(last.OrderBy(x=>x.Key)));
                }
                var choice=(from job in Enumerable.Range(0,16) where (template.UsableJobs&(1<<job))!=0
                    from ability in abilities.OrderBy(a=>a.Key) where (ability.Value&(1<<job))!=0 select (Job:(byte)job,Ability:ability.Key)).First();
                expected.Add((uint.Parse(row.Groups[1].Value,CultureInfo.InvariantCulture),id,
                    uint.Parse(permanent.Groups[4].Value,CultureInfo.InvariantCulture),choice.Job,choice.Ability));
            }
            Check.Equal(4711,expected.Count);Check.Equal(4711,expected.Select(x=>x.Template).Distinct().Count());
            Check.Equal(490,repeatedInline.Count);Check.Equal(45,differingInline.Count);
            Check.Equal(58,repeatedMinimum.Count);
            // Original366100 uses two identical case450 fields plus native intrinsic priest skills.
            string repeated=definitions[408500078].Definition;
            var repeatedFields=new GiftResourceScript(repeated).Fields.Where(f=>f.Name=="ability case index").ToArray();
            Check.Equal(2,repeatedFields.Length);Check.True(repeatedFields.All(f=>f.Value=="450"));
            Check.Equal("`[priest]` 1 1 `[priest]` 51 1",Regex.Replace(CommerceResourceTexts.Block(repeated,"skill levelup").Trim(),@"\s+"," "));
            repeatedAbilities=LocalCashAvatarCatalog.ParseSelectedAbilities(repeated,cases);Check.True(repeatedAbilities.OrderBy(x=>x.Key).SequenceEqual(cases[450].OrderBy(x=>x.Key)));
            Check.True(rows.Cast<Match>().Any(row=>row.Groups[1].Value=="366100"&&row.Groups[2].Value=="408500078"
                &&row.Groups[3].Value=="3"&&row.Groups[4].Value=="1"&&row.Groups[5].Value=="0"&&row.Groups[6].Value=="-1"));
            // Reuse each actual text/hash once for the complete catalog; no second PVF preparation pass.
            catalog=LocalCashAvatarCatalog.Parse(cerashop,definitions,abilityData,resources.Text("etc/chn_coupon.etc"),resources.Text("etc/chn_cerashop_multibonus.etc"));
            Check.Equal(38365,catalog.Prepare());
        }
        var character=new LocalCharacter(1,0,"ACTUALAVATARTRADE",0,100,0,0,new CommerceIntegrationTests.Characters().Get(0)!.Stats,38,0,0,0,0,0,"");
        foreach(var row in expected)
        {
            var offer=catalog.Resolve(character with {Job=row.Job},row.Commodity,0,row.Ability,3);
            Check.Equal(row.Template,offer.Template.TemplateId);Check.Equal(row.Cera,offer.Cera);Check.Equal(definitions[row.Template].Hash,offer.Template.ResourceHash);
            Check.Equal(LocalSpecialItemKind.Avatar,offer.Template.Kind);Check.True(offer.Template.RelativeLifetimeSeconds==0&&offer.Template.ResourceExpiration is null&&!offer.Template.InitialSealed);
            var grant=LocalCashAvatarRules.Grant(offer,1234567);Check.Equal((byte)0,grant.Core153[13]);Check.True(grant.Attributes.ExpiresAt is null);
            Check.Equal((ushort)row.Ability,grant.Attributes.Durability);Check.Equal(row.Template,BinaryPrimitives.ReadUInt32LittleEndian(grant.Core153.AsSpan(2,4)));
        }
        foreach(var row in repeatedAbilities.Where(a=>(a.Value&(1<<4))!=0))
        {
            var offer=catalog.Resolve(character with {Job=4},366100,0,row.Key,3);Check.Equal(408500078u,offer.Template.TemplateId);Check.Equal(6000u,offer.Cera);
            Check.Equal(definitions[408500078].Hash,offer.Template.ResourceHash);var grant=LocalCashAvatarRules.Grant(offer,1234567);
            Check.Equal((ushort)row.Key,BinaryPrimitives.ReadUInt16LittleEndian(grant.Core153.AsSpan(11,2)));
        }
        Check.True(repeatedAbilities.Any(a=>(a.Value&(1<<4))!=0));
        Check.Throws<InvalidDataException>(()=>catalog.Resolve(character,366100,0,0,3));
        Check.Equal(12,tailSkus.Count);Check.True(tailSkus.Select(x=>x.Sku).Order().SequenceEqual(Enumerable.Range(295516,12).Select(x=>(uint)x)));
        foreach(var row in tailSkus)
        {
            var source=definitions[row.Template];var template=LocalPvfSpecialTemplates.Parse(row.Template,source.Definition,source.Hash);
            var fields=new GiftResourceScript(source.Definition).Fields.Where(f=>f.Name=="avatar select ability").ToArray();Check.Equal(1,fields.Length);
            Check.Equal(source.Definition.Replace("\r","").Length,fields[0].End);Check.True(Regex.IsMatch(fields[0].Value,@"\s3$",RegexOptions.CultureInvariant));
            var options=LocalCashAvatarCatalog.ParseSelectedAbilities(source.Definition,ImmutableDictionary<uint,ImmutableDictionary<byte,ushort>>.Empty);
            Check.True(options.Keys.Order().SequenceEqual(new byte[]{0,1,2,3}));Check.Equal(ushort.MaxValue,options[3]);
            foreach(byte job in Enumerable.Range(0,16).Where(job=>(template.UsableJobs&(1<<job))!=0).Select(job=>(byte)job))
                foreach(byte id in options.Keys)
                {
                    var offer=catalog.Resolve(character with {Job=job},row.Sku,0,id,row.Model);
                    Check.Equal(row.Model switch {1=>450u,2=>990u,_=>2970u},offer.Cera);Check.Equal(source.Hash,offer.Template.ResourceHash);
                    var grant=LocalCashAvatarRules.Grant(offer,new DateTimeOffset(2026,10,17,0,0,0,TimeSpan.Zero),1234567);
                    Check.Equal((ushort)id,BinaryPrimitives.ReadUInt16LittleEndian(grant.Core153.AsSpan(11,2)));
                }
        }
        File.WriteAllText(Path.Combine(Program.Work,"cash-avatar-trade-coverage.json"),System.Text.Json.JsonSerializer.Serialize(new
            {Source="ActualResource.ReadOnlyPVF",Count=expected.Count,Commodities=expected.Select(x=>x.Commodity),RepeatedCaseSku=366100,
                RepeatedInlineTemplates=repeatedInline.Order(),DifferingInlineTemplates=differingInline.Order(),
                RepeatedInlineSkus=expected.Where(x=>repeatedInline.Contains(x.Template)).Select(x=>x.Commodity).Distinct().Order(),
                RepeatedMinimumTemplates=repeatedMinimum.Order(),DefaultNoneTailSkus=tailSkus.Select(x=>x.Sku).Distinct().Order(),ClientUI="NOT_OBSERVED"}));
        return Task.CompletedTask;
    }
}

internal static partial class CommerceIntegrationTests
{
    internal static async Task CashAvatarTradeStorage()
    {
        await using var path=await CommerceTestDatabase.CreateAsync();await Seed(path);
        var store=await path.OpenStoreAsync();var avatars=CashAvatarTradeTests.Catalog();Check.Equal(1,avatars.Prepare());LocalSpecialAsset committed;
        LocalCashBuyCommand Buy(ushort sequence)=>new(sequence,CashAvatarTradeTests.Commodity)
            {Selections=[new(CashAvatarTradeTests.Commodity,0,2,3)]};
        GameSession Create(MySqlStateStore storage)=>new(8,new LocalCommerceExecutor(storage,CommerceTests.FixtureCatalog(),new Items(),new LocalEntryExecutor(storage,new Characters()),avatars));
        await using(var owner=Create(store))
        {
            await Enter(owner);var before=await store.ReadAssetsAsync(Account(owner),default);string facts=CashCartFacts(path);
            Sql(path,"CREATE TRIGGER reject_avatar_trade BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='avatar trade rollback'");
            var failed=await Run(owner,Buy(2130));Check.Equal(LocalCommerceStatus.PersistenceFailure,failed.Result);Check.Equal(facts,CashCartFacts(path));
            Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(Account(owner),default)));Check.True(Account(owner).Selected!.Gameplay.SpecialAssets.Items.IsEmpty);
            Sql(path,"DROP TRIGGER reject_avatar_trade");var bought=await Run(owner,Buy(2130));Check.Equal(LocalCommerceStatus.CashBought,bought.Result);Check.Equal(43L,bought.Assets!.Cera);
            committed=bought.Account.Selected!.Gameplay.SpecialAssets.Items.Single();
            Check.Equal(CashAvatarTradeTests.TemplateId,committed.Template.TemplateId);Check.Equal(CashAvatarTradeTests.Hash(CashAvatarTradeTests.Definition()),committed.Template.ResourceHash);
            var detail=committed.Avatar??throw new InvalidDataException("Purchased avatar-trade source omitted its native detail");
            Check.True(committed.InstanceId!=Guid.Empty&&detail.DetailId!=Guid.Empty&&committed.InstanceId!=detail.DetailId);
            Check.Equal((byte)1,committed.Location);Check.Equal((ushort)0,committed.Slot);Check.Equal((ushort)2,committed.Attributes.Durability);
            Check.Equal((byte)0,committed.Attributes.Binding);Check.Equal((byte)0,committed.Core153[13]);Check.True(committed.Attributes.ExpiresAt is null);
            byte[] core=new byte[153];BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(2),CashAvatarTradeTests.TemplateId);
            BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(6),committed.Attributes.QualitySeed);core[11]=2;Check.Bytes(core,committed.Core153.ToArray());
            Check.True(detail.Sockets.IsEmpty&&detail.Colors.IsEmpty);facts=CashCartFacts(path);
            Check.Equal(LocalCommerceStatus.Replayed,(await Run(owner,Buy(2130))).Result);Check.Equal(facts,CashCartFacts(path));
            Check.True(LocalSpecialAssetsRules.Same(committed,Account(owner).Selected!.Gameplay.SpecialAssets.Items.Single()));
            await owner.SubmitAsync(new LocalExitCommand(0));
        }
        var reopened=(await path.RestartStoreAsync());await reopened.InitializeLocalEntryAsync(default);await using var restored=Create(reopened);await Enter(restored);
        Check.Equal(43L,(await reopened.ReadAssetsAsync(Account(restored),default)).Cera);
        Check.True(LocalSpecialAssetsRules.Same(committed,Account(restored).Selected!.Gameplay.SpecialAssets.Items.Single()));
    }
}
