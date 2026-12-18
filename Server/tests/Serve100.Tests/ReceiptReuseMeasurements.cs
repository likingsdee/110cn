using System.Diagnostics;
using System.Text.Json;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Tests;

// SQL payload reads are observed independently at the connector boundary.
// Timings include completion of the real command or its complete route response.
internal sealed class ReceiptReuseMeasurements : IDisposable
{
    internal sealed record Sample(string Operation,double Milliseconds,int SqlExecutions,int HistoryReads,int SuffixReads,bool Completed);
    private readonly ActivityListener _listener;
    private readonly List<Sample> _samples=[];
    private int _queries,_history,_suffix;
    private bool _active;
    private readonly string _name;
    internal ReceiptReuseMeasurements(string name)
    {
        _name=name;
        _listener=new()
        {
            ShouldListenTo=source=>source.Name=="MySqlConnector",
            Sample=(ref ActivityCreationOptions<ActivityContext> _)=>ActivitySamplingResult.AllDataAndRecorded,
            SampleUsingParentId=(ref ActivityCreationOptions<string> _)=>ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped=activity=>
            {
                if(!_active||activity.OperationName!="Execute")return;
                Interlocked.Increment(ref _queries);
                string sql=(activity.GetTagItem("db.query.text")??activity.GetTagItem("db.statement")) as string??"";
                if(sql.Contains("SELECT receipts_json FROM local_character_receipts",StringComparison.OrdinalIgnoreCase))
                    Interlocked.Increment(ref _history);
                if(sql.Contains("AND append_no>@number ORDER BY append_no",StringComparison.OrdinalIgnoreCase))
                    Interlocked.Increment(ref _suffix);
            }
        };
        ActivitySource.AddActivityListener(_listener);
    }
    internal async Task<Sample> Measure(string operation,Func<Task> action)
    {
        _queries=0;_history=0;_suffix=0;_active=true;bool complete=false;var watch=Stopwatch.StartNew();
        try{await action();complete=true;}
        finally
        {
            watch.Stop();_active=false;
            _samples.Add(new(operation,watch.Elapsed.TotalMilliseconds,_queries,_history,_suffix,complete));
            Console.WriteLine($"RECEIPT_REUSE operation={operation} elapsedMs={watch.Elapsed.TotalMilliseconds:F3} sql={_queries} historyReads={_history} suffixReads={_suffix} complete={complete}");
        }
        return _samples[^1];
    }
    internal static async Task<int> SeedOversizedHistory(MySqlConnection db,long character)
    {
        string body=new('H',65000);
        var values=Enumerable.Range(0,590).ToDictionary(i=>$"synthetic-receipt-reuse:{i}",
            i=>new LocalRewardReceipt($"synthetic-receipt-reuse:{i}",body,"unchanged",1));
        byte[] bytes=JsonSerializer.SerializeToUtf8Bytes(values);
        Check.True(bytes.Length>36*1024*1024,"The regression history must exceed the observed 36MiB profile and the 32MiB LRU");
        await ReceiptHistoryTestData.ReplaceAsync(db,character,bytes);
        Console.WriteLine($"RECEIPT_REUSE historyBytes={bytes.Length}");
        return bytes.Length;
    }
    internal static async Task AppendExternalReceipt(MySqlConnection db,long character,string key,CancellationToken token)
    {
        using var sql=db.CreateCommand();
        sql.CommandText="INSERT INTO local_character_receipt_appends(character_id,append_no,receipts_json) SELECT @id,COALESCE(MAX(append_no),0)+1,@json FROM local_character_receipt_appends WHERE character_id=@id";
        sql.Parameters.AddWithValue("@id",character);
        sql.Parameters.AddWithValue("@json",JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string,LocalRewardReceipt>{{key,new(key,"external","durable",1)}}));
        Check.Equal(1,await sql.ExecuteNonQueryAsync(token));
    }
    public void Dispose()
    {
        _listener.Dispose();
        string file=Path.Combine(Program.Work,"receipt-reuse-"+_name+".json");
        File.WriteAllText(file,JsonSerializer.Serialize(new {Scope="Isolated synthetic MySQL; complete command or route response; connector Execute activities",ClientUI="NOT_OBSERVED",Samples=_samples},new JsonSerializerOptions{WriteIndented=true}));
    }
}
