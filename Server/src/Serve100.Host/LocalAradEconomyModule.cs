using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

internal sealed class LocalAradEconomyModule(LocalAdventureDirectory directory,LocalAradEconomyCatalog catalog,
    Func<LocalAccountSnapshot,LocalAradRosterReader> freeze,Client110AccountFlagCatalog? flagCatalog=null):IFrameHandler
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(LocalAdventureDirectory directory,LocalAradEconomyCatalog catalog,
        Func<LocalAccountSnapshot,LocalAradRosterReader> freeze,Client110AccountFlagCatalog? flagCatalog=null)
    {
        var handler=new LocalAradEconomyModule(directory,catalog,freeze,flagCatalog);
        foreach(ushort opcode in new ushort[]{1801,1802,1836})yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),handler);
    }

    public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
    {
        var (server,character,mercenary,amount)=LocalAradEconomyPackets.Read(packet.Opcode,packet.Body);
        var now=DateTimeOffset.UtcNow;
        var beforeAssets=context.Session.Snapshot.Get<LocalAssetsSnapshot>();
        var command=new LocalAradEconomyCommand(new(packet.Opcode,new(server,character,mercenary),amount),
            context.NativeRequestPosition??packet.Sequence,context.NativeRequestIsNew??true,now,catalog,freeze);
        var effect=await context.Session.SubmitAsync(command,token);
        var outcome=(LocalAradEconomyOutcome)effect.Outcome!;
        ValueTask Send(byte kind,ushort opcode,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,kind,opcode,packet.Sequence,body),token);
        if(outcome.Error!=0)await Send(1,packet.Opcode,LocalAdventurePackets.Rejected(outcome.Error));
        else
        {
            var assets=outcome.Assets!;
            await LocalAradRuntimeModule.SendRosterAsync(context,outcome.Roster!,1,packet.Sequence,token);
            await Send(0,13,LocalFateModule.CollectionPacket(assets,outcome.Account.Adventure.Arad,context.Client110Bridge));
            await Send(0,1883,LocalAradDailyModule.AccountBody(outcome.Account.Adventure.Arad,now));
            if(packet.Opcode==1836)await Send(0,1331,context.Client110Bridge
                ?Client110AccountFlagModule.BuildProfile110(outcome.Account,false,flagCatalog,now,mode:1)
                :LocalAdventureModule.Profile(outcome.Account,directory,false));
            if(packet.Opcode==1801)
            {
                if(context.Client110Bridge)
                    await Client110AssetsSkillsModule.ProjectOrdinaryBagChange110Async(context,packet.Sequence,beforeAssets,assets,token);
                else
                    await Send(0,14,LocalAradEconomyPackets.Gold(assets.Gold));
            }
            await Send(1,packet.Opcode,packet.Opcode==1801?LocalAradEconomyPackets.Recruit(outcome.Results.Select(row=>(row.Id,row.Grade,row.Job,row.Grow,row.Duplicate)).ToArray()):[1]);
        }
        return new("LocalAradEconomy",outcome.Status);
    }
}
