using Serve100.Infrastructure.Resources;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class PetHatchTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Pet hatch native captured request complete length and explicit resource output qualification",Contract);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Pet hatch actual PVF mixed quest commerce and rune gifts preserve two purchased egg species",Actual);
    }
    private static Task Contract()
    {
        Check.Equal(((byte)7,(ushort)100),LocalPetHatchPackets.Read(Convert.FromHexString("076400")));
        Check.Equal(((byte)7,(ushort)101),LocalPetHatchPackets.Read(Convert.FromHexString("076500")));
        Check.Throws<ProtocolException>(()=>LocalPetHatchPackets.Read([7,0]));Check.Throws<ProtocolException>(()=>LocalPetHatchPackets.Read([7,0,0,0]));
        string egg="[name]\n`Egg`\n[equipment type]\n`[creature]` 0\n[sub type]\n1\n[output index]\n901\n[attach type]\n`[sealing trade]`\n";
        string target="[name]\n`Pet`\n[equipment type]\n`[creature]` 0\n[sub type]\n0\n[attach type]\n`[trade]`\n";
        string hash=new('A',64);var definition=LocalPetHatchCatalog.Parse(900,egg,hash,901,target,hash);
        Check.Equal(901u,definition.Pet.TemplateId);Check.True(definition.Egg.InitialSealed);Check.True(!definition.Pet.InitialSealed);
        Check.Throws<InvalidDataException>(()=>LocalPetHatchCatalog.Parse(900,egg,hash,902,target,hash));
        Check.Throws<InvalidDataException>(()=>LocalPetHatchCatalog.Parse(900,egg,hash,901,target.Replace("[sub type]\n0","[sub type]\n1"),hash));
        Check.Throws<InvalidDataException>(()=>LocalPetHatchCatalog.Parse(900,egg+"[usable period]\n7\n",hash,901,target,hash));
        var texts=new Dictionary<string,string>
        {
            ["ordinary.equ"]="[equipment type]\n`[weapon]` 0\n[sub type]\n1\n[sub type]\n2\n",
            ["ambiguous.equ"]=egg+"[sub type]\n1\n",["egg.equ"]=egg,["pet.equ"]=target
        };
        var resources=new CommerceResourceTexts(texts,new Dictionary<string,IReadOnlyDictionary<long,string>>
        { ["equipment"]=new Dictionary<long,string>{{898,"ordinary.equ"},{899,"ambiguous.equ"},{900,"egg.equ"},{901,"pet.equ"}} });
        var catalog=new LocalPetHatchCatalog(resources);
        Check.Equal(1,catalog.Prepare([898,899,900,901]));
        Check.True(catalog.Get(898) is null);Check.True(catalog.Get(899) is null);Check.Equal(901u,catalog.Get(900)!.Pet.TemplateId);
        Check.Equal(1,catalog.Prepare([898,899,900,901]));
        Check.Equal(1,catalog.Prepare(Enumerable.Range(1,32768).Select(i=>(uint)i)));
        Check.Throws<InvalidDataException>(()=>catalog.Prepare([32769]));
        Check.Equal(1,catalog.Prepare([900,901,900]));return Task.CompletedTask;
    }
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var commerce=new LocalCommerceCatalog(provider);commerce.Prepare();var quests=new LocalQuestCatalog(provider);quests.Prepare();
        commerce.PrepareGiftBoxes(quests.RewardTemplateIds.Concat(commerce.TemplateIds));
        Check.True(commerce.PreparePetHatches([63022,100330837])>=2);var catalog=commerce.PetHatches;
        Check.Equal(63023u,catalog.Get(63022)!.Pet.TemplateId);Check.Equal("波比",catalog.Get(63022)!.Name);
        Check.Equal(100330838u,catalog.Get(100330837)!.Pet.TemplateId);Check.True(catalog.Get(100330837)!.Name.Length>0);
        Check.True(catalog.Get(63023) is null);return Task.CompletedTask;
    }
}
