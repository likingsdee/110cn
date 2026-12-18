namespace Serve100.Infrastructure.Resources;

internal static class ResourcePreparationBatch
{
    // Outputs live for one chunk only. Each worker retains at most one resource
    // body and all publication stays on the calling catalog owner after the join.
    internal const int ChunkSize=64;
    internal static void Run<T,TResult>(IEnumerable<T> source,Func<T,TResult> prepare,Action<TResult> merge,
        CancellationToken cancellationToken=default,int concurrency=6) where T:notnull
    {
        if(concurrency is <1 or >8)throw new ArgumentOutOfRangeException(nameof(concurrency));
        var options=new ParallelOptions {MaxDegreeOfParallelism=concurrency,CancellationToken=cancellationToken};
        foreach(var chunk in source.Distinct().Chunk(ChunkSize))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var results=new TResult[chunk.Length];
            try{Parallel.For(0,chunk.Length,options,index=>results[index]=prepare(chunk[index]));}
            catch(AggregateException error) when(error.InnerExceptions.Count==1)
            {System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.InnerExceptions[0]).Throw();throw;}
            cancellationToken.ThrowIfCancellationRequested();
            foreach(var result in results)merge(result);
        }
    }
}
