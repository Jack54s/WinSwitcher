using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WinSwitcher.Services;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using WinFormsDialogResult = System.Windows.Forms.DialogResult;
using WinFormsOpenFileDialog = System.Windows.Forms.OpenFileDialog;
using WinFormsFolderBrowserDialog = System.Windows.Forms.FolderBrowserDialog;

namespace WinSwitcher.Views;

/// <summary>
/// 配置窗口：维护 @别名 → 结构化目标（文件/文件夹/网址 + 参数），改动即时持久化。
/// 别名大小写敏感：abc 与 Abc 是不同别名。
/// </summary>
public partial class FileAliasSettingsWindow : Window
{
    /// <summary>单个类型 tab 下的目标/参数草稿；切换 tab 时缓存，切回来时恢复。
    /// 别名是跨类型共享的，不参与按 tab 缓存，切换 tab 时保持不变。</summary>
    private sealed class TabDraft
    {
        public string Target = "";
        public string Arguments = "";
    }

    private readonly FileAliasStore _store;
    private readonly Dictionary<LaunchTargetType, TabDraft> _drafts = new();
    private string? _selectedAlias;     // 当前选中的列表项别名（大小写敏感比较）
    private bool _suppressTypeClear;    // 选中已有项回填类型时不触发「切换 tab 恢复草稿」
    private bool _suppressDraftCapture; // 程序回填输入框时不要把内容写进当前 tab 的草稿

    public FileAliasSettingsWindow(FileAliasStore store)
    {
        _store = store;
        InitializeComponent();
        RefreshList();
        UpdateTypeUI();
    }

    private LaunchTargetType CurrentType =>
        TypeFolder.IsChecked == true ? LaunchTargetType.Folder
        : TypeUrl.IsChecked == true ? LaunchTargetType.Url
        : LaunchTargetType.File;

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private void RefreshList()
    {
        var all = _store.GetAll();
        AliasList.ItemsSource = all;
        CountText.Text = $"已配置 · {all.Count} 条";
        DeleteButton.IsEnabled = AliasList.SelectedItem is not null;
    }

