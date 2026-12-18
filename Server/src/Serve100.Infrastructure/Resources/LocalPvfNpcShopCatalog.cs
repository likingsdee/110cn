using System.Globalization;
using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;


namespace Serve100.Infrastructure.Resources;

// Network context fields are resolved by the
// handler; this owner receives explicit NPC and shop template identities.
internal sealed class LocalPvfNpcShopCatalog(CommerceResourceTexts resources)
{
    public sealed record Offer(long ItemId, long UnitPrice, bool Equipment);

    // Caller has already validated role, shop ownership and the parsed job item list.
    public Offer ReadProduct(long item)
    {
        if(item is <=0 or >uint.MaxValue)throw new InvalidDataException("Invalid NPC product identity");
        string? path = resources.TryResolve("equipment", item);
        bool equipment = path != null;
        path ??= resources.Resolve("stackable", item);
        string definition = resources.Text(path);
        if(equipment&&(item is 490016725 or 490016727))
            throw new InvalidDataException("Seria DPL products require their original stackable resource");
        return new(item, GoldPrice(definition,(uint)item), equipment);
    }

    internal static long GoldPrice(string definition,uint item=0)
    {
        // A positive price alone must not bypass an exchange/limited-item rule.
        bool dpl=item is 490016725 or 490016727;
        if(dpl)
        {
            var script=new GiftResourceScript(definition);
            if(script.Section("price")!="1"||(script.Section("expiration date") is not ("" or "`2030-11-30 06:00:00`")))
                throw new InvalidDataException("Seria DPL purchase requires its one-gold price and frozen 2030 expiration");
        }
        ValidatePurchaseRules(definition,false,dpl);
        long price = OneInteger(CommerceResourceTexts.Section(definition, "price"));
        if (price is <= 0 or > uint.MaxValue)
            throw new InvalidDataException("Item has no supported positive ordinary gold price");
        return price;
    }

    internal static LocalNpcOffer DungeonOffer(uint item,string definition,bool equipment)
    {
        ValidatePurchaseRules(definition,true);
        string costs=CommerceResourceTexts.Section(definition,"need material").Trim();
        if(costs.Length==0)return new(item,checked((uint)GoldPrice(definition)),equipment);
        if(equipment)throw new InvalidDataException("Dungeon material equipment purchase is unsupported");
        string[] tokens=costs.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        if(tokens.Length is not (2 or 4) || tokens.Any(t=>!uint.TryParse(t,NumberStyles.None,CultureInfo.InvariantCulture,out uint value) || value==0))
            throw new InvalidDataException("Dungeon shop material cost must contain one or two positive template/count pairs");
        var materials=tokens.Chunk(2).Select(pair=>new LocalNpcMaterialCost(uint.Parse(pair[0],CultureInfo.InvariantCulture),uint.Parse(pair[1],CultureInfo.InvariantCulture))).ToImmutableArray();
        if(materials.Select(m=>m.TemplateId).Distinct().Count()!=materials.Length || materials.Any(m=>m.TemplateId==item))
            throw new InvalidDataException("Dungeon shop material cost identities are unsupported");
        // This is the matched Delilah product, outside the native event-cost
        // modifier list. Other material products need their own price evidence.
        if(item!=2600655 || materials.Length!=1 || materials[0]!=new LocalNpcMaterialCost(3037,20))
            throw new InvalidDataException("Dungeon material product has no matched native cost evidence");
        string priceText=CommerceResourceTexts.Section(definition,"price").Trim();
        long price=priceText.Length==0?0:OneInteger(priceText);
        if(price>uint.MaxValue)throw new InvalidDataException("Dungeon shop gold price is outside native range");
        return new(item,(uint)price,false){Materials=materials};
    }
    private static void ValidatePurchaseRules(string definition,bool materials,bool seriaDpl=false)
    {
        foreach (Match tag in Tags(definition))
        {
            string key = tag.Groups[1].Value.ToLowerInvariant();
            if(materials && key=="need material")continue;
            if(seriaDpl&&key=="expiration date")continue;
            // Deletion calendars belong to the full grant template. The matched
            // Oculus offers already freeze their weekly calendar separately;
            // rejecting it as a price rule would erase all eight potion offers.
            if (Regex.IsMatch(key, @"purchase|buy|currency|cash|cera|exchange|need material|trade price|coin price|price type|price unit|limit count|sell limit|one a day|usable period|expiration date"))
                throw new InvalidDataException("Special-currency or limited item purchase is not supported");
        }
    }

