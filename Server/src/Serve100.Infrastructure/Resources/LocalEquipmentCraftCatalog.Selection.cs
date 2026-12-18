using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalEquipmentCraftCatalog : ILocalEquipmentSelectionCatalog
{
    private const string SelectionRulesPath="etc/changeability/changeability.etc";
    private const string SelectionListsPath="etc/changeability/changeability.lst";
    private sealed record SelectionPoolRow(byte Group,byte Grade,byte AbilityId,int Weight);
    private sealed record SelectionRules(ImmutableDictionary<(byte Lane,string Family),ImmutableArray<SelectionPoolRow>> Pools,
        ImmutableDictionary<(string Tag,string Equipment,uint Coupon),LocalEquipmentSelectionCost> Costs);
    private bool _selectionPrepared;
    private bool _selectionTexturesPrepared;
    private string _selectionRulesHash="";
    private ImmutableDictionary<string,SelectionRules> _selectionRules=ImmutableDictionary<string,SelectionRules>.Empty;
    private ImmutableDictionary<uint,LocalEquipmentSelectionDefinition> _selectionDefinitions=ImmutableDictionary<uint,LocalEquipmentSelectionDefinition>.Empty;
    private ImmutableDictionary<uint,LocalEquipmentSelectionBlessingDefinition> _selectionBlessings=ImmutableDictionary<uint,LocalEquipmentSelectionBlessingDefinition>.Empty;
    private ImmutableDictionary<ushort,string>? _selectionLists;

    // Owned by this startup catalog; no player state, random draws or request-time PVF reads.
    private IEnumerable<uint> SelectionResourceItems=>_selectionRules.Values.SelectMany(rule=>rule.Costs.Values)
        .SelectMany(cost=>cost.Materials.Keys).Distinct();
    public LocalEquipmentSelectionDefinition? FindSelection(uint template)=>_selectionDefinitions.GetValueOrDefault(template);
    public LocalEquipmentSelectionBlessingDefinition? FindSelectionBlessing(uint template)=>_selectionBlessings.GetValueOrDefault(template);
    public void RequireSelectionAccess(LocalCharacter character)
        =>(_commerce??throw new InvalidDataException("Equipment selection merchant scenes are unavailable")).RequireEquipmentSelection(character);

    public LocalEquipmentSelectionCost QuoteSelection(LocalEquipmentSelectionDefinition definition,byte operation,byte mode,uint coupon=0)
    {
        if(!_selectionDefinitions.TryGetValue(definition.TemplateId,out var current)||current!=definition
            ||operation>3||mode>2||coupon!=0&&(operation!=0||mode!=2))
            throw new InvalidDataException("Equipment selection quote has an unavailable or stale definition");
        if(operation==1)
        {
            if(mode!=0||coupon!=0)throw new InvalidDataException("Applying a selection has no alternate payment mode");
            return new(0,ImmutableDictionary<uint,uint>.Empty,_selectionRulesHash);
        }
        string tag=operation switch
        {
            0=>mode switch{0=>"material item",1=>"master material item",2=>"max ability material item",_=>""},
            2 when mode==0=>"select material item",3 when mode==0=>"transfer material item",_=>""
        };
        if(tag.Length==0||mode==2&&(coupon==0||!_selectionBlessings.ContainsKey(coupon))||!_selectionRules.TryGetValue(definition.Type,out var rule)
            ||!rule.Costs.TryGetValue((tag,definition.EquipmentType,mode==2?coupon:0),out var cost))
            throw new InvalidDataException("Equipment selection payment mode is unavailable");
        return cost;
    }

    private sealed record CachedSelectionBatch(LocalEquipmentSelectionDefinition[] Definitions);

    private void PrepareSelection(IEnumerable<uint> ids)
    {
        PrepareSelectionRules();if(_selectionRules.IsEmpty)return;
        // Texture outputs belong to this immutable resource snapshot. Prepare
        // their selection dependencies once, then only inspect new owned inputs.
        var inputs=_selectionTexturesPrepared?ids:ids.Concat(TextureTemplateIds);
        var pending=new List<(uint Id,string Path)>();
        foreach(uint id in inputs.Distinct())
        {
            if(_selectionDefinitions.ContainsKey(id)||_resources.TryResolve("equipment",id) is not {} path)continue;
            pending.Add((id,path));
        }
        if(pending.Count==0){_selectionTexturesPrepared=true;return;}
        CachedSelectionBatch ParsePending()
        {
            var found=new List<LocalEquipmentSelectionDefinition>();
            LocalEquipmentSelectionDefinition? ParseOne((uint Id,string Path) row)
            {
                var (id,path)=row;
                string text=_resources.Text(path);
                if(!text.Contains("[change ability type]",StringComparison.OrdinalIgnoreCase)
                    &&!text.Contains("[import ability script]",StringComparison.OrdinalIgnoreCase))return null;
                var script=CraftScript(text);
                if(!script.Fields.Any(field=>field.Name is "change ability type" or "import ability script"))return null;
                try{return ReadSelection(id,path,script);}
                catch(InvalidDataException){return null;}
            }
            void Merge(LocalEquipmentSelectionDefinition? definition)
            {
                if(definition is null)return;
                if(_selectionDefinitions.Count+found.Count>=100000)throw new InvalidDataException("Equipment selection catalog exceeds its definition budget");
                found.Add(definition);
            }
            if(pending.Count>128)ResourcePreparationBatch.Run(pending,ParseOne,Merge);
            else foreach(var row in pending)Merge(ParseOne(row));
            return new(found.ToArray());
        }
        var batch=pending.Count>1
            ?_resources.Cached("craft-selection-batch-v1",CommerceResourceTexts.KeyHash(pending.Select(row=>row.Id)),ParsePending,replaceCategory:pending.Count>=4096)
            :ParsePending();
        if(batch.Definitions.Length>0)
        {
            var next=_selectionDefinitions.ToBuilder();
            foreach(var definition in batch.Definitions)
            {
                if(next.Count>=100000)throw new InvalidDataException("Equipment selection catalog exceeds its definition budget");
                next[definition.TemplateId]=definition;
            }
            _selectionDefinitions=next.ToImmutable();
        }
        _selectionTexturesPrepared=true;
    }

    private void PrepareSelectionRules()
    {
        if(_selectionPrepared)return;
        if(_resources.OptionalText(SelectionRulesPath) is not {} text){_selectionPrepared=true;return;}
        string hash=_resources.Hash(SelectionRulesPath);
        var rules=ImmutableDictionary.CreateBuilder<string,SelectionRules>(StringComparer.Ordinal);
        foreach(var fields in SelectionContainers(CraftScript(text).Fields,"info"))
        {
            string type=SelectionLiteral(SelectionField(fields,"change ability type"));
            if(type is not ("change epic" or "remodel" or "spring festival")||rules.ContainsKey(type))
                throw new InvalidDataException("Equipment selection type is unknown or duplicated");
            var pools=ImmutableDictionary.CreateBuilder<(byte,string),ImmutableArray<SelectionPoolRow>>();
            var costs=ImmutableDictionary.CreateBuilder<(string,string,uint),LocalEquipmentSelectionCost>();
            var costTags=new HashSet<string>(StringComparer.Ordinal);
            for(int at=0;at<fields.Count;at++)
            {
                var field=fields[at];if(field.Name=="change ability type")continue;
                string tag=field.Name;
                if(at+1>=fields.Count||fields[at+1].Name!="/"+tag||fields[at+1].Value.Length!=0)
                    throw new InvalidDataException("Equipment selection configuration has an unclosed field");
                at++;
                if(tag is "option" or "option_2" or "option_3")
                {
                    var tokens=CraftTokens(field.Value);
                    if(tokens.Length<5||(tokens.Length-1)%4!=0||tokens.Length>4097)
                        throw new InvalidDataException("Equipment selection option requires bounded integer quadruples");
                    string family=SelectionLiteral(tokens[0]);byte lane=tag=="option"?(byte)0:tag=="option_2"?(byte)1:(byte)2;
                    if(family is not ("weapon" or "armor")||pools.ContainsKey((lane,family)))
                        throw new InvalidDataException("Equipment selection pool is unknown or duplicated");
                    var rows=ImmutableArray.CreateBuilder<SelectionPoolRow>();var identities=new HashSet<byte>();long total=0;
                    for(int i=1;i<tokens.Length;i+=4)
                    {
                        byte group=(byte)CraftInt(tokens[i],255),grade=(byte)CraftInt(tokens[i+1],255),ability=(byte)CraftInt(tokens[i+2],255);
                        int weight=CraftInt(tokens[i+3],1000000);
                        if(group==0||ability==0||grade>5||!identities.Add(ability)
                            ||grade==0&&weight!=0||grade==5&&weight!=0)
                            throw new InvalidDataException("Equipment selection option identity or weight is invalid");
                        rows.Add(new(group,grade,ability,weight));total+=weight;
                    }
                    if(total!=1000000)throw new InvalidDataException("Equipment selection pool weights are incomplete");
                    pools.Add((lane,family),rows.ToImmutable());
                }
                else
                {
                    if(tag is not ("material item" or "master material item" or "max ability material item" or "select material item" or "transfer material item")
                        ||!costTags.Add(tag))throw new InvalidDataException("Equipment selection cost field is unknown or duplicated");
                    var tokens=CraftTokens(field.Value);if(tokens.Length==0||tokens.Length>4096)throw new InvalidDataException("Equipment selection costs are empty or excessive");
                    for(int i=0;i<tokens.Length;)
                    {
                        if(tokens.Length-i<4)throw new InvalidDataException("Equipment selection material recipe is truncated");
                        string equipment=SelectionLiteral(tokens[i++]);int count=CraftInt(tokens[i++],16);
                        if(!SelectionEquipmentTypes.Contains(equipment)||count==0||tokens.Length-i<count*2)
                            throw new InvalidDataException("Equipment selection material recipe has an invalid slot or dimension");
                        var materials=ImmutableDictionary.CreateBuilder<uint,uint>();long gold=0;bool hasGold=false;
                        for(int n=0;n<count;n++)
                        {
                            uint material=(uint)CraftInt(tokens[i++],int.MaxValue),amount=(uint)CraftInt(tokens[i++],int.MaxValue);
                            if(amount==0)throw new InvalidDataException("Equipment selection material amount must be positive");
                            if(material==0){if(hasGold)throw new InvalidDataException("Equipment selection gold is duplicated");hasGold=true;gold=amount;}
                            else if(!materials.TryAdd(material,amount))throw new InvalidDataException("Equipment selection material is duplicated");
                        }
                        uint coupon=0;
                        if(tag=="max ability material item")
                        {
                            if(gold!=0||materials.Count!=1||materials.Values.Single()!=1)throw new InvalidDataException("Equipment selection coupon recipe is invalid");
                            coupon=materials.Keys.Single();
                        }
                        if(!costs.TryAdd((tag,equipment,coupon),new(gold,materials.ToImmutable(),hash)))
                            throw new InvalidDataException("Equipment selection cost recipe is duplicated");
                    }
                }
            }
            if(pools.Count==0||!costs.Keys.Any(key=>key.Item1=="material item"))
                throw new InvalidDataException("Equipment selection pools or ordinary costs are missing");
            rules.Add(type,new(pools.ToImmutable(),costs.ToImmutable()));
        }
        if(rules.Count==0)throw new InvalidDataException("Equipment selection rules are empty");
        var blessings=ImmutableDictionary.CreateBuilder<uint,LocalEquipmentSelectionBlessingDefinition>();
        foreach(uint id in rules.Values.SelectMany(rule=>rule.Costs.Keys).Where(key=>key.Item1=="max ability material item")
            .Select(key=>key.Item3).Distinct())
        {
            if(_resources.TryResolve("stackable",id) is not {} path)continue;
            string item=_resources.Text(path);
            try
            {
                var fields=CraftScript(item).Fields;string[] kind=CraftTokens(SelectionField(fields,"stackable type"));
                int action=fields.ToList().FindIndex(field=>field.Name=="action type");
                if(kind.Length!=2||SelectionLiteral(kind[0])!="[etc]"||CraftInt(kind[1],int.MaxValue)!=0
                    ||SelectionLiteral(SelectionField(fields,"action type"))!="[change to max ability]"
                    ||action<0||action+1>=fields.Count||fields[action+1].Name!="/action type"||fields[action+1].Value.Length!=0
                    ||fields.Count(field=>field.Name=="/action type")!=1)continue;
                blessings.Add(id,new(id,_resources.Hash(path),false));
            }
            catch(InvalidDataException) { } // An unrelated stackable action cannot authorize a max-ability source.
        }
        _selectionRules=rules.ToImmutable();_selectionBlessings=blessings.ToImmutable();_selectionRulesHash=hash;_selectionPrepared=true;
    }

    private static readonly ImmutableHashSet<string> SelectionEquipmentTypes=
        ImmutableHashSet.Create(StringComparer.Ordinal,"[weapon]","[coat]","[pants]","[shoulder]","[waist]","[shoes]",
            "[amulet]","[wrist]","[ring]","[support]","[magic stone]","[earring]");

    private LocalEquipmentSelectionDefinition ReadSelection(uint id,string path,GiftResourceScript script)
    {
        var typeTokens=CraftTokens(SelectionField(script.Fields,"equipment type"));
        if(typeTokens.Length is <1 or >2)throw new InvalidDataException("Equipment selection equipment type is invalid");
        string equipment=SelectionLiteral(typeTokens[0]);if(typeTokens.Length==2)CraftInt(typeTokens[1],255);
        if(!SelectionEquipmentTypes.Contains(equipment))throw new InvalidDataException("Equipment selection slot is unsupported");
        int level=CraftInt(SelectionField(script.Fields,"minimum level"),100),rarity=CraftInt(SelectionField(script.Fields,"rarity"),7);
        string attach=SelectionLiteral(SelectionField(script.Fields,"attach type"));
        if(level!=100||rarity!=4||attach is not ("[trade]" or "[sealing]"))
            throw new InvalidDataException("Equipment selection requires supported level100 epic equipment");
        // Native texture variants import ability scripts, while their own slot,
        // material family, eligibility and persistent resource identity stay local.
        // Reject unrelated texture metadata before following its ability imports.
        var abilitiesScript=SelectionAbilityScript(id,path,script);
        string type=SelectionLiteral(SelectionField(abilitiesScript.Fields,"change ability type"));
        if(!_selectionRules.TryGetValue(type,out var rules))throw new InvalidDataException("Equipment selection type is unsupported");
        if(type!="remodel"&&(attach!="[trade]"||equipment is not ("[weapon]" or "[pants]" or "[ring]" or "[support]"))
            ||type=="spring festival"&&equipment=="[weapon]")throw new InvalidDataException("Equipment selection type does not support this equipment");
        string weapon=SelectionLiteral(SelectionField(script.Fields,"item group name"));
        if(weapon.Length==0||weapon.Length>128)throw new InvalidDataException("Equipment selection weapon family is invalid");
        _selectionLists??=SelectionReadList(_resources.Text(SelectionListsPath),"etc/changeability/",ushort.MaxValue)
            .ToImmutableDictionary(row=>(ushort)row.Key,row=>row.Value);
        var lanes=ImmutableArray.CreateBuilder<LocalEquipmentSelectionLane>();var laneLists=new HashSet<ushort>();
        foreach(var fields in SelectionContainers(abilitiesScript.Fields,"change ability info",false))
        {
            if(lanes.Count>=3||type!="remodel"&&lanes.Count!=0||fields.Any(field=>field.Name is not ("key" or "condition")))
                throw new InvalidDataException("Equipment selection lanes have an unsupported shape");
            string[] key=CraftTokens(SelectionField(fields,"key"));
            if(key.Length!=2)throw new InvalidDataException("Equipment selection lane requires one list and default ability");
            ushort list=(ushort)CraftInt(key[0],ushort.MaxValue);byte initial=(byte)CraftInt(key[1],255);
            if(list==0||initial==0||!laneLists.Add(list)||!_selectionLists.TryGetValue(list,out var listPath))
                throw new InvalidDataException("Equipment selection lane list is missing or duplicated");
            string? condition=null;int remodel=0;
            if(fields.Any(field=>field.Name=="condition"))
            {
                string[] operands=CraftTokens(SelectionField(fields,"condition"));
                if(operands.Length!=2||SelectionLiteral(operands[0])!="remodel"||type!="remodel")
                    throw new InvalidDataException("Equipment selection lane condition is unsupported");
                condition="remodel";remodel=CraftInt(operands[1],31);
                if(remodel==0)throw new InvalidDataException("Equipment selection remodel condition is invalid");
            }
            if(lanes.Count==0&&condition is not null||lanes.Count>0&&(condition is null||remodel<=lanes[^1].RequiredRemodelLevel))
                throw new InvalidDataException("Equipment selection lane conditions are ambiguous");
            byte ordinal=(byte)lanes.Count;string family=equipment=="[weapon]"?"weapon":"armor";
            if(!rules.Pools.TryGetValue((ordinal,family),out var pool))throw new InvalidDataException("Equipment selection lane pool is missing");
            var abilities=SelectionReadList(_resources.Text(listPath),"etc/changeability/changeability/",255);
            if(!abilities.ContainsKey(initial)||!pool.Any(row=>row.AbilityId==initial&&row.Weight==0))
                throw new InvalidDataException("Equipment selection default ability is missing");
            var options=ImmutableArray.CreateBuilder<LocalEquipmentSelectionOption>();
            foreach(var row in pool)
            {
                if(row.Weight==0&&row.AbilityId!=initial&&row.Grade!=5)continue;
                if(!abilities.TryGetValue(row.AbilityId,out var abilityPath))throw new InvalidDataException("Equipment selection ability list is incomplete");
                var ability=CraftScript(_resources.Text(abilityPath));
                string basic=SelectionLiteral(SelectionField(ability.Fields,"parameter basic explain"));
                string detail=SelectionLiteral(SelectionField(ability.Fields,"parameter detail explain"));
                options.Add(new(row.Group,row.Grade,row.AbilityId,row.Weight,_resources.Hash(abilityPath),basic,detail));
            }
            if(options.Sum(option=>option.Weight)!=1000000)throw new InvalidDataException("Equipment selection prepared pool is incomplete");
            lanes.Add(new(ordinal,list,initial,condition,remodel,options.ToImmutable()));
        }
        if(lanes.Count==0||!rules.Costs.ContainsKey(("material item",equipment,0)))
            throw new InvalidDataException("Equipment selection lanes or ordinary price are missing");
        return new(id,_resources.Hash(path),type,equipment,weapon,level,rarity,attach,lanes.ToImmutable());
    }

    private GiftResourceScript SelectionAbilityScript(uint id,string path,GiftResourceScript script)
    {
        const int maximumImports=8;
        var seenIds=new HashSet<uint>();var seenPaths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for(int depth=0;;depth++)
        {
            if(!seenIds.Add(id)||!seenPaths.Add(path.Replace('\\','/')))
                throw new InvalidDataException("Equipment selection ability imports contain a cycle");
            var imports=script.Fields.Where(field=>field.Name=="import ability script").ToArray();
            bool hasType=script.Fields.Any(field=>field.Name=="change ability type");
            bool hasInfo=script.Fields.Any(field=>field.Name=="change ability info");
            if(imports.Length==0)
            {
                if(!hasType||!hasInfo)throw new InvalidDataException("Equipment selection imported abilities are missing");
                return script;
            }
            if(imports.Length!=1||hasType||hasInfo)
                throw new InvalidDataException("Equipment selection ability imports are ambiguous");
            if(depth>=maximumImports)throw new InvalidDataException("Equipment selection ability imports exceed the depth budget");
            string[] tokens=CraftTokens(imports[0].Value);
            if(tokens.Length!=2)throw new InvalidDataException("Equipment selection ability import requires one item and path");
            uint source=(uint)CraftInt(tokens[0],int.MaxValue);string relative=SelectionLiteral(tokens[1]).Replace('\\','/');
            if(source==0||relative.Length==0||relative.Length>512||relative.StartsWith('/')||relative.Contains(':')
                ||!relative.EndsWith(".equ",StringComparison.OrdinalIgnoreCase)||relative.Split('/').Any(part=>part is "" or "." or ".."))
                throw new InvalidDataException("Equipment selection ability import identity or path is invalid");
            string declared=relative.StartsWith("equipment/",StringComparison.OrdinalIgnoreCase)?relative:"equipment/"+relative;
            if(_resources.TryResolve("equipment",source) is not {} indexed
                ||!indexed.Replace('\\','/').Equals(declared,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Equipment selection ability import disagrees with the equipment index");
            if(seenIds.Contains(source)||seenPaths.Contains(indexed.Replace('\\','/')))
                throw new InvalidDataException("Equipment selection ability imports contain a cycle");
            // Required source I/O is deliberately not optional: read failures
            // propagate through preparation instead of publishing a partial definition.
            script=CraftScript(_resources.Text(indexed));id=source;path=indexed;
        }
    }

    private static string SelectionField(IReadOnlyList<GiftResourceScript.Field> fields,string name)
    {
        var matches=fields.Where(field=>field.Name==name).ToArray();
        return matches.Length==1?matches[0].Value:throw new InvalidDataException("Equipment selection field is missing or duplicated: "+name);
    }
    private static string SelectionLiteral(string value)
    {
        if(value.Length<2||value[0]!='`'||value[^1]!='`'||value.AsSpan(1,value.Length-2).Contains('`'))
            throw new InvalidDataException("Equipment selection literal is malformed");
        return value[1..^1];
    }
    private static IEnumerable<IReadOnlyList<GiftResourceScript.Field>> SelectionContainers(
        IReadOnlyList<GiftResourceScript.Field> fields,string name,bool exclusive=true)
    {
        for(int i=0;i<fields.Count;i++)
        {
            if(fields[i].Name!=name){if(exclusive)throw new InvalidDataException("Equipment selection container has unknown fields");continue;}
            if(fields[i].Value.Length!=0)throw new InvalidDataException("Equipment selection container has unexpected operands");
            int end=i+1;while(end<fields.Count&&fields[end].Name!="/"+name)
            {if(fields[end].Name==name)throw new InvalidDataException("Equipment selection containers cannot be nested");end++;}
            if(end==fields.Count||fields[end].Value.Length!=0)throw new InvalidDataException("Equipment selection container is unclosed");
            yield return fields.Skip(i+1).Take(end-i-1).ToArray();i=end;
        }
    }
    private static ImmutableDictionary<int,string> SelectionReadList(string text,string root,int maximum)
    {
        string[] tokens=CraftTokens(text);if(tokens.Length==0||tokens.Length%2!=0||tokens.Length>8192)
            throw new InvalidDataException("Equipment selection resource list is empty or excessive");
        var entries=ImmutableDictionary.CreateBuilder<int,string>();
        for(int i=0;i<tokens.Length;i+=2)
        {
            int id=CraftInt(tokens[i],maximum);string relative=SelectionLiteral(tokens[i+1]).Replace('\\','/');
            if(id==0||relative.Length==0||relative.Length>512||relative.StartsWith('/')||relative.Contains(':')
                ||relative.Split('/').Any(part=>part is "" or "." or "..")||!entries.TryAdd(id,root+relative))
                throw new InvalidDataException("Equipment selection list identity or path is invalid");
        }
        return entries.ToImmutable();
    }
}
