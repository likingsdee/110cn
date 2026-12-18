using System.Text;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class RaidCloudLobbyTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Raid opt-in retains every cloud special channel and unique direct port",Channels);
        yield return ("Raid resource roots quests phases and spawn policy reject malformed source",Resources);
    }
    private static Task Channels()
    {
        const string script="[server]\n0\n19 `town` 1 `[existing_category]` 11 12 13 14 15 0 100 18 19 20 21 ``\n501 `free` 13 `[pvp]`\n252 `ranked` 8 `[pvp]` 1 2 3 4 5 50 90 8 9 10 11 ``\n[/server]\n";
        var before=LocalChannelCatalog.Parse(script,includeOculus:true,includeSpecialLobbies:true);
        var enabled=LocalChannelCatalog.Parse(script,includeOculus:true,includeSpecialLobbies:true,includeRaids:true);
        Check.True(!before.Entries.Any(c=>c.Id is 68 or 78));
        Check.True(before.Entries.SequenceEqual(enabled.Entries.Where(c=>c.Id is not (68 or 78))));
        var raidOnly=LocalChannelCatalog.Parse(script,includeRaids:true);
        Check.True(raidOnly.Entries.Any(c=>c.Id==68&&c.Type==68));
        Check.True(raidOnly.Entries.Any(c=>c.Id==78&&c.Type==78));
        Check.True(!LocalChannelCatalog.Parse(script).Entries.Any(c=>c.Id is 68 or 78));
        Check.Equal(enabled.Entries.Count,enabled.Entries.Select(c=>c.Id).Distinct().Count());
        foreach(ushort id in new ushort[]{50,67,68,76,78})Check.Equal((byte)id,enabled.Entries.Single(c=>c.Id==id).Type);
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Check.Bytes(enabled.ChannelScript,LocalChannelCatalog.Parse(Encoding.GetEncoding(936).GetString(enabled.ChannelScript),includeOculus:true,includeSpecialLobbies:true,includeRaids:true).ChannelScript);
        var options=new ServerOptions{GamePort=0,ChannelPort=0};options.ConfigureLocalGameChannels(includeSpecialLobbies:true,includeRaids:true);
        Check.True(new[]{50,67,68,76,78}.All(options.AdditionalGameChannels.ContainsKey));
        Check.True(options.AdditionalGameChannels.Values.All(port=>port==0));
        var fixedPorts=new ServerOptions();fixedPorts.ConfigureLocalGameChannels(includeSpecialLobbies:true,includeRaids:true);
        foreach(int id in new[]{50,67,68,76,78})Check.Equal(10000+id,fixedPorts.AdditionalGameChannels[id]);
        var specialOnly=new ServerOptions();specialOnly.ConfigureLocalGameChannels(includeSpecialLobbies:true);
        Check.True(!specialOnly.AdditionalGameChannels.ContainsKey(68)&&!specialOnly.AdditionalGameChannels.ContainsKey(78));
        Check.True(!new LocalEntryOptions().RaidLobbiesEnabled);
        Check.Throws<InvalidOperationException>(()=>new LocalEntryOptions{RaidLobbiesEnabled=true}.Validate(false,new()));
        return Task.CompletedTask;
    }
    private static Task Resources()
    {
        const string area="[area]\n2 `CommonMap/Town/syn.map`\n[phase]\n`CommonMap/Town/phase.map`\n[/phase]\n[permission]\n[need level]\n100\n[/permission]\n[/area]\n";
        var parsed=LocalRaidLobbyCatalog.Area(area,2);Check.Equal("CommonMap/Town/syn.map",parsed.Map);Check.Equal((byte)100,parsed.Level);
        Check.Equal("CommonMap/Town/phase.map",parsed.Variants.Single());
        Check.Equal("map/syn/raid.map",LocalRaidLobbyCatalog.MapPath("syn\\raid.map"));
        foreach(string bad in new[]{"../raid.map","CommonMap/../raid.map","C:/raid.map","raid.etc"})
            Check.Throws<InvalidDataException>(()=>LocalRaidLobbyCatalog.MapPath(bad));
        Check.Throws<InvalidDataException>(()=>LocalRaidLobbyCatalog.Area(area+area,2));
        Check.Equal((ushort)12422,LocalRaidLobbyCatalog.Quest("[entarable quest by channel]\n[ozma]\n12422\n[/entarable quest by channel]","ozma"));
        Check.Throws<InvalidDataException>(()=>LocalRaidLobbyCatalog.Quest("[ozma]\n12422","ozma"));
        Check.Equal(new LocalTownPoint(98,1,836,167,5),LocalRaidLobbyCatalog.Spawn(98,1,"[NPC]\n767 `[left]` 916 167 0\n[/NPC]",767));
        Check.Throws<InvalidDataException>(()=>LocalRaidLobbyCatalog.Spawn(98,1,"[NPC]\n767 `[left]` 916 167 0\n767 `[right]` 100 200 0\n[/NPC]",767));
        var towns=new Dictionary<ushort,string>{[38]="[area]\n0 `map/syn/out.map`\n`[normal]`\n[/area]\n[area]\n1 `map/syn/room.map`\n`[gate]` 450 234\n[/area]",
            [98]="[area]\n1 `CommonMap/Town/raid.map`\n[permission]\n[need level]\n100\n[/permission]\n`[normal]`\n[/area]"};
        var maps=new Dictionary<string,string>{["map/syn/out.map"]="[town movable area]\n0 0 0 0 38 1\n[/town movable area]",
            ["map/syn/room.map"]="[town movable area]\n858 103 30 300 38 0 433 311 0 0 -1 -1\n[/town movable area]",
            ["CommonMap/Town/raid.map"]="[town movable area]\n[/town movable area]"};
        var routes=LocalTownRoutes.ParseCatalog(towns,maps);
        Check.True(routes.AllowsPosition(98,1,100,100,200));Check.True(!routes.AllowsPosition(98,1,99,100,200));
        Check.True(routes.CatalogGaps.All(gap=>gap.Town!=98));return Task.CompletedTask;
    }
}
