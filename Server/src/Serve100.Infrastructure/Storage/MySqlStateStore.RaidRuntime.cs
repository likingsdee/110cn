using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

// This capability belongs to the existing actual writer lease, so every store
// view in one Host lifetime shares the same recovery barrier and runtime ID.
internal sealed class MySqlRaidRuntime
{
    internal Guid Id { get; }=Guid.NewGuid();
    internal DateTimeOffset StartedAtUtc { get; }=DateTimeOffset.UtcNow;
    internal SemaphoreSlim Recovery { get; }=new(1,1);
    private int _recovered;
    internal void MarkRecovered()=>Volatile.Write(ref _recovered,1);
    internal IDisposable Pin(bool requireRecovered)
    {
        if(requireRecovered&&Volatile.Read(ref _recovered)==0)
            throw new InvalidOperationException("Raid writes require successful recovery under the current MySQL writer generation.");
        return Noop.Instance;
    }
    private sealed class Noop:IDisposable
    {internal static readonly Noop Instance=new();public void Dispose() {}}
}

internal sealed partial class MySqlStateStore
{
    private Guid _raidRuntimeId=>_lease.RaidRuntime.Id;
    private IDisposable PinRaidRuntime(bool requireRecovered=true)=>_lease.RaidRuntime.Pin(requireRecovered);
    private static async Task LockRaidMembersAsync(MySqlWriteTransaction write,
        IEnumerable<(string Account,ushort Uid)> members,CancellationToken token)
    {
        var all=members.Distinct().ToArray();
        foreach(string name in all.Select(m=>m.Account).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
            await LockLocalAccountAsync(write,name,token);
        foreach(ushort uid in all.Select(m=>m.Uid).Distinct().Order())
            await LockAssetCharactersAsync(write,uid,null,token);
    }
    private sealed class LeasedSharedAdmissionWrite(IPreparedLocalRaidSharedAdmissionWrite write,IDisposable leaseUse):IPreparedLocalRaidSharedAdmissionWrite
    {
        private int _disposed;public LocalRaidSharedAdmissionReceipt Receipt=>write.Receipt;
        public bool Replay=>write.Replay;public ImmutableArray<LocalRaidSharedAdmissionPreparedMember> Members=>write.Members;
        public void Commit()=>write.Commit();
        public void Dispose(){if(Interlocked.Exchange(ref _disposed,1)!=0)return;try{write.Dispose();}finally{leaseUse.Dispose();}}
    }
    private sealed class RaidLeasedAssetsWrite(IPreparedLocalAssetsWrite write,IDisposable leaseUse):IPreparedLocalAssetsWrite
    {
        private int _disposed;public LocalAccountSnapshot ProposedAccount=>write.ProposedAccount;
        public LocalAssetsSnapshot ProposedAssets=>write.ProposedAssets;
        public LocalBattlePassGameplayProgress? BattlePassProgress=>write.BattlePassProgress;
        public void Commit()=>write.Commit();
        public void Dispose(){if(Interlocked.Exchange(ref _disposed,1)!=0)return;try{write.Dispose();}finally{leaseUse.Dispose();}}
    }
}
