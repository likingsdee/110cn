using System.Runtime.ExceptionServices;
using Serve100.Host;

namespace HF100.CloudGateway;

internal static class GatewayConsole
{
    internal static async Task RunAsync(Func<WebApplication> create,string root,long quota=0)
    {
        TextWriter previousOut=Console.Out,previousError=Console.Error;
        BoundedConsoleTextWriter? output=null,error=null;
        ExceptionDispatchInfo? failure=null;
        try
        {
            output=new(root,"stdout",quota);error=new(root,"stderr",quota);
            Console.SetOut(output);Console.SetError(error);
            await using var app=create();
            using var stop=new CancellationTokenSource();
            Task monitor=MonitorAsync(app,output,error,stop.Token);
            try{await app.RunAsync();}
            finally{await stop.CancelAsync();await monitor;}
        }
        catch(Exception problem){failure=ExceptionDispatchInfo.Capture(output?.Failure??error?.Failure??problem);}
        finally
        {
            Console.SetOut(previousOut);Console.SetError(previousError);
            foreach(var writer in new[]{output,error})
                try{writer?.Dispose();}
                catch(Exception problem){failure??=ExceptionDispatchInfo.Capture(problem);}
        }
        failure?.Throw();
    }

    private static async Task MonitorAsync(WebApplication app,BoundedConsoleTextWriter output,BoundedConsoleTextWriter error,CancellationToken token)
    {
        using var timer=new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            while(await timer.WaitForNextTickAsync(token))
                if(output.Failure is not null||error.Failure is not null){app.Lifetime.StopApplication();return;}
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested){}
    }
}
