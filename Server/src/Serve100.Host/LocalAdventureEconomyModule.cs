using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

internal static class LocalAdventureEconomyModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(LocalAdventureDirectory directory,ILocalQuestCatalog quests)
    {
        foreach(ushort opcode in new ushort[]{1406,1491})
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),new Handler(directory,quests));
    }
    private sealed class Handler(LocalAdventureDirectory directory,ILocalQuestCatalog quests):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            bool capsule=packet.Opcode==1491;
            bool validLength=capsule
                ? (context.Client110Bridge ? packet.Body.Length is 0 or 1 or 8 or 16 : packet.Body.Length==0)
                : packet.Body.Length is 9 or 16 && packet.Body.AsSpan(9).IndexOfAnyExcept((byte)0)<0;
            if(!validLength)
            {
                if(!context.Client110Bridge)
                    throw new ProtocolException("Invalid adventure shop or capsule request length");
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,packet.Opcode,packet.Sequence,[0,3,0]),token);
                return new("LocalAdventurePurchaseInvalidLength",$"opcode={packet.Opcode}; len={packet.Body.Length}");
            }
            var command=capsule?new LocalAdventurePurchaseCommand(true,0,0,0,packet.Sequence):
                new(false,packet.Body[0],BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(1)),
                    BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(5)),packet.Sequence);
            SessionResult effect;
            try
            {
                effect=await context.Session.SubmitAsync(command with {Position=context.NativeRequestPosition,IsNew=context.NativeRequestIsNew},token);
            }
            catch(LocalEntryLeaseException)
            {
                throw new ProtocolException("Adventure economy owner LeaseLost");
            }
            if(effect.Outcome is not LocalAdventurePurchaseOutcome outcome)throw new ProtocolException("Unexpected adventure purchase outcome");
            byte[] ack=outcome.Error==0?[1]:[0,(byte)outcome.Error,(byte)(outcome.Error>>8)];
            async ValueTask Send(byte kind,ushort op,byte[] body,bool compressed=false)=>
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,kind,op,packet.Sequence,body,compressed:compressed),token);
            if(capsule||outcome.Error!=0)await Send(1,packet.Opcode,ack);
            if(outcome is {Error:0,Assets:{} assets,Account.Selected:{} character})
            {
                if(capsule)
                {
                    var actor=LocalEntryModule.View(character);
                    await Send(0,2,LocalActorProjection.Mode0(context,actor));
                    await Send(0,2,LocalActorProjection.Mode1(context,actor,true,assets));
                    if(context.Client110Bridge)
                        await Client110AssetsSkillsModule.ProjectSkillsAsync(context,packet.Sequence,character,token);
                    else
                    {
                        await Send(0,19,LocalSkillsModule.SkillsBody(character));
                        foreach(var row in LocalSkillsModule.ComboProjection(character,context.SkillCatalog))await Send(0,row.Opcode,row.Body);
                        foreach(var row in LocalQuestsModule.ProjectionPackets(character,assets,quests))await Send(0,row.Opcode,row.Body,row.Opcode==356);
                    }
                }
                else
                {
                    if(outcome.Account.AdventureEconomy?.AccountRubies.Contains(command.Item)==true)
                        await Send(0,13,LocalFateModule.CollectionPacket(assets,outcome.Account.Adventure.Arad,context.Client110Bridge));
                    var awarded=outcome.Grants.Select(row=>row.InstanceId).ToHashSet();
                    var changed=assets.Items.Where(row=>row.Location==0&&awarded.Contains(row.InstanceId))
                        .OrderBy(row=>row.Slot).Select(LocalAssetsModule.ItemView).ToArray();
                    if(changed.Length>0)
                    {
                        byte[] deltaBody=context.Client110Bridge
                            ?Client110AssetsPackets.OrdinaryBagDelta(0,changed,[])
                            :LocalAssetsPackets.OrdinaryBagDelta(null,changed,[]);
                        await Send(0,14,deltaBody);
                    }
                    if(outcome.Grants.Any(row=>row.Location==LocalItemRules.CommonInventoryLocation))
                    {
                        if(context.Client110Bridge)
                            await Client110AssetsSkillsModule.ProjectCommonInventoryChange110Async(context,packet.Sequence,null,assets,token,force:true);
                        else
                            await Send(0,13,LocalAssetsModule.CommonInventoryPacket(assets));
                    }
                }
                if(context.Client110Bridge)
                {
                    await Send(0,LocalAdventurePackets.ProfileNotice,Client110AccountFlagModule.BuildProfile110(outcome.Account,ack:false,mode:1));
                    await SendProgressAsync(context,outcome.Account,packet.Sequence,token);
                }
                else if(outcome.Account.Adventure.Name is not null)
                {
                    await Send(0,LocalAdventurePackets.ProfileNotice,LocalAdventureModule.Profile(outcome.Account,directory,false));
                    await SendProgressAsync(context,outcome.Account,packet.Sequence,token);
                }
                if(!capsule)await Send(1,packet.Opcode,ack);
            }
            else if(outcome.Error==0&&!capsule)await Send(1,packet.Opcode,ack);
            return new("LocalAdventurePurchase"+outcome.Status,outcome.Error.ToString());
        }
    }

    internal static ValueTask SendProgressAsync(RouteContext context,LocalAccountSnapshot account,ushort sequence,CancellationToken token)
    {
        var state=account.Adventure;
        if(account.Selected is not {} character||!context.Client110Bridge&&state.Name is null&&state.Level==1||account.AdventureEconomy is not {} catalog
            ||!catalog.Thresholds.TryGetValue(state.Level+1,out ulong required)||required==0)
            return ValueTask.CompletedTask;
        var body=LocalAdventurePackets.Progress(character.Id,state.Level,state.LevelExperience,required,
            state.CapsuleCharge,catalog.CapsulePreview(state.CapsuleCharge));
        return context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalAdventurePackets.ProgressNotice,sequence,body),token);
    }
}
