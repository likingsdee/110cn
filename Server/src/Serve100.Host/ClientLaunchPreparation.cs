using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Configuration;

namespace Serve100.Host;

/// <summary>Writes an owned launcher bridge; never starts the legacy controller or edits the client.</summary>
public static class ClientLaunchPreparation
{
    public const string MatchingLauncherSha256="82726B29688FE82D2476EF68854F8984040D7EF34B87BC53849FBA04BEFC9D31";
    public static string ReadyPath(string root)=>Path.Combine(root,"runtime","next-ready.json");
    public static async Task WriteReadyAsync(string root,TcpServer server,bool localEntry,CancellationToken token,string? runId=null,
        string? eventsPath=null,bool localGmCommands=false,Guid? databaseId=null,string? pvfSha256=null,
        bool raidLobbiesEnabled=false,bool raidRecoveryComplete=false)
    {
        string host=typeof(Program).Assembly.Location;
        using var process=Process.GetCurrentProcess();
        await File.WriteAllTextAsync(ReadyPath(root),JsonSerializer.Serialize(new
        {Schema=1,ProcessId=process.Id,StartedUtcTicks=process.StartTime.ToUniversalTime().Ticks,HostPath=host,
            HostSha256=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(host))),RunId=runId,ServerEventsPath=eventsPath,LocalEntry=localEntry,
            LocalGmCommands=localEntry&&localGmCommands,DatabaseId=databaseId,PvfSha256=pvfSha256,
            RaidLobbiesEnabled=raidLobbiesEnabled,RaidRecoveryComplete=raidLobbiesEnabled&&raidRecoveryComplete,
            server.NativePartyNotices,server.NativeTownProfile140,server.ChannelPort,server.GamePort}),token);
    }
    public static async Task PrepareAsync(EffectiveConfiguration effective,CancellationToken token=default)
    {
        var options=effective.Settings.GetSection("Server").Get<ServerOptions>() ?? new();options.Validate();
        var gameplay=effective.Settings.GetSection("Gameplay").Get<LocalEntryOptions>() ?? new();
        gameplay.Validate(false,options);
        if(!gameplay.LocalAccountEnabled || options.ChannelPort!=7001 || options.GamePort!=10019)
            throw new InvalidOperationException("The frozen matching launcher requires Next local entry on 127.0.0.1:7001/10019");
        string client=Path.GetFullPath(gameplay.ClientDirectory,effective.Root),launcher=Path.GetFullPath(gameplay.Launcher,effective.Root);
        if(string.IsNullOrWhiteSpace(gameplay.ClientDirectory) || !File.Exists(Path.Combine(client,"DNF.exe")))
            throw new FileNotFoundException("Set Gameplay:ClientDirectory to the external readonly matching client");
        var launcherIdentity=await ClientSourcePackage.ValidateLauncherAsync(client,
            string.IsNullOrWhiteSpace(gameplay.Launcher)?null:launcher,token);
        if(!launcherIdentity.Accepted)throw new InvalidDataException(launcherIdentity.Error);
        using var ready=JsonDocument.Parse(await File.ReadAllTextAsync(ReadyPath(effective.Root),token));
        var row=ready.RootElement;
        using var process=Process.GetProcessById(row.GetProperty("ProcessId").GetInt32());
        string host=typeof(Program).Assembly.Location;
        if(!row.GetProperty("LocalEntry").GetBoolean() || process.HasExited || process.StartTime.ToUniversalTime().Ticks!=row.GetProperty("StartedUtcTicks").GetInt64()
            || row.GetProperty("ChannelPort").GetInt32()!=options.ChannelPort || row.GetProperty("GamePort").GetInt32()!=options.GamePort
            || (row.TryGetProperty("NativePartyNotices",out var nativeParty)&&nativeParty.GetBoolean())!=gameplay.NativePartyNotices
            || (row.TryGetProperty("NativeTownProfile140",out var nativeTown)&&nativeTown.GetBoolean())!=gameplay.NativeTownProfile140
            || !string.Equals(Path.GetFullPath(row.GetProperty("HostPath").GetString()!),Path.GetFullPath(host),StringComparison.OrdinalIgnoreCase)
            || row.GetProperty("HostSha256").GetString()!=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(host))))
            throw new InvalidOperationException("Start the current candidate Next server first; its process/build/ports/party profile do not match the readiness receipt");
        string bridge=Path.Combine(effective.Root,"runtime","client-launch"),config=Path.Combine(bridge,"runtime","config");
        Directory.CreateDirectory(config);
        await File.WriteAllTextAsync(Path.Combine(config,"instance.json"),JsonSerializer.Serialize(new
        {
            server=new {channelListen="127.0.0.1:7001",advertiseIp="127.0.0.1"},
            protocol=new {showBootstrapChannel=true,gameOuterToken="de509f65e9ccaae621cb7278fc2b8e6c",gameUpperHeader="server16",gameUpperBodyCodec="plaintext",gameUpperClientBodyCodec="plaintext"},
            client=new {directory=client,initialGamePort=0,localGmCommands=gameplay.GmAccounts.Contains(Serve100.Game.LocalAccountSnapshot.LocalAccount,StringComparer.Ordinal),
                nativePartyNotices=gameplay.NativePartyNotices,nativeTownProfile140=gameplay.NativeTownProfile140}
        }),token);
        Console.WriteLine(JsonSerializer.Serialize(new {Outcome="ClientLaunchPrepared",Launcher=launcher,Project=bridge,Client=client,ProcessId=process.Id,ClientUI="NOT_OBSERVED"}));
    }
}
