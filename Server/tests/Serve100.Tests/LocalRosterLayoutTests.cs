using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalRosterLayoutTests
{
    private static LocalAccountSnapshot Account()
    {
        var rows=Enumerable.Range(0,4).Select(index=>new LocalCharacter((ushort)(index+1),(byte)index,"角色"+index,0,1,100,0,
            new(ImmutableDictionary<string,long>.Empty.Add("Hp",250)),38,1,100,200,5,0,new string('a',64))).ToImmutableArray();
        return new("local",Guid.NewGuid(),1,LocalEntryPhase.CharacterList,rows,null);
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Roster drag preserves original row mapping while persisting directional order and showcase swaps",Rules);
        yield return ("Roster drag native mode0 twelve bytes and mode1 eleven bytes reject truncation and unknown fields",Packets);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return ("MySQL roster layout atomically saves ordered rows preserves live indices and rejects stale owners and revisions",Persistence);
        yield return ("Roster native TCP queued drags keep C4 identity and return plus cold reconnect restore sorted showcase rows",LocalEntryTests.RosterLayoutTcp);
    }
    private static Task Packets()
    {
        byte[] move=Convert.FromHexString("000100030000000102000000"),swap=Convert.FromHexString("0100030000000102000000");
        Check.Equal(new LocalRosterLayoutRequest(0,1,0,3,1,2),LocalRosterLayoutPackets.Read(move));
        Check.Equal(new LocalRosterLayoutRequest(1,0,0,3,1,2),LocalRosterLayoutPackets.Read(swap));
        foreach(var vector in new[]{move,swap})
        {
            for(int n=0;n<vector.Length;n++)Check.Throws<ProtocolException>(()=>LocalRosterLayoutPackets.Read(vector.AsSpan(0,n)));
            Check.Throws<ProtocolException>(()=>LocalRosterLayoutPackets.Read(vector.Concat(new byte[]{0}).ToArray()));
        }
        foreach(byte[] invalid in new[]{Convert.FromHexString("0200030000000102000000"),Convert.FromHexString("000200030000000102000000"),
            Convert.FromHexString("000102030000000102000000"),Convert.FromHexString("000100030000000100000000")})
            Check.Throws<ProtocolException>(()=>LocalRosterLayoutPackets.Read(invalid));
        Check.True(LocalRosterLayoutPackets.Accepted().SequenceEqual(new byte[]{1}));
        return Task.CompletedTask;
    }
    private static Task Rules()
    {
        var account=Account();
        var rows=LocalRosterLayoutRules.Apply(account,new(0,1,0,3,0,1));
        Check.True(rows.Select(c=>c.Id).SequenceEqual(new ushort[]{1,2,3,4}),"Drag cannot change the live original N2 row mapping");
        Check.True(rows.OrderBy(c=>c.Gameplay.RosterPosition!.Order).Select(c=>c.Id).SequenceEqual(new ushort[]{4,2,3,1}));
        Check.Equal((byte)1,rows[0].Gameplay.RosterPosition!.Showcase);
        Check.True(LocalRosterLayoutRules.Apply(account with {Characters=rows},new(0,1,0,3,0,1)).Zip(rows).All(pair=>pair.First.Revision==pair.Second.Revision));
        Check.True(LocalRosterLayoutRules.Apply(Account(),new(0,0,0,1,0,3)).OrderBy(c=>c.Gameplay.RosterPosition!.Order)
            .Select(c=>c.Id).SequenceEqual(new ushort[]{3,4,2,1}),"Direction0 inserts after the ordinary target");
        var fifth=LocalRosterLayoutRules.Apply(account,new(0,0,0,1,1,5));
        Check.Equal((byte)5,fifth[1].Gameplay.RosterPosition!.Showcase);
        var swapped=LocalRosterLayoutRules.Apply(account,new(1,0,1,1,0,2));
        Check.Equal((byte)1,swapped[2].Gameplay.RosterPosition!.Showcase);
        Check.Equal((byte)0,swapped[0].Gameplay.RosterPosition!.Showcase);
        Check.True(swapped.OrderBy(c=>c.Gameplay.RosterPosition!.Order).Select(c=>c.Id).SequenceEqual(new ushort[]{2,1,4,3}));
        Check.Throws<InvalidDataException>(()=>LocalRosterLayoutRules.Apply(account,new(1,0,0,1,0,2)));
        var extra=account.Characters[0] with {Id=5,StorageSlot=4,Name="新角色"};
        var changed=rows.Where(c=>c.Id!=2).Append(extra).ToImmutableArray();
        Check.Equal((ushort)5,LocalRosterLayoutRules.Ordered(changed)[^1].Id);
        Check.Equal((byte)0,LocalRosterLayoutRules.ShowcasePositions(changed)[5]);
        Check.Equal((byte)99,LocalRosterLayoutRules.Apply(account with {Characters=changed},new(0,0,0,3,1,99))[^1].Gameplay.RosterPosition!.Showcase);
        var allShown=account.Characters.Select((c,index)=>c with {Gameplay=c.Gameplay with {RosterPosition=new((byte)index,(byte)(index+1))}}).ToImmutableArray();
        Check.Equal((byte)0,LocalRosterLayoutRules.Apply(account with {Characters=allShown},new(0,1,1,1,0,0))[0].Gameplay.RosterPosition!.Showcase);
        account=account with {Characters=rows};
        rows=LocalRosterLayoutRules.Apply(account,new(0,0,0,1,1,2));
        Check.Equal((byte)2,rows[1].Gameplay.RosterPosition!.Showcase);
        account=account with {Characters=rows};
        rows=LocalRosterLayoutRules.Apply(account,new(1,0,0,2,1,2));
        Check.Equal((byte)0,rows[1].Gameplay.RosterPosition!.Showcase);Check.Equal((byte)2,rows[2].Gameplay.RosterPosition!.Showcase);
        account=account with {Characters=rows};
        rows=LocalRosterLayoutRules.Apply(account,new(1,0,1,1,1,2));
        Check.Equal((byte)2,rows[0].Gameplay.RosterPosition!.Showcase);Check.Equal((byte)1,rows[2].Gameplay.RosterPosition!.Showcase);
        Check.True(rows.Select(c=>c.StorageSlot).SequenceEqual(new byte[]{0,1,2,3}));
        foreach(var invalid in new LocalRosterLayoutCommand[]{new(2,0,0,1,0,2),new(0,2,0,1,0,2),new(0,0,1,0,0,1),new(0,0,0,99,1,1),
            new(0,0,0,1,1,1),new(1,0,0,1,1,99),new(1,0,0,1,0,2)})
            Check.Throws<InvalidDataException>(()=>LocalRosterLayoutRules.Apply(Account(),invalid));
        Check.Throws<InvalidDataException>(()=>LocalRosterLayoutRules.Apply(Account() with {Phase=LocalEntryPhase.TownReady},new(0,0,0,1,1,2)));
        return Task.CompletedTask;
    }
}
