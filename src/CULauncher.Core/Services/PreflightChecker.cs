using System.Text;
using CULauncher.Core.Models;

namespace CULauncher.Core.Services;

/// <summary>启动前体检：不看日志，只看磁盘上的东西能提前发现的问题。</summary>
public sealed class PreflightReport
{
    public List<string> Items { get; } = new();
    public int Problems { get; set; }
    public bool Clean => Problems == 0;

    public void Add(string text, bool problem = false)
    {
        Items.Add((problem ? "⚠ " : "· ") + text);
        if (problem) Problems++;
    }

    public string ToText() => string.Join("\n", Items);
}

public static class PreflightChecker
{
    public static PreflightReport Run(GameInstance inst, ModScanResult? scan = null)
    {
        var r = new PreflightReport();
        var status = BepInExProbe.Inspect(inst);
        if (!status.Installed)
        {
            r.Add("没有检测到 BepInEx 框架，模组不会生效。", true);
            return r;
        }
        if (!status.DoorstopEnabled)
            r.Add("doorstop 被关掉了，BepInEx 不会加载。", true);

        scan ??= new ModManager(inst).Scan();

        // 重复 GUID：同一个插件被装了两份，Harmony 可能双重补丁
        foreach (var g in scan.Mods.Where(m => m.Enabled && !string.IsNullOrWhiteSpace(m.PluginGuid))
                                   .GroupBy(m => m.PluginGuid!, StringComparer.OrdinalIgnoreCase)
                                   .Where(g => g.Count() > 1))
        {
            r.Add($"同一个 GUID 被装了 {g.Count()} 份：{g.Key} → " +
                  string.Join("、", g.Select(m => m.RelPath)), true);
        }

        // 只有库 dll、没有插件 dll 的条目（多半是解压不完整）
        foreach (var m in scan.Mods.Where(m => m.Enabled && string.IsNullOrWhiteSpace(m.PluginGuid) && m.PluginDlls.Count == 0))
            r.Add($"{m.RelPath} 里没有找到 BepInPlugin 插件（可能只是依赖库，或安装不完整）");

        try
        {
            var rep = DependencyInspector.Inspect(inst, new ModStateStore(inst));
            foreach (var i in rep.Issues.Where(i => i.Kind != DepIssueKind.LogHint).Take(6))
                r.Add($"{i.ModName} 的依赖 {i.Guid} {i.KindText}", true);
        }
        catch { }

        // 启用了但文件已经不在（脏记录）
        var mgr = new ModManager(inst);
        foreach (var m in scan.Mods)
        {
            var p = m.Enabled ? mgr.EnabledPath(m.RelPath) : mgr.DisabledPath(m.RelPath);
            if (!File.Exists(p) && !Directory.Exists(p))
                r.Add($"{m.RelPath} 记录在案但磁盘上找不到文件", true);
        }

        if (mgr.IsGameRunning())
            r.Add("游戏进程正在运行，改动模组前建议先退出游戏。", true);

        if (r.Items.Count == 0)
            r.Add("没有发现明显问题。");
        return r;
    }
}
