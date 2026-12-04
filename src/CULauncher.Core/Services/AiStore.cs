using System.Text.Json;
using CULauncher.Core.Models;

namespace CULauncher.Core.Services;

/// <summary>AI 设置与用量统计的落盘位置与读写。</summary>
public static class AiStore
{
    private static readonly JsonSerializerOptions Opts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static string SettingsPath => Path.Combine(AppPaths.DataDir, "ai-settings.json");
    public static string UsagePath => Path.Combine(AppPaths.DataDir, "ai-usage.json");

    private static AiSettings? _settings;

    public static AiSettings Settings => _settings ??= LoadSettings();

    private static AiSettings LoadSettings()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var json = File.ReadAllText(SettingsPath);
                var s = JsonSerializer.Deserialize<AiSettings>(json, Opts);
                if (s is not null) return s;
            }
        }
        catch { /* 配置坏了就用默认值 */ }
        return new AiSettings();
    }

    public static void SaveSettings(AiSettings settings)
    {
        _settings = settings;
        try
        {
            Directory.CreateDirectory(AppPaths.DataDir);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(settings, Opts));
        }
        catch { /* 忽略写入失败 */ }
    }

    private static AiUsageFile? _usage;

    public static AiUsageFile Usage => _usage ??= LoadUsage();

    private static AiUsageFile LoadUsage()
    {
        try
        {
            if (File.Exists(UsagePath))
            {
                var json = File.ReadAllText(UsagePath);
                var u = JsonSerializer.Deserialize<AiUsageFile>(json, Opts);
                if (u is not null) return u;
            }
        }
        catch { }
        return new AiUsageFile();
    }

    public static void SaveUsage()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataDir);
            File.WriteAllText(UsagePath, JsonSerializer.Serialize(Usage, Opts));
        }
        catch { }
    }

    /// <summary>记录一次调用。</summary>
    public static void Record(string model, long promptTokens, long completionTokens)
    {
        var u = Usage;
        var day = DateTime.Now.ToString("yyyy-MM-dd");
        u.TotalPrompt += promptTokens;
        u.TotalCompletion += completionTokens;
        u.Calls++;

        var bucket = u.Days.FirstOrDefault(d => d.Date == day);
        if (bucket is null)
        {
            bucket = new AiUsageDay { Date = day };
            u.Days.Add(bucket);
        }
        bucket.Prompt += promptTokens;
        bucket.Completion += completionTokens;
        bucket.Calls++;

        var mb = u.Models.FirstOrDefault(m => m.Model == model);
        if (mb is null)
        {
            mb = new AiUsageModel { Model = model };
            u.Models.Add(mb);
        }
        mb.Prompt += promptTokens;
        mb.Completion += completionTokens;
        mb.Calls++;

        // 只保留最近 120 天
        if (u.Days.Count > 120)
            u.Days = u.Days.OrderByDescending(d => d.Date).Take(120).OrderBy(d => d.Date).ToList();

        SaveUsage();
    }

    public static string CostText(long prompt, long completion)
    {
        var s = Settings;
        var cost = prompt / 1_000_000.0 * s.PriceInputPerMillion + completion / 1_000_000.0 * s.PriceOutputPerMillion;
        return cost < 0.01 ? "<¥0.01" : $"¥{cost:0.00}";
    }
}

public sealed class AiUsageFile
{
    public long TotalPrompt { get; set; }
    public long TotalCompletion { get; set; }
    public int Calls { get; set; }
    public List<AiUsageDay> Days { get; set; } = new();
    public List<AiUsageModel> Models { get; set; } = new();

    public long TotalTokens => TotalPrompt + TotalCompletion;

    public AiUsageDay Today => Days.FirstOrDefault(d => d.Date == DateTime.Now.ToString("yyyy-MM-dd")) ?? new AiUsageDay { Date = "-" };

    public AiUsageMonth Month
    {
        get
        {
            var prefix = DateTime.Now.ToString("yyyy-MM");
            var days = Days.Where(d => d.Date.StartsWith(prefix)).ToList();
            return new AiUsageMonth
            {
                Prompt = days.Sum(d => d.Prompt),
                Completion = days.Sum(d => d.Completion),
                Calls = days.Sum(d => d.Calls)
            };
        }
    }
}

public sealed class AiUsageDay
{
    public string Date { get; set; } = "";
    public long Prompt { get; set; }
    public long Completion { get; set; }
    public int Calls { get; set; }
    public long Tokens => Prompt + Completion;
}

public sealed class AiUsageModel
{
    public string Model { get; set; } = "";
    public long Prompt { get; set; }
    public long Completion { get; set; }
    public int Calls { get; set; }
    public long Tokens => Prompt + Completion;
}

public sealed class AiUsageMonth
{
    public long Prompt { get; set; }
    public long Completion { get; set; }
    public int Calls { get; set; }
    public long Tokens => Prompt + Completion;
}
