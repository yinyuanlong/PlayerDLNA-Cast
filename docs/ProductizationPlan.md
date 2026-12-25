# PlayerDlna 产品化改造——计划

> 路线图与续接点记录。每完成一步更新勾选状态；中途中断时以下内容即为交接说明。

## 决策与分工（2026-12-25 重排）

- **范围收敛**：核心稳定性已完成并经实际投屏确认，只再做三项——音量记忆 + 设置窗口、起播速度选项、升级 .NET 10。
- **分工**：agent 只负责**编译通过 + 自动化冒烟**；具体功能测试由用户完成。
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
- [x] Core：SSDP 监听绑定具体 IP、`NetworkAdapters`、`Firewall` 辅助、网卡偏好（`SetPreferredIpAddress`）
- [x] UI：诊断窗口（服务状态/端点/网卡下拉/防火墙检测与修复/导出诊断包）。运行时未实测——按用户意见不处理。

## 已知结论

**单播 M-SEARCH 收不到**（已实测，不处理）：Windows 的 SSDPSRV 服务在 UDP 1900 上持有同一具体地址并抢走单播投递；同机自发自收也到不了本应用。组播发现（真实控制器使用的路径）正常。因此 ControllerSim 回归稳定为 **29/30**。

## 当前计划（按优先级）

### 第0步：更新本计划文件
- [x] 按新优先级重排

### 第1步：音量记忆（P1）
- [ ] `AppSettingsStore`：`PlayerDlnaSettings.Volume`（默认 80，读取时钳制 0–100）；新增加锁的 `Update(Action<PlayerDlnaSettings>)`；现有两处「读后写」（保存音频目录、诊断窗口网卡）改用它
- [ ] `VlcPlayerHost` 构造函数接受初始音量
- [ ] `App.xaml.cs`：先建设置存储再用保存的音量创建播放器；`VolumeChanged` 时延迟 500ms 保存、退出时立即写盘；启动时把音量同步给 DLNA 服务
- [ ] 构建 / 测试 / 冒烟 / 提交

### 第2步：起播速度选项 + 设置窗口（P1）
- [ ] `PlaybackProfile` 增加 `FastStart`（默认仍为 `StableContinuous`，现有行为不变）；`GetProfileOptions`：稳定优先 = 现有参数（缓冲 5–8 秒），快速起播 = `network-caching=1000` + `live-caching=1000`
- [ ] `PlayerDlnaSettings.PlaybackProfile`（JSON 存名称，未知值回落默认）
- [ ] 新建 `SettingsViewModel.cs`、`SettingsWindow.xaml(.cs)`；主窗口头部「诊断」左侧加「设置」按钮（单例窗口）
- [ ] 设置窗口内容（刻意最小）：起播速度下拉二选一（下一次投屏生效）；已记住音量的只读显示
- [ ] 构建 / 测试 / 冒烟 / 提交

### 第3步：升级 .NET 10（P2）
- [ ] 前置：确认本机装有 .NET 10 桌面运行时；没有则不自动安装、保持现状并报告
- [ ] 四个 csproj 的目标框架（应用/Core/测试 → `net10.0-windows`，ControllerSim → `net10.0`），依赖版本不动
- [ ] 重跑构建 / 测试 / 冒烟 / 提交
- 已知影响：输出目录变为 `net10.0-windows`，设置文件随之换位置

### 第4步：汇报 + 留给用户的功能测试清单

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
