namespace Serve100.Infrastructure.Storage;

internal static partial class MySqlSchemaDefinition
{
    internal static IReadOnlyList<MySqlTableDefinition> BeforeBlackDiamond => ArcherLocalEntry.Value;
    private static readonly Lazy<IReadOnlyList<MySqlTableDefinition>> BlackDiamondLocalEntry = new(() =>
        BeforeBlackDiamond.Select(table => table.Name != "local_account_premium" ? table : table with
        {
            CreateSql = table.CreateSql.Replace(
                "`premium_type` in (22,27,84,97)",
                "`premium_type` in (22,27,56,84,97)",
                StringComparison.Ordinal)
        }).ToArray());
}
