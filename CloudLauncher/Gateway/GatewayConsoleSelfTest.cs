namespace HF100.CloudGateway;

internal static class GatewayConsoleSelfTest
{
    internal static async Task RunAsync()
    {
        string root=Path.Combine(Path.GetTempPath(),"gateway-console-"+Guid.NewGuid().ToString("N"));
        var previousOut=Console.Out;var previousError=Console.Error;
        try
        {
            await GatewayConsole.RunAsync(()=>
            {
                var builder=WebApplication.CreateBuilder();builder.WebHost.UseUrls("http://127.0.0.1:0");builder.Logging.ClearProviders();
                var app=builder.Build();
                app.Lifetime.ApplicationStarted.Register(()=>{for(int i=0;i<80;i++)Console.WriteLine("中文完整记录 "+i);Console.Write("关闭尾行");app.Lifetime.StopApplication();});
                return app;
            },root,1024);
            string path=Path.Combine(root,"runtime/local-server.stdout.log");
            var files=Directory.GetFiles(Path.GetDirectoryName(path)!,"local-server.stdout.log*");
            Require(files.Length<=2&&files.Sum(file=>new FileInfo(file).Length)<=1024,"bounded gateway generations");
            Require(File.ReadAllText(path).EndsWith("关闭尾行\n",StringComparison.Ordinal),"gateway drains its partial final line");
            Exception? original=null;
            try
            {
                await GatewayConsole.RunAsync(()=>
                {
                    var builder=WebApplication.CreateBuilder();builder.WebHost.UseUrls("http://127.0.0.1:0");builder.Logging.ClearProviders();
                    var app=builder.Build();
                    app.Lifetime.ApplicationStarted.Register(()=>{try{Console.WriteLine(new string('x',2048));}catch(IOException problem){original=problem;}});
                    return app;
                },root,1024).WaitAsync(TimeSpan.FromSeconds(8));
                throw new InvalidOperationException("Expected console writer failure");
            }
            catch(IOException problem){Require(ReferenceEquals(problem,original),"gateway preserves the first writer failure");}
            Require(ReferenceEquals(Console.Out,previousOut)&&ReferenceEquals(Console.Error,previousError),"gateway restores original console owners");
            Console.WriteLine("PASS: gateway console quotas, complete UTF8 rotation, shutdown drain, writer failure shutdown and original exception.");
        }
        finally{Directory.Delete(root,true);}
    }
    private static void Require(bool value,string message){if(!value)throw new InvalidOperationException(message);}
}