    public static HashSet<long> ParseProducts(string script, int job,uint? textureTab=null,bool isClient110=false)
    {
        script=CompleteNativeEofSellInfo(script.Replace("\r\n","\n"));
        // Closed grammar: hidden exchange, limits and event conditions cannot
        // disappear merely because their item IDs are also plain integers.
        string[] allowed = isClient110
            ? ["npc", "type", "sell info", "use category", "tab", "category entry", "id", "item list", "message",
                "show inventory item on itemshop","show account common inventory item on itemshop","hide tab list",
                "npc role name","not check npc area","material account inventory type"]
            : ["npc", "type", "sell info", "use category", "tab", "category entry", "id", "item list", "message",
                "show inventory item on itemshop","show account common inventory item on itemshop","hide tab list"];
        foreach (Match tag in Tags(script))
            if (!allowed.Contains(tag.Groups[1].Value, StringComparer.OrdinalIgnoreCase))
                throw new InvalidDataException($"Shop contains unsupported pricing, currency, limit or activation rules ([{tag.Groups[1].Value}])");
        string type = CommerceResourceTexts.Section(script, "type").Trim();
        if (type is not ("`[weapon shop]`" or "`[equipment shop]`" or "`[etc shop]`"))
            throw new InvalidDataException("Shop is not an ordinary gold shop");
        var sections=Regex.Matches(script,@"(?ims)^\[sell info\]\s*(.*?)^\[/sell info\]");
        if(sections.Count==0)throw new InvalidDataException("Shop sell list is missing");
        // Raid lobby shops use two independent flat tabs. Their hide list refers to
        // the original tab index across both blocks, just as it does within one block.
        if(sections.Count>1&&sections.Any(section=>!Regex.IsMatch(section.Groups[1].Value,
            @"\A\s*\[tab\]\s*`[^`\r\n]+`\s*\[item list\]\s*(?:-?\d+\s+)+\[/item list\]\s*\[/tab\]\s*\z",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant)))
            throw new InvalidDataException("Multiple shop sell-info blocks must each contain one complete static item tab");
        var sourceFields=new GiftResourceScript(script).Fields;
        // Reject broken page boundaries before applying hidden indices. A
        // malformed item list inside one job entry still grants no products;
        // it must not close the other complete job pages (actual shop43).
        string[] containers=["sell info","tab"];
        var scopes=new Stack<string>();
        foreach(var field in sourceFields)
        {
            string name=field.Name.ToLowerInvariant();
            if(containers.Contains(name))scopes.Push(name);
            else if(name.StartsWith('/')&&containers.Contains(name[1..])
                &&(scopes.Count==0||scopes.Pop()!=name[1..]))
                throw new InvalidDataException("Shop list scopes are unmatched or crossed");
        }
        if(scopes.Count!=0)throw new InvalidDataException("Shop list scope is incomplete");
        if(sourceFields.Count(field=>field.Name.Equals("sell info",StringComparison.OrdinalIgnoreCase))!=sections.Count
            ||sourceFields.Count(field=>field.Name.Equals("/sell info",StringComparison.OrdinalIgnoreCase))!=sections.Count)
            throw new InvalidDataException("Shop sell list has unmatched boundaries");
        var result = new HashSet<long>();
        // Displayed balances are not payment definitions. Costs come from each
        // product's complete [need material] / [price] acquisition contract.
        foreach(string display in new[]{"show inventory item on itemshop","show account common inventory item on itemshop"})
        {
            string value=CommerceResourceTexts.Section(script,display).Trim();
            if(value.Length!=0&&GiftResourceScript.Integers(value).Any(id=>id==0))
                throw new InvalidDataException("Shop displayed currency list contains an invalid identity");
        }
        const string tabs=@"(?ims)^\[tab\]\s*(.*?)^\[/tab\]";
        var hidden=GiftResourceScript.Integers(CommerceResourceTexts.Section(script,"hide tab list").Trim(),allowEmpty:true).ToHashSet();
        uint sourceIndex=0;
        foreach(Match section in sections)
        {
            string sell=section.Groups[1].Value;
            string outsideTabs=Regex.Replace(sell,tabs,"");
            string inherited=Selector(outsideTabs,"");
            AddBody(outsideTabs,inherited);
            foreach(Match tab in Regex.Matches(sell,tabs))
            {
                // 5B3EBF8 assigns the original map-size key; 2FB9404 compares
                // that zero-based source key before copying/renumbering tabs.
                if(!hidden.Contains(sourceIndex)||textureTab==sourceIndex)AddBody(tab.Groups[1].Value,inherited);
                sourceIndex++;
            }
        }
        if(hidden.Any(index=>index>=sourceIndex))throw new InvalidDataException("Hidden tab index has no source tab");
        if(textureTab is {} selected&&selected>=sourceIndex)throw new InvalidDataException("Texture material tab has no source tab");
        return result;

        string Selector(string body,string inheritedSelector)
        {
            var selectors=Regex.Matches(body,@"(?im)^\[use category\][ \t]*\r?\n([^\r\n]*)")
                .Select(match=>match.Groups[1].Value.Trim()).Distinct(StringComparer.Ordinal).ToArray();
            if(selectors.Length>1)throw new InvalidDataException("Shop contains conflicting category selectors");
            string selected=selectors.FirstOrDefault()??inheritedSelector;
            if(selected is not ("" or "`basic job`" or "`pvp job`" or "`expert job non filter`"))
                throw new InvalidDataException($"Unsupported NPC shop category selector {selected}");
            return selected;
        }

        void AddBody(string body,string inheritedSelector)
        {
            const string categories=@"(?ims)^\[category entry\]\s*(.*?)^\[/category entry\]";
            string flat=Regex.Replace(body,categories,"");
            string selector=Selector(flat,inheritedSelector);
            var entries=Regex.Matches(body,categories);
            bool implicitCategoryUnion=isClient110&&entries.Count!=0&&selector.Length==0;
            if(entries.Count!=0&&!implicitCategoryUnion&&selector is not ("`basic job`" or "`pvp job`" or "`expert job non filter`"))
                throw new InvalidDataException($"NPC shop categories have no supported selector {selector}");
            bool unfiltered=selector=="`expert job non filter`";
            if(unfiltered&&(Regex.Matches(body,@"(?im)^\[category entry\]").Count!=entries.Count
                ||Regex.Matches(body,@"(?im)^\[/category entry\]").Count!=entries.Count
                ||Regex.IsMatch(flat,@"(?im)^\[/?item list\]")))
                throw new InvalidDataException("Unfiltered NPC shop requires complete categorized product lists");
            var categoryIds=new HashSet<long>();
            foreach(Match entry in entries)
            {
                long category=OneInteger(CommerceResourceTexts.Section(entry.Groups[1].Value,"id"));
                // This native selector groups profession materials for display;
                // unlike basic-job pages, it does not filter by combat class.
                if(unfiltered&&(category>byte.MaxValue||!categoryIds.Add(category)))
                    throw new InvalidDataException("Unfiltered NPC shop category identity is invalid or repeated");
                if(unfiltered||implicitCategoryUnion||category==job)AddLists(entry.Groups[1].Value);
            }
            // Basic-job shops can also have unconditioned products, either in
            // flat tabs or next to categorized entries. Never union other jobs.
            if(!unfiltered)AddLists(flat);
        }

        void AddLists(string body)
        {
            foreach (Match list in Regex.Matches(body, @"(?ims)^\[item list\]\s*(.*?)^\[/item list\]"))
                foreach (string token in list.Groups[1].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                {
                    // Native 2FB8BA1/2FB9D60 skip -1; -2 advances only the
                    // display group. Neither marker names a purchasable item.
                    if(token is "-1" or "-2")continue;
                    if (!long.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out long id) || id is <= 0 or > uint.MaxValue)
                        throw new InvalidDataException("Shop item list is not a plain template-ID whitelist");
                    result.Add(id);
                }
        }
    }


