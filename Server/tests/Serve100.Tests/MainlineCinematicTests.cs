using System.Collections.Immutable;
using System.Text.Json.Nodes;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class MainlineCinematicTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Mainline town cinematic3187 freezes movie122 town guide and native implicit callback",Town);
        yield return("Mainline dungeon movie plays in its cinematic stage layer and freezes the scene map",DungeonLayer);
    }

    internal static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Mainline dungeon cinematic commits loaded map receipt and recovers one claim after new owner reconnect",Dungeon);
    }

    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Mainline actual eleven cinematic quests freeze two town and nine dungeon movie resources",ActualResources);
    }
    private static Task ActualResources()
    {
        using var provider=new PvfResourceProvider(Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),
            Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json"));
        var expected=new (ushort Quest,uint Movie,uint Map)[]{(3272,420,70147),(3599,2406,76114),(3858,2710,70487),
            (3984,2843,76979),(3987,2845,76997),(3991,2863,77037),(4861,2910,312203),(4862,2911,312205),(4863,2912,312207)};
        var catalog=new LocalQuestCatalog(provider);catalog.Prepare(expected.Select(x=>x.Quest).Concat(new ushort[]{3158,3187}));
        foreach(var row in expected)
        {
            var q=catalog.Get(row.Quest)!;Check.True(q.UnsupportedReason is null);Check.Equal(LocalQuestKind.Cinematic,q.Kind);
            Check.Equal(row.Movie,q.DungeonCinematicTarget!.Movie);Check.Equal(row.Map,q.DungeonCinematicTarget.Map);
            Check.Equal(64,q.DungeonCinematicTarget.ResourceHash.Length);Check.True(!q.DestinationDungeons.IsEmpty);
            Check.True(q.TownCinematicTarget is null);
        }
        Check.Equal(new LocalQuestTownCinematicTarget(121,39,0),catalog.Get(3158)!.TownCinematicTarget!);
        Check.Equal(new LocalQuestTownCinematicTarget(122,39,1),catalog.Get(3187)!.TownCinematicTarget!);
        return Task.CompletedTask;
    }
    private const string Core="[grade]\n`[epic]`\n[type]\n`[look cinematic]`\n[sub type]\n-1\n[int data]\n122\n[/int data]\n";
    private static Task Town()
    {
        string text=Core+"[go guide]\n39 1 148 -1 `[bottom]`\n[pre required quest]\n3186\n[/pre required quest]\n";
        var q=LocalQuestCatalog.Parse(3187,text);Check.Equal(new LocalQuestTownCinematicTarget(122,39,1),q.TownCinematicTarget!);
        var catalog=new LocalGameplayRulesTests.QuestCatalog(LocalQuestCatalog.Parse(3186,LocalGameplayRulesTests.MeetNpc),q);
        var profile=new LocalGameplayProfile([],new(0,13,0,0,156,156,0,100,80),LocalQuestState.Empty,true);
        var c=new LocalCharacter(1,0,"CINEMA",0,1,1,0,new(ImmutableDictionary<string,long>.Empty),39,1,450,234,5,3,"HASH"){Gameplay=profile};
        var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,1,0,[]);
        Check.True(LocalQuestsRules.AcceptanceIssue(c,q,catalog) is not null);
        c=c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(3186,1)}}};
        Check.True(LocalQuestsRules.AcceptanceIssue(c,q,catalog) is null);
        c=LocalQuestsRules.Accept(c,assets,q,catalog);Check.Equal(1U,LocalQuestsRules.Remaining(c,assets,q,catalog));
        var native=LocalQuestsPackets.ReadTrigger(Convert.FromHexString("2100730C0000"));Check.Equal((ushort)3187,native.Id);Check.True(!native.HasExplicitTrigger);
        foreach(var wrong in new[]{c with {Town=38},c with {Area=0}})
            Check.Throws<InvalidDataException>(()=>LocalQuestsRules.Trigger(wrong,assets,q,0,0,catalog));
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.Trigger(c,assets,q,0,0,catalog,hasExplicitTrigger:true));
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.Trigger(c,assets,q,0,1,catalog));
        var done=LocalQuestsRules.Trigger(c,assets,q,0,0,catalog);Check.Equal(0U,LocalQuestsRules.Remaining(done,assets,q,catalog));
        Check.True(done.Gameplay.Quests.Active[q.Id].Receipts.SetEquals(new[]{"cinematic:122"}));
        Check.True(ReferenceEquals(done,LocalQuestsRules.Trigger(done,assets,q,0,0,catalog)));
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(3187,Core));
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(3187,text+"[dungeon info]\n33 -1\n[/dungeon info]\n"));
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(3187,text+"[auto accept]\n`enter town` 40\n"));
        return Task.CompletedTask;
    }
    private static async Task Dungeon()
    {
        var q=LocalQuestCatalog.Parse(3272,Core.Replace("122","420",StringComparison.Ordinal)+"[dungeon info]\n33 -1\n[/dungeon info]\n")
            with {DungeonCinematicTarget=new(420,70147,new string('A',64))};
        var catalog=new LocalGameplayRulesTests.QuestCatalog(q);
        await using var f=await QuestCinematicTests.Fixture.CreateMySql(catalog:catalog);
        var room=new LocalDungeonRoom(0,0,70147,[]);var other=new LocalDungeonRoom(1,0,70148,[]);
        var def=new LocalDungeonDefinition(33,1,0,1,0,room){Rooms=[room,other],ResourceHash=new string('B',64)};
        var run=new LocalDungeonState(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,LocalDungeonPhase.Ready,7,[33],def)
            {Room=room,RunId=Guid.NewGuid(),InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0),((byte)1,(byte)0))};
        CommandContext Context(LocalDungeonState? value)=>new(f.Account.OwnerGuid,new(true,0,null,
            ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),f.Account).Add(typeof(LocalAssetsSnapshot),f.Assets)
                .Add(typeof(LocalQuestAcceptReplay),f.Replay).Add(typeof(LocalDungeonState),value??LocalDungeonState.Empty)));
        async Task<LocalGameplayOutcome> Apply(SessionCommand command,LocalDungeonState? value,LocalGameplayStatus expected,bool discard=false)
        {
            var effect=await f.Executor().ExecuteAsync(command,Context(value),default);using var prepared=effect.Prepared;
            if(discard){Check.True(prepared is not null);return (LocalGameplayOutcome)prepared!.Success.Outcome!;}
            var publication=prepared?.Success??effect;Check.True(prepared?.Commit() is null);var result=(LocalGameplayOutcome)publication.Outcome!;
            Check.Equal(expected,result.Result);
            if(result.Apply){f.Account=result.Account;f.Assets=result.Assets!;f.Replay=result.QuestReplay??f.Replay;}return result;
        }
        var callback=new LocalQuestTriggerCommand(3272,0,0);
        await Apply(new LocalQuestAcceptCommand(3272),run,LocalGameplayStatus.Accepted);
        Check.Equal(1U,f.Account.Selected!.Gameplay.Quests.Active[3272].Remaining[0]);
        await Apply(new LocalQuestCompleteCommand(3272),run,LocalGameplayStatus.Rejected);
        foreach(var invalid in new LocalDungeonState?[]{null,run with {Phase=LocalDungeonPhase.Loading},run with {Room=other},
            run with {InitializedRooms=ImmutableHashSet<(byte,byte)>.Empty},run with {Owner=Guid.NewGuid()},run with {Epoch=run.Epoch+1}})
            await Apply(callback,invalid,LocalGameplayStatus.Rejected);
        await Apply(callback with {HasExplicitTrigger=true},run,LocalGameplayStatus.Rejected);
        await Apply(callback with {Increment=1},run,LocalGameplayStatus.Rejected);
        string pending=await f.ReadFactsAsync();await Apply(callback,run,LocalGameplayStatus.Progressed,discard:true);Check.Equal(pending,await f.ReadFactsAsync());
        await f.ExecuteMySqlAsync("""
            CREATE TRIGGER movie_callback_failure BEFORE UPDATE ON local_entry_characters FOR EACH ROW
                SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='movie callback failure'
            """);
        try{await Apply(callback,run,LocalGameplayStatus.PersistenceFailure);}
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER movie_callback_failure");}
        Check.Equal(pending,await f.ReadFactsAsync());
        await Apply(callback,run,LocalGameplayStatus.Progressed);Check.Equal(1,f.Assets.Receipts.Count);
        Check.Equal(0U,f.Account.Selected!.Gameplay.Quests.Active[3272].Remaining[0]);Check.True(f.Assets.Receipts.Single().Key.StartsWith("dungeon-cinematic:420:",StringComparison.Ordinal));
        string saved=await f.ReadFactsAsync();await Apply(callback,run,LocalGameplayStatus.Progressed);Check.Equal(saved,await f.ReadFactsAsync());
        await Apply(callback,run with {RunId=Guid.NewGuid()},LocalGameplayStatus.Progressed);Check.Equal(saved,await f.ReadFactsAsync());
        await Apply(callback,null,LocalGameplayStatus.Rejected);
        LocalQuestCinematic.RequireCompleted(f.Account.Selected!,f.Assets,q,run with {Room=other},f.Account);
        LocalQuestCinematic.RequireCompleted(f.Account.Selected!,f.Assets,q,null,f.Account);
        var durable=f.Assets;
        Check.Throws<InvalidDataException>(()=>LocalQuestCinematic.RequireCompleted(f.Account.Selected!,durable with {Receipts=durable.Receipts.Clear()},q,run,f.Account));
        var callbackReceipt=durable.Receipts.Single();
        foreach(var mutation in new (string Field,JsonNode Value)[]{("Character",JsonValue.Create((ushort)(f.Account.Selected!.Id+1))!),
            ("ObjectiveHash",JsonValue.Create(new string('C',64))!),("MovieHash",JsonValue.Create(new string('D',64))!),
            ("Run",JsonValue.Create(Guid.NewGuid())!),("Map",JsonValue.Create(70148U)!)})
        {
            var input=JsonNode.Parse(callbackReceipt.Value.Input)!;input[mutation.Field]=mutation.Value;
            var forged=durable with {Receipts=durable.Receipts.SetItem(callbackReceipt.Key,callbackReceipt.Value with {Input=input.ToJsonString()})};
            Check.Throws<InvalidDataException>(()=>LocalQuestCinematic.RequireCompleted(f.Account.Selected!,forged,q,null,f.Account));
        }
        Check.Throws<InvalidDataException>(()=>LocalQuestCinematic.RequireCompleted(f.Account.Selected!,durable,q with {Hash=new string('E',64)},null,f.Account));
        Check.Throws<InvalidDataException>(()=>LocalQuestCinematic.RequireCompleted(f.Account.Selected!,durable,
            q with {DungeonCinematicTarget=q.DungeonCinematicTarget! with {ResourceHash=new string('F',64)}},null,f.Account));
        var oldAccount=f.Account;
        await f.Reconnect(Guid.NewGuid());
        Check.True(oldAccount.OwnerGuid!=f.Account.OwnerGuid);Check.True(oldAccount.Epoch!=f.Account.Epoch);
        Check.Equal(0U,f.Account.Selected!.Gameplay.Quests.Active[3272].Remaining[0]);
        Check.Equal(callbackReceipt.Value.Input,f.Assets.Receipts[callbackReceipt.Key].Input);
        Check.Throws<InvalidDataException>(()=>LocalQuestCinematic.RequireCompleted(f.Account.Selected!,durable,q,null,f.Account));
        await Apply(callback,null,LocalGameplayStatus.Rejected);
        saved=await f.ReadFactsAsync();
        await f.ExecuteMySqlAsync("""
            CREATE TRIGGER movie_claim_failure BEFORE INSERT ON local_character_receipt_appends FOR EACH ROW
                SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='movie claim failure'
            """);
        try{await Apply(new LocalQuestCompleteCommand(3272),null,LocalGameplayStatus.PersistenceFailure);}
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER movie_claim_failure");}
        Check.Equal(saved,await f.ReadFactsAsync());
        await Apply(new LocalQuestCompleteCommand(3272),null,LocalGameplayStatus.Completed);Check.Equal(2,f.Assets.Receipts.Count);
        Check.Equal((byte)1,f.Account.Selected!.Gameplay.Quests.Cleared[3272]);
        saved=await f.ReadFactsAsync();await Apply(new LocalQuestCompleteCommand(3272),null,LocalGameplayStatus.Completed);Check.Equal(saved,await f.ReadFactsAsync());
        await f.Reconnect(Guid.NewGuid());saved=await f.ReadFactsAsync();
        await Apply(new LocalQuestCompleteCommand(3272),null,LocalGameplayStatus.Completed);Check.Equal(saved,await f.ReadFactsAsync());
        Check.Equal(2,f.Assets.Receipts.Count);
    }

    // I-0122：能源熔炉193 maze3 的钢铁意志-耐梅盖特死亡后，客户端 MOVE_MAP mode1 切到
    // 剧情舞台层70487播放电影2710；回调到达时 run.Room 仍是基础房70484，必须按 Scene
    // （舞台层）匹配任务 DungeonCinematicTarget.Map=70487，否则永久差1。
    private static Task DungeonLayer()
    {
        var q=LocalQuestCatalog.Parse(3858,Core.Replace("122","2710",StringComparison.Ordinal)+"[dungeon info]\n193 -1\n[/dungeon info]\n")
            with {DungeonCinematicTarget=new(2710,70487,new string('A',64))};
        var catalog=new LocalGameplayRulesTests.QuestCatalog(q);
        var start=new LocalDungeonRoom(0,1,70475,[]);
        var stage=new LocalDungeonRoom(3,1,70487,[]);
        var boss=new LocalDungeonRoom(3,1,70484,[new LocalDungeonMonster(70201,89,3,true)]){CinematicLayer=stage};
        var definition=new LocalDungeonDefinition(193,89,3,3,1,start){Rooms=[start,boss],ResourceHash=new string('B',64)};
        var character=TownRouteCatalogTests.Character(100) with {Revision=1,Gameplay=new LocalGameplayProfile([],new(0,13,0,0,156,156,0,100,80),
            LocalQuestState.Empty with {Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty
                .Add(3858,new(q.Hash,[1],ImmutableHashSet<string>.Empty))},true)};
        Guid owner=Guid.NewGuid();
        var account=new LocalAccountSnapshot("local",owner,1,LocalEntryPhase.TownReady,[character],character);
        var assets=new LocalAssetsSnapshot(owner,1,character.Id,character.Revision,[]);
        var run=new LocalDungeonState(owner,1,character.Id,LocalDungeonPhase.Ready,9,[193],definition)
            {Room=boss,RunId=Guid.NewGuid(),InCinematicLayer=true,
                InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)1),((byte)3,(byte)1)),
                InitializedLayers=ImmutableHashSet.Create(((byte)3,(byte)1))};
        Check.Equal(LocalQuestKind.Cinematic,q.Kind);Check.True(q.Data.SequenceEqual(new[]{2710}));
        Check.True(q.DungeonCinematicTarget is {Movie:2710,Map:70487});
        Check.True(q.TownCinematicTarget is null);Check.True(q.Materials.IsEmpty&&q.AwakeningAward is null);
        Check.True(q.DestinationDungeons.Contains(193));
        Check.True(LocalDungeonNavigation.Scenes(LocalDungeonNavigation.OrderedRooms(definition)).Any(r=>r.MapId==70487U));
        var progressed=LocalQuestsRules.Trigger(character,assets,q,0,0,catalog,run,account);
        Check.Equal(0U,LocalQuestsRules.Remaining(progressed,assets,q,catalog));
        var recorded=LocalQuestCinematic.Record(account,assets,progressed,q,run);
        var receipt=recorded.Receipts.Single().Value;
        Check.True(receipt.Key.StartsWith("dungeon-cinematic:2710:",StringComparison.Ordinal));
        Check.True(receipt.Input.Contains("\"Map\":70487",StringComparison.Ordinal));
        // 直接调用 Record 不经提交队列，回执 revision 默认为0；补成执行器提交后的值再验收。
        var durable=recorded with {Receipts=recorded.Receipts.SetItem(receipt.Key,receipt with {Revision=character.Revision})};
        LocalQuestCinematic.RequireCompleted(progressed,durable,q,run,account);
        // 舞台层没有初始化、或仍在基础房时都不能用层地图确认电影结束。
        foreach(var bad in new[]{run with {InitializedLayers=ImmutableHashSet<(byte,byte)>.Empty},run with {InCinematicLayer=false},
            run with {Room=start},run with {Phase=LocalDungeonPhase.Loading}})
            Check.Throws<InvalidDataException>(()=>LocalQuestsRules.Trigger(character,assets,q,0,0,catalog,bad,account));
        var baseOnly=q with {DungeonCinematicTarget=q.DungeonCinematicTarget! with {Map=70484}};
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.Trigger(character,assets,baseOnly,0,0,catalog,run,account));
        return Task.CompletedTask;
    }
}
