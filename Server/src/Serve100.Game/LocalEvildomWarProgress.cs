using System.Collections.Immutable;
using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Serve100.Game;

public enum LocalEvildomWarDungeonAttribute {Key,Seal,Sword,Shield,Final}
public sealed record LocalEvildomWarRoute(uint DungeonId,uint ActualDungeonId,LocalEvildomWarDungeonAttribute Attribute,
    bool Cleared=false,string? ClearReceipt=null)
{
    public Guid ClearedScene {get;init;}
}
public sealed record LocalEvildomWarProgress(Guid ChallengeId,ushort Mode,uint Seed,string ResourceHash,
    long StartedAtTimestamp,long TimestampFrequency,int LimitTimeSeconds,ImmutableArray<LocalEvildomWarRoute> Dungeons,
    uint? SelectedDungeon=null,Guid SceneRunId=default,bool Completed=false)
{
    public int SwordBuffPercent {get;init;}
    public int ShieldBuffPercent {get;init;}
    public uint CompletedElapsedMilliseconds {get;init;}
    public ImmutableHashSet<Guid> UsedScenes {get;init;}=ImmutableHashSet<Guid>.Empty;
}

public static class LocalEvildomWarProgressRules
{
    public const string HiddenPolicy="evildom-hidden:key-seal:1000-of-10000:v1";
    public static LocalEvildomWarProgress StartLocalPolicy(LocalEvildomWarModeDefinition mode,Guid id,uint seed,long started,long frequency)
    {
        var plain=Start(mode,id,seed,started,frequency);
        var hidden=plain.Dungeons.Where(r=>r.Attribute is LocalEvildomWarDungeonAttribute.Key or LocalEvildomWarDungeonAttribute.Seal)
            .Where(r=>HiddenDraw(seed,r.DungeonId)<1000).Select(r=>r.DungeonId).ToImmutableArray();
        return Start(mode,id,seed,started,frequency,hidden);
    }
    // A versioned local policy. Hash rejection sampling preserves a full 10,000
    // point range; the seed and source slot freeze each decision before entry.
    private static uint HiddenDraw(uint seed,uint slot)
    {
        Span<byte> input=stackalloc byte[12];
        BinaryPrimitives.WriteUInt32LittleEndian(input,seed);
        BinaryPrimitives.WriteUInt32LittleEndian(input[4..],slot);
        for(uint counter=0;;counter++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(input[8..],counter);
            uint value=BinaryPrimitives.ReadUInt32LittleEndian(SHA256.HashData(input));
            if(value<4294960000U)return value%10000;
        }
    }

