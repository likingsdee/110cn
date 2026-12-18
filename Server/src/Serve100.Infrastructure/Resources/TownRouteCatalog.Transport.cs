using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

internal sealed partial class TownRouteCatalog
{
    private const string DockResource="etc/dock/docksysteminfo.etc",BoardResource="etc/airshipportalinfo.etc";
    private sealed record TransportDestination(int Region,int Phase,LocalTownPoint Point,byte Level,
        ImmutableArray<ushort> Quests,int MoveChannel);
    private sealed record DockPhase(int Index,ushort Quest,int Count);
    private sealed record TransportMenus(ImmutableArray<TransportDestination> Dock,ImmutableArray<TransportDestination> Board,
        ImmutableArray<DockPhase> Phases,ushort OpenQuest);

    private static TransportMenus ReadTransportMenus(string? dock,string? board,Gaps gaps,bool isClient110=false)
    {
        ImmutableArray<TransportDestination> Read(string? text,string path,bool isDock,out ImmutableArray<DockPhase> phases,out ushort open)
        {
            phases=[];open=0;
            try
            {
                if(text is null)throw new InvalidDataException("Resource is unavailable");
                Bounded(text);
                string root=TransportBlock(text,"dock system");
                var systemBlocks=Blocks(root,"portal system");
                if(systemBlocks.Count==0 || (!isClient110 && systemBlocks.Count!=1)
                    || BareTagCount(root,"portal system")!=systemBlocks.Count
                    || BareTagCount(root,"/portal system")!=systemBlocks.Count)
                    throw new InvalidDataException("Invalid portal system boundary");

                var phaseRows=ImmutableArray.CreateBuilder<DockPhase>();
                if(isDock)
                {
                    string header=root.Remove(root.IndexOf("[portal system]",StringComparison.OrdinalIgnoreCase));
                    open=(ushort)TransportNumbers(header,"open questindex condition",1,1,ushort.MaxValue)[0];
                    if(open==0)throw new InvalidDataException("Invalid dock opening quest");
                    if(!isClient110 || BareTagCount(header,"phase shift")>0)
                    {
                        int[] phase=TransportNumbers(header,"phase shift",0,192,ushort.MaxValue);
                        if(phase.Length%3!=0)throw new InvalidDataException("Truncated dock phase rows");
                        for(int i=0;i<phase.Length;i+=3)
                        {
                            if(phase[i] is <1 or >255 || phase[i+1]==0 || phase[i+2] is <1 or >128
                                || phaseRows.Any(row=>row.Index==phase[i]))throw new InvalidDataException("Invalid or duplicate dock phase");
                            phaseRows.Add(new(phase[i],(ushort)phase[i+1],phase[i+2]));
                        }
                    }
                }

                var result=ImmutableArray.CreateBuilder<TransportDestination>();
                var ids=new HashSet<int>();
                foreach(System.Text.RegularExpressions.Match sysBlock in systemBlocks)
                {
                    string system=sysBlock.Groups[1].Value;
                    var sysPhases=ImmutableArray.CreateBuilder<DockPhase>();
                    if(isDock && isClient110)
                    {
                        foreach(System.Text.RegularExpressions.Match pb in Blocks(system,"phase shift"))
                        {
                            var nums=Matches(pb.Groups[1].Value,@"-?\d+").Select(m=>Number(m.Value)).ToArray();
                            if(nums.Length%3!=0)continue;
                            for(int i=0;i<nums.Length;i+=3)
                            {
                                if(nums[i] is >=1 and <=255 && nums[i+1] is >0 and <=ushort.MaxValue && nums[i+2] is >=1 and <=128)
                                {
                                    var row=new DockPhase(nums[i],(ushort)nums[i+1],nums[i+2]);
                                    if(!sysPhases.Any(r=>r.Index==row.Index))sysPhases.Add(row);
                                    if(!phaseRows.Any(r=>r.Index==row.Index && r.Quest==row.Quest))phaseRows.Add(row);
                                }
                            }
                        }
                    }
                    var knownPhases=sysPhases.Count>0?sysPhases.ToImmutable():phaseRows.OrderBy(r=>r.Index).ToImmutableArray();
                    var regions=Blocks(system,"portal region");
                    if(regions.Count is <1 or >128 || BareTagCount(system,"portal region")!=regions.Count
                        || BareTagCount(system,"/portal region")!=regions.Count)throw new InvalidDataException("Invalid region boundaries or capacity");
                    foreach(System.Text.RegularExpressions.Match region in regions)
                    {
                        string body=region.Groups[1].Value;
                        if(isDock && isClient110 && BareTagCount(body,"forwarding slide index")>0 && BareTagCount(body,"portal area")==0)
                            continue;
                        var variants=Blocks(body,"phase shift dock info");
                        if(variants.Count>64 || BareTagCount(body,"phase shift dock info")!=variants.Count
                            || BareTagCount(body,"/phase shift dock info")!=variants.Count || !isDock && variants.Count!=0)
                            throw new InvalidDataException("Invalid phase override boundaries");
                        foreach(System.Text.RegularExpressions.Match variant in variants.Cast<System.Text.RegularExpressions.Match>().Reverse())
                            body=body.Remove(variant.Index,variant.Length);
                        int id=TransportNumbers(body,isDock?"region index":"slot index",1,1,127)[0];
                        if(isDock && (id<1 || !ids.Add(id)))throw new InvalidDataException("Invalid or duplicate dock region");
                        result.Add(ReadDestination(body,id,0,isClient110));
                        var phaseIds=new HashSet<int>();
                        foreach(System.Text.RegularExpressions.Match variant in variants)
                        {
                            string value=variant.Groups[1].Value;var index=Match(value,@"\A\s*(\d+)\s*(?=\[)");
                            if(!index.Success || !TryNumber(index.Groups[1].Value,out int phase) || !phaseIds.Add(phase)
                                || !knownPhases.Any(row=>row.Index==phase))throw new InvalidDataException("Unknown dock phase override");
                            if(isClient110 && BareTagCount(value,"hide")>0 && BareTagCount(value,"portal area")==0)
                                continue;
                            result.Add(ReadDestination(value,id,phase,isClient110));
                        }
                    }
                }
                phases=phaseRows.OrderBy(row=>row.Index).ToImmutableArray();
                if(result.Count>256 || result.DistinctBy(row=>(row.Region,row.Phase,row.Point,row.Level,string.Join(',',row.Quests),row.MoveChannel)).Count()!=result.Count)
                    throw new InvalidDataException("Duplicate transfer or capacity exceeded");
                return result.ToImmutable();
            }
            catch(Exception ex) when(ex is InvalidDataException or RegexMatchTimeoutException)
            {phases=[];open=0;gaps.Add(new(76,0),path,"Transport menu is closed: "+ex.Message);return [];}
        }
        var dockRoutes=Read(dock,DockResource,true,out var phaseRows,out ushort openQuest);
        var boardRoutes=Read(board,BoardResource,false,out _,out _);
        return new(dockRoutes,boardRoutes,phaseRows,openQuest);
    }

