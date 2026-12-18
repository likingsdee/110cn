using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record ChannelHandshakeCommand(byte Opcode, string Key) : SessionCommand;
public sealed record ChannelHandshakeState(byte Stage, string Key) : IModuleState;
public sealed record ChannelHandshakeOutcome(bool Accepted, ChannelHandshakeState State) : IModuleOutcome
{
    public string Status => Accepted ? "ChannelHandshake" : "InvalidChannelStage";
    public ImmutableArray<IModuleState> StateChanges => Accepted ? [State] : [];
}
public sealed class ChannelEntryExecutor(ICommandExecutor next) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
    {
        if (command is not ChannelHandshakeCommand c) return await next.ExecuteAsync(command,context,token);
        token.ThrowIfCancellationRequested();
        var before=context.Snapshot.Get<ChannelHandshakeState>() ?? new(0,"");
        bool valid=c.Opcode switch {11=>before.Stage==0,9=>before.Stage==1,17=>before.Stage is 1 or 2 or 3,_=>false};
        var after=valid ? c.Opcode switch
        {
            11=>new ChannelHandshakeState(1,c.Key),
            9=>before with {Stage=2},
            _=>before with {Stage=before.Stage>=2 ? (byte)3 : (byte)1}
        } : before;
        return new("ChannelHandshake",new ChannelHandshakeOutcome(valid,after));
    }
}
