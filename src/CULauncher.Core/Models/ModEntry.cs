namespace CULauncher.Core.Models;

public enum ModSourceType
{
    Unknown = 0,
    Nexus = 1,
    GitHub = 2,
    Local = 3,
    ThreeDM = 4,
    QQGroup = 5
}

public sealed class ModSource
{
    public ModSourceType Type { get; set; } = ModSourceType.Unknown;
    public long? NexusModId { get; set; }
    public long? NexusFileId { get; set; }
    public string? GitHubRepo { get; set; }
    public string? Url { get; set; }
    public string? Note { get; set; }

    public string Label => Type switch
    {
        ModSourceType.Nexus => NexusModId is null ? "Nexus" : $"Nexus #{NexusModId}",
        ModSourceType.GitHub => GitHubRepo ?? "GitHub",
        ModSourceType.ThreeDM => "3DM",
        ModSourceType.QQGroup => "QQ 群/频道",
        ModSourceType.Local => "本地安装",
        _ => "来源未知"
    };

    public override string ToString() => Label;
}

public sealed class ModDependency
{
    public string Guid { get; set; } = "";
    public string? MinVersion { get; set; }
    public bool Soft { get; set; }
    public bool Satisfied { get; set; } = true;
}

/// <summary>plugins 目录下的一个"模组单元"：单个 dll 文件，或一个文件夹。</summary>
public sealed class ModEntry
{
    /// <summary>相对 plugins 目录的路径（用 / 分隔，不含 plugins 前缀）。</summary>
    public string RelPath { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public bool IsDirectory { get; set; }

    public string DisplayName { get; set; } = "";
    public string? PluginGuid { get; set; }
    public string? PluginName { get; set; }
    public string? Version { get; set; }
    public string? AssemblyVersion { get; set; }
    /// <summary>
    /// 用户在启动器里手动设定的版本号（只写启动器自己的记录，不动 DLL；null/空 = 没设）。
    /// 有些作者发 GitHub / Nexus 新版时忘了改 DLL 里的 BepInPlugin 版本，读出来永远是旧的，这时靠它纠正。
    /// </summary>
    public string? ManualVersion { get; set; }
    public string? Author { get; set; }

    /// <summary>启动器里展示、以及「检查更新」拿来比较的版本：手动设定优先，其次 DLL 里的版本，最后是程序集版本。</summary>
    public string? DisplayVersion =>
        !string.IsNullOrWhiteSpace(ManualVersion) ? ManualVersion!.Trim()
        : !string.IsNullOrWhiteSpace(Version) ? Version
        : AssemblyVersion;

    public bool HasManualVersion => !string.IsNullOrWhiteSpace(ManualVersion);

    public List<string> PluginDlls { get; } = new();
    public List<string> LibraryDlls { get; } = new();
    public List<string> OtherFiles { get; } = new();
    public List<ModDependency> Dependencies { get; } = new();

    public long SizeBytes { get; set; }
    public string? MainDllHash { get; set; }
    public DateTime ModifiedUtc { get; set; }

    public ModSource? Source { get; set; }
    public string? ConfigFile { get; set; }
    public bool HasUpdateAvailable { get; set; }
    public string? LatestVersion { get; set; }
    public List<string> Warnings { get; } = new();

    public string SizeText => SizeBytes switch
    {
        <= 0 => "-",
        < 1024 => $"{SizeBytes} B",
        < 1024 * 1024 => $"{SizeBytes / 1024.0:0.#} KB",
        _ => $"{SizeBytes / 1024.0 / 1024.0:0.#} MB"
    };

    public string KindText => IsDirectory ? "文件夹" : "单文件";
}

public sealed class ModScanResult
{
    public List<ModEntry> Mods { get; } = new();
    public List<string> Notes { get; } = new();
    public int EnabledCount => Mods.Count(m => m.Enabled);
    public int DisabledCount => Mods.Count(m => !m.Enabled);
}
