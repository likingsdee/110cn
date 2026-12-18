using System.Collections.Immutable;

namespace Serve100.Game;

internal sealed record LocalDungeonMerchantSummon(Guid RunId,byte X,byte Y,uint MapId,long UsedAt);

public static class LocalDungeonMerchantSummons
{
    public const uint Item = 2600154, Npc = 1000, Shop = 1000, DurationMilliseconds = 300000;
    public const byte MinimumLevel = 45;
    public static ImmutableHashSet<uint> Dungeons { get; } =
        ImmutableHashSet.Create(9650u).Union(Enumerable.Range(400000147,14).Select(id=>(uint)id))
            .Union(Enumerable.Range(400000897,20).Select(id=>(uint)id));

    internal static void Validate(LocalPotionDefinition potion)
    {
        if (potion.TemplateId != Item && !potion.NativeDelilahSummon)
            return;
        if (potion.TemplateId != Item || !potion.NativeDelilahSummon || potion.Dungeons is null || !potion.Dungeons.SetEquals(Dungeons)
            || potion.MinimumLevel != MinimumLevel || potion.MaximumLevel != byte.MaxValue || potion.UsableJobs != ushort.MaxValue
            || potion.CooldownMilliseconds != DurationMilliseconds || potion.CooldownGroup != LocalPotionNativeApcSummon.SharedCooldownGroup
            || potion.Hp is not null || potion.Mp is not null || potion.NativeApcSummon is not null
            || potion.NativeAnyStatusRecoveryLevel is not null || potion.NativeSelfStatusRecovery is not null
            || potion.NativeSelfStats is not null || potion.NativeSelfStatChanges is not null || potion.AlchemistEffect is not null
            || potion.WeeklyDeletionDay is not null || potion.WatcherGaugeAward != 0 || potion.PrionEntries != 0 || potion.WisdomEntries != 0)
            throw new InvalidDataException("Delilah requires her complete native merchant summon resource");
    }

    internal static LocalDungeonState Authorize(LocalAccountSnapshot account,LocalDungeonState run,long now)
    {
        var room = EligibleRoom(account,run,null)
            ?? throw new InvalidDataException("Delilah requires her authorized living and loaded dungeon room");
        return run with { MerchantSummon = new(run.RunId,room.X,room.Y,room.MapId,now) };
    }

    internal static LocalDungeonRoom? CurrentRoom(LocalAccountSnapshot account,LocalDungeonState? run,LocalTownRecovery? recovery,long now)
    {
        var room = EligibleRoom(account,run,recovery);
        if (room is null || run?.MerchantSummon is not {} summon || summon.RunId != run.RunId
            || summon.X != room.X || summon.Y != room.Y || summon.MapId != room.MapId
            || summon.UsedAt <= 0 || now < summon.UsedAt || now - summon.UsedAt >= DurationMilliseconds)
            return null;
        return room;
    }

    private static LocalDungeonRoom? EligibleRoom(LocalAccountSnapshot account,LocalDungeonState? run,LocalTownRecovery? recovery)
        => run is {SharedPartyGeneration:var generation,PartyMemberCount:1,Definition:{ } dungeon}
            && generation == Guid.Empty && Dungeons.Contains(dungeon.Id)
            ? LocalDungeonCommerceRules.LoadedRoom(account,run,recovery) : null;
}
