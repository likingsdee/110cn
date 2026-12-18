using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Serve100.Tests;

internal static partial class DungeonDropIntegrationTests
{
    // One finite TCP window, with no production hooks or presumed TCP trace
    // propagation. The caller must run it without other MySQL tests in parallel.
    internal sealed class BurstWindowDiagnostics : IDisposable
    {
        private readonly bool _enabled=Environment.GetEnvironmentVariable("S9A1_BURST_DIAGNOSTICS")=="1";
        private sealed class SpanTotals
        {
            public int Count,Errors;
            public double TotalMs,MaxMs;
        }
        private readonly string _name;
        private readonly object _gate=new();
        private readonly HashSet<Activity> _inFlight=[];
        private readonly Dictionary<(string Operation,string SqlKind,string Fingerprint),SpanTotals> _spans=[];
        private readonly ActivityListener? _listener;
        private readonly Process _process=Process.GetCurrentProcess();
        private readonly Stopwatch _wall=new();
        private readonly int[] _gcStart=new int[3];
        private readonly TimeSpan _pauseStart,_cpuStart;
        private readonly long _completedWorkStart;
        private readonly int _threadsStart,_workersStart,_ioStart;
        private readonly long _pendingStart;
        private int _minWorkers,_minIo,_maxThreads,_poolSamples,_started,_unfinished;
        private long _maxPending;
        private bool _running,_reported,_fullReplies;
        private object? _runtime;

