using System.Text;
using System.Text.Json;

namespace Serve100.Host;

public sealed record GmWebAuditEntry(
    DateTimeOffset TimeUtc,
    string Action,
    string Status,
    string Account,
    ushort CharacterId,
    string CharacterName,
    string OperationId,
    string Summary,
    string? Detail = null);

public sealed class GmWebAuditLog
{
    private const long MaxFileBytes = 16L * 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private readonly object _gate = new();
    private readonly string _path;

    public GmWebAuditLog(string root)
    {
        string dir = Path.Combine(Path.GetFullPath(root), "runtime", "gm-web");
        Directory.CreateDirectory(dir);
        _path = Path.Combine(dir, "audit.jsonl");
    }

    public void Append(GmWebAuditEntry entry)
    {
        string line = JsonSerializer.Serialize(entry, Json) + "\n";
        lock (_gate)
        {
            try
            {
                if (File.Exists(_path) && new FileInfo(_path).Length >= MaxFileBytes)
                {
                    string rotated = _path + "." + DateTimeOffset.UtcNow.ToString("yyyyMMddTHHmmssZ");
                    File.Move(_path, rotated, overwrite: true);
                }
                File.AppendAllText(_path, line, new UTF8Encoding(false));
            }
            catch (IOException)
            {
                // Audit logging must not obscure an already-committed operation result.
            }
        }
    }

    public (int Total, GmWebAuditEntry[] Entries) Query(string? account, string? action, string? q, int offset, int limit)
    {
        var all = ReadAllDescending();
        var filtered = Filter(all, account, action, q).ToArray();
        int safeOffset = Math.Max(0, offset);
        int safeLimit = Math.Clamp(limit, 1, 200);
        return (filtered.Length, filtered.Skip(safeOffset).Take(safeLimit).ToArray());
    }

    public byte[] ExportCsv(string? account, string? action, string? q)
    {
        var rows = Filter(ReadAllDescending(), account, action, q).Take(10000);
        var sb = new StringBuilder();
        sb.AppendLine("时间(UTC+8),操作类型,状态,账号,角色ID,角色名,操作编号,摘要,详情");
        foreach (var row in rows)
        {
            string localTime = row.TimeUtc.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd HH:mm:ss");
            sb.Append(Csv(localTime)).Append(',')
              .Append(Csv(row.Action)).Append(',')
              .Append(Csv(row.Status)).Append(',')
              .Append(Csv(row.Account)).Append(',')
              .Append(row.CharacterId).Append(',')
              .Append(Csv(row.CharacterName)).Append(',')
              .Append(Csv(row.OperationId)).Append(',')
              .Append(Csv(row.Summary)).Append(',')
              .Append(Csv(row.Detail ?? string.Empty)).AppendLine();
        }
        var utf8Bom = new UTF8Encoding(true);
        return utf8Bom.GetPreamble().Concat(utf8Bom.GetBytes(sb.ToString())).ToArray();
    }

    private List<GmWebAuditEntry> ReadAllDescending()
    {
        string[] lines;
        lock (_gate)
        {
            if (!File.Exists(_path)) return [];
            lines = File.ReadAllLines(_path, Encoding.UTF8);
        }
        var list = new List<GmWebAuditEntry>(lines.Length);
        for (int i = lines.Length - 1; i >= 0; i--)
        {
            if (string.IsNullOrWhiteSpace(lines[i])) continue;
            try
            {
                var item = JsonSerializer.Deserialize<GmWebAuditEntry>(lines[i], Json);
                if (item is not null) list.Add(item);
            }
            catch (JsonException) { }
        }
        return list;
    }

    private static IEnumerable<GmWebAuditEntry> Filter(IEnumerable<GmWebAuditEntry> source, string? account, string? action, string? q)
    {
        string acc = (account ?? string.Empty).Trim();
        string act = (action ?? string.Empty).Trim();
        string kw = (q ?? string.Empty).Trim();
        return source.Where(row =>
            (acc.Length == 0 || row.Account.Contains(acc, StringComparison.OrdinalIgnoreCase))
            && (act.Length == 0 || row.Action.Equals(act, StringComparison.OrdinalIgnoreCase))
            && (kw.Length == 0
                || row.Summary.Contains(kw, StringComparison.OrdinalIgnoreCase)
                || row.CharacterName.Contains(kw, StringComparison.OrdinalIgnoreCase)
                || row.Account.Contains(kw, StringComparison.OrdinalIgnoreCase)
                || row.OperationId.Contains(kw, StringComparison.OrdinalIgnoreCase)
                || (row.Detail?.Contains(kw, StringComparison.OrdinalIgnoreCase) == true)));
    }

    private static string Csv(string value)
    {
        string escaped = value.Replace("\"", "\"\"");
        return $"\"{escaped}\"";
    }
}
