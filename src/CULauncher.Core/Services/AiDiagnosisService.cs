using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CULauncher.Core.Models;

namespace CULauncher.Core.Services;

public sealed class DiagnosisFinding
{
    public string Name { get; set; } = "";
    public string? RelPath { get; set; }
    public string Reason { get; set; } = "";
}

public sealed class DiagnosisAction
{
    /// <summary>disable_mod / enable_mod / rollback_recent / open_url / note</summary>
    public string Kind { get; set; } = "note";
    public string? RelPath { get; set; }
    public string? Name { get; set; }
    public string? Url { get; set; }
    public string Reason { get; set; } = "";

    [JsonIgnore]
    public string KindLabel => Kind switch
    {
        "disable_mod" => "禁用模组",
        "enable_mod" => "启用模组",
        "rollback_recent" => "回滚最近安装",
        "open_url" => "打开网页",
        _ => "建议"
    };
}

public sealed class DiagnosisResult
{
    public string Summary { get; set; } = "";
    public int Confidence { get; set; }
    public List<DiagnosisFinding> Findings { get; set; } = new();
    public List<DiagnosisAction> Actions { get; set; } = new();
    public string RawJson { get; set; } = "";
    public long PromptTokens { get; set; }
    public long CompletionTokens { get; set; }
    public string Model { get; set; } = "";
    public DateTime At { get; set; } = DateTime.Now;

    [JsonIgnore]
    public string ConfidenceText => Confidence <= 0 ? "未知" : $"{Math.Clamp(Confidence, 0, 100)}%";
}

/// <summary>把证据交给模型，拿回受控的诊断 JSON。</summary>
public sealed class AiDiagnosisService
{
    private readonly AiSettings _settings;

    public AiDiagnosisService(AiSettings settings) => _settings = settings;

    private const string SystemPrompt = """
你是《未知伤亡 / Casualties: Unknown》（Unity 2022.3 + BepInEx 5 + Harmony）模组管理器 CUL启动器 的排障助手。
用户游戏启动卡死或功能异常，你要根据证据给出最可能的原因和可执行的修复动作。

硬性要求：
1. 只输出一个 JSON 对象，不要任何解释文字、不要 markdown 代码块。
2. 结构：{"summary":"一句话结论","confidence":0-100,"findings":[{"name":"涉及模组或框架","relPath":"可为空","reason":"为什么怀疑它"}],"actions":[{"kind":"disable_mod|enable_mod|rollback_recent|open_url|note","relPath":"模组的 plugins 相对路径，可为空","name":"模组显示名，可为空","url":"open_url 时填","reason":"为什么做这一步"}]}
3. actions 最多 5 条，按优先级排序。只能使用上面列出的 kind，禁止编造其他动作。
4. 判断优先级：缺前置/类型加载失败 > 游戏更新导致字段方法改名（MissingFieldException/MissingMethodException）> 资源目录未随 dll 安装（DirectoryNotFoundException）> 两个模组补丁同一方法冲突 > 新装模组本身有 bug > 配置错误。
5. 证据里只有"某个模组最近装/改过"时，优先建议禁用该模组验证，而不是一次禁用一堆。
6. 没有把握就把 confidence 写低，并在 summary 说明需要用户提供什么（例如进游戏复现一次、贴 Player.log）。
""";

    public async Task<(DiagnosisResult? result, string? error)> DiagnoseAsync(
        DiagnosisEvidence evidence, CancellationToken ct = default)
    {
        var client = new AiClient(_settings);
        var prompt = evidence.ToPrompt(_settings.AllowLogUpload ? 14000 : 6000);
        var reply = await client.ChatAsync(SystemPrompt, prompt, wantJson: true, ct);
        if (!reply.Ok)
            return (null, reply.Error ?? "调用失败");

        var json = ExtractJson(reply.Text);
        try
        {
            var obj = JsonSerializer.Deserialize<DiagnosisResult>(json, JsonOpts);
            if (obj is null) return (null, "模型返回的不是有效 JSON。");
            obj.RawJson = json;
            obj.PromptTokens = reply.PromptTokens;
            obj.CompletionTokens = reply.CompletionTokens;
            obj.Model = reply.Model;
            obj.Summary = string.IsNullOrWhiteSpace(obj.Summary) ? "（模型没有给出结论）" : obj.Summary;
            obj.Actions = obj.Actions.Where(a => a.Kind is "disable_mod" or "enable_mod" or "rollback_recent" or "open_url" or "note")
                                     .Take(5).ToList();
            return (obj, null);
        }
        catch (Exception ex)
        {
            return (null, "解析诊断结果失败：" + ex.Message);
        }
    }

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true
    };

    private static string ExtractJson(string text)
    {
        var t = text.Trim();
        if (t.StartsWith("```", StringComparison.Ordinal))
        {
            var i = t.IndexOf('{');
            var j = t.LastIndexOf('}');
            if (i >= 0 && j > i) t = t[i..(j + 1)];
        }
        var start = t.IndexOf('{');
        var end = t.LastIndexOf('}');
        if (start >= 0 && end > start) t = t[start..(end + 1)];
        return t;
    }
}
