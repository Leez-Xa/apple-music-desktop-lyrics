# 桌面歌词逐字扫光、霓虹/马卡龙混合配色与三源最优切换需求及架构规划

- **文档状态**：已与用户对齐核心需求（待开发执行）
- **生成日期**：2026-11-28
- **目标读者**：负责本阶段开发实现的主 Agent 及子代理（Subagents）
- **工作区约束**：严格遵守根目录 [AGENTS.md](../AGENTS.md)、[PRODUCT.md](../PRODUCT.md) 与 [DESIGN.md](../DESIGN.md) 规则，所有源码、脚本、测试与构建产物均须留在 `D:\ASUS\Documents\AM` 内。

---

## 一、 背景与现状基线（开发前必读）

当前项目已完成独立透明桌面浮层、鼠标穿透锁定、T4 原生静默待命、Stage 2 动态 2/3 轨翻译/音译及 Apple Music 原生 UIA 融合、16 格持久化自研 WPF 调色盘，以及用户最新完成的以下现场改动（**开发时必须完整保留，严禁回滚或破坏**）：

1. **歌词主窗口四边动态自由缩放（非固定尺寸）**（[src/LyricsLayout.cs](../src/LyricsLayout.cs)、[src/LyricsWindow.cs](../src/LyricsWindow.cs)）：
   - 主轨字号范围为 `20–60 DIP`（默认 `30 DIP`），辅轨下限 `14 DIP`；
   - 拖动左/右边缘（`Cursors.SizeWE`）仅调整窗口宽度（`420–1400 DIP`），不改变字号；
   - 拖动上/下边缘（`Cursors.SizeNS`）按比例无级缩放 `FontSize`（精度 `0.1 DIP`），由 `SizeToContent.Height` 自动伸缩窗口垂直高度（双轨 `64–260 DIP`，紧凑三轨最高 `340 DIP`）并锁定对侧边缘（拖上边锚定底边、拖下边锚定顶边）、保持宽度不变；四边拉伸期间均保持半透明黑框可见、隐藏工具栏。
2. **设置面板外部居中弹出、高度自适应且不遮挡歌词**（[src/LyricsSettingsPanel.cs](../src/LyricsSettingsPanel.cs)、[src/LyricsOverlayChrome.cs](../src/LyricsOverlayChrome.cs)）：
   - 打开设置面板期间**继续保持歌词半透明黑框与悬浮工具栏按钮（`⚙ / 🔒 / ×`）可见**（再次点击 `⚙` 关闭设置）；
   - 设置面板通过 `PlacementMode.Custom` (`PlacePopup` / `LyricsSettingsPopupPlacement`) 默认在歌词框正下方居中弹出（留 `8 DIP` 间距并自动计算 `ToolbarSurface` 同侧工具栏避让高度），下方工作区空间不足时根据弹窗实际渲染高度 `popupSize.Height` 自动翻转至歌词框正上方，且在歌词框通过边缘拖拽或滑块改变高度/位置（`SizeChanged` / `LocationChanged`）时实时调用 `RepositionPopup()` 动态重定位；
   - 本阶段新增配色预设、4 色项与动效/帧率控件后，设置面板**取消原有的 `Height = 472` 固定死尺寸限制，改为垂直高度随内容自适应（Auto-Height，保持零 `ScrollViewer`、零裁切）**。
3. **相对校时、Top 3 去重版本切换与无黑框 `Start.exe`**（[src/LrclibLyrics.cs](../src/LrclibLyrics.cs)、[src/StartLauncher.cs](../src/StartLauncher.cs)）：
   - 内部保留默认提前 `1.5 秒` 补偿，UI 统一展示相对偏移 `默认（0.0 秒）`，步进 `±0.1 秒` / `±0.5 秒`，范围 `±15.0 秒`，已移除键盘校时快捷键；
   - `Start.cmd` 已移除，统一由根目录无控制台黑框的原生 `Start.exe` 启动最新构建并续接后台待命守望。

### 本阶段升级目标
在完全兼容上述现场改动与轻量约束（Windows 自带 `.NET Framework 4.x csc.exe` 编译、零外部 NuGet 依赖、待命资源达标）的前提下，将歌词渲染与词源体系从“单一颜色逐行显示 + 单一 LRCLIB 词源”升级为**“QQ 音乐 / 网易云级逐字卡拉 OK 渐进扫光 + 霓虹/马卡龙/混合渐变配色体系 + 三大词源（QQ 音乐 / 网易云 / LRCLIB）各取 1 最优版切换”**。

---

## 二、 核心产品需求规格（Product Requirements）

### R1. 逐字扫光与霓虹 / 马卡龙 / 混合渐变配色体系

1. **已唱扫光区 vs 未唱底色区**：
   - 当第一轨（当前句原文）拥有逐字时间戳（Word/Syllable Timestamps）时，按当前播放进度将文字水平划分为左侧**「已唱/正在唱高亮区」**与右侧**「未唱底色区」**。
   - **扫光边缘柔化（Feathering）**：已唱与未唱交界处不得使用生硬的垂直一刀切，须提供随当前字号（`20–60 DIP`）按比例自适应的水平柔和渐变过渡带：
     $$\text{FeatherWidth} = \operatorname{clamp}(\text{FontSize} \times 0.22,\ 4.5,\ 14.0)\text{ DIP}$$
2. **打破“单一填充色 + 单一描边色”限制，支持混合渐变与风格化配色**：
   - **已唱高亮区支持双色水平混合渐变**：由 `HighlightStartHex`（已唱主色/渐变起点）与 `HighlightEndHex`（已唱副色/渐变终点）构成整行水平线性渐变画刷。当两色相同时表现为纯色高亮；当两色不同时表现为霓虹/马卡龙跨色系流动混合渐变。
   - **未唱底色区**：使用 `ForegroundHex`（未唱底色），确保在亮色或暗色桌面壁纸上与已唱高亮区形成鲜明、舒适的对比。
   - **矢量描边与阴影**：继续使用 `StrokeHex` 单几何矢量圆角描边与投影保证复杂桌面背景下的可读性。
