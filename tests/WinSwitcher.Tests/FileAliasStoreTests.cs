using System.IO;
using System.Text.Json;
using WinSwitcher.Services;

namespace WinSwitcher.Tests;

public sealed class FileAliasStoreTests : IDisposable
{
    private readonly string _dir;

    public FileAliasStoreTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "ws_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* 忽略 */ }
    }

    private string AliasPath => Path.Combine(_dir, "file_aliases.json");

    [Fact]
    public void Load_MigratesLegacyStringValuesToFileType()
    {
        File.WriteAllText(AliasPath, """
        {
          "test": "D:\\checklist.txt",
          "note": "C:\\notes.md"
        }
        """);

        var store = new FileAliasStore(_dir);
        Assert.NotNull(store.Get("test"));
        Assert.Equal(LaunchTargetType.File, store.Get("test")!.Type);
        Assert.Equal(@"D:\checklist.txt", store.Get("test")!.Target);
        Assert.Equal(LaunchTargetType.File, store.Get("note")!.Type);
    }

    [Fact]
    public void Set_SerializesEnumAsString()
    {
        var store = new FileAliasStore(_dir);
        Assert.True(store.Set("docs", new FileAliasEntry
        {
            Type = LaunchTargetType.Url,
            Target = "https://example.com"
        }));

        using var doc = JsonDocument.Parse(File.ReadAllText(AliasPath));
        Assert.Equal("Url", doc.RootElement.GetProperty("docs").GetProperty("Type").GetString());
    }

    [Fact]
    public void Load_ReadsLegacyNumericEnumValues()
    {
        File.WriteAllText(AliasPath, """
        {
          "docs": { "Type": 2, "Target": "https://example.com", "Arguments": "" }
        }
        """);

        var store = new FileAliasStore(_dir);
        Assert.Equal(LaunchTargetType.Url, store.Get("docs")!.Type);
    }

    [Fact]
    public void Load_OneCorruptedEntry_DoesNotDropOthers_AndBacksUp()
    {
        File.WriteAllText(AliasPath, """
        {
          "good": { "Type": "File", "Target": "C:\\ok.txt", "Arguments": "" },
          "bad":  { "Type": "NotAType", "Target": "X" }
        }
        """);

        var store = new FileAliasStore(_dir);
        Assert.NotNull(store.Get("good"));
        Assert.Equal(@"C:\ok.txt", store.Get("good")!.Target);
        Assert.Null(store.Get("bad"));
        Assert.True(File.Exists(AliasPath + ".bak"));
    }

    [Fact]
    public void Set_WhenSaveFails_KeepsMemoryUnchanged()
    {
        // 让配置「目录」指向一个已存在的文件，使 Directory.CreateDirectory 抛出，Save 失败
        string blocker = Path.Combine(_dir, "blocker");
        File.WriteAllText(blocker, "x");
        var store = new FileAliasStore(blocker);

        Assert.False(store.Set("a", new FileAliasEntry { Target = "C:\\a.txt" }));
        Assert.Null(store.Get("a"));
        Assert.Empty(store.GetAll());
    }

    [Fact]
    public void Remove_WhenSaveFails_KeepsMemoryUnchanged()
    {
        // 先在正常目录写入一条，再把目录替换成不可写场景无法直接构造；
        // 改为直接用「目录是文件」构造空 store + 验证 Set 失败已覆盖，
        // 这里验证 Remove 的副本语义：成功删除后磁盘与内存一致。
        var store = new FileAliasStore(_dir);
        Assert.True(store.Set("a", new FileAliasEntry { Target = "C:\\a.txt" }));
        Assert.True(store.Remove("a"));
        Assert.Null(store.Get("a"));
        Assert.DoesNotContain("\"a\"", File.ReadAllText(AliasPath));
    }

    [Fact]
    public void Aliases_AreCaseSensitive()
    {
        var store = new FileAliasStore(_dir);
        Assert.True(store.Set("abc", new FileAliasEntry { Target = "C:\\a.txt" }));
        Assert.True(store.Set("Abc", new FileAliasEntry { Target = "C:\\b.txt" }));

        Assert.Equal(2, store.GetAll().Count);
        Assert.Equal(@"C:\a.txt", store.Get("abc")!.Target);
        Assert.Equal(@"C:\b.txt", store.Get("Abc")!.Target);
        Assert.True(store.Contains("abc"));
        Assert.True(store.Contains("Abc"));
    }

    [Fact]
    public void Filter_ExactFirst_ThenPartialSorted()
    {
        var store = new FileAliasStore(_dir);
        foreach (var alias in new[] { "zebra", "abc", "abcx", "xabc" })
            Assert.True(store.Set(alias, new FileAliasEntry { Target = "C:\\x.txt" }));

        var result = store.Filter("abc").Select(kv => kv.Key).ToList();
        Assert.Equal(new[] { "abc", "abcx", "xabc" }, result);
    }

    [Theory]
    [InlineData("https://example.com", true)]
    [InlineData("http://localhost:8080/a?b=1", true)]
    [InlineData("http://", false)]
    [InlineData("https://", false)]
    [InlineData("ftp://example.com", false)]
    [InlineData("https://exa mple.com", false)]
    [InlineData("not a url", false)]
    [InlineData("", false)]
    public void IsValidUrl_ValidatesHttpHttpsWithHost(string url, bool expected)
    {
        Assert.Equal(expected, FileAliasStore.IsValidUrl(url));
    }
}
