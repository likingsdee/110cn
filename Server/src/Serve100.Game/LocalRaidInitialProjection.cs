using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Serve100.Game;

/// <summary>Projection consistency only. The caller must already validate/bind
/// the image, first init payload, fresh scope/evidence/version/clock and source.
/// Domain payloads remain opaque; this is neither execution nor authentication.</summary>
internal static class LocalRaidInitialProjection
{
    private readonly record struct TimerKey(int Family,int RawA,int RawB)
    {
        internal string PropertyName => string.Join(":",Family.ToString(CultureInfo.InvariantCulture),
            RawA.ToString(CultureInfo.InvariantCulture),RawB.ToString(CultureInfo.InvariantCulture));
    }
    private readonly record struct Timer(TimerKey Key,int RawDuration,long DueTick,long Sequence);
    private readonly record struct Deferred(int Dungeon,int State,int RawDelay,long DueTick,long Sequence);
    private static InvalidDataException Invalid(string message)=>new("Initial VM projection: "+message);

    internal static void Validate(LocalRaidInitializationImage image,JsonElement plan)
    {
        if(image is null||image.Symbols.IsDefault||image.Dungeons.IsDefault||image.ClockTick<0)
            throw Invalid("validated image is required.");
        var symbols=new Dictionary<int,int>();var names=new Dictionary<int,string>();var dungeons=new Dictionary<int,int>();
        foreach(var seed in image.Symbols)
        {
            if(seed is null||seed.Symbol.Key<0||string.IsNullOrEmpty(seed.Symbol.Name)
                ||!symbols.TryAdd(seed.Symbol.Key,seed.Value)||!names.TryAdd(seed.Symbol.Key,seed.Symbol.Name))
                throw Invalid("invalid seed symbol.");
        }
        foreach(var seed in image.Dungeons)
        {
            if(seed is null||seed.Dungeon.Value<=0||(int)seed.After is <0 or >3
                ||!dungeons.TryAdd(seed.Dungeon.Value,(int)seed.After))throw Invalid("invalid seed dungeon.");
        }
        // Identity consistency within this already-bound envelope, not source
        // authentication: a new zero key must match a real action target or a
        // preceding calculated value. The image need not contain that key.
        var witnessedNames=new Dictionary<int,string>(names);
        void Witness(JsonElement symbol)
        {
            int key=Int(Field(symbol,"Key"));string name=String(Field(symbol,"Name"));
            if(key<0||witnessedNames.TryGetValue(key,out var known)&&known!=name)throw Invalid("inconsistent presence symbol witness.");
            witnessedNames[key]=name;
        }
        var actions=Field(plan,"Actions");Kind(actions,JsonValueKind.Array);
        foreach(var row in actions.EnumerateArray())
        {
            var action=Field(row,"Action");string type=String(Field(action,"Type"));
            if(type is "Serve100.Game.StageSetSymbol" or "Serve100.Game.StageAssignSymbol" or "Serve100.Game.StageSubtractSymbol")
                Witness(Field(Field(action,"Value"),"Target"));
        }
        var timers=new Dictionary<TimerKey,Timer>();var deferred=new List<Deferred>();long sequence=0;bool cleared=false;
        var requests=Field(plan,"OrderedRequests");Kind(requests,JsonValueKind.Array);
        if(requests.GetArrayLength()==0)throw Invalid("first initialization request is absent.");
        int ordinal=0;
        foreach(var request in requests.EnumerateArray())
        {
            string type=String(Field(request,"Type"));var value=Field(request,"Value");
            if(ordinal++==0)
            {if(type!="Serve100.Game.StageInitializedRequest")throw Invalid("initialization must be first.");continue;}
            if(type=="Serve100.Game.StageInitializedRequest")throw Invalid("initialization cannot repeat.");
            bool vm=type is "Serve100.Game.StageSymbolChangedRequest" or "Serve100.Game.StageSymbolPresenceRecordedRequest" or "Serve100.Game.StageDungeonStateChangedRequest"
                or "Serve100.Game.StageTimerScheduledRequest" or "Serve100.Game.StageTimerResetRequest"
                or "Serve100.Game.StageDungeonStateReservedRequest" or "Serve100.Game.StagePhaseClearedRequest";
            if(cleared&&vm)throw Invalid("typed VM change follows phase clear.");
            switch(type)
            {
                case "Serve100.Game.StageDomainSymbolValueRequest":Witness(Field(value,"Symbol"));break;
                case "Serve100.Game.StageSymbolPresenceRecordedRequest":
                {
                    var symbol=Field(value,"Symbol");int key=Int(Field(symbol,"Key"));string name=String(Field(symbol,"Name"));
                    if(Int(Field(value,"Value"))!=0||symbols.ContainsKey(key)||!witnessedNames.TryGetValue(key,out var known)||known!=name)
                        throw Invalid("presence is not one missing explicit zero with the same envelope symbol identity.");
                    names[key]=name;symbols.Add(key,0);break;
                }
                case "Serve100.Game.StageSymbolChangedRequest":
                {
                    var symbol=Field(value,"Symbol");int key=Int(Field(symbol,"Key"));string name=String(Field(symbol,"Name"));
                    int before=Int(Field(value,"Before")),after=Int(Field(value,"After"));
                    if(key<0||names.TryGetValue(key,out var known)&&known!=name||before!=symbols.GetValueOrDefault(key)||before==after)
                        throw Invalid("symbol identity or Before differs from ordered projection.");
                    names[key]=name;symbols[key]=after;break;
                }
                case "Serve100.Game.StageDungeonStateChangedRequest":
                {
                    int dungeon=Int(Field(value,"Dungeon")),before=State(Field(value,"Before")),after=State(Field(value,"After"));
                    if(!dungeons.TryGetValue(dungeon,out int current)||before!=current||before==after)
                        throw Invalid("dungeon identity or Before differs from ordered projection.");
                    dungeons[dungeon]=after;break;
                }
                case "Serve100.Game.StageTimerScheduledRequest":
                {
                    var timer=ReadTimer(Field(value,"Timer"),image.ClockTick);
                    Next(ref sequence,timer.Sequence);timers[timer.Key]=timer;break;
                }
                case "Serve100.Game.StageTimerResetRequest":timers.Remove(Key(Field(value,"Key")));break;
                case "Serve100.Game.StageDungeonStateReservedRequest":
                {
                    var reservation=ReadDeferred(Field(value,"Reservation"),image.ClockTick,dungeons);
                    Next(ref sequence,reservation.Sequence);deferred.Add(reservation);break;
                }
                case "Serve100.Game.StagePhaseClearedRequest":
                    Kind(value,JsonValueKind.Object);cleared=true;timers.Clear();deferred.Clear();break;
                // Domain effects, storage classifications and calculated-value
                // requests do not themselves mutate the kernel VM. A following
                // Changed or explicit missing-zero Presence is the actual VM step.
                default:break;
            }
        }
        var state=Field(plan,"After");
        EqualMap(symbols,ReadIntMap(Field(state,"Symbols"),false),"Symbols");
        EqualMap(dungeons,ReadIntMap(Field(state,"Dungeons"),true),"Dungeons");
        var actualTimers=new Dictionary<TimerKey,Timer>();var timerObject=Field(state,"Timers");Kind(timerObject,JsonValueKind.Object);
        foreach(var pair in timerObject.EnumerateObject())
        {
            var timer=ReadTimer(pair.Value,image.ClockTick);
            if(pair.Name!=timer.Key.PropertyName||!actualTimers.TryAdd(timer.Key,timer))throw Invalid("timer map key/value differs or duplicates.");
        }
        EqualMap(timers,actualTimers,"Timers");
        var actualDeferred=Field(state,"DeferredStates");Kind(actualDeferred,JsonValueKind.Array);
        if(!deferred.SequenceEqual(actualDeferred.EnumerateArray().Select(v=>ReadDeferred(v,image.ClockTick,dungeons))))
            throw Invalid("DeferredStates differs from ordered append projection.");
        if(Long(Field(state,"NextScheduleSequence"))!=sequence||Bool(Field(state,"Cleared"))!=cleared)
            throw Invalid("schedule sequence or cleared state differs.");
    }

