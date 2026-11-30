using System.Text;
using System.Text.RegularExpressions;

namespace CULauncher.Core.Services;

public sealed class ConfigSetting
{
    public int LineIndex { get; set; }
    public string Section { get; set; } = "";
    public string Key { get; set; } = "";
    public string Value { get; set; } = "";
    public string Description { get; set; } = "";
    public string TypeName { get; set; } = "String";
    public string? DefaultValue { get; set; }
    public string? AcceptableValues { get; set; }
    public double? RangeFrom { get; set; }
    public double? RangeTo { get; set; }
    public string[]? Choices => AcceptableValues?.Split(',', StringSplitOptions.TrimEntries)
        .Where(s => s.Length > 0).ToArray();

    public bool IsBoolean => TypeName.Equals("Boolean", StringComparison.OrdinalIgnoreCase);
    public bool IsNumeric => TypeName is "Single" or "Int32" or "Int64" or "Double" or "UInt32";
    public bool IsEnum => Choices is { Length: > 0 } && !IsBoolean;
    public bool IsHotkey => TypeName.Contains("Shortcut", StringComparison.OrdinalIgnoreCase);

    public bool BoolValue
    {
        get => bool.TryParse(Value.Trim(), out var b) && b;
        set => Value = value ? "true" : "false";
    }
}

/// <summary>
/// BepInEx .cfg 读写。保存时只改写 `Key = Value` 那些行，注释/顺序/描述原样保留，
/// 这样游戏侧和 ConfigurationManager 都不会因为格式变化而重置用户配置。
/// </summary>
public sealed class ConfigFile
{
    private static readonly Regex SettingLine = new(@"^(?<key>[A-Za-z0-9_\-.]+)\s*=\s?(?<value>.*)$", RegexOptions.Compiled);
    private static readonly Regex SectionLine = new(@"^\[(?<name>[^\]]+)\]\s*$", RegexOptions.Compiled);

    private readonly List<string> _lines = new();

    public string FilePath { get; }
    public List<string> Header { get; } = new();
    public List<ConfigSetting> Settings { get; } = new();
    public string? PluginGuid { get; private set; }
    public string? PluginDisplayName { get; private set; }
    public string? PluginVersion { get; private set; }

    private ConfigFile(string path) => FilePath = path;

    public string FileName => Path.GetFileName(FilePath);

    public IEnumerable<string> Sections => Settings.Select(s => s.Section).Distinct();

    public static ConfigFile Load(string path)
    {
        var cf = new ConfigFile(path);
        cf._lines.AddRange(File.ReadAllLines(path, Encoding.UTF8));
        cf.Parse();
        return cf;
    }

    /// <summary>尝试推测某个插件 GUID 对应的 cfg 文件（BepInEx 文件名不一定是 GUID）。</summary>
    public static string? FindForGuid(string configDir, string guid)
    {
        if (!Directory.Exists(configDir)) return null;
        var exact = Path.Combine(configDir, guid + ".cfg");
        if (File.Exists(exact)) return exact;
        foreach (var f in Directory.EnumerateFiles(configDir, "*.cfg"))
        {
            try
            {
                foreach (var line in File.ReadLines(f, Encoding.UTF8).Take(6))
                {
                    if (line.StartsWith("## Plugin GUID:", StringComparison.OrdinalIgnoreCase))
                    {
                        var val = line["## Plugin GUID:".Length..].Trim();
                        if (string.Equals(val, guid, StringComparison.OrdinalIgnoreCase)) return f;
                    }
                }
            }
            catch { }
        }
        return null;
    }

