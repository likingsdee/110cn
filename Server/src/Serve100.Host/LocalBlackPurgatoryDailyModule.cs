using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalBlackPurgatoryDailyModule
{
    public static async ValueTask ProjectAsync(LocalDungeonSettlementOutcome outcome,RouteContext context,
        ushort sequence,CancellationToken token)
    {
        var account=outcome.Account;var assets=outcome.Assets;var run=outcome.Run;
        if(outcome.Result!=LocalDungeonSettlementStatus.FreeCard||run.Definition is not {} definition
            ||!LocalBlackPurgatoryDailyRewardExecutor.Supported(definition.Id))return;
        if(account.Selected is null||assets?.Current(account)!=true||!run.Current(account)||run.RunId==Guid.Empty)
            throw new ProtocolException("Daily free-card projection omitted its committed current owner");
        // Exhausted daily quota legitimately opens an empty native card.
        if(!assets.Receipts.TryGetValue(LocalBlackExileRewardRules.ClaimKey(run.RunId),out var claim))return;
        if(claim.Revision<=0||claim.Revision>assets.Revision)
            throw new ProtocolException("Daily free-card projection has no committed reward revision");
        foreach(var projection in LocalAssetsModule.GameplayPackets(assets,context.CashPurchaseLimits,account.Selected,
            context.CharacterCashPurchaseLimits,context.CashPurchasePolicies,context.CharacterCashPurchasePolicies,context))
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,projection.Opcode,
                sequence,projection.Body),token);
    }
}
