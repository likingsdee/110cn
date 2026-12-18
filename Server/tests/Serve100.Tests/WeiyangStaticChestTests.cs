using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class WeiyangStaticChestTests
{
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual Weiyang static fixture sources preserve real native drop preparation actor identity and receipt proof",Actual);}
    private static Task Actual()
    {
        if(string.IsNullOrWhiteSpace(Program.ExternalFixtures))throw new InvalidDataException("Explicit read-only PVF directory is required");
        using var provider=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        var dungeons=new LocalWeiyangDungeonCatalog(provider);var runtime=new LocalWeiyangRuntimeCatalog(provider,dungeons);
        var sources=new LocalWeiyangStaticChestCatalog(dungeons,runtime);Check.Equal(2004,sources.Prepare());
        var samples=dungeons.Dungeons.SelectMany(d=>d.Mazes.SelectMany(m=>runtime.GetStaticProjection(d.Id,m.Index).StaticChests.IsDefaultOrEmpty
            ?Enumerable.Empty<LocalWeiyangStaticChestQualification>():runtime.GetStaticProjection(d.Id,m.Index).StaticChests))
            .DistinctBy(q=>q.Monster.Code).ToArray();Check.Equal(16,samples.Length);
        var odd=new LocalWeiyangOddCatalog(provider);var assets=new LocalWeiyangAssetCatalog(provider,odd,dungeons);assets.Prepare();
        var rules=new LocalWeiyangGroundRules(dungeons,runtime,odd,assets);
        var native=new LocalDungeonDropCatalog(provider,new LocalPvfItemTemplates(provider));native.Prepare(sources.PreparedStaticChestDefinitions);
        var decorated=new LocalWeiyangDropCatalog(native,rules,staticChests:sources);
        var character=new LocalCharacter(1,0,"fixture",0,100,1,0,new(ImmutableDictionary<string,long>.Empty),125,1,0,0,0,0,new('A',64));
        int total=0,positive=0;
        foreach(var source in samples)
        {
            var compass=dungeons.Compasses.Single(c=>c.DungeonId==source.Dungeon);
            var template=assets.Get(compass.ItemId)!;
            var compassRow=new LocalItemAsset(Guid.NewGuid(),template,1,48,0,new(0,0){WeiyangCompass=LocalWeiyangCompassPlanner.Generate(dungeons,template.TemplateId,_=>0).State},ImmutableArray.Create(new byte[119]),[]);
            uint mazeAt=dungeons.GetDungeonResource(source.Dungeon)!.Mazes.TakeWhile(m=>m.Index!=source.Maze).Aggregate(0U,(sum,m)=>sum+(m.ChanceWeight??1));
            for(uint seed=0;seed<32;seed++)
            {
                bool first=true;
                var plan=LocalWeiyangRunPlanner.Production(dungeons,compass.ItemId,Guid.Parse("5044f3f9-d5ad-4395-bd53-d757910a6040"),seed,
                    _=>{if(first){first=false;return checked((int)mazeAt);}return 0;},runtime.GetStaticProjection,runtime.IsKnownMonster);
                var room=plan.Definition.Rooms.Single(r=>r.X==source.RoomX&&r.Y==source.RoomY);
                var run=new LocalDungeonState(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,246,[],plan.Definition,seed)
                {RunId=plan.RunId,Room=room,WeiyangEntry=new(plan,compassRow,0,DateTimeOffset.UnixEpoch,LocalWeiyangEntryRules.Key(plan.RunId))};
                ushort actor=checked((ushort)(LocalDungeonNavigation.ActorBase(run)+source.StaticIndex));var monster=room.Monsters[source.StaticIndex];
                if(seed==0)Check.Throws<InvalidDataException>(()=>native.Roll(run,actor,monster)); // observed old direct-inner failure
                Check.True(decorated.SupportsStaticChest(run,actor,monster));
                var outcome=decorated.Plan(run,actor,monster,character);Check.True(outcome.WeiyangStaticChest is not null);
                var ground=LocalDungeonDropRules.Freeze(run,room,actor,1,outcome.Rewards);
                LocalWeiyangStaticChestRules.ValidateCommitted(run,room,actor,monster,outcome.WeiyangStaticChest,ground);
                Check.True(!run.Definition!.AllowsOrdinaryMonsterDrops);Check.Equal(native.Hash,outcome.WeiyangStaticChest!.NativeDropHash);
                Check.True(outcome.Rewards.All(r=>r.Weiyang is null));
                Check.Throws<InvalidDataException>(()=>LocalWeiyangStaticChestRules.ValidateCommitted(run,room,actor,monster,outcome.WeiyangStaticChest! with {ShadowActorFirst=401},ground));
                if(outcome.Rewards.Length>0){positive++;total+=outcome.Rewards.Length;}
            }
        }
        Check.True(total>0);Console.WriteLine($"StaticChest sources={sources.PreparedStaticChestDefinitions.Length} templates={samples.Length} sampled=512 nonempty={positive} rewards={total}");
        return Task.CompletedTask;
    }
}
