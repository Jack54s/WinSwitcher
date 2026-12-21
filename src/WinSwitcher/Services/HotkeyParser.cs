using System.Windows.Input;
using WinSwitcher.Native;

namespace WinSwitcher.Services;

/// <summary>呼出键组合的序列化/反序列化，供 App 与设置窗口共用。</summary>
public static class HotkeyParser
{
    /// <summary>把 WPF KeyEventArgs 转成 (修饰键, 虚拟键码)；非有效组合返回 null。</summary>
    public static (uint mods, uint vk)? FromKeyEvent(Key key, ModifierKeys modifiers)
    {
        uint mods = 0;
        if ((modifiers & ModifierKeys.Alt) != 0) mods |= NativeMethods.MOD_ALT;
        if ((modifiers & ModifierKeys.Control) != 0) mods |= NativeMethods.MOD_CONTROL;
        if ((modifiers & ModifierKeys.Shift) != 0) mods |= NativeMethods.MOD_SHIFT;
        if ((modifiers & ModifierKeys.Windows) != 0) mods |= NativeMethods.MOD_WIN;

        // 必须有至少一个修饰键；且主键不能是纯修饰键
        if (mods == 0 || IsModifierKey(key)) return null;

        uint vk = (uint)KeyInterop.VirtualKeyFromKey(key);
        if (vk == 0) return null;
        return (mods, vk);
    }

    /// <summary>把 (修饰键, 虚拟键码) 转成可显示的字符串。</summary>
    public static string ToDisplay(uint mods, uint vk)
    {
        var parts = new List<string>();
        if ((mods & NativeMethods.MOD_CONTROL) != 0) parts.Add("Ctrl");
        if ((mods & NativeMethods.MOD_ALT) != 0) parts.Add("Alt");
        if ((mods & NativeMethods.MOD_SHIFT) != 0) parts.Add("Shift");
        if ((mods & NativeMethods.MOD_WIN) != 0) parts.Add("Win");
        parts.Add(VirtualKeyToName(vk));
        return string.Join(" + ", parts);
    }

    /// <summary>从配置字符串解析；失败返回 null。</summary>
    public static (uint mods, uint vk)? TryParse(string modifiers, string key)
    {
        uint mods = 0;
        foreach (var part in (modifiers ?? "").Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            mods |= part.ToLowerInvariant() switch
            {
                "ctrl" or "control" => NativeMethods.MOD_CONTROL,
                "alt" => NativeMethods.MOD_ALT,
                "shift" => NativeMethods.MOD_SHIFT,
                "win" => NativeMethods.MOD_WIN,
                _ => 0
            };
        }

        if (mods == 0) return null;

        uint vk = 0;
        if (!string.IsNullOrWhiteSpace(key))
        {
            if (key.Length == 1 && char.IsLetterOrDigit(key[0]))
                vk = (uint)char.ToUpperInvariant(key[0]);
            else if (Enum.TryParse<Key>(key, ignoreCase: true, out var parsed))
                vk = (uint)KeyInterop.VirtualKeyFromKey(parsed);
        }
        if (vk == 0) return null;
        return (mods, vk);
    }

    /// <summary>把 (修饰键, 虚拟键码) 序列化为配置字符串（modifiers 与 key 分开）。</summary>
    public static (string modifiers, string key) ToConfig(uint mods, uint vk)
    {
        var parts = new List<string>();
        if ((mods & NativeMethods.MOD_CONTROL) != 0) parts.Add("ctrl");
        if ((mods & NativeMethods.MOD_ALT) != 0) parts.Add("alt");
        if ((mods & NativeMethods.MOD_SHIFT) != 0) parts.Add("shift");
        if ((mods & NativeMethods.MOD_WIN) != 0) parts.Add("win");
        return (string.Join("+", parts), VirtualKeyToName(vk));
    }

    private static bool IsModifierKey(Key key) =>
        key is Key.LeftAlt or Key.RightAlt or Key.LeftCtrl or Key.RightCtrl
            or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin;

    private static string VirtualKeyToName(uint vk) => vk switch
    {
        0x08 => "Backspace", 0x09 => "Tab", 0x0D => "Enter", 0x1B => "Esc",
        0x20 => "Space", 0x2D => "Insert", 0x2E => "Delete",
        0x21 => "PageUp", 0x22 => "PageDown", 0x24 => "Home", 0x23 => "End",
        >= 0x70 and <= 0x7B => "F" + (vk - 0x6F),
        >= 0x30 and <= 0x39 => ((char) vk).ToString(),
        >= 0x41 and <= 0x5A => ((char) vk).ToString(),
        _ => "VK_" + vk
    };
}
