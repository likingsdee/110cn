using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed class LocalAbsoluteAvatarCatalog:ILocalAbsoluteAvatarCatalog
{
    private readonly CommerceResourceTexts _resources;
    private readonly LocalAvatarCompoundCatalog _inputs;
    private readonly object _gate=new();
    private readonly Dictionary<(byte,uint),LocalAbsoluteAvatarDefinition> _definitions=[];
    private ImmutableDictionary<uint,ImmutableDictionary<byte,ushort>>? _abilities;
    private static readonly string[] Jobs=["swordman","fighter","gunner","mage","priest","at gunner","thief","at fighter","at mage","demonic swordman","creator mage","at swordman","knight","demonic lancer","at priest","gun blader","archer"];
    private static readonly (string Name,ushort Slot)[] Parts=[("hat",0),("hair",1),("face",2),("coat",3),("pants",4),("shoes",5),("neck",6),("belt",7)];
    public LocalAbsoluteAvatarCatalog(PvfResourceProvider resources,LocalAvatarCompoundCatalog inputs){_resources=new(resources);_inputs=inputs;}
    public LocalAbsoluteAvatarDefinition? Definition(byte job,uint source){lock(_gate)return _definitions.GetValueOrDefault((job,source));}
    public LocalAvatarCompoundInput? Input(uint id)=>_inputs.Input(id);
    public void Prepare(byte job,uint source,IEnumerable<uint> inputs)
    {
        if(job>=Jobs.Length)throw new InvalidDataException("Absolute compound job is invalid");
        _inputs.Prepare(job,inputs);
        lock(_gate)
        {
            if(_definitions.ContainsKey((job,source)))return;
            if(_definitions.Count>=1024)throw new InvalidDataException("Absolute compound prepared catalog exceeds its bound");
            string path=_resources.Resolve("stackable",source),text=_resources.Text(path);
            var script=new GiftResourceScript(text);
            var action=Regex.Match(script.Section("action type"),@"^`\[absolute bind cube\]`\s+(\d+)\s+(4|8)\s+([12])\s+0\s+0$",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
            if(script.Section("stackable type")!="`[etc]` 0"||!action.Success)throw new InvalidDataException("Source is not the matched absolute bind cube family");
            uint group=uint.Parse(action.Groups[1].Value,CultureInfo.InvariantCulture);
            byte count=byte.Parse(action.Groups[2].Value,CultureInfo.InvariantCulture),grade=byte.Parse(action.Groups[3].Value,CultureInfo.InvariantCulture);
            var template=LocalPvfGiftItemTemplates.Parse(source,false,text,_resources.Hash(path));
            string table=_resources.Text("etc/chn_absolute_bind_cube.etc");
            var groups=Regex.Matches(table,@"\[absolute bind cube\]\s*(\d+)\s*\[absolute bind plus rare\](.*?)\[/absolute bind plus rare\]\s*\[/absolute bind cube\]",RegexOptions.Singleline|RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
            var selected=groups.Cast<Match>().SingleOrDefault(x=>uint.Parse(x.Groups[1].Value,CultureInfo.InvariantCulture)==group)
                ??throw new InvalidDataException("Absolute compound generation is absent");
            var jobRows=Regex.Matches(selected.Groups[2].Value,@"`\[([^\]]+)\]`(.*?)(?=`\[|$)",RegexOptions.Singleline|RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
            var jobRow=jobRows.Cast<Match>().SingleOrDefault(x=>x.Groups[1].Value==Jobs[job])??throw new InvalidDataException("Absolute compound generation does not support this job");
            _abilities??=LocalCashAvatarCatalog.ParseAbilityCases(_resources.Text("skill/abilitydatas.dat"));
            var products=ImmutableArray.CreateBuilder<LocalAvatarBoxProduct>();
            foreach(var part in Parts)
            {
                var idRow=Regex.Match(jobRow.Groups[2].Value,"`"+part.Name+@"`\s+(\d+)",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
                if(!idRow.Success)throw new InvalidDataException("Absolute compound part is absent");
                uint id=uint.Parse(idRow.Groups[1].Value,CultureInfo.InvariantCulture);string outputPath=_resources.Resolve("equipment",id);
                var product=LocalPvfGiftSpecialResources.Parse(id,_resources.Text(outputPath),_resources.Hash(outputPath),3,cases:_abilities);
                if(product.Template.Kind!=LocalSpecialItemKind.Avatar||product.Template.WornSlot!=part.Slot||!LocalItemRules.PermitsJob(product.Template.UsableJobs,job)
                    ||product.ResourcePeriod!=0||product.Template.ResourceExpiration is not null||product.Template.RelativeLifetimeSeconds!=0)
                    throw new InvalidDataException("Absolute compound product differs from its frozen permanent part/job");
                products.Add(new(product.Template,product.Abilities){Model=3,AttachType=product.AttachType});
            }
            _definitions.Add((job,source),new(template,count,grade,products.ToImmutable()));
        }
    }
}
