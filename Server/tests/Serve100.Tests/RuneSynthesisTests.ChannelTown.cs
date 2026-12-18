using Serve100.Game;

namespace Serve100.Tests;

internal static partial class RuneSynthesisTests
{
    private sealed class SceneCatalog(Catalog inner,LocalTownPoint point):ILocalRuneSynthesisCatalog
    {
        public System.Collections.Immutable.ImmutableArray<LocalRuneGiftCandidate> Candidates=>inner.Candidates;
        public LocalRuneSynthesisRecipe? Recipe(byte group,byte mode,uint rarity)=>inner.Recipe(group,mode,rarity);
        public LocalRuneSynthesisTicket? Ticket(uint template)=>inner.Ticket(template);
        public void RequireAccess(LocalCharacter character,byte group)
        {
            if(LocalTownRules.Point(character)!=point)throw new InvalidDataException("Synthesis NPC is absent from this actual town scene");
            inner.RequireAccess(character,group);
        }
        public void RequirePortableAccess(LocalCharacter character)
        {
            if(LocalTownRules.Point(character)!=point)throw new InvalidDataException("Portable synthesis location differs from the actual scene");
            inner.RequirePortableAccess(character);
        }
    }
    private static async Task ChannelTownExecutor()
    {
        var f=Setup();
        foreach(var(account,channel) in ChannelTownFeatureTestStore.Lobbies(f.Account))
        {
            var store=new ChannelTownFeatureTestStore(f.Assets);
            var executor=new LocalRuneSynthesisExecutor(store,new SceneCatalog(f.Catalog,channel.Position!),new FoundationExecutor());
            var effect=await executor.ExecuteAsync(Request,ChannelTownFeatureTestStore.Context(account,f.Assets,channel),default);
            Check.True(effect.Prepared is not null,$"C1650 rejected an admitted actual channel scene: {(effect.Outcome as LocalRuneSynthesisOutcome)?.Reason}");
            using var prepared=effect.Prepared!;var outcome=(LocalRuneSynthesisOutcome)prepared.Success.Outcome!;
            Check.Equal(LocalAvatarCompoundStatus.Used,outcome.Result);Check.Equal(1,store.Prepares);
            Check.Equal(account.Phase,outcome.Account.Phase);
            Check.Equal(LocalTownRules.Point(account.Selected!),LocalTownRules.Point(outcome.Account.Selected!));
            var plan=store.SynthesisPlan!;Check.True(plan.TownScene is not null);
            Check.Throws<InvalidDataException>(()=>LocalRuneSynthesisRules.ValidatePlan(account,f.Assets,plan with
                {TownScene=plan.TownScene! with {Owner=Guid.NewGuid()}}));
            var nextStore=new ChannelTownFeatureTestStore(outcome.Assets!);
            var nextExecutor=new LocalRuneSynthesisExecutor(nextStore,new SceneCatalog(f.Catalog,channel.Position!),new FoundationExecutor());
            var oldRequest=Request with {NativeRequestIsNew=false};
            var replay=await nextExecutor.ExecuteAsync(oldRequest,ChannelTownFeatureTestStore.Context(outcome.Account,outcome.Assets!,channel,outcome.Replay!),default);
            Check.Equal(LocalAvatarCompoundStatus.Replay,((LocalRuneSynthesisOutcome)replay.Outcome!).Result);
            var other=await nextExecutor.ExecuteAsync(oldRequest,ChannelTownFeatureTestStore.Context(outcome.Account,outcome.Assets!,
                channel with {SelectionGeneration=8},outcome.Replay!),default);
            Check.Equal(LocalAvatarCompoundStatus.Rejected,((LocalRuneSynthesisOutcome)other.Outcome!).Result);
            foreach(var invalid in new[]{channel with {Ready=false},channel with {PendingPlacement=true},channel with {Kind=LocalChannelKind.FreeDuel}})
            {
                var refused=await executor.ExecuteAsync(Request,ChannelTownFeatureTestStore.Context(account,f.Assets,invalid),default);
                Check.Equal(LocalAvatarCompoundStatus.Rejected,((LocalRuneSynthesisOutcome)refused.Outcome!).Result);
            }
        }
    }
}
