using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Only level-one base inputs from fae508c CharacterStatCatalog; no skills/items/growth gameplay.</summary>
public sealed class LocalCharacterTemplates(PvfResourceProvider resources) : ILocalCharacterTemplates
{
    private readonly object _gate=new();
    private ImmutableDictionary<byte,LocalCharacterTemplate>? _templates;
    private static readonly (string Tag,string Key)[] Fields =
    [
        ("HP MAX","hp_max"),("MP MAX","mp_max"),("physical attack","strength"),("physical defense","vitality"),
        ("magical attack","intelligence"),("magical defense","spirit"),("fire resistance","fire_resistance"),
        ("water resistance","water_resistance"),("dark resistance","dark_resistance"),("light resistance","light_resistance"),
        ("inventory limit","inventory_limit"),("HP regen speed","hp_regen_speed"),("MP regen speed","mp_regen_speed"),
        ("move speed","move_speed"),("attack speed","attack_speed"),("cast speed","cast_speed"),
        ("hit recovery","hit_recovery"),("jump power","jump_power"),("weight","weight")
    ];
    public LocalCharacterTemplate? Get(byte job)
    {
        lock (_gate)
        {
            _templates ??= Load();
            return _templates.GetValueOrDefault(job);
        }
    }
    public int Prepare() { lock(_gate) {_templates ??=Load();return _templates.Count;} }
    private ImmutableDictionary<byte,LocalCharacterTemplate> Load()
    {
        var index=resources.ReadIndex("character",resources.BudgetPolicy.MaxListBytes);
        var templates=ImmutableDictionary.CreateBuilder<byte,LocalCharacterTemplate>();
        foreach(var row in index.Entries)
        {
            if(row.Key<0||row.Key>resources.BudgetPolicy.MaxJobId)continue;
            byte job=(byte)row.Key;
            string path=row.Value;
            if(!path.StartsWith("character/",StringComparison.OrdinalIgnoreCase) || path.Contains(':')
                || path.Any(char.IsControl) || path.Split('/').Any(x=>x is "" or ".." or "."))
                throw new InvalidDataException("Character list path leaves its resource namespace");
            string text=resources.ReadText(path,resources.BudgetPolicy.MaxScriptBytes);
            templates.Add(job,Parse(job,text));
        }
        if(templates.Count==0)throw new InvalidDataException("Matching PVF has no supported character templates");
        return templates.ToImmutable();
    }
    public static LocalCharacterTemplate Parse(byte job,string text)
    {
        var initial=Regex.Match(text,@"\[initial value\]([\s\S]*?)(?=\[growtype \d+\]|\[awakening \d+\]|$)",RegexOptions.IgnoreCase);
        if(!initial.Success)throw new InvalidDataException("Character template lacks initial value block");
        var values=ImmutableDictionary.CreateBuilder<string,long>(StringComparer.Ordinal);
        foreach(var (tag,key) in Fields)
        {
            var match=Regex.Match(initial.Groups[1].Value,@"\["+Regex.Escape(tag)+@"\]\s*(-?\d+(?:\.\d+)?)",RegexOptions.IgnoreCase);
            if(!match.Success && key is "hp_max" or "mp_max" or "strength" or "vitality" or "intelligence" or "spirit")
                throw new InvalidDataException("Character template lacks required field: "+tag);
            values.Add(key,match.Success ? checked((long)decimal.Truncate(decimal.Parse(match.Groups[1].Value,CultureInfo.InvariantCulture)*10)) : 0);
        }
        // Explicit inherited local baseline policy, not a client-derived premium entitlement.
        values["hp_max"]=checked(values["hp_max"]+9800);
        values["mp_max"]=checked(values["mp_max"]+10500);
        foreach(var (key,value) in values)
        {
            bool signed=key.EndsWith("_resistance",StringComparison.Ordinal);
            long max=key is "hp_max" or "mp_max" or "inventory_limit" or "move_speed" or "weight" ? uint.MaxValue : signed ? short.MaxValue : ushort.MaxValue;
            if(value<(signed ? short.MinValue : 0) || value>max)throw new InvalidDataException("Character stat exceeds wire boundary: "+key);
        }
        return new(job,new LocalCharacterStats(values.ToImmutable()),Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))));
    }
}
