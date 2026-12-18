using System.Collections.Immutable;

namespace Serve100.Game;

public sealed partial record LocalGameplayProfile
{
    // Character persistence follows the explicit 90CN reference policy. The
    // matched 100 client proves a selection cache, not the original DB owner.
    public byte CrystalContractSelection {get;init;}=byte.MaxValue;
}

public sealed record LocalCrystalSelectionCommand(byte Origin,byte Selection):SessionCommand;
public sealed record LocalCrystalSelectionPlan(byte Origin,byte Selection,DateTimeOffset At,
    LocalCharacter Character,LocalAssetsSnapshot Assets)
{
    public LocalChannelTownScene? TownScene {get;init;}
    public bool SpecialLobbySync {get;init;}
    public LocalDungeonState? Run {get;init;}
}
public enum LocalCrystalSelectionStatus { Selected,Replay,Rejected,LeaseLost,PersistenceFailure }
public sealed record LocalCrystalSelectionOutcome(LocalCrystalSelectionStatus Result,LocalAccountSnapshot Account,
    LocalAssetsSnapshot? Assets,string? Reason=null):IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>(Result is LocalCrystalSelectionStatus.Selected or LocalCrystalSelectionStatus.Replay)
        &&Assets is not null?[Account,Assets]:[];
}

public static class LocalCrystalContractRules
{
    // AF044 premium97 selectable-map iteration order, not equipment-ID order.
    public static readonly ImmutableArray<uint> Crystals=[3033,3034,3035,3036,3037,3262];
    public static void Validate(LocalGameplayProfile profile)=>ValidateSelection(profile.CrystalContractSelection);
    public static void ValidateSelection(byte selection)
    {if(selection>5&&selection!=byte.MaxValue)throw new InvalidDataException("Invalid crystal contract selection");}
    public static void RequireUnchanged(LocalGameplayProfile before,LocalGameplayProfile after)
    {
        Validate(before);Validate(after);
        if(before.CrystalContractSelection!=after.CrystalContractSelection)
            throw new InvalidDataException("Crystal contract selection requires its dedicated atomic proof");
    }
    public static LocalCharacter RestoreSelection(LocalCharacter character,LocalCharacter original)
        =>character with {Gameplay=character.Gameplay with {CrystalContractSelection=original.Gameplay.CrystalContractSelection}};

    public static LocalCrystalSelectionPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        byte origin,byte selection,DateTimeOffset now,LocalChannelTownScene? townScene=null,bool specialLobbySync=false,LocalDungeonState? run=null)
    {
        LocalAssetsRules.Validate(before,account);
        townScene?.RequireTown(account);
        var character=account.Selected??throw new InvalidDataException("Crystal selection needs a selected character");
        bool readyPhase=account.Phase is LocalEntryPhase.TownLoading or LocalEntryPhase.TownReady
            ||townScene is not null||run?.CurrentSharedRoom(account)==true
            ||specialLobbySync&&account.Phase==LocalEntryPhase.Selected;
        if(!before.Current(account)||!character.Gameplay.Initialized||!readyPhase)
            throw new InvalidDataException("Crystal selection needs the current initialized character");
        Validate(character.Gameplay);ValidateSelection(selection);
        if(origin>1)throw new InvalidDataException("Invalid crystal selection origin");
        if(specialLobbySync&&townScene is null&&selection!=character.Gameplay.CrystalContractSelection)
            throw new InvalidDataException("Crystal selection change requires a placed town scene");

        // Native N889 restoration can echo origin1. A saved preference remains
        // valid while inactive or out of crystals; accepting it performs no write.
        // New non-FF selections use the explicit 90CN reference policy below;
        // the 100 client alone does not prove this original-server refusal rule.
        if(selection!=character.Gameplay.CrystalContractSelection&&selection!=byte.MaxValue)
        {
            if(LocalPremiumRules.Remaining(account.Premium,LocalPremiumRules.Crystal,now)==0)
                throw new InvalidDataException("Crystal contract is inactive");
            uint template=Crystals[selection];
            if(!LocalSharedMaterialRules.TrySlot(template,out ushort slot)
                ||!LocalItemRules.All(before).Any(row=>row.Location==0&&row.Slot==slot
                    &&row.Template.TemplateId==template&&row.Template.Kind==LocalItemKind.Stackable&&row.Count>0))
                throw new InvalidDataException("The selected crystal is unavailable");
        }
        return new(origin,selection,now,
            character with {Gameplay=character.Gameplay with {CrystalContractSelection=selection}},before)
            {TownScene=townScene,SpecialLobbySync=specialLobbySync,Run=run};
    }

    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCrystalSelectionPlan plan)
    {
        var expected=Plan(account,before,plan.Origin,plan.Selection,plan.At,plan.TownScene,plan.SpecialLobbySync,plan.Run);
        if(!plan.Assets.Current(account)||!LocalItemRules.SameAssets(expected.Assets,plan.Assets)
            ||plan.Assets.LastMove!=before.LastMove
            ||!LocalAssetsRules.SameAccountFacts(account with {Selected=expected.Character},account with {Selected=plan.Character}))
            throw new InvalidDataException("Crystal selection must change only the exact current character preference");
        LocalAssetsRules.ValidateGameplayPlan(account,before,RestoreSelection(plan.Character,account.Selected!),plan.Assets);
    }
}

