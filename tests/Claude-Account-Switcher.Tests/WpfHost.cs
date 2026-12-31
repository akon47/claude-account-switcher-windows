using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace ClaudeAccountSwitcher.Tests;

/// <summary>진짜 창을 띄워 크기와 자리를 재는 도우미(<see cref="UiThread"/> 의 스레드에서).</summary>
internal static class WpfHost
{
    public static void Run(Action body)
    {
        ExceptionDispatchInfo? failure = null;
        UiThread.Dispatcher.Invoke(() => { try { body(); } catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); } });
        failure?.Throw();
    }

    /// <summary>창을 화면 밖에 띄우고 배치가 끝나기를 기다린다.</summary>
    public static T Show<T>(T window) where T : Window
    {
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        (window.ShowActivated, window.ShowInTaskbar, window.Left, window.Top) = (false, false, -20000, -20000);
        window.Show();
        Wait(50);
        return window;
    }

    /// <summary>그동안 화면의 일(배치 · 바인딩 · 타이머)이 돌게 둔다.</summary>
    public static void Wait(int milliseconds)
    {
        DispatcherFrame frame = new();
        DispatcherTimer timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    public static IEnumerable<T> All<T>(DependencyObject from) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(from); i++)
        {
            var child = VisualTreeHelper.GetChild(from, i);
            if (child is T hit) yield return hit;
            foreach (var deeper in All<T>(child)) yield return deeper;
        }
    }
}