3. **内置预设配色方案 + 自定义配色**：
   - 在「设置 → 显示」中提供 **「配色方案」(`ColorPresetName`)** 下拉选择，内置以下推荐方案及「自定义」模式：

| 方案名称 (`ColorPresetName`) | 风格分类 | 已唱主色 (`HighlightStartHex`) | 已唱渐变副色 (`HighlightEndHex`) | 未唱底色 (`ForegroundHex`) | 描边颜色 (`StrokeHex`) | 视觉特征描述 |
| :--- | :--- | :--- | :--- | :--- | :--- | :--- |
| **`霓虹流光`（默认）** | 霓虹混合 | `#FF2A85`（赛博洋红） | `#00F0FF`（电光青蓝） | `#F4F8FF`（冰晶白） | `#140B24`（深紫黑） | 高对比霓虹粉青水平渐变，科技感鲜明 |
| **`霓虹晚霞`** | 霓虹混合 | `#FF4D6D`（霓虹珊瑚） | `#FFB703`（流光暖金） | `#FFF5F7`（柔粉白） | `#1C0E18`（暗夜酒红） | 落日霓虹红金渐变，温暖醒目 |
| **`马卡龙甜心`** | 马卡龙混合 | `#FF8FAB`（樱桃粉） | `#72EFDD`（薄荷青） | `#FFFDF9`（奶油白） | `#281C2D`（可可紫棕） | 柔和马卡龙粉绿撞色，清新通透 |
| **`马卡龙星云`** | 马卡龙混合 | `#C77DFF`（香芋紫） | `#80FFDB`（冰川薄荷） | `#F8F7FF`（云朵白） | `#191825`（深靛蓝） | 梦幻香芋紫至浅薄荷柔和过渡 |
| **`极光青绿`** | 经典流媒体 | `#2ECC71`（极光翠绿） | `#5CE1E6`（清透湖蓝） | `#FFF7FA`（纯净白） | `#0E1714`（墨绿黑） | 贴近 QQ 音乐桌面歌词经典青绿质感 |
| **`流金珊瑚`** | 经典流媒体 | `#FF4E50`（珊瑚亮红） | `#F9D423`（明快亮金） | `#FFF7FA`（纯净白） | `#170F0F`（深炭黑） | 贴近网易云音乐暖调流金高亮质感 |
| **`经典纯白`** | 极简纯色 | `#FFF7FA`（纯白） | `#FFF7FA`（纯白） | `#B8BAC4`（柔和银灰） | `#0F0F12`（炭黑） | 克制单色：已唱纯白亮起、未唱银灰 |
| **`自定义`** | 用户自定义 | 用户自选 | 用户自选 | 用户自选 | 用户自选 | 自由搭配任意单色或双色混合渐变 |

   - **预设与自定义联动规则**：
     - 选择任一内置预设时，自动将该预设对应的 4 个颜色填入 `HighlightStartHex`、`HighlightEndHex`、`ForegroundHex`、`StrokeHex` 并立即在歌词浮层生效（因设置面板不遮挡歌词，用户可实时看到配色变化）。
     - 当用户手动修改任一颜色的 HEX 输入框或通过「选色」弹窗（复用 16 格持久化 `LyricsColorPickerDialog`）更改颜色，且颜色组合不再匹配当前预设时，`配色方案` 自动切换为 **`自定义`**。
4. **三种逐字扫光动效风格 + `30 / 60 FPS` 可选动效帧率**：
   - **默认启用方案 A（纯净柔边水平渐变扫光）**：字形基线与大小保持稳定不跳动，已唱区双色水平渐变 + 扫光交界处 `FeatherWidth` 柔和过渡，句内气口自然停顿。
   - 在「设置 → 显示」中提供两个可选动效勾选开关（默认均关闭，用户可按需开启并持久化至 `work/state/settings.json`）：
     - **`逐字微上浮`（`WordFloatEnabled`）**：参考 `amll-dev/applemusic-like-lyrics` 风格，当前正在唱的字词随发音进度平滑上浮（峰值 $-\operatorname{clamp}(\text{FontSize} \times 0.09,\ 1.8,\ 4.2)\text{ DIP}$）并柔和回落；
     - **`已唱霓虹辉光`（`WordGlowEnabled`）**：在已唱高亮遮罩区内叠加一层与高亮主色/渐变同色系的柔和外发光（Glow 辉光层），增强霓虹/马卡龙配色的氛围感。
   - **提供 `30 FPS / 60 FPS` 动效帧率切换（`AnimationFps`）**：
     - 在「设置 → 显示」中提供 `动效帧率` 选项（支持 **`60 帧 (60 FPS)`** 默认丝滑模式与 **`30 帧 (30 FPS)`** 低功耗模式切换，持久化至 `work/state/settings.json`）。

---

### R2. 超长句卡拉 OK 焦点跟随滚动（Active-Word Center Tracking）

1. **有逐字时间轴的超长句（`Mode == Marquee && HasWordTiming`）**：
   - 废除固定周期往返跑马灯（避免唱到句尾时跑马灯反向滚回句首导致看不到正在唱的字）。
   - 改为**根据当前扫光焦点水平坐标 $X_{\text{progress}}$ 实时计算水平位移 $\text{ShiftX}$**：
     - 设可用视口宽度为 $W$，整行文字总渲染宽度为 $W_{\text{text}}$（$W_{\text{text}} > W$），最大左移量为 $\text{MaxShift} = W_{\text{text}} - W + (\text{StrokeEnabled} ? 2 : 0)$：
     $$\text{TargetShiftX} = -\operatorname{clamp}\left(X_{\text{progress}} - \frac{W}{2},\ 0,\ \text{MaxShift}\right)$$
   - **视觉效果**：唱到前半句（$X_{\text{progress}} \le W/2$）时文字静止左对齐；当扫光超过窗口中线后，文字平滑向左推进，始终将**当前正在唱的字保持在窗口正中央**；唱到接近句尾（$X_{\text{progress}} \ge W_{\text{text}} - W/2$）时停在右边界直至本句结束。
