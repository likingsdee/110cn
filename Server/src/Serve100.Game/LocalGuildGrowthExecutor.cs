using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalGuildGrowthCommand(ushort Opcode,uint Argument=0,ushort Sequence=0,long? NativeRequestPosition=null,bool? NativeRequestIsNew=null):SessionCommand
{
    public string? NativeInput {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ushort? ExpectedMemberCapacity {get;init;}
    [System.Text.Json.Serialization.JsonIgnore]
    public DateTimeOffset? HallTime {get;init;}
}
public sealed record LocalGuildGrowthSnapshot(LocalGuildSnapshot Guild,LocalGuildProgressState Progress,LocalGuildCargoSnapshot Cargo);
public interface ILocalGuildGrowthStore:ILocalGuildStore
{
    ValueTask<LocalGuildGrowthSnapshot> ReadGuildGrowthAsync(LocalAccountSnapshot expected,CancellationToken token);
    ValueTask<IPreparedLocalGuildGrowthWrite> PrepareGuildGrowthAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalGuildGrowthSnapshot snapshot,LocalGuildGrowthCommand command,LocalGuildGrowthDefinition definition,CancellationToken token);
}
public interface IPreparedLocalGuildGrowthWrite:IPreparedLocalAssetsWrite
{
    LocalGuildSnapshot Guild {get;}
    LocalGuildProgressState Progress {get;}
    LocalGuildCargoSnapshot Cargo {get;}
    LocalGuildGrowthStatus ResultKind {get;}
    uint ResultValue {get;}
}
public enum LocalGuildGrowthStatus {Changed,Replayed,Rejected,LeaseLost,PersistenceFailure}
public sealed record LocalGuildGrowthOutcome(LocalGuildGrowthStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets=null,
    LocalGuildSnapshot? Guild=null,LocalGuildProgressState? Progress=null,LocalGuildCargoSnapshot? Cargo=null,uint ResultValue=0,
    bool Apply=false,string? Reason=null):IModuleOutcome
{
    public bool CargoChanged {get;init;}
    public bool PersonalChanged {get;init;}
    public LocalGuildHallView? Hall {get;init;}
    public LocalGuildGuardianRequirements? GuardianRequirements {get;init;}
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Apply&&Assets is not null&&Cargo is not null&&Account.Selected is {} character
        ?character.Gameplay.Guild?.Grade is >=1 and <=4
            ?[Account,Assets,new LocalGuildCargoViewing(Account.OwnerGuid,Account.Epoch,character.Id,Cargo)]
            :[Account,Assets]:[];
}
public static partial class LocalGuildGrowthRules
{
    public static string SourceKey(LocalAccountSnapshot account,LocalGuildGrowthCommand request)
    {
        if(account.OwnerGuid==Guid.Empty||account.Epoch<0||account.Selected is not {Id:>0} actor
            ||request.NativeRequestPosition is not {} position||position<0||unchecked((ushort)position)!=request.Sequence)
            throw new InvalidDataException("Guild growth requires a complete current owner and extended native request position");
        return FormattableString.Invariant($"guild-growth:{account.OwnerGuid:N}:{account.Epoch}:{actor.Id}:{request.Opcode}:{position}");
    }
    public static bool SameRequest(LocalGuildGrowthCommand a,LocalGuildGrowthCommand b)
        =>(a with{NativeRequestIsNew=null,HallTime=null})==(b with{NativeRequestIsNew=null,HallTime=null});
    public static LocalGuildGrowthPlan CreatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalGuildGrowthSnapshot before,
        LocalGuildGrowthCommand request,LocalGuildGrowthDefinition definition)
    {
        if(request.ExpectedMemberCapacity is {} expected&&(request.Opcode!=753
            ||!definition.Contents.TryGetValue(request.Argument,out var content)||content.Type!=6||content.Value!=expected))
            throw new InvalidDataException("Guild member expansion differs from its complete requested capacity and resource content");
        return request.Opcode switch
        {
            753=>BuyContent(account,assets,before.Guild,before.Progress,before.Cargo,request.Argument,definition),
            265 when request.Argument==0=>UpgradeCargo(account,assets,before.Guild,before.Progress,before.Cargo,definition),
            346=>DonateGold(account,assets,before.Guild,before.Progress,request.Argument,definition),
            1762 when request.Argument==GuildGuardianNpc&&request.HallTime is {} now
                =>UpgradeGuardian(account,assets,before.Guild,before.Progress,definition,now),
            _=>throw new InvalidDataException("Guild growth payment rule is not yet verified for this command")
        };
    }
    public static void ValidatePrepared(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalGuildGrowthSnapshot before,
        LocalGuildGrowthCommand request,LocalGuildGrowthDefinition definition,IPreparedLocalGuildGrowthWrite write)
    {
        if(write.ResultKind is not (LocalGuildGrowthStatus.Changed or LocalGuildGrowthStatus.Replayed))
            throw new InvalidDataException("Guild growth writer omitted its committed result kind");
        LocalAssetsRules.Validate(write.ProposedAssets,write.ProposedAccount);
        RequireMember(write.ProposedAccount,write.Guild,write.Progress);
        if(write.ProposedAccount.OwnerGuid!=account.OwnerGuid||write.ProposedAccount.Epoch!=account.Epoch
            ||write.ProposedAccount.Selected?.Id!=account.Selected!.Id||write.Guild.Id!=before.Guild.Id||write.Cargo.GuildId!=write.Guild.Id
            ||write.Cargo.Revision<0||write.Cargo.Items.IsDefault||write.Cargo.Capacity>definition.MaximumCargoCapacity
            ||write.Cargo.Items.Length>write.Cargo.Capacity||write.Cargo.Items.Any(i=>i.Slot>=write.Cargo.Capacity))
            throw new InvalidDataException("Guild growth writer changed its authorized owner or cargo");
        if(write.ResultKind==LocalGuildGrowthStatus.Replayed)
        {
            if(!LocalAssetsRules.SameAccountFacts(account,write.ProposedAccount)||!LocalItemRules.SameAssets(assets,write.ProposedAssets)
                ||assets.LastMove!=write.ProposedAssets.LastMove)
                throw new InvalidDataException("Guild growth replay changed current personal facts");
            return;
        }
        if(request.NativeRequestIsNew==false)throw new InvalidDataException("Old guild growth frame has no committed receipt");
        var plan=CreatePlan(account,assets,before,request,definition);
        if(plan.Character==account.Selected&&LocalItemRules.SameAssets(assets,plan.Assets))
        {
            if(!LocalAssetsRules.SameAccountFacts(account,write.ProposedAccount)||!LocalItemRules.SameAssets(assets,write.ProposedAssets)
                ||assets.LastMove!=write.ProposedAssets.LastMove)
                throw new InvalidDataException("Guild-only growth changed personal facts or their revision");
        }
        else LocalPreparedGameplayProof.Validate(write,account,assets,plan.Character,plan.Assets);
        var cargo=plan.CargoCapacityNext is {} capacity?before.Cargo with{Revision=checked(before.Cargo.Revision+1),Capacity=capacity}:before.Cargo;
        if(!LocalGuildLifecycleRules.SameGuild(before.Guild,write.Guild)||!LocalGuildGrowthRules.Same(plan.Progress,write.Progress)
            ||!LocalGuildCargoRules.Same(cargo,write.Cargo))
            throw new InvalidDataException("Guild growth writer changed its exact resource-paid plan");
    }
}
public sealed class LocalGuildGrowthExecutor(ILocalGuildGrowthStore store,ILocalAssetsStore assetsStore,ILocalGuildGrowthCatalog catalog,
    ICommandExecutor inner):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalGuildGrowthCommand request)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        CommandEffect Result(LocalGuildGrowthStatus status,string? reason=null)=>new("LocalGuildGrowth",new LocalGuildGrowthOutcome(status,account,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Result(LocalGuildGrowthStatus.LeaseLost);
        try
        {
            if(request.Opcode is not (73 or 265 or 346 or 753 or 1762))throw new InvalidDataException("Unsupported guild growth command");
            _=LocalGuildGrowthRules.SourceKey(account,request);
            if(!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>())
                ||context.Snapshot.Get<LocalPlayerTradeState>() is {Active:true})
                return Result(LocalGuildGrowthStatus.Rejected,"Guild growth requires a ready town owner without an active trade");
            var snapshot=await store.ReadGuildGrowthAsync(account,token);
            LocalGuildGrowthRules.RequireMember(account,snapshot.Guild,snapshot.Progress);
            var assets=await assetsStore.ReadAssetsAsync(account,token);
            if(context.Snapshot.Get<LocalAssetsSnapshot>() is {} previous&&previous.Current(account)&&LocalItemRules.SameAssets(previous,assets))
                assets=assets with{LastMove=previous.LastMove};
            // The store checks its permanent receipt before replanning. A
            // successful repeat must remain readable after the first payment.
            if(request.Opcode==1762)request=request with{HallTime=DateTimeOffset.UtcNow};
            var write=await store.PrepareGuildGrowthAsync(account,assets,snapshot,request,catalog.Definition,token);
            try
            {
                LocalGuildGrowthRules.ValidatePrepared(account,assets,snapshot,request,catalog.Definition,write);
                var success=new CommandEffect("LocalGuildGrowth",new LocalGuildGrowthOutcome(write.ResultKind,write.ProposedAccount,
                    write.ProposedAssets,write.Guild,write.Progress,write.Cargo,write.ResultValue,true)
                {Hall=request.HallTime is {} hallTime?LocalGuildGrowthRules.Hall(write.Progress,catalog.Definition,hallTime):null,
                    PersonalChanged=request.Opcode is 265 or 346,
                    CargoChanged=request.Opcode==265||request.Opcode==753&&catalog.Definition.Contents.TryGetValue(request.Argument,out var content)&&content.Type==4});
                return new("LocalGuildGrowth",Prepared:new LocalDungeonPreparedEffect(write,success,
                    Result(LocalGuildGrowthStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Result(LocalGuildGrowthStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Result(LocalGuildGrowthStatus.PersistenceFailure,ex.Phase);}
        catch(LocalGuildGuardianRequirementException ex)
        {
            return new("LocalGuildGrowth",new LocalGuildGrowthOutcome(LocalGuildGrowthStatus.Rejected,account,Reason:ex.Message)
                {GuardianRequirements=ex.Requirements});
        }
        catch(InvalidDataException ex){return Result(LocalGuildGrowthStatus.Rejected,ex.Message);}
        catch(OverflowException){return Result(LocalGuildGrowthStatus.Rejected,"Guild growth value overflow");}
    }
}
