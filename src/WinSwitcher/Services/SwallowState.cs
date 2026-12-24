namespace WinSwitcher.Services;

/// <summary>
/// Win+数字 吞键状态机（纯逻辑，不依赖 Win32/UI，便于单元测试）。
/// 吞掉数字 keydown 后，必须同时吞掉配套的数字 keyup 与随后一次 Win keyup，
/// 否则系统因看不到完整组合、松开 Win 时可能弹开始菜单。
/// 用集合支持快速连续按两个不同数字时各自吞掉 keyup；同时用于按住自动重复去重（审查 #4）。
/// </summary>
public sealed class SwallowState
{
    private readonly HashSet<int> _swallowedDigitVks = new();
    private bool _suppressNextWinKeyUp;

    /// <summary>该数字的 keydown 是否此前已被吞过（按住自动重复时返回 true，不再重复投递激活）。</summary>
    public bool IsSwallowedDigit(int vk) => _swallowedDigitVks.Contains(vk);

    /// <summary>记录一次已拦截的数字 keydown，并标记随后的 Win keyup 需吞掉。</summary>
    public void MarkDigitSwallowed(int vk)
    {
        _swallowedDigitVks.Add(vk);
        _suppressNextWinKeyUp = true;
    }

    /// <summary>返回该 keyup 是否应被吞掉；吞掉数字 keyup 或紧随的 Win keyup 时返回 true。</summary>
    public bool ShouldSuppressKeyUp(int vk, int vkLwin, int vkRwin)
    {
        if (_swallowedDigitVks.Remove(vk))
            return true;
        if (_suppressNextWinKeyUp && (vk == vkLwin || vk == vkRwin))
        {
            _suppressNextWinKeyUp = false;
            return true;
        }
        return false;
    }

    /// <summary>暂停/恢复时清零，避免恢复后误吞无关按键。</summary>
    public void Reset()
    {
        _swallowedDigitVks.Clear();
        _suppressNextWinKeyUp = false;
    }
}
