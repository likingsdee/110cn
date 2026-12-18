using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalEquipmentCraftCatalog
{
    private readonly object _enchantGate=new();
    private ImmutableDictionary<uint,LocalEquipmentEnchantDefinition> _enchants=ImmutableDictionary<uint,LocalEquipmentEnchantDefinition>.Empty;
    public LocalEquipmentEnchantDefinition? FindEnchant(uint bead)
    {
        if(_enchants.TryGetValue(bead,out var found))return found;
        // Beads can enter the inventory after startup (mail, drops). Resolve the
        // single missing bead on demand so the frozen catalog still owns the read.
        lock(_enchantGate)
        {
            try{PrepareEnchant([bead]);}
            catch(IOException){return null;}
            return _enchants.GetValueOrDefault(bead);
        }
    }

    private sealed record CachedEnchantBatch(LocalEquipmentEnchantDefinition[] Enchants);

    // Preparation owns PVF access. A card is a dependency of a bead, not a usable bead itself.
    public int PrepareEnchant(IEnumerable<uint> beadIds)
    {
        lock(_enchantGate)
        {
            var pending=new List<(uint Id,string Path)>();
            foreach(uint id in beadIds.Distinct())
            {
                if(_enchants.ContainsKey(id))continue;
                string? path=_resources.TryResolve("stackable",id);if(path is null)continue;
                pending.Add((id,path));
            }
            if(pending.Count==0)return _enchants.Count;
            bool isClient110=_resources.BudgetPolicy.IsClient110;
            CachedEnchantBatch ParsePending()
            {
                var found=new List<LocalEquipmentEnchantDefinition>();
                LocalEquipmentEnchantDefinition? ParseOne((uint Id,string Path) row)
                {
                    var (id,path)=row;
                    string bead=_resources.Text(path);
                    if(!bead.Contains("`[auto enchant]`",StringComparison.Ordinal)
                        &&!bead.Contains("`[enchant waste]`",StringComparison.Ordinal))return null;
                    try
                    {
                        string family=new GiftResourceScript(bead).Section("stackable type");
                        if(family=="`[auto enchant]` 0")
                        {
                            const string tablePath="etc/randomtitleenchant.etc";
                            if(_resources.OptionalText(tablePath) is not {} table)return null;
                            return ParseRandomTitleEnchant(id,bead,_resources.Hash(path),table,_resources.Hash(tablePath),isClient110);
                        }
                        if(family!="`[enchant waste]` 0")return null;
                        uint card=EnchantCardIdentity(bead);
                        string? cardPath=_resources.TryResolve("stackable",card);if(cardPath is null)return null;
                        return ParseEnchant(id,bead,_resources.Hash(path),_resources.Text(cardPath),_resources.Hash(cardPath),isClient110);
                    }
                    catch(InvalidDataException){return null;}
                }
                if(pending.Count>128)
                    ResourcePreparationBatch.Run(pending,ParseOne,def=>{if(def is not null)found.Add(def);});
                else
                    foreach(var row in pending){if(ParseOne(row) is {} def)found.Add(def);}
                return new(found.ToArray());
            }
            var batch=pending.Count>1
                ?_resources.Cached(isClient110?"craft-enchant-batch-v2-110":"craft-enchant-batch-v1",CommerceResourceTexts.KeyHash(pending.Select(row=>row.Id)),ParsePending,replaceCategory:pending.Count>=4096)
                :ParsePending();
            if(batch.Enchants.Length>0)
            {
                var next=_enchants.ToBuilder();
                foreach(var definition in batch.Enchants)
                {
                    if(definition.RandomTitle is not null)PrepareTitleEnchantTargets(definition);
                    next[definition.BeadTemplateId]=definition;
                }
                _enchants=next.ToImmutable();
            }
            return _enchants.Count;
        }
    }

    private static LocalEquipmentEnchantDefinition ParseRandomTitleEnchant(uint id,string bead,string beadHash,string table,string tableHash,bool isClient110=false)
    {
        EnchantRequire(id is >0 and <=int.MaxValue && EnchantHash(beadHash) && EnchantHash(tableHash),"resource identity");
        var script=new GiftResourceScript(bead);
        var allowed=new HashSet<string>(StringComparer.Ordinal)
        {
            "name","explain","flavor text","grade","rarity","usable job","/usable job","minimum level",
            "weight","price","sell price","cool time","icon","icon mark","field image","stackable type","item group name",
            "move wav","string data","/string data","random title enchant","trade limit","attach type","stack limit",
            "expert type","target item id","/target item id","bead limited usable item","/bead limited usable item","expiration date"
        };
        var blocks=new HashSet<string>(StringComparer.Ordinal){"usable job","string data","target item id","bead limited usable item"};
        if(isClient110)
        {
            foreach(string extra in new[]{"icon marks","/icon marks","impossible contents","/impossible contents",
                "bidding start price","daily purchase limit","need material","/need material","purchase limit","/purchase limit",
                "bead fail popup message","booster selection is check same stackable item in inventory","trade only auction",
                "item category","/item category","usable period"})
                allowed.Add(extra);
            foreach(string extraBlock in new[]{"icon marks","impossible contents","need material","purchase limit","item category"})
                blocks.Add(extraBlock);
        }
        for(int i=0;i<script.Fields.Count;i++)
        {
            var field=script.Fields[i];
            if(!isClient110)
            {
                EnchantRequire(allowed.Contains(field.Name),"unsupported random-title bead action or restriction");
                _=script.Section(field.Name); // Keep duplicate assignments invalid, except the existing identical attach policy.
            }
            if(blocks.Contains(field.Name))
                EnchantRequire(i+1<script.Fields.Count && script.Fields[i+1].Name=="/"+field.Name,"unclosed random-title bead block");
            if(!isClient110 && field.Name.StartsWith('/'))
                EnchantRequire(i>0 && script.Fields[i-1].Name==field.Name[1..] && field.Value.Length==0,"unmatched random-title bead block");
        }
        EnchantRequire(script.Section("stackable type")=="`[auto enchant]` 0","random-title bead family");
        string rtMinLevel=script.Section("minimum level").Trim();
        bool rtMinLevelOk=rtMinLevel is "" or "1"
            ||(isClient110 && int.TryParse(rtMinLevel,NumberStyles.None,CultureInfo.InvariantCulture,out int rtParsedMin) && rtParsedMin is >=0 and <=110);
        string rtJobs=script.Section("usable job").Trim();
        EnchantRequire(rtMinLevelOk && (rtJobs=="`[all]`" || (isClient110 && rtJobs.Length>0)),"random-title bead use qualification");
        EnchantRequire(EnchantStrings(script.Section("string data")).SequenceEqual(new[]{"[title name]"}),"random-title equipment type");
        EnchantRequire(ushort.TryParse(script.Section("random title enchant"),NumberStyles.None,CultureInfo.InvariantCulture,out ushort tableId)
            && tableId>0,"random-title table identity");
        var definition=ParseRandomTitleTable(tableId,table,tableHash,isClient110);
        return new(id,0,[0],["[title name]"],RandomTitleItemIds(script.Section("target item id")),
            RandomTitleItemIds(script.Section("bead limited usable item")),beadHash,tableHash){RandomTitle=definition};
    }

    private static LocalRandomTitleEnchantDefinition ParseRandomTitleTable(ushort tableId,string text,string hash,bool isClient110=false)
    {
        text=text.Replace("\r","");var fields=new GiftResourceScript(text).Fields;
        EnchantRequire(fields.Count>0 && string.IsNullOrWhiteSpace(text[..fields[0].Start]),"random-title table grammar");
        LocalRandomTitleEnchantDefinition? result=null;
        for(int i=0;i<fields.Count;)
        {
            if(isClient110 && fields[i].Name!="index")
            {
                i++;
                continue;
            }
            EnchantRequire(fields[i].Name=="index" && i+1<fields.Count && fields[i+1].Name=="/index"
                && fields[i+1].Value.Length==0,"incomplete random-title index");
            string value=fields[i].Value;int split=value.IndexOfAny([' ','\t','\r','\n']);
            i+=2;
            EnchantRequire(ushort.TryParse(split<0?value:value[..split],NumberStyles.None,CultureInfo.InvariantCulture,out ushort index)
                && index>0,"random-title index identity");
            if(index!=tableId)continue;
            EnchantRequire(result is null,"duplicate random-title index");
            var tokens=Regex.Matches(value,@"\G(?:\A|\s+)(?:`([^`\r\n]+)`|([^\s`]+))",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
            int end=tokens.Count==0?0:tokens[^1].Index+tokens[^1].Length;
            EnchantRequire(string.IsNullOrWhiteSpace(value[end..]),"random-title token grammar");
            int at=1;
            int Integer()
            {
                EnchantRequire(at<tokens.Count && tokens[at].Groups[2].Success,"truncated random-title integer");
                EnchantRequire(int.TryParse(tokens[at++].Groups[2].Value,NumberStyles.None,CultureInfo.InvariantCulture,out int number),"random-title integer range");
                return number;
            }
            var options=ImmutableArray.CreateBuilder<LocalRandomTitleEnchantOption>();
            while(at<tokens.Count)
            {
                int option=Integer(),count=Integer(),weight=Integer();
                EnchantRequire(option is >0 and <=ushort.MaxValue && count is >=1 and <=2,"random-title option or effect count");
                var effects=ImmutableArray.CreateBuilder<LocalRandomTitleEnchantEffect>(count);
                for(int effect=0;effect<count;effect++)
                {
                    EnchantRequire(at<tokens.Count && tokens[at].Groups[1].Success,"random-title job token");
                    string job=tokens[at++].Groups[1].Value;
                    effects.Add(new(job,Integer(),Integer()));
                }
                options.Add(new((ushort)option,weight,effects.ToImmutable()));
            }
            result=new(tableId,hash,options.ToImmutable());_=result.TotalWeight;
        }
        return result??throw new InvalidDataException("Equipment enchant PVF: random-title index absent");
    }

    private static ImmutableArray<uint> RandomTitleItemIds(string section)
    {
        var ids=ImmutableArray.CreateBuilder<uint>();
        foreach(string token in section.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries))
        {
            EnchantRequire(uint.TryParse(token,NumberStyles.None,CultureInfo.InvariantCulture,out uint id)
                && id is >0 and <=int.MaxValue && !ids.Contains(id),"random-title target identity");
            ids.Add(id);
        }
        return ids.ToImmutable();
    }

    public static LocalEquipmentEnchantDefinition ParseEnchant(uint id,string bead,string beadHash,string card,string cardHash,bool isClient110=false)
    {
        EnchantRequire(id is >0 and <=int.MaxValue && EnchantHash(beadHash) && EnchantHash(cardHash),"resource identity");
        EnchantRequire(CommerceResourceTexts.Section(bead,"stackable type").Trim()=="`[enchant waste]` 0","bead family");
        // Other level/job policies and additional use actions need their own confirmed command contract.
        string minLevel=CommerceResourceTexts.Section(bead,"minimum level").Trim();
        bool validMinLevel=minLevel is "" or "1"
            || (isClient110 && int.TryParse(minLevel,NumberStyles.None,CultureInfo.InvariantCulture,out int parsedMinLevel) && parsedMinLevel is >=0 and <=110);
        string usableJob=CommerceResourceTexts.Section(bead,"usable job").Trim();
        EnchantRequire(validMinLevel
            && (isClient110 || CommerceResourceTexts.Section(bead,"maximum level").Trim().Length==0)
            && (usableJob=="`[all]`" || (isClient110 && (usableJob.Length==0 || usableJob.Contains('`')))),"bead use qualification");
        var allowedFields=new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "name","explain","flavor text","grade","rarity","usable job","/usable job","minimum level",
            "weight","price","sell price","cool time","icon","icon mark","field image","stackable type","item group name",
            "move wav","monster card id","/monster card id","enchant index","/enchant index","trade limit",
            "attach type","stack limit","expert type","target item id","/target item id",
            "bead limited usable item","/bead limited usable item","expiration date",
            "force show all enchant option","action usable place","/action usable place"
        };
        if(isClient110)
        {
            foreach(string extra in new[]{"icon marks","/icon marks","impossible contents","/impossible contents",
                "bidding start price","daily purchase limit","need material","/need material","purchase limit","/purchase limit",
                "bead fail popup message","booster selection is check same stackable item in inventory","trade only auction",
                "item category","/item category"})
                allowedFields.Add(extra);
        }
        var fields=Regex.Matches(bead,@"(?m)^\[([^\]\r\n]+)\]",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        if(fields.Any(field=>field.Groups[1].Value.Equals("usable period",StringComparison.OrdinalIgnoreCase)))
        {
            string period=new GiftResourceScript(bead).Section("usable period");
            EnchantRequire(period.Length>0,"empty bead relative lifetime");
            // Acquisition owns the instance deadline; enchanting still checks
            // the actual source expiry before consuming it. Reuse its grammar.
            _=LocalPvfGiftItemTemplates.RelativeLifetime(period);
            allowedFields.Add("usable period");
        }
        int priceFields=fields.Count(field=>field.Groups[1].Value.Equals("need material",StringComparison.OrdinalIgnoreCase)
            || field.Groups[1].Value.Equals("/need material",StringComparison.OrdinalIgnoreCase));
        if(priceFields!=0 && !isClient110)
        {
            // The matched Erika shop bead uses this vector for C21 acquisition. C272 consumes the bead alone.
            bool erika=id==10312677 && beadHash.Equals("309AD5D5857A09E95D94ED2B54976DEDED054E6979B026D7DEF255F892BBC6AF",StringComparison.OrdinalIgnoreCase)
                && Regex.IsMatch(bead,@"(?m)^\[need material\][ \t]*\r?\n[ \t]*10159623[ \t]+100[ \t]*\r?\n\[/need material\][ \t]*\r?$",
                    RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
            string? petCost=id switch {10315583=>"10315557 200",490017259 or 490019184=>"490017252 150",_=>null};
            bool petPurchase=petCost is not null && CommerceResourceTexts.Section(bead,"need material").Trim()==petCost
                && CommerceResourceTexts.Section(bead,"purchase limit").Trim()=="`account` `accumulate` 1"
                && !string.IsNullOrWhiteSpace(CommerceResourceTexts.Section(bead,"bead fail popup message"))
                && fields.Count(field=>field.Groups[1].Value.Equals("purchase limit",StringComparison.OrdinalIgnoreCase))==1
                && fields.Count(field=>field.Groups[1].Value.Equals("/purchase limit",StringComparison.OrdinalIgnoreCase))==1
                && fields.Count(field=>field.Groups[1].Value.Equals("bead fail popup message",StringComparison.OrdinalIgnoreCase))==1;
            bool raidPurchase=id==490012565 && EnchantCardIdentity(bead)==490012564
                && CommerceResourceTexts.Section(bead,"need material").Trim()=="10306750 35"
                && CommerceResourceTexts.Section(bead,"purchase limit").Trim()=="`account` `weekly` 3"
                && fields.Count(field=>field.Groups[1].Value=="purchase limit")==1
                && fields.Count(field=>field.Groups[1].Value=="/purchase limit")==1;
            EnchantRequire(priceFields==2 && (erika||petPurchase||raidPurchase),"unrecognized bead purchase cost");
            allowedFields.Add("need material");
            allowedFields.Add("/need material");
            if(petPurchase||raidPurchase)
            {
                allowedFields.Add("purchase limit");allowedFields.Add("/purchase limit");
            }
            if(petPurchase)allowedFields.Add("bead fail popup message");
        }
        if(!isClient110)
        {
            foreach(Match field in fields)
                EnchantRequire(allowedFields.Contains(field.Groups[1].Value),"unsupported bead action or restriction");
        }
        // Some native beads repeat this valueless display flag. It is idempotent
        // and does not change the card, use qualification or target restrictions.
        if(!isClient110)
        {
            EnchantRequire(new GiftResourceScript(bead).Fields
                .Where(field=>field.Name.Equals("force show all enchant option",StringComparison.OrdinalIgnoreCase))
                .All(field=>field.Value.Length==0),"invalid bead display option");
        }
        if(fields.Any(field=>field.Groups[1].Value.Equals("action usable place",StringComparison.OrdinalIgnoreCase)))
        {
            string places=CommerceResourceTexts.Section(bead,"action usable place");
            string[] names=EnchantStrings(places);
            bool placesOk=isClient110
                ?names.Length>=1
                :(names.Length==2 && names.Contains("[village]",StringComparer.Ordinal) && names.Contains("[seria room]",StringComparer.Ordinal));
            EnchantRequire(placesOk
                && Regex.Replace(places,@"`[^`]+`","").Trim().Length==0
                && fields.Count(field=>field.Groups[1].Value.Equals("/action usable place",StringComparison.OrdinalIgnoreCase))==1,
                "unsupported bead use places");
        }
        uint cardId=EnchantCardIdentity(bead);
        EnchantRequire(CommerceResourceTexts.Section(card,"stackable type").Trim()=="`[material expert job]` 1","card family");
        string[] category=EnchantStrings(CommerceResourceTexts.Section(card,"item category"));
        // Gift skill cards can omit this inventory category. Their referenced family,
        // target types and upgrade table still determine the C272 enchant contract.
        bool hasCategory=Regex.IsMatch(card,@"(?im)^[ \t]*\[/?item category(?:\]|[ \t]|$)",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        if(!isClient110)
        {
            EnchantRequire(!hasCategory || category.Length==1 && (category[0].Equals("monster card",StringComparison.OrdinalIgnoreCase)
                || category[0].StartsWith("monster card ",StringComparison.OrdinalIgnoreCase)
                || id==10006118 && EnchantCardIdentity(bead)==10006119 && category[0]=="ENUM_ITEM_CATEGORY_UNUPGRADABLE"),"card category");
        }
        string[] strings=EnchantStrings(CommerceResourceTexts.Section(card,"string data"));
        EnchantRequire(strings.Length>=2 && strings[0].Length>0,"card equipment types absent");
        string[] types=strings.Skip(1).Select(x=>x.ToLowerInvariant()).ToArray();
        string[] supported=["[weapon]","[title name]","[coat]","[shoulder]","[pants]","[waist]","[shoes]",
            "[amulet]","[wrist]","[ring]","[support]","[magic stone]","[earring]","[creature]"];
        EnchantRequire(types.Distinct(StringComparer.OrdinalIgnoreCase).Count()==types.Length
            && types.All(x=>supported.Contains(x,StringComparer.OrdinalIgnoreCase)),"card equipment types unsupported");
        return new(id,cardId,EnchantLevels(card),types.ToImmutableArray(),
            EnchantItemIds(bead,"target item id"),EnchantItemIds(bead,"bead limited usable item"),beadHash,cardHash)
            {TargetRarities=EnchantTargetRarities(id,cardId,card,isClient110)};
    }

    private static ImmutableArray<int> EnchantTargetRarities(uint beadId,uint cardId,string card,bool isClient110=false)
    {
        var tags=Regex.Matches(card,@"(?im)^[ \t]*\[/?unable use rarity[^\r\n]*",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        if(tags.Count==0)return [];
        EnchantRequire(tags.Count==2 && tags[0].Value.TrimEnd(' ','\t').Equals("[unable use rarity]",StringComparison.OrdinalIgnoreCase)
            && tags[1].Value.TrimEnd(' ','\t').Equals("[/unable use rarity]",StringComparison.OrdinalIgnoreCase),"incomplete card rarity restriction");
        string[] denied=EnchantStrings(card[(tags[0].Index+tags[0].Length)..tags[1].Index]);
        EnchantRequire(denied.Length>0 && denied.Distinct(StringComparer.OrdinalIgnoreCase).Count()==denied.Length,"invalid card rarity restriction");
        bool autumn=beadId is >=490709568 and <=490709573 && cardId==beadId-6;
        bool spring=(beadId,cardId) is (490708033,490708171) or (490708034,490708172) or (490708035,490708041)
            or (490708037,490708043) or (490708040,490708173) or (490709275,490709276)
            or (490709277,490709278) or (490709279,490709280) or (490709281,490709282);
        bool artifact=(beadId,cardId) is (490003767,10008651) or (490007139,10008651) or (490700572,490700570)
            or (490703247,490703251) or (490705301,490705382) or (490705302,490705383) or (490705303,490705454)
            or (490705304,490705451) or (490705305,490705452) or (490705508,490705509) or (490706512,490706514)
            or (490708038,490708044) or (490708039,490708045) or (490708245,490708244);
        if(isClient110)
        {
            var allowed=Enumerable.Range(0,CraftRarities.Length).Where(index=>!denied.Contains(CraftRarities[index],StringComparer.OrdinalIgnoreCase)).ToImmutableArray();
            EnchantRequire(!allowed.IsEmpty,"card forbids every supported rarity");return allowed;
        }
        if(!autumn && !spring && !artifact && denied.All(value=>CraftRarities.Contains(value,StringComparer.OrdinalIgnoreCase)))
        {
            var allowed=Enumerable.Range(0,CraftRarities.Length).Where(index=>!denied.Contains(CraftRarities[index],StringComparer.OrdinalIgnoreCase)).ToImmutableArray();
            EnchantRequire(!allowed.IsEmpty,"card forbids every supported rarity");return allowed;
        }
        // Reviewed gift profiles bind the exact bead/card pair and complete deny
        // vector. The legacy profile permits artifact/chronicle/epic/legendary/
        // mythology; the other two require legendary/epic/mythology. "normal"
        // remains unrecognized outside these matched resource profiles.
        string[] profile=artifact?["common","uncommon","rare","normal"]:
            spring?["common","uncommon","rare","normal","chronicle","unique"]:["common","uncommon","rare","normal","unique"];
        EnchantRequire((autumn||spring||artifact) && denied.Length==profile.Length
            && denied.All(value=>profile.Contains(value,StringComparer.OrdinalIgnoreCase)),"unsupported card rarity restriction");
        return artifact?[3,4,5,6,7]:[4,6,7];
    }

    internal static uint EnchantCardIdentity(string bead)
    {
        string explicitId=CommerceResourceTexts.Section(bead,"monster card id").Trim();
        string fallbackId=CommerceResourceTexts.Section(bead,"enchant index").Trim();
        // A vector or two competing sources must not be turned into a random/first-card bead.
        EnchantRequire(explicitId.Length==0 || fallbackId.Length==0,"ambiguous bead card identity");
        string source=explicitId.Length>0?explicitId:fallbackId;
        EnchantRequire(uint.TryParse(source,NumberStyles.None,CultureInfo.InvariantCulture,out uint id)
            && id is >0 and <=int.MaxValue,"single bead card identity absent");return id;
    }
    private static ImmutableArray<uint> EnchantItemIds(string text,string tag)
    {
        string section=CommerceResourceTexts.Section(text,tag);
        if(string.IsNullOrWhiteSpace(section))return [];
        var ids=section.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries).Select(x=>
        {
            EnchantRequire(uint.TryParse(x,NumberStyles.None,CultureInfo.InvariantCulture,out uint id)
                && id is >0 and <=int.MaxValue,"invalid bead target identity");return id;
        }).ToImmutableArray();
        EnchantRequire(ids.Distinct().Count()==ids.Length,"duplicate bead target identity");return ids;
    }
    internal static ImmutableArray<byte> EnchantLevels(string card) => EnchantLevels(new GiftResourceScript(card),false);
    internal static ImmutableArray<byte> EnchantLevels(GiftResourceScript card, bool upgradeTarget)
    {
        var levels=ImmutableArray.CreateBuilder<byte>();bool table=false,index=false,seen=false;
        bool effect=false;
        foreach(var field in card.Fields)
        {
            string tag=field.Name, value=field.Value;
            if(tag=="enchant table")
            { EnchantRequire(!table&&!seen&&value.Length==0,"nested or duplicate enchant table");table=true;seen=true; }
            else if(tag=="/enchant table")
            { EnchantRequire(table&&!index&&value.Length==0,"unmatched enchant table");table=false; }
            else if(tag=="enchant index" && table)
            {
                EnchantRequire(!index && byte.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out _),"invalid enchant index");
                byte level=byte.Parse(value,CultureInfo.InvariantCulture);
                EnchantRequire(!levels.Contains(level),"duplicate enchant index");
                EnchantRequire(!upgradeTarget||level==levels.Count,"nonconsecutive card upgrade stages");
                levels.Add(level);index=true;effect=false;
            }
            else if(tag=="/enchant index" && table)
            { EnchantRequire(index&&value.Length==0&&(!upgradeTarget||effect),"unmatched or empty enchant index");index=false; }
            else if(index && !tag.StartsWith('/'))effect=true;
            else if(upgradeTarget && table && !index)throw new InvalidDataException("Unexpected field outside a card upgrade stage");
        }
        EnchantRequire(!table&&!index&&(!seen||levels.Count>0),"incomplete enchant table");
        return seen?levels.Order().ToImmutableArray():[0];
    }
    private static string[] EnchantStrings(string text)
    {
        var matches=Regex.Matches(text,@"\G\s*`([^`\r\n]+)`",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        int end=matches.Count==0?0:matches[^1].Index+matches[^1].Length;
        EnchantRequire(string.IsNullOrWhiteSpace(text[end..]),"malformed card string list");
        return matches.Select(x=>x.Groups[1].Value.Trim()).ToArray();
    }
    private static bool EnchantHash(string value)=>value is {Length:64} && value.All(Uri.IsHexDigit);
    private static void EnchantRequire(bool condition,string reason)
    {if(!condition)throw new InvalidDataException("Equipment enchant PVF: "+reason);}
}
