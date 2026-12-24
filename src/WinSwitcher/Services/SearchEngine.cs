using WinSwitcher.Models;

namespace WinSwitcher.Services;

/// <summary>
/// 候选过滤与排序。别名精确命中权重最高（架构硬约束：必须排第一），
/// 其次是标题/进程名模糊匹配。
/// </summary>
public static class SearchEngine
{
    /// <summary>按查询串过滤并排序窗口。aliasStore 可为空（第一批尚未接入时）。</summary>
    public static List<WindowInfo> Filter(IEnumerable<WindowInfo> source, string query, AliasStore? aliasStore = null)
    {
        if (string.IsNullOrWhiteSpace(query))
            return source.ToList();

        string q = query.Trim();
        // 入口解析一次别名目标句柄：避免逐窗口做完整绑定校验（含进程查询）与打分时的隐式删除副作用，
        // 失效清理统一交给 AliasStore.Prune（审查 #13）
        nint aliasHandle = aliasStore?.GetValidHandle(q) ?? 0;
        var scored = new List<(WindowInfo window, int score)>();

        foreach (var w in source)
        {
            int score = Score(w, q, aliasHandle);
            if (score > 0)
                scored.Add((w, score));
        }

        return scored
            .OrderByDescending(x => x.score)
            .ThenBy(x => x.window.Title, StringComparer.OrdinalIgnoreCase)
            .Select(x => x.window)
            .ToList();
    }

    private static int Score(WindowInfo w, string q, nint aliasHandle)
    {
        // 别名精确命中：最高权重，强制排第一
        if (aliasHandle != 0 && w.Handle == aliasHandle)
            return 1000;

        string title = w.Title;
        string proc = w.ProcessName;

        if (title.StartsWith(q, StringComparison.OrdinalIgnoreCase)) return 100;
        if (title.Contains(q, StringComparison.OrdinalIgnoreCase)) return 60;
        if (proc.StartsWith(q, StringComparison.OrdinalIgnoreCase)) return 40;
        if (proc.Contains(q, StringComparison.OrdinalIgnoreCase)) return 20;
        return 0;
    }
}
