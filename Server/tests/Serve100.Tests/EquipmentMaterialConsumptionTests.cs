using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class EquipmentMaterialConsumptionTests
{
    private const string Effect="[if]\n[time]\n20000 1 0\n[/if]\n[then]\n[target]\n`myself` -1\n[consume item]\n3037 1\n[equipment duration]\n20000\n[appendage]\n2552\n[/then]\n";
    private sealed class Items(string hash):ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id)=>id==3037
            ?new(3037,LocalItemKind.Stackable,121,176,ushort.MaxValue,999999,0,1,ushort.MaxValue,new('A',64))
            :id==20?new(20,LocalItemKind.Weapon,9,64,12,1,45,1,ushort.MaxValue,hash){WeaponQualification=LocalWeaponQualification.None}:null;
    }
    private sealed record Set(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets,LocalDungeonState Run):SessionCommand;
    private sealed record SetOutcome(Set Value):IModuleOutcome
    {public string Status=>"SyntheticEquipmentMaterial";public ImmutableArray<IModuleState> StateChanges=>[Value.Account,Value.Assets,Value.Run];}
    private sealed class Executor:ICommandExecutor
    {
        public ICommandExecutor Inner {get;set;}=new FoundationExecutor();
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is Set set?ValueTask.FromResult(new CommandEffect("SyntheticEquipmentMaterial",new SetOutcome(set))):Inner.ExecuteAsync(command,context,token);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Equipment material native18 MySQL exact worn proof rollback replay no skill mission and reconnect",()=>Transaction(0));
        yield return("Equipment material native18 skip marker retains worn proof rollback replay and cold restore",()=>Transaction(1));
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Equipment material exact self-target resource costs and independent operation3 ACK",Resources);
        yield return("Equipment material allows loaded cinematic combat layers while rejecting unloaded layers",CinematicLayerGates);
    }
    private static Task CinematicLayerGates()
    {
        var owner=Guid.NewGuid();
        var character=new LocalCharacter(73,0,"LAYER",0,100,1,0,new(ImmutableDictionary<string,long>.Empty),78,0,0,0,0,1,new('A',64))
            {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {Hp=1000}}};
        var account=new LocalAccountSnapshot("local",owner,1,LocalEntryPhase.TownReady,[character],character);
        var layer=new LocalDungeonRoom(2,0,100000656,[]);
        var baseRoom=new LocalDungeonRoom(2,0,100000485,[]){CinematicLayer=layer};
        var definition=new LocalDungeonDefinition(100000197,96,0,2,0,baseRoom){Rooms=[baseRoom],ResourceHash=new('B',64)};
        var run=new LocalDungeonState(owner,1,73,LocalDungeonPhase.Ready,182,[100000197],definition)
            {RunId=Guid.NewGuid(),Room=baseRoom,InCinematicLayer=true,InitializedRooms=ImmutableHashSet.Create(((byte)2,(byte)0))};
        Check.Throws<InvalidDataException>(()=>LocalEquipmentMaterialConsumeRules.RequireRun(account,run));
        Check.Equal(layer,LocalEquipmentMaterialConsumeRules.RequireRun(account,run with {InitializedLayers=ImmutableHashSet.Create(((byte)2,(byte)0))}));
        return Task.CompletedTask;
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Equipment material actual100 dimension equipment costs retain exact resource identity",Actual);}
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalCommerceCatalog(resources);catalog.Prepare();
        foreach(uint id in new uint[]{100260722,100322718,100390333})
        {
            catalog.PreheatItem(id);var rule=catalog.FindEquipmentMaterial(id);
            Check.True(rule is not null);Check.Equal(id,rule!.TemplateId);Check.Equal(3037u,rule.Material);Check.Equal(1u,rule.Count);
            var path=resources.ReadCommerceIndex("equipment").Entries[id];Check.Equal(resources.Probe(path).Sha256,rule.ResourceHash);
        }
        return Task.CompletedTask;
    }
    private static Task Resources()
    {
        var catalog=CommerceTests.FixtureCatalog(equipment:true,equipmentSuffix:Effect);
        Check.Equal(3037u,catalog.FindEquipmentMaterial(20)!.Material);Check.Equal(1u,catalog.FindEquipmentMaterial(20)!.Count);
        foreach(var invalid in new[]{Effect.Replace("3037 1","3037 2"),Effect.Replace("3037 1","3033 1"),
            Effect.Replace("`myself` -1","`enemy` -1"),Effect.Replace("[/then]",""),
            Effect.Replace("[consume item]\n3037 1","[consume item]\n3037 1\n[consume item]\n3037 1")})
            Check.True(CommerceTests.FixtureCatalog(equipment:true,equipmentSuffix:invalid).FindEquipmentMaterial(20) is null);
        // Quoted UI text cannot add a cost declaration to an otherwise ordinary item.
        Check.True(CommerceTests.FixtureCatalog(equipment:true,equipmentSuffix:"[detail explain]\n`[then]\n[consume item]\n3037 1\n[/then]`\n").FindEquipmentMaterial(20) is null);
        var request=LocalInventoryDiscardPackets.Read(Body());
        Check.Bytes(Convert.FromHexString("010D0000000800120708EF02100118031800"),LocalInventoryDiscardPackets.EquipmentMaterialAccepted(request.Rows));
        Check.Throws<ProtocolException>(()=>LocalInventoryDiscardPackets.SkillMaterialAccepted(request.Rows));
        Check.Throws<ProtocolException>(()=>LocalInventoryDiscardPackets.Accepted(request.Rows));
        Check.Throws<ProtocolException>(()=>LocalInventoryDiscardPackets.EquipmentMaterialAccepted([new(3,367,3037,2)]));
        foreach(byte state in new byte[]{0,1})
            LocalEquipmentMaterialConsumeRules.RequireRequest(new(1,0,0,state,[new(3,367,3037,1)]));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentMaterialConsumeRules.RequireRequest(new(1,0,0,2,[new(3,367,3037,1)])));
        return Task.CompletedTask;
    }
    private static byte[] Body()=>Convert.FromHexString("1000000010001A0A080310EF0218DD172001200000");
    private static async Task Transaction(byte state)
    {
        byte[] Body()=>Convert.FromHexString(state==0?"1000000010001A0A080310EF0218DD172001200000":"1000000010001A0A080310EF0218DD172001200001");
        string source="";
        var catalog=CommerceTests.FixtureCatalog(equipment:true,equipmentSuffix:Effect,change:(texts,_)=>source=texts["equipment/local.equ"]);
        var hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source)));var items=new Items(hash);
        var executor=new Executor();await using var session=new GameSession(16,executor);
        await using var f=await QuestCinematicTests.Fixture.CreateMySql(session.Id);var store=(MySqlStateStore)f.AssetsStore;
        var seeded=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[new(items.Get(3037)!,3,new(0,0)),new(items.Get(20)!,1,new(123,45))],new());
        using(var write=await store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,seeded,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var worn=LocalItemRules.WithItems(f.Assets,LocalItemRules.All(f.Assets).Select(r=>r.Template.TemplateId==20?r with {Location=3,Slot=12}:r));
        using(var write=await store.PrepareAssetsAsync(f.Account,f.Assets,worn,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        LocalItemAsset[] weiyang=
        [
            new(Guid.NewGuid(),new(400410171,LocalItemKind.WeiyangOdd,0,99,ushort.MaxValue,1,0,1,ushort.MaxValue,new('B',64))
                {WeaponQualification=LocalWeaponQualification.None,Weiyang=new(0,2,"[sealing]")},1,47,0,
                new(1,0){WeiyangOdd=new(new(6,-30,0),null,null,null)},ImmutableArray.Create(new byte[119]),[]),
            new(Guid.NewGuid(),new(490015175,LocalItemKind.WeiyangCompass,0,99,ushort.MaxValue,1,0,1,ushort.MaxValue,new('C',64))
                {WeaponQualification=LocalWeaponQualification.None,Weiyang=new(0,2,"",1,400000187)},1,48,0,
                new(0,0){WeiyangCompass=new(First:3,Second:7,NormalMonsterCount:5)},ImmutableArray.Create(new byte[119]),[])
        ];
        // Existing typed inventory in this isolated fixture is unrelated to the C18 debit.
        // Seed it directly rather than authorizing ordinary acquisition of Weiyang assets.
        await using(var db=await f.OpenMySqlAsync())
        foreach(var row in weiyang)
        {
            using var insert=db.CreateCommand();insert.CommandText="""
                INSERT INTO local_asset_uid_registry(uid) VALUES(@uid);
                INSERT INTO local_asset_position_registry(account,location,slot)
                SELECT @account,@location,@slot WHERE @location=48;
                INSERT INTO local_item_assets(account,character_id,instance_id,template_json,count,location,slot,attributes_json,raw119,detail)
                VALUES(@account,@character,@instance,@template,1,@location,@slot,@attributes,@core,X'')
                """;
            insert.Parameters.AddWithValue("@uid",row.InstanceId.ToByteArray(bigEndian:true));insert.Parameters.AddWithValue("@account",f.Account.Account);
            insert.Parameters.AddWithValue("@character",row.Location==48?null:f.Account.Selected!.Id);
            insert.Parameters.AddWithValue("@instance",row.InstanceId.ToString("N"));
            insert.Parameters.AddWithValue("@template",JsonSerializer.SerializeToUtf8Bytes(row.Template));
            insert.Parameters.AddWithValue("@attributes",JsonSerializer.SerializeToUtf8Bytes(row.Attributes));
            insert.Parameters.AddWithValue("@location",row.Location);insert.Parameters.AddWithValue("@slot",row.Slot);
            insert.Parameters.AddWithValue("@core",row.Raw119.ToArray());await insert.ExecuteNonQueryAsync();
        }
        f.Assets=await store.ReadAssetsAsync(f.Account,default);
        async Task WeiyangUnchanged()
        {
            var persisted=await store.ReadAssetsAsync(f.Account,default);
            foreach(var snapshot in new[]{f.Assets,persisted})
            {
                var actual=LocalItemRules.All(snapshot).Where(row=>LocalWeiyangAssetRules.IsWeiyang(row.Template)).ToArray();
                Check.Equal(2,actual.Length);
                foreach(var expected in weiyang)
                    Check.True(LocalItemRules.Same(expected,actual.Single(row=>row.InstanceId==expected.InstanceId)),
                        "C18 must preserve the complete unrelated jade and shared compass instances");
            }
        }
        await WeiyangUnchanged();
        var now=new DateTimeOffset(2026,10,19,6,0,0,TimeSpan.FromHours(8));
        var definition=BattlePassMissionTests.Definition();
        definition=definition with {Missions=definition.Missions.SetItem(1,new(1,5,200,15,"colorless skill",3037))};
        store.BindBattlePassDefinition(definition,()=>now);
        var refresh=LocalBattlePassMissionRules.PlanRefresh(f.Account,f.Assets,definition,now);
        using(var write=await store.PrepareBattlePassMissionAsync(f.Account,f.Assets,refresh,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var room=new LocalDungeonRoom(0,0,100,[]);
        var dungeon=new LocalDungeonDefinition(10,1,0,0,0,room){ResourceHash=new('A',64)};
        var run=new LocalDungeonState(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,LocalDungeonPhase.Ready,0,[],dungeon)
            {RunId=Guid.NewGuid(),InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
        executor.Inner=new LocalCommerceExecutor(store,catalog,items,new FoundationExecutor());
        await session.SubmitAsync(new Set(f.Account,f.Assets,run));
        var handler=LocalCommerceModule.Routes().Single(r=>r.Key.Opcode==18).Value;
        var frames=new List<WirePacket>();bool failSend=false;RouteResult? last=null;
        var context=new RouteContext(session,(bytes,_)=>
        {
            if(failSend){failSend=false;throw new IOException("Synthetic post-COMMIT send failure");}
            frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask);
        async Task Send(byte[] body,ushort seq)
        {
            frames.Clear();var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,18,seq,body),TransportKind.Game,PacketDirection.ClientToServer);
            try{last=await handler.HandleAsync(packet,context,default);}
            finally{f.Account=session.Snapshot.Get<LocalAccountSnapshot>()!;f.Assets=session.Snapshot.Get<LocalAssetsSnapshot>()!;}
        }
        void Rejected()=>Check.Bytes(Convert.FromHexString("0000000400000008001800"),frames.Single().Body);
        int Progress()=>f.Account.Premium.BattlePass.MissionState.Daily.Single(r=>r.Id==1).Progress;
        var before=f.Assets;string facts=await f.ReadFactsAsync();
        var request=new LocalEquipmentMaterialConsumeCommand(289,0,0,state,[new(3,367,3037,1)]);
        var plan=LocalEquipmentMaterialConsumeRules.Plan(f.Account,before,request,run,items,catalog,now);
        using(var abandoned=await store.PrepareEquipmentMaterialConsumeAsync(f.Account,before,plan,items,catalog,default)){}
        Check.Equal(facts,await f.ReadFactsAsync());await WeiyangUnchanged();
        await Check.ThrowsAsync<InvalidDataException>(async()=>
        {using var forged=await store.PrepareEquipmentMaterialConsumeAsync(f.Account,before,plan with {Assets=plan.Assets with {Cera=plan.Assets.Cera+1}},items,catalog,default);});
        Check.Throws<InvalidDataException>(()=>LocalEquipmentMaterialConsumeRules.ValidatePlan(f.Account,before,plan with {Equipment=Guid.NewGuid()},items,catalog));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentMaterialConsumeRules.Plan(f.Account,before,request,run,items,
            CommerceTests.FixtureCatalog(equipment:true,equipmentSuffix:Effect+"\n"),now));
        await f.ExecuteMySqlAsync("CREATE TRIGGER fail_equipment_material BEFORE UPDATE ON local_shared_material_assets FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='equipment material rollback'");
        try{await Send(Body(),290);Rejected();Check.Equal("LocalCommercePersistenceFailure",last!.Outcome);Check.Equal(facts,await f.ReadFactsAsync());await WeiyangUnchanged();}
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER fail_equipment_material");}
        await Send(Body(),291);
        Check.Bytes(Convert.FromHexString("010D0000000800120708EF02100118031800"),frames[0].Body);
        Check.True(frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{18,13}));
        Check.Equal(2u,LocalItemRules.All(f.Assets).Single(r=>r.Template.TemplateId==3037).Count);Check.Equal(0,Progress());
        Check.Equal(0L,f.Account.Premium.CrystalExpiresAt);await WeiyangUnchanged();
        var accepted=f.Assets;await Send(Body(),291);Check.True(LocalItemRules.SameAssets(accepted,f.Assets));Check.Equal(0,Progress());await WeiyangUnchanged();
        var resetMarker=Body();resetMarker[^1]=(byte)(1-state);await Send(resetMarker,291);
        Check.True(LocalItemRules.SameAssets(accepted,f.Assets),"The one-shot native marker must not authorize a second debit for the same request");
        var bagOnly=LocalItemRules.WithItems(accepted,LocalItemRules.All(accepted).Select(r=>r.Template.TemplateId==20?r with {Location=0,Slot=9}:r));
        var withoutWeapon=f.Account with {Selected=f.Account.Selected! with {Weapon=null,Worn=[]}};
        Check.Throws<InvalidDataException>(()=>LocalEquipmentMaterialConsumeRules.Plan(withoutWeapon,bagOnly,request,run,items,catalog,now));
        foreach(var invalid in new[]{Body()[..^1].Append((byte)2).ToArray(),
            Convert.FromHexString("1000000010001A0A080310EF0218DD172002200000"),
            Convert.FromHexString("1000000010021A0A080310EF0218DD172001200000"),
            Convert.FromHexString("1000000010001A0A080310EE0218DD172001200000")})
        {await Send(invalid,292);Rejected();Check.True(LocalItemRules.SameAssets(accepted,f.Assets));}
        executor.Inner=new LocalCommerceExecutor(store,CommerceTests.FixtureCatalog(equipment:true),items,new FoundationExecutor());
        await Send(Body(),292);Rejected();Check.True(LocalItemRules.SameAssets(accepted,f.Assets));
        executor.Inner=new LocalCommerceExecutor(store,catalog,items,new FoundationExecutor());
        await session.SubmitAsync(new Set(f.Account,f.Assets,run with {Phase=LocalDungeonPhase.Loading}));
        await Send(Body(),292);Rejected();
        var layer=new LocalDungeonRoom(0,0,100000656,[]);
        var layeredDungeon=dungeon with {Start=room with {CinematicLayer=layer},Rooms=[room with {CinematicLayer=layer}]};
        var layeredRun=run with {Definition=layeredDungeon,Room=layeredDungeon.Start,InCinematicLayer=true};
        await session.SubmitAsync(new Set(f.Account,f.Assets,layeredRun));
        await Send(Body(),292);Rejected();
        await session.SubmitAsync(new Set(f.Account,f.Assets,layeredRun with {InitializedLayers=ImmutableHashSet.Create(((byte)0,(byte)0))}));
        await Send(Body(),293);Check.Equal(1u,LocalItemRules.All(f.Assets).Single(r=>r.Template.TemplateId==3037).Count);await WeiyangUnchanged();
        await Send(Body(),293);Check.Equal(1u,LocalItemRules.All(f.Assets).Single(r=>r.Template.TemplateId==3037).Count);await WeiyangUnchanged();
        await session.SubmitAsync(new Set(f.Account,f.Assets,run));
        failSend=true;await Check.ThrowsAsync<IOException>(()=>Send(Body(),294));
        Check.Equal(0,LocalItemRules.All(f.Assets).Count(r=>r.Template.TemplateId==3037));await WeiyangUnchanged();
        var empty=f.Assets;await Send(Body(),294);Check.True(LocalItemRules.SameAssets(empty,f.Assets));
        await Send(Body(),295);Rejected();Check.True(LocalItemRules.SameAssets(empty,f.Assets));
        Check.Equal(before.Gold,f.Assets.Gold);Check.Equal(before.Cera,f.Assets.Cera);Check.Equal(0,Progress());await WeiyangUnchanged();
        var old=f.Account;await f.Reconnect(Guid.NewGuid());Check.Equal(0,LocalItemRules.All(f.Assets).Count(r=>r.Template.TemplateId==3037));Check.Equal(0,Progress());await WeiyangUnchanged();
        var stale=await executor.Inner.ExecuteAsync(request,new(old.OwnerGuid,new(true,0,null,
            ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),old).Add(typeof(LocalAssetsSnapshot),empty).Add(typeof(LocalDungeonState),run))),default);
        Check.Equal(LocalCommerceStatus.LeaseLost,((LocalCommerceOutcome)stale.Outcome!).Result);
        // The narrowed ordinary pickup path must preserve the same unrelated
        // typed inventories after reconnect, including their complete options.
        var ordinary=new LocalItemTemplate(90001,LocalItemKind.Stackable,65,120,ushort.MaxValue,99,0,1,ushort.MaxValue,new('D',64));
        foreach(bool gold in new[]{true,false})
        {
            var pickup=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],
                gold?[]:[new(ordinary,1,new(0,0))],new(Gold:gold?17:0),
                new("dungeon-pickup:with-weiyang:"+gold,"input","result"),preferQuickSlots:false);
            using(var abandoned=await store.PrepareDungeonPickupAsync(f.Account,f.Assets,f.Account.Selected!,pickup,default)){}
            await WeiyangUnchanged();
            using(var write=await store.PrepareDungeonPickupAsync(f.Account,f.Assets,f.Account.Selected!,pickup,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
            await WeiyangUnchanged();
        }
        await f.Reconnect(Guid.NewGuid());await WeiyangUnchanged();
        Check.Equal(before.Gold+17,f.Assets.Gold);Check.Equal(1u,f.Assets.Items.Single(row=>row.Template.TemplateId==90001).Count);
    }
}