    // Native05B3E872/E879 accepts EOF after completed tabs; 05B3EBF8..ED5F
    // has already published their rows. Flat rows need [/sell info] to flush.
    // Keep this narrow shape separate from arbitrary unterminated containers.
    private static string CompleteNativeEofSellInfo(string script)
    {
        if(script.Contains("[/sell info]",StringComparison.OrdinalIgnoreCase) || script.Contains('\r'))return script;
        var fields=new GiftResourceScript(script).Fields;
        var starts=fields.Select((field,index)=>(field,index))
            .Where(row=>row.field.Name.Equals("sell info",StringComparison.OrdinalIgnoreCase)).ToArray();
        if(starts.Length!=1 || fields.Any(field=>field.Name.Equals("/sell info",StringComparison.OrdinalIgnoreCase)))return script;
        var start=starts[0];
        if(start.field.Value.Length!=0)return script;
        var body=fields.Skip(start.index+1).ToArray();
        int insertAt=script.Length;
        if(body.Length>0 && body[^1].Name.Equals("message",StringComparison.OrdinalIgnoreCase))
        {
            if(fields.Count(field=>field.Name.Equals("message",StringComparison.OrdinalIgnoreCase))!=1
                || !Quoted(body[^1].Value))return script;
            insertAt=body[^1].Start;body=body[..^1];
        }
        else if(fields.Any(field=>field.Name.Equals("message",StringComparison.OrdinalIgnoreCase)))return script;
        if(body.Length==0 || body.Length%4!=0)return script;
        for(int at=0;at<body.Length;at+=4)
            if(!body[at].Name.Equals("tab",StringComparison.OrdinalIgnoreCase) || !Quoted(body[at].Value)
                || !body[at+1].Name.Equals("item list",StringComparison.OrdinalIgnoreCase)
                || !body[at+2].Name.Equals("/item list",StringComparison.OrdinalIgnoreCase) || body[at+2].Value.Length!=0
                || !body[at+3].Name.Equals("/tab",StringComparison.OrdinalIgnoreCase) || body[at+3].Value.Length!=0)return script;
        return script.Insert(insertAt,"[/sell info]\n");

        static bool Quoted(string value)=>Regex.IsMatch(value,@"\A`[^`]*`\z",RegexOptions.CultureInvariant);
    }

    private static MatchCollection Tags(string script)
        => Regex.Matches(script, @"(?im)^[ \t]*\[([^/\]\r\n]+)\][ \t\r]*$", RegexOptions.CultureInvariant);

    private static long OneInteger(string value)
        => long.TryParse(value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out long number) ? number
            : throw new InvalidDataException("PVF ordinary shop field must contain exactly one nonnegative integer");
}
