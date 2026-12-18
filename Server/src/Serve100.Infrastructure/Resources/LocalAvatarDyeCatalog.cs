using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Explicit dye/target roots bounded by the frozen PVF indices; execution reads frozen definitions.</summary>
public sealed class LocalAvatarDyeCatalog : ILocalAvatarDyeCatalog
{
    private readonly CommerceResourceTexts _resources;
    private readonly object _prepareGate=new();
    private HashSet<uint> _attempted=[];
    private ImmutableDictionary<uint,LocalAvatarDyeDefinition> _dyes=ImmutableDictionary<uint,LocalAvatarDyeDefinition>.Empty;
    private ImmutableDictionary<uint,LocalAvatarDyeTarget> _targets=ImmutableDictionary<uint,LocalAvatarDyeTarget>.Empty;
    private ImmutableDictionary<uint,string> _unavailable=ImmutableDictionary<uint,string>.Empty;
    private static readonly HashSet<string> DyeFields=new(StringComparer.Ordinal)
    {
        "name","explain","grade","rarity","usable job","attach type","minimum level","icon","stackable type",
        "move wav","stack limit","dye type","dye info","impossible contents","item category","price"
    };
    private static readonly string[] DyeBlocks=["usable job","dye info","impossible contents","item category"];
    private static readonly HashSet<string> AvatarTypes=new(StringComparer.Ordinal)
    {
        "hat avatar","hair avatar","face avatar","coat avatar","pants avatar","shoes avatar","breast avatar",
        "waist avatar","skin avatar","aurora avatar","weapon avatar","aura skin avatar"
    };
    public LocalAvatarDyeCatalog(PvfResourceProvider resources)=>_resources=new(resources);
    internal LocalAvatarDyeCatalog(CommerceResourceTexts resources)=>_resources=resources;
    public static LocalAvatarDyeCatalog Parse(IReadOnlyDictionary<string,string> texts,
        IReadOnlyDictionary<string,IReadOnlyDictionary<long,string>> indices)=>new(new CommerceResourceTexts(texts,indices));
    public LocalAvatarDyeDefinition? GetDye(uint template)=>_dyes.GetValueOrDefault(template);
    public LocalAvatarDyeTarget? GetTarget(uint template)=>_targets.GetValueOrDefault(template);
    public IEnumerable<LocalItemTemplate> SourceTemplates=>_dyes.Values.Select(dye=>dye.Source);
    public IReadOnlyDictionary<uint,string> UnavailableReasons=>_unavailable;

    private sealed record CachedAvatarDyeBatch(Dictionary<uint,LocalAvatarDyeDefinition> Dyes,
        Dictionary<uint,LocalAvatarDyeTarget> Targets,Dictionary<uint,string> Unavailable);

    public int Prepare(IEnumerable<uint> roots)
    {
        lock(_prepareGate)
        {
            var attempted=new HashSet<uint>(_attempted);
            var stackables=_resources.OptionalIndex("stackable");var equipment=_resources.OptionalIndex("equipment");
            var pending=new List<uint>();
            foreach(uint id in roots.Distinct())
            {
                if(id is 0 or uint.MaxValue)throw new InvalidDataException("Dye preparation root identity is invalid");
                if(attempted.Contains(id))continue;
                // An expanded shop or saved gift dependency can exceed 32768
                // legitimate roots. Cache only identities in this resource snapshot.
                if(!stackables.ContainsKey(id)&&!equipment.ContainsKey(id))continue;
                attempted.Add(id);
                pending.Add(id);
            }
            if(pending.Count==0)return _dyes.Count+_targets.Count;
            CachedAvatarDyeBatch ParsePending()
            {
                var foundDyes=new Dictionary<uint,LocalAvatarDyeDefinition>();
                var foundTargets=new Dictionary<uint,LocalAvatarDyeTarget>();
                var foundUnavailable=new Dictionary<uint,string>();
                (uint Id,LocalAvatarDyeDefinition? Dye,LocalAvatarDyeTarget? Target,string? Unavailable) ParseOne(uint id)
                {
                    LocalAvatarDyeDefinition? dye=null;
                    LocalAvatarDyeTarget? target=null;
                    string? error=null;
                    if(stackables.GetValueOrDefault((long)id) is {} sourcePath)
                    {
                        string text=_resources.Text(sourcePath);
                        if(text.Contains("`[dye]`",StringComparison.Ordinal)
                            &&new GiftResourceScript(text).Fields.Any(f=>f.Name=="stackable type"&&f.Value=="`[dye]` 0"))
                            try{dye=ParseDye(id,text,_resources.Hash(sourcePath));}
                            catch(InvalidDataException ex){error="Dye source: "+ex.Message;}
                    }
                    if(equipment.GetValueOrDefault((long)id) is {} targetPath)
                    {
                        string text=_resources.Text(targetPath);
                        if(text.Contains("avatar",StringComparison.OrdinalIgnoreCase))
                            try
                            {
                                if(AvatarType(CommerceResourceTexts.Section(text,"equipment type").Trim()) is not null)
                                    target=ParseTarget(id,text,_resources.Hash(targetPath));
                            }
                            catch(InvalidDataException ex){error="Dye target: "+ex.Message;}
                    }
                    return (id,dye,target,error);
                }
                void Merge((uint Id,LocalAvatarDyeDefinition? Dye,LocalAvatarDyeTarget? Target,string? Unavailable) row)
                {
                    if(row.Dye is not null)foundDyes[row.Id]=row.Dye;
                    if(row.Target is not null)foundTargets[row.Id]=row.Target;
                    if(row.Unavailable is not null)foundUnavailable[row.Id]=row.Unavailable;
                }
                if(pending.Count>128)ResourcePreparationBatch.Run(pending,ParseOne,Merge);
                else foreach(uint id in pending)Merge(ParseOne(id));
                return new(foundDyes,foundTargets,foundUnavailable);
            }
            var batch=pending.Count>1
                ?_resources.Cached("avatar-dye-catalog-v1",CommerceResourceTexts.KeyHash(pending),ParsePending,replaceCategory:pending.Count>=4096)
                :ParsePending();
            if(batch.Dyes.Count>0)
            {
                var dyes=_dyes.ToBuilder();
                foreach(var (id,row) in batch.Dyes)dyes[id]=row;
                _dyes=dyes.ToImmutable();
            }
            if(batch.Targets.Count>0)
            {
                var targets=_targets.ToBuilder();
                foreach(var (id,row) in batch.Targets)targets[id]=row;
                _targets=targets.ToImmutable();
            }
            if(batch.Unavailable.Count>0)
            {
                var unavailable=_unavailable.ToBuilder();
                foreach(var (id,reason) in batch.Unavailable)unavailable[id]=reason;
                _unavailable=unavailable.ToImmutable();
            }
            _attempted=attempted;
            return _dyes.Count+_targets.Count;
        }
    }

