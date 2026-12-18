using MySqlConnector;

namespace Serve100.Infrastructure.Storage;

internal static partial class MySqlSchemaMigrations
{
    private static async Task UpgradeArcherCharactersAsync(MySqlConnection db,
        IReadOnlyDictionary<string, (string Type, string? Engine)> present, CancellationToken token)
    {
        const string name = "local_entry_characters";
        if (!present.ContainsKey(name)) return;
        var current = MySqlSchemaDefinition.ForModule("local-entry").Single(t => t.Name == name);
        var upgraded = MySqlSchemaDefinition.BeforeExtendedCargoCapacity.Single(t => t.Name == name);
        try
        {
            await MySqlSchemaValidator.ValidateTableAsync(db, current, token);
            return;
        }
        catch (InvalidDataException)
        {
            try
            {
                await MySqlSchemaValidator.ValidateTableAsync(db, upgraded, token);
                return;
            }
            catch (InvalidDataException)
            {
                // Account V2 migration has already normalized historical character tables.
                // Accept only the complete published predecessor, never an arbitrary CHECK.
                await MySqlSchemaValidator.ValidateTableAsync(db,
                    MySqlSchemaDefinition.BeforeArcher.Single(t => t.Name == name), token);
            }
        }
        await ExecuteAsync(db, """
            ALTER TABLE local_entry_characters DROP CHECK local_entry_characters_chk_4,
                ADD CONSTRAINT local_entry_characters_chk_4 CHECK ((`job` between 0 and 16))
            """, token);
        await MySqlSchemaValidator.ValidateTableAsync(db, upgraded, token);
    }
}
