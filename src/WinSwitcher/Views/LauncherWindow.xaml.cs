using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using Binding = WinSwitcher.Models.Binding;
using InputMode = WinSwitcher.Services.LauncherInputRules.Mode;
using WinSwitcher.Models;
using WinSwitcher.Native;
using WinSwitcher.Services;

namespace WinSwitcher.Views;

/// <summary>候选列表中的一行。Window 或 FileEntry 二选一：窗口切换 vs 打开文件。</summary>
public sealed class CandidateItem
{
    public string Index { get; set; } = "";
    public System.Windows.Media.ImageSource? Icon { get; set; }
    public string Title { get; set; } = "";
    public string ProcessName { get; set; } = "";
    public WindowInfo? Window { get; set; }
    /// <summary>@ 模式：要打开的结构化目标；非 null 表示这是文件候选项。</summary>
    public FileAliasEntry? FileEntry { get; set; }
    /// <summary>** 解绑模式：对应的槽位号（0-9）；-1 表示非解绑项。</summary>
    public int Slot { get; set; } = -1;
}

/// <summary>
/// 预创建常驻的悬浮输入框。按呼出键只做 Show + 定位 + 清空，保证毫秒级出现。
/// 首字符决定输入模式：无前缀=Switch，&amp;=SetAlias，*=BindHotkey。
/// </summary>
public partial class LauncherWindow : Window
{
    private const int PageSize = 10;

