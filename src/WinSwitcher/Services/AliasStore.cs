using WinSwitcher.Native;
using Binding = WinSwitcher.Models.Binding;

namespace WinSwitcher.Services;

/// <summary>
/// 内存别名表：alias → Binding。不持久化，重启清空。
/// 别名冲突直接覆盖；窗口失效（HWND 复用/PID 变/进程重启）的项在查询与清理时剔除。
/// 标题变化不视为失效（浏览器切标签、资源管理器进子目录等都会改标题）。
/// </summary>
public sealed class AliasStore
{
    // 别名大小写敏感：abc 与 Abc 是不同别名（用户确认，审查 #6c）
    private readonly Dictionary<string, Binding> _aliases = new(StringComparer.Ordinal);

    // 关键字符：不得出现在别名中（架构 3.2）。
    // 同时禁用全角变体（全角数字/空格/＠＆＊－＝），否则输入半角时永远打不中；
    // 与 LauncherWindow 首字符全角归一化策略保持一致（审查 #7）。
    private static readonly char[] Forbidden = BuildForbidden();

    private static char[] BuildForbidden()
    {
        const string ascii = "@&* -=";
        const string fullwidth = "\uFF20\uFF06\uFF0A\u3000\uFF0D\uFF1D"; // ＠ ＆ ＊ 全角空格 － ＝
        var chars = new List<char>();
        foreach (char c in ascii + fullwidth) chars.Add(c);
        for (char c = '0'; c <= '9'; c++) chars.Add(c);
        for (char c = '\uFF10'; c <= '\uFF19'; c++) chars.Add(c); // ０-９
        return chars.ToArray();
    }

    /// <summary>别名校验：非空、不含任意关键字符。</summary>
    public static bool IsValidAlias(string alias) =>
        !string.IsNullOrWhiteSpace(alias) && alias.IndexOfAny(Forbidden) < 0;

    /// <summary>设置别名（覆盖同名旧绑定）。</summary>
    public void Set(string alias, Binding binding) => _aliases[alias] = binding;

    /// <summary>取仍有效的绑定；绑定失效则返回 null 并顺手清理。</summary>
    public Binding? Get(string alias)
    {
        if (!_aliases.TryGetValue(alias, out var binding))
            return null;
        if (WindowActivator.IsBindingValid(binding))
            return binding;
        _aliases.Remove(alias);
        return null;
    }

    /// <summary>
    /// 解析别名对应的有效窗口句柄；不存在或绑定失效返回 0。
    /// 只读不清理（失效清理统一交给 Prune），供搜索打分开入口一次解析（审查 #13）。
    /// </summary>
    public nint GetValidHandle(string alias)
    {
        if (!_aliases.TryGetValue(alias, out var binding))
            return 0;
        return WindowActivator.IsBindingValid(binding) ? binding.Handle : 0;
    }

    /// <summary>清理所有失效绑定（每次枚举窗口后调用）。</summary>
    public void Prune()
    {
        foreach (var alias in _aliases.Keys.ToList())
        {
            if (!WindowActivator.IsBindingValid(_aliases[alias]))
                _aliases.Remove(alias);
        }
    }
}
