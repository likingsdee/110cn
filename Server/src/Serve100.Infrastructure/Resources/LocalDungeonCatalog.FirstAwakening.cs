using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCatalog
{
    private LocalDungeonDefinition FirstAwakeningTransfer(LocalDungeonDefinition definition,ResourceIndex maps)
    {
        var room=definition.Rooms.SingleOrDefault(r=>r.MapId==57792);
        if(room is null)return definition;
        // The ACT enables class-specific movies after the first monster dies.
        // All six movies CHANGE MAP to the declared53663 layer; its ACT then
        // MOVE MAPs to (3,1). Pin the complete scripts rather than interpreting
        // arbitrary ACT conditions or treating off-screen actors as dead.
        var sources=new (string Path,string Hash)[]{
            (maps.Entries[57792],"423AB5449456B5EDDFCB3BD74C18C193A5E0CCFEE4BD9435CF8BEBEAD41B072D"),
            (maps.Entries[53663],"958BA2BC2DF0CF80146B9987079056D0349D173EF244919781867A1D26F8736A"),
            (maps.Entries[53545],"AC6899AB8B350B4F11492F260E5947A6EE01DF683714CE148BD30B5FEB1C2A5F"),
            ("Map/Cataclysm/FirstAwakening/Swordman_M/Action/blind4.act","B4CF2EEB498D64FFE1E6D784CEAA17F627D01C192AD335E9A2733120F3573387"),
            ("Map/Cataclysm/ShelterOfNorth/01_ShelterOfNorth/Action/53663.act","A76562391F8B43C6C1EABCB26B230999D96FDDA6A3C89DBF8516E8DB747721F7"),
            ("Cinematic/Dungeon/Cataclysm/FirstAwakening/Swordman_M/5109.cmt","0D7F92D9A95B8ADFEA065E4AE23FBC5F29368045E1AA6DFD651CB76E6E2A541D"),
            ("Cinematic/Dungeon/Cataclysm/FirstAwakening/Swordman_M/5110.cmt","DE8078407F6C87E5737937CF175A23596D1D10713D85BCD1493806B50B186829"),
            ("Cinematic/Dungeon/Cataclysm/FirstAwakening/Swordman_M/5111.cmt","C72812B1D1ABD2E65CB0D4AAED0B234C863966DB4435D4C936B9F8ACA567A616"),
            ("Cinematic/Dungeon/Cataclysm/FirstAwakening/Swordman_M/5112.cmt","64248A8D151084FDA5AADB11A39C745B717C916597E5BED09F2D34A840A2D578"),
            ("Cinematic/Dungeon/Cataclysm/FirstAwakening/Swordman_M/5113.cmt","80AEBFB347D6CF145055799302D698C38E4979767C454D1A887BB0065C97FEE9"),
            ("Cinematic/Dungeon/Cataclysm/FirstAwakening/Swordman_M/5114.cmt","C9ECFC208F7053BE41A0CFAF55F33D2D5CC8206B98DC34DEA6B5F189F43AE416"),
            ("Cinematic/Dungeon/Cataclysm/FirstAwakening/Swordman_M/5115.cmt","CD6DE5286E1E05A852478BEC40F7FB9014BF1BBD227BAF2B9052932ABEB36C6D")};
        if(sources.Any(s=>resources.Probe(s.Path).Sha256!=s.Hash))return definition;
        if(!room.MapAliases.SetEquals([53663])||room.CinematicLayer is not null
            ||!room.Monsters.Select(m=>m.Code).SequenceEqual(new uint[]{65455,65456,63821,65455})
            ||!definition.Rooms.Any(r=>r.X==3&&r.Y==1&&r.MapId==53545))
            throw new InvalidDataException("First-awakening transit graph differs from its pinned scripts");
        string layerText=resources.ReadText(maps.Entries[53663],Budget);
        if(!string.IsNullOrWhiteSpace(Block(layerText,"monster",optional:true))
            ||!string.IsNullOrWhiteSpace(Block(layerText,"ai character",optional:true)))
            throw new InvalidDataException("First-awakening transit layer must contain no combat actors");
        string hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n',sources.Select(s=>s.Path+":"+s.Hash)))));
        var layer=new LocalDungeonRoom(room.X,room.Y,53663,[],0)
            {PassiveObjectCodes=PassiveObjects(layerText,allowZero:true),NpcTemplates=UnconditionalNpcs(layerText)};
        var projected=room with {CinematicLayer=layer,MapAliases=room.MapAliases.Remove(53663),ScriptTransfer=new(3,1,53545,hash,[0,1,3])};
        return definition with {Rooms=definition.Rooms.Select(r=>r==room?projected:r).ToImmutableArray(),
            ResourceHash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(definition.ResourceHash+"\n"+hash)))};
    }
}
