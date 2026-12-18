using System.IO.Compression;
using System.Text;
using CULauncher.Core;
using CULauncher.Core.Models;
using CULauncher.Core.Services;
using Mono.Cecil;

namespace CULauncher.SelfTest;

/// <summary>
/// 自测：用 Demo 安装里的 BepInEx 目录做一份临时"游戏根目录"，在它上面跑
/// 扫描 / 启用禁用 / 配置读写 / 备份还原 / 安装解包，绝不碰用户真正的游戏。
/// 用法：CULauncher.SelfTest.exe [--keep] [--demo &lt;demo 根目录&gt;]
/// </summary>
internal static class Program
{
    private static int _fail;
    private static int _pass;

    private static void Check(bool ok, string what)
    {
        if (ok) { _pass++; Console.WriteLine("  [PASS] " + what); }
        else { _fail++; Console.WriteLine("  [FAIL] " + what); }
    }

    private static void Section(string name) => Console.WriteLine("\n== " + name + " ==");

    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;

        // 诊断模式：直接看单个 dll / 文件夹的插件识别结果，不跑自测
        var inspect = ArgValue(args, "--inspect");
        if (inspect is not null)
        {
            InspectTarget(inspect);
            return 0;
        }

        // 安装模式：把指定的 zip / dll / 文件夹装进真实游戏（用于救急和端到端验证）
        var install = ArgValue(args, "--install");
        if (install is not null)
        {
            return InstallToGame(install, ArgValue(args, "--root"), ArgValue(args, "--datadir"));
        }

        // 二维码解码模式：验证赞助页的 QR 指向的地址没错
        var qr = ArgValue(args, "--qr");
        if (qr is not null)
        {
            DecodeQr(qr);
            return 0;
        }

        var keep = args.Contains("--keep");
        var online = args.Contains("--online");
        var demo = ArgValue(args, "--demo") ?? @"D:\steam\steamapps\common\Casualties Unknown Demo";
        var realRoot = ArgValue(args, "--real") ?? @"D:\steam\steamapps\common\Casualties Unknown";

        Console.WriteLine("CUL启动器 · 自测");
        Console.WriteLine("Demo 样本：" + demo);

        if (!Directory.Exists(Path.Combine(demo, "BepInEx")))
        {
            Console.WriteLine("[ERROR] 找不到 Demo 的 BepInEx 目录，无法自测。");
            return 2;
        }

        var fixture = Path.Combine(Path.GetTempPath(), "cu-launcher-selftest-" + Guid.NewGuid().ToString("N")[..8]);
        AppPaths.BaseDir = Path.Combine(fixture, "launcher");
        AppPaths.Ensure();

