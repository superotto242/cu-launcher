using System.Diagnostics;
using CULauncher.Core.Models;

namespace CULauncher.Core.Services;

public sealed class ModManager
{
    public GameInstance Instance { get; }
    public ModStateStore Store { get; }

    public ModManager(GameInstance inst)
    {
        Instance = inst;
        Store = new ModStateStore(inst);
    }

    public ModScanResult Scan() => ModScanner.Scan(Instance, Store);

    public BepInExStatus Status() => BepInExProbe.Inspect(Instance);

    public string EnabledPath(string rel) => Path.Combine(Instance.PluginsDir, rel.Replace('/', Path.DirectorySeparatorChar));
    public string DisabledPath(string rel) => Path.Combine(Instance.DisabledDir, rel.Replace('/', Path.DirectorySeparatorChar));

    public (bool ok, string message) SetEnabled(ModEntry mod, bool enabled)
    {
        if (mod.Enabled == enabled) return (true, "状态未变");
        var from = enabled ? DisabledPath(mod.RelPath) : EnabledPath(mod.RelPath);
        var to = enabled ? EnabledPath(mod.RelPath) : DisabledPath(mod.RelPath);

        try
        {
            if (!Directory.Exists(from) && !File.Exists(from))
                return (false, $"找不到 {mod.RelPath}");

            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            if (Directory.Exists(from))
            {
                if (Directory.Exists(to)) Directory.Delete(to, true);
                Directory.Move(from, to);
                CleanupEmptyParents(Path.GetDirectoryName(from));
            }
            else
            {
                if (File.Exists(to)) File.Delete(to);
                File.Move(from, to);
                CleanupEmptyParents(Path.GetDirectoryName(from));

                // 单文件模组：把它专属的同目录依赖也一起搬（只在文件夹模组里才安全，所以这里不搬库）
            }
            var rec = Store.GetRecord(mod.RelPath) ?? new ModRecord();
            rec.InstalledVersion ??= mod.Version ?? mod.AssemblyVersion;
            rec.DisplayName ??= mod.DisplayName;
            Store.SetRecord(mod.RelPath, rec);
            Store.Save();
            return (true, $"{(enabled ? "已启用" : "已禁用")} {mod.DisplayName}");
        }
        catch (Exception ex)
        {
            return (false, "切换失败（游戏可能正在运行）：" + ex.Message);
        }
    }

    /// <summary>
    /// 规范化手动填写的版本号：null/空白 = 清除；格式不对返回 ""。
    /// 允许 1.2.3 / 1.2.3.4 / v1.2.3 / 1.2.3-beta / 1.2.3-rc.1 / 2026.12.01 这类写法，最长 32 个字符。
    /// </summary>
    public static string? NormalizeManualVersion(string? raw)
    {
        var s = (raw ?? "").Trim();
        if (s.Length == 0) return null;
        if (s.Length > 32) return "";
        if ((s[0] is 'v' or 'V') && s.Length > 1 && char.IsDigit(s[1])) s = s[1..];
        if (!char.IsAsciiDigit(s[0])) return "";
        foreach (var c in s)
            if (!(char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '+' or '_')) return "";
        return s;
    }

    /// <summary>
    /// 手动设置模组的版本号（null/空 = 清除，恢复按 DLL 读取）。
    /// 只写启动器自己的记录（data\instances），不动游戏目录里的任何文件；游戏运行时也能改。
    /// </summary>
    public (bool ok, string message) SetManualVersion(ModEntry mod, string? rawVersion)
    {
        if (mod is null) return (false, "没有选中模组");
        var v = NormalizeManualVersion(rawVersion);
        if (v == "")
            return (false, "版本号格式不对：请填 1.2.3 这样的数字版本（可带 v 前缀或 -beta 这类后缀），最长 32 个字符。");

        var rec = Store.GetRecord(mod.RelPath) ?? new ModRecord
        {
            DisplayName = mod.DisplayName,
            InstalledVersion = mod.Version ?? mod.AssemblyVersion
        };

        if (v is null)
        {
            rec.ManualVersion = null;
            rec.ManualVersionHash = null;
            mod.ManualVersion = null;
            Store.SetRecord(mod.RelPath, rec);
            Store.Save();
            var back = mod.DisplayVersion;
            return (true, string.IsNullOrWhiteSpace(back)
                ? $"已清除「{mod.DisplayName}」的手动版本号"
                : $"已清除「{mod.DisplayName}」的手动版本号，回到 DLL 版本 {back}");
        }

        rec.ManualVersion = v;
        rec.ManualVersionHash = mod.MainDllHash;
        if (string.IsNullOrWhiteSpace(rec.DisplayName)) rec.DisplayName = mod.DisplayName;
        rec.InstalledVersion ??= mod.Version ?? mod.AssemblyVersion;
        mod.ManualVersion = v;
        Store.SetRecord(mod.RelPath, rec);
        Store.Save();
        return (true, $"已把「{mod.DisplayName}」的版本号设为 {v}");
    }

    /// <summary>批量切换，返回成功数。切换期间游戏必须关闭，否则文件被占用。</summary>
    public (int ok, List<string> errors) SetManyEnabled(IEnumerable<ModEntry> mods, bool enabled, IProgress<string>? progress = null)
    {
        int ok = 0;
        var errors = new List<string>();
        foreach (var m in mods)
        {
            if (m.Enabled == enabled) { ok++; continue; }
            progress?.Report((enabled ? "启用 " : "禁用 ") + m.DisplayName);
            var r = SetEnabled(m, enabled);
            if (r.ok) ok++; else errors.Add(r.message);
        }
        return (ok, errors);
    }

