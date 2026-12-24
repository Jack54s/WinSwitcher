using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using WinSwitcher.Native;

namespace WinSwitcher.Services;

/// <summary>
/// 按 PID 缓存进程名与图标。候选列表每次呼出都重新枚举窗口，若对每个窗口都
/// Process.GetProcessById + 提取图标会明显卡顿（审查 #13）。缓存命中时零进程查询。
/// 用短 TTL 而非每次查启动时间检测复用——否则缓存失去意义；进程复用在短窗口内极罕见，
/// 且真正的绑定失效由 IsBindingValid 的启动时间校验独立兜底。
/// </summary>
public static class IconCache
{
    private sealed record Entry(string Name, ImageSource? Icon, long CachedAt, long StartTicks);
    private sealed record FileEntry(ImageSource? Icon, long CachedAt);

    private static readonly ConcurrentDictionary<int, Entry> Cache = new();
    // UWP 宿主（ApplicationFrameHost.exe）可同时承载多个不同应用，按宿主 PID 缓存会让多个应用串图串名：
    // 这类窗口改按顶层 HWND 独立缓存，HostPids 记录「宿主 PID → 宿主启动时间」用于检测 PID 复用（审查 #3 / 第 4 轮 #1）。
    private static readonly ConcurrentDictionary<nint, Entry> HwndCache = new();
    private static readonly ConcurrentDictionary<int, long> HostPids = new();
    private static readonly ConcurrentDictionary<string, FileEntry> FileCache = new(StringComparer.OrdinalIgnoreCase);
    private const long TtlTicks = TimeSpan.TicksPerMinute;       // 成功图标缓存 1 分钟
    private const long FailTtlTicks = TimeSpan.TicksPerSecond * 10; // 失败结果只缓存 10 秒，避免永久缓存一次失败（审查 #低）

    /// <summary>
    /// 由「窗口枚举」这一事件触发（每次呼出一次），清掉不再存在的窗口/进程缓存与过期项，
    /// 避免字典只增不减及 PID/HWND 复用命中旧项（第 4 轮 #1）。
    /// 相比按时间节流：不需要定时器/计时字段，清理时机与缓存生命周期严格对齐，
    /// 窗口一关闭下次呼出即释放，且每次呼出只遍历一次，开销与可见窗口数同量级。
    /// </summary>
    public static void PruneStale(IReadOnlyCollection<int> activePids, IReadOnlyCollection<nint> activeHwnds)
    {
        long now = DateTime.UtcNow.Ticks;
        var pids = activePids as HashSet<int> ?? new HashSet<int>(activePids);
        var hwnds = activeHwnds as HashSet<nint> ?? new HashSet<nint>(activeHwnds);

        foreach (var kv in Cache)
            if (!pids.Contains(kv.Key) || now - kv.Value.CachedAt >= TtlTicks)
                Cache.TryRemove(kv);
        foreach (var kv in HwndCache)
            if (!hwnds.Contains(kv.Key) || now - kv.Value.CachedAt >= TtlTicks)
                HwndCache.TryRemove(kv);
        foreach (var kv in HostPids)
            if (!pids.Contains(kv.Key) || ProcessIdentity.GetStartTicks(kv.Key) != kv.Value)
                HostPids.TryRemove(kv.Key, out _);
        foreach (var kv in FileCache)
            if (now - kv.Value.CachedAt >= (kv.Value.Icon is not null ? TtlTicks : FailTtlTicks))
                FileCache.TryRemove(kv);
    }

    /// <summary>带 TTL 的文件/目标图标缓存：成功缓存 1 分钟、失败缓存 10 秒。</summary>
    private static ImageSource? GetOrExtract(string key, Func<string, ImageSource?> extractor)
    {
        long now = DateTime.UtcNow.Ticks;
        if (FileCache.TryGetValue(key, out var cached))
        {
            long ttl = cached.Icon is not null ? TtlTicks : FailTtlTicks;
            if (now - cached.CachedAt < ttl)
                return cached.Icon;
        }
        ImageSource? icon;
        try { icon = extractor(key); }
        catch { icon = null; }
        FileCache[key] = new FileEntry(icon, now);
        return icon;
    }

