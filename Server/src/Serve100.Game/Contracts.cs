using System.Collections.Immutable;
using System.Runtime.CompilerServices;

namespace Serve100.Game;

public interface IStateStore
{
    Task InitializeAsync(CancellationToken cancellationToken);
    Task WriteBatchAsync(IReadOnlyList<StateValue> values, CancellationToken cancellationToken);
    Task<string?> ReadAsync(string key, CancellationToken cancellationToken);
}
public sealed record StateValue(string Key, string Value);
public interface IResourceProvider : IDisposable
{
    ResourceProbe Probe(string path);
    byte[] Read(string path, int maximumBytes);
}
public sealed record ResourceProbe(string Format, int FileCount, string Path, int Bytes, string Sha256);
/// <summary>Exact wire body and confirmed binary plaintext, including any protocol padding.
/// DecodeStatus is Decoded, Unavailable, Invalid or NotApplicable; ParseError preserves a later route rejection.</summary>
public sealed record FramePayload(string DecodeStatus, ushort? Sequence = null, bool? Compressed = null,
    byte[]? Body = null, byte[]? PlainBody = null, string? PlainBodyEncoding = null,
    string? DecodeError = null, string? ParseError = null);
public sealed record FrameTrace(DateTimeOffset Time, string Connection, string Transport, string Direction,
    byte? Class, ushort? Opcode, byte[] Raw, string Outcome, string? Detail = null, FramePayload? Payload = null,
    FrameDiagnosticContext? Context = null, DiagnosticException? Exception = null);
/// <summary>Explicit diagnostic projection: never serialize a complete owner snapshot or handshake key.</summary>
public sealed record DiagnosticSessionState(bool Active, long ProcessedCommands, string? LastCommand,
    ImmutableArray<string> ModuleTypes, Guid? Owner, long? Epoch, ushort? Character, long? Revision, string? EntryPhase,
    ushort? Town, ushort? Area, ushort? X, ushort? Y, string? DungeonPhase, int? DungeonGate,
    uint? DungeonId, uint? DungeonSeed, byte? DungeonRoomX, byte? DungeonRoomY, uint? DungeonMap,
    int? DungeonMonsterCount, byte? ChannelStage, string? Account = null)
{
    // Key by publication identity. A queued diagnostic must not keep the source modules alive.
    private static readonly ConditionalWeakTable<SessionSnapshot, DiagnosticSessionState> Projections = new();

    public static DiagnosticSessionState Project(SessionSnapshot snapshot) => Projections.GetValue(snapshot, Create);

    private static DiagnosticSessionState Create(SessionSnapshot snapshot)
    {
        var account=snapshot.Get<LocalAccountSnapshot>();var character=account?.Selected;
        var dungeon=snapshot.Get<LocalDungeonState>();var room=dungeon?.Room ?? dungeon?.Definition?.Start;
        var counter=snapshot.Get<CounterSnapshot>();
        return new(snapshot.Active,snapshot.ProcessedCommands,snapshot.LastCommand,
            snapshot.Modules is {Count: > 0} modules
                ? modules.Keys.Select(t=>t.FullName ?? t.Name).Order(StringComparer.Ordinal).ToImmutableArray() : [],
            account?.OwnerGuid ?? counter?.Owner,account?.Epoch ?? counter?.Epoch,character?.Id,
            character?.Revision ?? counter?.Revision,account?.Phase.ToString(),character?.Town,character?.Area,
            character?.X,character?.Y,dungeon?.Phase.ToString(),dungeon?.Gate,dungeon?.Definition?.Id,
            dungeon?.Seed,room?.X,room?.Y,room?.MapId,room?.Monsters.Length,snapshot.Get<ChannelHandshakeState>()?.Stage,account?.Account);
    }
}
/// <summary>TraceId follows one wire frame through its stages; RequestTraceId links replies to their input.
/// MonotonicTimestamp is measured in MonotonicFrequency ticks/second within this process.
/// Outbound Session preserves enqueue publication; CurrentSession also exposes state at this send stage.</summary>
public sealed record FrameDiagnosticContext(string RunId, Guid? SessionId, string? TraceId, string? RequestTraceId,
    string? LocalEndpoint, string? RemoteEndpoint, int ProcessId, int ThreadId, long MonotonicTimestamp,
    long MonotonicFrequency, byte? RequestClass = null, ushort? RequestOpcode = null, ushort? RequestSequence = null,
    DiagnosticSessionState? Session = null, uint? NativeThreadId = null, DiagnosticSessionState? CurrentSession = null,
    DiagnosticSessionState? PreviousSession = null);
/// <summary>Preserves managed exception chains, including every AggregateException branch, without truncation.</summary>
public sealed record DiagnosticException(string Type, string Message, int HResult, string? StackTrace,
    string FullText, ImmutableArray<DiagnosticException> InnerExceptions)
{
    public static DiagnosticException Capture(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return Capture(error,new HashSet<Exception>(ReferenceEqualityComparer.Instance));
    }
    private static DiagnosticException Capture(Exception error,HashSet<Exception> path)
    {
        bool cycle=!path.Add(error);
        var causes=cycle ? [] : error is AggregateException aggregate ? aggregate.InnerExceptions.ToArray()
            : error.InnerException is {} inner ? new[]{inner} : [];
        var result=new DiagnosticException(error.GetType().FullName ?? error.GetType().Name,error.Message,error.HResult,
            error.StackTrace,cycle ? "Exception chain cycle" : error.ToString(),causes.Select(c=>Capture(c,path)).ToImmutableArray());
        if(!cycle)path.Remove(error);
        return result;
    }
}
public interface IDiagnosticSink
{
    ValueTask RecordAsync(FrameTrace trace, CancellationToken cancellationToken);
    bool Accepts(string outcome, Exception? exception = null) => true;
}
public abstract record SessionCommand;
public sealed record ObserveFrameCommand(string Name) : SessionCommand;
public interface IModuleState;
public interface IModuleOutcome
{
    string Status { get; }
    ImmutableArray<IModuleState> StateChanges { get; }
}
public sealed record CommandEffect(string Name, IModuleOutcome? Outcome = null, IPreparedCommandEffect? Prepared = null);
/// <summary>Terminal evidence for this owner's uncertain durable commit, never a business success/failure.</summary>
public sealed record CommitUncertainty(Guid SessionId, SessionCommand Command, string EffectName, Exception Cause)
{
    public string Phase => "Commit";
    public string Result => "Unknown";
}
public interface IPreparedCommandEffect : IDisposable
{
    // Owner materializes this complete publication before durable COMMIT.
    CommandEffect Success { get; }
    // null = definitely committed; non-null = definitely not committed, no state changes.
    // Unexpected exceptions mean an uncertain commit and retire the session.
    CommandEffect? Commit();
}
public sealed record SessionResult(string Status, long ProcessedCommands, IModuleOutcome? Outcome = null);
public sealed record SessionSnapshot(bool Active, long ProcessedCommands, string? LastCommand,
    ImmutableDictionary<Type,IModuleState>? Modules = null)
{
    public T? Get<T>() where T : class, IModuleState => Modules?.GetValueOrDefault(typeof(T)) as T;
}
public readonly record struct CommandContext(Guid SessionId, SessionSnapshot Snapshot)
{
    internal GameSession.CommandTiming? Timing { get; init; }
}
public interface ICommandExecutor
{
    ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken cancellationToken);
}
public sealed class FoundationExecutor : ICommandExecutor
{
    public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return command is ObserveFrameCommand observation ? ValueTask.FromResult(new CommandEffect(observation.Name))
            : throw new NotSupportedException("Gameplay command is PENDING");
    }
}
