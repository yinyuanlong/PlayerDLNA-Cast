# PlayerDlna 产品化改造——续接计划

> 本文档是改造路线图与续接点记录。每次完成一个阶段后更新勾选状态。

## 目标

把停止维护的上游项目打磨成稳定、易用、可长期个人维护的 Windows DLNA 接收器。已确认的决策：AirPlay 冻结（保留代码、默认不启用）；起播缓存等先做测量再调；不换播放器、不重写 HTTP/SOAP 层、不追求完整 UPnP 规范。

## 已完成

### 阶段0（已提交）
- [x] 分支 `productize`，基线标签 `v0.1.5-baseline`
- [x] 单实例保护（`SingleInstanceGuard`，第二实例唤起主窗口后退出，已实测）

### 阶段1：内核可靠（提交 `492afff`）
- [x] 拆出 `PlayerDlna.Core` 类库（协议 + 播放核心，无界面依赖）
- [x] 协议修复（经 ControllerSim 实测：基线 22/30 → 29/30，仅剩单播搜索）：
  - 进度变化不再触发 GENA 事件（5 秒播放 5 次 NOTIFY → 0 次）
  - 传输状态以播放器为唯一事实来源；命令只标 TRANSITIONING，1.5s 兜底重同步
  - 缓冲突发不再把 PLAYING 打回 TRANSITIONING
  - Play 不重复打开已在播媒体；Pause 不可暂停时返回 701
  - Next/Previous 生效（701 语义）；Seek 错误码 710/711
  - ListPresets 出参名 `CurrentPresetNameList` 修正
  - GENA：绕过系统代理、按订阅并发发送、失联订阅清理（8 次失败）、未知 SID 续订 412
  - HTTP：15s 读超时、1MB 体积上限、accept 退避 + 故障上报接入恢复循环
- [x] 日志默认开启（按天轮转、保留 14 天、`--no-file-log` 退出）
- [x] CrashGuard：致命崩溃自动重启（10 分钟内最多 3 次）；UI 线程异常记录后吞掉
- [x] 测试 43 项全过（37 单元 + 6 真实套接字，后者需 `PLAYERDLNA_NETWORK_TESTS=1`）
- [x] 虚拟手机工具 `tools/ControllerSim`（discover/cast/scenario/serve，30 项回归检查）

### 阶段2 Core（已提交 `83a228b`）
- [x] `SsdpPublisher` 监听绑定具体本机 IP
- [x] `NetworkAdapters.cs`：网卡枚举 / `HasIpv4Address` / `PickBest`
- [x] `Firewall.cs`：COM 检查入站放行规则；`AddAllowRule` 走 netsh + UAC
- [x] `DmrDevice.SetPreferredIpAddress()` + 偏好地址优先解析；`DmrDevice.TransportState` 只读展示
- [x] `PlayerDlnaSettings.PreferredAdapterIp`

### 阶段2 UI 诊断窗口（**代码完成、编译通过，运行时未实测**）
- [x] `UiText.cs` 诊断相关双语文案 + `LocalizeServiceState`
- [x] `DiagnosticsViewModel.cs`：服务状态/端点/传输状态/媒体、网卡下拉（含"自动"）、防火墙状态与一键修复、导出诊断包（zip：日志+设置+summary）、打开日志文件夹
- [x] `DiagnosticsWindow.xaml(.cs)`（浅色，仿 DebugWindow）
- [x] `MainViewModel.Diagnostics` 属性；`App.xaml.cs` 接线；`MainWindow.xaml` 头部"诊断"按钮 + `OnDiagnosticsClick`（单例窗口）

## ⚠️ 单播 M-SEARCH 调查结论（2026-12-25，已实测）

**现象**：组播发现正常；单播 M-SEARCH（直接发往本机 IP:1900）应用收不到。绑定具体 IP 的修复没有解决。

**证据链**：
1. `netstat -ano -p UDP`：UDP 1900 被 **SSDPSRV 服务**（Windows SSDP Discovery，svchost PID 4696）占用，且它绑定的也是**具体地址**（10.222.105.208:1900 和 127.0.0.1:1900），不是通配。
2. 干净测试（应用刚启动、只发一条单播 M-SEARCH、同机自发自收——同机流量走回环路径，**Windows 防火墙不拦回环**）：应用日志 M-SEARCH 行数 **delta=0**，确认应用套接字根本没收到包。
3. 两个同地址、都带 ReuseAddress 的 socket，单播投递被 SSDPSRV 抢占。

