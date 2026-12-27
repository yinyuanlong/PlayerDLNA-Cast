# PlayerDlna 产品化改造——计划

> 路线图与续接点记录。每完成一步更新勾选状态；中途中断时以下内容即为交接说明。

## 决策与分工（2026-12-25 重排，2026-12-26 更新）

- **范围收敛**：核心稳定性已完成并经实际投屏确认。
- **分工**：agent 只写代码并提交；**构建、测试、功能验证全部由用户执行**。
- **新增方向**（2026-12-26）：以产品页设计图为准还原 UI；网络处理简化为两态。
- **不变的原则**：不换播放器、不重写 HTTP/SOAP 层、不追求完整 UPnP 规范。启动即全屏是产品特性，保留。

## 已完成

### 阶段0（已提交）
- [x] 分支 `productize`，基线标签 `v0.1.5-baseline`
- [x] 单实例保护（`SingleInstanceGuard`）

### 阶段1：内核可靠（提交 `492afff`）
- [x] 拆出 `PlayerDlna.Core` 类库（协议 + 播放核心，无界面依赖）
- [x] 协议修复（ControllerSim 实测：基线 22/30 → 29/30，仅剩单播搜索）
  - 进度变化不再触发 GENA 事件；传输状态以播放器为唯一事实来源（1.5s 兜底重同步）
  - 缓冲突发不再把 PLAYING 打回 TRANSITIONING；Play 不重复打开已在播媒体；Pause 不可暂停时返回 701
  - Next/Previous 生效；Seek 错误码 710/711；ListPresets 出参名修正
  - GENA：绕过系统代理、按订阅并发发送、失联订阅清理、未知 SID 续订 412
  - HTTP：15s 读超时、1MB 体积上限、accept 退避 + 故障上报
- [x] 日志默认开启（按天轮转、保留 14 天）；CrashGuard 崩溃兜底
- [x] 测试 43 项全过（37 单元 + 6 真实套接字，后者需 `PLAYERDLNA_NETWORK_TESTS=1`）
- [x] 虚拟手机工具 `tools/ControllerSim`（discover/cast/scenario/serve）
- [x] 用户确认：真实手机投屏正常；全屏悬浮工具栏正常

### 阶段2（提交 `83a228b`、`b0c3690`）
- [x] Core：SSDP 监听绑定具体 IP、`NetworkAdapters`、`Firewall` 辅助、网卡偏好（`SetPreferredIpAddress`）——其中网卡偏好与 `NetworkAdapters` 已在 `99c0b0e` 移除
- [x] UI：诊断窗口（服务状态/端点/网卡下拉/防火墙检测与修复/导出诊断包）。运行时未实测——按用户意见不处理。网卡下拉已在 `99c0b0e` 移除。

## 已知结论

**单播 M-SEARCH 收不到**（已实测，不处理）：Windows 的 SSDPSRV 服务在 UDP 1900 上持有同一具体地址并抢走单播投递；同机自发自收也到不了本应用。组播发现（真实控制器使用的路径）正常。因此 ControllerSim 回归稳定为 **29/30**。

## 当前计划（按优先级）

> 分工：agent 只写代码并提交；**构建、测试、功能验证全部由用户执行**。以下第 1–5 步代码已入库；第 1–5 步已整体编译通过（0 错误），尚未经运行验证。

### 第1步：音量记忆（P1）— 已入库 `3b1980b`，待用户验证
- [x] `AppSettingsStore`：`PlayerDlnaSettings.Volume`（默认 80，读取时钳制 0–100）；新增加锁的 `Update(Action<PlayerDlnaSettings>)`；现有两处「读后写」（保存音频目录、诊断窗口网卡）改用它
- [x] `VlcPlayerHost` 构造函数接受初始音量
- [x] `App.xaml.cs`：先建设置存储再用保存的音量创建播放器；`VolumeChanged` 时延迟 500ms 保存、退出时立即写盘；启动时把音量同步给 DLNA 服务

