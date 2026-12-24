namespace WinSwitcher.Services;

/// <summary>
/// Win+数字 吞键状态机（纯逻辑，不依赖 Win32/UI，便于单元测试）。
///
/// 只吞数字 keydown：配套数字 keyup 与 Win keyup 一律放行。
/// Phase 0 实测证明：吞掉 Win keyup 会让系统认为 Win 仍按下，导致随后 Alt+I 等
/// 不含 Win 的全局热键失效（必须再按一次 Win 才恢复）；而仅吞数字 keydown 已足以
/// 阻止系统默认 Win+数字 行为，且松开 Win 不会弹开始菜单。
///
/// 集合同时用于按住自动重复去重：数字 keyup 到达时清除该数字的去重标记。
/// </summary>
public sealed class SwallowState
{
    private readonly HashSet<int> _swallowedDigitVks = new();

    /// <summary>该数字的 keydown 是否此前已被吞过（按住自动重复时返回 true，不再重复投递激活）。</summary>
    public bool IsSwallowedDigit(int vk) => _swallowedDigitVks.Contains(vk);

    /// <summary>记录一次已拦截的数字 keydown（用于按住自动重复去重）。</summary>
    public void MarkDigitSwallowed(int vk) => _swallowedDigitVks.Add(vk);

    /// <summary>数字 keyup 到达时清除该数字的按住去重标记（不吞掉任何 keyup）。</summary>
    public void OnDigitKeyUp(int vk) => _swallowedDigitVks.Remove(vk);

    /// <summary>暂停/恢复时清零，避免恢复后误吞无关按键。</summary>
    public void Reset() => _swallowedDigitVks.Clear();
}
