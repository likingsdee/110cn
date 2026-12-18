using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Serve100.Game;

namespace Serve100.Host;

public static partial class GmWebCommand
{
    private static void MapWeiyang(WebApplication app, GmWebCatalog catalog, string? source)
        => app.MapGet("/api/s9a1/weiyang", () => Results.Json(new
        {
            ready = catalog.WeiyangReady,
            sourceIdentity = source,
            templates = catalog.WeiyangTemplates,
            error = catalog.WeiyangReady ? null : "当前索引未包含未央定制资料，请重新生成索引"
        }));

    internal static string? WeiyangRequestError(GmWebGrantRequest request, IReadOnlyList<GmWebWeiyangTemplate> templates)
    {
        if (request.Count is < 1 or > 100 || request.Weiyang?.State is not { } state)
            return "定制邮件需要完整词条，每个角色可发送 1–100 件";
        var template = templates.SingleOrDefault(row => row.TemplateId == request.TemplateId);
        if (template is null) return "此模板不支持未央定制邮件";
        LocalWeiyangOddOption?[] options = [state.First, state.Second, state.Third, state.Fourth];
        for (int index = 0; index < options.Length; index++)
        {
            if (index >= template.Slots.Length)
            {
                if (options[index] is not null) return "词条数量与所选模板不符";
                continue;
            }
            var option = options[index]; var slot = template.Slots[index];
            if (option is null) return "请填写所选模板的全部词条";
            var definition = slot.Options.SingleOrDefault(row => row.TypeId == option.TypeId);
            if (option.MountingId != slot.MountingId || definition is null || option.Value == 0
                || option.Value < definition.Minimum || option.Value > definition.Maximum)
                return "词条类型、颜色或数值超出所选模板允许范围";
        }
        return null;
    }
}
