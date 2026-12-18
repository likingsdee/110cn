using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalGmWeiyangOption(byte TypeId,string Key,string Label,int Minimum,int Maximum);
public sealed record LocalGmWeiyangSlot(byte MountingId,string Label,ImmutableArray<LocalGmWeiyangOption> Options);
public sealed record LocalGmWeiyangTemplate(uint TemplateId,byte SubType,byte Rarity,
    ImmutableArray<LocalGmWeiyangSlot> Slots,string ResourceHash);

/// <summary>Explicit operator customization. It is neither a random drop nor a historical recipe upgrade.</summary>
public sealed class LocalGmWeiyangMailRules(ILocalWeiyangOddCatalog odd,ILocalWeiyangAssetCatalog assets)
{
    public const string Policy="AuthorizedLocalGmWeiyangMail/v1";

    // This query deliberately needs only the small odd catalog, not all compass/dungeon creation resources.
    public static LocalGmWeiyangTemplate Describe(ILocalWeiyangOddCatalog catalog,uint templateId)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        var template=catalog.GetTemplate(templateId)??throw Bad("Custom odd template is not registered");
        var positions=new LocalWeiyangOddPlanner(catalog).GetGenerationSlots(templateId);
        var resources=catalog.GetOptionResources();var compound=catalog.GetCompoundResources();
        RequireSource(template.Source);RequireSource(resources.Source);RequireSource(compound.Source);
        if(resources.OddPowerSeparation<=0||resources.Definitions is null)throw Bad("Custom odd definitions are incomplete");
        var slots=positions.Select(slot=>
        {
            if(!LocalWeiyangOddNativeTypes.TryGetMounting(slot,out byte mounting))throw Bad("Custom odd color is unknown");
            var options=resources.Definitions.OrderBy(pair=>pair.Key.Key,StringComparer.Ordinal)
                .Where(pair=>pair.Key.Slot==slot).Select(pair=>
                {
                    var definition=pair.Value;RequireSource(definition.Source);
                    if(definition.Key!=pair.Key.Key||definition.MountingSlot!=slot||definition.NativeColumns.Length!=7
                        ||definition.NativeColumns[0]>definition.NativeColumns[1]
                        ||catalog.GetOption(definition.Key,slot)!=definition)
                        throw Bad("Custom odd definition is inconsistent");
                    if(!LocalWeiyangOddNativeTypes.TryGetTypeId(definition.Key,out byte type))return null;
                    int minimum=Math.Max(definition.NativeColumns[0],mounting==0?-128:1);
                    int maximum=Math.Min(definition.NativeColumns[1],mounting==0?127:255);
                    return minimum>maximum||minimum==0&&maximum==0?null
                        :new LocalGmWeiyangOption(type,definition.Key,definition.Key,minimum,maximum);
                }).OfType<LocalGmWeiyangOption>().OrderBy(option=>option.TypeId).ToImmutableArray();
            if(options.IsEmpty||options.Select(option=>option.TypeId).Distinct().Count()!=options.Length)
                throw Bad("Custom odd color has no unambiguous executable options");
            return new LocalGmWeiyangSlot(mounting,slot,options);
        }).ToImmutableArray();
        string hash=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
            {Policy,Template=template,Slots=slots,OptionsSource=resources.Source,CompoundSource=compound.Source})));
        return new(templateId,template.SubType,template.Rarity,slots,hash);
    }

    public static LocalGmWeiyangMailSpec ParseOptions(ILocalWeiyangOddCatalog catalog,uint templateId,string options)
    {
        var slots=Describe(catalog,templateId).Slots;
        var pairs=options.Split(',',StringSplitOptions.TrimEntries);
        if(pairs.Length!=slots.Length || pairs.Length is <1 or >4)throw Bad("玉石词条数量与模板不符");
        var selected=new LocalWeiyangOddOption?[4];
        for(int index=0;index<pairs.Length;index++)
        {
            var pair=pairs[index].Split(':',StringSplitOptions.TrimEntries);
            if(pair.Length!=2 || !byte.TryParse(pair[0],out var type) || !int.TryParse(pair[1],out var value)
                || value==0 || !slots[index].Options.Any(option=>option.TypeId==type && value>=option.Minimum && value<=option.Maximum))
                throw Bad("玉石词条类型或数值不在该槽允许范围内");
            selected[index]=new(type,value,slots[index].MountingId);
        }
        return new(new(selected[0],selected[1],selected[2],selected[3]));
    }

    public LocalItemTemplate Template(uint templateId)
    {
        var description=Describe(odd,templateId);
        var source=odd.GetTemplate(templateId)!;
        var template=assets.Get(templateId)??throw Bad("Custom odd creation template is unavailable");
        byte mask=description.Slots.Aggregate((byte)0,(value,slot)=>(byte)(value|1<<slot.MountingId));
        if(template.TemplateId!=templateId||template.Kind!=LocalItemKind.WeiyangOdd||!LocalWeiyangAssetRules.ValidTemplate(template)
            ||template.ResourceHash!=source.Source.Hash||template.Weiyang is not {} metadata
            ||metadata.NativeSubType!=description.SubType||metadata.Rarity!=description.Rarity
            ||metadata.AttachType!=source.AttachType||metadata.MountingMask!=mask)
            throw Bad("Custom odd creation template differs from its prepared native facts");
        return template;
    }

    public string ResourceHash(LocalGmMailGrantCommand command)
    {
        Validate(command);return Describe(odd,command.TemplateId).ResourceHash;
    }

    public void Validate(LocalGmMailGrantCommand command)
    {
        if(command.Weiyang?.State is not {} state||command.Count is <1 or >100||command.OperationId==Guid.Empty)
            throw Bad("Custom odd mail requires complete selected options and 1 to 100 individual attachments");
        _=Template(command.TemplateId);var description=Describe(odd,command.TemplateId);
        LocalWeiyangOddOption?[] options=[state.First,state.Second,state.Third,state.Fourth];
        for(int index=0;index<options.Length;index++)
        {
            if(index>=description.Slots.Length)
            {if(options[index] is not null)throw Bad("Custom odd option count differs from its native template");continue;}
            var option=options[index]??throw Bad("Custom odd requires every native option position");
            var slot=description.Slots[index];var definition=slot.Options.SingleOrDefault(value=>value.TypeId==option.TypeId);
            if(option.MountingId!=slot.MountingId||definition is null||option.Value==0
                ||option.Value<definition.Minimum||option.Value>definition.Maximum)
                throw Bad("Custom odd type, color or native integer value is invalid");
        }
    }

    public ImmutableArray<LocalAssetGrant> CreateGrants(LocalGmMailGrantCommand command)
    {
        Validate(command);var template=Template(command.TemplateId);
        var grant=LocalWeiyangAssetRules.OddGrant(template,command.Weiyang!.State,
            template.Weiyang!.AttachType=="[trade]"?"trade":"seal");
        return Enumerable.Repeat(grant,checked((int)command.Count)).ToImmutableArray();
    }

    private static void RequireSource(LocalWeiyangOddSource source)
    {
        if(string.IsNullOrWhiteSpace(source.Path)||!LocalWeiyangSampling.IsHash(source.Hash))
            throw Bad("Custom odd resource source is incomplete");
    }
    private static InvalidDataException Bad(string message)=>new(message);
}
