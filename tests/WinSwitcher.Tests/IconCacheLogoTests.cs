using WinSwitcher.Services;

namespace WinSwitcher.Tests;

public sealed class IconCacheLogoTests
{
    private const string Base = "Square44x44Logo";
    private static string[] P(params string[] names) => names.Select(n => @"C:\pkg\Assets\Logo\" + n).ToArray();

    [Fact]
    public void SelectBestLogoFile_PrefersUnplatedTargetSize32()
    {
        var files = P(
            Base + ".scale-200.png",
            Base + ".targetsize-32.png",
            Base + ".altform-unplated_targetsize-32.png",
            Base + ".altform-unplated_targetsize-48.png");
        Assert.Equal(@"C:\pkg\Assets\Logo\" + Base + ".altform-unplated_targetsize-32.png",
            IconCache.SelectBestLogoFile(files, Base));
    }

    [Fact]
    public void SelectBestLogoFile_QualifierOrderIndependent()
    {
        var files = P(
            Base + ".altform-unplated_targetsize-32.png",
            Base + ".targetsize-32_altform-unplated.png");
        // 两种顺序等价，取 Ordinal 较小者，结果确定
        var result = IconCache.SelectBestLogoFile(files, Base);
        Assert.Contains("altform-unplated", result);
        Assert.Contains("targetsize-32", result);
    }

    [Fact]
    public void SelectBestLogoFile_ClosestTargetSizeWins()
    {
        var files = P(Base + ".targetsize-16.png", Base + ".targetsize-48.png", Base + ".targetsize-24.png");
        Assert.Equal(@"C:\pkg\Assets\Logo\" + Base + ".targetsize-24.png",
            IconCache.SelectBestLogoFile(files, Base));
    }

    [Fact]
    public void SelectBestLogoFile_LightUnplatedBeatsPlainSameSize()
    {
        var files = P(Base + ".targetsize-32.png", Base + ".altform-lightunplated_targetsize-32.png");
        Assert.Equal(@"C:\pkg\Assets\Logo\" + Base + ".altform-lightunplated_targetsize-32.png",
            IconCache.SelectBestLogoFile(files, Base));
    }

    [Fact]
    public void SelectBestLogoFile_FallsBackToScaleThenPlain()
    {
        Assert.Equal(@"C:\pkg\Assets\Logo\" + Base + ".scale-200.png",
            IconCache.SelectBestLogoFile(P(Base + ".scale-200.png", Base + ".png"), Base));
        Assert.Equal(@"C:\pkg\Assets\Logo\" + Base + ".png",
            IconCache.SelectBestLogoFile(P(Base + ".png"), Base));
    }

    [Fact]
    public void SelectBestLogoFile_IgnoresUnrelatedFiles()
    {
        Assert.Null(IconCache.SelectBestLogoFile(
            P("OtherLogo.targetsize-32.png", Base + ".targetsize-32.jpg"), Base));
    }

    [Fact]
    public void SelectBestLogoFile_EmptyInput_ReturnsNull()
    {
        Assert.Null(IconCache.SelectBestLogoFile(Array.Empty<string>(), Base));
    }

    [Fact]
    public void SelectBestLogoFile_SettingsPackage_PicksTargetSize32()
    {
        // 「设置」包 Square44x44Logo=Images\logo.png 的真实限定符集合
        var files = P(
            "logo.png", "logo.scale-200.png", "logo.targetsize-32.png",
            "logo.targetsize-32_altform-unplated.png", "logo.targetsize-48.png",
            "logo.targetsize-32_altform-unplated_contrast-black.png");
        Assert.Equal(@"C:\pkg\Assets\Logo\logo.targetsize-32_altform-unplated.png",
            IconCache.SelectBestLogoFile(files, "logo"));
    }
}
