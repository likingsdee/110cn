using Serve100.Game;

namespace Serve100.Host;

internal static class Client110QuestNpcProjection
{
    internal static bool Needed(LocalCharacter current,LocalCharacter? prior=null)
        =>!LocalQuestNpcProjection.SuppressedQuests(current).IsEmpty
            ||prior is not null&&!LocalQuestNpcProjection.SuppressedQuests(prior).IsEmpty;

    internal static async ValueTask SceneChangedAsync(RouteContext context,LocalAccountSnapshot? before,
        ushort sequence,ILocalQuestCatalog quests,bool unlockSpecialChannelQuests,CancellationToken token)
    {
        var snapshot=context.Session.Snapshot;
        if(!context.Client110Bridge||before?.Selected is not {} prior
            ||snapshot.Get<LocalAccountSnapshot>() is not {Phase:LocalEntryPhase.TownReady,Selected:{} current} account
            ||before.OwnerGuid!=account.OwnerGuid||before.Epoch!=account.Epoch||prior.Id!=current.Id
            ||!LocalEntryRules.Owns(account,context.Session.Id)
            ||snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle}
            ||snapshot.Get<LocalTownRecovery>()?.Current(account)==true
            ||prior.Town==current.Town&&prior.Area==current.Area||!Needed(current,prior))return;
        await Client110QuestsCommerceModule.ProjectQuestsInternalAsync(context,sequence,current,quests,
            snapshot.Get<LocalAssetsSnapshot>(),token,unlockSpecialChannelQuests);
    }
}
