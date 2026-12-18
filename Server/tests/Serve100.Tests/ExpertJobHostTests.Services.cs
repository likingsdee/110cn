using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class ExpertJobHostTests
{
    private const uint Soul=10100116,Blocker=519998,Extractor=519997;
    private sealed class ServiceTemplates:ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id)=>id switch
        {
            3037 or Soul=>new(id,LocalItemKind.Stackable,121,176,ushort.MaxValue,1000,0,1,ushort.MaxValue,new('A',64)),
            Blocker or Extractor=>new(id,LocalItemKind.Stackable,65,120,ushort.MaxValue,1,0,1,ushort.MaxValue,new('A',64)),
            _=>new ExpertJobOperationTests.Templates().Get(id)??new EquipmentCraftTests.Templates().Get(id)
        };
    }
    private sealed class ServiceCatalog(byte job):ILocalExpertJobCatalog,ILocalExpertJobExtractionCatalog
    {
        internal ExpertJobOperationTests.Catalog Base {get;}=new(job);
        public LocalExpertJobDefinition? FindJob(byte id)=>Base.FindJob(id);
        public LocalExpertJobRecipe? FindRecipe(uint id)=>Base.FindRecipe(id);
        public LocalExpertJobRecipe? FindRecipe(byte id,uint index)=>Base.FindRecipe(id,index);
        public LocalExpertJobCard? FindCard(uint id)=>Base.FindCard(id);
        public LocalExpertJobExtractor? FindExtractor(uint id)=>id==Extractor?new(id,job,1,20,20):null;
        public LocalExpertJobExtractionQuote? QuoteExtraction(byte requested,uint tool,uint equipment,uint saleGold,byte equipmentState,Random random)
            =>requested==job&&tool==Extractor&&equipment==EquipmentCraftTests.Armor?new([new(ExpertJobOperationTests.Material,5)],20):null;
        public LocalExpertJobDisassemblyQuote? QuoteDisassembly(uint template,byte machineLevel,uint saleGold,byte equipmentState,Random random,bool selfService=true)
            =>template==EquipmentCraftTests.Armor?new([new(3037,7),new(ExpertJobOperationTests.Product,1)],3,10):null;
    }
    private sealed class ServiceCommerce:ILocalCommerceCatalog
    {
        public LocalNpcOffer ResolveNpc(LocalCharacter c,uint npc,uint shop,uint template)=>throw new NotSupportedException();
        public LocalCashOffer ResolveCash(LocalCharacter c,uint commodity)=>throw new NotSupportedException();
        public uint SalePrice(uint template)=>1000;
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint template,Random? random=null)
            =>ImmutableDictionary<uint,uint>.Empty.Add(3037,999).Add(Soul,2).Add(3166,999);
        public void RequireNpc(LocalCharacter character,uint npc){if(npc!=144)throw new InvalidDataException();}
    }
    private sealed class ServiceRig: IAsyncDisposable
    {
        internal MySqlTestDatabase Database=null!;internal MySqlWriteLease Lease=null!;internal MySqlStateStore Store=null!;
        internal GameSession Session=null!;internal Owner Owner=null!;internal ServiceCatalog Catalog=null!;
        internal ServiceTemplates Templates=new();internal readonly List<WirePacket> Frames=[];
        private RouteContext _context=null!;private Dictionary<ushort,IFrameHandler> _routes=null!;
        internal LocalAccountSnapshot Account=>Session.Snapshot.Get<LocalAccountSnapshot>()!;
        internal LocalAssetsSnapshot Assets=>Session.Snapshot.Get<LocalAssetsSnapshot>()!;
        internal static async Task<ServiceRig> Create(byte job,LocalGameplayProfile? initial=null)
        {
            var f=new ServiceRig();
            try
            {
                f.Database=await MySqlTestDatabase.CreateAsync();f.Lease=await MySqlLocalEntryTests.Activate(f.Database);f.Store=new(f.Lease);
                f.Owner=new();f.Session=new(16,f.Owner);f.Catalog=new(job);
                var a=await MySqlLocalEntryTests.Roster(f.Store,f.Session.Id);
                var profile=initial??ExpertJobOperationTests.Fixture(job).Account.Selected!.Gameplay;
                // Disassemblers do not carry a production-recipe list in native205.
                if(job==3)profile=profile with {ExpertJob=profile.ExpertJob! with {Recipes=ImmutableHashSet<uint>.Empty}};
                var template=new LocalEntryTests.SyntheticTemplates().Get(0)! with {Gameplay=profile};
                using(var w=await f.Store.PrepareCreateAsync(a,"ExpertSvc",template,1,default)){w.Commit();a=w.Proposed;}
                using(var w=await f.Store.PrepareSaveAsync(a,a with {Phase=LocalEntryPhase.TownReady,Selected=a.Characters.Single()},false,default)){w.Commit();a=w.Proposed;}
                var b=await f.Store.ReadAssetsAsync(a,default);
                using(var w=await f.Store.PrepareGameplayChangeAsync(a,b,a.Selected! with {Level=100},b,default)){w.Commit();a=w.ProposedAccount;b=w.ProposedAssets;}
                f.Owner.Executor=new LocalPartyDungeonGuardExecutor(new LocalExpertJobExecutor(f.Store,f.Catalog,f.Templates,ExpertJobOperationTests.Equipment,new ServiceCommerce(),new FoundationExecutor(),
                    ()=>DateTimeOffset.FromUnixTimeSeconds(ExpertJobOperationTests.Now)));
                await f.Boot(a,b);
                f._routes=LocalExpertJobModule.Routes([],f.Catalog,quests:new ExpertJobQuestTests.Catalog()).ToDictionary(pair=>pair.Key.Opcode,pair=>pair.Value);
                f._context=new(f.Session,(raw,_)=>{f.Frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
                return f;
            }
            catch{await f.DisposeAsync();throw;}
        }
        internal async Task Boot(LocalAccountSnapshot a,LocalAssetsSnapshot b,LocalDungeonState? dungeon=null,LocalDungeonSettlementState? settlement=null)
        {Owner.Initial=new(a,b){Dungeon=dungeon,Settlement=settlement??LocalDungeonSettlementState.Empty};await Session.SubmitAsync(new ObserveFrameCommand("ExpertTestBoot"));}
        internal async Task EnableShop()
        {
            Owner.Initial=Owner.Initial with {TownReady=true};
            await Session.SubmitAsync(new ObserveFrameCommand("ExpertTestBoot"));
            var shop=new LocalExpertJobShopModule(Store,Catalog,Templates,ExpertJobOperationTests.Equipment,new ServiceCommerce(),new ShopClock());
            Owner.Executor=new LocalAssetsExecutor(Store,Owner.Executor,Templates);
            var routes=_routes.Select(row=>new KeyValuePair<RouteKey,IFrameHandler>(
                new(TransportKind.Game,PacketDirection.ClientToServer,1,row.Key),row.Value));
            _routes=shop.Routes(LocalAssetsModule.Routes(routes)).ToDictionary(row=>row.Key.Opcode,row=>row.Value);
        }
        internal async Task Grant(params LocalAssetGrant[] grants)
        {
            var next=LocalAssetsRules.PlanGrant(Account,Assets,grants);
            using var w=await Store.PrepareGameplayChangeAsync(Account,Assets,Account.Selected!,next,default);w.Commit();await Boot(w.ProposedAccount,w.ProposedAssets);
        }
        internal LocalAssetGrant Grant(uint id,uint count=1)=>LocalGiftBoxRules.Grant(Templates.Get(id)!,count,DateTimeOffset.FromUnixTimeSeconds(ExpertJobOperationTests.Now),123456);
        internal async Task Send(ushort op,ushort seq,byte[] body)
        {
            Frames.Clear();var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,op,seq,body),TransportKind.Game,PacketDirection.ClientToServer);
            await _routes[op].HandleAsync(packet,_context,default);
            Check.True(Frames.All(frame=>frame.Sequence==seq||frame is {Class:0,Sequence:0,Opcode:526}||frame is {Class:0,Opcode:356,Sequence:0,Compressed:true}));
        }
        internal async Task<LocalAssetsSnapshot> Read()=>await new MySqlStateStore(Lease).ReadAssetsAsync(Account,default);
        public async ValueTask DisposeAsync()
        {try{if(Session is not null)await Session.DisposeAsync();}finally{try{if(Lease is not null)await Lease.DisposeAsync();}finally{if(Database is not null)await Database.DisposeAsync();}}}
    }
    private static async Task EnrollmentPages()
    {
        var profile=ExpertJobOperationTests.Fixture(1).Account.Selected!.Gameplay with {ExpertJob=null,
            Skills=[new(10,2,102)],SkillStyles=new(1,new([new(11,1,19),new(12,3,20)],7,3))};
        await using var f=await ServiceRig.Create(1,profile);
        var quests=new ExpertJobQuestTests.Catalog();
        f.Owner.Executor=new LocalQuestsExecutor(f.Store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),_=>null,new FoundationExecutor());
        await f.Grant(f.Grant(3037,100));
        var acceptance=await f.Session.SubmitAsync(new LocalQuestAcceptCommand(2702));
        Check.Equal(LocalGameplayStatus.Accepted,((LocalGameplayOutcome)acceptance.Outcome!).Result);
        var module=new LocalQuestsModule(quests,LocalAssetsModule.ProjectGameplayAsync,f.Catalog);
        var route=module.Routes([]).Single(pair=>pair.Key.Opcode==34).Value;
        var context=new RouteContext(f.Session,(raw,_)=>{f.Frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},
            (_,_)=>ValueTask.CompletedTask);
        var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,34,86,
            Convert.FromHexString("22008E0AFFFF0100FFFF")),TransportKind.Game,PacketDirection.ClientToServer);
        await route.HandleAsync(packet,context,default);
        var ack=f.Frames.Single(row=>row is {Class:1,Opcode:34});
        Check.Equal((byte)1,ack.Body[0]);
        Check.Bytes(Convert.FromHexString("03130B0001140C000366BF000102660A000267BF0001"),ack.Body[11..]);
        Check.Bytes(LocalSkillsModule.SkillsBody(f.Account.Selected!),f.Frames.First(row=>row.Opcode==19).Body);
        var saved=(await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default)).Selected!;
        Check.True(LocalItemRules.SameProfile(f.Account.Selected!.Gameplay,saved.Gameplay));
        Check.True((await f.Read()).Items.All(row=>row.Template.TemplateId!=3037));
    }
    private static async Task GiveUpProjection()
    {
        await using var f=await ServiceRig.Create(2);
        f.Catalog.Base.Definition=f.Catalog.Base.Definition with
        {
            GiveUpCosts=[1000,10000,100000,1000000],
            GiveUpClearQuests=ExpertJobQuestTests.Ids.ToImmutableArray(),
            GiveUpDeleteItems=[Extractor]
        };
        await f.Grant(f.Grant(Extractor));
        var wallet=LocalAssetsRules.PlanChange(f.Account,f.Assets,[],[],new(Gold:1234),nextCharacter:f.Account.Selected);
        using(var w=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,wallet,default))
        {w.Commit();await f.Boot(w.ProposedAccount,w.ProposedAssets);}
        var before=f.Assets;await f.Send(239,201,[0]);
        Check.True(f.Frames.Single().Body.SequenceEqual(new byte[]{0,19,0}));
        Check.True(LocalItemRules.SameAssets(before,await f.Read()));
        await f.Send(239,202,[]);
        Check.Equal((ushort)239,f.Frames[0].Opcode);Check.Equal((byte)1,f.Frames[0].Class);
        Check.True(f.Frames[0].Body.SequenceEqual(Convert.FromHexString("01EA00000001")));
        Check.True(f.Frames.Single(frame=>frame.Opcode==205).Body.SequenceEqual(new byte[]{1,0}));
        Check.True(f.Frames.Any(frame=>frame.Opcode==2)&&f.Frames.Any(frame=>frame.Opcode==13));
        Check.Bytes(LocalSkillsModule.SkillsBody(f.Account.Selected!),f.Frames.Single(frame=>frame.Opcode==19).Body);
        Check.True(f.Frames.Single(frame=>frame.Opcode==356) is {Class:0,Sequence:0,Compressed:true});
        Check.True(new ushort[]{561,21}.All(opcode=>f.Frames.Any(frame=>frame.Opcode==opcode)));
        Check.True(f.Account.Selected!.Gameplay.ExpertJob is null);Check.Equal(1u,f.Account.Selected.Gameplay.ExpertJobGiveUpCount);
        var after=await f.Read();Check.Equal(234L,after.Gold);Check.True(after.Items.All(item=>item.Template.TemplateId!=Extractor));
        await f.Send(239,202,[]);
        Check.True(f.Frames[0].Body.SequenceEqual(new byte[]{0,19,0}));
        Check.True(f.Frames.Single(frame=>frame.Opcode==205).Body.SequenceEqual(new byte[]{1,0}));
        Check.True(LocalItemRules.SameAssets(after,await f.Read()));
    }
    private static byte[] DisassemblyBody(ushort owner,ushort[] slots)
    {
        var body=new byte[4+slots.Length*2];BinaryPrimitives.WriteUInt16LittleEndian(body,owner);body[3]=(byte)slots.Length;
        for(int i=0;i<slots.Length;i++)BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4+i*2),slots[i]);return body;
    }
    private static async Task Disassembly()
    {
        await using var f=await ServiceRig.Create(3);
        await f.Grant(f.Grant(EquipmentCraftTests.Armor,2));
        var slots=f.Assets.Items.Where(item=>item.Template.TemplateId==EquipmentCraftTests.Armor).Select(item=>item.Slot).Order().ToArray();
        Check.Equal(2,slots.Length);byte[] request=DisassemblyBody(f.Account.Selected!.Id,slots);
        uint capacity=checked((uint)LocalItemQuickSlots.AcquisitionSlots(f.Templates.Get(Blocker)!,f.Assets)
            .Count(slot=>LocalItemRules.All(f.Assets).All(item=>item.Location!=0||item.Slot!=slot)));
        await f.Grant(f.Grant(Blocker,capacity));
        var full=f.Assets;await f.Send(235,101,request);Check.Equal((byte)0,f.Frames.Single().Body[0]);
        Check.True(LocalItemRules.SameAssets(full,await f.Read()));Check.Equal((ushort)300,f.Account.Selected!.Gameplay.ExpertJob!.Durability);
        var free=LocalAssetsRules.Consume(f.Account,f.Assets,f.Assets.Items.Where(item=>item.Template.TemplateId==Blocker).Select(item=>new LocalAssetDebit(item.InstanceId,item.Count,item)).ToArray());
        using(var w=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,free,default)){w.Commit();await f.Boot(w.ProposedAccount,w.ProposedAssets);}
        var room=new LocalDungeonRoom(0,0,100,[]);
        var run=new LocalDungeonState(f.Session.Id,f.Account.Epoch,f.Account.Selected!.Id,LocalDungeonPhase.Loading,1,[],
            new(1,1,0,0,0,room)){RunId=Guid.NewGuid(),Room=room};
        await f.Boot(f.Account,f.Assets,run);var before=f.Assets;await f.Send(235,102,request);
        Check.Equal((byte)0,f.Frames.Single().Body[0]);Check.True(LocalItemRules.SameAssets(before,await f.Read()));
        foreach(var blocked in new[]{run with {Phase=LocalDungeonPhase.Ready,Definition=null,Room=null},
            run with {Phase=LocalDungeonPhase.Ready,DungeonCleared=true}})
        {
            await f.Boot(f.Account,f.Assets,blocked);await f.Send(235,102,request);
            Check.Equal((byte)0,f.Frames.Single().Body[0]);Check.True(LocalItemRules.SameAssets(before,await f.Read()));
        }
        await f.Boot(f.Account,f.Assets,run with {Phase=LocalDungeonPhase.Ready,SharedPartyGeneration=Guid.NewGuid()});await f.Send(235,103,request);
        Check.Equal((byte)0,f.Frames.Single().Body[0]);Check.True(LocalItemRules.SameAssets(before,await f.Read()));
        await f.Boot(f.Account,f.Assets,run with {Phase=LocalDungeonPhase.Ready});await f.Send(235,103,request);
        Check.Equal((ushort)235,f.Frames[0].Opcode);Check.Equal((byte)1,f.Frames[0].Class);Check.Equal((byte)1,f.Frames[0].Body[0]);
        Check.True(f.Frames.FindIndex(frame=>frame.Opcode==13)>0);Check.Equal((byte)2,f.Frames[0].Body[1]);
        Check.Equal(slots[0],BinaryPrimitives.ReadUInt16LittleEndian(f.Frames[0].Body.AsSpan(2)));
        Check.Equal(slots[1],BinaryPrimitives.ReadUInt16LittleEndian(f.Frames[0].Body.AsSpan(4)));
        Check.Equal(f.Account.Selected!.Id,BinaryPrimitives.ReadUInt16LittleEndian(f.Frames[0].Body.AsSpan(7)));
        Check.Equal(14u,f.Assets.Items.Single(item=>item.Template.TemplateId==3037).Count);
        Check.Equal(4u,f.Assets.Items.Single(item=>item.Template.TemplateId==Soul).Count);
        Check.Equal(2u,f.Assets.Items.Single(item=>item.Template.TemplateId==ExpertJobOperationTests.Product).Count);
        Check.True(!f.Assets.Items.Any(item=>item.Template.TemplateId is EquipmentCraftTests.Armor or 3166));
        Check.Equal((ushort)294,f.Account.Selected.Gameplay.ExpertJob!.Durability);Check.Equal(20u,f.Account.Selected.Gameplay.ExpertJob.Experience);
        var committed=f.Assets;await f.Send(235,103,request);Check.Equal((byte)0,f.Frames[0].Body[0]);
        Check.True(LocalItemRules.SameAssets(committed,await f.Read()));await f.Send(235,104,request);Check.Equal((byte)0,f.Frames.Single().Body[0]);
        Check.True(LocalItemRules.SameAssets(committed,await f.Read()));
    }
    private static async Task Extraction()
    {
        foreach(byte job in new byte[]{1,2,4})
        {
            await using var f=await ServiceRig.Create(job);await f.Grant(f.Grant(Extractor),f.Grant(EquipmentCraftTests.Armor));
            var tool=f.Assets.Items.Single(item=>item.Template.TemplateId==Extractor);var source=f.Assets.Items.Single(item=>item.Template.TemplateId==EquipmentCraftTests.Armor);
            var body=new byte[6];body[0]=job;BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1),tool.Slot);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),source.Slot);
            await f.Send(408,301,body);Check.Equal((ushort)408,f.Frames[0].Opcode);Check.Equal((byte)1,f.Frames[0].Body[0]);
            Check.Equal(15,f.Frames[0].Body.Length);Check.Equal(source.Slot,BinaryPrimitives.ReadUInt16LittleEndian(f.Frames[0].Body.AsSpan(2)));
            Check.Equal((byte)1,f.Frames[0].Body[4]);Check.Equal(ExpertJobOperationTests.Material,BinaryPrimitives.ReadUInt32LittleEndian(f.Frames[0].Body.AsSpan(7)));
            Check.Equal(5u,BinaryPrimitives.ReadUInt32LittleEndian(f.Frames[0].Body.AsSpan(11)));
            Check.True(f.Frames.FindIndex(frame=>frame.Opcode==13)>0);Check.True(!f.Assets.Items.Any(item=>item.InstanceId==source.InstanceId));
            Check.True(LocalItemRules.Same(tool,f.Assets.Items.Single(item=>item.InstanceId==tool.InstanceId)));
            Check.Equal(5u,f.Assets.Items.Single(item=>item.Template.TemplateId==ExpertJobOperationTests.Material).Count);
            Check.True(!f.Assets.Items.Any(item=>item.Template.TemplateId is 3037 or Soul));
            Check.Equal(20u,f.Account.Selected!.Gameplay.ExpertJob!.Experience);
            var committed=f.Assets;await f.Send(408,301,body);Check.Equal((byte)0,f.Frames[0].Body[0]);
            Check.True(LocalItemRules.SameAssets(committed,await f.Read()));await f.Send(408,302,body);Check.Equal((byte)0,f.Frames.Single().Body[0]);
            Check.True(LocalItemRules.SameAssets(committed,await f.Read()));
            var restored=await new MySqlStateStore(f.Lease).ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
            Check.Equal(20u,restored.Selected!.Gameplay.ExpertJob!.Experience);
        }
    }
    private static async Task SelfEnchantStall()
    {
        var profile=ExpertJobOperationTests.Fixture(1).Account.Selected!.Gameplay;
        await using var f=await ServiceRig.Create(1,profile with {ExpertJob=profile.ExpertJob! with {Durability=3}});
        f.Catalog.Base.Recipe=f.Catalog.Base.Recipe with {IsEnchant=true};
        f.Catalog.Base.Card=new(EquipmentCraftTests.Card,2,1,EquipmentCraftTests.Bead,ExpertJobOperationTests.Book,[0,1,2]);
        f.Catalog.Base.Definition=f.Catalog.Base.Definition with {MaximumShopFee=10000,CompoundRates=[],
            EnchantDurabilityReduction=1,EnchantDurabilityMinimumLevel=1,Repairs=[new(1,10000,300),new(2,10000,300)],
            MonsterCardExperience=[new(1,[100,100,100,100,100],100,20,20),new(2,[100,100,100,100,100],100,20,20)]};
        await f.Grant(f.Grant(EquipmentCraftTests.Card,3),f.Grant(EquipmentCraftTests.Armor),f.Grant(EquipmentCraftTests.Armor),
            f.Grant(EquipmentCraftTests.Armor),f.Grant(ExpertJobOperationTests.Material,10));
        await f.EnableShop();

        var seller=f.Account.Selected!;
        var expert=seller.Gameplay.ExpertJob!;
        await f.Send(590,1,new PacketWriter().U8(3).U32(1).U8(expert.Level).U32(100)
            .U16(seller.X).U16(seller.Y).U16(ushort.MaxValue).Bytes());
        var open=f.Session.Snapshot.Get<LocalExpertJobShopState>()!;
        Check.True(open.Active);
        await f.Send(591,2,new PacketWriter().U16(seller.Id).Bytes());
        Check.Equal((byte)1,f.Frames.Single(frame=>frame.Opcode==591).Body[0]);

        var card=f.Assets.Items.Single(row=>row.Template.TemplateId==EquipmentCraftTests.Card);
        var targets=f.Assets.Items.Where(row=>row.Template.TemplateId==EquipmentCraftTests.Armor).ToArray();
        for(int index=0;index<targets.Length;index++)
        {
            var target=targets[index];
            byte location=index==1?(byte)3:(byte)0;
            ushort slot=index==1?(ushort)17:target.Slot;
            var request=new PacketWriter().U16(seller.Id).U32(ExpertJobOperationTests.Book).U8(2)
                .U8(location).U16(slot).U8(0).U16(card.Slot).Bytes();
            await f.Send(593,checked((ushort)(3+index*4)),request);
            Check.Equal((ushort)593,f.Frames[0].Opcode);
            Check.Equal((byte)1,f.Frames[0].Body[0]);
            Check.Equal((byte)1,f.Frames[0].Body[1]);
            Check.True(f.Frames.Skip(1).Any(frame=>frame is {Class:0,Opcode:14}));
            Check.True(f.Frames.All(frame=>frame.Opcode!=13));
            Check.Equal(index==1?2:1,f.Frames.Count(frame=>frame.Opcode==14));
            Check.Equal(index==1,f.Frames.Any(frame=>frame.Opcode==2));
            var shop=f.Session.Snapshot.Get<LocalExpertJobShopState>()!;
            Check.Equal(open.ShopId,shop.ShopId);
            Check.Equal(index<2,shop.Active);
            Check.Equal(index==2,f.Frames.Any(frame=>frame.Opcode==526));
            Check.Equal(EquipmentCraftTests.Card,LocalItemRules.All(f.Assets).Single(row=>row.InstanceId==target.InstanceId).Attributes.Enchantment);

            if(index==0)
            {
                // The production client equips the first result, then unequips it and selects another target.
                await Move(4,target.Slot,EquipmentCraftTests.Armor,0);
                await Move(5,target.Slot,0,EquipmentCraftTests.Armor);
                await Move(6,targets[1].Slot,EquipmentCraftTests.Armor,0);
            }
        }
        var persisted=await f.Read();
        Check.True(persisted.Items.All(row=>row.InstanceId!=card.InstanceId));
        Check.Equal(3,LocalItemRules.All(persisted).Count(row=>row.Attributes.Enchantment==EquipmentCraftTests.Card));

        async Task Move(ushort sequence,ushort slot,uint source,uint destination)
        {
            await f.Send(19,sequence,new PacketWriter().U8(0).U16(slot).U32(source).U32(1).U8(3)
                .U16(17).U32(destination).U32(0).U32(uint.MaxValue).U8(0).U8(0).Bytes());
            Check.Equal((byte)1,f.Frames.Single(frame=>frame is {Class:1,Opcode:19}).Body[0]);
            Check.True(f.Frames.All(frame=>frame.Opcode is not (526 or 13)));
            Check.Equal(open,f.Session.Snapshot.Get<LocalExpertJobShopState>());
        }
    }

    private static async Task EnchantAndBead()
    {
        await using var f=await ServiceRig.Create(1);
        f.Catalog.Base.Recipe=f.Catalog.Base.Recipe with {IsEnchant=true};
        f.Catalog.Base.Card=new(EquipmentCraftTests.Card,2,1,EquipmentCraftTests.Bead,ExpertJobOperationTests.Book,[0,1,2]);
        f.Catalog.Base.Definition=f.Catalog.Base.Definition with {CompoundRates=[],EnchantDurabilityReduction=1,EnchantDurabilityMinimumLevel=1,MonsterCardExperience=
            [new(1,[100,100,100,100,100],100,20,20),new(2,[100,100,100,100,100],100,20,20)]};
        await f.Grant(f.Grant(EquipmentCraftTests.Card,3),f.Grant(EquipmentCraftTests.Bead,3),f.Grant(EquipmentCraftTests.Armor),f.Grant(ExpertJobOperationTests.Material,10));
        var card=f.Assets.Items.Single(item=>item.Template.TemplateId==EquipmentCraftTests.Card);
        var attributes=card.Attributes with {EnchantUpgradeCount=2};var raw=card.Raw119.SetItem(18,2);
        await using(var connection=await f.Database.Factory.OpenAsync(default))
        {
            using var sql=connection.CreateCommand();sql.CommandText="UPDATE local_item_assets SET attributes_json=@attributes,raw119=@raw WHERE instance_id=@id";
            sql.Parameters.AddWithValue("@attributes",JsonSerializer.SerializeToUtf8Bytes(attributes));sql.Parameters.AddWithValue("@raw",raw.ToArray());
            sql.Parameters.AddWithValue("@id",card.InstanceId.ToString("N"));Check.Equal(1,await sql.ExecuteNonQueryAsync());
        }
        await f.Boot(f.Account,await f.Read());
        var target=f.Assets.Items.Single(item=>item.Template.TemplateId==EquipmentCraftTests.Armor);
        var request=new byte[13];BinaryPrimitives.WriteUInt16LittleEndian(request,f.Account.Selected!.Id);
        BinaryPrimitives.WriteUInt32LittleEndian(request.AsSpan(2),ExpertJobOperationTests.Book);request[6]=2;
        BinaryPrimitives.WriteUInt16LittleEndian(request.AsSpan(8),target.Slot);BinaryPrimitives.WriteUInt16LittleEndian(request.AsSpan(11),card.Slot);
        var room=new LocalDungeonRoom(0,0,100,[]);
        var run=new LocalDungeonState(f.Session.Id,f.Account.Epoch,f.Account.Selected.Id,LocalDungeonPhase.Ready,1,[],
            new(1,1,0,0,0,room)){RunId=Guid.NewGuid(),Room=room};
        var settlement=new LocalDungeonSettlementState(f.Session.Id,f.Account.Epoch,f.Account.Selected.Id,run.RunId,401);
        var before=f.Assets;
        foreach(var blocked in new[]{run with {Phase=LocalDungeonPhase.Loading},run with {Death=new(0,0,401,0,"")},
            run with {SharedPartyGeneration=Guid.NewGuid()},run with {InCinematicLayer=true},run with {DungeonCleared=true},
            run with {Definition=run.Definition! with {Abaddon=true}}})
        {
            await f.Boot(f.Account,f.Assets,blocked);await f.Send(593,199,request);
            Check.Equal((byte)0,f.Frames.Single().Body[0]);Check.True(LocalItemRules.SameAssets(before,await f.Read()));
        }
        await f.Boot(f.Account,f.Assets,run,settlement);await f.Send(593,199,request);
        Check.Equal((byte)0,f.Frames.Single().Body[0]);Check.True(LocalItemRules.SameAssets(before,await f.Read()));
        await f.Boot(f.Account,f.Assets,run,settlement with {ResultSent=true,ExitOption=0});await f.Send(593,199,request);
        Check.Equal((byte)0,f.Frames.Single().Body[0]);Check.True(LocalItemRules.SameAssets(before,await f.Read()));
        await f.Boot(f.Account,f.Assets,run);
        await f.Send(239,200,[]);Check.Equal((byte)0,f.Frames.Single().Body[0]);
        await f.Send(240,200,[]);Check.Equal((byte)0,f.Frames.Single().Body[0]);
        await f.Send(593,201,request);Check.Equal((ushort)593,f.Frames[0].Opcode);Check.Equal((byte)1,f.Frames[0].Body[0]);
        Check.Equal(299,BinaryPrimitives.ReadInt32LittleEndian(f.Frames[0].Body.AsSpan(7)));
        Check.Equal(2,BinaryPrimitives.ReadInt32LittleEndian(f.Frames[0].Body.AsSpan(11)));
        Check.Equal(0,BinaryPrimitives.ReadInt32LittleEndian(f.Frames[0].Body.AsSpan(15)));
        Check.True(f.Frames.FindIndex(frame=>frame.Opcode==14)>0);
        Check.True(f.Frames.All(frame=>frame.Opcode!=13));
        Check.Equal(2u,f.Assets.Items.Single(item=>item.Template.TemplateId==EquipmentCraftTests.Card).Count);
        var enchanted=f.Assets.Items.Single(item=>item.InstanceId==target.InstanceId);
        Check.Equal(EquipmentCraftTests.Card,enchanted.Attributes.Enchantment);Check.Equal((byte)2,enchanted.Attributes.EnchantUpgradeCount);
        Check.Equal((ushort)299,f.Account.Selected.Gameplay.ExpertJob!.Durability);Check.Equal(20u,f.Account.Selected.Gameplay.ExpertJob.Experience);
        var committed=f.Assets;await f.Send(593,201,request);Check.True(LocalItemRules.SameAssets(committed,await f.Read()));
        Check.True(f.Frames.All(frame=>frame.Opcode!=2));Check.Equal(run,f.Session.Snapshot.Get<LocalDungeonState>());
        var invalid=request.ToArray();invalid[6]=1;await f.Send(593,202,invalid);Check.Equal((byte)0,f.Frames.Single().Body[0]);
        var craft=new byte[8];BinaryPrimitives.WriteUInt32LittleEndian(craft,ExpertJobOperationTests.Book);
        BinaryPrimitives.WriteUInt16LittleEndian(craft.AsSpan(4),1);BinaryPrimitives.WriteUInt16LittleEndian(craft.AsSpan(6),card.Slot);
        await f.Boot(f.Account,f.Assets,run with {DungeonCleared=true},settlement with {ResultSent=true});
        await f.Send(238,203,craft);Check.Equal((byte)1,f.Frames.Single(frame=>frame.Class==1&&frame.Opcode==238).Body[0]);
        var saved=await f.Read();var beads=saved.Items.Where(item=>item.Template.TemplateId==EquipmentCraftTests.Bead).ToArray();
        Check.Equal(2,beads.Length);Check.Equal(3u,beads.Single(item=>item.Attributes.EnchantUpgradeCount==0).Count);
        Check.Equal(1u,beads.Single(item=>item.Attributes.EnchantUpgradeCount==2).Count);Check.Equal((byte)2,beads.Single(item=>item.Attributes.EnchantUpgradeCount==2).Raw119[18]);
        Check.Equal(1u,saved.Items.Single(item=>item.Template.TemplateId==EquipmentCraftTests.Card).Count);
        Check.Equal((ushort)299,f.Account.Selected.Gameplay.ExpertJob!.Durability);
        f.Catalog.Base.Definition=f.Catalog.Base.Definition with {EnchantDurabilityMinimumLevel=3};
        await f.Send(593,204,request);Check.Equal((byte)1,f.Frames[0].Body[0]);
        Check.True(!f.Assets.Items.Any(item=>item.Template.TemplateId==EquipmentCraftTests.Card));
        Check.Equal((ushort)299,f.Account.Selected.Gameplay.ExpertJob!.Durability);
        f.Catalog.Base.Definition=f.Catalog.Base.Definition with {Repairs=[new(2,10000,300)]};
        var funded=LocalAssetsRules.PlanChange(f.Account,f.Assets,[],[],new(Gold:1000),nextCharacter:f.Account.Selected);
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,funded,default))
        {write.Commit();await f.Boot(write.ProposedAccount,write.ProposedAssets,run);}
        long gold=f.Assets.Gold;await f.Send(603,205,[]);
        Check.Equal((byte)1,f.Frames.Single(frame=>frame.Opcode==603).Body[0]);
        Check.Equal(gold-34,f.Assets.Gold);Check.Equal((ushort)300,f.Account.Selected.Gameplay.ExpertJob!.Durability);
        await f.Send(603,205,[]);Check.Equal(gold-34,(await f.Read()).Gold);
    }
}
