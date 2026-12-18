using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;
internal static partial class DungeonDropResourceTests
{
    internal static LocalDungeonDropCatalog RestrictionCatalog(LocalDungeonDefinition definition,string restrictions,bool extra=false)
    {
        uint code=definition.Start.Monsters[0].Code;
        // NativeGround deliberately selects rarity1 in its equipment profile.
        var candidate=Candidate(120,Equipment.Replace("\r\n","\n").Replace("[rarity]\n0","[rarity]\n1"));
        var local=LocalMonsterTemplateDropCatalog.Parse([(code,"[item]\n120 10000\n[/item]\n"+restrictions)],[candidate.Template!]);
        var independent=LocalIndependentDropCatalog.Parse($"[independent drop]\n0 {code} 0 1000000 1000000 1000000 1000000 1000000 1 1 1 1 1 0 0 -1 1\n[list]\n120 1\n[/list]\n[/independent drop]",[candidate.Template!]);
        var card=new LocalItemTemplate(10154434,LocalItemKind.Stackable,65,120,ushort.MaxValue,99,0,1,ushort.MaxValue,new('A',64))
            {MonsterCard=true,WeaponQualification=LocalWeaponQualification.None};
        var cards=LocalIndependentCardDropCatalog.Parse($"[independent drop]\n0 {code} 10154434 1000000 1000000 1000000 1000000 1000000 1 1 1 1 1 0 0 -1 3\n[/independent drop]",[card]);
        string secondaryTable=NativeGround.Replace("\r\n","\n").Replace("[item drop ref table]\n5 0 3",
            "[item drop ref table]\n1 0 0 2 0 0 3 0 0 4 0 0 5 0 3");
        return LocalDungeonDropCatalog.Parse(Common,NativeGround,[candidate],[definition],monsterTemplates:local,independentDrops:independent,
            independentCards:cards,secondary:extra?LocalDungeonSecondaryDropSource.Parse([("etc/itemdropinfo_monseter_extra.etc",secondaryTable,DefinitionHash)]):null,
            luck:LocalDungeonLuckParameters.Parse(LuckSource,DefinitionHash));
    }
    private static Task ResourceDropRestrictions()
    {
        var room=new LocalDungeonRoom(0,0,100,[new(101,5,0)]);
        var definition=new LocalDungeonDefinition(3,1,0,0,0,room){Rooms=[room],ResourceHash=DefinitionHash};
        var character=new LocalCharacter(1,0,"Restriction",0,50,0,0,new(ImmutableDictionary<string,long>.Empty),0,0,0,0,0,0,DefinitionHash)
            {Gameplay=LocalGameplayProfile.Empty with {Progression=LocalProgressionState.Empty with {LuckPoints=100000}}};
        var masks=new Dictionary<string,byte>{{"",0},{"`gold`",1},{"`exp`",2},{"`item`",4},{"`gold` `item`",5},{"`gold` `exp` `item`",7}};
        foreach(bool extra in new[]{false,true})foreach(var (text,mask) in masks)
        {
            string source=text.Length==0?"":"[drop restriction]\n"+text+"\n";
            var parsed=LocalMonsterTemplateDropCatalog.Parse([(101U,source)],[]);Check.Equal(mask,parsed.RestrictionMask(101));
            var catalog=RestrictionCatalog(definition,source,extra);
            for(uint seed=0;seed<16;seed++)
            {
                var run=Run(definition,seed);var plan=catalog.Plan(run,402,room.Monsters[0],character);
                Check.Equal((mask&1)==0,plan.Rewards.Any(row=>row.IsGold));
                Check.Equal((mask&4)==0?4:0,plan.Rewards.Count(row=>!row.IsGold));
                Check.Equal((mask&4)!=0,((ILocalDungeonItemDropRestrictionCatalog)catalog).RestrictsItems(room.Monsters[0]));
                if((mask&4)!=0)Check.True(plan.Luck is null,"Suppressed item channels cannot consume luck");
                Check.True(plan.Rewards.SequenceEqual(catalog.Roll(run,402,room.Monsters[0])));
            }
            Check.True(!catalog.RestrictsItems(room.Monsters[0] with {AiScriptIndex=0}),"MON restrictions cannot govern a same-numbered AIC");
        }
        string repeated="[drop restriction]\n`gold`\n[/drop restriction]\n[drop restriction]\n`item` `unknown` `item`\n";
        var cumulative=LocalMonsterTemplateDropCatalog.Parse([(101U,repeated)],[]);Check.Equal((byte)5,cumulative.RestrictionMask(101));
        var caseSensitive=LocalMonsterTemplateDropCatalog.Parse([(101U,"[drop restriction]\n`Item` `not item` `unknown`\n")],[]);
        Check.Equal((byte)0,caseSensitive.RestrictionMask(101));
        Check.Throws<InvalidDataException>(()=>LocalMonsterTemplateDropCatalog.Parse([(101U,"[drop restriction]\n4\n")],[]));
        Check.True(RestrictionCatalog(definition,"").Hash!=RestrictionCatalog(definition,"[drop restriction]\n`gold`\n").Hash);
        return Task.CompletedTask;
    }
}
