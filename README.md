# Souvenir

一个用 **WinUI 3 / Windows App SDK** 写的极简音乐播放器：一张专辑封面、一列会滚动的歌词、四个按钮。

![Souvenir](shots/final.png)

![Souvenir](shots/final2.png)

窗口缩到 720×560 时的紧凑布局：

![紧凑布局](shots/final_compact.png)

播放列表：

![播放列表](shots/playlist.png)

## 功能

- **封面即背景**：取内嵌封面的低分辨率副本铺满窗口做柔和底图，前景再放一张清晰的方形封面
- **滚动歌词**：解析 LRC 时间轴，当前行加粗高亮，播放时自动滚动到视线中部
- **播放控制**：播放 / 暂停、上一曲、下一曲、顺序播放、随机播放
- **播放列表**：右侧滑出列表，显示曲号、标题、艺术家；点击切歌，当前曲目高亮并自动滚到可见位置
- **专注片段导出**：在播放列表抽屉的「片段」页签里选段、预览并生成 1920×1080 MP4
- **进度跳转**：点击或拖动进度条定位，鼠标松开后生效
- **打开方式**：右上角选择文件夹（内置目录浏览器，当前目录可直接确认）、把文件夹/文件拖进窗口，或启动时带路径参数
- **元数据**：自动读取内嵌封面与歌词；没有内嵌歌词时回退到同名 `.lrc` 文件
- **自适应布局**：封面、字号、边距、按钮尺寸随窗口大小重算，最小 600×400 DIP

## 自适应布局

打开时窗口按 1180×730 DIP 居中显示，之后随用户拖拽实时重排（[ApplyLayout](MainWindow.xaml.cs)）。三档：

| 档位 | 触发条件 | 变化 |
| --- | --- | --- |
| 宽屏 | 宽 ≥ 1020 且 高 ≥ 620 DIP | 60 DIP 边距、封面最大 340、标题 24、歌词 20 |
| 标准 | 其余尺寸 | 44 DIP 边距、封面按高度收缩到 150–300、标题 21、歌词 18.5 |
| 紧凑 | 宽 < 760 或 高 < 500 DIP | 24 DIP 边距、隐藏「正在播放」和专辑名、标题 18、歌词 17、按钮缩小 |

几个关键处理：

- 封面边长由可用高度反推（`高度 − 标题栏 − 控制条 − 文字块`），再受宽度 34% 与上下限约束，不会把歌词挤出屏幕
- 窗口尺寸按 `GetDpiForWindow / 96` 换算，高 DPI 下不会出现内容被压扁
- 宽度超过 1360 DIP 时左右边距自动增大，把内容块居中，避免在带鱼屏上全部挤在左边
- 最小尺寸通过 `OverlappedPresenter.PreferredMinimumWidth/PreferredMinimumHeight` 限制在 600×400 DIP
- 窄窗口下「打开文件夹」按钮自动收成纯图标

## 快捷键

| 按键 | 行为 |
| --- | --- |
| `空格` | 播放 / 暂停 |
| `←` / `→` | 快退 / 快进 5 秒 |
| `Ctrl + ←` / `Ctrl + →` | 上一曲 / 下一曲 |
| `Ctrl + O` | 打开音乐文件夹 |
| `Ctrl + L` | 打开 / 关闭播放列表 |
| `Esc` | 关闭播放列表 |

播放列表在宽窗口下是右侧 320–380 DIP 的抽屉，窄于 760 DIP 时铺满内容区；列表跟随播放进度高亮当前曲目，打开时会把当前曲目滚到顶部。

## 选择文件夹

系统自带的文件夹对话框在未选中任何条目时，确认按钮是禁用的，无法直接确认当前目录。这里换成了应用内的目录浏览器：↑ 上一级、双击进入子目录、`选择此文件夹` 始终可点，用来确认当前所在目录；下次打开会停在上次用过的目录。

![选择文件夹](shots/picker.png)

## 导出专注片段

播放列表抽屉的顶部有两个页签：`播放列表` 和 `片段`。切到 `片段`，就给当前歌曲选一段：

![片段页签](shots/clip_tab.png)

