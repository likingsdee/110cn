using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace Serve100.Infrastructure.Resources;

/// <summary>
/// Monster templates may declare a `[monster object type]` row. Such rows are map objects
/// reached through the monster index - for example the `[ridable object]` AT-5T walker - and
/// not creatures: they are never killed, so they must not take part in a room's blocking
/// clear contract. Absence of the row means an ordinary monster.
/// </summary>
public sealed class LocalMonsterObjectTypes
{
    private const int Budget=64*1024;
    private readonly PvfResourceProvider _resources;
    private readonly IReadOnlyDictionary<long,string> _monsters;
    private readonly ConcurrentDictionary<uint,string?> _cache=new();
    public LocalMonsterObjectTypes(PvfResourceProvider resources,IReadOnlyDictionary<long,string> monsters)
    {_resources=resources;_monsters=monsters;}
    /// <summary>Returns the declared object type token, or null for an ordinary monster template.</summary>
    public string? Lookup(uint code)=>_cache.GetOrAdd(code,Read);
    private string? Read(uint code)
    {
        if(!_monsters.TryGetValue(code,out string? path))return null;
        string text;
        try{text=_resources.ReadText(path,Budget);}catch(InvalidDataException){return null;}
        Match match=Regex.Match(text,@"(?m)^\[monster object type\]\s*\r?\n\s*`([^`]+)`");
        return match.Success?match.Groups[1].Value:null;
    }
}
