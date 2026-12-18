using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class BattlePassExperienceItemTests
{
    private sealed class FaultStore(ILocalAssetsStore actual,bool after):ILocalAssetsStore
    {
        public IOException Cause {get;}=new("Synthetic uncertain Battle Pass experience COMMIT");
        public int Commits,Disposals;
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)=>actual.ReadAssetsAsync(expected,token);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)
            =>actual.PrepareAssetsAsync(expected,before,next,token);
        public async ValueTask<IPreparedLocalAssetsWrite> PrepareBattlePassExperienceItemAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalBattlePassExperienceItemPlan plan,CancellationToken token)
            =>new Write(this,await actual.PrepareBattlePassExperienceItemAsync(expected,before,plan,token),after);
        private sealed class Write(FaultStore owner,IPreparedLocalAssetsWrite actual,bool after):IPreparedLocalAssetsWrite
        {
            private bool _disposed;
            public LocalAccountSnapshot ProposedAccount=>actual.ProposedAccount;
            public LocalAssetsSnapshot ProposedAssets=>actual.ProposedAssets;
            public void Commit(){owner.Commits++;if(after)actual.Commit();throw owner.Cause;}
            public void Dispose(){if(_disposed)return;_disposed=true;owner.Disposals++;actual.Dispose();}
        }
    }
    private static async Task UnknownCommit()
    {
        foreach(bool committed in new[]{false,true})
        {
            await using var f=await QuestCinematicTests.Fixture.CreateMySql();await Seed(f,2);
            var store=new FaultStore(f.AssetsStore,committed);
            var executor=new LocalBattlePassExecutor(store,Season,new Catalog(),new FoundationExecutor(),()=>Now,new Catalog(),TownCatalog);
            await using var owner=new GameSession(8,new Bootstrap(f,executor));await f.Reconnect(owner.Id);
            await owner.SubmitAsync(new ObserveFrameCommand("SyntheticPassExpBoot"));var before=f.Assets;
            Exception? observed=null;try{await owner.SubmitAsync(Plan(f).Request);}catch(Exception error){observed=error;}
            Check.True(ReferenceEquals(store.Cause,observed));await owner.Completion.WaitAsync(TimeSpan.FromSeconds(10));
            Check.True(!owner.Snapshot.Active);Check.True(ReferenceEquals(observed,owner.UncertainCommit!.Cause));
            Check.True(LocalItemRules.SameAssets(before,owner.Snapshot.Get<LocalAssetsSnapshot>()!));
            Check.Equal(1,store.Commits);Check.Equal(1,store.Disposals);
            await FatigueItemTests.ReconnectCold(f,Guid.NewGuid());
            Check.Equal(committed?1u:2u,f.Assets.Items.Single().Count);
            Check.Equal(committed?2:1,f.Account.Premium.BattlePass.Level);
            Check.Equal(committed?1:0,f.Assets.Receipts.Count);
        }
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual PVF490709596 Battle Pass experience source prepares its complete1000XP definition",ActualResource);}
    private static Task ActualResource()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalBattlePassExperienceResources(resources);Check.Equal(1,catalog.Prepare([Item]));
        var item=catalog.GetBattlePassExperienceItem(Item)!;Check.Equal(1000,item.Amount);
        Check.Equal("C2503B4A4917DDE0602D90BEE607C70B6FA10B0A70950A559CBBCDB815E3F9A0",item.Template.ResourceHash);
        Check.True(item.Places.SequenceEqual(new[]{"village","seria room","dont use assult"}));
        Check.Equal(1,catalog.SourceTemplates.Count());return Task.CompletedTask;
    }
}
