using System.Text.Json.Serialization;

namespace CULauncher.Core.Models;

/// <summary>AI 助手设置（存在 exe 旁 data\ai-settings.json）。</summary>
public sealed class AiSettings
{
    /// <summary>预设：deepseek / openai / custom。</summary>
    public string Provider { get; set; } = "deepseek";

    /// <summary>OpenAI 兼容的接口根地址（不含 /chat/completions）。</summary>
    public string BaseUrl { get; set; } = "https://api.deepseek.com/v1";

    public string ApiKey { get; set; } = "";

    public string Model { get; set; } = "deepseek-chat";

    /// <summary>单次请求超时（秒）。</summary>
    public int TimeoutSeconds { get; set; } = 90;

    /// <summary>是否允许把日志片段发给模型（关闭时只发统计摘要）。</summary>
    public bool AllowLogUpload { get; set; } = true;

    /// <summary>是否允许执行修复动作（关闭时只给建议）。</summary>
    public bool AllowAutoFix { get; set; } = true;

    /// <summary>月度 Token 上限，0 = 不限制。</summary>
    public long MonthlyTokenBudget { get; set; } = 0;

    /// <summary>价格表：每 100 万 token 的输入/输出价格（人民币），用于估算花费。</summary>
    public double PriceInputPerMillion { get; set; } = 2.0;

    public double PriceOutputPerMillion { get; set; } = 8.0;

    [JsonIgnore]
    public bool HasKey => !string.IsNullOrWhiteSpace(ApiKey);

    [JsonIgnore]
    public string ProviderLabel => Provider switch
    {
        "openai" => "OpenAI",
        "custom" => "自定义（OpenAI 兼容）",
        _ => "DeepSeek"
    };

    public void ApplyPreset(string provider)
    {
        Provider = provider;
        switch (provider)
        {
            case "openai":
                BaseUrl = "https://api.openai.com/v1";
                Model = "gpt-4o-mini";
                PriceInputPerMillion = 0.15 * 7.2;
                PriceOutputPerMillion = 0.6 * 7.2;
                break;
            case "custom":
                if (string.IsNullOrWhiteSpace(BaseUrl) || BaseUrl.Contains("deepseek") || BaseUrl.Contains("openai.com"))
                    BaseUrl = "http://127.0.0.1:1234/v1";
                if (string.IsNullOrWhiteSpace(Model) || Model is "deepseek-chat" or "gpt-4o-mini")
                    Model = "local-model";
                break;
            default:
                BaseUrl = "https://api.deepseek.com/v1";
                Model = "deepseek-chat";
                PriceInputPerMillion = 2.0;
                PriceOutputPerMillion = 8.0;
                break;
        }
    }
}
