using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class WisdomTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("110CN Wisdom gate350 binds only the cleared12177 selector row",Client110WisdomGateBinding);
        yield return("110CN Wisdom gate350 preflight missing stones funding admission and replay",()=>AdmissionFeedbackTcp(false,LocalWisdomRules.Client110Gate));
        yield return("110CN Wisdom gate350 potion charge commits once with entry and replay",()=>WisdomBuffEntry(LocalWisdomRules.Client110Gate));
        yield return("Wisdom checkpoint capture preserves unchanged facts and discards stale ordinary state",CheckpointCapture);
        yield return("Wisdom admitted ordinary dead spawn native statistics replay preserves first reward and receipt",OrdinaryDeathStatistics);
        yield return("Wisdom party shares room barrier and ordered pillar clearance while keeping each member's loot",PartyPillar);
        yield return("Wisdom party sends one native entry rejection to the requester and notifies the unfunded member",PartyAdmissionFeedback);
        yield return("Wisdom explicit reference intervals and attached native spawn bytes preserve ordinary grammar",Intervals);
        yield return("Wisdom current mutually exclusive thirty percent epic one percent mythic boundaries preserve independent dungeon policies",CurrentPolicyBoundaries);
        yield return("Wisdom historical half mythic admission retains frozen rewards across the new probability policy",HistoricalFrozenPlans);
        yield return("Wisdom boss preserves a separately proven world material suffix without weakening pillar rewards",WorldMaterialSuffix);
        yield return("Wisdom native entry TCP missing stones notice funding admission and replay",AdmissionFeedbackTcp);
        yield return("Wisdom buff solo entry consumes one charge with ticket transaction and replay",WisdomBuffEntry);
        yield return("Wisdom limited guide stones TCP preflight funding admission and replay",()=>AdmissionFeedbackTcp(true));
        yield return("Wisdom cleared TCP no-card result progresses once and all exit choices return",FinishFeedbackTcp);
    }
    private static Task Client110WisdomGateBinding()
    {
        const string world="[dungeon]\n100003305 [is clear quest] 21237 100000197 [in progress] 12176 100000151 [is clear quest] 12177\n[/dungeon]\n";
        Check.True(LocalDungeonCatalog.Client110WisdomSelector(world));
        foreach(string denied in new[]{world.Replace("[is clear quest] 12177","[in progress] 12177",StringComparison.Ordinal),
            world.Replace("12177","12176",StringComparison.Ordinal),world.Replace("100000151","100000152",StringComparison.Ordinal),
            world.Replace("[/dungeon]","100000151 [is clear quest] 12177\n[/dungeon]",StringComparison.Ordinal)})
            Check.True(!LocalDungeonCatalog.Client110WisdomSelector(denied));
        return Task.CompletedTask;
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Actual Wisdom thirty percent epic one percent mythic and material-only outcomes",Boosted);
        yield return("Actual Wisdom prepares all native maps phases product epic mythology pools and fixed outcomes",Actual);
        yield return("Wisdom v2 pillar native TCP emits fifteen drops from final marker and preserves pickup replay",()=>NativeEntryOptionsTcp(false,true));
    }
    private static Task Boosted()
    {
        using var config=Serve100.Host.EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var items=new LocalPvfItemTemplates(provider);
        var catalog=new LocalWisdomEquipmentCatalog(provider,items,new LocalOculusBossEquipmentCatalog(provider,items));
        catalog.Prepare();
        foreach(uint draw in new uint[]{0,9999,10000,309999,310000,999999})
        {
            int calls=0;var plan=catalog.Plan(17,bound=>calls++==0?draw:bound-1);
            LocalWisdomRules.Validate(plan);
            Check.Equal("Wisdom/epic30-mythic1/v3",plan.Policy);
            Check.True(plan.PillarRewards,"New Wisdom plans must release equipment from the final pillar");
            var boss=LocalWisdomRules.PhaseRewards(plan,1,3);
            Check.True(boss.All(row=>row.Template?.Kind==LocalItemKind.Stackable));
            Check.True(boss.All(row=>row.Template?.TemplateId is not (LocalWisdomRules.Fragment or LocalWisdomRules.Ticket)));
            var pillar=LocalWisdomRules.PhaseRewards(plan,1,8);
            var rewards=pillar.Where(r=>r.Template?.Kind is LocalItemKind.Weapon or LocalItemKind.Equipment).ToArray();
            Check.Equal(draw is >=10000 and <310000?1:0,rewards.Count(r=>r.Mythology is null));
            Check.Equal(draw<10000?1:0,rewards.Count(r=>r.Mythology is not null));
            Check.Equal(draw<310000?1:0,rewards.Length);
            Check.Equal(10,pillar.Count(r=>r.Template?.TemplateId==LocalWisdomRules.Fragment));
            Check.Equal(2,pillar.Count(r=>r.Template?.TemplateId==LocalWisdomRules.Ticket));
            Check.True(pillar.Where(r=>r.Template?.Kind==LocalItemKind.Stackable).All(r=>r.StackCount==1));
            Check.Equal(rewards.Length,pillar.Count(r=>r.Template?.Kind is LocalItemKind.Weapon or LocalItemKind.Equipment));
            Check.True(pillar.Length<=LocalDungeonDropRules.MaximumDropsPerDeath);
            Check.True(LocalWisdomRules.PhaseRewards(plan with {PillarRewards=false},1,8).IsEmpty);
            Check.True(plan.ExtraEpic is null);
            Check.Throws<InvalidDataException>(()=>LocalWisdomRules.Validate(plan with {ExtraEpic=PolicyReward(CurrentEquipmentPolicy,10000,2,true).Reward}));
            if(draw>=310000)Check.Equal(5,calls); // Outcome and four material rolls; no equipment pool draws.
        }
        Check.True(LocalWisdomRules.Same(catalog.Plan(77),catalog.Plan(77)));
        bool personalEquipment=false;
        for(uint seed=0;seed<64;seed++)
        {
            var solo=catalog.Plan(seed);
            var first=catalog.PlanForMember(seed,51);
            var second=catalog.PlanForMember(seed,52);
            Check.Equal(solo.Outcome,first.Outcome);
            Check.Equal(first.Outcome,second.Outcome);
            Check.True(LocalWisdomRules.Same(first,catalog.PlanForMember(seed,51)));
            if(first.Reward is {} left&&second.Reward is {} right&&left.QualitySeed!=right.QualitySeed)
                personalEquipment=true;
        }
        Check.True(personalEquipment,"Party equipment must use the recipient's roll");
        var maximum=catalog.Plan(17,_=>0);
        Check.Equal(14,LocalWisdomRules.PhaseRewards(maximum,1,8).Length);
        foreach(uint draw in new uint[]{0,9999,10000,309999,310000,609999,610000,999999})
        {
            int calls=0;var plan=catalog.Plan(17,bound=>calls++==0?draw:bound-1,potionBoost:true);
            LocalWisdomRules.Validate(plan);Check.Equal(LocalWisdomRules.PotionPolicy,plan.Policy);
            Check.Equal(LocalWisdomRules.PotionPool(draw),plan.Pool);
        }
        return Task.CompletedTask;
    }
    private static Task Intervals()
    {
        foreach(var (draw,pool) in new (uint,byte)[]{(0,3),(599,3),(600,2),(100599,2),(100600,1),(101599,1),(101600,0),(999999,0)})
            Check.Equal(pool,LocalWisdomRules.Pool(draw));
        Check.Throws<InvalidDataException>(()=>LocalWisdomRules.Pool(1000000));
        var run=new LocalDungeonWireRun(100000151,0,1,0,1,0,100000222,7,[new(109010633,135,3){HellPhase=3}],402);
        byte[] start=LocalDungeonPackets.Start(run);
        // Patched wire spawn at19: phase3, source0, actor402, monster109010633,
        // level135, native category0, no override, attached1, team100, presence0.
        Check.Bytes(Convert.FromHexString("0300000000009201C95E7F06870000016400000000"),start.AsSpan(19,21).ToArray());
        var expected=new byte[36];Convert.FromHexString("97E1F5050000000001000100060000000C000000FFFFFFFF").CopyTo(expected,0);
        Check.Bytes(expected,LocalDungeonPackets.Info(run with {Wisdom=true,HellType=6}));
        var entry=new EnterDungeonRequest(100000151,1,0,0,1,ushort.MaxValue,0,0,0,0,null);
        Check.True(LocalDungeonPackets.SupportedOptions(entry));
        Check.True(!LocalDungeonPackets.SupportedOptions(entry with {Dungeon=3}));
        Check.True(!LocalDungeonPackets.SupportedOptions(entry with {Field8=2}));
        foreach(byte presentation in new byte[]{3,6})
        {
            var retry=entry with {Field8=presentation};
            foreach(var invalid in new[]{retry with {Dungeon=100002511},retry with {Dungeon=100002512},retry with {Dungeon=3},
                retry with {Field7=1},retry with {Difficulty=2},retry with {Field5=1},retry with {Flag=1}})
                Check.True(!LocalDungeonPackets.SupportedOptions(invalid));
        }
        foreach(byte difficulty in new byte[]{0,1})
        {
            var native=RequestParser.Enter(Convert.FromHexString(difficulty==0?"97E1F5050000000100FFFF00000000000000000000":"97E1F5050100000100FFFF00000000000000000000"));
            Check.True(LocalDungeonPackets.SupportedOptions(native));
            foreach(var invalid in new[]{native with {Dungeon=3},native with {Difficulty=2},native with {Field5=1},
                native with {Field7=2},native with {Field8=1},native with {Field9=1},native with {Field11=1},
                native with {Field15=1},native with {Flag=1},native with {NativeExtension=1}})
                Check.True(!LocalDungeonPackets.SupportedOptions(invalid));
        }
        return Task.CompletedTask;
    }
    private static Task Actual()
    {
        using var provider=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var items=new LocalPvfItemTemplates(provider);var shared=new LocalOculusBossEquipmentCatalog(provider,items);
        var equipment=new LocalWisdomEquipmentCatalog(provider,items,shared);Check.Equal(241,equipment.Prepare());
        var catalog=new LocalDungeonCatalog(provider,wisdomEquipment:equipment);
        var composed=catalog.PreparedDefinitions();
        Check.Equal(32,composed.Count(definition=>definition.Id==LocalWisdomRules.Dungeon));
        Check.True(composed.Where(definition=>definition.Id==LocalWisdomRules.Dungeon).All(definition=>definition.WisdomMaterials.Length==3));
        Check.True(new LocalDungeonPaidCardRewardCatalog(provider,items).Prepare(composed)>0);
        var maps=provider.ReadIndex("map",1048576);var mobs=provider.ReadIndex("monster",1048576);
        var definitions=LocalDungeonCatalog.BuildWisdom(provider.ReadText("worldmap/airship_public.wdm",1048576),
            provider.ReadText("dungeon/kcontents3/hell/hell.dgn",1048576),provider.ReadText("etc/hellparty.etc",1048576),
            id=>provider.ReadDungeonMapText(maps.Entries[id],1048576),id=>mobs.Entries.ContainsKey(id),equipment.Hash,provider.ReadText("etc/freepassitem.etc",1048576));
        var commerce=new LocalCommerceCatalog(provider);commerce.Prepare();
        var merchantBuyer=new LocalCharacter(1,0,"资源核对",0,100,1,1,new(ImmutableDictionary<string,long>.Empty),38,1,0,0,0,0,equipment.Hash);
        Check.Equal(32,definitions.Length);Check.Equal(4,definitions.Select(d=>d.Rooms.Single(r=>r.X==1).MapId).Distinct().Count());
        foreach(var definition in definitions)
        {
            var boss=definition.Rooms.Single(room=>room.X==definition.BossX&&room.Y==definition.BossY);
            Check.True(!boss.NpcTemplates.Contains(1000U));
            commerce.RequireDungeonShop(merchantBuyer,definition,boss,1000,1000);
            Check.Throws<InvalidDataException>(()=>commerce.RequireDungeonShop(merchantBuyer,definition,boss,1000,1001));
            Check.Throws<InvalidDataException>(()=>commerce.RequireDungeonShop(merchantBuyer,definition,definition.Start,1000,1000));
            Check.Equal((uint)18,definition.EntryTicketCount);Check.True(definition.DisableClearReward);
            Check.Equal(1,definition.WisdomPasses.Count(pass=>pass.Item==490014522));
            Check.Equal((ushort)8,definition.EntryFatigueCost);Check.Equal((ushort)0,definition.RoomFatigueCost);
            var actors=definition.Rooms.Single(room=>room.X==1).Monsters;
            Check.Equal(7,actors.Count(m=>m.HellPhase!=0));Check.Equal(1,actors.Count(m=>m.Type==3));
            Check.True(actors.Any(m=>m.HellPhase==8&&m.Code==109010702));
        }
        foreach(var (draw,pool) in new (uint,byte)[]{(0,3),(9999,3),(10000,2),(309999,2),(310000,0),(999999,0)})
        {
            int calls=0;var plan=equipment.Plan(17,bound=>calls++==0?draw:bound-1);
            Check.Equal(pool,plan.Pool);LocalWisdomRules.Validate(plan);
            Check.Equal((uint)7,plan.NormalMaterials.Single(item=>item.Template!.TemplateId==10313459).StackCount);
            Check.Equal((uint)10,plan.AdventureMaterials.Single(item=>item.Template!.TemplateId==10313459).StackCount);
            Check.Equal((uint)2,plan.AdventureMaterials.Single(item=>item.Template!.TemplateId==10312874).StackCount);
            Check.Equal((uint)1,plan.NormalMaterials.Single(item=>item.Template!.TemplateId==490020105).StackCount);
            Check.Equal((byte?)4,plan.NormalMaterials.Single(item=>item.Template!.TemplateId==490020105).Template!.WeeklyDeletionDay);
            if(plan.Reward is {} reward)Check.True(LocalItemRules.SupportedNew(new(Guid.Empty,reward.Template!,1,0,9,
                new(reward.QualitySeed,reward.Durability){Mythology=reward.Mythology},
                reward.Mythology is null?new byte[119].ToImmutableArray():LocalMythologyRules.Raw(reward.Mythology),[])));
        }
        Check.True(LocalWisdomRules.Same(equipment.Plan(77),equipment.Plan(77)));
        var materials=new LocalAwakeningMaterialDropCatalog(provider,items);materials.Prepare(definitions);
        var drops=new LocalDungeonDropCatalog(provider,items,equipment);drops.Prepare(definitions);
        var entrant=new LocalCharacter(51,0,"Wisdom",0,96,1,0,new(ImmutableDictionary<string,long>.Empty),0,0,0,0,0,0,new('A',64));
        entrant=entrant with {Gameplay=entrant.Gameplay with {Initialized=true,Quests=entrant.Gameplay.Quests with
            {Cleared=entrant.Gameplay.Quests.Cleared.SetItem(12177,1)}}};
        const uint partySeed=19;
        var other=entrant with {Id=52,Level=100};
        foreach(byte difficulty in new byte[]{0,1})
        {
            var first=catalog.GetPartyWisdomForCharacter(LocalWisdomRules.Gate,entrant,difficulty,partySeed)!;
            var second=catalog.GetPartyWisdomForCharacter(LocalWisdomRules.Gate,other,difficulty,partySeed)!;
            Check.True(first is not null&&second is not null,"Initialized eligible party members must receive the actual Wisdom dungeon");
            Check.Equal((byte)4,first!.MaximumPartyMembers);
            Check.Equal(first.ResourceVariant,second!.ResourceVariant);
            Check.Equal(first.ResourceHash,second.ResourceHash);
            foreach(var (definition,player) in new[]{(first,entrant),(second,other)})
            {
                var room=definition.Rooms.Single(r=>r.X==1);
                var memberRun=new LocalDungeonState(Guid.NewGuid(),1,player.Id,LocalDungeonPhase.Ready,LocalWisdomRules.Gate,[definition.Id],definition)
                {
                    SharedPartyGeneration=Guid.NewGuid(),PartyMemberCount=2,PartyCombatMembers=[51,52],PartyCombatSlots=[0,1],
                    RunId=Guid.NewGuid(),Room=room,Seed=partySeed,RewardLevel=player.Level
                };
                foreach(var phase in new ushort[]{3,8})
                {
                    var (monster,index)=room.Monsters.Select((m,i)=>(m,i)).Single(row=>row.m.HellPhase==phase);
                    var rows=drops.Roll(memberRun,checked((ushort)(LocalDungeonNavigation.ActorBase(memberRun)+index)),monster);
                    Check.True(rows.SequenceEqual(LocalWisdomRules.PhaseRewards(equipment.PlanForMember(partySeed,player.Id),difficulty,phase)));
                }
            }
        }
        foreach(var definition in definitions)
        {
            uint seed=77;var reward=equipment.Plan(seed);
            if(definition.Rooms.SelectMany(room=>room.Monsters).Single(m=>m.HellPhase==3).Code!=(reward.Pool==3?109010633U:109010632U))continue;
            var actual=definition with {WisdomReward=reward};var room=actual.Rooms.Single(room=>room.X==1);
            var run=new LocalDungeonState(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,182,[LocalWisdomRules.Dungeon],actual)
                {RunId=Guid.NewGuid(),Room=room,Seed=seed,RewardLevel=100};
            int index=room.Monsters.Select((monster,index)=>(monster,index)).Single(row=>row.monster.HellPhase==3).index;
            var rolled=drops.Roll(run,checked((ushort)(LocalDungeonNavigation.ActorBase(run)+index)),room.Monsters[index]);
            Check.True(reward.PillarRewards);
            Check.True(rolled.SequenceEqual(LocalWisdomRules.PhaseRewards(reward,actual.Difficulty,3)));
            Check.True(rolled.All(row=>row.Template?.Kind==LocalItemKind.Stackable));
            int pillarIndex=room.Monsters.Select((monster,index)=>(monster,index)).Single(row=>row.monster.HellPhase==8).index;
            ushort pillarActor=checked((ushort)(LocalDungeonNavigation.ActorBase(run)+pillarIndex));
            var pillar=drops.Roll(run,pillarActor,room.Monsters[pillarIndex]);
            Check.True(pillar.SequenceEqual(LocalWisdomRules.PhaseRewards(reward,actual.Difficulty,8)));
            Check.Throws<InvalidDataException>(()=>drops.Roll(run with {Definition=actual with {DisableDrops=true}},pillarActor,room.Monsters[pillarIndex]));
            foreach(byte difficulty in new byte[]{0,1})
            {
                var admitted=run with {Definition=actual with {Difficulty=difficulty}};
                ushort actor=checked((ushort)(LocalDungeonNavigation.ActorBase(admitted)+index));
                Check.True(materials.Roll(admitted,actor,room.Monsters[index]).SequenceEqual(materials.Roll(admitted,actor,room.Monsters[index])));
            }
            Check.True(!LocalAwakeningMaterialDropRules.Eligible(run,room.Monsters.Single(monster=>monster.HellPhase==8)));
            if(reward.Reward is {} item)Check.Equal(1,pillar.Count(candidate=>candidate==item));
            if(reward.ExtraEpic is {} extra)Check.Equal(1,pillar.Count(candidate=>candidate==extra));
            Check.True(rolled.SequenceEqual(drops.Roll(run,checked((ushort)(LocalDungeonNavigation.ActorBase(run)+index)),room.Monsters[index])));
        }
        const uint potionSeed=77;
        var potionDungeon=catalog.GetWisdomForCharacter(LocalWisdomRules.Gate,entrant,0,potionSeed,true)!;
        Check.True(potionDungeon is not null,"Wisdom potion must prepare an admitted dungeon");
        var potionRoom=potionDungeon!.Rooms.Single(room=>room.X==1);
        var potionRun=new LocalDungeonState(Guid.NewGuid(),1,entrant.Id,LocalDungeonPhase.Ready,
            LocalWisdomRules.Gate,[LocalWisdomRules.Dungeon],potionDungeon)
            {RunId=Guid.NewGuid(),Room=potionRoom,Seed=potionSeed,RewardLevel=entrant.Level};
        Check.Equal(LocalWisdomRules.PotionPolicy,potionDungeon.WisdomReward!.Policy);
        foreach(ushort phase in new ushort[]{3,8})
        {
            var (monster,index)=potionRoom.Monsters.Select((monster,index)=>(monster,index)).Single(row=>row.monster.HellPhase==phase);
            ushort actor=checked((ushort)(LocalDungeonNavigation.ActorBase(potionRun)+index));
            Check.True(drops.Roll(potionRun,actor,monster).SequenceEqual(
                LocalWisdomRules.PhaseRewards(potionDungeon.WisdomReward,potionDungeon.Difficulty,phase)));
        }
        return Task.CompletedTask;
    }
}
