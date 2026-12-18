using System.Collections.Immutable;
using Serve100.Game;
namespace Serve100.Infrastructure.Resources;

public sealed class LocalRuneSynthesisCatalog:ILocalRuneSynthesisCatalog
{
    private static readonly ImmutableArray<(uint Id,byte Group)> PortableTickets=
        [(10317914,0),(10318034,0),(490022743,0),(490022750,1),(10317913,2),(10318035,2)];
    private static readonly HashSet<string> TicketFields=
        ["name","explain","flavor text","grade","rarity","usable job","/usable job","attach type","minimum level",
            "icon","icon mark","stackable type","move wav","expiration date","action type","/action type",
            "action usable place","/action usable place","need material","/need material","purchase limit","/purchase limit"];
    private readonly CommerceResourceTexts _resources;
    private readonly LocalCommerceCatalog? _commerce;
    private ImmutableDictionary<(byte,byte,uint),LocalRuneSynthesisRecipe> _recipes=ImmutableDictionary<(byte,byte,uint),LocalRuneSynthesisRecipe>.Empty;
    private ImmutableDictionary<uint,LocalRuneSynthesisTicket> _tickets=ImmutableDictionary<uint,LocalRuneSynthesisTicket>.Empty;
    public ImmutableArray<LocalRuneGiftCandidate> Candidates {get;private set;}=[];
    public LocalRuneSynthesisCatalog(PvfResourceProvider provider,LocalCommerceCatalog? commerce=null){_resources=new(provider);_commerce=commerce;}
    public void RequireAccess(LocalCharacter character,byte group)
        =>(_commerce??throw new InvalidDataException("Rune synthesis NPC policy is unavailable")).RequireRuneSynthesis(character,group);
    public void RequirePortableAccess(LocalCharacter character)
        =>(_commerce??throw new InvalidDataException("Portable rune synthesis town policy is unavailable")).RequirePortableRuneSynthesis(character);
    internal LocalRuneSynthesisCatalog(CommerceResourceTexts resources)=>_resources=resources;
    public LocalRuneSynthesisRecipe? Recipe(byte group,byte mode,uint rarity)=>_recipes.GetValueOrDefault((group,mode,rarity));
    public LocalRuneSynthesisTicket? Ticket(uint template)=>_tickets.GetValueOrDefault(template);
    public IEnumerable<LocalItemTemplate> TicketTemplates=>_tickets.Values.Select(ticket=>ticket.Template);
    public void Prepare()
    {
        var recipes=Parse(_resources.Text("etc/runesystem.etc"));
        var gifts=new LocalRuneGiftCatalog(_resources);
        var candidates=gifts.PrepareSynthesisCandidates();
        foreach(var rule in recipes.Values)
            if(!candidates.Any(p=>p.Group==rule.Group&&p.Rarity==rule.Rarity)
                ||rule.UpgradeChance>0&&!candidates.Any(p=>p.Group==rule.Group&&p.Rarity==rule.Rarity+1))
                throw new InvalidDataException("Rune synthesis table references an incomplete candidate grade");
        var tickets=ImmutableDictionary.CreateBuilder<uint,LocalRuneSynthesisTicket>();
        foreach(var (id,group) in PortableTickets)
        {
            if(_resources.TryResolve("stackable",id) is not {} path)continue;
            string definition=_resources.Text(path);
            if(ParseTicket(id,group,definition,_resources.Hash(path)) is {} ticket)tickets.Add(id,ticket);
        }
        Candidates=candidates;_recipes=recipes;_tickets=tickets.ToImmutable();
    }
    private static LocalRuneSynthesisTicket? ParseTicket(uint id,byte group,string definition,string hash)
    {
        var script=new GiftResourceScript(definition);
        if(script.Fields.Any(field=>!TicketFields.Contains(field.Name))
            ||script.Section("stackable type")!="`[town and dungeon]` 0"
            ||script.Section("action type")!=$"`[portable compound rune]` {group}"
            ||script.Section("action usable place")!="`[village]` `[seria room]`"
            ||!Closed("action type")||!Closed("action usable place")||!Closed("usable job"))
            return null;
        // Purchase materials and purchase limits belong to checkout. The portable action
        // replaces the recipe's gold with exactly one ticket and uses the same material recipe.
        var template=LocalPvfGiftItemTemplates.Parse(id,false,definition,hash);
        return new(template,group);

        bool Closed(string name)
        {
            var fields=script.Fields;
            for(int i=0;i+1<fields.Count;i++)
                if(fields[i].Name==name&&fields[i+1].Name=="/"+name&&fields[i+1].Value.Length==0)
                    return fields.Count(field=>field.Name=="/"+name)==1;
            return false;
        }
    }
    internal static ImmutableDictionary<(byte,byte,uint),LocalRuneSynthesisRecipe> Parse(string text)
    {
        var result=ImmutableDictionary.CreateBuilder<(byte,byte,uint),LocalRuneSynthesisRecipe>();
        var rows=new GiftResourceScript(text).Fields;
        for(int at=0;at<rows.Count;at++)
        {
            if(rows[at].Name!="compound info")continue;
            if(at+1>=rows.Count||rows[at+1].Name!="/compound info"||rows[at+1].Value.Length!=0)
                throw new InvalidDataException("Rune synthesis rule is unclosed");
            var values=GiftResourceScript.Integers(rows[at].Value);
            if(values.Length<7||(values.Length-2)%5!=0||values[0]>2||values[1]>1)
                throw new InvalidDataException("Rune synthesis rule grammar is unsupported");
            byte group=(byte)values[0],mode=(byte)values[1];
            for(int i=2;i<values.Length;i+=5)
            {
                if(values[i]>3||group!=0&&values[i]<2||values[i+1]!=3||values[i+2]>int.MaxValue
                    ||values[i+3]>10000||values[i+4]>10000||values[i]==3&&values[i+3]!=0)
                    throw new InvalidDataException("Rune synthesis grade, count, fee or probability is unsupported");
                var recipe=new LocalRuneSynthesisRecipe(group,mode,(byte)values[i],values[i+1],values[i+2],values[i+3],values[i+4]);
                if(!result.TryAdd((group,mode,values[i]),recipe))throw new InvalidDataException("Rune synthesis rule is duplicated");
            }
        }
        if(result.Count==0)throw new InvalidDataException("Rune synthesis rules are missing");
        return result.ToImmutable();
    }
}
