using Serve100.Game;

namespace Serve100.Infrastructure.Diagnostics;

/// <summary>Optional live-play frame capture reduction. Full mode forwards every
/// trace; errors-only mode keeps failures and connection lifecycle evidence and
/// drops routine request/send frames. The bounded writer still owns backpressure.</summary>
public sealed class FilteringDiagnosticSink(IDiagnosticSink inner, bool errorsOnly) : IDiagnosticSink
{
    public bool Accepts(string outcome, Exception? exception = null)
        => !errorsOnly || exception is not null || KeepOutcome(outcome);

    public ValueTask RecordAsync(FrameTrace trace, CancellationToken cancellationToken)
        => !errorsOnly || Keep(trace) ? inner.RecordAsync(trace, cancellationToken) : ValueTask.CompletedTask;

    private static bool Keep(FrameTrace trace)
        => trace.Exception is not null || trace.Payload is {DecodeStatus:"Invalid"}
            || !string.IsNullOrEmpty(trace.Payload?.ParseError) || KeepOutcome(trace.Outcome);

    private static bool KeepOutcome(string outcome)
        => BusinessFailure(outcome) || outcome is
            "ConnectionFailure" or "ConnectionCleanupFailed" or "DiagnosticFailure" or
            "RejectedFraming" or "SocketError" or "CommitOutcomeUnknown" or
            "DispatchFailed" or "SendFailed" or "SendEnqueueFailed" or
            "CanceledBeforeDispatch" or "CanceledBeforeEnqueue" or "CanceledBeforeSend" or
            "CanceledDuringDispatch" or "IncompleteFrameOnClose" or
            "Disconnected" or "ConnectionClosing" or "PeerDisconnected";

    private static bool BusinessFailure(string outcome)
        => outcome=="UnsupportedOpcode" || outcome.EndsWith("Rejected",StringComparison.Ordinal)
            || outcome.EndsWith("Invalid",StringComparison.Ordinal) || outcome.EndsWith("InvalidPhase",StringComparison.Ordinal)
            || outcome.EndsWith("Unavailable",StringComparison.Ordinal) || outcome.EndsWith("Failure",StringComparison.Ordinal)
            || outcome.EndsWith("Failed",StringComparison.Ordinal) || outcome.EndsWith("LeaseLost",StringComparison.Ordinal);
}
