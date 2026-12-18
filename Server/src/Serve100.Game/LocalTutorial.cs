using System.Collections.Immutable;
namespace Serve100.Game;

// Null is the historical direct-town policy. Only newly created, resource-backed
// characters receive this value; loading an old save never adds a tutorial.
public sealed record LocalTutorialProgress(uint Dungeon,string ResourceHash,LocalTownPoint ReturnPoint,bool Completed=false);
public sealed record LocalTutorialDefinition(byte Job,LocalDungeonDefinition Dungeon,LocalTownPoint ReturnPoint,string Hash);
public interface ILocalTutorialCatalog { LocalTutorialDefinition? Get(byte job); }
public sealed record LocalTutorialCompleteCommand:SessionCommand;
public sealed record LocalTutorialFinishRunCommand(Guid RunId):SessionCommand;
public sealed record LocalTutorialCompletionPlan(LocalCharacter Character,LocalAssetsSnapshot Assets,LocalTutorialDefinition Definition);
public sealed record LocalTutorialOutcome(bool Completed,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,string? Reason=null):IModuleOutcome
{
    public string Status=>Completed?"TutorialCompleted":"TutorialRejected";
    public ImmutableArray<IModuleState> StateChanges=>Completed&&Assets is not null?
        [Account,Assets,LocalDungeonState.Empty,LocalDungeonSettlementState.Empty,LocalDungeonPendingConfirmationState.Empty,LocalTownRecovery.Empty]:[];
}
public static class LocalTutorialRules
{
    public const int Gate=65534;
    public static bool Pending(LocalCharacter c)=>c.Gameplay.Tutorial is {Completed:false};
    public static LocalTutorialDefinition? Match(LocalCharacter c,ILocalTutorialCatalog? catalog)
    {
        if(c.Gameplay.Tutorial is not {Completed:false} progress)return null;
        var definition=catalog?.Get(c.Job);
        if(definition is null||definition.Job!=c.Job||definition.Dungeon.Id!=progress.Dungeon
            ||definition.Hash!=progress.ResourceHash||definition.ReturnPoint!=progress.ReturnPoint)
            throw new InvalidDataException("Tutorial resources differ from this character's frozen opening");
        return definition;
    }
    public static LocalTutorialCompletionPlan Complete(LocalAccountSnapshot account,LocalAssetsSnapshot assets,ILocalTutorialCatalog catalog)
    {
        LocalAssetsRules.Validate(assets,account);
        var c=account.Selected??throw new InvalidDataException("Tutorial has no selected character");
        var definition=Match(c,catalog)??throw new InvalidDataException("Tutorial is not pending");
        var p=definition.ReturnPoint;
        var next=c with {Town=p.Town,Area=p.Area,X=p.X,Y=p.Y,Direction=p.Direction,State=0,RoomReturnPoint=null,
            Gameplay=c.Gameplay with {Tutorial=c.Gameplay.Tutorial! with {Completed=true}}};
        return new(next,assets,definition);
    }
    public static void RequireClearedOpening(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalTutorialDefinition definition,
        LocalDungeonState run,Guid runId)
    {
        if(runId==Guid.Empty||run.RunId!=runId||!run.Current(account)||run.Gate!=Gate||run.Phase!=LocalDungeonPhase.Ready
            ||run.Definition!=definition.Dungeon||run.Room is not {} room
            ||room.X!=definition.Dungeon.BossX||room.Y!=definition.Dungeon.BossY
            ||!run.ClearedRooms.Contains((room.X,room.Y))||!room.Monsters.Any(m=>m.BlocksRoom)
            ||!LocalDungeonCombatRules.RoomCleared(run,room))
            throw new InvalidDataException("Opening terminal room is not committed clear");
        // Opening maps may have no type3 boss. Use the frozen terminal room
        // and real death receipts, without changing ordinary clear eligibility.
        ushort first=LocalDungeonNavigation.ActorBase(run);
        bool committedClear=false;
        for(int i=0;i<room.Monsters.Length;i++)
            if(room.Monsters[i].BlocksRoom)
                committedClear|=LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,room,checked((ushort)(first+i))).RoomCleared;
        if(!committedClear)throw new InvalidDataException("Opening terminal clear receipt is missing");
    }
    public static LocalCharacter Restore(LocalCharacter next,LocalCharacter before)=>next with
        {Town=before.Town,Area=before.Area,X=before.X,Y=before.Y,Direction=before.Direction,State=before.State,RoomReturnPoint=before.RoomReturnPoint,
            Gameplay=next.Gameplay with {Tutorial=before.Gameplay.Tutorial}};
    public static void Validate(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalTutorialCompletionPlan plan)
    {
        var catalog=new Single(plan.Definition);var expected=Complete(account,assets,catalog);
        if(!LocalAssetsRules.SameAccountFacts(account with {Selected=expected.Character},account with {Selected=plan.Character})
            ||!LocalItemRules.SameAssets(expected.Assets,plan.Assets))throw new InvalidDataException("Tutorial completion changes unrelated facts");
    }
    private sealed class Single(LocalTutorialDefinition value):ILocalTutorialCatalog
    {public LocalTutorialDefinition? Get(byte job)=>job==value.Job?value:null;}
}
public sealed class LocalTutorialExecutor(ILocalEntryStore entryStore,ILocalAssetsStore assetsStore,ILocalTutorialCatalog catalog,
    ILocalTownRoutes towns,ICommandExecutor inner):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        var account=context.Snapshot.Get<LocalAccountSnapshot>();
        if(command is not (LocalTutorialCompleteCommand or LocalTutorialFinishRunCommand) && (command is not (LocalDungeonSelectCommand or LocalDungeonEnterCommand)||account?.Selected is not {} selected||!LocalTutorialRules.Pending(selected)))
            return await inner.ExecuteAsync(command,context,token);
        if(account?.Selected is not {} c||!LocalEntryRules.Owns(account,context.SessionId))throw new LocalEntryLeaseException();
        var assets=await assetsStore.ReadAssetsAsync(account,token);
        CommandEffect Reject(string reason)=>command is LocalDungeonSelectCommand or LocalDungeonEnterCommand
            ?new("LocalTutorial",new LocalDungeonOutcome(LocalDungeonStatus.Rejected,account,context.Snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty,Reason:reason))
            :new("LocalTutorial",new LocalTutorialOutcome(false,account,assets,reason));
        try
        {
            if(account.Phase is not (LocalEntryPhase.Selected or LocalEntryPhase.TownLoading or LocalEntryPhase.TownReady)
                ||context.Snapshot.Get<LocalChannelState>() is {Kind:not LocalChannelKind.Town})
                return Reject("Tutorial requires the selected ordinary game channel");
            var definition=LocalTutorialRules.Match(c,catalog)??throw new InvalidDataException("No pending tutorial");
            // Real C16 keeps the frozen-opening validation and rejection boundary;
            // only the existing dungeon executor may commit admission/fatigue.
            if(command is LocalDungeonEnterCommand)return await inner.ExecuteAsync(command,context,token);
            if(command is LocalDungeonSelectCommand request)
            {
                if(request.Target!=definition.Dungeon.Id)return Reject("Complete or skip the opening before selecting another dungeon");
                var run=context.Snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty;
                if(run.Current(account)&&run.Phase is LocalDungeonPhase.Loading or LocalDungeonPhase.Ready)
                    return run.Gate==LocalTutorialRules.Gate&&run.Definition?.Id==definition.Dungeon.Id
                        ?new("LocalTutorial",new LocalDungeonOutcome(LocalDungeonStatus.SelectorAcknowledged,account,run))
                        :Reject("A different run is active");
                if(account.Phase is not (LocalEntryPhase.Selected or LocalEntryPhase.TownLoading or LocalEntryPhase.TownReady))return Reject("Tutorial selection is outside gameplay entry");
                var next=new LocalDungeonState(account.OwnerGuid,account.Epoch,c.Id,LocalDungeonPhase.Selecting,LocalTutorialRules.Gate,[definition.Dungeon.Id]);
                if(account.Phase==LocalEntryPhase.TownReady)
                {
                    _=await entryStore.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,token);
                    return new("LocalTutorial",new LocalDungeonOutcome(LocalDungeonStatus.SelectorAcknowledged,account,next,true));
                }
                var write=await entryStore.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady},false,token);
                try
                {
                    if(!assets.Current(write.Proposed))throw new InvalidDataException("Tutorial selection changes inventory identity");
                    return new("LocalTutorial",Prepared:new Admission(write,new("LocalTutorial",new LocalDungeonOutcome(LocalDungeonStatus.SelectorAcknowledged,write.Proposed,next,true){Assets=assets}),Reject("Tutorial admission rolled back")));
                }
                catch{write.Dispose();throw;}
            }
            if(command is LocalTutorialFinishRunCommand finish)
                LocalTutorialRules.RequireClearedOpening(account,assets,definition,context.Snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty,finish.RunId);
            if(!towns.AllowsPosition(c,definition.ReturnPoint)||towns.IsRoom(definition.ReturnPoint.Town,definition.ReturnPoint.Area))
                return Reject("Tutorial return point is unavailable");
            var plan=LocalTutorialRules.Complete(account,assets,catalog);
            var completion=await assetsStore.PrepareTutorialCompletionAsync(account,assets,plan,token);
            try
            {
                LocalPreparedGameplayProof.Validate(completion,account,assets,plan.Character,plan.Assets);
                var success=new CommandEffect("LocalTutorial",new LocalTutorialOutcome(true,completion.ProposedAccount,completion.ProposedAssets));
                return new("LocalTutorial",Prepared:new LocalDungeonPreparedEffect(completion,success,Reject("Tutorial completion rolled back")));
            }
            catch{completion.Dispose();throw;}
        }
        catch(InvalidDataException ex){return Reject(ex.Message);}
        catch(LocalEntryPersistenceException ex){return Reject("Tutorial transaction failed: "+ex.Phase);}
    }
    private sealed class Admission(IPreparedLocalEntryWrite write,CommandEffect success,CommandEffect rolledBack):IPreparedCommandEffect
    {
        private int disposed;
        public CommandEffect Success=>success;
        public CommandEffect? Commit(){try{write.Commit();return null;}catch(LocalEntryPersistenceException){Dispose();return rolledBack;}}
        public void Dispose(){if(Interlocked.Exchange(ref disposed,1)==0)write.Dispose();}
    }
}
