using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Serve100.Host;

/// <summary>One bounded maintenance worker, canceled and awaited by the host on shutdown.</summary>
public sealed class LocalAuctionExpiryService(LocalAuctionModule module,TcpServer server,ILogger<LocalAuctionExpiryService> log):BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer=new PeriodicTimer(TimeSpan.FromSeconds(30));
        while(await timer.WaitForNextTickAsync(stoppingToken))
        {
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);deadline.CancelAfter(TimeSpan.FromSeconds(20));
            try
            {
                int count=await module.ExpireAsync(server.OnlineGameContexts(),deadline.Token);
                if(count>0)log.LogInformation("LocalAuctionExpired Count={Count}",count);
            }
            catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested){break;}
            catch(OperationCanceledException){log.LogWarning("LocalAuctionExpiryDeadline The next batch will read current committed facts");}
            catch(Exception error){log.LogError(error,"LocalAuctionExpiryFailure No saved operation is blindly replayed");}
        }
    }
}
