using System.Windows.Input;

namespace WinSwitcher.Services;

/// <summary>
/// 呼出框输入模式与数字键判定的纯逻辑（不依赖窗口/钩子，便于单元测试）。
/// 输入首字符决定模式；数字键 1-9/0 映射为候选项下标 0-9。
/// </summary>
public static class LauncherInputRules
{
    public enum Mode
    {
        Switch,          // 无前缀：搜索并切换窗口
        SetAlias,        // &别名：数字选窗 → 回车绑定
        BindHotkeySlot,  // *N：等待输入槽位数字
        BindHotkeyPick,  // *N + 空格：选窗口 → 回车绑定槽位
        OpenFile,        // @别名：候选列表显示已配置文件别名 → 回车打开
    }

    /// <summary>全角前缀归一化为半角，兼容中文输入法下输入的 ＆ ＊ ＠（审查 #8）。</summary>
    public static char NormalizePrefix(char c) => c switch
    {
        '\uFF06' => '&',  // ＆
        '\uFF0A' => '*',  // ＊
        '\uFF20' => '@',  // ＠
        _ => c
    };

    /// <summary>
    /// 根据输入文本判定模式，并输出绑定阶段的待定别名/槽位号。
    /// 纯函数：不触碰任何 UI 状态。
    /// </summary>
    public static Mode ResolveMode(string text, out string pendingAlias, out int pendingSlot)
    {
        pendingAlias = "";
        pendingSlot = -1;
        if (text.Length == 0)
            return Mode.Switch;

        char first = NormalizePrefix(text[0]);
        if (first == '&')
        {
            pendingAlias = text.Substring(1);
            return Mode.SetAlias;
        }
        if (first == '@')
            return Mode.OpenFile;
        if (first == '*')
        {
            if (text.Length >= 3 && char.IsAsciiDigit(text[1]) && text[2] == ' ')
            {
                pendingSlot = text[1] - '0';
                return Mode.BindHotkeyPick;
            }
            return Mode.BindHotkeySlot;
        }
        return Mode.Switch;
    }

    /// <summary>数字键 → 候选项序号（1-9、0 分别对应 1-9、10）；非数字返回 null。</summary>
    public static int? ParseDigit(Key key)
    {
        if (key >= Key.D1 && key <= Key.D9) return key - Key.D1 + 1;
        if (key >= Key.NumPad1 && key <= Key.NumPad9) return key - Key.NumPad1 + 1;
        if (key == Key.D0 || key == Key.NumPad0) return 10;
        return null;
    }

    /// <summary>序号（1..10）是否落在当前候选项范围内；越界数字不可误激活当前选中项。</summary>
    public static bool IsInRange(int position, int itemCount) =>
        position >= 1 && position - 1 < itemCount;
}