    public static LocalEvildomWarProgress Start(LocalEvildomWarModeDefinition mode,Guid id,uint seed,long started,long frequency,
        ImmutableArray<uint> hiddenSources=default)
    {
        if(mode is null||id==Guid.Empty||started<0||frequency<=0||mode.Mode is not (0 or 1 or 2 or 4 or 6)
            ||mode.Rules.LimitTimeSeconds<=0||mode.Dungeons.IsDefault||mode.Dungeons.Length!=5
            ||mode.Dungeons.Count(d=>d.RawFlag==1)!=1||mode.Dungeons.Any(d=>d.RawFlag is not (0 or 1))
            ||mode.Dungeons.Select(d=>d.DungeonId).Distinct().Count()!=5
            ||mode.Dungeons.Any(d=>d.DungeonId==0||d.DungeonId!=d.Dungeon.Id)
            ||mode.HiddenDungeon.DungeonId==0||mode.Dungeons.Any(d=>d.DungeonId==mode.HiddenDungeon.DungeonId)
            ||mode.SourceHash is not {Length:64}||mode.SourceHash.Any(c=>!Uri.IsHexDigit(c)))
            throw new InvalidDataException("Evildom layout requires one complete frozen five-dungeon mode and a unique challenge");
        LocalEvildomWarDungeonAttribute[] attributes=[LocalEvildomWarDungeonAttribute.Key,LocalEvildomWarDungeonAttribute.Seal,
            LocalEvildomWarDungeonAttribute.Sword,LocalEvildomWarDungeonAttribute.Shield];
        // This server's seeded permutation is frozen once for the challenge.
        // It does not claim to reproduce the commercial server's random stream.
        uint random=seed^0x9E3779B9U;
        for(int i=attributes.Length-1;i>0;i--)
        {
            random^=random<<13;random^=random>>17;random^=random<<5;
            int j=(int)(random%(uint)(i+1));(attributes[i],attributes[j])=(attributes[j],attributes[i]);
        }
        var hidden=hiddenSources.IsDefault?ImmutableHashSet<uint>.Empty:hiddenSources.ToImmutableHashSet();
        if(!hiddenSources.IsDefault&&hidden.Count!=hiddenSources.Length)
            throw new InvalidDataException("Evildom hidden-route decisions cannot repeat");
        int at=0;var routes=mode.Dungeons.Select(d=>new LocalEvildomWarRoute(d.DungeonId,
            hidden.Contains(d.DungeonId)?mode.HiddenDungeon.DungeonId:d.DungeonId,
            d.RawFlag==1?LocalEvildomWarDungeonAttribute.Final:attributes[at++])).ToImmutableArray();
        if(hidden.Any(id=>!routes.Any(d=>d.DungeonId==id&&d.Attribute is LocalEvildomWarDungeonAttribute.Key or LocalEvildomWarDungeonAttribute.Seal)))
            throw new InvalidDataException("Evildom hidden decisions must retain an existing key or seal source");
        return new(id,mode.Mode,seed,mode.SourceHash,started,frequency,mode.Rules.LimitTimeSeconds,routes)
        {
            SwordBuffPercent=mode.Mode==4?mode.Rules.ChallengeSwordDungeonBuffRate:mode.Rules.SwordDungeonBuffRate,
            ShieldBuffPercent=mode.Mode==4?mode.Rules.ChallengeShieldDungeonBuffRate:mode.Rules.ShieldDungeonBuffRate
        };
    }
    public static int RemainingSeconds(LocalEvildomWarProgress progress,long observed)
    {
        if(progress.TimestampFrequency<=0||progress.StartedAtTimestamp<0||observed<progress.StartedAtTimestamp
            ||progress.LimitTimeSeconds<=0)throw new InvalidDataException("Evildom elapsed time requires its monotonic challenge clock");
        decimal remaining=(decimal)progress.LimitTimeSeconds-((decimal)observed-progress.StartedAtTimestamp)/progress.TimestampFrequency;
        return remaining<=0?0:checked((int)decimal.Ceiling(remaining));
    }
    public static LocalEvildomWarProgress Enter(LocalEvildomWarProgress progress,uint dungeon,Guid scene,long observed)
    {
        Active(progress,observed);
        if(scene==Guid.Empty)throw new InvalidDataException("Evildom entry requires a new actual scene identity");
        if(progress.SelectedDungeon is not null)
            return progress.SelectedDungeon==dungeon&&progress.SceneRunId==scene?progress
                :throw new InvalidDataException("Evildom challenge already has an active dungeon");
        if(progress.UsedScenes.Contains(scene)||progress.UsedScenes.Count>=ushort.MaxValue-402)
            throw new InvalidDataException("Evildom scene identity was already used or its native actor space is exhausted");
        var route=progress.Dungeons.SingleOrDefault(d=>d.DungeonId==dungeon);
        if(route is null||route.Cleared||route.Attribute==LocalEvildomWarDungeonAttribute.Final
            &&progress.Dungeons.Any(d=>d.Attribute is LocalEvildomWarDungeonAttribute.Key or LocalEvildomWarDungeonAttribute.Seal&&!d.Cleared))
            throw new InvalidDataException("Evildom dungeon is unavailable or still sealed");
        return progress with {SelectedDungeon=dungeon,SceneRunId=scene,UsedScenes=progress.UsedScenes.Add(scene)};
    }
    // Only the shared Game owner may apply a validated pending clear, and it
    // publishes this transition together with the confirmed cohort COMMIT.
    internal static LocalEvildomWarProgress Complete(LocalEvildomWarProgress progress,Guid scene,uint actualDungeon,string receipt,long observed)
    {
        var prior=scene==Guid.Empty?null:progress.Dungeons.SingleOrDefault(d=>d.ClearedScene==scene);
        if(prior is not null)
            return prior.ActualDungeonId==actualDungeon&&prior.ClearReceipt==receipt?progress
                :throw new InvalidDataException("Evildom clear replay differs from its committed scene fact");
        Active(progress,observed);int index=Selected(progress,scene);
        var route=progress.Dungeons[index];
        if(route.ActualDungeonId!=actualDungeon||string.IsNullOrWhiteSpace(receipt)||receipt.Length>512)
            throw new InvalidDataException("Evildom completion differs from its frozen route or lacks a durable clear receipt");
        return progress with {Dungeons=progress.Dungeons.SetItem(index,route with {Cleared=true,ClearReceipt=receipt,ClearedScene=scene}),
            SelectedDungeon=null,SceneRunId=Guid.Empty,Completed=route.Attribute==LocalEvildomWarDungeonAttribute.Final,
            CompletedElapsedMilliseconds=route.Attribute==LocalEvildomWarDungeonAttribute.Final
                ?checked((uint)Math.Min(uint.MaxValue,((decimal)observed-progress.StartedAtTimestamp)*1000/progress.TimestampFrequency)):0};
    }
    public static LocalEvildomWarProgress Retreat(LocalEvildomWarProgress progress,Guid scene,long observed)
    {
        Active(progress,observed);_=Selected(progress,scene);
        return progress with {SelectedDungeon=null,SceneRunId=Guid.Empty};
    }
    public static int DamageBonusPercent(LocalEvildomWarProgress progress)
        =>checked((progress.Dungeons.Any(d=>d.Cleared&&d.Attribute==LocalEvildomWarDungeonAttribute.Sword)?progress.SwordBuffPercent:0)
            +(progress.Dungeons.Any(d=>d.Cleared&&d.Attribute==LocalEvildomWarDungeonAttribute.Shield)?progress.ShieldBuffPercent:0));
    private static void Active(LocalEvildomWarProgress progress,long observed)
    {
        if(progress.ChallengeId==Guid.Empty||progress.Completed||RemainingSeconds(progress,observed)==0)
            throw new InvalidDataException("Evildom challenge has ended");
    }
    private static int Selected(LocalEvildomWarProgress progress,Guid scene)
    {
        if(scene==Guid.Empty||progress.SceneRunId!=scene||progress.SelectedDungeon is not {} dungeon)
            throw new InvalidDataException("Evildom event does not belong to the active scene");
        int index=-1;
        for(int at=0;at<progress.Dungeons.Length;at++)
            if(progress.Dungeons[at].DungeonId==dungeon&&!progress.Dungeons[at].Cleared){index=at;break;}
        if(index<0)throw new InvalidDataException("Evildom active route no longer belongs to its challenge");
        return index;
    }
}
