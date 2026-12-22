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
/// </summary>
public partial class FileAliasSettingsWindow : Window
{
    private readonly FileAliasStore _store;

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
            AliasTextBox.Text = kv.Key;
            PathTextBox.Text = kv.Value.Target;
            ArgsTextBox.Text = kv.Value.Arguments;
            switch (kv.Value.Type)
            {
                case LaunchTargetType.Folder: TypeFolder.IsChecked = true; break;
                case LaunchTargetType.Url: TypeUrl.IsChecked = true; break;
                default: TypeFile.IsChecked = true; break;
            }
            ShowStatus($"已选中「{kv.Key}」· 修改后点「添加 / 更新」覆盖", Brushes.Gray);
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
        if (type == LaunchTargetType.Url && !IsLikelyUrl(target))
        {
            ShowStatus("网址需以 http:// 或 https:// 开头", Brushes.OrangeRed);
            return;
        }
        if (type == LaunchTargetType.File && !File.Exists(target))
            ShowStatus("提示：文件当前不存在，仍可保存；打开时会提示失败。", Brushes.Orange);
        if (type == LaunchTargetType.Folder && !Directory.Exists(target))
            ShowStatus("提示：文件夹当前不存在，仍可保存；打开时会提示失败。", Brushes.Orange);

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
        AliasList.SelectedItem = _store.GetAll().FirstOrDefault(kv => kv.Key == alias);
        ShowStatus($"已保存「{alias}」（{TypeText(type)}）", Brushes.Green);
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
        AliasTextBox.Clear();
        PathTextBox.Clear();
        ArgsTextBox.Clear();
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
    }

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

    private static bool IsLikelyUrl(string s) =>
        s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
        s.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    private void ShowStatus(string text, Brush brush)
    {
        StatusText.Text = text;
        StatusText.Foreground = brush;
    }
}
