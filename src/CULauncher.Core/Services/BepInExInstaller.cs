using System.IO.Compression;
using System.Net.Http;
using System.Text;
using CULauncher.Core.Models;

namespace CULauncher.Core.Services;

/// <summary>
/// BepInEx 5 (x64, Unity Mono) 的一键安装/修复/卸载。
/// 装的是 GitHub 官方 release 里的 BepInEx_win_x64_&lt;ver&gt;.zip，解压到游戏根目录即可。
/// </summary>
public sealed class BepInExInstaller
{
    public const string RecommendedVersion = "5.4.23.5";
    public static string DownloadUrl(string version = RecommendedVersion) =>
        $"https://github.com/BepInEx/BepInEx/releases/download/v{version}/BepInEx_win_x64_{version}.zip";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(10) };

    private readonly GameInstance _inst;

    public BepInExInstaller(GameInstance inst) => _inst = inst;

    public static string CachePath(string version = RecommendedVersion) =>
        Path.Combine(AppPaths.CacheDir, "bepinex", $"BepInEx_win_x64_{version}.zip");

    public async Task<string> DownloadAsync(string version = RecommendedVersion,
        IProgress<(long got, long total)>? progress = null, CancellationToken ct = default)
    {
        var dest = CachePath(version);
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        if (File.Exists(dest) && new FileInfo(dest).Length > 1024 * 100)
            return dest;

        var tmp = dest + ".part";
        using var resp = await Http.GetAsync(DownloadUrl(version), HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();
        var total = resp.Content.Headers.ContentLength ?? -1;
        await using (var src = await resp.Content.ReadAsStreamAsync(ct))
        await using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write))
        {
            var buf = new byte[81920];
            long got = 0;
            int n;
            while ((n = await src.ReadAsync(buf, ct)) > 0)
            {
                await fs.WriteAsync(buf.AsMemory(0, n), ct);
                got += n;
                progress?.Report((got, total));
            }
        }
        if (File.Exists(dest)) File.Delete(dest);
        File.Move(tmp, dest);
        return dest;
    }

    /// <summary>把 BepInEx 压缩包解到游戏根目录。会覆盖 winhttp.dll / doorstop_config.ini / BepInEx 核心。</summary>
    public (bool ok, string message, List<string> issues) InstallFromZip(string zipPath)
    {
        var issues = new List<string>();
        if (!File.Exists(zipPath)) return (false, "找不到 BepInEx 安装包：" + zipPath, issues);
        if (!Directory.Exists(_inst.Root)) return (false, "游戏目录不存在：" + _inst.Root, issues);

        try
        {
            // 装之前先备份一份（如果已有旧的核心文件）
            var hadBep = Directory.Exists(Path.Combine(_inst.Root, "BepInEx"));
            if (hadBep)
            {
                try { new BackupService(_inst).Create("安装 BepInEx 前", "pre-bepinex"); }
                catch (Exception ex) { issues.Add("安装前备份失败（继续）：" + ex.Message); }
            }

            using var zip = ZipFile.OpenRead(zipPath);
            int files = 0;
            foreach (var entry in zip.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name)) continue;
                var rel = entry.FullName.Replace('\\', '/');
                if (rel.Contains("..")) continue;

                // 包内可能是 "BepInEx/..."、"winhttp.dll" 直接在根，或外面套一层目录
                var targetPath = Path.Combine(_inst.Root, rel.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
                entry.ExtractToFile(targetPath, true);
                files++;
            }

            if (!File.Exists(Path.Combine(_inst.Root, "winhttp.dll")))
                issues.Add("安装包解压后没有 winhttp.dll —— 这个包可能不是 Windows x64 版。");
            if (!File.Exists(Path.Combine(_inst.Root, "BepInEx", "core", "BepInEx.dll")))
                issues.Add("解压后没有 BepInEx/core/BepInEx.dll —— 包结构异常。");

            BepInExProbe.EnsureFolders(_inst);
            SetDoorstopEnabled(true);

            var status = BepInExProbe.Inspect(_inst);
            return (issues.Count == 0, $"已安装 {files} 个文件，BepInEx {(status.Version ?? "未知版本")}", issues);
        }
        catch (Exception ex)
        {
            return (false, "安装失败：" + ex.Message, issues);
        }
    }

    public async Task<(bool ok, string message, List<string> issues)> InstallOnlineAsync(string version = RecommendedVersion,
        IProgress<(long got, long total)>? progress = null, CancellationToken ct = default)
    {
        string zip;
        try { zip = await DownloadAsync(version, progress, ct); }
        catch (Exception ex) { return (false, "下载 BepInEx 失败：" + ex.Message, new List<string>()); }
        return InstallFromZip(zip);
    }

    /// <summary>只把 doorstop 关掉（游戏照样能启动，但所有模组都不加载）。</summary>
    public bool SetDoorstopEnabled(bool enabled)
    {
        var ini = _inst.DoorstopConfig;
        if (!File.Exists(ini)) return false;
        try
        {
            var lines = File.ReadAllLines(ini, Encoding.UTF8).ToList();
            bool inGeneral = false, set = false;
            for (int i = 0; i < lines.Count; i++)
            {
                var t = lines[i].Trim();
                if (t.StartsWith("[")) { inGeneral = t.Equals("[General]", StringComparison.OrdinalIgnoreCase); continue; }
                if (!inGeneral) continue;
                if (t.StartsWith("enabled", StringComparison.OrdinalIgnoreCase) && t.Contains('='))
                {
                    lines[i] = "enabled = " + (enabled ? "true" : "false");
                    set = true;
                }
            }
            if (!set) return false;
            File.WriteAllLines(ini, lines, new UTF8Encoding(false));
            return true;
        }
        catch { return false; }
    }

    /// <summary>彻底移除 BepInEx（winhttp.dll / doorstop / BepInEx 目录），动之前先备份。</summary>
    public (bool ok, string message) Uninstall()
    {
        try
        {
            BackupService? bs = null;
            try { bs = new BackupService(_inst); bs.Create("卸载 BepInEx 前", "pre-bepinex"); } catch { }

            foreach (var f in new[] { "winhttp.dll", "doorstop_config.ini", ".doorstop_version" })
            {
                var p = Path.Combine(_inst.Root, f);
                if (File.Exists(p)) File.Delete(p);
            }
            var dir = Path.Combine(_inst.Root, "BepInEx");
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            return (true, "已移除 BepInEx，游戏恢复原版启动");
        }
        catch (Exception ex) { return (false, "卸载失败（可能有进程占用文件，先关掉游戏）：" + ex.Message); }
    }

    /// <summary>检查 core 文件是否完整，缺什么就报什么。</summary>
    public static List<string> VerifyCore(string root)
    {
        var issues = new List<string>();
        void Need(string rel, string label)
        {
            if (!File.Exists(Path.Combine(root, rel))) issues.Add("缺少 " + label);
        }
        Need("winhttp.dll", "winhttp.dll（doorstop 代理）");
        Need("doorstop_config.ini", "doorstop_config.ini");
        Need(Path.Combine("BepInEx", "core", "BepInEx.dll"), "BepInEx/core/BepInEx.dll");
        Need(Path.Combine("BepInEx", "core", "BepInEx.Preloader.dll"), "BepInEx/core/BepInEx.Preloader.dll");
        Need(Path.Combine("BepInEx", "core", "0Harmony.dll"), "BepInEx/core/0Harmony.dll");
        return issues;
    }
}
