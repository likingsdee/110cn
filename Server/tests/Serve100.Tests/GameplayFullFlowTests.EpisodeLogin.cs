using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class GameplayFullFlowTests
{
    private static Task EpisodeSavedLogin()
    {
        string text=LocalGameplayRulesTests.MeetNpc.Replace("[normal]","[episode]",StringComparison.Ordinal);
        return EpisodeLogin(new LocalGameplayRulesTests.QuestCatalog(LocalQuestCatalog.Parse(6061,text),LocalQuestCatalog.Parse(12408,text)));
    }
    internal static async Task EpisodeActualLogin()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var quests=new LocalQuestCatalog(resources);quests.Prepare([6061,12408]);
        Check.True(quests.Get(6061) is {Kind:LocalQuestKind.MeetNpc,UnsupportedReason:null,Grade:"episode"});
        Check.True(quests.Get(12408) is {Kind:LocalQuestKind.MeetNpc,UnsupportedReason:null,Grade:"episode"});
        Check.True(quests.Get(6061)!.Data.SequenceEqual(new[]{100000257}));
        Check.True(quests.Get(12408)!.Data.SequenceEqual(new[]{385}));
        await EpisodeLogin(quests);
    }
    private static async Task EpisodeLogin(ILocalQuestCatalog quests)
    {
        await using var f=await Fixture.CreateMySql(questCatalog:quests);ushort id;LocalGameplayProfile profile;
        using(var first=await f.Open())
        {
            await LocalEntryTests.List(first);id=await LocalEntryTests.Create(first,"EPISODE",2);
            await SelectTown(f,first,id,3);profile=f.Character.Gameplay;
        }
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        // Independent historical progress in this fixture's private database;
        // never load or rewrite a player's database to exercise recovery.
        var pending=new LocalActiveQuest(quests.Get(6061)!.Hash,[1],ImmutableHashSet.Create("retained:6061"));
        var ready=new LocalActiveQuest(quests.Get(12408)!.Hash,[0],ImmutableHashSet.Create("retained:12408"));
        profile=profile with {Quests=profile.Quests with {Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(6061,pending).Add(12408,ready)}};
        Check.Equal(1,await f.ExecuteMySqlAsync("UPDATE local_entry_characters SET level=100,gameplay_json=@profile WHERE id=@id",
            ("@profile",JsonSerializer.SerializeToUtf8Bytes(profile)),("@id",id)));
        string saved=await QuestFacts();
        using(var restored=await f.Open())
        {
            await LocalEntryTests.List(restored);var packets=await SelectTown(f,restored,id,10);
            Check.Bytes(Convert.FromHexString("02000000AD1701000000783000000000"),packets.Single(p=>p.Opcode==561).Body);
            Check.Equal(saved,await QuestFacts());
            // Hash and malformed progress checks must still reject genuine conflicts.
            foreach(var bad in new[]{pending with {ObjectiveHash=new string('F',64)},pending with {Remaining=[]},pending with {Remaining=[512]}})
            {
                var invalid=f.Character with {Gameplay=f.Character.Gameplay with {Quests=f.Character.Gameplay.Quests with {Active=f.Character.Gameplay.Quests.Active.SetItem(6061,bad)}}};
                Check.Throws<InvalidDataException>(()=>LocalQuestsRules.Remaining(invalid,f.Assets,quests.Get(6061)!,quests));
            }
            var progress=await f.Owner.SubmitAsync(new LocalQuestTriggerCommand(6061,0,0));
            Check.Equal(LocalGameplayStatus.Progressed,((LocalGameplayOutcome)progress.Outcome!).Result);
            Check.Equal(0u,f.Character.Gameplay.Quests.Active[6061].Remaining[0]);
            Check.True(f.Character.Gameplay.Quests.Active[6061].Receipts.Contains("retained:6061"));
            Check.Equal(JsonSerializer.Serialize(ready),JsonSerializer.Serialize(f.Character.Gameplay.Quests.Active[12408]));
            Check.Equal(0,f.Character.Gameplay.Quests.Cleared.Count);
        }
        await Check.Eventually(()=>f.Server.ActiveConnections==0);string progressed=await QuestFacts();
        using var next=await f.Open();await LocalEntryTests.List(next);var again=await SelectTown(f,next,id,20);
        Check.Bytes(Convert.FromHexString("02000000AD1700000000783000000000"),again.Single(p=>p.Opcode==561).Body);
        Check.Equal(progressed,await QuestFacts());
        Task<string> QuestFacts()=>f.ReadFactsAsync("SELECT json_extract(CONVERT(gameplay_json USING utf8mb4),'$.Quests') FROM local_entry_characters");
    }
}
