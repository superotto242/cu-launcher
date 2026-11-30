using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using CULauncher.Core.Services;

namespace CULauncher.Views;

public sealed class ConfigFileItem
{
    public string Path { get; init; } = "";
    public string Title { get; init; } = "";
    public string Sub { get; init; } = "";
    public override string ToString() => Title;
}

/// <summary>配置项的一行（表单化）。</summary>
public sealed class SettingRow : INotifyPropertyChanged
{
    private bool _boolValue;
    private string _textValue = "";

    public SettingRow(ConfigSetting s)
    {
        Setting = s;
        Key = s.Key;
        SectionLabel = string.IsNullOrEmpty(s.Section) ? "" : "[" + s.Section + "]";
        Description = string.IsNullOrWhiteSpace(s.Description)
            ? (s.IsBoolean ? "布尔开关" : s.TypeName)
            : s.Description;
        IsBoolean = s.IsBoolean;
        _boolValue = s.BoolValue;
        _textValue = s.Value;
        Hint = BuildHint(s);
    }

    private static string BuildHint(ConfigSetting s)
    {
        if (s.RangeFrom is not null && s.RangeTo is not null) return $"范围 {s.RangeFrom} ~ {s.RangeTo}";
        if (s.Choices is { Length: > 0 }) return "可选：" + string.Join(" / ", s.Choices);
        if (s.IsHotkey) return "快捷键，例如 F5 / LeftControl+H";
        if (s.DefaultValue is not null) return "默认 " + s.DefaultValue;
        return s.TypeName;
    }

    public ConfigSetting Setting { get; }
    public string Key { get; }
    public string SectionLabel { get; }
    public string Description { get; }
    public string Hint { get; }
    public bool IsBoolean { get; }

    public bool BoolValue
    {
        get => _boolValue;
        set { if (_boolValue == value) return; _boolValue = value; OnPropertyChanged(); Changed?.Invoke(); }
    }

    public string TextValue
    {
        get => _textValue;
        set { if (_textValue == value) return; _textValue = value; OnPropertyChanged(); Changed?.Invoke(); }
    }

    public Action? Changed { get; set; }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? n = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
}

public partial class ConfigView : UserControl
{
    private ConfigFile? _cfg;
    private readonly ObservableCollection<SettingRow> _rows = new();
    private bool _dirty;

    public ConfigView()
    {
        InitializeComponent();
        ListSettings.ItemsSource = _rows;
        Loaded += (_, _) => RefreshFiles();
        LauncherState.InstanceChanged += OnInstanceChanged;
        Unloaded += (_, _) => LauncherState.InstanceChanged -= OnInstanceChanged;
    }

    private void OnInstanceChanged() => Dispatcher.Invoke(RefreshFiles);

    private void RefreshFiles()
    {
        var inst = LauncherState.Instance;
        var files = new List<ConfigFileItem>();
        if (inst is not null && Directory.Exists(inst.ConfigDir))
        {
            IEnumerable<string> paths;
            try { paths = Directory.EnumerateFiles(inst.ConfigDir, "*.cfg", SearchOption.AllDirectories); }
            catch { paths = Array.Empty<string>(); }
            foreach (var p in paths.OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                string title = Path.GetFileNameWithoutExtension(p);
                string sub = Path.GetFileName(p);
                try
                {
                    var cf = ConfigFile.Load(p);
                    if (!string.IsNullOrWhiteSpace(cf.PluginDisplayName))
                    {
                        title = cf.PluginDisplayName!;
                        sub = Path.GetFileName(p) + (cf.PluginVersion is null ? "" : "  ·  v" + cf.PluginVersion);
                    }
                    else if (!string.IsNullOrWhiteSpace(cf.PluginGuid)) sub = cf.PluginGuid!;
                }
                catch { }
                files.Add(new ConfigFileItem { Path = p, Title = title, Sub = sub });
            }
        }
        ListFiles.ItemsSource = files;
        if (files.Count > 0 && ListFiles.SelectedIndex < 0) ListFiles.SelectedIndex = 0;
        if (files.Count == 0)
        {
            TxtFileTitle.Text = "没有配置文件 —— 装好模组并启动一次游戏，BepInEx 才会生成 cfg。";
            _rows.Clear();
        }
        TxtStatus.Text = files.Count > 0 ? $"共 {files.Count} 个配置文件" : "";
    }

