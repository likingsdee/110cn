using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Serve100.Game;
using Serve100.Infrastructure.Diagnostics;

[assembly: InternalsVisibleTo("Serve100.Tests")]

namespace Serve100.Host;

/// <summary>Private per-run structured logs. Log blocks when the bounded queue is full, and throws
/// the original disk failure instead of dropping records. Acceptance is not durable persistence.
/// Dispose joins the writer and drains accepted records; fatal evidence uses an independent sync file.</summary>
public sealed class RuntimeLogging : ILoggerProvider, ISupportExternalScope, IAsyncDisposable
{
    public static string ProcessRunId { get; }=Guid.NewGuid().ToString("N");
    private static readonly JsonSerializerOptions JsonOptions=new(){MaxDepth=1024};
    private sealed record EventRecord(DateTimeOffset Time,string RunId,long RecordId,int ProcessId,int ThreadId,uint? NativeThreadId,
        long MonotonicTimestamp,long MonotonicFrequency,string Level,string Category,int EventId,string? EventName,
        string Message,object? State,object?[] Scopes,DiagnosticException? Exception);
    private readonly Channel<EventRecord> _queue;
    private readonly Task _writer;
    private readonly object _fatalGate=new();
    private readonly string _ownedRoot;
    private BoundedLogFile? _bounded;
    private IExternalScopeProvider _scopes=new LoggerExternalScopeProvider();
    private Exception? _failure,_emergencyFailure;
    private long _recordId,_accepted,_written;
    private int _disposed;
    public string RunId { get; }
    public string DirectoryPath { get; }
    public string EventsPath { get; }
    public Task Completion=>_writer;
    public Exception? Failure=>Volatile.Read(ref _failure);
    public Exception? EmergencyFailure=>Volatile.Read(ref _emergencyFailure);
    public long AcceptedRecords=>Interlocked.Read(ref _accepted);
    public long WrittenRecords=>Interlocked.Read(ref _written);
    public static RuntimeLogging Create(string root,int capacity=256,string? runId=null)=>new(root,capacity,runId);
    public RuntimeLogging(string root,int capacity=256,string? runId=null):this(root,null,TimeProvider.System,TimeSpan.FromSeconds(1),capacity,runId) { }
    internal RuntimeLogging(string root,Func<Stream>? openOutput,TimeProvider clock,TimeSpan flushInterval,int capacity=256,string? runId=null)
    {
        if(capacity is <1 or >4096)throw new ArgumentOutOfRangeException(nameof(capacity));
        ArgumentNullException.ThrowIfNull(clock);
        if(flushInterval<=TimeSpan.Zero || flushInterval.TotalMilliseconds>uint.MaxValue-1)
            throw new ArgumentOutOfRangeException(nameof(flushInterval));
        if(runId!=null && !Guid.TryParseExact(runId,"N",out _))throw new ArgumentException("RunId must be a GUID in N format",nameof(runId));
        RunId=runId is null ? Guid.NewGuid().ToString("N") : Guid.ParseExact(runId,"N").ToString("N");
        _ownedRoot=Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        DirectoryPath=Path.Combine(_ownedRoot,"runtime","logs","server",RunId);
        AssertOwnedPath(DirectoryPath);
        if(Directory.Exists(DirectoryPath))throw new IOException("Runtime diagnostic identity already exists: "+DirectoryPath);
        Directory.CreateDirectory(DirectoryPath);AssertOwnedPath(DirectoryPath);
        EventsPath=Path.Combine(DirectoryPath,"events.jsonl");
        _bounded=new BoundedLogFile(_ownedRoot,EventsPath,"events");
        try
        {
        using(var process=Process.GetCurrentProcess())
            WriteNewFile(Path.Combine(DirectoryPath,"run.json"),new
            {
                Schema=1,RunId,StartedUtc=DateTimeOffset.UtcNow,ProcessId=Environment.ProcessId,
                ProcessStartUtc=process.StartTime.ToUniversalTime(),ProcessPath=Environment.ProcessPath,
                BaseDirectory=AppContext.BaseDirectory,Framework=System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
                HostAssembly=typeof(RuntimeLogging).Assembly.FullName,MonotonicOrigin=Stopwatch.GetTimestamp(),
                MonotonicFrequency=Stopwatch.Frequency,QueueCapacity=capacity,FlushIntervalMilliseconds=flushInterval.TotalMilliseconds,
                ThreadIdMeaning="ThreadId is managed; NativeThreadId is Windows OS thread identity, null on other systems",
                RetentionPool="events",RetentionLimitBytes=BoundedLogFile.QuotaBytes("events"),RuntimeLogTotalLimitBytes=BoundedLogFile.TotalQuotaBytes,
                Retention="Complete records and evidence files share the events pool across all runs. Oldest retained files are removed when capacity is required; no field is truncated. A record larger than the entire source pool fails the writer.",
                Acceptance="Log return means accepted into bounded memory queue; Completion/Dispose report disk failures. Capacity bounds record count; memory also depends on complete message/exception sizes. WrittenRecords counts serialized writes, not durable records.",
                LossBoundary="Normal shutdown drains and flushes. Forced termination may lose queued or buffered records; flush does not guarantee power-loss durability. Native crashes need dumps and matching symbols for precise attribution."
            });
        }
        catch {_bounded.Dispose();_bounded=null;throw;}
        _queue=Channel.CreateBounded<EventRecord>(new BoundedChannelOptions(capacity)
        {SingleReader=true,FullMode=BoundedChannelFullMode.Wait,AllowSynchronousContinuations=false});
        _writer=WriteAsync(openOutput,clock,flushInterval);
    }
    public ILogger CreateLogger(string categoryName)=>new RuntimeLogger(this,categoryName);
    public void SetScopeProvider(IExternalScopeProvider scopeProvider)=>_scopes=scopeProvider ?? throw new ArgumentNullException(nameof(scopeProvider));
    private sealed class RuntimeLogger(RuntimeLogging owner,string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState:notnull=>owner._scopes.Push(state);
        public bool IsEnabled(LogLevel logLevel)=>logLevel!=LogLevel.None;
        public void Log<TState>(LogLevel logLevel,EventId eventId,TState state,Exception? exception,Func<TState,Exception?,string> formatter)
        {
            if(!IsEnabled(logLevel))return;
            ArgumentNullException.ThrowIfNull(formatter);
            var scopes=new List<object?>();owner._scopes.ForEachScope((scope,list)=>list.Add(ProjectValue(scope)),scopes);
            var record=new EventRecord(DateTimeOffset.UtcNow,owner.RunId,Interlocked.Increment(ref owner._recordId),
                Environment.ProcessId,Environment.CurrentManagedThreadId,CurrentNativeThreadId(),Stopwatch.GetTimestamp(),Stopwatch.Frequency,
                logLevel.ToString(),category,eventId.Id,eventId.Name,FormatMessage(state,exception,formatter),ProjectValue(state),scopes.ToArray(),
                exception is null ? null : DiagnosticException.Capture(exception));
            owner.Enqueue(record);
        }
    }
    private static bool Scalar(object? value)=>value is null or string or bool or byte or sbyte or short or ushort or int or uint
        or long or ulong or float or double or decimal or Guid or DateTime or DateTimeOffset or TimeSpan or Enum;
    private static string FormatMessage<TState>(TState state,Exception? error,Func<TState,Exception?,string> formatter)
    {
        // Microsoft's standard formatter calls record.ToString on interpolated objects. A safe
        // State projection alone cannot prevent that separate formatted message from leaking keys.
        if(state is IEnumerable<KeyValuePair<string,object?>> fields)
        {
            var values=fields.ToArray();
            if(values.Any(pair=>!Scalar(pair.Value)))
                return (values.FirstOrDefault(pair=>pair.Key=="{OriginalFormat}").Value as string ?? "Structured event")
                    +" | "+JsonSerializer.Serialize(ProjectValue(values),JsonOptions);
            return formatter(state,error);
        }
        return Scalar(state) ? formatter(state,error) : JsonSerializer.Serialize(ProjectValue(state),JsonOptions);
    }
    private static object? ProjectValue(object? value)=>ProjectValue(value,new HashSet<object>(ReferenceEqualityComparer.Instance));
    private static object? ProjectValue(object? value,HashSet<object> path)
    {
        if(value is null)return null;
        if(value is Enum)return value.ToString();
        if(Scalar(value))return value;
        if(value is FrameDiagnosticContext or DiagnosticSessionState)return value;
        if(value is SessionSnapshot snapshot)return DiagnosticSessionState.Project(snapshot);
        if(value is IEnumerable<KeyValuePair<string,object?>> fields)
        {
            if(!path.Add(value))return new {Type=value.GetType().FullName,Cycle=true};
            try {return fields.Select(pair=>new {pair.Key,Value=ProjectValue(pair.Value,path)}).ToArray();}
            finally {path.Remove(value);}
        }
        // Unknown state types are represented by type, never recursive serialization/ToString.
        return new {Type=value.GetType().FullName};
    }
    private void Enqueue(EventRecord record)
    {
        ThrowFailure();if(Volatile.Read(ref _disposed)!=0)throw new ObjectDisposedException(nameof(RuntimeLogging));
        try {_queue.Writer.WriteAsync(record).AsTask().GetAwaiter().GetResult();Interlocked.Increment(ref _accepted);}
        catch(ChannelClosedException){ThrowFailure();throw new ObjectDisposedException(nameof(RuntimeLogging));}
        ThrowFailure();
    }
    private void ThrowFailure()
    {
        if(Failure is {} error)ExceptionDispatchInfo.Capture(error).Throw();
        if(_writer.IsFaulted)_writer.GetAwaiter().GetResult();
    }
    public static FrameDiagnosticContext Context(string runId,Guid? sessionId=null,string? traceId=null,string? requestTraceId=null,
        string? localEndpoint=null,string? remoteEndpoint=null,byte? requestClass=null,ushort? requestOpcode=null,
        ushort? requestSequence=null,SessionSnapshot? snapshot=null)=>new(runId,sessionId,traceId,requestTraceId,
            localEndpoint,remoteEndpoint,Environment.ProcessId,Environment.CurrentManagedThreadId,
            Stopwatch.GetTimestamp(),Stopwatch.Frequency,requestClass,requestOpcode,requestSequence,
            snapshot is null ? null : DiagnosticSessionState.Project(snapshot),CurrentNativeThreadId());
    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();
    private static uint? CurrentNativeThreadId()=>OperatingSystem.IsWindows() ? GetCurrentThreadId() : null;
    /// <summary>Emergency evidence bypasses the queue, uses CreateNew and Flush(true), preserves the
    /// original exception chain, and throws if even the emergency path fails. It cannot catch native crashes.</summary>
    public string Fatal(Exception error,string origin,FrameDiagnosticContext? context=null)
    {
        ArgumentNullException.ThrowIfNull(error);
        lock(_fatalGate)
        {
            string path=Path.Combine(DirectoryPath,"fatal-"+DateTimeOffset.UtcNow.ToString("yyyyMMddTHHmmssfffffff")+"-"+Guid.NewGuid().ToString("N")+".json");
            WriteNewFile(path,new {Schema=1,Time=DateTimeOffset.UtcNow,RunId,Origin=origin,Context=context ?? Context(RunId),
                Exception=DiagnosticException.Capture(error),AcceptedRecords,WrittenRecords,
                RuntimeLogFailure=Failure is {} failure ? DiagnosticException.Capture(failure) : null,
                EvidenceBoundary="Emergency file is independently flushed. Pending event/frame records may be missing; this evidence alone does not establish a native crash root cause."});
            return path;
        }
    }
    private void AssertOwnedPath(string path)
    {
        string full=Path.GetFullPath(path);string relative=Path.GetRelativePath(_ownedRoot,full);
        if(Path.IsPathRooted(relative) || relative==".." || relative.StartsWith(".."+Path.DirectorySeparatorChar,StringComparison.Ordinal))
            throw new InvalidOperationException("Runtime diagnostic path is outside its owned root: "+full);
        // Check the supplied root and its existing ancestors as well as every target segment.
        // This rejects junctions/symlinks even when the final FileMode.CreateNew target is new.
        for(DirectoryInfo? parent=new DirectoryInfo(_ownedRoot);parent!=null;parent=parent.Parent)RejectReparse(parent.FullName);
        string current=_ownedRoot;
        if(relative!=".")
            foreach(string part in relative.Split(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar))
            {current=Path.Combine(current,part);RejectReparse(current);}
    }
    private static void RejectReparse(string path)
    {
        FileAttributes attributes;
        try {attributes=File.GetAttributes(path);}
        catch(FileNotFoundException){return;}
        catch(DirectoryNotFoundException){return;}
        if((attributes&FileAttributes.ReparsePoint)!=0)
            throw new InvalidOperationException("Reparse points are not supported in runtime diagnostic paths: "+path);
    }
    private void WriteNewFile(string path,object value)
    {
        AssertOwnedPath(path);
        byte[] content=JsonSerializer.SerializeToUtf8Bytes(value,JsonOptions);
        lock(_fatalGate)
        {
            if(_bounded is not null)_bounded.WriteNewFile(path,content);
            else
            {
                using var evidence=new BoundedLogFile(_ownedRoot,EventsPath,"events");
                evidence.WriteNewFile(path,content);
            }
        }
    }
    private async Task WriteAsync(Func<Stream>? openOutput,TimeProvider clock,TimeSpan flushInterval)
    {
        Stream? stream=null;StreamWriter? output=null;Task<bool>? ready=null;Task? delay=null;
        CancellationTokenSource? timer=null;Exception? failure=null;
        try
        {
            if(openOutput is not null){stream=openOutput();output=new StreamWriter(stream,new UTF8Encoding(false,true),8192,leaveOpen:true);}
            while(true)
            {
                if(delay?.IsCompleted==true)
                {await delay;if(output is not null)await output.FlushAsync();else _bounded!.Flush();timer!.Dispose();timer=null;delay=null;}
                if(!_queue.Reader.TryRead(out var record))
                {
                    ready ??=_queue.Reader.WaitToReadAsync().AsTask();
                    if(delay!=null && !ready.IsCompleted){await Task.WhenAny(ready,delay);continue;}
                    if(!await ready)break;ready=null;continue;
                }
                if(delay==null){timer=new();delay=Task.Delay(flushInterval,clock,timer.Token);}
                string line=JsonSerializer.Serialize(record,JsonOptions);
                if(output is not null)await output.WriteLineAsync(line);
                else _bounded!.AppendRecord(Encoding.UTF8.GetBytes(line+Environment.NewLine));
                Interlocked.Increment(ref _written);
            }
        }
        catch(Exception ex){failure=ex;PublishFailure(ex);}
        finally
        {
            if(timer!=null){timer.Cancel();try {await delay!;}catch(OperationCanceledException){}timer.Dispose();}
            if(ready!=null){try {await ready;}catch(Exception) when(failure!=null){}}
            if(output!=null){try {await output.DisposeAsync();}catch(Exception ex){failure ??=ex;PublishFailure(failure);}}
            if(stream!=null){try {await stream.DisposeAsync();}catch(Exception ex){failure ??=ex;PublishFailure(failure);}}
            lock(_fatalGate)
            {
                try {_bounded?.Dispose();}
                catch(Exception ex){failure ??=ex;PublishFailure(failure);}
                finally {_bounded=null;}
            }
        }
        if(failure!=null)
        {
            try {Fatal(failure,"RuntimeLogWriterFailure");}catch(Exception emergency){Interlocked.CompareExchange(ref _emergencyFailure,emergency,null);}
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }
    private void PublishFailure(Exception error)
    {Interlocked.CompareExchange(ref _failure,error,null);_queue.Writer.TryComplete(Failure);}
    public void Dispose(){Interlocked.Exchange(ref _disposed,1);_queue.Writer.TryComplete();_writer.GetAwaiter().GetResult();}
    public async ValueTask DisposeAsync(){Interlocked.Exchange(ref _disposed,1);_queue.Writer.TryComplete();await _writer;}
}
