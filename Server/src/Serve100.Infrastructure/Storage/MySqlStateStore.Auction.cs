using System.Collections.Immutable;
using System.Data;
using System.Text.Json;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore : ILocalAuctionStore
{
    private ILocalAuctionPolicy? _auctionPolicy;
    public void BindAuctionPolicy(ILocalAuctionPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        var previous=Interlocked.CompareExchange(ref _auctionPolicy,policy,null);
        if(previous is not null&&!ReferenceEquals(previous,policy))throw new InvalidOperationException("Auction resource policy is already bound");
    }
    public async Task<ImmutableArray<LocalAuctionListingView>> ReadAuctionListingsAsync(CancellationToken token)
        =>(await ReadAuctionBookAsync(null,false,token)).Listings;
    public Task<LocalAuctionBook> ReadAuctionBookAsync(uint? itemId,CancellationToken token)
        =>ReadAuctionBookAsync(itemId,true,token);
    private async Task<LocalAuctionBook> ReadAuctionBookAsync(uint? itemId,bool includeSales,CancellationToken token)
    {
        try
        {
            await using var db=await _factory.OpenAsync(token);
            using var command=db.CreateCommand();command.CommandText="""
                SELECT account,id,name,JSON_EXTRACT(CONVERT(gameplay_json USING utf8mb4),'$.Auction')
                FROM local_entry_characters WHERE JSON_EXTRACT(CONVERT(gameplay_json USING utf8mb4),'$.Auction') IS NOT NULL
                """;
            if(itemId is {} item)
            {
                command.CommandText+=" AND (JSON_CONTAINS(JSON_EXTRACT(CONVERT(gameplay_json USING utf8mb4),'$.Auction.Listings[*].ItemId'),CAST(@item AS JSON))"
                    +" OR JSON_CONTAINS(JSON_EXTRACT(CONVERT(gameplay_json USING utf8mb4),'$.Auction.Market.Sales[*].ItemId'),CAST(@item AS JSON)))";
                command.Parameters.AddWithValue("@item",item.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
            command.CommandText+=" ORDER BY id";
            await using var reader=await command.ExecuteReaderAsync(token);
            var result=ImmutableArray.CreateBuilder<LocalAuctionListingView>();
            var sales=ImmutableArray.CreateBuilder<LocalAuctionSale>();
            while(await reader.ReadAsync(token))
            {
                var state=JsonSerializer.Deserialize<LocalAuctionState>(reader.GetString(3))??throw new InvalidDataException("Auction profile is absent");
                ushort id=checked((ushort)reader.GetInt64(1));LocalAuctionRules.Validate(state,id);
                string account=ReadLocalUtf8(reader,0),name=reader.GetString(2);
                foreach(var listing in state.Listings)
                    if(itemId is null||listing.ItemId==itemId)result.Add(new(account,id,name,listing));
                if(includeSales)
                    sales.AddRange(itemId is null?state.Market.Sales:state.Market.Sales.Where(s=>s.ItemId==itemId));
            }
            return new(result.ToImmutable(),sales.ToImmutable());
        }
        catch(MySqlException error){token.ThrowIfCancellationRequested();throw new LocalEntryPersistenceException("AuctionQuery",error);}
    }
    public async Task<ImmutableArray<LocalAuctionExpiryCandidate>> ReadDueAuctionListingsAsync(long now,long afterListingId,CancellationToken token)
    {
        try
        {
            await using var db=await _factory.OpenAsync(token);
            using var command=db.CreateCommand();command.CommandText="""
                SELECT character_id,listing_id FROM local_auction_active_index
                WHERE listing_id>@after AND expires_at<=@now
                ORDER BY listing_id LIMIT @limit
                """;
            command.Parameters.AddWithValue("@after",afterListingId);
            command.Parameters.AddWithValue("@now",now);
            command.Parameters.AddWithValue("@limit",LocalAuctionRules.ExpiryBatchSize);
            await using var reader=await command.ExecuteReaderAsync(token);
            var due=ImmutableArray.CreateBuilder<LocalAuctionExpiryCandidate>();
            while(await reader.ReadAsync(token))
                due.Add(new(checked((ushort)reader.GetInt64(0)),reader.GetInt64(1)));
            return due.ToImmutable();
        }
        catch(MySqlException error){token.ThrowIfCancellationRequested();throw new LocalEntryPersistenceException("AuctionQuery",error);}
    }
    public async Task<LocalSocialCharacter?> FindAuctionSellerAsync(ushort characterId,CancellationToken token)
    {
        try
        {
            await using var db=await _factory.OpenAsync(token);
            await using var tx=await db.BeginTransactionAsync(IsolationLevel.RepeatableRead,isReadOnly:true,cancellationToken:token);
            string? name=null;
            using(var command=db.CreateCommand())
            {
                command.Transaction=tx;command.CommandText="SELECT account FROM local_entry_characters WHERE id=@id";command.Parameters.AddWithValue("@id",characterId);
                var value=await command.ExecuteScalarAsync(token);if(value is byte[] bytes)name=StrictUtf8.GetString(bytes);else if(value is not null&&value!=DBNull.Value)name=Convert.ToString(value,System.Globalization.CultureInfo.InvariantCulture);
            }
            if(name is null){await tx.CommitAsync(token);return null;}
            var account=await ReadLocalSnapshot(db,tx,token,name);var character=account.Characters.SingleOrDefault(c=>c.Id==characterId)
                ??throw new InvalidDataException("Auction seller changed within its read snapshot");
            LocalAuctionRules.Validate(character.Gameplay.Auction,characterId);
            await tx.CommitAsync(token);return new(account,character);
        }
        catch(MySqlException error){token.ThrowIfCancellationRequested();throw new LocalEntryPersistenceException("AuctionQuery",error);}
    }
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareAuctionAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalAuctionPlan plan,ILocalAuctionPolicy policy,CancellationToken token)
    {
        if(!ReferenceEquals(Volatile.Read(ref _auctionPolicy),policy))throw new InvalidDataException("Auction policy differs from the bound resource source");
        var prepared=await PrepareGameplayChangeCore(account,before,plan.Character,plan.Assets,null,token,auction:plan,auctionPolicy:policy,townScene:plan.TownScene);
        try{LocalAuctionRules.ValidatePrepared(account,before,plan,prepared);return prepared;}catch{prepared.Dispose();throw;}
    }
    public async ValueTask<IPreparedLocalAuctionExpiryWrite> PrepareAuctionExpiryAsync(LocalSocialParticipant owner,ushort characterId,
        long listingId,ILocalAuctionPolicy policy,long now,CancellationToken token)
    {
        if(!ReferenceEquals(Volatile.Read(ref _auctionPolicy),policy))throw new InvalidDataException("Auction policy differs from the bound resource source");
        var character=owner.Account.Characters.SingleOrDefault(c=>c.Id==characterId)??throw new InvalidDataException("Auction expiry character is absent");
        var changed=LocalAuctionRules.CloseCharacter(character,listingId,true,policy,now);
        MySqlWriteTransaction? write=null;
        try
        {
            write=await _lease.BeginWriteAsync(token);await LockLocalAccountAsync(write,owner.Account.Account,token);
            await LockAssetCharactersAsync(write,characterId,null,token);
            var current=await ReadSocialLocked(write,owner,token);
            var currentCharacter=current.Account.Characters.Single(c=>c.Id==characterId);
            var verified=LocalAuctionRules.CloseCharacter(currentCharacter,listingId,true,policy,now);
            if(!LocalAuctionRules.SamePlannedCharacter(changed,verified))throw new LocalEntryLeaseException();
            var next=MaterializeSocial(current,new(changed,current.Assets),()=>throw new InvalidDataException("Expiry cannot allocate a new instance identity"));
            await SaveSocialCharacter(write,current.Account,next.Character,next.Participant.Assets,token);
            var saved=await ReadLocalSnapshot(write.Connection,write.Transaction,token,owner.Account.Account);
            await VerifySocialSaved(write,next.Participant,saved,token);token.ThrowIfCancellationRequested();
            return new AuctionExpiryWrite(write,next.Participant);
        }
        catch(Exception error)
        {
            DisposeFailedLocalWrite(write,error);token.ThrowIfCancellationRequested();
            if(error is MySqlException)throw new LocalEntryPersistenceException("AuctionExpiryPrepare",error);throw;
        }
    }
    private sealed class AuctionExpiryWrite(MySqlWriteTransaction write,LocalSocialParticipant proposed):IPreparedLocalAuctionExpiryWrite
    {
        public LocalSocialParticipant Proposed=>proposed;
        public void Commit()=>write.Commit();
        public void Dispose()=>write.Dispose();
    }
}
