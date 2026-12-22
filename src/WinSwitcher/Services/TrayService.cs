using System.Drawing;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Interop;
using WinSwitcher.Native;
using WinSwitcher.Views;
using WpfContextMenuService = System.Windows.Controls.ContextMenuService;
using WpfPlacementMode = System.Windows.Controls.Primitives.PlacementMode;

namespace WinSwitcher.Services;

/// <summary>系统托盘图标与右键菜单（浅色简洁 WPF 菜单）。</summary>
public sealed class TrayService : IDisposable
{
    private readonly NotifyIcon _icon;
    private readonly TrayMenu _menu;
    private readonly Window _anchor;        // 隐藏的 WPF 窗口，作为菜单的 PlacementTarget
    private readonly IntPtr _iconHandle;    // GetHicon 产生的原生句柄，需在 Dispose 时释放（审查 #12）
    private IntPtr _foregroundBeforeMenu;   // 打开右键菜单前的前台窗口，关闭后恢复（审查 #8）

    public event Action? ShowRequested;
    public event Action? SettingsRequested;
    public event Action? FileAliasesRequested;
    public event Action? ExitRequested;

    public TrayService()
    {
        _menu = new TrayMenu();
        _menu.ShowRequested += (_, _) => ShowRequested?.Invoke();
        _menu.SettingsRequested += (_, _) => SettingsRequested?.Invoke();
        _menu.FileAliasesRequested += (_, _) => FileAliasesRequested?.Invoke();
        _menu.ExitRequested += (_, _) => ExitRequested?.Invoke();
        _menu.Closed += (_, _) => RestoreFocusAfterMenu();

        // 托盘图标是 WinForms 的，右键弹出 WPF ContextMenu 时应用没有焦点上下文，
        // 导致点击外部无法关闭菜单。用一个隐藏 WPF 窗口作 PlacementTarget，
        // 让菜单进入正常的焦点链，点击外部即可自动关闭。
        _anchor = new Window
        {
            Width = 1,
            Height = 1,
            WindowStyle = WindowStyle.None,
            ShowInTaskbar = false,
            ShowActivated = false, // 启动/自启时不抢占前台焦点（审查 #8）
            AllowsTransparency = true,
            Background = null,
            Left = -100,
            Top = -100
        };
        // 设为工具窗：激活它建立焦点链时不会污染 Alt+Tab 切换序列（与输入框同样的坑）
        _anchor.SourceInitialized += (_, _) =>
        {
            nint hwnd = new WindowInteropHelper(_anchor).Handle;
            int ex = NativeMethods.GetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE);
            ex |= NativeMethods.WS_EX_TOOLWINDOW;
            ex &= ~NativeMethods.WS_EX_APPWINDOW;
            NativeMethods.SetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE, ex);
        };
        _anchor.Show();              // 需要句柄与视觉树，Show 后保持在屏幕外
        _anchor.Left = -100;
        _anchor.Top = -100;
        WpfContextMenuService.SetPlacementTarget(_menu, _anchor);
        WpfContextMenuService.SetPlacement(_menu, WpfPlacementMode.MousePoint);

        _icon = new NotifyIcon
        {
            Text = "WinSwitcher",
            Icon = CreateDefaultIcon(out _iconHandle),
            Visible = true
        };
        _icon.MouseDown += Icon_MouseDown;
        _icon.DoubleClick += (_, _) => ShowRequested?.Invoke();
    }

    private void Icon_MouseDown(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Right)
            return;

        // 记录打开菜单前的前台窗口，菜单关闭后把焦点还给它，避免停在不可见的 anchor 上
        _foregroundBeforeMenu = NativeMethods.GetForegroundWindow();
        // 让 anchor 获得焦点上下文，菜单才能响应"点击外部关闭"
        _anchor.Activate();
        _menu.IsOpen = true;
    }

    /// <summary>菜单关闭后：若焦点停在不可见的 anchor 上，恢复打开菜单前的前台窗口。</summary>
    private void RestoreFocusAfterMenu()
    {
        try
        {
            nint anchorHwnd = new WindowInteropHelper(_anchor).Handle;
            if (NativeMethods.GetForegroundWindow() != anchorHwnd)
                return; // 焦点已自然回到别处，不抢
            if (_foregroundBeforeMenu != IntPtr.Zero && _foregroundBeforeMenu != anchorHwnd
                && NativeMethods.IsWindow(_foregroundBeforeMenu))
                NativeMethods.SetForegroundWindow(_foregroundBeforeMenu);
        }
        catch { /* 忽略 */ }
    }

    public void Notify(string message)
    {
        _icon.ShowBalloonTip(3000, "WinSwitcher", message, ToolTipIcon.Warning);
    }

    private static Icon CreateDefaultIcon(out IntPtr hicon)
    {
        // 生成一个简单的 16x16 图标作为占位（正式版可替换为资源图标）
        using var bmp = new Bitmap(16, 16);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Transparent);
            using var brush = new SolidBrush(Color.FromArgb(255, 79, 195, 247));
            g.FillEllipse(brush, 2, 2, 12, 12);
        }
        hicon = bmp.GetHicon();
        return Icon.FromHandle(hicon);
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
        _menu.IsOpen = false;
        _anchor.Close();
        // NotifyIcon 释放后再销毁原生 HICON，避免句柄被占用
        if (_iconHandle != IntPtr.Zero)
            NativeMethods.DestroyIcon(_iconHandle);
    }
}
