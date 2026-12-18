using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCatalog
{
    internal static ImmutableArray<LocalDungeonDefinition> BuildAbaddon(string world,string parameters,Func<uint,string> readDungeon,
        Func<uint,string> readMap,Func<uint,bool> knownMonster,string? rewardSource=null,Func<uint,LocalItemTemplate?>? item=null)
    {
        var groups=Numbers(Block(parameters,"dungeon group"));
        if(!groups.SequenceEqual(new long[]{100000157,0,100000158,0,100000159,1,100000160,1,100000161,1})
            ||Scalar(parameters,"revive time",-1)!=3500||Scalar(parameters,"limit time max",-1)!=60000)
            throw new InvalidDataException("Abaddon prison grouping or lifecycle resource changed");
        var selector=ParseSkySelector(world);var result=ImmutableArray.CreateBuilder<LocalDungeonDefinition>(5);
        foreach(uint id in LocalAbaddonRules.Ids)
        {
            var row=selector.SingleOrDefault(row=>row.Dungeon==id);
            if(row is null||row.Quest!=6071||row.InProgress)
                throw new InvalidDataException("Abaddon selector lost its episode qualification");
            string text=readDungeon(id);bool first=LocalAbaddonRules.First(id);
            var definition=ParseDefinition(id,text,readMap,knownMonster,mainline:true)
                ??throw new InvalidDataException("Abaddon prison maze is absent");
            if(definition.MinimumLevel!=(first?95:96)||Scalar(text,"limit party count",-1)!=1
                ||!Match(text,@"^\[abaddon for the imprisoned\]").Success||!definition.DisableDrops||!definition.DisableClearReward
                ||!Match(text,@"^\[disable exp\]").Success||Scalar(Block(text,"dungeon clear result"),"reward card",-1)!=0
                ||Scalar(Block(text,"dungeon clear result"),"result board",-1)!=1
                ||(first?!Match(text,@"^\[no fatigue\]").Success:Scalar(text,"use fatigue only first enter",-1)!=10)
                ||definition.Rooms.Length!=(first?11:id==100000161?9:14)||!definition.QuestConnections.IsEmpty
                ||!definition.Rooms.Single(room=>room.X==definition.BossX&&room.Y==definition.BossY).Monsters.Any(monster=>monster.Type==3)
                ||definition.Rooms.SelectMany(room=>room.Monsters).Any(monster=>monster.AiScriptIndex is not null))
                throw new InvalidDataException("Abaddon prison lacks its complete solo no-drop resource");
            var warps=ImmutableArray<LocalDungeonWarp>.Empty;
            if(id==100000160)
            {
                string warp=Block(text,"warp map condition");
                if(!Numbers(Section(warp,"source grid pos")).SequenceEqual(new long[]{2,0})
                    ||!Numbers(Section(warp,"dest grid pos")).SequenceEqual(new long[]{10,1}))
                    throw new InvalidDataException("Abaddon fourth prison warp changed");
                warps=[new(2,0,10,1)];
            }
            ImmutableArray<byte> difficulties=id switch {100000158 or 100000160=>[0,1],100000161=>[0,2],_=>[0]};
            LocalAbaddonFixedReward? fixedReward=null;
            if(!first&&rewardSource is not null)
            {
                string name=$"abaddon_special_{id-100000146}";
                var tables=Matches(rewardSource,@"^\[table\]\s*`"+name+@"`\s+`card 1`\s+(\d+)\s+10000\s+(\d+)\s*\[/table\]").ToArray();
                if(tables.Length!=1)throw new InvalidDataException("Abaddon fixed reward must have exactly one unconditional 10000 row");
                uint code=checked((uint)Number(tables[0].Groups[1].Value)),count=checked((uint)Number(tables[0].Groups[2].Value));
                var template=item?.Invoke(code)??throw new InvalidDataException("Abaddon fixed material template is unavailable");
                fixedReward=new(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rewardSource))),template,count);
                _=LocalAbaddonRules.Grants(fixedReward);
            }
            var mailRewards=rewardSource is null?ImmutableArray<LocalAbaddonMailReward>.Empty:AbaddonMailRewards(parameters,rewardSource,definition,item!);
            string frozenSource=LocalAbaddonRules.Policy+world+parameters+definition.ResourceHash+rewardSource+fixedReward?.Template.ResourceHash
                +string.Join('|',mailRewards.Select(row=>row.Reward.Template.ResourceHash));
            var bound=definition with {Abaddon=true,AbaddonReward=fixedReward,Warps=warps,DisableExperience=true,UsesOrdinaryRewards=false,
                AbaddonMechanics=AbaddonMechanics(parameters,text,definition),
                AbaddonMailRewards=mailRewards,
                UsesOrdinaryMonsterDrops=false,EntryFatigueCost=first?(ushort)0:(ushort)10,RoomFatigueCost=0,SelectableDifficulties=difficulties,
                ResourceHash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(frozenSource)))};
            LocalMainlineDungeonCatalog.RequireReachable(bound);result.Add(bound);
        }
        return result.MoveToImmutable();
    }
    internal static LocalDungeonCatalog ParseAbaddonResources(string world,string parameters,Func<uint,string> readDungeon,
        Func<uint,string> readMap,Func<uint,bool> knownMonster,string? rewardSource=null,Func<uint,LocalItemTemplate?>? item=null)=>new(null!)
        {_snapshot=new(ImmutableDictionary<uint,ImmutableArray<LocalDungeonDefinition>>.Empty,ImmutableDictionary<ushort,SkyBranch>.Empty)
            {Abaddon=BuildAbaddon(world,parameters,readDungeon,readMap,knownMonster,rewardSource,item)}};
}
