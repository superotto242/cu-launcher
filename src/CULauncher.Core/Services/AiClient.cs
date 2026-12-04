using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using CULauncher.Core.Models;

namespace CULauncher.Core.Services;

/// <summary>一次对话调用的结果。</summary>
public sealed class AiReply
{
    public bool Ok { get; init; }
    public string Text { get; init; } = "";
    public string? Error { get; init; }
    public long PromptTokens { get; init; }
    public long CompletionTokens { get; init; }
    public long TotalTokens => PromptTokens + CompletionTokens;
    public string Model { get; init; } = "";
}

/// <summary>
/// OpenAI 兼容的 Chat Completions 客户端（DeepSeek / OpenAI / 本地 LM Studio 等都能用）。
/// </summary>
public sealed class AiClient
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(180) };

    private readonly AiSettings _s;

    public AiClient(AiSettings settings) => _s = settings;

    /// <summary>发一条消息，返回纯文本。</summary>
    public async Task<AiReply> ChatAsync(string system, string user, bool wantJson = false, CancellationToken ct = default)
    {
        if (!_s.HasKey && _s.Provider != "custom")
            return new AiReply { Ok = false, Error = "还没有填 API Key（设置 → AI 助手）。" };

        var url = _s.BaseUrl.TrimEnd('/') + "/chat/completions";

        var payload = new Dictionary<string, object?>
        {
            ["model"] = _s.Model,
            ["temperature"] = 0.2,
            ["max_tokens"] = 2000,
            ["messages"] = new object[]
            {
                new { role = "system", content = system },
                new { role = "user", content = user }
            }
        };
        if (wantJson) payload["response_format"] = new { type = "json_object" };

        var first = await PostAsync(url, payload, ct);
        if (!first.Ok && first.Error is not null && first.Error.Contains("response_format", StringComparison.OrdinalIgnoreCase))
        {
            // 有些兼容实现不认 response_format，去掉再试一次
            payload.Remove("response_format");
            return await PostAsync(url, payload, ct);
        }
        return first;
    }

    private async Task<AiReply> PostAsync(string url, Dictionary<string, object?> payload, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, url);
            if (_s.HasKey)
                req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + _s.ApiKey);
            req.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(_s.TimeoutSeconds, 10, 600)));
            using var resp = await Http.SendAsync(req, cts.Token);
            var body = await resp.Content.ReadAsStringAsync(cts.Token);

            if (!resp.IsSuccessStatusCode)
            {
                var hint = resp.StatusCode switch
                {
                    HttpStatusCode.Unauthorized => "API Key 无效或已过期（401）。",
                    HttpStatusCode.Forbidden => "没有访问权限（403），检查 Key 或模型名。",
                    HttpStatusCode.NotFound => "接口地址或模型不存在（404），检查 BaseUrl 与模型名。",
                    HttpStatusCode.TooManyRequests => "调用太频繁（429），等一会儿再试。",
                    _ => $"接口返回 {(int)resp.StatusCode}。"
                };
                return new AiReply { Ok = false, Error = hint + " " + Trim(body, 300) };
            }

            using var doc = JsonDocument.Parse(body);
            var text = "";
            long pt = 0, ct2 = 0;
            if (doc.RootElement.TryGetProperty("choices", out var choices) && choices.GetArrayLength() > 0
                && choices[0].TryGetProperty("message", out var msg) && msg.TryGetProperty("content", out var content))
            {
                text = content.GetString() ?? "";
            }
            if (doc.RootElement.TryGetProperty("usage", out var usage))
            {
                if (usage.TryGetProperty("prompt_tokens", out var p) && p.TryGetInt64(out var pv)) pt = pv;
                if (usage.TryGetProperty("completion_tokens", out var c) && c.TryGetInt64(out var cv)) ct2 = cv;
            }
            if (string.IsNullOrWhiteSpace(text))
                return new AiReply { Ok = false, Error = "模型没有返回内容。" };

            AiStore.Record(_s.Model, pt, ct2);
            return new AiReply
            {
                Ok = true, Text = text, PromptTokens = pt, CompletionTokens = ct2, Model = _s.Model
            };
        }
        catch (OperationCanceledException)
        {
            return new AiReply { Ok = false, Error = "请求超时（可以到设置里把超时调大）。" };
        }
        catch (Exception ex)
        {
            return new AiReply { Ok = false, Error = ex.Message };
        }
    }

    /// <summary>连通性测试：发一句最短的话，确认 Key / 地址 / 模型名都对。</summary>
    public async Task<AiReply> TestAsync(CancellationToken ct = default)
    {
        var r = await ChatAsync("你是一个连通性测试，只回复 OK。", "回复 OK", false, ct);
        return r;
    }

    private static string Trim(string s, int n)
    {
        s = s.Replace("\r", " ").Replace("\n", " ");
        return s.Length <= n ? s : s[..n] + "…";
    }
}
