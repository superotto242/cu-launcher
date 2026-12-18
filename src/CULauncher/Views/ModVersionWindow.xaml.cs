using System.Windows;
using System.Windows.Input;
using CULauncher.Core.Models;

namespace CULauncher.Views;

/// <summary>
/// 手动设定某个模组的版本号。只写启动器记录（ModStateStore），不碰 DLL。
/// 用于作者发新版但忘了改 BepInPlugin 版本的情况：列表显示、检查更新都按手动值来。
/// </summary>
public partial class ModVersionWindow : Window
{
    private readonly ModEntry _mod;

    public ModVersionWindow(ModEntry mod)
    {
        InitializeComponent();
        _mod = mod;
        TxtTitle.Text = $"模组：{mod.DisplayName}　（{mod.RelPath}）";
        var dllVer = mod.Version ?? mod.AssemblyVersion ?? "（没读到）";
        TxtInfo.Text = $"DLL 里写的版本：{dllVer}" + (mod.HasManualVersion ? $"　·　当前手动版本：{mod.ManualVersion}" : "");
        TxtVersion.Text = mod.DisplayVersion ?? "";
        BtnClear.IsEnabled = mod.HasManualVersion;
        Loaded += (_, _) => { TxtVersion.Focus(); TxtVersion.SelectAll(); };
    }

    private void BtnSave_Click(object sender, RoutedEventArgs e) => Apply(TxtVersion.Text);

    private void BtnClear_Click(object sender, RoutedEventArgs e) => Apply(null);

    private void BtnCancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private void TxtVersion_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { Apply(TxtVersion.Text); e.Handled = true; }
        else if (e.Key == Key.Escape) { DialogResult = false; e.Handled = true; }
    }

    private void Apply(string? raw)
    {
        var mgr = LauncherState.Manager;
        if (mgr is null) { ShowError("没有选中游戏实例"); return; }
        var (ok, msg) = mgr.SetManualVersion(_mod, raw);
        if (!ok) { ShowError(msg); return; }
        DialogResult = true;
    }

    private void ShowError(string msg)
    {
        TxtError.Text = msg;
        TxtError.Visibility = Visibility.Visible;
    }
}
