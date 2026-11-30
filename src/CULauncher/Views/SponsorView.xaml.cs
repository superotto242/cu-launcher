using System;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;

namespace CULauncher.Views;

/// <summary>赞助页。图片与链接都可以被 data\sponsor\ 覆盖，换收款方式不用重新打包。</summary>
public partial class SponsorView : UserControl
{
    /// <summary>默认赞助地址（爱发电）。</summary>
    public const string SponsorUrl = "https://afdian.com/a/wobuaichixihongshi";

    private string _url = SponsorUrl;

    public SponsorView()
    {
        InitializeComponent();
        Loaded += (_, _) => RefreshSponsor();
    }

    private void RefreshSponsor()
    {
        var dir = Path.Combine(AppPaths.DataDir, "sponsor");

        // 1) 允许 data\sponsor\sponsor.json 覆盖链接与提示文案
        try
        {
            var json = Path.Combine(dir, "sponsor.json");
            if (File.Exists(json))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(json));
                if (doc.RootElement.TryGetProperty("afdian", out var af) &&
                    af.ValueKind == JsonValueKind.String &&
                    !string.IsNullOrWhiteSpace(af.GetString()))
                    _url = af.GetString()!.Trim();
            }
        }
        catch { /* 配置文件写坏了就用默认值 */ }

        TxtUrl.Text = _url;

        // 2) 允许 data\sponsor\afdian.png 覆盖二维码
        var custom = Path.Combine(dir, "afdian.png");
        ImgQr.Source = File.Exists(custom) ? LoadFrom(custom) : LoadFromResource();

        var ver = Assembly.GetExecutingAssembly().GetName().Version;
        TxtVersion.Text = $"未知伤亡 模组启动器 v{ver?.Major}.{ver?.Minor}.{ver?.Build}　·　赞助页不含任何追踪代码";
    }

    private static BitmapImage LoadFrom(string path)
    {
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.UriSource = new Uri(path, UriKind.Absolute);
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }

    private static BitmapImage LoadFromResource()
    {
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.UriSource = new Uri("pack://application:,,,/Assets/sponsor/afdian.png", UriKind.Absolute);
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }

    private void BtnOpen_Click(object sender, RoutedEventArgs e) => Core.Services.ModManager.OpenUrl(_url);

    private void BtnCopy_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(_url);
            BtnCopy.Content = "已复制";
        }
        catch
        {
            BtnCopy.Content = "复制失败";
        }
    }
}
