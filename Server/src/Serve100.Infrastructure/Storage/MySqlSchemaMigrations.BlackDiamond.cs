using MySqlConnector;

namespace Serve100.Infrastructure.Storage;

internal static partial class MySqlSchemaMigrations
{
    private static async Task UpgradeBlackDiamondPremiumAsync(MySqlConnection db,
        IReadOnlyDictionary<string, (string Type, string? Engine)> present, CancellationToken token)
    {
        const string name = "local_account_premium";
        if (!present.ContainsKey(name)) return;
        var current = MySqlSchemaDefinition.ForModule("local-entry").Single(t => t.Name == name);
        try
        {
            await MySqlSchemaValidator.ValidateTableAsync(db, current, token);
            return;
        }
        catch (InvalidDataException)
        {
            await MySqlSchemaValidator.ValidateTableAsync(db,
                MySqlSchemaDefinition.BeforeBlackDiamond.Single(t => t.Name == name), token);
        }
        await ExecuteAsync(db, """
            ALTER TABLE local_account_premium DROP CHECK local_account_premium_chk_1,
                ADD CONSTRAINT local_account_premium_chk_1 CHECK ((`premium_type` in (22,27,56,84,97)))
            """, token);
        await MySqlSchemaValidator.ValidateTableAsync(db, current, token);
    }
}