    public static LocalAvatarDyeDefinition ParseDye(uint id,string definition,string hash)
    {
        Identity(id,hash);var script=new GiftResourceScript(definition);
        foreach(var field in script.Fields)
            if(!DyeFields.Contains(field.Name.TrimStart('/'))
                || field.Name.StartsWith('/')&&!DyeBlocks.Contains(field.Name[1..]))
                throw new InvalidDataException("Dye has unsupported effects, lifetime or qualifications: "+field.Name);
        foreach(string field in script.Fields.Where(f=>!f.Name.StartsWith('/')).Select(f=>f.Name).Distinct())_=script.Section(field);
        foreach(string block in DyeBlocks)
        {
            int opens=script.Fields.Count(f=>f.Name==block),closes=script.Fields.Count(f=>f.Name=="/"+block);
            if(opens!=closes||opens>1||script.Section("/"+block).Length!=0)
                throw new InvalidDataException("Dye block is incomplete or repeated: "+block);
        }
        if(script.Section("stackable type")!="`[dye]` 0"||script.Section("usable job")!="`[all]`"
            ||script.Section("minimum level")!="1"||script.Section("stack limit")!="1000"
            ||script.Section("attach type") is not ("`[free]`" or "`[account]`")||script.Section("dye type")!="1"
            ||script.Section("item category").Length!=0
            ||script.Section("impossible contents") is not ("" or "`gift`"))
            throw new InvalidDataException("Dye does not match the verified finite all-job single-color family");
        // Stackable reset052C156F overrides the common constructor grade with zero.
        string gradeText=script.Fields.Any(f=>f.Name=="grade")?script.Section("grade"):"0";
        if(!byte.TryParse(gradeText,NumberStyles.None,CultureInfo.InvariantCulture,out byte grade)||grade>3)
            throw new InvalidDataException("Dye grade is outside the verified range");
        if(!byte.TryParse(script.Section("rarity"),NumberStyles.None,CultureInfo.InvariantCulture,out byte rarity)||rarity is <1 or >2)
            throw new InvalidDataException("Dye rarity metadata is invalid");
        if(script.Fields.Any(f=>f.Name=="price")&&(!uint.TryParse(script.Section("price"),NumberStyles.None,
            CultureInfo.InvariantCulture,out uint price)||price>int.MaxValue))
            throw new InvalidDataException("Dye price metadata is invalid");
        var info=GiftResourceScript.Integers(script.Section("dye info"));
        if(info.Length!=2||info[0]>47||info[1]!=1000)
            throw new InvalidDataException("Dye requires one observed color 0..47 with weight1000");
        var source=LocalPvfGiftItemTemplates.Parse(id,false,definition,hash);
        if(!LocalItemRules.ValidTemplate(source)||source.Kind!=LocalItemKind.Stackable||source.FirstBagSlot!=65
            ||source.LastBagSlot!=120||source.StackLimit!=1000||source.MinimumLevel!=1||source.UsableJobs!=ushort.MaxValue
            ||!source.PvfGiftItem||source.ResourceExpiration is not null||source.RelativeLifetimeSeconds!=0
            ||source.DailyDeletion||source.WeeklyDeletionDay is not null||source.InitialSealed||source.AccountAfterFirstTrade)
            throw new InvalidDataException("Dye acquisition source is incomplete or differs from its verified policy");
        return new(source,grade,checked((short)info[0]));
    }

