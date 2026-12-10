<div align="center">

# Apple Music Desktop Lyrics

Windows 上的轻量级、零依赖 Apple Music 原生桌面歌词工具

![Windows](https://img.shields.io/badge/Windows-10%20%2F%2011%20(x64)-0078D6?style=flat-square)
![.NET](https://img.shields.io/badge/.NET%20Framework-4.8-512BD4?style=flat-square)
![VSync](https://img.shields.io/badge/Render-120%20%2F%2060%20FPS%20VSync-1F2025?style=flat-square)

</div>

**Apple Music Desktop Lyrics** 是基于原生 WPF 开发的 Windows 桌面歌词浮层，无需安装额外运行库，直接读取 Windows 版 Apple Music 会话与本地逐字缓存，兼顾高精度卡拉 OK 逐字扫光、Bevel 极简苹果风设置中心与极低资源占用的自动待命体验。

> 最新验证构建：`outputs/build-word-priority-cache-20261210-01/`

## 核心特性

- **Apple 原生缓存零延迟词源（Priority 0）**：
  - 只读扫描并按需监听 Apple Music 本地 `INetCache` 歌词缓存（同时支持 `syllable-lyrics*.json` 与 `lyrics*.json`，窗口可见即保持监听，隐藏或退出自动停止），结合曲名 slug、简繁归一化交叉校验与时长防串歌校验，零延迟提取官方歌词；支持重试保留已匹配缓存修订版，并通过 `LyricsRetimer` 将原生时间轴单调重校准到其他候选词源。
  - 完整解析 Apple Music `ttmlLocalizations`：自动应用简体替换翻译（`zh-Hans` `type="replacement"` 直接替换繁体逐字文本与时间，不污染翻译轨）、标准翻译/音译、对唱声部（`ttm:agent`）与背景和声（`x-bg`）。
- **六源并发优选与无感切源**：
  - **逐字绝对优先**：严格按 **逐字（任意源） > 逐行（任意源） > 纯文本** 分层，同层内按 **Apple 原生缓存 > AMLL 逐字库 > 酷狗 KRC > QQ 音乐 QRC > 网易云 YRC > LRCLIB** 排序；即使本地命中逐行原生缓存也会先零等待展示并在后台搜索在线逐字，找到后自动热升级；支持一键「换一版歌词」与按歌曲记忆词源偏好。
- **120 / 60 FPS VSync 丝滑渲染、平滑自动校时与最优时间记忆**：
  - 播放逐字歌词或超长逐行歌词时启用 **`CompositionTarget.Rendering`** VSync 锁帧渲染（默认 `120 帧 · 丝滑`，可切 `60 帧 · 省电`；暂停、隐藏或短逐行歌词自动退订，零空闲占用），彻底消除传统定时器 15.6ms 抖动；同曲换句提供 120 FPS 克制渐显微升过渡（遵循系统减弱动画设置）。
  - 支持双色渐变扫光、矢量描边与阴影、**字词舒展**（平滑三次缓出微放大 ~1.05x + 柔和微升像素对齐）、已唱霓虹辉光，内置 7 套配色方案与 Bevel 16 槽自定义调色盘。
  - **纯逐行超长句按时长单程滚完**：依据当前句有效时长（自动封顶 9s 防间奏龟速）动态计算首尾停留比例，中段 120 FPS 匀速单程滚至句尾稳停衔接下一句，绝不倒滚、暂停即定格、拖进度条即时对齐，副轨保持安静不晃眼。
  - **平滑追赶与最优校时记忆**：单调时钟原生补偿 Windows Apple Music SMTC 1.026s 整数向下取整节拍与固定时延（`apple_cache` / `amll` 默认 `1.2s`，第三方源 `1.5s`）；引入 `SweepTimeSmoother` 对 UIA 自动校时、原生缓存热替换与时钟微纠偏进行 0.5–0.8s 自然变速平滑追赶（绝不生硬跳变或倒抽），并将自动校时最优值独立持久化至 `AutoTimingOffsets`，下次播放开场即对齐并降频为 `1500ms` 低强度复检。
- **横排 / 竖排、单行 / 双行与零卡顿 Pure Mode**：
  - **单行 / 双行 / 紧凑三轨**：单行模式隐藏下一句，开启翻译/音译时仍保留当前句译文；同时开启且可用时自动切入紧凑三轨（原文 + 音译 + 翻译）。
  - **横排增强**：对唱曲目自动左右分列对齐（独唱居中）、`x-bg` 背景和声柔和副行、**零卡顿 GPU Pure Mode 自适应宽度**（透明底板下顶层窗口静止 0 重排、居中黑框 120 FPS GPU 平滑伸缩、两侧空白区原生 `WM_NCHITTEST` 鼠标穿透；切到竖排自动变灰禁用、切回横排恢复用户原选择）、**暂停 5 秒自动淡出**（恢复播放/悬停/快捷键立即淡入）。
  - **竖排单列混排**：严格单列不折行，中日韩全角字符直立排布、连续拉丁词与数字顺时针旋转 90° 纵向排布，多列自右向左排列（主轨最右），支持自上而下竖向逐字扫光与焦点居中平滑滚动。
- **Bevel 苹果风独立设置中心与底部胶囊播放栏**：
  - **底部一体化 Charcoal 胶囊工具栏**：统一矢量 `Path` 图标，提供会话级 SMTC 播放控制（`⏮ 上一曲` / `⏸▶ 播放暂停` / `⏭ 下一曲`，仅作用于 Apple Music 会话，不发全局媒体键）以及设置、锁定、关闭按钮；横排默认位于歌词下方（贴底自动翻上），竖排默认位于歌词左侧（贴左自动翻右），2 行变 3 行或出现背景和声时实时自动下移绝不遮挡歌词。
  - **Bevel 紧凑自适应独立设置窗口**：Paper White 画布 + 无边框无阴影 Cloud Card 分组卡片 + 收缩式五字贴合侧边栏（宽 `620 DIP`、**内容驱动自适应高度**且底留白=右留白 `20 DIP`）+ 统一圆角字体下拉框 + **「细体 / 常规 / 粗体」**三档真实区分字重胶囊；全界面分段选择、导航与开关统一 **120 FPS 轻弹性滑动胶囊**；取消强制置顶，点击外部自动关闭并同步收起歌词黑框（调色盘/本地导入弹窗防误关）。
- **真鼠标穿透锁定与超轻待命守望**：
  - 仅驻留系统托盘（隐藏任务栏与 `Alt+Tab`），锁定后主歌词真正穿透鼠标并在悬停时于外侧浮出可点击解锁胶囊。
  - 可选纯原生待命守望进程 `AppleMusicLyricsWatch.exe`（实测待机 `<20 MiB` 内存、`<0.05% CPU`、0 子进程），随 Apple Music 启动与退出自动启停。

## 快速开始

**系统要求**：Windows 10 / 11 (x64)、Windows 版 Apple Music、系统内置 .NET Framework 4.8（无需安装 .NET SDK 或第三方运行库）。

1. **构建**（在项目根目录 PowerShell 中运行，调用系统自带 `csc.exe`）：
   ```powershell
   powershell -ExecutionPolicy Bypass -File .\scripts\Build.ps1
   ```
2. **启动**：直接双击项目根目录自动同步生成的 **`Start.exe`**（无命令行黑框，若已有旧实例会自动平滑重启至最新构建）。
3. **可选：随 Apple Music 自动待命与开机自启**：
   ```powershell
   # 先只读预览将写入的自启项与撤销命令
   powershell -ExecutionPolicy Bypass -File .\scripts\ManageStandby.ps1 -Action PreviewInstall
   # 确认启用登录自启
   powershell -ExecutionPolicy Bypass -File .\scripts\ManageStandby.ps1 -Action Install
   ```

### 常用快捷键

| 快捷键 | 功能 |
| --- | --- |
| `Ctrl + Alt + L` | 全局显示 / 恢复歌词浮层（并唤醒暂停淡出） |
| `Ctrl + Alt + Shift + L` | 全局锁定 / 解锁鼠标穿透 |
| `Ctrl + +` / `Ctrl + -` | 放大 / 缩小字号（20–60 DIP） |
| `Ctrl + O` | 导入本地歌词（`LRC / YRC / QRC / KRC / TTML / TXT`） |
| `Esc` / `Ctrl + H` | 关闭设置窗口或隐藏歌词浮层 |
| `Ctrl + Q` | 退出程序 |

## 非侵入边界与隐私说明

- **零侵入客户端**：本工具完全独立运行，不修改 Apple Music 安装目录、包清单、注册表或进程内存，不提供也不伪造 Apple Music 客户端内置开关。
- **最小化数据范围**：仅对 Apple Music 本地缓存执行只读读取；在线匹配仅向 AMLL（GitHub 公开库）、酷狗、QQ 音乐、网易云与 [LRCLIB](https://lrclib.net/) 发送歌名、歌手、专辑与时长，绝不上传音频、Apple 账号或登录令牌。
- **跨虚拟桌面限制**：当 Apple Music 窗口位于其他虚拟桌面（DWM `Cloaked`）时，WinUI 3 会隐藏其界面树，暂无法直读原生歌词 UIA 面板；但本地 `INetCache` 缓存词源与在线词源仍可正常工作。

## 详细教程与文档

- **[完整使用教程、设置说明、排错与测试指南](docs/README.md)**
- [产品需求与阶段验收标准](PRODUCT.md)
- [界面视觉规范与架构设计](DESIGN.md)
