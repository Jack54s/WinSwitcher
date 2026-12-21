using System.Globalization;
using System.Windows.Input;
using WinSwitcher.Native;

namespace WinSwitcher.Services;

/// <summary>呼出键组合的序列化/反序列化，供 App 与设置窗口共用。</summary>
public static class HotkeyParser
{
    /// <summary>把 (修饰键, 虚拟键码) 转成可显示的字符串（友好名）。</summary>
    public static string ToDisplay(uint mods, uint vk)
    {
        var parts = new List<string>();
        if ((mods & NativeMethods.MOD_CONTROL) != 0) parts.Add("Ctrl");
        if ((mods & NativeMethods.MOD_ALT) != 0) parts.Add("Alt");
        if ((mods & NativeMethods.MOD_SHIFT) != 0) parts.Add("Shift");
        if ((mods & NativeMethods.MOD_WIN) != 0) parts.Add("Win");
        parts.Add(KeyToName(KeyInterop.KeyFromVirtualKey((int)vk)));
        return string.Join(" + ", parts);
    }

    /// <summary>
    /// 从配置字符串解析；失败返回 null。
    /// key 字段优先按 VK code 数字解析（ToConfig 现在的格式，无损往返），
    /// 再回退按 Key 枚举名解析（兼容旧配置）。
    /// </summary>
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
            // 优先：VK code 数字（无损）
            if (int.TryParse(key, NumberStyles.Integer, CultureInfo.InvariantCulture, out int code)
                && code > 0 && code <= 0xFF)
            {
                vk = (uint)code;
            }
            // 回退：WPF Key 枚举名（兼容旧配置，如 "I"、"F1"、"Back"）
            else if (Enum.TryParse<Key>(key, ignoreCase: true, out var parsed))
            {
                vk = (uint)KeyInterop.VirtualKeyFromKey(parsed);
            }
        }
        if (vk == 0) return null;
        return (mods, vk);
    }

    /// <summary>已有虚拟键码时，只解析修饰键（配合持久化的 VkCode 使用）。</summary>
    public static (uint mods, uint vk)? ParseModifiers(string modifiers, uint vk)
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
        if (mods == 0 || vk == 0) return null;
        return (mods, vk);
    }

    /// <summary>
    /// 序列化为配置字符串。key 字段存 VK code 数字，保证任意键都能无损往返
    /// （方向键/小键盘/OEM 标点等用名字会解析失败或歧义）。
    /// </summary>
    public static (string modifiers, string key) ToConfig(uint mods, uint vk)
    {
        var parts = new List<string>();
        if ((mods & NativeMethods.MOD_CONTROL) != 0) parts.Add("ctrl");
        if ((mods & NativeMethods.MOD_ALT) != 0) parts.Add("alt");
        if ((mods & NativeMethods.MOD_SHIFT) != 0) parts.Add("shift");
        if ((mods & NativeMethods.MOD_WIN) != 0) parts.Add("win");
        return (string.Join("+", parts), ((int)vk).ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>把 WPF Key 转成友好显示名。</summary>
    private static string KeyToName(Key key) => key switch
    {
        Key.Back => "Backspace",
        Key.Enter => "Enter",
        Key.Space => "Space",
        Key.Escape => "Esc",
        Key.Tab => "Tab",
        Key.Insert => "Insert",
        Key.Delete => "Delete",
        Key.PageUp => "PageUp",
        Key.PageDown => "PageDown",
        Key.Home => "Home",
        Key.End => "End",
        Key.Left => "←",
        Key.Right => "→",
        Key.Up => "↑",
        Key.Down => "↓",
        _ => key.ToString()
    };
}
