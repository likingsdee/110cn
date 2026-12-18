using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Serve100.Infrastructure.Resources;

/// <summary>
/// Bounded, lossless projection of the portions of dungeonspecialreward.etc
/// that are not owned by the ordinary per-character daily-card catalog.
/// Parsing these rows is deliberately separate from awarding them: the PVF
/// does not identify the account/adventure state owner in this table, so a
/// row must not become a guessed settlement grant merely because it parsed.
/// </summary>
public sealed record LocalDungeonSpecialRewardNativeRow(uint Dungeon,uint Item,byte Kind,sbyte Difficulty,
    uint Weight,byte Notice,uint Count,byte PartyKind,ImmutableArray<int> RawColumns);

public sealed record LocalDungeonSpecialRewardNativeDungeonBlock(uint Dungeon,
    ImmutableArray<uint> DungeonAliases,byte Limit,sbyte Cycle,ImmutableArray<int> RawColumns);

public sealed record LocalDungeonAccountRewardNativeRow(uint AccountDungeon,
    ImmutableArray<uint> DungeonAliases,byte Limit,byte Cycle,
    ImmutableArray<LocalDungeonSpecialRewardNativeRow> Rewards,ImmutableArray<int> RawColumns);

public sealed record LocalDungeonAdventureRewardNativeRow(uint Dungeon,uint MinimumLevel,uint MaximumLevel,
    uint Item,uint Quantity,ImmutableArray<int> RawColumns);

public sealed record LocalDungeonSpecialRewardNativeSnapshot(string Hash,
    ImmutableArray<LocalDungeonSpecialRewardNativeDungeonBlock> DungeonBlocks,
    ImmutableArray<LocalDungeonSpecialRewardNativeRow> DungeonRewards,
    ImmutableArray<LocalDungeonAccountRewardNativeRow> AccountRewards,
    ImmutableArray<LocalDungeonAdventureRewardNativeRow> AdventureRewards);

public static class LocalDungeonSpecialRewardNativeSource
{
    private const int Budget=1024*1024;
    private static readonly ImmutableHashSet<uint> TypedDungeonRows=[
        100000002,100000007,100000176,100000177,100000178,100000179,100000180,100000181,
        100000213,100002669];

