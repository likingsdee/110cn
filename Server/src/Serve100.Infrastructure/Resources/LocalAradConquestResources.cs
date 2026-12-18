using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;
using static Serve100.Infrastructure.Resources.LocalGameplayResourceText;

namespace Serve100.Infrastructure.Resources;

public static class LocalAradConquestResources
{
    public static void PrepareRewards(PvfResourceProvider provider,LocalPvfItemTemplates items,LocalAradConquestCatalog catalog)
    {
        var resources=new CommerceResourceTexts(provider);
        var ids=catalog.Zones.Values.SelectMany(z=>z.Stages.SelectMany(s=>new[]{s.RewardItem,s.BonusItem,s.RankItem})
            .Append(z.HiddenItem)).Where(id=>id>0).Select(id=>checked((uint)id)).Distinct();
        items.RegisterGiftTemplates(ids.Select(id=>
        {
            string path=resources.Resolve("stackable",id);
            return LocalPvfGiftItemTemplates.ParseGiftBoxAcquisition(id,false,resources.Text(path),resources.Hash(path));
        }).ToArray());
    }

    public static LocalAradConquestCatalog Load(PvfResourceProvider provider)
    {
        string Read(string path)=>provider.ReadText(path,1024*1024);
        bool client110=provider.BudgetPolicy.IsClient110;
        int zoneCount=client110?3:2;
        var info=Read("aradadventure/aradadvinfo.evt");
        string ranks=client110?info:Section(info,"new rank point");
        var rankData=Integers(Section(ranks,"rank table"));
        var thresholds=rankData.Chunk(6).ToDictionary(row=>row[0],row=>row.Length==6
            ?row[1..].ToImmutableArray():throw new InvalidDataException("Incomplete conquest rank table"));
        var limits=ImmutableSortedDictionary.CreateBuilder<int,int>();
        var groups=new Dictionary<int,int>();
        foreach(string entry in Blocks(Read("aradadventure/etc/dungeon_enterance.etc"),"dungeon entrance"))
        {
            int group=Required(entry,"dungeon");
            limits.Add(group,Required(entry,"entrance count"));groups.Add(group,group);
            if(Required(entry,"reset day")!=4)throw new InvalidDataException("Unsupported conquest reset weekday");
            foreach(int id in Integers(Section(entry,"shared dungeon")))groups[id]=group;
        }
        var zones=ImmutableSortedDictionary.CreateBuilder<int,LocalAradConquestZone>();
        const string folder="aradadventure/conquer";
        foreach(var (id,path) in List(Read(folder+"/conquer.lst"),folder))
        {
            if(id<1||id>zoneCount)throw new InvalidDataException("Conquest zone exceeds native projection");
            string source=Read(path);
            var stages=ImmutableArray.CreateBuilder<LocalAradConquestStage>();
            foreach(int[] row in Integers(Section(source,"dungeon info")).Chunk(10))
            {
                if(row.Length!=10||stages.Count>=7||row.Take(8).Any(n=>n<=0))
                    throw new InvalidDataException("Invalid conquest stage");
                int dungeon=row[0];
                string stage=Read("aradadventure/dungeon/"+dungeon.ToString(CultureInfo.InvariantCulture)+".dgn");
                int power=client110?Scalar(stage,"antievilvalue",0):Required(stage,"antievilvalue");
                int over=Required(stage,"over antievilvalue");
                if(power<0||over<power||!thresholds.TryGetValue(dungeon,out var rank)||!groups.TryGetValue(dungeon,out int group))
                    throw new InvalidDataException("Missing conquest stage limits or rank data");
                stages.Add(new(dungeon,row[1],row[2],stages.Count/2,row[3],row[4],row[5],row[6],row[7],power,over,rank,group));
            }
            if(stages.Count!=7||!stages[^1].Final)throw new InvalidDataException("Conquest zone requires seven stages");
            zones.Add(id,new(id,stages.ToImmutable(),Required(source,"max play dungeon"),
                Scalar(source,"hidden dungeon rate",0),Scalar(source,"hidden dungeon reward",0)));
        }
        var wait=Integers(Section(info,"conquer wait time"));
        if(zones.Count!=zoneCount||limits.Count!=2*zoneCount||wait.Length!=5||wait.Any(s=>s<=0))throw new InvalidDataException("Incomplete conquest calendar");

        var (attributes,classes)=ReadPartyAttributes(Read("etc/adventurersystem/adventurerexpeditionsystem.etc"),client110);
        return new(zones.ToImmutable(),limits.ToImmutable(),wait,attributes,classes,
            Required(ranks,"rank attribute"),Required(ranks,"rank antievil"),Required(ranks,"max rank per min"),Required(ranks,"rank per min"));
    }

    internal static (ImmutableArray<byte>,ImmutableDictionary<(byte,byte),ImmutableArray<byte>>) ReadPartyAttributes(string expeditions,bool client110=false)
    {
        static string[] Tokens(string source)=>Regex.Matches(source,@"`[^`]*`|[^\s`]+").Select(m=>m.Value).ToArray();
        var names=Tokens(Section(expeditions,"attribute data")).Chunk(client110?5:4).ToDictionary(row=>row[1],row=>byte.Parse(row[0],CultureInfo.InvariantCulture));
        var attributes=Blocks(Section(expeditions,"attribute group"),"group").Select(Tokens).Single(row=>row[0]=="`[ALL RANDOM]`")
            .Skip(1).Select(name=>names[name]).Distinct().ToImmutableArray();
        var classes=ImmutableDictionary.CreateBuilder<(byte,byte),ImmutableArray<byte>>();
        var rows=Tokens(Section(expeditions,"character attribute"));
        for(int i=0;i<rows.Length;)
        {
            byte job=byte.Parse(rows[i++],CultureInfo.InvariantCulture),grow=byte.Parse(rows[i++],CultureInfo.InvariantCulture);
            int type=int.Parse(rows[i++],CultureInfo.InvariantCulture);
            var options=ImmutableArray.CreateBuilder<byte>();
            while(i<rows.Length&&rows[i].StartsWith('`'))options.Add(names[rows[i++]]);
            if(type==2)classes.Add((job,grow),options.ToImmutable());
        }
        if(attributes.Length<5||classes.Count==0)throw new InvalidDataException("Incomplete Arad party attributes");
        return (attributes,classes.ToImmutable());
    }

    private static int Required(string source,string tag)=>Scalar(source,tag,0) is >0 and var value?value
        :throw new InvalidDataException("Missing positive conquest field "+tag);
}
