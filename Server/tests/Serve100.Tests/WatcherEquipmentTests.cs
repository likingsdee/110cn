using System.Collections.Immutable;
using System.Text.Json;
using System.Text.RegularExpressions;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class WatcherEquipmentTests
{
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Actual Terminal Guide guaranteed epic all raid intervals and complete mythology are frozen independently",TerminalPlans);
        yield return("Actual110 Watcher resources load the expanded epic pool and unchanged Terminal Guide pools",ActualClient110Pools);
        yield return("Actual Watcher equipment bridge preserves epic198 mythic35 invasion intervals and complete instances",ActualPlans);
        yield return("Actual Watcher frozen maze variants reject changed room actor fatigue flags and reward sources",ActualVariants);
    }
    private static ImmutableArray<LocalDungeonDefinition> Definitions(PvfResourceProvider resources)
    {
        var quests=new LocalQuestCatalog(resources);quests.Prepare();
        var result=new LocalDungeonCatalog(resources,quests).PreparedDefinitions().Where(d=>d.Id==LocalWatcherRules.Dungeon).OrderBy(d=>d.MazeIndex).ToImmutableArray();
        Check.Equal(4,result.Length);return result;
    }
    private static PvfResourceProvider Provider()=>new(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
    private static ImmutableArray<(uint Id,uint Weight)> Pool(string table,int area,int pool)
    {
        string block=Regex.Matches(table,@"\[drop area\]\s*(\d+)(.*?)\[/drop area\]",RegexOptions.Singleline)
            .Cast<Match>().Single(m=>m.Groups[1].Value==area.ToString(System.Globalization.CultureInfo.InvariantCulture)).Groups[2].Value;
        var values=LocalGameplayResourceText.Blocks(block,"drop epic item list").Select(LocalGameplayResourceText.Integers)
            .Single(row=>row.Length!=0&&row[0]==pool).RemoveAt(0);
        Check.True(values.Length%2==0);
        return values.Chunk(2).Select(row=>(checked((uint)row[0]),checked((uint)row[1]))).ToImmutableArray();
    }
    private static LocalWatcherReward Plan(LocalWatcherEquipmentCatalog catalog,LocalWatcherResources source,uint draw)
    {
        int calls=0;var plan=catalog.Plan(source,17,_=>calls++==0?draw:0);
        Check.Equal(draw,plan.Outcome);if(draw>=155500)Check.Equal(1,calls);else Check.True(calls>=2);
        return plan;
    }
    private static void Instance(LocalDungeonDropReward reward,bool mythic)
    {
        Check.True(reward.Template is not null);var template=reward.Template!;
        Check.Equal(1u,reward.QualitySeed);Check.Equal(template.MaximumDurability,reward.Durability);Check.Equal(0u,reward.StackCount);
        Check.Equal(mythic,reward.Mythology is not null);Check.True(LocalMythologyRules.Valid(template,reward.Mythology));
        if(mythic)
        {
            var state=reward.Mythology!;Check.True(state.Valid);Check.Equal(template.MythologyHash,state.SourceHash);
            Check.Equal(template.MythologyOptions,state.Count);Check.True(state.Count is 3 or 4);Check.Equal((byte)0,state.Fifth);
        }
        LocalDungeonDropRules.ValidateReward(reward);
        var raw=reward.Mythology is null?new byte[119].ToImmutableArray():LocalMythologyRules.Raw(reward.Mythology);
        var item=new LocalItemAsset(Guid.Empty,template,1,0,template.FirstBagSlot,new(reward.QualitySeed,reward.Durability){Mythology=reward.Mythology},raw,[]);
        Check.True(LocalItemRules.SupportedNew(item));LocalMythologyRules.Validate(item);
        if(reward.Mythology is {} actual)Check.Bytes(actual.Bytes(),item.Raw119.AsSpan(114,5).ToArray());
    }
    private static Task ActualClient110Pools()
    {
        const string pvfPath=@"C:\Games\110CN\110CN\Script.pvf";
        const string profilePath=@"C:\Games\110CN\analysis-20261123\startup-recovery\resource-material-scan-20261123-192026\Client110Profile.json";
        if(!File.Exists(pvfPath)||!File.Exists(profilePath))
            return Task.CompletedTask;
        using var resources=new PvfResourceProvider(pvfPath,profilePath,budgetPolicy:ResourceBudgetPolicy.Client110);
        var items=new LocalPvfItemTemplates(resources);
        var catalog=new LocalWatcherEquipmentCatalog(resources,new LocalOculusBossEquipmentCatalog(resources,items));
        Check.Equal(237,catalog.Prepare());
        Check.Equal(237,catalog.Prepare());
        string table=resources.ReadText("etc/helldropepicitemtable.etc",1048576);
        var epic=Pool(table,78,2);
        Check.Equal(202,epic.Length);
        foreach(uint id in new uint[]{117000127,117000128,117010137,117010138})
            Check.Equal(12500u,epic.Single(row=>row.Id==id).Weight);
        Check.True(Pool(table,120,2).SequenceEqual(Pool(table,78,3)));
        return Task.CompletedTask;
    }

    private static Task ActualPlans()
    {
        using var resources=Provider();var items=new LocalPvfItemTemplates(resources);
        var shared=new LocalOculusBossEquipmentCatalog(resources,items);var catalog=new LocalWatcherEquipmentCatalog(resources,shared);
        Check.Equal(233,catalog.Prepare());Check.Equal(64,catalog.Hash.Length);
        var source=Definitions(resources)[0].Watcher!;
        string table=resources.ReadText("etc/helldropepicitemtable.etc",1048576);
        var epic=Pool(table,78,2);var mythic=Pool(table,120,2);
        Check.Equal(198,epic.Length);Check.Equal(35,mythic.Length);Check.True(mythic.SequenceEqual(Pool(table,78,3)));
        foreach(var (draw,intruder,pool) in new (uint,uint,byte)[]{(0,109013261,2),(149999,109013261,2),
            (150000,109013271,3),(155499,109013271,3),(155500,0,0),(999999,0,0)})
        {
            var plan=Plan(catalog,source,draw);LocalWatcherRules.Validate(source,plan);
            Check.Equal(catalog.Hash,plan.Hash);Check.Equal(source.Hash,plan.ResourceHash);
            if(intruder==0){Check.True(plan.Intruder is null&&plan.Equipment is null);continue;}
            Check.Equal(intruder,plan.Intruder!.Code);Check.Equal((byte)0,plan.Intruder.Kind);
            var equipment=plan.Equipment!;Check.Equal(pool,equipment.Pool);LocalOculusBossEquipmentRules.Validate(equipment);
            Check.Equal(0u,equipment.Draw);Check.Equal(0u,equipment.Start);Check.Equal((pool==2?epic:mythic)[0].Id,equipment.Reward!.Template!.TemplateId);
            Instance(equipment.Reward,pool==3);
        }
        foreach(var (draw,intruder) in new (uint,uint)[]{(0,109013261),(299999,109013261),(300000,109013271),
            (305499,109013271),(305500,0),(999999,0)})
        {
            int calls=0;var boosted=catalog.Plan(source,17,_=>calls++==0?draw:0,true);
            Check.True(boosted.PrionBoost);LocalWatcherRules.Validate(source,boosted);
            Check.Equal(intruder,boosted.Intruder?.Code??0);
            if(boosted.Equipment is {} selected)Instance(selected.Reward!,intruder==109013271);
        }
        Check.Equal(JsonSerializer.Serialize(catalog.Plan(source,123)),JsonSerializer.Serialize(catalog.Plan(source,123)));
        // Retain every real candidate interval. An unavailable template must
        // reject its selected Watcher outcome without drawing another row.
        foreach(var (rows,pool) in new[]{(epic,(byte)2),(mythic,(byte)3)})
        {
            uint start=0;int checkedRows=0;
            foreach(var row in rows)
            {
                int calls=0;uint selected=start;
                var candidate=shared.Plan(Guid.Parse("2d0c1a30-82a1-40dc-a462-629600610011"),402,
                    _=>calls++==0?(pool==3?0u:LocalOculusBossEquipmentRules.ReferenceMythic):calls==2?selected:0);
                if(candidate.UnavailableItem is {} unavailable)
                {
                    Check.Equal(row.Id,unavailable);int watcherCalls=0;
                    Check.Throws<InvalidDataException>(()=>catalog.Plan(source,17,_=>watcherCalls++==0?(pool==3?150000u:0u):selected));
                    Check.Equal(2,watcherCalls);Check.True(candidate.Reward is null);
                }
                else Check.Equal(row.Id,candidate.Reward!.Template!.TemplateId);
                checkedRows++;start=checked(start+row.Weight);
            }
            Check.Equal(rows.Length,checkedRows);
        }
        return Task.CompletedTask;
    }
    private static Task ActualVariants()
    {
        using var resources=Provider();var items=new LocalPvfItemTemplates(resources);
        var catalog=new LocalWatcherEquipmentCatalog(resources,new LocalOculusBossEquipmentCatalog(resources,items));catalog.Prepare();
        foreach(var prepared in Definitions(resources))
        {
            foreach(uint draw in new uint[]{0,150000,155500})
            {
                var plan=Plan(catalog,prepared.Watcher!,draw);var frozen=LocalWatcherRules.Freeze(prepared,plan);
                Check.True(prepared.MatchesPreparedVariant(frozen));
                var reloaded=JsonSerializer.Deserialize<LocalDungeonDefinition>(JsonSerializer.Serialize(frozen))!;
                Check.True(prepared.MatchesPreparedVariant(reloaded));
                LocalDungeonDefinition Boss(LocalDungeonDefinition definition,Func<LocalDungeonRoom,LocalDungeonRoom> change)=>definition with
                    {Rooms=definition.Rooms.Select(room=>room.X==definition.BossX&&room.Y==definition.BossY?change(room):room).ToImmutableArray()};
                var boss=frozen.Rooms.Single(room=>room.X==frozen.BossX&&room.Y==frozen.BossY);
                int index=Enumerable.Range(0,boss.Monsters.Length).First(i=>!boss.Monsters[i].WatcherIntruder);
                foreach(var altered in new[]{frozen with {EntryFatigueCost=7},frozen with {RoomFatigueCost=1},frozen with {DisableExperience=!frozen.DisableExperience},
                    frozen with {ResourceHash=new('F',64)},Boss(frozen,room=>room with {MapId=room.MapId+1}),
                    Boss(frozen,room=>room with {PassiveObjectCodes=room.PassiveObjectCodes.Add(123)}),
                    Boss(frozen,room=>room with {Monsters=room.Monsters.SetItem(index,room.Monsters[index] with {Level=134})}),
                    Boss(frozen,room=>room with {Monsters=room.Monsters.SetItem(index,room.Monsters[index] with {HellPhase=1})}),
                    frozen with {WatcherReward=plan with {Policy="changed"}},frozen with {WatcherReward=plan with {Outcome=1000000}},
                    frozen with {WatcherReward=plan with {ResourceHash=new('F',64)}}})
                    Check.True(!prepared.MatchesPreparedVariant(altered));
                if(plan.Equipment?.Reward is {} reward)
                    Check.True(!prepared.MatchesPreparedVariant(frozen with {WatcherReward=plan with
                        {Equipment=plan.Equipment with {Reward=reward with {QualitySeed=0}}}}));
            }
        }
        return Task.CompletedTask;
    }
}
