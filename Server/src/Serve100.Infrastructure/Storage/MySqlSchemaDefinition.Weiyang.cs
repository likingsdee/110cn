namespace Serve100.Infrastructure.Storage;

internal static partial class MySqlSchemaDefinition
{
    // Preserve both published historical definitions. Existing databases must
    // pass an exact old-schema check before the maintenance path may alter them.
    internal static IReadOnlyList<MySqlTableDefinition> PreWeiyangLocalEntry=>CloudLocalEntry;
    private static IReadOnlyList<MySqlTableDefinition> WeiyangLocalEntry=>WeiyangDefinitions.Value;
    private static readonly Lazy<IReadOnlyList<MySqlTableDefinition>> WeiyangDefinitions=new(()=>Array.AsReadOnly(
        CloudLocalEntry.Select(table=>table.Name switch
        {
            "local_item_assets"=>table with {CreateSql=table.CreateSql
                // ALTER re-resolves regexp_like's pattern to the input's ASCII
                // charset. Publish the same canonical definition for fresh tables.
                .Replace("_utf8mb4'^[0-9A-Fa-f]{32}$'","_ascii'^[0-9A-Fa-f]{32}$'",StringComparison.Ordinal)
                .Replace("(12,44,45)","(12,44,45,48)",StringComparison.Ordinal)
                .Replace("(12,44,45,255)","(12,44,45,48,255)",StringComparison.Ordinal)
                .Replace("(0,2,3,7,12,38,44,45,255)","(0,2,3,7,12,38,44,45,47,48,255)",StringComparison.Ordinal)},
            "local_asset_position_registry"=>table with {CreateSql=table.CreateSql
                .Replace("(12,44,45)","(12,44,45,48)",StringComparison.Ordinal)
                .Replace("((`location` = 45) and (`slot` between 0 and 49))",
                    "((`location` = 45) and (`slot` between 0 and 49)) or ((`location` = 48) and (`slot` between 0 and 99))",StringComparison.Ordinal)},
            _=>table
        }).ToArray()));
}
