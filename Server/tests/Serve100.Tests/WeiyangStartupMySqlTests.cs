using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using MySqlConnector;
using Serve100.Host;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class WeiyangStartupMySqlTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {yield return("Actual PVF Weiyang cold Host prepares complete DI catalogs before loopback readiness and drains cleanly",Startup);}

    private static async Task Startup()
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(180));var token=timeout.Token;
        await using var fixture=await MySqlTestDatabase.CreateAsync(token);
        var schema=await MySqlSchemaMigrations.PrepareAsync(fixture.Factory,["foundation","local-entry"],token);
        await using(var db=await fixture.Factory.OpenAsync(token))
        {
            using var command=db.CreateCommand();command.CommandText="""
                INSERT INTO local_entry_accounts(account,phase) VALUES('local',0);
                INSERT INTO local_character_id_sequence(account,high_water) VALUES('local',0);
                INSERT INTO local_asset_sequences(name,`next`) VALUES('pet_serial',1);
                UPDATE s9a1_storage_state SET phase='Active',write_admission_opened=1 WHERE singleton=1
                """;await command.ExecuteNonQueryAsync(token);
        }
        var (configuration,_,_)=await MySqlTestDatabase.LoadProfileAsync(token);
        string secret=new MySqlConnectionStringBuilder(configuration){Database=fixture.Schema}.ConnectionString;
        // Runtime roots deliberately reject reparse points. Test artifacts may
        // live on a redirected build volume, so own a separate real temp root.
        string root=Path.Combine(Path.GetTempPath(),"s9a1-weiyang-startup",Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root,"config"));
        await File.WriteAllTextAsync(Path.Combine(root,"config/server.json"),JsonSerializer.Serialize(new
        {
            Storage=new {Provider="MySql",MySql=new {Database=fixture.Schema,fixture.Factory.ServerUuid,DatabaseId=schema.DatabaseId,
                ConnectionStringEnvironmentVariable="S9A1_WEIYANG_STARTUP_FIXTURE"}},
            Server=new {Address="127.0.0.1",ChannelPort=0,GamePort=0},
            Gameplay=new {LocalAccountEnabled=true,ClientDelegatedCombatEnabled=true,ChannelScript=Path.Combine(Program.Root,"Data/channel_info.etc")},
            Resources=new {Pvf=Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Probe="character/exptable.tbl",ClientProfile=Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json")},
            Diagnostics=new {Frames="runtime/logs/frames.jsonl"},Lifecycle=new {StopFile="runtime/stop.request"}
        }),token);
        var start=new ProcessStartInfo("dotnet"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(string key in start.Environment.Keys.Where(k=>k.StartsWith(EffectiveConfiguration.EnvironmentPrefix,StringComparison.OrdinalIgnoreCase)
            ||k.StartsWith("S9A1_CLOUD_",StringComparison.OrdinalIgnoreCase)).ToArray())start.Environment.Remove(key);
        start.Environment["S9A1_WEIYANG_STARTUP_FIXTURE"]=secret;
        start.ArgumentList.Add(MySqlHostStartupTests.HostAssemblyPath);start.ArgumentList.Add("--root");start.ArgumentList.Add(root);
        using var process=Process.Start(start)??throw new InvalidOperationException("Cannot start isolated Weiyang Host");
        var output=process.StandardOutput.ReadToEndAsync();var error=process.StandardError.ReadToEndAsync();
        string ready=ClientLaunchPreparation.ReadyPath(root);
        try
        {
            while(!File.Exists(ready)&&!process.HasExited)await Task.Delay(100,token);
            if(process.HasExited)throw new InvalidOperationException("Isolated Weiyang Host failed before readiness: "+(await error).Replace(secret,"<secret>"));
            using var readiness=JsonDocument.Parse(await File.ReadAllTextAsync(ready,token));
            using(var client=new TcpClient())await client.ConnectAsync(IPAddress.Loopback,readiness.RootElement.GetProperty("GamePort").GetInt32(),token);
            await File.WriteAllTextAsync(Path.Combine(root,"runtime/stop.request"),"stop",token);
            await process.WaitForExitAsync(token);Check.Equal(0,process.ExitCode);Check.True(!File.Exists(ready));
            string stdout=await output,stderr=await error;
            Check.True(stdout.Contains("LocalWeiyangReady",StringComparison.Ordinal));
            Check.True(stdout.Contains("LocalDungeonDropsReady",StringComparison.Ordinal));
            Check.True(stdout.Contains("LocalNpcPurchasesReady",StringComparison.Ordinal));
            Check.True(!stdout.Contains(secret,StringComparison.Ordinal)&&!stderr.Contains(secret,StringComparison.Ordinal));
            await using var db=await fixture.Factory.OpenAsync(token);using var command=db.CreateCommand();
            command.CommandText="SELECT COUNT(*) FROM local_entry_characters";
            Check.Equal(0L,Convert.ToInt64(await command.ExecuteScalarAsync(token)));
        }
        finally
        {
            if(!process.HasExited){process.Kill(entireProcessTree:true);await process.WaitForExitAsync();}
        }
    }
}