    /// <summary>一次取进程名与图标；拿不到时进程名为空、图标为 null。
    /// 传入 hWnd 可在读不到 exe 路径（提权进程）时从窗口直接取图标兜底。</summary>
    public static (string name, ImageSource? icon) Get(int pid, nint hWnd = 0)
    {
        long now = DateTime.UtcNow.Ticks;
        long startTicks = ProcessIdentity.GetStartTicks(pid);

        // 宿主标记带启动时间：PID 被复用（启动时间变化）则视为失效，立即移除旧标记
        bool isHost = HostPids.TryGetValue(pid, out long hostStartTicks);
        if (isHost && (startTicks == 0 || hostStartTicks != startTicks))
        {
            HostPids.TryRemove(pid, out _);
            isHost = false;
        }

        // 已识别为 UWP 宿主：按顶层 HWND 独立查缓存，且校验宿主进程启动时间一致（防 PID 复用命中旧项）
        if (isHost)
        {
            if (hWnd != 0 && HwndCache.TryGetValue(hWnd, out var hwndCached)
                && now - hwndCached.CachedAt < TtlTicks
                && hwndCached.StartTicks == startTicks)
                return (hwndCached.Name, hwndCached.Icon);
        }
        else if (Cache.TryGetValue(pid, out var cached)
                 && now - cached.CachedAt < TtlTicks
                 && (startTicks == 0 || cached.StartTicks == startTicks))
        {
            return (cached.Name, cached.Icon);
        }

        string name = string.Empty;
        ImageSource? icon = null;
        string? path = null;

        try
        {
            using var proc = Process.GetProcessById(pid);
            name = proc.ProcessName;
            // 优先 QueryFullProcessImageName：任务管理器等提权进程 MainModule 会「拒绝访问」，
            // 而前者只需 PROCESS_QUERY_LIMITED_INFORMATION，普通权限即可拿到完整 exe 路径。
            path = GetProcessImagePath(pid) ?? SafeMainModulePath(proc);
        }
        catch
        {
            // 系统进程 / 权限不足 / 进程已退出
        }

        // 宿主判断不只依赖路径读取成功：进程名也作为依据（第 4 轮 #1）
        bool appFrameHost = IsAppFrameHost(path) || string.Equals(name, "ApplicationFrameHost", StringComparison.OrdinalIgnoreCase);
        if (appFrameHost)
            HostPids[pid] = startTicks; // 宿主标记与启动时间绑定
        else
            HostPids.TryRemove(pid, out _); // 确认非宿主，清除可能残留的旧标记

        // UWP 应用（如「设置」）的顶层窗口属于 ApplicationFrameHost.exe，
        // 图标是框架通用图标；真实应用图标在 Windows.UI.Core.CoreWindow 子窗口的进程里
        // （如 SystemSettings.exe → 齿轮）。改从那个进程取路径与图标。
        if (hWnd != 0 && appFrameHost)
        {
            int realPid = FindCoreWindowPid(hWnd);
            if (realPid > 0 && realPid != pid)
            {
                try
                {
                    using var realProc = Process.GetProcessById(realPid);
                    string? realPath = GetProcessImagePath(realPid) ?? SafeMainModulePath(realProc);
                    if (!string.IsNullOrEmpty(realPath))
                    {
                        name = realProc.ProcessName;
                        path = realPath;
                    }
                }
                catch { /* 真实进程已退出，沿用框架图标 */ }
            }
        }

        if (!string.IsNullOrEmpty(path))
            // UWP/MSIX 应用优先取包内 AppxManifest 的 Square44x44Logo（任务栏/任务管理器同源）；
            // 这类 exe 往往没有内嵌图标资源（如 DevToys.exe），ExtractAssociatedIcon 拿不到正确图标。
            icon = TryGetPackagedAppIcon(path) ?? Extract(path);

        // 提权进程连路径都拿不到时，从窗口 WM_GETICON 直接要图标（不需要进程权限）
        if (icon is null && hWnd != 0)
            icon = GetWindowIcon(hWnd);

        var entry = new Entry(name, icon, now, startTicks);
        if (appFrameHost)
        {
            // 宿主：只按顶层 HWND 缓存该具体应用；不写 Cache[pid]，也不写共享的其它键
            if (hWnd != 0)
                HwndCache[hWnd] = entry;
        }
        else
        {
            Cache[pid] = entry;
        }
        return (entry.Name, entry.Icon);
    }

