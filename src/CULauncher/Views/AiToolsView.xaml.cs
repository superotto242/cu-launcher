using System.Windows;
using System.Windows.Controls;
using CULauncher.Core.Models;
using CULauncher.Core.Services;

namespace CULauncher.Views;

public partial class AiToolsView : UserControl
{
    private List<DiagnosisAction> _actions = new();
    private DiagnosisEvidence? _lastEvidence;
    private bool _busy;
    private bool _loading;

    public AiToolsView()
    {
        InitializeComponent();
        Loaded += (_, _) => Reload();
    }

    private void Reload()
    {
        _loading = true;
        var s = AiStore.Settings;
        CmbProvider.SelectedIndex = s.Provider switch
        {
            "openai" => 1,
            "custom" => 2,
            _ => 0
        };
        TxtBaseUrl.Text = s.BaseUrl;
        TxtApiKey.Text = s.ApiKey;
        TxtModel.Text = s.Model;
        TxtTimeout.Text = s.TimeoutSeconds.ToString();
        TxtBudget.Text = s.MonthlyTokenBudget.ToString();
        ChkAllowLog.IsChecked = s.AllowLogUpload;
        ChkAutoFix.IsChecked = s.AllowAutoFix;
        _loading = false;

        ChkSteam.IsChecked = LauncherState.Settings.LaunchViaSteam;
        RefreshKeyState();
        RefreshUsage();
    }

    private AiSettings ReadForm()
    {
        var s = AiStore.Settings;
        s.Provider = (CmbProvider.SelectedItem as ComboBoxItem)?.Tag as string ?? "deepseek";
        s.BaseUrl = TxtBaseUrl.Text.Trim();
        s.ApiKey = TxtApiKey.Text.Trim();
        s.Model = TxtModel.Text.Trim();
        if (int.TryParse(TxtTimeout.Text.Trim(), out var t)) s.TimeoutSeconds = Math.Clamp(t, 10, 600);
        if (long.TryParse(TxtBudget.Text.Trim(), out var b)) s.MonthlyTokenBudget = Math.Max(0, b);
        s.AllowLogUpload = ChkAllowLog.IsChecked == true;
        s.AllowAutoFix = ChkAutoFix.IsChecked == true;
        return s;
    }

    private void RefreshKeyState()
    {
        var s = AiStore.Settings;
        TxtKeyState.Text = s.HasKey
            ? $"已配置：{s.ProviderLabel}　·　{s.Model}"
            : "还没有填 API Key。填好并保存后，下面的诊断按钮才会真正调用模型。";
        TxtKeyState.Foreground = s.HasKey
            ? (System.Windows.Media.Brush)FindResource("SuccessBrush")
            : (System.Windows.Media.Brush)FindResource("WarnBrush");
    }

    private void RefreshUsage()
    {
        var u = AiStore.Usage;
        var cost = AiStore.CostText(u.TotalPrompt, u.TotalCompletion);
        var month = u.Month;
        TxtUsage.Text = $"今日 {u.Today.Tokens:N0} tokens（{u.Today.Calls} 次）　·　本月 {month.Tokens:N0}（{month.Calls} 次）\n" +
                        $"累计 {u.TotalTokens:N0} tokens　·　估算花费 {cost}" +
                        (AiStore.Settings.MonthlyTokenBudget > 0
                            ? $"　·　月度预算 {AiStore.Settings.MonthlyTokenBudget:N0}"
                            : "");
        TxtUsageModels.Text = u.Models.Count == 0
            ? "还没有调用记录。"
            : string.Join("　·　", u.Models.OrderByDescending(m => m.Tokens).Take(4)
                .Select(m => $"{m.Model} {m.Tokens:N0}"));
    }

