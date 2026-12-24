using System.Windows.Input;
using WinSwitcher.Services;

namespace WinSwitcher.Tests;

public sealed class SwallowStateTests
{
    private const int Vk1 = 0x31, Vk2 = 0x32, VkLwin = 0x5B, VkRwin = 0x5C;

    [Fact]
    public void AutoRepeat_IsSwallowedWithoutReTrigger()
    {
        var s = new SwallowState();
        s.MarkDigitSwallowed(Vk1);
        Assert.True(s.IsSwallowedDigit(Vk1));   // 按住自动重复的 keydown 直接吞掉
        Assert.False(s.IsSwallowedDigit(Vk2));  // 其它数字不受影响
    }

    [Fact]
    public void DigitKeyUp_ClearsMark_AllKeyUpsPassThrough()
    {
        var s = new SwallowState();
        s.MarkDigitSwallowed(Vk1);
        s.OnDigitKeyUp(Vk1);                    // 配套数字 keyup：只清去重标记，不吞
        Assert.False(s.IsSwallowedDigit(Vk1));  // 下次再按 Win+1 可重新触发
        s.MarkDigitSwallowed(Vk1);
        s.OnDigitKeyUp(VkLwin);                 // Win keyup 不清数字标记、也不吞
        s.OnDigitKeyUp(VkRwin);
        Assert.True(s.IsSwallowedDigit(Vk1));
    }

    [Fact]
    public void TwoDifferentDigits_EachKeyUpClearsOwnMark()
    {
        var s = new SwallowState();
        s.MarkDigitSwallowed(Vk1);
        s.MarkDigitSwallowed(Vk2);
        s.OnDigitKeyUp(Vk2);
        Assert.False(s.IsSwallowedDigit(Vk2));
        Assert.True(s.IsSwallowedDigit(Vk1));
        s.OnDigitKeyUp(Vk1);
        Assert.False(s.IsSwallowedDigit(Vk1));
    }

    [Fact]
    public void Reset_ClearsAllState()
    {
        var s = new SwallowState();
        s.MarkDigitSwallowed(Vk1);
        s.Reset();
        Assert.False(s.IsSwallowedDigit(Vk1));
    }
}

public sealed class LauncherInputRulesTests
{
    [Fact]
    public void NormalizePrefix_FullwidthToAscii()
    {
        Assert.Equal('&', LauncherInputRules.NormalizePrefix('\uFF06'));
        Assert.Equal('*', LauncherInputRules.NormalizePrefix('\uFF0A'));
        Assert.Equal('@', LauncherInputRules.NormalizePrefix('\uFF20'));
        Assert.Equal('a', LauncherInputRules.NormalizePrefix('a'));
    }

    [Theory]
    [InlineData("", LauncherInputRules.Mode.Switch, "", -1)]
    [InlineData("notepad", LauncherInputRules.Mode.Switch, "", -1)]
    [InlineData("&myalias", LauncherInputRules.Mode.SetAlias, "myalias", -1)]
    [InlineData("\uFF06myalias", LauncherInputRules.Mode.SetAlias, "myalias", -1)] // ＆ 全角前缀
    [InlineData("@work", LauncherInputRules.Mode.OpenFile, "", -1)]
    [InlineData("\uFF20work", LauncherInputRules.Mode.OpenFile, "", -1)]           // ＠ 全角前缀
    [InlineData("*", LauncherInputRules.Mode.BindHotkeySlot, "", -1)]
    [InlineData("*3", LauncherInputRules.Mode.BindHotkeySlot, "", -1)]
    [InlineData("*3 ", LauncherInputRules.Mode.BindHotkeyPick, "", 3)]
    [InlineData("\uFF0A5 ", LauncherInputRules.Mode.BindHotkeyPick, "", 5)]        // ＊ 全角前缀
    [InlineData("*0 ", LauncherInputRules.Mode.BindHotkeyPick, "", 0)]
    [InlineData("**", LauncherInputRules.Mode.UnbindSlot, "", -1)]
    [InlineData("\uFF0A\uFF0A", LauncherInputRules.Mode.UnbindSlot, "", -1)]    // ＊＊ 全角
    [InlineData("*\uFF0A", LauncherInputRules.Mode.UnbindSlot, "", -1)]        // *＊ 混合
    public void ResolveMode_DispatchesByPrefix(
        string text, LauncherInputRules.Mode expected, string expectedAlias, int expectedSlot)
    {
        var mode = LauncherInputRules.ResolveMode(text, out string alias, out int slot);
        Assert.Equal(expected, mode);
        Assert.Equal(expectedAlias, alias);
        Assert.Equal(expectedSlot, slot);
    }

    [Fact]
    public void ParseDigit_MainAndNumPadAndZero()
    {
        Assert.Equal(1, LauncherInputRules.ParseDigit(Key.D1));
        Assert.Equal(9, LauncherInputRules.ParseDigit(Key.D9));
        Assert.Equal(10, LauncherInputRules.ParseDigit(Key.D0));
        Assert.Equal(3, LauncherInputRules.ParseDigit(Key.NumPad3));
        Assert.Equal(10, LauncherInputRules.ParseDigit(Key.NumPad0));
        Assert.Null(LauncherInputRules.ParseDigit(Key.A));
    }

    [Fact]
    public void ParseSlotDigit_MapsZeroToNine()
    {
        Assert.Equal(0, LauncherInputRules.ParseSlotDigit(Key.D0));
        Assert.Equal(1, LauncherInputRules.ParseSlotDigit(Key.D1));
        Assert.Equal(9, LauncherInputRules.ParseSlotDigit(Key.D9));
        Assert.Equal(0, LauncherInputRules.ParseSlotDigit(Key.NumPad0));
        Assert.Equal(5, LauncherInputRules.ParseSlotDigit(Key.NumPad5));
        Assert.Null(LauncherInputRules.ParseSlotDigit(Key.A));
    }

    [Theory]
    [InlineData(1, 10, true)]
    [InlineData(10, 10, true)]
    [InlineData(11, 10, false)] // 越界数字
    [InlineData(1, 0, false)]   // 空列表
    [InlineData(0, 10, false)]
    public void IsInRange_GuardsOutOfRangeDigits(int position, int itemCount, bool expected)
    {
        Assert.Equal(expected, LauncherInputRules.IsInRange(position, itemCount));
    }
}
