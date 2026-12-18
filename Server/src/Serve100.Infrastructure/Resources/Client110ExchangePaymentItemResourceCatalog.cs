using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public static class Client110ExchangePaymentItemResourceCatalog
{
    public const string ResourcePath = "live/else/chn/common/package/change/exchangepaymentitemevent.cos";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2);

    public static Client110ExchangePaymentItemCatalog Load(PvfResourceProvider resources, LocalPvfItemTemplates templates)
    {
        ArgumentNullException.ThrowIfNull(resources);
        ArgumentNullException.ThrowIfNull(templates);
        string text = resources.ReadText(ResourcePath, 256 * 1024);
        return Parse(text, id =>
        {
            templates.Prepare([id]);
            return templates.Get(id) ?? templates.GetGm(id)
                ?? throw new InvalidDataException($"Exchange payment item reward '{id}' has no supported template");
        });
    }

    public static Client110ExchangePaymentItemCatalog Parse(string text, Func<uint, LocalItemTemplate> resolve)
    {
        ArgumentNullException.ThrowIfNull(resolve);
        if (string.IsNullOrWhiteSpace(text) || text.Length > 256 * 1024)
            throw new InvalidDataException("Exchange payment item resource text is empty or exceeds bound");

        string cleaned = text.Replace("\0", "");
        uint rewardItemId = checked((uint)SingleInt(cleaned, "reward item index"));
        uint shopId = checked((uint)SingleInt(cleaned, "item shop index"));
        string tableBody = Section(cleaned, "exchange table");

        var numbers = Regex.Matches(tableBody, @"-?\d+", RegexOptions.CultureInvariant, Timeout)
            .Select(m => long.Parse(m.Value, CultureInfo.InvariantCulture))
            .ToArray();
        if (numbers.Length == 0 || numbers.Length % 2 != 0)
            throw new InvalidDataException("Exchange payment item table must contain positive (itemId, count) pairs");

        var rates = ImmutableDictionary.CreateBuilder<uint, uint>();
        for (int i = 0; i < numbers.Length; i += 2)
        {
            if (numbers[i] <= 0 || numbers[i] > uint.MaxValue || numbers[i + 1] <= 0 || numbers[i + 1] > uint.MaxValue)
                throw new InvalidDataException("Exchange payment item table contains invalid item id or ratio");
            uint itemId = (uint)numbers[i];
            uint ratio = (uint)numbers[i + 1];
            if (!rates.TryAdd(itemId, ratio))
                throw new InvalidDataException($"Duplicate exchange payment item id '{itemId}'");
        }

        var rewardTemplate = resolve(rewardItemId);
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(cleaned)));
        return new Client110ExchangePaymentItemCatalog(rewardTemplate, shopId, rates.ToImmutable(), hash);
    }

    private static long SingleInt(string text, string tag)
    {
        var match = Regex.Match(text, $@"\[{Regex.Escape(tag)}\]\s*(-?\d+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Timeout);
        if (!match.Success)
            throw new InvalidDataException($"Missing required exchange payment item tag '[{tag}]'");
        return long.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
    }

    private static string Section(string text, string tag)
    {
        var match = Regex.Match(text, $@"\[{Regex.Escape(tag)}\]([\s\S]*?)\[/{Regex.Escape(tag)}\]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Timeout);
        if (!match.Success)
            throw new InvalidDataException($"Missing required exchange payment item section '[{tag}]'");
        return match.Groups[1].Value;
    }
}
