using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class ItemActionDispatchTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("C507 centralized action map selects one module and retains unknown fallback",Dispatch);
        yield return("C507 middleware preserves registration scope and rejects malformed bodies before dispatch",Middleware);
    }
    private sealed class Handler(string name,List<string> trace,IFrameHandler? inner=null):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            trace.Add(name);
            if(inner is null)return new(name);
            var result=await inner.HandleAsync(packet,context,token);
            trace.Add(name+"After");return result;
        }
    }
    private static WirePacket Packet(uint action,int length=19)
    {
        var body=new byte[length];if(length>=11)BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(7),action);
        return PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,507,19,body),TransportKind.Game,PacketDirection.ClientToServer);
    }
    private static RouteContext Context(GameSession session)=>new(session,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask);
    private static async Task Dispatch()
    {
        var trace=new List<string>();IFrameHandler handler=new Handler("Fallback",trace);
        foreach(var owner in Enum.GetValues<LocalItemActionOwner>())
            handler=LocalItemActionModule.Register(handler,owner,new Handler(owner.ToString(),trace));
        await using var session=new GameSession(8,new FoundationExecutor());
        (uint Action,LocalItemActionOwner Owner)[] expected=[
            (58,LocalItemActionOwner.FatigueItem),(65,LocalItemActionOwner.AvatarConversion),(72,LocalItemActionOwner.Mileage),
            (136,LocalItemActionOwner.EpicDesign),(180,LocalItemActionOwner.RuneReconfiguration),(193,LocalItemActionOwner.Level100Capsule),(203,LocalItemActionOwner.DamageFont),
            (230,LocalItemActionOwner.PetSkin),(239,LocalItemActionOwner.Communicator),(242,LocalItemActionOwner.Background),
            (245,LocalItemActionOwner.BattlePassExperienceItem),(294,LocalItemActionOwner.WatcherGaugeBox),
            (77,LocalItemActionOwner.QuestTicket),(101,LocalItemActionOwner.QuestTicket),(uint.MaxValue,LocalItemActionOwner.QuestTicket)];
        foreach(var row in expected)
        {
            trace.Clear();var result=await handler.HandleAsync(Packet(row.Action),Context(session),default);
            Check.Equal(row.Owner.ToString(),result.Outcome);Check.Equal(row.Owner.ToString(),trace.Single());
        }
        handler=LocalItemActionModule.Register(new Handler("Original",trace),LocalItemActionOwner.QuestTicket,new Handler("Quest",trace));
        foreach(uint action in new uint[]{58,77,193,245,uint.MaxValue})
            Check.Equal("Quest",(await handler.HandleAsync(Packet(action),Context(session),default)).Outcome);
        Check.Equal("Original",(await handler.HandleAsync(Packet(239),Context(session),default)).Outcome);
        // A module assembled on its own keeps the supplied fallback for every
        // owner it does not register; it does not require the production stack.
        handler=LocalFatigueItemModule.Routes([new(new(TransportKind.Game,PacketDirection.ClientToServer,1,507),new Handler("Fallback",trace))]).Single().Value;
        Check.Equal("Fallback",(await handler.HandleAsync(Packet(242),Context(session),default)).Outcome);
    }
    private static async Task Middleware()
    {
        var trace=new List<string>();IFrameHandler handler=new Handler("Fallback",trace);
        handler=LocalItemActionModule.Register(handler,LocalItemActionOwner.FatigueItem,new Handler("Fatigue",trace));
        handler=LocalItemActionModule.Wrap(handler,inner=>new Handler("ExistingWrapper",trace,inner));
        handler=LocalItemActionModule.Register(handler,LocalItemActionOwner.Background,new Handler("Background",trace));
        await using var session=new GameSession(8,new FoundationExecutor());var context=Context(session);
        foreach(var row in new[]{(Action:58u,Expected:"ExistingWrapper,Fatigue,ExistingWrapperAfter"),
            (Action:242u,Expected:"Background"),(Action:999u,Expected:"ExistingWrapper,Fallback,ExistingWrapperAfter")})
        {
            trace.Clear();await handler.HandleAsync(Packet(row.Action),context,default);
            Check.Equal(row.Expected,string.Join(',',trace));
        }
        foreach(int length in new[]{18,20})
        {
            trace.Clear();await Check.ThrowsAsync<ProtocolException>(async()=>await handler.HandleAsync(Packet(58,length),context,default));
            Check.Equal(0,trace.Count);
        }
    }
}
