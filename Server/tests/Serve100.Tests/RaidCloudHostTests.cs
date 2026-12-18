using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MySqlConnector;
using Serve100.Host;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class RaidCloudHostTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Raid cloud actual PVF cold Host recovers the same MySQL writer before TLS readiness and stops without player admission",ColdStart);
    }

    private static async Task ColdStart()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(240));var token=deadline.Token;
        using var effective=EffectiveConfiguration.Load(Program.Root);
        string channel=Path.GetFullPath(effective.Settings["Gameplay:ChannelScript"]??"Data/channel_info.etc",Program.Root);
        Check.True(File.Exists(channel),"The full cold Host case requires the matching readonly channel script");
        await using var database=await MySqlTestDatabase.CreateAsync(token);
        var prepared=await MySqlSchemaMigrations.PrepareAsync(database.Factory,["foundation","local-entry","cloud-auth"],token);
        await MySqlReleaseInitialization.InitializeAsync(database.Factory,prepared.DatabaseId,token,"foundation,local-entry,cloud-auth");
        await using(var db=await database.Factory.OpenAsync(token,dedicated:true))
        {
            using var activate=db.CreateCommand();activate.CommandText="UPDATE s9a1_storage_state SET phase='Active',write_admission_opened=1 WHERE singleton=1 AND phase='Validated'";
            Check.Equal(1,await activate.ExecuteNonQueryAsync(token));
        }
        string root=Path.Combine(Program.Work,"raid cloud cold host");Directory.CreateDirectory(Path.Combine(root,"config"));
        string certificatePath=Path.Combine(root,"fixture.pfx");
        using var rsa=RSA.Create(2048);var request=new CertificateRequest("CN=localhost",rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        using var certificate=request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1),DateTimeOffset.UtcNow.AddHours(1));
        await File.WriteAllBytesAsync(certificatePath,certificate.Export(X509ContentType.Pkcs12),token);
        byte[] key=RandomNumberGenerator.GetBytes(32);
        var config=new JsonObject
        {
            ["Server"]=new JsonObject{["Address"]="127.0.0.1",["CloudDirectEnabled"]=true,["AdvertisedAddress"]="203.0.113.7",["ChannelPort"]=0,["GamePort"]=0,
                ["NativeP2pAddress"]="127.0.0.1",["NativeP2pAdvertisedAddress"]="203.0.113.7",["NativeP2pPrimaryPort"]=0,["NativeP2pSecondaryPort"]=0},
            ["Gameplay"]=new JsonObject{["LocalAccountEnabled"]=true,["ClientDelegatedCombatEnabled"]=true,["NativeTownProfile140"]=true,["RaidLobbiesEnabled"]=true,["ChannelScript"]=channel},
            ["Storage"]=new JsonObject{["Provider"]="MySql",["MySql"]=new JsonObject{["Database"]=database.Schema,["DatabaseId"]=prepared.DatabaseId.ToString("D"),
                ["ServerUuid"]=database.Factory.ServerUuid.ToString("D"),["ConnectionStringEnvironmentVariable"]="S9A1_MYSQL_RAID_COLD_FIXTURE"}},
            ["Resources"]=new JsonObject{["Pvf"]=effective.PvfPath,["Probe"]=effective.PvfProbe,["ClientProfile"]=effective.ClientProfilePath},
            ["Diagnostics"]=new JsonObject{["Frames"]="runtime/logs/frames.jsonl",["FrameCapture"]="Errors"},
            ["Lifecycle"]=new JsonObject{["StopFile"]="runtime/stop.request"}
        };
        await File.WriteAllTextAsync(Path.Combine(root,"config/server.json"),config.ToJsonString(),token);
        string host=Path.Combine(Program.Root,"artifacts/bin/Serve100.Host/release/Serve100.Host.dll");
        var info=new ProcessStartInfo("dotnet"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,WorkingDirectory=root};
        foreach(string value in new[]{host,"--root",root,"--expected-storage",prepared.DatabaseId.ToString("D"),"0"})info.ArgumentList.Add(value);
        foreach(string name in info.Environment.Keys.Where(name=>name.StartsWith(EffectiveConfiguration.EnvironmentPrefix,StringComparison.OrdinalIgnoreCase)).ToArray())info.Environment.Remove(name);
        var(profile,_,_)=await MySqlTestDatabase.LoadProfileAsync(token);
        string connection=new MySqlConnectionStringBuilder(profile){Database=database.Schema}.ConnectionString;
        info.Environment["S9A1_MYSQL_RAID_COLD_FIXTURE"]=connection;
        info.Environment["S9A1_CLOUD_ENABLED"]="true";info.Environment["S9A1_CLOUD_DIRECT_ENABLED"]="true";info.Environment["S9A1_CLOUD_DIRECT_ADDRESS"]="203.0.113.7";
        info.Environment["S9A1_CLOUD_TUNNEL_KEY"]=Convert.ToHexString(key);info.Environment["HF100_GATEWAY_CERTIFICATE"]=certificatePath;info.Environment.Remove("HF100_GATEWAY_CERTIFICATE_PASSWORD");
        using var process=Process.Start(info)??throw new InvalidOperationException("Cold Host did not start");
        var lines=new ConcurrentQueue<string>();Task stdout=Capture(process.StandardOutput,lines),stderr=Capture(process.StandardError,lines);
        bool normal=false;
        try
        {
            while(!lines.Any(line=>line.Contains("FoundationReady",StringComparison.Ordinal)))
            {
                if(process.HasExited)throw new InvalidOperationException("Cold Host exited before readiness: "+string.Join('\n',lines));
                await Task.Delay(50,token);
            }
            string[] log=lines.ToArray();int recovered=Array.FindIndex(log,line=>line.Contains("RaidRuntimeRecovered",StringComparison.Ordinal));
            int readyPhase=Array.FindIndex(log,line=>line.Contains("ListenAndReady",StringComparison.Ordinal));
            Check.True(recovered>=0&&readyPhase>recovered);Check.True(log.Any(line=>line.Contains("RaidResourcesPrepared",StringComparison.Ordinal)));
            using var ready=JsonDocument.Parse(await File.ReadAllTextAsync(ClientLaunchPreparation.ReadyPath(root),token));var row=ready.RootElement;
            Check.True(row.GetProperty("RaidLobbiesEnabled").GetBoolean());Check.True(row.GetProperty("RaidRecoveryComplete").GetBoolean());
            Check.Equal(prepared.DatabaseId,row.GetProperty("DatabaseId").GetGuid());Check.Equal(process.Id,row.GetProperty("ProcessId").GetInt32());
            int port=row.GetProperty("ChannelPort").GetInt32();Check.True(port>0&&port!=7001);
            using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
            await socket.ConnectAsync(IPAddress.Loopback,port,token);
            await using(var tls=new SslStream(new NetworkStream(socket,ownsSocket:false),false,(_,cert,_,_)=>cert is not null&&CryptographicOperations.FixedTimeEquals(cert.GetCertHash(HashAlgorithmName.SHA256),certificate.GetCertHash(HashAlgorithmName.SHA256))))
            {
                await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions{TargetHost="localhost"},token);
                var now=DateTimeOffset.UtcNow;await tls.WriteAsync(CloudDirectTicket.Create(key,"cloud:4294967295",now,now.AddMinutes(1)),token);
                byte[] expected=Encoding.ASCII.GetBytes("S9A1-DIRECT-OK1\n"),accepted=new byte[expected.Length];
                await tls.ReadExactlyAsync(accepted,token);Check.Bytes(expected,accepted);
            }
            await File.WriteAllTextAsync(Path.Combine(root,"runtime/stop.request"),"stop\n",token);
            await process.WaitForExitAsync(token);await Task.WhenAll(stdout,stderr);Check.Equal(0,process.ExitCode);normal=true;
            await using var db=await database.Factory.OpenAsync(token,dedicated:true);using var count=db.CreateCommand();
            foreach(string table in new[]{"accounts","local_entry_characters","local_raid_attempts"})
            {count.CommandText="SELECT COUNT(*) FROM `"+table+"`";Check.Equal(0L,Convert.ToInt64(await count.ExecuteScalarAsync(token)));}
            await File.WriteAllTextAsync(Path.Combine(root,"receipt.json"),JsonSerializer.Serialize(new{Host=host,HostSha256=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(host))),DatabaseId=prepared.DatabaseId,RecoveredBeforeListen=true,Ready=row.Clone(),PlayerAdmission="NOT_RUN",ClientUI="NOT_OBSERVED"}),token);
        }
        finally
        {
            if(!normal&&!process.HasExited){process.Kill(entireProcessTree:true);await process.WaitForExitAsync();}
            await Task.WhenAll(stdout,stderr);
            // Fixture credentials stay out of retained process output.
            string safe=string.Join('\n',lines).Replace(connection,"<redacted>",StringComparison.Ordinal);
            await File.WriteAllTextAsync(Path.Combine(root,"host.log"),safe);
        }
    }

    private static async Task Capture(StreamReader reader,ConcurrentQueue<string> lines)
    {
        while(await reader.ReadLineAsync() is {} line)
        {if(line.Length>65536||lines.Count>=4096)throw new InvalidDataException("Cold Host fixture exceeded its bounded output");lines.Enqueue(line);}
    }
}
