using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class PetBagTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Native pet front slots captured reverse moves full capacity and category boundaries",Ranges);
    }
    private static Task Ranges()
    {
        var pet=SpecialAssetsTests.Asset(LocalSpecialItemKind.Pet,id:100330837);
        var profile=LocalGameplayProfile.Empty with {SpecialAssets=new([pet])};
        var character=new LocalCharacter(1,0,"TEST",0,1,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,""){Gameplay=profile};
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character,0);
        foreach(ushort slot in new ushort[]{0,1,57,90,99,139,140,159})
        {
            // Captured client reverse exchange: empty source, occupied destination, count0.
            var move=new LocalAssetMove(1,7,slot,0,0,7,100,100330837,0,uint.MaxValue,0,0);
            var result=LocalSpecialMoveRules.Plan(account,profile,move);
            Check.True(LocalSpecialAssetsRules.Same(pet with {Slot=slot},result.Next.SpecialAssets.Items.Single()));
            byte[] bag=LocalSpecialAssetsPackets.PetBag(result.Next.SpecialAssets.Items.Select(LocalSpecialAssetsModule.ItemView).ToArray());
            Check.Equal(slot,System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(bag.AsSpan(3)));
        }
        foreach(ushort slot in new ushort[]{160,215,216,ushort.MaxValue})
            Check.Throws<InvalidDataException>(()=>LocalSpecialMoveRules.Plan(account,profile,new(2,7,100,100330837,0,7,slot,0,0,uint.MaxValue,0,0)));
        var grant=new LocalSpecialAssetGrant(pet.Template,new(0,0),new byte[153].ToImmutableArray(),Pet:new(Guid.Empty,0,"PET",1,0,100,0,0,0,0,0));
        var full=LocalSpecialAssetsRules.PlanGrant(LocalGameplayProfile.Empty,Enumerable.Repeat(grant,160).ToImmutableArray());uint serial=0;
        full=full.MaterializeSpecialAssets(Guid.NewGuid,()=>++serial);
        Check.Equal((ushort)0,full.SpecialAssets.Items[0].Slot);Check.Equal((ushort)159,full.SpecialAssets.Items[^1].Slot);
        Check.Throws<InvalidDataException>(()=>LocalSpecialAssetsRules.PlanGrant(full,[grant]));
        var artifact=SpecialAssetsTests.Asset(LocalSpecialItemKind.PetArtifact);
        full=full with {SpecialAssets=full.SpecialAssets with {Items=full.SpecialAssets.Items.AddRange(Enumerable.Range(160,56).Select(s=>artifact with {InstanceId=Guid.NewGuid(),Slot=(ushort)s,Artifact=artifact.Artifact! with {DetailId=Guid.NewGuid()}}))}};
        LocalSpecialAssetsRules.Validate(full.SpecialAssets);
        Check.Equal(3+216*153,LocalSpecialAssetsPackets.PetBag(full.SpecialAssets.Items.Select(LocalSpecialAssetsModule.ItemView).ToArray()).Length);
        var views=full.SpecialAssets.Items.Where(r=>r.Pet is not null).Select(r=>LocalSpecialAssetsModule.CreatureView(r)).Append(new(200,161,"WORN",1,0,100,0,0,0,0)).ToArray();
        Check.Equal((byte)161,LocalSpecialAssetsPackets.Creatures(views)[0]);
        return Task.CompletedTask;
    }
}
