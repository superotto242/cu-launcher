using System.Text;
using System.Text.RegularExpressions;

namespace CULauncher.Core.Services;

public enum LogLevel { Trace, Debug, Info, Warning, Error, Fatal }

public sealed class LogEntry
{
    public int LineNumber { get; set; }
    public LogLevel Level { get; set; } = LogLevel.Info;
    public string Text { get; set; } = "";
    public DateTime? Time { get; set; }
    public string Category { get; set; } = "";
    public bool IsPluginLoad => Category == "plugin-load";
    public bool IsFramework => Category is "bepinex" or "harmony" or "chainloader" or "doorstop";
}

public sealed class LoadedPluginInfo
{
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
}

public sealed class LogDiagnosis
{
    public string FilePath { get; set; } = "";
    public DateTime? WrittenAt { get; set; }
    public int TotalLines { get; set; }
    public bool? DoorstopOk { get; set; }
    public string? BepInExVersion { get; set; }
    public int? PluginsToLoad { get; set; }
    public List<LoadedPluginInfo> Loaded { get; } = new();
    public List<string> MissingDependencies { get; } = new();
    public List<string> HarmonyFailures { get; } = new();
    public List<string> LoadFailures { get; } = new();
    public List<LogEntry> Errors { get; } = new();
    public List<string> Hints { get; } = new();

    public bool HasProblems => MissingDependencies.Count + HarmonyFailures.Count + LoadFailures.Count + Errors.Count > 0;
    public int LoadedCount => Loaded.Count;
}

/// <summary>
/// 读 BepInEx/LogOutput.log，判断框架是否真的注入成功、哪些插件加载了、哪些报错。
/// 这是"装完模组进游戏没反应"最主要的诊断入口。
/// </summary>
public static class LogAnalyzer
{
    private static readonly Regex TimeRe = new(@"^\[(?<t>[0-9:.\- ]{8,})\]\s*(?<rest>.*)$", RegexOptions.Compiled);
    private static readonly Regex LoadRe = new(@"Loading \[(?<name>[^\]]+)\s+(?<ver>[^\]]*)\]\s*$", RegexOptions.Compiled);

    public static LogDiagnosis Analyze(string logPath, int keepErrors = 200)
    {
        var d = new LogDiagnosis { FilePath = logPath };
        if (!File.Exists(logPath))
        {
            d.Hints.Add("还没有 LogOutput.log —— 说明游戏还没在装了 BepInEx 的情况下启动过，或者 doorstop 没生效。");
            return d;
        }
        try
        {
            d.WrittenAt = File.GetLastWriteTime(logPath);
            var lines = File.ReadAllLines(logPath, Encoding.UTF8);
            d.TotalLines = lines.Length;

            for (int i = 0; i < lines.Length; i++)
            {
                var line = lines[i].TrimEnd();
                if (line.Length == 0) continue;

                var level = LogLevel.Info;
                var body = line;
                DateTime? time = null;
                var tm = TimeRe.Match(line);
                if (tm.Success)
                {
                    if (DateTime.TryParse(tm.Groups["t"].Value, out var dt)) time = dt;
                    body = tm.Groups["rest"].Value;
                }

                if (body.StartsWith("[Message") || body.StartsWith("[Info")) level = LogLevel.Info;
                else if (body.StartsWith("[Warning")) level = LogLevel.Warning;
                else if (body.StartsWith("[Error")) level = LogLevel.Error;
                else if (body.StartsWith("[Fatal")) level = LogLevel.Fatal;
                else if (body.StartsWith("[Debug")) level = LogLevel.Debug;

                Classify(d, body, level, i + 1);

                if (level >= LogLevel.Warning && d.Errors.Count < keepErrors)
                    d.Errors.Add(new LogEntry { LineNumber = i + 1, Level = level, Text = body, Time = time, Category = "" });
            }

            BuildHints(d);
        }
        catch (Exception ex)
        {
            d.Hints.Add("读取日志失败：" + ex.Message);
        }
        return d;
    }

