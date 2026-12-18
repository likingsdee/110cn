using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace Serve100.Game;

// References into one immutable receipt root, never another fact owner. Weak
// keys release cold roots; values contain no snapshot/root/previous-index link.
public static class LocalDungeonReceiptHistory
{
    internal sealed record Death(LocalRewardReceipt Receipt,LocalDungeonDeathReceiptInput Input);
    private sealed record DeathIndex(ImmutableDictionary<uint,ImmutableDictionary<string,Death>> Codes,
        InvalidDataException? Failure=null);
    private sealed record PassiveIndex(ImmutableDictionary<string,ImmutableDictionary<string,LocalRewardReceipt>> Sources);
    private static readonly ConditionalWeakTable<ImmutableDictionary<string,LocalRewardReceipt>,DeathIndex> Deaths=new();
    private static readonly ConditionalWeakTable<ImmutableDictionary<string,LocalRewardReceipt>,PassiveIndex> Passives=new();

    internal static IEnumerable<Death> ForCode(ImmutableDictionary<string,LocalRewardReceipt> receipts,uint code)
    {
        var index=Deaths.GetValue(receipts,BuildDeaths);
        if(index.Failure is {} failure)throw new InvalidDataException(failure.Message,failure.InnerException);
        return index.Codes.TryGetValue(code,out var values)?values.Values:[];
    }

    internal static ImmutableDictionary<string,LocalRewardReceipt> ForPassive(
        ImmutableDictionary<string,LocalRewardReceipt> receipts,string baseKey)
    {
        var index=Passives.GetValue(receipts,BuildPassives);
        return index.Sources.GetValueOrDefault(baseKey)??ImmutableDictionary<string,LocalRewardReceipt>.Empty;
    }

    internal static void Advance(ImmutableDictionary<string,LocalRewardReceipt> before,
        ImmutableDictionary<string,LocalRewardReceipt> next,ImmutableArray<LocalRewardReceipt> changes)
    {
        if(ReferenceEquals(before,next))return;
        if(Deaths.TryGetValue(before,out var deaths))
        {
            foreach(var receipt in changes)deaths=AddDeath(deaths,receipt.Key,receipt);
            _=Deaths.GetValue(next,_=>deaths);
        }
        if(Passives.TryGetValue(before,out var passives))
        {
            foreach(var receipt in changes)passives=AddPassive(passives,receipt.Key,receipt);
            _=Passives.GetValue(next,_=>passives);
        }
    }

    private static DeathIndex BuildDeaths(ImmutableDictionary<string,LocalRewardReceipt> receipts)
    {
        var index=new DeathIndex(ImmutableDictionary<uint,ImmutableDictionary<string,Death>>.Empty);
        foreach(var pair in receipts)index=AddDeath(index,pair.Key,pair.Value);
        return index;
    }
    private static DeathIndex AddDeath(DeathIndex index,string key,LocalRewardReceipt receipt)
    {
        if(!receipt.Key.StartsWith("dungeon-death:",StringComparison.Ordinal))return index;
        LocalDungeonDeathReceiptInput input;
        try{input=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(receipt.Input)
            ??throw new InvalidDataException("First-hunt historical death input is absent");}
        catch(Exception error) when(error is JsonException or InvalidDataException)
        {return index with {Failure=index.Failure??new InvalidDataException("First-hunt historical death input is malformed",error)};}
        var bucket=index.Codes.GetValueOrDefault(input.Code)??ImmutableDictionary<string,Death>.Empty;
        return index with {Codes=index.Codes.SetItem(input.Code,bucket.SetItem(key,new(receipt,input)))};
    }
    private static PassiveIndex BuildPassives(ImmutableDictionary<string,LocalRewardReceipt> receipts)
    {
        var index=new PassiveIndex(ImmutableDictionary<string,ImmutableDictionary<string,LocalRewardReceipt>>.Empty);
        foreach(var pair in receipts)index=AddPassive(index,pair.Key,pair.Value);
        return index;
    }
    private static PassiveIndex AddPassive(PassiveIndex index,string key,LocalRewardReceipt receipt)
    {
        if(!key.StartsWith("dungeon-passive-death:",StringComparison.Ordinal))return index;
        int separator=-1;
        for(int i=0;i<6;i++)
        {
            separator=key.IndexOf(':',separator+1);
            if(separator<0)return index; // Unique, unsuffixed object deaths use direct lookup.
        }
        string source=key[..separator];
        var bucket=index.Sources.GetValueOrDefault(source)??ImmutableDictionary<string,LocalRewardReceipt>.Empty;
        return index with {Sources=index.Sources.SetItem(source,bucket.SetItem(key,receipt))};
    }
}
