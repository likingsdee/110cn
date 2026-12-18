using System.Security.Cryptography;

// This component is loaded after the launcher exits. Preparing its exact pinned
// image before DNF starts avoids a race between LoadLibrary and the first callback.
internal static class LocalBackgroundCompatibility
{
 internal const string RelativePath = "AntiCheatExpert/InGame/x64/ACE-PBC-Game64.dll";
 internal const string OriginalHash = "712A9CDB6C7F15385F131A66B6C20994EE0898020B59D500324A87DD1036E251";
 internal const string CompatibleHash = "7DA025E622F83A2646293C53FC211EDAE63A59C7A46BDE2FF332EFBA631FDD85";
 internal const int FileOffset = 0x184B9; // .text RVA 0x190B9, raw section offset -0xC00.
 private static readonly byte[] Original = Convert.FromHexString("E9A2D00300");
 private static readonly byte[] Compatible = Convert.FromHexString("C390909090");

 internal static string Verify(string client)
 {
  string path=Path.Combine(client,RelativePath);
  if(!File.Exists(path)) return "absent"; // Do not restore a component removed by the user.
  string hash=Hash(path);
  if(hash!=OriginalHash&&hash!=CompatibleHash)
   throw new IOException("后台组件版本不匹配，未修改文件："+path);
  return hash==CompatibleHash?"compatible":"original";
 }

 internal static void Prepare(string project,string client,Action<string> log)
 {
  string status=Verify(client),path=Path.Combine(client,RelativePath);
  if(status!="original") {log("LOCAL_BACKGROUND_CALLBACK "+status);return;}
  byte[] data=File.ReadAllBytes(path);
  if(Convert.ToHexString(SHA256.HashData(data))!=OriginalHash||
     !data.AsSpan(FileOffset,Original.Length).SequenceEqual(Original))
   throw new IOException("后台组件在校验期间发生变化，未修改文件。");
  // PBC+190B5 restores RSP before this tail jump to +56160. Its caller ignores
  // RAX. Skip only this state/report callback, which entered an invalid critical
  // section (PBC+122238, DebugInfo=0) in repeated native crashes. The wrapper's
  // preceding work and all game/socket callbacks are retained.
  Compatible.CopyTo(data,FileOffset);
  if(Convert.ToHexString(SHA256.HashData(data))!=CompatibleHash)
   throw new IOException("后台兼容文件校验失败。");
  string backup=Path.Combine(project,"runtime","backups","local-background",OriginalHash,"ACE-PBC-Game64.dll");
  Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
  if(File.Exists(backup)&&Hash(backup)!=OriginalHash)
   throw new IOException("已有后台组件备份校验失败，未覆盖备份："+backup);
  string temporary=path+"."+Guid.NewGuid().ToString("N")+".tmp";
  try {
   using(var output=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
    output.Write(data);output.Flush(flushToDisk:true);
   }
   if(Hash(path)!=OriginalHash)throw new IOException("后台组件在准备期间发生变化，未替换文件。");
   // Atomic replacement also preserves the original image on the first run.
   File.Replace(temporary,path,File.Exists(backup)?null:backup);
   if(Hash(path)!=CompatibleHash||Hash(backup)!=OriginalHash)
    throw new IOException("后台兼容文件或原始备份复核失败。");
   log("LOCAL_BACKGROUND_CALLBACK_DISABLED rva=190B9 bytes=5 backup="+backup);
  } finally {
   if(File.Exists(temporary))File.Delete(temporary);
  }
 }
 private static string Hash(string path) {
  using var stream=File.OpenRead(path);
  return Convert.ToHexString(SHA256.HashData(stream));
 }
}
