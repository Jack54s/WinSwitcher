namespace WinSwitcher.Models;

/// <summary>
/// 别名/槽位绑定到窗口的记录。
/// 用 HWND + PID + 进程启动时间三重校验防止窗口关闭后 HWND/PID 被复用导致误激活；
/// 标题仅作展示，不参与有效性判断（窗口标题会随标签页、目录、编辑状态频繁变化）。
/// </summary>
public sealed record Binding(
    nint Handle,
    int Pid,
    string TitleSnapshot,   // 展示用，不参与校验
    long ProcessStartTicks);
