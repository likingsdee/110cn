using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalPartyDungeonHostTests
{
    private static async Task OrdinaryScopeCleanup()
    {
        foreach(string change in new[]{"Owner","Epoch","Selection","Scene","Return"})
        {
            await using var fixture=await Fixture.Create();var player=fixture.Core.Players[0];
            var account=player.Account;var channel=player.Session.Snapshot.Get<LocalChannelState>()!;
            var error=new IOException("Injected failure after ordinary scope change: "+change);
            var handler=new ScopeChange(async()=>
            {
                if(change=="Owner")await player.Publish(account with {OwnerGuid=Guid.NewGuid()});
                else if(change=="Epoch")await player.Publish(account with {Epoch=account.Epoch+1});
                else if(change=="Selection")await player.Publish(channel with {SelectionGeneration=channel.SelectionGeneration+1});
                else if(change=="Scene")await player.Publish(channel with {Kind=LocalChannelKind.SpecialLobby});
                else await player.Publish(account with {Phase=LocalEntryPhase.CharacterList,Selected=null});
            },error);
            var module=new LocalPartyModule(fixture.Core.World);
            var packet=new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,63,400,false,[],[]);
            try{await module.HandleAsync(packet,handler,fixture.Contexts[0],fixture.Token);throw new InvalidOperationException("Missing original failure");}
            catch(IOException actual){Check.True(ReferenceEquals(error,actual));}
            var survivor=fixture.Core.World.For(fixture.Core.Players[1].Identity)!;
            Check.Equal(1,survivor.Members.Length);Check.Equal(fixture.Core.Players[1].Session.Id,survivor.Leader);
            Check.True(fixture.Queued.Any(batch=>batch.Receiver==1&&batch.Has(0,9)),"Cleanup omitted the surviving member's roster");
        }
    }

    private static async Task OrdinaryInvitationCleanup()
    {
        await using var fixture=await Fixture.Create(unrelated:true);var leader=fixture.Core.Players[0];
        var target=fixture.Core.Players[2];
        var invitation=await fixture.Core.World.InviteAsync(leader.Identity,target.Identity,7,fixture.Token);
        Check.True(invitation.Accepted&&fixture.Core.World.Pending(invitation.Invitation!));
        var account=leader.Account;
        var selecting=new LocalDungeonState(account.OwnerGuid,account.Epoch,account.Selected!.Id,LocalDungeonPhase.Selecting,1,[42]);
        var module=new LocalPartyModule(fixture.Core.World);
        var packet=new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,63,400,false,[],[]);
        await module.HandleAsync(packet,new ScopeChange(()=>leader.Publish(selecting)),fixture.Contexts[0],fixture.Token);
        Check.Equal(2,fixture.Core.World.For(leader.Identity)!.Members.Length);
        await leader.Publish(LocalDungeonState.Empty);
        Check.True(!fixture.Core.World.Pending(invitation.Invitation!),"An ordinary readiness transition revived an old invitation");
        Check.True(!(await fixture.Core.World.AnswerAsync(target.Identity,leader.Identity.Character,true,fixture.Token)).Accepted);
    }

    private static async Task OrdinaryDuringPreparation(bool fail)
    {
        await using var fixture=await Fixture.Create(unrelated:true);
        await fixture.Send(0,15,Selector());
        var preparing=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Core.Store.Preparing=async token=>{preparing.TrySetResult();await release.Task.WaitAsync(token);};
        Task<RouteResult?> entry=fixture.Send(0,16,Enter());
        Task? ordinary=null;int completed=0;bool isolated=false;
        var error=new IOException("Injected unchanged ordinary handler failure");
        var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler=new OrdinaryProbe(fixture.Core.Players[2],entered,fail?error:null);
        try
        {
            // This signal is inside the actual coordinator store call, after
            // the shared topology and both party player owners are reserved.
            await preparing.Task.WaitAsync(fixture.Token);
            Check.True(!entry.IsCompleted);Check.Equal(0,fixture.Core.Store.Commits);
            var module=new LocalPartyModule(fixture.Core.World);
            ordinary=Run();
            await entered.Task.WaitAsync(fixture.Token);
            try{await ordinary.WaitAsync(TimeSpan.FromSeconds(2),fixture.Token);isolated=true;}
            catch(TimeoutException) { }
            Console.WriteLine($"Synthetic party admission preparation barrier: failedHandler={fail}, ordinary completed before release={completed}/8, isolated={isolated}");
            async Task Run()
            {
                for(int index=0;index<8;index++)
                {
                    var packet=new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,63,checked((ushort)(400+index)),false,[],[]);
                    try
                    {
                        await module.HandleAsync(packet,handler,fixture.Contexts[2],fixture.Token);
                        Check.True(!fail,"The original handler failure disappeared");
                    }
                    catch(IOException actual){Check.True(fail&&ReferenceEquals(error,actual),"The original handler error was replaced");}
                    completed++;
                }
            }
        }
        finally
        {
            // Always unblock and join both real operations, including the RED
            // path. A deadline on the observer must not leave old owner work.
            release.TrySetResult();
            Check.Equal("LocalPartyDungeonEntryStarted",(await entry.WaitAsync(fixture.Token))!.Outcome);
            if(ordinary is not null)await ordinary.WaitAsync(fixture.Token);
        }
        Check.Equal(8,completed);Check.Equal(1,fixture.Core.Store.Commits);
        Check.True(fixture.Core.Players.All(player=>player.Session.Snapshot.Active));
        Check.True(isolated,"An unrelated ordinary request waited for the shared party owner's blocked preparation");
    }

    private sealed class OrdinaryProbe(LocalPartyDungeonCoordinatorTests.Player player,TaskCompletionSource entered,Exception? failure) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            // Exercise the unrelated original player queue, without a second
            // account store or invented network/protocol success response.
            await player.Publish();
            entered.TrySetResult();
            if(failure is not null)throw failure;
            return new("OrdinaryIsolationProbe");
        }
    }

    private sealed class ScopeChange(Func<Task> change,Exception? failure=null) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {await change();if(failure is not null)throw failure;return new("OrdinaryScopeChanged");}
    }
}