2. **无逐字时间轴的超长句（或非同步预览长句）**：
   - 保持现有的匀速横向跑马灯动画（`DoubleAnimation`）；当用户关闭「长句平滑横向展示」或系统关闭客户端动画时，统一退回句尾省略号（`LyricsLongLineMode.Ellipsis`）。

---

### R3. 多轨分工（仅主轨原文扫光，副轨保持静态）

1. **第一轨（`current`：当前句原文）**：
   - 执行逐字卡拉 OK 扫光渲染与超长句焦点跟随滚动。
2. **第二轨 / 第三轨（`next` / `third`：下一句原文、当前句音译、当前句翻译）**：
   - **严格保持静态渲染，不执行逐字扫光**。
   - 副轨字体颜色基于 `ForegroundHex`（未唱底色）叠加柔和透明度（`Alpha = 195`）与相同描边/阴影，确保主次层级分明、视觉安静不晃眼。
3. **非歌词状态文本（如 `等待 Apple Music`、`前奏`、`间奏`、`未找到匹配歌词`）**：
   - 无逐字时间轴时，第一轨使用完整高亮画刷（`HighlightStartHex → HighlightEndHex` 渐变或主色）静态显示，不执行假扫光。

---

### R4. 诚实回退原则（Honest Line-Level Fallback）

1. 当当前歌曲匹配到的歌词**仅有逐行时间戳（Line-level LRC）而无逐字时间戳**时：
   - 第一轨当前句直接以完整高亮画刷整句渲染；
   - **严禁**利用“当前行时间戳与下一行时间戳之差”伪造整句匀速假扫光（避免在歌手停顿、拖长音或句尾伴奏时出现高光与人声脱节的虚假感）。
2. 当播放暂停（`!Track.IsPlaying`）时：
   - 逐字扫光立即冻结在当前暂停时刻 $t$ 对应的字内位置 $X_{\text{progress}}(t)$，不继续外推。

---

### R5. 三大在线词源接入与「3 来源 × 各取 1 最优版」切换机制

1. **三大在线词源支持**：
   - **来源 1：QQ 音乐（QQ Music）**
     - 优先请求并解密解析 **QRC 逐字歌词**（含逐字时间戳 `[lineStart,lineDur]字(wordStart,wordDur)`），并提取同曲附带的官方翻译（`trans`）与音译（`roma`）；若该曲无 QRC 则回退提取 QQ 音乐标准 LRC。
   - **来源 2：网易云音乐（NetEase Cloud Music）**
     - 优先请求并解析 **YRC 逐字歌词**（`yrc.lyric`，格式 `[lineStart,lineDur](wordStart,wordDur,0)字`），并融合同接口返回的翻译（`tlyric.lyric`）与音译（`romalrc.lyric`）；若无 YRC 则回退提取标准 `lrc.lyric`。
   - **来源 3：LRCLIB**
     - 保留现有 `LrclibLyricsProvider`，升级 `LrcParser` 完整解析 **Enhanced LRC（行内 `<mm:ss.xx>` / `<mm:ss.xxx>` 逐字时间标签）** 为逐字时间轴，普通 `[mm:ss.xx]` 为逐行时间轴。
2. **每个来源内部独立选出唯一最佳版本（1 Best Candidate Per Source）**：
   - 任何来源的候选曲目必须通过严格匹配校验：
     - 规范化歌名一致（或去括号版本后缀后一致）、规范化歌手一致（支持简繁转换与 CJK 歌手英文别名剥离）、曲目时长误差 $\le 3.0\text{ 秒}$。
   - 单源内部排序优先级（从高到低）：
     1. 是否包含有效**逐字时间轴（`IsWordSynchronized`）**；
     2. 是否包含有效**逐行同步时间轴（`IsSynchronized`）**（剔除行数不足完整版 $1/4$ 的残缺片段）；
     3. 是否包含原生翻译/音译；
     4. 专辑名匹配度；
     5. 时长接近度（$|\Delta \text{Duration}|$）；
     6. 时间戳小数精度与有效歌词行数。
   - 每个来源仅输出 **Top 1 最佳 `LyricDocument`**（若该来源无符合条件的同步/有效歌词，则该来源不产出候选）。
3. **「换一版歌词」改为跨来源最佳版本切换（最多 3 版：每源 1 版）**：
   - 聚合器收集三大来源各自的 Top 1 结果，形成当前歌曲的候选列表（容量 $1 \sim 3$ 版）：
     - 默认排序：**有逐字时间轴的来源优先**（同为逐字时按 `QQ 音乐 → 网易云音乐 → LRCLIB` 排序；若某源为逐字而另一源仅为逐行，则逐字源排在前面）。
   - **界面展示**：
     - `歌词来源` 显示格式明确标注来源与精度类型，例如：
       - `QQ 音乐（逐字） · 歌名 / 歌手（版本 1/3）`
       - `网易云音乐（逐字） · 歌名 / 歌手（版本 2/3）`
       - `LRCLIB（逐行） · 歌名 / 歌手（版本 3/3）`
     - 设置面板「换一版歌词」按钮显示 `换一版歌词（1/3）`（若只有 2 个来源命中则如实显示 `换一版歌词（1/2）`；仅 1 个来源命中时显示 `暂无其他版本` 并禁用按钮，绝不拿同源次优版凑数）。
   - **Apple Music 原生 UIA 融合协同**：
     - 当命中的在线词源（如 LRCLIB 或某个缺少翻译的 YRC/QRC）本身不含翻译/音译，而同桌面 Apple Music 展开了歌词面板时，`AppleMusicNativeLyricsService` 继续为其融合官方翻译/韩语音译，且**融合过程必须完整保留原有的逐字时间轴 `Words`**。
   - **按曲记忆偏好来源**：
     - 用户点击「换一版歌词」切换到某一来源后，按 `track.Key` 将偏好的来源标识（如 `"qq"`、`"netease"`、`"lrclib"`）持久化至 `work/state/settings.json`，下次播放该曲时直接优先选用用户上次选定的来源版本。

