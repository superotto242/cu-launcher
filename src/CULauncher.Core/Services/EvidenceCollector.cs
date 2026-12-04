using System.Diagnostics;
using System.Text;
using CULauncher.Core.Models;

namespace CULauncher.Core.Services;

/// <summary>一次诊断需要喂给模型的证据（也可以直接给用户看）。</summary>
public sealed class DiagnosisEvidence
{
    public string InstanceName { get; set; } = "";
    public string GameRoot { get; set; } = "";
    public string BepInExSummary { get; set; } = "";
    public int ModCount { get; set; }
    public int EnabledCount { get; set; }
    public string ModsTable { get; set; } = "";
    public string DepIssues { get; set; } = "";
    public string RecentChanges { get; set; } = "";
    public string PreflightFindings { get; set; } = "";
    public string BepInExLogTail { get; set; } = "";
    public string PlayerLogTail { get; set; } = "";
    public string ErrorAggregate { get; set; } = "";
    public string SystemEvents { get; set; } = "";
    public string? LastLaunchResult { get; set; }
    public DateTime BuiltAt { get; set; } = DateTime.Now;

    /// <summary>拼成给模型看的纯文本（≤ maxChars）。</summary>
    public string ToPrompt(int maxChars = 12000)
    {
        var sb = new StringBuilder();
        sb.AppendLine("【实例】" + InstanceName + "  " + GameRoot);
        sb.AppendLine("【框架】" + BepInExSummary);
        sb.AppendLine($"【模组】共 {ModCount} 个，启用 {EnabledCount} 个");
        sb.AppendLine("【模组清单】名字 | GUID | 版本 | 启用 | 来源 | 安装时间 | 备注");
        sb.AppendLine(ModsTable);
        if (!string.IsNullOrWhiteSpace(DepIssues))
        {
            sb.AppendLine("【依赖检查】");
            sb.AppendLine(DepIssues);
        }
        if (!string.IsNullOrWhiteSpace(PreflightFindings))
        {
            sb.AppendLine("【启动前体检】");
            sb.AppendLine(PreflightFindings);
        }
        if (!string.IsNullOrWhiteSpace(RecentChanges))
        {
            sb.AppendLine("【最近 72 小时变动】");
            sb.AppendLine(RecentChanges);
        }
        if (!string.IsNullOrWhiteSpace(ErrorAggregate))
        {
            sb.AppendLine("【异常聚合】");
            sb.AppendLine(ErrorAggregate);
        }
        if (!string.IsNullOrWhiteSpace(BepInExLogTail))
        {
            sb.AppendLine("【BepInEx LogOutput.log 末尾】");
            sb.AppendLine(BepInExLogTail);
        }
        if (!string.IsNullOrWhiteSpace(PlayerLogTail))
        {
            sb.AppendLine("【Unity Player.log 末尾】");
            sb.AppendLine(PlayerLogTail);
        }
        if (!string.IsNullOrWhiteSpace(SystemEvents))
        {
            sb.AppendLine("【系统事件（应用挂起/崩溃）】");
            sb.AppendLine(SystemEvents);
        }
        if (!string.IsNullOrWhiteSpace(LastLaunchResult))
        {
            sb.AppendLine("【上次启动结果】" + LastLaunchResult);
        }

        var text = sb.ToString();
        if (text.Length > maxChars) text = text[^maxChars..];
        return text;
    }
}

