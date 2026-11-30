<div align="center">

# Apple Music Desktop Lyrics

Windows 上的轻量级 Apple Music 桌面歌词工具

![Windows](https://img.shields.io/badge/Windows-10%20%2F%2011%20(x64)-0078D6?style=flat-square)
![.NET](https://img.shields.io/badge/.NET%20Framework-4.8-512BD4?style=flat-square)

</div>

Apple Music Desktop Lyrics 是一个基于原生 WPF 编写的 Windows 桌面歌词工具，独立于 Apple Music 客户端运行，支持五源并发匹配逐字歌词、原生歌词翻译融合与真鼠标穿透锁定，无需安装任何第三方运行库。

## 特性

- **五源并发匹配**：同时检索 AMLL 逐字库、酷狗音乐、QQ 音乐、网易云音乐与 LRCLIB，快源优先返回，支持换源、LRCLIB 多版本循环及偏好记忆。
- **逐字卡拉 OK 渲染**：双色渐变扫光、矢量描边与阴影、可选逐字微上浮与辉光、60 / 30 FPS 帧率切换，内置 7 套配色方案及自定义调色盘。
- **动态两 / 三轨与原生融合**：支持按需显示翻译与音译；同桌面展开 Apple Music 歌词面板时，可只读融合官方翻译并自动辅助校时。
- **稳态同步与逐曲校时**：采用单调时钟抑制播放时间抖动，支持按「歌曲 + 歌词源」独立微调偏移（±15 秒，0.1s / 0.5s 步进）。
- **无干扰交互与多屏支持**：仅驻留系统托盘（不占任务栏与 `Alt+Tab`），支持四边调节宽高与字号、真鼠标穿透锁定，以及多显示器与负坐标位置恢复。
- **本地备用与随端待命**：支持导入 `LRC / YRC / QRC / KRC / TTML / TXT` 本地歌词；可选轻量守望进程，随 Apple Music 自动启停。

## 使用方法

**系统要求**：Windows 10 / 11 (x64)、Windows 版 Apple Music、.NET Framework 4.8（系统内置）。

1. 克隆或下载仓库源码后，运行构建脚本（零外部依赖，调用系统自带 `csc.exe`）：
   ```powershell
   powershell -ExecutionPolicy Bypass -File .\scripts\Build.ps1
   ```
2. 双击根目录生成的 `Start.exe` 即可静默启动（若已有旧实例运行会自动平滑重启到最新版）。
3. 如需随 Apple Music 自动待命与启停，可运行：
   ```powershell
   powershell -ExecutionPolicy Bypass -File .\scripts\ManageStandby.ps1 -Action Install
   ```

### 快捷键

- `Ctrl + Alt + L`：显示 / 恢复歌词浮层（全局）
- `Ctrl + Alt + Shift + L`：锁定 / 解锁鼠标穿透（全局）
- `Ctrl + O`：导入本地歌词
- `Ctrl + +` / `Ctrl + -`：放大 / 缩小字号
- `Ctrl + H` / `Esc`：关闭设置或隐藏浮层

## 测试

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\Test.ps1
powershell -ExecutionPolicy Bypass -File .\scripts\TestOnline.ps1
```

## 说明与限制

- 歌词匹配仅向 AMLL（GitHub 公开库）、酷狗、QQ 音乐、网易云与 [LRCLIB](https://lrclib.net/) 发送歌名、歌手等检索信息，不发送音频、Apple 账号或登录令牌。
- 本工具独立运行，不修改 Apple Music 客户端文件、注册表或系统配置，也没有客户端内置开关。
- 当 Apple Music 位于其他虚拟桌面时，受系统限制暂无法直读其原生歌词面板。

## 文档

- [使用与构建说明](docs/README.md)
