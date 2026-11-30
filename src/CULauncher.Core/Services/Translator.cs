using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace CULauncher.Core.Services;

/// <summary>
/// 把英文（模组名 / 摘要 / 描述）翻成中文。用两个公开接口：
/// 先试 Google 的免费 gtx 端点，失败再退回 MyMemory；结果缓存在 data\cache\translations.json，
/// 同一个字符串只请求一次。离线或不翻也行——调用方拿到的就是原文。
/// </summary>
public static class Translator
{
    private static readonly object Gate = new();
    private static Dictionary<string, string>? _cache;
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    private static string CachePath => Path.Combine(AppPaths.DataDir, "cache", "translations.json");

    public static bool HasCjk(string? text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        foreach (var c in text)
            if (c is >= '\u4e00' and <= '\u9fff' || c is >= '\u3400' and <= '\u4dbf') return true;
        return false;
    }

    private static Dictionary<string, string> Cache
    {
        get
        {
            if (_cache is not null) return _cache;
            try
            {
                if (File.Exists(CachePath))
                {
                    var json = File.ReadAllText(CachePath, Encoding.UTF8);
                    _cache = JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? new();
                }
                else _cache = new();
            }
            catch { _cache = new(); }
            return _cache;
        }
    }

    private static void SaveCache()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CachePath)!);
            var dict = Cache;
            // 别让它无限长
            if (dict.Count > 4000)
            {
                var keep = dict.TakeLast(2000).ToDictionary(kv => kv.Key, kv => kv.Value);
                _cache = keep;
            }
            File.WriteAllText(CachePath, JsonSerializer.Serialize(_cache, new JsonSerializerOptions { WriteIndented = false }), Encoding.UTF8);
        }
        catch { /* 缓存写不进去不影响使用 */ }
    }

    /// <summary>翻译一段文本；已经是中文或翻译失败时返回原文。</summary>
    public static async Task<string> TranslateAsync(string? text, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text)) return text ?? "";
        if (HasCjk(text)) return text;

        var trimmed = text.Trim();
        lock (Gate)
        {
            if (Cache.TryGetValue(trimmed, out var hit)) return hit;
        }

        string? result = null;
        try { result = await GoogleAsync(trimmed, ct); } catch { }
        if (string.IsNullOrWhiteSpace(result))
        {
            try { result = await MyMemoryAsync(trimmed, ct); } catch { }
        }

        if (string.IsNullOrWhiteSpace(result) || result.Trim() == trimmed) return text;

        var clean = result.Trim();
        lock (Gate) Cache[trimmed] = clean;
        SaveCache();
        return clean;
    }

    private static async Task<string?> GoogleAsync(string text, CancellationToken ct)
    {
        var q = Uri.EscapeDataString(text.Length > 4500 ? text[..4500] : text);
        var url = "https://translate.googleapis.com/translate_a/single?client=gtx&sl=auto&tl=zh-CN&dt=t&q=" + q;
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64)");
        using var resp = await Http.SendAsync(req, ct);
        if (!resp.IsSuccessStatusCode) return null;
        var body = await resp.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(body);
        if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0) return null;
        var segs = doc.RootElement[0];
        if (segs.ValueKind != JsonValueKind.Array) return null;
        var sb = new StringBuilder();
        foreach (var seg in segs.EnumerateArray())
        {
            if (seg.ValueKind == JsonValueKind.Array && seg.GetArrayLength() > 0 &&
                seg[0].ValueKind == JsonValueKind.String)
                sb.Append(seg[0].GetString());
        }
        return sb.Length == 0 ? null : sb.ToString();
    }

    private static async Task<string?> MyMemoryAsync(string text, CancellationToken ct)
    {
        var q = Uri.EscapeDataString(text.Length > 450 ? text[..450] : text);
        var url = "https://api.mymemory.translated.net/get?langpair=en|zh-CN&q=" + q;
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("User-Agent", "CULauncher/1.1");
        using var resp = await Http.SendAsync(req, ct);
        if (!resp.IsSuccessStatusCode) return null;
        var body = await resp.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(body);
        if (!doc.RootElement.TryGetProperty("responseData", out var rd)) return null;
        if (!rd.TryGetProperty("translatedText", out var t) || t.ValueKind != JsonValueKind.String) return null;
        var s = t.GetString() ?? "";
        // MyMemory 配额用完时会返回一段英文说明
        if (s.Contains("MYMEMORY WARNING", StringComparison.OrdinalIgnoreCase) ||
            s.Contains("QUOTA", StringComparison.OrdinalIgnoreCase)) return null;
        return s;
    }
}
