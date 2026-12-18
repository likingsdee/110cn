// Per-process state. The caller resumes the process between probes so native
// initialization can progress; validation and installation share one suspension.
internal sealed class ItemRawReadiness
{
    internal const long TimeoutMilliseconds=15000,PollMilliseconds=50;
    internal long NextPoll { get; private set; }
    long? started;
    long nextLog;
    int attempts;

    internal bool Check(Func<int,int,byte[]?> read,long now,long startupDeadline,int pid,Action<string> log)
    {
        started??=now;
        attempts++;
        try{ItemRawCompatibility.ValidateOriginal(read);}
        catch(InvalidDataException error)
        {
            long elapsed=now-started.Value;
            string detail=$"pid={pid} elapsed_ms={elapsed} attempts={attempts} {error.Message}";
            if(elapsed>=TimeoutMilliseconds||now>=startupDeadline)
            {
                log("ITEM_RAW_NATIVE_TIMEOUT "+detail);
                throw new InvalidDataException("等待物品原生代码就绪超时，版本校验仍未通过。"+detail,error);
            }
            NextPoll=Math.Min(now+PollMilliseconds,startupDeadline);
            if(attempts==1||now>=nextLog)
            {
                log("ITEM_RAW_NATIVE_WAIT "+detail);
                nextLog=now+1000;
            }
            return false;
        }
        log($"ITEM_RAW_NATIVE_READY pid={pid} elapsed_ms={now-started.Value} attempts={attempts} signatures={ItemRawCompatibility.Signatures.Length}");
        return true;
    }
}
