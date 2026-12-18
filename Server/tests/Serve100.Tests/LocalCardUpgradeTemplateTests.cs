using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class LocalCardUpgradeTemplateTests
{
    public static Task ExistingAcquisitionTemplates()
    {
        string pvf = Environment.GetEnvironmentVariable("SERVE100_SELECTION_PVF_PATH")
            ?? Path.Combine(Program.Root, "Data", "Pvf", "Script.pvf");
        string profile = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(pvf))!, "Client100Profile.json");
        using var provider = new PvfResourceProvider(pvf, profile);
        var legacy = new LocalPvfItemTemplates(provider);
        var prepared = new LocalPvfItemTemplates(provider);
        uint[] candidates = [10305193, 490013779, 490010668, 490015860, 490021186];
        uint[] unsupported = [2600479, 490013978, 490019398, 10089953];
        prepared.Prepare([.. candidates, .. unsupported, 10312955]);
        var stackable = provider.ReadCommerceIndex("stackable").Entries;
        foreach (uint id in candidates)
        {
            legacy.PrepareGm(id);
            var expected = legacy.GetGm(id) ?? throw new InvalidDataException($"Legacy acquisition is missing card {id}");
            var actual = prepared.Get(id) ?? throw new InvalidDataException($"Ordinary preparation is missing card {id}");
            if (actual != expected || actual.Kind != LocalItemKind.Stackable || actual.FirstBagSlot != 233)
                throw new InvalidDataException($"Ordinary preparation changes the existing acquisition template for card {id}");
            if (id is 10305193 or 490013779 or 490010668)
            {
                var gift = LocalPvfGiftItemTemplates.Parse(id, false,
                    provider.ReadText(stackable[id], 1024 * 1024), expected.ResourceHash);
                if (actual != gift)
                    throw new InvalidDataException($"Ordinary preparation changes the gift template for card {id}");
            }
        }
        if (prepared.Get(10312955) is not { MonsterCard: true, AccountAfterFirstTrade: true }
            || unsupported.Any(id => prepared.Get(id) is not null))
            throw new InvalidDataException("Ordinary preparation changes the pinned card or admits a synthesizer or unverified trade shape");
        return Task.CompletedTask;
    }
}
