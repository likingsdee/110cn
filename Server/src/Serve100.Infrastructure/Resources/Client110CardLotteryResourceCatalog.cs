using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public static class Client110CardLotteryResourceCatalog
{
    public const string ResourcePath = "live/else/chn/2023/0921_packageevent/chn_cardlottery.cos";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2);

    public static Client110CardLotteryCatalog Load(PvfResourceProvider resources, LocalPvfItemTemplates templates)
    {
        string text = resources.ReadText(ResourcePath, 1024 * 1024);
        return Parse(text, id =>
        {
            templates.Prepare([id]);
            return templates.Get(id) ?? templates.GetGm(id)
                ?? throw new InvalidDataException($"Card lottery item '{id}' has no supported template");
        });
    }

    public static Client110CardLotteryCatalog Parse(string text, Func<uint, LocalItemTemplate> resolve)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 1024 * 1024)
            throw new InvalidDataException("Card lottery resource text is empty or exceeds bound");

        string cleaned = text.Replace("\0", "");
        string normalSection = Section(cleaned, "normal game info");
        uint normalTicketId = checked((uint)SingleInt(normalSection, "ticket item index"));
        int specialSetIndex = SingleInt(normalSection, "special card set index");
        string specialSection = Section(normalSection, "special card set info");
        var specialCards = ParseCardList(Section(specialSection, "card list"));
        int specialJokerProb = SingleInt(specialSection, "joker card prob");
        int specialJokerMax = SingleInt(specialSection, "joker card max count");
        var specialJokerReward = ParseReward(FieldLine(specialSection, "joker card reward"), resolve);

        string hiddenSection = Section(cleaned, "hidden game info");
        uint hiddenTicketId = checked((uint)SingleInt(hiddenSection, "ticket item index"));
        int hiddenProb = SingleInt(hiddenSection, "hidden game prob");

        string missionListSection = Section(cleaned, "mission info list");
        var missions = ImmutableArray.CreateBuilder<Client110CardLotteryMission>();
        int mIdx = 0;
        foreach (Match m in Regex.Matches(missionListSection, @"(?s)\[mission info\](.*?)\[/mission info\]", RegexOptions.None, Timeout))
        {
            string body = m.Groups[1].Value;
            string mType = FieldLine(body, "mission type").Trim().Trim('`');
            int condition = SingleInt(body, "condition");
            int targetPoint = SingleInt(body, "target point");
            var reward = ParseReward(FieldLine(body, "reward"), resolve);
            missions.Add(new Client110CardLotteryMission(mIdx++, mType, condition, targetPoint, reward));
        }

        if (missions.Count != 2)
            throw new InvalidDataException($"Card lottery requires 2 missions, got {missions.Count}");

        string cardSetListSection = Section(cleaned, "card set list");
        var cardSets = ImmutableArray.CreateBuilder<Client110CardLotteryCardSet>(14);
        foreach (Match m in Regex.Matches(cardSetListSection, @"(?s)\[card set info\](.*?)\[/card set info\]", RegexOptions.None, Timeout))
        {
            string body = m.Groups[1].Value;
            int idx = SingleInt(body, "card set index");
            var cards = ParseCardList(Section(body, "card list"));
            int prob = SingleInt(body, "prob");
            int maxCount = SingleInt(body, "max count");
            var reward = ParseReward(FieldLine(body, "reward"), resolve);
            var hiddenReward = ParseReward(FieldLine(body, "hidden reward"), resolve);
            int jokerProb = SingleInt(body, "joker card prob");
            int jokerMax = SingleInt(body, "joker card max count");
            var jokerReward = ParseReward(FieldLine(body, "joker card reward"), resolve);
            int grade = SingleInt(body, "reward grade");

            if (idx != cardSets.Count || prob <= 0 || maxCount is <= 0 or > 255)
                throw new InvalidDataException($"Invalid card lottery card set definition at index {idx}");

            cardSets.Add(new Client110CardLotteryCardSet(
                idx,
                cards.Card1,
                cards.Card2,
                prob,
                (byte)maxCount,
                reward,
                hiddenReward,
                jokerProb,
                jokerMax,
                jokerReward,
                grade));
        }

        if (cardSets.Count != 14)
            throw new InvalidDataException($"Card lottery requires 14 card sets, got {cardSets.Count}");

        var specialSet = new Client110CardLotterySpecialSet(
            specialSetIndex,
            specialCards.Card1,
            specialCards.Card2,
            specialJokerProb,
            specialJokerMax,
            specialJokerReward);

        return new Client110CardLotteryCatalog(
            resolve(normalTicketId),
            resolve(hiddenTicketId),
            specialSetIndex,
            specialSet,
            hiddenProb,
            missions.ToImmutable(),
            cardSets.ToImmutable())
        {
            ResourceHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(cleaned)))
        };
    }

    private static (Client110CardLotteryCardType Card1, Client110CardLotteryCardType Card2) ParseCardList(string block)
    {
        var matches = Regex.Matches(block, @"`([^`]+)`", RegexOptions.None, Timeout);
        if (matches.Count != 2)
            throw new InvalidDataException($"Card lottery card list must contain 2 cards, got {matches.Count}");
        return (MapCardName(matches[0].Groups[1].Value), MapCardName(matches[1].Groups[1].Value));
    }

    private static Client110CardLotteryCardType MapCardName(string name) => name.Trim() switch
    {
        "normal_1" => Client110CardLotteryCardType.Normal1,
        "normal_2" => Client110CardLotteryCardType.Normal2,
        "normal_3" => Client110CardLotteryCardType.Normal3,
        "gold_1" => Client110CardLotteryCardType.Gold1,
        "gold_2" => Client110CardLotteryCardType.Gold2,
        "gold_3" => Client110CardLotteryCardType.Gold3,
        "gold_4" => Client110CardLotteryCardType.Gold4,
        "joker" => Client110CardLotteryCardType.Joker,
        _ => throw new InvalidDataException($"Unknown card lottery card type '{name}'")
    };

    private static Client110CardLotteryRewardSpec ParseReward(string line, Func<uint, LocalItemTemplate> resolve)
    {
        var nums = Regex.Matches(line, @"(?<![\w:])\d+(?![\w:])", RegexOptions.None, Timeout);
        if (nums.Count < 2
            || !uint.TryParse(nums[0].Value, NumberStyles.None, CultureInfo.InvariantCulture, out uint itemId)
            || !uint.TryParse(nums[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out uint count)
            || itemId == 0 || count == 0)
        {
            throw new InvalidDataException($"Invalid card lottery reward line: '{line}'");
        }

        return new Client110CardLotteryRewardSpec(resolve(itemId), count);
    }

    private static string Section(string body, string name)
    {
        var match = Regex.Match(
            body,
            @"(?s)\[" + Regex.Escape(name) + @"\](.*?)\[/" + Regex.Escape(name) + @"\]",
            RegexOptions.None,
            Timeout);
        if (!match.Success)
            throw new InvalidDataException($"Missing card lottery section '[{name}]'");
        return match.Groups[1].Value;
    }

    private static string FieldLine(string body, string name)
    {
        var match = Regex.Match(
            body,
            @"(?m)^\s*\[" + Regex.Escape(name) + @"\][ \t]*([^\r\n]*)",
            RegexOptions.None,
            Timeout);
        if (!match.Success)
            throw new InvalidDataException($"Missing card lottery field '[{name}]'");
        return match.Groups[1].Value.Trim();
    }

    private static int SingleInt(string body, string name)
    {
        string raw = FieldLine(body, name);
        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
            throw new InvalidDataException($"Invalid integer field '[{name}]': '{raw}'");
        return value;
    }
}
