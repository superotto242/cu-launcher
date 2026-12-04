using CULauncher.Core.Models;

namespace CULauncher.Core.Services;

/// <summary>执行 AI 给出的白名单动作（每个动作都可回滚：只移动文件、只调已装接口）。</summary>
public sealed class FixExecutor
{
    private readonly ModManager _mgr;

    public FixExecutor(GameInstance inst) => _mgr = new ModManager(inst);

    /// <summary>按 relPath / 名字（模糊）找到模组。</summary>
    public ModEntry? Find(ModScanResult scan, DiagnosisAction action)
    {
        if (!string.IsNullOrWhiteSpace(action.RelPath))
        {
            var hit = scan.Mods.FirstOrDefault(m => string.Equals(m.RelPath, action.RelPath, StringComparison.OrdinalIgnoreCase));
            if (hit is not null) return hit;
        }
        if (!string.IsNullOrWhiteSpace(action.Name))
        {
            var n = action.Name.Trim();
            var hit = scan.Mods.FirstOrDefault(m => string.Equals(m.DisplayName, n, StringComparison.OrdinalIgnoreCase))
                   ?? scan.Mods.FirstOrDefault(m => m.DisplayName.Contains(n, StringComparison.OrdinalIgnoreCase))
                   ?? scan.Mods.FirstOrDefault(m => m.RelPath.Contains(n, StringComparison.OrdinalIgnoreCase));
            if (hit is not null) return hit;
        }
        return null;
    }

    /// <summary>执行一条动作，返回是否成功与说明。</summary>
    public (bool ok, string message) Execute(DiagnosisAction action, ModScanResult scan)
    {
        try
        {
            switch (action.Kind)
            {
                case "disable_mod":
                {
                    var m = Find(scan, action);
                    if (m is null) return (false, "没找到要禁用的模组：" + (action.Name ?? action.RelPath));
                    if (!m.Enabled) return (true, $"{m.DisplayName} 本来就是禁用状态。");
                    var r = _mgr.SetEnabled(m, false);
                    return (r.ok, r.ok ? $"已禁用 {m.DisplayName}" : r.message);
                }
                case "enable_mod":
                {
                    var m = Find(scan, action);
                    if (m is null) return (false, "没找到要启用的模组：" + (action.Name ?? action.RelPath));
                    if (m.Enabled) return (true, $"{m.DisplayName} 已经是启用状态。");
                    var r = _mgr.SetEnabled(m, true);
                    return (r.ok, r.ok ? $"已启用 {m.DisplayName}" : r.message);
                }
                case "rollback_recent":
                {
                    var since = DateTime.Now.AddDays(-3);
                    var recent = scan.Mods.Where(m =>
                    {
                        var rec = _mgr.Store.GetRecord(m.RelPath);
                        var t = rec?.InstalledAt?.ToLocalTime();
                        return m.Enabled && t is not null && t >= since;
                    }).ToList();
                    if (recent.Count == 0) return (true, "最近 3 天没有新装的模组可回滚。");
                    var (ok, errors) = _mgr.SetManyEnabled(recent, false);
                    var msg = $"已禁用最近安装的 {ok} 个模组：" + string.Join("、", recent.Take(5).Select(m => m.DisplayName));
                    if (errors.Count > 0) msg += $"，{errors.Count} 个失败。";
                    return (ok > 0, msg);
                }
                case "open_url":
                {
                    if (string.IsNullOrWhiteSpace(action.Url)) return (false, "没有可打开的链接。");
                    ModManager.OpenUrl(action.Url);
                    return (true, "已在浏览器打开：" + action.Url);
                }
                default:
                    return (true, string.IsNullOrWhiteSpace(action.Reason) ? "（建议）" : action.Reason);
            }
        }
        catch (Exception ex)
        {
            return (false, "执行失败：" + ex.Message);
        }
    }
}
