using System.IO.Compression;
using System.Text.Json;
using CULauncher.Core.Models;

namespace CULauncher.Core.Services;

public sealed class BackupInfo
{
    public string FilePath { get; set; } = "";
    public string FileName { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public long SizeBytes { get; set; }
    public string Kind { get; set; } = "manual"; // manual | auto | pre-switch
    public string Label { get; set; } = "";
    public int FileCount { get; set; }

    public string SizeText => SizeBytes >= 1024 * 1024
        ? (SizeBytes / 1024.0 / 1024.0).ToString("0.0") + " MB"
        : (SizeBytes / 1024.0).ToString("0") + " KB";

    public string CreatedText => CreatedAt.ToString("yyyy-MM-dd HH:mm");
}

public sealed class BackupManifest
{
    public string CreatedAt { get; set; } = "";
    public string InstanceName { get; set; } = "";
    public string Label { get; set; } = "";
    public string Kind { get; set; } = "";
    public string BepInExVersion { get; set; } = "";
    public List<string> Mods { get; set; } = new();
}

/// <summary>
/// 备份 = 把 BepInEx 的 plugins / config / patchers 打成一个 zip。
/// 放在 data\backups\{kind}\ 下，附带 manifest.json 方便还原时看到当时装了哪些模组。
/// </summary>
public sealed class BackupService
{
    private readonly GameInstance _inst;

    public BackupService(GameInstance inst) => _inst = inst;

    public static string RootDir => AppPaths.BackupDir;

    public BackupInfo Create(string label = "手动备份", string kind = "manual")
    {
        var dir = Path.Combine(RootDir, kind);
        Directory.CreateDirectory(dir);
        var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        var safe = Sanitize(label);
        var file = Path.Combine(dir, $"{stamp}_{safe}.zip");

        var manifest = new BackupManifest
        {
            CreatedAt = DateTime.Now.ToString("o"),
            InstanceName = _inst.Name,
            Label = label,
            Kind = kind,
            BepInExVersion = BepInExProbe.Inspect(_inst).Version ?? ""
        };
        try
        {
            var scan = ModScanner.Scan(_inst, null);
            manifest.Mods = scan.Mods.Where(m => m.Enabled).Select(m => m.DisplayName).ToList();
        }
        catch { }

        int count = 0;
        using (var fs = new FileStream(file, FileMode.Create, FileAccess.Write))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            zip.CreateEntry("manifest.json").WriteJson(manifest);
            count += AddDirToZip(zip, _inst.PluginsDir, "plugins");
            count += AddDirToZip(zip, _inst.ConfigDir, "config");
            count += AddDirToZip(zip, _inst.PatchersDir, "patchers");
        }

        var info = new BackupInfo
        {
            FilePath = file,
            FileName = Path.GetFileName(file),
            CreatedAt = DateTime.Now,
            SizeBytes = new FileInfo(file).Length,
            Kind = kind,
            Label = label,
            FileCount = count
        };
        Prune(kind);
        return info;
    }

    private static int AddDirToZip(ZipArchive zip, string sourceDir, string prefix)
    {
        if (!Directory.Exists(sourceDir)) return 0;
        int n = 0;
        foreach (var file in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(sourceDir, file).Replace('\\', '/');
            var entry = zip.CreateEntry(prefix + "/" + rel, CompressionLevel.Optimal);
            using var es = entry.Open();
            using var src = File.OpenRead(file);
            src.CopyTo(es);
            n++;
        }
        return n;
    }

