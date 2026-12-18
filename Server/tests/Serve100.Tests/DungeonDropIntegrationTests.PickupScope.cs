using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class DungeonDropIntegrationTests
{
    private static async Task PickupReadScope()
    {
        await using var f=await Fixture.Create();using var socket=await f.Open();
        await LocalEntryTests.List(socket);ushort id=await LocalEntryTests.Create(socket,"PICKSCOPE",2);
        await SelectTown(f,socket,id,3);await Enter(f,socket,id,6);
        Check.True(f.Character.Gameplay.DungeonCheckpoint is not null);
        var statements=new ConcurrentQueue<string>();bool recording=false;
        using var listener=new ActivityListener
        {
            ShouldListenTo=source=>source.Name=="MySqlConnector",
            Sample=(ref ActivityCreationOptions<ActivityContext> _)=>ActivitySamplingResult.AllData,
            ActivityStopped=activity=>
            {
                if(recording&&activity.OperationName=="Execute"&&
                    (activity.GetTagItem("db.query.text")??activity.GetTagItem("db.statement")) is string sql)
                    statements.Enqueue(sql);
            }
        };
        ActivitySource.AddActivityListener(listener);
        recording=true;await Kill(socket,Death(402,id),20,10);recording=false;
        Measure("death");
        bool deathReadBag=statements.Any(text=>text.Contains("FROM local_item_assets",StringComparison.Ordinal));
        await Kill(socket,Death(403,id),22,20);
        long revision=f.Character.Revision;
        var savedCheckpoint=f.Character.Gameplay.DungeonCheckpoint;
        await Sql(f.Database,"""
            CREATE TRIGGER corrupt_pickup_checkpoint BEFORE UPDATE ON local_entry_characters FOR EACH ROW
            SET NEW.gameplay_json=JSON_REMOVE(CONVERT(NEW.gameplay_json USING utf8mb4),'$.DungeonCheckpoint')
            """);
        await LocalEntryTests.Send(socket,43,GoldPickup,23);
        Check.Bytes([0,4,0],(await LocalEntryTests.ReadExpected(socket,1,43,23)).Body);
        Check.Equal(revision,f.Character.Revision);Check.Equal(savedCheckpoint,f.Character.Gameplay.DungeonCheckpoint);
        Check.Equal(0L,await Scalar(f.Database,"SELECT gold FROM local_entry_characters"));
        Check.Equal(1L,await Scalar(f.Database,"SELECT JSON_CONTAINS_PATH(CONVERT(gameplay_json USING utf8mb4),'one','$.DungeonCheckpoint') FROM local_entry_characters"));
        Check.Equal(2,f.Assets.Receipts.Count);Check.Equal(2,f.Run.GroundDrops.Count);
        await Sql(f.Database,"DROP TRIGGER corrupt_pickup_checkpoint");
        statements.Clear();recording=true;await Pickup(socket,GoldPickup,24,id,true,17);recording=false;
        var goldSql=statements.ToArray();Measure("gold");
        statements.Clear();recording=true;await Pickup(socket,ItemPickup,26,id,false,17);recording=false;
        var bagSql=statements.ToArray();Measure("bag");
        var cold=await f.ColdStoreAsync();var account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,f.Token);
        Check.True(LocalItemRules.SameAssets(f.Assets,await cold.ReadAssetsAsync(account,f.Token)));
        var finished=f.Run;var committed=f.Assets;
        socket.Dispose();await Check.Eventually(()=>f.Server.ActiveConnections==0);
        using var reconnect=await f.Open();await LocalEntryTests.List(reconnect,30);
        await SelectTown(f,reconnect,id,31);
        var resume=(LocalDungeonOutcome)(await f.Owner.SubmitAsync(new LocalDungeonResumeCommand())).Outcome!;
        Check.Equal(LocalDungeonStatus.EntryResumed,resume.Result);
        Check.Equal(finished.RunId,resume.Run.RunId);Check.Equal(finished.FactOwner,resume.Run.FactOwner);
        Check.True(resume.Run.DeadActors.SetEquals(finished.DeadActors)&&resume.Run.GroundDrops.IsEmpty);
        Check.Equal(committed.Gold,f.Assets.Gold);Check.Equal(committed.Items.Single().InstanceId,f.Assets.Items.Single().InstanceId);
        Check.Equal(committed.Receipts.Count,f.Assets.Receipts.Count);
        Check.Equal("Loaded",(await f.Owner.SubmitAsync(new LocalDungeonLoadedCommand())).Status);
        await Pickup(reconnect,GoldPickup,35,id,true,17,replay:true);
        Check.Equal(committed.Gold,f.Assets.Gold);Check.Equal(committed.Receipts.Count,f.Assets.Receipts.Count);
        Check.True(!deathReadBag,"Checkpoint death must retain the profile-only projection");
        CheckScope(goldSql,false);CheckScope(bagSql,true);

        void Measure(string stage)
        {
            string[] sql=statements.ToArray();
            int selects=sql.Sum(text=>Regex.Matches(text,@"(?:^|;)\s*SELECT\b",RegexOptions.IgnoreCase).Count);
            Console.WriteLine($"Ordinary checkpoint {stage}: Execute spans={sql.Length}, SELECT statements={selects}");
        }
        void CheckScope(string[] sql,bool bag)
        {
            Check.True(sql.Any(text=>text.Contains("FOR UPDATE",StringComparison.Ordinal)&&text.Contains("receipts",StringComparison.Ordinal)));
            Check.True(sql.Any(text=>text.Contains("local_character_receipt_appends",StringComparison.Ordinal)));
            Check.True(!sql.Any(text=>text.Contains("local_cash_purchases",StringComparison.Ordinal)),"Pickup must not read unrelated purchase history");
            Check.True(sql.Where(text=>text.Contains("local_fate_exchange",StringComparison.Ordinal))
                .All(text=>bag&&text.Contains("FROM related r STRAIGHT_JOIN local_fate_exchange_purchases",StringComparison.Ordinal)),
                "Ordinary pickup may only read exchange rows linked to changed asset identities");
            Check.True(!sql.Any(text=>text.Contains("SELECT uid FROM local_asset_uid_registry",StringComparison.Ordinal)),"Pickup must reserve new UIDs with the unique INSERT, not scan allocation history");
            if(!bag)Check.True(!sql.Any(text=>text.Contains("local_item_assets",StringComparison.Ordinal)||text.Contains("local_weapon_assets",StringComparison.Ordinal)||text.Contains("local_shared_material_assets",StringComparison.Ordinal)),"Gold pickup must not read inventory");
            else
            {
                Check.True(sql.Any(text=>text.Contains("local_item_assets",StringComparison.Ordinal)&&text.Contains("location=0",StringComparison.Ordinal)));
                Check.True(sql.Any(text=>text.Contains("local_shared_material_assets",StringComparison.Ordinal)),"Full bag reply must validate its visible shared-material rows");
            }
        }
    }
}