    private static void Next(ref long sequence,long actual)
    {
        long expected;try{expected=checked(sequence+1);}catch(OverflowException){throw Invalid("schedule sequence overflow.");}
        if(actual!=expected)throw Invalid("schedule sequence does not follow global request order.");sequence=expected;
    }
    private static Timer ReadTimer(JsonElement value,long clock)
    {
        var key=Key(Field(value,"Key"));int duration=Int(Field(value,"RawDuration"));
        long due=Long(Field(value,"DueTick")),sequence=Long(Field(value,"Sequence"));
        if(duration<0||due<clock||sequence<=0)throw Invalid("invalid pending timer.");
        return new(key,duration,due,sequence);
    }
    private static Deferred ReadDeferred(JsonElement value,long clock,Dictionary<int,int> dungeons)
    {
        int dungeon=Int(Field(value,"Dungeon")),state=State(Field(value,"State")),delay=Int(Field(value,"RawDelay"));
        long due=Long(Field(value,"DueTick")),sequence=Long(Field(value,"Sequence"));
        if(!dungeons.ContainsKey(dungeon)||delay<0||due<clock||sequence<=0)throw Invalid("invalid pending dungeon state.");
        return new(dungeon,state,delay,due,sequence);
    }
    private static TimerKey Key(JsonElement value)
    {
        Kind(value,JsonValueKind.Array);if(value.GetArrayLength()!=3)throw Invalid("timer key requires three integers.");
        int family=Int(value[0]);if(family is <0 or >1)throw Invalid("unknown timer family.");
        return new(family,Int(value[1]),Int(value[2]));
    }
    private static Dictionary<int,int> ReadIntMap(JsonElement value,bool dungeon)
    {
        Kind(value,JsonValueKind.Object);var map=new Dictionary<int,int>();
        foreach(var pair in value.EnumerateObject())
        {
            if(!int.TryParse(pair.Name,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out int key)
                ||pair.Name!=key.ToString(CultureInfo.InvariantCulture)||key<(dungeon?1:0)
                ||!map.TryAdd(key,dungeon?State(pair.Value):Int(pair.Value)))throw Invalid("invalid or duplicate numeric dictionary key.");
        }
        return map;
    }
    private static void EqualMap<TKey,TValue>(Dictionary<TKey,TValue> expected,Dictionary<TKey,TValue> actual,string field) where TKey:notnull
    {
        if(expected.Count!=actual.Count||expected.Any(p=>!actual.TryGetValue(p.Key,out var value)||!EqualityComparer<TValue>.Default.Equals(value,p.Value)))
            throw Invalid(field+" differs from ordered request projection.");
    }
    private static JsonElement Field(JsonElement value,string name)
    {
        Kind(value,JsonValueKind.Object);JsonElement found=default;int count=0;
        foreach(var property in value.EnumerateObject())if(property.NameEquals(name)){found=property.Value;count++;}
        if(count!=1)throw Invalid("missing or duplicate "+name+".");return found;
    }
    private static void Kind(JsonElement value,JsonValueKind kind)
    {if(value.ValueKind!=kind)throw Invalid("unexpected JSON kind; expected "+kind+".");}
    private static int Int(JsonElement value)
    {if(value.ValueKind!=JsonValueKind.Number||!value.TryGetInt32(out int number))throw Invalid("integer required.");return number;}
    private static long Long(JsonElement value)
    {if(value.ValueKind!=JsonValueKind.Number||!value.TryGetInt64(out long number))throw Invalid("long integer required.");return number;}
    private static int State(JsonElement value)
    {int state=Int(value);if(state is <0 or >3)throw Invalid("unknown dungeon state.");return state;}
    private static string String(JsonElement value)
    {Kind(value,JsonValueKind.String);return value.GetString() is {Length:>0} text?text:throw Invalid("nonempty string required.");}
    private static bool Bool(JsonElement value)
    {if(value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))throw Invalid("boolean required.");return value.GetBoolean();}
}
