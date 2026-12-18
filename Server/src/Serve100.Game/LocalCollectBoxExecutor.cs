using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalCollectBoxOutcome(bool Success,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    ushort? InventorySlot=null,string? Reason=null,bool Retired=false):IModuleOutcome
{
    public string Status=>Success?"Accepted":"Rejected";
    public ImmutableArray<IModuleState> StateChanges=>Success&&Assets is not null?[Account,Assets]:[];
}
public partial interface ILocalAssetsStore
{
    ValueTask<IPreparedLocalAssetsWrite> PrepareCollectBoxAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCollectBoxPlan plan,ILocalCollectBoxes boxes,CancellationToken token)
        =>throw new NotSupportedException("Collect box requires an atomic gameplay store");
}

public sealed class LocalCollectBoxExecutor(ILocalAssetsStore store,ILocalCollectBoxes boxes,ICommandExecutor inner,
    Func<DateTimeOffset>? clock=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalCollectBoxCommand request)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        CommandEffect Reject(string reason,bool retired=false)=>new("LocalCollectBox",
            new LocalCollectBoxOutcome(false,account,null,Reason:reason,Retired:retired));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject("Account owner is retired",true);
        var scene=LocalChannelTownScene.CaptureTown(context,account);
        if(LocalChannelTownScene.RequiresScene(context)&&scene is null
            ||!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>(),scene))
            return Reject("Collection requires a ready town character");
        var box=boxes.Boxes.SingleOrDefault(b=>b.Index==request.Box);
        if(box is null)return Reject("Unknown collection box");
        try
        {
            var before=await store.ReadAssetsAsync(account,token);
            var plan=LocalCollectBoxRules.Plan(account,before,request,box,(clock??(()=>DateTimeOffset.UtcNow))(),scene);
            if(request.Action==LocalCollectBoxAction.Select&&account.Selected!.Gameplay.CollectBox?.Selected==request.Box)
                return new("LocalCollectBox",new LocalCollectBoxOutcome(true,account,before));
            var write=await store.PrepareCollectBoxAsync(account,before,plan,boxes,token);
            try
            {
                var character=LocalCollectBoxRules.Materialized(plan,write.ProposedAccount.Selected!);
                LocalPreparedGameplayProof.Validate(write,account,before,character,plan.Assets);
                ushort? slot=request.Action switch
                {
                    LocalCollectBoxAction.Add or LocalCollectBoxAction.Extend=>request.Slot,
                    LocalCollectBoxAction.Remove=>write.ProposedAssets.Items.Single(r=>r.Location==0&&r.Template.TemplateId==request.Item
                        &&!before.Items.Any(old=>LocalItemRules.Same(old,r))).Slot,
                    _=>null
                };
                var success=new CommandEffect("LocalCollectBox",new LocalCollectBoxOutcome(true,write.ProposedAccount,write.ProposedAssets,slot));
                return new("LocalCollectBox",Prepared:new LocalDungeonPreparedEffect(write,success,Reject("Collection commit rolled back")));
            }
            catch {write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject("Account owner is retired",true);}
        catch(LocalEntryPersistenceException e){return Reject(e.Phase);}
        catch(InvalidDataException e){return Reject(e.Message);}
    }
}
