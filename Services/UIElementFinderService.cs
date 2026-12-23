
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;

namespace RAY.Services;

public sealed class UIElementSearchResult
{
    public string WindowTitle { get; init; } = string.Empty;
    public int ProcessId { get; init; }
    public UIElementInfo Element { get; init; } = null!;
    public int Score { get; init; }
    public string WindowState { get; init; } = "неизвестно";
}

public sealed class UIElementFinderService
{
    private readonly UIAutomationService _automationService;

    private static readonly HashSet<string> StopWords =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "найди", "найти", "покажи", "показать",
            "отыщи", "ищи", "мне", "пожалуйста",
            "нужна", "нужен", "нужно",
            "элемент", "элементы", "интерфейса",
            "интерфейс", "окне", "окна", "окно",
            "приложении", "приложение",
            "в", "на", "для", "из", "мой", "мою",
            "моего", "эту", "этот", "эта",
            "the", "find", "show", "please",
            "in", "window", "app", "application"
        };

    private static readonly Dictionary<string, string[]> ControlTypes =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["кнопка"] = new[] { "button" },
            ["кнопки"] = new[] { "button" },
            ["кнопку"] = new[] { "button" },
            ["кнопкой"] = new[] { "button" },
            ["button"] = new[] { "button" },

            ["поле"] = new[] { "edit", "document" },
            ["поля"] = new[] { "edit", "document" },
            ["textbox"] = new[] { "edit" },
            ["ввод"] = new[] { "edit" },

            ["список"] = new[] { "list", "listitem" },
            ["флажок"] = new[] { "checkbox" },
            ["галочка"] = new[] { "checkbox" },
            ["переключатель"] = new[] { "radiobutton", "togglebutton" },
            ["вкладка"] = new[] { "tab", "tabitem" },
            ["ссылка"] = new[] { "hyperlink" },
            ["меню"] = new[] { "menu", "menuitem" },
            ["текст"] = new[] { "text" }
        };

    private static readonly Dictionary<string, string[]> TargetSynonyms =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["закрыть"] = new[] { "close", "закрыть", "закрытие" },
            ["закрытия"] = new[] { "close", "закрыть", "закрытие" },
            ["закрытие"] = new[] { "close", "закрыть", "закрытие" },
            ["close"] = new[] { "close", "закрыть" },

            ["поиск"] = new[] { "search", "find", "поиск" },
            ["поиска"] = new[] { "search", "find", "поиск" },
            ["поиске"] = new[] { "search", "find", "поиск" },
            ["найти"] = new[] { "search", "find", "поиск" },
            ["search"] = new[] { "search", "find", "поиск" },
            ["find"] = new[] { "find", "search", "поиск" },

            ["отправить"] = new[] { "send", "submit", "отправить" },
            ["отправки"] = new[] { "send", "submit", "отправить" },
            ["отправка"] = new[] { "send", "submit", "отправить" },

            ["сохранить"] = new[] { "save", "сохранить" },
            ["сохранения"] = new[] { "save", "сохранить" },
            ["сохранение"] = new[] { "save", "сохранить" },

            ["запустить"] = new[] { "run", "start", "запустить" },
            ["запуска"] = new[] { "run", "start", "запустить" },
            ["запуск"] = new[] { "run", "start", "запустить" },

            ["микрофон"] = new[] { "microphone", "mic", "микрофон" },
            ["настройки"] = new[] { "settings", "options", "настройки" },
            ["открыть"] = new[] { "open", "открыть" },
            ["удалить"] = new[] { "delete", "remove", "удалить" },
            ["создать"] = new[] { "new", "create", "создать" },
            ["сборка"] = new[] { "build", "compile", "сборка" }
        };

    public UIElementFinderService(UIAutomationService automationService)
    {
        _automationService = automationService;
    }

    public List<UIElementSearchResult> FindElements(
        string query,
        int maxResults = 20)
    {
        var empty = new List<UIElementSearchResult>();

        if (string.IsNullOrWhiteSpace(query))
            return empty;

        maxResults = Math.Clamp(maxResults, 1, 50);

        var parsed = ParseQuery(query);

        if (parsed.TargetTerms.Count == 0)
            return empty;

        // Сначала перечисляем только верхнеуровневые окна без обхода UI-деревьев.
        // Полное дерево сканируем исключительно у окон, подходящих под запрос.
        var availableWindows = _automationService.GetOpenWindows(collectElements: false)
            .Where(window =>
                !window.Title.Contains("R.A.Y.", StringComparison.OrdinalIgnoreCase) &&
                !window.Title.Contains("Remote Assistant for You", StringComparison.OrdinalIgnoreCase))
            .Where(window => window.IsVisible && !window.IsMinimized)
            .Where(window => ApplicationMatches(
                Normalize(window.Title),
                window.ProcessId,
                parsed.Application))
            .ToList();

        // Если приложение не указано, берём активное окно. Если активным
        // оказалось само окно R.A.Y., выбираем первое доступное окно за ним.
        List<UIWindowInfo> candidateWindows;
        if (parsed.Application != null)
        {
            candidateWindows = availableWindows;
        }
        else
        {
            var activeWindow = availableWindows.FirstOrDefault(window => window.IsForeground)
                ?? availableWindows.FirstOrDefault();

            candidateWindows = activeWindow == null
                ? new List<UIWindowInfo>()
                : new List<UIWindowInfo> { activeWindow };
        }

        var results = new List<UIElementSearchResult>();

        foreach (var candidate in candidateWindows)
        {
            var window = _automationService.GetWindowWithElements(candidate.WindowHandle, parsed.ControlTypes);
            if (window == null)
                continue;

            string windowTitle = Normalize(window.Title);

            if (!ApplicationMatches(
                    windowTitle,
                    window.ProcessId,
                    parsed.Application))
            {
                continue;
            }

            foreach (var element in window.Elements)
            {
                if (element.IsOffscreen)
                    continue;

                string name = Normalize(element.Name);
                string automationId = Normalize(element.AutomationId);
                string controlType = Normalize(element.ControlType);

                if (parsed.ControlTypes.Count > 0)
                {
                    bool correctType = parsed.ControlTypes.Any(type =>
                        controlType.Contains(type));

                    if (!correctType)
                        continue;
                }

                int score = 0;
                int matchedTerms = 0;

                foreach (var target in parsed.TargetTerms)
                {
                    bool nameMatch = target.Any(term => Matches(name, term));
                    bool idMatch = target.Any(term => Matches(automationId, term));

                    if (!nameMatch && !idMatch)
                        continue;

                    matchedTerms++;
                    score += nameMatch ? 34 : 24;
                }

                // Допускаем естественные формулировки, где часть слов
                // описывает контекст, а не входит в Accessibility Name.
                int requiredMatches = parsed.TargetTerms.Count <= 1
                    ? 1
                    : Math.Max(1, (int)Math.Ceiling(parsed.TargetTerms.Count * 0.5));

                if (matchedTerms < requiredMatches)
                    continue;

                score -= (parsed.TargetTerms.Count - matchedTerms) * 5;

                if (parsed.ControlTypes.Count > 0)
                    score += 18;

                if (parsed.Application != null)
                    score += 20;

                results.Add(new UIElementSearchResult
                {
                    WindowTitle = window.Title,
                    ProcessId = window.ProcessId,
                    WindowState = window.StateDescription,
                    Element = element,
                    Score = score
                });
            }
        }

        return results
            .OrderByDescending(result => result.Score)
            .Take(maxResults)
            .ToList();
    }

    public bool HasApplicationTarget(string query) => ParseQuery(query).Application != null;

    public List<UIWindowInfo> FindApplicationWindows(string query)
    {
        var parsed = ParseQuery(query);
        if (parsed.Application == null)
            return new List<UIWindowInfo>();

        return _automationService.GetOpenWindows(collectElements: false)
            .Where(window =>
                !window.Title.Contains("R.A.Y.", StringComparison.OrdinalIgnoreCase) &&
                !window.Title.Contains("Remote Assistant for You", StringComparison.OrdinalIgnoreCase))
            .Where(window => ApplicationMatches(
                Normalize(window.Title),
                window.ProcessId,
                parsed.Application))
            .ToList();
    }

    public string DescribeWindowAvailability(string query)
    {
        var parsed = ParseQuery(query);
        if (parsed.Application == null)
            return string.Empty;

        var windows = _automationService.GetOpenWindows(collectElements: false)
            .Where(window =>
                !window.Title.Contains("R.A.Y.", StringComparison.OrdinalIgnoreCase) &&
                !window.Title.Contains("Remote Assistant for You", StringComparison.OrdinalIgnoreCase))
            .Where(window => ApplicationMatches(
                Normalize(window.Title),
                window.ProcessId,
                parsed.Application))
            .ToList();

        if (windows.Count == 0)
            return $"Приложение «{parsed.Application}» сейчас не обнаружено среди открытых окон.";

        var output = new StringBuilder();
        output.AppendLine($"СОСТОЯНИЕ ПРИЛОЖЕНИЯ: {parsed.Application}");
        foreach (var window in windows)
        {
            output.AppendLine($"Окно: {window.Title}");
            output.AppendLine($"Состояние: {window.StateDescription}");
            output.AppendLine($"PID: {window.ProcessId}");
        }

        if (windows.All(window => window.IsMinimized || !window.IsVisible))
            output.AppendLine("Окно не отображается на рабочем столе. Разверни его, чтобы R.A.Y. смог просканировать элементы.");

        return output.ToString();
    }

    public string FormatResults(
        string query,
        List<UIElementSearchResult> results)
    {
        var output = new StringBuilder();

        output.AppendLine("ПОИСК ЭЛЕМЕНТОВ ИНТЕРФЕЙСА");
        output.AppendLine($"Запрос: {query}");
        output.AppendLine();

        if (results.Count == 0)
        {
            output.AppendLine("Подходящие элементы не найдены.");
            output.AppendLine();
            output.AppendLine("Возможные причины:");
            output.AppendLine("• Элемент не предоставляется через UI Automation.");
            output.AppendLine("• Название элемента отличается от запроса.");
            output.AppendLine("• Окно приложения недоступно для сканирования.");

            return output.ToString();
        }

        output.AppendLine($"Найдено элементов: {results.Count}");
        output.AppendLine();

        for (int i = 0; i < results.Count; i++)
        {
            var result = results[i];
            var element = result.Element;

            output.AppendLine($"===== РЕЗУЛЬТАТ {i + 1} =====");
            output.AppendLine($"Окно: {result.WindowTitle}");
            output.AppendLine($"PID окна: {result.ProcessId}");
            output.AppendLine($"Состояние окна: {result.WindowState}");
            output.AppendLine($"PID элемента: {element.ProcessId}");
            output.AppendLine($"Название: {element.Name}");
            output.AppendLine($"Тип: {element.ControlType}");
            output.AppendLine($"AutomationId: {element.AutomationId}");
            output.AppendLine($"Класс: {element.ClassName}");
            output.AppendLine($"Координаты: X={element.X:F0}, Y={element.Y:F0}");
            output.AppendLine($"Размер: {element.Width:F0}x{element.Height:F0}");
            output.AppendLine($"Доступен: {element.IsEnabled}");
            output.AppendLine($"Invoke: {element.SupportsInvoke}");
            output.AppendLine($"Value: {element.SupportsValue}");
            output.AppendLine($"Toggle: {element.SupportsToggle}");
            output.AppendLine($"Selection: {element.SupportsSelection}");
            output.AppendLine($"ExpandCollapse: {element.SupportsExpandCollapse}");
            output.AppendLine($"Рейтинг совпадения: {result.Score}");
            output.AppendLine();
        }

        return output.ToString();
    }

    private static ParsedQuery ParseQuery(string query)
    {
        var parsed = new ParsedQuery();

        var words = Normalize(query)
            .Split(
                ' ',
                StringSplitOptions.RemoveEmptyEntries |
                StringSplitOptions.TrimEntries)
            .ToList();

        // Определяем приложение независимо от порядка слов.
        if (words.Any(w => w.StartsWith("яндекс")) &&
            words.Any(w => w.StartsWith("браузер") ||
                           w.StartsWith("browser")))
        {
            parsed.Application = "yandex";
            words.RemoveAll(w =>
                w.StartsWith("яндекс") ||
                w.StartsWith("браузер") ||
                w.StartsWith("browser"));
        }
        else if (words.Any(w => w.StartsWith("проводник")) ||
                 words.Contains("explorer") ||
                 words.Contains("explorer"))
        {
            parsed.Application = "explorer";
            words.RemoveAll(w =>
                w.StartsWith("проводник") ||
                w == "explorer" ||
                w == "file");
        }
        else if (words.Contains("visual") &&
                 words.Contains("studio"))
        {
            parsed.Application = "visual studio";
            words.RemoveAll(w => w == "visual" || w == "studio");
        }
        else if (words.Contains("discord"))
        {
            parsed.Application = "discord";
            words.Remove("discord");
        }
        else if (words.Contains("steam"))
        {
            parsed.Application = "steam";
            words.Remove("steam");
        }
        else if (words.Contains("chrome"))
        {
            parsed.Application = "chrome";
            words.Remove("chrome");
        }
        else if (words.Contains("edge"))
        {
            parsed.Application = "edge";
            words.Remove("edge");
        }
        else if (words.Contains("opera"))
        {
            parsed.Application = "opera";
            words.Remove("opera");
        }
        else if (words.Any(w => w.StartsWith("блокнот")) || words.Contains("notepad"))
        {
            parsed.Application = "notepad";
            words.RemoveAll(w => w.StartsWith("блокнот") || w == "notepad");
        }
        else if (words.Contains("nox"))
        {
            parsed.Application = "nox";
            words.Remove("nox");
        }
        else if (words.Contains("gmail"))
        {
            parsed.Application = "gmail";
            words.Remove("gmail");
        }

        foreach (string word in words)
        {
            if (StopWords.Contains(word))
                continue;

            if (ControlTypes.TryGetValue(word, out var types))
            {
                foreach (string type in types)
                {
                    if (!parsed.ControlTypes.Contains(type))
                        parsed.ControlTypes.Add(type);
                }

                continue;
            }

            if (TargetSynonyms.TryGetValue(word, out var synonyms))
                parsed.TargetTerms.Add(synonyms);
            else
                parsed.TargetTerms.Add(new[] { word });
        }

        return parsed;
    }

    private static bool ApplicationMatches(
        string windowTitle,
        int processId,
        string? application)
    {
        if (application == null)
            return true;

        string processName;

        try
        {
            using var process = Process.GetProcessById(processId);
            processName = Normalize(process.ProcessName);
        }
        catch
        {
            return false;
        }

        return application switch
        {
            "yandex" =>
                processName == "browser" ||
                processName.Contains("yandex") ||
                windowTitle.Contains("яндекс") ||
                windowTitle.Contains("yandex"),

            "explorer" =>
                processName == "explorer",

            "visual studio" =>
                processName == "devenv" ||
                windowTitle.Contains("visual studio"),

            "discord" =>
                processName.Contains("discord") ||
                windowTitle.Contains("discord"),

            "steam" =>
                processName == "steam" ||
                windowTitle.Contains("steam"),

            "chrome" =>
                processName == "chrome" ||
                windowTitle.Contains("chrome"),

            "edge" =>
                processName == "msedge" ||
                windowTitle.Contains("edge"),

            "opera" =>
                processName.Contains("opera") ||
                windowTitle.Contains("opera"),

            "notepad" =>
                processName == "notepad" ||
                processName == "notepad++" ||
                windowTitle.Contains("блокнот") ||
                windowTitle.Contains("notepad"),

            "nox" =>
                processName.Contains("nox") ||
                windowTitle.Contains("nox"),

            "gmail" =>
                windowTitle.Contains("gmail"),

            _ => false
        };
    }

    private static bool Matches(string source, string term)
    {
        if (string.IsNullOrWhiteSpace(source) ||
            string.IsNullOrWhiteSpace(term))
            return false;

        if (source.Contains(term, StringComparison.OrdinalIgnoreCase))
            return true;

        return source.Split(
                ' ',
                StringSplitOptions.RemoveEmptyEntries)
            .Any(word => word.StartsWith(
                term,
                StringComparison.OrdinalIgnoreCase));
    }

    private static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;

        var builder = new StringBuilder();

        foreach (char character in value.Trim().ToLowerInvariant())
        {
            builder.Append(
                char.IsLetterOrDigit(character) ? character : ' ');
        }

        return string.Join(
            " ",
            builder.ToString().Split(
                ' ',
                StringSplitOptions.RemoveEmptyEntries));
    }

    private sealed class ParsedQuery
    {
        public string? Application { get; set; }

        public List<string> ControlTypes { get; } = new();

        public List<string[]> TargetTerms { get; } = new();
    }
}
