using System.Globalization;
using PlayerDlna.Dlna;

namespace PlayerDlna;

internal static class UiText
{
    private static bool UseSimplifiedChinese =>
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("zh", StringComparison.OrdinalIgnoreCase);

    public static string AppTitle => UseSimplifiedChinese
        ? $"PlayerDlna {ApplicationInfo.Version} - DLNA 接收器"
        : $"PlayerDlna {ApplicationInfo.Version} - DLNA Receiver";

    public static string Device => UseSimplifiedChinese ? "设备" : "Device";
    public static string NameLabel => UseSimplifiedChinese ? "名称: " : "Name: ";
    public static string StatusLabel => UseSimplifiedChinese ? "状态: " : "Status: ";
    public static string OfficialSite => UseSimplifiedChinese ? "官网" : "Website";
    public static string OfficialSiteMissing => UseSimplifiedChinese
        ? "未找到官网页面 (website\\index.html)"
        : "Website page not found (website\\index.html)";
    public static string OfficialSiteOpenFailed(string message) => UseSimplifiedChinese
        ? $"官网打开失败: {message}"
        : $"Could not open the website: {message}";
    public static string Play => UseSimplifiedChinese ? "播放" : "Play";
    public static string Pause => UseSimplifiedChinese ? "暂停" : "Pause";
    public static string PlayShortcutHint => UseSimplifiedChinese ? "播放 (空格)" : "Play (Space)";
    public static string PauseShortcutHint => UseSimplifiedChinese ? "暂停 (空格)" : "Pause (Space)";
    public static string PlayPauseAction => UseSimplifiedChinese ? "播放 / 暂停 (空格)" : "Play / Pause (Space)";
    public static string Stop => UseSimplifiedChinese ? "停止" : "Stop";
    public static string Volume => UseSimplifiedChinese ? "音量" : "Volume";
    public static string PlaybackSliderHint => UseSimplifiedChinese
        ? "拖动或按 ← / → 调整进度 (±10秒，支持长按)"
        : "Drag or press Left / Right to seek (±10s, hold to repeat)";
    public static string VolumeSliderHint => UseSimplifiedChinese
        ? "拖动或按 ↑ / ↓ 调整音量 (±5%)"
        : "Drag or press Up / Down to adjust volume (±5%)";
    public static string PlayerFullscreen => UseSimplifiedChinese ? "播放器全屏" : "Player Fullscreen";
    public static string PlayerFullscreenShortcutHint => UseSimplifiedChinese
        ? "播放器全屏 (F11 / Esc)"
        : "Player Fullscreen (F11 / Esc)";
    public static string OsdPlaying => UseSimplifiedChinese ? "继续播放" : "Playing";
    public static string OsdPaused => UseSimplifiedChinese ? "已暂停" : "Paused";
    public static string OsdNoMedia => UseSimplifiedChinese ? "暂无可播放媒体" : "No media loaded";
    public static string OsdSeekUnsupported => UseSimplifiedChinese ? "当前媒体不支持进度调节" : "Seeking not supported";
    public static string OsdAtStart => UseSimplifiedChinese ? "已到开头  0:00:00" : "At start  0:00:00";
    public static string OsdAtEnd(string durationText) => UseSimplifiedChinese
        ? $"已到末尾  {durationText}"
        : $"At end  {durationText}";
    public static string OsdSeekForward(long deltaSeconds, string positionText, string durationText) => UseSimplifiedChinese
        ? $"快进 +{deltaSeconds}s  ({positionText} / {durationText})"
        : $"Forward +{deltaSeconds}s  ({positionText} / {durationText})";
    public static string OsdSeekBackward(long deltaSeconds, string positionText, string durationText) => UseSimplifiedChinese
        ? $"快退 -{deltaSeconds}s  ({positionText} / {durationText})"
        : $"Rewind -{deltaSeconds}s  ({positionText} / {durationText})";
    public static string OsdVolume(int volume) => UseSimplifiedChinese
        ? (volume == 0 ? "静音 (0%)" : $"音量 {volume}%")
        : (volume == 0 ? "Muted (0%)" : $"Volume {volume}%");
    public static string OsdEnterFullscreen => UseSimplifiedChinese ? "已进入全屏 (按 Esc 退出)" : "Fullscreen (Press Esc to exit)";
    public static string OsdExitFullscreen => UseSimplifiedChinese ? "已退出全屏" : "Exited fullscreen";
    public static string MinimizeWindow => UseSimplifiedChinese ? "最小化" : "Minimize";
    public static string MaximizeWindow => UseSimplifiedChinese ? "最大化" : "Maximize";
    public static string RestoreWindow => UseSimplifiedChinese ? "还原" : "Restore";
    public static string CloseWindow => UseSimplifiedChinese ? "关闭" : "Close";
    public static string WelcomeTitle => UseSimplifiedChinese ? "欢迎使用 PlayerDlna" : "Welcome to PlayerDlna";
    public static string WelcomeSubtitlePrefix => UseSimplifiedChinese
        ? "请在手机、平板或电脑的投屏列表中选择 "
        : "Select ";
    public static string WelcomeSubtitleSuffix => UseSimplifiedChinese
        ? " 开始投屏播放"
        : " in your device's cast menu to start playing";
    public static string WelcomeDlnaOnlyHint => UseSimplifiedChinese
        ? "支持 DLNA 无线投屏"
        : "Supports DLNA casting";
    public static string WelcomeHoverTip => UseSimplifiedChinese
        ? "信息与控制栏常驻  ·  按 F11 切换全屏"
        : "The bars always stay visible  ·  Press F11 to toggle fullscreen";
    public static string WelcomeFullscreenTip => UseSimplifiedChinese
        ? "鼠标移至顶部或底部可呼出控制栏  ·  按 Esc 或 F11 退出全屏"
        : "Move cursor to top or bottom edge for controls  ·  Press Esc or F11 to exit fullscreen";
    public static string WelcomeShortcutTip => UseSimplifiedChinese
        ? "快捷键: 空格 播放/暂停  ·  ←/→ 快退/快进 10 秒(可长按)  ·  ↑/↓ 音量 ±5%"
        : "Shortcuts: Space Play/Pause  ·  Left/Right Seek ±10s (hold)  ·  Up/Down Volume ±5%";
    public static string StartingServices => UseSimplifiedChinese ? "正在启动服务..." : "Starting services...";
    public static string WaitingForNetwork => UseSimplifiedChinese ? "等待网络恢复..." : "Waiting for network...";
    public static string StreamUrl => UseSimplifiedChinese ? "媒体地址" : "Stream URL";
    public static string Metadata => UseSimplifiedChinese ? "元数据" : "Metadata";
    public static string Log => UseSimplifiedChinese ? "日志" : "Log";

