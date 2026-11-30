namespace CULauncher.Core.Models;

/// <summary>一个《未知伤亡》游戏实例（本体 / Demo / 用户手动指定的副本）。</summary>
public sealed class GameInstance
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Root { get; set; } = "";
    public uint AppId { get; set; }
    public string BuildId { get; set; } = "";
    public bool IsDemo { get; set; }
    public DateTime? SteamUpdatedAt { get; set; }
    /// <summary>true = 自动探测到的 Steam 安装；false = 用户手动添加。</summary>
    public bool FromSteam { get; set; } = true;

    public string ExePath => Path.Combine(Root, "CasualtiesUnknown.exe");
    public string DataSubDir => Path.Combine(Root, "CasualtiesUnknown_Data");
    public bool IsValid => File.Exists(ExePath) && Directory.Exists(DataSubDir);

    public string BepInExDir => Path.Combine(Root, "BepInEx");
    public string PluginsDir => Path.Combine(BepInExDir, "plugins");
    public string DisabledDir => Path.Combine(BepInExDir, "plugins_disabled");
    public string ConfigDir => Path.Combine(BepInExDir, "config");
    public string PatchersDir => Path.Combine(BepInExDir, "patchers");
    public string CoreDir => Path.Combine(BepInExDir, "core");
    public string LogFile => Path.Combine(BepInExDir, "LogOutput.log");
    public string DoorstopConfig => Path.Combine(Root, "doorstop_config.ini");
    public string WinHttpDll => Path.Combine(Root, "winhttp.dll");

    /// <summary>游戏本体读取的语言文件目录（CasualtiesUnknown_Data\Lang）。汉化 json 放这里，不走 BepInEx。</summary>
    public string LangDir => Path.Combine(DataSubDir, "Lang");

    public override string ToString() => $"{Name} ({Root})";
}

public sealed class BepInExStatus
{
    public bool Installed { get; set; }
    public string? Version { get; set; }
    public bool DoorstopPresent { get; set; }
    public bool DoorstopEnabled { get; set; }
    public int PluginFileCount { get; set; }
    public DateTime? LastLogWrite { get; set; }
    public List<string> Issues { get; } = new();

    /// <summary>只留 5.4.23.5 这种主版本号部分，去掉 +commit 后缀。</summary>
    public string ShortVersion
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Version)) return "未知版本";
            var v = Version!;
            var i = v.IndexOf('<');
            if (i >= 0) v = v[..i];
            i = v.IndexOf('+');
            if (i > 0) v = v[..i];
            return v.Trim();
        }
    }

    public string Summary
    {
        get
        {
            if (!Installed) return "未安装 BepInEx 框架";
            if (!DoorstopPresent) return $"BepInEx {ShortVersion}（缺少 Doorstop 注入器，模组不会加载）";
            if (!DoorstopEnabled) return $"BepInEx {ShortVersion}（Doorstop 已禁用）";
            return $"BepInEx {ShortVersion} · 正常";
        }
    }
}
