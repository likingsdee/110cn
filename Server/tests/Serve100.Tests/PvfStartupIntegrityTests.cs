using System.Security.Cryptography;
using Serve100.Host;

namespace Serve100.Tests;

internal static class PvfStartupIntegrityTests
{
    internal static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("PVF startup matching pair records hashes readonly and accepts explicit lower-case expected hash",Matching);
        yield return("PVF startup detects equal-size mismatched client and wrong expected hash",Mismatch);
        yield return("PVF startup standalone server fingerprints custom non-pinned resource without requiring client",Standalone);
        yield return("PVF startup rejects missing empty malformed pin and cancellation without creating runtime",Rejected);
        yield return("PVF precheck missing configuration reports structured failure readonly",MissingConfiguration);
    }
    private static string Root()
    {
        string p=Path.Combine(Program.Work,"pvf-startup-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(p,"client"));return p;
    }
    private static string Hash(byte[] b)=>Convert.ToHexString(SHA256.HashData(b));
    private static async Task Matching()
    {
        string root=Root();byte[] bytes=[1,7,3,9];
        File.WriteAllBytes(Path.Combine(root,"server.pvf"),bytes);File.WriteAllBytes(Path.Combine(root,"client/Script.pvf"),bytes);
        var result=await PvfStartupIntegrity.CheckAsync(Path.Combine(root,"server.pvf"),Path.Combine(root,"client"),Hash(bytes).ToLowerInvariant());
        Check.Equal(new PvfFileIdentity(bytes.Length,Hash(bytes)),result.Server);
        Check.Equal(result.Server,result.Client);Check.True(result.ExpectedHashChecked);
        Check.Bytes(bytes,File.ReadAllBytes(Path.Combine(root,"server.pvf")));Check.Bytes(bytes,File.ReadAllBytes(Path.Combine(root,"client/Script.pvf")));
        Check.True(!Directory.Exists(Path.Combine(root,"runtime")));
    }
    private static async Task Mismatch()
    {
        string root=Root();string server=Path.Combine(root,"server.pvf");byte[] bytes=[1,2,3];File.WriteAllBytes(server,bytes);
        File.WriteAllBytes(Path.Combine(root,"client/Script.pvf"),[1,2,4]);
        await Check.ThrowsAsync<InvalidDataException>(()=>PvfStartupIntegrity.CheckAsync(server,Path.Combine(root,"client")));
        await Check.ThrowsAsync<InvalidDataException>(()=>PvfStartupIntegrity.CheckAsync(server,null,new string('0',64)));
        Check.Bytes(bytes,File.ReadAllBytes(server));Check.True(!Directory.Exists(Path.Combine(root,"runtime")));
    }
    private static async Task Standalone()
    {
        string root=Root();byte[] bytes=[8,2,9];string server=Path.Combine(root,"custom.pvf");File.WriteAllBytes(server,bytes);
        var result=await PvfStartupIntegrity.CheckAsync(server);
        Check.Equal(Hash(bytes),result.Server.Sha256);Check.True(result.Client is null && !result.ExpectedHashChecked);
        Check.True(!Directory.Exists(Path.Combine(root,"runtime")));
    }
    private static async Task MissingConfiguration()
    {
        string root=Root();Directory.CreateDirectory(Path.Combine(root,"config"));
        File.WriteAllText(Path.Combine(root,"config/server.json"),"{}");
        using var effective=EffectiveConfiguration.Load(root);
        var report=await InputPreflight.CheckAsync(effective);
        Check.True(!report.Passed);Check.Equal("Failed",report.Checks.Single(x=>x.Name=="PvfStartupIntegrity").Outcome);
        Check.True(!Directory.Exists(Path.Combine(root,"runtime")));
    }
    private static async Task Rejected()
    {
        string root=Root();string server=Path.Combine(root,"server.pvf");File.WriteAllBytes(server,[1]);
        await Check.ThrowsAsync<FileNotFoundException>(()=>PvfStartupIntegrity.CheckAsync(server,Path.Combine(root,"client")));
        await Check.ThrowsAsync<InvalidDataException>(()=>PvfStartupIntegrity.CheckAsync(server,null,"bad"));
        File.WriteAllBytes(server,[]);await Check.ThrowsAsync<InvalidDataException>(()=>PvfStartupIntegrity.CheckAsync(server));
        File.WriteAllBytes(server,[1]);using var cancel=new CancellationTokenSource();cancel.Cancel();
        await Check.ThrowsAsync<OperationCanceledException>(()=>PvfStartupIntegrity.CheckAsync(server,token:cancel.Token));
        Check.True(!Directory.Exists(Path.Combine(root,"runtime")));
    }
}
