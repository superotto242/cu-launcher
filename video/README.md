# 「CUL启动器」产品介绍片

一个 75 秒的产品介绍片，拆成两段（B 站单段时长限制 60 秒以内），用 DrawAI 画布 + Remotion 渲染。
画面里只用启动器真实截图（`docs/ui-*.png`），没有插画、没有 AI 生成的假界面；文案全部是硬字幕，没有旁白。

## 成品

| 文件 | 时长 | 说明 |
| --- | --- | --- |
| `intro-full.mp4` | 1:15 | 整片，直接传 B 站用这个 |
| `intro-part-a.mp4` | 0:38 | 前半段（问题 → 开关 → 安装） |
| `intro-part-b.mp4` | 0:37 | 后半段（在线库 → 下载 → 其余 → 收尾） |
| `intro.srt` | — | 字幕文件（与画面里的硬字幕同一批文案） |

规格：1920×1080 / 30fps / H.264 / AAC 48kHz。平均响度 −17.2 dB，峰值 −1.9 dB。

## 结构

**A 段（38s）**

1. 0–11s　纯字开场：`模组装上了，就关不掉。` → 标题「CUL启动器」落版
2. 11–17s　三张「麻烦」卡砸进来：dll / zip / www
3. 17–27s　蓝图描线 → 橙线扫过变成真实界面 → 勾掉一个模组、行变暗、toast 提示已移到 `plugins_disabled`
4. 27–38s　zip 飞进窗口 → 进度条 → 「已装好，冲突文件已备份」

**B 段（37s）**

1. 0–8s　模组墙高速下滚急刹，停在真实那一行，数字滚到 717
2. 8–18s　搜 `chinese` → 8 个汉化包；右下注解卡演示标题自动翻中文
3. 18–27s　内置浏览器里点 Manual 下载 → 启动器接住，弹安装卡
4. 27–34s　四张界面卡落位：配置 / 档案 / 备份诊断 / 设置
5. 34–37s　片尾定格「CUL启动器 · 一个 exe，拷走就能用」

## 声音

- 背景：`Ambient Space 4` by DylanTheFish（Freesound #442181，**CC0**），−19 dB，循环铺底
- 音效：项目内置 `impact`，在 A 段标题落版（10.5s）和 B 段片尾（72s）各一次

## 怎么改

工程在 DrawAI 画布里，两块画布：

- `D:\SUPEROTTO\deepseek专用工作区\工作区3\intro.drawai`（A 段）
- `D:\SUPEROTTO\deepseek专用工作区\工作区3\intro-b.drawai`（B 段）

改文案/动效改各自的 `scene-*.tsx`（`theme.ts` 是配色，`ui-kit.tsx` 是字幕条与截图卡，两份**要同步改**），然后：

```
motion_preview   nodeId=n1 frames=[帧号...]     # 先看定帧
motion_render    action=start nodeId=n1        # 整片重渲
motion_render    action=apply nodeId=n1        # 回填画布
```

改了任意一段都要重新拼一次整片（两段编码参数一致，重编码拼接）：

```
ffmpeg -i intro-part-a.mp4 -i intro-part-b.mp4 \
  -filter_complex "[0:v][0:a][1:v][1:a]concat=n=2:v=1:a=1[v][a]" \
  -map "[v]" -map "[a]" -c:v libx264 -crf 16 -c:a aac -b:a 192k intro-full.mp4
```

## 上传建议

- B 站传 `intro-full.mp4` 即可；如果要做「上/下集」或分 P，用 `intro-part-a.mp4` + `intro-part-b.mp4`
- 封面建议用 `docs\ui-3-模组仓库.png`（在线库列表 + 中文翻译）或片尾定格帧
- 简介里放下载链接；赞助入口不用放，启动器里已有「支持这个项目」页
