using System.Text.Json;
using System.Text.Json.Nodes;
using Serve100.Infrastructure.Storage;

namespace Serve100.Host;

internal static class CloudDatabaseCommand
{
    internal static async Task<int> RunAsync(string[] args)
    {
        if(args.Length!=3 || args[0]!="--root" || args[2] is not ("--initialize-cloud-database" or "--upgrade-cloud-database" or "--upgrade-local-database"))
            throw new ArgumentException("Use --root <server directory> with --initialize-cloud-database, --upgrade-local-database or --upgrade-cloud-database.");
        string root=Path.GetFullPath(args[1]);
        using var configuration=EffectiveConfiguration.Load(root);
        var factory=MySqlRuntimeConfiguration.LoadMaintenanceFactory(configuration.Settings,out var expectedId);
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(2));
        if(args[2] is "--upgrade-cloud-database" or "--upgrade-local-database")
        {
            if(expectedId is null)throw new InvalidDataException("Database upgrade requires its existing logical database identity.");
            string[] modules;
            await using(var db=await factory.OpenAsync(timeout.Token,dedicated:true))
            {
                await MySqlSchemaValidator.ValidateTableAsync(db,MySqlSchemaMigrations.StateTable,timeout.Token);
                var published=await MySqlSchemaMigrations.ReadStateAsync(db,null,"",timeout.Token)
                    ??throw new InvalidDataException("Database upgrade requires an existing preparation record.");
                modules=published.Modules.Split(',');
            }
            // The preview above only chooses the published module set. Prepare
            // rechecks identity, active phase and that exact set under the writer lock.
            var upgraded=await MySqlSchemaMigrations.PrepareAsync(factory,modules,timeout.Token,expectedId,activeCloudOnly:true);
            Console.WriteLine(JsonSerializer.Serialize(new{upgraded.DatabaseId,upgraded.Modules,Phase=upgraded.Phase.ToString(),AccountSchemaVersion=MySqlSchemaDefinition.AccountSchemaVersion}));
            return 0;
        }
        var state=await MySqlSchemaMigrations.PrepareAsync(factory,CloudAccountSchema.Manifest.Split(','),timeout.Token,expectedId,freshCloudOnly:true);
        if(state.Phase!=MySqlStoragePhase.Active)
            await MySqlReleaseInitialization.InitializeAsync(factory,state.DatabaseId,timeout.Token,expectedManifest:CloudAccountSchema.Manifest);
        var activation=await MySqlStorageActivation.ActivateFreshCloudAsync(factory,state.DatabaseId,timeout.Token,expectedManifest:CloudAccountSchema.Manifest);
        SaveDatabaseIdentity(root,state.DatabaseId);
        Console.WriteLine(JsonSerializer.Serialize(activation));
        return 0;
    }

    private static void SaveDatabaseIdentity(string root,Guid databaseId)
    {
        string path=Path.Combine(root,"config","local.json");
        JsonObject configuration=File.Exists(path)
            ?JsonNode.Parse(File.ReadAllText(path))?.AsObject()??throw new InvalidDataException("Server local configuration is empty.")
            :new JsonObject();
        configuration["Storage"]??=new JsonObject();
        configuration["Storage"]!["MySql"]??=new JsonObject();
        configuration["Storage"]!["MySql"]!["DatabaseId"]=databaseId.ToString("D");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            File.WriteAllText(temporary,configuration.ToJsonString(new JsonSerializerOptions{WriteIndented=true}));
            File.Move(temporary,path,true);
        }
        finally
        {
            if(File.Exists(temporary))File.Delete(temporary);
        }
    }
}
