# CUL启动器

《Casualties: Unknown》的桌面模组管理器（C# / WPF / .NET 8），单文件免安装（数据在 `%LOCALAPPDATA%\CUL启动器\data`），图标是游戏主角 Expie。

> **下载**：[最新版 v1.3.0 · Windows x64 免安装](https://github.com/superotto242/cu-launcher/releases/latest) —— 解压双击即可，不需要装 .NET。

![界面](docs/ui-3-模组仓库.png)

## 直接用

```
dist\CUL启动器.exe            普通版（需要 .NET 8 Desktop Runtime，约 2 MB）
dist-portable\CUL启动器.exe   免安装单文件版（自包含，71.6 MB，不需要装 .NET）
```

首次启动会自动从 Steam 库找到游戏本体。游戏还没装 BepInEx 的话，在「概览」点 **安装 BepInEx 框架**（自动下载 5.4.23.5 并解压到游戏目录），然后就能装模组了。

详细用法见 **[docs\使用说明.md](docs/使用说明.md)**。

## 能做什么

- **开关模组**：勾选即用。实现方式是把模组在 `BepInEx\plugins` ↔ `BepInEx\plugins_disabled` 之间移动（游戏本身没有"禁用"概念，plugins 下所有 dll 都会被加载）。
- **装模组**：拖拽 zip/7z/rar/dll/文件夹进窗口，自动剥外层目录、识别 GUID/版本/依赖、覆盖前自动备份、把包里的 cfg 复制进 `config`（不覆盖已有配置）。
- **卸载**：移到 `data\trash`（可还原），同 GUID 的 cfg 一起移走。
- **检查更新**：按记录的来源查 Nexus 模组详情或 GitHub `releases/latest`，30 分钟缓存。
- **在线找模组**（v1.1 重写，v1.2 补细节）：走 Nexus 的 **GraphQL 接口**，直接支持
  - 排序：下载最多 / 点赞最多 / 最近更新 / 最新发布 / 名称 A-Z；
  - 时间窗：全部 / 最近 7 天 / 30 天 / 6 个月（"7 天下载热门"就是这个组合）；
  - 关键词搜索（分词索引，标题优先，再兜一遍简介）、**按作者筛选**、翻页、滚到底自动续页；
  - **一键中文翻译**（模组名 + 简介，Google 优先 / MyMemory 兜底，结果落盘缓存）；
  - NSFW 默认隐藏、封面缩略图（磁盘缓存）、右侧详情面板。
  - **已安装标记**：`● 已安装` / `● 已安装 · → v1.5`（有新版）/ `○ 可能已安装`（仅名字相符，只提示）。从内置浏览器下载安装会自动记来源，早先手动装的可右键「手动关联到 Nexus 模组…」。
  - **收藏夹**：☆ 一键收藏（空格键也行），`data\favorites.json` 全局保存；「只看收藏（N）」过滤 + 「检查收藏更新」批量体检 + 导出/导入。
  - 还有：只看可更新、紧凑/舒适行高、搜索历史、右键菜单、`Ctrl+F`/`Esc`/`Enter`/`空格` 快捷键、安装队列（连下几个包串行装）。
- **AI 工具与诊断**（v1.3.0，测试）：填 DeepSeek / OpenAI / 本地兼容接口的 Key，启动游戏时盯窗口判卡死，把日志与模组清单交给模型给出可回滚的修复动作（禁用/启用/回滚最近安装/打开网页），每条执行前确认；内置 token 用量与费用估算。
- **模组绑定 N 网**（v1.3.0）：本地装的模组点「查找 N 网条目」，在应用内搜候选（按名字/GUID/作者打分）或手动填 mod id，绑定后更新检测与收藏夹都能用。
- **依赖检查**（v1.2.3）：扫 BepInDependency，列出缺少 / 被禁用 / 版本过低，能启用的直接启用，其余去 Nexus 搜并尝试直链下载，拿不到就打开模组页接力；每行还有「N 网页面」按钮。
- **GitHub 仓库**：查最新 Release、按资产下载并安装、加入监听。
- **内置 WebView2 浏览器**：Nexus / GitHub / 3DM 都能开；网页里发起的下载自动落到 `data\downloads` 并提示安装——因为 Nexus 的文件下载必须在网页上点。
- **改配置**：把 `BepInEx\config\*.cfg` 解析成表单，保存时只改 `Key = Value` 行，注释/顺序/编码原样保留。
- **档案（Profile）**：保存"哪批模组启用"的清单，一键切换。
- **备份还原**：手动 + 启动前/覆盖前/框架变更前自动备份；还原前再兜一次底。
- **日志诊断**：解析 `LogOutput.log`，认 `plugins to load` 与实际加载数不符、依赖缺失、Harmony `Could not find type named`（游戏更新后最常见的失配），给出中文结论。
- **框架管理**：安装/修复 BepInEx、切 doorstop 开关、卸载框架。
- **系统托盘**：最小化缩到托盘，托盘左键回来、右键菜单能启动游戏 / 批量启停模组 / 打开 plugins 目录 / 退出。

## 目录

```
src\
  CULauncher.Core\        逻辑库（扫描/安装/配置/备份/日志/Nexus GraphQL/GitHub/更新检测/翻译）
  CULauncher\             WPF 界面（7 个页面 + 托盘 + 图标资源）
  CULauncher.SelfTest\    控制台自测（含 --online 真实下载 BepInEx 并安装）
  CULauncher.sln
dist\                     发布产物 A：框架依赖（需要 .NET 8 Desktop Runtime）
dist-portable\            发布产物 B：自包含单文件
docs\
  使用说明.md
  ui-*.png                界面截图
方案.md                   最初的可行性调研与方案
```

## 自己构建

```powershell
$dotnet = "D:\SUPEROTTO\tool\dotnet-sdk8\dotnet.exe"   # 或系统里任意 .NET 8 SDK
& $dotnet build src\CULauncher.sln -c Release

# A：框架依赖
& $dotnet publish src\CULauncher\CULauncher.csproj -c Release -r win-x64 --self-contained false -o dist

# B：自包含单文件
& $dotnet publish src\CULauncher\CULauncher.csproj -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true -o dist-portable
```

## 自测

```powershell
# 基础用例：用 Demo 安装的 BepInEx 复制成临时 fixture，不碰真实游戏
& "src\CULauncher.SelfTest\bin\Release\net8.0\CULauncher.SelfTest.exe"

# 加上真实下载 BepInEx 并安装到空白游戏目录的用例
& "src\CULauncher.SelfTest\bin\Release\net8.0\CULauncher.SelfTest.exe" --online
```

覆盖：Steam 探测、实例校验、BepInEx 探测/下载/安装、模组扫描（BepInPlugin GUID/版本/依赖）、**插件识别健壮性（特性读不出来时按 BepInEx/Harmony 引用兜底，仍能安装）**、启用禁用双向移动、cfg 解析与保存（注释不丢）、备份→删文件→还原、压缩包安装、日志分析、真实本体只读探测。最近一次 `--online`：**46 通过 / 0 失败**。

另有两个命令行入口，排障时很有用：

```powershell
# 看一个 dll 到底是不是插件（读不到特性会把每个类型的特性名与失败原因打出来）
& "...\CULauncher.SelfTest.exe" --inspect "path\to\Mod.dll"

# 不打开 GUI，直接把一个 zip/dll/文件夹装进本体（默认 D:\steam\...\Casualties Unknown）
& "...\CULauncher.SelfTest.exe" --install "path\to\mod.zip" --datadir "dist\data"
```

## 插件识别的两道保险

`ModScanner.TryReadPlugin` 过去只有一个大 try/catch：Cecil 枚举特性时只要有一个特性读不动（典型是 `[HarmonyPatch(typeof(游戏类型))]`，而模组包里没有 `Assembly-CSharp`/`UnityEngine`），整个 dll 就会被判成"不是插件"，用户看到的是「安装包里没有找到 BepInEx 插件」。现在：

1. 类型、特性、特性名、构造参数**分别**容错读取，一个读不出来不影响其它；
2. 读不到 `BepInPlugin` 时，再用 `LooksLikePlugin` 兜底——引用了 `BepInEx`/`0Harmony`/`HarmonyX`、继承 `BaseUnityPlugin`、或标了 `HarmonyPatch` 就算插件（GUID 未知，列表里会提示"更新检测受限"）；
3. 安装器的 `FindPluginDlls` 同样是两段式：先严格按 GUID 找，一个都没有再按上面兜底找。

回归用例用 Cecil 现场造了两个 dll 锁住这条逻辑（一个"有读不出的特性但 GUID 可读"，一个"没有 BepInPlugin 只引用 BepInEx"）。

## 非插件的包也会装对地方

Nexus 上有两类文件根本不是 BepInEx 插件，安装器认出来后直接落到正确位置，不再报「没有找到插件」：

- **游戏语言包**：根对象同时含 `name` 和 `description` 的 `*.json` → 复制进 `CasualtiesUnknown_Data\Lang\`（覆盖前备份到 `data\backups\auto\<时间戳>_Lang`）。用 `StreamReader` 读文本再解析，因为 `JsonDocument.Parse(byte[])` 遇到 UTF-8 BOM 会直接抛——这些汉化 json 大多带 BOM。
- **补充包**：包里没有 dll、但顶层目录名与 `plugins\<同名目录>` 一致 → 按相对路径合并进去（备份到 `..._merge`），适合"主模组 + 翻译/资源补充"的分发方式。

两者都不写进模组列表（不受 BepInEx 管理），只在安装结果里报告路径。回归用例同样覆盖（合成语言包 json 与合并包各一条）。

## 内置浏览器首次点击直达

`RepositoryView` 过去在 `EnsureWebAsync()` 里判断"初始化已开始就直接返回"，于是 `NavigateTo` 拿到的导航请求被丢进首页兜底，用户要再点一次才生效。现在改成单一 `_webInitTask` + `_pendingUrl`：初始化期间点"在内置浏览器打开"，地址先排队，`InitWebAsync` 收尾时优先导航排队地址，没有排队才回游戏首页。

## 已知限制

- **Nexus 下载必须登录后在网页上点**（官方规矩），启动器只能接管浏览器已经发起的下载，所以主流程是「选中模组 → 在内置浏览器打开 → 点 Files → 下载 → 自动提示安装」。
- **Nexus 的 GraphQL 一次最多取 80 条**，所以列表是分页的（默认一页 26 条）。
- **Nexus 网页的排序/筛选是纯前端 JS**，拼 URL 参数无效；排序、时间窗、搜索因此都走接口层实现。
- **3DM / QQ 群/频道没有可用接口**：3DM 页面是 JS 渲染且挡脚本请求，QQ 群没有网页接口。用内置浏览器手动下载即可。
- **框架依赖版**需要目标机装 .NET 8 Desktop Runtime（本机已有 8.0.8）；免 .NET 的用 `dist-portable`。
- 内置浏览器需要 WebView2 Runtime（Win10/11 一般自带）。
- 只对 **Windows x64** 有效（BepInEx 5 x64 + WPF）。