    private void ListFiles_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ListFiles.SelectedItem is not ConfigFileItem item) return;
        if (_dirty && MessageBox.Show("当前配置有未保存的修改，切换文件会丢弃它们。继续吗？",
                "配置", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        try
        {
            _cfg = ConfigFile.Load(item.Path);
        }
        catch (Exception ex)
        {
            TxtFileTitle.Text = "读取失败：" + ex.Message;
            _rows.Clear();
            return;
        }

        _rows.Clear();
        foreach (var s in _cfg.Settings)
        {
            var row = new SettingRow(s) { Changed = () => _dirty = true };
            _rows.Add(row);
        }
        _dirty = false;
        TxtFileTitle.Text = (string.IsNullOrWhiteSpace(_cfg.PluginDisplayName) ? _cfg.FileName : _cfg.PluginDisplayName)
                            + (_cfg.PluginVersion is null ? "" : "  v" + _cfg.PluginVersion)
                            + (_cfg.PluginGuid is null ? "" : "　·　" + _cfg.PluginGuid);
        TxtStatus.Text = $"{_rows.Count} 个配置项，来自 {_cfg.FileName}";
        if (_rows.Count == 0) TxtStatus.Text = "这个文件里没有可编辑的配置项（可能只有头部注释）。";
    }

    private void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        if (_cfg is null) { TxtStatus.Text = "还没有选中配置文件"; return; }
        var errors = new List<string>();
        foreach (var row in _rows)
        {
            var s = row.Setting;
            if (s.IsBoolean)
            {
                s.BoolValue = row.BoolValue;
                continue;
            }
            var text = row.TextValue.Trim();
            if (s.IsNumeric)
            {
                if (!double.TryParse(text, System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out var num))
                {
                    errors.Add($"{s.Key}：需要一个数字，现在是「{text}」");
                    continue;
                }
                if (s.RangeFrom is not null && num < s.RangeFrom)
                {
                    errors.Add($"{s.Key}：{num} 小于下限 {s.RangeFrom}，已跳过");
                    continue;
                }
                if (s.RangeTo is not null && num > s.RangeTo)
                {
                    errors.Add($"{s.Key}：{num} 大于上限 {s.RangeTo}，已跳过");
                    continue;
                }
                // Int32 类型写成整数形式
                if (s.TypeName.Equals("Int32", StringComparison.OrdinalIgnoreCase))
                    text = ((long)num).ToString(System.Globalization.CultureInfo.InvariantCulture);
                else
                    text = num.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
            s.Value = text;
        }

        if (errors.Count > 0)
        {
            MessageBox.Show("这些项没有通过校验，其它项仍会保存：\n\n" + string.Join("\n", errors),
                "配置校验", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        try
        {
            _cfg.Save();
            _dirty = false;
            TxtStatus.Text = "已保存：" + _cfg.FileName + "（" + DateTime.Now.ToString("HH:mm:ss") + "）";
        }
        catch (Exception ex)
        {
            TxtStatus.Text = "保存失败：" + ex.Message;
            MessageBox.Show("保存失败：" + ex.Message, "配置", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BtnOpenDir_Click(object sender, RoutedEventArgs e)
    {
        var inst = LauncherState.Instance;
        if (inst is null) return;
        BepInExProbe.EnsureFolders(inst);
        ModManager.OpenFolder(inst.ConfigDir);
    }

    private void BtnOpenFile_Click(object sender, RoutedEventArgs e)
    {
        if (_cfg is null) return;
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "notepad.exe",
                Arguments = "\"" + _cfg.FilePath + "\"",
                UseShellExecute = true
            });
        }
        catch (Exception ex) { TxtStatus.Text = "打开失败：" + ex.Message; }
    }
}
