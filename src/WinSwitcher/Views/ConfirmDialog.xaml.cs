using System.Windows;
using System.Windows.Input;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace WinSwitcher.Views;

/// <summary>
/// 与 WinSwitcher 深色圆角风格统一的确认对话框，替代系统 MessageBox。
/// 用于「别名已存在，是否覆盖」等场景；Enter=确认、Esc=取消，默认焦点在「取消」避免误覆盖。
/// </summary>
public partial class ConfirmDialog : Window
{
    private ConfirmDialog(Window owner, string title, string message, string confirmText, string cancelText)
    {
        Owner = owner;
        InitializeComponent();
        TitleText.Text = title;
        MessageText.Text = message;
        ConfirmButton.Content = confirmText;
        CancelButton.Content = cancelText;
        PreviewKeyDown += ConfirmDialog_PreviewKeyDown;
        Loaded += (_, _) => Keyboard.Focus(CancelButton);
    }

    /// <summary>模态显示，返回 true 表示用户点了确认按钮。</summary>
    public static bool Show(Window owner, string title, string message,
                            string confirmText = "覆盖", string cancelText = "取消")
    {
        var dlg = new ConfirmDialog(owner, title, message, confirmText, cancelText);
        return dlg.ShowDialog() == true;
    }

    private void ConfirmDialog_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            DialogResult = false;
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            DialogResult = true;
            e.Handled = true;
        }
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private void ConfirmButton_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
