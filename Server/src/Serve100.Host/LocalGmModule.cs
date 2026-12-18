using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed class LocalGmModule(LocalGmPolicy policy,ILocalQuestCatalog quests,Action<uint> prepareItem,Action<uint>? prepareApc=null)
{
    public LocalGmModule(LocalGmPolicy policy,ILocalQuestCatalog quests,LocalPvfItemTemplates items,LocalPlayerMailPolicy carrying,
        LocalCommerceCatalog? commerce=null,LocalCashAvatarCatalog? avatars=null,LocalGmApcCatalog? apcs=null,
        LocalEquipmentCraftCatalog? craft=null)
        :this(policy,quests,id=>
        {
            // A GM item may be absent from startup rewards, shops and saved bags.
            // Prepare both catalogs before entering the owner or SQLite writer.
            commerce?.PrepareGiftBoxes([id],items);
            avatars?.PrepareGiftBoxes(commerce is null?[id]:commerce.GiftTemplateIds.Append(id));
            commerce?.PrepareDyes(commerce.GiftTemplateIds.Append(id),items);
            items.Prepare([id]);
            items.PrepareGm(id);
            if(items.GetGm(id) is null)commerce?.PrepareGmSpecialItem(id);
            carrying.Prepare(commerce is null?[id]:commerce.GiftTemplateIds.Append(id));
            // A GM-granted ticket may arrive after the startup craft roots were read.
            craft?.Prepare([id]);
        },apcs is null?null:apcs.Prepare) { }
    private readonly object _preparation=new();
    private readonly LocalGmPolicy _policy=policy;
    private readonly ILocalQuestCatalog _quests=quests;
    private readonly Action<uint> _prepareItem=prepareItem;
    private readonly Action<uint>? _prepareApc=prepareApc;
    public IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes()
    {yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalGmPackets.Opcode),new SerializedHandler(new Handler(this)));}
    private sealed class SerializedHandler(IFrameHandler inner):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var gate=LocalSessionProjectionGate.For(context.Session);
            await gate.WaitAsync(token);
            try{return await inner.HandleAsync(packet,context,token);}
            finally{gate.Release();}
        }
    }
    private sealed class Handler(LocalGmModule module):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            string text=LocalGmPackets.Read(packet.Body);
            bool apcText=text=="//apc"||text.StartsWith("//apc ",StringComparison.Ordinal);
            async ValueTask Feedback(string message)=>await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,
                LocalGmPackets.FeedbackOpcode,packet.Sequence,LocalGmPackets.Feedback(message)),token);
            if(LocalGmParser.TryParse(text,out var apcRequest,out _)&&apcRequest!.Operation==LocalGmOperation.Apc
                &&context.Session.Snapshot.Get<LocalAccountSnapshot>() is {} apcAccount
                &&LocalEntryRules.Owns(apcAccount,context.Session.Id)&&module._policy.CanUse(apcAccount.Account))
            {
                try{lock(module._preparation)module._prepareApc?.Invoke(apcRequest.Id);}
                catch(Exception ex) when(ex is InvalidDataException or KeyNotFoundException or FileNotFoundException or OverflowException)
                {await Feedback("APC召唤失败："+ex.Message);await context.RecordResultAsync("LocalGmApcResourceRejected",ex.Message);return new("LocalGmApcResourceRejected",ex.Message);}
            }
            if(LocalGmParser.TryParse(text,out var request,out _)&&request!.Operation==LocalGmOperation.Item
                &&context.Session.Snapshot.Get<LocalAccountSnapshot>() is {} current
                &&LocalEntryRules.Owns(current,context.Session.Id)&&module._policy.CanUse(current.Account))
            {
                // PVF work happens before the serial gameplay command and SQLite writer.
                try{lock(module._preparation)module._prepareItem(request.Id);}
                catch(Exception ex) when(ex is InvalidDataException or KeyNotFoundException or FileNotFoundException or OverflowException)
                {await context.RecordResultAsync("LocalGmResourceRejected",JsonSerializer.Serialize(new{request.Id,Reason=ex.Message}));return new("LocalGmResourceRejected",ex.Message);}
            }
            var before=context.Session.Snapshot.Get<LocalAssetsSnapshot>();
            var effect=await context.Session.SubmitAsync(new LocalGmCommand(text,Guid.NewGuid().ToString("N")),token);
            var outcome=effect.Outcome as LocalGmOutcome??throw new ProtocolException("Unexpected GM owner result");
            await context.RecordResultAsync("LocalGm"+outcome.Result,JsonSerializer.Serialize(new
                {outcome.Operation,outcome.Id,outcome.Count,outcome.Reason,outcome.Apc,Account=outcome.Account.Account,Revision=outcome.Account.Selected?.Revision,
                    SpecialInstances=outcome.SpecialGrants.Select(row=>new{row.InstanceId,Detail=LocalSpecialAssetsRules.DetailIdentity(row),Serial=row.Pet?.NativeSerial}),ClientUI="NOT_OBSERVED"}));
            if(outcome.Result==LocalGmStatus.LeaseLost)throw new ProtocolException("GM account lease lost");
            if(outcome.Result==LocalGmStatus.ApcSpawned&&outcome.Apc is {} apc)
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalGmPackets.ApcOpcode,packet.Sequence,
                    LocalGmPackets.Apc(apc.Actor,apc.Code,apc.Level,(byte)apc.Faction,apc.X,apc.Y)),token);
            else if(apcText)await Feedback(outcome.Result==LocalGmStatus.Forbidden?"当前账号没有GM命令权限":outcome.Reason??"APC召唤失败");
            if(outcome.Result==LocalGmStatus.KillPlanned)
            {
                int killed=0;
                foreach(ushort actor in outcome.KillActors)
                {
                    var death=await context.Session.SubmitAsync(new LocalGmKillActorCommand(outcome.KillRunId,actor),token);
                    if(death.Outcome is not LocalDungeonCombatOutcome combat||combat.Result!=LocalDungeonCombatStatus.Accepted)
                    {await context.RecordResultAsync("LocalGmKillStopped",JsonSerializer.Serialize(new{outcome.KillRunId,killed,actor,Status=death.Status}));break;}
                    await LocalDungeonCombatModule.ProjectDeathAsync(combat,module._quests,context,packet.Sequence,token);killed++;
                }
                await context.RecordResultAsync("LocalGmKillCompleted",JsonSerializer.Serialize(new{outcome.KillRunId,killed,Planned=outcome.KillActors.Length,AtomicBatch=false}));
            }
            else if((outcome.Result is LocalGmStatus.Granted or LocalGmStatus.QuestAccepted or LocalGmStatus.QuestCleared
                ||outcome.Result==LocalGmStatus.Replay&&outcome.RefreshSpecialAssets)
                &&outcome.Assets is {} assets&&outcome.Account.Selected is {} character)
            {
                if(outcome.Operation==LocalGmOperation.Item)
                {
                    if(outcome.Result==LocalGmStatus.Granted&&!outcome.RefreshSpecialAssets&&!outcome.Grants.IsDefaultOrEmpty
                        &&outcome.Grants.All(grant=>grant.Location==0)&&!LocalRuneAssetsRules.NeedsBagRepair(character.Gameplay)
                        &&before is not null&&LocalInventoryAcquisitionModule.CanProjectDelta(before,assets))
                        await LocalInventoryAcquisitionModule.SendDeltaAsync(context,packet.Sequence,before,assets,token);
                    else
                        await LocalAssetsModule.ProjectGameplayAsync(context,packet.Sequence,outcome.Account,assets,token);
                    if(outcome.RefreshSpecialAssets)foreach(var projection in LocalSpecialAssetsModule.BuildProjection(character,assets,context.PetNames))
                        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,projection.Opcode,packet.Sequence,projection.Body),token);
                }
                else foreach(var projection in LocalQuestsModule.ProjectionPackets(character,assets,module._quests,
                    inDungeon:context.Session.Snapshot.Get<LocalDungeonState>() is {Phase:LocalDungeonPhase.Loading or LocalDungeonPhase.Ready}))
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,projection.Opcode,packet.Sequence,projection.Body,compressed:projection.Opcode==356),token);
            }
            return new("LocalGm"+outcome.Result,outcome.Reason);
        }
    }
}
