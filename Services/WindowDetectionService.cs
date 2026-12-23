
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace RAY.Services;

public sealed class WindowDetectionService
{
    private const uint MONITOR_DEFAULTTONEAREST = 2;

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(
        IntPtr hwnd,
        uint dwFlags);
    private readonly ScreenCaptureService _screenCaptureService = new();

    private delegate bool EnumWindowsProc(
        IntPtr hWnd,
        IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(
        EnumWindowsProc callback,
        IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(
        IntPtr hWnd,
        StringBuilder text,
        int maxCount);

    [DllImport("user32.dll")]
    private static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsZoomed(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(
        IntPtr hWnd,
        out RECT rect);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(
        IntPtr hWnd,
        out uint processId);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    public sealed class WindowInfo
    {
        public IntPtr Handle { get; init; }
        public string Title { get; init; } = "";
        public string ProcessName { get; init; } = "";
        public int ProcessId { get; init; }

        public int X { get; init; }
        public int Y { get; init; }
        public int Width { get; init; }
        public int Height { get; init; }

        public bool IsMinimized { get; init; }
        public bool IsMaximized { get; init; }
        public bool IsForeground { get; init; }
        
        public string MonitorName { get; set; } = "Не определён";

        public string State =>
            IsMinimized
                ? "Свёрнуто"
                : IsMaximized
                    ? "Развёрнуто"
                    : "Обычное";

        public override string ToString()
        {
            return
                $"{Title} | {ProcessName} | " +
                $"PID: {ProcessId} | " +
                $"X:{X}, Y:{Y}, " +
                $"W:{Width}, H:{Height} | " +
                $"{State}";
        }
    }

    private sealed class MonitorEntry
    {
        public ScreenCaptureService.MonitorInfo Info { get; init; } =
            null!;

        public string Name { get; init; } = "";
    }

    public List<WindowInfo> GetOpenWindows()
    {
        var windows = new List<WindowInfo>();

        IntPtr foregroundWindow = GetForegroundWindow();

        EnumWindows((hWnd, lParam) =>
        {
            try
            {
                if (!IsWindowVisible(hWnd))
                    return true;

                int titleLength = GetWindowTextLength(hWnd);

                if (titleLength <= 0)
                    return true;

                var titleBuilder = new StringBuilder(titleLength + 1);

                GetWindowText(
                    hWnd,
                    titleBuilder,
                    titleBuilder.Capacity);

                string title = titleBuilder.ToString().Trim();

                if (string.IsNullOrWhiteSpace(title))
                    return true;

                if (!GetWindowRect(hWnd, out RECT rect))
                    return true;

                GetWindowThreadProcessId(
                    hWnd,
                    out uint processId);

                string processName = "Unknown";

                try
                {
                    using Process process =
                        Process.GetProcessById((int)processId);

                    processName = process.ProcessName;
                }
                catch
                {
                    // Процесс мог завершиться во время сканирования.
                }

                windows.Add(new WindowInfo
                {
                    Handle = hWnd,
                    Title = title,
                    ProcessName = processName,
                    ProcessId = (int)processId,

                    X = rect.Left,
                    Y = rect.Top,

                    Width = rect.Right - rect.Left,
                    Height = rect.Bottom - rect.Top,

                    IsMinimized = IsIconic(hWnd),
                    IsMaximized = IsZoomed(hWnd),

                    IsForeground = hWnd == foregroundWindow
                });
            }
            catch
            {
                // Ошибка одного окна не останавливает сканирование.
            }

            return true;
        }, IntPtr.Zero);

        return windows;
    }

    private List<MonitorEntry> GetOrderedMonitors()
    {
        var monitors = _screenCaptureService
            .GetMonitors()
            .OrderBy(m => m.X)
            .ThenBy(m => m.Y)
            .ToList();

        var result = new List<MonitorEntry>();

        for (int i = 0; i < monitors.Count; i++)
        {
            var monitor = monitors[i];

            string name = monitor.IsPrimary
                ? $"Монитор {i + 1} (основной)"
                : $"Монитор {i + 1}";

            result.Add(new MonitorEntry
            {
                Info = monitor,
                Name = name
            });
        }

        return result;
    }

    private static long GetIntersectionArea(
        WindowInfo window,
        ScreenCaptureService.MonitorInfo monitor)
    {
        if (window.Width <= 0 || window.Height <= 0)
            return 0;

        int left = Math.Max(window.X, monitor.X);
        int top = Math.Max(window.Y, monitor.Y);

        int right = Math.Min(
            window.X + window.Width,
            monitor.X + monitor.Width);

        int bottom = Math.Min(
            window.Y + window.Height,
            monitor.Y + monitor.Height);

        if (right <= left || bottom <= top)
            return 0;

        return (long)(right - left) * (bottom - top);
    }

    private static void AssignMonitors(
     List<WindowInfo> windows,
     List<MonitorEntry> monitors)
    {
        foreach (WindowInfo window in windows)
        {
            if (window.IsMinimized)
            {
                window.MonitorName = "Свёрнуто";
                continue;
            }

            IntPtr monitorHandle = MonitorFromWindow(
                window.Handle,
                MONITOR_DEFAULTTONEAREST);

            var monitor = monitors.FirstOrDefault(
                m => m.Info.Handle == monitorHandle);

            window.MonitorName = monitor?.Name
                ?? "Монитор не определён";
        }
    }

    public string GetWindowsDescription()
    {
        List<WindowInfo> windows = GetOpenWindows();
        List<MonitorEntry> monitors = GetOrderedMonitors();

        AssignMonitors(windows, monitors);

        var result = new StringBuilder();

        result.AppendLine("АНАЛИЗ МОНИТОРОВ WINDOWS");
        result.AppendLine();

        result.AppendLine(
            $"Количество мониторов: {monitors.Count}");

        result.AppendLine(
            $"Обнаружено окон: {windows.Count}");

        result.AppendLine();

        foreach (MonitorEntry monitor in monitors)
        {
            var info = monitor.Info;

            result.AppendLine(
                $"========== {monitor.Name} ==========");

            result.AppendLine(
                $"Координаты: X={info.X}, Y={info.Y}");

            result.AppendLine(
                $"Разрешение: {info.Width}x{info.Height}");

            result.AppendLine();

            var monitorWindows = windows
                .Where(w =>
                    w.MonitorName == monitor.Name ||
                    w.MonitorName.StartsWith(
                        monitor.Name + " (",
                        StringComparison.Ordinal))
                .OrderByDescending(w => w.IsForeground)
                .ToList();

            if (monitorWindows.Count == 0)
            {
                result.AppendLine("Окон не обнаружено.");
                result.AppendLine();
                continue;
            }

            foreach (WindowInfo window in monitorWindows)
            {
                result.AppendLine(
                    window.IsForeground
                        ? "[АКТИВНОЕ ОКНО]"
                        : "[ОКНО]");

                result.AppendLine(
                    $"Приложение: {window.ProcessName}");

                result.AppendLine(
                    $"Заголовок: {window.Title}");

                result.AppendLine(
                    $"Координаты: X={window.X}, Y={window.Y}");

                result.AppendLine(
                    $"Размер: {window.Width}x{window.Height}");

                result.AppendLine(
                    $"Состояние: {window.State}");

                result.AppendLine();
            }
        }

        var minimizedWindows = windows
            .Where(w => w.IsMinimized)
            .ToList();

        if (minimizedWindows.Count > 0)
        {
            result.AppendLine("========== СВЁРНУТЫЕ ОКНА ==========");

            foreach (WindowInfo window in minimizedWindows)
            {
                result.AppendLine(
                    $"{window.Title} | {window.ProcessName}");
            }

            result.AppendLine();
        }

        return result.ToString();
    }
}
