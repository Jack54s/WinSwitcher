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

    /// <summary>
    /// 解析旧版配置（无 VkCode 字段时的 Key 字符串）。
    /// 旧版 ToConfig 存的是 VirtualKeyToName：单个字母/数字存字符本身（如 "I"、"1"），
    /// 功能键存 "F1".."F12" 及少量友好名。这里优先按单字符解析，绝不能把 "1"
    /// 当成 VK 码 1（鼠标左键 VK_LBUTTON）——那是新版纯数字格式才有的语义（审查 #2）。
    /// </summary>
    public static (uint mods, uint vk)? TryParseLegacy(string modifiers, string key)
    {
        uint mods = ParseModifiersOnly(modifiers);
        if (mods == 0) return null;

        uint vk = 0;
        if (!string.IsNullOrWhiteSpace(key))
        {
            if (key.Length == 1 && char.IsLetterOrDigit(key[0]))
            {
                // 旧格式单字符：ASCII 码即字母/数字的虚拟键码（'1'=0x31, 'I'=0x49）
                vk = (uint)char.ToUpperInvariant(key[0]);
            }
            else if (LegacySpecialNames.TryGetValue(key, out uint special))
            {
                vk = special;
            }
            else if (Enum.TryParse<Key>(key, ignoreCase: true, out var parsed))
            {
                vk = (uint)KeyInterop.VirtualKeyFromKey(parsed);
            }
        }
        if (vk == 0) return null;
        return (mods, vk);
    }

    // 旧版 VirtualKeyToName 里与 WPF Key 枚举名不一致的友好名
    private static readonly Dictionary<string, uint> LegacySpecialNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Backspace"] = 0x08, ["Esc"] = 0x1B,
    };

    private static uint ParseModifiersOnly(string modifiers)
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
        return mods;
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
        Key.D0 => "0", Key.D1 => "1", Key.D2 => "2", Key.D3 => "3", Key.D4 => "4",
        Key.D5 => "5", Key.D6 => "6", Key.D7 => "7", Key.D8 => "8", Key.D9 => "9",
        Key.NumPad0 => "Num 0", Key.NumPad1 => "Num 1", Key.NumPad2 => "Num 2",
        Key.NumPad3 => "Num 3", Key.NumPad4 => "Num 4", Key.NumPad5 => "Num 5",
        Key.NumPad6 => "Num 6", Key.NumPad7 => "Num 7", Key.NumPad8 => "Num 8",
        Key.NumPad9 => "Num 9",
        _ => key.ToString()
    };
}
