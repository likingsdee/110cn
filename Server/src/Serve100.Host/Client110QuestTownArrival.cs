using System.Runtime.CompilerServices;
using System.Text.Json;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>Deliver saved range arrival after movement commits, including arrivals saved before this adapter existed.</summary>
internal static class Client110QuestTownArrival
{
    private static readonly ConditionalWeakTable<GameSession,Delivery> Deliveries=new();
    private readonly record struct Identity(Guid Owner,long Epoch,ushort Character,long Selection);
    private sealed class Delivery
    {
        internal Identity Identity;
        internal readonly Dictionary<ushort,string> Sent=[];
    }
    private static Identity Key(RouteContext context,LocalAccountSnapshot account)=>new(account.OwnerGuid,account.Epoch,
        account.Selected!.Id,context.Session.Snapshot.Get<LocalChannelState>()?.SelectionGeneration??0);
    private static Delivery For(RouteContext context,LocalAccountSnapshot account)
    {
        var delivery=Deliveries.GetOrCreateValue(context.Session);
        lock(delivery)
        {
            var key=Key(context,account);
            if(delivery.Identity!=key){delivery.Identity=key;delivery.Sent.Clear();}
        }
        return delivery;
    }
    internal static void Reset(RouteContext context,ushort quest)
    {
        if(Deliveries.TryGetValue(context.Session,out var delivery))lock(delivery)delivery.Sent.Remove(quest);
    }
    internal static void RecordTriggered(RouteContext context,LocalAccountSnapshot account,LocalQuestDefinition? quest,uint remaining)
    {
        if(remaining!=0||account.Selected is not {} character||character.Gameplay.Quests.Active.Count>LocalQuestsRules.MaximumActiveWithGrowthGuide||quest is null
            ||!character.Gameplay.Quests.Active.TryGetValue(quest.Id,out var active)
            ||!LocalQuestTownRange.HasArrival(active,quest))return;
        var delivery=For(context,account);
        lock(delivery)
        {
            foreach(ushort id in delivery.Sent.Keys.Where(id=>!character.Gameplay.Quests.Active.ContainsKey(id)).ToArray())delivery.Sent.Remove(id);
            delivery.Sent[quest.Id]=quest.Hash;
        }
    }
    internal static async ValueTask ProjectAsync(RouteContext context,LocalAccountSnapshot? before,
        ushort sequence,ILocalQuestCatalog quests,CancellationToken token,ushort? acceptedQuestId=null)
    {
        var snapshot=context.Session.Snapshot;
        if(!context.Client110Bridge
            ||snapshot.Get<LocalAccountSnapshot>() is not {Phase:LocalEntryPhase.TownReady,Selected:{Gameplay.Initialized:true} current} account
            ||!LocalEntryRules.Owns(account,context.Session.Id)
            ||before?.Selected is not {} prior||before.OwnerGuid!=account.OwnerGuid||before.Epoch!=account.Epoch||prior.Id!=current.Id
            ||snapshot.Get<LocalChannelState>() is {Kind:not LocalChannelKind.Town}
            ||snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle}
            ||snapshot.Get<LocalTownRecovery>()?.Current(account)==true)return;

        var eligible=LocalQuestTownRange.Eligible(current,quests);
        var arrived=eligible.Where(q=>current.Gameplay.Quests.Cleared.GetValueOrDefault(q.Id)==0
            &&LocalQuestTownRange.HasArrival(current.Gameplay.Quests.Active[q.Id],q)).ToArray();
        var delivery=For(context,account);
        var identity=Key(context,account);
        lock(delivery)
            foreach(ushort id in delivery.Sent.Keys.Where(id=>!arrived.Any(q=>q.Id==id)).ToArray())delivery.Sent.Remove(id);
        foreach(var quest in arrived)
        {
            if(acceptedQuestId is {} accepted&&quest.Id!=accepted)continue;
            bool fresh=acceptedQuestId==quest.Id||prior.Gameplay.Quests.Active.TryGetValue(quest.Id,out var previous)
                &&!LocalQuestTownRange.HasArrival(previous,quest);
            lock(delivery)
            {
                if(fresh)delivery.Sent.Remove(quest.Id);
                if(delivery.Sent.TryGetValue(quest.Id,out string? hash)&&hash==quest.Hash)continue;
            }
            // ACK33 consumes ID/remaining without a request-pending gate. N561 alone
            // restores a counter but does not replace this native range-completion callback.
            // Admit only after a valid persisted receipt; failed sends remain retryable.
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,33,sequence,
                LocalQuestsPackets.Triggered(quest.Id,0)),token);
            lock(delivery)
                if(delivery.Identity==identity)delivery.Sent[quest.Id]=quest.Hash;
            await context.RecordResultAsync("Client110QuestTownRangeArrived",JsonSerializer.Serialize(new
                {QuestId=quest.Id,current.Town,current.Area,current.X,current.Y,current.Revision,Recovered=!fresh}));
        }
    }
}
