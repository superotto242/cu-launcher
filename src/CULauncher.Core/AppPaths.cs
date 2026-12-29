using System.Security.Cryptography;
using System.Text;
using CULauncher.Core.Models;

namespace CULauncher.Core;

/// <summary>应用内的所有路径。BaseDir 下有一个 data\ 目录；启动器默认把它放在 %LOCALAPPDATA%\CUL启动器（见 InitForApp）。</summary>
public static class AppPaths
{
    public static string BaseDir { get; set; } = AppContext.BaseDirectory;

    /// <summary>%LOCALAPPDATA%\CUL启动器 —— 和 exe 放在哪无关，始终可写。</summary>
    public static string LocalDataRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CUL启动器");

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

    /// <summary>
    /// 启动器专用的数据目录选择。顺序：环境变量 CUL_DATA_DIR（BaseDir，其下再放 data）→ %LOCALAPPDATA%\CUL启动器 → exe 同目录。
    /// 选择前做一次真实写入探测，探测不过就换下一个；从 exe 同目录换到 LocalAppData 时把旧版 data\ 里的用户数据迁过去。
    /// </summary>
    public static void InitForApp()
    {
        var candidates = new List<string>();
        var env = Environment.GetEnvironmentVariable("CUL_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(env)) candidates.Add(env);
        candidates.Add(LocalDataRoot);
        candidates.Add(AppContext.BaseDirectory);

        Exception? last = null;
        foreach (var baseDir in candidates)
        {
            try
            {
                var dataDir = Path.Combine(baseDir, "data");
                Directory.CreateDirectory(dataDir);
                var probe = Path.Combine(dataDir, ".write-test");
                File.WriteAllText(probe, "ok");
                File.Delete(probe);

                var isExeDir = string.Equals(
                    Path.GetFullPath(baseDir).TrimEnd('\\', '/'),
                    Path.GetFullPath(AppContext.BaseDirectory).TrimEnd('\\', '/'),
                    StringComparison.OrdinalIgnoreCase);
                if (!isExeDir) MigrateLegacy(dataDir);

                BaseDir = baseDir;
                Ensure();
                return;
            }
            catch (Exception ex)
            {
                last = ex;
            }
        }
        throw last ?? new IOException("无法创建数据目录");
    }

    /// <summary>把旧版（data 在 exe 旁边）的用户数据搬到新数据目录；新目录已有 settings.json 就不动。</summary>
    private static void MigrateLegacy(string targetDataDir)
    {
        try
        {
            var legacy = Path.Combine(AppContext.BaseDirectory, "data");
            if (!Directory.Exists(legacy)) return;
            if (File.Exists(Path.Combine(targetDataDir, "settings.json")) ||
                File.Exists(Path.Combine(targetDataDir, "instances.json"))) return;

            // 不搬体积大、可再生的目录
            var skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "cache", "downloads", "temp", "webview2", "trash" };

            foreach (var dir in Directory.EnumerateDirectories(legacy, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(legacy, dir);
                if (skip.Contains(rel.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0])) continue;
                try { Directory.CreateDirectory(Path.Combine(targetDataDir, rel)); } catch { }
            }
            foreach (var file in Directory.EnumerateFiles(legacy, "*", SearchOption.AllDirectories))
            {
                try
                {
                    var rel = Path.GetRelativePath(legacy, file);
                    if (skip.Contains(rel.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0])) continue;
                    var dst = Path.Combine(targetDataDir, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                    if (!File.Exists(dst)) File.Copy(file, dst, false);
                }
                catch { }
            }
        }
        catch { }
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
