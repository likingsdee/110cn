using System.Diagnostics;
using System.Runtime.InteropServices;

internal static partial class Program
{
 const int LocalBackgroundRva=0x190B9;
 static readonly byte[] LocalBackgroundOriginal=Convert.FromHexString("E9A2D00300");
 static readonly byte[] LocalBackgroundCompatible=Convert.FromHexString("C390909090");

 const uint DebugEventException=1,DebugEventCreateProcess=3,DebugEventExitProcess=5,DebugEventLoadDll=6;
 const uint DbgContinue=0x00010002,DbgExceptionNotHandled=0x80010001;
 [StructLayout(LayoutKind.Sequential)] struct DebugEvent { public uint Code,ProcessId,ThreadId; public DebugEventUnion Info; }
 [StructLayout(LayoutKind.Explicit,Size=160)] struct DebugEventUnion { [FieldOffset(0)] public LoadDllInfo LoadDll; }
 [StructLayout(LayoutKind.Sequential)] struct LoadDllInfo { public IntPtr File,Base,DebugInfo; public uint DebugInfoSize; public IntPtr Name; public ushort Unicode; }
 [DllImport("kernel32.dll",SetLastError=true)] static extern bool DebugActiveProcess(uint processId);
 [DllImport("kernel32.dll",SetLastError=true)] static extern bool WaitForDebugEvent(ref DebugEvent debugEvent,uint milliseconds);
 [DllImport("kernel32.dll",SetLastError=true)] static extern bool ContinueDebugEvent(uint processId,uint threadId,uint continueStatus);
 [DllImport("kernel32.dll",SetLastError=true)] static extern bool DebugActiveProcessStop(uint processId);

 // The anti-cheat DLL remains byte-for-byte original on disk. Once its mapped
 // image appears, patch only the verified five-byte tail jump in this owned
 // client. This avoids the DLL self-integrity warning caused by changing its
 // file before LoadLibrary, while retaining the normal module load path.
 static void TryPatchLocalBackground(Target target)
 {
  if(target.BackgroundCallbackPatched)return;
  // A loader notification owns the state=1 path. Do not enumerate modules and
  // suspend a process concurrently with that worker; state=0 means the PBC
  // image was already present before registration and keeps the old fallback.
  if(target.BackgroundNotificationInstalled &&
     Read(target.Handle,target.BackgroundNotificationStorage+NotificationState,4) is byte[] notificationState &&
     BitConverter.ToInt32(notificationState)!=0)return;
  ProcessModule? module=null;
  try { module=target.Process.Modules.Cast<ProcessModule>().FirstOrDefault(x =>
   x.ModuleName.Equals("ACE-PBC-Game64.dll",StringComparison.OrdinalIgnoreCase)); }
  catch(System.ComponentModel.Win32Exception){return;}
  catch(InvalidOperationException){return;}
  if(module==null)return;
  long at=module.BaseAddress.ToInt64()+LocalBackgroundRva;
  // Suspend before the first read. The first PBC callback can run immediately
  // after LoadLibrary returns; reading first leaves a race window in which the
  // invalid critical section can be entered before this patch is installed.
  Suspend(target);
  try{
   // Recheck after stopping every client thread. If the loader notification
   // won the race, let its state=1 worker own the patch and resume promptly.
   if(target.BackgroundNotificationInstalled &&
      Read(target.Handle,target.BackgroundNotificationStorage+NotificationState,4) is byte[] pending &&
      BitConverter.ToInt32(pending)!=0)return;
   var current=Read(target.Handle,at,5);
   if(current?.SequenceEqual(LocalBackgroundCompatible)==true){target.BackgroundCallbackPatched=true;if(target.BackgroundNotificationInstalled)Write(target.Handle,target.BackgroundNotificationStorage+NotificationState,BitConverter.GetBytes(2));Log("LOCAL_BACKGROUND_CALLBACK already patched in memory");return;}
   if(current?.SequenceEqual(LocalBackgroundOriginal)!=true){
    string state=Convert.ToHexString(current??Array.Empty<byte>());
    if(target.Seen.Add("PBC "+state))Log("LOCAL_BACKGROUND_CALLBACK waiting signature="+state);
    return;
   }
   WriteCode(target.Handle,at,LocalBackgroundCompatible);
   target.BackgroundCallbackPatched=true;
   if(target.BackgroundNotificationInstalled)Write(target.Handle,target.BackgroundNotificationStorage+NotificationState,BitConverter.GetBytes(2));
   Log($"LOCAL_BACKGROUND_CALLBACK_IN_MEMORY rva={LocalBackgroundRva:X} module={module.BaseAddress.ToInt64():X}");
  }finally{Resume(target);}
 }

 static void StartBackgroundDebugger(Target target)
 {
  if(target.BackgroundDebuggerStarted)return;
  target.BackgroundDebuggerStarted=true;
  _=Task.Run(()=>DebugBackgroundLoads(target));
 }

 static void DebugBackgroundLoads(Target target)
 {
  uint pid=(uint)target.Process.Id;
  if(!DebugActiveProcess(pid)){Log("LOCAL_BACKGROUND_DEBUG_ATTACH_FAILED "+Marshal.GetLastWin32Error());return;}
  Log("LOCAL_BACKGROUND_DEBUG_ATTACHED");
  try{
   var ev=new DebugEvent();
   while(true){
    if(!WaitForDebugEvent(ref ev,1000)){
     target.Process.Refresh();if(target.Process.HasExited)return;continue;
    }
    uint status=ev.Code==DebugEventException?DbgExceptionNotHandled:DbgContinue;
    if(ev.Code==DebugEventLoadDll && ev.Info.LoadDll.Base!=IntPtr.Zero)
     TryPatchLocalBackgroundAt(target,ev.Info.LoadDll.Base.ToInt64());
    if(!ContinueDebugEvent(ev.ProcessId,ev.ThreadId,status))return;
    if(ev.Code==DebugEventExitProcess)return;
   }
  }catch(Exception e){Log("LOCAL_BACKGROUND_DEBUG_FAILED "+e.Message);}
  finally{try{DebugActiveProcessStop(pid);}catch{}}
 }

 static void TryPatchLocalBackgroundAt(Target target,long moduleBase)
 {
  if(target.BackgroundCallbackPatched)return;
  long at=moduleBase+LocalBackgroundRva;
  var current=Read(target.Handle,at,5);
  if(current?.SequenceEqual(LocalBackgroundOriginal)!=true)return;
  WriteCode(target.Handle,at,LocalBackgroundCompatible);
  target.BackgroundCallbackPatched=true;
  Log($"LOCAL_BACKGROUND_CALLBACK_DEBUG_EVENT rva={LocalBackgroundRva:X} module={moduleBase:X}");
 }

 // Keep the launcher alive as a hidden owner so a module loaded after the
 // initial roster still receives the same exact in-memory compatibility patch.
 // It exits with the client and never touches server or game data.
 static void MonitorLocalBackground(Target target)
 {
 while(true){
   try{
    target.Process.Refresh();if(target.Process.HasExited){FinishFormulaProbeOnExit(target);FinishDamageObserverOnExit(target);FinishChainObserver(target);FinishImageLoadObserverOnExit(target);return;}
    TryPatchLocalBackgroundFromNotification(target);
    TryPatchLocalBackground(target);
    TryInstallImageLoadObserver(target);
    PollImageLoadObserver(target);
    PollFormulaProbe(target);
    PollDamageObserver(target);
    PollChainObserver(target);
   }catch{if(target.Process.HasExited)return;}
   Thread.Sleep(2);
  }
 }
}
