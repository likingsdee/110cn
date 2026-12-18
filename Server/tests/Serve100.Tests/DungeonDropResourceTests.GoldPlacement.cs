using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;
internal static partial class DungeonDropResourceTests
{
    private static Task SoloGoldRatePlacement()
    {
        foreach(bool objects in new[]{false,true})
        foreach(var (basis,difficulty,party,type,threshold) in new (uint,decimal,decimal,decimal,uint)[]{
            (500,1.5m,.5m,4,1500),(8000,2,.25m,1,4000),(8000,2,.25m,4,10000),
            (10000,.25m,1,1,2500),(10000,0,1,1,0),(10000,1,0,1,0),(10000,1,1,0,0)})
        {
            string ground=NativeGoldGround.Replace("1 5 10000 0 0 0 0",$"1 5 {basis} 0 0 0 0",StringComparison.Ordinal)
                .Replace("[dungeon difficulty drop bonusrate]\n1 2 3 4 5 ","[dungeon difficulty drop bonusrate]\n"+string.Join(' ',Enumerable.Repeat(difficulty.ToString(CultureInfo.InvariantCulture),5))+" ",StringComparison.Ordinal)
                .Replace("[party member drop bonusrate]\n1 2 3 4 ","[party member drop bonusrate]\n"+string.Join(' ',Enumerable.Repeat(party.ToString(CultureInfo.InvariantCulture),4))+" ",StringComparison.Ordinal)
                .Replace("[monster type drop bonusrate]\n1 2 3 4 ","[monster type drop bonusrate]\n"+string.Join(' ',Enumerable.Repeat(type.ToString(CultureInfo.InvariantCulture),4))+" ",StringComparison.Ordinal);
            var definition=Definition(type:0);var room=definition.Start with {PassiveObjectCodes=[500]};definition=definition with {Start=room,Rooms=[room]};
            var secondary=objects?LocalDungeonSecondaryDropSource.Parse([("etc/itemdropinfo_object.etc",ground.Replace("5 0 3","1 0 0 2 0 0 3 0 0 4 0 0 5 0 3",StringComparison.Ordinal),DefinitionHash)]):null;
            var catalog=LocalDungeonDropCatalog.Parse("[gold drop ref table]\n5 203 1\n",ground,[Candidate()],[definition],secondary:secondary);
            string hash=objects?secondary!.Sources.Single().Hash:catalog.Hash;
            int hits=0;
            for(uint seed=0;seed<512;seed++)
            {
                var run=Run(definition,seed) with {RewardLevel=5};var oracle=run;
                if(objects)oracle=run with {Definition=definition with {Start=room with {Monsters=[new(500,5,0,BlocksRoom:false)]}}};
                ushort actor=objects?(ushort)500:(ushort)402;
                bool expected=ReferenceDraw(oracle,hash,0,10000,actor)<threshold;
                var rewards=objects?catalog.RollObject(run,room,500):catalog.Roll(run,402,room.Monsters[0]);
                Check.Equal(expected?1:0,rewards.Length);
                if(!expected)continue;
                hits++;uint[] amounts=[201U,203U,205U];
                Check.Equal(amounts[(int)ReferenceDraw(oracle,hash,1,3,actor)],rewards.Single().Gold);
                Check.True(rewards.SequenceEqual(objects?catalog.RollObject(run,room,500):catalog.Roll(run,402,room.Monsters[0])));
                if(!objects&&seed<32)Check.Equal(rewards.Single().Gold,LocalDungeonDropRules.Freeze(run,room,402,1,rewards).Single().Reward.Gold);
            }
            if(threshold==0)Check.Equal(0,hits);else Check.True(hits>0);
        }
        return Task.CompletedTask;
    }
    private static Task ZeroGoldControlArtifacts()
    {
        string script=Equipment.Replace("[minimum level]\n1\n","",StringComparison.Ordinal)
            .Replace("`[weapon]` 18","`[artifact red]` 15",StringComparison.Ordinal).Replace("[rarity]\n0","[rarity]\n2",StringComparison.Ordinal);
        var artifact=Candidate(63503,script);Check.True(artifact.Artifact is not null);
        string rare="0 0 1000000 1000000 1000001 1000002 1000003 1000004\n";
        string ground=Regex.Replace(NativeGround,@"(?s)(\[basis of rarity dicision\]\n).*?(?=\[party member)",m=>m.Groups[1].Value+string.Concat(Enumerable.Repeat(rare,4)))
            .Replace("1 5 10000 10000 10000 10000 0","1 5 10000 0 0 0 10000",StringComparison.Ordinal)
            .Replace("5 0 3","1 0 0 2 0 0 3 0 0 4 0 0 5 0 3",StringComparison.Ordinal);
        foreach(bool objects in new[]{false,true})foreach(int rate in new[]{0,500,1000})
        {
            string control=$"[control of gold drop amount rate]\n1 2 4 6 8 1 1 1 1 1\n[control of gold drop amount rate per level]\n5 {rate}\n[control of equipment drop prob]\n1 2 4 6 8 1 1 1 1 1\n[control of equipment drop prob per level range]\n0 1000 1000 1000 1000 1000 1000\n[control of durability decrease rate]\n1 2 4 6 8 1 1 1 1 1\n";
            var sources=new List<(string,string,string)>{("etc/itemdropinfo_control.etc",control,DefinitionHash)};
            if(objects)sources.Add(("etc/itemdropinfo_object.etc",ground,DefinitionHash));
            var definition=Definition();var room=definition.Start with {PassiveObjectCodes=[500]};definition=definition with {Start=room,Rooms=[room]};
            var catalog=LocalDungeonDropCatalog.Parse(FixedGoldCommon,ground,[artifact],[definition],secondary:LocalDungeonSecondaryDropSource.Parse(sources));
            for(uint seed=0;seed<32;seed++)
            {
                var run=Run(definition,seed) with {RewardLevel=5};
                var rewards=objects?catalog.RollObject(run,room,500):catalog.Roll(run,402,room.Monsters[0]);
                Check.Equal(1,rewards.Count(r=>r.Artifact is not null));Check.Equal(1,rewards.Count(r=>r.IsGold));
                Check.Equal(100L,rewards.Where(r=>r.IsGold).Sum(r=>(long)r.Gold));
                Check.Equal(artifact.Artifact!,rewards.Single(r=>r.Artifact is not null).Artifact!);
                foreach(var reward in rewards)LocalDungeonDropRules.ValidateReward(reward);
            }
        }
        return Task.CompletedTask;
    }
}
