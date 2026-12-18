namespace S9A1.LauncherUI;

internal sealed class OriginUpdateReport
{
    public string State { get; set; } = "Idle";
    public string Stage { get; set; } = "读取当前 HEAD";
    public string Detail { get; set; } = "";
    public string Error { get; set; } = "";
    public string Before { get; set; } = "";
    public string Target { get; set; } = "";
    public string Branch { get; set; } = "";
    public string LocalBranch { get; set; } = "";
    public string StartedUtc { get; set; } = "";
    public string BackupRef { get; set; } = "";
    public string WorktreeRef { get; set; } = "";
    public OriginCommit? TargetCommit { get; set; }
    public OriginFile[] Files { get; set; } = [];
    public bool LocalChangesRead { get; set; }
    public OriginFile[] LocalChanges { get; set; } = [];
    public bool Checked { get; set; }
    public bool CodeUpdated { get; set; }
    public OriginCommit? Current { get; set; }
    public OriginCommit[] Incoming { get; set; } = [];
    public OriginCommit[] Outgoing { get; set; } = [];
    public bool CanSync => State == "Ready" && Checked && Current?.Hash == Before && Target.Length is 40 or 64;
    public string ErrorSummary => string.IsNullOrEmpty(Error) ? "" :
        Error.Contains("fetch", StringComparison.OrdinalIgnoreCase) || Error.Contains("三分钟", StringComparison.Ordinal)
        ? "无法获取 origin。请检查网络、仓库权限及 Git 的代理设置后重试。"
        : Error.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "操作失败，请重试。";
}
internal sealed class OriginFile
{
    public string Status { get; set; } = "";
    public string Path { get; set; } = "";
}
internal sealed class OriginCommit
{
    public string Hash { get; set; } = "";
    public string Short { get; set; } = "";
    public string Author { get; set; } = "";
    public string Date { get; set; } = "";
    public string Subject { get; set; } = "";
    public string Message { get; set; } = "";
}
