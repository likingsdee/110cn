using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using static Native;

internal static partial class Program
{
    static void PrepareDirectBootstrap(Target target, long gates, long data)
    {
        var configuration = DirectConfiguration ?? throw new InvalidOperationException("Missing direct handoff.");
        string library = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "DNF100DirectTransport.dll"));
        if (!File.Exists(library)) throw new FileNotFoundException("缺少配套云服直连组件，请更新登录器和客户端工具。", library);
        byte[] config = configuration.NativeBytes();
        byte[]? context = null;
        try
        {
            context = CloudDirectBootstrap.Data((ulong)data, (ulong)gates,
                (ulong)DirectSystemExport(target,"kernel32.dll","LoadLibraryW"),
                (ulong)DirectSystemExport(target,"kernel32.dll","GetProcAddress"),
                (ulong)DirectSystemExport(target,"kernel32.dll","GetLastError"),config,library);
            Write(target.Handle,data,context);
            Write(target.Handle,gates+CloudDirectBootstrap.CodeOffset,Convert.FromHexString(CloudDirectBootstrap.Hex));
        }
        finally { CryptographicOperations.ZeroMemory(config); if(context is not null) CryptographicOperations.ZeroMemory(context); }
    }

    // The protected client terminates late remote threads before their entry.
    // An existing native caller runs the bootstrap through its verified gate.
    static void InstallDirectTransport(Target target)
    {
        if(target.DirectGatePage==0 || target.DirectDispatchPage==0 || !target.Tcls || !target.GameCodec
            || !target.Channel || !target.LocalChannels)
            throw new InvalidDataException("直连启动等待或网络兼容组件尚未就绪。");
        long context=target.DirectDispatchPage+CloudDirectBootstrap.ContextOffset;
        if(!target.DirectBootstrapReleased)
        {
            if(DirectConfiguration!.ExpiresUtc<=DateTimeOffset.UtcNow) throw new InvalidDataException("云服登录已过期，请重新登录。");
            // Configuration and all static compatibility changes precede Ready.
            Write(target.Handle,context,BitConverter.GetBytes(1));
            target.DirectBootstrapReleased=true;
            Log($"CLOUD_DIRECT_BOOTSTRAP_READY PID={target.Process.Id}; awaiting existing native caller; no remote thread");
        }
        byte[] result=Read(target.Handle,context,16) ?? throw new IOException("无法读取直连组件初始化状态。");
        uint state=BitConverter.ToUInt32(result),status=BitConverter.ToUInt32(result,4);
        if(state==1) return;
        if(state==2)
        {
            if(target.DirectBootstrapStarted==0) target.DirectBootstrapStarted=Clock.ElapsedMilliseconds;
            if(Clock.ElapsedMilliseconds-target.DirectBootstrapStarted>10000) throw new TimeoutException("游戏线程加载直连组件超时。");
            return;
        }
        long module=BitConverter.ToInt64(result,8);
        if(state!=3 && state!=4) throw new InvalidDataException("直连组件初始化状态异常："+state);
        // The bootstrap completed all configuration reads before publishing 3/4.
        Write(target.Handle,target.DirectDispatchPage+CloudDirectBootstrap.ConfigOffset,new byte[344]);
        Log($"CLOUD_DIRECT_BOOTSTRAP_RESULT PID={target.Process.Id} state={state} status=0x{status:X8} module=0x{module:X}");
        if(state==4) throw new InvalidOperationException($"游戏线程初始化直连组件失败，状态：0x{status:X8}。");
        if(module==0 || status!=0) throw new InvalidDataException("直连组件完成状态与模块地址不匹配。");
        target.Process.Refresh();
        string library=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"DNF100DirectTransport.dll"));
        var loaded=target.Process.Modules.Cast<ProcessModule>().SingleOrDefault(m=>m.BaseAddress.ToInt64()==module);
        if(loaded is null || !string.Equals(Path.GetFullPath(loaded.FileName),library,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("直连组件初始化返回的模块身份不匹配。");
        target.DirectTlsReady=true;
        Log($"CLOUD_DIRECT_TLS_INSTALLED PID={target.Process.Id}; existing-thread initialization; game-owned TLS sockets; UI=NOT_OBSERVED");
    }
}
