using WinSwitcher.Services;

namespace WinSwitcher.Tests;

public static class Mods
{
    public const uint Alt = 0x0001;
    public const uint Control = 0x0002;
    public const uint Shift = 0x0004;
}

public sealed class HotkeyParserTests
{
    [Theory]
    [InlineData("1", 0x31)]   // 旧配置 Alt+1：数字字符 ASCII，不是 VK_LBUTTON(1)
    [InlineData("9", 0x39)]
    [InlineData("I", 0x49)]   // 旧配置 Alt+I
    [InlineData("K", 0x4B)]
    [InlineData("F1", 0x70)]
    [InlineData("Backspace", 0x08)]
    [InlineData("Esc", 0x1B)]
    public void TryParseLegacy_SingleCharAndSpecialNames(string key, uint expectedVk)
    {
        var parsed = HotkeyParser.TryParseLegacy("alt", key);
        Assert.NotNull(parsed);
        Assert.Equal(Mods.Alt, parsed!.Value.mods);
        Assert.Equal(expectedVk, parsed.Value.vk);
    }

    [Fact]
    public void TryParse_NewNumericFormat_UsesVkCode()
    {
        var parsed = HotkeyParser.TryParse("alt", "73"); // 0x49 = 'I'
        Assert.NotNull(parsed);
        Assert.Equal(0x49u, parsed!.Value.vk);
    }

    [Theory]
    [InlineData(0x31, "1")]
    [InlineData(0x39, "9")]
    [InlineData(0x30, "0")]
    [InlineData(0x49, "I")]
    public void ToDisplay_ShowsFriendlyDigitNames(uint vk, string expected)
    {
        string display = HotkeyParser.ToDisplay(Mods.Control, vk);
        Assert.Equal("Ctrl + " + expected, display);
    }

    [Fact]
    public void ToConfig_And_ParseModifiers_RoundTrip()
    {
        var (mods, key) = HotkeyParser.ToConfig(Mods.Alt | Mods.Shift, 0x49);
        Assert.Equal("alt+shift", mods);
        Assert.Equal("73", key);
        var parsed = HotkeyParser.ParseModifiers(mods, 0x49);
        Assert.NotNull(parsed);
        Assert.Equal(Mods.Alt | Mods.Shift, parsed!.Value.mods);
        Assert.Equal(0x49u, parsed.Value.vk);
    }
}