        public BurstWindowDiagnostics(string name)
        {
            _name=name;
            if(!_enabled)return;
            _listener=new()
            {
                ShouldListenTo=source=>source.Name=="MySqlConnector",
                Sample=(ref ActivityCreationOptions<ActivityContext> _)=>ActivitySamplingResult.AllDataAndRecorded,
                SampleUsingParentId=(ref ActivityCreationOptions<string> _)=>ActivitySamplingResult.AllDataAndRecorded,
                ActivityStarted=activity=>
                {
                    lock(_gate)
                    {
                        if(!_running)return;
                        _inFlight.Add(activity);_started++;ObserveThreadPool();
                    }
                },
                ActivityStopped=activity=>
                {
                    lock(_gate)
                    {
                        if(!_running||!_inFlight.Remove(activity))return;
                        string operation=activity.OperationName is "Open" or "Execute" or "Commit" or "Rollback"
                            ?activity.OperationName:"Other";
                        string? sql=operation=="Execute"?(activity.GetTagItem("db.query.text")??activity.GetTagItem("db.statement")) as string:null;
                        string kind=sql is null?"none":SqlKind(sql);
                        string fingerprint=sql is null?"none":Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sql)))[..12];
                        var key=(operation,kind,fingerprint);
                        if(!_spans.TryGetValue(key,out var totals))_spans.Add(key,totals=new());
                        double ms=activity.Duration.TotalMilliseconds;
                        totals.Count++;totals.TotalMs+=ms;totals.MaxMs=Math.Max(totals.MaxMs,ms);
                        if(activity.Status==ActivityStatusCode.Error)totals.Errors++;
                        ObserveThreadPool();
                    }
                }
            };
            ActivitySource.AddActivityListener(_listener);
            ThreadPool.GetAvailableThreads(out _workersStart,out _ioStart);
            _minWorkers=_workersStart;_minIo=_ioStart;
            _threadsStart=_maxThreads=ThreadPool.ThreadCount;
            _pendingStart=_maxPending=ThreadPool.PendingWorkItemCount;
            _completedWorkStart=ThreadPool.CompletedWorkItemCount;
            for(int generation=0;generation<3;generation++)_gcStart[generation]=GC.CollectionCount(generation);
            _pauseStart=GC.GetTotalPauseDuration();_process.Refresh();_cpuStart=_process.TotalProcessorTime;
            lock(_gate){_running=true;_wall.Start();}
        }

        public void Stop(bool fullReplies=true)
        {
            lock(_gate)
            {
                if(!_running)return;
                _running=false;_fullReplies=fullReplies;_wall.Stop();ObserveThreadPool();
                _unfinished=_inFlight.Count;_inFlight.Clear();
            }
            _listener?.Dispose();
            ThreadPool.GetAvailableThreads(out int workers,out int io);
            _process.Refresh();
            _runtime=new
            {
                WallMs=_wall.Elapsed.TotalMilliseconds,ProcessCpuMs=(_process.TotalProcessorTime-_cpuStart).TotalMilliseconds,
                ProcessCpuScope="test driver and in-process TCP server; excludes mysqld",
                GcCollections=Enumerable.Range(0,3).Select(g=>GC.CollectionCount(g)-_gcStart[g]).ToArray(),
                GcPauseMs=(GC.GetTotalPauseDuration()-_pauseStart).TotalMilliseconds,
                WorkerAvailableStart=_workersStart,WorkerAvailableEnd=workers,WorkerAvailableMinObserved=_minWorkers,
                IoAvailableStart=_ioStart,IoAvailableEnd=io,IoAvailableMinObserved=_minIo,
                ThreadsStart=_threadsStart,ThreadsEnd=ThreadPool.ThreadCount,ThreadsMaxObserved=_maxThreads,
                PendingStart=_pendingStart,PendingEnd=ThreadPool.PendingWorkItemCount,PendingMaxObserved=_maxPending,
                CompletedWorkItems=ThreadPool.CompletedWorkItemCount-_completedWorkStart,ThreadPoolSamples=_poolSamples,
                ThreadPoolSampling="window endpoints and connector activity callbacks; observed extrema, not continuous sampling"
            };
        }

        public void Report()
        {
            if(!_enabled||_reported)return;_reported=true;
            var buckets=_spans.OrderByDescending(pair=>pair.Value.TotalMs).Select(pair=>new
            {
                pair.Key.Operation,pair.Key.SqlKind,pair.Key.Fingerprint,pair.Value.Count,pair.Value.Errors,
                pair.Value.TotalMs,pair.Value.MaxMs
            }).ToArray();
            var operations=buckets.GroupBy(bucket=>bucket.Operation).Select(group=>new
            {
                Operation=group.Key,Count=group.Sum(bucket=>bucket.Count),Errors=group.Sum(bucket=>bucket.Errors),
                TotalMs=group.Sum(bucket=>bucket.TotalMs),MaxMs=group.Max(bucket=>bucket.MaxMs)
            }).ToArray();
            Console.WriteLine("BURST_DIAGNOSTICS "+JsonSerializer.Serialize(new
            {
                Case=_name,Window="first send through all required TCP replies",FullRepliesReceived=_fullReplies,
                Capture="all MySqlConnector activities in window; isolated fixture, no trace-id filter",
                SpanDuration="client operation through reader disposal, includes parsing/application stalls; not pure server SQL; spans may overlap",
                Fingerprint="SHA256 prefix of parameterized CommandText; no connection tags, SQL text or parameter values emitted",
                Instrumentation="ActivityListener callbacks add measurement overhead",StartedSpans=_started,
                CompletedSpans=buckets.Sum(bucket=>bucket.Count),UnfinishedSpans=_unfinished,Runtime=_runtime,Operations=operations,Spans=buckets
            }));
        }

        private void ObserveThreadPool()
        {
            ThreadPool.GetAvailableThreads(out int workers,out int io);_poolSamples++;
            _minWorkers=Math.Min(_minWorkers,workers);_minIo=Math.Min(_minIo,io);
            _maxThreads=Math.Max(_maxThreads,ThreadPool.ThreadCount);
            _maxPending=Math.Max(_maxPending,ThreadPool.PendingWorkItemCount);
        }

        private static string SqlKind(string sql)
        {
            string text=sql.TrimStart();
            if(text.StartsWith("SET SESSION",StringComparison.OrdinalIgnoreCase))return "connection.setup";
            if(text.StartsWith("SELECT VERSION()",StringComparison.OrdinalIgnoreCase))return "connection.identity";
            if(text.StartsWith("SET TRANSACTION",StringComparison.OrdinalIgnoreCase)||text.StartsWith("START TRANSACTION",StringComparison.OrdinalIgnoreCase))return "transaction.begin";
            bool read=text.StartsWith("SELECT",StringComparison.OrdinalIgnoreCase);
            // The roster uses EXISTS(receipts), not the history payload. Check
            // the complete snapshot prefix before classifying receipt-table SQL.
            if(text.StartsWith("SELECT owner,epoch,phase,selected_id,cera,asset_revision",StringComparison.OrdinalIgnoreCase))return "read.entry.snapshot.batch";
            if(text.Contains("local_character_receipts",StringComparison.Ordinal)||text.Contains("local_character_receipt_appends",StringComparison.Ordinal))
                return read?(text.Contains("receipts_sha256",StringComparison.Ordinal)?"read.receipt.digest":"read.receipt.raw")
                    +(text.Contains("FOR UPDATE",StringComparison.OrdinalIgnoreCase)?".locked":""):
                    text.StartsWith("INSERT",StringComparison.OrdinalIgnoreCase)?"write.receipt.append":"write.receipt.other";
            if(read&&text.Contains("local_cash_purchases",StringComparison.Ordinal)&&text.Contains("local_weapon_assets",StringComparison.Ordinal))return "read.assets.batch";
            if(text.Contains("local_asset_uid_registry",StringComparison.Ordinal))return read?"read.asset.uid-index":"write.asset.uid-index";
            if(text.Contains("local_weapon_assets",StringComparison.Ordinal)||text.Contains("local_item_assets",StringComparison.Ordinal)||text.Contains("local_shared_material_assets",StringComparison.Ordinal))return read?"read.asset.rows":"write.asset.rows";
            if(text.Contains("local_entry_characters",StringComparison.Ordinal)||text.Contains("local_entry_accounts",StringComparison.Ordinal))return read?"read.entry":"write.entry";
            if(text.Contains("s9a1_storage_state",StringComparison.Ordinal))return read?"read.writer-fence":"write.writer-fence";
            if(text.Contains("local_cash_purchases",StringComparison.Ordinal))return read?"read.cash-purchases":"write.cash-purchases";
            return read?"read.other":"other";
        }

        public void Dispose()
        {
            if(_running)Stop(fullReplies:false);
            Report();_process.Dispose();
        }
    }
}