    public static LocalDungeonSpecialRewardNativeSnapshot Parse(string source,string sourceHash="",bool isClient110=false)
    {
        int maxLen=isClient110?ResourceBudgetPolicy.Client110MaxScriptBytes:Budget;
        if(source.Length>maxLen)throw new InvalidDataException("PVF special-reward source exceeds its bounded parser");
        var blocks=ImmutableArray.CreateBuilder<LocalDungeonSpecialRewardNativeDungeonBlock>();
        var dungeons=ImmutableArray.CreateBuilder<LocalDungeonSpecialRewardNativeRow>();
        foreach(string block in LocalGameplayResourceText.Blocks(
            LocalGameplayResourceText.Section(source,"dungeon special reward add"),"dungeon"))
        {
            var values=LocalGameplayResourceText.Integers(block).ToArray();
            if(values.Length<4||values[0]<=0||values[1]<0||values[1]>32
                ||values.Length<4+values[1]||values[2+values[1]] is <1 or >32
                ||values[3+values[1]]<0)
            {
                if(isClient110&&values.Length>=1&&!TypedDungeonRows.Contains(unchecked((uint)values[0])))continue;
                throw new InvalidDataException("PVF dungeon special-reward header is malformed");
            }
            var aliases=values[2..(2+values[1])].Select(value=>checked((uint)value)).ToImmutableArray();
            if(aliases.Any(value=>value==0)||aliases.Distinct().Count()!=aliases.Length)
                throw new InvalidDataException("PVF dungeon special-reward aliases are repeated or empty");
            blocks.Add(new(checked((uint)values[0]),aliases,checked((byte)values[2+values[1]]),
                checked((sbyte)values[3+values[1]]),values.ToImmutableArray()));
            // Some later activity rows use a different native tuple grammar.
            // Keep their complete block above, and decode typed rows only for
            // the known six-column reward families.
            if(!TypedDungeonRows.Contains(checked((uint)values[0])))continue;
            int at=4+values[1];
            while(at<values.Length)
            {
                int start=at;
                if(values.Length-at<6)throw new InvalidDataException("PVF dungeon special-reward row is truncated");
                int item=values[at++],kind=values[at++],difficulty=values[at++],weight=values[at++],notice=values[at++],count=values[at++];
                if(item<=0||kind is <0 or >5||difficulty is < -1 or >4||weight<0||notice<0||count<0)
                    throw new InvalidDataException("PVF dungeon special-reward row contains an invalid value");
                int party=0;
                if(kind==1)
                {
                    if(at>=values.Length||values[at] is <0 or >255)
                        throw new InvalidDataException("PVF dungeon special-reward party row lacks its native selector");
                    party=values[at++];
                }
                dungeons.Add(new(checked((uint)values[0]),checked((uint)item),(byte)kind,checked((sbyte)difficulty),
                    checked((uint)weight),(byte)notice,checked((uint)count),checked((byte)party),
                    values[start..at].ToImmutableArray()));
            }
        }

        var accounts=ImmutableArray.CreateBuilder<LocalDungeonAccountRewardNativeRow>();
        foreach(string block in LocalGameplayResourceText.Blocks(source,"dungeon account"))
        {
            var values=LocalGameplayResourceText.Integers(block).ToArray();
            if(values.Length<4||values[0]<=0||values[1]<0||values[1]>256||values.Length<4+values[1])
            {
                if(isClient110)continue;
                throw new InvalidDataException("PVF dungeon-account reward header is malformed");
            }
            int aliasCount=values[1];int headerLength=4+aliasCount;
            if(values.Length<headerLength||values[2+aliasCount] is <1 or >32||values[3+aliasCount]<0)
            {
                if(isClient110)continue;
                throw new InvalidDataException("PVF dungeon-account reward limit or cycle is invalid");
            }
            int at=headerLength;var rewards=ImmutableArray.CreateBuilder<LocalDungeonSpecialRewardNativeRow>();
            bool malformedRow=false;
            while(at<values.Length)
            {
                int start=at;
                if(values.Length-at<6)
                {
                    if(isClient110){malformedRow=true;break;}
                    throw new InvalidDataException("PVF dungeon-account reward row is truncated");
                }
                int item=values[at++],kind=values[at++],difficulty=values[at++],weight=values[at++],notice=values[at++],count=values[at++];
                if(item<=0||kind is <0 or >5||difficulty is < -1 or >4||weight<0||notice<0||count<0)
                {
                    if(isClient110){malformedRow=true;break;}
                    throw new InvalidDataException("PVF dungeon-account reward row contains an invalid value");
                }
                int party=0;
                if(kind==1)
                {
                    if(at>=values.Length||values[at] is <0 or >255)
                    {
                        if(isClient110){malformedRow=true;break;}
                        throw new InvalidDataException("PVF dungeon-account party row lacks its native selector");
                    }
                    party=values[at++];
                }
                rewards.Add(new(checked((uint)values[0]),checked((uint)item),(byte)kind,checked((sbyte)difficulty),
                    checked((uint)weight),(byte)notice,checked((uint)count),checked((byte)party),
                    values[start..at].ToImmutableArray()));
            }
            if(malformedRow)continue;
            var aliases=values[2..(2+aliasCount)].Select(value=>checked((uint)value)).ToImmutableArray();
            if(aliases.Any(value=>value==0)||aliases.Distinct().Count()!=aliases.Length)
                throw new InvalidDataException("PVF dungeon-account reward aliases are repeated or empty");
            accounts.Add(new(checked((uint)values[0]),aliases,checked((byte)values[2+aliasCount]),
                checked((byte)values[3+aliasCount]),rewards.ToImmutable(),values.ToImmutableArray()));
        }

        var adventure=ImmutableArray.CreateBuilder<LocalDungeonAdventureRewardNativeRow>();
        string adventureTag=LocalGameplayResourceText.Section(source,"adventure level add reward");
        var adventureValues=LocalGameplayResourceText.Integers(adventureTag).ToArray();
        if(adventureValues.Length%5!=0)
        {
            if(!isClient110)throw new InvalidDataException("PVF adventure-level reward rows are truncated");
        }
        else for(int at=0;at<adventureValues.Length;at+=5)
        {
            int dungeon=adventureValues[at],minimum=adventureValues[at+1],maximum=adventureValues[at+2],item=adventureValues[at+3],quantity=adventureValues[at+4];
            if(dungeon<=0||minimum<0||maximum<minimum||item<=0||quantity<=0)
            {
                if(isClient110)continue;
                throw new InvalidDataException("PVF adventure-level reward row contains an invalid value");
            }
            adventure.Add(new(checked((uint)dungeon),checked((uint)minimum),checked((uint)maximum),
                checked((uint)item),checked((uint)quantity),adventureValues[at..(at+5)].ToImmutableArray()));
        }

        if(string.IsNullOrWhiteSpace(sourceHash))sourceHash=Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(source)));
        if(sourceHash.Length!=64||sourceHash.Any(c=>!Uri.IsHexDigit(c)))throw new InvalidDataException("PVF special-reward source hash is invalid");
        string identity="etc/dungeonspecialreward.etc|"+sourceHash.ToUpperInvariant()+"|"+source;
        string hash=Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(identity)));
        return new(hash,blocks.ToImmutable(),dungeons.ToImmutable(),accounts.ToImmutable(),adventure.ToImmutable());
    }
}
