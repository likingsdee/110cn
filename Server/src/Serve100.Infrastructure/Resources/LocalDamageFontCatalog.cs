using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed class LocalDamageFontCatalog(PvfResourceProvider provider,LocalPvfItemTemplates? itemTemplates=null):ILocalDamageFontCatalog
{
    private readonly CommerceResourceTexts _resources=new(provider);
    private readonly LocalPvfItemTemplates _items=itemTemplates??new(provider);
    private readonly object _gate=new();
    private ImmutableDictionary<uint,LocalDamageFontDefinition> _definitions=ImmutableDictionary<uint,LocalDamageFontDefinition>.Empty;
    public LocalDamageFontDefinition? Get(uint source)
    {
        if(_definitions.TryGetValue(source,out var found))return found;
        if(!_resources.BudgetPolicy.IsClient110)return null;
        lock(_gate)
        {
            if(_definitions.TryGetValue(source,out found))return found;
            string? path=_resources.TryResolve("stackable",source);
            if(path is null)return null;
            try
            {
                string text=_resources.Text(path),hash=_resources.Hash(path);
                var definition=LocalDamageFontRules.SourceSkin(source)==0
                    ?ParseClient110DamageFont(source,text,hash)
                    :Parse(source,text,hash,isClient110:true);
                if(definition is null)return null;
                string? skinPath=_resources.TryResolve("skin",definition.Skin);
                if(skinPath is null)return null;
                var skin=new GiftResourceScript(_resources.Text(skinPath));
                if(skin.Section("type")!="`damage font`")return null;
                _definitions=_definitions.SetItem(source,definition);
                return definition;
            }
            catch(InvalidDataException) { return null; }
            catch(IOException) { return null; }
        }
    }
    private LocalDamageFontDefinition? ParseClient110DamageFont(uint source,string text,string hash)
    {
        var script=new GiftResourceScript(text);
        uint skin=ReadSkin(script);
        if(!LocalDamageFontRules.Client110VoucherSkin(skin))return null;
        if(!script.Section("stackable type").StartsWith("`[waste]`",StringComparison.Ordinal))return null;
        if(_items.Get(source) is not {} template||template.ResourceHash!=hash
            ||template.Kind!=LocalItemKind.Stackable||template.FirstBagSlot!=65||template.LastBagSlot!=120)return null;
        var places=ReadPlaces(script)
            .Where(place=>place is "village" or "seria room" or "dont use assult")
            .ToImmutableArray();
        if(places.IsEmpty)places=["village","seria room"];
        return new(template,skin,places){VerifiedClient110DamageFont=true};
    }
    public int Prepare()
    {
        bool isClient110=_resources.BudgetPolicy.IsClient110;
        var builtIn=new GiftResourceScript(_resources.Text(_resources.Resolve("skin",1)));
        if(builtIn.Section("type")!="`damage font`")throw new InvalidDataException("Native font1 is not the registered built-in damage font");
        var next=ImmutableDictionary.CreateBuilder<uint,LocalDamageFontDefinition>();
        foreach(uint id in new uint[]{490708638,490708639,490709232,490018228,490020090,490021214})
        {
            string? path=_resources.TryResolve("stackable",id);
            if(path is null&&id is 490018228 or 490020090 or 490021214)continue;
            if(path is null)
            {
                if(isClient110)continue;
                throw new InvalidDataException("Damage-font source is absent");
            }
            try
            {
                var definition=Parse(id,_resources.Text(path),_resources.Hash(path),isClient110);
                var skin=new GiftResourceScript(_resources.Text(_resources.Resolve("skin",definition.Skin)));
                string expectedType=id switch {490018228 or 490021214=>"`party frame`",490020090=>"`skill cutscene`",_=>"`damage font`"};
                if(skin.Section("type")!=expectedType||id is 490018228 or 490021214&&skin.Section("sub type")!="`party request frame`")throw new InvalidDataException("Damage-font target is not registered as a native font skin");
                next.Add(id,definition);
            }
            catch(InvalidDataException) when(isClient110)
            {
                // Keep remaining 110CN skin vouchers available instead of degrading the entire catalog.
            }
        }
        _definitions=next.ToImmutable();return _definitions.Count;
    }
    public static LocalDamageFontDefinition Parse(uint id,string text,string hash,bool isClient110=false)
    {
        var script=new GiftResourceScript(text);
        uint skin=ReadSkin(script);
        if(!isClient110&&LocalDamageFontRules.SourceSkin(id)!=skin)
            throw new InvalidDataException("Damage-font source does not match its complete festival skin action");
        // The ordinary acquisition parser validates every field and the Summer
        // token's exact repeated place blocks; use never changes the source PVF.
        LocalItemTemplate template;
        try
        {
            template=LocalPvfGiftItemTemplates.Parse(id,false,text,hash);
        }
        catch(InvalidDataException) when(isClient110)
        {
            byte minLevel=1;
            if(int.TryParse(CommerceResourceTexts.Section(text,"minimum level").Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out int lv)&&lv is >=1 and <=110)
                minLevel=(byte)lv;
            uint stackLimit=1;
            if(uint.TryParse(CommerceResourceTexts.Section(text,"stack limit").Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out uint sl)&&sl is >=1 and <=1000000)
                stackLimit=sl;
            template=new LocalItemTemplate(id,LocalItemKind.Stackable,65,120,ushort.MaxValue,stackLimit,0,minLevel,ushort.MaxValue,hash)
            {
                PvfGiftItem=true
            };
        }
        var places=ReadPlaces(script);
        if(template.Kind!=LocalItemKind.Stackable||template.FirstBagSlot!=65||template.LastBagSlot!=120
            ||script.Section("action target")!="`[character]`"||script.Section("action expiration info")!="`[unlimit]`"
            ||places.IsDefaultOrEmpty||places.Any(place=>place is not ("village" or "seria room" or "dont use assult")))
            throw new InvalidDataException("Damage-font source lacks its permanent character qualification");
        return new(template,skin,places);
    }
    private static uint ReadSkin(GiftResourceScript script)
    {
        var action=Regex.Match(script.Section("action type"),@"^`\[add skin storage\]`\s+([1-9]\d*)$",RegexOptions.CultureInvariant);
        if(!action.Success||!uint.TryParse(action.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint skin))
            throw new InvalidDataException("Damage-font source does not match its complete festival skin action");
        return skin;
    }
    private static ImmutableArray<string> ReadPlaces(GiftResourceScript script)
        =>script.Fields.Where(field=>field.Name=="action usable place").SelectMany(field=>Regex.Matches(field.Value,@"`\[([^\]]+)\]`")
            .Select(match=>match.Groups[1].Value)).Distinct().ToImmutableArray();
}