    public List<BackupInfo> List()
    {
        var list = new List<BackupInfo>();
        if (!Directory.Exists(RootDir)) return list;
        foreach (var f in Directory.EnumerateFiles(RootDir, "*.zip", SearchOption.AllDirectories))
        {
            var kind = Path.GetFileName(Path.GetDirectoryName(f)) ?? "manual";
            var info = new BackupInfo
            {
                FilePath = f,
                FileName = Path.GetFileName(f),
                CreatedAt = File.GetLastWriteTime(f),
                SizeBytes = new FileInfo(f).Length,
                Kind = kind
            };
            try
            {
                using var zip = ZipFile.OpenRead(f);
                var e = zip.GetEntry("manifest.json");
                if (e is not null)
                {
                    using var s = e.Open();
                    var m = JsonSerializer.Deserialize<BackupManifest>(s, JsonOptions);
                    if (m is not null) { info.Label = m.Label; info.FileCount = zip.Entries.Count - 1; }
                }
                if (string.IsNullOrEmpty(info.Label)) info.Label = Path.GetFileNameWithoutExtension(f);
            }
            catch { }
            list.Add(info);
        }
        return list.OrderByDescending(b => b.CreatedAt).ToList();
    }

    public BackupManifest? ReadManifest(string zipPath)
    {
        try
        {
            using var zip = ZipFile.OpenRead(zipPath);
            var e = zip.GetEntry("manifest.json");
            if (e is null) return null;
            using var s = e.Open();
            return JsonSerializer.Deserialize<BackupManifest>(s, JsonOptions);
        }
        catch { return null; }
    }

    /// <summary>还原：先把当前状态备份成 pre-restore，再清空 plugins 并解包。</summary>
    public (bool ok, string message) Restore(string zipPath)
    {
        if (!File.Exists(zipPath)) return (false, "备份文件不存在");
        try
        {
            Create("还原前自动备份", "pre-restore");

            using var zip = ZipFile.OpenRead(zipPath);
            int restored = 0;
            foreach (var entry in zip.Entries)
            {
                if (entry.FullName.EndsWith('/')) continue;
                var name = entry.FullName.Replace('\\', '/');
                if (name == "manifest.json") continue;

                string? targetRoot = null;
                string rel;
                if (name.StartsWith("plugins/", StringComparison.OrdinalIgnoreCase)) { targetRoot = _inst.PluginsDir; rel = name["plugins/".Length..]; }
                else if (name.StartsWith("config/", StringComparison.OrdinalIgnoreCase)) { targetRoot = _inst.ConfigDir; rel = name["config/".Length..]; }
                else if (name.StartsWith("patchers/", StringComparison.OrdinalIgnoreCase)) { targetRoot = _inst.PatchersDir; rel = name["patchers/".Length..]; }
                else { targetRoot = _inst.PluginsDir; rel = name; }

                if (rel.Contains("..")) continue;
                var target = Path.Combine(targetRoot, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                entry.ExtractToFile(target, true);
                restored++;
            }
            return (true, $"已从备份还原 {restored} 个文件");
        }
        catch (Exception ex)
        {
            return (false, "还原失败：" + ex.Message);
        }
    }

    public void Delete(string zipPath)
    {
        try { if (File.Exists(zipPath)) File.Delete(zipPath); } catch { }
    }

    /// <summary>自动备份只保留最近 N 份，防止把盘塞满。</summary>
    private void Prune(string kind, int keep = 10)
    {
        if (kind is "manual") return; // 手动备份不自动删
        var dir = Path.Combine(RootDir, kind);
        if (!Directory.Exists(dir)) return;
        foreach (var f in Directory.EnumerateFiles(dir, "*.zip").OrderByDescending(File.GetLastWriteTime).Skip(keep))
            Delete(f);
    }

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };

    private static string Sanitize(string s)
    {
        var bad = Path.GetInvalidFileNameChars();
        var t = new string(s.Select(c => bad.Contains(c) ? '_' : c).ToArray()).Trim();
        return t.Length == 0 ? "backup" : (t.Length > 40 ? t[..40] : t);
    }
}

internal static class ZipExt
{
    public static void WriteJson(this ZipArchiveEntry entry, object obj)
    {
        using var s = entry.Open();
        using var w = new StreamWriter(s, new System.Text.UTF8Encoding(false));
        w.Write(JsonSerializer.Serialize(obj, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true }));
    }
}
