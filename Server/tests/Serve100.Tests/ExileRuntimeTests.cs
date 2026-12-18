using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static class ExileRuntimeTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Exile unlimited admission exceeds byte counters preserves bounded history and fatigue",Unlimited);
        yield return("Exile native key gate permits direct three-stage route while two optional role dungeons remain available",Route);
        yield return("Exile source counters share normal single while guide remains separate and survive clock rollback",Ledger);
        yield return("Exile admission rejects partial fatigue counterfeit party stale owner and tampered durable source",AdmissionRejected);
    }
    private static async Task Unlimited()
    {
        foreach(ushort id in new ushort[]{2,6})
        {
            await using var session=new GameSession(8,new FoundationExecutor());var identity=Identity(session);
            var account=Account(session);var assets=new LocalAssetsSnapshot(session.Id,1,1,1,[]);
            var mode=ExileResourceTests.Catalog().Get(id)!;var now=new DateTimeOffset(2026,11,13,12,0,0,TimeSpan.FromHours(8));
            var first=LocalExileEntryRules.Plan(account,assets,State(mode,identity),mode,identity,now);
            assets=Commit(first.Assets,2);account=Advance(account,first.Character,2);var history=assets.Receipts;
            var flag=typeof(LocalExileModeRules).GetProperty("UnlimitedChallenges");
            Check.True(flag is not null,"Exile immutable rules must carry explicit unlimited challenge policy");flag!.SetValue(mode.Rules,true);
            for(int i=0;i<260;i++)
            {
                var character=account.Selected! with {Gameplay=account.Selected!.Gameplay with {Progression=account.Selected.Gameplay.Progression with {Fatigue=100}}};
                account=account with {Selected=character,Characters=[character]};var state=State(mode,identity);
                var next=LocalExileEntryRules.Plan(account,assets,state,mode,identity,now);
                Check.Equal((ushort)70,next.Character.Gameplay.Progression.Fatigue);
                assets=Commit(next.Assets,assets.Revision+1);account=Advance(account,next.Character,assets.Revision);
                LocalExileEntryRules.Require(account,assets,state,mode,identity);
                Check.Throws<InvalidDataException>(()=>LocalExileEntryRules.Plan(account,assets,state,mode,identity,now));
            }
            Check.True(history.All(row=>assets.Receipts[row.Key]==row.Value));
            Check.Equal((byte)1,LocalExileEntryRules.Read(assets,mode.Rules.EntryCountDungeonId,now).WeeklyUsed);
        }
    }
    private static Task Route()
    {
        foreach(var mode in ExileResourceTests.Catalog().Modes)
        {
            var cleared=ImmutableHashSet<uint>.Empty;var ids=mode.Dungeons.Select(d=>d.Dungeon.Id).ToArray();
            Check.True(LocalExileProgressionRules.Available(mode,cleared).SequenceEqual(ids.Take(3)));
            cleared=cleared.Add(ids[1]);Check.True(LocalExileProgressionRules.Available(mode,cleared).SequenceEqual(new[]{ids[0],ids[2]}));
            cleared=cleared.Add(ids[0]);Check.True(LocalExileProgressionRules.Available(mode,cleared).SequenceEqual(new[]{ids[2],ids[3]}));
            cleared=cleared.Add(ids[3]);Check.True(LocalExileProgressionRules.Available(mode,cleared).SequenceEqual(new[]{ids[2],ids[4]}));
            Check.True(LocalExileProgressionRules.Available(mode,cleared.Add(ids[4])).IsEmpty);
            Check.True(LocalExileProgressionRules.Available(mode,ImmutableHashSet.Create(ids[0])).SequenceEqual(new[]{ids[1],ids[2],ids[3]}));
            Check.Throws<InvalidDataException>(()=>LocalExileProgressionRules.Available(mode,cleared.Add(1)));
        }
        return Task.CompletedTask;
    }
    private static async Task Ledger()
    {
        await using var session=new GameSession(8,new FoundationExecutor());var catalog=ExileResourceTests.Catalog();var identity=Identity(session);
        var account=Account(session);var assets=new LocalAssetsSnapshot(session.Id,1,1,1,[]);var now=new DateTimeOffset(2026,11,13,12,0,0,TimeSpan.FromHours(8));
        var mode=catalog.Get(6)!;var state=State(mode,identity);
        var planned=LocalExileEntryRules.Plan(account,assets,state,mode,identity,now);Check.Equal((ushort)126,planned.Character.Gameplay.Progression.Fatigue);
        assets=Commit(planned.Assets,2);account=Advance(account,planned.Character,2);
        var counts=LocalExileEntryRules.Read(assets,100000381,now);Check.Equal((byte)1,counts.DailyUsed);Check.Equal((byte)1,counts.WeeklyUsed);
        Check.Equal((byte)0,LocalExileEntryRules.Read(assets,100000386,now).WeeklyUsed);
        Check.Throws<InvalidDataException>(()=>LocalExileEntryRules.Plan(account,assets,State(mode,identity),mode,identity,now));
        var next=LocalExileEntryRules.Plan(account,assets,State(mode,identity),mode,identity,now.AddDays(1));
        assets=Commit(next.Assets,3);account=Advance(account,next.Character,3);
        Check.Equal((byte)2,LocalExileEntryRules.Read(assets,100000381,now.AddDays(2)).WeeklyUsed);
        Check.Throws<InvalidDataException>(()=>LocalExileEntryRules.Plan(account,assets,State(mode,identity),mode,identity,now.AddDays(2)));
        counts=LocalExileEntryRules.Read(assets,100000381,now.AddDays(-2));Check.Equal(20261114L,counts.Day);Check.Equal((byte)1,counts.DailyUsed);
        var guide=catalog.Get(2)!;Check.Equal((byte)1,LocalExileEntryRules.Plan(account,assets,State(guide,identity),guide,identity,now.AddDays(2)).Counts.WeeklyUsed);
        var before=LocalExileEntryRules.Periods(new(2026,11,19,5,59,0,TimeSpan.FromHours(8)));
        var after=LocalExileEntryRules.Periods(new(2026,11,19,6,0,0,TimeSpan.FromHours(8)));
        Check.Equal(20261112L,before.Week);Check.Equal(20261119L,after.Week);
        var receipt=assets.Receipts.Values.First();var input=JsonSerializer.Deserialize<LocalExileEntryReceipt>(receipt.Input)!;
        var bad=assets with {Receipts=assets.Receipts.SetItem(receipt.Key,receipt with {Input=JsonSerializer.Serialize(input with {WeeklyOrdinal=7})})};
        Check.Throws<InvalidDataException>(()=>LocalExileEntryRules.Read(bad,100000381,now));
    }
    private static async Task AdmissionRejected()
    {
        await using var session=new GameSession(8,new FoundationExecutor());var mode=ExileResourceTests.Catalog().Get(2)!;var identity=Identity(session);
        var account=Account(session);var assets=new LocalAssetsSnapshot(session.Id,1,1,1,[]);var state=State(mode,identity);
        var now=new DateTimeOffset(2026,11,13,12,0,0,TimeSpan.FromHours(8));
        var low=account.Selected! with {Gameplay=account.Selected!.Gameplay with {Progression=account.Selected.Gameplay.Progression with {Fatigue=29}}};
        Check.Throws<InvalidDataException>(()=>LocalExileEntryRules.Plan(account with {Selected=low,Characters=[low]},assets,state,mode,identity,now));
        Check.Throws<InvalidDataException>(()=>LocalExileEntryRules.Plan(account,assets,state,mode,identity with {Owner=Guid.NewGuid()},now));
        Check.Throws<InvalidDataException>(()=>LocalExileEntryRules.Plan(account,assets,state with {Roster=state.Roster with {Members=[]}},mode,identity,now));
        Check.Throws<InvalidDataException>(()=>LocalExileEntryRules.Plan(account,assets,state with {SourceHash=new string('B',64)},mode,identity,now));
        var normal=ExileResourceTests.Catalog().Get(0)!;
        _ = LocalExileEntryRules.Plan(account,assets,State(normal,identity),normal,identity,now);
        var tooMany=State(normal,identity);
        var extra=tooMany.Roster.Members.Concat(Enumerable.Range(2,4).Select(slot=>new LocalPartyMember(identity with {Character=(ushort)slot},(byte)(slot-1)))).ToImmutableArray();
        Check.Throws<InvalidDataException>(()=>LocalExileEntryRules.Plan(account,assets,tooMany with {Roster=tooMany.Roster with {Members=extra}},normal,identity,now));
    }
    private static LocalPartyIdentity Identity(GameSession session)=>new(session,"local",session.Id,1,1,1,72){RaidChannel=72};
    private static LocalAccountSnapshot Account(GameSession session)
    {
        var character=new LocalCharacter(1,0,"EXILE",0,100,1,1,new(ImmutableDictionary<string,long>.Empty),2,0,100,200,5,0,new string('A',64))
        {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {Hp=100,Mp=100,FatigueDay=20261113},
            Quests=LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(12361,1)}}};
        return new("local",session.Id,1,LocalEntryPhase.Selected,[character],character);
    }
    private static LocalExileState State(LocalExileModeDefinition mode,LocalPartyIdentity identity)
    {
        var preferences=LocalPartyPreferences.Default with {Capacity=1,Difficulty=5,SemiRaidType=7,SemiRaidMode=mode.Mode};
        var roster=new LocalPartyRoster(1,Guid.NewGuid(),1,identity.Session.Id,preferences,[new(identity,0)]);
        return new(Guid.NewGuid(),mode.Mode,LocalExilePhase.Armed,roster,LocalDungeonState.Empty,ImmutableHashSet<uint>.Empty,
            ImmutableDictionary<uint,LocalDungeonState>.Empty,0,mode.SourceHash);
    }
    private static LocalAssetsSnapshot Commit(LocalAssetsSnapshot assets,long revision)=>assets with {Revision=revision,
        Receipts=assets.Receipts.ToImmutableDictionary(p=>p.Key,p=>p.Value.Revision==0?p.Value with {Revision=revision}:p.Value)};
    private static LocalAccountSnapshot Advance(LocalAccountSnapshot account,LocalCharacter character,long revision)
    {character=character with {Revision=revision};return account with {Selected=character,Characters=[character]};}
}