- 缩略图预览导出的样子（封面卡片 + 歌词 + 当前高亮行），改起始时间会立刻刷新
- 两个滑杆选开始 / 结束，片段长度限制在 3 秒到 5 分钟
- `预览` 从片段起点播放到终点，先听一遍效果，到点自动停
- `生成视频` 输出 1920×1080 MP4，进度直接显示在面板里，完成后可直接打开所在文件夹
- 输出包含该段原曲音频；歌词按 LRC 时间轴逐行推进，行间有 0.5 秒滚动过渡，过渡按 30fps 逐帧生成
- 文件保存到 `%USERPROFILE%\Videos\Souvenir`

渲染方式：每一帧用 GDI+ 画成 1920×1080 PNG，再交给 Windows `MediaComposition` 把图片序列和裁剪后的音频合成 MP4，不依赖 ffmpeg。

![片段画面](shots/clip.png)

## 支持的格式与标签

| 容器 | 标签体系 | 封面 | 歌词 |
| --- | --- | --- | --- |
| MP3 | ID3v2.2 / 2.3 / 2.4（ID3v1 兜底） | `APIC` | `USLT` |
| FLAC | Vorbis Comment + 原生 PICTURE 块 | `PICTURE` / `METADATA_BLOCK_PICTURE` | `LYRICS` / `UNSYNCEDLYRICS` |
| M4A / MP4 / AAC | iTunes `ilst` | `covr` | `©lyr` |
| WAV | `id3 ` chunk / `LIST-INFO` | ID3 `APIC` | ID3 `USLT` |
| 任意格式 | 外挂 `.lrc` | — | 同名歌词文件 |

文本标签按 UTF-16 / UTF-8 / ISO-8859-1 解码，遇到高位字节时按 GBK 兜底，兼容国内常见的 MP3 标签写法。

## 运行

环境：`.NET 8 SDK`（Windows App SDK 以 self-contained 方式随程序输出，无需单独安装运行时）。

```powershell
# 构建并启动
.\run.ps1 -Release

# 构建并直接打开某个目录
.\run.ps1 -Release -Path "D:\Music"
```

手动构建：

```powershell
dotnet build -c Release -p:Platform=x64
.\bin\x64\Release\net8.0-windows10.0.19041.0\win-x64\Souvenir.exe "D:\Music"
```

## 项目结构

```
Souvenir/
├─ App.xaml, App.xaml.cs          应用入口、全局样式（按钮模板）
├─ MainWindow.xaml                界面布局
├─ MainWindow.xaml.cs             播放、队列、歌词滚动、窗口行为
├─ ClipExporter.cs                片段逐帧绘制 + MediaComposition 合成 MP4
├─ ExportClipDialog.cs            片段起止时间选择
├─ FolderPickerDialog.cs          应用内目录浏览器
├─ DialogTheme.cs                 对话框统一配色
├─ Models/Track.cs                曲目模型
├─ Services/TagReader.cs          MP3 / FLAC / M4A / WAV 标签读取
├─ Services/LrcParser.cs          LRC 解析（多时间戳、offset、纯文本）
├─ demo/                          三首 52 秒演示音频（含封面与内嵌歌词）
├─ tests/                         标签解析测试与控制台测试程序
├─ tools/make_demo.py             演示素材生成脚本
├─ tools/capture.ps1              窗口截图辅助脚本
└─ shots/                         界面截图
```

## 演示素材

`demo/` 里是三首 52 秒的合成 WAV（`夜航`、`雨停之后`、`慢速列车`），由 `tools/make_demo.py` 生成，封面和 LRC 歌词都内嵌在文件里，用于验证整条链路。不需要时直接删除该目录即可。

重新生成：

```powershell
python tools/make_demo.py
```

## 测试

```powershell
python tests/make_fixtures.py
dotnet run --project tests/TagReaderTests -- tests/fixtures
```

会生成带标签的 MP3 / FLAC / M4A 测试文件，校验标题、艺术家、专辑、封面和歌词的解析结果，以及 LRC 的时间轴逻辑。

## 已知限制

- OGG / Opus / WMA / APE 的标签暂未解析（播放器本身仍能播放，只是没有封面和歌词）
- 同步歌词只认 LRC 时间轴，不支持 ID3 `SYLT`
- 没有播放列表管理界面（整个文件夹顺序即列表）、没有音量控制、没有单曲循环
- 大目录首次扫描时会在后台线程解析标签，期间界面只显示提示文字，没有进度条
- 跨越「标准 / 紧凑」临界点（760×500 DIP）时封面尺寸会跳变一次，不是连续动画
- 歌词视口上下边缘会裁切半行文字，暂未做渐变遮罩