---

## 三、 技术架构与详细实现规范

### 3.1 数据契约扩展（[src/Contracts.cs](../src/Contracts.cs)）

1. 新增 `LyricWord` 类：
   ```csharp
   public sealed class LyricWord {
    public double StartSeconds;
    public double EndSeconds;
    public string Text = "";
    public int StartCharIndex;
    public int Length;

    public LyricWord(double startSeconds, double endSeconds, string text, int startCharIndex = 0, int length = 0) {
     StartSeconds = Math.Max(0, startSeconds);
     EndSeconds = Math.Max(StartSeconds, endSeconds);
     Text = text ?? "";
     StartCharIndex = Math.Max(0, startCharIndex);
     Length = Math.Max(0, length);
    }
   }
   ```
2. 扩展 `LyricLine`：
   - 增加 `public List<LyricWord> Words = new List<LyricWord>();`
   - 增加只读属性 `public bool HasWordTiming { get { return Words != null && Words.Count > 0; } }`
   - 增加 `CloneWith(string text = null, string translation = null, string romanization = null, IList<LyricWord> words = null)` 辅助方法，确保在多轨归并和原生融合时不会丢失 `Words`。
3. 扩展 `LyricDocument`：
   - 增加 `public string ProviderId = "";`（取值 `"local"`、`"qq"`、`"netease"`、`"lrclib"`、`"native"`）
   - 增加只读属性 `public bool IsWordSynchronized { get { return IsSynchronized && Lines != null && Lines.Any(l => l != null && l.HasWordTiming); } }`

---

### 3.2 多格式逐字解析规范（[src/Lyrics.cs](../src/Lyrics.cs) 及新增 `src/WordLyricsParsers.cs`）

所有解析器在构建 `LyricLine` 时，必须保证 `line.Text` 是拼接后的纯净单行原文（不含时间戳标签），且每个 `LyricWord` 的 `StartCharIndex` 和 `Length` 精确对应其在 `line.Text` 中的 UTF-16 字符区间（`line.Text.Substring(word.StartCharIndex, word.Length) == word.Text`）：

1. **Enhanced LRC (`<mm:ss.xx>` / `<mm:ss.xxx>`) 解析**：
   - 当行内存在 `<mm:ss.xx>` 标签时，提取每个标签的时间戳 $t_i$ 及紧随其后的文本片段 $w_i$：
     - 若行首 `[mm:ss.xx]` 后紧跟一段无 `<>` 前缀的文本，则该首段文本的 `StartSeconds` 为行首时间戳；
     - 第 $i$ 个片段的 `EndSeconds`：若存在第 $i+1$ 个行内标签则为 $t_{i+1}$；若行尾带有闭合时间标签 `<mm:ss.xx>`（空文本标签）则取该闭合标签时间；否则在整篇文档行排序后，取 `Math.Min(nextLine.TimestampSeconds, lastWordStart + 1.2)` 作为句尾词的 `EndSeconds`。
   - **过滤纯空白/零时长伪标签**：若某行解析出的有效非空词数 `< 1`，或所有词的 `EndSeconds <= StartSeconds`，则不标记为逐字行，安全退回普通逐行模式。
2. **网易云音乐 YRC 解析（`YrcParser.Parse`）**：
   - YRC 行格式：`[lineStartMs,lineDurationMs](wordStartMs,wordDurationMs,0)词1(wordStartMs2,wordDurationMs2,0)词2...`
   - 也可能包含 JSON 元数据行 `{"t":0,"c":[{"tx":"作词: ..."}]}`（可通过首尾 `{` `}` 识别并跳过或提取文本）。
   - 时间转换：`StartSeconds = Math.Max(0, wordStartMs / 1000.0 - offset)`，`EndSeconds = StartSeconds + Math.Max(0.01, wordDurationMs / 1000.0)`。
   - **多轨时间戳容差归并（`MergeAuxiliaryLines`）**：
     - 将 YRC 主歌词与网易云返回的 `tlyric`（LRC 格式翻译）、`romalrc`（LRC 格式音译）按时间戳归并：允许 `±0.35 秒` 内的最近邻主句时间戳对齐（优先精确匹配，其次在 `0.35s` 容差窗口内匹配未分配的最近主句），避免因翻译轴与逐字轴相差几十毫秒而丢失翻译。
3. **QQ 音乐 QRC 解密与解析（`QrcParser.Parse`）**：
   - **解密与解压**：QQ 音乐客户端接口返回的加密十六进制 QRC 字符串，使用内置 `TripleDES`（ECB 模式、无填充，标准 QRC 密钥 `!@#)(*$%123ZXC!@!@#)(NHL` 的 3DES 密钥调度）解密后，再经 `zlib`（跳过 2 字节 zlib 头后使用 `System.IO.Compression.DeflateStream`）解压得到 UTF-8 XML/文本。
   - **文本解析**：提取 `<Lyric_1 LyricType="1" LyricContent="..."/>`（或直接传入的明文 QRC 文本），行格式为 `[lineStartMs,lineDurationMs]词1(wordStartMs,wordDurationMs)词2(wordStartMs2,wordDurationMs2)...`。
   - 注意 QRC 的 `(wordStartMs,wordDurationMs)` 位于**对应字词之后**（与 YRC 在字词之前相反），解析器需严格区分并构建准确的 `StartCharIndex` 与 `Length`。
4. **Apple Music / AMLL TTML 逐字解析（`TtmlParser.Parse`）**：
   - 参考 `amll-dev/applemusic-like-lyrics`，解析 TTML XML 中的 `<p begin="..." end="...">` 行节点与 `<span begin="..." end="...">` 逐字节点（兼容 `hh:mm:ss.xxx`、`mm:ss.xxx` 与 `12.345s` 时间格式），同时提取 `ttm:role="x-translation"`（翻译）与 `ttm:role="x-roman"`（音译）辅助节点。
