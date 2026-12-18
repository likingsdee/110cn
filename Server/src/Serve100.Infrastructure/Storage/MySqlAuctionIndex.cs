using System.Data;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

// Independently compiled by the offline importer as well as Infrastructure.
// These rows are derived facts. Gameplay.Auction remains the only ledger.
internal static class MySqlAuctionIndex
{
    internal const string ActiveTable="local_auction_active_index",SaleTable="local_auction_sale_index";
    private const string ActiveColumns="listing_id,character_id,subtype,item_id,unit_price,expires_at,reinforcement,forge,option0,option1,option2,payload";
    private const string SaleColumns="listing_id,revision,character_id,subtype,item_id,reinforcement,amplification,forge,occurred_at,payload";
    private static readonly byte[] EmptyBytes=[];
    private sealed record Active(long Id,ushort Character,byte Subtype,uint Item,long Price,long Expires,
        byte Upgrade,byte Forge,byte Option0,byte Option1,byte Option2,byte[] Payload);
    private sealed record Sale(long Id,long Revision,ushort Character,byte Subtype,uint Item,byte Upgrade,
        byte Amplification,byte Forge,long Occurred,byte[] Payload);

    internal static bool SameState(LocalAuctionState prior,LocalAuctionState next)
        =>ReferenceEquals(prior,next)||prior==next
            ||prior.NextId==next.NextId&&prior.Market==next.Market&&prior.Listings.AsSpan().SequenceEqual(next.Listings.AsSpan())
            ||LocalAuctionRules.SameState(prior,next);

    internal static async Task RebuildAsync(MySqlConnection db,MySqlTransaction? transaction,CancellationToken token)
    {
        if(transaction is null)
        {
            await using var own=await db.BeginTransactionAsync(IsolationLevel.RepeatableRead,token);
            await RebuildAsync(db,own,token);token.ThrowIfCancellationRequested();await own.CommitAsync(CancellationToken.None);return;
        }
        using(var remove=new MySqlCommand($"DELETE FROM {ActiveTable}; DELETE FROM {SaleTable}",db,transaction))
            await remove.ExecuteNonQueryAsync(token);
        ushort cursor=0;
        while(true)
        {
            var states=await ReadStates(db,transaction,cursor,token);if(states.Count==0)break;
            using var batch=new Batch(db,transaction);
            foreach(var (character,state) in states)
            {
                foreach(var row in ActiveRows(character,state))await batch.Add(Put(db,transaction,row),token);
                foreach(var row in SaleRows(character,state))await batch.Add(Put(db,transaction,row),token);
            }
            await batch.Flush(token);cursor=states[^1].Character;
        }
        await VerifyAsync(db,transaction,token);
    }

    internal static async Task VerifyAsync(MySqlConnection db,MySqlTransaction? transaction,CancellationToken token)
    {
        if(transaction is null)
        {
            await using var own=await db.BeginTransactionAsync(IsolationLevel.RepeatableRead,isReadOnly:true,cancellationToken:token);
            await VerifyAsync(db,own,token);await own.CommitAsync(token);return;
        }
        ushort cursor=0;long activeCount=0,saleCount=0;
        while(true)
        {
            var states=await ReadStates(db,transaction,cursor,token);if(states.Count==0)break;
            ushort through=states[^1].Character;
            var expectedActive=states.SelectMany(pair=>ActiveRows(pair.Character,pair.State)).ToDictionary(row=>row.Id);
            var expectedSales=states.SelectMany(pair=>SaleRows(pair.Character,pair.State)).ToDictionary(row=>(row.Id,row.Revision));
            using(var query=new MySqlCommand($"SELECT {ActiveColumns} FROM {ActiveTable} WHERE character_id>@after AND character_id<=@through",db,transaction))
            {
                query.Parameters.AddWithValue("@after",cursor);query.Parameters.AddWithValue("@through",through);
                await using var rows=await query.ExecuteReaderAsync(token);
                while(await rows.ReadAsync(token))
                {
                    var row=ReadActive(rows);
                    if(!expectedActive.Remove(row.Id,out var expected)||!Same(expected,row))throw Drift();
                    activeCount++;
                }
            }
            using(var query=new MySqlCommand($"SELECT {SaleColumns} FROM {SaleTable} WHERE character_id>@after AND character_id<=@through",db,transaction))
            {
                query.Parameters.AddWithValue("@after",cursor);query.Parameters.AddWithValue("@through",through);
                await using var rows=await query.ExecuteReaderAsync(token);
                while(await rows.ReadAsync(token))
                {
                    var row=ReadSale(rows);
                    if(!expectedSales.Remove((row.Id,row.Revision),out var expected)||!Same(expected,row))throw Drift();
                    saleCount++;
                }
            }
            if(expectedActive.Count!=0||expectedSales.Count!=0)throw Drift();cursor=through;
        }
        using var count=new MySqlCommand($"SELECT (SELECT COUNT(*) FROM {ActiveTable}),(SELECT COUNT(*) FROM {SaleTable})",db,transaction);
        await using var result=await count.ExecuteReaderAsync(token);
        if(!await result.ReadAsync(token)||result.GetInt64(0)!=activeCount||result.GetInt64(1)!=saleCount)throw Drift();
    }

