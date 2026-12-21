namespace WinSwitcher.Models;

/// <summary>
/// 别名/槽位绑定到窗口的记录。保存 PID 与标题快照用于校验，
/// 防止窗口关闭后 HWND 被系统复用导致误激活。
/// </summary>
public sealed record Binding(
    nint Handle,
    int Pid,
    string TitleSnapshot);
