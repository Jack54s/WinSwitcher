using WinSwitcher.Models;

namespace WinSwitcher.Services;

/// <summary>
/// 候选过滤与排序。第一批：标题/进程模糊匹配。
/// 别名精确优先将在 AliasStore 接入后补齐（架构约束：精确命中必须排第一）。
/// </summary>
public static class SearchEngine
{
    /// <summary>按查询串过滤窗口。返回按相关度排序的结果。</summary>
    public static List<WindowInfo> Filter(IEnumerable<WindowInfo> source, string query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return source.ToList();

        string q = query.Trim();
        var scored = new List<(WindowInfo window, int score)>();

        foreach (var w in source)
        {
            int score = Score(w, q);
            if (score > 0)
                scored.Add((w, score));
        }

        return scored
            .OrderByDescending(x => x.score)
            .ThenBy(x => x.window.Title, StringComparer.OrdinalIgnoreCase)
            .Select(x => x.window)
            .ToList();
    }

    private static int Score(WindowInfo w, string q)
    {
        // TODO(alias): 别名精确命中权重最高，接入 AliasStore 后在此处理。
        string title = w.Title;
        string proc = w.ProcessName;

        if (title.StartsWith(q, StringComparison.OrdinalIgnoreCase)) return 100;
        if (title.Contains(q, StringComparison.OrdinalIgnoreCase)) return 60;
        if (proc.StartsWith(q, StringComparison.OrdinalIgnoreCase)) return 40;
        if (proc.Contains(q, StringComparison.OrdinalIgnoreCase)) return 20;
        return 0;
    }
}
