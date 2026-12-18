using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

// Verified references, not a claim that every event stone in the original
// server is covered. No substitution table was found in the targeted entry,
// hell-party, server-parameter or limited-item resources of this PVF.
public static class LocalWisdomMaterialCatalog
{
    public static readonly ImmutableArray<uint> Sources=[LocalWisdomRules.Ticket,490018956,490705624];

    /// <summary>110CN Script.pvf 中除基础 3 种外的全部 [活动]/[期限]时间引导石模板 ID（共 107 种）。</summary>
    public static readonly ImmutableArray<uint> Client110ExtraTimeGuideStoneIds=
    [
        10319281u, 490014346u, 490014359u, 490014382u, 490014502u, 490014553u, 490014577u, 490014579u,
        490014608u, 490014609u, 490014610u, 490014611u, 490014612u, 490014613u, 490014726u, 490014735u,
        490014778u, 490016154u, 490016281u, 490016304u, 490016305u, 490016306u, 490016307u, 490016308u,
        490016309u, 490016310u, 490016311u, 490016312u, 490016313u, 490016314u, 490016315u, 490016542u,
        490016796u, 490016800u, 490016839u, 490017759u, 490018322u, 490018532u, 490018536u, 490018540u,
        490018705u, 490018946u, 490018947u, 490018948u, 490018949u, 490018950u, 490018951u, 490018952u,
        490018953u, 490018954u, 490018955u, 490019981u, 490020640u, 490020680u, 490020754u, 490021143u,
        490021232u, 490021321u, 490021740u, 490021741u, 490021774u, 490022032u, 490022159u, 490022513u,
        490022559u, 490022995u, 490023434u, 490023487u, 490023488u, 490023489u, 490023490u, 490023491u,
        490023492u, 490023640u, 490023697u, 490023775u, 490024519u, 490024535u, 490024536u, 490024537u,
        490024538u, 490024539u, 490024540u, 490024541u, 490024542u, 490024543u, 490024544u, 490024545u,
        490025126u, 490025793u, 490026507u, 490026618u, 490705526u, 490705561u, 490705640u, 490705660u,
        490706031u, 490706292u, 490706640u, 490707008u, 490708185u, 490709084u, 490709114u, 490709463u,
        490709797u, 490710167u, 490710429u
    ];

    public static ImmutableArray<uint> PrepareClient110ExtraStones(PvfResourceProvider resources)
    {
        if(!resources.BudgetPolicy.IsClient110)return default;
        var index=resources.ReadIndex("stackable",resources.BudgetPolicy.MaxListBytes);
        var builder=ImmutableArray.CreateBuilder<uint>();
        foreach(uint id in Client110ExtraTimeGuideStoneIds)
            if(index.Entries.ContainsKey(id))builder.Add(id);
        return builder.ToImmutable();
    }

    public static ImmutableArray<LocalWisdomMaterial> Prepare(PvfResourceProvider resources)
    {
        var index=resources.ReadIndex("stackable",1048576);
        var result=Sources.Select(id=>
        {
            if(!index.Entries.TryGetValue(id,out string? path))
                throw new InvalidDataException("Wisdom material has no stackable index source");
            return Parse(id,resources.ReadText(path,1048576),resources.Probe(path).Sha256);
        }).ToImmutableArray();
        Validate(result);
        return result;
    }

    internal static LocalWisdomMaterial Parse(uint id,string definition,string hash)
    {
        if(!Sources.Contains(id)||!ValidHash(hash))
            throw new InvalidDataException("Wisdom material is outside its verified resource references");
        var script=new GiftResourceScript(definition);
        bool limited=id!=LocalWisdomRules.Ticket;
        string explain=script.Section("explain");
        if(script.Section("stackable type")!="`[material]` 0"||script.Section("attach type")!="`[trade]`"
            ||script.Section("minimum level")!="1"||!explain.Contains("智慧的引导",StringComparison.Ordinal)
            ||script.Fields.Any(field=>field.Name=="stack in account common item inventory")
            ||limited&&(!explain.Contains("混用",StringComparison.Ordinal)||!explain.Contains("临近删除时间",StringComparison.Ordinal)))
            throw new InvalidDataException("Wisdom material lacks its ordinary stone classification and admission use");
        var template=LocalPvfGiftItemTemplates.Parse(id,false,definition,hash);
        if(template.Kind!=LocalItemKind.Stackable||template.AccountCommonInventory||template.FateCollection
            ||(!LocalFixedExpirationPolicy.DisableFixedExpirations?template.ResourceExpiration.HasValue!=limited:!limited&&template.ResourceExpiration.HasValue)
            ||template.RelativeLifetimeSeconds!=0
            ||template.DailyDeletion||template.WeeklyDeletionDay is not null||template.FatigueTimeMonthlyDeletion)
            throw new InvalidDataException("Wisdom material expiration or inventory source differs from its verified reference");
        return new(id,hash);
    }

    internal static void Validate(ImmutableArray<LocalWisdomMaterial> materials)
    {
        if(materials.IsDefault||materials.Length!=Sources.Length||!materials.Select(row=>row.Item).SequenceEqual(Sources)
            ||materials.Any(row=>!ValidHash(row.ResourceHash)))
            throw new InvalidDataException("Wisdom materials require all three distinct frozen resource sources");
    }
    private static bool ValidHash(string hash)=>hash is {Length:64}&&hash.All(Uri.IsHexDigit);
}
