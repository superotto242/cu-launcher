using CULauncher.Core.Models;

namespace CULauncher.Core.Services;

public sealed class InstallItemResult
{
    public string Name { get; set; } = "";
    public string RelPath { get; set; } = "";
    public string? Guid { get; set; }
    public string? Version { get; set; }
    public bool Replaced { get; set; }
    public string? BackupPath { get; set; }
    public List<string> Notes { get; } = new();
}

public sealed class InstallResult
{
    public List<InstallItemResult> Items { get; } = new();
    public List<string> Messages { get; } = new();
    public List<string> Warnings { get; } = new();
    public bool Success => Items.Count > 0;

    public string Summary
    {
        get
        {
            if (!Success) return Messages.Count > 0 ? Messages[0] : "没有在安装包里找到可安装的模组";
            var names = string.Join("、", Items.Select(i => i.Name).Take(4));
            if (Items.Count > 4) names += $" 等 {Items.Count} 个";
            return $"已安装：{names}";
        }
    }
}

/// <summary>
/// 把 压缩包 / dll / 文件夹 安装进 BepInEx/plugins。
/// 规则：按"单元"落地 —— 一个含插件 dll 的文件夹算一个模组，散装 dll 单独算一个。
/// 覆盖前自动备份到 data\backups\auto。
/// </summary>
public sealed class ModInstaller
{
    private static readonly HashSet<string> WrapperNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "plugins", "bepinex", "mods", "mod", "plugin", "dist", "build", "release", "bin", "netstandard2.0",
        "netstandard2.1", "net472", "net48", "net6.0", "net8.0", "windows", "win", "win64", "x64"
    };

    private readonly GameInstance _inst;
    private readonly ModStateStore _store;

    public ModInstaller(GameInstance inst, ModStateStore store)
    {
        _inst = inst;
        _store = store;
    }

    public InstallResult Install(string sourcePath, ModSource? source = null, bool overwrite = true)
    {
        var result = new InstallResult();
        if (!File.Exists(sourcePath) && !Directory.Exists(sourcePath))
        {
            result.Messages.Add("文件不存在：" + sourcePath);
            return result;
        }

        var tempRoot = Path.Combine(AppPaths.DataDir, "temp", Guid.NewGuid().ToString("N")[..8]);
        try
        {
            string root;
            var sourceIsDir = Directory.Exists(sourcePath);
            if (sourceIsDir)
            {
                root = sourcePath;
            }
            else if (ArchiveExtract.IsArchive(sourcePath))
            {
                root = tempRoot;
                var n = ArchiveExtract.ExtractAll(sourcePath, root);
                if (n == 0)
                {
                    result.Messages.Add("压缩包是空的，或者格式不受支持");
                    return result;
                }
            }
            else
            {
                // 单个 dll / 松散文件
                root = tempRoot;
                Directory.CreateDirectory(root);
                File.Copy(sourcePath, Path.Combine(root, Path.GetFileName(sourcePath)), true);
            }

            InstallFromExtracted(root, result, source, overwrite, sourceIsDir);
        }
        catch (Exception ex)
        {
            result.Messages.Add("安装失败：" + ex.Message);
        }
        finally
        {
            TryDelete(tempRoot);
        }
        return result;
    }

    private void InstallFromExtracted(string root, InstallResult result, ModSource? source, bool overwrite = true, bool sourceIsDirectory = false)
    {
        BepInExProbe.EnsureFolders(_inst);

        // 情形 1：整个包就是一份 BepInEx 目录（plugins/config/patchers）
        var bep = FindShallowDir(root, "BepInEx");
        if (bep is not null && Directory.Exists(Path.Combine(bep, "plugins")))
        {
            InstallBepInExPack(bep, result, source);
            return;
        }

        // 情形 2：普通模组包
        var pluginDlls = FindPluginDlls(root);
        if (pluginDlls.Count == 0)
        {
            // 情形 3：游戏语言包（只有 json，游戏本体从 CasualtiesUnknown_Data\Lang 读取，不走 BepInEx）
            if (TryInstallLocalePack(root, result)) return;

            // 情形 4：某个已装模组的数据/翻译包（包目录名和 plugins 下的文件夹对得上）
            if (TryMergeIntoExistingModFolder(root, result)) return;

            result.Messages.Add(sourceIsDirectory
                ? "这个文件夹里没有找到 BepInEx 插件 —— 要从文件夹安装，请选中模组自己的目录（里面直接是插件的 dll），不要选游戏根目录或启动器目录。"
                : "安装包里没有找到 BepInEx 插件（没有 dll 带 BepInPlugin 特性）");
            TryListLooseDlls(root, result);
            return;
        }

        // 按单元分组
        var groups = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var loose = new List<string>();
        foreach (var dll in pluginDlls)
        {
            var unit = UnitRootFor(root, dll);
            if (unit is null) { loose.Add(dll); continue; }
            if (!groups.TryGetValue(unit, out var list)) groups[unit] = list = new List<string>();
            list.Add(dll);
        }

        foreach (var (unitDir, _) in groups)
        {
            var name = Path.GetFileName(unitDir);
            var target = Path.Combine(_inst.PluginsDir, name);
            var item = new InstallItemResult { Name = name };
            var replaced = PrepareTarget(target, overwrite, out var backupPath);
            item.Replaced = replaced;
            item.BackupPath = backupPath;
            CopyDirectory(unitDir, target);
            item.RelPath = name;
            FillMeta(item, target, isDir: true);
            result.Items.Add(item);
        }

        foreach (var dll in loose)
        {
            var name = Path.GetFileName(dll);
            var target = Path.Combine(_inst.PluginsDir, name);
            var item = new InstallItemResult { Name = Path.GetFileNameWithoutExtension(name) };
            var replaced = PrepareTarget(target, overwrite, out var backupPath);
            item.Replaced = replaced;
            item.BackupPath = backupPath;
            File.Copy(dll, target, true);
            item.RelPath = name;
            FillMeta(item, target, isDir: false);
            result.Items.Add(item);

            // 同目录下没有 BepInPlugin 的 dll 视为它的前置库，一起复制
            foreach (var lib in Directory.EnumerateFiles(Path.GetDirectoryName(dll)!, "*.dll"))
            {
                if (string.Equals(lib, dll, StringComparison.OrdinalIgnoreCase)) continue;
                var libTarget = Path.Combine(_inst.PluginsDir, Path.GetFileName(lib));
                if (!File.Exists(libTarget)) File.Copy(lib, libTarget, true);
            }

            // 有些模组是「一个 dll + 一个同名资源目录」（CasualtiesConsumed.dll + CasualtiesConsumed\），
            // 只复制 dll 会让它在 Awake 里找不到音频/贴图目录直接抛异常，所以把同名目录一起装。
            CopyCompanionDirs(Path.GetDirectoryName(dll)!, Path.GetFileNameWithoutExtension(name), result);
        }

        // 包根目录下如果有 config 文件夹，合并到 BepInEx/config
        var cfg = FindShallowDir(root, "config");
        if (cfg is not null && pluginDlls.Count > 0) CopyConfigs(cfg, result);

        foreach (var item in result.Items)
        {
            // 语言包不进 plugins，别写进模组索引（否则会出现指向不存在路径的幽灵记录）
            if (item.RelPath.StartsWith("Lang" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
            RecordInstalled(item, source);
        }
        _store.Save();
    }

    /// <summary>
    /// 给刚装好的条目写索引。两点要注意：
    /// 1) 调用方没带来源（比如从 GitHub 仓库页直接装资产、拖进来的文件）时，沿用这条记录原来的来源，别把 GitHub / Nexus 绑定洗掉；
    /// 2) 手动版本号只对「设定时的那个 DLL」有效：新装的 DLL 内容没变就保留，变了就清掉、回到按新 DLL 读版本。
    /// </summary>
    private void RecordInstalled(InstallItemResult item, ModSource? source)
    {
        var prev = _store.GetRecord(item.RelPath);
        var target = Path.Combine(_inst.PluginsDir, item.RelPath);
        string? hash = null;
        try { hash = ModScanner.Inspect(target)?.MainDllHash; } catch { }
        var keepManual = prev is not null
                         && !string.IsNullOrWhiteSpace(prev.ManualVersion)
                         && !string.IsNullOrWhiteSpace(prev.ManualVersionHash)
                         && !string.IsNullOrWhiteSpace(hash)
                         && string.Equals(prev.ManualVersionHash, hash, StringComparison.OrdinalIgnoreCase);
        _store.SetRecord(item.RelPath, new ModRecord
        {
            Source = source ?? prev?.Source,
            InstalledAt = DateTime.Now,
            InstalledVersion = item.Version,
            DisplayName = item.Name,
            ManualVersion = keepManual ? prev!.ManualVersion : null,
            ManualVersionHash = keepManual ? prev!.ManualVersionHash : null,
        });
    }

    private void InstallBepInExPack(string bepRoot, InstallResult result, ModSource? source)
    {
        var plugins = Path.Combine(bepRoot, "plugins");
        foreach (var dir in Directory.EnumerateDirectories(plugins))
        {
            var name = Path.GetFileName(dir);
            var target = Path.Combine(_inst.PluginsDir, name);
            var item = new InstallItemResult { Name = name, RelPath = name };
            item.Replaced = PrepareTarget(target, true, out var backup);
            item.BackupPath = backup;
            CopyDirectory(dir, target);
            FillMeta(item, target, true);
            result.Items.Add(item);
        }
        foreach (var file in Directory.EnumerateFiles(plugins, "*.dll"))
        {
            var name = Path.GetFileName(file);
            var target = Path.Combine(_inst.PluginsDir, name);
            var item = new InstallItemResult { Name = Path.GetFileNameWithoutExtension(name), RelPath = name };
            item.Replaced = PrepareTarget(target, true, out var backup);
            item.BackupPath = backup;
            File.Copy(file, target, true);
            FillMeta(item, target, false);
            result.Items.Add(item);
        }
        var cfg = Path.Combine(bepRoot, "config");
        if (Directory.Exists(cfg)) CopyConfigs(cfg, result);
        var patchers = Path.Combine(bepRoot, "patchers");
        if (Directory.Exists(patchers))
        {
            Directory.CreateDirectory(_inst.PatchersDir);
            CopyDirectory(patchers, _inst.PatchersDir);
            result.Warnings.Add("安装包内含 patchers，已合并到 BepInEx/patchers");
        }

        foreach (var item in result.Items)
            RecordInstalled(item, source);
        _store.Save();
    }

    private void CopyConfigs(string cfgDir, InstallResult result)
    {
        Directory.CreateDirectory(_inst.ConfigDir);
        foreach (var f in Directory.EnumerateFiles(cfgDir, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(cfgDir, f);
            var target = Path.Combine(_inst.ConfigDir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (File.Exists(target))
            {
                // 已有配置不覆盖：用户可能改过
                result.Warnings.Add($"配置文件已存在，保留原文件：{rel}");
                continue;
            }
            File.Copy(f, target, true);
        }
    }

    private bool PrepareTarget(string target, bool overwrite, out string? backupPath)
    {
        backupPath = null;
        var exists = File.Exists(target) || Directory.Exists(target);
        if (!exists) return false;

        if (!overwrite)
        {
            // 不覆盖时改名落地
            var alt = target + " (2)";
            var i = 2;
            while (File.Exists(alt) || Directory.Exists(alt)) alt = target + $" ({++i})";
            // 调用方用 target 路径，所以这里直接删掉旧的不现实 —— 交给调用方
            throw new InvalidOperationException("目标已存在且不允许覆盖：" + Path.GetFileName(target));
        }

        // 备份到 data/backups/auto/<时间戳>/
        var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        var dir = Path.Combine(AppPaths.BackupDir, "auto", stamp);
        Directory.CreateDirectory(dir);
        backupPath = Path.Combine(dir, Path.GetFileName(target));
        if (File.Exists(target)) File.Copy(target, backupPath, true);
        else CopyDirectory(target, backupPath);

        if (File.Exists(target)) File.Delete(target);
        else Directory.Delete(target, true);
        return true;
    }

    private void FillMeta(InstallItemResult item, string installedPath, bool isDir)
    {
        try
        {
            var entry = ModScanner.Inspect(installedPath);
            if (entry is null) return;
            item.Guid = entry.PluginGuid;
            item.Version = entry.Version;
            if (!string.IsNullOrWhiteSpace(entry.PluginName)) item.Name = entry.PluginName!;
            foreach (var w in entry.Warnings) item.Notes.Add(w);
            if (entry.PluginGuid is null)
                item.Notes.Add("未识别到插件特性，可能不是有效模组");
        }
        catch { }
    }

    /// <summary>
    /// 把 dll 旁边的同名资源目录（例如 CasualtiesConsumed.dll + CasualtiesConsumed\）一起装进 plugins。
    /// 这类模组在 Awake 里会直接枚举该目录，缺了就会抛 DirectoryNotFoundException 卡住加载。
    /// </summary>
    private void CopyCompanionDirs(string unitDir, string baseName, InstallResult result)
    {
        if (string.IsNullOrWhiteSpace(baseName) || !Directory.Exists(unitDir)) return;

        foreach (var sub in Directory.EnumerateDirectories(unitDir))
        {
            var subName = Path.GetFileName(sub);
            // 只认同名目录；BepInEx 自身的结构目录不在此列
            if (!string.Equals(subName, baseName, StringComparison.OrdinalIgnoreCase)) continue;

            var target = Path.Combine(_inst.PluginsDir, subName);
            var item = new InstallItemResult { Name = subName };
            item.Replaced = PrepareTarget(target, true, out var backup);
            item.BackupPath = backup;
            CopyDirectory(sub, target);
            item.RelPath = subName;
            result.Items.Add(item);

            var count = Directory.EnumerateFiles(sub, "*", SearchOption.AllDirectories).Count();
            result.Messages.Add($"已一并安装同名的资源目录：{subName}\\（{count} 个文件）");
        }
    }

    /// <summary>
    /// 找出包里所有「插件 dll」。优先按 BepInPlugin 特性判定；如果一个都没读到，
    /// 再按 BepInEx/Harmony 引用兜底（有些模组的特性读不出来，但确实是插件）。
    /// </summary>
    private static List<string> FindPluginDlls(string root)
    {
        var all = Directory.EnumerateFiles(root, "*.dll", SearchOption.AllDirectories).ToList();

        var strict = new List<string>();
        foreach (var dll in all)
        {
            var e = ModScanner.Inspect(dll);
            if (e?.PluginGuid is not null) strict.Add(dll);
        }
        if (strict.Count > 0) return strict;

        return all.Where(ModScanner.LooksLikePlugin).ToList();
    }

    private static string? UnitRootFor(string root, string dll)
    {
        var dir = Path.GetDirectoryName(dll);
        if (dir is null) return null;
        var rel = Path.GetRelativePath(root, dir);
        if (rel == ".") return null;
        var parts = rel.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var idx = 0;
        while (idx < parts.Length && WrapperNames.Contains(parts[idx])) idx++;
        if (idx >= parts.Length) return null;
        return Path.Combine(new[] { root }.Concat(parts.Take(idx + 1)).ToArray());
    }

    private static string? FindShallowDir(string root, string name)
    {
        // 包根或包根下一层（常见的 "ModName/BepInEx" 结构）
        var direct = Path.Combine(root, name);
        if (Directory.Exists(direct)) return direct;
        foreach (var d in Directory.EnumerateDirectories(root))
        {
            var p = Path.Combine(d, name);
            if (Directory.Exists(p)) return p;
        }
        return null;
    }

    private static void TryListLooseDlls(string root, InstallResult result)
    {
        var dlls = Directory.EnumerateFiles(root, "*.dll", SearchOption.AllDirectories).Take(5).ToList();
        if (dlls.Count > 0)
            result.Messages.Add("包里有 dll 但都不像 BepInEx 插件（既没有 BepInPlugin 特性，也没引用 BepInEx/Harmony）："
                                + string.Join("、", dlls.Select(Path.GetFileName)));
        else
            result.Messages.Add("包里没有 .dll —— 可能下错了文件（比如只下了说明页），或者这是需要手动解压的整合包。");
    }

    /// <summary>
    /// 游戏语言包：整包只有 json，且 json 是 Unity 本地化表（根上有 name/description 之类）。
    /// 这类文件由游戏本体从 CasualtiesUnknown_Data\Lang 读取，跟 BepInEx 无关。
    /// </summary>
    private bool TryInstallLocalePack(string root, InstallResult result)
    {
        var jsons = Directory.EnumerateFiles(root, "*.json", SearchOption.AllDirectories)
            .Where(p => !p.Replace('/', '\\').Contains(@"\BepInEx\", StringComparison.OrdinalIgnoreCase))
            .Take(50).ToList();
        if (jsons.Count == 0) return false;

        var localeFiles = jsons.Where(LooksLikeLocaleJson).ToList();
        if (localeFiles.Count == 0) return false;

        try
        {
            var langDir = _inst.LangDir;
            var created = !Directory.Exists(langDir);
            Directory.CreateDirectory(langDir);

            var backupDir = Path.Combine(AppPaths.DataDir, "backups", "auto",
                DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_Lang");

            foreach (var src in localeFiles)
            {
                var name = Path.GetFileName(src);
                var target = Path.Combine(langDir, name);
                var item = new InstallItemResult
                {
                    Name = Path.GetFileNameWithoutExtension(name),
                    Version = GuessVersion(name),
                    RelPath = Path.Combine("Lang", name)
                };
                if (File.Exists(target))
                {
                    Directory.CreateDirectory(backupDir);
                    File.Copy(target, Path.Combine(backupDir, name), true);
                    item.Replaced = true;
                    item.BackupPath = backupDir;
                }
                File.Copy(src, target, true);
                result.Items.Add(item);
            }

            if (created)
                result.Messages.Add("已新建 CasualtiesUnknown_Data\\Lang 目录（游戏至少启动过一次才会自动生成，这个没关系）。");
            result.Messages.Add("这是游戏语言包，已放进：" + langDir);
            result.Messages.Add("它不需要 BepInEx：进游戏 → 设置 → 语言，选这个文件即可（名字里带「测试版」的多半要手动选一下）。");
            if (result.Items.Any(i => i.Replaced))
                result.Messages.Add("同名文件已备份到：" + backupDir);
        }
        catch (Exception ex)
        {
            result.Messages.Add("安装语言包失败：" + ex.Message);
        }
        return true;
    }

    /// <summary>Unity 本地化表：根对象里同时有 name 和 description（可选 strings/entries/texts）。</summary>
    private static bool LooksLikeLocaleJson(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (info.Length is 0 or > 64 * 1024 * 1024) return false;
            // 用 StreamReader 读，顺带吃掉 BOM（JsonDocument.Parse(byte[]) 遇到 BOM 会直接抛）
            string text;
            using (var reader = new StreamReader(path, System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
                text = reader.ReadToEnd();
            using var doc = System.Text.Json.JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object) return false;
            var hasName = doc.RootElement.TryGetProperty("name", out var nameEl) &&
                          nameEl.ValueKind == System.Text.Json.JsonValueKind.String;
            var hasDesc = doc.RootElement.TryGetProperty("description", out _);
            return hasName && hasDesc;
        }
        catch { return false; }
    }

    private static string? GuessVersion(string fileName)
    {
        var m = System.Text.RegularExpressions.Regex.Match(fileName, @"v?(\d+\.\d+(?:\.\d+)?)");
        return m.Success ? m.Groups[1].Value : null;
    }

    /// <summary>
    /// 数据/翻译补充包：包里没有插件 dll，但顶层目录名和 plugins 下已有的模组文件夹同名，
    /// 就把内容合并进去（典型：只发了 translations.zh-CN.json 的汉化补充包）。
    /// </summary>
    private bool TryMergeIntoExistingModFolder(string root, InstallResult result)
    {
        foreach (var dir in Directory.EnumerateDirectories(root, "*", SearchOption.TopDirectoryOnly))
        {
            var name = Path.GetFileName(dir);
            var target = Path.Combine(_inst.PluginsDir, name);
            if (!Directory.Exists(target)) continue;

            var backupDir = Path.Combine(AppPaths.DataDir, "backups", "auto",
                DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_merge");
            try
            {
                var files = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).ToList();
                foreach (var f in files)
                {
                    var rel = Path.GetRelativePath(dir, f);
                    var dest = Path.Combine(target, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    if (File.Exists(dest))
                    {
                        Directory.CreateDirectory(backupDir);
                        var keep = Path.Combine(backupDir, name, rel);
                        Directory.CreateDirectory(Path.GetDirectoryName(keep)!);
                        File.Copy(dest, keep, true);
                    }
                    File.Copy(f, dest, true);
                }
                var item = new InstallItemResult
                {
                    Name = name + "（补充文件）",
                    RelPath = name,
                    Replaced = true,
                    BackupPath = Directory.Exists(backupDir) ? backupDir : null
                };
                result.Items.Add(item);
                result.Messages.Add($"这个包里没有 dll，但它和已装的「{name}」对得上，已把 {files.Count} 个文件合并进去：" + target);
                if (Directory.Exists(backupDir)) result.Messages.Add("被覆盖的文件已备份到：" + backupDir);
                return true;
            }
            catch (Exception ex)
            {
                result.Messages.Add("合并到 " + name + " 失败：" + ex.Message);
                return true;
            }
        }
        return false;
    }

    public static void CopyDirectory(string source, string dest)
    {
        Directory.CreateDirectory(dest);
        foreach (var dir in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(dest, Path.GetRelativePath(source, dir)));
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(dest, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, true);
        }
    }

    private static void TryDelete(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
    }
}
