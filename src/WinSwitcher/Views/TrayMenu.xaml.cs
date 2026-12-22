using System.Windows;
using System.Windows.Controls;

namespace WinSwitcher.Views;

/// <summary>系统托盘右键菜单（深色 WPF 风格，与候选框统一）。</summary>
public partial class TrayMenu : ContextMenu
{
    public event RoutedEventHandler? ShowRequested;
    public event RoutedEventHandler? SettingsRequested;
    public event RoutedEventHandler? FileAliasesRequested;
    public event RoutedEventHandler? ExitRequested;

    public TrayMenu()
    {
        InitializeComponent();
    }

    private void ShowItem_Click(object sender, RoutedEventArgs e) => ShowRequested?.Invoke(this, e);
    private void SettingsItem_Click(object sender, RoutedEventArgs e) => SettingsRequested?.Invoke(this, e);
    private void FileAliasesItem_Click(object sender, RoutedEventArgs e) => FileAliasesRequested?.Invoke(this, e);
    private void ExitItem_Click(object sender, RoutedEventArgs e) => ExitRequested?.Invoke(this, e);
}
