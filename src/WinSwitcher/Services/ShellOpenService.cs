using System.ComponentModel;
using System.Diagnostics;

namespace WinSwitcher.Services;

/// <summary>
/// 按系统默认关联打开目标（等同在资源管理器里双击）。
/// 用 System.Diagnostics.Process.Start + UseShellExecute=true 且不指定 Verb，
/// 让 Shell 走文件类型的默认动词（.md/.sql 等有默认程序时直接打开）。
/// 若没有默认打开方式，则回退到系统「选择打开方式」对话框。
/// </summary>
public static class ShellOpenService
{
    public static (bool ok, string? error) Open(string target, string? arguments = null)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = target,
                UseShellExecute = true, // 走 Shell 默认关联，等同资源管理器双击
            };
            if (!string.IsNullOrWhiteSpace(arguments))
                psi.Arguments = arguments;
            using var process = Process.Start(psi);
            return (true, null);
        }
        catch (Win32Exception ex)
        {
            // 文件不存在/路径错误时弹「选择打开方式」无意义，直接报失败
            if (ex.NativeErrorCode is 2 or 3) // ERROR_FILE_NOT_FOUND / ERROR_PATH_NOT_FOUND
                return (false, ex.Message);

            // 没有默认打开方式：弹系统「选择打开方式」对话框
            try
            {
                using var picker = Process.Start(new ProcessStartInfo
                {
                    FileName = "rundll32.exe",
                    Arguments = $"shell32.dll,OpenAs_RunDLL \"{target}\"",
                    UseShellExecute = true,
                });
                return (true, null);
            }
            catch (Exception pickEx)
            {
                return (false, pickEx.Message);
            }
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }
}