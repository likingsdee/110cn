using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static class WeiyangChannelAssetsTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Weiyang confirmed channel jade moves retain saved town UID options and immediate replay",Moves);
        yield return("Weiyang channel jade moves reject foreign loading recovery and active-run scenes",RejectedScenes);
        yield return("Weiyang channel move proofs reject changed owners and leave ordinary inventories with their existing executor",Proofs);
    }
    private sealed class Fixture:ILocalAssetsStore
    {
        public LocalAccountSnapshot Account;public LocalAssetsSnapshot Assets;public int Prepares,Commits;
        public readonly LocalItemAsset Source;
        public LocalChannelState Channel=new(LocalChannelKind.SpecialLobby,true,new(126,1,500,330,0)){SpecialChannelId=69};
        public Fixture()
        {
            Guid owner=Guid.NewGuid();var gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {Hp=100}};
            var character=new LocalCharacter(1,0,"未央",0,100,0,0,new(ImmutableDictionary<string,long>.Empty),125,0,500,330,0,0,new('A',64)){Gameplay=gameplay};
            Account=new("local",owner,1,LocalEntryPhase.Selected,[character],character);
            var template=new LocalItemTemplate(100,LocalItemKind.WeiyangOdd,0,99,ushort.MaxValue,1,0,1,ushort.MaxValue,new('A',64))
                {WeaponQualification=LocalWeaponQualification.None,Weiyang=new(0,2,"[sealing]")};
            Source=new(Guid.NewGuid(),template,1,47,0,new(1,0,Binding:1){WeiyangOdd=new(new(6,-1,0))},ImmutableArray.Create(new byte[119]).SetItem(13,1),[]);
            Assets=new(owner,1,1,0,[]){Items=[Source],Gold=123};
        }
        public LocalAssetMove Request=>new(1,47,0,100,1,47,200,0,0,uint.MaxValue,0,0);
        public CommandContext Context(params IModuleState[] extra)=>new(Account.OwnerGuid,new(true,0,null,
            new IModuleState[]{Account,Assets,Channel}.Concat(extra).ToImmutableDictionary(state=>state.GetType())));
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot account,CancellationToken token)
        {token.ThrowIfCancellationRequested();return Task.FromResult(Assets);}
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)
            =>throw new InvalidOperationException("Channel moves must use their dedicated scene proof");
        public ValueTask<IPreparedLocalAssetsWrite> PrepareWeiyangMoveAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalWeiyangMovePlan plan,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();LocalWeiyangMoveRules.Validate(account,before,plan);
            if(plan.Scene is null)throw new InvalidDataException("Missing scene proof");
            Prepares++;return ValueTask.FromResult<IPreparedLocalAssetsWrite>(new Write(this,account,before,plan));
        }
        private sealed class Write(Fixture fixture,LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalWeiyangMovePlan plan):IPreparedLocalAssetsWrite
        {
            public LocalAccountSnapshot ProposedAccount {get;}=LocalAssetsRules.ProposedGameplayAccount(account,before,account.Selected!,plan.Assets);
            public LocalAssetsSnapshot ProposedAssets=>plan.Assets;
            public void Commit(){fixture.Commits++;fixture.Account=ProposedAccount;fixture.Assets=ProposedAssets;}
            public void Dispose(){}
        }
    }
    private static async Task Moves()
    {
        foreach(ushort area in new ushort[]{1,2})
        {
            var f=new Fixture();f.Channel=f.Channel with {Position=f.Channel.Position! with {Area=area}};
            var executor=new LocalWeiyangInventoryExecutor(f,new FoundationExecutor());
            var effect=await executor.ExecuteAsync(new LocalAssetsMoveCommand(f.Request),f.Context(),default);
            Check.True(effect.Prepared is not null,(effect.Outcome as LocalAssetsOutcome)?.Reason??"Channel move was not prepared");
            Check.Equal(0,f.Commits);Check.Equal((ushort)0,f.Assets.Items.Single().Slot);
            using(var write=effect.Prepared!){Check.True(write.Commit() is null);}
            var outcome=(LocalAssetsOutcome)effect.Prepared!.Success.Outcome!;
            Check.Equal(LocalAssetsStatus.Moved,outcome.Result);Check.Equal(LocalEntryPhase.Selected,f.Account.Phase);
            Check.Equal((ushort)125,f.Account.Selected!.Town);Check.Equal((ushort)0,f.Account.Selected.Area);
            var worn=f.Assets.Items.Single();Check.Equal(f.Source.InstanceId,worn.InstanceId);
            Check.Equal((ushort)200,worn.Slot);Check.Equal((byte)0,worn.Attributes.Binding);
            Check.Equal(f.Source.Attributes.WeiyangOdd,worn.Attributes.WeiyangOdd);Check.Equal(123L,f.Assets.Gold);
            var replay=await executor.ExecuteAsync(new LocalAssetsMoveCommand(f.Request),f.Context(),default);
            Check.Equal(LocalAssetsStatus.Replayed,((LocalAssetsOutcome)replay.Outcome!).Result);
            Check.True(replay.Prepared is null);Check.Equal(1,f.Prepares);Check.Equal(1,f.Commits);
        }
    }
    private static async Task RejectedScenes()
    {
        var f=new Fixture();var executor=new LocalWeiyangInventoryExecutor(f,new FoundationExecutor());var channel=f.Channel;
        foreach(var invalid in new[]{channel with {Ready=false},channel with {PendingPlacement=true},channel with {SpecialChannelId=67},
            channel with {Position=channel.Position! with {Area=0}},channel with {Kind=LocalChannelKind.Town}})
        {
            f.Channel=invalid;
            var rejected=await executor.ExecuteAsync(new LocalAssetsMoveCommand(f.Request),f.Context(),default);
            Check.Equal(LocalAssetsStatus.Rejected,((LocalAssetsOutcome)rejected.Outcome!).Result);Check.True(rejected.Prepared is null);
        }
        f.Channel=channel;
        var run=new LocalDungeonState(f.Account.OwnerGuid,f.Account.Epoch,1,LocalDungeonPhase.Loading,246,[],null,0);
        var recovery=new LocalTownRecovery(f.Account.OwnerGuid,f.Account.Epoch,1,Guid.NewGuid()){WeiyangChannel=true};
        foreach(var context in new[]{f.Context(run),f.Context(recovery),f.Context() with {SessionId=Guid.NewGuid()}})
        {
            var rejected=await executor.ExecuteAsync(new LocalAssetsMoveCommand(f.Request),context,default);
            Check.True(rejected.Prepared is null);Check.True(((LocalAssetsOutcome)rejected.Outcome!).Result is LocalAssetsStatus.Rejected or LocalAssetsStatus.LeaseLost);
        }
        Check.Equal(0,f.Prepares);Check.Equal(0,f.Commits);
    }
    private sealed class Fallback:ICommandExecutor
    {
        public int Calls;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {Calls++;return ValueTask.FromResult(new CommandEffect("ExistingInventoryGate"));}
    }
    private static async Task Proofs()
    {
        var f=new Fixture();var scene=LocalWeiyangAssetScene.Capture(f.Context(),f.Account)!;
        var plan=LocalWeiyangMoveRules.Plan(f.Account,f.Assets,f.Request,scene);
        Check.Throws<InvalidDataException>(()=>LocalWeiyangMoveRules.Validate(f.Account,f.Assets,plan with {Scene=scene with {Owner=Guid.NewGuid()}}));
        Check.Throws<InvalidDataException>(()=>LocalWeiyangMoveRules.Validate(f.Account,f.Assets,plan with {Scene=scene with {Epoch=scene.Epoch+1}}));
        Check.Throws<InvalidDataException>(()=>LocalWeiyangMoveRules.Validate(f.Account,f.Assets,plan with {Scene=scene with {Position=scene.Position with {Area=0}}}));
        var fallback=new Fallback();var executor=new LocalWeiyangInventoryExecutor(f,fallback);
        await executor.ExecuteAsync(new LocalAssetsMoveCommand(f.Request with {SourceList=0,DestinationList=3}),f.Context(),default);
        f.Account=f.Account with {Phase=LocalEntryPhase.TownReady};
        await executor.ExecuteAsync(new LocalAssetsMoveCommand(f.Request),f.Context(),default);
        Check.Equal(2,fallback.Calls);Check.Equal(0,f.Prepares);
    }
}
