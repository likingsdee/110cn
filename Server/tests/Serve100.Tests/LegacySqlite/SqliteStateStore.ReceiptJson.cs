using System.Buffers;
using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore
{
    // One exact-byte memo per store; it is never owner or COMMIT evidence.
    // A normal long-lived character already exceeds the former8 MiB limit.
    // Keep the exact-byte memo bounded while covering that observed history;
    // crossing this limit still uses the lossless full-content fallback.
    private const int ReceiptJsonByteLimit=32*1024*1024;
    private const int ReceiptJsonBlockSize=64*1024;
    private const int ReceiptJsonSegmentLimit=128;
    private static readonly byte[] ReceiptJsonWhitespace=Encoding.ASCII.GetBytes(new string(' ',ReceiptJsonBlockSize));
    private sealed record ReceiptJson(ImmutableArray<ReadOnlyMemory<byte>> Segments,int Length,int End,int RetainedBytes,
        ImmutableDictionary<string,LocalRewardReceipt> Values);
    private sealed record ReceiptJsonWrite(byte[]? Utf8,int? PrefixLength=null,bool InPlace=false);
    private ReceiptJson? _receiptJson;

    private async Task<SqliteConnection> OpenAssetsDatabase(CancellationToken token)
    {
        var db=await OpenLocal(token);
        try
        {
            // Bounded, read-only page mapping avoids repeatedly reading a large
            // receipt through SQLite's smaller page cache. Connection disposal
            // releases it; writes and synchronous COMMIT retain their settings.
            using var map=db.CreateCommand();map.CommandText="PRAGMA mmap_size=67108864";
            await map.ExecuteNonQueryAsync(token);return db;
        }
        catch{db.Dispose();throw;}
    }

    private (ImmutableDictionary<string,LocalRewardReceipt> Values,ReceiptJson? Memo) ReadReceiptJson(SqliteConnection db,SqliteTransaction transaction,
        long characterId,CancellationToken token)
    {
        var cached=Volatile.Read(ref _receiptJson);
        if(cached is not null)
        {
            // Incremental read also supports TEXT. Compare the durable UTF-8
            // without binding or copying the whole history into another value.
            using var blob=new SqliteBlob(db,"local_character_receipts","receipts_json",characterId,readOnly:true);
            if(blob.Length==cached.Length)
            {
                byte[] buffer=ArrayPool<byte>.Shared.Rent(ReceiptJsonBlockSize);
                try
                {
                    bool same=true;
                    foreach(var segment in cached.Segments)
                    {
                        int offset=0;
                        while(offset<segment.Length)
                        {
                            token.ThrowIfCancellationRequested();
                            int count=Math.Min(buffer.Length,segment.Length-offset);
                            blob.ReadExactly(buffer.AsSpan(0,count));
                            if(!buffer.AsSpan(0,count).SequenceEqual(segment.Span.Slice(offset,count))){same=false;break;}
                            offset+=count;
                        }
                        if(!same)break;
                    }
                    if(same)return(cached.Values,cached);
                }
                finally{ArrayPool<byte>.Shared.Return(buffer);}
            }
        }
        using var query=db.CreateCommand();query.Transaction=transaction;
        query.CommandText="SELECT receipts_json FROM local_character_receipts WHERE character_id=$id";
        query.Parameters.AddWithValue("$id",characterId);
        token.ThrowIfCancellationRequested();
        return ReadReceiptJson((string)(query.ExecuteScalar()??throw new LocalEntryLeaseException()));
    }

    private (ImmutableDictionary<string,LocalRewardReceipt> Values,ReceiptJson? Memo) ReadReceiptJson(string text)
    {
        var values=JsonSerializer.Deserialize<ImmutableDictionary<string,LocalRewardReceipt>>(text)
            ??throw new InvalidDataException("Saved reward receipts are absent");
        byte[] utf8=Encoding.UTF8.GetBytes(text);
        var memo=RememberReceiptJson(new([utf8],utf8.Length,Array.LastIndexOf(utf8,(byte)'}'),utf8.Length,values));return(values,memo);
    }

    private ReceiptJsonWrite WriteReceiptJson(ImmutableDictionary<string,LocalRewardReceipt> values,ReceiptJson? cached)
    {
        if(cached is not null && cached.Values.Count<=values.Count
            && cached.Values.All(pair=>values.TryGetValue(pair.Key,out var value)&&LocalItemRules.SameReceipt(pair.Value,value)))
        {
            if(cached.Values.Count==values.Count)return new(null);
            if(cached.Segments.Length<ReceiptJsonSegmentLimit)
            {
                var additions=values.Where(pair=>!cached.Values.ContainsKey(pair.Key)).ToDictionary();
                byte[] tail=JsonSerializer.SerializeToUtf8Bytes(additions);
                int start=cached.Values.Count==0?1:0;
                if(start==0)tail[0]=(byte)',';
                int end=checked(cached.End+tail.Length-start-1),length=PaddedReceiptLength(checked(end+1));
                byte[] suffix=new byte[length-cached.End];tail.AsSpan(start).CopyTo(suffix);
                suffix.AsSpan(tail.Length-start).Fill((byte)' ');
                var segments=ImmutableArray.CreateBuilder<ReadOnlyMemory<byte>>();int remaining=cached.End;
                foreach(var segment in cached.Segments)
                {
                    int count=Math.Min(remaining,segment.Length);if(count==0)break;
                    segments.Add(segment[..count]);remaining-=count;
                }
                segments.Add(tail.AsMemory(start));
                if(length>end+1)segments.Add(ReceiptJsonWhitespace.AsMemory(0,length-end-1));
                RememberReceiptJson(new(segments.ToImmutable(),length,end,checked(cached.RetainedBytes+tail.Length),values));
                // SQLite appends to the already revalidated bytes in this same
                // transaction. No full-history managed allocation or binding.
                return new(suffix,cached.End,length==cached.Length);
            }
        }
        byte[] encoded=JsonSerializer.SerializeToUtf8Bytes(values);
        byte[] utf8=new byte[PaddedReceiptLength(encoded.Length)];encoded.CopyTo(utf8,0);
        utf8.AsSpan(encoded.Length).Fill((byte)' ');
        RememberReceiptJson(new([utf8],utf8.Length,encoded.Length-1,utf8.Length,values));return new(utf8);
    }

    private static int PaddedReceiptLength(int length)=>length<=ReceiptJsonByteLimit
        ?checked((length+ReceiptJsonBlockSize-1)/ReceiptJsonBlockSize*ReceiptJsonBlockSize):length;

    private static bool TryWriteReceiptSuffix(SqliteConnection db,SqliteTransaction transaction,long character,
        ReceiptJsonWrite value,CancellationToken token)
    {
        if(!value.InPlace||value.Utf8 is null||value.PrefixLength is not {} prefix)return false;
        // Incremental writes have no UPDATE trigger semantics. Preserve every
        // custom observer/index by retaining the ordinary SQL path when present.
        using(var schema=db.CreateCommand())
        {
            schema.Transaction=transaction;
            schema.CommandText="""
                SELECT EXISTS(SELECT 1 FROM sqlite_schema WHERE tbl_name='local_character_receipts'
                    AND type IN ('trigger','index') AND sql IS NOT NULL)
                    OR EXISTS(SELECT 1 FROM sqlite_temp_schema WHERE tbl_name='local_character_receipts'
                    AND type IN ('trigger','index') AND sql IS NOT NULL)
                """;
            token.ThrowIfCancellationRequested();
            if(Convert.ToInt64(schema.ExecuteScalar())!=0)return false;
        }
        // The complete old bytes were checked in this writer transaction. Do
        // not resize: a length boundary retains the normal SQL append path.
        using(var blob=new SqliteBlob(db,"local_character_receipts","receipts_json",character,readOnly:false))
        {
            if(blob.Length!=checked(prefix+value.Utf8.Length))throw new LocalEntryLeaseException();
            token.ThrowIfCancellationRequested();blob.Position=prefix;blob.Write(value.Utf8);
        }
        // Blob IO preserves the TEXT storage class but does not run SQL CHECK.
        // Apply that same native JSON validation before the existing full-byte
        // readback and prepared COMMIT; malformed content cannot be published.
        using var valid=db.CreateCommand();valid.Transaction=transaction;
        valid.CommandText="SELECT typeof(receipts_json)='text' AND json_valid(receipts_json) FROM local_character_receipts WHERE character_id=$id";
        valid.Parameters.AddWithValue("$id",character);token.ThrowIfCancellationRequested();
        if(Convert.ToInt64(valid.ExecuteScalar())!=1)throw new InvalidDataException("Stored receipt history is not valid JSON text");
        return true;
    }

    // 副本回执（dungeon-death/room-clear/pickup/passive/settlement/free-card…）按局累积且
    // 永不清理：单个角色回执曾涨到 33MB，超过 ReceiptJsonByteLimit 后每次读取都要完整
    // 反序列化（服务端打满一个核心、客户端延迟）。保存时只保留最近 N 局的副本回执，
    // 其它非副本回执（任务/商店/通讯等）全部保留。
    private const int RetainedDungeonRuns=8;
    // 只有历史回执确实过大（约 20k 条 / ≳30MB）才裁剪；日常小存档完全不受影响。
    private const int ReceiptPruneThreshold=20000;
    private static ImmutableDictionary<string,LocalRewardReceipt> PruneReceipts(ImmutableDictionary<string,LocalRewardReceipt> values)
    {
        if(values.Count<=ReceiptPruneThreshold)return values;
        const string prefix="dungeon-";
        var runs=new Dictionary<Guid,long>();
        foreach(var (key,receipt) in values)
            if(key.StartsWith(prefix,StringComparison.Ordinal)&&KeyRun(key) is {} run)
                runs[run]=Math.Max(receipt.Revision,runs.GetValueOrDefault(run));
        if(runs.Count<=RetainedDungeonRuns)return values;
        var keep=runs.OrderByDescending(pair=>pair.Value).Take(RetainedDungeonRuns).Select(pair=>pair.Key).ToHashSet();
        var builder=ImmutableDictionary.CreateBuilder<string,LocalRewardReceipt>();
        foreach(var pair in values)
            if(!pair.Key.StartsWith(prefix,StringComparison.Ordinal)||KeyRun(pair.Key) is not {} run||keep.Contains(run))
                builder[pair.Key]=pair.Value;
        return builder.ToImmutable();
    }
    private static Guid? KeyRun(string key)
    {
        foreach(string part in key.Split(':'))
            if(Guid.TryParseExact(part,"N",out var run)&&run!=Guid.Empty)return run;
        return null;
    }    private void SaveReceiptJson(SqliteConnection db,SqliteTransaction tx,long character,
        ImmutableDictionary<string,LocalRewardReceipt> values,ReceiptJson? before,CancellationToken token)
    {
        var pruned=PruneReceipts(values);
        // 裁剪后不再是旧内容的超集：强制全量重写，避免增量追加把旧键留在磁盘上。
        var write=WriteReceiptJson(pruned,ReferenceEquals(pruned,values)?before:null);
        if(write.Utf8 is null||TryWriteReceiptSuffix(db,tx,character,write,token))return;
        using var update=db.CreateCommand();update.Transaction=tx;
        string payload=write.PrefixLength.HasValue
            ?"CAST(substr(CAST(receipts_json AS BLOB),1,$prefix)||$json AS TEXT)":"CAST($json AS TEXT)";
        update.CommandText=$"UPDATE local_character_receipts SET receipts_json={payload} WHERE character_id=$id";
        update.Parameters.AddWithValue("$id",character);update.Parameters.AddWithValue("$json",write.Utf8);
        if(write.PrefixLength is {} prefix)update.Parameters.AddWithValue("$prefix",prefix);
        token.ThrowIfCancellationRequested();if(update.ExecuteNonQuery()!=1)throw new LocalEntryLeaseException();
    }

    private ReceiptJson? RememberReceiptJson(ReceiptJson value)
    {
        var memo=value.RetainedBytes<=ReceiptJsonByteLimit && value.Length<=ReceiptJsonByteLimit?value:null;
        Volatile.Write(ref _receiptJson,memo);return memo;
    }
}
