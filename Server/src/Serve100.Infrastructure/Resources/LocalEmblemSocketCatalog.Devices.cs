using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalEmblemSocketCatalog
{
    private readonly Dictionary<uint,LocalItemTemplate?> _devices=[];

    public bool IsEquipmentSocketDevice(LocalItemTemplate template)
    {
        lock(_gate)
        {
            if(!_devices.TryGetValue(template.TemplateId,out var device))
            {
                _stackableIndex??=provider.ReadCommerceIndex("stackable");
                if(!_stackableIndex.Entries.TryGetValue(template.TemplateId,out string? path))return false;
                string text=_resources.Text(path);
                var script=new GiftResourceScript(text);
                if(script.Section("stackable type")=="`[etc]` 0"&&script.Section("action type")=="`[add equipment socket]`"
                    &&script.Fields.Count(field=>field.Name=="/action type")==1
                    &&script.Section("action usable place") is "" or "`[seria room]` `[village]` `[dont use assult]`"
                    &&script.Fields.All(field=>field.Name is "name" or "explain" or "flavor text" or "grade" or "rarity"
                        or "usable job" or "/usable job" or "attach type" or "minimum level" or "weight" or "price" or "value"
                        or "icon" or "icon mark" or "stackable type" or "move wav" or "expiration date" or "stack limit"
                        or "action type" or "/action type" or "action usable place" or "/action usable place"
                        or "item category" or "/item category" or "need material" or "/need material" or "purchase limit"
                        or "/purchase limit" or "hide booster info"))
                    device=LocalPvfGiftItemTemplates.Parse(template.TemplateId,false,text,_resources.Hash(path));
                _devices.Add(template.TemplateId,device);
            }
            return device is not null&&template.ResourceHash==device.ResourceHash&&template.Kind==device.Kind
                &&template.MinimumLevel==device.MinimumLevel&&template.UsableJobs==device.UsableJobs
                &&template.ResourceExpiration==device.ResourceExpiration;
        }
    }
}
