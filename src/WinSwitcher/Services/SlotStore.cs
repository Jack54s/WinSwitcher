using System.Threading;
using WinSwitcher.Native;
using Binding = WinSwitcher.Models.Binding;

namespace WinSwitcher.Services;

/// <summary>
/// 内存槽位表：slot(0-9) → Binding，对应 Win+0…Win+9。不持久化，重启清空。
/// WH_KEYBOARD_LL 回调运行在安装钩子的 UI 线程上，与主线程激活同线程；
/// 仍用 Volatile 维护标志作为轻量内存屏障，保证读取极快且语义清晰。
/// </summary>
public sealed class SlotStore
{
    public const int SlotCount = 10;

    private readonly Binding?[] _bindings = new Binding?[SlotCount];
    private readonly bool[] _hasBinding = new bool[SlotCount];

    public void Set(int slot, Binding binding)
    {
        if (slot < 0 || slot >= SlotCount) return;
        _bindings[slot] = binding;
        Volatile.Write(ref _hasBinding[slot], true); // 最后发布，保证 binding 先可见
    }

    public void Clear(int slot)
    {
        if (slot < 0 || slot >= SlotCount) return;
        Volatile.Write(ref _hasBinding[slot], false);
        _bindings[slot] = null;
    }

    /// <summary>钩子回调的快速路径：仅读 volatile 标志，微秒级。</summary>
    public bool HasBinding(int slot) =>
        slot >= 0 && slot < SlotCount && Volatile.Read(ref _hasBinding[slot]);

    /// <summary>
    /// 钩子回调专用的轻量判定：仅 IsWindow + GetWindowThreadProcessId 比对（纯 user32，微秒级），
    /// 不查进程启动时间、不写状态（审查 #2）。完整校验与失效清除由主线程激活前调用 IsSlotBindingValid 完成。
    /// </summary>
    public bool IsSlotBindingAlive(int slot)
    {
        if (!HasBinding(slot)) return false;
        var binding = _bindings[slot];
        return binding is not null && WindowActivator.IsWindowAndPidMatch(binding);
    }

    /// <summary>主线程校验：绑定的窗口是否仍有效（含启动时间）。失效则清除标志并放行。</summary>
    public bool IsSlotBindingValid(int slot)
    {
        if (!HasBinding(slot)) return false;
        var binding = _bindings[slot];
        if (binding is null || !WindowActivator.IsBindingValid(binding))
        {
            Clear(slot); // 窗口已关闭/失效 → 视为未绑定，放行系统默认
            return false;
        }
        return true;
    }

    /// <summary>取绑定（供主线程激活用）。</summary>
    public Binding? Get(int slot) =>
        slot >= 0 && slot < SlotCount ? _bindings[slot] : null;
}
