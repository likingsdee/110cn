using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalPartyTcpTests
{
    private static async Task SharedEntrySqlIsolation()
    {
        await using var f=await Fixture.Create(mySql:true,sharedDungeon:true);
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(30));var token=deadline.Token;
        var a=await f.Open(1);var b=await f.Open(2);var unrelated=await f.Open(3);
        await Invite(a,b);await Answer(b,a,true);await Rosters(1,0,[(0,a),(1,b)],a,b);await Barriers(a,b,unrelated);
        ushort selector=await a.Send(15,new byte[4]);
        await DungeonFlow(a,27,selector);await DungeonFlow(b,27,0);
        var beforeA=a.Session.Snapshot.Get<LocalAccountSnapshot>()!;
        var beforeB=b.Session.Snapshot.Get<LocalAccountSnapshot>()!;
        var beforeOther=unrelated.Session.Snapshot.Get<LocalAccountSnapshot>()!;
        await using var blocker=await f.Database.Factory.OpenAsync(token,dedicated:true);
        await using var transaction=await blocker.BeginTransactionAsync(token);
        using(var hold=blocker.CreateCommand())
        {
            hold.Transaction=transaction;
            hold.CommandText="SELECT 1 FROM local_entry_accounts WHERE account=@account FOR UPDATE";
            hold.Parameters.AddWithValue("@account",beforeA.Account);
            Check.Equal(1,Convert.ToInt32(await hold.ExecuteScalarAsync(token),System.Globalization.CultureInfo.InvariantCulture));
        }
        Task? ordinary=null;ushort entered=0;int completed=0;bool isolated=false;
        try
        {
            entered=await a.Send(16,new PacketWriter(21).U32(42).Raw(new byte[17]).Bytes());
            // Observe the actual store's locked account statement in this
            // random test schema. An uncompleted request alone is no proof
            // that database preparation has reached its blocking boundary.
            await WaitForPartySql(f.Database,token);
            Check.Equal(LocalDungeonPhase.Selecting,a.Session.Snapshot.Get<LocalDungeonState>()!.Phase);
            ordinary=ReadOrdinary();
            try{await ordinary.WaitAsync(TimeSpan.FromSeconds(2),token);isolated=true;}
            catch(TimeoutException) { }
            Console.WriteLine($"Isolated MySQL row-lock and real TCP: unrelated complete ACK63+N53 responses before lock release={completed}/8, isolated={isolated}");
            async Task ReadOrdinary()
            {
                for(int index=0;index<8;index++){await unrelated.Barrier();completed++;}
            }
        }
        finally
        {
            // Restore the test database and join every submitted request even
            // on the baseline failure. No task survives into the next case.
            await transaction.RollbackAsync(CancellationToken.None);
            if(entered!=0){await DungeonFlow(a,120,entered);await DungeonFlow(b,120,0);}
            if(ordinary is not null)await ordinary.WaitAsync(token);
        }
        Check.Equal(8,completed);
        foreach(var pair in new[]{(Peer:a,Before:beforeA),(Peer:b,Before:beforeB)})
        {
            var current=pair.Peer.Session.Snapshot.Get<LocalAccountSnapshot>()!;
            var saved=await f.Store.ReadLocalEntryAsync(current.OwnerGuid,current.Epoch,token);
            Check.Equal(pair.Before.Selected!.Revision+1,saved.Selected!.Revision);
            Check.Equal((ushort)(pair.Before.Selected.Gameplay.Progression.Fatigue-1),saved.Selected.Gameplay.Progression.Fatigue);
            Check.Equal(saved.Selected.Revision,current.Selected!.Revision);
            Check.Equal(LocalDungeonPhase.Loading,pair.Peer.Session.Snapshot.Get<LocalDungeonState>()!.Phase);
        }
        var savedOther=await f.Store.ReadLocalEntryAsync(beforeOther.OwnerGuid,beforeOther.Epoch,token);
        Check.Equal(beforeOther.Selected!.Revision,savedOther.Selected!.Revision);
        Check.Equal(beforeOther.Selected.Gameplay.Progression.Fatigue,savedOther.Selected.Gameplay.Progression.Fatigue);
        Check.True(ReferenceEquals(beforeOther,unrelated.Session.Snapshot.Get<LocalAccountSnapshot>()));
        Check.Equal(0,f.Sink.Count("ConnectionFailure"));
        Check.True(isolated,"Unrelated complete TCP responses waited for another party's real MySQL row lock");
    }

    private static async Task WaitForPartySql(MySqlTestDatabase database,CancellationToken token)
    {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        await using var observer=await database.Factory.OpenAsync(deadline.Token,dedicated:true);
        using var query=observer.CreateCommand();
        query.CommandText="SELECT COUNT(*) FROM information_schema.PROCESSLIST WHERE DB=@schema AND COMMAND='Query' AND INFO LIKE 'SELECT 1 FROM local_entry_accounts%FOR UPDATE%'";
        query.Parameters.AddWithValue("@schema",database.Schema);
        while(Convert.ToInt32(await query.ExecuteScalarAsync(deadline.Token),System.Globalization.CultureInfo.InvariantCulture)==0)
            await Task.Delay(10,deadline.Token);
    }
}
