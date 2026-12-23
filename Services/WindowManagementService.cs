
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace RAY.Services;

public sealed class WindowManagementService
{
    private const int SW_MAXIMIZE = 3;
    private const int SW_MINIMIZE = 6;
    private const int SW_RESTORE = 9;

    private const uint WM_CLOSE = 0x0010;

    private const int VerificationTimeoutMs = 2500;
    private const int VerificationIntervalMs = 50;

    private delegate bool EnumWindowsProc(
        IntPtr hWnd,
        IntPtr lParam);

    private sealed record WindowInfo(
        IntPtr Handle,
        string Title,
        string ProcessName,
        int ProcessId);

    private static readonly Dictionary<string, string[]> ProcessAliases =
    new(StringComparer.OrdinalIgnoreCase)
    {
        ["steam"] = new[] { "steam" },
        ["visual studio"] = new[] { "devenv" },
        ["vs"] = new[] { "devenv" },
        ["discord"] = new[] { "discord" },
        ["chrome"] = new[] { "chrome" },
        ["google chrome"] = new[] { "chrome" },
        ["edge"] = new[] { "msedge" },
        ["microsoft edge"] = new[] { "msedge" },
        ["notepad"] = new[] { "notepad" },
        ["calculator"] = new[] { "calculatorapp", "calc" },
        ["explorer"] = new[] { "explorer" },
        ["xbox"] = new[] { "xbox", "xboxpcapp" }
    };

    public string Execute(RayCommand command)
    {
        if (string.IsNullOrWhiteSpace(command.Target))
            return "Не указано название приложения.";

        return command.Type switch
        {
            RayCommandType.SwitchToWindow =>
                ExecuteWindowCommand(command.Target, SwitchToWindow),

            RayCommandType.MinimizeWindow =>
                ExecuteWindowCommand(command.Target, MinimizeWindow),

            RayCommandType.MaximizeWindow =>
                ExecuteWindowCommand(command.Target, MaximizeWindow),

            RayCommandType.CloseWindow =>
                ExecuteWindowCommand(command.Target, CloseWindow),

            RayCommandType.ExitApplication =>
                ExitApplication(command.Target),

            _ => "Неизвестная команда управления окном."
        };
    }

    // ---------------------------------------------------------
    // Выполнение команды для найденного окна
    // ---------------------------------------------------------

    private static string ExecuteWindowCommand(
        string target,
        Func<WindowInfo, string> action)
    {
        WindowInfo? window = FindWindow(target);

        if (window is null)
        {
            if (GetRunningProcesses(target).Count > 0)
            {
                return $"Приложение «{target}» работает, " +
                       "но его открытое окно не найдено. " +
                       "Возможно, оно находится в системном трее.";
            }

            return $"Не удалось найти открытое окно «{target}». " +
                   "Убедись, что приложение запущено.";
        }

        return action(window);
    }

    // ---------------------------------------------------------
    // Поиск процессов приложения
    // ---------------------------------------------------------

    private static string[] GetProcessNames(string applicationName)
    {
        string normalizedTarget = Normalize(applicationName);

        var names = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase);

        if (string.IsNullOrWhiteSpace(normalizedTarget))
            return names.ToArray();

        names.Add(normalizedTarget);

        foreach (var pair in ProcessAliases)
        {
            string normalizedAlias = Normalize(pair.Key);

            bool matches =
                normalizedTarget == normalizedAlias ||
                pair.Value.Any(alias =>
                    Normalize(alias) == normalizedTarget);

            if (!matches)
                continue;

            foreach (string alias in pair.Value)
                names.Add(Normalize(alias));
        }

        if (normalizedTarget.Contains("visualstudio") ||
            normalizedTarget == "vs")
        {
            names.Add("devenv");
        }