    public static LocalAvatarDyeTarget ParseTarget(uint id,string definition,string hash)
    {
        Identity(id,hash);var script=new GiftResourceScript(definition);
        if(AvatarType(script.Section("equipment type")) is null)
            throw new InvalidDataException("Dye target requires an avatar equipment family");
        if(!byte.TryParse(script.Section("grade"),NumberStyles.None,CultureInfo.InvariantCulture,out byte grade)||grade>4)
            throw new InvalidDataException("Dye target grade is absent or outside the observed range");
        bool enabled=false;
        if(script.Fields.Any(f=>f.Name=="enable dye"))
        {
            var values=GiftResourceScript.Integers(script.Section("enable dye"));
            if(values.Length!=2||values[0]>2||values[1]!=0)
                throw new InvalidDataException("Dye target flag shape is unsupported");
            enabled=values[0]!=0;
        }
        return new(id,hash,grade,enabled);
    }

    // Native avatar-dye kind16 enters the same nine-field parser as recovery kind19.
    // The visual event tag1 does not authorize points, discounts, limits or missing source effects.
    internal static IEnumerable<LocalCashOffer> PrepareCash(CommerceResourceTexts resources,LocalPvfGiftBoxCatalog gifts)
    {
        string script=resources.Text("etc/(r)cerashop.etc"),block=CommerceResourceTexts.Block(script,"avatar dye");
        if(string.IsNullOrWhiteSpace(block))yield break;
        var rows=Regex.Matches(block,@"\G\s*(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+`[^`]*`\s+(\d+)\s+(\d+)",
            RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        int consumed=rows.Count==0?0:rows[^1].Index+rows[^1].Length;
        if(rows.Count>4096||!string.IsNullOrWhiteSpace(block[consumed..]))throw new InvalidDataException("Cash dye row grammar is invalid");
        var restrictions=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(script,"buy restrict item"));
        var discounts=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(script,"discount list"));
        var coupons=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(resources.Text("etc/chn_coupon.etc"),"coupon"));
        var points=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(script,"buy only cera point"));
        var bonuses=CommerceResourceTexts.Numbers(resources.Text("etc/chn_cerashop_multibonus.etc"));
        if(restrictions.Length%5!=0||discounts.Length%2!=0||coupons.Length%3!=0)
            throw new InvalidDataException("Cash dye supplemental policy grammar is invalid");
        var seen=new HashSet<uint>();
        foreach(Match row in rows)
        {
            uint Number(int group)=>uint.Parse(row.Groups[group].Value,NumberStyles.None,CultureInfo.InvariantCulture);
            uint commodity=Number(1),id=Number(2),price=Number(6);
            if(commodity is 0 or uint.MaxValue||!seen.Add(commodity))throw new InvalidDataException("Cash dye SKU is invalid or duplicated");
            bool validFlag1=resources.BudgetPolicy.IsClient110?Number(7) is 0 or 1:Number(7)==1;
            if(id is 0 or uint.MaxValue||Number(3)!=1||Number(4)!=0||Number(5)!=0||price is 0 or >int.MaxValue
                ||!validFlag1||Number(8)!=0||points.Contains(id)||bonuses.Contains(commodity)
                ||Enumerable.Range(0,restrictions.Length/5).Any(i=>restrictions[i*5+1]==commodity)
                ||Enumerable.Range(0,discounts.Length/2).Any(i=>discounts[i*2]==commodity)
                ||Enumerable.Range(0,coupons.Length/3).Any(i=>coupons[i*3+2]==commodity))continue;
            LocalAvatarDyeDefinition definition;
            try{string path=resources.Resolve("stackable",id);definition=ParseDye(id,resources.Text(path),resources.Hash(path));}
            catch(InvalidDataException){continue;}
            // Rejected variants never publish acquisition roots. Gift parsing must retain the same complete source.
            gifts.Prepare([id]);
            if(!gifts.Templates.TryGetValue(id,out var prepared)||!LocalItemRules.SameBoxSourceTemplate(prepared,definition.Source))
                throw new InvalidDataException("Prepared cash dye source differs from its qualified definition");
            yield return new(commodity,id,1,price);
        }
    }
    private static string? AvatarType(string text)
    {
        var match=Regex.Match(text,@"^`\[([^\]]+)\]`(?:\s+0)?$");
        return match.Success&&AvatarTypes.Contains(match.Groups[1].Value)?match.Groups[1].Value:null;
    }
    private static void Identity(uint id,string hash)
    {
        if(id is 0 or uint.MaxValue||hash.Length!=64||!hash.All(Uri.IsHexDigit))
            throw new InvalidDataException("Dye resource identity or hash is invalid");
    }
}
