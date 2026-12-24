using WinSwitcher.Services;

namespace WinSwitcher.Tests;

public sealed class AliasStoreTests
{
    [Theory]
    [InlineData("abc", true)]
    [InlineData("Abc", true)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("a b", false)]
    [InlineData("a-b", false)]
    [InlineData("a=b", false)]
    [InlineData("a1", false)]
    [InlineData("a@b", false)]
    [InlineData("a&b", false)]
    [InlineData("a*b", false)]
    [InlineData("abc\uFF11", false)]  // 全角１
    [InlineData("abc\u3000def", false)] // 全角空格
    [InlineData("a\uFF20b", false)]   // 全角＠
    [InlineData("a\uFF06b", false)]   // 全角＆
    [InlineData("a\uFF0Ab", false)]   // 全角＊
    [InlineData("a\uFF0Db", false)]   // 全角－
    [InlineData("a\uFF1Db", false)]   // 全角＝
    public void IsValidAlias_RejectsAsciiAndFullwidthKeyChars(string alias, bool expected)
    {
        Assert.Equal(expected, AliasStore.IsValidAlias(alias));
        Assert.Equal(expected, FileAliasStore.IsValidAlias(alias));
    }
}
