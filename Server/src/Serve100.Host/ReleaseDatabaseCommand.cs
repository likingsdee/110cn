using System.Text.Json;
using Serve100.Infrastructure.Storage;

namespace Serve100.Host;

internal static class ReleaseDatabaseCommand
{
    internal static async Task<int> RunAsync(string[] args)
    {
        if (args.Length != 3 || args[0] != "--root" || string.IsNullOrWhiteSpace(args[1]) ||
            args[2] is not ("--prepare-release-database" or "--initialize-release-database" or "--activate-release-database"))
            throw new ArgumentException("Use --root <release directory> with --prepare-release-database, --initialize-release-database or --activate-release-database.");

        using var config = EffectiveConfiguration.Load(args[1]);
        var factory = MySqlRuntimeConfiguration.LoadMaintenanceFactory(config.Settings, out var databaseId);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        if (args[2] == "--prepare-release-database")
        {
            var state = await MySqlSchemaMigrations.PrepareAsync(factory, ["foundation", "local-entry"], timeout.Token, databaseId);
            if (state.Phase == MySqlStoragePhase.Active)
                throw new InvalidOperationException("The release target is already active.");
            Console.WriteLine(JsonSerializer.Serialize(new { state.DatabaseId, state.Modules, Phase = state.Phase.ToString() }));
            return 0;
        }
        if (databaseId is not Guid expected)
            throw new InvalidOperationException("Set the prepared logical database ID before initializing a new release database.");
        if (args[2] == "--activate-release-database")
        {
            // Reuse the exact local manifest, pristine marker and first-writer checks.
            var activation = await MySqlStorageActivation.ActivateFreshCloudAsync(factory, expected, timeout.Token);
            Console.WriteLine(JsonSerializer.Serialize(activation));
            return 0;
        }
        var report = await MySqlReleaseInitialization.InitializeAsync(factory, expected, timeout.Token);
        Console.WriteLine(JsonSerializer.Serialize(report));
        return 0;
    }
}
