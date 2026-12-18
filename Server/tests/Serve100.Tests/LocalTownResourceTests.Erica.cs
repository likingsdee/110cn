using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalTownResourceTests
{
    private const string EricaEntryBody="4B000000000000000C0294000516000000040001E2F5050000";
    private const string EricaReturnBody="16000000040000008F03FE00054B0000000000610100000000";
    private const string EricaRole="""
        [role]
        `[item shop]` 244 `[move town]` 100000257
        [/role]
        [npc role data]
        `[move town]`
        [in progress quest]
        6061
        [/in progress quest]
        [open quest]
        6061 6062 6063 6064 6065
        [/open quest]
        [close quest]
        6066
        [/close quest]
        [/npc role data]
        """;

    internal static IEnumerable<(string,Func<Task>)> EricaCases()
    {
        yield return("110CN Erica Death Valley NPC transfer preserves 25B body exact navigation and episode chapter eligibility",EricaRoutes);
        yield return("110CN Erica transfer rejects changed NPC roles navigation visibility and unrelated routes while closed episode can exit",EricaRefusals);
        if(!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DNF110_PVF_PATH"))
            &&!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH")))
            yield return("110CN actual PVF Erica353 Death Valley75 transfer preserves all Jelva phases and chapter gaps",EricaActualResources);
    }
    private static Dictionary<string,string> EricaResources()
    {
        var rows=new Dictionary<string,string>
        {
            ["list/town.lst"]="38 `Town/synthetic.twn` 22 `Town/jelva.twn` 75 `Town/episode.twn`",
            ["Town/synthetic.twn"]=Town,
            ["map/synthetic/outdoor.map"]=Outdoor,
            ["map/synthetic/seria_room.map"]=Room,
            ["Town/jelva.twn"]="[area]\n4 `synthetic/jelva.map`\n[permission]\n[need level]\n77\n[need quest]\n3779\n[/need quest]\n[/permission]\n[/area]\n",
            ["Town/episode.twn"]="[area]\n0 `synthetic/deathvalley.map`\n[permission]\n[need level]\n95\n[off quest]\n6066\n[/off quest]\n[in progress quest]\n6061 6062 6063 6064 6065 6066\n[/in progress quest]\n[/permission]\n`[dungeon gate]` 156\n[/area]\n",
            ["map/synthetic/jelva.map"]="[NPC]\n353 `[left]` 911 212 0\n[/NPC]\n",
            // The scene and navigation coordinates are intentionally different, as in the real PVF.
            ["map/synthetic/deathvalley.map"]="[virtual movable area]\n20 222 1100 242\n[/virtual movable area]\n[NPC]\n100000257 `[left]` 524 208 0\n[/NPC]\n",
            ["list/npc.lst"]="353 `Npc/erica.npc` 100000257 `Npc/episode_erica.npc`",
            ["Npc/erica.npc"]=EricaRole,
            ["Npc/episode_erica.npc"]="[role]\n`[move town]` 353\n[/role]\n",
            ["list/quest.lst"]="6061 `Quest/story.qst`",
            ["Quest/story.qst"]="[name]\n`synthetic story`\n",
            ["list/region.lst"]="202 `Region/synthetic.rgn`",
            ["Region/synthetic.rgn"]="[minimap]\n`MiniMap/erica.mm`\n",
            ["Region/MiniMap/erica.mm"]="[town]\n[index]\n22\n[area]\n[index]\n4\n[npc]\n353 911 224\n[/area]\n[/town]\n"
                +"[town]\n[index]\n75\n[area]\n[index]\n0\n[npc]\n100000257 524 118\n[/area]\n[/town]\n"
        };
        AddSeriaResources(rows);return rows;
    }
    private static LocalTownRoutes EricaCatalog(Action<Dictionary<string,string>>? mutate=null,bool client110=true)
    {
        var rows=EricaResources();mutate?.Invoke(rows);
        string directory=Path.Combine(Program.Work,"erica-town");Directory.CreateDirectory(directory);
        string path=Path.Combine(directory,Guid.NewGuid().ToString("N")+".pvf");File.WriteAllBytes(path,Archive(rows));
        using var provider=new PvfResourceProvider(path,budgetPolicy:client110?ResourceBudgetPolicy.Client110:ResourceBudgetPolicy.Default100);
        var routes=new LocalTownRoutes(provider);routes.Prepare();return routes;
    }
    private static LocalCharacter EricaActor(bool active=true,params ushort[] cleared)
    {
        var actor=TownRouteCatalogTests.Character(95,[3779,..cleared]) with {Town=22,Area=4,X=900,Y=300,Direction=5};
        return !active?actor:actor with {Gameplay=actor.Gameplay with {Quests=actor.Gameplay.Quests with
            {Active=actor.Gameplay.Quests.Active.Add(6061,new("SYNTHETIC",[1],ImmutableHashSet<string>.Empty))}}};
    }
    private static Task EricaRoutes()
    {
        // Entry is the observed 110CN C36 (2026-12-08, sequences1557/1560/1565/1573).
        // Return is an independent resource-derived vector; its client UI is not observed.
        var packet=Client110EntryPackets.ReadTownChangeRequest(Convert.FromHexString(EricaEntryBody));
        Check.Equal(75u,packet.Town);Check.Equal((byte)0,packet.Area);Check.Equal((ushort)524,packet.X);Check.Equal((ushort)148,packet.Y);
        Check.Equal(100000257u,packet.CanonicalTargetNpcId);Check.Equal((byte)0,packet.CanonicalSeriaWarpKind);
        var back=Client110EntryPackets.ReadTownChangeRequest(Convert.FromHexString(EricaReturnBody));
        Check.Equal(22u,back.Town);Check.Equal((byte)4,back.Area);Check.Equal((ushort)911,back.X);Check.Equal((ushort)254,back.Y);
        Check.Equal(353u,back.CanonicalTargetNpcId);
        var routes=EricaCatalog();var actor=EricaActor();var origin=LocalTownRules.Point(actor);var target=new LocalTownPoint(75,0,524,148,5);
        Check.True(routes.AllowsNpcWarp(actor,origin,target,100000257));
        foreach(ushort chapter in new ushort[]{6061,6062,6063,6064,6065})
        {
            var gap=EricaActor(false,chapter);
            Check.True(routes.AllowsPosition(gap,target));Check.True(routes.AllowsNpcWarp(gap,origin,target,100000257));
        }
        Check.True(!routes.AllowsNpcWarp(EricaActor(false),origin,target,100000257));
        Check.True(!routes.AllowsNpcWarp(actor with {Level=94},origin,target,100000257));
        Check.True(!routes.AllowsTransition(actor,origin,target));
        Check.True(!routes.AllowsNpcWarp(actor,origin,target,353));
        foreach(var bad in new[]{target with {Y=147},target with {Y=149},target with {Y=238},target with {X=525},target with {Direction=4}})
            Check.True(!routes.AllowsNpcWarp(actor,origin,bad,100000257));
        Check.True(!EricaCatalog(client110:false).AllowsNpcWarp(actor,origin,target,100000257));
        return Task.CompletedTask;
    }
    private static Task EricaRefusals()
    {
        var actor=EricaActor();var origin=LocalTownRules.Point(actor);var target=new LocalTownPoint(75,0,524,148,5);
        foreach(var mutate in new Action<Dictionary<string,string>>[]
        {
            rows=>rows["Npc/erica.npc"]=EricaRole.Replace("6061 6062 6063 6064 6065","6061 6062",StringComparison.Ordinal),
            rows=>rows["Npc/erica.npc"]=EricaRole.Replace("100000257","100000258",StringComparison.Ordinal),
            rows=>rows["Npc/episode_erica.npc"]="[role]\n`[move town]` 352\n[/role]\n",
            rows=>rows["Npc/erica.npc"]+="\n[move town gold]\n100\n",
            rows=>rows["Npc/episode_erica.npc"]+="\n[hide at town]\n75\n[/hide at town]\n",
            rows=>rows["map/synthetic/deathvalley.map"]="",
            rows=>rows["Region/MiniMap/erica.mm"]+="[town]\n[index]\n75\n[area]\n[index]\n0\n[npc]\n100000257 525 118\n[/area]\n[/town]\n",
            rows=>rows["Town/episode.twn"]=rows["Town/episode.twn"].Replace("6061 6062 6063 6064 6065 6066","6061",StringComparison.Ordinal)
        })Check.True(!EricaCatalog(mutate).AllowsNpcWarp(actor,origin,target,100000257));
        var routes=EricaCatalog();var finished=EricaActor(false,6061,6066);
        Check.True(!routes.AllowsNpcWarp(finished,origin,target,100000257));
        var inside=finished with {Town=75,Area=0,X=524,Y=250};var point=LocalTownRules.Point(inside);
        Check.True(routes.AllowsMovement(inside,point));
        Check.True(routes.AllowsNpcWarp(inside,point,new(22,4,911,254,5),353));
        Check.True(!routes.AllowsNpcWarp(inside,point,new(22,4,911,253,5),353));
        Check.True(!routes.AllowsMovement(inside with {Level=94},point));
        return Task.CompletedTask;
    }
    private static Task EricaActualResources()
    {
        using var provider=new PvfResourceProvider(Environment.GetEnvironmentVariable("DNF110_PVF_PATH")!,
            Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH")!,budgetPolicy:ResourceBudgetPolicy.Client110);
        var routes=new LocalTownRoutes(provider);routes.Prepare();var target=new LocalTownPoint(75,0,524,148,5);
        foreach(var actor in new[]{EricaActor(),EricaActor(false,6061),EricaActor(false,6062,4869),EricaActor(false,6065,12950)})
        {
            Check.True(routes.AllowsNpcWarp(actor,LocalTownRules.Point(actor),target,100000257));
            var inside=actor with {Town=75,Area=0,X=524,Y=250};
            Check.True(routes.AllowsNpcWarp(inside,LocalTownRules.Point(inside),new(22,4,911,254,5),353));
        }
        Check.True(!routes.AllowsNpcWarp(EricaActor(false,6066),LocalTownRules.Point(EricaActor()),target,100000257));
        return Task.CompletedTask;
    }
}
