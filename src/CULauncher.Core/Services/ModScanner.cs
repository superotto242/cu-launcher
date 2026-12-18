using System.Security.Cryptography;
using System.Text;
using CULauncher.Core.Models;
using Mono.Cecil;

namespace CULauncher.Core.Services;

/// <summary>
/// 扫描 BepInEx/plugins（以及 plugins_disabled），把每个顶层条目识别成一个「模组单元」，
/// 用 Mono.Cecil 直接读程序集特性（不加载程序集，避免 DLL 锁定/依赖爆炸）。
/// </summary>
public static class ModScanner
{
    private sealed class PluginInfo
    {
        public string Guid = "";
        public string Name = "";
        public string Version = "";
        public string? Author;
        public List<ModDependency> Dependencies = new();
        public List<string> Processes = new();
        public Version? AssemblyVersion;
        public string DllPath = "";
    }

    public static ModScanResult Scan(GameInstance inst, ModStateStore? store = null)
    {
        var result = new ModScanResult();
        var byPath = new Dictionary<string, ModEntry>(StringComparer.OrdinalIgnoreCase);

        if (Directory.Exists(inst.PluginsDir))
            ScanRoot(inst.PluginsDir, enabled: true, result, byPath, store);

        if (Directory.Exists(inst.DisabledDir))
            ScanRoot(inst.DisabledDir, enabled: false, result, byPath, store);

        // 同名条目同时出现在两侧：保留已启用那份
        var deduped = result.Mods
            .GroupBy(m => m.RelPath, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(m => m.Enabled).First())
            .OrderByDescending(m => m.Enabled)
            .ThenBy(m => m.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        result.Mods.Clear();
        result.Mods.AddRange(deduped);
        MarkDuplicates(result);
        return result;
    }

    private static void ScanRoot(string root, bool enabled, ModScanResult result,
        Dictionary<string, ModEntry> byPath, ModStateStore? store)
    {
        foreach (var dir in Directory.EnumerateDirectories(root))
        {
            var rel = Path.GetFileName(dir);
            if (rel.StartsWith('.')) continue;
            // 纯资源目录（例如 CasualtiesConsumed\\ 这种只放音频/贴图、不含 dll 的）不是模组，
            // 列进来只会让用户困惑；真正需要它的是同名 dll，扫描时不单独成条。
            if (!Directory.EnumerateFiles(dir, "*.dll", SearchOption.AllDirectories).Any()) continue;
            var entry = BuildEntry(dir, rel, isDir: true, enabled, store);
            if (entry is not null) { result.Mods.Add(entry); byPath[rel] = entry; }
        }

        foreach (var file in Directory.EnumerateFiles(root))
        {
            var name = Path.GetFileName(file);
            if (name.StartsWith('.') || name.StartsWith("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
            if (!name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) continue;
            var entry = BuildEntry(file, name, isDir: false, enabled, store);
            if (entry is not null) { result.Mods.Add(entry); byPath[name] = entry; }
        }
    }

    /// <summary>检查一个临时目录/文件（安装包解压出来的单元）会不会被识别成模组。</summary>
    public static ModEntry? Inspect(string path)
    {
        var isDir = Directory.Exists(path);
        if (!isDir && !File.Exists(path)) return null;
        return BuildEntry(path, Path.GetFileName(path), isDir, true, null);
    }

    internal static ModEntry? BuildEntry(string path, string rel, bool isDir, bool enabled, ModStateStore? store)
    {
        var entry = new ModEntry
        {
            RelPath = rel,
            IsDirectory = isDir,
            Enabled = enabled,
            ModifiedUtc = isDir ? Directory.GetLastWriteTimeUtc(path) : File.GetLastWriteTimeUtc(path)
        };

        var dlls = isDir
            ? Directory.EnumerateFiles(path, "*.dll", SearchOption.AllDirectories).ToList()
            : new List<string> { path };

        var plugins = new List<PluginInfo>();
        var inferred = new List<string>();
        foreach (var dll in dlls)
        {
            var info = TryReadPlugin(dll);
            if (info is not null) { plugins.Add(info); continue; }

            // 读不到 BepInPlugin（混淆、特性类型被裁剪、编译器合并等）时，按「像不像插件」兜底
            if (LooksLikePlugin(dll))
            {
                plugins.Add(new PluginInfo { DllPath = dll });
                inferred.Add(Path.GetFileName(dll));
            }
            else entry.LibraryDlls.Add(MakeRel(path, dll, isDir));
        }

        // 统计体积 / 其它文件
        try
        {
            if (isDir)
            {
                foreach (var f in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
                {
                    entry.SizeBytes += new FileInfo(f).Length;
                    if (!f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                        entry.OtherFiles.Add(MakeRel(path, f, isDir));
                }
            }
            else
            {
                entry.SizeBytes = new FileInfo(path).Length;
            }
        }
        catch { }

        if (plugins.Count == 0)
        {
            entry.DisplayName = Path.GetFileNameWithoutExtension(rel);
            if (!isDir && entry.LibraryDlls.Count > 0)
                entry.Warnings.Add("这个 dll 不是 BepInEx 插件（没有 BepInPlugin 特性），可能是前置库；单独放这里不会被当作模组");
            if (isDir && dlls.Count == 0)
                entry.Warnings.Add("文件夹里没有 dll");
        }
        else
        {
            var main = plugins.OrderBy(p => Depth(p.DllPath)).ThenBy(p => Path.GetFileName(p.DllPath), StringComparer.OrdinalIgnoreCase).First();
            entry.PluginGuid = string.IsNullOrWhiteSpace(main.Guid) ? null : main.Guid;
            entry.PluginName = main.Name;
            entry.Version = string.IsNullOrWhiteSpace(main.Version) ? null : main.Version;
            entry.AssemblyVersion = main.AssemblyVersion?.ToString();
            entry.Author = main.Author;
            entry.DisplayName = string.IsNullOrWhiteSpace(main.Name) ? Path.GetFileNameWithoutExtension(rel) : main.Name;
            foreach (var p in plugins) entry.PluginDlls.Add(MakeRel(path, p.DllPath, isDir));
            entry.LibraryDlls.RemoveAll(l => entry.PluginDlls.Contains(l));
            entry.Dependencies.AddRange(main.Dependencies);
            if (plugins.Count > 1)
                entry.Warnings.Add($"这个单元包含 {plugins.Count} 个插件：" + string.Join("、", plugins.Select(p => p.Name)));
            if (inferred.Count > 0 && entry.PluginGuid is null)
                entry.Warnings.Add("没读到 BepInPlugin 特性（模组可能被混淆或特性类型被裁剪），已按 BepInEx/Harmony 引用判定为插件；GUID 未知，更新检测与配置关联可能受限");

            try
            {
                entry.MainDllHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(main.DllPath))).ToLowerInvariant()[..32];
            }
            catch { }

            if (main.Dependencies.Count > 0)
            {
                var soft = main.Dependencies.Where(d => d.Soft).Select(d => d.Guid).ToList();
                if (soft.Count > 0) entry.Warnings.Add("软依赖：" + string.Join(", ", soft));
            }
        }

        // 关联 BepInEx 配置文件：config/<guid>.cfg（大小写不敏感）
        if (!string.IsNullOrWhiteSpace(entry.PluginGuid))
        {
            try
            {
                var cfg = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(path)) ?? "", "config");
                if (Directory.Exists(cfg))
                {
                    var hit = Directory.EnumerateFiles(cfg, "*.cfg")
                        .FirstOrDefault(f => Path.GetFileNameWithoutExtension(f)
                            .Equals(entry.PluginGuid, StringComparison.OrdinalIgnoreCase));
                    if (hit is not null) entry.ConfigFile = Path.GetFileName(hit);
                }
            }
            catch { }
        }

        if (store is not null)
        {
            var rec = store.GetRecord(rel);
            if (rec is not null)
            {
                var dirty = false;
                entry.Source = rec.Source;
                if (entry.Version is null && !string.IsNullOrWhiteSpace(rec.InstalledVersion))
                    entry.Version = rec.InstalledVersion;

                // 手动版本：只在「设定时的那个 DLL」还在时有效。用户自己下载新版把 DLL 盖掉了，
                // 旧的手动版本号就不代表现在装的东西了，自动失效、回到按新 DLL 读到的版本。
                if (!string.IsNullOrWhiteSpace(rec.ManualVersion))
                {
                    var dllChanged = !string.IsNullOrWhiteSpace(rec.ManualVersionHash)
                                     && !string.IsNullOrWhiteSpace(entry.MainDllHash)
                                     && !string.Equals(rec.ManualVersionHash, entry.MainDllHash, StringComparison.OrdinalIgnoreCase);
                    if (dllChanged)
                    {
                        rec.ManualVersion = null;
                        rec.ManualVersionHash = null;
                        dirty = true;
                    }
                    else entry.ManualVersion = rec.ManualVersion;
                }

                // 本地覆盖更新后，记录里的版本也跟着新 DLL 走（以前只在装的时候写一次）
                if (!string.IsNullOrWhiteSpace(entry.Version) && !string.Equals(rec.InstalledVersion, entry.Version, StringComparison.Ordinal))
                {
                    rec.InstalledVersion = entry.Version;
                    dirty = true;
                }

                if (dirty)
                {
                    try { store.Save(); } catch { /* 存盘失败不影响本次扫描结果 */ }
                }
            }
        }

        return entry;
    }

    private static int Depth(string path) => path.Count(c => c == '\\' || c == '/');

    private static string MakeRel(string unitRoot, string file, bool isDir)
    {
        if (!isDir) return Path.GetFileName(unitRoot);
        var rel = Path.GetRelativePath(unitRoot, file);
        return rel.Replace('\\', '/');
    }

    /// <summary>诊断用：把 Cecil 读到的关键信息打到控制台，用来查「为什么这个 dll 不算插件」。</summary>
    public static void DumpDll(string dllPath)
    {
        try
        {
            using var asm = AssemblyDefinition.ReadAssembly(dllPath, new ReaderParameters { ReadSymbols = false, InMemory = true });
            Console.WriteLine($"    汇编名: {asm.Name.Name} 版本: {asm.Name.Version}");
            Console.WriteLine($"    目标框架: {asm.CustomAttributes.FirstOrDefault(a => a.AttributeType.Name == "TargetFrameworkAttribute")?.ConstructorArguments.FirstOrDefault().Value}");
            Console.WriteLine($"    reference: {string.Join(", ", asm.MainModule.AssemblyReferences.Select(r => r.Name).Take(12))}");
            var typeCount = 0;
            foreach (var type in asm.MainModule.GetTypes())
            {
                typeCount++;
                if (type.CustomAttributes.Count == 0) continue;
                var names = type.CustomAttributes.Select(a =>
                {
                    try { return a.AttributeType.FullName + "(" + a.ConstructorArguments.Count + ")"; }
                    catch (Exception ex) { return "<读特性失败:" + ex.GetType().Name + ">"; }
                });
                Console.WriteLine($"    type {type.FullName}: {string.Join(", ", names)}");
            }
            Console.WriteLine($"    共 {typeCount} 个类型；程序集级特性: {string.Join(", ", asm.CustomAttributes.Select(a => a.AttributeType.Name))}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"    !! Cecil 读取失败: {ex.GetType().Name}: {ex.Message}");
            if (ex.InnerException is not null) Console.WriteLine($"       inner: {ex.InnerException.GetType().Name}: {ex.InnerException.Message}");
        }
    }

    /// <summary>
    /// 读一个 dll 里的 BepInPlugin / BepInDependency / BepInProcess。
    /// 关键点：Cecil 在「特性类型所在的程序集不存在」时（比如模组只带了自己的 dll，
    /// 没带 UnityEngine / 0Harmony / BepInEx 的引用副本）读 <c>ca.AttributeType.FullName</c>
    /// 会抛 <see cref="AssemblyResolutionException"/>。所以每个特性、每个类型都必须单独兜异常，
    /// 否则一个读不出来的特性会把整个 dll 判成「不是插件」。
    /// </summary>
    private static PluginInfo? TryReadPlugin(string dllPath)
    {
        AssemblyDefinition? asm = null;
        try
        {
            asm = AssemblyDefinition.ReadAssembly(dllPath, new ReaderParameters
            {
                ReadSymbols = false,
                InMemory = true
            });

            var info = new PluginInfo { DllPath = dllPath };
            var sawPluginAttr = false;

            void ReadPluginAttr(CustomAttribute ca)
            {
                sawPluginAttr = true;
                try
                {
                    if (ca.ConstructorArguments.Count < 3) return;
                    if (!string.IsNullOrEmpty(info.Guid)) return;
                    info.Guid = ca.ConstructorArguments[0].Value?.ToString() ?? "";
                    info.Name = ca.ConstructorArguments[1].Value?.ToString() ?? "";
                    info.Version = ca.ConstructorArguments[2].Value?.ToString() ?? "";
                }
                catch { }
            }

            void ReadDependencyAttr(CustomAttribute ca)
            {
                try
                {
                    if (ca.ConstructorArguments.Count < 1) return;
                    var dep = new ModDependency { Guid = ca.ConstructorArguments[0].Value?.ToString() ?? "" };
                    if (ca.ConstructorArguments.Count >= 2)
                    {
                        var second = ca.ConstructorArguments[1];
                        if (second.Value is string s) dep.MinVersion = s;
                        else if (second.Value is not null)
                        {
                            var v = Convert.ToInt64(second.Value);
                            // DependencyFlags: 0 = HardDependency, 1 = SoftDependency
                            dep.Soft = (v & 1) == 1;
                        }
                    }
                    if (dep.Guid is "BepInEx" or "HarmonyX" or "MonoMod.Utils" or "MonoMod.RuntimeDetour" or "BepInEx.Preloader")
                        dep.Satisfied = true;
                    info.Dependencies.Add(dep);
                }
                catch { }
            }

            // 1) 插件特性标在「类型」上
            foreach (var type in EnumerateTypes(asm))
            {
                foreach (var ca in EnumerateAttributes(type))
                {
                    var full = AttributeName(ca);
                    if (full is null) continue;

                    if (full == "BepInEx.BepInPlugin") ReadPluginAttr(ca);
                    else if (full == "BepInEx.BepInDependency") ReadDependencyAttr(ca);
                    else if (full == "BepInEx.BepInProcess")
                    {
                        try
                        {
                            if (ca.ConstructorArguments.Count >= 1)
                                info.Processes.Add(ca.ConstructorArguments[0].Value?.ToString() ?? "");
                        }
                        catch { }
                    }
                }
            }

            // 2) 程序集级特性：作者信息，个别老模组也会把 BepInPlugin 写在程序集上
            foreach (var ca in EnumerateAttributes(asm))
            {
                var full = AttributeName(ca);
                if (full is null) continue;

                if (full == "BepInEx.BepInPlugin") ReadPluginAttr(ca);
                else if (full == "BepInEx.BepInDependency") ReadDependencyAttr(ca);
                else if (full == "System.Reflection.AssemblyCompanyAttribute")
                {
                    try
                    {
                        if (ca.ConstructorArguments.Count >= 1
                            && ca.ConstructorArguments[0].Value is string company
                            && company is not ("Anon" or ""))
                            info.Author ??= company;
                    }
                    catch { }
                }
            }

            // 没有可读的 BepInPlugin 就不算插件（BepInDependency / AssemblyCompany 不足以认定）
            if (!sawPluginAttr && string.IsNullOrWhiteSpace(info.Guid)) return null;
            if (string.IsNullOrWhiteSpace(info.Guid)) return null;

            info.AssemblyVersion = asm.Name.Version;
            if (string.IsNullOrWhiteSpace(info.Version) && asm.Name.Version is not null)
                info.Version = asm.Name.Version.ToString();
            return info;
        }
        catch
        {
            return null;
        }
        finally
        {
            asm?.Dispose();
        }
    }

    /// <summary>
    /// 兜底判定：读不到 BepInPlugin 时，看它像不像一个 BepInEx 模组
    /// （引用了 BepInEx / Harmony，或里面有类型继承 BaseUnityPlugin，或标了 HarmonyPatch）。
    /// 用来避免「模组确实能跑、只是特性读不出来」被当成前置库丢掉。
    /// </summary>
    public static bool LooksLikePlugin(string dllPath)
    {
        AssemblyDefinition? asm = null;
        try
        {
            asm = AssemblyDefinition.ReadAssembly(dllPath, new ReaderParameters { ReadSymbols = false, InMemory = true });

            foreach (var r in asm.MainModule.AssemblyReferences)
                if (r.Name is "BepInEx" or "BepInEx.Core" or "0Harmony" or "HarmonyX" or "BepInEx.Unity.Mono")
                    return true;

            foreach (var type in EnumerateTypes(asm))
            {
                try
                {
                    var bt = type.BaseType;
                    if (bt is not null)
                    {
                        var bn = bt.FullName;
                        if (bn.Contains("BaseUnityPlugin", StringComparison.Ordinal)) return true;
                    }
                }
                catch { }

                foreach (var ca in EnumerateAttributes(type))
                {
                    var full = AttributeName(ca);
                    if (full is "HarmonyLib.HarmonyPatch" or "BepInEx.BepInPlugin" or "BepInEx.BepInDependency")
                        return true;
                }
            }
            return false;
        }
        catch
        {
            return false;
        }
        finally
        {
            asm?.Dispose();
        }
    }

    private static IEnumerable<TypeDefinition> EnumerateTypes(AssemblyDefinition asm)
    {
        List<TypeDefinition> types;
        try { types = asm.MainModule.GetTypes().ToList(); }
        catch { yield break; }
        foreach (var t in types) yield return t;
    }

    private static IEnumerable<CustomAttribute> EnumerateAttributes(ICustomAttributeProvider provider)
    {
        List<CustomAttribute> list;
        try { list = provider.CustomAttributes.ToList(); }
        catch { yield break; }
        foreach (var ca in list) yield return ca;
    }

    private static string? AttributeName(CustomAttribute ca)
    {
        try { return ca.AttributeType.FullName; }
        catch { return null; }
    }

    private static void MarkDuplicates(ModScanResult result)
    {
        var groups = result.Mods
            .Where(m => m.Enabled && !string.IsNullOrWhiteSpace(m.PluginGuid))
            .GroupBy(m => m.PluginGuid!, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1);

        foreach (var g in groups)
            foreach (var m in g)
                m.Warnings.Add($"GUID 冲突：{g.Key} 被 {g.Count()} 个模组同时提供，只会有一个生效");
    }

    /// <summary>检查模组声明的前置依赖是否都有对应插件。</summary>
    public static void ResolveDependencies(IEnumerable<ModEntry> enabledMods)
    {
        var list = enabledMods.ToList();
        var guids = list.Where(m => !string.IsNullOrWhiteSpace(m.PluginGuid))
            .Select(m => m.PluginGuid!.ToLowerInvariant())
            .ToHashSet();

        foreach (var mod in list)
        {
            foreach (var dep in mod.Dependencies)
            {
                if (dep.Satisfied) continue;
                var ok = guids.Contains(dep.Guid.ToLowerInvariant());
                dep.Satisfied = ok;
                if (!ok && !dep.Soft)
                    mod.Warnings.Add($"缺少前置模组：{dep.Guid}" + (dep.MinVersion is null ? "" : $"（需要 ≥ {dep.MinVersion}）"));
            }
        }
    }

    public static string DescribeFiles(ModEntry mod)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"路径：BepInEx/plugins/{mod.RelPath}");
        sb.AppendLine($"类型：{mod.KindText}");
        sb.AppendLine($"大小：{mod.SizeText}");
        if (!string.IsNullOrWhiteSpace(mod.PluginName)) sb.AppendLine($"插件名：{mod.PluginName}");
        if (!string.IsNullOrWhiteSpace(mod.PluginGuid)) sb.AppendLine($"GUID：{mod.PluginGuid}");
        if (!string.IsNullOrWhiteSpace(mod.Version)) sb.AppendLine($"版本：{mod.Version}");
        if (!string.IsNullOrWhiteSpace(mod.AssemblyVersion)) sb.AppendLine($"程序集版本：{mod.AssemblyVersion}");
        if (mod.PluginDlls.Count > 0) sb.AppendLine("插件 dll：" + string.Join(", ", mod.PluginDlls));
        if (mod.LibraryDlls.Count > 0) sb.AppendLine("依赖 dll：" + string.Join(", ", mod.LibraryDlls));
        if (!string.IsNullOrWhiteSpace(mod.ConfigFile)) sb.AppendLine($"配置文件：{mod.ConfigFile}");
        if (mod.Source is not null) sb.AppendLine($"来源：{mod.Source.Label}");
        return sb.ToString();
    }
}