    private static TransportDestination ReadDestination(string body,int region,int phase,bool isClient110=false)
    {
        int[] point=TransportNumbers(body,"portal area",4,4,short.MaxValue);
        if(point[0]>byte.MaxValue || point[1]>byte.MaxValue || point[0]==38 && point[1]==1)
            throw new InvalidDataException("Unsupported menu destination");
        byte level=(byte)TransportNumbers(body,"open level condition",1,1,byte.MaxValue)[0];
        var quests=TransportNumbers(body,"open questindex condition",1,64,ushort.MaxValue);
        if(quests.Any(id=>id==0) || quests.Distinct().Count()!=quests.Length)throw new InvalidDataException("Invalid quest list");
        int channel=BareTagCount(body,"move channel")==0?-1:TransportNumbers(body,"move channel",1,1,255)[0];
        var allowedConditions=isClient110
            ?new[]{"open level condition","open questindex condition","lv acc open level condition","close questindex condition"}
            :new[]{"open level condition","open questindex condition"};
        foreach(System.Text.RegularExpressions.Match tag in Matches(body,@"^\s*\[([^/\]\r\n]+)\]"))
            if(tag.Groups[1].Value.Contains("condition",StringComparison.OrdinalIgnoreCase)
                && !allowedConditions.Contains(tag.Groups[1].Value,StringComparer.OrdinalIgnoreCase))
                throw new InvalidDataException("Unknown transfer condition");
        return new(region,phase,new((ushort)point[0],(ushort)point[1],(ushort)point[2],(ushort)point[3],5),
            level,quests.Select(id=>(ushort)id).ToImmutableArray(),channel);
    }

