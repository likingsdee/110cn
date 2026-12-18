using System.Collections;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Serve100.Host;

namespace Serve100.Tests;

internal static class ConfigurationTests
{
    private static Task RaidChallengePolicy()
    {
        var property=typeof(LocalEntryOptions).GetProperty("UnlimitedRaidChallenges");
        Check.True(property is not null,"Formal gameplay options need the raid challenge policy");
        Check.Equal(true,(bool)property!.GetValue(new LocalEntryOptions())!);
        foreach(bool enabled in new[]{false,true})
        {
            var settings=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>
                {["Gameplay:UnlimitedRaidChallenges"]=enabled.ToString()}).Build();
            var actual=settings.GetSection("Gameplay").Get<LocalEntryOptions>()!;
            Check.Equal(enabled,(bool)property.GetValue(actual)!);
        }
        return Task.CompletedTask;
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Raid bidding dividend policy requires an explicit named choice and has no implicit money distribution",RaidBiddingPolicy);
        yield return("Effective configuration shares server local environment priority and runtime path checks",Priority);
        yield return("Raid challenge policy defaults to unlimited and respects explicit bounded configuration",RaidChallengePolicy);
        yield return("STOP BAT resolves local and environment paths without PVF database or listener startup",StopOnly);
        yield return("START and STOP BAT resolve an existing Host DLL beyond CMD MAX_PATH",LongHostPath);
    }
    private static Task RaidBiddingPolicy()
    {
        Check.True(new LocalEntryOptions().RaidBiddingPolicy() is null);
        foreach(var (value,expected) in new[]{("ExcludeBuyer",Serve100.Game.LocalRaidBiddingDividendPolicy.ExcludeBuyer),("IncludeBuyer",Serve100.Game.LocalRaidBiddingDividendPolicy.IncludeBuyer)})
        {
            var configuration=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{{"Gameplay:RaidBiddingDividendPolicy",value}}).Build();
            var options=configuration.GetSection("Gameplay").Get<LocalEntryOptions>()!;Check.Equal(expected,options.RaidBiddingPolicy()!.Value);
        }
        foreach(string invalid in new[]{"0","1","excludeBuyer","unconfigured"," "})
            Check.Throws<InvalidOperationException>(()=>new LocalEntryOptions{RaidBiddingDividendPolicy=invalid}.RaidBiddingPolicy());
        return Task.CompletedTask;
    }
    private static string Root(string name)
    {
        // CMD cannot discover a BAT whose own absolute path exceeds MAX_PATH, even
        // with an extended prefix. Keep ordinary config fixtures free of redundant
        // naming; dedicated Host/native/database tests still force their long paths.
        string root=Path.Combine(Program.Work,name+" "+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root,"config"));return root;
    }
    private static JsonObject Defaults()=>new()
    {
        ["Resources"]=new JsonObject{["Pvf"]="missing default/Script.pvf",["Probe"]="default/probe",["ClientProfile"]="missing default/profile.json"},
        ["Lifecycle"]=new JsonObject{["StopFile"]="runtime/requests/server stop.request"},
        ["Storage"]=new JsonObject{["Database"]="runtime/data/must-not-create.db"},
        ["Diagnostics"]=new JsonObject{["Frames"]="runtime/logs/must-not-create.jsonl"},
        // Stop requests must not start/validate gameplay listeners or resource/database services.
        ["Server"]=new JsonObject{["ChannelPort"]=7001,["GamePort"]=10019},
        ["Gameplay"]=new JsonObject{["ExperienceMultiplier"]=1},
        ["TestModules"]=new JsonObject{["SharedBoundaryEnabled"]=true,["CounterEnabled"]=false}
    };
    private static Task Priority()
    {
        var formal=new LocalEntryOptions{LocalAccountEnabled=true,ChannelScript="external readonly/channel.etc"};
        Check.Equal(1,formal.ExperienceMultiplier);
        Check.True(formal.NativePartyNotices);
        Check.True(!new LocalEntryOptions().NativePartyNotices);
        Check.Throws<InvalidOperationException>(()=>new LocalEntryOptions{LocalAccountEnabled=true,NativePartyNotices=false,ChannelScript="external readonly/channel.etc"}.Validate(false,new ServerOptions()));
        Check.Throws<InvalidOperationException>(()=>new LocalEntryOptions{NativePartyNotices=true}.Validate(false,new ServerOptions()));
        foreach(int multiplier in new[]{1,10,100})new LocalEntryOptions{ExperienceMultiplier=multiplier}.Validate(false,new ServerOptions());
        foreach(int multiplier in new[]{int.MinValue,-1,0,101,int.MaxValue})
            Check.Throws<InvalidOperationException>(()=>new LocalEntryOptions{ExperienceMultiplier=multiplier}.Validate(false,new ServerOptions()));
        formal.Validate(false,new ServerOptions());
        new LocalEntryOptions{LocalAccountEnabled=true,ClientDelegatedCombatEnabled=true,ChannelScript="external readonly/channel.etc"}.Validate(false,new ServerOptions());
        Check.Throws<InvalidOperationException>(()=>new LocalEntryOptions{ClientDelegatedCombatEnabled=true}.Validate(false,new ServerOptions()));
        foreach(string address in new[]{"::1","127.0.0.2"})
        {
            var alternate=new ServerOptions{Address=address};alternate.Validate();
            Check.Throws<InvalidOperationException>(()=>formal.Validate(false,alternate));
            new LocalEntryOptions().Validate(false,alternate); // Foundation keeps its existing loopback contract.
        }
        Check.Throws<InvalidOperationException>(()=>formal.Validate(true,new ServerOptions()));
        using var environment=new IsolatedEnvironment();string root=Root("priority");
        File.WriteAllText(Path.Combine(root,"config/server.json"),Defaults().ToJsonString());
        using(var defaults=EffectiveConfiguration.Load(root))
        {
            Check.Equal(Path.GetFullPath("missing default/Script.pvf",root),defaults.PvfPath);
            Check.Equal("default/probe",defaults.PvfProbe);
            Check.Equal(1,defaults.Settings.GetSection("Gameplay").Get<LocalEntryOptions>()!.ExperienceMultiplier);
            Check.Equal(Path.GetFullPath("missing default/profile.json",root),defaults.ClientProfilePath);
            Check.Equal(Path.GetFullPath("runtime/requests/server stop.request",root),defaults.OwnedRuntimePath("Lifecycle:StopFile"));
        }
        File.WriteAllText(Path.Combine(root,"config/local.json"),new JsonObject
        {
            ["Resources"]=new JsonObject{["Pvf"]="valid local/Script.pvf",["Probe"]="local/probe",["ClientProfile"]="valid local/profile.json"},
            ["Gameplay"]=new JsonObject{["ExperienceMultiplier"]=10},
            ["Lifecycle"]=new JsonObject{["StopFile"]="runtime/requests/local stop.request"}
        }.ToJsonString());
        using(var local=EffectiveConfiguration.Load(root))
        {Check.Equal(Path.GetFullPath("valid local/Script.pvf",root),local.PvfPath);Check.Equal("local/probe",local.PvfProbe);Check.Equal(Path.GetFullPath("valid local/profile.json",root),local.ClientProfilePath);
            Check.Equal(10,local.Settings.GetSection("Gameplay").Get<LocalEntryOptions>()!.ExperienceMultiplier);}
        Environment.SetEnvironmentVariable("SERVE100_NEXT_Resources__Pvf","valid environment/Script.pvf");
        Environment.SetEnvironmentVariable("SERVE100_NEXT_Resources__Probe","environment/probe");
        Environment.SetEnvironmentVariable("SERVE100_NEXT_Resources__ClientProfile","valid environment/profile.json");
        Environment.SetEnvironmentVariable("SERVE100_NEXT_Lifecycle__StopFile","runtime/requests/env stop.request");
        Environment.SetEnvironmentVariable("SERVE100_NEXT_Gameplay__ExperienceMultiplier","100");
        using(var effective=EffectiveConfiguration.Load(root))
        {
            Check.Equal(Path.GetFullPath("valid environment/Script.pvf",root),effective.PvfPath);Check.Equal("environment/probe",effective.PvfProbe);
            Check.Equal(Path.GetFullPath("valid environment/profile.json",root),effective.ClientProfilePath);
            Check.Equal(Path.GetFullPath("runtime/requests/env stop.request",root),effective.OwnedRuntimePath("Lifecycle:StopFile"));
            Check.Equal("runtime/data/must-not-create.db",effective.Settings["Storage:Database"]);
            Check.Equal(100,effective.Settings.GetSection("Gameplay").Get<LocalEntryOptions>()!.ExperienceMultiplier);
        }
        foreach(string multiplier in new[]{"0","101","-1","1.5","not-number"})
        {
            Environment.SetEnvironmentVariable("SERVE100_NEXT_Gameplay__ExperienceMultiplier",multiplier);
            using var invalidRate=EffectiveConfiguration.Load(root);
            Check.Throws<InvalidOperationException>(()=>invalidRate.Settings.GetSection("Gameplay").Get<LocalEntryOptions>()!.Validate(false,new ServerOptions()));
        }
        Environment.SetEnvironmentVariable("SERVE100_NEXT_Gameplay__ExperienceMultiplier","100");
        Environment.SetEnvironmentVariable("SERVE100_NEXT_Lifecycle__StopFile","../outside stop.request");
        using(var invalid=EffectiveConfiguration.Load(root))Check.Throws<InvalidOperationException>(()=>invalid.OwnedRuntimePath("Lifecycle:StopFile"));
        Environment.SetEnvironmentVariable("SERVE100_NEXT_Lifecycle__StopFile","Runtime/requests/case stop.request");
        using(var caseBoundary=EffectiveConfiguration.Load(root))
        {
            if(OperatingSystem.IsWindows())Check.Equal(Path.GetFullPath("Runtime/requests/case stop.request",root),caseBoundary.OwnedRuntimePath("Lifecycle:StopFile"));
            else Check.Throws<InvalidOperationException>(()=>caseBoundary.OwnedRuntimePath("Lifecycle:StopFile"));
        }
        Environment.SetEnvironmentVariable("SERVE100_NEXT_Resources__ClientProfile"," ");
        using(var unwrapped=EffectiveConfiguration.Load(root))Check.Equal<string?>(null,unwrapped.ClientProfilePath);
        Check.True(!Directory.Exists(Path.Combine(root,"runtime")),"Configuration reads alone must not create runtime outputs");return Task.CompletedTask;
    }
    private static async Task StopOnly()
    {
        foreach(bool envOverride in new[]{false,true})
        {
            string root=Root(envOverride?"environment stop":"local stop"),cwd=Path.Combine(Program.Work,"configuration unrelated cwd");Directory.CreateDirectory(cwd);
            string bat=Path.GetFullPath("STOP_SERVER.bat",root),host=Path.GetFullPath("artifacts/bin/Serve100.Host/release/Serve100.Host.dll",root);
            bool successful=false;
            try
            {
                File.WriteAllText(Path.Combine(root,"config/server.json"),Defaults().ToJsonString());
                File.WriteAllText(Path.Combine(root,"config/local.json"),new JsonObject
                { ["Lifecycle"]=new JsonObject{["StopFile"]="runtime/requests/local stop.request"} }.ToJsonString());
                CopyHost(root);File.Copy(Path.Combine(Program.Root,"STOP_SERVER.bat"),bat);
                Dictionary<string,string>? environment=envOverride?new(){["SERVE100_NEXT_Lifecycle__StopFile"]="runtime/requests/env stop.request"}:null;
                Check.Equal(0,await BatTests.Exit(bat,"",cwd,environment));
                string requested=Path.Combine(root,envOverride?"runtime/requests/env stop.request":"runtime/requests/local stop.request");
                Check.Equal("stop\n",File.ReadAllText(requested));
                Check.True(!File.Exists(Path.Combine(root,"runtime/stop.request")));Check.True(!File.Exists(Path.Combine(root,"runtime/requests/server stop.request")));
                Check.True(!Directory.Exists(Path.Combine(root,"runtime/data")));Check.True(!Directory.Exists(Path.Combine(root,"runtime/logs")));
                // A rejected escaping path must have no out-of-root filesystem effect.
                var escaping=new Dictionary<string,string>{["SERVE100_NEXT_Lifecycle__StopFile"]="../rejected stop "+Guid.NewGuid().ToString("N")+".request"};
                Check.Equal(1,await BatTests.Exit(bat,"",cwd,escaping));
                Check.True(!File.Exists(Path.GetFullPath(escaping.Values.Single(),root)));
                Check.Equal(1,await BatTests.Exit(bat,"--invalid-argument",cwd));
                string alternate=Root("explicit stop root");
                File.WriteAllText(Path.Combine(alternate,"config/server.json"),Defaults().ToJsonString());
                Check.Equal(0,await BatTests.Exit(bat,"--root \""+alternate+"\"",cwd));
                Check.Equal("stop\n",File.ReadAllText(Path.Combine(alternate,"runtime/requests/server stop.request")));
                successful=true;
            }
            finally
            {
                await File.WriteAllTextAsync(Path.Combine(Program.Work,envOverride?"stop-environment-fixture-result.json":"stop-local-fixture-result.json"),
                    JsonSerializer.Serialize(new {Successful=successful,EnvironmentOverride=envOverride,Root=root,BatPath=bat,BatLength=bat.Length,
                        Cwd=cwd,CwdLength=cwd.Length,HostPath=host,HostLength=host.Length,ClientUI="NOT_OBSERVED"},new JsonSerializerOptions{WriteIndented=true}));
            }
        }
    }
    private static void CopyHost(string root)
        =>BatTests.CopyHost(root);
    private static async Task LongHostPath()
    {
        string temporary=Path.GetFullPath(Path.Combine(Path.GetTempPath(),"Serve100.Next-long-bat-"+Guid.NewGuid().ToString("N")));
        string root=Path.Combine(temporary,"host root with spaces"),cwd=Path.Combine(temporary,"unrelated cwd");
        const string hostRelative="artifacts/bin/Serve100.Host/release/Serve100.Host.dll";
        while(Path.GetFullPath(hostRelative,root).Length<=270)root=Path.Combine(root,"long path segment");
        string host=Path.GetFullPath(hostRelative,root),start=Path.Combine(root,"START_SERVER.bat"),stop=Path.Combine(root,"STOP_SERVER.bat");
        bool successful=false;
        try
        {
            Check.True(host.Length>260,"The regression must exceed CMD's legacy absolute file path limit");
            Check.True(start.Length<260 && stop.Length<260 && cwd.Length<260,"Only the Host DLL path should require long-path support");
            Directory.CreateDirectory(Path.Combine(root,"config"));Directory.CreateDirectory(cwd);
            File.WriteAllText(Path.Combine(root,"config/server.json"),Defaults().ToJsonString());CopyHost(root);
            File.Copy(Path.Combine(Program.Root,"START_SERVER.bat"),start);File.Copy(Path.Combine(Program.Root,"STOP_SERVER.bat"),stop);
            Check.True(File.Exists(host),".NET must confirm the long absolute Host DLL path actually exists");
            Check.True(!File.Exists(Path.GetFullPath("missing default/Script.pvf",root)));
            var started=await BatTests.ExitWithOutput(start,"--invalid-argument",cwd);
            Check.Equal(1,started.Exit);Check.True(started.Error.Contains("StartupOrShutdownFailed",StringComparison.Ordinal),"START must reach Host argument parsing: "+started.Error);
            var stopped=await BatTests.ExitWithOutput(stop,"",cwd);
            Check.Equal(0,stopped.Exit);Check.Equal("",stopped.Error);Check.True(stopped.Output.Contains("StopRequested",StringComparison.Ordinal));
            Check.Equal("stop\n",File.ReadAllText(Path.Combine(root,"runtime/requests/server stop.request")));
            Check.True(!Directory.Exists(Path.Combine(root,"runtime/data")) && !Directory.Exists(Path.Combine(root,"runtime/logs")));
            File.Delete(host);
            Check.Equal(1,(await BatTests.ExitWithOutput(start,"",cwd)).Exit);
            Check.Equal(1,(await BatTests.ExitWithOutput(stop,"",cwd)).Exit);
            Check.True(!Directory.Exists(Path.Combine(root,"runtime/data")));
            successful=true;
        }
        finally
        {
            await File.WriteAllTextAsync(Path.Combine(Program.Work,"long-host-bat-result.json"),JsonSerializer.Serialize(new
                {Root=root,Cwd=cwd,HostPath=host,HostLength=host.Length,Successful=successful,ClientUI="NOT_OBSERVED"}));
            if(successful && Directory.Exists(temporary))
            {
                string allowed=Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;
                if(!temporary.StartsWith(allowed,StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(temporary).StartsWith("Serve100.Next-long-bat-",StringComparison.Ordinal))
                    throw new InvalidOperationException("Refusing to delete a directory outside the owned long-path test sandbox");
                Directory.Delete(temporary,recursive:true);
            }
        }
    }
    private sealed class IsolatedEnvironment : IDisposable
    {
        private readonly Dictionary<string,string?> _original=[];
        public IsolatedEnvironment()
        {
            foreach(DictionaryEntry pair in Environment.GetEnvironmentVariables())
            {
                string name=(string)pair.Key;
                if(!name.StartsWith(EffectiveConfiguration.EnvironmentPrefix,StringComparison.OrdinalIgnoreCase))continue;
                _original[name]=pair.Value?.ToString();Environment.SetEnvironmentVariable(name,null);
            }
        }
        public void Dispose()
        {
            foreach(DictionaryEntry pair in Environment.GetEnvironmentVariables())
            {string name=(string)pair.Key;if(name.StartsWith(EffectiveConfiguration.EnvironmentPrefix,StringComparison.OrdinalIgnoreCase))Environment.SetEnvironmentVariable(name,null);}
            foreach(var pair in _original)Environment.SetEnvironmentVariable(pair.Key,pair.Value);
        }
    }
}