### 第2步：起播速度选项 + 设置窗口（P1）— 已入库 `3b1980b`，待用户验证
- [x] `PlaybackProfile` 增加 `FastStart`（默认仍为 `StableContinuous`，现有行为不变）；`GetProfileOptions`：稳定优先 = 现有参数（缓冲 5–8 秒），快速起播 = `network-caching=1000` + `live-caching=1000`
- [x] `PlayerDlnaSettings.PlaybackProfile`（JSON 存名称，未知值回落默认）
- [x] 新建 `SettingsViewModel.cs`、`SettingsWindow.xaml(.cs)`；主窗口头部「诊断」左侧加「设置」按钮（单例窗口）
- [x] 设置窗口内容（刻意最小）：起播速度下拉二选一（下一次投屏生效）；已记住音量的只读显示

### 第3步：升级 .NET 10（P2）— 已入库 `0482cf8`，待用户验证
- [x] 前置：本机已装 .NET 10 桌面运行时 10.0.11
- [x] 四个 csproj 的目标框架（应用/Core/测试 → `net10.0-windows`，ControllerSim → `net10.0`），依赖版本不动
- 已知影响：输出目录变为 `net10.0-windows`，设置文件随之换位置

### 第4步：按产品页还原 UI（P1）— 已入库 `d54a5fc`，待用户验证
以 `website/index.html`（提交 `106406c`）的设计图为准，改动尽量小：
- [x] 设置窗口：深色舞台底 `#10141C` + 卡片（`#181C24` 底、`#2C3546` 边、圆角 12、内边距 18）；标题「设置」+ 右侧徽章「实时持久化」；深色下拉框（自绘模板）；底部「已记住音量 + 数值」字段；无按钮；高度随内容（`SizeToContent`）
- [x] 窗口标题栏用 DWM 深色模式（`DwmSetWindowAttribute` 属性 20），不支持的系统自动忽略
- [x] OSD 提示：播放时**画面水平垂直居中**（设计图是居中；页面文案写「顶部」与图矛盾，以图为准）；胶囊圆角、`#E0141820` 底、`#38FFFFFF` 描边、投影
- [x] 欢迎页（`IsEmptyScreen`）上提示条仍留在顶部——居中会盖住副标题；只加了一个样式触发器，没有代码逻辑
- [x] 顺带修正英文文案：快速起播的英文原写成 "less buffering on weak networks"，语义相反
- **不做**：顶部悬浮栏重排（设计图把设置/诊断/保存音频并入顶栏并去掉作者链接——牵动大）、欢迎页像素级微调、诊断窗口深色化（诊断窗口仍是浅色，与设置窗口风格不同）

### 第5步：网络两态简化（P1）— 已入库 `99c0b0e`，待用户验证
第一性原理，只保留两个状态，转换函数幂等（重复事件无副作用）：
- [x] `DmrDevice.EvaluateNetworkLocked`：**有网**且未运行 → 启动 HTTP + SSDP，状态 Ready；**无网** → 关闭全部套接字，状态 WaitingForNetwork
- [x] 系统报「断网」立即执行；报「恢复」时先检查网络（地址可能还没就绪）
- [x] 唯一的定时器：等待态每 5 秒探测一次（Wi-Fi 重连时系统常不发「恢复」事件，没有它可能永远等不到；探测不发包）
- [x] 删除：去抖、退避、最小重启间隔、地址变化重建、SSDP/HTTP 故障重建（`FaultDetected`）、网卡偏好（`SetPreferredIpAddress`、`NetworkAdapters.cs`、诊断窗口的网卡下拉、`PreferredAdapterIp` 设置项）
- **接受的行为变化**：Wi-Fi 漫游换 IP 但系统不报断网时，服务挂在旧地址直到下次断网事件；套接字故障（含睡眠唤醒后套接字失效）后不再自愈
- 保留：回调从不在锁内触发的队列机制、`Start/Stop` 接口、`ServiceStateChanged` 事件
- 测试：删「SSDP 故障重建」项，新增「重复信号不重启」「无恢复事件时靠探测重启」两项；已随解决方案编译通过，**未运行**

### 第6步：汇报 + 留给用户的功能测试清单

