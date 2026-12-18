using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class MainlineQuestionTests
{
    private static string Text(ushort id=3868)=>LocalGameplayRulesTests.MeetNpc.Replace("normal","epic").Replace("meet npc","question")
        .Replace("100\n[/int data]","331\n[/int data]")
        +"[npc index]\n331\n[complete npc index]\n-1\n[go guide]\n22 3 331 -1 `[bottom]`\n[question info]\n`Title` `Prompt` `First` `Second` "
        +(id==3868?"`Third` ":"")+"\n[/question info]\n";
    private static LocalQuestDefinition Definition(ushort id=3868)=>LocalQuestCatalog.Parse(id,Text(id)) with
        {NpcRangeTarget=new(331,22,3,1369,223,new('A',64))};
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Mainline Question bounded native six-byte answer and ordinary trigger separation",Wire);
        yield return("Mainline Question frozen choices reject malformed PVF and unsupported identities",Grammar);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Mainline Question all five branches commit answer separately from reward with rollback replay and reconnect",Transaction);
        yield return("Mainline Question Host routes answers without granting ordinary increments or task projection",Host);
    }
    public static void ActualResources(ILocalQuestCatalog quests)
    {
        foreach(ushort id in new ushort[]{3868,3869})
        {
            var q=quests.Get(id)!;Check.True(LocalQuestQuestions.Supported(q));
            Check.Equal((byte)(id==3868?3:2),q.QuestionChoices);Check.Equal((byte)85,q.MinimumLevel);
            Check.True(q.Required.Any(g=>g.Contains(3867))&&q.Collisions.Contains((ushort)(id==3868?3869:3868)));
            Check.True(id==3868?q.NonTargets.Any(t=>t.Job==11):q.Targets.Any(t=>t.Job==11));
            for(byte answer=0;answer<q.QuestionChoices;answer++)
                Check.True(quests.All.Any(next=>next.Answers.Contains((id,answer))),$"question{id} answer{answer} has a real successor");
        }
        var common=quests.Get(3875)!;
        Check.True(common.Kind==LocalQuestKind.ClearMap&&common.Data[0]==70539&&common.DestinationDungeons.Contains(195));
        Check.True(common.Required.SelectMany(g=>g).ToHashSet().SetEquals(new ushort[]{3870,3871,3872,3873,3874}));
    }
    private static Task Wire()
    {
        byte[] body=[33,0,0x1c,0x0f,0,2];var dto=LocalQuestQuestionPackets.ReadAnswer(body);
        Check.Equal((ushort)3868,dto.Id);Check.Equal((byte)2,dto.Answer);
        Check.Throws<ProtocolException>(()=>LocalQuestsPackets.ReadTrigger(body));
        foreach(byte[] bad in new byte[][]{[33,0,0x1c,0x0f,2,0],[33,0,0x1c,0x0f,0,0,2],[34,0,0x1c,0x0f,0,2],[33,0,0x1c,0x0f,0]})
            Check.Throws<ProtocolException>(()=>LocalQuestQuestionPackets.ReadAnswer(bad));
        Check.Bytes(new byte[]{1,0x1c,0x0f,0,0,0,0},LocalQuestsPackets.Triggered(3868,0));
        return Task.CompletedTask;
    }
    private static Task Grammar()
    {
        Check.Equal((byte)3,Definition().QuestionChoices);Check.Equal((byte)2,Definition(3869).QuestionChoices);
        foreach(string bad in new[]{Text().Replace("`Third`",""),Text()+"[question info]\n`Title` `Prompt` `X`\n[/question info]\n",
            Text().Replace("[/question info]",""),Text().Replace("331 -1 `[bottom]`","332 -1 `[bottom]`"),Text().Replace("`Third`","`Third` 1")})
            Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(3868,bad));
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(4000,Text()));
        Check.True(!LocalQuestQuestions.Supported(Definition() with {QuestionChoices=2}));
        return Task.CompletedTask;
    }
    private sealed class Towns:ILocalTownRoutes
    {
        public bool Present=true;
        public bool IsRoom(ushort t,ushort a)=>false;
        public bool AllowsPosition(ushort t,ushort a,byte l,ushort x,ushort y)=>true;
        public bool AllowsTransition(LocalTownPoint f,LocalTownPoint t,byte l)=>true;
        public LocalTownPoint? RoomExit(ushort t,ushort a,byte l)=>null;
        public bool HasNpc(LocalCharacter c,LocalQuestNpcRangeTarget t)=>Present&&c.Town==t.Town&&c.Area==t.Area;
    }
    private sealed class Fixture(MySqlTestDatabase database,MySqlWriteLease lease,LocalQuestDefinition quest) : IAsyncDisposable
    {
        public MySqlStateStore Store {get;}=new(lease);
        public LocalAccountSnapshot Account=null!;public LocalAssetsSnapshot Assets=null!;
        public LocalQuestDefinition Quest {get;}=quest;
        public LocalGameplayRulesTests.QuestCatalog Quests {get;}=new(quest){Award=25};
        public Towns Towns=new();public ICommandExecutor Executor=null!;
        public CommandContext Context()=>new(Account.OwnerGuid,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot),Account).Add(typeof(LocalAssetsSnapshot),Assets)));
        public async Task<LocalGameplayOutcome> Apply(SessionCommand command)
        {
            var effect=await Executor.ExecuteAsync(command,Context(),default);
            LocalGameplayOutcome result;
            if(effect.Prepared is {} prepared)
            {using(prepared){Check.True(prepared.Commit() is null);result=(LocalGameplayOutcome)prepared.Success.Outcome!;}}
            else result=(LocalGameplayOutcome)effect.Outcome!;
            if(result.Apply){Account=result.Account;Assets=result.Assets!;}
            return result;
        }
        public async Task ExecuteMySqlAsync(string text)
        {
            await using var db=await database.Factory.OpenAsync(default,dedicated:true);
            using var cmd=db.CreateCommand();cmd.CommandText=text;await cmd.ExecuteNonQueryAsync();
        }
        public async Task ReloadAsync()
        {
            await database.Factory.ClearPoolAsync();
            var reopened=new MySqlStateStore(lease);
            Account=await reopened.ReadLocalEntryAsync(Account.OwnerGuid,Account.Epoch,default);
            Assets=await reopened.ReadAssetsAsync(Account,default);
        }
        public static async Task<Fixture> Create(ushort id)
        {
            var database=await MySqlTestDatabase.CreateAsync();
            MySqlWriteLease? lease=null;
            try
            {
                lease=await MySqlLocalEntryTests.Activate(database);
                var f=new Fixture(database,lease,Definition(id));
                await f.Store.InitializeLocalEntryAsync(default);
                f.Account=await MySqlLocalEntryTests.Roster(f.Store,Guid.NewGuid());
                var template=new LocalEntryTests.SyntheticTemplates().Get(0)! with
                    {Gameplay=new([],new(0,13,0,0,156,156,0,100,80),LocalQuestState.Empty,true)};
                f.Account=MySqlLocalEntryTests.Commit(await f.Store.PrepareCreateAsync(f.Account,"QUESTION",template,1,default));
                f.Account=MySqlLocalEntryTests.Commit(await f.Store.PrepareSaveAsync(f.Account,
                    f.Account with {Phase=LocalEntryPhase.Selected,Selected=f.Account.Characters.Single()},false,default));
                f.Account=MySqlLocalEntryTests.Commit(await f.Store.PrepareSaveAsync(f.Account,
                    f.Account with {Phase=LocalEntryPhase.TownReady},false,default));
                var selected=f.Account.Selected!;
                f.Account=MySqlLocalEntryTests.Commit(await f.Store.PrepareSaveAsync(f.Account,
                    f.Account with {Selected=selected with {Town=22,Area=3,Revision=selected.Revision+1}},false,default));
                f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);
                var ordinary=new LocalQuestsExecutor(f.Store,f.Quests,new LocalGameplayRulesTests.ProgressionCatalog(),_=>null,new FoundationExecutor(),f.Towns);
                f.Executor=new LocalQuestAnswerExecutor(f.Store,f.Quests,f.Towns,ordinary);
                Check.Equal(LocalGameplayStatus.Accepted,(await f.Apply(new LocalQuestAcceptCommand(id))).Result);
                return f;
            }
            catch
            {
                try { if(lease is not null)await lease.DisposeAsync(); }
                finally { await database.DisposeAsync(); }
                throw;
            }
        }
        public async ValueTask DisposeAsync()
        {
            try { await lease.DisposeAsync(); }
            finally { await database.DisposeAsync(); }
        }
    }
    private static async Task Transaction()
    {
        foreach(ushort id in new ushort[]{3868,3869})for(byte answer=0;answer<(id==3868?3:2);answer++)
        {
            await using var f=await Fixture.Create(id);long revision=f.Assets.Revision;
            Check.Equal(1U,LocalQuestsRules.Remaining(f.Account.Selected!,f.Assets,f.Quest,f.Quests));
            Check.Equal(LocalGameplayStatus.Rejected,(await f.Apply(new LocalQuestCompleteCommand(id))).Result);
            Check.Equal(LocalGameplayStatus.Rejected,(await f.Apply(new LocalQuestAnswerCommand(id,255))).Result);
            f.Towns.Present=false;Check.Equal(LocalGameplayStatus.Rejected,(await f.Apply(new LocalQuestAnswerCommand(id,answer))).Result);f.Towns.Present=true;
            var missing=f.Account.Selected! with {Gameplay=f.Account.Selected.Gameplay with {Quests=LocalQuestState.Empty}};
            Check.Throws<InvalidDataException>(()=>LocalQuestQuestions.Answer(missing,f.Assets,f.Quest,answer,f.Quests,f.Towns));
            Check.Throws<InvalidDataException>(()=>LocalQuestQuestions.Answer(f.Account.Selected!,f.Assets,f.Quest with {Hash=new('Z',64)},answer,f.Quests,f.Towns));
            var preview=await f.Executor.ExecuteAsync(new LocalQuestAnswerCommand(id,answer),f.Context(),default);Check.True(preview.Prepared is not null);preview.Prepared!.Dispose();
            Check.Equal(revision,(await f.Store.ReadAssetsAsync(f.Account,default)).Revision);
            Check.True((await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default)).Selected!.Gameplay.Quests.Active[id].Answer is null);
            Check.Equal(LocalGameplayStatus.Progressed,(await f.Apply(new LocalQuestAnswerCommand(id,answer))).Result);
            Check.Equal(0U,LocalQuestsRules.Remaining(f.Account.Selected!,f.Assets,f.Quest,f.Quests));
            Check.Equal((ushort)answer,f.Account.Selected!.Gameplay.Quests.Active[id].Answer!.Value);
            Check.True(f.Assets.Receipts.IsEmpty&&f.Account.Selected.Gameplay.Quests.Cleared.IsEmpty);
            long answeredRevision=f.Assets.Revision;
            Check.Equal(LocalGameplayStatus.Progressed,(await f.Apply(new LocalQuestAnswerCommand(id,answer))).Result);Check.Equal(answeredRevision,f.Assets.Revision);
            Check.Equal(LocalGameplayStatus.Rejected,(await f.Apply(new LocalQuestAnswerCommand(id,(byte)((answer+1)%f.Quest.QuestionChoices)))).Result);
            await f.ReloadAsync();
            Check.Equal(answer,LocalQuestQuestions.RequireAnswered(f.Account.Selected!,f.Quest));
            await f.ExecuteMySqlAsync("""
                CREATE TRIGGER reject_question BEFORE INSERT ON local_character_receipt_appends FOR EACH ROW
                BEGIN
                    IF OCTET_LENGTH(NEW.receipts_json)>2 THEN
                        SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='question rollback';
                    END IF;
                END
                """);
            var rejected=await f.Apply(new LocalQuestCompleteCommand(id));
            Check.Equal(LocalGameplayStatus.PersistenceFailure,rejected.Result);Check.Equal("AssetsPrepare",rejected.Reason);
            Check.Equal(answeredRevision,(await f.Store.ReadAssetsAsync(f.Account,default)).Revision);
            Check.True((await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default)).Selected!.Gameplay.Quests.Cleared.IsEmpty);
            await f.ExecuteMySqlAsync("DROP TRIGGER reject_question");
            Check.Equal(LocalGameplayStatus.Completed,(await f.Apply(new LocalQuestCompleteCommand(id))).Result);
            Check.Equal((byte)(answer+1),f.Account.Selected!.Gameplay.Quests.Cleared[id]);Check.Equal(25UL,f.Account.Selected.Gameplay.Progression.Experience);
            var receipt=JsonSerializer.Deserialize<LocalQuestCompletionReceipt>(f.Assets.Receipts["quest:"+id].Result)!;Check.Equal(answer,receipt.QuestionAnswer!.Value);
            Check.Throws<InvalidDataException>(()=>LocalQuestQuestions.ValidateCompletion(f.Account.Selected!,f.Quest,receipt with {QuestionAnswer=null}));
            long completedRevision=f.Assets.Revision;
            Check.Equal(LocalGameplayStatus.Completed,(await f.Apply(new LocalQuestCompleteCommand(id))).Result);
            Check.Equal(LocalGameplayStatus.Progressed,(await f.Apply(new LocalQuestAnswerCommand(id,answer))).Result);Check.Equal(completedRevision,f.Assets.Revision);
            Check.Equal(25UL,f.Account.Selected.Gameplay.Progression.Experience);
            for(byte branch=0;branch<f.Quest.QuestionChoices;branch++)
            {
                var next=LocalQuestCatalog.Parse((ushort)(4000+branch),LocalGameplayRulesTests.MeetNpc) with {Answers=[(id,branch)]};
                Check.Equal(branch==answer,LocalQuestsRules.AcceptanceIssue(f.Account.Selected,next,new LocalGameplayRulesTests.QuestCatalog(f.Quest,next)) is null);
            }
        }
    }
    private sealed class RecordingExecutor(LocalAccountSnapshot account,LocalAssetsSnapshot assets):ICommandExecutor
    {
        public LocalQuestAnswerCommand? Answer;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {Answer=(LocalQuestAnswerCommand)command;return ValueTask.FromResult(new CommandEffect("answer",new LocalGameplayOutcome(LocalGameplayStatus.Progressed,account,assets,QuestId:Answer.Id,Remaining:0)));}
    }
    private sealed class Ordinary:IFrameHandler
    {public int Calls;public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token){Calls++;return ValueTask.FromResult(new RouteResult("ordinary"));}}
    private static async Task Host()
    {
        await using var f=await Fixture.Create(3868);var recorder=new RecordingExecutor(f.Account,f.Assets);await using var session=new GameSession(8,recorder);
        var frames=new List<WirePacket>();var context=new RouteContext(session,(bytes,_)=>{frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        var ordinary=new Ordinary();var route=new LocalQuestQuestionModule(f.Quests).Routes(new[]{new KeyValuePair<RouteKey,IFrameHandler>(new(TransportKind.Game,PacketDirection.ClientToServer,1,33),ordinary)}).Single().Value;
        WirePacket Packet(byte[] body)=>PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,33,77,body),TransportKind.Game,PacketDirection.ClientToServer);
        await route.HandleAsync(Packet([33,0,0x1c,0x0f,0,2]),context,default);
        Check.Equal(new LocalQuestAnswerCommand(3868,2),recorder.Answer!);Check.Equal(0,ordinary.Calls);Check.Equal(1,frames.Count);
        Check.Bytes(new byte[]{1,0x1c,0x0f,0,0,0,0},frames[0].Body);Check.Equal((ushort)33,frames[0].Opcode);
        await route.HandleAsync(Packet([33,0,100,0,0,0]),context,default);Check.Equal(1,ordinary.Calls);
        await Check.ThrowsAsync<ProtocolException>(async()=>await route.HandleAsync(Packet([33,0,0x1c,0x0f,2,0]),context,default));
    }
}
