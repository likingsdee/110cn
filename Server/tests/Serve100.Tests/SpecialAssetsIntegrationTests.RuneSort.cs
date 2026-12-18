using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class SpecialAssetsIntegrationTests
{
    private static async Task SeedRuneSort(CommerceTestDatabase database)
    {
        await SeedSort(database);
        WriteSpecialSeed(database,profile=>profile with {SpecialAssets=profile.SpecialAssets with
            {Items=profile.SpecialAssets.Items.AddRange(RuneEquipmentTests.SortItems())}},advanceRevision:true);
        Sql(database,"UPDATE local_entry_characters SET level=100");
    }

    private static async Task RuneSortTcp()
    {
        string folder=Path.Combine(Program.Work,"rune-sort-tcp");Directory.CreateDirectory(folder);
        await using var database=await CommerceTestDatabase.CreateAsync();await SeedRuneSort(database);
        await using var f=await Fixture.Create(folder,database);using var socket=await f.Open();await EnterRuneSort(socket);
        var ordinary=await f.Store.ReadAssetsAsync(f.Account,default);ushort sequence=800;
        foreach(byte category in new byte[]{19,18})
        {
            var before=f.Account;var initial=before.Selected!.Gameplay.SpecialAssets;
            Sql(database,"CREATE TRIGGER reject_rune_sort BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='rune sort rollback'");
            try
            {
                await Send(socket,20,Request(category,2),sequence);
                Check.Bytes(Convert.FromHexString("00000004000000082E1000"),(await Expected(socket,1,20,sequence++)).Body);
                Check.Equal(before.Selected.Revision,f.Account.Selected!.Revision);
                Check.True(LocalSpecialAssetsRules.SameState(initial,f.Account.Selected.Gameplay.SpecialAssets));
                var rolledBack=await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
                Check.True(LocalSpecialAssetsRules.SameState(initial,rolledBack.Selected!.Gameplay.SpecialAssets));
            }
            finally{Sql(database,"DROP TRIGGER reject_rune_sort");}
            await Success(category,2,sequence++);
            Check.Equal(before.Selected.Revision+1,f.Account.Selected!.Revision);
            long revision=f.Account.Selected.Revision;
            Sql(database,"CREATE TRIGGER reject_rune_sort_noop BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='no-op sort must not write'");
            try{await Success(category,2,sequence);await Success(category,2,sequence++);Check.Equal(revision,f.Account.Selected.Revision);}
            finally{Sql(database,"DROP TRIGGER reject_rune_sort_noop");}
            await Success(category,1,sequence++);await Success(category,0,sequence++);
            if(category==18)await Success(category,8,sequence++);
            foreach(var row in initial.Items)
            {
                var after=f.Account.Selected.Gameplay.SpecialAssets.Items.Single(r=>r.InstanceId==row.InstanceId);
                bool selected=row.Location==46&&(category==19?row.Slot<80:row.Slot is >=80 and <320);
                Check.True(LocalSpecialAssetsRules.Same(selected&&!row.Attributes.Locked?row with {Slot=after.Slot}:row,after));
            }
            await Send(socket,20,Request(category,127),sequence);
            Check.Bytes(Convert.FromHexString("00000004000000082E1000"),(await Expected(socket,1,20,sequence++)).Body);
        }
        // The first failed socket write occurs after the atomic special-asset save.
        var route=LocalAssetsModule.Routes([]).Single(r=>r.Key.Opcode==20).Value;
        var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,20,sequence,Request(19,2)),TransportKind.Game,PacketDirection.ClientToServer);
        var failed=new RouteContext(f.Sessions.Last(),(_,_)=>throw new IOException("synthetic sort send failure"),(_,_)=>ValueTask.CompletedTask);
        await Check.ThrowsAsync<IOException>(async()=>await route.HandleAsync(packet,failed,default));
        var committed=f.Account;await Success(19,2,sequence++);Check.Equal(committed.Selected!.Revision,f.Account.Selected!.Revision);
        var final=await f.Store.ReadAssetsAsync(f.Account,default);
        Check.Equal(ordinary.AccountRevision,final.AccountRevision);Check.Equal(ordinary.Gold,final.Gold);Check.Equal(ordinary.Cera,final.Cera);
        foreach(var row in LocalItemRules.All(ordinary))Check.True(LocalItemRules.Same(row,LocalItemRules.All(final).Single(r=>r.InstanceId==row.InstanceId)));
        var saved=f.Account.Selected.Gameplay.SpecialAssets;var oldOwner=f.Sessions.Last();
        using var reconnect=await f.Open();await EnterRuneSort(reconnect);
        Check.True(LocalSpecialAssetsRules.SameState(saved,f.Account.Selected!.Gameplay.SpecialAssets));
        await oldOwner.Completion.WaitAsync(TimeSpan.FromSeconds(10));Check.True(!oldOwner.Snapshot.Active);
        await Check.ThrowsAsync<OperationCanceledException>(async()=>await oldOwner.SubmitAsync(new LocalInventorySortCommand(19,0){List=46}));
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>await f.Store.ReadAssetsAsync(committed,default));
        var cold=await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.True(LocalSpecialAssetsRules.SameState(saved,cold.Selected!.Gameplay.SpecialAssets));
        static byte[] Request(byte category,byte order)=>[6,0,0,0,0x10,46,0x18,category,0x20,order];
        async Task Success(byte category,byte order,ushort seq)
        {
            await Send(socket,20,Request(category,order),seq);
            byte[] body=(await Expected(socket,0,13,seq)).Body;
            var rows=f.Account.Selected!.Gameplay.SpecialAssets.Items.Where(r=>r.Location==46).OrderBy(r=>r.Slot).ToArray();
            Check.Equal(3+153*rows.Length,body.Length);Check.Equal((byte)46,body[0]);
            Check.Equal((ushort)rows.Length,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(1)));
            for(int n=0;n<rows.Length;n++)
            {
                byte[] expected=rows[n].Core153.ToArray();BinaryPrimitives.WriteUInt16LittleEndian(expected,rows[n].Slot);
                BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(2),rows[n].Template.TemplateId);
                BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(6),rows[n].Attributes.QualitySeed);
                Check.Bytes(expected,body.AsSpan(3+n*153,153).ToArray());
            }
            Check.Equal(9,rows.Count(r=>r.Slot>=320));
            byte[] worn=(await Expected(socket,0,14,seq)).Body;Check.Equal(462,worn.Length);Check.Equal((byte)3,worn[0]);
            for(int n=0;n<3;n++)
            {
                var row=f.Account.Selected.Gameplay.SpecialAssets.Items.Single(r=>r.Location==3&&r.Slot==34+n);
                byte[] expected=row.Core153.ToArray();BinaryPrimitives.WriteUInt16LittleEndian(expected,row.Slot);
                BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(2),row.Template.TemplateId);
                BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(6),row.Attributes.QualitySeed);
                Check.Bytes(expected,worn.AsSpan(3+n*153,153).ToArray());
            }
            Check.Bytes(Convert.FromHexString("0104000000082E1000"),(await Expected(socket,1,20,seq)).Body);
        }
    }

    private static async Task EnterRuneSort(System.Net.Sockets.Socket socket)
    {
        await Send(socket,8,[255,255,2],1);await Expected(socket,0,2,1);
        await Send(socket,4,[0,0],10);while((await Read(socket)).Opcode!=1378){ }
        await Send(socket,143,Convert.FromHexString("002400000001"),11);
        bool mailbox=false;
        for(int n=0;n<100;n++)
        {
            var packet=await Read(socket);Check.Equal((ushort)11,packet.Sequence);
            if(packet.Opcode==97){Check.Bytes(new byte[6],packet.Body);mailbox=true;break;}
        }
        Check.True(mailbox,"Initial rune inventory projection did not reach its mailbox boundary");
        Check.Bytes([0,0],(await Expected(socket,0,99,11)).Body);
        await Send(socket,120,[],12);await Expected(socket,1,120,12);await Expected(socket,0,2,12);
        Check.Equal((byte)46,(await Expected(socket,0,13,12)).Body[0]);await Expected(socket,0,14,12);
    }

    private static async Task RuneSortUnknown()
    {
        foreach(var fault in new[]{PotionTests.Fault.Before,PotionTests.Fault.After})
        {
            await using var path=await CommerceTestDatabase.CreateAsync();await SeedRuneSort(path);var actual=await path.OpenStoreAsync();
            var store=new PotionTests.FaultStore(actual);
            await using var owner=new GameSession(8,new LocalAssetsExecutor(store,new LocalEntryExecutor(actual,new CommerceIntegrationTests.Characters())));
            await Enter(owner);var account=Account(owner);var initial=account.Selected!.Gameplay.SpecialAssets;
            store.Next=fault;Exception? error=null;
            try{await owner.SubmitAsync(new LocalInventorySortCommand(18,2){List=46});}catch(Exception e){error=e;}
            Check.True(ReferenceEquals(error,store.Cause));await owner.Completion.WaitAsync(TimeSpan.FromSeconds(10));Check.True(!owner.Snapshot.Active);
            var cold=await actual.ReadLocalEntryAsync(owner.Id,account.Epoch,default);var character=cold.Characters.Single();
            Check.Equal(account.Selected.Revision+(fault==PotionTests.Fault.After?1:0),character.Revision);
            var expected=fault==PotionTests.Fault.After?initial with {Items=initial.Items.Select(row=>row.Template.TemplateId switch
                {10605201=>row with {Slot=80},10605202=>row with {Slot=82},10605203=>row with {Slot=83},_=>row}).ToImmutableArray()}:initial;
            Check.True(LocalSpecialAssetsRules.SameState(expected,character.Gameplay.SpecialAssets));
        }
    }
}
