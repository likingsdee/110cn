using System.Text.Json;

namespace Serve100.Game;

/// <summary>Routes native C27 rune boxes into the existing gift transaction inside the same command owner.</summary>
public sealed class LocalRuneGiftExecutor(ILocalAssetsStore store,ILocalCommerceCatalog catalog,ICommandExecutor inner):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalLotteryOpenCommand use)return await inner.ExecuteAsync(command,context,token);
        token.ThrowIfCancellationRequested();
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalCommerceStatus status,string? reason=null)=>new("LocalRuneGift",new LocalCommerceOutcome(status,account,assets,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalCommerceStatus.LeaseLost,"Rune box account owner is retired");
        var townScene=LocalChannelTownScene.CaptureTown(context,account);
        if(account.Selected is null||(!LocalAssetsRules.CanProject(account)&&townScene is null))
            return Reject(LocalCommerceStatus.Rejected,"Rune box requires a selected and initialized character");
        var normalized=new LocalCashPackageOpenCommand(use.Sequence,use.SourceSlot){RequestOpcode=160,RandomRequest=true};
        try
        {
            assets=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(assets,account);
            var townCharacter=townScene?.TownCharacter(account)??account.Selected;
            string scene=$"town:{account.OwnerGuid:N}:{account.Epoch}:{account.Selected.Id}:{townCharacter.Town}:{townCharacter.Area}:{townScene?.TownIdentity}";
            // A completely consumed source is identified only by the still
            // valid committed receipt. Stale receipts never identify a new use.
            var replay=context.Snapshot.Get<LocalCommerceReplay>();
            bool runeReplay=replay is not null&&replay.Request==JsonSerializer.Serialize(normalized,normalized.GetType())
                &&replay.Revision==assets.Revision&&replay.AccountRevision==assets.AccountRevision&&replay.Scene==scene
                &&(!LocalChannelTownScene.RequiresScene(context)||townScene is not null)
                &&LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>(),townScene)
                &&(catalog.FindGiftBox(replay.Result.OpenedBoxTemplate)??catalog.EnsureGiftBox(replay.Result.OpenedBoxTemplate))?.RuneRandom is not null;
            if(!runeReplay)
            {
                var source=LocalItemRules.All(assets).SingleOrDefault(row=>row.Location==0&&row.Slot==use.SourceSlot);
                var rune=source is null?null:(catalog.FindGiftBox(source.Template.TemplateId)??catalog.EnsureGiftBox(source.Template.TemplateId))?.RuneRandom;
                if(rune is null)return await inner.ExecuteAsync(command,context,token);
                if(!LocalItemRules.SameBoxSourceTemplate(source!.Template,rune.Source))
                    return Reject(LocalCommerceStatus.Rejected,"Rune box source does not match its prepared resource");
            }
            if(use.DoubleReward)return Reject(LocalCommerceStatus.Rejected,"Rune box supports only native mode0");
            return await inner.ExecuteAsync(normalized,context,token);
        }
        catch(LocalEntryLeaseException){return Reject(LocalCommerceStatus.LeaseLost,"Rune box account lease was lost");}
        catch(LocalEntryPersistenceException error){return Reject(LocalCommerceStatus.PersistenceFailure,error.Phase);}
        catch(InvalidDataException error){return Reject(LocalCommerceStatus.Rejected,error.Message);}
    }
}
