using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class WeiyangCompassBoxTests
{
    private static Task Grades()
    {
        foreach(var input in new (uint Box,byte Min,byte Max,int Draws,int Pools)[]{(490707519,5,9,1,3),(490708127,5,9,1,3),(490707958,10,14,1,1),
            (490708567,11,17,1,1),(490708842,11,17,1,1),(490017502,3,3,3,1),(490017505,10,10,10,1)})
        foreach(bool upper in new[]{false,true})
        {
            var f=new Fixture(input.Box,input.Min,input.Max,input.Draws);
            f.Catalog.PoolCount=input.Pools;f.Catalog.AfterFirstTrade=input.Box==490708842;
            int count=input.Draws*input.Pools;
            var recipe=LocalWeiyangCompassBoxRules.Generate(f.Account,f.Assets,f.Command(),f.Catalog,f.Catalog,f.At,n=>upper?n-1:0);
            var plan=LocalWeiyangCompassBoxRules.Plan(f.Account,f.Assets,f.Command(),recipe,f.Catalog,f.Catalog,f.Catalog,f.At);
            var results=plan.Assets.Items.Where(r=>r.Location==48).ToArray();
            Check.Equal(count,results.Length);
            Check.Equal(count,results.Select(r=>r.Slot).Distinct().Count());
            Check.True(results.All(r=>r.Count==1&&r.Template.Weiyang!.Floor==(upper?input.Max:input.Min)&&r.Attributes.WeiyangCompass is not null));
            Check.True(results.All(r=>r.Template.Weiyang!.AccountAfterFirstTrade==f.Catalog.AfterFirstTrade&&r.Attributes.Binding==0));
            Check.Equal(1U,plan.Assets.Items.Single(r=>r.Location==0).Count);
            LocalWeiyangCompassBoxRules.Validate(f.Account,f.Assets,plan,f.Catalog,f.Catalog,f.Catalog);
            var existing=new LocalItemAsset(Guid.NewGuid(),f.Catalog.Get(101)!,1,48,0,
                new(0,0){WeiyangCompass=recipe.Compass.State},ImmutableArray.Create(new byte[119]),[]);
            var full=f.Assets with {Items=f.Assets.Items.AddRange(Enumerable.Range(0,100-count+1)
                .Select(slot=>existing with {InstanceId=Guid.NewGuid(),Slot=(ushort)slot}))};
            Check.Throws<InvalidDataException>(()=>LocalWeiyangCompassBoxRules.Plan(f.Account,full,f.Command(),recipe,f.Catalog,f.Catalog,f.Catalog,f.At));
        }
        return Task.CompletedTask;
    }

    private static async Task MultipleExecutor()
    {
        foreach(var input in new (uint Box,byte Floor,int Draws,int Pools,bool Trade)[]{(490017505,10,10,1,false),(490707519,5,1,3,false),(490708842,11,1,1,true)})
        {
        var f=new Fixture(input.Box,input.Floor,input.Floor,input.Draws);f.Catalog.PoolCount=input.Pools;f.Catalog.AfterFirstTrade=input.Trade;
        var store=new Store(f);int draws=0,count=input.Draws*input.Pools;
        var executor=new LocalWeiyangCompassBoxExecutor(store,f.Catalog,f.Catalog,f.Catalog,new FoundationExecutor(),()=>f.At,n=>{draws++;return 0;});
        CommandContext Context(params IModuleState[] states)=>new(store.Account.OwnerGuid,new(true,0,null,
            new IModuleState[]{store.Account,store.Assets}.Concat(states).ToImmutableDictionary(s=>s.GetType())));
        var effect=await executor.ExecuteAsync(f.Command(),Context(),default);
        Check.True(effect.Prepared is not null,(effect.Outcome as LocalCommerceOutcome)?.Reason??"Missing multiple compass write");
        Check.True(effect.Prepared!.Commit() is null);var outcome=(LocalCommerceOutcome)effect.Prepared.Success.Outcome!;effect.Prepared.Dispose();
        Check.Equal(count,outcome.Grants.Length);Check.Equal(count,outcome.Grants.Select(g=>g.InstanceId).Distinct().Count());
        Check.Equal(count,outcome.GiftRewards.Length);Check.True(outcome.GiftRewards.All(r=>r.Count==1&&r.AttachType==(input.Trade?8:5)));
        Check.True(outcome.GiftRewardAttachTypes.Values.All(value=>value==(input.Trade?8:5)));
        Check.True(outcome.Grants.All(g=>g.Location==48&&g.InstanceId!=Guid.Empty&&g.Granted==1));
        int sampled=draws;var replay=await executor.ExecuteAsync(f.Command(),Context(outcome.Replay!),default);
        Check.Equal(LocalCommerceStatus.Replayed,((LocalCommerceOutcome)replay.Outcome!).Result);
        Check.Equal(sampled,draws);Check.Equal(1,store.Prepares);
        store.Rollback=true;
        var failed=await executor.ExecuteAsync(f.Command() with {Seq=2},Context(),default);
        Check.True(failed.Prepared is not null);
        Check.Equal(LocalCommerceStatus.PersistenceFailure,((LocalCommerceOutcome)failed.Prepared!.Commit()!.Outcome!).Result);failed.Prepared.Dispose();
        Check.Equal(count,store.Assets.Items.Count(r=>r.Location==48));Check.Equal(1U,store.Assets.Items.Single(r=>r.Location==0).Count);
        }
    }
}
