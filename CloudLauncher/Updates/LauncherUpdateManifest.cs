using System.IO;

namespace DNF100.Updates;

public sealed record LauncherUpdateManifest(int Schema,string Profile,string Version,long Size,string Sha256,string Architecture);

public static class LauncherUpdateRules
{
    public const string Profile="s9a1-100cn-v1";
    public const string Architecture="win-x64";
    public const int MaximumManifestBytes=16*1024;
    public const long MaximumFileBytes=256L*1024*1024;

    public static void Validate(LauncherUpdateManifest manifest,string expectedProfile=Profile)
    {
        if(manifest is null || manifest.Schema!=1 || manifest.Profile!=expectedProfile || manifest.Architecture!=Architecture ||
            manifest.Size is <=0 or >MaximumFileBytes || manifest.Sha256 is not {Length:64} ||
            manifest.Sha256.Any(c=>!char.IsAsciiHexDigit(c)))
            throw new InvalidDataException("登录器更新清单的版本、架构、大小或摘要无效。");
        _=ParseVersion(manifest.Version);
    }

    public static Version ParseVersion(string value)
    {
        if(string.IsNullOrEmpty(value) || value.Length>32 || !Version.TryParse(value,out var parsed) ||
            parsed.Build<0 || parsed.Revision!=-1 || parsed.ToString(3)!=value)
            throw new InvalidDataException("登录器版本必须是无前导零的三段数字，例如 0.1.10。");
        return parsed;
    }
}
