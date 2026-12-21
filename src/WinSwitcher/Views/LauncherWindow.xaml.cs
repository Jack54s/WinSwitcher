using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using WinSwitcher.Models;
using WinSwitcher.Services;

namespace WinSwitcher.Views;

/// <summary>候选列表中的一行。</summary>
public sealed class CandidateItem
{
    public string Index { get; set; } = "";
    public string Title { get; set; } = "";
    public string ProcessName { get; set; } = "";
    public WindowInfo? Window { get; set; }
}

/// <summary>
/// 预创建常驻的悬浮输入框。按呼出键只做 Show + 定位 + 清空，保证毫秒级出现。
/// </summary>
public partial class LauncherWindow : Window
{
    private const int PageSize = 10;
    private List<WindowInfo> _all = new();
    private List<WindowInfo> _filtered = new();
    private int _page;

    public LauncherWindow()
    {
        InitializeComponent();
        Deactivated += (_, _) => Hide(); // 失焦自动隐藏
    }

    /// <summary>呼出：定位到鼠标所在显示器中心，清空输入，刷新候选，聚焦输入框。</summary>
    public void Popup()
    {
        var center = DisplayService.GetActiveMonitorCenterInDip();
        Left = center.X - Width / 2;
        Top = center.Y - Height / 2;

        InputBox.Clear();
        RefreshWindows();
        Show();
        Activate();
        Keyboard.Focus(InputBox);
        InputBox.Focus();
    }

    /// <summary>枚举窗口并重建候选列表。</summary>
    private void RefreshWindows()
    {
        _all = WindowEnumerator.Enumerate(Process.GetCurrentProcess().Id);
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        _filtered = SearchEngine.Filter(_all, InputBox.Text);
        _page = 0;
        RenderPage();
    }

    private void RenderPage()
    {
        int start = _page * PageSize;
        var pageItems = _filtered.Skip(start).Take(PageSize).ToList();

        var items = new List<CandidateItem>();
        for (int i = 0; i < pageItems.Count; i++)
        {
            int slot = i + 1;            // 1..10
            string key = slot == 10 ? "0" : slot.ToString();
            items.Add(new CandidateItem
            {
                Index = key,
                Title = pageItems[i].Title,
                ProcessName = pageItems[i].ProcessName,
                Window = pageItems[i]
            });
        }

        CandidateList.ItemsSource = items;
        CandidateList.SelectedIndex = items.Count > 0 ? 0 : -1;
    }

    private void InputBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void InputBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                Hide();
                e.Handled = true;
                break;

            case Key.Enter:
                ActivateSelected();
                e.Handled = true;
                break;

            case Key.OemMinus: // -
                PreviousPage();
                e.Handled = true;
                break;

            case Key.OemPlus:  // =
                NextPage();
                e.Handled = true;
                break;

            case Key.Up:
                MoveSelection(-1);
                e.Handled = true;
                break;

            case Key.Down:
                MoveSelection(1);
                e.Handled = true;
                break;

            default:
                if (TryDigitSelection(e.Key))
                    e.Handled = true;
                break;
        }
    }

    /// <summary>数字键 1-9 选第 1-9 条，0 选第 10 条，并立即激活。</summary>
    private bool TryDigitSelection(Key key)
    {
        int? position = null;
        if (key >= Key.D1 && key <= Key.D9)
            position = key - Key.D1 + 1;
        else if (key >= Key.NumPad1 && key <= Key.NumPad9)
            position = key - Key.NumPad1 + 1;
        else if (key == Key.D0 || key == Key.NumPad0)
            position = 10;

        if (position is null)
            return false;

        int index = position.Value - 1;
        if (index < CandidateList.Items.Count)
        {
            CandidateList.SelectedIndex = index;
            ActivateSelected();
        }
        return true;
    }

    private void MoveSelection(int delta)
    {
        int count = CandidateList.Items.Count;
        if (count == 0) return;
        int next = CandidateList.SelectedIndex + delta;
        if (next < 0 || next >= count) return; // 到边界停住
        CandidateList.SelectedIndex = next;
        CandidateList.ScrollIntoView(CandidateList.SelectedItem);
    }

    private void PreviousPage()
    {
        if (_page <= 0) return; // 停住，不回绕
        _page--;
        RenderPage();
    }

    private void NextPage()
    {
        int maxPage = Math.Max(0, (_filtered.Count - 1) / PageSize);
        if (_page >= maxPage) return; // 停住，不回绕
        _page++;
        RenderPage();
    }

    private void ActivateSelected()
    {
        if (CandidateList.SelectedItem is not CandidateItem item || item.Window is null)
            return;

        // 先隐藏自己，避免激活目标时的失焦事件与自身可见性互相干扰
        Hide();
        WindowActivator.Activate(item.Window.Handle);
    }
}
