using System.Text;
using System.Text.Json;

namespace Serve100.Game;

/// <summary>Decorates validated ordinary free-card claims and timeouts for the four daily resource dungeons.</summary>
public sealed class LocalBlackPurgatoryDailyRewardExecutor(ILocalAssetsStore store,ILocalBlackExileRewardCatalog catalog,
    ICommandExecutor inner,Func<DateTimeOffset>? utcNow=null,Func<uint,uint>? entropy=null,bool unlimitedChallenges=false):ICommandExecutor
{
    // GameplayExecutor creates one instance per serialized GameSession.
    private const int MaximumPlanBytes=2*1024*1024;
    private sealed class Pending(Guid owner,long epoch,ushort character,LocalDungeonState run,string proof)
    {
        public Guid Owner {get;}=owner;
        public long Epoch {get;}=epoch;
        public ushort Character {get;}=character;
        public Guid Run {get;}=run.RunId;
        public string Scene {get;}=run.Definition!.ResourceHash;
        public byte Difficulty {get;}=run.Definition!.Difficulty;
        public string Proof {get;}=proof;
        public LocalBlackExileRewardPlan? Reward {get;set;}
        public DateTimeOffset PlannedAt {get;set;}
    }
    private Pending? _pending;
    public static bool Supported(uint id)=>id is 100000522 or 100000523 or 100000524 or 100000525;

    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        var account=context.Snapshot.Get<LocalAccountSnapshot>();var run=context.Snapshot.Get<LocalDungeonState>();
        Cleanup(context.SessionId,account,run);
        var effect=await inner.ExecuteAsync(command,context,token);
        if(command is not (LocalDungeonFreeCardCommand or LocalDungeonCardTimeoutCommand)||run?.Definition is not {} definition||!Supported(definition.Id)
            ||effect.Outcome is not LocalDungeonSettlementOutcome {Result:LocalDungeonSettlementStatus.FreeCard} validated)
            return effect;
        CommandEffect Fail(LocalDungeonSettlementStatus status,string reason)=>new("LocalDungeonSettlement",
            validated with {Result=status,Account=account??validated.Account,Run=run,Settlement=context.Snapshot.Get<LocalDungeonSettlementState>(),
                Assets=null,Apply=false,Reason=reason});
        if(effect.Prepared is not null)
        {effect.Prepared.Dispose();return Fail(LocalDungeonSettlementStatus.Rejected,"Daily reward cannot overlap an ordinary prepared card");}
        if(account?.Selected is null||!LocalEntryRules.Owns(account,context.SessionId)||!run.Current(account))
            return Fail(LocalDungeonSettlementStatus.LeaseLost,"Daily reward owner or current run is retired");
        try
        {
            var before=validated.Assets??await store.ReadAssetsAsync(account,token);LocalAssetsRules.Validate(before,account);
            var entry=LocalDungeonSettlementRules.ReadEntry(account,before,run);
            var result=LocalDungeonSettlementRules.ReadResult(before,run,entry);
            if(result.FreeCardReward is not null||result.OculusReward is not null||result.SpecialReward is not null
                ||result.CompletionReward is not null||validated.Settlement is not {ResultSent:true,LayoutSent:true})
                throw new InvalidDataException("Daily reward lacks its sole ordinary native card and permanent result");
            string proof=JsonSerializer.Serialize(new {Version="LocalBlackPurgatoryDailyFormalResult/v1",run.RunId,
                run.Owner,run.Epoch,run.CharacterId,run.Gate,run.Seed,run.ActorFirst,definition.Id,definition.MazeIndex,
                definition.Difficulty,definition.ResourceHash,Entry=before.Receipts[LocalDungeonSettlementRules.EntryKey(run)],
                Result=before.Receipts[LocalDungeonSettlementRules.ResultKey(run)]});
            string key=LocalBlackExileRewardRules.ClaimKey(run.RunId);
            if(before.Receipts.TryGetValue(key,out var saved))
            {
                LocalBlackExileRewardClaimInput input;
                try {input=JsonSerializer.Deserialize<LocalBlackExileRewardClaimInput>(saved.Input)??throw new InvalidDataException("Daily reward replay input is absent");}
                catch(JsonException error){throw new InvalidDataException("Daily reward replay input is malformed",error);}
                var replay=LocalBlackExileRewardRules.PlanClaim(account,before,run.RunId,run,input.Reward,
                    (utcNow??(()=>DateTimeOffset.UtcNow))(),proof);
                _pending=null;return new("LocalDungeonSettlement",validated with {Account=account,Assets=replay.Assets,Apply=true});
            }
            var pending=Freeze(context.SessionId,account,run,proof);
            var claim=LocalBlackExileRewardRules.PlanClaim(account,before,run.RunId,run,pending.Reward!,pending.PlannedAt,proof);
            if(claim.Ordinal==0)
            {_pending=null;return new("LocalDungeonSettlement",validated with {Account=account,Assets=before,Apply=true});}
            var write=await store.PrepareGameplayChangeAsync(account,before,claim.Character,claim.Assets,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,before,claim.Character,claim.Assets);
                var actual=LocalBlackExileRewardRules.PlanClaim(write.ProposedAccount,write.ProposedAssets,run.RunId,
                    run,pending.Reward!,pending.PlannedAt,proof);
                if(actual.Ordinal!=claim.Ordinal||!ReferenceEquals(actual.Assets,write.ProposedAssets))
                    throw new InvalidDataException("Prepared daily reward omitted its unique frozen entitlement");
                var success=new CommandEffect("LocalDungeonSettlement",validated with {Account=write.ProposedAccount,
                    Assets=write.ProposedAssets,Apply=true});
                return new("LocalDungeonSettlement",Prepared:new Prepared(write,success,
                    Fail(LocalDungeonSettlementStatus.PersistenceFailure,"Daily reward transaction rolled back"),()=>_pending=null));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Fail(LocalDungeonSettlementStatus.LeaseLost,"Daily reward owner or revision changed");}
        catch(LocalEntryPersistenceException error){return Fail(LocalDungeonSettlementStatus.PersistenceFailure,error.Phase);}
        catch(InvalidDataException error){return Fail(LocalDungeonSettlementStatus.Rejected,error.Message);}
        catch(NotSupportedException error){return Fail(LocalDungeonSettlementStatus.Rejected,error.Message);}
    }

    private Pending Freeze(Guid owner,LocalAccountSnapshot account,LocalDungeonState run,string proof)
    {
        if(_pending is {} retained)
        {
            if(retained.Owner!=owner||retained.Run!=run.RunId||retained.Epoch!=account.Epoch||retained.Character!=account.Selected!.Id
                ||retained.Scene!=run.Definition!.ResourceHash||retained.Difficulty!=run.Definition.Difficulty||retained.Proof!=proof
                ||retained.Reward is null)throw new InvalidDataException("Daily reward changed its retained frozen source");
            return retained;
        }
        var pending=new Pending(owner,account.Epoch,account.Selected!.Id,run,proof);_pending=pending;
        try
        {
            var now=(utcNow??(()=>DateTimeOffset.UtcNow))();
            uint Random(uint upper)=>entropy is null?checked((uint)System.Random.Shared.NextInt64(upper)):entropy(upper);
            var reward=catalog.Plan(run.Definition!,0,Random,now) with {UnlimitedChallenges=unlimitedChallenges};
            int bytes=checked(Encoding.UTF8.GetByteCount(proof)+JsonSerializer.SerializeToUtf8Bytes(reward).Length);
            if(bytes>MaximumPlanBytes)throw new InvalidDataException("Daily reward frozen plan exceeds its owner byte budget");
            pending.Reward=reward;pending.PlannedAt=now;
            return pending;
        }
        catch{_pending=null;throw;}
    }
    private void Cleanup(Guid owner,LocalAccountSnapshot? account,LocalDungeonState? run)
    {
        if(_pending is {} pending&&(pending.Owner!=owner||account?.Epoch!=pending.Epoch
            ||account?.Selected?.Id!=pending.Character||run?.RunId!=pending.Run||run?.Owner!=owner
            ||run.Definition?.ResourceHash!=pending.Scene||run.Definition?.Difficulty!=pending.Difficulty))_pending=null;
    }
    private sealed class Prepared(IPreparedLocalAssetsWrite write,CommandEffect success,CommandEffect failure,Action committed):IPreparedCommandEffect
    {
        public CommandEffect Success=>success;
        public CommandEffect? Commit()
        {try{write.Commit();committed();return null;}catch(LocalEntryPersistenceException){return failure;}}
        public void Dispose()=>write.Dispose();
    }
}
