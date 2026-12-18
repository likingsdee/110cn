using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

// All original N9 reads are mandatory. Reserved slots contain no executable code.
internal static class NativePartyNoticeCompatibility
{
    internal static readonly (int Rva,string Bytes)[] Entries=
    [
        (0x34071BD,"E84E19C701"),(0x34071CD,"E83E19C701"),
        (0x34075A8,"E86315C701"),(0x34075C7,"E84415C701"),(0x34075E6,"E82515C701"),
        (0x3407605,"E80615C701"),(0x3407627,"E87416C701"),(0x3407648,"E8C314C701"),
        (0x340766A,"E8A114C701"),(0x340768C,"E87F14C701"),(0x34076AE,"E85D14C701"),
        (0x34076D0,"E83B14C701"),(0x3408354,"E8B707C701"),(0x3408373,"E89807C701"),
        (0x3408392,"E87907C701"),(0x34083B1,"E85A07C701"),(0x34083D0,"E83B07C701"),
        (0x34083F6,"E81507C701"),(0x3408418,"E8F306C701"),(0x34080F6,"E8150AC701"),
        (0x34088B0,"E8EB03C701")
    ];
    internal static bool ReadConfigured(JsonElement client)
    {
        if(!ReadBoolean(client,"nativePartyNotices"))
            throw new InvalidDataException("This client tool build requires native party notices; prepare the current server bridge");
        return true;
    }
    internal static bool ReadTownProfileConfigured(JsonElement client)=>ReadBoolean(client,"nativeTownProfile140");
    private static bool ReadBoolean(JsonElement value,string name)
    {
        if(!value.TryGetProperty(name,out var item))return false;
        if(item.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new InvalidDataException("Native party profile must be a JSON boolean");
        return item.GetBoolean();
    }
    internal static void ValidateOriginal(Func<int,int,byte[]?> read)
    {
        foreach(var entry in Entries)
            if(read(entry.Rva,5)?.SequenceEqual(Convert.FromHexString(entry.Bytes))!=true)
                throw new InvalidDataException("Native party notices require all original N9 field readers");
    }
    internal static void ValidateReady(JsonElement ready,bool configured,Func<int,long,string,string,bool> identity,bool nativeTownProfile140=false)
    {
        if(ReadBoolean(ready,"NativeTownProfile140")!=nativeTownProfile140)
            throw new InvalidDataException("Server and launcher town profile widths differ; prepare the current bridge again");
        if(ReadBoolean(ready,"NativePartyNotices")!=configured)
            throw new InvalidDataException("Server and launcher party notice profiles differ; prepare the current server's launcher bridge again");
        if(!configured)throw new InvalidDataException("Legacy party notice compatibility has been removed");
        if(ready.GetProperty("Schema").GetInt32()!=1||!ready.GetProperty("LocalEntry").GetBoolean()
            ||ready.GetProperty("ChannelPort").GetInt32()!=7001||ready.GetProperty("GamePort").GetInt32()!=10019)
            throw new InvalidDataException("Native party profile requires the current local server readiness receipt");
        int pid=ready.GetProperty("ProcessId").GetInt32();long ticks=ready.GetProperty("StartedUtcTicks").GetInt64();
        string path=ready.GetProperty("HostPath").GetString()??"",hash=ready.GetProperty("HostSha256").GetString()??"";
        if(pid<=0||ticks<=0||!Path.IsPathFullyQualified(path)||hash.Length!=64||!hash.All(Uri.IsHexDigit)
            ||!identity(pid,ticks,path,hash))
            throw new InvalidDataException("Native party profile server identity is no longer current");
    }
    internal static string? ReadServerReadyFile(JsonElement client,string project,string clientDirectory)
    {
        if(!client.TryGetProperty("nativePartyServerReadyFile",out var item))return null;
        if(item.ValueKind!=JsonValueKind.String||string.IsNullOrWhiteSpace(item.GetString())
            ||!Path.IsPathFullyQualified(item.GetString()!)
            ||!string.Equals(Path.GetFullPath(project),Path.GetFullPath(Path.Combine(clientDirectory,"client-start")),StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Only the standalone client-start bridge accepts an absolute server readiness path");
        return Path.GetFullPath(item.GetString()!);
    }
    internal static void ValidateReadyFile(string project,bool configured,string? serverReadyFile=null,bool nativeTownProfile140=false)
    {
        if(!configured)throw new InvalidDataException("Legacy party notice compatibility has been removed");
        string path=serverReadyFile??ReadyPath(project);
        if(!File.Exists(path))throw new InvalidDataException("Native party profile server readiness receipt is absent");
        if(new FileInfo(path).Length>65536)throw new InvalidDataException("Server readiness receipt exceeds its bound");
        using var ready=JsonDocument.Parse(File.ReadAllText(path));
        ValidateReady(ready.RootElement,configured,(pid,ticks,host,hash)=>
        {
            using var process=Process.GetProcessById(pid);
            return !process.HasExited&&process.StartTime.ToUniversalTime().Ticks==ticks&&File.Exists(host)
                &&Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(host)))==hash;
        },nativeTownProfile140);
    }
    internal static string ReadyPath(string project)
    {
        var directory=new DirectoryInfo(Path.GetFullPath(project));
        // Host prepares <server>/runtime/client-launch as the launcher project.
        // Read the server's live receipt directly; never copy it into the bridge.
        if(directory.Name.Equals("client-launch",StringComparison.OrdinalIgnoreCase)
            &&directory.Parent is {Parent:not null} runtime
            &&runtime.Name.Equals("runtime",StringComparison.OrdinalIgnoreCase))
            directory=runtime.Parent;
        return Path.Combine(directory.FullName,"runtime","next-ready.json");
    }
    internal static int CheckProject(string project)
    {
        try
        {
            project=Path.GetFullPath(project);
            string path=Path.Combine(project,"runtime","config","instance.json");
            if(new FileInfo(path).Length>65536)throw new InvalidDataException("Client configuration exceeds its bound");
            using var document=JsonDocument.Parse(File.ReadAllText(path));
            var client=document.RootElement.GetProperty("client");
            string directory=Path.GetFullPath(client.GetProperty("directory").GetString()!,project);
            ValidateReadyFile(project,ReadConfigured(client),ReadServerReadyFile(client,project,directory),ReadTownProfileConfigured(client));
            Console.WriteLine("NATIVE_PARTY_CONFIG_OK; no game started");return 0;
        }
        catch(Exception error){Console.Error.WriteLine(error.Message);return 1;}
    }
    internal static int SelfTest()
    {
        var sites=SceneCompatSites.Values.Where(site=>site.Rva>=0x3407020&&site.Rva<0x340BD00).ToArray();
        if(sites.Length!=21||Entries.Length!=21||Entries.Select(entry=>entry.Rva).Distinct().Count()!=21)
            throw new Exception("Native N9 reader coverage differs");
        foreach(var site in sites)
            if(Entries.Single(entry=>entry.Rva==site.Rva).Bytes!=site.Expected||site.Stub.Length!=0)
                throw new Exception("Native N9 reader selection differs");
        if(SceneCompatSites.Values.Single(site=>site.Rva==0x3426C13).Stub.Length==0)throw new Exception("Enter-world compatibility reader was removed");
        ValidateOriginal((rva,_)=>Convert.FromHexString(Entries.Single(entry=>entry.Rva==rva).Bytes));
        foreach(bool absent in new[]{false,true})Reject(()=>ValidateOriginal((_,_)=>absent?null:new byte[5]));
        using var legacy=JsonDocument.Parse("{}");using var native=JsonDocument.Parse("{\"nativePartyNotices\":true}");
        using var invalid=JsonDocument.Parse("{\"nativePartyNotices\":1}");
        Reject(()=>ReadConfigured(legacy.RootElement));
        using var legacyFalse=JsonDocument.Parse("{\"nativePartyNotices\":false}");Reject(()=>ReadConfigured(legacyFalse.RootElement));
        if(!ReadConfigured(native.RootElement))throw new Exception("Party profile configuration differs");
        Reject(()=>ReadConfigured(invalid.RootElement));
        using var town140=JsonDocument.Parse("{\"nativeTownProfile140\":true}");
        if(ReadTownProfileConfigured(legacy.RootElement)||!ReadTownProfileConfigured(town140.RootElement))throw new Exception("Town profile configuration differs");
        if(!Convert.FromHexString(Stubs.SceneRaw140).AsSpan(0,5).SequenceEqual(new byte[]{0xBA,0x8C,0,0,0}))throw new Exception("Native140 reader width differs");
        string host=Path.GetFullPath("native-party-test-host.dll");
        using var ready=JsonDocument.Parse(JsonSerializer.Serialize(new{Schema=1,NativePartyNotices=true,LocalEntry=true,
            ChannelPort=7001,GamePort=10019,ProcessId=123,StartedUtcTicks=456L,HostPath=host,HostSha256=new string('A',64)}));
        ValidateReady(ready.RootElement,true,(pid,ticks,path,hash)=>pid==123&&ticks==456&&path==host&&hash==new string('A',64));
        Reject(()=>ValidateReady(ready.RootElement,true,(_,_,_,_)=>true,true));
        using var nativeTownReady=JsonDocument.Parse(ready.RootElement.GetRawText().Replace("\"NativePartyNotices\":true","\"NativePartyNotices\":true,\"NativeTownProfile140\":true",StringComparison.Ordinal));
        ValidateReady(nativeTownReady.RootElement,true,(_,_,_,_)=>true,true);
        Reject(()=>ValidateReady(nativeTownReady.RootElement,true,(_,_,_,_)=>true));
        Reject(()=>ValidateReady(ready.RootElement,false,(_,_,_,_)=>true));
        Reject(()=>ValidateReady(ready.RootElement,true,(_,_,_,_)=>false));
        Reject(()=>ValidateReady(legacy.RootElement,true,(_,_,_,_)=>true));
        Reject(()=>ValidateReady(legacy.RootElement,false,(_,_,_,_)=>true));
        string temporary=Path.Combine(Path.GetTempPath(),"serve100-native-party-"+Guid.NewGuid().ToString("N"));
        try
        {
            string bridge=Path.Combine(temporary,"runtime","client-launch");
            Directory.CreateDirectory(Path.Combine(bridge,"runtime"));
            string receipt=Path.Combine(temporary,"runtime","next-ready.json");
            if(ReadyPath(temporary)!=receipt||ReadyPath(bridge)!=receipt
                ||ReadyPath(Path.Combine(temporary,"client-launch"))!=Path.Combine(temporary,"client-launch","runtime","next-ready.json"))
                throw new Exception("Only the exact Host bridge resolves to the owning server");
            Reject(()=>ValidateReadyFile(bridge,true));
            Reject(()=>ValidateReadyFile(bridge,false));
            using var current=Process.GetCurrentProcess();
            string ownHost=Environment.ProcessPath??throw new Exception("Self-test process image is absent");
            string ownHash=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(ownHost)));
            string Body(bool native,long started)=>JsonSerializer.Serialize(new{Schema=1,NativePartyNotices=native,LocalEntry=true,
                ChannelPort=7001,GamePort=10019,ProcessId=current.Id,StartedUtcTicks=started,HostPath=ownHost,HostSha256=ownHash});
            long started=current.StartTime.ToUniversalTime().Ticks;
            File.WriteAllText(receipt,Body(true,started));
            ValidateReadyFile(temporary,true);ValidateReadyFile(bridge,true);
            // A stale bridge-local receipt must not override the owning server.
            File.WriteAllText(Path.Combine(bridge,"runtime","next-ready.json"),"{}");
            ValidateReadyFile(bridge,true);
            string standalone=Path.Combine(temporary,"client-start");
            using var standaloneConfig=JsonDocument.Parse(JsonSerializer.Serialize(new{
                nativePartyNotices=true,nativePartyServerReadyFile=receipt}));
            string? standaloneReady=ReadServerReadyFile(standaloneConfig.RootElement,standalone,temporary);
            if(standaloneReady!=receipt)throw new Exception("Standalone server readiness path was lost");
            ValidateReadyFile(standalone,true,standaloneReady);
            Reject(()=>ReadServerReadyFile(standaloneConfig.RootElement,bridge,temporary));
            using var relative=JsonDocument.Parse("{\"nativePartyServerReadyFile\":\"runtime/next-ready.json\"}");
            Reject(()=>ReadServerReadyFile(relative.RootElement,standalone,temporary));
            File.WriteAllText(receipt,Body(true,started-1));Reject(()=>ValidateReadyFile(bridge,true));
            Reject(()=>ValidateReadyFile(standalone,true,standaloneReady));
            File.WriteAllText(receipt,Body(false,started));Reject(()=>ValidateReadyFile(bridge,true));
        }
        finally{if(Directory.Exists(temporary))Directory.Delete(temporary,true);}
        Console.WriteLine("PASS Native party profile preserves 21 original N9 readers, validates the owning server through the Host bridge, rejects absent/stale/mismatched receipts and rejects the removed legacy profile; no game process used.");
        return 0;
    }
    private static void Reject(Action action)
    {try{action();}catch(InvalidDataException){return;}throw new Exception("Invalid native party profile accepted");}
}
