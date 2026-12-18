using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed class LocalGuildCargoCatalog:ILocalGuildCargoPolicy
{
    private readonly PvfResourceProvider _resources;
    private readonly ILocalPlayerMailPolicy _mail;
    private readonly ImmutableArray<byte> _unavailableRarity;
    private ImmutableDictionary<uint,(string Hash,bool Allowed)> _prepared=ImmutableDictionary<uint,(string,bool)>.Empty;
    private readonly object _gate=new();
    public ushort InitialCapacity {get;}
    public ushort MaximumCapacity {get;}
    public LocalGuildCargoCatalog(PvfResourceProvider resources,ILocalPlayerMailPolicy mail)
    {
        _resources=resources;_mail=mail;string text=resources.ReadText("etc/guild.etc",1024*1024);
        string limit=CommerceResourceTexts.Section(text,"guild cargo size limit").Trim();
        string[] tiers=CommerceResourceTexts.Section(text,"guild storage upgrade info").Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        if(!ushort.TryParse(limit,NumberStyles.None,CultureInfo.InvariantCulture,out ushort maximum)||maximum is 0 or >(ushort)short.MaxValue
            ||tiers.Length<5||tiers.Length%5!=0||!ushort.TryParse(tiers[0],out ushort first)||first==0||first>maximum)
            throw new InvalidDataException("Guild cargo resource capacity table is absent or invalid");
        InitialCapacity=first;MaximumCapacity=maximum;
        var flags=CommerceResourceTexts.Section(text,"guild cargo unavailable equipment rarity grade").Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        if(flags.Length is <1 or >32||flags.Any(s=>s is not ("0" or "1")))throw new InvalidDataException("Guild cargo rarity qualification is invalid");
        _unavailableRarity=flags.Select(byte.Parse).ToImmutableArray();
    }
    public void Prepare(IEnumerable<LocalItemAsset> rows)
    {
        lock(_gate)
        {
            var next=_prepared.ToBuilder();
            foreach(var row in rows.GroupBy(r=>r.Template.TemplateId).Select(g=>g.First()))
            {
                if(next.ContainsKey(row.Template.TemplateId))continue;
                var template=row.Template;bool allowed=false;
                if(template.Kind==LocalItemKind.Stackable)allowed=true;
                else if(template.Kind is LocalItemKind.Weapon or LocalItemKind.Equipment)
                {
                    var index=_resources.ReadCommerceIndex("equipment");
                    if(index.Entries.TryGetValue(template.TemplateId,out string? path))
                    {
                        string script=_resources.ReadText(path,1024*1024);
                        string rarity=CommerceResourceTexts.Section(script,"rarity").Trim();
                        if(int.TryParse(rarity,NumberStyles.None,CultureInfo.InvariantCulture,out int grade)&&grade>=0&&grade<_unavailableRarity.Length)
                            allowed=_unavailableRarity[grade]==0&&string.Equals(template.ResourceHash,_resources.Probe(path).Sha256,StringComparison.Ordinal);
                    }
                }
                next.Add(template.TemplateId,(template.ResourceHash,allowed));
            }
            _prepared=next.ToImmutable();
        }
    }
    public bool CanStore(LocalItemAsset row)
    {
        var metadata=_prepared.GetValueOrDefault(row.Template.TemplateId);
        var rule=_mail.Attachment(row.Template.TemplateId);
        return metadata.Allowed&&metadata.Hash==row.Template.ResourceHash&&rule is {Rule:LocalMailAttachmentRule.Free,LifetimeRestricted:false}
            &&rule.ResourceHash==row.Template.ResourceHash&&row.Location==0&&!LocalSharedMaterialRules.IsShared(row)
            &&!row.Template.FateCollection&&!row.Template.AccountCommonInventory&&!row.Template.PetConsumable
            &&row.Template.TradePolicy is null&&row.Attributes.TradeState is null&&!row.Template.AccountAfterFirstTrade
            &&row.Template.ResourceExpiration is null&&row.Template.RelativeLifetimeSeconds==0
            &&!row.Template.DailyDeletion&&row.Template.WeeklyDeletionDay is null&&!row.Template.FatigueTimeMonthlyDeletion
            &&!row.Attributes.Locked&&row.Attributes.ExpiresAt is null&&row.Attributes.Binding==0&&row.Detail.IsEmpty
            &&row.Raw119.Length==119&&row.Raw119[13]==0&&row.Raw119[89]==0;
    }
}
