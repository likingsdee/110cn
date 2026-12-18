using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class MainlineDungeonResourceTests
{
    private static Task LosChestFarmingAdmission()
    {
        foreach(uint id in new uint[]{100000176,100000178,100000179,100000180,100000181})
        {
            bool upper=id>=100000178;byte first=upper?(byte)2:(byte)1;
            uint guideId=id>=100000179?100000179:id;ushort guideQuest=upper?(ushort)12185:(ushort)12143;
            string world=$"[dungeon]\n{id} [is clear quest] 12143\n[/dungeon]\n";
            string Guide(byte difficulty)=>$"[dungeon info]\n[dungeon index]\n{guideId}\n[difficulty]\n{difficulty}\n[necessary questindex]\n{guideQuest}\n[fatigue]\n8\n[/dungeon info]\n";
            string guide=Guide(first)+Guide((byte)(first+1));
            string dungeon=GhentDungeon.Replace("\n96\n",upper?"\n100\n":"\n98\n",StringComparison.Ordinal)
                .Replace("1 1 0 0 0",upper?"0 0 1 1 0":"0 1 1 0 0",StringComparison.Ordinal);
            var catalog=LocalDungeonCatalog.ParseFarmingResources(world,guide,dungeon,_=>Room,_=>true,id,184);
            var character=GhentCharacter();
            character=character with {Gameplay=character.Gameplay with {Quests=character.Gameplay.Quests with
                {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(12143,1).Add(12185,1)}}};
            Check.True(catalog.AvailableForCharacter(184,character).SequenceEqual(new[]{id}));
            Check.True(catalog.AvailableForCharacter(183,character).IsEmpty);
            foreach(byte difficulty in new[]{first,(byte)(first+1)})
            foreach(uint seed in new uint[]{0,1,2,3})
            {
                var selected=catalog.GetForCharacter(184,id,character,0,[],difficulty,seed)!;
                Check.Equal(id,selected.Id);Check.Equal(difficulty,selected.Difficulty);Check.Equal((byte)(seed%2),selected.MazeIndex);
                Check.Equal((ushort)8,selected.EntryFatigueCost);Check.Equal((ushort)0,selected.RoomFatigueCost);
                Check.True(selected.Rooms.SelectMany(room=>room.Monsters).All(monster=>monster.Level==135));
                Check.True(catalog.PreparedDefinitions().Any(row=>row.MatchesPreparedVariant(selected)));
                Check.Equal(difficulty,LocalDungeonPackets.Info(new(id,selected.MazeIndex,selected.BossX,selected.BossY,
                    selected.Start.X,selected.Start.Y,selected.Start.MapId,seed,[]){Difficulty=difficulty})[4]);
            }
            foreach(byte difficulty in Enumerable.Range(0,5).Select(value=>(byte)value).Where(value=>value!=first&&value!=first+1))
                Check.True(catalog.GetForCharacter(184,id,character,0,[],difficulty) is null);
            Check.True(catalog.AvailableForCharacter(184,character with {Level=(byte)(upper?99:97)}).IsEmpty);
            foreach(ushort missing in upper?new ushort[]{12143,12185}:new ushort[]{12143})
                Check.True(catalog.AvailableForCharacter(184,character with {Gameplay=character.Gameplay with
                    {Quests=character.Gameplay.Quests with {Cleared=character.Gameplay.Quests.Cleared.Remove(missing)}}}).IsEmpty);
            Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.ParseFarmingResources(world,
                guide.Replace("[fatigue]\n8","[fatigue]\n1",StringComparison.Ordinal),dungeon,_=>Room,_=>true,id,184));
            Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.ParseFarmingResources(world,guide,dungeon,_=>Room,_=>true,id,183));
        }
        return Task.CompletedTask;
    }

    private static void OtherFarmingSpecialSource(LocalDungeonCatalog dungeons,LocalGhentSpecialRewardCatalog special,
        LocalGhentPremiumCardRewardCatalog premium)
    {
        Check.True(special.DailyLimits.Select(row=>(row.Dungeon,row.Limit)).SequenceEqual(new (uint,byte)[]
            {(100000002,6),(100000176,3),(100000177,3),(100000178,2),(100000179,2)}),
            "Actual prepared farming daily limits: "+JsonSerializer.Serialize(special.DailyLimits));
        var character=GhentCharacter();
        character=character with {Gameplay=character.Gameplay with {Progression=character.Gameplay.Progression with {GrowType=33},
            Quests=character.Gameplay.Quests with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(12143,1).Add(12185,1)}}};
        Guid owner=Guid.Parse("55555555-5555-5555-5555-555555555555");
        var account=new LocalAccountSnapshot("local",owner,1,LocalEntryPhase.TownReady,[character],character);
        var assets=new LocalAssetsSnapshot(owner,1,character.Id,character.Revision,[]);
        var evidence=new List<object>();
        foreach(uint id in new uint[]{100000176,100000178,100000179,100000180,100000181})
        {
            bool mine=id==100000176;byte first=mine?(byte)1:(byte)2;
            Check.Equal(mine?(byte)3:(byte)2,special.DailyLimit(id));
            var definitions=dungeons.PreparedDefinitions().Where(row=>row.Id==id).ToArray();
            Check.Equal(1,definitions.Length);
            Check.True(definitions[0].Rooms.Any(room=>room.X==definitions[0].BossX&&room.Y==definitions[0].BossY
                &&room.Monsters.Any(monster=>monster.Type==3&&!monster.Dummy)),"Farming boss placement: "+id);
            foreach(byte difficulty in new[]{first,(byte)(first+1)})
            {
                var selected=dungeons.GetForCharacter(184,id,character,0,[],difficulty)!;
                Check.True(selected is not null,$"Farming selection {id}/{difficulty}");Check.Equal((ushort)8,selected!.EntryFatigueCost);
                Check.Equal((ushort)0,selected.RoomFatigueCost);
                uint[] containers=mine?(difficulty==1?new uint[]{10313359,10313339,490015898}:new uint[]{10313364,10313350,490015899})
                    :id==100000178?(difficulty==2?new uint[]{10313360,10313340,10313369}:new uint[]{10313365,10313351,10313371})
                    :(difficulty==2?new uint[]{10313361,10313341,10313370}:new uint[]{10313366,10313352,10313372});
                uint[] weights=mine?(difficulty==1?new uint[]{89215,10785,30}:new uint[]{86815,13185,50})
                    :difficulty==2?new uint[]{929412,70000,588}:new uint[]{909265,90000,735};
                Check.True(special.Weights(difficulty,id).SequenceEqual(containers.Zip(weights)),
                    $"Farming special weights {id}/{difficulty}");
                for(uint seed=0;seed<128;seed++)
                {
                    var run=new LocalDungeonState(owner,1,character.Id,LocalDungeonPhase.Ready,184,[id],selected,seed)
                        {RunId=owner,RewardLevel=100,DungeonCleared=true,Room=selected.Start};
                    var plan=special.Plan(account,assets,run,DateTimeOffset.Parse("2026-10-17T13:00:00Z"))!;
                    Check.Equal(id,plan.DungeonId);Check.Equal((byte)1,plan.Ordinal);
                    Check.True(containers.Contains(plan.Container),"Farming special container "+plan.Container);LocalDungeonSpecialRewardRules.Validate(plan);
                    Check.Equal(JsonSerializer.Serialize(plan),JsonSerializer.Serialize(special.Plan(account,assets,run,DateTimeOffset.Parse("2026-10-17T13:00:00Z"))));
                    var proposed=LocalAssetMutations.PlanChange(account,assets,[],LocalDungeonSpecialRewardRules.Grants(plan),new());
                    Check.Equal(plan.Items.Length,LocalItemRules.All(proposed).Length);
                    // New UIDs are allocated by the prepared SQL write, not this
                    // resource-only planning phase. The actual settlement case
                    // below verifies nonempty UIDs and cold-read persistence.
                    Check.True(LocalItemRules.All(proposed).All(item=>item.InstanceId==Guid.Empty),"Resource planning prematurely assigned a durable UID");
                    foreach(var gear in plan.Items.Where(row=>row.Template.Kind!=LocalItemKind.Stackable))
                    {Check.Equal(1U,gear.Count);Check.Equal(gear.Template.MaximumDurability,gear.Attributes.Durability);}
                }
                evidence.Add(new {Id=id,Difficulty=difficulty,Limit=special.DailyLimit(id),Weights=special.Weights(difficulty,id),
                    Rooms=selected.Rooms.Length,Actors=selected.Rooms.Sum(room=>room.Monsters.Length),selected.ResourceHash,ClientUI="NOT_OBSERVED"});
            }
            if(!mine)
            {
                var paid=premium.WeightsFor(id);Check.Equal(16,paid.Length);Check.Equal(11,paid.Select(row=>row.Id).Distinct().Count());
                Check.Equal(100000L,paid.Sum(row=>(long)row.Weight));
                Check.True(Enumerable.Range(10313442,8).All(recipe=>paid.Any(row=>row.Id==(uint)recipe)));
            }
        }
        File.WriteAllText(Path.Combine(Program.Work,"los-chest-farming-resource-evidence.json"),
            JsonSerializer.Serialize(evidence,new JsonSerializerOptions{WriteIndented=true}));
    }
}
