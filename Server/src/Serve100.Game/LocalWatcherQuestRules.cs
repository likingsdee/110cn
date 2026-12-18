namespace Serve100.Game;

// Native kind24 consumes event23/value2 when the air-control UI opens. Its
// six-byte C33 is a narrow client UI delegation, never a dungeon clear fact.
public static class LocalWatcherQuestRules
{
    public const string UiPolicy="TrustedLocalClientAirControlUi/v1";
    private const string UiFact=UiPolicy+":2";
    public static bool Supported(LocalQuestDefinition q)=>q.Id==12196&&q.Kind==LocalQuestKind.UiClick
        &&q.Grade=="episode"&&q.Subtype==6&&q.Data.SequenceEqual([2])&&q.MinimumLevel==96
        &&q.Required.Length==1&&q.Required[0].SequenceEqual(new ushort[]{12122})
        &&q.Parent==0&&q.Children.IsEmpty&&q.Materials.IsEmpty&&q.DestinationDungeons.IsEmpty;
    internal static void ValidateActive(LocalQuestDefinition q,LocalActiveQuest active)
    {
        if(!Supported(q)||active.Remaining.Length!=1||active.Remaining[0]>1
            ||(active.Remaining[0]==0)!=active.Receipts.Contains(UiFact))
            throw new InvalidDataException("Saved air-control UI progress lacks its bound client callback fact");
    }
    public static LocalCharacter Trigger(LocalCharacter c,LocalAssetsSnapshot assets,LocalQuestDefinition q,
        byte trigger,byte increment,bool explicitTrigger,ILocalQuestCatalog catalog,LocalDungeonState? run,LocalAccountSnapshot? account)
    {
        if(!Supported(q)||trigger!=0||increment!=0||explicitTrigger||account is null
            ||!ReferenceEquals(account.Selected,c)||!assets.Current(account)||!LocalAssetsRules.CanMove(account,run)
            ||!c.Gameplay.Initialized||c.Gameplay.Progression.Hp==0
            ||LocalQuestsRules.AcceptanceIssue(c,q,catalog) is not null
            ||!c.Gameplay.Quests.Active.TryGetValue(q.Id,out var active))
            throw new InvalidDataException("Air-control callback requires its accepted source quest and current ready town owner");
        LocalQuestsRules.ValidateActive(q,active);
        if(active.Remaining[0]==0)return c;
        active=active with {Remaining=[0],Receipts=active.Receipts.Add(UiFact)};
        return c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Active=c.Gameplay.Quests.Active.SetItem(q.Id,active)}}};
    }
}
