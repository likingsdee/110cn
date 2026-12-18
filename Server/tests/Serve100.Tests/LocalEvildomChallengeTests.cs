using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalEvildomChallengeTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("CN66 native hunt-boss clear condition survives resource preparation",NativeObjective);
        yield return("CN66 four actual zero-fatigue entries preserve individual movement and commit terminal materials once",Lifecycle);
        yield return("CN66 rejects incomplete parties wrong native difficulty and stale scenes without partial entry",Rejections);
        yield return("CN66 known rollback cancellation and unknown commit preserve whole-cohort owner rules",Failures);
        yield return("CN66 native Host projects actual entry individual movement N31 C46 N35 and free C71 without type54 packets",HostFlow);
        yield return("CN66 actual authenticated four-connection TCP dispatches its independent native entry and ordinary settlement",TcpFlow);
        yield return("CN66 personal death revival and expiry retain each actual room while living peers continue",PersonalLife);
        yield return("CN66 closure restores online dead peers after explicit close loading timeout and leader loss",CloseRecovery);
        yield return("CN66 closure rollback keeps the original run and skips replaced owners without rewriting them",CloseRecoveryFailures);
        yield return("CN66 completed follower can retire the cohort after its leader already returned personally",FollowerResultExit);
        yield return("CN66 final dead member clock stays inert while actual results await exit",CompletedClock);
        yield return("CN66 frozen roster drift retires the actual run and recovers surviving dead members",RosterDrift);
        yield return("CN66 member card request scope preserves the ordinary solo parser restriction",MemberCardScope);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("CN66 actual candidate freezes fifteen rooms twenty-nine actors native flags and terminal hunt-boss",ActualResources);
        yield return("CN66 MySQL actual four-owner terminal clear rolls back together and cold reads three materials once",SqlTransaction);
    }
    private static async Task ActualResources()
    {
        string path=Environment.GetEnvironmentVariable("S9A1_CN_CHALLENGE_PVF")??throw new InvalidOperationException("Set S9A1_CN_CHALLENGE_PVF to the explicit read-only challenge candidate");
        using var resources=new PvfResourceProvider(path,Path.Combine(Path.GetDirectoryName(path)!,"Client100Profile.json"));
        var items=new LocalPvfItemTemplates(resources);
        var catalog=new LocalEvildomChallengeCatalog(resources,items);Check.Equal(1,catalog.Prepare());
        Check.True(items.Get(490014021) is {Kind:LocalItemKind.Stackable},"CN completion material must be prepared by the actual production item owner");
        var dungeon=catalog.Definition;Check.Equal(15,dungeon.Rooms.Length);Check.Equal(29,dungeon.Rooms.Sum(r=>r.Monsters.Length));
        Check.True(dungeon.EvildomChallenge is {IndividualMapMovement:true,CharacterCoinLimitTime:10000,GoldCardEnabled:false,BlackDiamondRewardEnabled:false});
        Check.True(dungeon.Warps.SequenceEqual(new[]{new LocalDungeonWarp(12,0,12,1),new LocalDungeonWarp(12,1,12,0)}));
        Check.Equal(407000556U,dungeon.Rooms.Single(r=>r.X==12&&r.Y==0).Monsters.Single(m=>m.Type==3).Code);
        await using var f=await Fixture.Create(4,dungeon,catalog.Material);await f.Enter();
        for(byte x=0;x<=12;x++)
        {
            if(x>0){var moved=await f.Send(0,new LocalDungeonMoveCommand(x,0));Check.True(moved.Accepted,moved.Reason??"actual native room move rejected");}
            var loaded=await f.Send(0,new LocalDungeonLoadedCommand());Check.True(loaded.Accepted,loaded.Reason??"actual native room load rejected");
            var run=f.Players[0].Run;ushort first=LocalDungeonNavigation.ActorBase(run);
            for(int i=0;i<run.Scene!.Monsters.Length;i++)
            {
                var killed=await f.Send(0,Report(checked((ushort)(first+i)),f.Players[0].Identity.Character));
                Check.True(killed.Accepted,killed.Reason??"actual native spawn report rejected");
            }
        }
        Check.True(f.Players.All(p=>p.Run.DungeonCleared));
        foreach(var player in f.Players)
        {
            var acquired=LocalItemRules.All(f.Store.Accounts[player.Account.Account].Assets).Single(i=>i.Template.TemplateId==490014021);
            Check.Equal(3U,acquired.Count);Check.Equal(catalog.Material.ResourceExpiration,acquired.Attributes.ExpiresAt);
        }
    }
    private static Task NativeObjective()
    {
        var definition=LocalDungeonCatalog.ParseDefinition(400000105,Resource,
            id=>"[monster]\n407000556 1 0 100 200 0 1 1 `[fixed]` `[boss]`\n[/monster]\n",_=>true,mainline:true)!;
        Check.Equal(new LocalEvildomClearCondition(false,407000556,1),definition.EvildomClearCondition!);
        return Task.CompletedTask;
    }
    internal const string Resource="[minimum required level]\n95\n[basis level]\n135\n[designate dungeon difficulty]\n2\n[min party count]\n4\n[char coin limit time]\n10000\n[coin info]\n0 `[normal]` 6 1 `[expert]` 6 1 `[master]` 6 1 `[king]` 6 1 `[slayer]` 6 1\n[/coin info]\n[no fatigue]\n[enter without fatigue]\n1\n[no experience monster and result]\n[gold card use]\n0\n[disable black diamond card reward]\n[disable drop item]\n[individual map movement]\n1\n[evildom war challenge dungeon]\n[maze info]\n[clear condition]\n[hunt boss]\n407000556 1\n[/clear condition]\n[size]\n2 1\n[greed]\n`BE`\n[map specification]\n`map` 0 0 100 `boss` 1 0 101\n[/map specification]\n[start map]\n0 0\n[/start map]\n[boss map]\n1 0\n[/boss map]\n";
}
