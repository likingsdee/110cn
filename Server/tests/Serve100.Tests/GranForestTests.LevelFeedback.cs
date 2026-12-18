using System.Collections.Immutable;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class GranForestTests
{
    private sealed class EntryLevelCatalog : ILocalDungeonCatalog
    {
        public byte? MinimumEntryLevel(int gate,uint id,LocalCharacter character)=>gate==2&&id==3?(byte)23:null;
        public ImmutableArray<uint> Available(int gate,byte level)=>gate==2&&level>=23?[3U]:[];
        public LocalDungeonDefinition? Get(int gate,uint id,byte level)=>Available(gate,level).Contains(id)
            ?new(3,23,0,3,0,new(0,1,58548,[new(1,5,0),new(2,5,3)])):null;
    }
    private static async Task LevelRejection()
    {
        foreach(byte level in new byte[]{22,23})
        {
            string folder=Path.Combine(Program.Work,"entry-level-"+Guid.NewGuid().ToString("N"));
            await using var f=await Fixture.Create(catalog:new EntryLevelCatalog(),folder:folder);ushort id;
            using(var seed=await f.Open())
            {await LocalEntryTests.List(seed);id=await LocalEntryTests.Create(seed,"ENTRYLEVEL",2);}
            await Check.Eventually(()=>f.Server.ActiveConnections==0);
            // Only this isolated synthetic database is edited, before reconnect.
            using(var db=new SqliteConnection(new SqliteConnectionStringBuilder
                {DataSource=Path.Combine(folder,"gran.db"),Mode=SqliteOpenMode.ReadWrite,Pooling=false}.ToString()))
            {db.Open();using var update=db.CreateCommand();update.CommandText="UPDATE local_entry_characters SET level=$level";
                update.Parameters.AddWithValue("$level",level);Check.Equal(1,update.ExecuteNonQuery());}
            using var socket=await f.Open();await LocalEntryTests.List(socket);await Ready(socket,3);await EntranceReady(socket,id);
            await LocalEntryTests.Send(socket,15,new byte[4],20);
            await LocalEntryTests.ReadExpected(socket,1,15,20);await LocalEntryTests.ReadExpected(socket,0,36,20);
            await LocalEntryTests.ReadExpected(socket,0,5,20);await LocalEntryTests.ReadExpected(socket,0,27,20);
            var before=f.Account;var selector=f.Owner.Snapshot.Get<LocalDungeonState>()!;
            var durableBefore=await f.Store.ReadLocalEntryAsync(before.OwnerGuid,before.Epoch,default);
            await LocalEntryTests.Send(socket,15,[3,0,0,0],21);
            Check.Bytes(level==22?[0,4]:[1],(await LocalEntryTests.ReadExpected(socket,1,15,21)).Body);
            if(level==23)
            {
                await LocalEntryTests.Send(socket,16,EntryBody(),22);await EntryReplies(socket,22,id);
                Check.Equal(LocalDungeonPhase.Loading,f.Owner.Snapshot.Get<LocalDungeonState>()!.Phase);
                continue;
            }
            Check.True(selector.Permissions.IsEmpty);
            // An unknown target has no proven minimum and must not invent one.
            await LocalEntryTests.Send(socket,16,EntryBody(99),22);
            Check.Bytes([0,4,0,0],(await LocalEntryTests.ReadExpected(socket,1,16,22)).Body);
            for(ushort sequence=23;sequence<=24;sequence++)
            {
                await LocalEntryTests.Send(socket,16,EntryBody(),sequence);
                // The next ACK also proves no custom notice followed the previous rejection.
                Check.Bytes([0,14,0,0],(await LocalEntryTests.ReadExpected(socket,1,16,sequence)).Body);
                Check.Equal(selector,f.Owner.Snapshot.Get<LocalDungeonState>()!);
                Check.True(ReferenceEquals(before,f.Account));Check.True(f.Owner.Snapshot.Get<LocalDungeonActorSpace>() is null);
            }
            await LocalEntryTests.Send(socket,16,EntryBody(99),25);
            Check.Bytes([0,4,0,0],(await LocalEntryTests.ReadExpected(socket,1,16,25)).Body);
            var cold=await f.Store.ReadLocalEntryAsync(before.OwnerGuid,before.Epoch,default);
            Check.Equal(System.Text.Json.JsonSerializer.Serialize(durableBefore),System.Text.Json.JsonSerializer.Serialize(cold));
        }
    }
}