public sealed class LocalCrystalContractExecutor(ILocalAssetsStore store,ICommandExecutor inner,
    Func<DateTimeOffset>? clock=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalCrystalSelectionCommand selection)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalCrystalSelectionStatus status,string? reason=null)
            =>new("LocalCrystalSelection",new LocalCrystalSelectionOutcome(status,account,assets,reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalCrystalSelectionStatus.LeaseLost);
        if(account.Selected is null)return Reject(LocalCrystalSelectionStatus.Rejected,"Crystal selection needs a selected character");
        var townScene=account.Phase==LocalEntryPhase.Selected?LocalChannelTownScene.CaptureTown(context,account):null;
        var run=context.Snapshot.Get<LocalDungeonState>();
        bool specialLobbySync=account.Phase==LocalEntryPhase.Selected&&townScene is null
            &&LocalSpecialChannelRules.CanProjectAssets(account,context.Snapshot.Get<LocalChannelState>())
            &&(run is null||run.Phase==LocalDungeonPhase.Idle||run.Owner!=account.OwnerGuid
                ||run.Epoch!=account.Epoch||run.CharacterId!=account.Selected.Id)
            &&context.Snapshot.Get<LocalTownRecovery>()?.Current(account)!=true;
        try
        {
            assets=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();
            var plan=LocalCrystalContractRules.Plan(account,assets,selection.Origin,selection.Selection,
                (clock??(()=>DateTimeOffset.UtcNow))(),townScene,specialLobbySync,
                run?.CurrentSharedRoom(account,context.Snapshot)==true?run:null);
            if(plan.Selection==account.Selected.Gameplay.CrystalContractSelection)
                return Reject(LocalCrystalSelectionStatus.Replay);
            var write=await store.PrepareCrystalSelectionAsync(account,assets,plan,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,plan.Character,plan.Assets);
                var success=new CommandEffect("LocalCrystalSelection",new LocalCrystalSelectionOutcome(
                    LocalCrystalSelectionStatus.Selected,write.ProposedAccount,write.ProposedAssets));
                return new("LocalCrystalSelection",Prepared:new LocalDungeonPreparedEffect(write,success,
                    Reject(LocalCrystalSelectionStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalCrystalSelectionStatus.LeaseLost);}
        catch(LocalEntryPersistenceException error){return Reject(LocalCrystalSelectionStatus.PersistenceFailure,error.Phase);}
        catch(InvalidDataException error){return Reject(LocalCrystalSelectionStatus.Rejected,error.Message);}
    }
}
