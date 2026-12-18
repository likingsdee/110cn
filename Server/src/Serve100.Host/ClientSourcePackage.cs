using System.Security.Cryptography;
using System.Text.Json;

namespace Serve100.Host;

public sealed record ClientLauncherValidation(bool Accepted,bool SourceBuild,string? ExpectedLauncherSha256,
    string? BuildId,string? SourceDigest,string? Error);

/// <summary>Verifies the selected, complete source build before accepting its paired launcher.</summary>
public static class ClientSourcePackage
{
    private static readonly string[] RequiredFiles=
    [
        "Launcher/DNF100Launcher.exe",
        "ResourceCompatibility/DNF100ResourceLauncher.exe",
        "ResourceCompatibility/DNF100ResourceLauncher.dll",
        "ResourceCompatibility/DNF100ResourceLauncher.deps.json",
        "ResourceCompatibility/DNF100ResourceLauncher.runtimeconfig.json"
    ];

    public static async Task<ClientLauncherValidation> ValidateLauncherAsync(string? clientRoot,string? launcher,CancellationToken token=default)
    {
        bool sourceBuild=false;
        try
        {
            if(string.IsNullOrWhiteSpace(launcher))throw new InvalidDataException("Gameplay:Launcher is required");
            launcher=Path.GetFullPath(launcher);
            string? pointer=string.IsNullOrWhiteSpace(clientRoot)?null:Path.Combine(Path.GetFullPath(clientRoot),"LocalTools","source-tools.local.json");
            if(pointer==null || !Exists(pointer))
            {
                string hash=await FingerprintAsync(launcher,null,token);
                bool accepted=hash==ClientLaunchPreparation.MatchingLauncherSha256;
                return new(accepted,false,ClientLaunchPreparation.MatchingLauncherSha256,null,null,
                    accepted?null:"Launcher does not match the legacy pin and no source build is selected");
            }
            sourceBuild=true;
            using var selection=await ReadJsonAsync(pointer,token);
            var selected=selection.RootElement;RequireObject(selected);
            string buildId=Text(selected,"BuildId");
            if(Number(selected,"Schema")!=1 || buildId.Length!=32 || buildId.Any(c=>c is not (>= '0' and <= '9') and not (>= 'a' and <= 'f')))
                throw new InvalidDataException("Invalid client source build selection");
            string package=Path.Combine(Path.GetDirectoryName(pointer)!,"SourceBuilds",buildId);
            string pairedLauncher=Path.Combine(package,"Launcher","DNF100Launcher.exe");
            if(!string.Equals(launcher,pairedLauncher,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Gameplay:Launcher must use the selected source build's paired launcher");
            string manifestPath=Path.Combine(package,"manifest.json");
            using var manifest=await ReadJsonAsync(manifestPath,token);
            var root=manifest.RootElement;RequireObject(root);
            string digest=Text(root,"SourceDigest"),delegateHash=Text(root,"DelegateLauncherSHA256");
            if(Number(root,"Schema")!=1 || Text(root,"Kind")!="DNF100ClientTools" || Text(root,"BuildId")!=buildId
                || !IsHash(digest) || !IsHash(delegateHash))
                throw new InvalidDataException("Invalid client source build manifest");
            var files=root.GetProperty("Files");
            if(files.ValueKind!=JsonValueKind.Array || files.GetArrayLength() is <5 or >64)
                throw new InvalidDataException("Client source build must contain 5 to 64 file entries");
            var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string? launcherHash=null;
            foreach(var row in files.EnumerateArray())
            {
                RequireObject(row);
                string relative=Text(row,"Path"),hash=Text(row,"SHA256");long bytes=Number(row,"Bytes");
                if(!SafeRelativePath(relative) || !names.Add(relative) || !IsHash(hash) || bytes<=0)
                    throw new InvalidDataException("Invalid or duplicate client source build file entry");
                string file=Path.Combine(package,relative.Replace('/',Path.DirectorySeparatorChar));
                RejectReparse(file);
                if(await FingerprintAsync(file,bytes,token)!=hash)
                    throw new InvalidDataException("Client source build file hash mismatch: "+relative);
                if(relative==RequiredFiles[0])launcherHash=hash;
            }
            if(RequiredFiles.Any(name=>!names.Contains(name)) || launcherHash!=delegateHash)
                throw new InvalidDataException("Client source build is incomplete or its delegate launcher pin differs");
            // Extra files (including a nested DLL directory) must not bypass the manifest.
            var actual=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(string directory in new[]{"Launcher","ResourceCompatibility"})
            {
                string path=Path.Combine(package,directory);RejectReparse(path);
                foreach(string file in Directory.EnumerateFileSystemEntries(path))
                {
                    RejectReparse(file);
                    if((File.GetAttributes(file)&FileAttributes.Directory)!=0)
                        throw new InvalidDataException("Client source build may contain only top-level files");
                    actual.Add(directory+"/"+Path.GetFileName(file));
                }
            }
            if(!actual.SetEquals(names))throw new InvalidDataException("Client source build contains unlisted or missing files");
            // The selection and manifest must still identify the same bytes after all file reads.
            using var afterSelection=await ReadJsonAsync(pointer,token);
            using var afterManifest=await ReadJsonAsync(manifestPath,token);
            if(afterSelection.RootElement.GetRawText()!=selected.GetRawText() || afterManifest.RootElement.GetRawText()!=root.GetRawText())
                throw new InvalidDataException("Client source build selection or manifest changed during verification");
            return new(true,true,delegateHash,buildId,digest,null);
        }
        catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or InvalidOperationException
            or ArgumentException or KeyNotFoundException or FormatException or OverflowException or CryptographicException)
        {
            return new(false,sourceBuild,null,null,null,ex.Message);
        }
    }

    private static bool Exists(string path)
    {
        try{_ = File.GetAttributes(path);return true;}
        catch(FileNotFoundException){return false;}
        catch(DirectoryNotFoundException){return false;}
    }
    private static void RejectReparse(string path)
    {
        for(string? current=Path.GetFullPath(path);current!=null;current=Path.GetDirectoryName(current))
            if((File.GetAttributes(current)&FileAttributes.ReparsePoint)!=0)
                throw new InvalidDataException("Reparse points are not allowed in client source build paths");
    }
    private static async Task<JsonDocument> ReadJsonAsync(string path,CancellationToken token)
    {
        RejectReparse(path);
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,8192,FileOptions.Asynchronous|FileOptions.SequentialScan);
        if(stream.Length is <=0 or >65536)throw new InvalidDataException("Client source build JSON exceeds its read budget or is empty");
        byte[] bytes=new byte[(int)stream.Length];await stream.ReadExactlyAsync(bytes,token);
        if(stream.Length!=bytes.Length)throw new InvalidDataException("Client source build JSON changed during read");
        return JsonDocument.Parse(bytes,new JsonDocumentOptions{MaxDepth=8});
    }
    private static async Task<string> FingerprintAsync(string path,long? expectedBytes,CancellationToken token)
    {
        var info=new FileInfo(path);long modified=info.LastWriteTimeUtc.Ticks;
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,128*1024,FileOptions.Asynchronous|FileOptions.SequentialScan);
        long bytes=stream.Length;
        if(bytes<=0 || expectedBytes!=null && bytes!=expectedBytes)
            throw new InvalidDataException("Client source build file size mismatch");
        string hash=Convert.ToHexString(await SHA256.HashDataAsync(stream,token));info.Refresh();
        if(info.Length!=bytes || info.LastWriteTimeUtc.Ticks!=modified)
            throw new InvalidDataException("Client launcher or source build file changed during read");
        return hash;
    }
    private static void RequireObject(JsonElement value)
    {
        if(value.ValueKind!=JsonValueKind.Object)throw new InvalidDataException("Client source build entry must be an object");
        var fields=new HashSet<string>(StringComparer.Ordinal);
        foreach(var property in value.EnumerateObject())
            if(!fields.Add(property.Name))throw new InvalidDataException("Duplicate client source build JSON property");
    }
    private static string Text(JsonElement value,string name)=>value.GetProperty(name).GetString() ?? "";
    private static long Number(JsonElement value,string name)=>value.GetProperty(name).GetInt64();
    private static bool IsHash(string hash)=>hash.Length==64 && hash.All(c=>c is >= '0' and <= '9' or >= 'A' and <= 'F');
    private static bool SafeRelativePath(string path)
    {
        string[] parts=path.Split('/');
        return parts.Length==2 && parts[0] is "Launcher" or "ResourceCompatibility" && parts[1].Length>0
            && !parts[1].EndsWith('.') && parts[1].All(c=>c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '_' or '-' or '.');
    }
}
