using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using ClaudeAccountSwitcher.Controls;

namespace ClaudeAccountSwitcher.Services;

/// <summary>어느 프로그램이 어느 프로그램을 띄웠는지.</summary>
internal static class ProcessTree
{
    private const int MaxDepth = 12;

    /// <summary><paramref name="pid"/> 가 <paramref name="ancestor"/> 이거나 그것이 띄운(띄운 것이 또 띄운) 프로그램인지. 모르면 false.</summary>
    public static bool IsWithin(int pid, int ancestor)
    {
        if (ancestor <= 0) return false;
        try
        {
            var child = Process.GetProcessById(pid);
            for (int depth = 0; depth < MaxDepth; depth++)
            {
                using var current = child;
                if (current.Id == ancestor) return true;
                if (ParentOf(current) is not (> 0 and var parent)) return false;
                child = Process.GetProcessById(parent);
                if (child.StartTime <= current.StartTime) continue;
                child.Dispose(); // 띄운 프로그램은 끝났고, 그 번호를 나중에 켜진 딴 프로그램이 물려받았다
                return false;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception) { /* 그사이 끝났거나 볼 수 없는 프로그램 */ }
        return false;
    }

    private static int ParentOf(Process process) =>
        NativeMethods.NtQueryInformationProcess(process.Handle, 0, out var info, Marshal.SizeOf<NativeMethods.ProcessBasicInformation>(), out _) == 0 ? (int)info.Parent : 0;
}
