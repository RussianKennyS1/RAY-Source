
using Microsoft.Win32;
using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace RAY.Services;

public sealed class WindowsControlService
{
    private static readonly string[] StartMenuDirectories =
    {
        Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
        Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu)
    };
    private readonly WindowManagementService _windowManagementService = new();
    private static readonly Dictionary<string, string[]> ApplicationAliases =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["steam"] = new[] { "steam", "steam client" },
            ["visual studio"] = new[]
            {
                "visual studio",
                "visual studio 2022",
                "visual studio 2025",
                "vs"
            },
            ["discord"] = new[] { "discord", "discord inc" },
            ["chrome"] = new[] { "chrome", "google chrome" },
            ["edge"] = new[] { "edge", "microsoft edge" },
            ["notepad"] = new[] { "notepad", "блокнот" },
            ["calculator"] = new[] { "calculator", "калькулятор" },
            ["explorer"] = new[] { "explorer", "проводник", "file explorer" },
            ["xbox"] = new[]
            {
                "xbox",
                "xbox app",
                "xbox gaming",
                "игровая платформа xbox"
            }
        };


    public Task<string> ExecuteAsync(RayCommand command)
    {
        string result = command.Type switch
        {
            RayCommandType.LaunchApplication =>
                LaunchApplication(command.Target),

            RayCommandType.OpenFolder =>
                OpenFolder(command.Target),

            RayCommandType.OpenWebsite =>
                OpenWebsite(command.Target),

            RayCommandType.SwitchToWindow or
            RayCommandType.MinimizeWindow or
            RayCommandType.MaximizeWindow or
            RayCommandType.CloseWindow or
            RayCommandType.ExitApplication =>
                _windowManagementService.Execute(command),

            _ => "Эта команда пока не поддерживается."
        };

        return Task.FromResult(result);
    }


    private static string LaunchApplication(string applicationName)
    {
        string normalizedName = Normalize(applicationName);

        if (string.IsNullOrWhiteSpace(normalizedName))
            return "Не указано название приложения.";

        string[] searchNames = ResolveAliases(normalizedName, applicationName);

        try
        {
            // 1. Ищем обычные ярлыки меню «Пуск».
            string? shortcut = FindStartMenuShortcut(searchNames);

            if (shortcut is not null)
                return StartFile(shortcut, applicationName);

            // 2. Ищем зарегистрированные приложения в реестре.
            string? registeredApp = FindApplicationInRegistry(searchNames);

            if (registeredApp is not null)
                return StartFile(registeredApp, applicationName);

            // 3. Специальный поиск Visual Studio.
            if (searchNames.Any(x => Normalize(x).Contains("visualstudio") ||
                                     Normalize(x) == "vs"))
            {
                string? visualStudio = FindVisualStudio();

                if (visualStudio is not null)
                    return StartFile(visualStudio, applicationName);
            }

            // 4. Ищем приложения Microsoft Store и другие приложения,
            // зарегистрированные в системе.
            string? storeAppId = FindWindowsAppId(searchNames);

            if (storeAppId is not null)
                return StartWindowsApp(storeAppId, applicationName);

            // 5. Последняя попытка: стандартные системные приложения.
            string? systemApp = FindSystemApplication(searchNames);

            if (systemApp is not null)
                return StartFile(systemApp, applicationName);

            return
                $"Не удалось найти приложение «{applicationName}».\n\n" +
                "Проверены ярлыки меню «Пуск», реестр Windows, " +
                "приложения Microsoft Store и известные каталоги установки.";
        }
        catch (Exception ex)
        {
            return $"Ошибка запуска «{applicationName}»: {ex.Message}";
        }
    }

    private static string[] ResolveAliases(
        string normalizedName,
        string originalName)
    {
        foreach (var pair in ApplicationAliases)
        {
            if (Normalize(pair.Key) == normalizedName ||
                pair.Value.Any(x => Normalize(x) == normalizedName))
            {
                return pair.Value;
            }
        }

        return new[] { originalName };
    }

    private static string StartFile(
        string filePath,
        string applicationName)
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = filePath,
            UseShellExecute = true
        });

        return $"Приложение «{applicationName}» запущено.";
    }

    private static string StartWindowsApp(
        string appId,
        string applicationName)
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = "explorer.exe",
            Arguments = $"shell:AppsFolder\\{appId}",
            UseShellExecute = true
        });

        return $"Приложение «{applicationName}» запущено.";
    }

    // ---------------------------------------------------------
    // Поиск ярлыков меню «Пуск»
    // ---------------------------------------------------------

    private static string? FindStartMenuShortcut(string[] names)
    {
        var shortcuts = new List<string>();

        foreach (string directory in StartMenuDirectories)
        {
            if (!Directory.Exists(directory))
                continue;

            try
            {
                shortcuts.AddRange(
                    Directory.EnumerateFiles(
                        directory,
                        "*.lnk",
                        SearchOption.AllDirectories));
            }
            catch
            {
                // Недоступные каталоги пропускаем.
            }
        }

        foreach (string name in names)
        {
            string expected = Normalize(name);

            string? match = shortcuts.FirstOrDefault(path =>
                Normalize(Path.GetFileNameWithoutExtension(path)) == expected);

            if (match is not null)
                return match;
        }

        foreach (string name in names)
        {
            string expected = Normalize(name);

            string? match = shortcuts.FirstOrDefault(path =>
                Normalize(Path.GetFileNameWithoutExtension(path))
                    .Contains(expected));

            if (match is not null)
                return match;
        }

        return null;
    }

    // ---------------------------------------------------------
    // Поиск через реестр Windows (App Paths)
    // ---------------------------------------------------------

    private static string? FindApplicationInRegistry(string[] names)
    {
        RegistryKey[] roots =
        {
            Registry.CurrentUser,
            Registry.LocalMachine
        };

        foreach (var root in roots)
        {
            foreach (string name in names)
            {
                string normalized = Normalize(name);

                string[] candidates =
                {
                    name + ".exe",
                    normalized + ".exe"
                };

                foreach (string candidate in candidates)
                {
                    string[] registryPaths =
                    {
                        $@"Software\Microsoft\Windows\CurrentVersion\App Paths\{candidate}"
                    };

                    foreach (string registryPath in registryPaths)
                    {
                        try
                        {
                            using var key = root.OpenSubKey(registryPath);

                            string? value = key?.GetValue(null) as string;

                            if (string.IsNullOrWhiteSpace(value))
                                continue;

                            value = value.Trim().Trim('"');

                            if (File.Exists(value))
                                return value;
                        }
                        catch
                        {
                            // Пропускаем недоступные записи.
                        }
                    }
                }
            }
        }

        return null;
    }

    // ---------------------------------------------------------
    // Поиск Visual Studio через vswhere
    // ---------------------------------------------------------

    private static string? FindVisualStudio()
    {
        string programFilesX86 =
            Environment.GetFolderPath(
                Environment.SpecialFolder.ProgramFilesX86);

        string[] vswherePaths =
        {
            Path.Combine(
                programFilesX86,
                "Microsoft Visual Studio",
                "Installer",
                "vswhere.exe"),

            Path.Combine(
                Environment.GetFolderPath(
                    Environment.SpecialFolder.ProgramFiles),
                "Microsoft Visual Studio",
                "Installer",
                "vswhere.exe")
        };

        foreach (string vswhere in vswherePaths)
        {
            if (!File.Exists(vswhere))
                continue;

            try
            {
                using var process = Process.Start(new ProcessStartInfo
                {
                    FileName = vswhere,
                    Arguments = "-latest -products * -property productPath",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    CreateNoWindow = true
                });

                if (process is null)
                    continue;

                string output = process.StandardOutput.ReadToEnd();
                process.WaitForExit(5000);

                string path = output.Trim();

                if (File.Exists(path))
                    return path;
            }
            catch
            {
                // Переходим к следующему варианту.
            }
        }

        // Резервный поиск в стандартных каталогах.
        string[] roots =
        {
            Path.Combine(programFilesX86, "Microsoft Visual Studio"),
            Path.Combine(
                Environment.GetFolderPath(
                    Environment.SpecialFolder.ProgramFiles),
                "Microsoft Visual Studio")
        };

        foreach (string root in roots)
        {
            if (!Directory.Exists(root))
                continue;

            try
            {
                string? devenv = Directory
                    .EnumerateFiles(
                        root,
                        "devenv.exe",
                        SearchOption.AllDirectories)
                    .FirstOrDefault();

                if (devenv is not null)
                    return devenv;
            }
            catch
            {
                // Пропускаем недоступные каталоги.
            }
        }

        return null;
    }

    // ---------------------------------------------------------
    // Поиск приложений Microsoft Store через Get-StartApps
    // ---------------------------------------------------------

    private static string? FindWindowsAppId(string[] names)
    {
        try
        {
            const string command =
                "Get-StartApps | Select-Object Name, AppID | ConvertTo-Json -Compress";

            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments =
                    "-NoProfile -NonInteractive -Command \"" +
                    command + "\"",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            });

            if (process is null)
                return null;

            string output = process.StandardOutput.ReadToEnd();

            if (!process.WaitForExit(7000))
            {
                process.Kill();
                return null;
            }

            if (string.IsNullOrWhiteSpace(output))
                return null;

            using JsonDocument document = JsonDocument.Parse(output);

            var apps = new List<(string Name, string AppId)>();

            if (document.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in document.RootElement.EnumerateArray())
                {
                    string name = item.TryGetProperty("Name", out var n)
                        ? n.GetString() ?? ""
                        : "";

                    string appId = item.TryGetProperty("AppID", out var a)
                        ? a.GetString() ?? ""
                        : "";

                    if (!string.IsNullOrWhiteSpace(appId))
                        apps.Add((name, appId));
                }
            }
            else if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                var item = document.RootElement;

                string name = item.TryGetProperty("Name", out var n)
                    ? n.GetString() ?? ""
                    : "";

                string appId = item.TryGetProperty("AppID", out var a)
                    ? a.GetString() ?? ""
                    : "";

                if (!string.IsNullOrWhiteSpace(appId))
                    apps.Add((name, appId));
            }

            foreach (string searchName in names)
            {
                string expected = Normalize(searchName);

                var exact = apps.FirstOrDefault(app =>
                    Normalize(app.Name) == expected);

                if (!string.IsNullOrWhiteSpace(exact.AppId))
                    return exact.AppId;
            }

            foreach (string searchName in names)
            {
                string expected = Normalize(searchName);

                var partial = apps.FirstOrDefault(app =>
                    Normalize(app.Name).Contains(expected));

                if (!string.IsNullOrWhiteSpace(partial.AppId))
                    return partial.AppId;
            }
        }
        catch
        {
            // Если поиск UWP недоступен, продолжаем работу.
        }

        return null;
    }

    // ---------------------------------------------------------
    // Системные приложения
    // ---------------------------------------------------------

    private static string? FindSystemApplication(string[] names)
    {
        var knownApplications = new Dictionary<string, string[]>(
            StringComparer.OrdinalIgnoreCase)
        {
            ["notepad"] = new[] { "notepad.exe" },
            ["блокнот"] = new[] { "notepad.exe" },
            ["calculator"] = new[] { "calc.exe" },
            ["калькулятор"] = new[] { "calc.exe" },
            ["explorer"] = new[] { "explorer.exe" },
            ["проводник"] = new[] { "explorer.exe" }
        };

        foreach (string name in names)
        {
            string normalized = Normalize(name);

            foreach (var pair in knownApplications)
            {
                if (Normalize(pair.Key) != normalized)
                    continue;

                foreach (string executable in pair.Value)
                {
                    string systemPath = Path.Combine(
                        Environment.GetFolderPath(
                            Environment.SpecialFolder.System),
                        executable);

                    if (File.Exists(systemPath))
                        return systemPath;
                }
            }
        }

        return null;
    }

    // ---------------------------------------------------------
    // Открытие папок
    // ---------------------------------------------------------

    private static string OpenFolder(string folderPath)
    {
        try
        {
            folderPath = Environment.ExpandEnvironmentVariables(
                folderPath.Trim());

            folderPath = Path.GetFullPath(folderPath);

            if (!Directory.Exists(folderPath))
                return $"Папка не найдена:\n{folderPath}";

            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{folderPath}\"",
                UseShellExecute = true
            });

            return $"Открываю папку:\n{folderPath}";
        }
        catch (Exception ex)
        {
            return $"Не удалось открыть папку: {ex.Message}";
        }
    }

    // ---------------------------------------------------------
    // Открытие сайтов
    // ---------------------------------------------------------

    private static string OpenWebsite(string address)
    {
        address = address.Trim();

        if (!address.Contains("://"))
            address = "https://" + address;

        if (!Uri.TryCreate(
                address,
                UriKind.Absolute,
                out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp &&
             uri.Scheme != Uri.UriSchemeHttps))
        {
            return "Некорректный адрес сайта.";
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = uri.AbsoluteUri,
                UseShellExecute = true
            });

            return $"Открываю сайт:\n{uri.AbsoluteUri}";
        }
        catch (Exception ex)
        {
            return $"Не удалось открыть сайт: {ex.Message}";
        }
    }

    private static string Normalize(string value)
    {
        return new string(
            value.ToLowerInvariant()
                .Where(char.IsLetterOrDigit)
                .ToArray());
    }
}
