using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class QuestDungeonCompletionTests
{
    private static async Task SeparateTownTerminal(bool legacy)
    {
        await using var f=await CompletedFirst(legacy?"legacyterminal":"townterminal");
        f.LastRoom();f.Adopt(Commit(await f.Execute(new LocalQuestAcceptCommand(3054))));await f.Kill();
        Guid run=f.Run.RunId;
        string deathKey=LocalDungeonCombatRules.DeathKey(f.Run,f.Run.Room!,LocalDungeonNavigation.ActorBase(f.Run));
        await f.Reconnect();
        f.Adopt(Commit(await f.Execute(new LocalQuestCompleteCommand(3054))));
        var child=f.Assets.Receipts["quest:3054"];
        var result=JsonSerializer.Deserialize<LocalQuestCompletionReceipt>(child.Result)!;
        if(!legacy)Check.Equal(run,result.DungeonRunId);
        else
        {
            // Reproduce the old town hand-in which committed the child but omitted its run.
            string oldResult=JsonSerializer.Serialize(result with {DungeonRunId=Guid.Empty});
            await using var connection=await f.Database.Factory.OpenAsync(default);
            foreach(string table in new[]{"local_character_receipts","local_character_receipt_appends"})
            {
                using var sql=connection.CreateCommand();
                sql.CommandText=$"UPDATE {table} SET receipts_json=JSON_SET(CONVERT(receipts_json USING utf8mb4),'$.\"quest:3054\".Result',@result) WHERE character_id=@character AND JSON_CONTAINS_PATH(CONVERT(receipts_json USING utf8mb4),'one','$.\"quest:3054\"')";
                var value=sql.CreateParameter();value.ParameterName="@result";value.Value=oldResult;sql.Parameters.Add(value);
                var character=sql.CreateParameter();character.ParameterName="@character";character.Value=f.Account.Selected!.Id;sql.Parameters.Add(character);
                await sql.ExecuteNonQueryAsync();
            }
            await f.Reload();child=f.Assets.Receipts["quest:3054"];
            void Reject(LocalAssetsSnapshot assets)=>Check.Throws<InvalidDataException>(()=>
                LocalQuestsRules.RequireCompletedTownTerminal(f.Account.Selected!,assets,Parent,f.Catalog,f.Account));
            Reject(f.Assets with {Receipts=f.Assets.Receipts.Remove(deathKey)});
            Reject(f.Assets with {Receipts=f.Assets.Receipts.Remove("quest:3157")});
            var death=f.Assets.Receipts[deathKey];
            Reject(f.Assets with {Receipts=f.Assets.Receipts.SetItem(deathKey,death with {Revision=child.Revision})});
            Reject(f.Assets with {Receipts=f.Assets.Receipts.SetItem(deathKey,death with {Revision=f.Assets.Receipts["quest:3157"].Revision})});
            var source=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(death.Input)!;
            Reject(f.Assets with {Receipts=f.Assets.Receipts.SetItem(deathKey,death with
                {Input=JsonSerializer.Serialize(source with {Character=2})})});
            Reject(f.Assets with {Receipts=f.Assets.Receipts.SetItem("quest:3054",child with
                {Result=JsonSerializer.Serialize(result with {DungeonRunId=Guid.Empty,ObjectiveHash=new('F',64)})})});
            Guid otherRun=Guid.NewGuid();string otherKey=deathKey.Replace(run.ToString("N"),otherRun.ToString("N"));
            Reject(f.Assets with {Receipts=f.Assets.Receipts.Add(otherKey,death with
                {Key=otherKey,Input=JsonSerializer.Serialize(source with {RunId=otherRun})})});
        }
        await f.Reconnect();
        var proof=LocalQuestsRules.RequireCompletedTownTerminal(f.Account.Selected!,f.Assets,Parent,f.Catalog,f.Account);
        Check.Equal(run,proof.RunId);Check.True(proof.Terminal is null);
        var before=f.Assets;
        await Sql(f.Database,"CREATE TRIGGER town_parent_rollback BEFORE INSERT ON local_character_receipt_appends FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='town parent rollback'");
        try{Rejected(await f.Execute(new LocalQuestCompleteCommand(3146)),LocalGameplayStatus.PersistenceFailure);}
        finally{await Sql(f.Database,"DROP TRIGGER town_parent_rollback");}
        await f.Reload();Check.True(LocalItemRules.SameAssets(before,f.Assets));
        f.Adopt(Commit(await f.Execute(new LocalQuestCompleteCommand(3146))));
        Check.Equal(JsonSerializer.Serialize(child),JsonSerializer.Serialize(f.Assets.Receipts["quest:3054"]));
        Check.Equal(run,JsonSerializer.Deserialize<LocalQuestCompletionReceipt>(f.Assets.Receipts["quest:3146"].Result)!.DungeonRunId);
        Check.True(f.Account.Selected!.Gameplay.Quests.Active.IsEmpty);
        Check.Equal(275UL,f.Account.Selected.Gameplay.Progression.Experience);
        var saved=f.Assets;await f.Reconnect();
        var replay=await f.Execute(new LocalQuestCompleteCommand(3146));Check.True(replay.Prepared is null);
        Check.True(LocalItemRules.SameAssets(saved,Outcome(replay).Assets!));
    }
}
