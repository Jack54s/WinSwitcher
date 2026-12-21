using System.Windows.Media;

namespace WinSwitcher.Models;

/// <summary>一个顶层窗口的实时快照。</summary>
public sealed record WindowInfo(
    nint Handle,
    int Pid,
    string Title,
    string ProcessName,
    nint Monitor,
    ImageSource? Icon = null);