    private void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        var s = ReadForm();
        AiStore.SaveSettings(s);
        RefreshKeyState();
        RefreshUsage();
        TxtSaveState.Foreground = (System.Windows.Media.Brush)FindResource("SuccessBrush");
        TxtSaveState.Text = $"已保存到 data\\ai-settings.json（{DateTime.Now:HH:mm:ss}）";
    }

    private void BtnOpenData_Click(object sender, RoutedEventArgs e) => ModManager.OpenFolder(AppPaths.DataDir);

    private void CmbProvider_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        var tag = (CmbProvider.SelectedItem as ComboBoxItem)?.Tag as string;
        if (tag is null) return;
        var tmp = new AiSettings
        {
            BaseUrl = TxtBaseUrl.Text.Trim(),
            Model = TxtModel.Text.Trim()
        };
        tmp.ApplyPreset(tag);
        TxtBaseUrl.Text = tmp.BaseUrl;
        TxtModel.Text = tmp.Model;
    }

    private async void BtnTest_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var s = ReadForm();
        AiStore.SaveSettings(s);
        RefreshKeyState();
        _busy = true;
        BtnTest.IsEnabled = false;
        TxtSaveState.Text = "正在测试连接…";
        try
        {
            var reply = await new AiClient(s).TestAsync();
            TxtSaveState.Foreground = (System.Windows.Media.Brush)FindResource(reply.Ok ? "SuccessBrush" : "DangerBrush");
            TxtSaveState.Text = reply.Ok
                ? $"连接正常（{reply.Model}，本次 {reply.TotalTokens} tokens）"
                : "连接失败：" + reply.Error;
            RefreshUsage();
        }
        finally
        {
            _busy = false;
            BtnTest.IsEnabled = true;
        }
    }

    private GameInstance? Inst => LauncherState.Instance;

    private async void BtnDiagLaunch_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var inst = Inst;
        if (inst is null)
        {
            TxtWatch.Text = "还没有选游戏实例。";
            return;
        }
        if (new ModManager(inst).IsGameRunning())
        {
            TxtWatch.Text = "游戏已经在运行，请先退出再诊断。";
            return;
        }

        _busy = true;
        BtnDiagLaunch.IsEnabled = false;
        BarWatch.Visibility = Visibility.Visible;
        BarWatch.IsIndeterminate = true;
        TxtWatch.Foreground = (System.Windows.Media.Brush)FindResource("SubTextBrush");
        var viaSteam = ChkSteam.IsChecked == true;
        var kill = ChkKillHung.IsChecked == true;

        LaunchWatchdog.Result? result = null;
        try
        {
            var progress = new Progress<(int seconds, string state)>(p =>
                TxtWatch.Text = $"已等待 {p.seconds} 秒：{p.state}");
            result = await LaunchWatchdog.LaunchAndWatchAsync(inst, viaSteam, 60, kill, progress);
            TxtWatch.Text = result.Summary;

            if (result.Responded && !result.Hung)
            {
                TxtWatch.Foreground = (System.Windows.Media.Brush)FindResource("SuccessBrush");
                TxtWatch.Text = result.Summary + "　不需要诊断。";
                return;
            }

            TxtWatch.Foreground = (System.Windows.Media.Brush)FindResource("WarnBrush");
            TxtWatch.Text = result.Summary + "　正在收集现场并请求 AI 分析…";
            await DiagnoseAsync(result.Summary);
        }
        catch (OperationCanceledException)
        {
            TxtWatch.Text = "已取消。";
        }
        catch (Exception ex)
        {
            TxtWatch.Foreground = (System.Windows.Media.Brush)FindResource("DangerBrush");
            TxtWatch.Text = "诊断出错：" + ex.Message;
        }
        finally
        {
            BarWatch.Visibility = Visibility.Collapsed;
            BtnDiagLaunch.IsEnabled = true;
            _busy = false;
        }
    }

    private async void BtnDiagNow_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (Inst is null)
        {
            TxtWatch.Text = "还没有选游戏实例。";
            return;
        }
        _busy = true;
        BtnDiagNow.IsEnabled = false;
        try
        {
            TxtWatch.Foreground = (System.Windows.Media.Brush)FindResource("SubTextBrush");
            TxtWatch.Text = "正在收集现场…";
            await DiagnoseAsync(null);
        }
        catch (Exception ex)
        {
            TxtWatch.Foreground = (System.Windows.Media.Brush)FindResource("DangerBrush");
            TxtWatch.Text = "诊断出错：" + ex.Message;
        }
        finally
        {
            BtnDiagNow.IsEnabled = true;
            _busy = false;
        }
    }

    private async Task DiagnoseAsync(string? lastLaunch)
    {
        var inst = Inst!;
        var settings = ReadForm();
        AiStore.SaveSettings(settings);

        var evidence = await Task.Run(() => EvidenceCollector.Collect(inst, settings.AllowLogUpload, lastLaunch));
        _lastEvidence = evidence;

        if (!settings.HasKey && settings.Provider != "custom")
        {
            TxtSummary.Text = "没有配置 API Key，先把「AI 设置」填好并保存。\n\n本地体检结果：\n" +
                              (string.IsNullOrWhiteSpace(evidence.PreflightFindings) ? "（无）" : evidence.PreflightFindings);
            TxtConfidence.Text = "";
            BindResult(new DiagnosisResult());
            return;
        }

        TxtSummary.Text = "正在请求模型分析（大约 5–30 秒）…";
        TxtConfidence.Text = "";
        var svc = new AiDiagnosisService(settings);
        var (result, error) = await svc.DiagnoseAsync(evidence);
        if (result is null)
        {
            TxtSummary.Text = "模型调用失败：" + error;
            TxtSummary.Foreground = (System.Windows.Media.Brush)FindResource("DangerBrush");
            BindResult(new DiagnosisResult());
            return;
        }

        TxtSummary.Foreground = (System.Windows.Media.Brush)FindResource("TextBrush");
        BindResult(result);
        RefreshUsage();
    }

    private void BindResult(DiagnosisResult result)
    {
        TxtSummary.Text = result.Summary;
        TxtConfidence.Text = result.Confidence > 0
            ? $"置信度 {result.ConfidenceText}　·　{result.Model}"
            : "";

        var findings = result.Findings.Select(f => new FindingRow
        {
            Title = string.IsNullOrWhiteSpace(f.RelPath) ? f.Name : $"{f.Name}（{f.RelPath}）",
            Reason = f.Reason
        }).ToList();
        ListFindings.ItemsSource = findings;
        TxtNoFinding.Visibility = findings.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        _actions = result.Actions;
        var rows = result.Actions.Select(a => new ActionRow
        {
            Action = a,
            Title = a.KindLabel + (string.IsNullOrWhiteSpace(a.Name) ? (string.IsNullOrWhiteSpace(a.RelPath) ? "" : "：" + a.RelPath) : "：" + a.Name),
            Reason = a.Reason
        }).ToList();
        ListActions.ItemsSource = rows;
        TxtNoAction.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        BtnFixAll.IsEnabled = rows.Count > 0 && ChkAutoFix.IsChecked == true;
    }

    private void RowAction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not ActionRow row) return;
        RunOne(row.Action);
    }

    private void BtnFixAll_Click(object sender, RoutedEventArgs e)
    {
        if (_actions.Count == 0) return;
        var ok = MessageBox.Show($"将按顺序执行 {_actions.Count} 条修复动作，每一步都会先建备份。\n\n要继续吗？",
            "执行修复", MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (ok != MessageBoxResult.OK) return;

        var log = new List<string>();
        foreach (var a in _actions)
        {
            var (done, msg) = Execute(a, ask: false);
            log.Add((done ? "✓ " : "✗ ") + msg);
        }
        TxtFixLog.Foreground = (System.Windows.Media.Brush)FindResource("SuccessBrush");
        TxtFixLog.Text = string.Join("\n", log);

        if (Inst is not null) LauncherState.NotifyDataChanged();
    }

    private void RunOne(DiagnosisAction action)
    {
        var (done, msg) = Execute(action, ask: true);
        TxtFixLog.Foreground = (System.Windows.Media.Brush)FindResource(done ? "SuccessBrush" : "DangerBrush");
        TxtFixLog.Text = (done ? "✓ " : "✗ ") + msg;
        if (done && Inst is not null) LauncherState.NotifyDataChanged();
    }

    private (bool ok, string message) Execute(DiagnosisAction action, bool ask)
    {
        if (ChkAutoFix.IsChecked != true)
            return (false, "「允许执行修复动作」没勾上，只给建议不执行。");
        if (ask && action.Kind is not "note")
        {
            var ok = MessageBox.Show($"{action.KindLabel}：{action.Name ?? action.RelPath}\n\n原因：{action.Reason}\n\n执行吗？",
                "确认修复", MessageBoxButton.OKCancel, MessageBoxImage.Question);
            if (ok != MessageBoxResult.OK) return (false, "已取消。");
        }

        try
        {
            var inst = Inst!;
            var mgr = new ModManager(inst);

            // 动手前先建一份快照，出问题能回滚
            if (action.Kind is "disable_mod" or "enable_mod" or "rollback_recent")
            {
                try { new BackupService(inst).Create("AI 修复前", "pre-fix"); } catch { }
            }

            var executor = new FixExecutor(inst);
            return executor.Execute(action, mgr.Scan());
        }
        catch (Exception ex)
        {
            return (false, "执行失败：" + ex.Message);
        }
    }

    private void BtnOpenMods_Click(object sender, RoutedEventArgs e)
        => LauncherState.ShowPageHost?.Invoke(typeof(ModsView));

    private void BtnUsageRefresh_Click(object sender, RoutedEventArgs e) => RefreshUsage();

    private void BtnUsageReset_Click(object sender, RoutedEventArgs e)
    {
        var ok = MessageBox.Show("把 Token 统计清零？（不影响历史文件，只是重新计数）",
            "清零统计", MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (ok != MessageBoxResult.OK) return;
        AiStore.Usage.TotalPrompt = 0;
        AiStore.Usage.TotalCompletion = 0;
        AiStore.Usage.Calls = 0;
        AiStore.Usage.Days.Clear();
        AiStore.Usage.Models.Clear();
        AiStore.SaveUsage();
        RefreshUsage();
    }

    public sealed class FindingRow
    {
        public string Title { get; set; } = "";
        public string Reason { get; set; } = "";
    }

    public sealed class ActionRow
    {
        public DiagnosisAction Action { get; set; } = new();
        public string Title { get; set; } = "";
        public string Reason { get; set; } = "";
    }
}