        return names.ToArray();
    }

    private static List<Process> GetRunningProcesses(
        string applicationName)
    {
        var result = new List<Process>();

        foreach (string name in GetProcessNames(applicationName))
        {
            try
            {
                result.AddRange(
                    Process.GetProcessesByName(name));
            }
            catch
            {
                // Процесс мог завершиться во время поиска.
            }
        }

        return result;
    }

    // ---------------------------------------------------------
    // Поиск открытых окон
    // ---------------------------------------------------------

    private static WindowInfo? FindWindow(string applicationName)
    {
        string normalizedTarget = Normalize(applicationName);

        if (string.IsNullOrWhiteSpace(normalizedTarget))
            return null;

        var processNames = new HashSet<string>(
            GetProcessNames(applicationName),
            StringComparer.OrdinalIgnoreCase);

        var windows = new List<(WindowInfo Window, int Score)>();

        EnumWindowsProc callback = (hWnd, _) =>
        {
            if (!IsWindowVisible(hWnd))
                return true;

            int length = GetWindowTextLength(hWnd);

            if (length <= 0)
                return true;

            var titleBuilder = new StringBuilder(length + 1);

            GetWindowText(
                hWnd,
                titleBuilder,
                titleBuilder.Capacity);

            string title = titleBuilder.ToString();

            if (string.IsNullOrWhiteSpace(title))
                return true;

            GetWindowThreadProcessId(
                hWnd,
                out uint processId);

            if (processId == 0)
                return true;

            string processName;

            try
            {
                using Process process = Process.GetProcessById(
                    (int)processId);

                processName = process.ProcessName;
            }
            catch
            {
                return true;
            }

            string normalizedProcess = Normalize(processName);
            string normalizedTitle = Normalize(title);

            int score = 0;

            if (processNames.Contains(normalizedProcess))
                score += 100;

            if (normalizedTitle == normalizedTarget)
                score += 80;
            else if (normalizedTitle.Contains(normalizedTarget))
                score += 40;

            foreach (string processAlias in processNames)
            {
                if (processAlias.Length > 2 &&
                    normalizedTitle.Contains(processAlias))
                {
                    score += 20;
                }
            }

            if (score > 0)
            {
                windows.Add((
                    new WindowInfo(
                        hWnd,
                        title,
                        processName,
                        (int)processId),
                    score));
            }

            return true;
        };

        EnumWindows(callback, IntPtr.Zero);

        return windows
            .OrderByDescending(x => x.Score)
            .Select(x => x.Window)
            .FirstOrDefault();
    }

    // ---------------------------------------------------------
    // Получение всех окон процессов приложения
    // ---------------------------------------------------------

    private static List<WindowInfo> FindApplicationWindows(
        string applicationName)
    {
        var processes = GetRunningProcesses(applicationName);

        var processIds = new HashSet<int>(
            processes.Select(p => p.Id));

        foreach (Process process in processes)
            process.Dispose();

        var windows = new List<WindowInfo>();

        EnumWindowsProc callback = (hWnd, _) =>
        {
            GetWindowThreadProcessId(
                hWnd,
                out uint processId);

            if (processId == 0 ||
                !processIds.Contains((int)processId))
            {
                return true;
            }

            int length = GetWindowTextLength(hWnd);

            var titleBuilder = new StringBuilder(
                Math.Max(length + 1, 256));

            GetWindowText(
                hWnd,
                titleBuilder,
                titleBuilder.Capacity);

            string title = titleBuilder.ToString();

            string processName;

            try
            {
                using Process process = Process.GetProcessById(
                    (int)processId);

                processName = process.ProcessName;
            }
            catch
            {
                return true;
            }

            windows.Add(new WindowInfo(
                hWnd,
                title,
                processName,
                (int)processId));

            return true;
        };

        EnumWindows(callback, IntPtr.Zero);

        return windows;
    }

    // ---------------------------------------------------------
    // Переключение на окно
    // ---------------------------------------------------------

    private static string SwitchToWindow(WindowInfo window)
    {
        if (!IsWindow(window.Handle))
            return "Окно уже закрыто.";

        _ = ShowWindow(window.Handle, SW_RESTORE);

        _ = SetForegroundWindow(window.Handle);

        if (!WaitUntil(
                () => GetForegroundWindow() == window.Handle,
                500))
        {
            return $"Не удалось переключиться на «{window.Title}».";
        }

        return $"Переключился на «{window.Title}».";
    }

    // ---------------------------------------------------------
    // Сворачивание окна
    // ---------------------------------------------------------

    private static string MinimizeWindow(WindowInfo window)
    {
        if (!IsWindow(window.Handle))
            return "Окно уже закрыто.";

        _ = ShowWindow(window.Handle, SW_MINIMIZE);

        bool minimized = WaitUntil(
            () => !IsWindow(window.Handle) ||
                  IsIconic(window.Handle),
            VerificationTimeoutMs);

        if (!minimized || !IsWindow(window.Handle))
            return $"Не удалось свернуть окно «{window.Title}».";

        return $"Окно «{window.Title}» свёрнуто.";
    }

    // ---------------------------------------------------------
    // Разворачивание окна
    // ---------------------------------------------------------

    private static string MaximizeWindow(WindowInfo window)
    {
        if (!IsWindow(window.Handle))
            return "Окно уже закрыто.";

        _ = ShowWindow(window.Handle, SW_MAXIMIZE);

        bool maximized = WaitUntil(
            () => !IsWindow(window.Handle) ||
                  IsZoomed(window.Handle),
            VerificationTimeoutMs);

        if (!maximized || !IsWindow(window.Handle))
            return $"Не удалось развернуть окно «{window.Title}».";

        _ = SetForegroundWindow(window.Handle);

        return $"Окно «{window.Title}» развёрнуто.";
    }

    // ---------------------------------------------------------
    // Обычное закрытие окна
    // ---------------------------------------------------------

    private static string CloseWindow(WindowInfo window)
    {
        if (!IsWindow(window.Handle))
            return "Окно уже закрыто.";

        bool messageSent = PostMessage(
            window.Handle,
            WM_CLOSE,
            IntPtr.Zero,
            IntPtr.Zero);

        if (!messageSent)
            return $"Не удалось отправить команду закрытия «{window.Title}».";

        bool closed = WaitUntil(
            () => !IsWindow(window.Handle) ||
                  !IsWindowVisible(window.Handle),
            VerificationTimeoutMs);

        if (!closed)
        {
            return $"Не удалось закрыть окно «{window.Title}».";
        }

        return $"Окно «{window.Title}» закрыто. Приложение может продолжать работу в фоне.";
    }

    // ---------------------------------------------------------
    // Полное завершение приложения
    // ---------------------------------------------------------

    private static string ExitApplication(string applicationName)
    {
        // Не разрешаем случайно завершить оболочку Windows.
        if (Normalize(applicationName) == "explorer")
        {
            return "Полное завершение Проводника Windows заблокировано, " +
                   "поскольку это может нарушить работу рабочего стола и панели задач.";
        }

        List<Process> processes = GetRunningProcesses(applicationName);

        if (processes.Count == 0)
            return $"Приложение «{applicationName}» уже завершило работу.";

        foreach (Process process in processes)
            process.Dispose();

        // Steam закрываем штатной командой.
        if (Normalize(applicationName) == "steam")
            return ExitSteam();

        // Сначала пытаемся штатно закрыть все окна.
        List<WindowInfo> windows =
            FindApplicationWindows(applicationName);

        foreach (WindowInfo window in windows)
        {
            if (!IsWindow(window.Handle))
                continue;

            PostMessage(
                window.Handle,
                WM_CLOSE,
                IntPtr.Zero,
                IntPtr.Zero);
        }

        // Даём приложению время завершиться самостоятельно.
        bool exited = WaitUntil(
            () => !HasRunningProcesses(applicationName),
            5000);

        if (exited)
        {
            return $"Приложение «{applicationName}» полностью завершено.";
        }

        // Если процессы остались, завершаем их вместе с дочерними.
        int terminatedCount =
            TerminateRemainingProcesses(applicationName);

        // Проверяем результат принудительного завершения.
        bool forceExited = WaitUntil(
            () => !HasRunningProcesses(applicationName),
            5000);

        if (forceExited)
        {
            return $"Приложение «{applicationName}» полностью завершено. " +
                   $"Потребовалось принудительно завершить оставшиеся процессы.";
        }

        return $"Не удалось полностью завершить «{applicationName}». " +
               $"Не удалось завершить некоторые фоновые процессы. " +
               $"Количество попыток завершения: {terminatedCount}.";
    }

    private static bool HasRunningProcesses(string applicationName)
    {
        List<Process> processes = GetRunningProcesses(applicationName);

        bool running = false;

        foreach (Process process in processes)
        {
            try
            {
                if (!process.HasExited)
                    running = true;
            }
            catch
            {
                // Если состояние процесса неизвестно,
                // не объявляем приложение завершённым.
                running = true;
            }
            finally
            {
                process.Dispose();
            }
        }

        return running;
    }

    private static int TerminateRemainingProcesses(
        string applicationName)
    {
        List<Process> processes = GetRunningProcesses(applicationName);

        int terminatedCount = 0;

        foreach (Process process in processes)
        {
            try
            {
                if (process.HasExited)
                    continue;

                // Завершаем процесс вместе с его дочерними процессами.
                process.Kill(entireProcessTree: true);

                terminatedCount++;
            }
            catch (InvalidOperationException)
            {
                // Процесс уже завершился.
            }
            catch (System.ComponentModel.Win32Exception)
            {
                // Windows отказала в завершении процесса.
            }
            catch
            {
                // Остальные ошибки обработки процессов.
            }
            finally
            {
                process.Dispose();
            }
        }

        return terminatedCount;
    }

    
    // ---------------------------------------------------------
    // Штатный выход Steam
    // ---------------------------------------------------------

    private static string ExitSteam()
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "steam://exit",
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            return "Не удалось отправить Steam команду выхода: " +
                   ex.Message;
        }

        bool exited = WaitUntil(
            () =>
            {
                Process[] processes;

                try
                {
                    processes = Process.GetProcessesByName("steam");
                }
                catch
                {
                    return true;
                }

                bool running = processes.Length > 0;

                foreach (Process process in processes)
                    process.Dispose();

                return !running;
            },
            8000);

        if (exited)
            return "Steam полностью завершил работу.";

        return "Команда выхода отправлена Steam, " +
               "но процесс Steam всё ещё работает. " +
               "Возможно, клиент ожидает завершения операции.";
    }

    // ---------------------------------------------------------
    // Ожидание результата
    // ---------------------------------------------------------

    private static bool WaitUntil(
        Func<bool> condition,
        int timeoutMs = 500)
    {
        var stopwatch = Stopwatch.StartNew();

        while (stopwatch.ElapsedMilliseconds < timeoutMs)
        {
            try
            {
                if (condition())
                    return true;
            }
            catch
            {
                return false;
            }

            Thread.Sleep(VerificationIntervalMs);
        }

        try
        {
            return condition();
        }
        catch
        {
            return false;
        }
    }

    // ---------------------------------------------------------
    // Нормализация названий
    // ---------------------------------------------------------

    private static string Normalize(string value)
    {
        return new string(
            value.ToLowerInvariant()
                .Where(char.IsLetterOrDigit)
                .ToArray());
    }

    // ---------------------------------------------------------
    // Windows API
    // ---------------------------------------------------------

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(
        EnumWindowsProc enumFunc,
        IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(
        IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(
        IntPtr hWnd,
        StringBuilder text,
        int maxCount);

    [DllImport("user32.dll")]
    private static extern int GetWindowTextLength(
        IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(
        IntPtr hWnd,
        out uint processId);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(
        IntPtr hWnd,
        int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(
        IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool IsWindow(
        IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(
        IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsZoomed(
        IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(
        IntPtr hWnd,
        uint msg,
        IntPtr wParam,
        IntPtr lParam);
}
