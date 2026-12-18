using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

internal static class LocalAradDailyModule
{
    internal const ushort Claim=1805,AccountNotice=1883;
    public static async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,LocalAdventureDirectory directory,CancellationToken token)
    {
        if(packet.Body.Length!=0)throw new ProtocolException("Arad daily claim requires an empty request");
        var now=DateTimeOffset.UtcNow;
        var command=new LocalAradDailyCommand(directory.DailyAradTokens,context.NativeRequestPosition??packet.Sequence,
            context.NativeRequestIsNew??true,now);
        var effect=await context.Session.SubmitAsync(command,token);
        var result=(LocalAradDailyOutcome)effect.Outcome!;
        ValueTask Send(byte kind,ushort op,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,
            kind,op,packet.Sequence,body),token);
        if(result.Assets is null)await Send(1,Claim,LocalAdventurePackets.Rejected(3));
        else
        {
            await Send(0,13,LocalFateModule.CollectionPacket(result.Assets,result.Account.Adventure.Arad,context.Client110Bridge));
            await Send(0,AccountNotice,AccountBody(result.Account.Adventure.Arad,now));
            await Send(0,LocalAdventurePackets.ProfileNotice,context.Client110Bridge
                ?Client110AccountFlagModule.BuildProfile110(result.Account,false,now:now)
                :LocalAdventureModule.Profile(result.Account,directory,false));
            await Send(1,Claim,new PacketWriter().U8(1).U32(result.Award).Bytes());
        }
        return new("LocalAradDaily",result.Status);
    }

    internal static byte[] AccountBody(LocalAradAccountState arad,DateTimeOffset now)=>new PacketWriter()
        .U32(arad.GrowthCapsules).U32(arad.GoldPickWeek==LocalAradRecruitment.Week(now)?arad.GoldPickCount:0).U8(arad.TutorialCompleted?(byte)1:(byte)0)
        .U8(arad.FirstGemBoxUsed?(byte)1:(byte)0).U8(arad.Claim?.Day==LocalAradDailyRules.Day(now)?(byte)1:(byte)0).Bytes();
}
