using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;

namespace Phase0.HookProbe;

public partial class MainWindow : Window
{
    private IntPtr _hookHandle = IntPtr.Zero;
    private NativeMethods.HookProc? _hookProc; // 必须保持引用，防止被 GC 回收
    private IntPtr _targetHwnd = IntPtr.Zero;
    private int _seq;
    private readonly CheckBox[] _slots;

    public MainWindow()
    {
        InitializeComponent();
        _slots = new[] { Slot0, Slot1, Slot2, Slot3, Slot4, Slot5, Slot6, Slot7, Slot8, Slot9 };
        Closing += MainWindow_Closing;
    }

    private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        UninstallHook();
    }

    // ---------- 钩子安装 / 卸载 ----------

    private void InstallButton_Click(object sender, RoutedEventArgs e)
    {
        if (_hookHandle != IntPtr.Zero)
            return;

        _hookProc = HookCallback;
        using var curProcess = Process.GetCurrentProcess();
        using var curModule = curProcess.MainModule;
        IntPtr moduleHandle = NativeMethods.GetModuleHandle(curModule?.ModuleName);

        _hookHandle = NativeMethods.SetWindowsHookEx(
            NativeMethods.WH_KEYBOARD_LL, _hookProc, moduleHandle, 0);

        if (_hookHandle == IntPtr.Zero)
        {
            int err = Marshal.GetLastWin32Error();
            Log($"安装失败，Win32 错误码 {err}");
            StatusText.Text = "安装失败";
            StatusText.Foreground = System.Windows.Media.Brushes.Red;
            return;
        }

        StatusText.Text = "已安装（全局低级钩子）";
        StatusText.Foreground = System.Windows.Media.Brushes.Green;
        InstallButton.IsEnabled = false;
        UninstallButton.IsEnabled = true;
        Log("钩子已安装。现在按住 Win + 数字键测试。");
    }

    private void UninstallButton_Click(object sender, RoutedEventArgs e) => UninstallHook();

    private void UninstallHook()
    {
        if (_hookHandle == IntPtr.Zero)
            return;
        NativeMethods.UnhookWindowsHookEx(_hookHandle);
        _hookHandle = IntPtr.Zero;
        _hookProc = null;
        Dispatcher.Invoke(() =>
        {
            StatusText.Text = "未安装";
            StatusText.Foreground = System.Windows.Media.Brushes.Red;
            InstallButton.IsEnabled = true;
            UninstallButton.IsEnabled = false;
        });
        Log("钩子已卸载。");
    }

    // ---------- 钩子回调：必须极快，不做耗时操作 ----------

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            int msg = wParam.ToInt32();
            var kb = Marshal.PtrToStructure<NativeMethods.KBDLLHOOKSTRUCT>(lParam);
            int vk = (int)kb.vkCode;

            bool isKeyDown = msg == NativeMethods.WM_KEYDOWN || msg == NativeMethods.WM_SYSKEYDOWN;
            bool isDigit = vk >= 0x30 && vk <= 0x39; // 主键盘区 0-9

            if (isDigit && isKeyDown)
            {
                // 关键判定点：数字键按下瞬间，Win 是否处于按下状态
                bool winPressed = NativeMethods.IsWinPressed();
                if (winPressed)
                {
                    int digit = vk - 0x30;
                    bool bound = Dispatcher.Invoke(() => _slots[digit].IsChecked == true);
                    int seq = ++_seq;

                    // 在 UI 线程记录日志，回调本身不阻塞
                    Dispatcher.BeginInvoke(new Action(() =>
                        Log($"#{seq} Win+{digit} | Win按下=是 | 槽位绑定={(bound ? "是" : "否")} | 决策={(bound ? "吞掉" : "放行")}")));

                    if (bound)
                    {
                        // 投递到 UI 线程做激活（激活属于较慢操作，绝不在回调里做）
                        IntPtr target = _targetHwnd;
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (target == IntPtr.Zero)
                            {
                                Log("   └─ 激活目标窗口：未设置目标");
                                return;
                            }
                            var (ok, detail) = NativeMethods.TryActivate(target);
                            Log($"   └─ 激活目标窗口：{(ok ? "成功" : "失败")} — {detail}");
                        }));
                        return new IntPtr(1); // 吞掉：阻止系统默认行为
                    }
                    // 未绑定：放行，交给 Windows 执行任务栏切换
                }
            }
        }
        return NativeMethods.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
    }

    // ---------- 目标窗口 ----------

    private void PickTargetButton_Click(object sender, RoutedEventArgs e)
    {
        // 延迟 1.5 秒，给用户时间切到想要选取的窗口
        Log("请在 1.5 秒内切换到目标窗口…");
        var timer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(1500)
        };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            IntPtr fg = NativeMethods.GetForegroundWindow();
            IntPtr selfHandle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            if (fg == IntPtr.Zero || fg == selfHandle)
            {
                Log("未捕获到有效目标窗口（当前前台可能是本程序或桌面）。");
                return;
            }
            _targetHwnd = fg;
            var sb = new StringBuilder();
            sb.Append(NativeMethods.GetWindowThreadProcessId(fg, out uint pid)).Append('/');
            sb.Append("PID ").Append(pid);
            TargetInfo.Text = $"HWND=0x{fg.ToInt64():X} ({sb})";
            TestActivateButton.IsEnabled = true;
            Log($"已选取目标窗口 HWND=0x{fg.ToInt64():X}");
        };
        timer.Start();
    }

    private void TestActivateButton_Click(object sender, RoutedEventArgs e)
    {
        var (ok, detail) = NativeMethods.TryActivate(_targetHwnd);
        Log($"手动测试激活：{(ok ? "成功" : "失败")} — {detail}（请把本程序窗口失去焦点来观察效果）");
    }

    // ---------- 日志 ----------

    private void Log(string message)
    {
        string line = $"[{DateTime.Now:HH:mm:ss.fff}] {message}";
        LogList.Items.Insert(0, line);
        while (LogList.Items.Count > 200)
            LogList.Items.RemoveAt(LogList.Items.Count - 1);
    }

    private void ClearButton_Click(object sender, RoutedEventArgs e) => LogList.Items.Clear();
}
