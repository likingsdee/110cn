using System.Collections.Immutable;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Import95Jp;

internal static partial class Program
{
    private static async Task<int> StoryProgressSelfTest(string oldPvf,string pvf,string clientProfile,string source,string original,string output)
    {
        if(Directory.Exists(output))throw new IOException("Use a new private verification directory");Directory.CreateDirectory(output);
        int checks=0;void Check(bool value,string reason){checks++;if(!value)throw new InvalidDataException(reason);}
        var evidence=BuildStoryEvidence(oldPvf,pvf,clientProfile,source);string evidencePath=Path.Combine(output,"story-evidence.json");DurableJson(evidencePath,evidence);
        var imported=JsonSerializer.Deserialize<Plan>(File.ReadAllBytes(original))!;
        var rows=imported.Rows.Where(r=>r.Table=="local_entry_characters").OrderBy(r=>Number(r,"id")).ToList();
        var pure=Replace(rows[0],("id",60000),("account",Bytes("story_pure110")),("name","StoryPure110"),("name_key",Bytes("STORYPURE110")));
        rows.Add(pure);Guid databaseId=Guid.NewGuid(),serverUuid=Guid.NewGuid();const string database="dnf110_import95_story_rehearsal";
        var snapshot=new StorySnapshot(databaseId,serverUuid,database,rows,[new(imported.Operation,databaseId,serverUuid,database,imported.SourceSha256,FileHashMaterial(original),imported.SourceExportSha256)]);
        var plan=BuildStoryPlan(snapshot,original,source,evidencePath,pvf,clientProfile,Guid.NewGuid());
        DurableJson(Path.Combine(output,"story-plan-fixture.json"),plan);
        Check(plan.After.Last().Cells.SequenceEqual(pure.Cells),"Pure110 character was modified");
        Check(plan.After.Count==rows.Count,"Character count changed");
        var repeat=BuildStoryPlan(snapshot with {Characters=plan.After},original,source,evidencePath,pvf,clientProfile,Guid.NewGuid());
        SameRows(plan.After,repeat.After);checks++;
        var changed=rows.Zip(plan.After).Where(p=>!p.First.Cells.SequenceEqual(p.Second.Cells)).ToArray();Check(changed.Length>0,"Source evidence recovered no story progress");
        foreach(var (before,after) in changed)
        {
            var a=JsonNode.Parse(Blob(before,"gameplay_json"))!;var b=JsonNode.Parse(Blob(after,"gameplay_json"))!;
            a["Quests"]!["Cleared"]=b["Quests"]!["Cleared"]!.DeepClone();Check(JsonNode.DeepEquals(a,b),"Unrelated gameplay changed");
            Check(Number(after,"revision")==Number(before,"revision")+1,"Revision did not advance once");
        }
        var target=changed[0].First;var targetAfter=changed[0].Second;var beforeProfile=StoryCharacter(target).Gameplay;
        ushort newly=StoryCharacter(targetAfter).Gameplay.Quests.Cleared.Keys.First(id=>!beforeProfile.Quests.Cleared.ContainsKey(id));
        var custom=JsonNode.Parse(Blob(target,"gameplay_json"))!;custom["FutureStoryField"]=JsonNode.Parse("{\"Nested\":[1,2,3]}");
        custom["Quests"]!["Cleared"]!["62000"]=4;custom["Quests"]!["Active"]![newly.ToString()]=JsonNode.Parse("{}");
        byte[] customBytes=JsonSerializer.SerializeToUtf8Bytes(custom);var merged=JsonNode.Parse(MergeStoryJson(customBytes,StoryCharacter(targetAfter).Gameplay.Quests.Cleared))!;
        Check(merged["Quests"]!["Cleared"]![newly.ToString()] is null,"Active quest was also marked cleared");
        Check(merged["Quests"]!["Cleared"]!["62000"]!.GetValue<byte>()==4,"Existing quest answer was replaced");
        Check(JsonNode.DeepEquals(merged["FutureStoryField"],custom["FutureStoryField"]),"Unknown saved fields were lost");
        using var resources=new PvfResourceProvider(pvf,clientProfile,stableSource:true,budgetPolicy:ResourceBudgetPolicy.Client110);
        var quests=new LocalQuestCatalog(resources);quests.Prepare();var catalog=new StoryCatalog(null,resources,quests,evidence);
        using var gzip=new GZipStream(File.OpenRead(source),CompressionMode.Decompress);using var sourceDocument=JsonDocument.Parse(gzip);
        var sourceRows=sourceDocument.RootElement.GetProperty("tables").GetProperty("character_completed_quests").EnumerateArray()
            .Where(r=>N(r,"character_id")==Number(target,"id")).ToArray();
        var daily=sourceRows.Select(r=>{var node=JsonNode.Parse(r.GetRawText())!;node["daily_period"]="1";return JsonSerializer.SerializeToElement(node);}).ToArray();
        Check(catalog.Recover(daily,StoryCharacter(target)).IsEmpty,"Daily facts became permanent story evidence");
        var activeCharacter=StoryCharacter(Replace(target,("gameplay_json",customBytes)));
        Check(!catalog.Recover(sourceRows,activeCharacter).ContainsKey(newly),"Active story identity was recovered");
        Check(catalog.Recover([],StoryCharacter(target)).IsEmpty,"Character level alone granted story progress");
        // Every inferred node must match the recipient's actual target branch.
        foreach(var (before,after) in changed)
        {
            var character=StoryCharacter(after);var oldState=StoryCharacter(before).Gameplay.Quests;
            foreach(ushort id in character.Gameplay.Quests.Cleared.Keys.Where(id=>!oldState.Cleared.ContainsKey(id)))
            {
                var q=quests.Get(id)!;
                Check(q.Grade=="epic"&&q.MinimumLevel<=95&&q.AccountStory==false&&q.AwakeningAward is null,"A side or advanced prerequisite was recovered");
                Check((q.Job<0||q.Job==character.Job)&&(q.Grow<0||q.Grow==(character.Gameplay.Progression.GrowType&15))
                    &&(q.Targets.IsEmpty||q.Targets.Any(t=>t.Matches(character)))&&!q.NonTargets.Any(t=>t.Matches(character)),"A different character branch was recovered");
            }
        }
        var towns=new TownRouteCatalog(resources);towns.Prepare();var roads=new Dictionary<ushort,List<ushort>>();
        foreach(var (before,after) in rows.Zip(plan.After))
        {
            var a=StoryCharacter(before);var b=StoryCharacter(after);
            for(ushort town=0;town<256;town++)
                if(towns.ChannelEntry(town,a) is null&&towns.ChannelEntry(town,b) is not null)
                {if(!roads.TryGetValue(town,out var ids))roads[town]=ids=[];ids.Add(b.Id);}
        }
        var dungeons=new LocalDungeonCatalog(resources,quests);var entries=new Dictionary<(int,uint),List<ushort>>();
        foreach(var (before,after) in rows.Zip(plan.After).Where(p=>!p.First.Cells.SequenceEqual(p.Second.Cells)))
        {
            var a=StoryCharacter(before);var b=StoryCharacter(after);
            for(int gate=0;gate<256;gate++)
                foreach(uint dungeon in dungeons.AvailableForCharacter(gate,b).Except(dungeons.AvailableForCharacter(gate,a)))
                {if(!entries.TryGetValue((gate,dungeon),out var ids))entries[(gate,dungeon)]=ids=[];ids.Add(b.Id);}
        }
        DurableJson(Path.Combine(output,"verification.json"),new{Policy=StoryPolicy,Checks=checks,Anchors=evidence.Anchors.Count,SourceCharacters=imported.Characters,Changed=changed.Length,
            Added=changed.Sum(p=>StoryCharacter(p.Second).Gameplay.Quests.Cleared.Count-StoryCharacter(p.First).Gameplay.Quests.Cleared.Count),
            TownEntries=roads.OrderBy(p=>p.Key).Select(p=>new{Town=p.Key,BeforeAllowed=false,AfterAllowed=true,Beneficiaries=p.Value.Count,Characters=p.Value}),
            DungeonEntries=entries.OrderBy(p=>p.Key.Item1).ThenBy(p=>p.Key.Item2).Select(p=>new{Gate=p.Key.Item1,Dungeon=p.Key.Item2,BeforeAllowed=false,AfterAllowed=true,Beneficiaries=p.Value.Count,Characters=p.Value}),
            EvidenceSha256=FileHashMaterial(evidencePath),RealTcp="NOT_RUN",ClientUi="NOT_OBSERVED"});
        Console.WriteLine(JsonSerializer.Serialize(new{Passed=true,Checks=checks,Anchors=evidence.Anchors.Count,Changed=changed.Length,TownEntries=roads.Count,DungeonEntries=entries.Count,Output=output}));
        await Task.CompletedTask;return 0;
    }
}
