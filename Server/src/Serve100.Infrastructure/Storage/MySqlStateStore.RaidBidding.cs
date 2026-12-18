using System.Collections.Immutable;
using System.Data;
using System.Text.Json;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore:ILocalRaidBiddingStore
{
    private ILocalRaidBiddingSourceCatalog? _raidBiddingCatalog;
    private LocalRaidBiddingDividendPolicy? _raidBiddingDividendPolicy;
    public void BindRaidBiddingCatalog(ILocalRaidBiddingSourceCatalog catalog,LocalRaidBiddingDividendPolicy policy)
    {
        if(!Enum.IsDefined(policy))throw new ArgumentOutOfRangeException(nameof(policy));
        _raidBiddingCatalog=catalog;_raidBiddingDividendPolicy=policy;
    }
    public async ValueTask<IPreparedLocalRaidBiddingWrite> PrepareRaidBiddingCreationAsync(LocalRaidBiddingCreation request,CancellationToken token)
    {
        var proposed=LocalRaidBiddingRules.Create(request,_raidBiddingCatalog??throw new InvalidOperationException("Auction source catalog is not bound"))
            ??throw new InvalidDataException("This final source has no eligible auction");
        var leaseUse=PinRaidRuntime();MySqlWriteTransaction? write=null;
        try
        {
            write=await _lease.BeginWriteAsync(token);var db=write.Connection;var tx=write.Transaction;
            await LockRaidMembersAsync(write,proposed.Members.Select(member=>(member.Account,member.Uid)),token);
            var completion=await ReadRaidCompletion(db,tx,proposed.RaidId,proposed.StageIndex,token);
            if(completion?.Manifest!=request.Completion.Manifest)throw new InvalidDataException("Auction lacks the exact durable final completion");
            await VerifyCompletionEntitlements(db,tx,completion,token);
            var old=await ReadBidding(db,tx,proposed.RaidId,token,locking:true);
            if(old is not null)
            {
                using var original=db.CreateCommand();original.Transaction=tx;
                original.CommandText="SELECT creation_json FROM local_raid_bidding_auctions WHERE raid_id=@raid";original.Parameters.AddWithValue("@raid",proposed.RaidId.ToString("N"));
                if(await original.ExecuteScalarAsync(token) as string!=LocalRaidRewardRules.Freeze(proposed))throw new InvalidDataException("Auction creation conflicts with its original frozen source draw or policy");
                return new BiddingWrite(write,old,true,leaseUse);
            }
            using var insert=db.CreateCommand();insert.Transaction=tx;
            insert.CommandText="INSERT INTO local_raid_bidding_auctions(raid_id,revision,phase,creation_json,auction_json) VALUES(@raid,@revision,@phase,@json,@json)";
            BiddingState(insert,proposed);await insert.ExecuteNonQueryAsync(token);
            token.ThrowIfCancellationRequested();return new BiddingWrite(write,proposed,false,leaseUse);
        }
        catch(Exception error){try{DisposeFailedLocalWrite(write,error);}finally{leaseUse.Dispose();}if(error is MySqlException)throw new LocalEntryPersistenceException("RaidBiddingCreate",error);throw;}
    }
    private async Task FreezeFinalBidding(MySqlConnection db,MySqlTransaction tx,LocalRaidRewardCompletionRequest request,
        LocalRaidRewardCompletion completion,CancellationToken token)
    {
        if(_raidBiddingCatalog is null||_raidBiddingDividendPolicy is not {} policy
            ||completion.StageIndex!=request.Runtime.Reservation.Program.Stages.Max(stage=>stage.WireIndex))return;
        var auction=LocalRaidBiddingRules.Create(new(request.Runtime,completion,policy),_raidBiddingCatalog);
        if(auction is null)return;
        using var insert=db.CreateCommand();insert.Transaction=tx;
        insert.CommandText="INSERT INTO local_raid_bidding_auctions(raid_id,revision,phase,creation_json,auction_json) VALUES(@raid,@revision,@phase,@json,@json)";
        BiddingState(insert,auction);await insert.ExecuteNonQueryAsync(token);
    }
    public async Task<LocalRaidBiddingAuction?> ReadRaidBiddingAsync(Guid raidId,CancellationToken token)
    {
        try
        {
            using var db=await _factory.OpenAsync(token);using var tx=await db.BeginTransactionAsync(IsolationLevel.RepeatableRead,isReadOnly:true,cancellationToken:token);
            var result=await ReadBidding(db,tx,raidId,token);if(result is not null)await VerifyBiddingGold(db,tx,result,token);
            token.ThrowIfCancellationRequested();tx.Commit();return result;
        }
        catch(MySqlException error){throw new LocalEntryPersistenceException("RaidBiddingRead",error);}
    }
    public async Task<ImmutableArray<LocalRaidBiddingAuction>> ReadActiveRaidBiddingsPageAsync(Guid? afterRaidId,CancellationToken token)
    {
        try
        {
            using var db=await _factory.OpenAsync(token);using var tx=await db.BeginTransactionAsync(IsolationLevel.RepeatableRead,isReadOnly:true,cancellationToken:token);
            using var read=db.CreateCommand();read.Transaction=tx;
            read.CommandText="SELECT raid_id,revision,phase,auction_json FROM local_raid_bidding_auctions WHERE phase<>3"
                +(afterRaidId is null?"":" AND raid_id>@after")+" ORDER BY raid_id LIMIT 64";
            if(afterRaidId is {} after)read.Parameters.AddWithValue("@after",after.ToString("N"));
            var result=ImmutableArray.CreateBuilder<LocalRaidBiddingAuction>();
            using(var rows=await read.ExecuteReaderAsync(token))while(await rows.ReadAsync(token))result.Add(DecodeBidding(rows.GetString(0),rows.GetInt64(1),rows.GetInt32(2),rows.GetString(3)));
            foreach(var auction in result)await VerifyBiddingGold(db,tx,auction,token);
            token.ThrowIfCancellationRequested();tx.Commit();return result.ToImmutable();
        }
        catch(MySqlException error){throw new LocalEntryPersistenceException("RaidBiddingPage",error);}
    }
    public async ValueTask<IPreparedLocalRaidBiddingBidWrite> PrepareRaidBiddingBidAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalRaidBiddingAuction expected,LocalRaidBiddingIntent intent,CancellationToken token)
    {
        var leaseUse=PinRaidRuntime();MySqlWriteTransaction? write=null;
        try
        {
            write=await _lease.BeginWriteAsync(token);var db=write.Connection;var tx=write.Transaction;
            await LockRaidMembersAsync(write,expected.Members.Select(member=>(member.Account,member.Uid)),token);
            var current=await ReadLocalSnapshot(db,tx,token,account.Account);FenceAssets(current,account);
            if(intent.Account!=account.Account||intent.Uid!=account.Selected?.Id||intent.Owner!=account.OwnerGuid||intent.Epoch!=account.Epoch)
                throw new LocalEntryLeaseException();
            var assets=await ReadAssets(db,tx,current,token);if(!LocalItemRules.SameAssets(assets,before))throw new LocalEntryLeaseException();
            var auction=await ReadBidding(db,tx,expected.RaidId,token,locking:true)??throw new InvalidDataException("Auction is absent");
            if(!SameBidding(auction,expected))throw new LocalRaidBiddingRejectedException("拍品价格已更新，请重新出价。");
            var transition=LocalRaidBiddingRules.Bid(auction,intent,before.Gold,_clock.GetUtcNow());
            var proposed=LocalRaidBiddingRules.Debit(account,before,transition);
            if(transition.Replay)return new BiddingBidWrite(new BiddingUnchangedAssets(write,account,before),transition,leaseUse);
            var joined=await PrepareGameplayChangeCore(account,before,account.Selected!,proposed,null,token,sharedWrite:write);
            await SaveBidding(db,tx,transition,token);await InsertBiddingCredits(db,tx,transition.Credits,token);
            await VerifyBiddingGold(db,tx,transition.After,token);
            token.ThrowIfCancellationRequested();return new BiddingBidWrite(joined,transition,leaseUse);
        }
        catch(Exception error){try{DisposeFailedLocalWrite(write,error);}finally{leaseUse.Dispose();}if(error is MySqlException)throw new LocalEntryPersistenceException("RaidBiddingBid",error);throw;}
    }
    public async ValueTask<IPreparedLocalRaidBiddingWrite> PrepareRaidBiddingAdvanceAsync(LocalRaidBiddingAuction expected,CancellationToken token)
    {
        var leaseUse=PinRaidRuntime();MySqlWriteTransaction? write=null;
        try
        {
            write=await _lease.BeginWriteAsync(token);var db=write.Connection;var tx=write.Transaction;
            await LockRaidMembersAsync(write,expected.Members.Select(member=>(member.Account,member.Uid)),token);
            var current=await ReadBidding(db,tx,expected.RaidId,token,locking:true)??throw new InvalidDataException("Auction is absent");
            if(!SameBidding(current,expected))throw new LocalRaidBiddingRejectedException("竞拍状态已更新。");
            var transition=LocalRaidBiddingRules.Advance(current,_clock.GetUtcNow());
            if(!ReferenceEquals(transition.After,current))
            {await SaveBidding(db,tx,transition,token);await InsertBiddingCredits(db,tx,transition.Credits,token);}
            await VerifyBiddingGold(db,tx,transition.After,token);
            token.ThrowIfCancellationRequested();return new BiddingWrite(write,transition.After,ReferenceEquals(transition.After,current),leaseUse);
        }
        catch(Exception error){try{DisposeFailedLocalWrite(write,error);}finally{leaseUse.Dispose();}if(error is MySqlException)throw new LocalEntryPersistenceException("RaidBiddingAdvance",error);throw;}
    }
    public Task<bool> HasPendingRaidBiddingCreditAsync(LocalAccountSnapshot account,CancellationToken token)
        =>HasPendingRaidEntitlementAsync(account,
            "SELECT 1 FROM local_raid_bidding_credits WHERE account=a.account AND character_id=a.selected_id AND claimed=0",
            "RaidBiddingCreditProbe",token);
    public async Task<ImmutableArray<LocalRaidBiddingCredit>> ReadRaidBiddingCreditsPageAsync(LocalAccountSnapshot expected,string? afterKey,CancellationToken token)
    {
        try
        {
            using var db=await _factory.OpenAsync(token);using var tx=await db.BeginTransactionAsync(IsolationLevel.RepeatableRead,isReadOnly:true,cancellationToken:token);
            var account=await ReadLocalSnapshot(db,tx,token,expected.Account);FenceAssets(account,expected);
            using var read=db.CreateCommand();read.Transaction=tx;
            read.CommandText="SELECT credit_key,credit_json,claimed FROM local_raid_bidding_credits WHERE account=@account AND character_id=@uid AND claimed=0"
                +(afterKey is null?"":" AND credit_key>@after")+" ORDER BY credit_key LIMIT 64";
            read.Parameters.AddWithValue("@account",expected.Account);read.Parameters.AddWithValue("@uid",expected.Selected!.Id);
            if(afterKey is not null)read.Parameters.AddWithValue("@after",afterKey);
            var result=ImmutableArray.CreateBuilder<LocalRaidBiddingCredit>();
            using(var rows=await read.ExecuteReaderAsync(token))while(await rows.ReadAsync(token))
            {
                var credit=DecodeBiddingCredit(rows.GetString(0),rows.GetString(1),rows.GetInt32(2));
                if(credit.Account!=expected.Account||credit.Uid!=expected.Selected.Id)throw new InvalidDataException("Auction entitlement owner differs from its durable key");
                result.Add(credit);
            }
            token.ThrowIfCancellationRequested();tx.Commit();return result.ToImmutable();
        }
        catch(MySqlException error){throw new LocalEntryPersistenceException("RaidBiddingCreditsRead",error);}
    }
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareRaidBiddingCreditClaimAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalRaidBiddingCredit expected,CancellationToken token)
    {
        var leaseUse=PinRaidRuntime();MySqlWriteTransaction? write=null;
        try
        {
            write=await _lease.BeginWriteAsync(token);var db=write.Connection;var tx=write.Transaction;
            await LockRaidMembersAsync(write,[(account.Account,expected.Uid)],token);
            var current=await ReadLocalSnapshot(db,tx,token,account.Account);FenceAssets(current,account);
            var stock=await ReadAssets(db,tx,current,token);
            if(!LocalItemRules.SameAssets(stock,before))throw new LocalEntryLeaseException();
            using var read=db.CreateCommand();read.Transaction=tx;read.CommandText="SELECT credit_key,credit_json,claimed FROM local_raid_bidding_credits WHERE credit_key=@key FOR UPDATE";
            read.Parameters.AddWithValue("@key",expected.Key);LocalRaidBiddingCredit credit;
            using(var row=await read.ExecuteReaderAsync(token))
            {if(!await row.ReadAsync(token))throw new InvalidDataException("Auction entitlement is absent");credit=DecodeBiddingCredit(row.GetString(0),row.GetString(1),row.GetInt32(2));}
            if(LocalRaidRewardRules.Freeze(credit with {Claimed=false})!=LocalRaidRewardRules.Freeze(expected with {Claimed=false}))
                throw new InvalidDataException("Auction claim changes its frozen permanent entitlement");
            var proposed=LocalRaidBiddingRules.Claim(account,before,credit);
            if(credit.Claimed)return new RaidLeasedAssetsWrite(new BiddingUnchangedAssets(write,account,before),leaseUse);
            var joined=await PrepareGameplayChangeCore(account,before,account.Selected!,proposed,null,token,sharedWrite:write);
            using var mark=db.CreateCommand();mark.Transaction=tx;mark.CommandText="UPDATE local_raid_bidding_credits SET claimed=1 WHERE credit_key=@key AND account=@account AND character_id=@uid AND claimed=0 AND credit_json=@json";
            mark.Parameters.AddWithValue("@key",credit.Key);mark.Parameters.AddWithValue("@account",account.Account);mark.Parameters.AddWithValue("@uid",credit.Uid);
            mark.Parameters.AddWithValue("@json",LocalRaidRewardRules.Freeze(credit with {Claimed=false}));
            if(await mark.ExecuteNonQueryAsync(token)!=1)throw new InvalidDataException("Auction entitlement changed during claim");
            token.ThrowIfCancellationRequested();return new RaidLeasedAssetsWrite(joined,leaseUse);
        }
        catch(Exception error){try{DisposeFailedLocalWrite(write,error);}finally{leaseUse.Dispose();}if(error is MySqlException)throw new LocalEntryPersistenceException("RaidBiddingClaim",error);throw;}
    }
    private static async Task<LocalRaidBiddingAuction?> ReadBidding(MySqlConnection db,MySqlTransaction tx,Guid id,CancellationToken token,bool locking=false)
    {
        using var read=db.CreateCommand();read.Transaction=tx;
        read.CommandText="SELECT raid_id,revision,phase,auction_json FROM local_raid_bidding_auctions WHERE raid_id=@raid"+(locking?" FOR UPDATE":"");
        read.Parameters.AddWithValue("@raid",id.ToString("N"));using var row=await read.ExecuteReaderAsync(token);
        return await row.ReadAsync(token)?DecodeBidding(row.GetString(0),row.GetInt64(1),row.GetInt32(2),row.GetString(3)):null;
    }
    private static LocalRaidBiddingAuction DecodeBidding(string id,long revision,int phase,string json)
    {
        var auction=JsonSerializer.Deserialize<LocalRaidBiddingAuction>(json)??throw new InvalidDataException("Missing auction JSON");
        LocalRaidBiddingRules.Validate(auction);
        if(auction.RaidId.ToString("N")!=id||auction.Revision!=revision||(int)auction.Phase!=phase||LocalRaidRewardRules.Freeze(auction)!=json)
            throw new InvalidDataException("Auction canonical manifest differs from its durable identity");
        return auction;
    }
    private static LocalRaidBiddingCredit DecodeBiddingCredit(string key,string json,int claimed)
    {
        var credit=JsonSerializer.Deserialize<LocalRaidBiddingCredit>(json)??throw new InvalidDataException("Missing auction credit JSON");
        LocalRaidBiddingRules.ValidateCredit(credit);
        if(key!=credit.Key||credit.Claimed||claimed is not (0 or 1)||LocalRaidRewardRules.Freeze(credit)!=json)throw new InvalidDataException("Auction credit canonical identity differs");
        return credit with {Claimed=claimed==1};
    }
    private static async Task SaveBidding(MySqlConnection db,MySqlTransaction tx,LocalRaidBiddingTransition transition,CancellationToken token)
    {
        using var update=db.CreateCommand();update.Transaction=tx;
        update.CommandText="UPDATE local_raid_bidding_auctions SET revision=@revision,phase=@phase,auction_json=@json WHERE raid_id=@raid AND revision=@beforeRevision AND auction_json=@before";
        BiddingState(update,transition.After);update.Parameters.AddWithValue("@beforeRevision",transition.Before.Revision);
        update.Parameters.AddWithValue("@before",LocalRaidRewardRules.Freeze(transition.Before));
        if(await update.ExecuteNonQueryAsync(token)!=1)throw new InvalidDataException("Auction revision or original intention changed");
    }
    private static void BiddingState(MySqlCommand command,LocalRaidBiddingAuction auction)
    {
        command.Parameters.AddWithValue("@raid",auction.RaidId.ToString("N"));command.Parameters.AddWithValue("@revision",auction.Revision);
        command.Parameters.AddWithValue("@phase",(int)auction.Phase);command.Parameters.AddWithValue("@json",LocalRaidRewardRules.Freeze(auction));
    }
    private static async Task InsertBiddingCredits(MySqlConnection db,MySqlTransaction tx,ImmutableArray<LocalRaidBiddingCredit> credits,CancellationToken token)
    {
        foreach(var credit in credits)
        {
            LocalRaidBiddingRules.ValidateCredit(credit);using var insert=db.CreateCommand();insert.Transaction=tx;
            insert.CommandText="INSERT INTO local_raid_bidding_credits(credit_key,raid_id,character_id,account,kind,gold,claimed,credit_json) VALUES(@key,@raid,@uid,@account,@kind,@gold,0,@json)";
            insert.Parameters.AddWithValue("@key",credit.Key);insert.Parameters.AddWithValue("@raid",credit.RaidId.ToString("N"));insert.Parameters.AddWithValue("@uid",credit.Uid);
            insert.Parameters.AddWithValue("@account",credit.Account);insert.Parameters.AddWithValue("@kind",(int)credit.Kind);insert.Parameters.AddWithValue("@gold",credit.Reward.Wallet.Gold);
            insert.Parameters.AddWithValue("@json",LocalRaidRewardRules.Freeze(credit));await insert.ExecuteNonQueryAsync(token);
        }
    }
    private static async Task VerifyBiddingGold(MySqlConnection db,MySqlTransaction tx,LocalRaidBiddingAuction auction,CancellationToken token)
    {
        using var sum=db.CreateCommand();sum.Transaction=tx;sum.CommandText="SELECT COALESCE(SUM(gold),0) FROM local_raid_bidding_credits WHERE raid_id=@raid";
        sum.Parameters.AddWithValue("@raid",auction.RaidId.ToString("N"));long credited=Convert.ToInt64(await sum.ExecuteScalarAsync(token));
        long held=auction.Current.Settled?0:auction.Current.HighestPrice;
        if(auction.Intents.Sum(receipt=>receipt.Debit)!=checked(credited+held))throw new InvalidDataException("Auction Gold debits, permanent credits and current escrow do not conserve value");
    }
    private static bool SameBidding(LocalRaidBiddingAuction first,LocalRaidBiddingAuction second)=>LocalRaidRewardRules.Freeze(first)==LocalRaidRewardRules.Freeze(second);
    private sealed class BiddingWrite(MySqlWriteTransaction write,LocalRaidBiddingAuction auction,bool replay,IDisposable leaseUse)
        :RaidWrite(write,leaseUse),IPreparedLocalRaidBiddingWrite
    {public LocalRaidBiddingAuction Auction=>auction;public bool Replay=>replay;}
    private sealed class BiddingBidWrite(IPreparedLocalAssetsWrite write,LocalRaidBiddingTransition transition,IDisposable leaseUse)
        :IPreparedLocalRaidBiddingBidWrite
    {
        private readonly RaidLeasedAssetsWrite _inner=new(write,leaseUse);
        public LocalRaidBiddingTransition Transition=>transition;public LocalAccountSnapshot ProposedAccount=>_inner.ProposedAccount;
        public LocalAssetsSnapshot ProposedAssets=>_inner.ProposedAssets;
        public LocalBattlePassGameplayProgress? BattlePassProgress=>_inner.BattlePassProgress;
        public void Commit()=>_inner.Commit();public void Dispose()=>_inner.Dispose();
    }
    private sealed class BiddingUnchangedAssets(MySqlWriteTransaction write,LocalAccountSnapshot account,LocalAssetsSnapshot assets):IPreparedLocalAssetsWrite
    {
        public LocalAccountSnapshot ProposedAccount=>account;public LocalAssetsSnapshot ProposedAssets=>assets;
        public void Commit()=>write.Commit();public void Dispose()=>write.Dispose();
    }
}