    private void Parse()
    {
        string section = "";
        // 以行号为单位收集"当前设置的注释块"
        var commentBuf = new List<string>();
        for (int i = 0; i < _lines.Count; i++)
        {
            var raw = _lines[i];
            var line = raw.TrimEnd();

            if (line.Length == 0)
            {
                commentBuf.Clear();
                continue;
            }

            if (line.StartsWith("##", StringComparison.Ordinal))
            {
                var text = line[2..].Trim();
                commentBuf.Add("## " + text);
                if (text.StartsWith("Plugin GUID:", StringComparison.OrdinalIgnoreCase)) PluginGuid = text["Plugin GUID:".Length..].Trim();
                else if (text.StartsWith("Settings file was created by plugin", StringComparison.OrdinalIgnoreCase))
                {
                    var rest = text["Settings file was created by plugin".Length..].Trim();
                    var m = Regex.Match(rest, @"^(?<name>.+?)\s+v(?<ver>[0-9][\w.\-]*)$");
                    if (m.Success) { PluginDisplayName = m.Groups["name"].Value.Trim(); PluginVersion = m.Groups["ver"].Value; }
                    else PluginDisplayName = rest;
                }
                continue;
            }

            if (line.StartsWith("#", StringComparison.Ordinal))
            {
                commentBuf.Add(line);
                continue;
            }

            var sm = SectionLine.Match(line);
            if (sm.Success)
            {
                section = sm.Groups["name"].Value.Trim();
                commentBuf.Clear();
                continue;
            }

            var m2 = SettingLine.Match(line);
            if (!m2.Success) { commentBuf.Clear(); continue; }

            var setting = new ConfigSetting
            {
                LineIndex = i,
                Section = section,
                Key = m2.Groups["key"].Value,
                Value = m2.Groups["value"].Value
            };
            ApplyComments(setting, commentBuf);
            Settings.Add(setting);
            commentBuf.Clear();
        }
    }

    private static void ApplyComments(ConfigSetting setting, List<string> buf)
    {
        var desc = new List<string>();
        foreach (var c in buf)
        {
            if (c.StartsWith("## ", StringComparison.Ordinal))
            {
                var t = c[3..].Trim();
                if (t.StartsWith("Settings file", StringComparison.OrdinalIgnoreCase)) continue;
                if (t.StartsWith("Plugin GUID", StringComparison.OrdinalIgnoreCase)) continue;
                desc.Add(t);
                continue;
            }
            var body = c.TrimStart('#').Trim();
            if (body.StartsWith("Setting type:", StringComparison.OrdinalIgnoreCase))
                setting.TypeName = body["Setting type:".Length..].Trim();
            else if (body.StartsWith("Default value:", StringComparison.OrdinalIgnoreCase))
                setting.DefaultValue = body["Default value:".Length..].Trim();
            else if (body.StartsWith("Acceptable values:", StringComparison.OrdinalIgnoreCase))
                setting.AcceptableValues = body["Acceptable values:".Length..].Trim();
            else if (body.StartsWith("Acceptable value range:", StringComparison.OrdinalIgnoreCase))
            {
                var m = Regex.Match(body, @"From\s+(?<a>-?[\d.]+)\s+to\s+(?<b>-?[\d.]+)");
                if (m.Success)
                {
                    setting.RangeFrom = double.Parse(m.Groups["a"].Value, System.Globalization.CultureInfo.InvariantCulture);
                    setting.RangeTo = double.Parse(m.Groups["b"].Value, System.Globalization.CultureInfo.InvariantCulture);
                }
            }
            else if (body.Length > 0 && !body.StartsWith("Setting", StringComparison.OrdinalIgnoreCase))
                desc.Add(body);
        }
        setting.Description = string.Join("\n", desc);
    }

    public ConfigSetting? Get(string section, string key) =>
        Settings.FirstOrDefault(s => s.Section.Equals(section, StringComparison.OrdinalIgnoreCase) && s.Key.Equals(key, StringComparison.OrdinalIgnoreCase));

    public void SetValue(ConfigSetting setting, string value) => setting.Value = value;

    /// <summary>写回文件：只替换值，保留其它一切。</summary>
    public void Save()
    {
        foreach (var s in Settings)
        {
            if (s.LineIndex < 0 || s.LineIndex >= _lines.Count) continue;
            var line = _lines[s.LineIndex];
            var idx = line.IndexOf('=');
            if (idx < 0) continue;
            var prefix = line[..(idx + 1)];
            if (!prefix.EndsWith(' ')) prefix += " ";
            _lines[s.LineIndex] = prefix + s.Value;
        }
        File.WriteAllText(FilePath, string.Join("\r\n", _lines) + "\r\n", new UTF8Encoding(false));
    }

    public static void SetBool(string configDir, string guid, string section, string key, bool value)
    {
        var path = FindForGuid(configDir, guid);
        if (path is null) return;
        var cf = Load(path);
        var s = cf.Get(section, key);
        if (s is null) return;
        s.BoolValue = value;
        cf.Save();
    }
}