    internal static async Task WriteDeltaAsync(MySqlConnection db,MySqlTransaction transaction,ushort character,
        LocalAuctionState prior,LocalAuctionState next,CancellationToken token)
    {
        LocalAuctionRules.Validate(prior,character);LocalAuctionRules.Validate(next,character);
        var oldActive=ActiveRows(character,prior).ToDictionary(row=>row.Id);
        var active=ActiveRows(character,next).ToDictionary(row=>row.Id);
        var oldSales=SaleRows(character,prior).ToDictionary(row=>(row.Id,row.Revision));
        var sales=SaleRows(character,next).ToDictionary(row=>(row.Id,row.Revision));
        var changedActive=active.Values.Where(row=>!oldActive.TryGetValue(row.Id,out var old)||!Same(old,row)).ToArray();
        var changedSales=sales.Values.Where(row=>!oldSales.TryGetValue((row.Id,row.Revision),out var old)||!Same(old,row)).ToArray();
        using(var batch=new Batch(db,transaction))
        {
            foreach(var row in oldActive.Values.Where(row=>!active.TryGetValue(row.Id,out var kept)||!Same(row,kept)))
                await batch.Add(Delete(db,transaction,ActiveTable,row.Id,null,character),token);
            foreach(var row in oldSales.Values.Where(row=>!sales.TryGetValue((row.Id,row.Revision),out var kept)||!Same(row,kept)))
                await batch.Add(Delete(db,transaction,SaleTable,row.Id,row.Revision,character),token);
            foreach(var row in changedActive)await batch.Add(Put(db,transaction,row),token);
            foreach(var row in changedSales)await batch.Add(Put(db,transaction,row),token);
            await batch.Flush(token);
        }
        // Read back only this operation's new/changed rows. A large unrelated
        // price history is not reread for every sale or inventory operation.
        foreach(var row in changedActive)
        {
            using var query=new MySqlCommand($"SELECT {ActiveColumns} FROM {ActiveTable} WHERE listing_id=@id",db,transaction);
            query.Parameters.AddWithValue("@id",row.Id);await using var reader=await query.ExecuteReaderAsync(token);
            if(!await reader.ReadAsync(token)||!Same(row,ReadActive(reader))||await reader.ReadAsync(token))throw Drift();
        }
        foreach(var row in changedSales)
        {
            using var query=new MySqlCommand($"SELECT {SaleColumns} FROM {SaleTable} WHERE listing_id=@id AND revision=@revision",db,transaction);
            query.Parameters.AddWithValue("@id",row.Id);query.Parameters.AddWithValue("@revision",row.Revision);
            await using var reader=await query.ExecuteReaderAsync(token);
            if(!await reader.ReadAsync(token)||!Same(row,ReadSale(reader))||await reader.ReadAsync(token))throw Drift();
        }
    }

