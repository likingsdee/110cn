namespace Serve100.Game;

public sealed record LocalQuestChildRangeBinding(ushort Parent,string ParentHash,ushort PreviousChild);

// These two mandatory child objectives use the existing saved-position owner.
// Parent identity and ordering are frozen, not inferred from an arbitrary sub grade.
public static class LocalQuestChildNpcRanges
{
    public static bool Supported(LocalQuestDefinition? q)=>q is {Kind:LocalQuestKind.ReachRange,Grade:"sub",Subtype:0,UnsupportedReason:null}
        &&q.ChildRangeBinding is {} binding&&binding.Parent==q.Parent
        &&binding.ParentHash.Length==64&&binding.ParentHash.All(Uri.IsHexDigit)
        &&q.NpcRangeTarget is {} target&&q.DestinationDungeons.IsEmpty&&q.Children.IsEmpty
        &&(q.Id==3759&&q.Parent==3698&&binding.PreviousChild==3758&&q.Data.SequenceEqual(new[]{78,50,50})
            &&target is {NpcId:78,Town:14,Area:1,X:1397,Y:210}
            ||q.Id==3832&&q.Parent==3830&&binding.PreviousChild==3831&&q.Data.SequenceEqual(new[]{344,200,200})
            &&target is {NpcId:344,Town:22,Area:1,X:681,Y:241});

    public static bool Qualified(LocalCharacter c,LocalQuestDefinition q)
    {
        if(q.Id is not (3759 or 3832))return true;
        if(!Supported(q))return false;
        var binding=q.ChildRangeBinding!;var state=c.Gameplay.Quests;
        if(state.Cleared.GetValueOrDefault(binding.Parent)!=0||state.Cleared.GetValueOrDefault(binding.PreviousChild)!=1
            ||state.Active.ContainsKey(binding.PreviousChild)||!state.Active.TryGetValue(binding.Parent,out var parent)
            ||parent.ObjectiveHash!=binding.ParentHash||parent.Remaining.IsDefault||parent.Remaining.Length!=1||parent.Receipts is null)
            return false;
        // Actual later mainline clear statements hide/delete these NPCs. A
        // placement that still exists in the map cannot override that state.
        return q.Id==3759?state.Cleared.GetValueOrDefault((ushort)12121)==0&&state.Cleared.GetValueOrDefault((ushort)12122)==0
            :state.Cleared.GetValueOrDefault((ushort)6359)==0&&state.Cleared.GetValueOrDefault((ushort)12119)==0;
    }
}
