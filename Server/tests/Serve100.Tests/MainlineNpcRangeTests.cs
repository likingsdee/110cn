using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class MainlineNpcRangeTests
{
    private const string Hidden = "[hidden npc]\n2 100000091 100000374\n[/hidden npc]\n[npc visibility quest sequence]\n6356 5962 1\n[/npc visibility quest sequence]\n";
    private static readonly (ushort Id, int Npc, int Radius, ushort Town, ushort X, ushort Y, byte Level, ushort Prior)[] Rows =
        [(3224,15,100,39,838,156,30,3223),(3672,15,50,39,838,156,80,3671),(3281,39,250,43,821,799,40,3280)];

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("Mainline NPC range exact objectives retain level prerequisites and require frozen scene targets", Objectives);
        yield return ("Mainline NPC range visible resource and unique unconditional placement fail closed", ResourceBoundaries);
        yield return ("Mainline NPC range saved position owner requires current scene and inclusive native tolerance", Arrival);
        yield return ("Mainline hidden NPC resource statements and phase placement fail closed", HiddenResources);
        yield return ("Mainline hidden NPC arrival requires persisted show and current story window", HiddenArrival);
    }

    private static string Text(int npc, int radius, byte level, ushort prior) => QuestNpcRangeResourceTests.QuestText
        .Replace("13 350 250", $"{npc} {radius} {radius}", StringComparison.Ordinal)
        .Replace("17 10000", $"{level} 10000", StringComparison.Ordinal)
        .Replace("3161", prior.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    private static string Area(byte level, ushort prior) => $"[area]\n0 `synthetic/range.map`\n[permission]\n[need level]\n{level}\n[need quest]\n{prior}\n[/need quest]\n[/permission]\n[/area]\n";
    private static string Map(int npc, ushort x, ushort y) => $"[NPC]\n{npc} `[right]` {x} {y} 0\n[/NPC]\n";
    private static LocalTownRoutes Routes(ushort town,string area,string map) => LocalTownRoutes.ParseCatalog(
        new Dictionary<ushort,string>
        {
            [38]="[area]\n0 `synthetic/outdoor.map`\n[/area]\n[area]\n1 `synthetic/room.map`\n`[gate]` 450 234\n[/area]\n",
            [town]=area
        },new Dictionary<string,string>
        {
            ["map/synthetic/outdoor.map"]="",
            ["map/synthetic/room.map"]="[town movable area]\n858 103 30 300 38 0 433 311 0 0 -1 -1\n[/town movable area]\n",
            ["map/synthetic/range.map"]=map
        });
    private sealed class Catalog(LocalQuestDefinition quest) : ILocalQuestCatalog
    {
        public LocalQuestDefinition? Get(ushort id) => id == quest.Id ? quest
            : quest.Required.SelectMany(group=>group).Contains(id) ? quest with {Id=id} : null;
        public ImmutableArray<LocalQuestDefinition> All => [quest];
        public uint ExperienceReward(LocalQuestDefinition definition,byte level) => 0;
    }

    private static Task Objectives()
    {
        foreach (var row in Rows)
        {
            string text = Text(row.Npc, row.Radius, row.Level, row.Prior);
            var q = LocalQuestCatalog.Parse(row.Id, text);
            Check.True(q.Required.Single().SequenceEqual(new[] { row.Prior }));
            Check.Equal(row.Level, q.MinimumLevel);
            Check.True(!LocalQuestTownRange.SupportedNpcObjective(q));
            q = q with { NpcRangeTarget = new((uint)row.Npc, row.Town, 0, row.X, row.Y, "SCENE") };
            Check.True(LocalQuestTownRange.SupportedNpcObjective(q));
            var catalog = new Catalog(q);
            var c = TownRouteCatalogTests.Character(row.Level, row.Prior);
            c = c with { Gameplay = c.Gameplay with { Initialized = true } };
            Check.True(LocalQuestsRules.AcceptanceIssue(c,q,catalog) is null);
            Check.True(LocalQuestsRules.AcceptanceIssue(c with { Level = (byte)(row.Level-1) },q,catalog) is not null);
            Check.True(LocalQuestsRules.AcceptanceIssue(c with { Gameplay = c.Gameplay with { Quests = LocalQuestState.Empty } },q,catalog) is not null);
            Check.Throws<InvalidDataException>(() => LocalQuestCatalog.Parse(row.Id,Text(row.Npc,row.Radius+1,row.Level,row.Prior)));
            Check.Throws<InvalidDataException>(() => LocalQuestCatalog.Parse(row.Id,text.Replace("epic","normal",StringComparison.Ordinal)));
        }
        foreach (ushort id in new ushort[] { 6301,12313,3163 })
            Check.Throws<InvalidDataException>(() => LocalQuestCatalog.Parse(id,Text(100000374,2000,100,12301)));
        return Task.CompletedTask;
    }

    private static Task ResourceBoundaries()
    {
        foreach (var row in Rows)
        {
            string expectedHash = row.Npc == 15 ? MainlineNpcRangeResources.BoardHash : MainlineNpcRangeResources.MintaiHash;
            void Visibility(string hidden = Hidden, string npc = "[name]\n`npc`", string? hash = null) =>
                TownNpcPlacements.ValidateVisibility(hidden,npc,hash ?? expectedHash,(uint)row.Npc,expectedHash);
            Visibility();
            Check.Throws<InvalidDataException>(() => Visibility(Hidden.Replace("2 100000091",$"2 {row.Npc} 100000091",StringComparison.Ordinal)));
            Check.Throws<InvalidDataException>(() => Visibility(Hidden.Replace("6356 5962 1",$"6356 {row.Npc} 1",StringComparison.Ordinal)));
            Check.Throws<InvalidDataException>(() => Visibility(npc:"[upgrade]\n77\n[/upgrade]"));
            Check.Throws<InvalidDataException>(() => Visibility(hash:new string('0',64)));
            string area=Area(row.Level,row.Prior), map=Map(row.Npc,row.X,row.Y);
            LocalQuestNpcRangeTarget Freeze(string mapText,string townHash="TOWN",string mapHash="MAP") =>
                TownNpcPlacements.FreezeTarget(area,townHash,_=>(mapText,mapHash),(uint)row.Npc,row.Town,0);
            var target=Freeze(map);
            Check.Equal(row.X,target.X); Check.Equal(row.Y,target.Y); Check.Equal(row.Town,target.Town);
            Check.True(target.ResourceHash!=Freeze(map,townHash:"CHANGED").ResourceHash);
            Check.True(target.ResourceHash!=Freeze(map,mapHash:"CHANGED").ResourceHash);
            foreach(string invalid in new[]{"",map+map,"[condition]\n1\n"+map+"[/condition]",map.Replace("[/NPC]","",StringComparison.Ordinal)})
                Check.Throws<InvalidDataException>(()=>Freeze(invalid));
        }
        return Task.CompletedTask;
    }

    private static Task Arrival()
    {
        foreach(var row in Rows)
        {
            var q=LocalQuestCatalog.Parse(row.Id,Text(row.Npc,row.Radius,row.Level,row.Prior)) with
                {NpcRangeTarget=new((uint)row.Npc,row.Town,0,row.X,row.Y,"SCENE")};
            var routes=Routes(row.Town,Area(row.Level,row.Prior),Map(row.Npc,row.X,row.Y));
            var c=TownRouteCatalogTests.Character(row.Level,row.Prior) with {Town=row.Town,Area=0,X=row.X,Y=row.Y};
            c=c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with
                {Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(q.Id,new(q.Hash,[1],ImmutableHashSet<string>.Empty))}}};
            var boundary=c with {X=(ushort)(row.X+row.Radius+40)};
            Check.True(LocalQuestTownRange.InRange(boundary,q));
            Check.True(!LocalQuestTownRange.InRange(boundary with {X=(ushort)(boundary.X+1)},q));
            Check.True(!LocalQuestTownRange.InRange(boundary with {Area=1},q));
            Check.True(!LocalQuestTownRange.InRange(c,q with {NpcRangeTarget=null}));
            Check.True(ReferenceEquals(c,LocalQuestTownRange.Advance(c,c,[q])));
            Check.True(ReferenceEquals(c,LocalQuestTownRange.Advance(c,c,[q],Routes(row.Town,Area(row.Level,row.Prior),""))));
            var arrived=LocalQuestTownRange.Advance(c,boundary,[q],routes);
            Check.True(LocalQuestTownRange.HasArrival(arrived.Gameplay.Quests.Active[q.Id],q));
            Check.True(ReferenceEquals(arrived,LocalQuestTownRange.Advance(arrived,arrived,[q],routes)));
            Check.True(!LocalQuestTownRange.HasArrival(arrived.Gameplay.Quests.Active[q.Id],q with {Hash="NEW-RESOURCE"}));
        }
        return Task.CompletedTask;
    }

    // Called from the existing shared actual-resource fixture; no second PVF load.
    internal static void ActualResources(ILocalQuestCatalog quests, LocalTownRoutes routes)
    {
        foreach(var row in Rows)
        {
            var q=quests.Get(row.Id)!;
            Check.True(q.UnsupportedReason is null,q.UnsupportedReason ?? "Mainline NPC range must prepare");
            Check.True(LocalQuestTownRange.SupportedNpcObjective(q));
            Check.True(q.Required.Single().SequenceEqual(new[]{row.Prior}));
            Check.Equal(row.Level,q.MinimumLevel);
            var target=q.NpcRangeTarget!;
            Check.Equal(row.X,target.X);Check.Equal(row.Y,target.Y);
            var c=TownRouteCatalogTests.Character(row.Level,row.Prior,3156) with {Town=row.Town,Area=0,X=row.X,Y=row.Y};
            Check.True(routes.HasNpc(c,target),$"Actual quest{row.Id} requires NPC in current scene");
        }
        foreach(ushort id in new ushort[]{6301,12302,12312,12314})
        {
            var q=quests.Get(id)!;
            Check.True(q.UnsupportedReason is null,q.UnsupportedReason ?? $"Hidden NPC quest{id} must prepare");
            Check.True(LocalQuestTownRange.SupportedNpcObjective(q));
            var c=VisibleCharacter(id,q);
            Check.True(routes.HasNpc(c,q.NpcRangeTarget!),$"Actual quest{id} requires NPC in current completed-quest phase");
            Check.True(LocalQuestTownRange.InRange(c,q));
            var hidden=c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Cleared=ImmutableDictionary<ushort,byte>.Empty}}};
            Check.True(!LocalQuestTownRange.InRange(hidden,q));
            var arrived=LocalQuestTownRange.Advance(c,c,[q],routes);
            Check.True(LocalQuestTownRange.HasArrival(arrived.Gameplay.Quests.Active[id],q));
        }
    }

    private static LocalQuestDefinition HiddenQuest(ushort id)
    {
        bool ron=id==6301;
        var q=LocalQuestCatalog.Parse(id,Text(ron?100000091:100000374,ron?100:2000,ron?(byte)95:(byte)100,ron?(ushort)6300:(ushort)12301));
        return q with {NpcRangeTarget=new(ron?100000091u:100000374u,ron?(ushort)54:(ushort)40,3,
            ron?(ushort)573:(ushort)515,ron?(ushort)88:(ushort)102,"SCENE") {Visibility=new(id,new string('A',64))}};
    }
    private static LocalCharacter VisibleCharacter(ushort id,LocalQuestDefinition q)
    {
        ushort[] cleared=id==6301?[5936,6045,6300]:id==12312?[3156,3159,12151,12166,12301,12303,12311]:[3156,3159,12151,12166,12301];
        var c=TownRouteCatalogTests.Character(100,cleared) with {Town=q.NpcRangeTarget!.Town,Area=3,X=q.NpcRangeTarget.X,Y=q.NpcRangeTarget.Y};
        return c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(id,new(q.Hash,[1],ImmutableHashSet<string>.Empty))}}};
    }
    private static Task HiddenResources()
    {
        const uint ron=100000091;
        void Validate(string hidden=Hidden,string npc="[name]\n`Ron`",string? hash=null)=>
            MainlineHiddenNpcRangeResources.ValidateHidden(hidden,npc,hash??MainlineHiddenNpcRangeResources.RonHash,ron);
        Validate();
        Check.Throws<InvalidDataException>(()=>Validate(Hidden.Replace("100000091","100000092",StringComparison.Ordinal)));
        Check.Throws<InvalidDataException>(()=>Validate(Hidden.Replace("6356 5962 1","6300 5962 1",StringComparison.Ordinal)));
        Check.Throws<InvalidDataException>(()=>Validate(npc:"[upgrade]\n1\n[/upgrade]"));
        Check.Throws<InvalidDataException>(()=>Validate(hash:new string('0',64)));
        var sources=new Dictionary<ushort,string>
        {
            [6300]="A81FA241B1C5C5E571CAB49A72D68CCAC5CC55A5BF20C8496E62D39B3D707D46",
            [6302]="71103C9BF362E867CBDBC619CE5FEFD23A841E800524DFE6ADCF770FE0958B88"
        };
        Check.Equal(64,MainlineHiddenNpcRangeResources.ValidateSources(ron,sources).Length);
        var missing=new Dictionary<ushort,string>(sources);missing.Remove(6300);
        Check.Throws<InvalidDataException>(()=>MainlineHiddenNpcRangeResources.ValidateSources(ron,missing));
        var changed=new Dictionary<ushort,string>(sources){[6300]=new string('0',64)};
        Check.Throws<InvalidDataException>(()=>MainlineHiddenNpcRangeResources.ValidateSources(ron,changed));
        var extra=new Dictionary<ushort,string>(sources){[6301]=new string('A',64)};
        Check.Throws<InvalidDataException>(()=>MainlineHiddenNpcRangeResources.ValidateSources(ron,extra));
        const string shift="[phase shift]\n[condition]\n`[completed quest]` 12301\n[phase Index]\n2\n[/phase shift]\n";
        const string town=shift+"[area]\n3 `synthetic/base.map`\n[phase]\n`synthetic/zero.map` `synthetic/one.map` `synthetic/two.map`\n[/phase]\n[/area]\n";
        string map=Map(100000374,515,102);
        LocalQuestNpcRangeTarget Freeze(string text,string mapText,string townHash="TOWN",string mapHash="MAP")=>
            MainlineHiddenNpcRangeResources.FreezeGrandis(text,townHash,path=>{Check.Equal("map/synthetic/two.map",path);return(mapText,mapHash);});
        var target=Freeze(town,map);
        Check.Equal((ushort)515,target.X);Check.Equal((ushort)102,target.Y);
        Check.True(target.ResourceHash!=Freeze(town,map,"CHANGED").ResourceHash);
        Check.True(target.ResourceHash!=Freeze(town,map,mapHash:"CHANGED").ResourceHash);
        Check.Throws<InvalidDataException>(()=>Freeze(town.Replace("12301","12300",StringComparison.Ordinal),map));
        Check.Throws<InvalidDataException>(()=>Freeze(shift+town,map));
        Check.Throws<InvalidDataException>(()=>Freeze(town,Map(100000374,515,114)));
        Check.Throws<InvalidDataException>(()=>Freeze(town,map+map));
        return Task.CompletedTask;
    }
    private static Task HiddenArrival()
    {
        foreach(ushort id in new ushort[]{6301,12302,12312,12314})
        {
            var q=HiddenQuest(id);var c=VisibleCharacter(id,q);
            Check.True(LocalQuestTownRange.SupportedNpcObjective(q));
            Check.True(LocalQuestTownRange.InRange(c,q));
            Check.True(!LocalQuestTownRange.InRange(c,q with {NpcRangeTarget=q.NpcRangeTarget! with {Visibility=null}}));
            Check.True(!LocalQuestTownRange.InRange(c,q with {NpcRangeTarget=q.NpcRangeTarget! with {Visibility=new(id,new string('X',64))}}));
            ushort show=id==6301?(ushort)6300:id==12312?(ushort)12311:(ushort)12166;
            var hidden=c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Cleared=c.Gameplay.Quests.Cleared.Remove(show)}}};
            Check.True(!LocalQuestTownRange.InRange(hidden,q));
            var ready=hidden with {Gameplay=hidden.Gameplay with {Quests=hidden.Gameplay.Quests with {Active=hidden.Gameplay.Quests.Active.Add(show,new("SOURCE",[0],ImmutableHashSet<string>.Empty))}}};
            Check.True(!LocalQuestTownRange.InRange(ready,q),"Ready source never substitutes for persisted clear");
            ushort[] hides=id==6301?[6302]:id==12312?[12384,12401]:[12303,12315,12384,12401];
            foreach(ushort hide in hides)
            {
                var started=c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Active=c.Gameplay.Quests.Active.Add(hide,new("HIDE",[1],ImmutableHashSet<string>.Empty))}}};
                Check.True(!LocalQuestTownRange.InRange(started,q));
                var cleared=c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Cleared=c.Gameplay.Quests.Cleared.SetItem(hide,1)}}};
                Check.True(!LocalQuestTownRange.InRange(cleared,q));
            }
            var routes=Routes(c.Town,Area(1,show).Replace("0 `synthetic/range.map`","3 `synthetic/range.map`",StringComparison.Ordinal),Map(q.Data[0],c.X,c.Y));
            Check.True(ReferenceEquals(hidden,LocalQuestTownRange.Advance(hidden,hidden,[q],routes)));
            Check.True(ReferenceEquals(hidden,LocalQuestTownRange.RevalidateSavedDestination(hidden,hidden,[q])));
            Check.True(ReferenceEquals(c,LocalQuestTownRange.Advance(c,c,[q],Routes(c.Town,Area(1,show).Replace("0 `synthetic/range.map`","3 `synthetic/range.map`",StringComparison.Ordinal),""))));
            var arrived=LocalQuestTownRange.Advance(c,c,[q],routes);
            Check.True(LocalQuestTownRange.HasArrival(arrived.Gameplay.Quests.Active[id],q));
            Check.True(ReferenceEquals(arrived,LocalQuestTownRange.Advance(arrived,arrived,[q],routes)));
            Check.True(!LocalQuestTownRange.HasArrival(arrived.Gameplay.Quests.Active[id],q with {Hash="CHANGED"}));
            if(id==12312)
            {
                var other=c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Cleared=c.Gameplay.Quests.Cleared.Remove(12311).SetItem(12323,1)}}};
                Check.True(LocalQuestTownRange.InRange(other,q),"Both actual terminal-clear branches restore Grandis");
            }
        }
        return Task.CompletedTask;
    }
}