    private static string TransportBlock(string text,string tag)
    {
        var blocks=Blocks(text,tag);
        if(blocks.Count!=1 || BareTagCount(text,tag)!=1 || BareTagCount(text,"/"+tag)!=1)
            throw new InvalidDataException("Invalid "+tag+" boundary");
        return blocks[0].Groups[1].Value;
    }
    private static int[] TransportNumbers(string text,string tag,int minimum,int maximum,int upper)
    {
        if(BareTagCount(text,tag)!=1)throw new InvalidDataException("Missing or duplicate "+tag);
        var fields=Fields(text);if(!fields.TryGetValue(tag,out var values) || values.Count<minimum || values.Count>maximum)
            throw new InvalidDataException("Invalid "+tag+" count");
        var result=new int[values.Count];
        for(int i=0;i<values.Count;i++)
            if(!TryNumber(values[i],out result[i]) || result[i]<0 || result[i]>upper)throw new InvalidDataException("Invalid "+tag+" integer");
        return result;
    }
    private static bool HasDockMenu(string text)
        => HasDockOption(text) || HasDockPopup(text);
    private static bool HasDockPopup(string text)
    {
        var containers=Blocks(text,"popup window areas");
        if(containers.Count!=1 || BareTagCount(text,"popup window areas")!=1 || BareTagCount(text,"/popup window areas")!=1)return false;
        string body=containers[0].Groups[1].Value;var windows=Blocks(body,"window area");
        if(windows.Count>128 || windows.Count!=BareTagCount(body,"window area") || windows.Count!=BareTagCount(body,"/window area"))return false;
        foreach(System.Text.RegularExpressions.Match window in windows)
        {
            string row=window.Groups[1].Value;var fields=Fields(row);
            if(fields.Count!=2 || BareTagCount(row,"area")!=1 || BareTagCount(row,"popup window")!=1
                || !fields.TryGetValue("popup window",out var label) || label.Count!=1 || label[0]!="`dock`"
                || !fields.TryGetValue("area",out var rect) || rect.Count!=4)continue;
            int[] values=new int[4];bool valid=true;
            for(int i=0;i<4;i++)valid&=TryNumber(rect[i],out values[i]) && values[i]>=short.MinValue && values[i]<=short.MaxValue;
            if(valid && values[2]>=0 && values[3]>=0)return true;
        }
        return false;
    }
    private static bool HasDockOption(string text)
    {
        var blocks=Blocks(text,"teleport area option");
        if(blocks.Count!=1 || BareTagCount(text,"teleport area option")!=1 || BareTagCount(text,"/teleport area option")!=1)return false;
        var tokens=Tokens(blocks[0].Groups[1].Value);bool dock=false;
        if(tokens.Length==0 || tokens.Length%5!=0 || tokens.Length>320)return false;
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for(int i=0;i<tokens.Length;i+=5)
        {
            if(tokens[i].Length<3 || tokens[i][0]!='`' || tokens[i][^1]!='`' || !names.Add(tokens[i]))return false;
            for(int at=i+1;at<i+5;at++)if(!TryNumber(tokens[at],out int value) || value<0 || value>short.MaxValue)return false;
            dock|=tokens[i].Equals("`dock`",StringComparison.OrdinalIgnoreCase);
        }
        return dock;
    }
    private static bool MenuTransport(Snapshot snapshot,AreaKey source,LocalTownPoint target,LocalCharacter? character,bool relaxedQuestGates=false)
    {
        if(character is null || target.Direction!=5
            || snapshot.Phases[source.Town].Any(rule=>rule.Kind is not ("completed quest" or "by event" or "depend townarea event")))return false;
        bool Cleared(ushort quest)=>character.Gameplay.Quests.Cleared.GetValueOrDefault(quest)!=0
            || (relaxedQuestGates && !character.Gameplay.Quests.Active.ContainsKey(quest));
        bool Qualified(TransportDestination row)=>row.Point==target && character.Level>=row.Level && row.Quests.All(Cleared);
        bool Maps(Func<Map,bool> predicate)
        {
            var maps=EffectiveMaps(snapshot,snapshot.Areas[source],character);
            return relaxedQuestGates
                ? maps.Any(path=>snapshot.Maps.TryGetValue(path,out var map) && predicate(map))
                : maps.All(path=>snapshot.Maps.TryGetValue(path,out var map) && predicate(map));
        }
        var menus=snapshot.Menus;
        if(source==new AreaKey(76,0) && Maps(map=>map.AirshipRoomMenu) && menus.Board.Any(Qualified))return true;
        if(menus.OpenQuest==0 || !Cleared(menus.OpenQuest) || !Maps(map=>map.DockMenu))return false;
        if(relaxedQuestGates)
            return menus.Dock.Any(Qualified);
        var phase=menus.Phases.LastOrDefault(row=>Cleared(row.Quest));int current=phase?.Index??0;
        return menus.Dock.GroupBy(row=>row.Region).Where(group=>phase is null || group.Key<=phase.Count)
            .Select(group=>group.Where(row=>row.Phase<=current).MaxBy(row=>row.Phase)).Any(row=>row is not null && Qualified(row));
    }
}