/// <summary>把游戏现场收集成证据：模组清单、依赖、日志末尾、异常聚合、最近变动。</summary>
public static class EvidenceCollector
{
    public static DiagnosisEvidence Collect(GameInstance inst, bool includeLogTail = true, string? lastLaunch = null)
    {
        var ev = new DiagnosisEvidence
        {
            InstanceName = inst.Name,
            GameRoot = inst.Root,
            BepInExSummary = BepInExProbe.Inspect(inst).Summary,
            LastLaunchResult = lastLaunch
        };

        var mgr = new ModManager(inst);
        ModScanResult scan;
        try { scan = mgr.Scan(); }
        catch { scan = new ModScanResult(); }

        ev.ModCount = scan.Mods.Count;
        ev.EnabledCount = scan.Mods.Count(m => m.Enabled);

        var sb = new StringBuilder();
        foreach (var m in scan.Mods.OrderBy(m => m.RelPath, StringComparer.OrdinalIgnoreCase))
        {
            var rec = mgr.Store.GetRecord(m.RelPath);
            var src = m.Source?.Label ?? rec?.Source?.Label ?? "本地";
            var inst2 = rec?.InstalledAt?.ToLocalTime().ToString("MM-dd HH:mm") ?? "-";
            var note = m.Warnings.Count > 0 ? string.Join("; ", m.Warnings.Take(2)) : "";
            sb.AppendLine($"{m.DisplayName} | {m.PluginGuid ?? "-"} | {m.Version ?? m.AssemblyVersion ?? "-"} | {(m.Enabled ? "启用" : "禁用")} | {src} | {inst2} | {note}");
        }
        ev.ModsTable = sb.ToString();

        try
        {
            var rep = DependencyInspector.Inspect(inst, mgr.Store);
            var dsb = new StringBuilder();
            foreach (var i in rep.Issues.Take(15))
                dsb.AppendLine($"- [{i.KindText}] {i.ModName} 缺 {i.Guid}（{i.Detail}）");
            ev.DepIssues = dsb.ToString().Trim();
        }
        catch { }

        // 最近 72 小时有改动的插件
        try
        {
            var since = DateTime.Now.AddHours(-72);
            var list = new List<string>();
            foreach (var m in scan.Mods)
            {
                var path = m.Enabled ? mgr.EnabledPath(m.RelPath) : mgr.DisabledPath(m.RelPath);
                DateTime t;
                try { t = File.Exists(path) ? File.GetLastWriteTime(path) : Directory.GetLastWriteTime(path); }
                catch { continue; }
                if (t >= since)
                    list.Add($"{m.DisplayName}（{(m.Enabled ? "启用" : "禁用")}，{t:MM-dd HH:mm} 改动）");
            }
            ev.RecentChanges = string.Join("\n", list.Take(20));
        }
        catch { }

        try { ev.PreflightFindings = PreflightChecker.Run(inst, scan).ToText(); }
        catch { }

        if (includeLogTail)
        {
            ev.BepInExLogTail = Tail(inst.LogFile, 120);
            ev.PlayerLogTail = Tail(PlayerLogPath(), 120);
            ev.ErrorAggregate = AggregateErrors(inst.LogFile) + AggregateErrors(PlayerLogPath());
        }

        ev.SystemEvents = SystemEventReader.RecentHangs(TimeSpan.FromDays(3));
        return ev;
    }

    public static string PlayerLogPath()
    {
        var low = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(low + "Low", "Orsoniks", "CasualtiesUnknown", "Player.log");
    }

    private static string Tail(string path, int lines)
    {
        try
        {
            if (!File.Exists(path)) return "（文件不存在：" + path + "）";
            var all = File.ReadAllLines(path);
            var take = all.TakeLast(lines).ToArray();
            return string.Join("\n", take);
        }
        catch (Exception ex)
        {
            return "（读取失败：" + ex.Message + "）";
        }
    }

    private static string AggregateErrors(string path)
    {
        try
        {
            if (!File.Exists(path)) return "";
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var line in File.ReadLines(path))
            {
                if (!line.Contains("Exception", StringComparison.OrdinalIgnoreCase) &&
                    !line.Contains("[Error", StringComparison.OrdinalIgnoreCase)) continue;
                var key = line.Trim();
                if (key.Length > 160) key = key[..160];
                counts.TryGetValue(key, out var c);
                counts[key] = c + 1;
            }
            if (counts.Count == 0) return "";
            var sb = new StringBuilder();
            foreach (var kv in counts.OrderByDescending(k => k.Value).Take(12))
                sb.AppendLine($"{kv.Value}× {kv.Key}");
            return sb.ToString();
        }
        catch { return ""; }
    }
}

/// <summary>读 Windows 事件日志里的 Application Hang / 崩溃（无权访问时静默返回空）。</summary>
public static class SystemEventReader
{
    public static string RecentHangs(TimeSpan span)
    {
        try
        {
            using var log = new EventLog("Application");
            var since = DateTime.Now - span;
            var list = new List<string>();
            for (var i = log.Entries.Count - 1; i >= 0 && i > log.Entries.Count - 400; i--)
            {
                var e = log.Entries[i];
                if (e.TimeGenerated < since) break;
                if (e.Source is "Application Hang" or "Application Error" or "Windows Error Reporting")
                {
                    var msg = (e.Message ?? "").Replace("\r", " ").Replace("\n", " ");
                    if (msg.Length > 220) msg = msg[..220];
                    list.Add($"{e.TimeGenerated:MM-dd HH:mm} [{e.Source}] {msg}");
                    if (list.Count >= 6) break;
                }
            }
            return string.Join("\n", list);
        }
        catch { return ""; }
    }
}
