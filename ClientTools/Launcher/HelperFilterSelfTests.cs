using System.ComponentModel;
using System.Runtime.InteropServices;

internal static class HelperFilterSelfTests
{
    [UnmanagedFunctionPointer(CallingConvention.Winapi,SetLastError=true)]
    delegate int Probe(IntPtr application,IntPtr command);

    internal static int Run()
    {
        IntPtr process=new(-1),memory=IntPtr.Zero;
        try
        {
            byte[] code=Convert.FromHexString(Stubs.Hook);
            byte[] continuation=Convert.FromHexString("FF25000000007777777777777777");
            int original=code.AsSpan().IndexOf(continuation);
            if(original<0||code.AsSpan(original+1).IndexOf(continuation)>=0)
                throw new InvalidDataException("Helper filter has no unique native fallback");
            // Only the synthetic fallback is replaced: return success without
            // creating any process. Execute the complete production matcher.
            Array.Fill(code,(byte)0x90,original,continuation.Length);
            Convert.FromHexString("B801000000C3").CopyTo(code,original);
            memory=Native.VirtualAllocEx(process,IntPtr.Zero,(nuint)code.Length,0x3000,0x40);
            if(memory==IntPtr.Zero)throw new Win32Exception(Marshal.GetLastWin32Error());
            Marshal.Copy(code,0,memory,code.Length);
            if(!Native.FlushInstructionCache(process,memory,(nuint)code.Length))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            var run=Marshal.GetDelegateForFunctionPointer<Probe>(memory);
            int cases=0,denied=0;
            foreach(var row in new (string? Application,string? Command,bool Denied)[]
            {
                (null,null,false),(@"C:\Windows\System32\systeminfo.exe",null,false),
                (@"D:\client\DNF.exe","DNF.exe --local",false),
                ("TPHelper.exe",null,true),("TP3Helper.exe",null,true),
                ("TPHelper.Installer.exe",null,true),
                (@"D:\游戏 测试\TCLS\TenProtect\TP\TPHelper.Installer.exe",null,true),
                (null,"\"D:\\client path\\TPHELPER.INSTALLER.EXE\" /quiet",true),
                (null,"cmd.exe /c TPHelper.Installer.exe /quiet",true),
                (null,"TPHelper.Installer.exe\t/quiet",true),
                ("systeminfo.exe","TPHelper.Installer.exe",true),
                ("not-TPHelper.Installer.exe",null,false),
                ("TPHelper.Installer.exe.bak",null,false),
                ("TPHelper.Installer.executable",null,false),
                ("TPHelper.Installer.ex",null,false),
                ("TPHelper.Installer.exe-other",null,false),
                ("", "ordinary helper arguments",false),
                (new string('x',32768),null,false),
            })
            {
                IntPtr application=IntPtr.Zero,command=IntPtr.Zero;
                try
                {
                    if(row.Application is not null)application=Marshal.StringToHGlobalUni(row.Application);
                    if(row.Command is not null)command=Marshal.StringToHGlobalUni(row.Command);
                    int value=run(application,command),error=Marshal.GetLastPInvokeError();
                    if(value!=(row.Denied?0:1)||row.Denied&&error!=2)
                        throw new InvalidDataException("Helper filter return/error differs for case "+cases);
                    if(row.Denied)denied++;
                    if(Marshal.ReadInt32(memory,code.Length-4)!=denied)
                        throw new InvalidDataException("Helper filter counter differs for case "+cases);
                    cases++;
                }
                finally
                {
                    if(command!=IntPtr.Zero)Marshal.FreeHGlobal(command);
                    if(application!=IntPtr.Zero)Marshal.FreeHGlobal(application);
                }
            }
            Console.WriteLine($"Helper filter self-test: {cases}/{cases}; synthetic Win64 matcher, no child process or game launched");
            return 0;
        }
        catch(Exception error){Console.Error.WriteLine(error);return 1;}
        finally{if(memory!=IntPtr.Zero)Native.VirtualFreeEx(process,memory,0,0x8000);}
    }
}
