# 把「模组启动器」发到 GitHub（中文对照版）

> 这份文档是给你自己看的操作手册。GitHub 界面是英文的，所以每个要点的按钮我都标了
> **英文 → 中文**，照着点就行。

---

## 0. 先搞清楚两件事

| 东西 | 放哪 | 为什么 |
| --- | --- | --- |
| 源代码（`src/`、`docs/`、`README.md`…） | **仓库（Repository）** | 别人能看到、能提 issue、能自己编译 |
| 编译好的 `未知伤亡启动器 v1.1.2 (Win x64 免安装).zip` | **发行版（Release）** | 70 MB 的 exe 塞进代码历史会把仓库撑大，GitHub 也不建议这样做 |

仓库已经在本地建好了（`.git` 已存在，第一次提交是 `feat: 未知伤亡「模组启动器」v1.1.2`），
**还差一步：在 GitHub 上建个空仓库，然后推上去。**

---

## 1. 注册 / 登录 GitHub

https://github.com → 右上角 **Sign up**（注册）或 **Sign in**（登录）。

没有账号就注册：邮箱 → 密码 → 用户名 → 验证邮箱。用户名会出现在网址里，
建议用英文小写，例如 `wobuaichixihongshi`。

---

## 2. 建一个空仓库

右上角 **+** → **New repository**（新建仓库）

| 字段 | 填什么 |
| --- | --- |
| **Repository name**（仓库名） | `cu-launcher`（或者 `unknown-casualties-launcher`） |
| **Description**（描述，可留空） | `《未知伤亡》的图形化模组管理 / 启动器` |
| **Public / Private**（公开 / 私有） | 选 **Public**（公开）。私有仓库别人看不到，也没法下载 Release |
| ✅ **Add a README file**（添加 README） | **不要勾！** 勾了会和本地文件打架，多一步合并 |
| ✅ Add .gitignore / license | 都不用勾，本地已经有了 |

点 **Create repository**（创建仓库）。

建好后页面中间会有一段地址，形如：

```
https://github.com/你的用户名/cu-launcher.git
```

**复制它**，下一步要用。

---

## 3. 把本地代码推上去

在 `D:\SUPEROTTO\未知伤亡启动器相关` 里执行（把地址换成你自己的）：

```powershell
cd "D:\SUPEROTTO\未知伤亡启动器相关"
git remote add origin https://github.com/你的用户名/cu-launcher.git
git branch -M main
git push -u origin main
```

第一次 push 会弹一个窗口：

| 弹窗里的英文 | 中文意思 | 怎么做 |
| --- | --- | --- |
| **Sign in to GitHub** | 登录 GitHub | 点它 |
| **Sign in with your browser** | 用浏览器登录 | 点它，浏览器会打开授权页 |
| **Authorize Git Credential Manager** | 授权给 Git | 点绿色按钮 **Authorize**（授权） |

授权完窗口自己关掉，命令行开始上传（24 MB 左右，一两分钟）。看到
`branch 'main' set up to track 'origin/main'` 就是成功了，刷新 GitHub 页面能看到文件。

> 以后改了代码，只要三条命令：
> `git add -A` → `git commit -m "改了什么"` → `git push`

---

## 4. 发一个 Release（让人直接下载 exe）

仓库页面右侧栏 → **Releases**（发行版）→ **Create a new release**（创建发行版）

| 字段 | 填什么 |
| --- | --- |
| **Choose a tag**（选择标签） | 输入 `v1.1.2` → 点 **Create new tag**（创建标签） |
| **Release title**（标题） | `模组启动器 v1.1.2` |
| **Describe this release**（说明） | 贴下面的模板 |
| **Attach binaries**（附件） | 把 `D:\SUPEROTTO\未知伤亡启动器 v1.1.2 (Win x64 免安装).zip` 拖进虚线框 |

说明模板（直接复制）：

```markdown
Windows x64 免安装版：解压后双击「未知伤亡启动器.exe」，不需要装 .NET。

- 图形化开关模组，勾一下就从 plugins 移到 plugins_disabled
- 拖入 zip 安装，冲突文件自动备份，语言包自动进 CasualtiesUnknown_Data\Lang
- 在线模组库：Nexus 717 个模组，按下载量/点赞/更新时间排序，支持时间窗、搜索、中文翻译
- 内置浏览器点下载，启动器自动接住并提示安装
- 配置表单、模组档案、备份还原、日志诊断、系统托盘

需要 Windows 10 1809+ / 11（仅 x64）；内置浏览器需要 WebView2 Runtime（Win11 自带）。
```

点 **Publish release**（发布）。发布后的下载地址形如
`https://github.com/你的用户名/cu-launcher/releases/latest`，可以贴到 B 站简介里。

---

## 5. 顺手做的三件事（可选但推荐）

1. **仓库介绍 + 话题标签**：仓库首页右上角 **⚙ Settings**（设置）旁的 **About**
   （关于）→ 铅笔图标 → 填 Description，Topics 填
   `casualties-unknown` `bepinex` `mod-manager` `wpf` `dotnet`。
2. **关掉不需要的功能**：Settings → 左侧 **General**（常规）往下拉，可以关掉
   **Wikis**、**Discussions**，让页面干净。
3. **Issues 模板**：Settings → **Features** 勾上 **Issues**，别人报 bug 就有地方去。

---

## 6. 常见问题

**Q：push 报 `remote: Support for password authentication was removed`**
GitHub 早就不让用密码推代码了，用第 3 步的浏览器授权（Git Credential Manager），
或者去 Settings → Developer settings → Personal access tokens 生成一个 token 当密码用。

**Q：push 报 `Updates were rejected`**
建仓库时勾了 Add a README。执行 `git pull --rebase origin main` 再 `git push`。

**Q：想改提交里显示的名字**
`git config --global user.name "你的名字"` 和 `git config --global user.email "你的邮箱"`，
之后的新提交就用新名字（旧提交不会变）。

**Q：想换开源协议**
现在用的是 MIT（`LICENSE` 文件）。想改成 AGPL-3.0 或「保留所有权利」，直接替换这个文件，
再在 README 底部同步一句就行。

**Q：以后发新版本怎么做**
改完代码 → `git push` → Releases 里 **Draft a new release** → tag 填 `v1.1.3` → 传新的 zip。