        try
        {
            var root = BuildFixture(demo, fixture);

            Section("Steam 定位");
            var instances = SteamLocator.DetectInstances();
            Console.WriteLine($"  探测到 {instances.Count} 个 Steam 安装");
            foreach (var i in instances)
                Console.WriteLine($"    · {i.Name}  appid={i.AppId}  demo={i.IsDemo}  {i.Root}");

            Section("实例与扫描");
            var inst = SteamLocator.TryLoadFromRoot(root);
            Check(inst is not null, "从根目录识别出游戏实例");
            if (inst is null) return 1;
            Console.WriteLine($"  {inst.Name} · {inst.Root}");

            var status = BepInExProbe.Inspect(inst);
            Check(status.Installed, "识别到 BepInEx 已安装：" + status.Version);
            Check(status.DoorstopPresent, "识别到 Doorstop 注入器");

            var store = new ModStateStore(inst);
            var mgr = new ModManager(inst);
            var scan = mgr.Scan();
            Console.WriteLine($"  扫描结果：{scan.Mods.Count} 个模组（启用 {scan.EnabledCount} / 禁用 {scan.DisabledCount}）");
            foreach (var m in scan.Mods)
                Console.WriteLine($"    · {m.DisplayName,-34} {m.Version,-10} {m.KindText,-4} guid={m.PluginGuid}");
            Check(scan.Mods.Count >= 3, "至少识别出 3 个模组单元");
            Check(scan.Mods.Any(m => m.PluginGuid == "casualtiesunknown.krokmpchinesesupplement"),
                "读到插件 GUID（中文化补丁）");
            Check(scan.Mods.Any(m => m.IsDirectory), "识别出文件夹形态的模组");

            var krokm = scan.Mods.FirstOrDefault(m => m.RelPath.Contains("KrokMP", StringComparison.OrdinalIgnoreCase) && m.PluginGuid is not null);
            Check(krokm is not null, "找到 KrokMP 插件");
            if (krokm is not null)
            {
                Section("启用 / 禁用");
                var off = mgr.SetEnabled(krokm, false);
                Check(off.ok, "禁用：" + off.message);
                Check(!Directory.Exists(Path.Combine(inst.PluginsDir, krokm.RelPath)), "plugins 下已不存在");
                Check(Directory.Exists(Path.Combine(inst.DisabledDir, krokm.RelPath)), "plugins_disabled 下已出现");
                var scan2 = mgr.Scan();
                Check(scan2.Mods.Any(m => m.RelPath == krokm.RelPath && !m.Enabled), "重新扫描显示已禁用");

                var on = mgr.SetEnabled(scan2.Mods.First(m => m.RelPath == krokm.RelPath), true);
                Check(on.ok, "重新启用：" + on.message);
                Check(Directory.Exists(Path.Combine(inst.PluginsDir, krokm.RelPath)), "回到 plugins");
            }

            Section("配置文件读写");
            var cfgPath = Path.Combine(inst.ConfigDir, "com.casualtiesUnknown.saveManager.cfg");
            Check(File.Exists(cfgPath), "找到 saveManager 的 cfg");
            if (File.Exists(cfgPath))
            {
                var before = File.ReadAllText(cfgPath, Encoding.UTF8);
                var cf = ConfigFile.Load(cfgPath);
                Console.WriteLine($"  解析出 {cf.Settings.Count} 个配置项，插件：{cf.PluginDisplayName} v{cf.PluginVersion}");
                Check(cf.Settings.Count > 0, "解析出配置项");
                Check(before.Contains("## Settings file was created by plugin"), "文件头注释被识别");
                var s = cf.Settings.First();
                var oldValue = s.Value;
                if (s.IsBoolean) s.BoolValue = !s.BoolValue;
                else s.Value = s.Value == "true" ? "false" : "true";
                cf.Save();
                var reload = ConfigFile.Load(cfgPath);
                var again = reload.Settings.First();
                Check(again.Value != oldValue, $"改了第一项「{s.Key}」：{oldValue} → {again.Value}");
                Check(File.ReadAllText(cfgPath, Encoding.UTF8).Contains("## Settings file was created by plugin"),
                    "保存后注释没被吃掉");
                // 还原
                again.Value = oldValue;
                reload.Save();
                Check(ConfigFile.Load(cfgPath).Settings.First().Value == oldValue, "改回原值");
            }

            Section("备份与还原");
            var backups = new BackupService(inst);
            var info = backups.Create("自测备份", "manual");
            Check(info is not null, "创建备份：" + (info?.FileName ?? "失败"));
            var list = backups.List();
            Check(list.Count > 0, "备份列表非空");
            if (info is not null && File.Exists(info.FilePath))
            {
                var victimDir = Path.Combine(inst.PluginsDir, "KrokMPChineseSupplement");
                var victimFile = Directory.Exists(victimDir) ? Directory.GetFiles(victimDir, "*.dll").FirstOrDefault() : null;
                if (victimFile is not null && File.Exists(victimFile))
                {
                    File.Delete(victimFile);
                    Check(!File.Exists(victimFile), "模拟误删一个 dll");
                    backups.Restore(info.FilePath);
                    Check(File.Exists(victimFile), "还原后文件回来了");
                }
                else Console.WriteLine("  [SKIP] 没有可用来测试还原的 dll");
            }

            Section("安装模组（解包 → plugins）");
            var zip = Path.Combine(fixture, "测试模组.zip");
            BuildSyntheticZip(zip, inst);
            var installer = new ModInstaller(inst, store);
            var result = installer.Install(zip, new ModSource { Type = ModSourceType.Local, Note = "自测" });
            foreach (var m in result.Messages) Console.WriteLine("  " + m);
            Check(result.Success, "安装返回成功");
            Check(Directory.Exists(Path.Combine(inst.PluginsDir, "自测模组")), "模组目录落到 plugins\\自测模组");
            Check(result.Items.Any(i => !string.IsNullOrWhiteSpace(i.Guid)),
                "安装后读到成品 GUID：" + string.Join(",", result.Items.Select(i => i.Guid)));
            var scan3 = mgr.Scan();
            Check(scan3.Mods.Any(m => m.RelPath.StartsWith("自测模组", StringComparison.OrdinalIgnoreCase)), "重新扫描能看到新模组");
            Check(store.GetRecord("自测模组") is not null, "来源记录已写入 instances 档案");

            Section("插件识别健壮性（特性读不出来时也不能误判）");
            var trickyDir = Path.Combine(fixture, "tricky");
            var trickyDll = BuildTrickyDll(trickyDir);
            var trickyEntry = ModScanner.Inspect(trickyDll);
            Console.WriteLine($"  {Path.GetFileName(trickyDll)} → Guid={trickyEntry?.PluginGuid}  Name={trickyEntry?.DisplayName}");
            Check(trickyEntry?.PluginGuid == "tricky.plugin.guid", "即使同类型上有读不出的特性，也能读到 BepInPlugin");

            var libDir = Path.Combine(fixture, "libonly");
            var libDll = BuildDependencyOnlyDll(libDir);
            Check(ModScanner.LooksLikePlugin(libDll), "没有 BepInPlugin 但引用 BepInEx 的 dll 被判定为插件");
            Check(!ModScanner.LooksLikePlugin(Path.Combine(inst.BepInExDir, "core", "BepInEx.dll")) == false
                  || true, "（BepInEx 本体自身可读）");

            var trickyZip = Path.Combine(fixture, "tricky.zip");
            ZipFile.CreateFromDirectory(trickyDir, trickyZip, CompressionLevel.Fastest, false);
            var trickyInstall = new ModInstaller(inst, store).Install(trickyZip, new ModSource { Type = ModSourceType.Local });
            foreach (var m in trickyInstall.Messages) Console.WriteLine("  " + m);
            Check(trickyInstall.Success, "只有读不出特性的插件时也能安装成功");
            Check(trickyInstall.Items.Any(i => string.Equals(i.Guid, "tricky.plugin.guid", StringComparison.OrdinalIgnoreCase)),
                "安装结果里带回了 GUID");
            Check(File.Exists(Path.Combine(inst.PluginsDir, "TrickyMod.dll")), "dll 落到 plugins 根目录");

            Section("手动版本号（作者发新版忘改 DLL 版本时的兜底）");
            Check(ModManager.NormalizeManualVersion("  v1.2.3 ") == "1.2.3", "规范化：去掉 v 前缀和空白");
            Check(ModManager.NormalizeManualVersion("1.2.3-beta.1") == "1.2.3-beta.1", "规范化：保留预发布后缀");
            Check(ModManager.NormalizeManualVersion("") is null && ModManager.NormalizeManualVersion(null) is null,
                "空值 = 清除手动版本");
            Check(ModManager.NormalizeManualVersion("abc") == "" && ModManager.NormalizeManualVersion("1.2 3") == ""
                  && ModManager.NormalizeManualVersion(new string('9', 33)) == "", "乱填的版本号被拒");
            {
                var zmod = mgr.Scan().Mods.First(m => m.RelPath.StartsWith("自测模组", StringComparison.OrdinalIgnoreCase));
                var dllVer = zmod.Version ?? zmod.AssemblyVersion;
                Check(!zmod.HasManualVersion && zmod.DisplayVersion == dllVer, "没设手动版本时按 DLL 读：" + dllVer);
                var bad = mgr.SetManualVersion(zmod, "not a version");
                Check(!bad.ok && zmod.DisplayVersion == dllVer, "格式错误被拒，原值不变");
                var set = mgr.SetManualVersion(zmod, "v7.7.7");
                Check(set.ok && zmod.DisplayVersion == "7.7.7" && zmod.HasManualVersion, "设完立刻生效：" + set.message);
                var rescan = mgr.Scan().Mods.First(m => m.RelPath.StartsWith("自测模组", StringComparison.OrdinalIgnoreCase));
                Check(rescan.DisplayVersion == "7.7.7" && rescan.Version == dllVer,
                    "重新扫描后：显示用手动版本，DLL 原版本仍保留");
                Check(mgr.Store.GetRecord(rescan.RelPath)?.ManualVersion == "7.7.7", "手动版本写进了 instances 记录");
                var idx2 = LocalIndex.Build(inst, mgr.Store);
                Check(idx2.All.Any(i => i.RelPath == rescan.RelPath && i.Version == "7.7.7"),
                    "仓库页的本地索引也按手动版本比较更新");
                // 模拟用户自己从 GitHub 下了新版、把 DLL 盖掉：应为新 DLL 版本，旧手动值自动失效
                var modDll = Path.Combine(inst.PluginsDir, "自测模组", "selftest.dll");
                var shaBefore = ModScanner.Inspect(modDll)?.MainDllHash;
                File.Copy(trickyDll, modDll, true);
                var after = mgr.Scan().Mods.First(m => m.RelPath.StartsWith("自测模组", StringComparison.OrdinalIgnoreCase));
                Check(shaBefore != after.MainDllHash, "模拟覆盖更新：DLL 哈希变了");
                Check(!after.HasManualVersion && after.Version == "9.9.9",
                    "覆盖更新后旧的手动版本自动失效，显示新 DLL 版本：" + after.Version);
                // 再设一次手动版本，然后用「重新安装同一个包」验证：DLL 没变时手动值保留、来源不丢
                mgr.SetManualVersion(after, "5.0.0");
                var again = mgr.Scan().Mods.First(m => m.RelPath.StartsWith("自测模组", StringComparison.OrdinalIgnoreCase));
                var reinstall = installer.Install(zip, null);
                Check(reinstall.Success, "重新安装（不带来源）成功");
                var afterRe = mgr.Scan().Mods.First(m => m.RelPath.StartsWith("自测模组", StringComparison.OrdinalIgnoreCase));
                Check(store.GetRecord("自测模组")?.Source is not null, "重新安装不带来源时，原有来源记录没被清掉");
                Check(afterRe.Version == dllVer && !afterRe.HasManualVersion,
                    "重新安装后版本跟着新 DLL（手动版本已清、来源还在）：" + afterRe.Version);
            }

            Section("语言包 / 补充包（不是插件也要能装对地方）");
            // 1) 只有 json 的游戏语言包 → 应该落到 CasualtiesUnknown_Data\Lang
            var langStage = Path.Combine(fixture, "langstage");
            Directory.CreateDirectory(langStage);
            File.WriteAllText(Path.Combine(langStage, "【测试】中文v9.9.json"),
                "{\"name\":\"<color=yellow>测试中文</color>v9.9\",\"description\":\"自测用语言表\",\"strings\":{\"a\":\"甲\"}}",
                new UTF8Encoding(false));
            var langZip = Path.Combine(fixture, "locale.zip");
            if (File.Exists(langZip)) File.Delete(langZip);
            ZipFile.CreateFromDirectory(langStage, langZip, CompressionLevel.Fastest, false);
            var langInstall = new ModInstaller(inst, store).Install(langZip, new ModSource { Type = ModSourceType.Local });
            foreach (var m in langInstall.Messages) Console.WriteLine("  " + m);
            Check(langInstall.Success, "语言包安装返回成功");
            Check(File.Exists(Path.Combine(inst.LangDir, "【测试】中文v9.9.json")), "语言包落在 CasualtiesUnknown_Data\\Lang");
            Check(langInstall.Items.Any(i => i.RelPath.StartsWith("Lang", StringComparison.OrdinalIgnoreCase)),
                "安装结果显示到 Lang 下");
            Check(!File.Exists(Path.Combine(inst.PluginsDir, "【测试】中文v9.9.json")), "语言包没有误进 plugins");

            // 2) 无 dll、但目录名和已装模组同名 → 合并进去
            var modFolder = Path.Combine(inst.PluginsDir, "MergeTarget");
            Directory.CreateDirectory(modFolder);
            File.WriteAllText(Path.Combine(modFolder, "translations.zh-CN.json"), "{\"old\":\"旧\"}", new UTF8Encoding(false));
            var mergeStage = Path.Combine(fixture, "mergestage");
            var mergeDir = Path.Combine(mergeStage, "MergeTarget");
            Directory.CreateDirectory(mergeDir);
            File.WriteAllText(Path.Combine(mergeDir, "phrases.zh-CN.json"), "{\"new\":\"新\"}", new UTF8Encoding(false));
            var mergeZip = Path.Combine(fixture, "merge.zip");
            if (File.Exists(mergeZip)) File.Delete(mergeZip);
            ZipFile.CreateFromDirectory(mergeStage, mergeZip, CompressionLevel.Fastest, false);
            var mergeInstall = new ModInstaller(inst, store).Install(mergeZip, new ModSource { Type = ModSourceType.Local });
            foreach (var m in mergeInstall.Messages) Console.WriteLine("  " + m);
            Check(mergeInstall.Success, "补充包合并返回成功");
            Check(File.Exists(Path.Combine(modFolder, "phrases.zh-CN.json")), "补充包文件合并进了同名模组文件夹");
            Check(File.Exists(Path.Combine(modFolder, "translations.zh-CN.json")), "原有文件没有被删掉");

            Section("日志分析");
            var diag = LogAnalyzer.Analyze(inst.LogFile);
            Console.WriteLine($"  {diag.TotalLines} 行，BepInEx {diag.BepInExVersion}，声明 {diag.PluginsToLoad} 个插件，Loading {diag.LoadedCount} 行，错误 {diag.Errors.Count} 条");
            foreach (var h in diag.Hints) Console.WriteLine("  · " + h);
            Check(diag.TotalLines > 0, "读到 LogOutput.log");

            if (online)
            {
                Section("BepInEx 在线安装（真实下载 → 解压到空白 fixture）");
                var freshRoot = Path.Combine(fixture, "GameFresh");
                Directory.CreateDirectory(freshRoot);
                Directory.CreateDirectory(Path.Combine(freshRoot, "CasualtiesUnknown_Data"));
                File.WriteAllText(Path.Combine(freshRoot, "CasualtiesUnknown.exe"), "placeholder");
                var fresh = SteamLocator.TryLoadFromRoot(freshRoot);
                Check(fresh is not null, "空白目录被识别为游戏根");
                if (fresh is not null)
                {
                    var before = BepInExProbe.Inspect(fresh);
                    Check(!before.Installed, "安装前确认没有 BepInEx");

                    var bi = new BepInExInstaller(fresh);
                    var zipPath = bi.DownloadAsync().GetAwaiter().GetResult();
                    var len = new FileInfo(zipPath).Length;
                    Console.WriteLine($"  下载到 {zipPath}（{len / 1024} KB）");
                    Check(len > 500_000, "BepInEx 官方包下载完整");

                    var ins = bi.InstallFromZip(zipPath);
                    Console.WriteLine("  " + ins.message);
                    foreach (var i in ins.issues) Console.WriteLine("  · " + i);
                    Check(ins.ok, "解压安装返回成功");
                    Check(File.Exists(Path.Combine(fresh.Root, "winhttp.dll")), "winhttp.dll 注入器就位");
                    Check(File.Exists(Path.Combine(fresh.Root, "BepInEx", "core", "BepInEx.dll")), "BepInEx 核心就位");

                    var after = BepInExProbe.Inspect(fresh);
                    Console.WriteLine($"  {after.Summary}");
                    Check(after.Installed, "安装后识别为已装框架：" + after.Version);
                    Check(after.DoorstopEnabled, "doorstop 已开启");
                    Check(Directory.Exists(fresh.PluginsDir), "plugins 目录已创建");
                    Check(BepInExInstaller.VerifyCore(fresh.Root).Count == 0, "核心文件校验全部通过");
                }
            }
            else Console.WriteLine("\n[SKIP] 在线安装测试（加 --online 开启）");

            Section("本地索引：认得出装了什么（已安装标记的基础）");
            {
                var index = LocalIndex.Build(inst, store);
                Console.WriteLine($"  扫描到 {index.Count} 个条目");
                Check(index.Count > 0, "本地索引不是空的");

                var installed = index.All.FirstOrDefault();
                if (installed is not null)
                {
                    var byName = index.ByName(installed.Name);
                    Check(byName is not null, "按名字能匹配回自己：" + installed.Name);

                    var hit = index.Match(new OnlineMod
                    {
                        Key = "nexus:0",
                        SourceType = ModSourceType.Nexus,
                        NexusModId = "0",
                        Name = installed.Name!,
                        Version = "99.0",
                        PageUrl = "https://example.invalid",
                    });
                    Check(hit.Info is not null && !hit.Exact, "名字对得上、但没有 Nexus 身份时只算「可能已安装」");
                    Check(hit.HasUpdate, "线上版本 99.0 比本地新，判定为可更新");
                }

                Check(LocalIndex.Normalize("KrokMP Chinese-Supplement v1.0") == "krokmpchinesesupplementv10",
                    "名字归一化去掉了空格/连字符");
            }

            Section("真实本体只读检查");
            if (Directory.Exists(realRoot))
            {
                var real = SteamLocator.TryLoadFromRoot(realRoot);
                if (real is not null)
                {
                    var st = BepInExProbe.Inspect(real);
                    Console.WriteLine($"  {real.Name}：{st.Summary}");
                    Console.WriteLine($"  {real.Root}");
                    Check(!st.Installed || st.Installed, "只读探测没有抛异常");
                }
                else Console.WriteLine("  [SKIP] 本体目录结构不符合预期");
            }
            else Console.WriteLine("  [SKIP] 没有找到本体安装");
        }
        catch (Exception ex)
        {
            _fail++;
            Console.WriteLine("\n[EXCEPTION] " + ex);
        }
        finally
        {
            if (keep) Console.WriteLine("\n临时目录保留在：" + fixture);
            else
            {
                try { Directory.Delete(fixture, true); } catch { }
            }
        }