    private static async Task<List<(ushort Character,LocalAuctionState State)>> ReadStates(MySqlConnection db,MySqlTransaction tx,ushort after,CancellationToken token)
    {
        using var query=new MySqlCommand("""
            SELECT id,JSON_EXTRACT(CONVERT(gameplay_json USING utf8mb4),'$.Auction')
            FROM local_entry_characters WHERE id>@after ORDER BY id LIMIT 32
            """,db,tx);query.Parameters.AddWithValue("@after",after);
        var result=new List<(ushort,LocalAuctionState)>();await using var reader=await query.ExecuteReaderAsync(token);
        while(await reader.ReadAsync(token))
        {
            ushort character=checked((ushort)reader.GetInt64(0));
            var state=reader.IsDBNull(1)?LocalAuctionState.Empty:JsonSerializer.Deserialize<LocalAuctionState>(reader.GetString(1))
                ??throw new InvalidDataException("Auction source ledger is null");
            LocalAuctionRules.Validate(state,character);result.Add((character,state));
        }
        return result;
    }
    private static IEnumerable<Active> ActiveRows(ushort character,LocalAuctionState state)
    {
        foreach(var listing in state.Listings.Where(l=>l.Status==LocalAuctionStatus.Active))
        {
            byte[] options=listing.Item is {} item?LocalAuctionItemRules.MagicOptionIds(item).Order().ToArray():[];
            yield return new(listing.Id,character,listing.Subtype,listing.ItemId,listing.UnitPrice,listing.ExpiresAt,
                (byte)((listing.Item?.Attributes.Reinforcement??0)&31),listing.Item?.Attributes.Forge??0,
                options.ElementAtOrDefault(0),options.ElementAtOrDefault(1),options.ElementAtOrDefault(2),JsonSerializer.SerializeToUtf8Bytes(listing));
        }
    }
    private static IEnumerable<Sale> SaleRows(ushort character,LocalAuctionState state)
        =>state.Market.Sales.Select(s=>{var key=LocalAuctionPriceKey.From(s);return new Sale(s.ListingId,s.ListingRevision,character,
            s.Subtype,s.ItemId,key.Reinforcement,key.AmplificationType,key.Forge,s.OccurredAt,JsonSerializer.SerializeToUtf8Bytes(s));});
    private static bool Same(Active a,Active b)=>(a with {Payload=EmptyBytes})==(b with {Payload=EmptyBytes})&&a.Payload.AsSpan().SequenceEqual(b.Payload);
    private static bool Same(Sale a,Sale b)=>(a with {Payload=EmptyBytes})==(b with {Payload=EmptyBytes})&&a.Payload.AsSpan().SequenceEqual(b.Payload);
    private static Active ReadActive(MySqlDataReader r)=>new(r.GetInt64(0),checked((ushort)r.GetInt64(1)),r.GetByte(2),r.GetUInt32(3),
        r.GetInt64(4),r.GetInt64(5),r.GetByte(6),r.GetByte(7),r.GetByte(8),r.GetByte(9),r.GetByte(10),r.GetFieldValue<byte[]>(11));
    private static Sale ReadSale(MySqlDataReader r)=>new(r.GetInt64(0),r.GetInt64(1),checked((ushort)r.GetInt64(2)),r.GetByte(3),r.GetUInt32(4),
        r.GetByte(5),r.GetByte(6),r.GetByte(7),r.GetInt64(8),r.GetFieldValue<byte[]>(9));
    private static InvalidDataException Drift()=>new("Auction index differs from its authoritative character ledger");
    private static MySqlCommand Put(MySqlConnection db,MySqlTransaction tx,Active row)
    {
        var command=new MySqlCommand($"INSERT INTO {ActiveTable} ({ActiveColumns}) VALUES(@id,@character,@subtype,@item,@price,@expires,@upgrade,@forge,@o0,@o1,@o2,@payload)",db,tx);
        command.Parameters.AddWithValue("@id",row.Id);command.Parameters.AddWithValue("@character",row.Character);command.Parameters.AddWithValue("@subtype",row.Subtype);
        command.Parameters.AddWithValue("@item",row.Item);command.Parameters.AddWithValue("@price",row.Price);command.Parameters.AddWithValue("@expires",row.Expires);
        command.Parameters.AddWithValue("@upgrade",row.Upgrade);command.Parameters.AddWithValue("@forge",row.Forge);
        command.Parameters.AddWithValue("@o0",row.Option0);command.Parameters.AddWithValue("@o1",row.Option1);command.Parameters.AddWithValue("@o2",row.Option2);
        command.Parameters.AddWithValue("@payload",row.Payload);return command;
    }
    private static MySqlCommand Put(MySqlConnection db,MySqlTransaction tx,Sale row)
    {
        var command=new MySqlCommand($"INSERT INTO {SaleTable} ({SaleColumns}) VALUES(@id,@revision,@character,@subtype,@item,@upgrade,@amp,@forge,@occurred,@payload)",db,tx);
        command.Parameters.AddWithValue("@id",row.Id);command.Parameters.AddWithValue("@revision",row.Revision);command.Parameters.AddWithValue("@character",row.Character);
        command.Parameters.AddWithValue("@subtype",row.Subtype);command.Parameters.AddWithValue("@item",row.Item);command.Parameters.AddWithValue("@upgrade",row.Upgrade);
        command.Parameters.AddWithValue("@amp",row.Amplification);command.Parameters.AddWithValue("@forge",row.Forge);command.Parameters.AddWithValue("@occurred",row.Occurred);
        command.Parameters.AddWithValue("@payload",row.Payload);return command;
    }
    private static MySqlCommand Delete(MySqlConnection db,MySqlTransaction tx,string table,long id,long? revision,ushort character)
    {
        var command=new MySqlCommand($"DELETE FROM {table} WHERE listing_id=@id AND character_id=@character"+(revision is null?"":" AND revision=@revision"),db,tx);
        command.Parameters.AddWithValue("@id",id);command.Parameters.AddWithValue("@character",character);
        if(revision is {} rev)command.Parameters.AddWithValue("@revision",rev);return command;
    }
    private sealed class Batch(MySqlConnection db,MySqlTransaction tx):IDisposable
    {
        private static readonly Regex Parameter=new("@[a-zA-Z][a-zA-Z0-9_]*",RegexOptions.CultureInvariant);
        private readonly MySqlCommand _command=new("",db,tx);private readonly StringBuilder _sql=new();private int _count;private long _bytes;
        public async Task Add(MySqlCommand command,CancellationToken token)
        {
            using(command)
            {
                long size=command.CommandText.Length*2L+command.Parameters.Cast<MySqlParameter>().Sum(p=>p.Value is byte[] bytes?bytes.Length:32L);
                if(_count>0&&(_count>=64||_bytes+size>1024*1024))await Flush(token);
                var names=new Dictionary<string,string>();
                foreach(MySqlParameter p in command.Parameters)
                {string name=$"@b{_count}_{names.Count}";names.Add(p.ParameterName,name);_command.Parameters.Add(new MySqlParameter(name,p.MySqlDbType){Value=p.Value});}
                _sql.Append(Parameter.Replace(command.CommandText,m=>names[m.Value])).Append(";SELECT ROW_COUNT();");_count++;_bytes+=size;
            }
        }
        public async Task Flush(CancellationToken token)
        {
            if(_count==0)return;_command.CommandText=_sql.ToString();int observed=0;
            await using(var reader=await _command.ExecuteReaderAsync(token))
            {
                do
                {
                    if(reader.FieldCount==0)continue;
                    if(reader.FieldCount!=1||!await reader.ReadAsync(token)||reader.GetInt64(0)!=1||await reader.ReadAsync(token))throw Drift();
                    observed++;
                }while(await reader.NextResultAsync(token));
            }
            if(observed!=_count)throw Drift();_command.Parameters.Clear();_sql.Clear();_count=0;_bytes=0;
        }
        public void Dispose()=>_command.Dispose();
    }
}
