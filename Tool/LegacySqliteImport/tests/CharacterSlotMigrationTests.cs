using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class CharacterSlotMigrationTests
{
    internal static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Character slots migration preserves child assets views triggers sequences and rollback",Migration);
    }

    private static async Task Migration()
    {
        using var source=new HistoricalSqliteFile();
        using var db=source.Open();
        var steps=SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry);
        using(var transaction=db.BeginTransaction())
        {
            foreach(var step in steps.Take(28))await step.Apply(db,transaction,default);
            transaction.Commit();
        }
        string profile=JsonSerializer.Serialize(new LocalGameplayProfile([],new(0,13,0,0,156,156,0,100,80),
            LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(3156,1)},true));
        using var command=db.CreateCommand();
        command.CommandText="""
            INSERT INTO local_entry_characters(id,account,storage_slot,name,name_key,job,level,created,revision,stats_json,
                resource_hash,town,area,x,y,direction,state,wire_tail,gameplay_json)
            VALUES(1,'local',0,'Cinema','cinema',0,22,1,2,'{"Values":{}}',
                REPLACE(HEX(ZEROBLOB(32)),'0','A'),39,0,2000,240,5,0,100,$profile);
            CREATE TABLE slot_child(id INTEGER REFERENCES local_entry_characters(id),value TEXT);
            INSERT INTO slot_child SELECT id,'preserved-child' FROM local_entry_characters;
            CREATE VIEW slot_view AS SELECT id,name FROM local_entry_characters;
            CREATE TRIGGER slot_guard BEFORE DELETE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'ordinary delete forbidden'); END;
            UPDATE sqlite_sequence SET seq=123 WHERE name='local_entry_characters';
            """;
        command.Parameters.AddWithValue("$profile",profile);
        command.ExecuteNonQuery();

        var migration=steps[28];
        using(var transaction=db.BeginTransaction()){await migration.Apply(db,transaction,default);transaction.Rollback();}
        command.CommandText="SELECT sql FROM sqlite_schema WHERE name='local_entry_characters'";
        Check.True(((string)command.ExecuteScalar()!).Contains("BETWEEN 0 AND 31",StringComparison.Ordinal));
        using(var transaction=db.BeginTransaction()){await migration.Apply(db,transaction,default);transaction.Commit();}
        Check.True(((string)command.ExecuteScalar()!).Contains("BETWEEN 0 AND 99",StringComparison.Ordinal));
        command.CommandText="SELECT seq FROM sqlite_sequence WHERE name='local_entry_characters'";
        Check.Equal(123L,(long)command.ExecuteScalar()!);
        command.CommandText="SELECT COUNT(*) FROM sqlite_schema WHERE name IN ('slot_view','slot_guard','slot_child')";
        Check.Equal(3L,(long)command.ExecuteScalar()!);
        command.CommandText="SELECT COUNT(*) FROM slot_view JOIN slot_child USING(id) WHERE name='Cinema' AND value='preserved-child'";
        Check.Equal(1L,(long)command.ExecuteScalar()!);
        command.CommandText="SELECT gameplay_json FROM local_entry_characters";
        Check.Equal(profile,(string)command.ExecuteScalar()!);
        command.CommandText="PRAGMA foreign_key_check";
        using var rows=command.ExecuteReader();
        Check.True(!rows.Read());
    }
}
