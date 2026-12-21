using System.Drawing;
using System.Windows.Forms;

namespace WinSwitcher.Services;

/// <summary>系统托盘图标与右键菜单（显示 / 退出）。</summary>
public sealed class TrayService : IDisposable
{
    private readonly NotifyIcon _icon;
    private readonly ContextMenuStrip _menu;

    public event Action? ShowRequested;
    public event Action? SettingsRequested;
    public event Action? ExitRequested;

    public TrayService()
    {
        _menu = new ContextMenuStrip();
        _menu.Items.Add("显示", null, (_, _) => ShowRequested?.Invoke());
        _menu.Items.Add("设置…", null, (_, _) => SettingsRequested?.Invoke());
        _menu.Items.Add("退出", null, (_, _) => ExitRequested?.Invoke());

        _icon = new NotifyIcon
        {
            Text = "WinSwitcher",
            Icon = CreateDefaultIcon(),
            ContextMenuStrip = _menu,
            Visible = true
        };
        _icon.DoubleClick += (_, _) => ShowRequested?.Invoke();
    }

    public void Notify(string message)
    {
        _icon.ShowBalloonTip(3000, "WinSwitcher", message, ToolTipIcon.Warning);
    }

    private static Icon CreateDefaultIcon()
    {
        // 生成一个简单的 16x16 图标作为占位（正式版可替换为资源图标）
        using var bmp = new Bitmap(16, 16);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Transparent);
            using var brush = new SolidBrush(Color.FromArgb(255, 79, 195, 247));
            g.FillEllipse(brush, 2, 2, 12, 12);
        }
        return Icon.FromHandle(bmp.GetHicon());
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
        _menu.Dispose();
    }
}
