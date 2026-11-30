using System.Text.RegularExpressions;

namespace CULauncher.Core.Services;

/// <summary>
/// Nexus 的简介/描述里混着 BBCode（[size=4][b]…[/b][/size]、[url=…]…[/url]、[list][*]…[/list]），
/// 直接显示给玩家会变成一堆方括号。这里做一次轻量清洗：保留文字，丢掉排版标记。
/// </summary>
public static class TextCleanup
{
    private static readonly Regex TagRegex = new(@"\[/?(?:b|i|u|s|size|color|font|center|left|right|justify|quote|code|spoiler|list|url|img|youtube|font|sup|sub|hr|br|p|h[1-6]|user|member|media|mod|game|file|collection|npc|skill|perk|item)(?:[=\s][^\]]*)?\]",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex StarRegex = new(@"\[\*\]", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex BrRegex = new(@"<\s*br\s*/?\s*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex TagAnyRegex = new(@"</?[a-zA-Z][^>]{0,40}>", RegexOptions.Compiled);

    /// <summary>去掉 BBCode / HTML 标记，换成纯文本（保留换行）。</summary>
    public static string StripBbCode(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var s = text.Replace("\r\n", "\n");
        s = BrRegex.Replace(s, "\n");
        s = TagRegex.Replace(s, "");
        s = StarRegex.Replace(s, "· ");
        s = TagAnyRegex.Replace(s, "");
        s = s.Replace("&nbsp;", " ").Replace("&amp;", "&").Replace("&lt;", "<").Replace("&gt;", ">")
             .Replace("&quot;", "\"").Replace("&#39;", "'");
        // 收敛空行
        s = Regex.Replace(s, @"[ \t]+\n", "\n");
        s = Regex.Replace(s, @"\n{3,}", "\n\n");
        return s.Trim();
    }

    /// <summary>压成一行，适合放列表卡片。</summary>
    public static string OneLine(string? text, int max = 220)
    {
        var s = StripBbCode(text).Replace('\n', ' ');
        s = Regex.Replace(s, @"\s{2,}", " ");
        if (s.Length > max) s = s[..max].TrimEnd() + "…";
        return s;
    }
}
