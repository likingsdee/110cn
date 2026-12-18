using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed class LocalGuildGrowthCatalog(PvfResourceProvider resources):ILocalGuildGrowthCatalog
{
    private LocalGuildGrowthDefinition? _definition;
    public LocalGuildGrowthDefinition Definition=>_definition??=Parse(resources.ReadText("etc/guild.etc",1024*1024),
        resources.ReadText("etc/guildreform.etc",1024*1024),requireHall:true);
    public static LocalGuildGrowthDefinition Parse(string guild,string reform)
        =>Parse(guild,reform,requireHall:false);
    private static LocalGuildGrowthDefinition Parse(string guild,string reform,bool requireHall)
    {
        var cargo=Tokens(CommerceResourceTexts.Section(guild,"guild storage upgrade info"));
        if(cargo.Length==0||cargo.Length%5!=0||cargo.Length>128*5)throw new InvalidDataException("Guild cargo upgrade table is incomplete");
        ushort limit=U16(Scalar(guild,"guild cargo size limit"));
        var tiers=ImmutableArray.CreateBuilder<LocalGuildCargoUpgradeTier>();
        for(int i=0;i<cargo.Length;i+=5)
        {
            var row=new LocalGuildCargoUpgradeTier(U16(cargo[i]),U32(cargo[i+1]),U32(cargo[i+2]),U32(cargo[i+3]),U16(cargo[i+4]));
            if(row.Capacity==0||row.Add==0||row.Gold==0||row.Capacity+row.Add>limit||tiers.Any(t=>t.Capacity==row.Capacity))
                throw new InvalidDataException("Guild cargo upgrade cost or capacity is invalid");
            tiers.Add(row);
        }
        if(limit is 0 or >(ushort)short.MaxValue)throw new InvalidDataException("Guild cargo limit is invalid");
        var tokens=Tokens(CommerceResourceTexts.Section(guild,"guild contents list"));
        if(tokens.Length==0||tokens.Length%9!=0||tokens.Length>256*9)throw new InvalidDataException("Guild content table is incomplete");
        var contents=ImmutableDictionary.CreateBuilder<uint,LocalGuildGrowthContent>();
        for(int i=0;i<tokens.Length;i+=9)
        {
            var row=new LocalGuildGrowthContent(U32(tokens[i]),U8(tokens[i+1]),U32(tokens[i+2]),I32(tokens[i+3]),U8(tokens[i+4]),
                U32(tokens[i+5]),U8(tokens[i+6]),U32(tokens[i+7]),Quoted(tokens[i+8]));
            if(row.Id==0||row.ItemId==0||!contents.TryAdd(row.Id,row))throw new InvalidDataException("Guild content identity is invalid or duplicated");
            if(row.Type is 4 or 6&&(row.Value==0||row.Price==0||row.Days!=-1||row.Kind!=0||row.Flag!=0
                ||row.Type==6&&(row.Value<=LocalGuildGrowthRules.InitialMemberCapacity||row.Value>LocalGuildGrowthRules.MaximumMemberCapacity)))
                throw new InvalidDataException("Guild expansion content is invalid");
        }
        var levels=Tokens(CommerceResourceTexts.Section(reform,"guild level exp"));
        if(levels.Length==0||levels.Length%3!=0||levels.Length>256*3)throw new InvalidDataException("Guild level experience table is incomplete");
        var experience=ImmutableArray.CreateBuilder<LocalGuildLevelExperience>();
        for(int i=0;i<levels.Length;i+=3)
        {
            var row=new LocalGuildLevelExperience(Quoted(levels[i]),U8(levels[i+1]),U32(levels[i+2]));
            if(string.IsNullOrWhiteSpace(row.Class)||row.Level==0||row.Experience==0
                ||experience.Any(e=>e.Class==row.Class&&e.Level==row.Level)||experience.Count>0&&experience[^1].Experience>=row.Experience)
                throw new InvalidDataException("Guild level experience is invalid or ambiguous");
            experience.Add(row);
        }
        uint clear=U32(Scalar(guild,"Guild Mileage for Dungeon Clear")),donation=U32(Scalar(guild,"guild donate")),contribution=U32(Scalar(guild,"proper dungeon clear"));
        if(clear==0||donation==0||contribution==0)throw new InvalidDataException("Guild credit resource is invalid");
        var (hall,crystalLimit)=ReadHall(reform,requireHall);
        return new(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(guild+"\0"+reform))),LocalGuildGrowthRules.InitialMemberCapacity,limit,
            tiers.ToImmutable(),contents.ToImmutable(),experience.ToImmutable(),clear,donation,contribution)
            {HallNpcs=hall,HallCrystalLimit=crystalLimit};
    }
    private static (ImmutableArray<LocalGuildHallNpcDefinition>,uint) ReadHall(string reform,bool requireHall)
    {
        const string npcPattern=@"\[npc index\]\s*(\d+)\s*\[contract type\]\s*(`[^`]+`)\s*\[level info\](.*?)\[/level info\]\s*\[/npc index\]";
        const string hallPattern=@"\[npc info\](.*?)\[/npc info\]";
        var sections=Regex.Matches(reform,hallPattern,RegexOptions.Singleline|RegexOptions.CultureInvariant);
        if(sections.Count==0&&!requireHall&&!reform.Contains("[npc info]",StringComparison.Ordinal))return ([],0);
        if(sections.Count!=1)throw new InvalidDataException("Guild hall NPC section is absent or ambiguous");
        string rows=sections[0].Groups[1].Value;
        var npcs=ImmutableArray.CreateBuilder<LocalGuildHallNpcDefinition>();
        int consumed=0;
        foreach(Match npc in Regex.Matches(rows,npcPattern,RegexOptions.Singleline|RegexOptions.CultureInvariant))
        {
            if(!string.IsNullOrWhiteSpace(rows[consumed..npc.Index]))throw new InvalidDataException("Guild hall NPC record is incomplete");
            consumed=npc.Index+npc.Length;
            uint id=U32(npc.Groups[1].Value);
            if(id is <LocalGuildGrowthRules.GuildGuardianNpc or >400001067||npcs.Any(row=>row.Id==id))
                throw new InvalidDataException("Guild hall NPC id is unknown or duplicated");
            bool contract=Quoted(npc.Groups[2].Value) switch
            {
                "free"=>false,"contract"=>true,_=>throw new InvalidDataException("Guild hall contract type is unknown")
            };
            string[] data=Tokens(npc.Groups[3].Value);
            if(data.Length is <18 or >45||data.Length%9!=0)
                throw new InvalidDataException("Guild hall NPC levels are incomplete");
            var levels=ImmutableArray.CreateBuilder<LocalGuildHallTier>();
            for(int i=0;i<data.Length;i+=9)
            {
                if(Quoted(data[i+4])!="public funds"||Quoted(data[i+6])!="guild crystal")
                    throw new InvalidDataException("Guild hall currencies are unknown");
                var level=new LocalGuildHallTier(U8(data[i]),HallClass(data[i+1]),HallClass(data[i+2]),U8(data[i+3]),
                    U32(data[i+5]),U32(data[i+7]),U16(data[i+8]));
                if(level.Level!=levels.Count+1||level.RequiredLevel>10||level.UpgradeDays>365
                    ||(i+9<data.Length)!=(level.UpgradeDays>0))
                    throw new InvalidDataException("Guild hall NPC level requirements are invalid");
                if(id==LocalGuildGrowthRules.GuildGuardianNpc&&(contract||level.Class!=levels.Count||level.RequiredClass!=level.Class
                    ||level.UpgradeDays>0&&(level.Funds==0||level.Crystal==0)))
                    throw new InvalidDataException("Guild guardian promotion tiers are invalid");
                levels.Add(level);
            }
            npcs.Add(new(id,contract,levels.ToImmutable()));
        }
        if(!string.IsNullOrWhiteSpace(rows[consumed..])||!npcs.Any(npc=>npc.Id==LocalGuildGrowthRules.GuildGuardianNpc)
            ||requireHall&&npcs.Count!=8)
            throw new InvalidDataException("Guild hall NPC roster is incomplete");
        uint limit=U32(Scalar(reform,"guild crystal max"));
        if(limit==0||npcs.Any(npc=>npc.Tiers.Any(tier=>tier.Crystal>limit)))
            throw new InvalidDataException("Guild hall crystal limit is invalid");
        return (npcs.ToImmutable(),limit);
    }
    private static byte HallClass(string token)=>Quoted(token) switch
    {
        "low class"=>0,"mid class"=>1,"high class"=>2,"guardian"=>3,"conqueror"=>4,
        _=>throw new InvalidDataException("Guild hall class name is unknown")
    };
    private static string Scalar(string text,string tag)
    {
        var tokens=Tokens(CommerceResourceTexts.Section(text,tag));
        return tokens.Length==1?tokens[0]:throw new InvalidDataException("Guild resource scalar is absent or ambiguous: "+tag);
    }
    private static string[] Tokens(string text)
    {
        var matches=Regex.Matches(text,@"`[^`]*`|-?\d+",RegexOptions.CultureInvariant);int next=0;
        foreach(Match match in matches)
        {
            if(!string.IsNullOrWhiteSpace(text[next..match.Index]))throw new InvalidDataException("Guild resource contains an unsupported token");
            next=match.Index+match.Length;
        }
        if(!string.IsNullOrWhiteSpace(text[next..]))throw new InvalidDataException("Guild resource contains an incomplete token");
        return matches.Select(m=>m.Value).ToArray();
    }
    private static string Quoted(string text)=>text.Length>=2&&text[0]=='`'&&text[^1]=='`'?text[1..^1]:throw new InvalidDataException("Guild string token is invalid");
    private static int I32(string text)=>int.TryParse(text,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out var value)?value:throw new InvalidDataException("Guild signed integer is invalid");
    private static uint U32(string text)=>uint.TryParse(text,NumberStyles.None,CultureInfo.InvariantCulture,out var value)?value:throw new InvalidDataException("Guild unsigned integer is invalid");
    private static ushort U16(string text)=>ushort.TryParse(text,NumberStyles.None,CultureInfo.InvariantCulture,out var value)?value:throw new InvalidDataException("Guild short integer is invalid");
    private static byte U8(string text)=>byte.TryParse(text,NumberStyles.None,CultureInfo.InvariantCulture,out var value)?value:throw new InvalidDataException("Guild byte integer is invalid");
}
