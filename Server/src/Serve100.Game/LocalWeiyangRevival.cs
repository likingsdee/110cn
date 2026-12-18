using System.Globalization;

namespace Serve100.Game;

public static class LocalWeiyangRevivalRules
{
    public static int MemberLimit(LocalWeiyangBuffResource buff)
    {
        if(buff.Kind!="LimitMemberCoinLimit"||buff.NativeTokens is not ["LimitMemberCoinLimit",var value,"0",var display]
            ||!int.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out int limit)||limit is <0 or >ushort.MaxValue
            ||!uint.TryParse(display,NumberStyles.None,CultureInfo.InvariantCulture,out _)
            ||!LocalWeiyangSampling.IsHash(buff.Source.Sha256)||string.IsNullOrWhiteSpace(buff.Source.Path))
            throw new InvalidDataException("Weiyang member coin limit lacks its exact prepared buff source");
        return limit;
    }

    public static int? SharedLimit(LocalDungeonState run)=>run.WeiyangEntry?.RunPlan.Resources.Dungeon.SourceCoinLimit;
    public static int? PersonalLimit(LocalDungeonState run)
    {
        var buffs=run.WeiyangEntry?.RunPlan.Resources.RevivalBuffs??default;
        if(buffs.IsDefaultOrEmpty)return null;
        var ticket=run.WeiyangEntry!.Compass.Attributes.WeiyangCompass
            ??throw new InvalidDataException("Weiyang revival limit has no frozen compass");
        if(buffs.Any(buff=>!ticket.BuffIds().Contains(checked((byte)buff.Id)))||buffs.Select(buff=>buff.Id).Distinct().Count()!=buffs.Length)
            throw new InvalidDataException("Weiyang revival buff differs from the admitted ticket");
        return buffs.Min(MemberLimit);
    }

    public static LocalRevivalAllowance? DeathAllowance(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run,bool shared)
    {
        try
        {
            int? limit=shared?SharedLimit(run):PersonalLimit(run);
            return limit is {} maximum?new(maximum,Used(account,assets,run)):null;
        }
        catch(InvalidDataException){return null;}
    }

    public static int Used(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run)
    {
        _=LocalWeiyangEntryRules.RequireCommitted(account,assets,run);
        LocalWeiyangRunPlanner.RequireFrozenSignature(run.WeiyangEntry!.RunPlan);
        string prefix=$"revive:{run.RunId:N}:";int used=0;
        foreach(var pair in assets.Receipts.Where(pair=>pair.Key.StartsWith(prefix,StringComparison.Ordinal)))
        {
            var receipt=pair.Value;
            if(receipt.Result=="sacred-blessing;coin:0;hp/mp:one-third")continue;
            if(!uint.TryParse(pair.Key.AsSpan(prefix.Length),NumberStyles.None,CultureInfo.InvariantCulture,out uint cycle)
                ||cycle==0||cycle>run.DeathCycle||pair.Key!=prefix+cycle.ToString(CultureInfo.InvariantCulture)
                ||receipt.Key!=pair.Key||receipt.Result!="coin:-1;hp/mp:maximum"
                ||receipt.Revision<=assets.Receipts[LocalWeiyangEntryRules.Key(run.RunId)].Revision||receipt.Revision>assets.Revision
                ||!receipt.Grants.IsEmpty||!assets.Receipts.TryGetValue($"death:{run.RunId:N}:{cycle}",out var death)
                ||death.Result!="self-forfeit-hp0"||death.Input!=receipt.Input||death.Revision>=receipt.Revision)
                throw new InvalidDataException("Weiyang coin usage lacks its paired committed player death");
            used=checked(used+1);
        }
        return used;
    }
}
