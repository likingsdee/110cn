using Microsoft.Extensions.Configuration;
using Serve100.Infrastructure.Storage;

namespace Serve100.Host;

internal sealed record MySqlRuntimeConfiguration(MySqlConnectionFactory Factory, Guid DatabaseId)
{
    public static MySqlRuntimeConfiguration Load(IConfiguration settings, bool test = false)
    {
        var section = SelectSettings(settings, test);
        return new(LoadFactory(section, "ConnectionStringEnvironmentVariable"), ReadDatabaseId(section));
    }

    public static MySqlConnectionFactory LoadMaintenanceFactory(IConfiguration settings, out Guid? databaseId)
    {
        var section = SelectSettings(settings, test: false);
        databaseId = string.IsNullOrWhiteSpace(section["DatabaseId"]) ? null : ReadDatabaseId(section);
        return LoadFactory(section, "MaintenanceConnectionStringEnvironmentVariable");
    }

    private static MySqlConnectionFactory LoadFactory(IConfigurationSection section, string credentialKey)
    {
        if (section["ConnectionString"] is not null)
            throw new InvalidOperationException("MySQL connection secrets must come from the configured environment reference.");
        string? database = section["Database"];
        string? variable = section[credentialKey];
        if (string.IsNullOrWhiteSpace(database) ||
            !Guid.TryParseExact(section["ServerUuid"], "D", out Guid uuid) || uuid == Guid.Empty ||
            string.IsNullOrEmpty(variable) || !variable.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'))
            throw new InvalidOperationException("MySQL requires an explicit schema, server UUID and environment secret reference.");

        string? secret = Environment.GetEnvironmentVariable(variable);
        if (string.IsNullOrWhiteSpace(secret))
            throw new InvalidOperationException("The configured MySQL connection secret is missing.");
        return new(secret, database, uuid);
    }

    public static Guid OperatorDatabaseId(string root, string? expected = null)
    {
        using var configuration = EffectiveConfiguration.Load(root);
        Guid configured = ReadDatabaseId(SelectSettings(configuration.Settings, test: false));
        if (expected is not null && (!Guid.TryParseExact(expected, "D", out Guid id) || id != configured))
            throw new InvalidOperationException("GM 角色名单对应的逻辑库已变化，请保留原请求并重新读取角色。");
        return configured;
    }

    private static Guid ReadDatabaseId(IConfigurationSection section)
    {
        if (!Guid.TryParseExact(section["DatabaseId"], "D", out Guid id) || id == Guid.Empty)
            throw new InvalidOperationException("MySQL requires an explicit logical database ID.");
        return id;
    }

    private static IConfigurationSection SelectSettings(IConfiguration settings, bool test)
    {
        if (settings["Storage:Database"] is not null || settings["Storage:TestDatabase"] is not null)
            throw new InvalidOperationException("SQLite storage settings require the legacy backup converter before MySQL startup.");
        if (!string.Equals(settings["Storage:Provider"], "MySql", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Set Storage:Provider to MySql.");
        return settings.GetSection(test ? "Storage:TestMySql" : "Storage:MySql");
    }

    public static void RequireSeparateTestDatabase(MySqlRuntimeConfiguration main, MySqlRuntimeConfiguration test)
    {
        if (main.DatabaseId == test.DatabaseId || (main.Factory.ServerUuid == test.Factory.ServerUuid &&
            string.Equals(main.Factory.Database, test.Factory.Database, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Counter test modules require a separate MySQL database identity and schema.");
    }

    public Task<MySqlWriteLease> AcquireAsync(string modules, CancellationToken token, long? expectedGeneration = null,
        MySqlFirstWriterProof? firstWriter = null)
        => MySqlWriteLease.AcquireAsync(Factory, DatabaseId, token, modules, expectedGeneration, firstWriter);
}
