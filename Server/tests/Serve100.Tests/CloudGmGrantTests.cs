using Serve100.Game;

namespace Serve100.Tests;

internal static class CloudGmGrantTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("Cloud GM mail targets authenticated cloud account with exact durable replay", Mail);
        yield return ("Cloud GM cera targets authenticated cloud account with exact durable replay", Credit);
    }

    private static async Task Mail()
    {
        await using var f = await LocalGmGameTests.NewMySql(accountName: "cloud:7");
        var executor = f.Executor(policy: new LocalGmPolicy([], operatorAllAccounts: true));
        var command = new LocalGmMailGrantCommand("cloud:7", f.Account.Selected!.Id, 110, 3, Guid.NewGuid(), "Cloud GM test");
        async Task<LocalGmOutcome> Run(LocalGmMailGrantCommand input) =>
            (LocalGmOutcome)f.Apply(await executor.ExecuteAsync(input, f.Context, default)).Outcome!;
        Check.Equal(LocalGmStatus.Forbidden, ((LocalGmOutcome)(await f.Executor(policy: new LocalGmPolicy([])).ExecuteAsync(command, f.Context, default)).Outcome!).Result);
        var result = await Run(command);
        Check.True(result.Result == LocalGmStatus.Granted, result.Result + ": " + result.Reason);
        var saved = f.Assets;
        Check.Equal(1, f.Account.Selected.Gameplay.Mailbox.Mails.Length);
        Check.Equal(LocalGmStatus.Replay, (await Run(command)).Result);
        Check.Equal(LocalGmStatus.Rejected, (await Run(command with { Account = "cloud:8" })).Result);
        Check.Equal(LocalGmStatus.Rejected, (await Run(command with { Count = 4 })).Result);
        await f.ColdUnchanged(saved);
    }

    private static async Task Credit()
    {
        await using var f = await LocalGmGameTests.NewMySql(accountName: "cloud:7");
        var executor = f.Executor(policy: new LocalGmPolicy([], operatorAllAccounts: true));
        ushort character = f.Account.Selected!.Id;
        Guid operation = Guid.Parse("3157" + character.ToString("x4") + Guid.NewGuid().ToString("D")[8..]);
        var command = new LocalGmWalletGrantCommand("cloud:7", character, 12345, 0, operation, "Cloud recharge test");
        async Task<LocalGmOutcome> Run(LocalGmWalletGrantCommand input) =>
            (LocalGmOutcome)f.Apply(await executor.ExecuteAsync(input, f.Context, default)).Outcome!;
        long before = f.Assets.Cera;
        Check.Equal(LocalGmStatus.Forbidden, ((LocalGmOutcome)(await f.Executor(policy: new LocalGmPolicy([])).ExecuteAsync(command, f.Context, default)).Outcome!).Result);
        var result = await Run(command);
        Check.True(result.Result == LocalGmStatus.Granted, result.Result + ": " + result.Reason);
        Check.Equal(before + command.CeraAmount, f.Assets.Cera);
        var saved = f.Assets;
        Check.Equal(LocalGmStatus.Replay, (await Run(command)).Result);
        Check.Equal(LocalGmStatus.Rejected, (await Run(command with { Account = "cloud:8" })).Result);
        Check.Equal(LocalGmStatus.Rejected, (await Run(command with { CeraAmount = 1 })).Result);
        Check.Equal(LocalGmStatus.Rejected, (await Run(command with { OperationId = Guid.NewGuid() })).Result);
        await f.ColdUnchanged(saved);
    }
}
