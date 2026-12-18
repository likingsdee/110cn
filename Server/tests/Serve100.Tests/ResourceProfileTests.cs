using System.Security.Cryptography;
using System.Text.Json;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class ResourceProfileTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Public synthetic PVF independent bytes, bounded read and released handle",Plain);
        yield return ("Synthetic wrapped PVF explicit external runtime profile and readonly decoding",Wrapped);
        yield return ("Missing invalid oversized resource profile explicitly fails without embedded fallback",Missing);
    }

    private static (byte[] Raw,byte[] Body,string Path) Fixture()
    {
        using var json=JsonDocument.Parse(File.ReadAllText(System.IO.Path.Combine(Program.Fixtures,"SyntheticPvf.json")));
        var row=json.RootElement;Check.Equal("Synthetic",row.GetProperty("Origin").GetString());
        var raw=Convert.FromHexString(row.GetProperty("RawHex").GetString()!);
        var body=Convert.FromHexString(row.GetProperty("BodyHex").GetString()!);
        Check.Equal(row.GetProperty("Sha256").GetString(),Convert.ToHexString(SHA256.HashData(raw)));
        Check.Equal(row.GetProperty("BodySha256").GetString(),Convert.ToHexString(SHA256.HashData(body)));
        return(raw,body,row.GetProperty("ResourcePath").GetString()!);
    }

    private static Task Plain()
    {
        var fixture=Fixture();string file=System.IO.Path.Combine(Program.Work,"synthetic-plain.pvf");File.WriteAllBytes(file,fixture.Raw);
        var reader=new PvfResourceProvider(file);
        try
        {
            var probe=reader.Probe(fixture.Path);Check.Equal("client100_nkpi",probe.Format);Check.Equal(1,probe.FileCount);
            Check.Bytes(fixture.Body,reader.Read(fixture.Path,fixture.Body.Length));
            Check.Throws<InvalidDataException>(()=>reader.Read(fixture.Path,fixture.Body.Length-1));
            Check.Throws<FileNotFoundException>(()=>reader.Read("synthetic/missing",100));
            Check.Throws<ArgumentOutOfRangeException>(()=>reader.Read(fixture.Path,-1));
            File.SetLastWriteTimeUtc(file,File.GetLastWriteTimeUtc(file).AddSeconds(5));
            Check.Throws<IOException>(()=>reader.Read(fixture.Path,100));
        }
        finally {reader.Dispose();}
        Check.Throws<ObjectDisposedException>(()=>reader.Read(fixture.Path,100));
        using var exclusive=File.Open(file,FileMode.Open,FileAccess.ReadWrite,FileShare.None);Check.True(exclusive.Length>0);
        return Task.CompletedTask;
    }

    private static (string File,string Profile,byte[] Body,string ResourcePath) WrappedFixture(string name)
    {
        var fixture=Fixture();string dir=System.IO.Path.Combine(Program.Work,name);Directory.CreateDirectory(dir);
        string file=System.IO.Path.Combine(dir,"Script.pvf"),profile=System.IO.Path.Combine(dir,"runtime-test-profile.json");
        // All cryptographic material is generated for this run, under ignored test output.
        // The expected decoded bytes come from the static independent Python fixture.
        using var rsa=RSA.Create(2048);using var aes=Aes.Create();aes.GenerateKey();
        byte[] prefix=new byte[0x2800];fixture.Raw.CopyTo(prefix,0);
        File.WriteAllBytes(file,aes.EncryptCbc(prefix,new byte[16],PaddingMode.None));
        File.WriteAllBytes(System.IO.Path.Combine(dir,"sk.dat"),rsa.Encrypt(aes.Key,RSAEncryptionPadding.Pkcs1));
        File.WriteAllText(profile,JsonSerializer.Serialize(new {rsaPem=rsa.ExportRSAPrivateKeyPem(),masterKey=Convert.ToHexString(RandomNumberGenerator.GetBytes(32))}));
        return(file,profile,fixture.Body,fixture.Path);
    }

    private static Task Wrapped()
    {
        var fixture=WrappedFixture("synthetic-wrapped");byte[] before=File.ReadAllBytes(fixture.File),profile=File.ReadAllBytes(fixture.Profile);
        using(var reader=new PvfResourceProvider(fixture.File,fixture.Profile))
        {
            var probe=reader.Probe(fixture.ResourcePath);Check.Equal("client100_sk_nkpi",probe.Format);Check.Equal(1,probe.FileCount);
            Check.Bytes(fixture.Body,reader.Read(fixture.ResourcePath,100));
        }
        Check.Bytes(before,File.ReadAllBytes(fixture.File));Check.Bytes(profile,File.ReadAllBytes(fixture.Profile));
        using var file=File.Open(fixture.File,FileMode.Open,FileAccess.ReadWrite,FileShare.None);
        using var config=File.Open(fixture.Profile,FileMode.Open,FileAccess.ReadWrite,FileShare.None);Check.True(file.Length==0x2800 && config.Length>0);
        return Task.CompletedTask;
    }

    private static Task Missing()
    {
        var fixture=WrappedFixture("synthetic-profile-failures");
        using(var missing=new PvfResourceProvider(fixture.File))
            Check.Throws<InvalidOperationException>(()=>missing.Probe(fixture.ResourcePath));
        using(var absent=new PvfResourceProvider(fixture.File,fixture.Profile+".absent"))
            Check.Throws<FileNotFoundException>(()=>absent.Probe(fixture.ResourcePath));
        File.WriteAllText(fixture.Profile,"{}");
        using(var invalid=new PvfResourceProvider(fixture.File,fixture.Profile))
            Check.Throws<KeyNotFoundException>(()=>invalid.Probe(fixture.ResourcePath));
        File.WriteAllBytes(fixture.Profile,new byte[65537]);
        using(var oversized=new PvfResourceProvider(fixture.File,fixture.Profile))
            Check.Throws<InvalidDataException>(()=>oversized.Probe(fixture.ResourcePath));
        Check.True(!typeof(PvfResourceProvider).Assembly.GetManifestResourceNames().Any(x=>x.Contains("Client100Profile",StringComparison.OrdinalIgnoreCase)));
        using var released=File.Open(fixture.File,FileMode.Open,FileAccess.ReadWrite,FileShare.None);Check.True(released.Length>0);
        return Task.CompletedTask;
    }
}
