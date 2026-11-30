using SharpCompress.Common;
using SharpCompress.Readers;

namespace CULauncher.Core.Services;

public static class ArchiveExtract
{
    public static readonly string[] ArchiveExtensions = { ".zip", ".7z", ".rar", ".tar", ".gz", ".tgz", ".bz2", ".xz" };

    public static bool IsArchive(string path) =>
        ArchiveExtensions.Any(e => path.EndsWith(e, StringComparison.OrdinalIgnoreCase));

    /// <summary>解压到目标目录（自动处理 zip/7z/rar/tar），并做路径穿越防护。</summary>
    public static int ExtractAll(string archivePath, string destDir)
    {
        Directory.CreateDirectory(destDir);
        var destFull = Path.GetFullPath(destDir).TrimEnd('\\') + "\\";
        var count = 0;

        using var stream = File.OpenRead(archivePath);
        using var reader = ReaderFactory.Open(stream);
        while (reader.MoveToNextEntry())
        {
            if (reader.Entry.IsDirectory) continue;
            var key = reader.Entry.Key ?? "";
            if (string.IsNullOrWhiteSpace(key)) continue;

            var safe = key.Replace('/', '\\').TrimStart('\\');
            if (safe.Contains("..")) continue;
            var target = Path.GetFullPath(Path.Combine(destFull, safe));
            if (!target.StartsWith(destFull, StringComparison.OrdinalIgnoreCase)) continue;

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            reader.WriteEntryToFile(target, new ExtractionOptions { Overwrite = true });
            count++;
        }
        return count;
    }

    public static string GuessModNameFromArchive(string archivePath)
    {
        var name = Path.GetFileNameWithoutExtension(archivePath);
        // 去掉常见版本尾巴：Foo_v1.2.3 / Foo-1.2.3 / Foo (1)
        var cut = name.IndexOfAny(new[] { '_' });
        if (cut > 2) name = name[..cut];
        return name.Trim();
    }
}
