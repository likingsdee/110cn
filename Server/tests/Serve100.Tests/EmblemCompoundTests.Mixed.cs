using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class EmblemCompoundTests
{
    // Synthetic grades/colours and weights are independent policy vectors, not PVF probabilities.
    private sealed class MixedCatalog:ILocalEmblemCompoundCatalog
    {
        public ImmutableArray<LocalEmblemCompoundSource> Sources {get;init;}=[Source(2500101,1),Source(2500102,2),
            Source(2500122,2),Source(2500103,3),Source(2500104,4),Source(2500107,7)];
        public bool Bundle;
        public LocalItemTemplate Red {get;init;}=Template(2600001);
        public LocalItemTemplate Blue {get;}=Template(2600002);
        public LocalItemTemplate Fragment {get;}=Template(490706607) with {FirstBagSlot=121,LastBagSlot=176};
        private static LocalItemTemplate Template(uint id)=>new(id,LocalItemKind.Stackable,289,360,ushort.MaxValue,1000,0,1,
            ushort.MaxValue,new('C',64)){PvfGiftItem=true};
        private static LocalEmblemCompoundSource Source(uint id,int grade)=>new(Template(id),grade);
        public LocalEmblemCompoundSource? Source(uint id)=>Sources.SingleOrDefault(s=>s.Template.TemplateId==id);
        public LocalEmblemCompoundDefinition? Recipe(int grade,int count)
        {
            if(grade is not (1 or 2 or 3 or 4 or 7)||count is <2 or >5||grade is 4 or 7&&count!=2)return null;
            if(Bundle&&grade==2&&count==2)
                return new(900000,ImmutableDictionary<uint,LocalEmblemCompoundNode>.Empty
                    .Add(900000,new(null,[new(1,[new(1,new(Red.TemplateId,1,Red)),new(3,new(Blue.TemplateId,1,Blue))]),
                        new(1,[new(1,new(900001,2,null))])]))
                    .Add(900001,new(null,[new(1,[new(1,new(Fragment.TemplateId,3,Fragment))])]))
                    .Add(Red.TemplateId,new(Red,[])).Add(Blue.TemplateId,new(Blue,[])).Add(Fragment.TemplateId,new(Fragment,[])));
            var output=Template(checked((uint)(2600000+grade*100+count)));
            return new(output.TemplateId,ImmutableDictionary<uint,LocalEmblemCompoundNode>.Empty.Add(output.TemplateId,new(output,[])));
        }
    }
    private static (LocalAccountSnapshot Account,LocalAssetsSnapshot Assets) MixedFacts(MixedCatalog catalog)
    {
        var template=new LocalEntryTests.SyntheticTemplates().Get(0)!;
        var character=new LocalCharacter(1,0,"Mixed",0,22,1,2,template.Stats,39,0,2000,240,5,0,template.SourceHash)
            {Gameplay=new([],new(0,13,0,0,156,156,0,100,80),LocalQuestState.Empty,true)};
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character);
        var empty=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,character.Id,character.Revision,[]){Coin=LocalEntryRules.InitialRevivalCoins};
        var pending=LocalAssetMutations.PlanChange(account,empty,[],catalog.Sources.Select(s=>LocalGiftBoxRules.Grant(s.Template,10,DateTimeOffset.UtcNow)).ToImmutableArray(),new());
        var assets=LocalItemRules.WithItems(pending,pending.Items.Select(item=>item with {InstanceId=Guid.NewGuid()}));
        character=character with {Revision=assets.Revision};return(account with {Selected=character,Characters=[character]},assets);
    }
    private static LocalEmblemCompoundCommand MixedRequest(LocalAssetsSnapshot assets,params uint[] ids)=>new(400,
        ids.Select(id=>new LocalEmblemCompoundInput(assets.Items.Single(i=>i.Template.TemplateId==id).Slot,id)).ToImmutableArray());
    private sealed class RewardTemplates(LocalItemTemplate emblem):ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint template)=>template==emblem.TemplateId?emblem:null;
    }
    private static Task TimedRewards()
    {
        const long now=1800000000;
        var catalog=new MixedCatalog {Bundle=true};
        var (account,assets)=MixedFacts(catalog);
        LocalAssetsSnapshot SetDeadline(uint id,long end,LocalAssetsSnapshot before)=>LocalItemRules.WithItems(before,before.Items.Select(row=>
        {
            if(row.Template.TemplateId!=id)return row;
            var raw=row.Raw119.ToArray();System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(56),checked((int)end));
            return row with {Attributes=row.Attributes with {ExpiresAt=end},Raw119=raw.ToImmutableArray()};
        }));
        var first=SetDeadline(2500102,now+80,assets);
        var both=SetDeadline(2500104,now+40,first);
        foreach(var (before,expected) in new (LocalAssetsSnapshot,long?)[]{(both,now+40),(first,now+80),(assets,null)})
        foreach(var order in new[]{new uint[]{2500102,2500104},new uint[]{2500104,2500102}})
        {
            var plan=LocalEmblemCompoundRules.Plan(account,before,MixedRequest(before,order),catalog,now,2);
            var result=plan.Assets.Items.Single(i=>i.Template.TemplateId==catalog.Red.TemplateId);
            Check.Equal(expected,result.Attributes.ExpiresAt);
            Check.Equal(expected??0,(long)System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(result.Raw119.AsSpan(56,4)));
            Check.Equal((long?)null,plan.Assets.Items.Single(i=>i.Template.TemplateId==catalog.Fragment.TemplateId).Attributes.ExpiresAt);
            LocalEmblemCompoundRules.ValidatePlan(account,before,plan);
            if(expected is {} expiry)
            {
                var committed=LocalItemRules.WithItems(plan.Assets,plan.Assets.Items.Select(row=>row.InstanceId==Guid.Empty?row with {InstanceId=Guid.NewGuid()}:row));
                var templates=new RewardTemplates(catalog.Red with {PvfGiftItem=false});
                Check.True(ReferenceEquals(committed,LocalInventoryExpiryRules.Plan(account,committed,templates,DateTimeOffset.FromUnixTimeSeconds(expiry-1))));
                var retired=LocalInventoryExpiryRules.Plan(account,committed,templates,DateTimeOffset.FromUnixTimeSeconds(expiry));
                Check.True(retired.Items.All(row=>row.Template.TemplateId!=catalog.Red.TemplateId));
                Check.Equal(1,retired.Receipts.Count-committed.Receipts.Count);
                Check.True(ReferenceEquals(retired,LocalInventoryExpiryRules.Plan(account,retired,templates,DateTimeOffset.FromUnixTimeSeconds(expiry))));
            }
        }
        var shorter=new MixedCatalog {Bundle=true,Red=catalog.Red with {ResourceExpiration=now+10}};
        var capped=LocalEmblemCompoundRules.Plan(account,both,MixedRequest(both,2500104,2500102),shorter,now,2);
        Check.Equal((long?)(now+10),capped.Assets.Items.Single(i=>i.Template.TemplateId==catalog.Red.TemplateId).Attributes.ExpiresAt);
        Check.True(!capped.Assets.Items.Single(i=>i.Template.TemplateId==catalog.Red.TemplateId).Attributes.CompoundEmblemDeadline);
        Check.Throws<InvalidDataException>(()=>LocalEmblemCompoundRules.Plan(account,both,MixedRequest(both,2500104,2500102),catalog,now+40,2));
        return Task.CompletedTask;
    }
    private static Task MixedRules()
    {
        var c=new MixedCatalog();var(account,assets)=MixedFacts(c);long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        // Expected pools are written explicitly so neither input order nor the first grade can define the policy.
        (uint[] Inputs,uint Output)[] vectors=[
            ([2500104,2500101],2600102),([2500107,2500102],2600202),([2500104,2500103],2600302),
            ([2500107,2500104],2600402),([2500107,2500107],2600702),([2500102,2500122],2600202),
            ([2500107,2500102,2500103],2600203),([2500107,2500104,2500102,2500122],2600204),
            ([2500107,2500104,2500103,2500122,2500102],2600205),([2500103,2500104,2500101],2600103),
            ([2500104,2500103,2500107,2500101],2600104),([2500103,2500103,2500104,2500107,2500101],2600105),
            ([2500107,2500104,2500103],2600303),([2500107,2500104,2500103,2500103],2600304),
            ([2500107,2500104,2500103,2500103,2500107],2600305)];
        foreach(var (inputs,output) in vectors)
        foreach(var ids in new[]{inputs,inputs.Reverse().ToArray()})
        {
            var plan=LocalEmblemCompoundRules.Plan(account,assets,MixedRequest(assets,ids),c,now,123);
            Check.True(plan.Rewards.SequenceEqual([new LocalEmblemCompoundReward(output,1)]));
            foreach(var source in assets.Items)
                Check.Equal(source.Count-(uint)ids.Count(id=>id==source.Template.TemplateId),
                    plan.Assets.Items.Single(i=>i.Template.TemplateId==source.Template.TemplateId).Count);
            Check.Equal(assets.Gold,plan.Assets.Gold);LocalEmblemCompoundRules.ValidatePlan(account,assets,plan);
        }
        foreach(var ids in new uint[][]{[2500104,2500107,2500104],[2500107,2500107,2500107],
            [2500101],[2500101,2500102,2500103,2500104,2500107,2500122]})
            Check.Throws<InvalidDataException>(()=>LocalEmblemCompoundRules.Plan(account,assets,MixedRequest(assets,ids),c,now,123));
        c.Bundle=true;
        // These fixed .NET seed vectors hit roll0, the exact 1/3 weight boundary and the final roll3.
        foreach(var (seed,roll,reward) in new (int,int,uint)[]{(0,3,2600002),(1,1,2600002),(2,0,2600001)})
        {
            Check.Equal((long)roll,new Random(seed).NextInt64(4));
            var request=MixedRequest(assets,2500104,2500102);
            var plan=LocalEmblemCompoundRules.Plan(account,assets,request,c,now,seed);
            Check.True(plan.Rewards.SequenceEqual([new(reward,1),new(490706607,6)]));
            Check.Equal(6u,plan.Assets.Items.Single(i=>i.Template.TemplateId==490706607).Count);
            Check.Throws<InvalidDataException>(()=>LocalEmblemCompoundRules.ValidatePlan(account,assets,plan with {Rewards=[new(reward,1)]}));
        }
        return Task.CompletedTask;
    }
    private static async Task MixedStorage()
    {
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();
        var c=new MixedCatalog {Bundle=true,Sources=new MixedCatalog().Sources.Select(s=>s.Template.TemplateId==2500102
            ?s with {Template=s.Template with {RelativeLifetimeSeconds=3600}}:s).ToImmutableArray()};
        var next=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],c.Sources.Select(s=>LocalGiftBoxRules.Grant(s.Template,10,DateTimeOffset.UtcNow)).ToImmutableArray(),new());
        using(var grant=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default))
        {grant.Commit();f.Account=grant.ProposedAccount;f.Assets=grant.ProposedAssets;}
        var request=MixedRequest(f.Assets,2500104,2500102);string facts=await f.ReadFactsAsync();
        var plan=LocalEmblemCompoundRules.Plan(f.Account,f.Assets,request,c,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),2);
        using(var abandoned=await f.AssetsStore.PrepareEmblemCompoundAsync(f.Account,f.Assets,plan,default)){}
        Check.Equal(facts,await f.ReadFactsAsync());
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var tampered=await f.AssetsStore.PrepareEmblemCompoundAsync(f.Account,f.Assets,
            plan with {Assets=plan.Assets with {Gold=plan.Assets.Gold+1}},default);});
        Check.Equal(facts,await f.ReadFactsAsync());
        await using var owner=new GameSession(8,new Bootstrap(f,new LocalEmblemCompoundExecutor(f.AssetsStore,c,new FoundationExecutor())));
        await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("CompoundBoot"));
        var effect=await owner.SubmitAsync(request);Check.Equal(LocalAvatarCompoundStatus.Used,((LocalEmblemCompoundOutcome)effect.Outcome!).Result);
        var committed=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.Equal(9u,committed.Items.Single(i=>i.Template.TemplateId==2500102).Count);
        Check.Equal(9u,committed.Items.Single(i=>i.Template.TemplateId==2500104).Count);
        Check.Equal(6u,committed.Items.Single(i=>i.Template.TemplateId==490706607).Count);
        var reward=committed.Items.Single(i=>i.Template.TemplateId is 2600001 or 2600002);
        var inputDeadline=f.Assets.Items.Single(i=>i.Template.TemplateId==2500102).Attributes.ExpiresAt;
        Check.True(inputDeadline.HasValue);Check.Equal(inputDeadline,reward.Attributes.ExpiresAt);
        Check.Equal(inputDeadline!.Value,(long)System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(reward.Raw119.AsSpan(56,4)));
        Check.True(committed.Items.All(i=>i.InstanceId!=Guid.Empty));
        string committedFacts=await f.ReadFactsAsync();
        effect=await owner.SubmitAsync(request);Check.Equal(LocalAvatarCompoundStatus.Replay,((LocalEmblemCompoundOutcome)effect.Outcome!).Result);
        Check.Equal(committedFacts,await f.ReadFactsAsync());Check.True(LocalItemRules.SameAssets(committed,owner.Snapshot.Get<LocalAssetsSnapshot>()!));
        var cold=await f.ColdMySqlStoreAsync();
        Check.True(LocalItemRules.SameAssets(committed,await cold.ReadAssetsAsync(owner.Snapshot.Get<LocalAccountSnapshot>()!,default)));
    }
    private static async Task MixedUnknownCommit()
    {
        foreach(bool after in new[]{false,true})
        {
            await using var f=await QuestCinematicTests.Fixture.CreateMySql();var c=new MixedCatalog {Bundle=true};
            var next=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],c.Sources.Select(s=>LocalGiftBoxRules.Grant(s.Template,10,DateTimeOffset.UtcNow)).ToImmutableArray(),new());
            using(var grant=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default))
            {grant.Commit();f.Account=grant.ProposedAccount;f.Assets=grant.ProposedAssets;}
            var store=new FaultStore(f.AssetsStore,after);
            await using var owner=new GameSession(8,new Bootstrap(f,new LocalEmblemCompoundExecutor(store,c,new FoundationExecutor())));
            await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("CompoundBoot"));var before=f.Assets;
            Exception? observed=null;
            try{await owner.SubmitAsync(MixedRequest(before,2500104,2500102));}catch(Exception error){observed=error;}
            Check.True(ReferenceEquals(store.Cause,observed));await owner.Completion.WaitAsync(TimeSpan.FromSeconds(10));
            Check.True(!owner.Snapshot.Active);Check.True(ReferenceEquals(observed,owner.UncertainCommit!.Cause));
            Check.Equal(1,store.Calls);Check.Equal(1,store.Disposals);Check.True(LocalItemRules.SameAssets(before,owner.Snapshot.Get<LocalAssetsSnapshot>()!));
            await f.Reconnect(Guid.NewGuid());var cold=await f.ColdMySqlStoreAsync();var saved=await cold.ReadAssetsAsync(f.Account,default);
            foreach(uint id in new uint[]{2500102,2500104})
                Check.True(LocalItemRules.Same(before.Items.Single(i=>i.Template.TemplateId==id) with {Count=after?9u:10u},saved.Items.Single(i=>i.Template.TemplateId==id)));
            Check.Equal(after?6u:0u,saved.Items.SingleOrDefault(i=>i.Template.TemplateId==490706607)?.Count??0);
            Check.Equal(after?1:0,saved.Items.Count(i=>i.Template.TemplateId is 2600001 or 2600002));
        }
    }
}
