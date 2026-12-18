using System.Collections.Immutable;
using Serve100.Game;
namespace Serve100.Tests;

internal static partial class RaidSirocoGateResourceTests
{
    private static IEnumerable<(string,Func<Task>)> HardCases()
    {
        yield return("Hard four gates bind their own exact components and legacy HP symbol names",()=>Run(()=>
        {
            var(p,inputs)=SirocoHardGateResourceFixture.Make();var bound=SirocoGateSourceBindings.Freeze(p,inputs);
            Check.Equal(StageRuntimeKernel.SourceIdentity(p),bound.SourceIdentity);Check.Equal(4,bound.Bindings.Length);Check.Equal(9,bound.Actions.Length);
            for(int n=0;n<4;n++)
            {
                var binding=bound.Bindings[n];Check.Equal(100000343+n,binding.Dungeon.Value);
                Check.Equal(203+n,binding.Kill.Key);Check.Equal(232+n,binding.ObjectSlot.Key);
                Check.Equal(SirocoHardGateResourceFixture.Specs[n].Code,binding.MonsterCode);
                Check.Equal((int)SirocoHardGateResourceFixture.Specs[n].Map,binding.Map.Value);
                Check.True(ReferenceEquals(inputs[n].Prepared,binding.Prepared));
            }
            var reordered=inputs.Reverse().Select(i=>i with{Actions=i.Actions.Reverse().ToImmutableArray()}).ToImmutableArray();
            Check.Equal(bound.Identity,SirocoGateSourceBindings.Freeze(p,reordered).Identity);
        }));
        yield return("gate binding rejects a prepared Mode alias even with every Normal resource unchanged",()=>Run(()=>
        {
            var(p,inputs)=SirocoGateResourceFixture.Make();var first=inputs[0];
            Check.Throws<InvalidDataException>(()=>SirocoGateSourceBindings.Freeze(p,inputs.SetItem(0,first with{Prepared=first.Prepared with{Mode=LocalRaidMode.Hard}})));
        }));
        yield return("Hard gate bindings reject cross-mode archive source and per-component substitutions",()=>Run(()=>
        {
            var(p,inputs)=SirocoHardGateResourceFixture.Make();var(_,ordinary)=SirocoGateResourceFixture.Make();var first=inputs[0];
            Check.Throws<InvalidDataException>(()=>SirocoGateSourceBindings.Freeze(p with{Mode=LocalRaidMode.Normal},inputs));
            Check.Throws<InvalidDataException>(()=>SirocoGateSourceBindings.Freeze(p with{Mode=LocalRaidMode.Guide},inputs));
            foreach(var changed in new[]{first with{Prepared=first.Prepared with{Mode=LocalRaidMode.Normal}},
                first with{DungeonSource=ordinary[0].DungeonSource},first with{MapSource=inputs[1].MapSource},
                first with{MonsterSource=first.MonsterSource with{EntrySha256=new('A',64)}},first with{Prepared=first.Prepared with{SourceHash=new('A',64)}},
                first with{Prepared=first.Prepared with{Layout=first.Prepared.Layout with{ResourceHash=new('A',64)}}},
                first with{Actions=first.Actions.SetItem(0,first.Actions[0] with{Source=first.Actions[0].Source with{EntrySha256=new('A',64)}})}})
                Check.Throws<InvalidDataException>(()=>SirocoGateSourceBindings.Freeze(p,inputs.SetItem(0,changed)));
            Check.Throws<InvalidDataException>(()=>SirocoGateSourceBindings.Freeze(p with{Source=p.Source with{RuleTextUtf8Sha256=new('A',64)}},inputs));
            // Actual Hard aliases HP keys 50..53 to ordinary names, never new DGN-based names.
            var d=p.Stages[0].Dungeons[0];var wrong=d.HpBinding!.Symbol with{Name="100000343 DGN HP"};
            var changedProgram=p with{Symbols=p.Symbols.Remove(d.HpBinding.Symbol.Name).Add(wrong.Name,wrong),
                Stages=p.Stages.SetItem(0,p.Stages[0] with{Dungeons=p.Stages[0].Dungeons.SetItem(0,d with{HpBinding=d.HpBinding with{Symbol=wrong}})})};
            Check.Throws<InvalidDataException>(()=>SirocoGateSourceBindings.Freeze(changedProgram,inputs));
        }));
    }
}