5. **本地导入与原生融合保留逐字轴**：
   - `LocalLyricsProvider.ReadFileAsync`（[src/Lyrics.cs](../src/Lyrics.cs#L163)）：文件扩展名过滤放宽为 `*.lrc;*.yrc;*.qrc;*.ttml;*.txt`，读取 UTF-8 文本后通过 `UnifiedLyricsFormatDetector` 自动嗅探格式（`TTML`、`QRC`、`YRC`、`Enhanced LRC / LRC`）。
   - `NativeLyricsAligner.Enrich`（[src/AppleMusicNativeLyrics.cs](../src/AppleMusicNativeLyrics.cs#L422)）：
     - 当 `baseLine` 包含 `Words` 且本次融合未替换 `origPrimary` 原文字符（即 `isRomMatch == false`）时，构造 `enrichedLines` 必须将 `baseLine.Words` 完整复制给新 `LyricLine`！
     - 当 `isRomMatch == true`（即上游为罗马音、被替换为 Apple Music 原生韩文原文）时，因罗马音词长度与韩文字符索引不再一一对应，为防止越界或错位，清空该行的 `Words` 并诚实退回逐行高亮。

---

### 3.3 三源并发检索与「每源 1 最优版」聚合器（新增 `src/MultiSourceLyricsProvider.cs`）

1. **架构分层**：
   - 定义统一的在线单源接口或抽象：
     - `QqMusicLyricsProvider`（`ProviderId = "qq"`，显示名 `"QQ 音乐"`）
     - `NetEaseLyricsProvider`（`ProviderId = "netease"`，显示名 `"网易云音乐"`）
     - `LrclibLyricsProvider`（`ProviderId = "lrclib"`，显示名 `"LRCLIB"`，将 `MaxCandidates` 单源内部筛选保留最优的第 1 版供跨源聚合，同时保留现有单元测试方法签名兼容）
   - `MultiSourceLyricsProvider` 管理上述 3 个在线 Provider：
     - **并发与超时隔离**：查询某首歌曲时，并行发起 3 个在线源请求，每个源设置独立超时（如 `6~8 秒`）；单个源网络错误、超时或返回空结果时自动静默降级，绝不阻塞其余已成功返回的源。
     - **候选收敛**：收集 3 个源各自返回的 **Top 1 `LyricDocument`**（最多 3 个候选，每个候选来自不同源）。
     - **默认排序**：
       1. `doc.IsWordSynchronized == true` 优先于 `false`；
       2. 同等精度下按 `QQ 音乐 ("qq") → 网易云音乐 ("netease") → LRCLIB ("lrclib")` 排序；
       3. 若 `PreferredSources` 中已记录当前 `track.Key` 的用户偏好 `ProviderId`（或旧配置 `PreferredLrclibIds` 命中 LRCLIB），则直接将用户偏好的来源设为 `SelectedIndex`。
2. **「换一版歌词」循环切换逻辑**：
   - 点击「换一版歌词」时，在当前歌曲已命中的不同来源 Top 1 候选之间循环切换（`(SelectedIndex + 1) % Candidates.Count`），无需再次发起全网搜索，切换瞬时完成（`< 10ms`），并更新 `PreferredSources[track.Key] = nextDoc.ProviderId` 持久化至 `work/state/settings.json`。
   - 来源文本格式化示例：
     - `QQ 音乐（逐字） · 七里香 / 周杰伦（版本 1/3）`
     - `网易云音乐（逐字） · 七里香 / 周杰伦（版本 2/3）`
     - `LRCLIB（逐行） · 七里香 / 周杰伦（版本 3/3）`

---

### 3.4 WPF 矢量逐字扫光与焦点跟随渲染引擎（[src/LyricsOverlayChrome.cs](../src/LyricsOverlayChrome.cs)、[src/LyricsLayout.cs](../src/LyricsLayout.cs)）

1. **整行统一排版与逐字像素边界预计算（零字距抖动）**：
   - 在 `LyricsLinePresenter.MeasureOverride` 中，**严禁**将句子拆成多个单字 `FormattedText` 拼接（会破坏西文 Kerning、连字和中文标点挤压）。
   - 保持对整行 `lineText` 调用一次 `format(lineText, requestedFontSize)` 生成整行 `measured` (`FormattedText`) 和整行 `glyphs` (`measured.BuildGeometry(new Point())`)。
   - 当该行绑定的 `Words` 非空且不处于 `Ellipsis` 省略模式时，在 `MeasureOverride` 内预计算每个 `LyricWord` 在当前字号下的水平像素区间 `WordSpan(double StartSeconds, double EndSeconds, double LeftX, double RightX)`：
     - 可通过 `measured.BuildHighlightGeometry(new Point(0, 0), word.StartCharIndex, word.Length)` 获取该词的 `Bounds.Left` 与 `Bounds.Right`；
     - 若某词为空格或 `BuildHighlightGeometry` 为空，则由前后相邻词边界平滑插值；
     - 确保相邻词区间单调不递减（`RightX >= LeftX`），首词左边界对齐 `glyphs.Bounds.Left`，末词右边界覆盖 `glyphs.Bounds.Right`。
   - **收益**：由于预计算发生在 `MeasureOverride` 中，当用户拖动上/下边缘无级缩放字号（`20–60 DIP`）时，`MeasureOverride` 自动按新字号重算 `WordSpan[]`，扫光位置与缩放后的字形 100% 严丝合缝。
2. **实时扫光位置 $X_{\text{progress}}(t)$ 计算**：
   - 给定校准后的当前歌曲时间 $t = \text{LyricTiming.Position}(sample, \text{DateTime.UtcNow}, offset)$：
     - 若 $t \le \text{spans}[0].\text{StartSeconds}$：返回 $0$（尚未开始唱第一个字，整句显示未唱底色）；
     - 若 $t \ge \text{spans}[\text{last}].\text{EndSeconds}$：返回 $\text{textWidth}$（整句已唱完，整句完整显示高亮渐变色）；
     - 若 $t$ 落在第 $k$ 个词区间 $[\text{StartSeconds}_k, \text{EndSeconds}_k]$ 内：
       $$r = \frac{t - \text{StartSeconds}_k}{\max(0.001,\ \text{EndSeconds}_k - \text{StartSeconds}_k)}$$
       $$X_{\text{progress}} = \text{LeftX}_k + \operatorname{clamp}(r, 0, 1) \times (\text{RightX}_k - \text{LeftX}_k)$$
     - 若 $t$ 落在第 $k$ 个词结束与第 $k+1$ 个词开始之间的句内气口停顿（$\text{EndSeconds}_k < t < \text{StartSeconds}_{k+1}$）：保持在 $\text{RightX}_k$（真实反映歌手气口停顿）。
3. **`OnRender` 双层矢量绘制算法**：
   - **当该轨无逐字数据（`!HasWordTiming`）或处于副轨（`!IsPrimaryTrack`）时**：
     - 第一轨（当前句，无逐字轴）：直接以 `PlayedHighlightBrush`（由 `HighlightStartHex → HighlightEndHex` 构成的水平 `LinearGradientBrush`，起止点覆盖 `[0, textWidth]`）+ `outlinePen` 绘制 `glyphs`。
     - 第二/三轨（副轨）：保持现有 `ForegroundBrush`（半透明未唱底色）+ `outlinePen` 绘制 `glyphs`。
   - **当第一轨拥有逐字数据（`IsPrimaryTrack && HasWordTiming`）时**：
     1. **计算水平位移 $x$**：
        - 若 `Presentation.Mode != LyricsLongLineMode.Marquee`（未超长）：居中对齐 $x = \max(0, (\text{ActualWidth} - \text{textWidth}) / 2)$；
        - 若 `Presentation.Mode == LyricsLongLineMode.Marquee`（超长句）：采用 R2 卡拉 OK 焦点跟随公式计算 $x = -\operatorname{clamp}(X_{\text{progress}} - \text{ActualWidth} / 2,\ 0,\ \text{MaxShift})$（可配合轻微指数平滑避免跳帧感）。
     2. **第一层（阴影 + 未唱底色 + 完整外描边）**：
        - 在 `(x, y)` 变换下，绘制阴影（若开启），并用 `UnplayedBaseBrush`（`ForegroundHex`）和 `outlinePen`（`StrokeHex`）绘制完整的 `glyphs`。
     3. **第二层（已唱霓虹/马卡龙渐变扫光填充，带柔边遮罩及可选微上浮/辉光）**：
        - 当 $X_{\text{progress}} > 0.01$ 时：
        - 构造水平柔边透明度遮罩 `LinearGradientBrush opacityMask`（映射区间 `[0, textWidth]`）：
          - 从 $0$ 到 $X_{\text{progress}}$ 为完全不透明（`#FFFFFFFF`）；
          - 从 $X_{\text{progress}}$ 到 $X_{\text{progress}} + \text{FeatherWidth}$ 平滑衰减至完全透明（`#00FFFFFF`）；
        - 使用 `drawingContext.PushOpacityMask(opacityMask)`：
          - 若开启 **`已唱霓虹辉光`（`WordGlowEnabled == true`）**：先用同色系半透明宽柔光画笔（低透明度外扩柔和描边层）绘制一层已唱辉光；
          - 再用 `PlayedHighlightBrush`（`HighlightStartHex → HighlightEndHex` 水平渐变画刷，**无描边 `pen: null`**，从而不破坏底层 crisp 矢量描边）绘制 `glyphs`，随后 `drawingContext.Pop()`。
        - 若开启 **`逐字微上浮`（`WordFloatEnabled == true`）**：对当前时间 $t$ 正在发声的词切片应用平滑垂直上浮位移 $\Delta Y = -\operatorname{clamp}(\text{FontSize} \times 0.09,\ 1.8,\ 4.2) \times \sin(\text{norm} \cdot \pi / 2)$（水平坐标严格锁定在整行 `WordSpan` 位置，零水平字距抖动）。
4. **刷新帧率 `30 / 60 FPS` 智能调度（[src/LyricsWindow.cs](../src/LyricsWindow.cs)）**：
   - 当窗口可见、正在播放（`sample.Track.IsPlaying`）且当前句包含逐字数据（`current.HasWordTiming`）时，根据用户设置的 `displaySettings.AnimationFps`（`60` 或 `30`，默认 `60`）：
     - **`60 FPS` 模式**：将 `timer.Interval` 动态设为 **`TimeSpan.FromMilliseconds(16)`（约 60 FPS）**；
     - **`30 FPS` 模式**：将 `timer.Interval` 动态设为 **`TimeSpan.FromMilliseconds(33)`（约 30 FPS）**；
     - 在未换句时仅更新 `current.SetPlaybackTime(lyricTime)` 触发轻量 `InvalidateVisual()`（不触发 `InvalidateMeasure()` 或设置面板重绘）。
   - 当处于普通逐行歌词、暂停或等待状态时，`timer.Interval` 恢复为 **`50 ms`（20 FPS）**。
   - 当隐藏浮层时，`timer.Stop()` 彻底停表（0 FPS）。

---

### 3.5 设置面板布局焕新（自适应尺寸 + 分区双列排版）与配置持久化（[src/LyricsSettingsPanel.cs](../src/LyricsSettingsPanel.cs)、[src/LyricsPreferencesStore.cs](../src/LyricsPreferencesStore.cs)）

1. **打破旧版 `432×472` 固定尺寸与单列堆砌限制，升级为自适应高度（Auto-Height）+ 清晰分区双列布局**：
   - **尺寸自适应**：移除 `LyricsSettingsPanel` 与 `surface` 原先写死的 `432×472` 固定宽高限制（宽度可适度放宽至 `460~480 DIP` 以容纳双列控件，垂直高度设为 `Double.NaN` 随当前分组内容自然自适应，无需 `ScrollViewer` 且绝不裁切）；
   - **外部居中避让联动**：`PlacePopup` 动态读取 `popupSize.Width` 与 `popupSize.Height`，继续保证设置弹窗在歌词框正下方/正上方外部水平居中弹出、自动避让同侧悬浮工具栏（`ToolbarSurface`），并在歌词框通过四边拖拽改变高度/宽度/位置时实时调用 `RepositionPopup()` 重定位（同步更新 `TestSettingsPopupPlacement` 适配动态尺寸）。
   - **「显示」页三大清晰视觉分区**：
     1. **字号与排版区**：
        - `字号` 滑块（`20–60 DIP`）+ 实时数值 + 同行右侧 `A−` / `A＋` 步进按钮；
        - `字体样式` 与 `字体粗细` 同行双列并排；
        - `背景透明度` 滑块（`0%–100%`）。
     2. **配色与渐变区（预设 + 2×2 双列色板网格）**：
        - 顶部：`配色方案` 下拉框（7 套内置霓虹/马卡龙/流媒体预设 + `自定义`）；
        - 下方采用清爽的 **2×2 双列网格（2 行 × 2 列）** 排布 4 个颜色配置项：
          - 左上：`已唱主色`（`HighlightStartHex`，默认 `#FF2A85`） | 右上：`已唱渐变`（`HighlightEndHex`，默认 `#00F0FF`）
          - 左下：`未唱颜色`（`ForegroundHex`，默认 `#F4F8FF`） | 右下：**`[✓] 文字描边`（`StrokeEnabled` 勾选框） + `描边颜色`（`StrokeHex`，默认 `#140B24`）一体化联动**（取消勾选 `文字描边` 时立即去除歌词描边，并将右侧描边颜色输入框与选色按钮置灰禁用，让“去除描边”与“修改描边色”直观合一）
          - 每项均含 HEX 输入框、实时色样块与 `选色` 按钮（调用 16 格持久化 `LyricsColorPickerDialog`）。
     3. **逐字动效与渲染区（含 `30 / 60 FPS` 帧率切换）**：
        - `动效帧率` 选择（支持 **`60 帧 (60 FPS)`** 默认丝滑模式与 **`30 帧 (30 FPS)`** 省电模式切换）；
        - 效果开关网格（2×2 双列 CheckBox）：
          - 第一排：`文字阴影`（`ShadowEnabled`）、`长句平滑横向展示`（`AnimateLongLines`）；
          - 第二排：`逐字微上浮`（`WordFloatEnabled`，默认 `false`）、`已唱霓虹辉光`（`WordGlowEnabled`，默认 `false`）。
2. **`work/state/settings.json` 向后兼容持久化**：
   - 在 `LyricsDisplaySettings` 与 `PersistedDisplaySettings` 中新增可选字段：
     - `public string ColorPresetName = "霓虹流光";`
     - `public string HighlightStartHex = "#FF2A85";`
     - `public string HighlightEndHex = "#00F0FF";`
     - `public bool WordFloatEnabled = false;`
     - `public bool WordGlowEnabled = false;`
     - `public int AnimationFps = 60;`（允许值 `30` 或 `60`，`Normalize()` 中非 `30` 统一规范化为 `60`）
   - 在 `LyricsWindowPreferences` 与 `PersistedPreferences` 中新增可选字段：
     - `public Dictionary<string, string> PreferredSources = new Dictionary<string, string>();`（记录 `track.Key -> providerId`，如 `"qq"`, `"netease"`, `"lrclib"`）
   - **旧版 `settings.json` 迁移兼容**：
     - 读取旧版 `settings.json`（缺少 `ColorPresetName` / `HighlightStartHex` / `HighlightEndHex`）时：
       - 若旧版 `ForegroundHex` 为默认 `#FFF7FA` 且 `StrokeHex` 为默认 `#0F0F12`，则自动升级应用默认预设 `霓虹流光`；
       - 若用户此前已自定义过非默认的 `ForegroundHex` 或 `StrokeHex`，则保留用户原有的 `ForegroundHex` 与 `StrokeHex`，将 `ColorPresetName` 设为 `"自定义"`，并令 `HighlightStartHex` / `HighlightEndHex` 默认取 `#5CE1E6`（或与自定义配色协调的高亮色），不丢失用户的历史调色。

---

## 四、 分阶段开发计划与文件所有权（Execution Phases & Ownership）

开发 Agent 应分 **3 个清晰的逻辑子阶段（或并行派发互不重叠的 Subagents）** 推进，严禁多代理同时写入同一文件：

| 阶段 / 任务包 | 建议负责角色 | 允许修改 / 新增的文件范围 | 核心交付物与职责 |
| :--- | :--- | :--- | :--- |
| **Task A：逐字数据模型与多格式/多源解析引擎** | 词源与解析开发者 | `src/Contracts.cs`、`src/Lyrics.cs`、`src/LrclibLyrics.cs`、`src/LyricsTrackResolver.cs`、`src/AppleMusicNativeLyrics.cs`、新增 `src/WordLyricsParsers.cs`、新增 `src/MultiSourceLyricsProvider.cs` | 1. `LyricWord` 与 `LyricLine.Words` 契约；<br>2. Enhanced LRC `<mm:ss.xx>`、网易云 `YRC`、QQ 音乐 `QRC`（3DES+zlib）、Apple Music / AMLL `TTML` 四大格式解析器及双语容差归并；<br>3. 三源并发检索、每源 Top 1 优选、跨源 `换一版歌词（1/3）` 切换及原生 UIA 融合保留 `Words`。 |
| **Task B：WPF 逐字扫光、焦点跟随滚动与霓虹/马卡龙配色 UI** | 渲染与设置 UI 开发者 | `src/LyricsUiContracts.cs`、`src/LyricsLayout.cs`、`src/LyricsOverlayChrome.cs`、`src/LyricsSettingsPanel.cs`、`src/LyricsPreferencesStore.cs` | 1. `LyricsColorPreset` 7 套内置霓虹/马卡龙/渐变预设与自定义联动；<br>2. `LyricsLinePresenter` 逐字像素区间预计算、`LinearGradientBrush` 柔边扫光、可选「逐字微上浮」与「已唱霓虹辉光」、超长句焦点居中跟随滚动；<br>3. 设置面板自适应高度（取消 `472` 死高限制、零 `ScrollViewer`）、`30/60 FPS` 帧率选项与 `settings.json` 向后兼容持久化。 |
| **Task C：宿主集成、构建配置与独立自动化验证** | 项目负责人 + 独立 QA 代理 | `scripts/Build.ps1`、`src/LyricsWindow.cs`、`src/WindowBehavior.cs`、`tests/CoreTests.cs`、`tests/OnlineTests.cs`、`tests/Stage2Tests.cs`、`DESIGN.md`、`PRODUCT.md`、`docs/README.md`、`docs/EXECUTION-STATUS.md` | 1. 在 `Build.ps1` 注册新增 `.cs` 源文件；<br>2. 在 `LyricsWindow` 接入 `30/60 FPS` 动态逐字时钟、三源切换与配色应用；<br>3. 编写逐字解析、三源切换、渐变扫光离屏像素断言、四边动态缩放联动与自适应设置面板无裁切测试，跑通全套回归并同步文档。 |

> **注意**：若由单个主 Agent 独立执行，建议按 **Task A $\rightarrow$ Task B $\rightarrow$ Task C** 顺序开发并在每步完成后编译校验；若派发 Subagents，Task A 与 Task B 的文件集合完全正交（零交集），可安全并行开发，最后由负责人执行 Task C 集成。

---

## 五、 验收标准与自动化测试矩阵（Acceptance Criteria）

开发完成并宣告交付前，必须通过以下全部自动化与视觉验证（构建输出至全新的 `outputs/build-word-lyrics-*` 目录，不覆盖旧构建，不污染用户实时 `work/state/settings.json`）：

1. **逐字解析与回退单元测试（`tests/CoreTests.cs` & `tests/Stage2Tests.cs`）**：
   - Enhanced LRC 含 `<mm:ss.xxx>` 标签时，正确生成 `LyricLine.Words`，各词 `StartCharIndex`、`Length`、`StartSeconds`、`EndSeconds` 精确无误，且 `line.Text` 不残留 `<>` 标签。
   - 网易云 `YRC` 格式（含 JSON 元数据头、逐字括号时长及 `tlyric`/`romalrc` 微小时间戳偏差）正确解析为带 `Words` + `Translation` + `Romanization` 的多轨文档。
   - QQ 音乐 `QRC` 格式（含十六进制加密压缩 payload 及明文 QRC XML）正确解密解压并解析出字后 `(start,dur)` 逐字时间轴。
   - 普通逐行 LRC 解析后 `HasWordTiming == false`，诚实回退整句渲染，不生成伪造的匀速 `Words`。
   - `NativeLyricsAligner.Enrich` 在同文字融合 Apple Music 原生翻译时，100% 保留 `baseLine.Words`。
2. **三源「每源 1 最优版」切换测试（`tests/OnlineTests.cs`）**：
   - 模拟 QQ 音乐、网易云音乐、LRCLIB 三个上游响应：验证每个来源仅挑选各自评分最高的 1 个版本（最多 3 个候选），默认优先选中带逐字时间轴的来源。
   - 验证点击「换一版歌词」在已命中的不同来源最佳版本间循环切换（`1/3 -> 2/3 -> 3/3 -> 1/3`），且当仅 2 个来源命中时显示 `1/2`，仅 1 个来源命中时显示 `暂无其他版本` 并禁用按钮。
   - 验证某个在线源超时或报错时，其余正常源仍可正常返回并展示。
3. **WPF 逐字扫光、配色预设与焦点跟随 UI Smoke 验证（`src/WindowBehavior.cs`）**：
   - **双色像素采样验证**：给定一行带逐字时间轴的歌词，当播放时间处于整句 50% 位置时，离屏渲染采样左半部已唱字形像素应命中高亮渐变色（`HighlightStartHex / HighlightEndHex`），右半部未唱字形像素应命中未唱底色（`ForegroundHex`）；而第二轨（翻译/音译/下一句）整行均保持静态副轨色。
   - **超长句焦点跟随验证**：对于宽度超出窗口的逐字超长句，验证唱到前半句时 `ShiftX == 0`，唱过中点后 `ShiftX < 0` 且随播放进度单调左移，唱到句尾时停在右边界。
   - **上下边缘拉伸字号联动验证**：在逐字扫光状态下模拟拖动上/下边缘改变字号（`20–60 DIP`），验证 `WordSpan` 随新字号同步重算，无高光错位或文字裁切。
   - **预设与自定义调色盘及 30/60 FPS 联动验证**：切换「霓虹流光」「马卡龙甜心」等预设时颜色框与画刷即时更新；手动修改任一颜色框或通过 `LyricsColorPickerDialog` 选色后，配色方案自动变为「自定义」；切换 `30 FPS`（`33ms`）/ `60 FPS`（`16ms`）动效帧率时定时器间隔即时生效，且持久化至隔离 `settings.json` 后重启完整恢复。
   - **设置面板自适应高度无裁切与外部避让验证**：确认 `LyricsSettingsPanel` 取消 `472` 固定高度后随内容自然撑开，「显示」页所有新增控件均在可视边界内（无 `ScrollViewer`、无底部溢出），且打开设置时依然保持在歌词框下方/上方外部居中弹出、不遮挡可动态缩放的歌词框与悬浮工具栏。
4. **既有回归全绿**：
   - `.\scripts\Test.ps1`、`.\scripts\TestOnline.ps1`、`.\tests\TimelinePrecision.ps1`、`.\tests\Stage2Regression.ps1`、`.\tests\OverlayRegression.ps1`、`.\tests\PreferencesRegression.ps1`、`.\tests\LifecycleRegression.ps1` 全部退出码为 `0`。
