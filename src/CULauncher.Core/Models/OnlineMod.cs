namespace CULauncher.Core.Models;

public sealed class OnlineMod
{
    public string Key { get; set; } = "";          // 唯一标识：nexus:123 / github:owner/repo
    public ModSourceType SourceType { get; set; } = ModSourceType.Nexus;
    public string? NexusModId { get; set; }
    public string? GitHubOwner { get; set; }
    public string? GitHubRepo { get; set; }

    public string Name { get; set; } = "";
    public string Summary { get; set; } = "";
    public string? Description { get; set; }
    public string? Author { get; set; }
    public string? Version { get; set; }
    public long? Downloads { get; set; }
    public long? Endorsements { get; set; }
    public string? ImageUrl { get; set; }
    public string? PageUrl { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public bool Adult { get; set; }
    public bool CanDirectDownload { get; set; }
    public string? DirectDownloadUrl { get; set; }
    public string? DirectDownloadName { get; set; }
    public string? ExtraNote { get; set; }

    public string SourceLabel => SourceType switch
    {
        ModSourceType.Nexus => "Nexus",
        ModSourceType.GitHub => "GitHub",
        ModSourceType.ThreeDM => "3DM",
        ModSourceType.QQGroup => "QQ 群",
        _ => "本地"
    };

    public string AdultText => Adult ? "NSFW" : "";

    public string DownloadsText
    {
        get
        {
            if (Downloads is not long d) return "";
            if (d >= 1_000_000) return (d / 1_000_000.0).ToString("0.0") + "M";
            if (d >= 1000) return (d / 1000.0).ToString("0.0") + "k";
            return d.ToString();
        }
    }

    public string UpdatedText => UpdatedAt?.ToLocalTime().ToString("yyyy-MM-dd") ?? "";

    public string EndorsementsText
    {
        get
        {
            if (Endorsements is not long d || d <= 0) return "";
            if (d >= 1000) return (d / 1000.0).ToString("0.0") + "k 赞";
            return d + " 赞";
        }
    }

    /// <summary>列表里那一行灰色元信息：作者 · 版本 · 下载 · 点赞 · 更新日期。</summary>
    public string StatsText
    {
        get
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(Author)) parts.Add(Author!);
            if (!string.IsNullOrWhiteSpace(Version))
            {
                var v = Version!.Trim();
                parts.Add(v.StartsWith("v", StringComparison.OrdinalIgnoreCase) ? v : "v" + v);
            }
            if (!string.IsNullOrEmpty(DownloadsText)) parts.Add("↓ " + DownloadsText);
            if (!string.IsNullOrEmpty(EndorsementsText)) parts.Add(EndorsementsText);
            if (!string.IsNullOrEmpty(UpdatedText)) parts.Add("更新 " + UpdatedText);
            return string.Join("　·　", parts);
        }
    }
}