    public static string NotStarted => UseSimplifiedChinese ? "未启动" : "Not started";
    public static string WaitingForConnection => UseSimplifiedChinese ? "等待连接" : "Waiting for connection";
    public static string StartFailed => UseSimplifiedChinese ? "启动失败" : "Start failed";
    public static string StreamUrlReceived => UseSimplifiedChinese ? "已收到媒体地址" : "Stream URL received";
    public static string Playing => UseSimplifiedChinese ? "播放中" : "Playing";
    public static string Stopped => UseSimplifiedChinese ? "已停止" : "Stopped";
    public static string Paused => UseSimplifiedChinese ? "已暂停" : "Paused";
    public static string Opening => UseSimplifiedChinese ? "正在打开" : "Opening";
    public static string Buffering => UseSimplifiedChinese ? "正在缓冲" : "Buffering";
    public static string Ended => UseSimplifiedChinese ? "播放结束" : "Ended";
    public static string PlaybackError => UseSimplifiedChinese ? "播放错误" : "Playback error";
    public static string Running => UseSimplifiedChinese ? "运行中" : "Running";
    public static string NotFound => UseSimplifiedChinese ? "未找到" : "Not found";

    public static string Diagnostics => UseSimplifiedChinese ? "诊断" : "Diagnostics";
    public static string Settings => UseSimplifiedChinese ? "设置" : "Settings";
    public static string SettingsTitle => UseSimplifiedChinese
        ? $"PlayerDlna {ApplicationInfo.Version} - 设置"
        : $"PlayerDlna {ApplicationInfo.Version} - Settings";
    public static string SettingsPlaybackProfile => UseSimplifiedChinese ? "起播速度" : "Startup speed";
    public static string SettingsPlaybackProfileHint => UseSimplifiedChinese
        ? "切换后对下一次投屏生效。"
        : "Takes effect on the next cast.";
    public static string SettingsProfileStable => UseSimplifiedChinese
        ? "稳定优先（默认，缓冲 5–8 秒）"
        : "Stable continuous (default, 5–8s cache)";
    public static string SettingsProfileFastStart => UseSimplifiedChinese
        ? "快速起播（缓冲 1 秒，弱网可能更易卡顿）"
        : "Fast start (1s cache, may stutter on weak networks)";
    public static string SettingsRememberedVolume => UseSimplifiedChinese ? "已记住音量" : "Remembered volume";
    public static string SettingsBadgeLive => UseSimplifiedChinese ? "实时持久化" : "Saved instantly";
    public static string SettingsGeneral => UseSimplifiedChinese ? "通用" : "General";
    public static string AutoStart => UseSimplifiedChinese ? "开机自启" : "Run at startup";
    public static string TrayMode => UseSimplifiedChinese ? "托盘模式" : "Tray mode";
    public static string TrayModeHint => UseSimplifiedChinese
        ? "开启后关闭窗口缩到托盘继续运行；投屏开始时自动显示窗口，结束后自动收起。"
        : "Closing the window keeps the app running in the tray; the window appears while casting.";
    public static string TrayTooltip => UseSimplifiedChinese ? "轻映 PlayerDlna" : "PlayerDlna";
    public static string TrayShow => UseSimplifiedChinese ? "显示主窗口" : "Show main window";
    public static string TrayExit => UseSimplifiedChinese ? "退出" : "Exit";
    public static string DiagnosticsTitle => UseSimplifiedChinese
        ? $"PlayerDlna {ApplicationInfo.Version} - 诊断"
        : $"PlayerDlna {ApplicationInfo.Version} - Diagnostics";
    public static string DiagnosticsService => UseSimplifiedChinese ? "服务" : "Service";
    public static string DiagnosticsEndpoint => UseSimplifiedChinese ? "监听地址" : "Listening at";
    public static string DiagnosticsTransport => UseSimplifiedChinese ? "传输状态" : "Transport state";
    public static string DiagnosticsMedia => UseSimplifiedChinese ? "当前媒体" : "Current media";
    public static string DiagnosticsDevice => UseSimplifiedChinese ? "设备名" : "Device name";
    public static string DiagnosticsPlayer => UseSimplifiedChinese ? "播放器状态" : "Player state";
    public static string DiagnosticsBadgeAutoRecover => UseSimplifiedChinese ? "自动恢复已启用" : "Auto-recovery enabled";
    public static string DiagnosticsFirewall => UseSimplifiedChinese ? "防火墙" : "Firewall";
    public static string FirewallOk => UseSimplifiedChinese
        ? "已放行本程序的入站连接。"
        : "Inbound connections for this app are allowed.";
    public static string FirewallBlocked => UseSimplifiedChinese
        ? "未放行本程序，手机可能无法投屏。点击下方按钮修复（需要一次管理员确认）。"
        : "Inbound connections are blocked; phones may not reach the renderer. Use the button below to fix it (one admin confirmation).";
    public static string FirewallFix => UseSimplifiedChinese ? "添加放行规则" : "Add firewall rule";
    public static string DiagnosticsExport => UseSimplifiedChinese ? "导出诊断包" : "Export diagnostics";
    public static string DiagnosticsOpenLogs => UseSimplifiedChinese ? "打开日志文件夹" : "Open log folder";
    public static string DiagnosticsRefresh => UseSimplifiedChinese ? "刷新" : "Refresh";
    public static string DiagnosticsExported(string path) => UseSimplifiedChinese
        ? $"已导出: {path}"
        : $"Exported: {path}";

    public static string LocalizeServiceState(DmrServiceState state) => state switch
    {
        DmrServiceState.Ready => Running,
        DmrServiceState.WaitingForNetwork => WaitingForNetwork,
        _ => NotStarted
    };
}
