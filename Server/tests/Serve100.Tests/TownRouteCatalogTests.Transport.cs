using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class TownRouteCatalogTests
{
    private static string Destination(string id,int index,string point,int level,string quests,string extra="")=>
        $"[portal region]\n[{id}]\n{index}\n[portal area]\n{point}\n[open level condition]\n{level}\n[open questindex condition]\n{quests}\n{extra}[/portal region]\n";
    private static readonly string DockData="[dock system]\n[open questindex condition]\n3427\n[phase shift]\n2 6359 10\n3 12121 10\n[/phase shift]\n[portal system]\n"
        +Destination("region index",1,"40 4 460 250",50,"3427")
        +Destination("region index",2,"11 1 315 215",1,"3616")
        +Destination("region index",4,"6 3 1668 213",1,"3515","[phase shift dock info]\n3\n[portal area]\n6 0 2782 230\n[open level condition]\n1\n[open questindex condition]\n3515\n[/phase shift dock info]\n")
        +"[/portal system]\n[/dock system]\n";
    private static readonly string BoardData="[dock system]\n[portal system]\n"
        +Destination("slot index",0,"6 5 271 247",96,"12122")
        +Destination("slot index",1,"80 1 379 258",100,"12185")
        +Destination("slot index",1,"80 1 221 188",98,"12143")
        +Destination("slot index",3,"78 0 1048 334",96,"12177 12172")
        +Destination("slot index",6,"93 0 594 250",100,"12361","[move channel]\n5\n")
        +"[/portal system]\n[/dock system]\n";
    internal static LocalTownRoutes TransportRoutes(string? dock=null,string? board=null,string? map=null)
    {
        var f=new CatalogFixture();
        string StreetDoor(int x,int y)=>Ordinary($"{x-20} {y-10} 40 20 38 1");
        f.Add(76,0,"airship",map??AirshipMenu,Permission("[need level]\n95\n"+Quests("need quest",12121)));
        f.Add(40,4,"port",StreetDoor(460,250)+"[popup window areas]\n[window area]\n[area]\n450 200 60 60\n[popup window]\n`dock`\n[/window area]\n[/popup window areas]\n",Permission("[need level]\n24\n"+Quests("need quest",3194)));
        f.Add(11,1,"shonan",StreetDoor(315,215),Permission("[need level]\n75\n"+Quests("need quest",3616)));
        foreach(var (area,x,y) in new (ushort,int,int)[]{(0,2782,230),(3,1668,213),(5,271,247)})
            f.Add(6,area,"gent"+area,StreetDoor(x,y),Permission("[need level]\n"+(area==5?95:63)+"\n"+Quests("need quest",area==5?(ushort)12102:(ushort)3515)));
        f.Add(80,1,"chest",StreetDoor(379,258),Permission("[need level]\n97\n"+Quests("need quest",12126)));
        f.Add(78,0,"storm",StreetDoor(1048,334),Permission("[need level]\n96\n"));
        f.Add(93,0,"special_lobby",StreetDoor(594,250),Permission("[need level]\n100\n"));
        f.Maps[CatalogFixture.Path("seria_room")]=NativeRoomRows("433 311 0 0 76 0");
        return f.Parse(dock:dock??DockData,board:board??BoardData);
    }
    internal static ushort[] TransportQuests=>[12121,3427,3194,3616,3515,12102,12122,12126,12185,12143,12177,12172,12361];
    private static Task TransportQualifications()
    {
        var routes=TransportRoutes();var actor=Character(100,TransportQuests);var ship=Point(76,0,617,403);
        foreach(var target in new[]{Point(40,4,460,250),Point(11,1,315,215),Point(6,0,2782,230),Point(6,5,271,247),
            Point(80,1,379,258),Point(80,1,221,188),Point(78,0,1048,334),Point(93,0,594,250)})
        {
            Check.True(routes.AllowsTransition(actor,ship,target));
            Check.True(!routes.AllowsTransition(actor,ship,target with {X=(ushort)(target.X+1)}));
            Check.True(!routes.AllowsTransition(actor,ship,target with {Direction=7}));
            Check.True(!routes.AllowsTransition(actor,Point(38,0),target));
            Check.True(!routes.AllowsSeriaWarp(actor,ship,target,5) && !routes.AllowsSeriaWarp(actor,ship,target,6));
        }
        Check.Equal(ship,routes.LoginRoomReturnPoint(actor with{Town=76,Area=0,X=ship.X,Y=ship.Y,Direction=ship.Direction}));
        Check.True(!routes.AllowsTransition(actor,ship,Point(6,3,1668,213)),"Dock phase3 replaces the old Gent arrival");
        var earlier=Character(75,3427,3194,3515);var port=Point(40,4,460,250);
        Check.True(routes.AllowsTransition(earlier,port,Point(6,3,1668,213)));
        Check.True(!routes.AllowsTransition(earlier,port,Point(6,0,2782,230)));
        Check.True(!routes.AllowsTransition(Character(100,12121,3194),ship,port),"Dock global quest is independent of destination-area permission");
        Check.True(!routes.AllowsTransition(Character(100,12121,12102),ship,Point(6,5,271,247)),"Board quest cannot be replaced by destination-area quest");
        Check.True(!routes.AllowsTransition(Character(95,12121,12102,12122),ship,Point(6,5,271,247)));
        Check.True(!routes.AllowsTransition(Character(100,12121,12177),ship,Point(78,0,1048,334)),"All declared open quests are required");
        Check.Equal(routes.RoomEntryPoint,routes.RoomEntry(actor with {Town=76,Area=0}));
        return Task.CompletedTask;
    }
    private static Task TransportInvalidResources()
    {
        var actor=Character(100,TransportQuests);var ship=Point(76,0,617,403);var dock=Point(40,4,460,250);var board=Point(6,5,271,247);
        foreach(string bad in new[]{"",DockData.Replace("40 4 460 250","40 4 32768 250"),DockData.Replace("3427\n[phase shift]","0\n[phase shift]"),
            DockData.Replace("[/portal region]",""),DockData.Replace("[region index]\n2","[region index]\n1"),
            DockData.Replace("[phase shift dock info]\n3","[phase shift dock info]\n7"),DockData.Replace("[open level condition]","[unknown condition]\n1\n[open level condition]")})
        {
            var routes=TransportRoutes(dock:bad);Check.True(!routes.AllowsTransition(actor,ship,dock));
            Check.True(routes.AllowsTransition(actor,ship,board));
            Check.True(routes.AllowsTransition(actor,ship,Point(38,1,450,210)),"Malformed dock data does not break captain return");
            Check.True(routes.CatalogGaps.Any(gap=>gap.Path=="etc/dock/docksysteminfo.etc"));
        }
        foreach(string bad in new[]{"",BoardData.Replace("271 247","999999999999999 247"),BoardData.Replace("12122","0"),
            BoardData.Replace("[open level condition]","[close questindex condition]\n12121\n[open level condition]"),BoardData+BoardData})
        {
            var routes=TransportRoutes(board:bad);Check.True(!routes.AllowsTransition(actor,ship,board));Check.True(routes.AllowsTransition(actor,ship,dock));
        }
        Check.True(!TransportRoutes(map:"").AllowsTransition(actor,ship,dock));
        Check.True(!TransportRoutes(map:"").AllowsTransition(actor,ship,board));
        Check.True(!TransportRoutes(map:AirshipMenu.Replace("`dock`","`unknown`")).AllowsTransition(actor,ship,dock));
        return Task.CompletedTask;
    }
}
