using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static class RaidSirocoGateProfileTests
{
    private static readonly StageArchiveIdentity CloudArchive=new("50439EE3A5FBE287262BB7E71834A2F0448631DBC9F97D16E56EFD542053A585",302251751);
    private const string CloudSource="3514B62F66740623BF25FF14A657A1FD05058A5DAF0B811DA0F559C1D64FFCFD";
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Siroco gate exact component evidence permits unrelated archive changes with distinct binding identities",Profiles);
        yield return("Siroco gate component binding refuses mixed archive evidence and substituted sources",ProfileGuards);
        yield return("Siroco gate canonical metadata honors omitted defaults and retains explicit empty fields",Defaults);
    }
    private static (StageProgram Program,ImmutableArray<SirocoGateResourceInput> Inputs) Repacked(StageArchiveIdentity archive)
    {
        var (program,inputs)=SirocoGateResourceFixture.Make();
        return(program with {Source=program.Source with {Archive=archive}},inputs.Select(input=>input with
        {
            DungeonSource=input.DungeonSource with {Archive=archive},MapSource=input.MapSource with {Archive=archive},
            MonsterSource=input.MonsterSource with {Archive=archive},
            Actions=input.Actions.Select(action=>action with {Source=action.Source with {Archive=archive}}).ToImmutableArray()
        }).ToImmutableArray());
    }
    private static Task Profiles()
    {
        var (old,oldInputs)=SirocoGateResourceFixture.Make();var (cloud,inputs)=Repacked(CloudArchive);
        var first=SirocoGateSourceBindings.Freeze(old,oldInputs);var second=SirocoGateSourceBindings.Freeze(cloud,inputs);
        Check.Equal(SirocoGateSourceBindings.ExpectedSourceIdentity,first.SourceIdentity);
        Check.Equal(CloudSource,StageRuntimeKernel.SourceIdentity(cloud));Check.Equal(CloudSource,second.SourceIdentity);
        Check.True(first.Identity!=second.Identity);Check.Equal(4,second.Bindings.Length);Check.Equal(9,second.Actions.Length);
        // Synthetic repack metadata: identical proven component bytes in a
        // third archive must not require a new whole-PVF allowlist entry.
        var (repacked,repackedInputs)=Repacked(new(new('A',64),123456789));
        var third=SirocoGateSourceBindings.Freeze(repacked,repackedInputs);
        Check.Equal(StageRuntimeKernel.SourceIdentity(repacked),third.SourceIdentity);
        Check.True(first.Identity!=third.Identity&&second.Identity!=third.Identity);
        return Task.CompletedTask;
    }
    private static Task ProfileGuards()
    {
        var (cloud,inputs)=Repacked(CloudArchive);var (_,oldInputs)=SirocoGateResourceFixture.Make();
        Check.Throws<InvalidDataException>(()=>SirocoGateSourceBindings.Freeze(cloud,inputs.SetItem(0,oldInputs[0])));
        foreach(var archive in new[]{CloudArchive with {Bytes=CloudArchive.Bytes+1},CloudArchive with {Sha256=new('A',64)}})
            Check.Throws<InvalidDataException>(()=>SirocoGateSourceBindings.Freeze(cloud with {Source=cloud.Source with {Archive=archive}},inputs));
        Check.Throws<InvalidDataException>(()=>SirocoGateSourceBindings.Freeze(cloud with {Source=cloud.Source with {RuleEntrySha256=new('A',64)}},inputs));
        var input=inputs[0];
        Check.Throws<InvalidDataException>(()=>SirocoGateSourceBindings.Freeze(cloud,inputs.SetItem(0,input with {MapSource=input.MapSource with {EntrySha256=new('A',64)}})));
        return Task.CompletedTask;
    }
    private static Task Defaults()
    {
        var (program,inputs)=SirocoGateResourceFixture.Make();
        Check.True(inputs[0].Prepared.Layout.WisdomMaterials.IsDefault);
        var omitted=SirocoGateSourceBindings.Freeze(program,inputs);
        var first=inputs[0];var explicitlyEmpty=first.Prepared with {Layout=first.Prepared.Layout with {WisdomMaterials=[]}};
        var represented=SirocoGateSourceBindings.Freeze(program,inputs.SetItem(0,first with {Prepared=explicitlyEmpty}));
        Check.True(omitted.Identity!=represented.Identity,"Explicitly serialized metadata must remain in the binding digest");
        return Task.CompletedTask;
    }
}
