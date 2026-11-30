using System.Diagnostics;
using CULauncher.Core.Models;

namespace CULauncher.Core.Services;

/// <summary>检测 BepInEx / Doorstop 的安装状态。</summary>
public static class BepInExProbe
{
    public const string RequiredVersion = "5.4.23.5";
    public const string DownloadUrl =
        "https://github.com/BepInEx/BepInEx/releases/download/v5.4.23.5/BepInEx_win_x64_5.4.23.5.zip";

    public static BepInExStatus Inspect(GameInstance inst)
    {
        var st = new BepInExStatus();
        var coreDll = Path.Combine(inst.CoreDir, "BepInEx.dll");
        st.Installed = File.Exists(coreDll);
        if (st.Installed)
        {
            try
            {
                var vi = FileVersionInfo.GetVersionInfo(coreDll);
                st.Version = !string.IsNullOrWhiteSpace(vi.ProductVersion) ? vi.ProductVersion!.Trim()
                    : vi.FileVersion?.Trim();
                if (string.IsNullOrWhiteSpace(st.Version)) st.Version = "未知";
            }
            catch { st.Version = "未知"; }
        }

        st.DoorstopPresent = File.Exists(inst.WinHttpDll);
        st.DoorstopEnabled = false;
        if (File.Exists(inst.DoorstopConfig))
        {
            foreach (var line in File.ReadLines(inst.DoorstopConfig))
            {
                var t = line.Trim();
                if (t.StartsWith("enabled", StringComparison.OrdinalIgnoreCase) && t.Contains('='))
                {
                    st.DoorstopEnabled = t[(t.IndexOf('=') + 1)..].Trim().Equals("true", StringComparison.OrdinalIgnoreCase);
                    break;
                }
            }
        }

        if (Directory.Exists(inst.PluginsDir))
            st.PluginFileCount = Directory.EnumerateFiles(inst.PluginsDir, "*.dll", SearchOption.AllDirectories).Count();

        if (File.Exists(inst.LogFile))
        {
            try { st.LastLogWrite = File.GetLastWriteTime(inst.LogFile); } catch { }
        }

        if (!st.Installed)
            st.Issues.Add("未检测到 BepInEx/core/BepInEx.dll，需要先安装框架");
        else if (!st.DoorstopPresent)
            st.Issues.Add("根目录缺少 winhttp.dll（Doorstop 注入器），BepInEx 不会被加载");
        else if (!st.DoorstopEnabled)
            st.Issues.Add("doorstop_config.ini 中 enabled = false，模组不会加载");
        if (st.Installed && !Directory.Exists(inst.PluginsDir))
            st.Issues.Add("BepInEx/plugins 目录不存在（启动一次游戏会自动生成）");

        return st;
    }

    /// <summary>确保 plugins / config 目录存在（BepInEx 首次运行才会创建，这里提前建好）。</summary>
    public static void EnsureFolders(GameInstance inst)
    {
        Directory.CreateDirectory(inst.PluginsDir);
        Directory.CreateDirectory(inst.ConfigDir);
    }

    /// <summary>把 doorstop_config.ini 的 enabled 改成 true。</summary>
    public static bool TryEnableDoorstop(GameInstance inst)
    {
        if (!File.Exists(inst.DoorstopConfig)) return false;
        var lines = File.ReadAllLines(inst.DoorstopConfig);
        var changed = false;
        for (var i = 0; i < lines.Length; i++)
        {
            var t = lines[i].TrimStart();
            if (t.StartsWith("enabled", StringComparison.OrdinalIgnoreCase) && t.Contains('='))
            {
                lines[i] = "enabled = true";
                changed = true;
                break;
            }
        }
        if (changed) File.WriteAllLines(inst.DoorstopConfig, lines);
        return changed;
    }
}
