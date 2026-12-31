# 轻映 · PlayerDLNA-Cast

[![.NET](https://img.shields.io/badge/.NET-10.0--windows-512BD4)](#开发环境与构建)
[![Platform](https://img.shields.io/badge/Platform-Windows%2010%2F11%20x64-0078D6)](#系统要求)
[![License](https://img.shields.io/badge/License-MIT-green.svg)](LICENSE)

基于 **WPF + LibVLCSharp + FFmpeg** 构建的 Windows 轻量级 DLNA 无线投屏接收器，开箱即用、启动即全屏。

> **致谢与来源声明**
>
> 本项目基于 **[@ohkey555](https://github.com/ohkey555)** 的开源项目 **[PlayerDlna](https://github.com/ohkey555/PlayerDlna)**（MIT 协议）进行界面现代化改造与稳定性/易用性增强，核心 DLNA 协议思路与原始创意归原作者所有。
> - 原项目仓库：https://github.com/ohkey555/PlayerDlna
> - 原作者 B 站主页：https://space.bilibili.com/600543110

---

## 本仓库的主要优化工作（by Alon）

在保留原项目轻量便携定位的基础上，完成了产品化重构与体验升级：

- **统一无边框沉浸式体验**：启动即全屏，顶栏/底栏方角贴边通栏显示；窗口模式未播放时两栏常驻，播放或全屏时鼠标移入顶部/底部边缘自动呼出悬浮于画面之上（不挤压视频画面），支持小窗拖拽与边缘缩放。
- **深色现代界面与待机动画**：全局深色主题，空屏待机页展示动态雷达脉冲与呼吸灯状态提示及设备名称指引；切换投屏内容时遮罩保持到首帧就绪，消除切流白屏闪烁。
- **全键盘快捷键与 OSD 提示**：支持 `Space` 播放/暂停、`←`/`→` 进度 ±10s（支持长按连续步进）、`↑`/`↓` 及鼠标滚轮调节音量、`F11`/`Esc` 切换与退出全屏，操作时画面中央显示实时 OSD 浮层。
- **设置与记忆能力**：自动记忆音量并跨重启保留；新增「设置」窗口支持切换「稳定优先（5–8s 缓冲）」与「快速起播（1s 缓冲）」策略；播放/暂停合并为单个切换按钮；默认关闭 AirPlay sidecar 以专注 DLNA 稳定性；「通用」卡片支持**开机自启**与**托盘模式**（关闭窗口缩到托盘继续运行，投屏开始自动显示窗口、结束自动收起）。
- **网络与内核可靠性**：拆分 `PlayerDlna.Core` 核心库，网络采用两态策略——有网自动监听、断网自动停服并每 5 秒探测，恢复后秒级重新可被发现；「诊断」窗口支持检测并一键添加 Windows 防火墙放行规则、导出诊断包；内置单实例保护、崩溃兜底与按天日志轮转；投屏设备名即本机计算机名，手机端直接可认。
- **升级 .NET 10 & 官网页面**：全面升级至 `.NET 10`，并附带独立单文件产品展示页 [`website/index.html`](website/index.html)。

---

## 快捷键一览

| 按键 / 操作 | 功能说明 |
| :--- | :--- |
| `Space` | 播放 / 暂停 |
| `←` / `→` | 快退 / 快进 10 秒（支持长按连续步进） |
| `↑` / `↓` / 鼠标滚轮 | 音量 +5% / -5% |
| `F11` / `Esc` | 切换 / 退出全屏 |
| 鼠标移入顶部 / 底部 | 悬浮呼出顶部信息栏 / 底部控制栏 |

---

## 系统要求

- **运行环境**：Windows 10 / Windows 11（x64）
- **开发编译**：[.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- **网络要求**：投屏设备（手机/平板）与电脑处于同一局域网，且允许本地 TCP 与 UDP 组播（SSDP 1900）通信

---

## 开发环境与构建

```powershell
# 克隆仓库
git clone https://github.com/yinyuanlong/PlayerDLNA-Cast.git
cd PlayerDLNA-Cast

# 编译整个解决方案
dotnet build .\PlayerDlna.sln

# 运行主程序
dotnet run --project .\src\PlayerDlna\PlayerDlna.csproj
```

编译后的 Debug 可执行文件位于：

```text
src\PlayerDlna\bin\Debug\net10.0-windows\PlayerDlna.exe
```

### 诊断启动参数（可选）

```powershell
.\src\PlayerDlna\bin\Debug\net10.0-windows\PlayerDlna.exe --http-trace
.\src\PlayerDlna\bin\Debug\net10.0-windows\PlayerDlna.exe --diagnostic-log
```

运行日志默认按天轮转保存于 `%LOCALAPPDATA%\PlayerDlna\logs`。

---

## 打包绿色便携版

如需打包为免安装便携 zip（内置独立运行时、LibVLC 与可选 sidecar），请参考 [docs/PortableRelease.md](docs/PortableRelease.md) 并运行：

```powershell
# 精简 DLNA 便携包
.\scripts\Publish-Green.ps1 -Version v0.1.5 -SlimSidecars

# 完整便携包
.\scripts\Publish-Green.ps1 -Version v0.1.5
```

第三方二进制组件（`third_party/ffmpeg-static/`、`third_party/uxplay/`）不纳入 Git 追踪，打包前请按对应目录的 README 放入本地资源并遵守 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。

---

## 仓库结构

```text
├── src/
│   ├── PlayerDlna/          # WPF 桌面端界面与交互层
│   └── PlayerDlna.Core/     # DLNA 协议栈、SSDP、LibVLC/FFmpeg 播放核心
├── tools/
│   └── ControllerSim/       # 虚拟 DLNA 控制器（开发回归测试工具，未纳入解决方案）
├── scripts/
│   └── Publish-Green.ps1    # 绿色便携版打包脚本
├── docs/
│   └── PortableRelease.md   # 便携版构建与许可说明
├── website/
│   └── index.html           # 产品官网静态页面
├── LICENSE
└── THIRD-PARTY-NOTICES.md
```

---

## 开源协议

本项目沿用原项目的 **[MIT License](LICENSE)** 开源发布，详见 [LICENSE](LICENSE) 与 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。
