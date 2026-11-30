using System.Security.Cryptography;
using System.Text;
using CULauncher.Core.Models;

namespace CULauncher.Core;

/// <summary>应用内的所有路径（便携模式：全部位于 exe 同目录 data\ 下）。</summary>
public static class AppPaths
{
    public static string BaseDir { get; set; } = AppContext.BaseDirectory;

    public static string DataDir => Path.Combine(BaseDir, "data");
    public static string InstancesFile => Path.Combine(DataDir, "instances.json");
    public static string InstanceStateDir => Path.Combine(DataDir, "instances");
    public static string BackupDir => Path.Combine(DataDir, "backups");
    public static string CacheDir => Path.Combine(DataDir, "cache");
    public static string TrashDir => Path.Combine(DataDir, "trash");
    public static string LogDir => Path.Combine(DataDir, "logs");
    public static string WebViewDir => Path.Combine(DataDir, "webview2");
    public static string SettingsFile => Path.Combine(DataDir, "settings.json");

    public static void Ensure()
    {
        foreach (var d in new[] { DataDir, InstanceStateDir, BackupDir, CacheDir, TrashDir, LogDir })
            Directory.CreateDirectory(d);
    }

    public static string InstanceStateFile(GameInstance inst) =>
        Path.Combine(InstanceStateDir, inst.Id + ".json");

    /// <summary>把绝对路径稳定地映射成短 id。</summary>
    public static string MakeId(string path)
    {
        var norm = Path.GetFullPath(path).TrimEnd('\\', '/').ToLowerInvariant();
        var bytes = SHA1.HashData(Encoding.UTF8.GetBytes(norm));
        return Convert.ToHexString(bytes)[..12].ToLowerInvariant();
    }
}
