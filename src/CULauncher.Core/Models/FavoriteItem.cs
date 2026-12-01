using System.Text.Json.Serialization;

namespace CULauncher.Core.Models;

/// <summary>
/// 收藏夹里的一条。只存「身份 + 元数据」，不存图片和模组本体，所以文件很小。
/// Key 是唯一标识：Nexus 用 "nexus:1234"，GitHub 用 "github:owner/repo"。
/// </summary>
public sealed class FavoriteItem
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Author { get; set; }
    public string? SourceType { get; set; }
    public long? NexusModId { get; set; }
    public string? GitHubRepo { get; set; }
    public string? Version { get; set; }
    public string? Url { get; set; }
    public string? ImageUrl { get; set; }
    public DateTime AddedAt { get; set; } = DateTime.Now;
    public string? Note { get; set; }

    [JsonIgnore]
    public string SourceLabel => SourceType switch
    {
        "Nexus" => "Nexus",
        "GitHub" => "GitHub",
        _ => "本地",
    };

    [JsonIgnore]
    public string AddedText => AddedAt.ToString("yyyy-MM-dd");
}
