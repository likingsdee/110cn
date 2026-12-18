using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static class LocalEvildomWarProgressTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Evildom challenge freezes four distinct attributes and rejects the sealed final dungeon",Layout);
        yield return ("Evildom clear facts unlock only the two seals and preserve sword shield buffs",Clears);
        yield return ("Evildom retreat preserves the challenge clock and rejects stale scene completions",Retreat);
        yield return ("Evildom hidden dungeon replaces only its frozen key or seal route",Hidden);
        yield return ("Evildom explicit destroy-object clear never treats a dead boss as the required object",ObjectClear);
        yield return ("Evildom local hidden policy freezes independent ten-percent key and seal decisions",HiddenPolicy);
        yield return ("Evildom completion replay confirms the same published scene without changing state",Replay);
    }

    private static Task Layout()
    {
        var mode=Mode();var id=Guid.NewGuid();
        var progress=LocalEvildomWarProgressRules.Start(mode,id,123,1000,1000);
        Check.Equal(id,progress.ChallengeId);Check.Equal(5,progress.Dungeons.Length);
        Check.True(progress.Dungeons.Select(d=>d.Attribute).Order().SequenceEqual(
            Enum.GetValues<LocalEvildomWarDungeonAttribute>().Order()));
        Check.True(progress.Dungeons.SequenceEqual(LocalEvildomWarProgressRules.Start(mode,id,123,1000,1000).Dungeons));
        Check.Equal(3000,LocalEvildomWarProgressRules.RemainingSeconds(progress,1000));
        Check.Throws<InvalidDataException>(()=>LocalEvildomWarProgressRules.Enter(progress,5416,Guid.NewGuid(),1000));
        Check.Throws<InvalidDataException>(()=>LocalEvildomWarProgressRules.Enter(progress,99,Guid.NewGuid(),1000));
        return Task.CompletedTask;
    }

    private static Task Clears()
    {
        var progress=LocalEvildomWarProgressRules.Start(Mode(),Guid.NewGuid(),123,1000,1000);
        foreach(var kind in new[]{LocalEvildomWarDungeonAttribute.Sword,LocalEvildomWarDungeonAttribute.Shield,
            LocalEvildomWarDungeonAttribute.Key,LocalEvildomWarDungeonAttribute.Seal})
        {
            var route=progress.Dungeons.Single(d=>d.Attribute==kind);var scene=Guid.NewGuid();
            progress=LocalEvildomWarProgressRules.Enter(progress,route.DungeonId,scene,2000);
            progress=LocalEvildomWarProgressRules.Complete(progress,scene,route.ActualDungeonId,"durable:"+scene.ToString("N"),3000);
            Check.True(progress.Dungeons.Single(d=>d.DungeonId==route.DungeonId).Cleared);
            Check.Throws<InvalidDataException>(()=>LocalEvildomWarProgressRules.Enter(progress,route.DungeonId,Guid.NewGuid(),3000));
        }
        Check.Equal(30,LocalEvildomWarProgressRules.DamageBonusPercent(progress));
        var final=Guid.NewGuid();progress=LocalEvildomWarProgressRules.Enter(progress,5416,final,4000);
        Check.True(!progress.Completed);
        progress=LocalEvildomWarProgressRules.Complete(progress,final,5416,"durable:final",5000);
        Check.True(progress.Completed);Check.Equal(5,progress.Dungeons.Count(d=>d.Cleared));
        Check.Throws<InvalidDataException>(()=>LocalEvildomWarProgressRules.Enter(progress,5417,Guid.NewGuid(),6000));
        return Task.CompletedTask;
    }

    private static Task Retreat()
    {
        var progress=LocalEvildomWarProgressRules.Start(Mode(),Guid.NewGuid(),42,1000,1000);
        var route=progress.Dungeons.First(d=>d.Attribute!=LocalEvildomWarDungeonAttribute.Final);
        var scene=Guid.NewGuid();progress=LocalEvildomWarProgressRules.Enter(progress,route.DungeonId,scene,2000);
        var retreated=LocalEvildomWarProgressRules.Retreat(progress,scene,11000);
        Check.Equal(2990,LocalEvildomWarProgressRules.RemainingSeconds(retreated,11000));
        Check.True(retreated.Dungeons.SequenceEqual(progress.Dungeons));
        Check.Throws<InvalidDataException>(()=>LocalEvildomWarProgressRules.Complete(retreated,scene,route.ActualDungeonId,"late",12000));
        Check.Throws<InvalidDataException>(()=>LocalEvildomWarProgressRules.Enter(retreated,route.DungeonId,scene,12000));
        var next=Guid.NewGuid();var resumed=LocalEvildomWarProgressRules.Enter(retreated,route.DungeonId,next,12000);
        Check.Equal(progress.StartedAtTimestamp,resumed.StartedAtTimestamp);
        Check.Throws<InvalidDataException>(()=>LocalEvildomWarProgressRules.Complete(resumed,scene,route.ActualDungeonId,"late",12000));
        Check.Throws<InvalidDataException>(()=>LocalEvildomWarProgressRules.Retreat(resumed,next,3001000));
        Check.Throws<InvalidDataException>(()=>LocalEvildomWarProgressRules.RemainingSeconds(progress,999));
        return Task.CompletedTask;
    }
    private static Task Replay()
    {
        var progress=LocalEvildomWarProgressRules.Start(Mode(),Guid.NewGuid(),7,1000,1000);
        var route=progress.Dungeons.First(d=>d.Attribute!=LocalEvildomWarDungeonAttribute.Final);var scene=Guid.NewGuid();
        progress=LocalEvildomWarProgressRules.Enter(progress,route.DungeonId,scene,1000);
        var cleared=LocalEvildomWarProgressRules.Complete(progress,scene,route.ActualDungeonId,"durable:same",2000);
        Check.True(ReferenceEquals(cleared,LocalEvildomWarProgressRules.Complete(cleared,scene,route.ActualDungeonId,"durable:same",3000)));
        Check.Throws<InvalidDataException>(()=>LocalEvildomWarProgressRules.Complete(cleared,scene,route.ActualDungeonId,"different",3000));
        return Task.CompletedTask;
    }

    private static Task ObjectClear()
    {
        var room=new LocalDungeonRoom(0,0,500122,[new(42,95,3)]){PassiveObjectCodes=[109049759]};
        var definition=new LocalDungeonDefinition(5421,95,0,0,0,room){Rooms=[room],EvildomClearCondition=new(true,109049759,1)};
        var run=LocalDungeonState.Empty with {Definition=definition,Room=room,ActorFirst=402,InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0)),DeadActors=ImmutableHashSet.Create((ushort)402)};
        Check.True(!LocalDungeonCombatRules.DungeonClearEvidence(run,room,false));
        run=run with {DeadPassiveObjects=run.DeadPassiveObjects.Add((0,0,109049759))};
        Check.True(LocalDungeonCombatRules.DungeonClearEvidence(run,room,false));
        Check.True(!LocalDungeonCombatRules.DungeonClearEvidence(run with {InitializedRooms=ImmutableHashSet<(byte,byte)>.Empty},room,false));
        Check.True(!LocalDungeonCombatRules.DungeonClearEvidence(run with {Definition=definition with {EvildomClearCondition=new(true,109049760,1)}},room,false));
        return Task.CompletedTask;
    }

    private static Task HiddenPolicy()
    {
        var mode=Mode();var id=Guid.NewGuid();int hidden=0;
        for(uint seed=0;seed<1000;seed++)
        {
            var a=LocalEvildomWarProgressRules.StartLocalPolicy(mode,id,seed,1000,1000);
            var b=LocalEvildomWarProgressRules.StartLocalPolicy(mode,id,seed,9999,1000);
            Check.True(a.Dungeons.SequenceEqual(b.Dungeons));
            foreach(var row in a.Dungeons.Where(r=>r.ActualDungeonId!=r.DungeonId))
            {
                Check.True(row.Attribute is LocalEvildomWarDungeonAttribute.Key or LocalEvildomWarDungeonAttribute.Seal);
                Check.Equal(mode.HiddenDungeon.DungeonId,row.ActualDungeonId);hidden++;
            }
        }
        Check.True(hidden>140&&hidden<260);
        return Task.CompletedTask;
    }

    private static Task Hidden()
    {
        var plain=LocalEvildomWarProgressRules.Start(Mode(),Guid.NewGuid(),99,1000,1000);
        uint key=plain.Dungeons.Single(d=>d.Attribute==LocalEvildomWarDungeonAttribute.Key).DungeonId;
        var progress=LocalEvildomWarProgressRules.Start(Mode(),plain.ChallengeId,99,1000,1000,[key]);
        var route=progress.Dungeons.Single(d=>d.DungeonId==key);Check.Equal((uint)5421,route.ActualDungeonId);
        var scene=Guid.NewGuid();progress=LocalEvildomWarProgressRules.Enter(progress,key,scene,1000);
        Check.Throws<InvalidDataException>(()=>LocalEvildomWarProgressRules.Complete(progress,scene,key,"wrong-map",1000));
        progress=LocalEvildomWarProgressRules.Complete(progress,scene,5421,"durable:hidden",1000);
        Check.True(progress.Dungeons.Single(d=>d.DungeonId==key).Cleared);
        uint sword=plain.Dungeons.Single(d=>d.Attribute==LocalEvildomWarDungeonAttribute.Sword).DungeonId;
        Check.Throws<InvalidDataException>(()=>LocalEvildomWarProgressRules.Start(Mode(),Guid.NewGuid(),99,1000,1000,[sword]));
        return Task.CompletedTask;
    }

    private static LocalEvildomWarModeDefinition Mode()
    {
        var rules=new LocalEvildomWarRules {LimitTimeSeconds=3000,NeedFatigue=30,DailyEntryLimit=1,WeeklyEntryLimit=1,
            MovieTime=74,DisconnectWaitTime=300,DisconnectRetryItemId=10310974,IncountDungeonId=5428,
            RecruitingArea=new(67,1,891,291),WaitingArea=new(67,2,468,208),SwordDungeonBuffRate=15,
            ShieldDungeonBuffRate=15,ChallengeSwordDungeonBuffRate=30,ChallengeShieldDungeonBuffRate=30,
            SourceText="Synthetic",SourceHash=new('A',64)};
        LocalEvildomWarDungeonDefinition Dungeon(uint id,int flag)
        {
            var room=new LocalDungeonRoom(0,0,id,[new(42,95,3)]);
            return new(id,flag,new(id,95,0,0,0,room){Rooms=[room],ResourceHash=new('B',64)})
                {SourceText="Synthetic",SourceHash=new('B',64)};
        }
        return new(0,95,4,Enumerable.Range(5416,5).Select(id=>Dungeon((uint)id,id==5416?1:0)).ToImmutableArray(),
            Dungeon(5421,0),rules,new('C',64));
    }
}
