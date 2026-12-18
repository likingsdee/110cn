using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class BlackExileRewardTests
{
    private const string Hash="AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private static readonly DateTimeOffset Now=DateTimeOffset.Parse("2026-11-13T12:00:00Z");
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Black and Exile rewards retain every selector and variable stage prefix",Selectors);
        yield return("Black and Exile rewards redraw every booster group and freeze complete ordinary grants",Planning);
        yield return("Black and Exile reward preparation rejects unavailable unchosen candidates and malformed raw rows",Rejects);
        yield return("Black and Exile unlimited rewards keep every independent completion beyond byte counters and dedupe replay",()=>Claims(true));
        yield return("Black and Exile reward claim plans keep one challenge fact shared period mirrors and backwards clock exhaustion",()=>Claims());
        yield return("Black and Exile special reward leaves construct complete native core and independent pending rune detail",SpecialLeaves);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual Black and Exile rewards prepare every main pool and complete ordinary and special outcomes",ActualResources);}

    private static Task Selectors()
    {
        var catalog=Catalog();Check.Equal(3,catalog.Prepared.Length);
        var source=catalog.Get(100000521)!;
        Check.Equal(4,source.Rows.Length);Check.Equal((byte)2,source.RoundCount);
        Check.Equal(1,source.Limit);Check.Equal(1,source.CycleRaw);
        Check.True(source.Rows[0].RawColumns.SequenceEqual(new[]{100,0,-1,2,0,3,0,1}));
        Check.True(source.Rows[1].RawColumns.SequenceEqual(new[]{101,0,-1,2,1,7,0,1}));
        Check.Equal(1,source.Rows[2].KindRaw);Check.Equal(2,source.Rows[2].PartyKindRaw);
        Check.Equal(5,source.Rows[3].KindRaw);Check.Equal(6U,source.Rows[3].Count);
        Check.Equal(100000521U,catalog.Get(100000526)!.CounterDungeonId);
        Check.Equal(100000381U,catalog.Get(100000381)!.CounterDungeonId);
        return Task.CompletedTask;
    }
    private static Task Planning()
    {
        var catalog=Catalog();var plan=catalog.Plan(100000521,0,_=>0,Now);
        Check.Equal((byte)2,plan.RoundCount);Check.Equal(2,plan.Rounds.Length);
        Check.True(plan.Rounds.All(round=>round.SelectedRow==0&&round.Container==100));
        Check.True(plan.OrdinaryGrants.Select(grant=>grant.Count).SequenceEqual(new uint[]{2,3,2,3}));
        Check.True(plan.OrdinaryGrants.All(grant=>grant.PreserveIdentity==Guid.Empty&&grant.Raw119.Length==119));
        Check.True(plan.SpecialGrants.IsEmpty);LocalBlackExileRewardRules.Validate(plan);
        Check.Equal(JsonSerializer.Serialize(plan),JsonSerializer.Serialize(catalog.Plan(100000521,-1,_=>0,Now)));
        Check.True(catalog.Plan(100000521,1,_=>0,Now).Rounds.All(round=>round.Container==101));
        Check.Equal(4,LocalBlackExileRewardRules.Grants(plan).Length);
        Check.Throws<InvalidDataException>(()=>catalog.Plan(100000521,2,_=>0,Now));
        Check.Throws<InvalidDataException>(()=>catalog.Plan(100000521,0,upper=>upper,Now));
        Check.Throws<InvalidDataException>(()=>catalog.Plan(123,0,_=>0,Now));
        return Task.CompletedTask;
    }
    private static Task Rejects()
    {
        foreach(string bad in new[]{Special().Replace("-1 2 1","-1 3 1",StringComparison.Ordinal),
            Special().Replace("100 0 -1 2 0 3 0 1","100 0 -1 2 0 3 0",StringComparison.Ordinal),
            Special().Replace("100000526 100000521","100000526 100000381",StringComparison.Ordinal)})
            Check.Throws<InvalidDataException>(()=>Catalog(bad));
        Check.Throws<InvalidDataException>(()=>Catalog(read:id=>id==501?throw new InvalidDataException("Unchosen leaf absent"):Source(id)));
        Check.Throws<InvalidDataException>(()=>Catalog(read:id=>id==100?Source(id) with
            {Text=Source(id).Text.Replace("1 500 1 2","1 500 1 0",StringComparison.Ordinal)}:Source(id)));
        return Task.CompletedTask;
    }
    private static Task Claims(bool unlimited=false)
    {
        var stats=new LocalCharacterStats(new[]{"hp_max","mp_max","strength","vitality","intelligence","spirit",
            "fire_resistance","water_resistance","dark_resistance","light_resistance","inventory_limit",
            "hp_regen_speed","mp_regen_speed","move_speed","attack_speed","cast_speed","hit_recovery","jump_power","weight"}
            .ToImmutableDictionary(key=>key,key=>key=="inventory_limit"?1000000L:100L));
        var character=new LocalCharacter(1,0,"REWARD",0,100,1,0,stats,38,0,100,200,5,0,Hash);
        Guid owner=Guid.Parse("11111111-2222-3333-4444-555555555555"),challenge=Guid.Parse("11111111-AAAA-BBBB-CCCC-555555555555");
        var account=new LocalAccountSnapshot("reward-test",owner,1,LocalEntryPhase.TownReady,[character],character);
        var before=new LocalAssetsSnapshot(owner,1,1,0,[]);
        var catalog=Catalog();var definition=catalog.Get(100000521)!.Definitions[0];var run=LocalDungeonState.Empty with {Owner=owner,Epoch=1,CharacterId=1,
            RunId=Guid.Parse("22222222-AAAA-BBBB-CCCC-555555555555"),Phase=LocalDungeonPhase.Ready,
            Definition=definition,DungeonCleared=true};
        var reward=catalog.Plan(definition,0,_=>0,Now);
        string proof=JsonSerializer.Serialize(new{Challenge=challenge,run.RunId,SceneHash=definition.ResourceHash,CommittedDeath="synthetic-coordinator-proof"});
        var claim=LocalBlackExileRewardRules.PlanClaim(account,before,challenge,run,reward,Now,proof);
        string largeProof=JsonSerializer.Serialize(new{Challenge=challenge,Pad=new string('x',70000)});
        var largeClaim=LocalBlackExileRewardRules.PlanClaim(account,before,Guid.NewGuid(),run,reward,Now,largeProof);
        Check.True(largeClaim.Receipt.Input.Length>65536);
        Check.Equal(2,largeClaim.Assets.Receipts.Count);
        const string mirrorPrefix="black-exile-reward-count:challenge:";
        foreach(string invalid in new[]{Guid.Empty.ToString("N"),challenge.ToString("D"),challenge.ToString("N").ToUpperInvariant(),"absent"})
            Check.True(!LocalRewardReceiptRules.BoundedInput(mirrorPrefix+invalid,largeClaim.Receipt.Input));
        Check.True(!LocalRewardReceiptRules.BoundedInput("ordinary-reward",new string('x',65537)));
        Check.Equal(1,claim.Ordinal);Check.Equal(2,claim.Assets.Receipts.Count);
        Check.True(claim.Assets.Items.All(item=>item.InstanceId==Guid.Empty));
        Check.True(before.Items.IsEmpty&&before.Receipts.IsEmpty);
        var actual=claim.Assets.Items.Select((row,index)=>row with {InstanceId=new Guid(index+1,0,0,new byte[8])}).ToImmutableArray();
        var grants=actual.Select(row=>new LocalAssetGrantResult(row.InstanceId,row.Template.TemplateId,row.Location,row.Slot,row.Count)).ToImmutableArray();
        var saved=claim.Assets with {Revision=1,Items=actual,Receipts=claim.Assets.Receipts.ToImmutableDictionary(pair=>pair.Key,
            pair=>pair.Value with {Revision=1,Grants=grants})};
        character=claim.Character with {Revision=1};account=account with {Selected=character,Characters=[character]};
        var replay=LocalBlackExileRewardRules.PlanClaim(account,saved,challenge,run,reward,Now.AddDays(1),proof);
        Check.True(ReferenceEquals(saved,replay.Assets));Check.Equal(1,replay.Ordinal);
        if(unlimited)
        {
            var flag=typeof(LocalBlackExileRewardPlan).GetProperty("UnlimitedChallenges");
            Check.True(flag is not null,"Black/Exile rewards must retain an explicit unlimited per-challenge policy");flag!.SetValue(reward,true);
            var history=saved.Receipts;
            for(int i=0;i<260;i++)
            {
                challenge=Guid.NewGuid();run=run with {RunId=Guid.NewGuid()};
                var next=LocalBlackExileRewardRules.PlanClaim(account,saved,challenge,run,reward,Now,proof);
                Check.True(next.Ordinal>0,"A new legitimate unlimited challenge must receive its complete reward");
                var materialized=LocalItemRules.WithItems(next.Assets,LocalItemRules.All(next.Assets).Select(item=>item.InstanceId==Guid.Empty?item with {InstanceId=Guid.NewGuid()}:item));
                var actualGrants=LocalAssetMutations.Granted(saved,materialized);long revision=saved.Revision+1;
                materialized=LocalReceiptChanges.MapNewReceipts(saved,materialized,row=>row with {Revision=revision,
                    Grants=LocalReceiptChanges.MaterializedGrants(row,materialized,actualGrants)}) with {Revision=revision};
                account=LocalAssetsRules.ProposedGameplayAccount(account,saved,next.Character,materialized);saved=materialized;
                var repeated=LocalBlackExileRewardRules.PlanClaim(account,saved,challenge,run,reward,Now,proof);
                Check.True(ReferenceEquals(saved,repeated.Assets));
            }
            Check.True(history.All(row=>saved.Receipts[row.Key]==row.Value));return Task.CompletedTask;
        }
        var exhausted=LocalBlackExileRewardRules.PlanClaim(account,saved,Guid.NewGuid(),run with {RunId=Guid.NewGuid()},reward,Now.AddDays(-2),proof);
        Check.Equal(0,exhausted.Ordinal);Check.True(ReferenceEquals(saved,exhausted.Assets));
        Check.Throws<InvalidDataException>(()=>LocalBlackExileRewardRules.PlanClaim(account,saved,challenge,run,reward,Now,"{}"));
        var broken=saved with {Receipts=saved.Receipts.Remove(saved.Receipts.Keys.Single(key=>key.StartsWith("black-exile-reward-count:",StringComparison.Ordinal)))};
        Check.Throws<InvalidDataException>(()=>LocalBlackExileRewardRules.PlanClaim(account,broken,Guid.NewGuid(),run,reward,Now,proof));
        Check.Throws<InvalidDataException>(()=>LocalBlackExileRewardRules.PlanClaim(account,saved,Guid.NewGuid(),run with {DungeonCleared=false},reward,Now,proof));
        return Task.CompletedTask;
    }
    private static Task SpecialLeaves()
    {
        var template=new LocalSpecialTemplate(500,LocalSpecialItemKind.RuneStone,320,0,95,1,Hash)
            {RuneStone=new(0,2,0,1,9)};
        var product=new LocalGiftSpecialProduct(template,ImmutableDictionary<byte,ushort>.Empty,0,0,1);
        var catalog=Catalog(read:id=>id==500?Source(id) with {SpecialProduct=product}:Source(id));
        var plan=catalog.Plan(100000521,0,_=>0,Now);LocalBlackExileRewardRules.Validate(plan);
        Check.Equal(10,plan.SpecialGrants.Length);Check.True(plan.OrdinaryGrants.IsEmpty);
        Check.True(plan.SpecialGrants.All(grant=>grant.Core153.Length==153&&grant.RuneStone?.DetailId==Guid.Empty
            &&grant.Template==template&&grant.Attributes.QualitySeed==1));
        return Task.CompletedTask;
    }

    private static Task ActualResources()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),
            Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json"));
        var catalog=PrepareActualRewards(resources);
        int specialPlans=0;
        foreach(var source in catalog.Prepared)
        {
            var difficulties=source.Definitions.SelectMany(def=>def.SelectableDifficulties.IsEmpty?[def.Difficulty]:def.SelectableDifficulties).Distinct();
            foreach(byte difficulty in difficulties)
            foreach(int stage in source.Rows.Where(row=>row.KindRaw==0).Select(row=>row.StageRaw??0).Distinct())
            {
                var definition=source.Definitions[0] with {Difficulty=difficulty};
                var rows=source.Rows.Where(row=>row.KindRaw==0&&(row.DifficultyRaw==difficulty||row.DifficultyRaw==-1&&row.StageRaw==stage)).ToArray();
                uint ticket=0;
                foreach(var row in rows)
                {
                    if(row.Weight>0)
                    {
                        bool first=true;uint selected=ticket;
                        var plan=catalog.Plan(definition,stage,upper=>first?(first=false,selected).Item2:0,Now);
                        LocalBlackExileRewardRules.Validate(plan);Check.Equal(row.Index,plan.Rounds[0].SelectedRow);
                        Check.True(!plan.OrdinaryGrants.IsEmpty||!plan.SpecialGrants.IsEmpty);
                        Check.Equal(source.RoundCount,plan.RoundCount);
                        if(!plan.SpecialGrants.IsEmpty)specialPlans++;
                    }
                    ticket=checked(ticket+row.Weight);
                }
            }
        }
        Check.Equal(7,catalog.Prepared.Count(source=>source.CycleRaw==1));
        Check.Equal(4,catalog.Prepared.Count(source=>source.CycleRaw==0));
        File.WriteAllText(Path.Combine(Program.Work,"black-exile-reward-resource-evidence.json"),JsonSerializer.Serialize(new
        {SpecialPlans=specialPlans,Sources=catalog.Prepared.Select(source=>new{source.DungeonId,source.CounterDungeonId,source.Limit,
            source.CycleRaw,source.RoundCount,source.ResourceHash,DefinitionCount=source.Definitions.Length,Rows=source.Rows,
            ContainerCount=source.Containers.Count,OrdinaryTemplateCount=source.Templates.Count,SpecialProductCount=source.SpecialProducts.Count})},
            new JsonSerializerOptions{WriteIndented=true}));
        // This PVF awards intact talisman/rune boxes as ordinary leaves. Their
        // later open action uses the prepared gift owner; do not auto-open them here.
        Check.True(catalog.Prepared.All(source=>source.Templates.Count+source.SpecialProducts.Count>0));
        return Task.CompletedTask;
    }
    internal static LocalBlackExileRewardCatalog PrepareActualRewards(PvfResourceProvider resources)
    {
        var black=new LocalBlackPurgatoryCatalog(resources);black.Prepare();
        var exile=new LocalExileCatalog(resources);exile.Prepare();
        var dungeonIndex=resources.ReadIndex("dungeon",1048576);var maps=resources.ReadIndex("map",1048576);
        var monsters=resources.ReadIndex("monster",1048576);var aics=resources.ReadIndex("aicharacter",1048576);
        var daily=ImmutableArray.CreateBuilder<LocalDungeonDefinition>();
        foreach(uint id in new uint[]{100000522,100000523,100000524,100000525})
        {
            string text=resources.ReadText(dungeonIndex.Entries[id],1048576);
            int count=System.Text.RegularExpressions.Regex.Matches(text,@"(?im)^\[maze info\]").Count;
            for(int maze=0;maze<count;maze++)daily.Add(LocalDungeonCatalog.ParseDefinition(id,text,
                map=>resources.ReadText(maps.Entries[map],1048576),monster=>monsters.Entries.ContainsKey(monster),
                mazeIndex:maze,mainline:true,knownAic:aic=>aics.Entries.ContainsKey(aic))! with {UsesOrdinaryRewards=false});
        }
        Check.Equal(18,daily.Count);
        var dungeons=black.Modes.SelectMany(mode=>mode.Mazes.Select(maze=>maze.Dungeon))
            .Concat(exile.Modes.SelectMany(mode=>mode.Dungeons).Select(row=>row.Dungeon)).Concat(daily);
        var items=new LocalPvfItemTemplates(resources);var commerce=new Serve100.Infrastructure.Resources.LocalCommerceCatalog(resources);
        var catalog=new LocalBlackExileRewardCatalog(resources,items,commerce);catalog.Prepare(dungeons);
        return catalog;
    }

    private static LocalBlackExileRewardCatalog Catalog(string? special=null,Func<uint,LocalBlackExileRewardCatalog.Source>? read=null)
        =>LocalBlackExileRewardCatalog.Parse(special??Special(),Definitions(),read??Source);
    private static LocalDungeonDefinition[] Definitions()=>new uint[]{100000521,100000526,100000381}.Select(id=>
        new LocalDungeonDefinition(id,100,0,0,0,new(0,0,1,[])){Difficulty=id==100000381?(byte)4:(byte)2,
            SelectableDifficulties=[id==100000381?(byte)4:(byte)2],ResourceHash=Hash,UsesOrdinaryRewards=false}).ToArray();
    private static string Special()=>"[dungeon special reward add]\n"+string.Concat(new uint[]{100000521,100000526}.Select(id=>
        $"[dungeon]\n{id} 0 1 1 100 0 -1 2 0 3 0 1 101 0 -1 2 1 7 0 1 102 1 -1 2 0 10000 0 1 2 103 5 4 10000 0 6\n[/dungeon]\n"))
        +"[dungeon]\n100000381 0 1 1 100 0 4 1 0 1\n[/dungeon]\n[/dungeon special reward add]\n"
        +"[dungeon special reward count share]\n100000526 100000521\n[/dungeon special reward count share]\n"
        +"[double reward dungeon list]\n100000521 100000526 100000381\n[/double reward dungeon list]\n";
    private static LocalBlackExileRewardCatalog.Source Source(uint id)=>id switch
    {
        >=100 and <=103=>new(false,$"stackable/{id}.stk","[stackable type]\n`[booster]` 0\n[booster info]\n[etc]\n1 500 1 2 501 1 4\n[/etc]\n[etc]\n1 500 1 3\n[/etc]\n[/booster info]\n",Hash),
        500 or 501=>new(false,$"stackable/{id}.stk","[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n[stackable type]\n`[material]` 0\n",Hash),
        _=>throw new InvalidDataException("Synthetic reward source absent")
    };
}