    private void AliasList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (AliasList.SelectedItem is KeyValuePair<string, FileAliasEntry> kv)
        {
            // 回填期间禁止把内容写进「回填前那个 tab」的草稿，也不触发 tab 切换恢复草稿
            bool prevSuppressClear = _suppressTypeClear;
            bool prevSuppressDraft = _suppressDraftCapture;
            _suppressTypeClear = true;
            _suppressDraftCapture = true;
            _selectedAlias = kv.Key;
            AliasTextBox.Text = kv.Key;
            PathTextBox.Text = kv.Value.Target;
            ArgsTextBox.Text = kv.Value.Arguments;
            switch (kv.Value.Type)
            {
                case LaunchTargetType.Folder: TypeFolder.IsChecked = true; break;
                case LaunchTargetType.Url: TypeUrl.IsChecked = true; break;
                default: TypeFile.IsChecked = true; break;
            }
            // 选中已有项时清掉所有 tab 的草稿，只保留当前选中项所属类型的内容，
            // 避免切到其他 tab 时还残留之前无关的输入值（用户反馈）
            _drafts.Clear();
            _drafts[kv.Value.Type] = new TabDraft
            {
                Target = PathTextBox.Text,
                Arguments = ArgsTextBox.Text
            };
            _suppressDraftCapture = prevSuppressDraft;
            _suppressTypeClear = prevSuppressClear;
            if (!prevSuppressClear)
                ShowStatus($"已选中「{kv.Key}」· 修改后点「添加 / 更新」保存", Brushes.Gray);
        }
        else
        {
            _selectedAlias = null;
        }
        DeleteButton.IsEnabled = AliasList.SelectedItem is not null;
    }

    private void AddButton_Click(object sender, RoutedEventArgs e)
    {
        string alias = AliasTextBox.Text.Trim();
        string target = PathTextBox.Text.Trim();
        var type = CurrentType;

        if (!FileAliasStore.IsValidAlias(alias))
        {
            ShowStatus("别名无效：不能为空，且不含 @ & * 空格 - = 数字", Brushes.OrangeRed);
            return;
        }
        if (string.IsNullOrWhiteSpace(target))
        {
            ShowStatus("请填写目标（可点「浏览…」选择）", Brushes.OrangeRed);
            return;
        }
        if (type == LaunchTargetType.Url && !FileAliasStore.IsValidUrl(target))
        {
            ShowStatus("网址无效：需为 http:// 或 https:// 开头的有效地址", Brushes.OrangeRed);
            return;
        }

        // 别名已存在且不是当前选中项本身 → 弹确认，防止「想新增却覆盖了已有别名」（审查 #6b）
        bool exists = _store.Contains(alias);
        bool isSameSelected = _selectedAlias is not null && string.Equals(_selectedAlias, alias, StringComparison.Ordinal);
        if (exists && !isSameSelected)
        {
            bool confirmed = ConfirmDialog.Show(
                this, "别名已存在",
                $"别名「{alias}」已存在，是否覆盖原来的配置？\n选择「取消」可换个别名。",
                "覆盖", "取消");
            if (!confirmed)
            {
                ShowStatus($"已取消，未覆盖「{alias}」", Brushes.Gray);
                return;
            }
        }

        // 「不存在」只是提示，不阻断保存；记住它，保存成功后一起显示，避免被绿色成功提示覆盖（审查 #6a）
        string? warning = null;
        if (type == LaunchTargetType.File && !File.Exists(target))
            warning = "文件当前不存在，打开时会提示失败";
        else if (type == LaunchTargetType.Folder && !Directory.Exists(target))
            warning = "文件夹当前不存在，打开时会提示失败";

        var entry = new FileAliasEntry
        {
            Type = type,
            Target = target,
            Arguments = type == LaunchTargetType.File ? ArgsTextBox.Text.Trim() : ""
        };
        if (!_store.Set(alias, entry))
        {
            ShowStatus("保存失败（配置目录不可写？）", Brushes.OrangeRed);
            return;
        }

        RefreshList();
        // 大小写敏感选中（审查 #6c：abc 与 Abc 是不同别名）
        AliasList.SelectedItem = _store.GetAll()
            .FirstOrDefault(kv => string.Equals(kv.Key, alias, StringComparison.Ordinal));
        _selectedAlias = alias;
        if (warning is not null)
            ShowStatus($"已保存「{alias}」，但{warning}。", Brushes.Orange);
        else
            ShowStatus($"已保存「{alias}」（{TypeText(type)}）", Brushes.Green);
    }

    /// <summary>清空输入框并取消列表选中，方便从零新增一条（审查 #6b）。</summary>
    private void ClearButton_Click(object sender, RoutedEventArgs e)
    {
        AliasList.SelectedItem = null;
        _drafts.Clear(); // 清空也清掉各 tab 缓存，避免切换回来又冒出旧内容
        AliasTextBox.Clear();
        PathTextBox.Clear();
        ArgsTextBox.Clear();
        _selectedAlias = null;
        DeleteButton.IsEnabled = false;
        TypeFile.IsChecked = true;
        ShowStatus("已清空，输入新别名即可添加", Brushes.Gray);
    }

    private void DeleteButton_Click(object sender, RoutedEventArgs e)
    {
        if (AliasList.SelectedItem is not KeyValuePair<string, FileAliasEntry> kv)
        {
            ShowStatus("请先选中一条映射", Brushes.Gray);
            return;
        }
        if (!_store.Remove(kv.Key))
        {
            ShowStatus("删除失败（配置目录不可写？）", Brushes.OrangeRed);
            return;
        }
        _drafts.Clear();
        AliasTextBox.Clear();
        PathTextBox.Clear();
        ArgsTextBox.Clear();
        _selectedAlias = null;
        RefreshList();
        ShowStatus($"已删除「{kv.Key}」", Brushes.Green);
    }

    private void BrowseButton_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentType == LaunchTargetType.Url)
        {
            ShowStatus("网址请直接粘贴到目标输入框", Brushes.Gray);
            return;
        }
        if (CurrentType == LaunchTargetType.File)
        {
            var dlg = new WinFormsOpenFileDialog
            {
                Title = "选择文件",
                Filter = "所有文件 (*.*)|*.*",
                CheckFileExists = true,
                Multiselect = false
            };
            if (dlg.ShowDialog() == WinFormsDialogResult.OK)
                PathTextBox.Text = dlg.FileName;
        }
        else
        {
            var dlg = new WinFormsFolderBrowserDialog
            {
                Description = "选择文件夹",
                ShowNewFolderButton = false
            };
            if (dlg.ShowDialog() == WinFormsDialogResult.OK)
                PathTextBox.Text = dlg.SelectedPath;
        }
    }

    private void TypeRadio_Checked(object sender, RoutedEventArgs e)
    {
        UpdateTypeUI();
        // 切换 tab 时只恢复目标/参数草稿；别名输入框保持不变（用户要求切 tab 不清空别名），
        // 各类型草稿独立，路径不会串到别的类型下（审查 #6b）
        if (!_suppressTypeClear && IsInitialized)
        {
            _suppressTypeClear = true;
            _suppressDraftCapture = true;
            var type = CurrentType;
            if (_drafts.TryGetValue(type, out var draft))
            {
                PathTextBox.Text = draft.Target;
                ArgsTextBox.Text = draft.Arguments;
            }
            else
            {
                PathTextBox.Clear();
                ArgsTextBox.Clear();
            }
            // 草稿与某条已存在配置完全一致时，一并恢复选中态，避免原样保存却弹出覆盖确认
            AliasList.SelectedItem = _store.GetAll().FirstOrDefault(kv =>
                string.Equals(kv.Key, AliasTextBox.Text, StringComparison.Ordinal) &&
                kv.Value.Type == type &&
                string.Equals(kv.Value.Target, PathTextBox.Text, StringComparison.Ordinal) &&
                string.Equals(kv.Value.Arguments, ArgsTextBox.Text, StringComparison.Ordinal));
            _selectedAlias = AliasList.SelectedItem is KeyValuePair<string, FileAliasEntry> sel ? sel.Key : null;
            _suppressDraftCapture = false;
            _suppressTypeClear = false;
            ShowStatus("已切换类型，已恢复该类型上次输入", Brushes.Gray);
        }
    }

    /// <summary>实时把当前 tab 的目标/参数缓存进草稿，切换 tab 回来可恢复。</summary>
    private void DraftTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsInitialized || _suppressDraftCapture) return;
        // 当前目标/参数必然属于当前选中的类型 tab
        _drafts[CurrentType] = new TabDraft
        {
            Target = PathTextBox.Text,
            Arguments = ArgsTextBox.Text
        };
    }

    /// <summary>单行输入框忽略滚轮，避免文字上下滑动。</summary>
    private void TextBox_PreviewMouseWheel(object sender, MouseWheelEventArgs e) => e.Handled = true;

    private void UpdateTypeUI()
    {
        if (ArgsRow is null) return;
        bool isFile = CurrentType == LaunchTargetType.File;
        ArgsRow.Visibility = isFile ? Visibility.Visible : Visibility.Collapsed;
        // 网址无需浏览选文件：直接隐藏按钮；文件/文件夹才显示
        BrowseButton.Visibility = CurrentType == LaunchTargetType.Url
            ? Visibility.Collapsed : Visibility.Visible;
    }

    private void TypeLabel_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is not TextBlock tb) return;
        if (tb.DataContext is not KeyValuePair<string, FileAliasEntry> kv) return;

        tb.Text = TypeText(kv.Value.Type);
        // 定长标签 + 按类型配色（文件蓝 / 文件夹绿 / 网址紫），文字居中
        var (bg, fg) = TypeColors(kv.Value.Type);
        tb.Foreground = new SolidColorBrush(fg);
        if (tb.Parent is Border badge)
            badge.Background = new SolidColorBrush(bg);
    }

    private static string TypeText(LaunchTargetType type) => type switch
    {
        LaunchTargetType.Folder => "文件夹",
        LaunchTargetType.Url => "网址",
        _ => "文件"
    };

    private static (Color bg, Color fg) TypeColors(LaunchTargetType type) => type switch
    {
        LaunchTargetType.Folder => (Color.FromRgb(0x2E, 0x50, 0x3A), Color.FromRgb(0x81, 0xC7, 0x84)), // 绿
        LaunchTargetType.Url => (Color.FromRgb(0x3D, 0x30, 0x54), Color.FromRgb(0xBA, 0x9C, 0xF7)),    // 紫
        _ => (Color.FromRgb(0x1E, 0x3C, 0x50), Color.FromRgb(0x4F, 0xC3, 0xF7))                          // 蓝
    };

    private void ShowStatus(string text, Brush brush)
    {
        StatusText.Text = text;
        StatusText.Foreground = brush;
    }
}
