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

### 阶段2 Core（**已写完、未提交**，Core 编译通过）
- [x] `SsdpPublisher` 监听绑定具体本机 IP（修单播搜索：Windows SSDP 服务也占 1900，通配绑定不可靠）
- [x] `NetworkAdapters.cs`：网卡枚举 / `HasIpv4Address` / `PickBest`
- [x] `Firewall.cs`：COM 检查入站放行规则；`AddAllowRule` 走 netsh + UAC
- [x] `DmrDevice.SetPreferredIpAddress()` + 偏好地址优先解析
- [x] `PlayerDlnaSettings.PreferredAdapterIp`

## 续接步骤

### 第1步：验证并提交阶段2 Core
1. `dotnet build PlayerDlna.sln`
2. `dotnet test`；`PLAYERDLNA_NETWORK_TESTS=1 dotnet test`（先确认 PlayerDlna.exe 未运行）
3. 提交（要点：单播修复原理、网卡偏好、防火墙辅助类）

### 第2步：阶段2 UI——诊断窗口
- `UiText.cs` 增加双语键：Diagnostics/DiagnosticsTitle/FirewallLabel/FirewallOk/FirewallBlocked/FirewallFix/AdapterLabel/AdapterAuto/ServiceLabel/AddressLabel/TransportLabel/MediaLabel/ExportDiagnostics/OpenLogFolder/Exported
- 新建 `DiagnosticsViewModel.cs`：持有 DmrDevice/VlcPlayerHost/AppSettingsStore/FileLog/日志回调；属性 ServiceState、Endpoint、网卡下拉（Ip=null 表示自动）、FirewallOk、CurrentUrl、PlayerState；命令 ApplyAdapter / FixFirewall / OpenLogFolder / ExportDiagnostics（ZipFile 打包 logs + settings.json + summary.txt 到桌面，explorer /select）
- 新建 `DiagnosticsWindow.xaml(.cs)`，风格仿 DebugWindow（浅色 #F2F2F2）
- `App.xaml.cs`：创建后挂到 `MainViewModel.Diagnostics`；`MainWindow.xaml` 头部"保存音频"旁加"诊断"按钮

### 第3步：阶段2 验证与提交
- ControllerSim scenario 应达 30/30（单播转绿）
- 实测诊断窗口：防火墙状态、网卡切换重建、导出 zip
- 提交

### 第4步：阶段3 日常好用（每项独立提交）
- [ ] 托盘常驻 + 关闭到托盘（设置项）
- [ ] 启动不强制全屏；"投屏自动全屏"选项
- [ ] 投屏阻止休眠（SetThreadExecutionState）
- [ ] 播放结束/失败 OSD 提示
- [ ] 设置窗口 + 持久化（设备名/音量/窗口/启动行为）
- [ ] 头部收纳（作者链接移入"关于"）

### 第5步：阶段4 长期维护
- [ ] GitHub Actions CI（网络测试在 CI 可能因无多播失败，需处理）
- [ ] 升级 net10.0-windows（本机 SDK 10.0.400；验证 LibVLCSharp 兼容）
- [ ] 版本 0.2.0；README/IMPLEMENTATION 更新
- [ ] 许可梳理（UxPlay GPL 冻结不随默认包分发）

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
