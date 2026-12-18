using System.Collections.Immutable;
using Serve100.Game;
namespace Serve100.Infrastructure.Resources;

// Startup-only products borrowed from the same provider and exact published
// mode programs. No fallback to ordinary bindings and no new runtime owner.
public sealed class LocalRaidSharedSourceCatalog
{
    private readonly ImmutableDictionary<LocalRaidMode,SirocoBossFormSourceBindings> forms;
    private readonly ImmutableDictionary<LocalRaidMode,SirocoGateSourceBindings> gates;
    private readonly ImmutableDictionary<LocalRaidMode,LocalRaidSharedOzmaNativeBindings> native;
    private readonly ImmutableDictionary<LocalRaidMode,LocalRaidSharedOzmaPersonalBindings> personal;
    public LocalRaidSharedSourceCatalog(PvfResourceProvider provider,IEnumerable<StageProgram> programs,
        StageArchiveIdentity archive,LocalRaidDungeonCatalog layouts)
    {
        var declarations=programs.ToImmutableArray();
        if(declarations.Length>12||declarations.Select(p=>(p.RaidType,p.Mode)).Distinct().Count()!=declarations.Length)
            throw new InvalidDataException("Unique bounded raid mode source declarations required");
        var f=ImmutableDictionary.CreateBuilder<LocalRaidMode,SirocoBossFormSourceBindings>();
        var g=ImmutableDictionary.CreateBuilder<LocalRaidMode,SirocoGateSourceBindings>();
        var n=ImmutableDictionary.CreateBuilder<LocalRaidMode,LocalRaidSharedOzmaNativeBindings>();
        var personalBuilder=ImmutableDictionary.CreateBuilder<LocalRaidMode,LocalRaidSharedOzmaPersonalBindings>();
        foreach(var program in declarations)
        {
            if(program.RaidType==6)
            {
                var binding=SirocoBossFormSourceAdapter.Prepare(provider,program,archive).Bindings;
                _=SirocoSharedHpDefinition.Freeze(program,binding);f.Add(program.Mode,binding);
                if(program.Mode!=LocalRaidMode.Guide)g.Add(program.Mode,SirocoGateSourceAdapter.Prepare(provider,program,archive,layouts));
            }
            if(program.RaidType==7)
            {
                n.Add(program.Mode,LocalRaidSharedOzmaNativeSourceAdapter.Prepare(provider,program,layouts));
                personalBuilder.Add(program.Mode,LocalRaidSharedOzmaPersonalSourceAdapter.Prepare(provider,program,layouts));
            }
        }
        forms=f.ToImmutable();gates=g.ToImmutable();native=n.ToImmutable();personal=personalBuilder.ToImmutable();
    }
    public SirocoBossFormSourceBindings? Forms(StageProgram program)=>program.RaidType==6&&forms.TryGetValue(program.Mode,out var value)
        &&value.SourceIdentity==StageRuntimeKernel.SourceIdentity(program)?value:null;
    public SirocoGateSourceBindings? Gates(StageProgram program)=>program.RaidType==6&&gates.TryGetValue(program.Mode,out var value)
        &&value.SourceIdentity==StageRuntimeKernel.SourceIdentity(program)?value:null;
    public LocalRaidSharedOzmaNativeBindings? OzmaNative(StageProgram program)=>program.RaidType==7&&native.TryGetValue(program.Mode,out var value)
        &&value.SourceIdentity==StageRuntimeKernel.SourceIdentity(program)?value:null;
    public LocalRaidSharedOzmaPersonalBindings? OzmaPersonal(StageProgram program)=>program.RaidType==7&&personal.TryGetValue(program.Mode,out var value)
        &&value.SourceIdentity==StageRuntimeKernel.SourceIdentity(program)?value:null;
}