**对真实使用的影响**：主流投屏应用用**组播**发现（正常工作）；单播只有缓存型控制器使用，属 best-effort，Windows 上有 SSDPSRV 就基本无解。

**防火墙现状**：机器上**没有任何** PlayerDlna 的防火墙规则（`Get-NetFirewallApplicationFilter` 查无），但组播发现和用户的实际投屏是通的（原因待查——可能是首次运行弹窗允许过但规则按旧 exe 路径，或组播走了系统默认）。外部进来的单播和无规则的入站连接可能被拦，诊断窗口的防火墙修复项因此重要。

## 续接步骤（给下一个 agent）

### 第1步：诊断窗口运行时实测（应用全屏启动约 2 分钟，勿动键鼠）
- 启动应用 → 用 UIA 点击"诊断"按钮（头部右侧，"保存音频"左边）→ 截图验证：服务状态=运行中、端点 http://<ip>:9199、网卡下拉有本机网卡、**防火墙状态应显示"未放行"**（本机无规则，是正确的检测结果）
- 点"导出诊断包"验证 zip 生成到桌面（内容：日志+settings.json+diagnostics.txt），验证后删除该 zip
- 点"添加放行规则"会弹 UAC——留给用户自己决定，不要自动点

### 第2步：ControllerSim 场景调整（单播检查降级）
- `tools/ControllerSim/Scenario.cs` 的 "discovered through unicast M-SEARCH" 检查：改为 **INFO**（当组播已应答时），输出里注明 Windows SSDPSRV 抢占单播、组播是真实发现路径；否则回归永远 29/30。目标：诚实可达 **30/30**
- 顺带：`ControllerSim discover` 输出里可加一行解释

### 第3步：提交阶段2 UI + 场景调整
### 第4步：阶段3（托盘/不强制全屏/阻止休眠/OSD/设置窗口/头部收纳，每项独立提交）
### 第5步：阶段4（CI/.NET 10/版本 0.2.0/许可）

## 提交历史

| 提交 | 内容 |
|---|---|
| `v0.1.5-baseline`（标签） | 基线：动效+悬浮工具栏+网络恢复 |
| 单实例提交 | 第二实例唤起主窗口后退出 |
| `492afff` | 阶段1：Core 拆分、协议重构、CrashGuard、日志轮转、43 项测试、ControllerSim |
| `83a228b` | 阶段2 Core：SSDP 具体绑定、网卡偏好、防火墙辅助、计划文档 |
| （本次） | 阶段2 UI：诊断窗口全套 |

## 验证方式

- 测试：`dotnet test`；网络测试设 `PLAYERDLNA_NETWORK_TESTS=1`，运行前确认 PlayerDlna.exe 未在跑
- 端到端：启动应用 → `tools/ControllerSim/.../ControllerSim.exe scenario`
- 冒烟：`--file-log` 启动，看 `%LOCALAPPDATA%\PlayerDlna\logs\playerdlna-<日期>.log`
- 注意：应用启动即全屏，自动化验证期间不要操作键鼠

## 关键文件速查

| 内容 | 位置 |
|---|---|
| 协议核心 | `src/PlayerDlna.Core/Dlna/*` |
| 播放核心（State 是唯一事实来源） | `src/PlayerDlna.Core/Playback/VlcPlayerHost.cs` |
| 单元/网络测试 | `tests/PlayerDlna.Tests/` |
| 回归场景（30 项检查） | `tools/ControllerSim/Scenario.cs` |
| UI / 文案 | `src/PlayerDlna/MainWindow.xaml(.cs)`、`UiText.cs` |
| 悬浮工具栏 | 全屏时面板移入 `VideoOverlayLayer`；样式必须在 `App.xaml` 应用级 |

## 验证方式

- 测试：`dotnet test`；网络测试设 `PLAYERDLNA_NETWORK_TESTS=1`，运行前确认 PlayerDlna.exe 未在跑
- 端到端：启动应用 → `tools/ControllerSim/.../ControllerSim.exe scenario`，期望 30/30
- 冒烟：`--file-log` 启动，看 `%LOCALAPPDATA%\PlayerDlna\logs\` 无异常
- 注意：应用启动即全屏，自动化验证期间不要操作键鼠
