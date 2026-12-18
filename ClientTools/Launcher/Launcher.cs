using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using static Native;

internal static partial class Program
{
 static string Client="", Project="", LogPath="";
 static string? NativePartyServerReadyFile;
 static bool LocalGmCommands,NativePartyNotices,NativeTownProfile140;
 static bool UnwrappedPvf, ServerVerified, CompanionEnabled;
 static string? CloudVerificationPipe,CloudVerificationNonce;
 static bool CloudDirectEnabled;
 static string CloudDirectAddress="";
 static DirectCloudConfiguration? DirectConfiguration;
 static bool ResourcePathsExternal=ResourcePathOwnership.DefaultExternallyManaged;
 static long DiagnosticStartedTicks;
 static string Arguments="99?127.0.0.1?7001?0?de509f65e9ccaae621cb7278fc2b8e6c?01?1?0?0?0?0?1?9n2b1c8r3w7y?0?0?19847";
 static readonly Stopwatch Clock=Stopwatch.StartNew();
 static readonly (int Rva,string Expected,string Stub)[] Sites={
  (0x2F9A9D5,"E8E68A6300",Stubs.Login),(0x2F9A9EA,"E8C17B6300",Stubs.Text),
  (0x2F9A9F9,"E8727C6300",Stubs.Crypto),(0x2F9AA09,"E812826300",Stubs.FetchTail),(0x2F9AB95,"E866826300",Stubs.Tail)};
 static readonly (int Rva,int OriginalTarget,int StubIndex)[] GameCalls={
  (0x3A41EF7,0x4EFC410,0), // game body decode
  (0x4FB1FDF,0x4EFC4F0,1), // game body encode
  (0x4FB0D44,0x3A41C50,2),(0x4FB0E28,0x3A41C50,2),(0x4FB0F94,0x3A41C50,2),
  (0x338CAED,0x5078CA0,3), // server select-ack town:u8 -> native zero-extended int
  (0x374F2E8,0x5078CC0,4),(0x374DAE7,0x5078CC0,5),
  (0x374A40E,0x4FB40F0,6),(0x3A41CCB,0x4FD0F70,7),
  (0x4FB1D9F,0x4FD15D0,8)}; // native outgoing body -> local plaintext codec
 static readonly object LogGate=new();
 // One MiB is reserved for this independent executable in the 100 MiB runtime budget.
 static void Log(string value){
  if(LogPath.Length==0)return;
  var record=new UTF8Encoding(false,true).GetBytes($"{DateTime.Now:O} {value}{Environment.NewLine}");
  const long limit=1024*1024;
  if(record.LongLength>limit)throw new IOException("Launcher log record exceeds its one MiB quota");
  lock(LogGate){using var output=new FileStream(LogPath,FileMode.OpenOrCreate,FileAccess.Write,FileShare.ReadWrite);
   if(output.Length>limit-record.LongLength)output.SetLength(0);
   output.Position=output.Length;output.Write(record);output.Flush();}
 }
 static int Main(string[] args)
 {
  if(args.Length==2 && args[0]=="--check-native-party-config")return NativePartyNoticeCompatibility.CheckProject(args[1]);
  if(args.Length==1 && args[0]=="--self-test-cloud-bootstrap")return CloudDirectBootstrap.SelfTest();
  if(args.Length==1 && args[0]=="--self-test-cloud-callsites")return CloudDirectCallsites.SelfTest();
  if(args.Length==1 && args[0]=="--self-test-cloud-startup")return CloudStartupVerification.SelfTest();
  if(args.Length==1 && args[0]=="--self-test-cloud-native-fields")return CloudNativeFields.SelfTest();
  if(args.Length==1 && args[0]=="--self-test-cloud-startup-gate")return CloudDirectStartupGate.SelfTest();
  if(args.Length==1 && args[0]=="--self-test-cloud-startup-imports")return CloudDirectStartupImports.SelfTest();
  if(args.Length==1 && args[0]=="--self-test-cloud-startup-sockets")return DirectStartupSocketSelfTest();
  if(args.Length==1 && args[0]=="--self-test-local-telemetry")return LocalTelemetrySelfTests.Run();
  if(args.Length==1 && args[0]=="--self-test-monster-death-visibility")return MonsterDeathVisibilitySelfTests.Run();
  if(args.Length==1 && args[0]=="--self-test-quest-dungeon-completion")return QuestDungeonCompletionSelfTests.Run();
  if(args.Length==1 && args[0]=="--self-test-client-scope")return ClientLaunchScopeSelfTests.Run();
  if(args.Length==1 && args[0]=="--self-test-helper-filter")return HelperFilterSelfTests.Run();
  if(args.Length==1 && args[0]=="--self-test-create-process")return CreateProcessHookSelfTests.Run();
  if(args.Length==1 && args[0]=="--self-test-video-path")return VideoAbsolutePathSelfTests.Run();
  if(args.Length==1 && args[0]=="--self-test-party-vitals")return PartyVitalsSelfTests.Run();
  if(args.Length==1 && args[0]=="--self-test-oculus-movie")return OculusMovieSettlementSelfTests.Run();
  if(args.Length==1 && args[0]=="--self-test-oculus-exit")return OculusExitCompatibility.SelfTest();
  if(args.Length==1 && args[0]=="--self-test-native-party-notices")return NativePartyNoticeCompatibility.SelfTest();
  if(args.Length==1 && args[0]=="--self-test-native-oculus-map")return NativeOculusMapCompatibility.SelfTest();
  if(args.Length==1 && args[0]=="--self-test-native-oculus-rescue")return NativeOculusRescueCompatibility.SelfTest();
  if(args.Length==1 && args[0]=="--self-test-chat-paste")return ChatPasteSelfTests.Run();
  if(args.Length==1 && args[0]=="--self-test-scene-layout")return SceneCompatLayoutSelfTests.Run();
  if(args.Length==1 && args[0]=="--self-test-item-raw")return ItemRawSelfTests.Run();
  if(args.Length==1 && args[0]=="--self-test-chat-enter")return ChatEnterSelfTests.Run();
  if(args.Length==1 && args[0]=="--self-test-slash-priority")return SlashPrioritySelfTests.Run();
  var owned=new Dictionary<int,Target>();bool complete=false;bool check=args.Contains("--check")||args.Contains("--check-fast"), profile=args.Contains("--profile-startup");
  using var mutex=new Mutex(false,@"Local\DNF100LocalLauncher_97925648");bool locked=false;
  try{
   try{locked=mutex.WaitOne(0);}catch(AbandonedMutexException){locked=true;}
   if(!locked)return 0;
   string? explicitRoot=null, requestedClient=null;
   bool selectClient=args.Contains("--select-client"), configureOnly=args.Contains("--configure");
   CompanionEnabled=args.Contains("--companion") || string.Equals(Environment.GetEnvironmentVariable("SERVE100_NATIVE_COMPANION"),"1",StringComparison.Ordinal);
   string? imageLoadEnvironment=Environment.GetEnvironmentVariable("SERVE100_IMAGE_LOAD_PROBE_REQUEST");
   if(!string.IsNullOrWhiteSpace(imageLoadEnvironment))ImageLoadProbeRequest=Path.GetFullPath(imageLoadEnvironment);
   for(int i=0;i<args.Length;i++){
    if(args[i] is "--check" or "--check-fast" or "--profile-startup" or "--companion" or "--select-client" or "--configure")continue;
    if(ResourcePathOwnership.TryConsumeArgument(args[i],ref ResourcePathsExternal))continue;
    if(args[i]=="--client"&&i+1<args.Length){requestedClient=args[++i];continue;}
    if(args[i]=="--server-verified"){ServerVerified=true;continue;}
    if(args[i]=="--cloud-verified"&&i+1<args.Length){CloudVerificationPipe=args[++i];ServerVerified=true;continue;}
    if(args[i]=="--cloud-nonce"&&i+1<args.Length){CloudVerificationNonce=args[++i];continue;}
    if(args[i]=="--project"&&i+1<args.Length){explicitRoot=args[++i];continue;}
    if(args[i]=="--diagnostic-start"&&i+1<args.Length&&long.TryParse(args[++i],out long ticks)&&ticks>0&&ticks<=DateTime.MaxValue.Ticks){DiagnosticStartedTicks=ticks;continue;}
    if(args[i]=="--formula-probe-request"&&i+1<args.Length){FormulaProbeRequest=Path.GetFullPath(args[++i]);continue;}
    if((args[i] is "--image-load-probe-request" or "--image-load-probe") && i+1<args.Length){ImageLoadProbeRequest=Path.GetFullPath(args[++i]);continue;}
    throw new Exception("不支持的启动参数："+args[i]);
   }
   if((CloudVerificationPipe is null)!=(CloudVerificationNonce is null))throw new Exception("云服就绪交接需要完整的命名管道和随机校验参数。");
   Project=FindProject(explicitRoot);
   Directory.CreateDirectory(Path.Combine(Project,"runtime","logs"));
   LogPath=Path.Combine(Project,"runtime","logs","client-launcher-latest.log");
   File.WriteAllText(LogPath,"");Log("DNF100 97.9 MB local launcher started");
   if(ResourcePathsExternal)Log("RESOURCE_PATHS_EXTERNAL; resource tool owns NPK, Music and Sound installation and final resource readiness; launcher does not install NPK/Music paths");
   if(!check && (!ServerVerified || selectClient || requestedClient!=null || !File.Exists(Path.Combine(Project,"runtime","config","instance.json"))))
    InitializeConfiguration(selectClient,requestedClient);
   LoadConfiguration();
   if(configureOnly){complete=true;return 0;}
   ClientFileVerification.Verify(Project,Client,args.Contains("--check"),Log);
   Log("LOCAL_BACKGROUND_CALLBACK_CHECK "+LocalBackgroundCompatibility.Verify(Client));
   foreach(string name in new[]{"Script.pvf","dstr.dat","D3DX9_43.dll"})if(!File.Exists(Path.Combine(Client,name)))throw new Exception("缺少客户端文件："+name);
   UnwrappedPvf=PvfCompatibility.IsUnwrapped(Path.Combine(Client,"Script.pvf"));
   Log("PVF mode: "+(UnwrappedPvf?"unwrapped client100_nkpi":"original wrapped PVF"));
   if(!File.Exists(Path.Combine(Client,"sk.dat")))throw new Exception("请保留客户端原配 sk.dat，客户端初始化仍需要该文件。");
   if(check){Log("CHECK OK: configuration and pinned client files; no client launched");complete=true;return 0;}
   foreach(var process in Process.GetProcessesByName("DNF")){
    using(process){
     string? image=ClientLaunchScope.ReadImagePath(process.Id);
     if(!ClientLaunchScope.Matches(image,Client)){Log($"UNRELATED_DNF_IGNORED pid={process.Id} image={image??"unavailable"}");continue;}
     if(!process.HasExited){Log($"CURRENT_CLIENT_RUNNING pid={process.Id} image={image}; no duplicate launch");complete=true;return 0;}
    }
   }
   if(!new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator))throw new Exception("请以管理员身份运行启动器。");
   EnsureServer();Process.EnterDebugMode();
   var start=new ProcessStartInfo(Path.Combine(Client,"DNF.exe"),Arguments){UseShellExecute=false,WorkingDirectory=Client};
   start.Environment["AMIOKWSDOLN16HCHF9YWS530KM5D78QA"]="06B07E94";
   var root=Process.Start(start)??throw new Exception("客户端启动失败。");
   owned.Add(root.Id,new Target(root));Log($"Launched bootstrap PID={root.Id}");
   DateTime created=DateTime.UtcNow;
   double? diagnosticMs=DiagnosticStartedTicks>0?(created-new DateTime(DiagnosticStartedTicks,DateTimeKind.Utc)).TotalMilliseconds:null;
   Log($"STARTUP_STAGE dnf-created launcher_ms={Clock.ElapsedMilliseconds} diagnostic_ms={diagnosticMs:F0} uptime_ms={Environment.TickCount64}");
   File.WriteAllText(Path.Combine(Project,"runtime","logs","client-launch-timing.json"),JsonSerializer.Serialize(new {
    Pid=root.Id,Project,Client,CreatedUtc=created,DiagnosticStartedTicks,LauncherElapsedMs=Clock.ElapsedMilliseconds,DiagnosticElapsedMs=diagnosticMs,SystemUptimeMs=Environment.TickCount64
   }));
   long deadline=Clock.ElapsedMilliseconds+ClientStartupTimeouts.NativeInstallationMs,nextEnumerate=0;
   while(Clock.ElapsedMilliseconds<deadline){
    if(Clock.ElapsedMilliseconds>=nextEnumerate){
     foreach(var process in Process.GetProcessesByName("DNF")){
      if(owned.ContainsKey(process.Id)){process.Dispose();continue;}
      if(owned.ContainsKey(Parent(process.Id))&&string.Equals(process.MainModule?.FileName,Path.Combine(Client,"DNF.exe"),StringComparison.OrdinalIgnoreCase)){
       owned.Add(process.Id,new Target(process));Log($"Client child PID={process.Id}");
       // Do not attach a user-mode debugger to the protected game process.
       // ACE treats the debug object as tampering and exits before the game
       // reaches the login window. The normal short polling monitor below
       // remains the compatible fallback for the late PBC module load.
       InstallLocalBackgroundNotification(owned[process.Id]);
       double? childMs=DiagnosticStartedTicks>0?(process.StartTime.ToUniversalTime()-new DateTime(DiagnosticStartedTicks,DateTimeKind.Utc)).TotalMilliseconds:null;
       Log($"STARTUP_STAGE game-child-created pid={process.Id} diagnostic_ms={childMs:F0} launcher_ms={Clock.ElapsedMilliseconds}");
      }else process.Dispose();
     }
     nextEnumerate=Clock.ElapsedMilliseconds+75;
    }
    foreach(var target in owned.Values){
     target.Process.Refresh();if(target.Process.HasExited)continue;
     if(target.Base==0){try{target.Base=target.Process.MainModule!.BaseAddress.ToInt64();}catch{continue;}}
     ResourcePathOwnership.TryInstall(ResourcePathsExternal,target,TryPatchNpkAbsolutePath,TryPatchMusicAbsolutePath);
     TryPatchVideoAbsolutePath(target);
     CheckNativeOculusMovie(target);
     CheckNativePartyVitals(target);
     TryInstallImageLoadObserver(target);
     PollImageLoadObserver(target);
     TryPatchLocalBackgroundFromNotification(target);
     TryPatchLocalBackground(target);
     TryPatchInvalidParameterHandler(target);
     if(!target.HelperHook)TryHelper(target);
     if(!target.StartupBuffered&&Read(target.Handle,target.Base+StartupStub.Site,5)?.SequenceEqual(RelativeCall(StartupStub.Site,StartupStub.Original))==true)PatchStartupReads(target);
     if(UnwrappedPvf&&!target.PvfRaw&&Read(target.Handle,target.Base+PvfCompatibility.OuterDecryptCall,5)?.SequenceEqual(RelativeCall(PvfCompatibility.OuterDecryptCall,PvfCompatibility.OuterDecryptTarget))==true){
      Suspend(target);try{
       long at=target.Base+PvfCompatibility.OuterDecryptCall;
       if(Read(target.Handle,at,5)?.SequenceEqual(RelativeCall(PvfCompatibility.OuterDecryptCall,PvfCompatibility.OuterDecryptTarget))!=true)throw new Exception("PVF 读取入口版本不匹配。");
       WriteCode(target.Handle,at,Convert.FromHexString("B001909090"));target.PvfRaw=true;Log("Unwrapped PVF enabled: outer AES regions skipped; native NKPI parser retained");
      }finally{Resume(target);}
     }
     if(!target.Tcls&&Read(target.Handle,target.Base+Sites[0].Rva,5)?.SequenceEqual(Convert.FromHexString(Sites[0].Expected))==true){
      if(DirectConfiguration is null||TryInstallDirectStartupGates(target))PatchTcls(target);
     }
     if(target.Tcls&&!target.GameCodec&&GameCalls.All(site=>Read(target.Handle,target.Base+site.Rva,5)?.SequenceEqual(RelativeCall(site.Rva,site.OriginalTarget))==true)&&Read(target.Handle,target.Base+0x3A41E4F,5)?.SequenceEqual(Convert.FromHexString("E85C47EE00"))==true)PatchGameCodec(target);
     if(target.GameCodec&&!target.AttackPanel)TryPatchAttackPanel(target);
     if(target.GameCodec&&!target.SceneCompat&&Clock.ElapsedMilliseconds>=target.ItemRawReadiness.NextPoll&&SceneCompatSites.Values.All(site=>Read(target.Handle,target.Base+site.Rva,5)?.SequenceEqual(Convert.FromHexString(site.Expected))==true))PatchSceneCompat(target,deadline);
     if(target.GameCodec)TryInstallFormulaProbe(target);
     if(target.FormulaProbeContext!=0)TryInstallDamageObserver(target);
     if(target.FormulaProbeContext!=0)TryInstallChainObserver(target);
     PollFormulaProbe(target);
     PollDamageObserver(target);
     PollChainObserver(target);
     if(target.SceneCompat&&!target.QuestNavigation)TryPatchQuestNavigation(target);
     if(target.SceneCompat)TryPatchChatPaste(target);
     if(target.SceneCompat)TryPatchChatEnter(target);
     if(target.SceneCompat)TryPatchSlashPriority(target);
     if(target.SceneCompat&&!target.QuestDungeonCompletion)TryPatchQuestDungeonCompletion(target);
     if(LocalGmCommands&&target.GameCodec&&target.SceneCompat&&!target.Seen.Contains("LOCAL_GM_TEXT_V1_READY"))TryPatchLocalGm(target);
     if(target.SceneCompat&&!target.DungeonVisibility)TryPatchDungeonVisibility(target);
     if(target.SceneCompat&&!target.MonsterDeathVisibility)TryPatchMonsterDeathVisibility(target);
     if(target.GameCodec && target.SceneCompat && !target.CompanionChecked){
      if(!CompanionEnabled){
       target.CompanionChecked=true;
       Log("COMPANION_READER_DISABLED; pass --companion or set SERVE100_NATIVE_COMPANION=1 to opt in");
      }else{
       try{InstallCompanionReader(target);}
       catch(Exception error){
        // Companion projection is an optional native capability. A blocked
        // remote DLL load must not terminate an otherwise healthy client.
        target.CompanionChecked=true;
        Log("COMPANION_READER_UNAVAILABLE "+error.Message);
       }
      }
     }
     if(target.Tcls&&!target.Channel&&Read(target.Handle,target.Base+0x331D3C2,6)?.SequenceEqual(Convert.FromHexString("41B820000000"))==true){Suspend(target);try{WriteCode(target.Handle,target.Base+0x331D3C2,Convert.FromHexString("41B810000000"));target.Channel=true;Log("Channel IPv4 field width corrected");}finally{Resume(target);}}
     // This exact client excludes 127.0.0.1 before checking channel eligibility.
     // Keep the normal capacity, group and connection checks intact.
     if(target.Tcls&&!target.LocalChannels&&Read(target.Handle,target.Base+0x362A6DF,6)?.SequenceEqual(Convert.FromHexString("0F85EB010000"))==true){Suspend(target);try{WriteCode(target.Handle,target.Base+0x362A6DF,Convert.FromHexString("909090909090"));target.LocalChannels=true;Log("Loopback channel selection enabled");}finally{Resume(target);}}
     if(DirectConfiguration is not null&&!target.DirectTlsReady&&target.DirectGatePage!=0&&target.Tcls&&target.GameCodec&&target.Channel&&target.LocalChannels)InstallDirectTransport(target);
     if(ResourcePathOwnership.IsReady(ResourcePathsExternal,target.NpkAbsolutePath,target.MusicAbsolutePath)&&target.VideoAbsolutePath&&OculusMovieReady(target)&&PartyVitalsReady(target)&&(DirectConfiguration is null||target.DirectTlsReady)&&target.StartupBuffered&&target.Tcls&&target.HelperHook&&target.Channel&&target.LocalChannels&&target.GameCodec&&target.AttackPanel&&target.SceneCompat&&(!LocalGmCommands||target.Seen.Contains("LOCAL_GM_TEXT_V1_READY"))&&target.Seen.Contains("CHAT_PASTE_ENABLED")&&target.Seen.Contains("CHAT_ENTER_RELEASE_GUARD")&&target.QuestNavigation&&target.QuestDungeonCompletion&&target.DungeonVisibility&&target.MonsterDeathVisibility&&target.CompanionChecked&&(!UnwrappedPvf||target.PvfRaw)&&target.Process.MainWindowHandle!=IntPtr.Zero){
      PublishResourceHandoff(target);
      Log(ResourcePathsExternal
       ? $"LAUNCHER_STARTUP_PATCHES_APPLIED PID={target.Process.Id}; game window open; resource path installation and readiness remain owned by resource tool"
       : $"STARTUP PATCHES APPLIED PID={target.Process.Id}; game window open; login continues in client");
      complete=true; // Observation failure must never terminate a working client.
      try{StartupObserver.Observe(Project,target.Process,target.Handle,target.Base,profile,Log);}catch(Exception e){Log("STARTUP_OBSERVER_FAILED "+e.Message);}
      MonitorLocalBackground(target);
      return 0;
     }
    }
    if(owned.Values.All(target=>target.Process.HasExited))throw new Exception("客户端在完成启动前退出，请查看启动日志。");
    Thread.Sleep(2);
   }
   foreach(var target in owned.Values) if(!target.Process.HasExited&&ResourcePathOwnership.IsReady(ResourcePathsExternal,target.NpkAbsolutePath,target.MusicAbsolutePath)&&target.VideoAbsolutePath&&OculusMovieReady(target)&&PartyVitalsReady(target)&&target.Process.MainWindowHandle!=IntPtr.Zero&&(DirectConfiguration is null||target.DirectTlsReady)&&target.StartupBuffered&&target.Tcls&&target.HelperHook&&target.Channel&&target.LocalChannels&&target.GameCodec&&target.AttackPanel&&target.SceneCompat&&(!LocalGmCommands||target.Seen.Contains("LOCAL_GM_TEXT_V1_READY"))&&target.Seen.Contains("CHAT_PASTE_ENABLED")&&target.Seen.Contains("CHAT_ENTER_RELEASE_GUARD")&&target.QuestNavigation&&target.QuestDungeonCompletion&&target.DungeonVisibility&&target.MonsterDeathVisibility&&(!UnwrappedPvf||target.PvfRaw)){
    PublishResourceHandoff(target);
    complete=true;Log(ResourcePathsExternal
     ? "LAUNCHER_STARTUP_READY; resource path installation and readiness remain owned by resource tool; companion runtime signatures still unverified; native companion unavailable"
     : "CLIENT_STARTUP_READY; companion runtime signatures still unverified; native companion unavailable");return 0;
   }
   throw new Exception("客户端启动超时，未能完成全部兼容修改。");
  }catch(Exception error){Log("ERROR "+error);if(!check)MessageBox(IntPtr.Zero,error.Message+(LogPath.Length==0?"":"\n\n日志："+LogPath),"DNF 本地启动器",0x10);return 1;}
  finally{
   foreach(var target in owned.Values){
    try{
     if(target.Process.HasExited)FinishImageLoadObserverOnExit(target);
     else if(target.ImageLoadObservers.Count>0&&!target.ImageLoadObserverFinished)DisableImageLoadObserver(target,"launcher ownership ending before TTL","PARTIAL");
    }catch(Exception error){Log("IMAGE_LOAD_OBSERVER_FINALIZE_FAILED "+error.Message);}
    try{if(!complete&&!target.Process.HasExited)target.Process.Kill();}catch{}CloseHandle(target.Handle);target.Process.Dispose();
   }
   if(locked)mutex.ReleaseMutex();
  }
 }
 static void PublishResourceHandoff(Target target){
  if(!ResourcePathsExternal)return;
  using var launcher=Process.GetCurrentProcess();
  LauncherStartupReadiness.Publish(Project,new(1,launcher.Id,launcher.StartTime.ToUniversalTime().ToFileTimeUtc(),
   target.Process.Id,target.Process.StartTime.ToUniversalTime().ToFileTimeUtc(),Path.Combine(Client,"DNF.exe")));
 }
 static string FindProject(string? explicitRoot){
  bool IsProject(string root)=>File.Exists(Path.Combine(root,"runtime","config","instance.json")) || File.Exists(Path.Combine(root,"Config","instance.example.json"));
  if(explicitRoot!=null){string root=Path.GetFullPath(explicitRoot);if(IsProject(root))return root;throw new Exception("指定目录不是 Serve100 目录。");}
  foreach(string start in new[]{Path.GetDirectoryName(Environment.ProcessPath)!,Environment.CurrentDirectory})for(var dir=new DirectoryInfo(start);dir!=null;dir=dir.Parent)if(IsProject(dir.FullName))return dir.FullName;
  throw new Exception("请将 DNF100Launcher.exe 放在 Serve100 根目录。");
 }
 static void InitializeConfiguration(bool selectClient,string? client){
  string script=Path.Combine(Project,"Tool","Initialize-Instance.ps1");
  if(!File.Exists(script))throw new Exception("缺少实例初始化工具，请使用完整的 Serve100 目录。");
  var start=new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"System32","WindowsPowerShell","v1.0","powershell.exe")){
   WorkingDirectory=Project,UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
  foreach(string argument in new[]{"-NoProfile","-STA","-ExecutionPolicy","Bypass","-File",script,"-Root",Project})start.ArgumentList.Add(argument);
  if(selectClient)start.ArgumentList.Add("-ChooseClient");
  if(client!=null){start.ArgumentList.Add("-ClientDirectory");start.ArgumentList.Add(client);}
  using var process=Process.Start(start)??throw new Exception("无法打开客户端配置工具。");
  var output=process.StandardOutput.ReadToEndAsync();var errors=process.StandardError.ReadToEndAsync();
  process.WaitForExit();Log(output.GetAwaiter().GetResult());string error=errors.GetAwaiter().GetResult();Log(error);
  if(process.ExitCode!=0)throw new Exception("客户端配置或资源准备失败。"+(string.IsNullOrWhiteSpace(error)?"": "\n"+error));
 }
 static void LoadConfiguration(){
  using var document=JsonDocument.Parse(File.ReadAllText(Path.Combine(Project,"runtime","config","instance.json")));
  var root=document.RootElement;var server=root.GetProperty("server");var protocol=root.GetProperty("protocol");var client=root.GetProperty("client");
  Client=Path.GetFullPath(client.GetProperty("directory").GetString()??"",Project);
  LocalGmCommands=client.TryGetProperty("localGmCommands",out var gm)&&gm.ValueKind==JsonValueKind.True;
  NativePartyNotices=NativePartyNoticeCompatibility.ReadConfigured(client);
  NativeTownProfile140=NativePartyNoticeCompatibility.ReadTownProfileConfigured(client);
  NativePartyServerReadyFile=NativePartyNoticeCompatibility.ReadServerReadyFile(client,Project,Client);
  if(!Directory.Exists(Client))throw new Exception("客户端目录不存在："+Client);
  CloudDirectEnabled=client.TryGetProperty("cloudDirect",out var direct)&&direct.ValueKind==JsonValueKind.True;
  CloudDirectAddress=server.GetProperty("advertiseIp").GetString()??"";
  string channel=server.GetProperty("channelListen").GetString()??"";
  if(CloudDirectEnabled){
   if(CloudVerificationPipe is null||!DirectCloudConfiguration.ValidAddress(CloudDirectAddress)||channel!=CloudDirectAddress+":7001")
    throw new InvalidDataException("云服直连配置必须与已认证登录器交接配套。");
   var fields=Arguments.Split('?');fields[1]=CloudDirectAddress;Arguments=string.Join('?',fields);
  }else if(channel!="127.0.0.1:7001"||CloudDirectAddress!="127.0.0.1")throw new InvalidDataException("本地模式仅接受127.0.0.1:7001。");
  if(client.GetProperty("initialGamePort").GetInt32()!=0||protocol.GetProperty("gameOuterToken").GetString()!="de509f65e9ccaae621cb7278fc2b8e6c")throw new Exception("此启动器需要匹配的原生初始化配置。");
  if(!protocol.TryGetProperty("showBootstrapChannel",out var visible)||!visible.GetBoolean())throw new Exception("请在实例配置中启用 protocol.showBootstrapChannel。");
  if(protocol.GetProperty("gameUpperHeader").GetString()!="server16"||protocol.GetProperty("gameUpperBodyCodec").GetString()!="plaintext"||protocol.GetProperty("gameUpperClientBodyCodec").GetString()!="plaintext")throw new Exception("此客户端需要 server16 包头和双向 plaintext 本地协议配置。");
  Log("Client directory: "+Client);
 }
 static void EnsureServer(){
  if(CloudVerificationPipe is not null){
   DirectConfiguration=CloudStartupVerification.Verify(CloudVerificationPipe,CloudVerificationNonce!,NativePartyNotices,NativeTownProfile140);
   if(!CloudDirectEnabled||DirectConfiguration.Address!=CloudDirectAddress)throw new InvalidDataException("云服直连地址与认证交接不一致。");
   Log("CLOUD_DIRECT_PROFILE_VERIFIED; game process owns authenticated TLS connections; desktop may exit after startup");
   return;
  }
  // Diagnostics already starts and verifies this owned server. A cheap status
  // probe avoids hashing the same PVF again after SERVER_READY. The verified
  // diagnostic path already has a live process identity and ready marker; a
  // second controller process only adds startup latency and can race the
  // first client connection, so trust that handoff and let the game socket
  // be the final readiness check.
  if(ServerVerified)Log("Serve100 startup handoff already verified; skipped duplicate status probe");
  else if(RunServerController("startup-check --fast --start")!=0)throw new Exception("服务端未能就绪，请查看启动日志。");
  NativePartyNoticeCompatibility.ValidateReadyFile(Project,NativePartyNotices,NativePartyServerReadyFile,NativeTownProfile140);
 }
 static int RunServerController(string command){
  var start=new ProcessStartInfo(Path.Combine(Project,"runtime","bin","Serve100.exe"),command){WorkingDirectory=Project,UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
  using var process=Process.Start(start)??throw new Exception("无法启动服务端控制器。");
  var output=process.StandardOutput.ReadToEndAsync();var errors=process.StandardError.ReadToEndAsync();
  // A cold Serve100 start can spend roughly 90 seconds loading and validating
  // the PVF before it reports ready. Keep the launcher alive through that
  // first start while retaining a bounded failure path.
  if(!process.WaitForExit(180000))throw new Exception("等待服务端就绪超时。");
  string response=output.GetAwaiter().GetResult();Log(response);Log(errors.GetAwaiter().GetResult());
  return process.ExitCode==0 && (command!="status" || response.TrimEnd().EndsWith(" ready",StringComparison.Ordinal))?0:1;
 }
 static int Parent(int pid){var handle=OpenProcess(0x1000,false,pid);if(handle==IntPtr.Zero)return 0;try{var bytes=new byte[48];return NtQueryInformationProcess(handle,0,bytes,48,out _)==0?(int)BitConverter.ToInt64(bytes,40):0;}finally{CloseHandle(handle);}}
 static byte[] RelativeCall(long from,long to){var bytes=new byte[]{0xE8,0,0,0,0};BitConverter.GetBytes(checked((int)(to-from-5))).CopyTo(bytes,1);return bytes;}
 static void PatchStartupReads(Target target){
  Suspend(target);
  try{
   long at=target.Base+StartupStub.Site;
   if(Read(target.Handle,at,5)?.SequenceEqual(RelativeCall(StartupStub.Site,StartupStub.Original))!=true ||
      Read(target.Handle,target.Base+StartupStub.Original,14)?.SequenceEqual(Convert.FromHexString("48895C241048896C241856574156"))!=true)
       throw new Exception("资源索引校验入口版本不匹配。");
   byte[] code=Bind(Convert.FromHexString(StartupStub.Code),0x1111111111111111,target.Base);long block=0;
   for(long near=target.Base+0x1B000000;near<target.Base+0x70000000;near+=0x10000){block=VirtualAllocEx(target.Handle,(IntPtr)near,(nuint)code.Length,0x3000,0x04).ToInt64();if(block!=0)break;}
   if(block==0)throw new Win32Exception();
   Write(target.Handle,block,code);Protect(target.Handle,block,code.Length,0x20);
   if(!FlushInstructionCache(target.Handle,(IntPtr)block,(nuint)code.Length))throw new Win32Exception();
   WriteCode(target.Handle,at,RelativeCall(at,block));target.StartupBuffered=true;
   Log("NPK index verification buffered: 17->1020 byte reads, original SHA256 range and comparison retained");
  }finally{Resume(target);}
 }
 static void PatchGameCodec(Target target){
  Suspend(target);var changed=new List<(long At,byte[] Old)>();bool resume=true;
  try{
   if(!IsLocalTelemetryIdle(target)){if(target.Seen.Add("LOCAL_TELEMETRY_WAIT"))Log("LOCAL_TELEMETRY_WAIT: an existing1928 frame is active; codec installation deferred");return;}
   LocalTelemetrySuppression.Validate(rva=>Read(target.Handle,target.Base+rva,5));
   foreach(var site in GameCalls)if(Read(target.Handle,target.Base+site.Rva,5)?.SequenceEqual(RelativeCall(site.Rva,site.OriginalTarget))!=true)throw new Exception("游戏协议入口版本不匹配。");
   long notice=target.Base+0x3A41E4F;var noticeOriginal=Convert.FromHexString("E85C47EE00");
   if(Read(target.Handle,notice,5)?.SequenceEqual(noticeOriginal)!=true)throw new Exception("频道通知入口版本不匹配。");
   (string Code,int Target)[] sources={(Stubs.CipherDecode,0x4FAF960),(Stubs.CipherEncode,0x4FAF960),(Stubs.NameResponse,0x3A41C50),(Stubs.TownByte,0x5078B10),(NativeTownProfile140?Stubs.SceneRaw140:Stubs.SceneRaw71,0x5078CC0),(Stubs.ActorRaw16,0x5078CC0),(Stubs.Experience32,0x5078CA0),(Stubs.RouteResult,0x4FD0F70),(Stubs.LocalOutgoingRoute,0)};var blocks=new long[sources.Length];
   for(int i=0;i<sources.Length;i++){
    var code=Bind(Convert.FromHexString(sources[i].Code),0x1111111111111111,target.Base+sources[i].Target);
    for(long at=target.Base+0x15000000;at<target.Base+0x70000000;at+=0x10000){blocks[i]=VirtualAllocEx(target.Handle,(IntPtr)at,(nuint)code.Length,0x3000,0x04).ToInt64();if(blocks[i]!=0)break;}
    if(blocks[i]==0)throw new Win32Exception();Write(target.Handle,blocks[i],code);Protect(target.Handle,blocks[i],code.Length,0x40);
   }
   foreach(var site in GameCalls){long at=target.Base+site.Rva;changed.Add((at,RelativeCall(site.Rva,site.OriginalTarget)));WriteCode(target.Handle,at,RelativeCall(at,blocks[site.StubIndex]));}
   changed.Add((notice,noticeOriginal));WriteCode(target.Handle,notice,Convert.FromHexString("9090909090"));
   foreach(var site in LocalTelemetrySuppression.Sites){
    long at=target.Base+site.Rva;var original=Convert.FromHexString(site.Original);var replacement=Convert.FromHexString(site.Replacement);
    changed.Add((at,original));WriteCode(target.Handle,at,replacement);
    if(Read(target.Handle,at,5)?.SequenceEqual(replacement)!=true)throw new IOException("后台上报抑制补丁写入复验失败。");
   }
   Log("LOCAL_TELEMETRY_1928_SUPPRESSED: queue items drained and freed; no frame begun;1715 heartbeat and other opcodes preserved");
   target.GameCodec=true;Log("Local game codec, opcode mappings, actor formats and bidirectional local message routing applied");
   Log("NATIVE_TOWN_PROFILE: bytes="+(NativeTownProfile140?140:71));
  }catch(Exception original){
   try{foreach(var change in changed){WriteCode(target.Handle,change.At,change.Old);if(Read(target.Handle,change.At,change.Old.Length)?.SequenceEqual(change.Old)!=true)throw new IOException("协议补丁回滚复验失败。");}}
   catch(Exception rollback){
    resume=false;
    if(!TerminateProcess(target.Handle,1))throw new AggregateException("协议补丁安装及回滚失败，关闭当前客户端也失败；进程保持暂停。",original,rollback,new Win32Exception(Marshal.GetLastWin32Error()));
    throw new AggregateException("协议补丁安装及回滚失败，已关闭当前客户端。",original,rollback);
   }
   throw;
  }
  finally{if(resume)Resume(target);}
 }
 static void PatchSceneCompat(Target target,long startupDeadline){
  Suspend(target);var changed=new List<(long At,byte[] Old)>();
  try{
   SceneCompatLayout.Validate(SceneCompatSites.Values);
   ItemRawCompatibility.ValidateRegistry(SceneCompatSites.Values);
   if(!target.ItemRawReadiness.Check((rva,size)=>Read(target.Handle,target.Base+rva,size),Clock.ElapsedMilliseconds,startupDeadline,target.Process.Id,Log))return;
   foreach(var site in SceneCompatSites.Values)if(Read(target.Handle,target.Base+site.Rva,5)?.SequenceEqual(Convert.FromHexString(site.Expected))!=true)throw new Exception("场景协议入口版本不匹配。");
   long block=0;
   for(long at=target.Base+0x1A000000;at<target.Base+0x70000000;at+=0x10000){block=VirtualAllocEx(target.Handle,(IntPtr)at,0x10000,0x3000,0x04).ToInt64();if(block!=0)break;}
   if(block==0)throw new Win32Exception();
   const int sceneSlotBytes=SceneCompatLayout.SlotBytes;
   var payload=new byte[SceneCompatLayout.AllocationBytes];int offset=0;
   foreach(var site in SceneCompatSites.Values){
    if(site.Stub.Length==0){offset+=sceneSlotBytes;continue;}
    var code=site.Stub==Stubs.ItemRaw119?ItemRawCompatibility.Build(target.Base):
     Bind(Bind(Bind(Convert.FromHexString(site.Stub),0x1111111111111111,target.Base+site.Target),0x2222222222222222,target.Base+0xA5FE7B4),0x3333333333333333,target.Base+0xA5FE7C0);
    if(code.Length>sceneSlotBytes||offset+code.Length>payload.Length)throw new Exception("场景兼容代码大小超限。");
    code.CopyTo(payload,offset);offset+=sceneSlotBytes;
   }
   Write(target.Handle,block,payload);Protect(target.Handle,block,payload.Length,0x20);offset=0;
   foreach(var site in SceneCompatSites.Values){
    if(site.Stub.Length==0){offset+=sceneSlotBytes;continue;}
    long at=target.Base+site.Rva;changed.Add((at,Convert.FromHexString(site.Expected)));
    WriteCode(target.Handle,at,RelativeCall(at,block+offset));offset+=sceneSlotBytes;
   }
   {OculusExitCompatibility.ValidateOriginal((rva,count)=>Read(target.Handle,target.Base+rva,count));Log("OCULUS_NATIVE_EXIT_VERIFIED: three original return display/input calls verified; fallback bridges disabled; UI=NOT_OBSERVED");}
   if(NativePartyNotices){NativePartyNoticeCompatibility.ValidateOriginal((rva,count)=>Read(target.Handle,target.Base+rva,count));Log("NATIVE_PARTY_NOTICES_VERIFIED: all 21 original N9 readers retained; no party-type bridge installed; UI=NOT_OBSERVED");}
   NativeOculusMapCompatibility.ValidateOriginal((rva,count)=>Read(target.Handle,target.Base+rva,count));Log("NATIVE_OCULUS_MAP_VERIFIED: original N1770 tail cookie retained; map-default bridge removed; rescue bridge removed; UI=NOT_OBSERVED");
   NativeOculusRescueCompatibility.ValidateOriginal((rva,count)=>Read(target.Handle,target.Base+rva,count));Log("NATIVE_OCULUS_RESCUE_VERIFIED: original N1770 cell-state call retained; rescue NPC creation bridge disabled; no replacement call installed; UI=NOT_OBSERVED");
   target.SceneCompat=true;Log("Scene, dungeon, inventory and equipment field compatibility applied");
   Log("ITEM_RAW_NATIVE_WIDTH_VERIFIED Odd47/Compass48=153 other/gold/clear=119 sites=4 UI=NOT_OBSERVED");
  }catch{foreach(var change in changed)WriteCode(target.Handle,change.At,change.Old);throw;}
  finally{Resume(target);}
 }
 static void RegisterAccount(Target t){
  // Serve100 binds its loopback-only game service to one local account.
  // Native startup/protocol patch bytes below remain the verified baseline.
  Log("Serve100 local account selected for "+t.Process.Id);
 }
 static void TryPatchInvalidParameterHandler(Target target){
  // The client installs a CRT invalid-parameter handler at DNF+0x38EC7E0.
  // Its final `mov [0],0` deliberately turns a recoverable parser error into
  // an access violation. Keep the handler's diagnostic call, but let the
  // caller receive the normal CRT error result so a malformed optional scene
  // field cannot terminate the whole offline client.
  const int rva=0x38EC7F8;
  byte[] original=Convert.FromHexString("C704250000000000000000");
  if(target.InvalidParameterHandler)return;
  if(Read(target.Handle,target.Base+rva,original.Length)?.SequenceEqual(original)!=true)return;
  Suspend(target);
  try{
   if(Read(target.Handle,target.Base+rva,original.Length)?.SequenceEqual(original)!=true)return;
   WriteCode(target.Handle,target.Base+rva,Enumerable.Repeat((byte)0x90,original.Length).ToArray());
   target.InvalidParameterHandler=true;
   Log("DNF_INVALID_PARAMETER_HANDLER_DISABLED rva=38EC7F8 action=return");
  }finally{Resume(target);}
 }
 static void TryHelper(Target t){
  var local=GetModuleHandle("kernelbase.dll");var entry=GetProcAddress(local,"CreateProcessW");
  if(local==IntPtr.Zero||entry==IntPtr.Zero)throw new Win32Exception(Marshal.GetLastWin32Error(),"Cannot locate CreateProcessW");
  long offset=entry.ToInt64()-local.ToInt64();
  ProcessModule? module=null;try{module=t.Process.Modules.Cast<ProcessModule>().FirstOrDefault(x=>x.ModuleName.Equals("kernelbase.dll",StringComparison.OrdinalIgnoreCase));}catch{return;}
  if(module==null)return;
  if(offset<0||offset>module.ModuleMemorySize-CreateProcessHookPlan.ProbeSize)throw new InvalidDataException("CreateProcessW is outside kernelbase.dll");
  long at=module.BaseAddress.ToInt64()+offset;
  var native=new byte[CreateProcessHookPlan.ProbeSize];Marshal.Copy(entry,native,0,native.Length);
  var plan=new CreateProcessHookPlan((ulong)at,native);
  var observed=Read(t.Handle,at,plan.Original.Length);
  if(observed!=null && observed.AsSpan(0,6).SequenceEqual(Convert.FromHexString("FF2500000000"))){
   long inheritedBlock=BitConverter.ToInt64(observed,6);
   if(inheritedBlock>0 && observed.SequenceEqual(plan.BuildEntryJump((ulong)inheritedBlock))){
    var payload=Read(t.Handle,inheritedBlock,plan.BuildPayload((ulong)inheritedBlock).Length);
    if(payload!=null&&plan.MatchesOwnedPayload((ulong)inheritedBlock,payload)){t.HelperHook=true;t.HookCounter=inheritedBlock+CreateProcessHookPlan.CounterOffset;Log($"Inherited owned helper filter {t.Process.Id}");return;}
   }
  }
  if(observed?.SequenceEqual(plan.Original)!=true){string s=$"Waiting for CreateProcessW initialization os={Environment.OSVersion.Version} module={module.FileVersionInfo.FileVersion} expected={Convert.ToHexString(plan.Original)} actual={Convert.ToHexString(observed??[])}";if(t.Seen.Add(s))Log(s);if(t.HelperDeadline==0)t.HelperDeadline=Clock.ElapsedMilliseconds+2000;if(Clock.ElapsedMilliseconds<t.HelperDeadline)return;throw new Exception("CreateProcessW 与本机系统入口不一致，无法安全安装启动组件。请提供启动日志。");}
  Suspend(t);
  long block=0;bool entryTouched=false;
  try{
   if(Read(t.Handle,at,plan.Original.Length)?.SequenceEqual(plan.Original)!=true)throw new IOException("CreateProcessW changed before installation");
   // Keep RIP-relative native operands in range. No fixed image base or OS RVA.
   long aligned=at&~0xFFFFL;
   for(long distance=0x10000;distance<=0x40000000&&block==0;distance+=0x10000){
    foreach(long candidate in new[]{aligned-distance,aligned+distance}){
     if(candidate<0x10000)continue;
     block=VirtualAllocEx(t.Handle,(IntPtr)candidate,CreateProcessHookPlan.AllocationSize,0x3000,0x04).ToInt64();if(block!=0)break;
    }
   }
   if(block==0)throw new Win32Exception(Marshal.GetLastWin32Error(),"Cannot allocate near CreateProcessW");
   var bytes=plan.BuildPayload((ulong)block);
   Write(t.Handle,block,bytes);Protect(t.Handle,block,bytes.Length,0x40);
   if(!FlushInstructionCache(t.Handle,(IntPtr)block,(nuint)bytes.Length))throw new Win32Exception();
   var jump=plan.BuildEntryJump((ulong)block);entryTouched=true;
   WriteCode(t.Handle,at,jump);
   if(Read(t.Handle,at,jump.Length)?.SequenceEqual(jump)!=true)throw new IOException("CreateProcessW installation verification failed");
   t.HelperHook=true;t.HookCounter=block+CreateProcessHookPlan.CounterOffset;
   Log($"Helper filter installed {t.Process.Id} os={Environment.OSVersion.Version} module={module.FileVersionInfo.FileVersion} relocated={plan.Original.Length} original={Convert.ToHexString(plan.Original)}");
  }catch{
   if(entryTouched){WriteCode(t.Handle,at,plan.Original);if(Read(t.Handle,at,plan.Original.Length)?.SequenceEqual(plan.Original)!=true)throw new IOException("CreateProcessW rollback could not be verified");}
   if(block!=0)VirtualFreeEx(t.Handle,(IntPtr)block,0,0x8000);
   throw;
  }finally{Resume(t);}
 }
 static void PatchTcls(Target t){
  RegisterAccount(t);
  Suspend(t);
  var changed=new List<(long,byte[])>();
  try{
   foreach(var site in Sites)if(Read(t.Handle,t.Base+site.Rva,5)?.SequenceEqual(Convert.FromHexString(site.Expected))!=true)throw new Exception("TCLS callsite signature mismatch");
   long block=0;
   for(long a=(t.Base+0x10000000+0xFFFF)&~0xFFFFL;a<t.Base+0x70000000;a+=0x10000){block=VirtualAllocEx(t.Handle,(IntPtr)a,0x4000,0x3000,0x04).ToInt64();if(block!=0)break;}
   if(block==0)throw new Win32Exception();
   var payload=new byte[0x4000];
   var slots=Arguments.Split('?');var strings=new[]{slots[1],slots[2],slots[5],slots[3],slots[4],slots[15],slots[12]};
   for(int i=0;i<strings.Length;i++)Encoding.Unicode.GetBytes(strings[i]+"\0").CopyTo(payload,0x2000+i*0x100);
   for(int i=0;i<Sites.Length;i++){
    var source=Convert.FromHexString(Sites[i].Stub);
    if(i==0)source=CloudNativeFields.LoginStub(source,slots[1],slots[2]);
    var stub=Bind(source,0x1111111111111111,t.Base+0x12C300);
    stub=Bind(stub,0x2222222222222222,block+0x2000+(i==0?0:(i+2)*0x100));
    if(i==0){stub=Bind(stub,0x3333333333333333,block+0x2100);stub=Bind(stub,0x4444444444444444,block+0x2200);}
    stub.CopyTo(payload,i*0x200);
   }
   Write(t.Handle,block,payload);Protect(t.Handle,block,payload.Length,0x20);
   for(int i=0;i<Sites.Length;i++){
    long at=t.Base+Sites[i].Rva;var call=new byte[5];call[0]=0xE8;BitConverter.GetBytes(checked((int)(block+i*0x200-at-5))).CopyTo(call,1);
    var original=Convert.FromHexString(Sites[i].Expected);changed.Add((at,original));WriteCode(t.Handle,at,call);
   }
   t.Tcls=true;t.Storage=block;Log($"TCLS local fields installed {t.Process.Id} base={t.Base:X} storage={block:X}");
  }catch{foreach(var (at,original) in changed)WriteCode(t.Handle,at,original);throw;}
  finally{Resume(t);}
 }
 static byte[] Bind(byte[] b,long needle,long value){var p=BitConverter.GetBytes(needle);for(int i=0;i<=b.Length-8;i++)if(b.AsSpan(i,8).SequenceEqual(p))BitConverter.GetBytes(value).CopyTo(b,i);return b;}
 static byte[]? Read(IntPtr h,long at,int size){var b=new byte[size];return ReadProcessMemory(h,(IntPtr)at,b,(nuint)size,out var n)&&n==(nuint)size?b:null;}
 static void Write(IntPtr h,long at,byte[] b){if(!WriteProcessMemory(h,(IntPtr)at,b,(nuint)b.Length,out var n)||n!=(nuint)b.Length)throw new Win32Exception(Marshal.GetLastWin32Error(),"WriteProcessMemory");}
 static uint Protect(IntPtr h,long at,int size,uint value){if(!VirtualProtectEx(h,(IntPtr)at,(nuint)size,value,out uint old))throw new Win32Exception();return old;}
 static void WriteCode(IntPtr h,long at,byte[] b){uint old=Protect(h,at,b.Length,0x40);try{Write(h,at,b);if(!FlushInstructionCache(h,(IntPtr)at,(nuint)b.Length))throw new Win32Exception();}finally{Protect(h,at,b.Length,old);}}
 static void Suspend(Target t){if(NtSuspendProcess(t.Handle)!=0)throw new Exception("Cannot suspend owned process");}
 static void Resume(Target t){if(NtResumeProcess(t.Handle)!=0)throw new Exception("Cannot resume owned process");}
 sealed class Target {
 public bool DirectTlsReady;
 public long DirectGatePage,DirectDispatchPage,DirectImportsNextPoll,DirectBootstrapStarted;
 public bool DirectBootstrapReleased;
 public bool NpkAbsolutePath,MusicAbsolutePath,VideoAbsolutePath,NativePartyVitalsVerified,NativeOculusMovieVerified;
 public bool ImageLoadObserverChecked,ImageLoadObserverFinished;public long ImageLoadObserverDeadline,ImageLoadObserverNextPoll;public string ImageLoadObserverOutput="";public List<ImageLoadObservation> ImageLoadObservers=[];
 public bool DamageObserverChecked,DamageObserverFinished;public long DamageObserverContext,DamageObserverNextPoll;public ulong DamageObserverRead,DamageObserverLost;public string DamageObserverOutput="";
 public bool ChainObserverChecked;public long ChainObserverNextPoll,ChainObserverStatusErrors;public string ChainObserverOutput="";public StreamWriter? ChainObserverWriter;
 public List<ChainObservation> ChainObservers=[];public List<string> ChainObserverUnavailable=[];
 public bool FormulaProbeChecked,FormulaProbeFinished;public long FormulaProbeContext,FormulaProbeDeadline,FormulaProbeNextPoll;public ulong FormulaProbeRead,FormulaProbeLost;public string FormulaProbeOutput="";
 public Process Process;public IntPtr Handle;public long Base,HookCounter,Storage,HelperDeadline;
 public ItemRawReadiness ItemRawReadiness=new();
 public HashSet<string> Seen=new();public string CompanionReadiness="";public long BackgroundNotificationStorage;public bool HelperHook,Tcls,Channel,LocalChannels,BackgroundCallbackPatched,BackgroundDebuggerStarted,BackgroundNotificationInstalled,GameCodec,AttackPanel,AttackPanelChecked,SceneCompat,QuestNavigation,QuestDungeonCompletion,DungeonVisibility,MonsterDeathVisibility,PvfRaw,StartupBuffered,CompanionChecked,InvalidParameterHandler;
 public Target(Process process){Process=process;Handle=OpenProcess(0xC3B,false,process.Id);if(Handle==IntPtr.Zero)throw new Win32Exception();}
 }
}
static class Native {
 [DllImport("user32.dll",CharSet=CharSet.Unicode)]public static extern int MessageBox(IntPtr window,string text,string caption,uint flags);
 [DllImport("kernel32.dll",SetLastError=true)]public static extern IntPtr OpenProcess(uint access,bool inherit,int pid);
 [DllImport("kernel32.dll")]public static extern bool CloseHandle(IntPtr h);
 [DllImport("kernel32.dll",SetLastError=true)]public static extern IntPtr VirtualAllocEx(IntPtr h,IntPtr a,nuint n,uint type,uint protect);
 [DllImport("kernel32.dll",SetLastError=true)]public static extern bool VirtualFreeEx(IntPtr h,IntPtr a,nuint n,uint type);
 [DllImport("kernel32.dll",SetLastError=true)]public static extern bool VirtualProtectEx(IntPtr h,IntPtr a,nuint n,uint value,out uint old);
 [DllImport("kernel32.dll",SetLastError=true)]public static extern bool ReadProcessMemory(IntPtr h,IntPtr a,byte[] b,nuint n,out nuint count);
 [DllImport("kernel32.dll",SetLastError=true)]public static extern bool WriteProcessMemory(IntPtr h,IntPtr a,byte[] b,nuint n,out nuint count);
 [DllImport("kernel32.dll",SetLastError=true)]public static extern bool FlushInstructionCache(IntPtr h,IntPtr a,nuint n);
 [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]public static extern IntPtr GetModuleHandle(string name);
 [DllImport("kernel32.dll",CharSet=CharSet.Ansi)]public static extern IntPtr GetProcAddress(IntPtr h,string name);
 [DllImport("ntdll.dll")]public static extern int NtSuspendProcess(IntPtr h);
 [DllImport("ntdll.dll")]public static extern int NtResumeProcess(IntPtr h);
 [DllImport("ntdll.dll")]public static extern int NtQueryInformationProcess(IntPtr h,int cls,byte[] data,int size,out int count);
}