    /// <summary>只保留指定集合的模组启用，其余禁用（用于应用档案）。</summary>
    public (int ok, List<string> errors) ApplyProfile(IEnumerable<string> enabledRelPaths)
    {
        var set = new HashSet<string>(enabledRelPaths, StringComparer.OrdinalIgnoreCase);
        var scan = Scan();
        var errors = new List<string>();
        int ok = 0;
        foreach (var m in scan.Mods)
        {
            var want = set.Contains(m.RelPath);
            if (m.Enabled == want) { ok++; continue; }
            var r = SetEnabled(m, want);
            if (r.ok) ok++; else errors.Add(r.message);
        }
        return (ok, errors);
    }

    public void SaveProfileAs(string name)
    {
        var scan = Scan();
        Store.SaveProfile(name, scan.Mods.Where(m => m.Enabled).Select(m => m.RelPath));
        Store.State.ActiveProfile = name;
        Store.Save();
    }

    /// <summary>卸载 = 挪到 data\trash\，不直接删（用户后悔了还能捞回来）。</summary>
    public (bool ok, string message) Uninstall(ModEntry mod)
    {
        try
        {
            var from = mod.Enabled ? EnabledPath(mod.RelPath) : DisabledPath(mod.RelPath);
            var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            var trash = Path.Combine(AppPaths.TrashDir, stamp);
            Directory.CreateDirectory(trash);
            var target = Path.Combine(trash, Path.GetFileName(mod.RelPath));
            if (Directory.Exists(from)) Directory.Move(from, target);
            else if (File.Exists(from)) File.Move(from, target);
            else return (false, "文件已经不存在了，可能已被手动删除");

            // 如果这个模组有专属 cfg，也挪走（同 GUID 的配置）
            var removedCfg = new List<string>();
            if (!string.IsNullOrWhiteSpace(mod.PluginGuid))
            {
                var cfg = ConfigFile.FindForGuid(Instance.ConfigDir, mod.PluginGuid!);
                if (cfg is not null)
                {
                    var cfgTarget = Path.Combine(trash, Path.GetFileName(cfg));
                    try { File.Move(cfg, cfgTarget); removedCfg.Add(Path.GetFileName(cfg)); } catch { }
                }
            }
            Store.RemoveRecord(mod.RelPath);
            Store.Save();
            CleanupEmptyParents(Path.GetDirectoryName(from));
            var extra = removedCfg.Count > 0 ? "，配置也移入 trash" : "";
            return (true, $"已卸载 {mod.DisplayName}（文件在 data\\trash\\{stamp}{extra}）");
        }
        catch (Exception ex)
        {
            return (false, "卸载失败：" + ex.Message);
        }
    }

    public bool IsGameRunning() => Process.GetProcessesByName("CasualtiesUnknown").Any();

    public (bool ok, string message) Launch(string? args = null, bool viaSteam = false)
    {
        if (!Instance.IsValid) return (false, "游戏目录不完整：" + Instance.Root);
        if (IsGameRunning()) return (false, "游戏已经在运行了");
        try
        {
            if (LauncherSettings.Current.AutoBackupBeforeLaunch && Directory.Exists(Instance.PluginsDir))
            {
                try { new BackupService(Instance).Create("启动前自动备份", "pre-launch"); } catch { }
            }

            // 通过 Steam 启动：走 steam://rungameid/<appid>，这样 Steam 会接管进程，
            // 时长、成就、好友状态都能正常记录（直接起 exe 时 Steam 认不到）。
            if (viaSteam && Instance.AppId != 0)
            {
                Process.Start(new ProcessStartInfo("steam://rungameid/" + Instance.AppId) { UseShellExecute = true });
                return (true, "已通过 Steam 启动（会计入时长）");
            }

            var psi = new ProcessStartInfo(Instance.ExePath)
            {
                WorkingDirectory = Instance.Root,
                UseShellExecute = true
            };
            if (!string.IsNullOrWhiteSpace(args)) psi.Arguments = args;
            Process.Start(psi);
            return (true, "已启动游戏（未走 Steam，不记时长）");
        }
        catch (Exception ex)
        {
            return (false, "启动失败：" + ex.Message);
        }
    }

    public static void OpenFolder(string path)
    {
        try
        {
            if (Directory.Exists(path)) Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
            else if (File.Exists(path))
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        }
        catch { }
    }

    public static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }

    private string RootOf(string path) =>
        path.StartsWith(Instance.DisabledDir, StringComparison.OrdinalIgnoreCase) ? Instance.DisabledDir : Instance.PluginsDir;

    private void CleanupEmptyParents(string? dir) => CleanupEmptyParents(dir, dir is null ? Instance.PluginsDir : RootOf(dir));

    private static void CleanupEmptyParents(string? dir, string stopAt)
    {
        // 只清理 plugins / plugins_disabled 下面的空子目录，绝不删这两个根本身
        var guard = 0;
        while (dir is not null && guard++ < 8)
        {
            try
            {
                if (dir.Equals(stopAt, StringComparison.OrdinalIgnoreCase)) return;
                if (!Directory.Exists(dir)) return;
                if (Directory.EnumerateFileSystemEntries(dir).Any()) return;
                var parent = Path.GetDirectoryName(dir);
                Directory.Delete(dir);
                dir = parent;
            }
            catch { return; }
        }
    }
}
