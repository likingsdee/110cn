namespace Serve100.Infrastructure.Storage;

internal static partial class MySqlSchemaDefinition
{
    internal static IReadOnlyList<MySqlTableDefinition> BeforeArcher => ExtendedCargoLocalEntry.Value;
    private static readonly Lazy<IReadOnlyList<MySqlTableDefinition>> ArcherLocalEntry = new(() =>
        BeforeArcher.Select(table => table.Name != "local_entry_characters" ? table : table with
        {
            CreateSql = table.CreateSql.Replace("`job` between 0 and 15", "`job` between 0 and 16", StringComparison.Ordinal)
        }).ToArray());
}
