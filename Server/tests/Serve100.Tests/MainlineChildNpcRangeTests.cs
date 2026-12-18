using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class MainlineChildNpcRangeTests
{
    private static string Text(ushort id)=>LocalGameplayRulesTests.MeetNpc.Replace("normal","sub").Replace("meet npc","reach the range")
        .Replace("[sub type]\n-1","[sub type]\n0").Replace("100\n[/int data]",id==3759?"78 50 50\n[/int data]":"344 200 200\n[/int data]")
        +"[main quest]\n"+(id==3759?3698:3830)+"\n";
    private static LocalQuestDefinition Definition(ushort id)=>LocalQuestCatalog.Parse(id,Text(id)) with
    {
        NpcRangeTarget=id==3759?new(78,14,1,1397,210,new('A',64)):new(344,22,1,681,241,new('A',64)),
        ChildRangeBinding=new(id==3759?(ushort)3698:(ushort)3830,new('B',64),id==3759?(ushort)3758:(ushort)3831)
    };
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Mainline child NPC range exact sub objectives require frozen parent and previous child",Grammar);
        yield return("Mainline child NPC range saved arrival checks parent hash ordering phase and later visibility",Arrival);
    }
    private static Task Grammar()
    {
        foreach(ushort id in new ushort[]{3759,3832})
        {
            Check.True(!LocalQuestTownRange.SupportedNpcObjective(LocalQuestCatalog.Parse(id,Text(id))));
            var q=Definition(id);Check.True(LocalQuestChildNpcRanges.Supported(q)&&LocalQuestTownRange.SupportedNpcObjective(q));
            foreach(string invalid in new[]{Text(id).Replace("sub]","epic]"),Text(id).Replace("50 50","51 50").Replace("200 200","201 200"),
                Text(id).Replace(id==3759?"3698":"3830","5000"),Text(id)+"[main quest]\n5000\n"})
                Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(id,invalid));
            Check.True(!LocalQuestChildNpcRanges.Supported(q with {Parent=5000}));
            Check.True(!LocalQuestChildNpcRanges.Supported(q with {ChildRangeBinding=q.ChildRangeBinding! with {PreviousChild=5000}}));
            Check.True(!LocalQuestChildNpcRanges.Supported(q with {NpcRangeTarget=q.NpcRangeTarget! with {Town=32}}));
        }
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(5000,Text(3759)));
        return Task.CompletedTask;
    }
    private static LocalCharacter Character(LocalQuestDefinition q)
    {
        var binding=q.ChildRangeBinding!;var target=q.NpcRangeTarget!;
        var c=TownRouteCatalogTests.Character(q.Id==3759?(byte)81:(byte)85,binding.PreviousChild,q.Id==3759?(ushort)3697:(ushort)3779);
        return c with {Town=target.Town,Area=target.Area,X=target.X,Y=target.Y,Gameplay=c.Gameplay with {Initialized=true,Quests=c.Gameplay.Quests with
        {Cleared=c.Gameplay.Quests.Cleared.SetItem(binding.PreviousChild,1),
            Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(binding.Parent,new(binding.ParentHash,[1],ImmutableHashSet<string>.Empty))
            .Add(q.Id,new(q.Hash,[1],ImmutableHashSet<string>.Empty))}}};
    }
    private sealed class Scene:ILocalTownRoutes
    {
        public bool Present=true;
        public bool HasNpc(LocalCharacter c,LocalQuestNpcRangeTarget target)=>Present&&c.Town==target.Town&&c.Area==target.Area;
        public bool IsRoom(ushort town,ushort area)=>false;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>true;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>true;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
    }
    private static Task Arrival()
    {
        foreach(ushort id in new ushort[]{3759,3832})
        {
            var q=Definition(id);var c=Character(q);var binding=q.ChildRangeBinding!;var scene=new Scene();
            var arrived=LocalQuestTownRange.Advance(c,c,[q],scene);Check.True(LocalQuestTownRange.HasArrival(arrived.Gameplay.Quests.Active[id],q));
            var persisted=LocalQuestTownRange.RevalidateSavedDestination(c,c,[q]);Check.True(LocalQuestTownRange.HasArrival(persisted.Gameplay.Quests.Active[id],q));
            Check.True(ReferenceEquals(arrived,LocalQuestTownRange.Advance(arrived,arrived,[q],scene)));
            var variants=new List<LocalCharacter>
            {
                c with {Town=32},
                c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Active=c.Gameplay.Quests.Active.Remove(binding.Parent)}}},
                c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Active=c.Gameplay.Quests.Active.SetItem(binding.Parent,c.Gameplay.Quests.Active[binding.Parent] with {ObjectiveHash=new('C',64)})}}},
                c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Cleared=c.Gameplay.Quests.Cleared.Remove(binding.PreviousChild)}}},
                c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Cleared=c.Gameplay.Quests.Cleared.SetItem(binding.Parent,1)}}}
            };
            foreach(ushort hide in id==3759?new ushort[]{12121,12122}:new ushort[]{6359,12119})
                variants.Add(c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Cleared=c.Gameplay.Quests.Cleared.SetItem(hide,1)}}});
            foreach(var wrong in variants)
            {
                Check.True(ReferenceEquals(wrong,LocalQuestTownRange.Advance(wrong,wrong,[q],scene)));
                Check.True(ReferenceEquals(wrong,LocalQuestTownRange.RevalidateSavedDestination(wrong,wrong,[q])));
            }
            scene.Present=false;Check.True(ReferenceEquals(c,LocalQuestTownRange.Advance(c,c,[q],scene)));
            int radius=q.Data[1]+40;var edge=c with {X=checked((ushort)(q.NpcRangeTarget!.X+radius))};scene.Present=true;
            Check.True(LocalQuestTownRange.InRange(edge,q));Check.True(!LocalQuestTownRange.InRange(edge with {X=(ushort)(edge.X+1)},q));
        }
        return Task.CompletedTask;
    }
    public static void ActualResources(ILocalQuestCatalog quests,ILocalTownRoutes towns)
    {
        foreach(ushort id in new ushort[]{3759,3832})
        {
            var q=quests.Get(id)!;Check.True(LocalQuestChildNpcRanges.Supported(q),$"Child{id}: {q.UnsupportedReason ?? "invalid frozen target"}");var binding=q.ChildRangeBinding!;
            Check.Equal(quests.Get(binding.Parent)!.Hash,binding.ParentHash);
            Check.True(quests.Get(binding.Parent)!.Children.SequenceEqual(new[]{binding.PreviousChild,id}));
            var c=Character(q);Check.True(towns.HasNpc(c,q.NpcRangeTarget!));
            Check.True(LocalQuestTownRange.HasArrival(LocalQuestTownRange.Advance(c,c,[q],towns).Gameplay.Quests.Active[id],q));
            if(id==3759)
                foreach(ushort phase in new ushort[]{3779,4869})
                {var phased=c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Cleared=c.Gameplay.Quests.Cleared.SetItem(phase,1)}}};Check.True(towns.HasNpc(phased,q.NpcRangeTarget!));}
            else
            {var phased=c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Cleared=c.Gameplay.Quests.Cleared.SetItem(4869,1)}}};Check.True(towns.HasNpc(phased,q.NpcRangeTarget!));}
        }
    }
}
