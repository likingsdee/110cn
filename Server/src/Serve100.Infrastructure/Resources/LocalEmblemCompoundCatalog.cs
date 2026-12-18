using System.Collections.Immutable;
using Serve100.Game;
namespace Serve100.Infrastructure.Resources;
public sealed class LocalEmblemCompoundCatalog(PvfResourceProvider provider,LocalPlayerMailPolicy carrying):ILocalEmblemCompoundCatalog
{
    private readonly CommerceResourceTexts resources=new(provider);
    private readonly object gate=new();
    private readonly Dictionary<uint,LocalEmblemCompoundSource> sources=[];
    private ImmutableDictionary<(int Grade,int Count),LocalEmblemCompoundDefinition> recipes=ImmutableDictionary<(int,int),LocalEmblemCompoundDefinition>.Empty;
    public LocalEmblemCompoundSource? Source(uint id){lock(gate)return sources.GetValueOrDefault(id);}
    public LocalEmblemCompoundDefinition? Recipe(int grade,int count){lock(gate)return recipes.GetValueOrDefault((grade,count));}
    public void Prepare(IEnumerable<uint> ids)
    {
        lock(gate)
        {
            if(recipes.Count==0)LoadRecipes();
            foreach(uint id in ids.Distinct())
            {
                if(sources.ContainsKey(id))continue;if(sources.Count>=32768)throw new InvalidDataException("Emblem input catalog exceeds capacity");
                string path=resources.Resolve("stackable",id),text=resources.Text(path);var script=new GiftResourceScript(text);
                var grade=GiftResourceScript.Integers(script.Section("grade"));
                var template=LocalPvfGiftItemTemplates.Parse(id,false,text,resources.Hash(path));
                if(script.Section("stackable type")!="`[avatar emblem]` 0"||grade.Length!=1||!LocalEmblemRules.IsEmblem(template))throw new InvalidDataException("Compound input is not an emblem");
                sources.Add(id,new(template,checked((int)grade[0])));
            }
        }
    }
    private void LoadRecipes()
    {
        var config=new GiftResourceScript(resources.Text("etc/emblemcompound_chn.etc"));
        var rows=GiftResourceScript.Integers(config.Section("emblem compound info"));
        var roots=new Dictionary<(int,int),uint>();
        for(int at=0;at<rows.Length;)
        {
            int grade=checked((int)rows[at++]);if(at>=rows.Length)throw new InvalidDataException("Incomplete emblem recipe");
            int count=checked((int)rows[at++]);if(count is <2 or >5||at+count-1>rows.Length)throw new InvalidDataException("Invalid emblem recipe count");
            for(int i=0;i<count-1;i++)if(!roots.TryAdd((grade,i+2),rows[at++]))throw new InvalidDataException("Repeated emblem recipe");
        }
        if(roots.Count==0)throw new InvalidDataException("No emblem compound recipes");
        var nodes=ImmutableDictionary.CreateBuilder<uint,LocalEmblemCompoundNode>();var visiting=new HashSet<uint>();
        void Load(uint id,int depth)
        {
            if(visiting.Contains(id)||depth>8||nodes.Count>=32768)throw new InvalidDataException("Cyclic or oversized emblem reward graph");
            if(nodes.ContainsKey(id))return;visiting.Add(id);
            string path=resources.Resolve("stackable",id),text=resources.Text(path);var script=new GiftResourceScript(text);
            if(LocalPvfRandomGiftPools.IsRandomType(script.Section("stackable type")))
            {
                var fields=script.Fields;int first=fields.ToList().FindIndex(f=>f.Name=="booster info"),last=fields.ToList().FindIndex(f=>f.Name=="/booster info");
                if(first<0||last<=first)throw new InvalidDataException("Incomplete emblem booster");
                var pools=LocalPvfRandomGiftPools.Parse(fields.Skip(first+1).Take(last-first-1).ToArray(),(reward,count,_)=>{Load(reward,depth+1);return new(reward,count,nodes[reward].Leaf);},isClient110:resources.BudgetPolicy.IsClient110);
                nodes.Add(id,new(null,pools));
            }
            else
            {
                // CHN same-grade outcomes also award emblem fragments as material.
                if(script.Section("stackable type") is not ("`[avatar emblem]` 0" or "`[material]` 0"))throw new InvalidDataException("Unsupported emblem compound reward: "+id);
                var leaf=LocalPvfGiftItemTemplates.Parse(id,false,text,resources.Hash(path));carrying.Prepare([id]);_=carrying.ItemWeight(id);nodes.Add(id,new(leaf,[]));
            }
            visiting.Remove(id);
        }
        foreach(uint id in roots.Values.Distinct())Load(id,0);
        var frozen=nodes.ToImmutable();recipes=roots.ToImmutableDictionary(r=>r.Key,r=>new LocalEmblemCompoundDefinition(r.Value,frozen));
    }
}
