using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class Client110CreatureQuestTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("110CN creature quest manual and request guards require the equipped species and level without faking evolution",Eligibility);
        if(!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DNF110_PVF_PATH"))
            &&!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH")))
            yield return("110CN actual PVF Belzebe evolution2109 keeps Oran start Seria target and species13 level35 qualification",ActualResources);
    }

    private const string PetHash="AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private const string Dialogue="""
        [grade]
        `[common unique]`
        [npc index]
        36
        [complete npc index]
        2
        [job]
        `[all]`
        [grow type]
        -1
        [creature kind]
        13
        [creature level]
        35
        [level]
        1 10000
        [type]
        `[meet npc]`
        [sub type]
        -1
        [int data]
        2
        [/int data]
        [reward type]
        `[item]`
        [reward int data]
        0 0
        [/reward int data]
        """;

    private sealed class Quests(params LocalQuestDefinition[] rows):ILocalQuestCatalog
    {
        public LocalQuestDefinition? Get(ushort id)=>rows.FirstOrDefault(row=>row.Id==id);
        public ImmutableArray<LocalQuestDefinition> All=>[..rows];
        public uint ExperienceReward(LocalQuestDefinition quest,byte level)=>0;
    }
    private static LocalCharacter Character(params LocalSpecialAsset[] pets)
    {
        var character=TownRouteCatalogTests.Character(100);
        return character with {Gameplay=character.Gameplay with {Initialized=true,SpecialAssets=new([..pets])}};
    }
    private static LocalSpecialAsset Pet(byte level=35,uint template=63033,string hash=PetHash)
        =>new(Guid.NewGuid(),new(template,LocalSpecialItemKind.Pet,26,0,1,ushort.MaxValue,hash),3,26,
            new(0,0),new byte[153].ToImmutableArray(),Pet:new(Guid.NewGuid(),12,"",level,0,100,0,0,0,0,0));
    private static LocalAssetsSnapshot Assets(LocalCharacter character)=>new(Guid.NewGuid(),1,character.Id,character.Revision,[]);
    private static LocalQuestDefinition BoundDialogue()
    {
        var quest=LocalQuestCatalog.Parse(2109,Dialogue,retainUnsupportedEligibility:true,isClient110:true);
        return quest with {CreatureRequirement=quest.CreatureRequirement! with
            {Templates=ImmutableDictionary<uint,string>.Empty.Add(63033,PetHash)}};
    }

    private static Task Eligibility()
    {
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(2109,Dialogue)); // Preserve native100 refusal.
        var unbound=LocalQuestCatalog.Parse(2109,Dialogue,retainUnsupportedEligibility:true,isClient110:true);
        Check.True(LocalQuestCreatureRules.Eligibility(Character(Pet()),unbound) is not null);
        foreach(string invalid in new[]{Dialogue.Replace("\n35\n","\n0\n",StringComparison.Ordinal),
            Dialogue.Replace("\n13\n","\n13 14\n",StringComparison.Ordinal)})
            Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(2109,invalid,retainUnsupportedEligibility:true,isClient110:true));
        var quest=BoundDialogue();
        var ordinary=LocalQuestCatalog.Parse(3102,Dialogue.Replace("[creature kind]\n13\n[creature level]\n35\n","",StringComparison.Ordinal),
            retainUnsupportedEligibility:true,isClient110:true);
        var catalog=new Quests(quest,ordinary);
        var valid=Character(Pet());
        Check.True(LocalQuestsRules.AcceptanceIssue(valid,quest,catalog) is null);
        Check.True(Client110QuestsCommerceModule.BuildAvailableQuestIds(valid,catalog).Contains((ushort)2109));
        foreach(var invalid in new[]{Character(),Character(Pet(34)),Character(Pet(template:400991024)),
            Character(Pet(hash:new string('B',64))),Character(Pet() with {Location=7,Slot=0}),
            Character(Pet() with {Slot=33}),Character(Pet() with {Pet=Pet().Pet! with {ModeFlag=1,Evolution=14}})})
        {
            Check.True(LocalQuestsRules.AcceptanceIssue(invalid,quest,catalog) is not null);
            var manual=Client110QuestsCommerceModule.BuildAvailableQuestIds(invalid,catalog);
            Check.True(!manual.Contains((ushort)2109));Check.True(manual.Contains((ushort)3102));
            Check.Throws<InvalidDataException>(()=>LocalQuestsRules.Accept(invalid,Assets(invalid),quest,catalog));
        }
        var accepted=LocalQuestsRules.Accept(valid,Assets(valid),quest,catalog);
        var same=LocalQuestsRules.Accept(accepted,Assets(accepted),quest,catalog);
        Check.True(ReferenceEquals(accepted,same));
        var progressed=LocalQuestsRules.Trigger(accepted,Assets(accepted),quest,0,0,catalog);
        Check.Equal(0u,LocalQuestsRules.Remaining(progressed,Assets(progressed),quest,catalog));
        var completed=LocalQuestsRules.MarkCompleted(progressed,quest);
        Check.True(completed.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)2109)!=0);
        Check.Equal(valid.Gameplay.SpecialAssets,completed.Gameplay.SpecialAssets);
        var unequipped=accepted with {Gameplay=accepted.Gameplay with {SpecialAssets=LocalSpecialAssetsState.Empty}};
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.Accept(unequipped,Assets(unequipped),quest,catalog));
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.Trigger(unequipped,Assets(unequipped),quest,0,0,catalog));
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.MarkCompleted(unequipped,quest));

        string evolution=Dialogue.Replace("`[item]`","`[creature evolution]`",StringComparison.Ordinal)
            .Replace("\n0 0\n","\n14\n",StringComparison.Ordinal);
        var terminal=LocalQuestCatalog.Parse(2111,evolution,retainUnsupportedEligibility:true,isClient110:true)
            with {CreatureRequirement=quest.CreatureRequirement};
        Check.Equal(14u,terminal.CreatureEvolutionAward);
        Check.Equal(LocalQuestCreatureRules.UnsupportedEvolution,LocalQuestsRules.AcceptanceIssue(valid,terminal,new Quests(terminal))!);
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.MarkCompleted(valid,terminal));
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.Trigger(valid,Assets(valid),terminal,0,0,new Quests(terminal)));
        var saved=valid with {Gameplay=valid.Gameplay with {Quests=valid.Gameplay.Quests with
            {Active=valid.Gameplay.Quests.Active.Add(2111,new(terminal.Hash,[1],ImmutableHashSet<string>.Empty))}}};
        Check.True(!LocalQuestsRules.Abandon(saved,2111,new Quests(terminal)).Gameplay.Quests.Active.ContainsKey(2111));
        return Task.CompletedTask;
    }

    private static Task ActualResources()
    {
        using var provider=new PvfResourceProvider(Environment.GetEnvironmentVariable("DNF110_PVF_PATH")!,
            Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH")!,budgetPolicy:ResourceBudgetPolicy.Client110);
        var catalog=new LocalQuestCatalog(provider);catalog.Prepare([2109,2110,2111]);
        var first=catalog.Get(2109)!;var second=catalog.Get(2110)!;var last=catalog.Get(2111)!;
        Check.Equal("B2733B61FD49AAA215CA23B98BBD294B827ABCA9496F2DABD2A42E7486C467C9",first.Hash);
        Check.True(first.Data.SequenceEqual([2]));Check.True(second.Data.SequenceEqual([36]));
        Check.Equal(13,first.CreatureRequirement!.Species);Check.Equal((byte)35,first.CreatureRequirement.MinimumLevel);
        Check.Equal("329C3785D47804F39B6AA84E13237C8E67778A729F4EBE19AAD612E2E84AF96F",first.CreatureRequirement.Templates[63033]);
        Check.True(!first.CreatureRequirement.Templates.ContainsKey(63034));
        var nativePet=Pet(hash:first.CreatureRequirement.Templates[63033]);
        Check.True(Client110QuestsCommerceModule.BuildAvailableQuestIds(Character(nativePet),catalog).Contains((ushort)2109));
        Check.True(!Client110QuestsCommerceModule.BuildAvailableQuestIds(Character(Pet(11,400991024)),catalog).Contains((ushort)2109));
        Check.Equal(14u,last.CreatureEvolutionAward);
        Check.Equal(LocalQuestCreatureRules.UnsupportedEvolution,LocalQuestCreatureRules.Eligibility(Character(nativePet),last)!);
        string raw=provider.ReadText(provider.ReadIndex("quest",1024*1024).Entries[2109],1024*1024);
        Check.True(raw.Contains("[npc index]\n36",StringComparison.Ordinal));
        Check.True(raw.Contains("[complete npc index]\n2",StringComparison.Ordinal));
        return Task.CompletedTask;
    }
}
