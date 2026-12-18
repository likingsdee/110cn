using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serve100.Infrastructure.Storage;

namespace Serve100.Host;

internal sealed class OfflineReceiptArchiveService(MySqlStateStore store, ILogger<OfflineReceiptArchiveService> log) : BackgroundService
{
    private const int PageSize = 16;
    private static readonly TimeSpan ScanInterval = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan BatchInterval = TimeSpan.FromSeconds(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Character IDs are unsigned 16-bit values. Keep one successful version per ID for this process.
        // On restart the worker reads the archive and retained history committed by its predecessor.
        var completed = new Dictionary<ushort, OfflineReceiptCandidate>();
        long cursor = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            IReadOnlyList<OfflineReceiptCandidate> page;
            try
            {
                page = await store.ReadOfflineReceiptCandidatesAsync(cursor, PageSize, stoppingToken);
            }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            {
                log.LogWarning(error, "OfflineReceiptArchiveScanFailed AfterCharacter={Character}", cursor);
                await Task.Delay(ScanInterval, stoppingToken);
                continue;
            }

            foreach (var candidate in page)
            {
                stoppingToken.ThrowIfCancellationRequested();
                cursor = candidate.CharacterId;
                try
                {
                    var id = checked((ushort)candidate.CharacterId);
                    if (!candidate.ExpiryDue && completed.TryGetValue(id, out var previous) && previous == candidate)
                        continue;

                    var result = await store.TryArchiveOfflineReceiptsAsync(candidate, stoppingToken);
                    if (result is not null)
                    {
                        completed[id] = result;
                        if (candidate.ExpiryDue || candidate.ReceiptGeneration != result.ReceiptGeneration)
                            log.LogInformation("OfflineReceiptArchiveCommitted Character={Character}", id);
                    }
                }
                catch (Exception error) when (!stoppingToken.IsCancellationRequested)
                {
                    log.LogWarning(error, "OfflineReceiptArchiveCharacterFailed Character={Character}", cursor);
                }
                await Task.Delay(BatchInterval, stoppingToken);
            }

            if (page.Count < PageSize)
            {
                cursor = 0;
                if (store.SupportsDeselectedReceiptArchive)
                {
                    await ArchiveDeselectedPassAsync(completed, stoppingToken);
                }
                await Task.Delay(ScanInterval, stoppingToken);
            }
            else
                await Task.Delay(BatchInterval, stoppingToken);
        }
    }

    private async Task ArchiveDeselectedPassAsync(Dictionary<ushort, OfflineReceiptCandidate> completed, CancellationToken stoppingToken)
    {
        long deselectedCursor = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            IReadOnlyList<OfflineReceiptCandidate> deselectedPage;
            try
            {
                deselectedPage = await store.ReadDeselectedReceiptCandidatesAsync(deselectedCursor, PageSize, stoppingToken);
            }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            {
                log.LogWarning(error, "DeselectedReceiptArchiveScanFailed AfterCharacter={Character}", deselectedCursor);
                return;
            }

            foreach (var candidate in deselectedPage)
            {
                stoppingToken.ThrowIfCancellationRequested();
                deselectedCursor = candidate.CharacterId;
                try
                {
                    var id = checked((ushort)candidate.CharacterId);
                    if (!candidate.ExpiryDue && completed.TryGetValue(id, out var previous) && previous == candidate)
                        continue;

                    var result = await store.TryArchiveDeselectedReceiptsAsync(candidate, stoppingToken);
                    if (result is not null)
                    {
                        completed[id] = result;
                        if (candidate.ExpiryDue || candidate.ReceiptGeneration != result.ReceiptGeneration)
                            log.LogInformation("DeselectedReceiptArchiveCommitted Character={Character}", id);
                    }
                }
                catch (Exception error) when (!stoppingToken.IsCancellationRequested)
                {
                    log.LogWarning(error, "DeselectedReceiptArchiveCharacterFailed Character={Character}", deselectedCursor);
                }
                await Task.Delay(BatchInterval, stoppingToken);
            }

            if (deselectedPage.Count < PageSize)
                return;
        }
    }

    // Finish rollback or commit before the host releases this process's database writer lease.
    public override Task StopAsync(CancellationToken cancellationToken) => base.StopAsync(CancellationToken.None);
}