### 待用户验证清单（第1–5步）
- 断网恢复：关 Wi-Fi / 拔网线 → 界面变「等待网络恢复」、服务停止；恢复网络后 5 秒内手机能重新搜到设备
- 睡眠唤醒后手机是否还能搜到设备（本次删掉了自动重建，属于已知取舍；若不行，需要再加「唤醒后重启服务」）
- 诊断窗口：不再有网卡下拉；「导出诊断包」里的 diagnostics.txt 仍列出网卡
- 音量：分别用主界面滑块、↑↓、手机端调节，关闭重开后音量保持
- 起播速度：切到「快速起播」后投视频，对比起播时间和卡顿；再切回「稳定优先」
- 设置窗口：外观与产品页一致（深色卡片、徽章、深色下拉）；下拉能展开、能选中、选中值即时保存；改音量后重新打开，底部「已记住音量」跟着变；重复点击不产生第二个窗口
- 提示条：播放时按 ←/→、↑↓、空格，提示条出现在画面正中（全屏和窗口模式都试）；欢迎页上按 ↑↓，提示条在顶部且不遮挡文字
- .NET 10：整体使用（投屏、全屏悬浮栏、快捷键）

## 明确不做（用户决定）

启动不再全屏、诊断窗口/崩溃重启/悬浮栏的后续处理、阻止休眠、托盘与开机自启、单播搜索回归项调整、自动构建 CI、版本号与文档更新、许可梳理、头部作者链接收纳、AirPlay 正式停用。

**保留不排期**：播放结束/失败时的提示。

## 提交历史

| 提交 | 内容 |
|---|---|
| `v0.1.5-baseline`（标签） | 基线：动效 + 悬浮工具栏 + 网络恢复 |
| `b2cdc34` | 单实例保护 |
| `492afff` | 阶段1：Core 拆分、协议重构、CrashGuard、日志轮转、43 项测试、ControllerSim |
| `83a228b` | 阶段2 Core：SSDP 具体绑定、网卡偏好、防火墙辅助 |
| `b0c3690` | 阶段2 UI：诊断窗口 + 单播结论 |
| `876f79f` | 计划重排（只做三项） |
| `7ec3aba` | 移除误入库的 `.zcode/` 并加入忽略 |
| `3b1980b` | 音量记忆 + 起播速度选项 + 设置窗口 |
| `0482cf8` | 目标框架升级 .NET 10 |
| `106406c` | 产品页 `website/index.html` |
| `aaac4b1` | 计划文档：交接状态 + 两项方案 |
| `d54a5fc` | 第4步：设置窗口 + 提示条按产品页还原 |
| `5538290` | 计划文档：第4步已入库 |
| `99c0b0e` | 第5步：网络两态简化 |

## 验证方式

- 构建：`dotnet build PlayerDlna.sln`，要求 0 错误
- 测试：`dotnet test`；网络测试设 `PLAYERDLNA_NETWORK_TESTS=1`，运行前确认 PlayerDlna.exe 未在跑
- 回归：启动应用 → `tools/ControllerSim/.../ControllerSim.exe scenario`，期望 29/30（已知单播项失败）
- 冒烟：应用启动 → DLNA 就绪 → 正常退出；日志在 `%LOCALAPPDATA%\PlayerDlna\logs\playerdlna-<日期>.log`
- 应用启动即全屏，自动化验证期间不要操作键鼠

## 关键文件速查

| 内容 | 位置 |
|---|---|
| 协议核心 | `src/PlayerDlna.Core/Dlna/*` |
| 播放核心（State 是唯一事实来源） | `src/PlayerDlna.Core/Playback/VlcPlayerHost.cs` |
| 设置存储 | `src/PlayerDlna.Core/AppSettingsStore.cs` |
| 单元/网络测试 | `tests/PlayerDlna.Tests/` |
| 回归场景 | `tools/ControllerSim/Scenario.cs` |
| UI / 文案 | `src/PlayerDlna/MainWindow.xaml(.cs)`、`src/PlayerDlna/UiText.cs` |
| 悬浮工具栏 | 全屏时面板移入 `VideoOverlayLayer`；样式必须在 `App.xaml` 应用级 |