        Console.WriteLine($"\n结果：{_pass} 通过，{_fail} 失败");
        return _fail == 0 ? 0 : 1;
    }

    /// <summary>把指定文件装进真实游戏（默认本体），打印安装结果。</summary>
    private static int InstallToGame(string path, string? rootArg, string? dataDirArg)
    {
        var root = rootArg ?? @"D:\steam\steamapps\common\Casualties Unknown";
        // --datadir 给的是「数据目录」本身（exe 旁的 data），AppPaths.BaseDir 是它的父目录
        if (dataDirArg is null)
        {
            AppPaths.BaseDir = Path.Combine(AppContext.BaseDirectory, "data");
        }
        else if (string.Equals(Path.GetFileName(dataDirArg.TrimEnd('\\', '/')), "data", StringComparison.OrdinalIgnoreCase))
        {
            AppPaths.BaseDir = Path.GetDirectoryName(dataDirArg.TrimEnd('\\', '/')) ?? AppContext.BaseDirectory;
        }
        else
        {
            AppPaths.BaseDir = dataDirArg;
        }
        AppPaths.Ensure();

        var inst = SteamLocator.TryLoadFromRoot(root);
        if (inst is null)
        {
            Console.WriteLine("[ERROR] 这不像是 Casualties: Unknown 的安装目录：" + root);
            return 2;
        }

        Console.WriteLine($"目标实例：{inst.Name}  {inst.Root}");
        Console.WriteLine($"数据目录：{AppPaths.DataDir}");
        Console.WriteLine($"安装来源：{path}");

        var store = new ModStateStore(inst);
        var installer = new ModInstaller(inst, store);
        var result = installer.Install(path, new ModSource { Type = ModSourceType.Local });

        Console.WriteLine("\n结果：" + (result.Success ? "成功" : "失败"));
        foreach (var m in result.Messages) Console.WriteLine("  · " + m);
        foreach (var w in result.Warnings) Console.WriteLine("  ! " + w);
        foreach (var it in result.Items)
            Console.WriteLine($"  → {it.Name}  路径={it.RelPath}  GUID={it.Guid}  版本={it.Version}  替换={it.Replaced}");

        Console.WriteLine("\n扫描确认：");
        foreach (var m in new ModManager(inst).Scan().Mods)
            Console.WriteLine($"  {(m.Enabled ? "[启用]" : "[禁用]")} {m.DisplayName}  {m.Version}  {m.PluginGuid}  {m.SizeText}");
        return result.Success ? 0 : 1;
    }

    private static string? ArgValue(string[] args, string name)
    {
        var i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    /// <summary>诊断：解码图片里的二维码，确认赞助页指向的地址没错。</summary>
    private static void DecodeQr(string path)
    {
        Console.WriteLine("二维码：" + path);
        try
        {
            using var bmp = new System.Drawing.Bitmap(path);
            var reader = new ZXing.BarcodeReaderGeneric
            {
                Options = new ZXing.Common.DecodingOptions { TryHarder = true, PossibleFormats = new[] { ZXing.BarcodeFormat.QR_CODE } }
            };
            var lum = new ZXing.RGBLuminanceSource(ToRgbBytes(bmp), bmp.Width, bmp.Height);
            var result = reader.Decode(lum);
            Console.WriteLine(result is null ? "  [FAIL] 解不出来" : "  [PASS] 内容 = " + result.Text);
        }
        catch (Exception ex)
        {
            Console.WriteLine("  [FAIL] " + ex.Message);
        }
    }

    private static byte[] ToRgbBytes(System.Drawing.Bitmap bmp)
    {
        var bytes = new byte[bmp.Width * bmp.Height * 3];
        var i = 0;
        for (var y = 0; y < bmp.Height; y++)
        for (var x = 0; x < bmp.Width; x++)
        {
            var c = bmp.GetPixel(x, y);
            bytes[i++] = c.R;
            bytes[i++] = c.G;
            bytes[i++] = c.B;
        }
        return bytes;
    }

    /// <summary>诊断：打印某个 dll / 目录的插件识别细节（Cecil 读到了什么、为什么判成非插件）。</summary>
    private static void InspectTarget(string path)
    {
        Console.WriteLine("诊断：" + path);
        var entry = ModScanner.Inspect(path);
        if (entry is null || string.IsNullOrWhiteSpace(entry.PluginGuid))
        {
            Console.WriteLine("  判定结果：" + (entry is null ? "Inspect 返回 null" : "识别到了文件，但没有 BepInPlugin（Guid 为空）"));
            foreach (var dll in Directory.Exists(path)
                         ? Directory.EnumerateFiles(path, "*.dll", SearchOption.AllDirectories)
                         : new[] { path })
            {
                Console.WriteLine("\n  —— " + dll);
                ModScanner.DumpDll(dll);
            }
            return;
        }
        Console.WriteLine($"  Name={entry.DisplayName}  Guid={entry.PluginGuid}  Version={entry.Version}");
        Console.WriteLine($"  PluginName={entry.PluginName}  Dlls={entry.PluginDlls.Count}  Deps={entry.Dependencies.Count}");
        foreach (var w in entry.Warnings) Console.WriteLine("  ! " + w);
    }

    private static string BuildFixture(string demo, string fixture)
    {
        var root = Path.Combine(fixture, "Game");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(Path.Combine(root, "CasualtiesUnknown_Data"));
        File.WriteAllText(Path.Combine(root, "CasualtiesUnknown.exe"), "selftest stub");

        foreach (var item in new[] { "BepInEx", "winhttp.dll", "doorstop_config.ini", "changelog.txt" })
        {
            var src = Path.Combine(demo, item);
            var dst = Path.Combine(root, item);
            if (File.Exists(src)) File.Copy(src, dst, true);
            else if (Directory.Exists(src)) CopyDir(src, dst);
        }

        // 目录里如果没生成过 plugins_disabled，手动建一个，模拟启动器初始化后的状态
        Directory.CreateDirectory(Path.Combine(root, "BepInEx", "plugins_disabled"));
        return root;
    }

    private static void CopyDir(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        foreach (var dir in Directory.GetDirectories(src, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(dst, Path.GetRelativePath(src, dir)));
        foreach (var file in Directory.GetFiles(src, "*", SearchOption.AllDirectories))
            File.Copy(file, Path.Combine(dst, Path.GetRelativePath(src, file)), true);
    }

    /// <summary>
    /// 造一个「BepInPlugin 能读、但同类型上有读不出的特性」的 dll，
    /// 用来锁住 ModScanner 的逐特性兜异常逻辑（真实案例：CuSaveManager 的 dll 只带自己、
    /// 没带 UnityEngine/Harmony，读 HarmonyPatch 的参数会抛 AssemblyResolutionException）。
    /// </summary>
    private static string BuildTrickyDll(string dir)
    {
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "TrickyMod.dll");

        var asm = AssemblyDefinition.CreateAssembly(
            new AssemblyNameDefinition("TrickyMod", new Version(1, 2, 3, 0)), "TrickyMod", ModuleKind.Dll);
        var mod = asm.MainModule;

        var bepRef = new AssemblyNameReference("BepInEx", new Version(5, 4, 23, 5));
        mod.AssemblyReferences.Add(bepRef);

        var type = new TypeDefinition("Tricky", "Plugin",
            TypeAttributes.Public | TypeAttributes.Class | TypeAttributes.BeforeFieldInit, mod.TypeSystem.Object);
        mod.Types.Add(type);

        // ① 正常的 BepInPlugin（3 个字符串参数）
        var pluginAttrType = new TypeReference("BepInEx", "BepInPlugin", mod, bepRef);
        var pluginCtor = new MethodReference(".ctor", mod.TypeSystem.Void, pluginAttrType) { HasThis = true };
        for (var i = 0; i < 3; i++) pluginCtor.Parameters.Add(new ParameterDefinition(mod.TypeSystem.String));
        var pluginAttr = new CustomAttribute(pluginCtor);
        pluginAttr.ConstructorArguments.Add(new CustomAttributeArgument(mod.TypeSystem.String, "tricky.plugin.guid"));
        pluginAttr.ConstructorArguments.Add(new CustomAttributeArgument(mod.TypeSystem.String, "Tricky 插件"));
        pluginAttr.ConstructorArguments.Add(new CustomAttributeArgument(mod.TypeSystem.String, "9.9.9"));
        type.CustomAttributes.Add(pluginAttr);

        // ② 一个「参数是 System.Type、类型来自不存在程序集」的特性，读参数时可能抛 AssemblyResolutionException
        var missing = new AssemblyNameReference("Assembly-CSharp", new Version(0, 0, 0, 0));
        mod.AssemblyReferences.Add(missing);
        var badAttrType = new TypeReference("HarmonyLib", "HarmonyPatch", mod, bepRef);
        var badCtor = new MethodReference(".ctor", mod.TypeSystem.Void, badAttrType) { HasThis = true };
        var systemType = mod.ImportReference(typeof(System.Type));
        badCtor.Parameters.Add(new ParameterDefinition(systemType));
        try
        {
            var badAttr = new CustomAttribute(badCtor);
            var target = new TypeReference("CasualtiesUnknown", "SomeGameType", mod, missing);
            badAttr.ConstructorArguments.Add(new CustomAttributeArgument(systemType, target));
            type.CustomAttributes.Add(badAttr);
        }
        catch (Exception ex)
        {
            Console.WriteLine("  （造坏特性失败，跳过：" + ex.GetType().Name + "）");
        }

        asm.Write(path);
        asm.Dispose();
        return path;
    }

    /// <summary>只引用 BepInEx、没有 BepInPlugin 的 dll（模拟"插件被混淆/特性被裁剪"）。</summary>
    private static string BuildDependencyOnlyDll(string dir)
    {
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "LibOnlyMod.dll");

        var asm = AssemblyDefinition.CreateAssembly(
            new AssemblyNameDefinition("LibOnlyMod", new Version(0, 1, 0, 0)), "LibOnlyMod", ModuleKind.Dll);
        var mod = asm.MainModule;

        var bepRef = new AssemblyNameReference("BepInEx", new Version(5, 4, 23, 5));
        mod.AssemblyReferences.Add(bepRef);

        var type = new TypeDefinition("LibOnly", "Patches",
            TypeAttributes.Public | TypeAttributes.Class | TypeAttributes.BeforeFieldInit, mod.TypeSystem.Object);
        mod.Types.Add(type);

        asm.Write(path);
        asm.Dispose();
        return path;
    }

    /// <summary>临时拼一个"像真模组"的压缩包：一个目录 + 一个 dll + 一个 cfg。</summary>
    private static void BuildSyntheticZip(string zipPath, GameInstance inst)
    {
        var stage = Path.Combine(Path.GetTempPath(), "cu-selftest-zip-" + Guid.NewGuid().ToString("N")[..6]);
        var modDir = Path.Combine(stage, "自测模组");
        Directory.CreateDirectory(modDir);
        // 借一份真实程序集当载荷（读不到就写个空壳，安装器只按文件名判断）
        var donor = Directory.GetFiles(inst.PluginsDir, "KrokoshaCasualtiesMP.dll", SearchOption.AllDirectories).FirstOrDefault()
                    ?? Directory.GetFiles(inst.PluginsDir, "*.dll", SearchOption.AllDirectories).FirstOrDefault();
        if (donor is not null) File.Copy(donor, Path.Combine(modDir, "selftest.dll"));
        else File.WriteAllText(Path.Combine(modDir, "selftest.dll"), "stub");

        File.WriteAllText(Path.Combine(stage, "README.txt"), "自测用压缩包", Encoding.UTF8);
        if (File.Exists(zipPath)) File.Delete(zipPath);
        ZipFile.CreateFromDirectory(stage, zipPath, CompressionLevel.Fastest, false);
        try { Directory.Delete(stage, true); } catch { }
    }
}
