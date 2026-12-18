using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class WeiyangCraftingMySqlTests
{
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return ("MySQL Weiyang real jade compound first wear seal and disjoint preserve complete atomic proofs after reload",()=>OddLifecycle(false));
        yield return ("MySQL Weiyang virtual jade compound first wear seal and disjoint preserve complete atomic proofs after reload",()=>OddLifecycle(true));
        yield return ("MySQL Weiyang actual first compass box rolls back and preserves shared UID metadata receipt across characters",CompassBox);
        yield return ("MySQL Weiyang four bound compasses become one tradable compass and jade fusion survives reload",CompassCraft);
    }
    private sealed class Sources:IDisposable
    {
        public readonly PvfResourceProvider Provider;public readonly LocalWeiyangOddCatalog Odd;public readonly LocalWeiyangDungeonCatalog Dungeons;
        public readonly LocalWeiyangAssetCatalog Templates;public readonly LocalPvfItemTemplates Materials;public readonly LocalWeiyangCompassBoxCatalog Boxes;
        public readonly LocalWeiyangOddPlanner Planner;
        public Sources()
        {
            string path=string.IsNullOrWhiteSpace(Program.ExternalFixtures)?Path.Combine(Program.Root,"Data/Pvf"):Program.ExternalFixtures;
            Provider=new(Path.Combine(path,"Script.pvf"),Path.Combine(path,"Client100Profile.json"));Odd=new(Provider);Dungeons=new(Provider);
            Templates=new(Provider,Odd,Dungeons);Templates.Prepare();Materials=new(Provider);Materials.RegisterGiftTemplates(Templates.RequiredOrdinaryTemplates);
            Boxes=new(Provider,Templates,Dungeons);Boxes.Prepare();Planner=new(Odd);
        }
        public void Dispose()=>Provider.Dispose();
    }
    private sealed class Fixture: IAsyncDisposable
    {
        public readonly MySqlTestDatabase Database;public readonly MySqlWriteLease Lease;public readonly MySqlStateStore Store;
        public readonly Guid Owner;public LocalAccountSnapshot Account;public LocalAssetsSnapshot Assets;
        private Fixture(MySqlTestDatabase database,MySqlWriteLease lease,MySqlStateStore store,Guid owner,LocalAccountSnapshot account,LocalAssetsSnapshot assets)
        {Database=database;Lease=lease;Store=store;Owner=owner;Account=account;Assets=assets;}
        public static async Task<Fixture> Create(Sources resources)
        {
            var database=await MySqlTestDatabase.CreateAsync();MySqlWriteLease? lease=null;
            try
            {
                var schema=await MySqlSchemaMigrations.PrepareAsync(database.Factory,["foundation","local-entry"],default);
                await using(var db=await database.Factory.OpenAsync(default))
                {
                    using var seed=db.CreateCommand();seed.CommandText="""
                        INSERT INTO local_entry_accounts(account,phase) VALUES('local',5);
                        INSERT INTO local_character_id_sequence(account,high_water) VALUES('local',0);
                        INSERT INTO local_asset_sequences(name,`next`) VALUES('pet_serial',1);
                        UPDATE s9a1_storage_state SET phase='Active',write_admission_opened=1 WHERE singleton=1
                        """;await seed.ExecuteNonQueryAsync();
                }
                lease=await MySqlWriteLease.AcquireAsync(database.Factory,schema.DatabaseId,default);var store=new MySqlStateStore(lease);
                store.BindWeiyangAttributes(resources.Odd);Guid owner=Guid.NewGuid();LocalAccountSnapshot account;
                using(var write=await store.PrepareLoginAsync(owner,default)){write.Commit();account=write.Proposed;}
                using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){write.Commit();account=write.Proposed;}
                using(var write=await store.PrepareCreateAsync(account,"未央合成",CharacterTemplate(),1,default)){write.Commit();account=write.Proposed;}
                var selected=account.Characters.Single() with {Town=125,Area=1};
                using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=selected},false,default)){write.Commit();account=write.Proposed;}
                await using(var db=await database.Factory.OpenAsync(default))
                {
                    using var level=db.CreateCommand();level.CommandText="UPDATE local_entry_characters SET level=100,town=125,area=1 WHERE id=@id";
                    level.Parameters.AddWithValue("@id",account.Selected!.Id);await level.ExecuteNonQueryAsync();
                }
                account=await store.ReadLocalEntryAsync(owner,account.Epoch,default);var assets=await store.ReadAssetsAsync(account,default);
                return new(database,lease,store,owner,account,assets);
            }
            catch{if(lease is not null)await lease.DisposeAsync();await database.DisposeAsync();throw;}
        }
        public static LocalCharacterTemplate CharacterTemplate()
        {
            string[] keys=["hp_max","mp_max","strength","vitality","intelligence","spirit","fire_resistance","water_resistance","dark_resistance","light_resistance",
                "inventory_limit","hp_regen_speed","mp_regen_speed","move_speed","attack_speed","cast_speed","hit_recovery","jump_power","weight"];
            return new(0,new(keys.ToImmutableDictionary(k=>k,k=>k=="hp_max"?100L:k=="mp_max"?80L:k=="inventory_limit"?10000000L:1L)),new('C',64))
                {Gameplay=new([],new(0,13,0,0,156,156,0,100,80),LocalQuestState.Empty,true)};
        }
        public async Task Seed(params LocalItemAsset[] rows)
        {
            // Explicit valid fixture rows in the random s9a1_test_ schema. No player database or ordinary acquisition bypass.
            await using var db=await Database.Factory.OpenAsync(default);
            await using var transaction=await db.BeginTransactionAsync();
            foreach(var row in rows)
            {
                using var insert=db.CreateCommand();insert.Transaction=transaction;insert.CommandText="""
                    INSERT INTO local_asset_uid_registry(uid) VALUES(@uid);
                    INSERT INTO local_item_assets(account,character_id,instance_id,template_json,count,location,slot,attributes_json,raw119,detail)
                    VALUES('local',@character,@instance,@template,@count,@location,@slot,@attributes,@core,@detail)
                    """;
                insert.Parameters.AddWithValue("@uid",row.InstanceId.ToByteArray());insert.Parameters.AddWithValue("@instance",row.InstanceId.ToString("N"));
                bool shared=LocalItemRules.SharedLocation(row.Location);
                if(shared)insert.CommandText+="; INSERT INTO local_asset_position_registry(account,location,slot) VALUES('local',@location,@slot)";
                insert.Parameters.AddWithValue("@character",shared?null:Account.Selected!.Id);
                insert.Parameters.AddWithValue("@template",JsonSerializer.SerializeToUtf8Bytes(row.Template));insert.Parameters.AddWithValue("@attributes",JsonSerializer.SerializeToUtf8Bytes(row.Attributes));
                insert.Parameters.AddWithValue("@count",row.Count);insert.Parameters.AddWithValue("@location",row.Location);insert.Parameters.AddWithValue("@slot",row.Slot);
                insert.Parameters.AddWithValue("@core",row.Raw119.ToArray());insert.Parameters.AddWithValue("@detail",row.Detail.ToArray());await insert.ExecuteNonQueryAsync();
            }
            await transaction.CommitAsync();
            Assets=await Store.ReadAssetsAsync(Account,default);
        }
        public void Commit(IPreparedLocalAssetsWrite write)
        {
            using(write){write.Commit();Account=write.ProposedAccount;Assets=write.ProposedAssets;}
        }
        public async Task Unchanged(LocalAssetsSnapshot before)
        {
            var saved=await Store.ReadAssetsAsync(Account,default);Check.True(LocalItemRules.SameAssets(before,saved));Check.Equal(before.Revision,saved.Revision);
            Check.Equal(before.AccountRevision,saved.AccountRevision);
        }
        public async Task Reload(Sources resources)
        {
            await Database.Factory.ClearPoolAsync();var cold=new MySqlStateStore(Lease);cold.BindWeiyangAttributes(resources.Odd);
            var account=await cold.ReadLocalEntryAsync(Owner,Account.Epoch,default);var assets=await cold.ReadAssetsAsync(account,default);
            Check.True(LocalItemRules.SameAssets(Assets,assets));Check.Equal(Assets.Revision,assets.Revision);Check.Equal(Assets.AccountRevision,assets.AccountRevision);
            foreach(var row in Assets.Items)Check.True(assets.Items.Any(saved=>LocalItemRules.Same(row,saved)));Account=account;Assets=assets;
        }
        public async ValueTask DisposeAsync(){await Lease.DisposeAsync();await Database.DisposeAsync();}
    }
    private sealed class Npc:ILocalCommerceCatalog
    {
        public void RequireNpc(LocalCharacter c,uint npc){if(npc!=7||c.Town!=125||c.Area!=1)throw new InvalidDataException("Synthetic NPC is not in this fixture scene");}
        public void RequireDisassembly(LocalCharacter c,uint npc)=>RequireNpc(c,npc);
        public LocalNpcOffer ResolveNpc(LocalCharacter c,uint npc,uint shop,uint item)=>throw new NotSupportedException();
        public LocalCashOffer ResolveCash(LocalCharacter c,uint commodity)=>throw new NotSupportedException();public uint SalePrice(uint item)=>throw new NotSupportedException();
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint item,Random? random=null)=>throw new InvalidDataException("No ordinary jade recipe");
    }
    private static LocalWeiyangOddCraftCommand Craft(LocalWeiyangOddOperation operation,LocalItemAsset first,LocalItemAsset? second,ushort material,byte mode=0)
    {
        bool compound=operation==LocalWeiyangOddOperation.Compound;byte[] body=new byte[compound?34:25];int offset=13;
        if(compound)body[offset++]=mode;
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(offset),first.Slot);BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(offset+4),first.Template.TemplateId);offset+=8;
        if(compound){BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(offset),second!.Slot);BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(offset+4),second.Template.TemplateId);offset+=8;}
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(offset),material);
        return new(1,operation,mode,first.Slot,first.Template.TemplateId,second is null?-1:second.Slot,second?.Template.TemplateId??0,material,body.ToImmutableArray());
    }
    private static async Task OddLifecycle(bool virtualJade)
    {
        using var resources=new Sources();await using var f=await Fixture.Create(resources);
        LocalItemAsset Odd(ushort slot)
        {
            var plan=resources.Planner.Generate(virtualJade?400410000u:400410171u,18,_=>0);
            return new(Guid.NewGuid(),resources.Templates.Get(plan.TemplateId)!,1,47,slot,new(1,0,Binding:1){WeiyangOdd=plan.State},ImmutableArray.Create(new byte[119]).SetItem(13,1),[]);
        }
        LocalItemAsset Material(uint id,ushort slot)=>new(Guid.NewGuid(),resources.Materials.Get(id)!,1000,0,slot,new(0,0),ImmutableArray.Create(new byte[119]),[]);
        ushort first=virtualJade?(ushort)100:(ushort)0;
        uint material=virtualJade?490015886u:490015887u;
        await f.Seed(Odd(first),Odd((ushort)(first+1)),Material(material,121),Material(material,122));
        await using(var db=await f.Database.Factory.OpenAsync(default))
        {using var wallet=db.CreateCommand();wallet.CommandText="UPDATE local_entry_characters SET gold=1000000 WHERE account='local' AND id=@id";wallet.Parameters.AddWithValue("@id",f.Account.Selected!.Id);await wallet.ExecuteNonQueryAsync();}
        f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);var before=f.Assets;
        var inputs=before.Items.Where(r=>r.Location==47).OrderBy(r=>r.Slot).ToArray();var command=Craft(LocalWeiyangOddOperation.Compound,inputs[0],inputs[1],121,1);
        var recipe=LocalWeiyangOddMutationRules.CreateRecipe(f.Account,before,command,resources.Planner,_=>0);
        var plan=LocalWeiyangOddMutationRules.Plan(f.Account,before,command,recipe,resources.Planner,resources.Templates,resources.Materials);
        using(var rollback=await f.Store.PrepareWeiyangOddAsync(f.Account,before,plan,resources.Planner,resources.Templates,resources.Materials,default))
            Check.True(rollback.ProposedAssets.Items.Any(r=>r.Location==47&&r.InstanceId!=Guid.Empty));
        await f.Unchanged(before);
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var bypass=await f.Store.PrepareGameplayChangeAsync(f.Account,before,plan.Character,plan.Assets,default);});
        f.Commit(await f.Store.PrepareWeiyangOddAsync(f.Account,before,plan,resources.Planner,resources.Templates,resources.Materials,default));
        var result=f.Assets.Items.Single(r=>r.Location==47);Check.True(inputs.All(old=>old.InstanceId!=result.InstanceId));Check.Equal(recipe.State,result.Attributes.WeiyangOdd);
        Check.Equal(before.Gold+plan.Wallet.Gold,f.Assets.Gold);Check.Equal(f.Assets.Revision,f.Assets.Receipts[plan.Receipt.Key].Revision);
        await f.Reload(resources);
        // Exercise the actual first-wear unseal transaction before sealing this same UID.
        async Task Move(ushort destination)
        {
            var row=f.Assets.Items.Single(r=>r.Location==47);var request=new LocalAssetMove(1,47,row.Slot,row.Template.TemplateId,1,47,destination,0,0,uint.MaxValue,0,0);
            var next=LocalWeiyangMoveRules.Plan(f.Account,f.Assets,request).Assets;f.Commit(await f.Store.PrepareAssetsAsync(f.Account,f.Assets,next,default));
        }
        await Move(virtualJade?(ushort)201:(ushort)200);Check.Equal((byte)0,f.Assets.Items.Single(r=>r.Location==47).Attributes.Binding);await Move(first);
        result=f.Assets.Items.Single(r=>r.Location==47);Guid identity=result.InstanceId;var state=result.Attributes.WeiyangOdd;
        var seal=Craft(LocalWeiyangOddOperation.Seal,result,null,121);var sealing=LocalWeiyangOddMutationRules.Plan(f.Account,f.Assets,seal,
            LocalWeiyangOddMutationRules.CreateRecipe(f.Account,f.Assets,seal,resources.Planner,_=>0),resources.Planner,resources.Templates,resources.Materials);
        before=f.Assets;
        using(var rollback=await f.Store.PrepareWeiyangOddAsync(f.Account,before,sealing,resources.Planner,resources.Templates,resources.Materials,default)){}
        await f.Unchanged(before);f.Commit(await f.Store.PrepareWeiyangOddAsync(f.Account,before,sealing,resources.Planner,resources.Templates,resources.Materials,default));
        result=f.Assets.Items.Single(r=>r.Location==47);Check.Equal(identity,result.InstanceId);Check.Equal(state,result.Attributes.WeiyangOdd);Check.Equal((byte)1,result.Attributes.Binding);
        Check.True(f.Assets.Receipts[sealing.Receipt.Key].Grants.IsEmpty);await f.Reload(resources);
        byte[] body=new byte[10];body[0]=47;BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1),ushort.MaxValue);BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(3),7);body[7]=1;BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(8),result.Slot);
        var disjoint=new LocalDisassembleCommand(1,47,ushort.MaxValue,7,[result.Slot]){Body=body.ToImmutableArray()};var npc=new Npc();
        var disjointPlan=LocalWeiyangDisjointRules.Plan(f.Account,f.Assets,disjoint,resources.Planner,resources.Templates,resources.Materials,npc);before=f.Assets;
        using(var rollback=await f.Store.PrepareWeiyangDisjointAsync(f.Account,before,disjointPlan,resources.Planner,resources.Templates,resources.Materials,npc,default)){}
        await f.Unchanged(before);f.Commit(await f.Store.PrepareWeiyangDisjointAsync(f.Account,before,disjointPlan,resources.Planner,resources.Templates,resources.Materials,npc,default));
        Check.True(f.Assets.Items.All(r=>r.Location!=47));Check.True(f.Assets.Items.All(r=>r.InstanceId!=identity));
        Check.Equal(before.Gold,f.Assets.Gold);Check.Equal(virtualJade?6L:3L,f.Assets.Receipts[disjointPlan.Receipt.Key].Grants.Sum(r=>(long)r.Granted));await f.Reload(resources);
    }
    private static async Task CompassCraft()
    {
        using var resources=new Sources();
        await using var f=await Fixture.Create(resources);
        var input=resources.Dungeons.GetFloor(1)!.Compasses
            .First(c=>c.UpgradeValues[2]==0&&c.UpgradeValues[3]==0&&resources.Templates.Get(c.ItemId)!.Weiyang!.AttachType=="[account]");
        var state=LocalWeiyangCompassPlanner.Generate(resources.Dungeons,input.ItemId,_=>0).State;
        var blank=ImmutableArray.Create(new byte[119]);
        var tickets=Enumerable.Range(0,4).Select(i=>new LocalItemAsset(Guid.NewGuid(),resources.Templates.Get(input.ItemId)!,
            1,48,(ushort)i,new(0,0){WeiyangCompass=state},blank,[])).ToArray();
        LocalItemAsset Jade(uint template,ushort slot)
        {
            var jade=resources.Planner.Generate(template,1,_=>0);
            var grant=LocalWeiyangAssetRules.OddGrant(resources.Templates.Get(template)!,jade.State,jade.TradeState);
            return new(Guid.NewGuid(),grant.Template,1,47,slot,grant.Attributes,grant.Raw119,[]);
        }
        await f.Seed([..tickets,Jade(400410000,100),Jade(400410171,0)]);

        async Task<LocalItemAsset> CommitCraft(ushort opcode,LocalItemAsset[] sources,int material)
        {
            var body=new byte[opcode==1822?45:25];
            for(int i=0;i<sources.Length;i++)
            {
                BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(13+8*i),sources[i].Slot);
                BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(17+8*i),sources[i].Template.TemplateId);
            }
            if(opcode==1823)BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(21),material);
            var command=new LocalWeiyangCompassCraftCommand(5,opcode,
                sources.Select(row=>new LocalWeiyangCompassCraftSource(row.Slot,row.Template.TemplateId)).ToImmutableArray(),material,body.ToImmutableArray());
            var before=f.Assets;
            if(opcode==1822)
            {
                foreach(var (roll,expectedFloor) in new[]{(899999,1),(900000,2),(989999,2),(990000,3)})
                {
                    bool firstRoll=true;
                    int Roll(int bound){if(!firstRoll)return 0;firstRoll=false;Check.Equal(1000000,bound);return roll;}
                    var sample=LocalWeiyangCompassCraftRules.Plan(f.Account,before,command,null,resources.Dungeons,resources.Odd,resources.Templates,Roll);
                    Check.Equal((byte)expectedFloor,sample.Assets.Items.Single(row=>row.Location==48).Template.Weiyang!.Floor);
                }
            }
            var plan=LocalWeiyangCompassCraftRules.Plan(f.Account,before,command,null,resources.Dungeons,resources.Odd,resources.Templates,_=>0);
            ValueTask<IPreparedLocalAssetsWrite> Prepare()=>f.Store.PrepareWeiyangCompassCraftAsync(f.Account,before,plan,
                resources.Dungeons,resources.Odd,resources.Templates,default);
            using(await Prepare()){}
            await f.Unchanged(before);
            f.Commit(await Prepare());
            await f.Reload(resources);
            Check.True(f.Assets.Receipts.ContainsKey(plan.Receipt.Key));
            return f.Assets.Items.Single(row=>row.Location==48);
        }

        var converted=await CommitCraft(1822,tickets,-1);
        Check.True(tickets.All(row=>row.InstanceId!=converted.InstanceId));
        Check.True(converted.Template.Weiyang!.AccountAfterFirstTrade);
        Check.Equal("",converted.Template.Weiyang.AttachType);
        Check.Equal((byte)1,converted.Template.Weiyang.Floor);
        Check.Equal(2,f.Assets.Items.Count(row=>row.Location==47));
        var fused=await CommitCraft(1823,[converted],100);
        Check.Equal(converted.InstanceId,fused.InstanceId);
        Check.True(fused.Attributes.WeiyangCompass!.Native10>0);
        var rerolled=await CommitCraft(1823,[fused],0);
        Check.Equal(fused.InstanceId,rerolled.InstanceId);
        Check.Equal(fused.Attributes.WeiyangCompass.Native10,rerolled.Attributes.WeiyangCompass!.Native10);
        Check.Equal((byte)173,rerolled.Attributes.WeiyangCompass.First);
        Check.True(!f.Assets.Items.Any(row=>row.Location==47));
    }
    private static async Task CompassBox()
    {
        using var resources=new Sources();await using var f=await Fixture.Create(resources);var source=resources.Boxes.GetBox(490015913)!.Gift.Template;
        var row=new LocalItemAsset(Guid.NewGuid(),source,2,0,65,new(0,0),ImmutableArray.Create(new byte[119]),[]);await f.Seed(row);
        byte[] body=new byte[6];BinaryPrimitives.WriteUInt16LittleEndian(body,65);BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(2),1);
        var command=new LocalCashPackageOpenCommand(1,65){RequestOpcode=160,RandomRequest=true,Body=body.ToImmutableArray()};
        var at=DateTimeOffset.UtcNow;var recipe=LocalWeiyangCompassBoxRules.Generate(f.Account,f.Assets,command,resources.Boxes,resources.Dungeons,at,_=>0);
        var plan=LocalWeiyangCompassBoxRules.Plan(f.Account,f.Assets,command,recipe,resources.Boxes,resources.Dungeons,resources.Templates,at);var before=f.Assets;
        using(var rollback=await f.Store.PrepareWeiyangCompassBoxAsync(f.Account,before,plan,resources.Boxes,resources.Dungeons,resources.Templates,default))
            Check.Equal((byte)48,rollback.ProposedAssets.Receipts[plan.Receipt.Key].Grants.Single().Location);
        await f.Unchanged(before);
        f.Commit(await f.Store.PrepareWeiyangCompassBoxAsync(f.Account,before,plan,resources.Boxes,resources.Dungeons,resources.Templates,default));
        var ticket=f.Assets.Items.Single(r=>r.Location==48);Check.True(ticket.InstanceId!=Guid.Empty);Check.Equal(0u,ticket.Attributes.QualitySeed);
        Check.Equal(recipe.Compass.State,ticket.Attributes.WeiyangCompass);Check.Equal(before.AccountRevision+1,f.Assets.AccountRevision);Check.Equal(1u,f.Assets.Items.Single(r=>r.Location==0).Count);
        await f.Reload(resources);var old=f.Account;
        using(var list=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.CharacterList,Selected=null},false,default)){list.Commit();f.Account=list.Proposed;}
        using(var created=await f.Store.PrepareCreateAsync(f.Account,"未央共享",Fixture.CharacterTemplate(),2,default)){created.Commit();f.Account=created.Proposed;}
        var second=f.Account.Characters.Single(c=>c.Id!=old.Selected!.Id) with {Town=125,Area=1};
        using(var selected=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.TownReady,Selected=second},false,default)){selected.Commit();f.Account=selected.Proposed;}
        f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);Check.True(f.Assets.Items.Any(r=>r.Location==48&&LocalItemRules.Same(ticket,r)));
        Check.True(f.Assets.Items.All(r=>r.Template.TemplateId!=490015913));await f.Reload(resources);
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var stale=await f.Store.PrepareWeiyangCompassBoxAsync(old,before,plan,resources.Boxes,resources.Dungeons,resources.Templates,default);});
    }
}