    private static void Classify(LogDiagnosis d, string body, LogLevel level, int lineNo)
    {
        if (body.Contains("BepInEx", StringComparison.OrdinalIgnoreCase) && d.BepInExVersion is null)
        {
            var m = Regex.Match(body, @"BepInEx\s+(?<v>[0-9]+\.[0-9]+\.[0-9]+(\.[0-9]+)?)");
            if (m.Success) d.BepInExVersion = m.Groups["v"].Value;
        }

        if (body.Contains("doorstop", StringComparison.OrdinalIgnoreCase) || body.Contains("winhttp", StringComparison.OrdinalIgnoreCase))
            d.DoorstopOk = true;

        if (body.Contains("plugins to load", StringComparison.OrdinalIgnoreCase))
        {
            var m = Regex.Match(body, @"(?<n>\d+)\s+plugins to load");
            if (m.Success) d.PluginsToLoad = int.Parse(m.Groups["n"].Value);
        }

        var lm = LoadRe.Match(body);
        if (lm.Success)
            d.Loaded.Add(new LoadedPluginInfo { Name = lm.Groups["name"].Value.Trim(), Version = lm.Groups["ver"].Value.Trim() });

        if (body.Contains("Could not find type named", StringComparison.OrdinalIgnoreCase))
            d.HarmonyFailures.Add(Clean(body));

        if (body.Contains("Could not load", StringComparison.OrdinalIgnoreCase) ||
            body.Contains("Failed to load", StringComparison.OrdinalIgnoreCase) ||
            body.Contains("Exception loading", StringComparison.OrdinalIgnoreCase))
            d.LoadFailures.Add(Clean(body));

        if (Regex.IsMatch(body, @"Missing|not found|找不到|requires|dependency", RegexOptions.IgnoreCase) &&
            Regex.IsMatch(body, @"dll|assembly|plugin|dependency|mod", RegexOptions.IgnoreCase))
            d.MissingDependencies.Add(Clean(body));
    }

    private static string Clean(string s)
    {
        var t = Regex.Replace(s, @"^\[[^\]]*\]\s*", "");
        return t.Length > 400 ? t[..400] + "…" : t;
    }

    private static void BuildHints(LogDiagnosis d)
    {
        if (d.TotalLines == 0)
        {
            d.Hints.Add("日志是空的：游戏启动后立刻退了，或者 BepInEx 完全没注入。");
            return;
        }
        if (d.BepInExVersion is null && d.PluginsToLoad is null)
        {
            d.Hints.Add("日志里没有 BepInEx 的启动信息 → 框架没有生效。检查 winhttp.dll、doorstop_config.ini 是否在游戏根目录，以及 doorstop 的 enabled 是否为 true。");
            return;
        }
        if (d.PluginsToLoad == 0)
            d.Hints.Add("BepInEx 报告 0 个插件待加载 → BepInEx/plugins 是空的，或插件被放进了子目录但 dll 不是有效的 BepInEx 插件。");
        if (d.PluginsToLoad is > 0 && d.LoadedCount == 0)
            d.Hints.Add($"框架说有 {d.PluginsToLoad} 个插件要加载，但日志里没有任何 Loading [...] 行 → 多数是依赖缺失或 dll 与游戏运行时版本不匹配（比如给 IL2CPP 编译的插件）。");
        if (d.LoadedCount > 0 && d.PluginsToLoad is > 0 && d.LoadedCount < d.PluginsToLoad)
            d.Hints.Add($"有 {d.PluginsToLoad - d.LoadedCount} 个插件声明加载但没打上 Loading → 见下方错误行。");
        if (d.MissingDependencies.Count > 0)
            d.Hints.Add("检测到疑似缺失依赖行 —— 去「模组管理」点右上角「依赖检查」，能看到缺哪个前置，还能一键补。");
        if (d.HarmonyFailures.Count > 0)
            d.Hints.Add($"有 {d.HarmonyFailures.Count} 条 Harmony「Could not find type named」→ 游戏版本更新后插件补丁点被改名/删除，这个模组需要作者更新。");
        if (d.LoadFailures.Count > 0)
            d.Hints.Add($"有 {d.LoadFailures.Count} 条加载失败 → 通常是 .NET 版本不匹配或同名 dll 冲突（plugins 里有两份同名库）。");
        if (!d.HasProblems && d.LoadedCount > 0)
            d.Hints.Add($"看起来正常：BepInEx {d.BepInExVersion ?? "?"} 加载了 {d.LoadedCount} 个插件，没有错误行。");
    }

    /// <summary>把错误行按插件名做归因，给 UI 的"某个模组最近出过错"用。</summary>
    public static Dictionary<string, int> ErrorCountByPlugin(string logPath)
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(logPath)) return map;
        var names = new List<string>();
        foreach (var line in File.ReadLines(logPath, Encoding.UTF8))
        {
            var lm = LoadRe.Match(line);
            if (lm.Success) names.Add(lm.Groups["name"].Value.Trim());
        }
        foreach (var line in File.ReadLines(logPath, Encoding.UTF8))
        {
            if (!line.Contains("[Error", StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var n in names)
            {
                if (n.Length >= 3 && line.Contains(n, StringComparison.OrdinalIgnoreCase))
                    map[n] = map.TryGetValue(n, out var c) ? c + 1 : 1;
            }
        }
        return map;
    }
}