    /// <summary>路径是否为 UWP 应用容器宿主 ApplicationFrameHost.exe。</summary>
    private static bool IsAppFrameHost(string? path) =>
        !string.IsNullOrEmpty(path)
        && string.Equals(Path.GetFileName(path), "ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase);

    /// <summary>从 UWP 顶层窗口的子窗口 Windows.UI.Core.CoreWindow 取真实应用进程 PID。</summary>
    private static int FindCoreWindowPid(nint hWnd)
    {
        int realPid = 0;
        NativeMethods.EnumWindowsProc cb = (child, _) =>
        {
            var sb = new System.Text.StringBuilder(256);
            int n = NativeMethods.GetClassName(child, sb, sb.Capacity);
            if (n > 0 && string.Equals(sb.ToString(), "Windows.UI.Core.CoreWindow", StringComparison.OrdinalIgnoreCase))
            {
                NativeMethods.GetWindowThreadProcessId(child, out uint pid);
                if (pid != 0) { realPid = (int)pid; return false; } // 找到即停止
            }
            return true;
        };
        try { NativeMethods.EnumChildWindows(hWnd, cb, IntPtr.Zero); }
        catch { /* 忽略 */ }
        return realPid;
    }

    /// <summary>通过 WM_GETICON 取窗口图标；返回窗口自有的 HICON，调用方不要 DestroyIcon。</summary>
    private static ImageSource? GetWindowIcon(nint hWnd)
    {
        foreach (int which in new[] { NativeMethods.ICON_BIG, NativeMethods.ICON_SMALL })
        {
            IntPtr res = NativeMethods.SendMessageTimeout(
                hWnd, NativeMethods.WM_GETICON,
                new IntPtr(which), IntPtr.Zero,
                NativeMethods.SMTO_ABORTIFHUNG, 200, out IntPtr hIcon);
            if (res != IntPtr.Zero && hIcon != IntPtr.Zero)
            {
                try
                {
                    using var icon = Icon.FromHandle(hIcon);
                    return ToFrozen(icon);
                }
                catch { return null; }
            }
        }
        return null;
    }

    /// <summary>用低权限要求的方式取进程完整 exe 路径；失败返回 null。</summary>
    private static string? GetProcessImagePath(int pid)
    {
        IntPtr hProc = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
        if (hProc == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            uint size = (uint)sb.Capacity;
            return NativeMethods.QueryFullProcessImageName(hProc, 0, sb, ref size)
                ? sb.ToString()
                : null;
        }
        finally
        {
            NativeMethods.CloseHandle(hProc);
        }
    }

    private static string? SafeMainModulePath(Process proc)
    {
        try { return proc.MainModule?.FileName; }
        catch { return null; }
    }

    /// <summary>仅取图标（保留旧调用兼容）。</summary>
    public static ImageSource? GetIcon(int pid) => Get(pid).icon;

    /// <summary>按路径取文件/文件夹图标（@ 文件别名候选用），按路径缓存。</summary>
    public static ImageSource? GetFileIcon(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;
        return GetOrExtract(path, p => Directory.Exists(p) ? GetFolderIcon() : Extract(p));
    }

    /// <summary>按结构化目标取图标：文件夹用系统文件夹图标，网址用默认浏览器图标，文件用关联图标。</summary>
    public static ImageSource? GetTargetIcon(FileAliasEntry entry)
    {
        if (entry is null) return null;
        string key = entry.Type switch
        {
            LaunchTargetType.Folder => "__folder__",
            LaunchTargetType.Url => "__browser__",
            _ => "file:" + entry.Target
        };
        return GetOrExtract(key, _ => key switch
        {
            "__folder__" => GetFolderIcon(),
            "__browser__" => GetDefaultBrowserIcon(),
            _ => Extract(entry.Target)
        });
    }

    /// <summary>用 Shell 取标准文件夹图标（SHGetFileInfo + FILE_ATTRIBUTE_DIRECTORY）。</summary>
    private static ImageSource? GetFolderIcon()
    {
        var shfi = new NativeMethods.SHFILEINFO();
        IntPtr res = NativeMethods.SHGetFileInfo(
            "Folder",
            NativeMethods.FILE_ATTRIBUTE_DIRECTORY,
            out shfi,
            (uint)Marshal.SizeOf<NativeMethods.SHFILEINFO>(),
            NativeMethods.SHGFI_ICON | NativeMethods.SHGFI_SMALLICON | NativeMethods.SHGFI_USEFILEATTRIBUTES);
        if (res == IntPtr.Zero || shfi.hIcon == IntPtr.Zero)
            return null;
        try
        {
            using var icon = Icon.FromHandle(shfi.hIcon);
            return ToFrozen(icon);
        }
        finally
        {
            NativeMethods.DestroyIcon(shfi.hIcon);
        }
    }

    /// <summary>查询系统 .html 关联的默认浏览器并取其图标；失败再回退常见浏览器路径。</summary>
    private static ImageSource? GetDefaultBrowserIcon()
    {
        string? exe = QueryDefaultBrowserExe();
        if (!string.IsNullOrEmpty(exe))
        {
            var icon = Extract(exe);
            if (icon is not null) return icon;
        }

        // 回退：按常见安装路径找第一个存在且有图标的浏览器
        string[] candidates =
        {
            @"C:\Program Files\Google\Chrome\Application\chrome.exe",
            @"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe",
            @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
            @"C:\Program Files\Microsoft\Edge\Application\msedge.exe",
            @"C:\Program Files\Mozilla Firefox\firefox.exe"
        };
        foreach (var path in candidates)
        {
            if (!File.Exists(path)) continue;
            var icon = Extract(path);
            if (icon is not null) return icon;
        }
        return null;
    }

    /// <summary>AssocQueryString(ASSOCSTR_EXECUTABLE, ".html") 返回默认浏览器 exe 路径。
    /// 第一次 pszOut=null 仅查询所需长度，成功时返回 S_FALSE(1) 而非 S_OK(0)（审查 #7）。</summary>
    private static string? QueryDefaultBrowserExe()
    {
        const int S_OK = 0;
        const int S_FALSE = 1;
        uint size = 0;
        int hr = NativeMethods.AssocQueryString(
            NativeMethods.ASSOCF_NONE, NativeMethods.ASSOCSTR_EXECUTABLE,
            ".html", null, null, ref size);
        if ((hr != S_OK && hr != S_FALSE) || size == 0) return null;

        var sb = new StringBuilder((int)size + 1);
        hr = NativeMethods.AssocQueryString(
            NativeMethods.ASSOCF_NONE, NativeMethods.ASSOCSTR_EXECUTABLE,
            ".html", null, sb, ref size);
        if (hr != S_OK) return null;
        return sb.ToString().Trim('"');
    }

    private static ImageSource? ToFrozen(Icon icon)
    {
        var bmp = Imaging.CreateBitmapSourceFromHIcon(
            icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        bmp.Freeze();
        return bmp;
    }

    private sealed record PackageLogoInfo(string? LogoDir, string? BaseName, string? LogoFull);
    private static readonly PackageLogoInfo NotPackaged = new(null, null, null);
    // 按 exe 路径缓存 manifest 解析与 logo 目录定位，避免同一包多个窗口重复解析 XML（第 4 轮 #2）
    private static readonly ConcurrentDictionary<string, PackageLogoInfo> PackageLogoCache = new(StringComparer.OrdinalIgnoreCase);

    // 除 WindowsApps/SystemApps 外，内置「设置」等系统 UWP 包位于 C:\Windows\ImmersiveControlPanel，
    // 也带自己的 AppxManifest.xml；上一版正是靠它取到与任务栏同源的 Square44x44Logo。
    private static bool IsPackagedInstallPath(string dir) =>
        dir.IndexOf("\\WindowsApps\\", StringComparison.OrdinalIgnoreCase) >= 0
        || dir.IndexOf("\\SystemApps\\", StringComparison.OrdinalIgnoreCase) >= 0
        || string.Equals(Path.GetFileName(dir), "ImmersiveControlPanel", StringComparison.OrdinalIgnoreCase);

    private static bool IsAppsRoot(string dir)
    {
        string name = Path.GetFileName(dir);
        return string.Equals(name, "WindowsApps", StringComparison.OrdinalIgnoreCase)
            || string.Equals(name, "SystemApps", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 定位 MSIX/UWP 包内 AppxManifest.xml 对应的 Square44x44Logo：
    /// 仅处理 WindowsApps/SystemApps 下的标准包路径（避免普通程序误用祖先目录的清单），
    /// 按运行中 exe 匹配 Application/@Executable（兼容省略 Executable 时按 Id.exe），
    /// 取该 Application 下的 VisualElements，防止多应用包取错 Logo。
    /// </summary>
    private static PackageLogoInfo ResolvePackageLogo(string exePath)
    {
        try
        {
            string? dir = Path.GetDirectoryName(exePath);
            if (string.IsNullOrEmpty(dir) || !IsPackagedInstallPath(dir)) return NotPackaged;

            // 从 exe 目录向上找包根 AppxManifest.xml，但不越过 WindowsApps/SystemApps 根
            string? manifest = null, pkgRoot = null;
            for (int i = 0; i < 6 && dir is not null; i++)
            {
                var candidate = Path.Combine(dir, "AppxManifest.xml");
                if (File.Exists(candidate)) { manifest = candidate; pkgRoot = dir; break; }
                string? parent = Path.GetDirectoryName(dir);
                if (parent is null || IsAppsRoot(parent)) break;
                dir = parent;
            }
            if (manifest is null || pkgRoot is null) return NotPackaged;

            var doc = XDocument.Load(manifest);
            string relExe = Path.GetRelativePath(pkgRoot, exePath).Replace('\\', '/');
            // 用 LocalName 匹配，避免硬编码 uap 命名空间版本
            var app = doc.Descendants()
                .FirstOrDefault(e => e.Name.LocalName == "Application" && AppMatchesExe(e, relExe));
            if (app is null) return NotPackaged;

            var visual = app.Elements()
                .FirstOrDefault(e => e.Name.LocalName == "VisualElements" && e.Attribute("Square44x44Logo") is not null);
            var logoAttr = visual?.Attribute("Square44x44Logo")?.Value;
            if (string.IsNullOrWhiteSpace(logoAttr)) return NotPackaged;

            string logoFull = Path.Combine(pkgRoot, logoAttr.Replace('/', Path.DirectorySeparatorChar));
            string? logoDir = Path.GetDirectoryName(logoFull);
            string baseName = Path.GetFileNameWithoutExtension(logoFull);
            if (logoDir is null || string.IsNullOrEmpty(baseName)) return NotPackaged;
            return new PackageLogoInfo(logoDir, baseName, logoFull);
        }
        catch { return NotPackaged; }
    }

    private static bool AppMatchesExe(XElement app, string relExe)
    {
        string? exe = app.Attribute("Executable")?.Value;
        if (string.IsNullOrEmpty(exe))
            exe = app.Attribute("Id")?.Value + ".exe"; // 省略 Executable 时默认 <Id>.exe
        return !string.IsNullOrEmpty(exe)
            && string.Equals(exe.Replace('\\', '/'), relExe, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 纯函数：按 MSIX 资源限定符规则从候选 PNG 完整路径中选出最合适的 logo。
    /// 兼容限定符顺序任意（targetsize-32_altform-unplated 或 altform-unplated_targetsize-32）、
    /// lightunplated 变体与多种尺寸/缩放；优先 32px 与任务栏同款的 unplated 无底盘图标。
    /// 无合适候选返回 null。
    /// </summary>
    public static string? SelectBestLogoFile(IEnumerable<string> candidateFiles, string baseName, int targetSize = 32)
    {
        string prefix = baseName + ".";
        string plain = baseName + ".png";
        double bestScore = double.NegativeInfinity;
        string? best = null;

        foreach (var file in candidateFiles)
        {
            string name = Path.GetFileName(file);
            if (!name.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) continue;

            bool isPlain = string.Equals(name, plain, StringComparison.OrdinalIgnoreCase);
            string? qualifiers;
            if (isPlain) qualifiers = "";
            else if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                qualifiers = name.Substring(prefix.Length, name.Length - prefix.Length - 4); // 去掉 ".png"
            else continue;

            double score;
            if (isPlain)
            {
                score = -100; // 无尺寸限定符的原始文件作为兜底
            }
            else
            {
                int? target = null, scale = null;
                bool unplated = false, lightUnplated = false, otherAltForm = false;
                foreach (var token in qualifiers.Split('_'))
                {
                    if (token.StartsWith("targetsize-", StringComparison.OrdinalIgnoreCase)
                        && int.TryParse(token.Substring("targetsize-".Length), out int ts))
                        target = ts;
                    else if (token.StartsWith("scale-", StringComparison.OrdinalIgnoreCase)
                        && int.TryParse(token.Substring("scale-".Length), out int sc))
                        scale = sc;
                    else if (string.Equals(token, "altform-unplated", StringComparison.OrdinalIgnoreCase))
                        unplated = true;
                    else if (string.Equals(token, "altform-lightunplated", StringComparison.OrdinalIgnoreCase))
                        lightUnplated = true;
                    else if (token.StartsWith("altform-", StringComparison.OrdinalIgnoreCase))
                        otherAltForm = true;
                }
                score = target.HasValue ? 100 - Math.Abs(target.Value - targetSize)
                      : scale.HasValue ? 20 - Math.Abs(scale.Value - 200) / 100.0
                      : -100;
                if (unplated) score += 10;
                else if (lightUnplated) score += 8;
                if (otherAltForm) score -= 30;
            }

            if (score > bestScore || (score == bestScore && best is not null
                && string.CompareOrdinal(file, best) < 0))
            {
                bestScore = score;
                best = file;
            }
        }
        return best;
    }

    /// <summary>
    /// 从 MSIX / UWP 应用包内的 AppxManifest.xml 读取 uap:VisualElements 的 Square44x44Logo，
    /// 按候选列表的显示尺寸（约 22px）从包内全部限定符变体中挑最合适的 PNG 加载。
    /// 这正是任务栏与任务管理器显示 UWP 应用图标的同源来源——多数 UWP 的 exe 没有内嵌图标资源
    /// （如 DevToys.exe 的 RT_ICON/RT_GROUP_ICON 为空），ExtractAssociatedIcon 只能拿到通用图标。
    /// 非打包应用返回 null，由调用方回退到 Extract。
    /// </summary>
    private static ImageSource? TryGetPackagedAppIcon(string exePath)
    {
        try
        {
            if (!PackageLogoCache.TryGetValue(exePath, out var info))
            {
                info = ResolvePackageLogo(exePath);
                PackageLogoCache[exePath] = info; // 含 NotPackaged 哨兵，避免重复解析
            }
            if (info.LogoDir is null || info.BaseName is null) return null;

            var files = Directory.GetFiles(info.LogoDir, info.BaseName + "*.png", SearchOption.TopDirectoryOnly);
            string? chosen = SelectBestLogoFile(files, info.BaseName) ?? info.LogoFull;
            if (chosen is null || !File.Exists(chosen)) return null;
            return GetOrExtract(chosen, LoadPng); // 按文件路径缓存解码结果，避免重复解码
        }
        catch { return null; }
    }

    private static ImageSource? LoadPng(string file)
    {
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad; // 立即解码入内存，避免锁定包内文件
        bmp.UriSource = new Uri(file, UriKind.Absolute);
        bmp.EndInit();
        bmp.Freeze(); // 冻结后跨线程安全，与 Extract 一致
        return bmp;
    }

    private static ImageSource? Extract(string path)
    {
        try
        {
            using var icon = Icon.ExtractAssociatedIcon(path);
            if (icon is null)
                return null;

            var bmp = Imaging.CreateBitmapSourceFromHIcon(
                icon.Handle,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            bmp.Freeze(); // 冻结后跨线程安全，避免绑定时的线程问题
            return bmp;
        }
        catch
        {
            return null;
        }
    }
}
