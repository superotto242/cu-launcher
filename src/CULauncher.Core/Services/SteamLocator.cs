using System.Globalization;
using System.Text.RegularExpressions;
using CULauncher.Core.Models;

namespace CULauncher.Core.Services;

/// <summary>通过 Steam 注册表 + libraryfolders.vdf + appmanifest_*.acf 自动定位游戏实例。</summary>
public static class SteamLocator
{
    public const uint AppIdFull = 4576490;
    public const uint AppIdDemo = 4576510;

    private static readonly Regex VdfPair = new("\"([^\"]+)\"\\s+\"([^\"]*)\"", RegexOptions.Compiled);

    public static string? GetSteamPath()
    {
        foreach (var (hive, key, value) in new[]
                 {
                     (Microsoft.Win32.RegistryHive.CurrentUser, @"Software\Valve\Steam", "SteamPath"),
                     (Microsoft.Win32.RegistryHive.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath"),
                     (Microsoft.Win32.RegistryHive.LocalMachine, @"SOFTWARE\Valve\Steam", "InstallPath")
                 })
        {
            try
            {
                using var k = Microsoft.Win32.RegistryKey.OpenBaseKey(hive, Microsoft.Win32.RegistryView.Default).OpenSubKey(key);
                if (k?.GetValue(value) is string s && !string.IsNullOrWhiteSpace(s))
                {
                    var p = s.Replace('/', '\\').TrimEnd('\\');
                    if (Directory.Exists(p)) return p;
                }
            }
            catch { /* 注册表不可读时忽略 */ }
        }
        return null;
    }

    public static List<string> GetLibraryFolders()
    {
        var result = new List<string>();
        var steam = GetSteamPath();
        if (steam is null) return result;
        result.Add(steam);

        var vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
        if (!File.Exists(vdf)) return result;

        try
        {
            var text = File.ReadAllText(vdf);
            foreach (Match m in VdfPair.Matches(text))
            {
                if (!m.Groups[1].Value.Equals("path", StringComparison.OrdinalIgnoreCase)) continue;
                var p = m.Groups[2].Value.Replace(@"\\", @"\").Replace('/', '\\').TrimEnd('\\');
                if (Directory.Exists(p) && !result.Any(x => string.Equals(x, p, StringComparison.OrdinalIgnoreCase)))
                    result.Add(p);
            }
        }
        catch { /* vdf 解析失败就用默认库 */ }

        return result;
    }

    /// <summary>扫描所有 Steam 库，返回找到的《未知伤亡》实例。</summary>
    public static List<GameInstance> DetectInstances()
    {
        var found = new List<GameInstance>();
        foreach (var lib in GetLibraryFolders())
        {
            var apps = Path.Combine(lib, "steamapps");
            if (!Directory.Exists(apps)) continue;

            foreach (var appId in new[] { AppIdFull, AppIdDemo })
            {
                var acf = Path.Combine(apps, $"appmanifest_{appId}.acf");
                if (!File.Exists(acf)) continue;

                try
                {
                    var kv = ParseAcf(acf);
                    if (!kv.TryGetValue("installdir", out var installDir) || string.IsNullOrWhiteSpace(installDir)) continue;
                    var root = Path.Combine(apps, "common", installDir);
                    if (!Directory.Exists(root)) continue;
                    if (found.Any(f => string.Equals(f.Root, root, StringComparison.OrdinalIgnoreCase))) continue;

                    var inst = new GameInstance
                    {
                        Root = root,
                        AppId = appId,
                        Id = AppPaths.MakeId(root),
                        IsDemo = appId == AppIdDemo,
                        FromSteam = true,
                        Name = kv.TryGetValue("name", out var nm) && !string.IsNullOrWhiteSpace(nm)
                            ? nm
                            : (appId == AppIdDemo ? "Casualties: Unknown Demo" : "Casualties: Unknown"),
                        BuildId = kv.TryGetValue("buildid", out var bid) ? bid : ""
                    };
                    if (kv.TryGetValue("LastUpdated", out var lu) && long.TryParse(lu, out var ts))
                        inst.SteamUpdatedAt = DateTimeOffset.FromUnixTimeSeconds(ts).LocalDateTime;
                    found.Add(inst);
                }
                catch { /* 单个 manifest 坏了不影响其它 */ }
            }
        }
        return found.OrderBy(f => f.IsDemo).ThenBy(f => f.Root).ToList();
    }

    /// <summary>用户手动选择的目录 → 实例（校验 exe 与 Data 目录）。</summary>
    public static GameInstance? TryLoadFromRoot(string root)
    {
        if (string.IsNullOrWhiteSpace(root)) return null;
        var full = Path.GetFullPath(root.TrimEnd('\\', '/'));
        // 允许用户选到 CasualtiesUnknown_Data 或 exe 本身
        if (File.Exists(full)) full = Path.GetDirectoryName(full) ?? full;
        else if (Path.GetFileName(full).Equals("CasualtiesUnknown_Data", StringComparison.OrdinalIgnoreCase))
            full = Path.GetDirectoryName(full) ?? full;

        var inst = new GameInstance
        {
            Root = full,
            Id = AppPaths.MakeId(full),
            FromSteam = false,
            Name = Path.GetFileName(full)
        };
        if (!inst.IsValid) return null;

        if (File.Exists(Path.Combine(full, "steam_appid.txt")))
        {
            try
            {
                var txt = File.ReadAllText(Path.Combine(full, "steam_appid.txt")).Trim();
                if (uint.TryParse(txt, out var id))
                {
                    inst.AppId = id;
                    inst.IsDemo = id == AppIdDemo;
                }
            }
            catch { }
        }
        if (inst.AppId == 0)
        {
            // 从 Data 目录推断：本体 615MB / Demo 542MB 不靠谱，直接按名字判断
            inst.IsDemo = full.Contains("Demo", StringComparison.OrdinalIgnoreCase);
        }
        return inst;
    }

    private static Dictionary<string, string> ParseAcf(string path)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var text = File.ReadAllText(path);
        foreach (Match m in VdfPair.Matches(text))
            dict[m.Groups[1].Value] = m.Groups[2].Value.Replace(@"\\", @"\");
        return dict;
    }

    public static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024.0:0.#} KB"),
        _ => string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024.0 / 1024.0:0.#} MB")
    };
}
