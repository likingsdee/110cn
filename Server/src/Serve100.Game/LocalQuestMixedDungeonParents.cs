namespace Serve100.Game;

// Resource-confirmed mixed parents; their source owners stay separate.
public static class LocalQuestMixedDungeonParents
{
    public static bool Supported(LocalQuestDefinition q,ILocalQuestCatalog catalog)
    {
        if(q.Kind!=LocalQuestKind.QuestClear||q.Subtype!=2||q.Grade!="epic"||q.UnsupportedReason is not null
            ||!q.Materials.IsEmpty||q.AwakeningAward is not null||!q.DestinationDungeons.SequenceEqual(new[]{q.Id==3273?239:163})
            ||q.Children.Length!=2||!q.Data.SequenceEqual(q.Children.Select(id=>(int)id)))return false;
        if(catalog.Get(q.Children[0]) is not {} first||catalog.Get(q.Children[1]) is not {} terminal
            ||first.Parent!=q.Id||terminal.Parent!=q.Id||first.UnsupportedReason is not null||terminal.UnsupportedReason is not null
            ||!first.Materials.IsEmpty&&!MedicinePredecessor(first)||!terminal.Materials.IsEmpty||first.AwakeningAward is not null||terminal.AwakeningAward is not null
            ||terminal.Kind!=LocalQuestKind.ClearMap||terminal.Subtype!=-1||!terminal.DestinationDungeons.SequenceEqual(q.DestinationDungeons))return false;
        return q.Id==3273&&q.Children.SequenceEqual(new ushort[]{5149,5150})&&MedicinePredecessor(first)&&terminal.Data.SequenceEqual(new[]{70154})
            ||q.Id==3492&&q.Children.SequenceEqual(new ushort[]{3510,3511})&&TownPredecessor(first)&&terminal.Data.SequenceEqual(new[]{91577})
            ||q.Id==3494&&q.Children.SequenceEqual(new ushort[]{3817,3818})&&CinematicPredecessor(first)&&terminal.Data.SequenceEqual(new[]{91599});
    }
    public static bool TownPredecessor(LocalQuestDefinition q)=>q.Id==3510&&q.Parent==3492&&q.Grade=="sub"
        &&q.Kind==LocalQuestKind.MeetNpc&&q.Subtype==-1&&q.Data.SequenceEqual(new[]{563})&&q.DestinationDungeons.IsEmpty;
    public static bool MedicinePredecessor(LocalQuestDefinition q)=>q.Id==5149&&q.Parent==3273&&q.Grade=="sub"
        &&q.Kind==LocalQuestKind.Seeking&&q.Subtype==-1&&q.Data.SequenceEqual(new[]{10165046,3})
        &&q.Materials.Length==1&&q.Materials[0].Template==10165046&&q.Materials[0].Count==3&&q.DestinationDungeons.IsEmpty;
    public static bool CinematicPredecessor(LocalQuestDefinition q)=>q.Id==3817&&q.Parent==3494&&q.Grade=="sub"
        &&q.Kind==LocalQuestKind.Cinematic&&q.Subtype==-1&&q.Data.SequenceEqual(new[]{2123})
        &&q.DestinationDungeons.SequenceEqual(new[]{163})&&q.DungeonCinematicTarget is {Movie:2123,Map:91597,ResourceHash:{Length:64} hash}
        &&hash.All(Uri.IsHexDigit)&&q.TownCinematicTarget is null;
    public static bool AllowsOutsideDungeonClaim(LocalQuestDefinition q)=>TownPredecessor(q)||CinematicPredecessor(q)||MedicinePredecessor(q);
    public static bool Connected(LocalQuestDefinition q,LocalDungeonDefinition definition,ILocalQuestCatalog catalog)
        =>definition.QuestConnections.Contains(q.Id)||Supported(q,catalog)&&q.Id is 3273 or 3492
            &&q.DestinationDungeons.Contains(checked((int)definition.Id))&&definition.QuestConnections.Contains(q.Children[^1]);
}
