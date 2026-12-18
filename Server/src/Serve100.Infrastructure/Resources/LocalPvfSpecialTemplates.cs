using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Explicit startup IDs only; no PVF parsing or resource lookup inside a move owner.</summary>
public sealed class LocalPvfSpecialTemplates(PvfResourceProvider provider)
{
    private readonly CommerceResourceTexts _resources=new(provider);
    private ImmutableDictionary<uint,LocalSpecialTemplate> _templates=ImmutableDictionary<uint,LocalSpecialTemplate>.Empty;
    public LocalSpecialTemplate? Get(uint template)=>_templates.GetValueOrDefault(template);
    public int Prepare(IEnumerable<uint> ids)
    {
        var next=_templates.ToBuilder();foreach(uint id in ids.Distinct())
        {
            if(next.ContainsKey(id))continue;string path=_resources.Resolve("equipment",id);
            try{next[id]=Parse(id,_resources.Text(path),_resources.Hash(path));}catch(InvalidDataException){ }
        }
        _templates=next.ToImmutable();return _templates.Count;
    }
    public static LocalSpecialTemplate Parse(uint id,string definition,string hash)
    {
        if(new GiftResourceScript(definition).Section("equipment type")=="`[talisman]` 16")
            return LocalRuneGiftCatalog.ParseProduct(id,definition,hash).Template;
        definition=definition.Replace("\r","");
        foreach(Match tag in Regex.Matches(definition,@"(?im)^\[([^/\]\r\n]+)\][ \t]*$"))
            if(Regex.IsMatch(tag.Groups[1].Value,@"(?i)expiration|expiry|usable period|required skill|required job skill|package|contract"))
                throw new InvalidDataException("Special template requires unsupported time or permission rules");
        var type=Regex.Match(CommerceResourceTexts.Section(definition,"equipment type").Trim(),@"^`\[([^\]]+)\]`(?:\s+\d+)?$");
        if(!type.Success)throw new InvalidDataException("Special equipment type grammar is unsupported");
        string label=type.Groups[1].Value.ToLowerInvariant();string[] avatars=["hat avatar","hair avatar","face avatar","coat avatar","pants avatar","shoes avatar","breast avatar","waist avatar","skin avatar","aurora avatar","weapon avatar","aura skin avatar"];
        int avatar=Array.IndexOf(avatars,label);LocalSpecialItemKind kind;ushort slot;
        if(avatar>=0){kind=LocalSpecialItemKind.Avatar;slot=(ushort)avatar;}
        else if(label=="creature"){kind=LocalSpecialItemKind.Pet;slot=26;}
        else{kind=LocalSpecialItemKind.PetArtifact;slot=label switch{"artifact red"=>27,"artifact blue"=>28,"artifact green"=>29,_=>throw new InvalidDataException("Unknown special detail owner")};}
        uint Read(string section,uint fallback,uint maximum)
        {
            if(section=="minimum level")
            {
                // Native052CDED9..052CDF86 assigns this protected scalar for each occurrence.
                // Accept identical declarations; conflicting or malformed requirements stay rejected.
                var fields=new GiftResourceScript(definition).Fields.Where(f=>f.Name==section).ToArray();
                if(fields.Length==0)return fallback;
                uint? value=null;
                foreach(var field in fields)
                {
                    if(!uint.TryParse(field.Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint next)
                        || next==0 || next>maximum || value is uint previous && previous!=next)
                        throw new InvalidDataException("Special minimum level is invalid or conflicting");
                    value=next;
                }
                return value!.Value;
            }
            string raw=CommerceResourceTexts.Section(definition,section).Trim();
            return raw.Length==0?fallback:uint.TryParse(raw,NumberStyles.None,CultureInfo.InvariantCulture,out uint result)&&result>0&&result<=maximum
                ?result:throw new InvalidDataException("Special template integer is invalid");
        }
        // The ordinary source move supports a complete instance regardless of missing creation options; exact subtype owns its slot.
        ushort jobs=ushort.MaxValue;string usable=CommerceResourceTexts.Section(definition,"usable job");
        if(usable.Trim().Length>0)
        {
            var ordinary="[stackable type]\n`[material]` 0\n[usable job]\n"+usable+"\n";
            jobs=LocalPvfItemTemplates.Parse(id,false,ordinary,hash).UsableJobs;
        }
        var result=new LocalSpecialTemplate(id,kind,slot,kind==LocalSpecialItemKind.Pet?(ushort)0:(ushort)Read("durability",45,ushort.MaxValue),(byte)Read("minimum level",1,255),jobs,hash);
        if(!LocalSpecialAssetsRules.ValidTemplate(result))throw new InvalidDataException("Special template is invalid");return result;
    }
    public static LocalSpecialTemplate ParseGift(uint id,string definition,string hash,out long resourcePeriod,uint verifiedLifetimeSeconds=0)
    {
        definition=definition.Replace("\r","");
        var script=new GiftResourceScript(definition);string period=script.Section("usable period");resourcePeriod=0;
        if(period.Length>0 && (!long.TryParse(period,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out resourcePeriod)
            || resourcePeriod is <int.MinValue or >int.MaxValue))
            throw new InvalidDataException("Gift special relative period grammar is unsupported");
        string expiration=script.Section("expiration date");long? absolute=null;
        if(expiration.Length>0)
        {
            if(!Regex.IsMatch(expiration,@"^`\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}`$")
                || !DateTime.TryParseExact(expiration.Trim('`'),"yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture,DateTimeStyles.None,out var date))
                throw new InvalidDataException("Gift special absolute expiration grammar is unsupported");
            absolute=new DateTimeOffset(DateTime.SpecifyKind(date,DateTimeKind.Unspecified),TimeSpan.FromHours(8)).ToUnixTimeSeconds();
            if(absolute is <=0 or >int.MaxValue)throw new InvalidDataException("Gift special absolute expiration is outside the native core range");
        }
        bool daily=false;byte? weekly=null;
        if(script.Fields.Any(f=>f.Name=="daily delete item"))
        {
            if(script.Section("daily delete item")!="1")throw new InvalidDataException("Gift special daily deletion mode is unsupported");
            daily=true;
        }
        if(script.Fields.Any(f=>f.Name=="weekly delete item"))
            weekly=LocalPvfDeletionCalendar.Weekly(script.Section("weekly delete item"));
        if(script.Fields.Any(f=>f.Name=="monthly delete item"))throw new InvalidDataException("Gift special monthly deletion calendar is unverified");
        string plain=definition;
        foreach(var field in script.Fields.Where(f=>f.Name is "usable period" or "expiration date" or "daily delete item" or "weekly delete item").OrderByDescending(f=>f.Start))
            plain=plain.Remove(field.Start,field.End-field.Start);
        if(absolute.HasValue)LocalFixedExpirationPolicy.MarkFixedExpirationTemplate(id);
        if(LocalFixedExpirationPolicy.DisableFixedExpirations)absolute=null;
        var result=Parse(id,plain,hash) with {ResourceExpiration=absolute,RelativeLifetimeSeconds=verifiedLifetimeSeconds,
            DailyDeletion=daily,WeeklyDeletionDay=weekly,InitialSealed=script.Section("attach type") is "`[sealing]`" or "`[sealing trade]`"};
        if(!LocalSpecialAssetsRules.ValidTemplate(result))throw new InvalidDataException("Gift special lifetime is invalid");return result;
    }
}
