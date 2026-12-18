using System.Collections.Immutable;

namespace Serve100.Game;

/// <summary>Scene-local recovery of contradictory legacy quest flags; never changes saved completion.</summary>
public static class LocalQuestNpcProjection
{
    public static ImmutableArray<ushort> SuppressedQuests(LocalCharacter character)
    {
        var state=character.Gameplay.Quests;
        bool Active(ushort id,string hash)=>state.Active.TryGetValue(id,out var active)&&active.ObjectiveHash==hash;
        // The current objective still requires Obes in Chantri. Older servers granted the
        // Ozma ending at level 100 even while this earlier storyline was active.
        if(character.Town==92&&character.Area==0
            &&(Active(12360,"B90EFA5BCA1BB4D8E44B32FB0FEBFE506D4289003EA2DF16B0DF83EE87E892E6")
                ||Active(12366,"D118502153FA6E137A657C77735BE42111A3BA576535539890175DCFDBCACCB3")
                ||Active(12370,"7E088692A850D7688745E0BBD700D39599D60369901481EE802DDFC146601845")))
            return [12422];
        // Q12169 still targets original NPC310 until the real Q12361 completion. The
        // earlier Chantri move already hides her; replay the original scene's real
        // Q21095 show without publishing the two later move actions in this scene.
        if(character.Town==39&&character.Area==2
            &&Active(12169,"8A55C5C27FB51E93CC0D61E098DC00B378A289088EDC590C74864AC9483E3BB5")
            &&state.Cleared.GetValueOrDefault((ushort)12168)!=0&&state.Cleared.GetValueOrDefault((ushort)12361)==0
            &&state.Cleared.GetValueOrDefault((ushort)21095)!=0)
            return [12354,12366];
        return [];
    }

    public static LocalQuestState VisibilityState(LocalCharacter character)
    {
        var state=character.Gameplay.Quests;
        var cleared=state.Cleared;
        var active=state.Active;
        foreach(ushort id in SuppressedQuests(character)){cleared=cleared.Remove(id);active=active.Remove(id);}
        return ReferenceEquals(cleared,state.Cleared)&&ReferenceEquals(active,state.Active)?state:state with {Cleared=cleared,Active=active};
    }
}