    private static readonly Brush GrayBrush = new SolidColorBrush(Color.FromRgb(0x88, 0x88, 0x88));
    private static readonly Brush CyanBrush = new SolidColorBrush(Color.FromRgb(0x4F, 0xC3, 0xF7));
    private static readonly Brush OrangeBrush = new SolidColorBrush(Color.FromRgb(0xFF, 0xB7, 0x4F));
    private static readonly Brush RedBrush = new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x6B));
    private static readonly Brush GreenBrush = new SolidColorBrush(Color.FromRgb(0x81, 0xC7, 0x84));
    private static readonly Brush PurpleBrush = new SolidColorBrush(Color.FromRgb(0xBA, 0x9C, 0xF7));

    private readonly AliasStore _aliases;
    private readonly SlotStore _slots;
    private readonly FileAliasStore _fileAliases;
    private readonly Action<string>? _notify; // 激活失败等提示（托盘气泡）

    private List<WindowInfo> _all = new();
    private List<WindowInfo> _filtered = new();
    private IReadOnlyList<KeyValuePair<string, FileAliasEntry>> _filteredFiles = new List<KeyValuePair<string, FileAliasEntry>>(); // @ 模式：别名 → 目标
    private List<(int slot, string title, ImageSource? icon)> _unbindSlots = new(); // ** 解绑模式：已绑定槽位 → 窗口标题/图标
    private int _page;
    private InputMode _mode = InputMode.Switch;
    private bool _suppressTextChanged; // 重置输入期间跳过 TextChanged，避免旧数据下多跑一轮过滤+渲染（审查 #14）

    // 绑定模式的临时状态
    private string _pendingAlias = "";
    private int _pendingSlot = -1;

    public LauncherWindow(AliasStore aliases, SlotStore slots, FileAliasStore fileAliases, Action<string>? notify = null)
    {
        _aliases = aliases;
        _slots = slots;
        _fileAliases = fileAliases;
        _notify = notify;
        InitializeComponent();
        Deactivated += (_, _) => Hide(); // 失焦自动隐藏

        // 关键：无边框 + 透明的窗口，ShowInTaskbar=false 不一定能把它排除出 Alt+Tab
        // 切换序列。窗口一旦成为 foreground 就会污染 Alt+Tab 的"上一个窗口"计算，
        // 导致高亮错位。显式设置 WS_EX_TOOLWINDOW 并清除 WS_EX_APPWINDOW（PowerToys 做法）。
        SourceInitialized += (_, _) =>
        {
            nint hwnd = new WindowInteropHelper(this).Handle;
            int ex = NativeMethods.GetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE);
            ex |= NativeMethods.WS_EX_TOOLWINDOW;   // 不进任务栏 / Alt+Tab
            ex &= ~NativeMethods.WS_EX_APPWINDOW;   // 不被当作独立应用窗口
            NativeMethods.SetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE, ex);
        };
    }

    /// <summary>
    /// 呼出：定位到鼠标所在显示器中心，复位模式与输入，刷新候选，聚焦输入框。
    /// 本窗口每次呼出都是全新实例（新 HWND），DWM 表面必然空白，
    /// 因此固定是空白输入 + 第 1 页，不存在旧页/旧光标残留导致的跳变。
    /// </summary>
    public void Popup()
    {
        ResetMode();
        ClearInputSuppressingEvents();
        _aliases.Prune();
        RefreshWindows(); // 重新枚举窗口并按空输入渲染第 1 页（只过滤一次）

        // 关键：先确保句柄就绪并按物理像素居中，再 Show()。
        // 若先 Show() 再定位，窗口会先在默认位置闪现一帧、再跳到屏幕正中（新窗口每次重建时必现）。
        new WindowInteropHelper(this).EnsureHandle();
        DisplayService.CenterWindowOnActiveMonitor(this);
        Show();
        Activate();
        Keyboard.Focus(InputBox);
        InputBox.Focus();
    }

    // ---------- 模式状态机 ----------

    private void ResetMode()
    {
        _mode = InputMode.Switch;
        _pendingAlias = "";
        _pendingSlot = -1;
        UpdateModeTag();
    }

    private void SetMode(InputMode mode)
    {
        if (_mode == mode) return;
        _mode = mode;
        UpdateModeTag();
    }

    private void UpdateModeTag()
    {
        (string text, Brush brush) = _mode switch
        {
            InputMode.SetAlias => ("设置别名", CyanBrush),
            InputMode.BindHotkeySlot or InputMode.BindHotkeyPick => ("绑定 Win+数字", OrangeBrush),
            InputMode.UnbindSlot => ("解绑 Win+数字", RedBrush),
            InputMode.OpenFile => ("打开文件", PurpleBrush),
            _ => ("搜索窗口", GrayBrush)
        };
        ModeTag.Text = text;
        ModeTag.Foreground = brush;
    }

    private void ShowHint(string text, Brush brush)
    {
        HintText.Text = text;
        HintText.Foreground = brush;
    }

    /// <summary>根据首字符/槽位格式更新当前模式（判定逻辑抽至 LauncherInputRules，审查 #19）。</summary>
    private void UpdateModeFromText()
    {
        string text = InputBox.Text;
        InputMode mode = LauncherInputRules.ResolveMode(text, out string pendingAlias, out int pendingSlot);
        _pendingAlias = pendingAlias;
        _pendingSlot = pendingSlot;
        SetMode(mode);

        switch (mode)
        {
            case InputMode.SetAlias:
                UpdateAliasHint();
                break;
            case InputMode.OpenFile:
                string alias = text.Substring(1);
                int count = _fileAliases.Count;
                ShowHint(count == 0
                    ? "尚未配置文件别名，请从托盘「配置」中添加"
                    : (string.IsNullOrEmpty(alias)
                        ? $"输入文件别名过滤 · 共 {count} 条 · 数字键选中即打开 · -/= 翻页"
                        : $"文件别名「{alias}」· 数字键选中即打开 · -/= 翻页"),
                    PurpleBrush);
                break;
            case InputMode.BindHotkeyPick:
                ShowHint("按数字键选择窗口，回车确认绑定 Win+" + _pendingSlot, OrangeBrush);
                break;
            case InputMode.BindHotkeySlot:
                ShowHint("输入槽位数字 0-9，再按空格选窗口。例如 *1␣", OrangeBrush);
                break;
            case InputMode.UnbindSlot:
                // 提示由 ApplyFilter → ShowUnbindHint 统一给出（需按是否为空区分）
                break;
            default:
                ShowHint("输入别名或标题过滤 · 数字键选中并激活 · -/= 翻页", GrayBrush);
                break;
        }
    }

    private void UpdateAliasHint()
    {
        if (string.IsNullOrEmpty(_pendingAlias))
        {
            ShowHint("&后输入别名，数字键选窗口，回车确认", CyanBrush);
            return;
        }
        if (!AliasStore.IsValidAlias(_pendingAlias))
        {
            ShowHint("别名含非法字符（@ & * 空格 - = 数字），请修改", RedBrush);
            return;
        }
        ShowHint($"别名「{_pendingAlias}」· 数字键选窗口，回车确认", CyanBrush);
    }

    // ---------- 候选列表刷新 ----------

    private void RefreshWindows()
    {
        _all = WindowEnumerator.Enumerate(Process.GetCurrentProcess().Id);
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        if (_mode == InputMode.UnbindSlot)
        {
            BuildUnbindSlots();
            ShowUnbindHint();
        }
        else if (_mode == InputMode.OpenFile)
        {
            // @别名：按别名过滤已配置文件映射（精确命中优先）
            string alias = InputBox.Text.Length > 0 ? InputBox.Text.Substring(1) : "";
            _filteredFiles = _fileAliases.Filter(alias);
        }
        else
        {
            _filtered = _mode switch
            {
                InputMode.Switch => SearchEngine.Filter(_all, InputBox.Text, _aliases),
                // & 设置别名 / *N 绑定 Win+数字：沿用 Z 序（≈Alt+Tab 顺序），首项即当前/最近窗口，
                // 输入「&别名」或「*N␣」直接回车即可绑定当前窗口，无需翻页找窗口
                InputMode.SetAlias or InputMode.BindHotkeySlot or InputMode.BindHotkeyPick => _all.ToList(),
                _ => _all.OrderBy(w => w.Title, StringComparer.OrdinalIgnoreCase).ToList()
            };
        }
        _page = 0;
        RenderPage();
    }

    /// <summary>** 解绑模式：收集 0-9 中仍有效的绑定（顺手清理失效项），只展示已绑定槽位。</summary>
    private void BuildUnbindSlots()
    {
        _unbindSlots.Clear();
        for (int slot = 0; slot < SlotStore.SlotCount; slot++)
        {
            if (!_slots.IsSlotBindingValid(slot)) continue;
            var binding = _slots.Get(slot);
            if (binding is not null)
                _unbindSlots.Add((slot, binding.TitleSnapshot, IconCache.Get(binding.Pid, binding.Handle).icon));
        }
    }

    private void ShowUnbindHint()
    {
        ShowHint(_unbindSlots.Count == 0
            ? "当前没有已绑定的 Win+数字 · Esc 退出"
            : "按数字键解绑对应的 Win+N · Esc 退出", _unbindSlots.Count == 0 ? GrayBrush : RedBrush);
    }

    private void RenderPage()
    {
        int start = _page * PageSize;
        var items = new List<CandidateItem>();

        if (_mode == InputMode.UnbindSlot)
        {
            var pageSlots = _unbindSlots.Skip(start).Take(PageSize).ToList();
            for (int i = 0; i < pageSlots.Count; i++)
            {
                items.Add(new CandidateItem
                {
                    Index = pageSlots[i].slot.ToString(),
                    Icon = pageSlots[i].icon,
                    Title = pageSlots[i].title,
                    ProcessName = "Win+" + pageSlots[i].slot,
                    Slot = pageSlots[i].slot
                });
            }
        }
        else if (_mode == InputMode.OpenFile)
        {
            var pageFiles = _filteredFiles.Skip(start).Take(PageSize).ToList();
            for (int i = 0; i < pageFiles.Count; i++)
            {
                int slot = i + 1;
                string key = slot == 10 ? "0" : slot.ToString();
                var entry = pageFiles[i].Value;
                string typeTag = entry.Type switch
                {
                    LaunchTargetType.Folder => "[文件夹] ",
                    LaunchTargetType.Url => "[网址] ",
                    _ => ""
                };
                items.Add(new CandidateItem
                {
                    Index = key,
                    Icon = IconCache.GetTargetIcon(entry),
                    Title = "@" + pageFiles[i].Key,
                    ProcessName = typeTag + entry.Target +
                                 (entry.Type == LaunchTargetType.File && !string.IsNullOrWhiteSpace(entry.Arguments)
                                     ? "  " + entry.Arguments : ""),
                    FileEntry = entry
                });
            }
        }
        else
        {
            var pageItems = _filtered.Skip(start).Take(PageSize).ToList();
            for (int i = 0; i < pageItems.Count; i++)
            {
                int slot = i + 1;            // 1..10
                string key = slot == 10 ? "0" : slot.ToString();
                items.Add(new CandidateItem
                {
                    Index = key,
                    Icon = pageItems[i].Icon,
                    Title = pageItems[i].Title,
                    ProcessName = pageItems[i].ProcessName,
                    Window = pageItems[i]
                });
            }
        }

        CandidateList.ItemsSource = items;
        CandidateList.SelectedIndex = items.Count > 0 ? 0 : -1;
    }

    // ---------- 键盘事件 ----------

    /// <summary>清空输入框但不触发 TextChanged，供 Popup / 绑定确认后复位使用（审查 #14）。</summary>
    private void ClearInputSuppressingEvents()
    {
        _suppressTextChanged = true;
        try { InputBox.Clear(); }
        finally { _suppressTextChanged = false; }
    }

    private void InputBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressTextChanged) return;
        UpdateModeFromText();
        ApplyFilter();
    }

    /// <summary>单行输入框忽略滚轮，避免文字上下滑动。</summary>
    private void InputBox_PreviewMouseWheel(object sender, MouseWheelEventArgs e) => e.Handled = true;

    /// <summary>
    /// 键盘处理挂在 Window 级（PreviewKeyDown 隧道事件），这样即使点击列表项后
    /// 焦点落在 ListBox 上，数字/回车/Esc/翻页等快捷键依然有效（#7）。
    /// 普通字符不吞，放行让 InputBox 正常输入。
    /// </summary>
    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                Hide();
                e.Handled = true;
                break;
            case Key.Enter:
                HandleEnter();
                e.Handled = true;
                break;
            case Key.Space:
                HandleSpace(e);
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

    private void HandleSpace(KeyEventArgs e)
    {
        if (_mode == InputMode.BindHotkeySlot)
        {
            string text = InputBox.Text;
            if (text.Length < 2 || !char.IsAsciiDigit(text[1]))
            {
                ShowHint("请先输入槽位数字 0-9，例如 *1␣", RedBrush);
                e.Handled = true; // 阻止空格把 "*" 变成 "* "，避免脏输入
            }
            // 否则放行，让空格进入文本框，TextChanged 会切到 BindHotkeyPick
        }
        else if (_mode == InputMode.UnbindSlot)
        {
            e.Handled = true; // 解绑模式不接受空格，避免 "**" 变成 "** "
        }
        // Switch 模式空格放行（用于标题过滤）；SetAlias 模式空格进入文本框后会被别名校验判非法
    }

    private void HandleEnter()
    {
        switch (_mode)
        {
            case InputMode.Switch:
                ActivateSelected();
                break;
            case InputMode.SetAlias:
                CommitAlias();
                break;
            case InputMode.BindHotkeySlot:
                ShowHint("请先输入槽位数字并按空格选择窗口，例如 *1␣", RedBrush);
                break;
            case InputMode.BindHotkeyPick:
                CommitSlot();
                break;
            case InputMode.OpenFile:
                OpenSelectedFile();
                break;
        }
    }

    /// <summary>
    /// 数字键处理，返回是否已消费。带修饰键时（如 Shift+7 输入 &amp;）不当作选中，放行进入文本框。
    /// </summary>
    private bool TryDigitSelection(Key key)
    {
        if ((Keyboard.Modifiers & (ModifierKeys.Shift | ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows))
            != ModifierKeys.None)
            return false;

        // ** 解绑模式：数字键 0-9 直接对应槽位号（而非列表序号），消费掉防止进入输入框
        if (_mode == InputMode.UnbindSlot)
        {
            int? slot = LauncherInputRules.ParseSlotDigit(key);
            if (slot is null)
                return false;
            UnbindSlot(slot.Value);
            return true;
        }

        int? position = LauncherInputRules.ParseDigit(key);
        if (position is null)
            return false;

        switch (_mode)
        {
            case InputMode.Switch:
                // 越界数字不可误激活当前选中项（#2）
                if (SelectAt(position.Value - 1))
                    ActivateSelected();   // Switch 模式：选中并立即激活
                return true;

            case InputMode.SetAlias:
            case InputMode.BindHotkeyPick:
                SelectAt(position.Value - 1); // 绑定模式：只选中，等回车确认
                return true;

            case InputMode.BindHotkeySlot:
                // 数字键是槽位号：已有槽位数字则拦截多余输入，否则放行进入文本框
                return InputBox.Text.Length >= 2;

            case InputMode.OpenFile:
                // 越界数字不可误打开当前选中项（与 Switch 一致）
                if (SelectAt(position.Value - 1))
                    OpenSelectedFile();
                return true;

            default:
                return false;
        }
    }

    /// <summary>选中指定下标；越界返回 false（调用方据此决定是否激活/绑定）。</summary>
    private bool SelectAt(int index)
    {
        if (LauncherInputRules.IsInRange(index + 1, CandidateList.Items.Count))
        {
            CandidateList.SelectedIndex = index;
            CandidateList.ScrollIntoView(CandidateList.SelectedItem);
            return true;
        }
        return false;
    }

    // ---------- 绑定确认 ----------

    private void CommitAlias()
    {
        if (!AliasStore.IsValidAlias(_pendingAlias))
        {
            ShowHint("别名无效：不能为空或含 @ & * 空格 - = 数字", RedBrush);
            return;
        }
        if (CandidateList.SelectedItem is not CandidateItem { Window: not null } item)
        {
            ShowHint("请先用数字键选择要绑定的窗口", RedBrush);
            return;
        }

        var w = item.Window!;
        _aliases.Set(_pendingAlias, new Binding(w.Handle, w.Pid, w.Title, ProcessIdentity.GetStartTicks(w.Pid)));
        ShowHint($"已绑定别名「{_pendingAlias}」→ {w.Title}", GreenBrush);
        ClearInputSuppressingEvents();
        ResetMode();
        ApplyFilter();
    }

    private void CommitSlot()
    {
        if (_pendingSlot < 0 || _pendingSlot > 9)
        {
            ShowHint("槽位号无效（仅 0-9）", RedBrush);
            return;
        }
        if (CandidateList.SelectedItem is not CandidateItem { Window: not null } item)
        {
            ShowHint("请先用数字键选择要绑定的窗口", RedBrush);
            return;
        }

        var w = item.Window!;
        _slots.Set(_pendingSlot, new Binding(w.Handle, w.Pid, w.Title, ProcessIdentity.GetStartTicks(w.Pid)));
        ShowHint($"已绑定 Win+{_pendingSlot} → {w.Title}", GreenBrush);
        ClearInputSuppressingEvents();
        ResetMode();
        ApplyFilter();
    }

    /// <summary>** 解绑模式：按槽位号解绑；有效则清除并刷新列表，未绑定则轻提示。保持 ** 模式可连续解绑。</summary>
    private void UnbindSlot(int slot)
    {
        if (!_slots.HasBinding(slot))
        {
            ShowHint($"Win+{slot} 未绑定", GrayBrush);
            return;
        }
        _slots.Clear(slot);
        BuildUnbindSlots();
        RenderPage();
        ShowHint($"已解绑 Win+{slot}", GreenBrush);
    }

    // ---------- 翻页 / 激活 ----------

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
        int total = _mode switch
        {
            InputMode.UnbindSlot => _unbindSlots.Count,
            InputMode.OpenFile => _filteredFiles.Count,
            _ => _filtered.Count
        };
        int maxPage = Math.Max(0, (total - 1) / PageSize);
        if (_page >= maxPage) return; // 停住，不回绕
        _page++;
        RenderPage();
    }

    /// <summary>点击列表项后把焦点拉回输入框，保证字符输入与预览键处理都落在输入框。</summary>
    private void CandidateList_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        InputBox.Focus();
    }

    /// <summary>双击候选项：Switch 激活窗口，OpenFile 打开文件；绑定模式双击不触发。
    /// 必须确认点击落在某个 ListBoxItem 上，避免双击空白/滚动条误操作当前选中项（审查 #4）。</summary>
    private void CandidateList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(CandidateList, e.OriginalSource as DependencyObject) is not ListBoxItem)
            return;

        if (_mode == InputMode.Switch)
            ActivateSelected();
        else if (_mode == InputMode.OpenFile)
            OpenSelectedFile();
    }

    private void ActivateSelected()
    {
        if (CandidateList.SelectedItem is not CandidateItem item || item.Window is null)
            return;

        nint handle = item.Window.Handle;

        // 关键：必须先让输入框（ShowInTaskbar=false 的工具窗）退出前台，再激活目标。
        // 若在输入框仍处前台时调用 SwitchToThisWindow(fAltTab=true)，系统会把这个
        // 工具窗当作 Alt+Tab 起点写进 MRU，导致高亮错乱（Navicat 等多窗口程序更易暴露）。
        // *N 槽位路径没有此问题，正因为触发时输入框本就隐藏。
        //
        // 用 BeginInvoke 延迟到下一帧，给 Hide + 焦点转移留出时间，避免竞态。
        Hide();
        Dispatcher.BeginInvoke(new Action(() =>
            WindowActivator.ActivateWithRecheck(handle, detail =>
                _notify?.Invoke($"激活窗口失败（{detail}）。目标可能已关闭或需要管理员权限。"))));
    }

    /// <summary>@ 模式：按类型打开选中的目标。文件可带参数；文件夹/网址交给系统默认程序。</summary>
    private void OpenSelectedFile()
    {
        if (CandidateList.SelectedItem is not CandidateItem { FileEntry: not null } item)
        {
            ShowHint("请先用数字键选择要打开的目标", RedBrush);
            return;
        }

        var entry = item.FileEntry!;
        Hide();
        Dispatcher.BeginInvoke(new Action(() =>
        {
            try
            {
                // 按系统默认关联打开（等同资源管理器双击）；无默认方式则弹「选择打开方式」对话框（审查 #2）
                string? args = entry.Type == LaunchTargetType.File && !string.IsNullOrWhiteSpace(entry.Arguments)
                    ? entry.Arguments : null;
                var (ok, error) = ShellOpenService.Open(entry.Target, args);
                if (!ok)
                {
                    string label = entry.Type switch
                    {
                        LaunchTargetType.Folder => "文件夹",
                        LaunchTargetType.Url => "网址",
                        _ => "文件"
                    };
                    _notify?.Invoke($"打开{label}失败：{error}。目标可能已失效。");
                }
            }
            catch (Exception ex)
            {
                string label = entry.Type switch
                {
                    LaunchTargetType.Folder => "文件夹",
                    LaunchTargetType.Url => "网址",
                    _ => "文件"
                };
                _notify?.Invoke($"打开{label}失败：{ex.Message}。目标可能已失效。");
            }
        }));
    }
}
