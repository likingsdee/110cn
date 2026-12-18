using MySqlConnector;
using System.Collections.Immutable;
using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    private static async Task InventorySortOrdersTcp()
    {
        string folder=Path.Combine(Program.Work,"inventory-sort-orders-tcp");Directory.CreateDirectory(folder);
        await using var path=await CommerceTestDatabase.CreateAsync();await Seed(path);var store=(await path.OpenStoreAsync());
        LocalAccountSnapshot seed;
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();seed=login.Proposed;}
        using(var select=await store.PrepareSaveAsync(seed,seed with {Selected=seed.Characters.Single(),Phase=LocalEntryPhase.TownReady},false,default))
        {select.Commit();seed=select.Proposed;}
        var catalog=new AssetsTests.SortCatalog();var grants=new List<LocalAssetGrant>();
        void Add(uint id,ushort first,int grade,string type,byte level=1,ushort part=13,long? expiry=null,ushort? color=null)
        {
            bool equipment=first==9;catalog.Items[id]=new(grade,type,color);
            var template=new LocalItemTemplate(id,equipment?LocalItemKind.Equipment:LocalItemKind.Stackable,first,(ushort)(first==289?360:first+55),
                equipment?part:ushort.MaxValue,equipment?1u:100,equipment?(ushort)45:(ushort)0,level,ushort.MaxValue,Hash){WornSlotIsNative=equipment,PvfGiftItem=expiry is not null,ResourceExpiration=expiry};
            byte[] core=new byte[119];if(expiry is {} deadline)BinaryPrimitives.WriteInt32LittleEndian(core.AsSpan(56),checked((int)deadline));
            grants.Add(new(template,1,new(equipment?1234567u:0u,equipment?(ushort)37:(ushort)0,ExpiresAt:expiry),core.ToImmutableArray()));
        }
        Add(7201,9,1,"coat",90,14);Add(7202,9,4,"shoulder",10,13);Add(7203,9,2,"pants",50,15);
        Add(7301,65,0,"zeta");Add(7302,65,0,"alpha",expiry:2000000020);Add(7303,65,0,"alpha",expiry:2000000010);
        Add(7401,121,0,"zeta");Add(7402,121,0,"alpha");Add(7501,233,1,"alpha");Add(7502,233,4,"zeta");
        Add(2500000,289,1,"avatar emblem",color:1);Add(2510000,289,3,"avatar emblem",color:2);
        var before=await store.ReadAssetsAsync(seed,default);var plan=LocalAssetMutations.PlanChange(seed,before,[],grants.ToImmutableArray(),new());
        using(var write=await store.PrepareGameplayChangeAsync(seed,before,seed.Selected!,plan,default)){write.Commit();seed=write.ProposedAccount;}
        // The regular acquisition policy fills quick slots first. Place this
        // sort fixture in the actual consumable page, leaving quick slots alone.
        before=await store.ReadAssetsAsync(seed,default);
        var placed=LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(r=>r.Template.FirstBagSlot==65?r with {Slot=(ushort)(r.Slot+62)}:r));
        using(var write=await store.PrepareGameplayChangeAsync(seed,before,seed.Selected!,placed,default)){write.Commit();seed=write.ProposedAccount;}
        await store.ReleaseOwnerAsync(seed.OwnerGuid,default);
        var prepared=new List<LocalInventorySortSource>();
        await using var f=await Fixture.Create(folder,path,sorting:catalog,prepareSort:sources=>prepared.AddRange(sources));
        using var socket=await f.Open();await Enter(socket);var original=await f.Store.ReadAssetsAsync(f.Account,default);
        Sql(path,"CREATE TRIGGER reject_sort_order BEFORE UPDATE ON local_item_assets FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='sort rule rollback'");
        await Send(socket,20,Request(1,1),800);Check.Bytes(Convert.FromHexString("0000000400000008001000"),(await Expected(socket,1,20,800)).Body);
        Check.True(LocalItemRules.SameAssets(original,await f.Store.ReadAssetsAsync(f.Account,default)));Sql(path,"DROP TRIGGER reject_sort_order");
        ushort seq=801;
        foreach(var (category,order,ids) in new (byte,byte,uint[])[]{
            (1,1,[7202,7203,7201]),(1,2,[7201,7203,7202]),(1,3,[7202,7201,7203]),
            (2,3,[7302,7303,7301]),(2,4,[7303,7302,7301]),(3,6,[7402,7401]),
            (10,1,[7502,7501]),(10,5,[7501,7502]),(9,9,[2510000,2500000]),(9,10,[2500000,2510000])})
        {
            await Success(category,order,seq++);
            var rows=LocalItemRules.All(await f.Store.ReadAssetsAsync(f.Account,default));
            Check.True(ids.SequenceEqual(rows.Where(r=>ids.Contains(r.Template.TemplateId)).OrderBy(r=>r.Slot).Select(r=>r.Template.TemplateId)),"Unexpected sort result category="+category+" order="+order);
            long revision=f.Account.Selected!.Revision;await Success(category,order,seq++);Check.Equal(revision,f.Account.Selected!.Revision);
        }
        Check.True(prepared.Any(s=>s.TemplateId==7201)&&prepared.Any(s=>s.TemplateId==2500000));
        var saved=await f.Store.ReadAssetsAsync(f.Account,default);
        var metadata=catalog.Items[7201];catalog.Items.Remove(7201);await Send(socket,20,Request(1,1),seq);
        Check.Bytes(Convert.FromHexString("0000000400000008001000"),(await Expected(socket,1,20,seq)).Body);await Expected(socket,0,488,seq++);
        Check.Equal(saved.Revision,f.Account.Selected!.Revision);catalog.Items[7201]=metadata;await Success(1,3,seq++);
        var final=await f.Store.ReadAssetsAsync(f.Account,default);Check.Equal(original.Gold,final.Gold);Check.Equal(original.Cera,final.Cera);Check.Equal(original.AccountRevision,final.AccountRevision);
        foreach(var row in LocalItemRules.All(original)){var actual=LocalItemRules.All(final).Single(r=>r.InstanceId==row.InstanceId);Check.True(LocalItemRules.Same(row with {Slot=actual.Slot},actual));}
        var oldOwner=f.Sessions.Last();var staleAccount=f.Account;using var reconnect=await f.Open();await Enter(reconnect);
        var cold=await f.Store.ReadAssetsAsync(f.Account,default);Check.True(LocalItemRules.SameAssets(final,cold));
        await Check.ThrowsAsync<OperationCanceledException>(async()=>await oldOwner.SubmitAsync(new LocalInventorySortCommand(1,1)));
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>await f.Store.ReadAssetsAsync(staleAccount,default));
        Check.True(LocalItemRules.SameAssets(cold,await f.Store.ReadAssetsAsync(f.Account,default)));
        static byte[] Request(byte category,byte order)=>[6,0,0,0,0x10,0,0x18,category,0x20,order];
        async Task Success(byte category,byte order,ushort sequence)
        {
            await Send(socket,20,Request(category,order),sequence);var bag=await Expected(socket,0,13,sequence);
            Check.Bytes(LocalAssetsModule.BagPacket(await f.Store.ReadAssetsAsync(f.Account,default)),bag.Body);
            Check.Bytes(Convert.FromHexString("010400000008001000"),(await Expected(socket,1,20,sequence)).Body);
        }
    }
}
