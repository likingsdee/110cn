using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    private static Task GiftBatchWire()
    {
        // Captured C160: source77, nine opens, no selections or conditional tail.
        var request=LocalCommercePackets.ReadGiftBoxUse(Convert.FromHexString("4D00090000000000"));
        Check.Equal((ushort)77,request.Slot);Check.Equal(9u,request.OpenCount);
        Check.True(request.Random);Check.Equal(0,request.Candidates.Length);
        Check.Bytes(Convert.FromHexString("010061AE0A004D000900000000000000010063AE0A001B0000000005"),
            LocalCommercePackets.SelectionBoxOpened(GiftBoxId,77,[new(GiftMaterialId,27,5)],9));
        foreach(string invalid in new[]{"4D00000000000000","4D00090000000100","4D00090000000001","4D0009000000"})
            Check.Throws<ProtocolException>(()=>LocalCommercePackets.ReadGiftBoxUse(Convert.FromHexString(invalid)));
        return Task.CompletedTask;
    }
    private static Task GiftBatchRules()
    {
        var(account,before)=GiftState();var source=before.Items.Single() with {Count=9};
        before=before with {Items=[source,GiftRow(GiftTemplate(GiftMaterialId),121,3)]};
        var definition=RandomGift(new LocalGiftBoxRandomPool(1,[new(1,RandomReward(1)),new(1,RandomReward(2))]),
            new(1,[new(1,new(GiftMaterialId,3,GiftTemplate(GiftMaterialId)))])) with {Materials=[new(GiftMaterialId,1)]};
        var picks=new Queue<ulong>([0,0,1,0,0,0]);
        var plan=LocalGiftBoxRules.Plan(account,before,65,[],definition,GiftNow,random:_=>picks.Dequeue(),openCount:3);
        Check.Equal(0,picks.Count);Check.True(plan.Rewards.Select(r=>r.TemplateId).SequenceEqual(new uint[]{GiftStackId,GiftMaterialId,GiftStackId,GiftMaterialId,GiftStackId,GiftMaterialId}));
        Check.True(plan.Rewards.Select(r=>r.Count).SequenceEqual(new uint[]{1,3,2,3,1,3}));
        Check.Equal(6u,plan.Assets.Items.Single(r=>r.InstanceId==source.InstanceId).Count);
        Check.Equal(4L,plan.Assets.Items.Where(r=>r.Template.TemplateId==GiftStackId).Sum(r=>(long)r.Count));
        Check.Equal(9u,plan.Assets.Items.Single(r=>r.Template.TemplateId==GiftMaterialId).Count);
        Check.Equal(3u,plan.Debits.Single(r=>r.InstanceId==source.InstanceId).Count);Check.Equal(9u,source.Count);
        foreach(uint count in new uint[]{0,4,10,4097})
        {
            int draws=0;Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Plan(account,before,65,[],definition,GiftNow,
                random:_=>{draws++;return 0;},openCount:count));Check.Equal(0,draws);
        }
        var weighted=before with {CarryLimits=new(new GiftCapacityPolicy(),12)};
        int calls=0;Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Plan(account,weighted,65,[],definition,GiftNow,
            random:_=>{calls++;return 0;},openCount:3));Check.Equal(0,calls);
        var full=before with {Items=[source,..Enumerable.Range(121,56).Select(slot=>GiftRow(GiftTemplate(GiftMaterialId),(ushort)slot,1000))]};
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Plan(account,full,65,[],definition with {Materials=[]},GiftNow,
            random:_=>{calls++;return 0;},openCount:3));Check.Equal(0,calls);
        return Task.CompletedTask;
    }
    private static async Task GiftBatchTcp()
    {
        string folder=Path.Combine(Program.Work,"gift-batch-tcp");Directory.CreateDirectory(folder);
        await using var path=await CommerceTestDatabase.CreateAsync();await Seed(path);
        Sql(path,"UPDATE local_entry_accounts SET cera=200,asset_revision=asset_revision+1");
        var definition=RandomGift(new LocalGiftBoxRandomPool(1,[new(1,new(20,1,GiftTemplate(20)))]));
        await using var fixture=await Fixture.Create(folder,path,commerce:new GiftCatalog(definition),items:new GiftTemplates());
        LocalAssetsSnapshot committed;
        using(var socket=await fixture.Open())
        {
            await Enter(socket);var owner=fixture.Sessions.Last();
            var bought=await Run(owner,new LocalCashBuyCommand(1810,Enumerable.Repeat(900001u,9).ToImmutableArray()));
            Check.Equal(LocalCommerceStatus.CashBought,bought.Result);var source=bought.Assets!.Items.Single();Check.Equal(9u,source.Count);
            byte[] body=new byte[8];BinaryPrimitives.WriteUInt16LittleEndian(body,source.Slot);BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(2),9);
            string facts=CashCartFacts(path);
            Sql(path,"CREATE TRIGGER reject_gift_batch BEFORE INSERT ON local_weapon_assets FOR EACH ROW BEGIN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='batch rollback'; END");
            await Send(socket,160,body,1811);await GiftRefused(socket,160,1811,"礼盒开启结果保存失败，请稍后重试。");
            await CashCartBarrier(socket,1812);Check.Equal(facts,CashCartFacts(path));
            Sql(path,"DROP TRIGGER reject_gift_batch");
            await Send(socket,160,body,1811);byte[] ack=(await Expected(socket,1,160,1811)).Body;
            Check.Equal(9u,BinaryPrimitives.ReadUInt32LittleEndian(ack.AsSpan(8)));Check.Equal((ushort)9,BinaryPrimitives.ReadUInt16LittleEndian(ack.AsSpan(16)));Check.Equal(108,ack.Length);
            await Expected(socket,0,13,1811);await CashCartBarrier(socket,1813);
            committed=await fixture.Store.ReadAssetsAsync(fixture.Account,default);Check.Equal(9,committed.Weapons.Length);Check.Equal(0,committed.Items.Length);
            var seeds=Enumerable.Range(0,9).Select(i=>BinaryPrimitives.ReadUInt32LittleEndian(ack.AsSpan(22+10*i))).Order().ToArray();
            Check.True(seeds.SequenceEqual(committed.Weapons.Select(w=>w.Weapon.QualitySeed).Order()));Check.True(seeds.All(seed=>seed>0));
            var receipt=committed.Receipts.Single(r=>r.Key.StartsWith("gift-batch:v1:",StringComparison.Ordinal));Check.Equal(9,receipt.Value.Grants.Length);
            facts=CashCartFacts(path);await Send(socket,160,body,1811);Check.Bytes(ack,(await Expected(socket,1,160,1811)).Body);
            await Expected(socket,0,13,1811);await CashCartBarrier(socket,1814);Check.Equal(facts,CashCartFacts(path));
        }
        using var reconnect=await fixture.Open();await Enter(reconnect);var restored=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
        Check.True(LocalItemRules.SameAssets(committed,restored));
    }
    private static async Task GiftBatchUnknownCommit()
    {
        foreach(var fault in new[]{PotionTests.Fault.Before,PotionTests.Fault.After})
        {
            await using var path=await CommerceTestDatabase.CreateAsync();await Seed(path);
            var store=await path.OpenStoreAsync();var faults=new PotionTests.FaultStore(store);
            var definition=RandomGift(new LocalGiftBoxRandomPool(1,[new(1,new(GiftMaterialId,3,GiftTemplate(GiftMaterialId)))]));
            await using var owner=new GameSession(8,new LocalCommerceExecutor(faults,new GiftCatalog(definition),new GiftTemplates(),new LocalEntryExecutor(store,new Characters())));
            await Enter(owner);var bought=await Run(owner,new LocalCashBuyCommand(1820,ImmutableArray.Create(900001u,900001u,900001u)));
            var before=bought.Assets!;var source=before.Items.Single();faults.Next=fault;
            Exception? error=null;try{await Run(owner,RandomCommand(1821,source.Slot) with {OpenCount=3});}catch(Exception ex){error=ex;}
            Check.True(ReferenceEquals(faults.Cause,error));await owner.Completion.WaitAsync(TimeSpan.FromSeconds(10));
            Check.True(!owner.Snapshot.Active);Check.True(LocalItemRules.SameAssets(before,owner.Snapshot.Get<LocalAssetsSnapshot>()!));
            var reopened=await path.RestartStoreAsync();await using var next=new GameSession(8,new LocalEntryExecutor(reopened,new Characters()));await Enter(next);
            var saved=await reopened.ReadAssetsAsync(Account(next),default);bool committed=fault==PotionTests.Fault.After;
            Check.Equal(committed?0:1,saved.Items.Count(r=>r.Template.TemplateId==GiftBoxId));
            Check.Equal(committed?9L:0L,saved.Items.Where(r=>r.Template.TemplateId==GiftMaterialId).Sum(r=>(long)r.Count));
            Check.Equal(committed?1:0,saved.Receipts.Count(r=>r.Key.StartsWith("gift-batch:v1:",StringComparison.Ordinal)));
        }
    }
    private sealed class ContractGiftCatalog(LocalGiftBoxDefinition gift):ILocalCommerceCatalog
    {
        private readonly GiftCatalog inner=new(gift);
        public LocalGiftBoxDefinition? FindGiftBox(uint id)=>inner.FindGiftBox(id);
        public LocalCashOffer ResolveCash(LocalCharacter character,uint id)=>id==900001?new(id,gift.Template.TemplateId,1,7):inner.ResolveCash(character,id);
        public LocalNpcOffer ResolveNpc(LocalCharacter c,uint npc,uint shop,uint id)=>inner.ResolveNpc(c,npc,shop,id);
        public LocalCashPackageOffer ResolvePackage(uint id)=>inner.ResolvePackage(id);
        public uint SalePrice(uint id)=>inner.SalePrice(id);
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint id,Random? random=null)=>inner.DisassemblyRewards(id,random);
        public void RequireNpc(LocalCharacter c,uint npc)=>inner.RequireNpc(c,npc);
    }
    private sealed class ContractGiftTemplates(ILocalItemTemplates actual):ILocalItemTemplates
    {public LocalItemTemplate? Get(uint id)=>id==20?GiftTemplate(20):actual.Get(id);}
    private static async Task GiftBatchContractsTcp()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var resources=new LocalPvfGiftBoxCatalog(provider);resources.Prepare([490708570]);
        var original=resources.Get(490708570)??throw new Exception(resources.UnavailableReasons.GetValueOrDefault(490708570u));
        Check.Equal(4,original.RandomPools.Length);
        var ids=original.RandomPools.Select(p=>p.Entries.Single().Reward.TemplateId).ToArray();
        Check.True(ids.All(id=>LocalContractRegistry.TryGet(id,out _)));
        // The real four-contract PVF source plus one explicit fixture equipment
        // pool exercises a mixed final bag without inventing a real PVF reward.
        var gift=original with {RandomPools=original.RandomPools.Add(new(1,[new(1,new(20,1,GiftTemplate(20)))]))};
        var templates=new LocalPvfItemTemplates(provider);templates.RegisterGiftTemplates(resources.Templates.Values);
        await using var path=await CommerceTestDatabase.CreateAsync();await Seed(path);
        string folder=Path.Combine(Program.Work,"gift-contract-batch");Directory.CreateDirectory(folder);
        await using var fixture=await Fixture.Create(folder,path,commerce:new ContractGiftCatalog(gift),items:new ContractGiftTemplates(templates));
        using var socket=await fixture.Open();await Enter(socket);var owner=fixture.Sessions.Last();
        var bought=await Run(owner,new LocalCashBuyCommand(1830,ImmutableArray.Create(900001u,900001u)));
        Check.Equal(LocalCommerceStatus.CashBought,bought.Result);var before=bought.Assets!;var source=before.Items.Single();
        byte[] request=new byte[8];BinaryPrimitives.WriteUInt16LittleEndian(request,source.Slot);BinaryPrimitives.WriteUInt32LittleEndian(request.AsSpan(2),2);
        Sql(path,"CREATE TRIGGER reject_contract_batch BEFORE INSERT ON local_weapon_assets FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='contract batch rollback'");
        await Send(socket,160,request,1831);await GiftRefused(socket,160,1831,"礼盒开启结果保存失败，请稍后重试。");
        await CashCartBarrier(socket,1832);Check.True(LocalItemRules.SameAssets(before,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
        Sql(path,"DROP TRIGGER reject_contract_batch");long start=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        await Send(socket,160,request,1833);var ack=(await Expected(socket,1,160,1833)).Body;
        Check.Equal(2u,BinaryPrimitives.ReadUInt32LittleEndian(ack.AsSpan(8)));Check.Equal((ushort)10,BinaryPrimitives.ReadUInt16LittleEndian(ack.AsSpan(16)));
        Check.True(Enumerable.Range(0,10).Select(i=>BinaryPrimitives.ReadUInt32LittleEndian(ack.AsSpan(18+10*i)))
            .SequenceEqual(ids.Append(20u).Concat(ids.Append(20u))));
        await Expected(socket,0,13,1833);await CashCartBarrier(socket,1834);
        var saved=await fixture.Store.ReadAssetsAsync(fixture.Account,default);Check.Equal(0,saved.Items.Length);Check.Equal(2,saved.Weapons.Length);
        foreach(uint id in ids)
        {
            Check.True(LocalContractRegistry.TryGet(id,out var grant));long end=LocalPremiumRules.Deadline(saved.Premium,grant.PremiumType);
            Check.True(end>=start+6*86400&&end<=DateTimeOffset.UtcNow.ToUnixTimeSeconds()+6*86400);
        }
        var outcome=owner.Snapshot.Get<LocalCommerceReplay>()!.Result;
        Check.Equal(2,outcome.Grants.Length);Check.True(outcome.Grants.All(g=>saved.Weapons.Any(w=>w.Weapon.InstanceId==g.InstanceId)));
        Check.Equal(1,saved.Receipts.Count(r=>r.Key.StartsWith("gift-batch:v1:",StringComparison.Ordinal)));
        string facts=CashCartFacts(path);await Send(socket,160,request,1833);Check.Bytes(ack,(await Expected(socket,1,160,1833)).Body);
        await Expected(socket,0,13,1833);await CashCartBarrier(socket,1835);
        Check.True(LocalItemRules.SameAssets(saved,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));Check.Equal(facts,CashCartFacts(path));
    }
}
