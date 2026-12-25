
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;

namespace RAY.Services;

public sealed class UIActionService
{
    private readonly MouseControlService _mouse;
    private readonly KeyboardControlService _keyboard;

    public UIActionService(
        MouseControlService mouse,
        KeyboardControlService keyboard)
    {
        _mouse = mouse;
        _keyboard = keyboard;
    }

    // ---------------------------------------------------------
    // ЗАКРЫТИЕ КОНКРЕТНОЙ ВКЛАДКИ
    // ---------------------------------------------------------

    public async Task<string> CloseTabAsync(
        int processId,
        string tabName,
        CancellationToken cancellationToken = default)
    {
        if (processId <= 0 || string.IsNullOrWhiteSpace(tabName))
            return "Не удалось определить приложение или название вкладки.";

        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            AutomationElement? targetTab = null;
            AutomationElement? targetWindow = null;
            string expected = NormalizeTabName(tabName);

            var root = AutomationElement.RootElement;
            var windows = root.FindAll(
                TreeScope.Children,
                System.Windows.Automation.Condition.TrueCondition);

            foreach (AutomationElement window in windows)
            {
                cancellationToken.ThrowIfCancellationRequested();

                try
                {
                    if (window.Current.ProcessId != processId)
                        continue;

                    var tabs = window.FindAll(
                        TreeScope.Descendants,
                        new PropertyCondition(
                            AutomationElement.ControlTypeProperty,
                            ControlType.TabItem));

                    foreach (AutomationElement tab in tabs)
                    {
                        try
                        {
                            string actual = NormalizeTabName(tab.Current.Name);
                            if (actual.Length == 0)
                                continue;

                            if (actual == expected ||
                                actual.Contains(expected, StringComparison.OrdinalIgnoreCase) ||
                                expected.Contains(actual, StringComparison.OrdinalIgnoreCase))
                            {
                                targetTab = tab;
                                targetWindow = window;
                                break;
                            }
                        }
                        catch (Exception ex) when (IsAutomationException(ex))
                        {
                            // Вкладка могла исчезнуть во время обхода.
                        }
                    }

                    if (targetTab != null)
                        break;
                }
                catch (Exception ex) when (IsAutomationException(ex))
                {
                    continue;
                }
            }

            if (targetTab == null || targetWindow == null)
                return $"Не нашёл вкладку «{tabName}» в указанном приложении. Нажатия не было.";

            cancellationToken.ThrowIfCancellationRequested();

            // Сначала ищем настоящую кнопку закрытия внутри вкладки.
            try
            {
                var buttons = targetTab.FindAll(
                    TreeScope.Descendants,
                    new PropertyCondition(
                        AutomationElement.ControlTypeProperty,
                        ControlType.Button));

                foreach (AutomationElement button in buttons)
                {
                    try
                    {
                        string name = button.Current.Name ?? string.Empty;
                        string automationId = button.Current.AutomationId ?? string.Empty;

                        bool isCloseButton =
                            name.Contains("закры", StringComparison.OrdinalIgnoreCase) ||
                            name.Contains("close", StringComparison.OrdinalIgnoreCase) ||
                            automationId.Contains("close", StringComparison.OrdinalIgnoreCase);

                        if (!isCloseButton || !button.Current.IsEnabled)
                            continue;

                        if (button.TryGetCurrentPattern(
                            InvokePattern.Pattern,
                            out object invokeObject))
                        {
                            ((InvokePattern)invokeObject).Invoke();
                            await Task.Delay(250, cancellationToken);
                            return "Команда закрытия отправлена штатной кнопке вкладки через UI Automation.";
                        }

                        Rect closeRect = button.Current.BoundingRectangle;
                        if (!closeRect.IsEmpty && closeRect.Width > 0 && closeRect.Height > 0)
                        {
                            int closeX = (int)(closeRect.Left + closeRect.Width / 2);
                            int closeY = (int)(closeRect.Top + closeRect.Height / 2);
                            _mouse.MoveTo(closeX, closeY);
                            _mouse.Click(MouseButton.Left);
                            await Task.Delay(250, cancellationToken);
                            return $"Нажатие отправлено по кнопке закрытия вкладки ({closeX}, {closeY}).";
                        }
                    }
                    catch (Exception ex) when (IsAutomationException(ex))
                    {
                        // Проверяем следующий доступный элемент.
                    }
                }
            }
            catch (Exception ex) when (IsAutomationException(ex))
            {
                // Некоторые приложения не публикуют кнопку закрытия в дереве UIA.
            }

            // Вкладка найдена точно. Если кнопка закрытия не опубликована в UIA,
            // используем узкую область крестика у правого края ИМЕННО этой вкладки.
            Rect tabRect = targetTab.Current.BoundingRectangle;
            if (tabRect.IsEmpty || tabRect.Width < 45 || tabRect.Height < 18)
                return "Вкладка найдена, но её геометрия не позволяет безопасно определить крестик. Нажатия не было.";

            int offset = Math.Clamp((int)Math.Round(tabRect.Height * 0.55), 10, 18);
            int x = (int)Math.Round(tabRect.Right - offset);
            int y = (int)Math.Round(tabRect.Top + tabRect.Height / 2);

            cancellationToken.ThrowIfCancellationRequested();
            _mouse.MoveTo(x, y);
            _mouse.Click(MouseButton.Left);
            await Task.Delay(250, cancellationToken);

            return $"Вкладка «{tabName}» найдена через UI Automation. Щелчок отправлен в область крестика у её правого края ({x}, {y}); результат приложения нужно проверить.";
        }
        catch (Exception ex) when (IsAutomationException(ex))
        {
            return $"Не удалось закрыть вкладку «{tabName}»: {ex.Message}";
        }
    }

    private static string NormalizeTabName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;

        char[] normalized = value.ToLowerInvariant()
            .Select(ch => char.IsLetterOrDigit(ch) ? ch : ' ')
            .ToArray();

        return string.Join(" ",
            new string(normalized).Split(
                ' ',
                StringSplitOptions.RemoveEmptyEntries));
    }

    // ---------------------------------------------------------
    // НАВЕДЕНИЕ КУРСОРА
    // ---------------------------------------------------------

    public Task<string> HoverAsync(
        UIElementSearchResult target,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        AutomationElement? element = ResolveElement(target);

        if (element is null)
            return Task.FromResult("Элемент больше не найден. Выполни поиск повторно.");

        try
        {
            var info = element.Current;

            if (!info.IsEnabled)
                return Task.FromResult("Элемент найден, но он отключён.");

            if (info.IsOffscreen)
                return Task.FromResult("Элемент находится за пределами видимой области.");

            var rect = info.BoundingRectangle;

            if (rect.IsEmpty || rect.Width <= 0 || rect.Height <= 0)
                return Task.FromResult("Не удалось определить координаты элемента.");

            int x = (int)(rect.Left + rect.Width / 2);
            int y = (int)(rect.Top + rect.Height / 2);

            _mouse.MoveTo(x, y);

            return Task.FromResult(
                $"Курсор наведён на элемент «{info.Name}».\n" +
                $"Координаты: {x}, {y}");
        }
        catch (Exception ex) when (IsAutomationException(ex))
        {
            return Task.FromResult(
                $"Не удалось навести курсор: {ex.Message}");
        }
    }

    // ---------------------------------------------------------
    // НАЖАТИЕ
    // ---------------------------------------------------------

    public Task<string> ClickAsync(
        UIElementSearchResult target,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        AutomationElement? element = ResolveElement(target);

        if (element is null)
            return Task.FromResult("Элемент больше не найден.");

        try
        {
            var info = element.Current;

            if (!info.IsEnabled)
                return Task.FromResult("Нельзя нажать: элемент отключён.");

            if (info.IsOffscreen)
                return Task.FromResult("Нельзя нажать: элемент не виден.");

            // Сначала используем штатный механизм UI Automation.
            if (element.TryGetCurrentPattern(
                InvokePattern.Pattern,
                out object invokeObject))
            {
                ((InvokePattern)invokeObject).Invoke();

                return Task.FromResult(
                    $"Команда нажатия отправлена элементу «{info.Name}» через UI Automation.");
            }

            // Если InvokePattern отсутствует, используем координаты.
            var rect = info.BoundingRectangle;

            if (rect.IsEmpty || rect.Width <= 0 || rect.Height <= 0)
                return Task.FromResult("Не удалось определить координаты элемента.");

            int x = (int)(rect.Left + rect.Width / 2);
            int y = (int)(rect.Top + rect.Height / 2);

            _mouse.MoveTo(x, y);
            cancellationToken.ThrowIfCancellationRequested();
            _mouse.Click(MouseButton.Left);

            return Task.FromResult(
                $"Нажатие отправлено элементу «{info.Name}» мышью.");
        }
        catch (Exception ex) when (IsAutomationException(ex))
        {
            return Task.FromResult(
                $"Не удалось нажать элемент: {ex.Message}");
        }
    }

    // ---------------------------------------------------------
    // ПЕРЕКЛЮЧЕНИЕ CHECKBOX / TOGGLE
    // ---------------------------------------------------------

    public Task<string> ToggleAsync(
        UIElementSearchResult target,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        AutomationElement? element = ResolveElement(target);

        if (element is null)
            return Task.FromResult("Элемент больше не найден.");

        try
        {
            if (!element.Current.IsEnabled)
                return Task.FromResult("Элемент отключён.");

            if (!element.TryGetCurrentPattern(
                TogglePattern.Pattern,
                out object toggleObject))
            {
                return Task.FromResult(
                    "Элемент не поддерживает переключение через UI Automation.");
            }

            var pattern = (TogglePattern)toggleObject;

            ToggleState previousState = pattern.Current.ToggleState;

            pattern.Toggle();

            return Task.FromResult(
                $"Состояние элемента «{element.Current.Name}» изменено.\n" +
                $"Было: {previousState}.");
        }
        catch (Exception ex) when (IsAutomationException(ex))
        {
            return Task.FromResult(
                $"Ошибка переключения: {ex.Message}");
        }
    }

    // ---------------------------------------------------------
    // ВВОД ТЕКСТА
    // ---------------------------------------------------------

    public async Task<string> TypeTextAsync(
        UIElementSearchResult target,
        string text,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(text))
            return "Текст для ввода пуст.";

        cancellationToken.ThrowIfCancellationRequested();

        AutomationElement? element = ResolveElement(target);

        if (element is null)
            return "Поле ввода больше не найдено.";

        try
        {
            var info = element.Current;

            if (!info.IsEnabled)
                return "Поле ввода отключено.";

            if (info.IsOffscreen)
                return "Поле ввода не видно.";

            element.SetFocus();

            await Task.Delay(150, cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();

            // Если доступен ValuePattern, устанавливаем значение напрямую.
            if (element.TryGetCurrentPattern(
                ValuePattern.Pattern,
                out object valueObject))
            {
                var valuePattern = (ValuePattern)valueObject;

                if (!valuePattern.Current.IsReadOnly)
                {
                    valuePattern.SetValue(text);

                    return $"Текст установлен в поле «{info.Name}».";
                }
            }

            // Резервный вариант: физический ввод текста.
            await _keyboard.TypeTextAsync(
                text,
                cancellationToken: cancellationToken);

            return $"Текст введён в поле «{info.Name}».";
        }
        catch (Exception ex) when (IsAutomationException(ex))
        {
            return $"Не удалось ввести текст: {ex.Message}";
        }
    }

    // ---------------------------------------------------------
    // ДЕЙСТВИЯ ПО OCR-КООРДИНАТАМ
    // ---------------------------------------------------------

    public Task<string> HoverAtAsync(
        int x,
        int y,
        string recognizedText,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            _mouse.MoveTo(x, y);
            return Task.FromResult(
                $"Курсор наведён на область с распознанным текстом «{recognizedText}» " +
                $"по координатам {x}, {y}.");
        }
        catch (Exception ex)
        {
            return Task.FromResult($"Не удалось навести курсор на OCR-область: {ex.Message}");
        }
    }

    public Task<string> ClickAtAsync(
        int x,
        int y,
        string recognizedText,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            _mouse.MoveTo(x, y);
            cancellationToken.ThrowIfCancellationRequested();
            _mouse.Click(MouseButton.Left);

            return Task.FromResult(
                $"Щелчок мышью отправлен по OCR-области «{recognizedText}» " +
                $"в координатах {x}, {y}. Фактическое действие приложения ещё нужно проверить.");
        }
        catch (Exception ex)
        {
            return Task.FromResult($"Не удалось нажать OCR-область: {ex.Message}");
        }
    }

    // ---------------------------------------------------------
    // ПОВТОРНЫЙ ПОИСК ЭЛЕМЕНТА
    // ---------------------------------------------------------

    private static AutomationElement? ResolveElement(
        UIElementSearchResult target)
    {
        if (target is null)
            return null;

        try
        {
            AutomationElement root =
                AutomationElement.RootElement;

            AutomationElementCollection windows =
                root.FindAll(
                    TreeScope.Children,
                    System.Windows.Automation.Condition.TrueCondition);

            AutomationElement? targetWindow = null;

            foreach (AutomationElement window in windows)
            {
                try
                {
                    if (window.Current.ProcessId != target.ProcessId)
                        continue;

                    string title = window.Current.Name ?? "";

                    if (!string.Equals(
                        title,
                        target.WindowTitle,
                        StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    targetWindow = window;
                    break;
                }
                catch (Exception ex) when (IsAutomationException(ex))
                {
                    continue;
                }
            }

            if (targetWindow is null)
                return null;

            UIElementInfo original = target.Element;

            AutomationElementCollection elements =
                targetWindow.FindAll(
                    TreeScope.Descendants,
                    System.Windows.Automation.Condition.TrueCondition);

            AutomationElement? bestElement = null;
            double bestScore = double.MinValue;

            foreach (AutomationElement element in elements)
            {
                try
                {
                    var info = element.Current;

                    if (info.ProcessId != target.ProcessId)
                        continue;

                    string name = info.Name ?? "";
                    string automationId = info.AutomationId ?? "";

                    double score = 0;

                    if (!string.IsNullOrWhiteSpace(original.AutomationId))
                    {
                        if (string.Equals(
                            automationId,
                            original.AutomationId,
                            StringComparison.Ordinal))
                        {
                            score += 1000;
                        }
                    }

                    if (!string.IsNullOrWhiteSpace(original.Name) &&
                        string.Equals(
                            name,
                            original.Name,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        score += 500;
                    }

                    if (string.IsNullOrWhiteSpace(original.AutomationId) &&
                        string.IsNullOrWhiteSpace(original.Name))
                    {
                        continue;
                    }

                    var rect = info.BoundingRectangle;

                    if (!rect.IsEmpty && rect.Width > 0 && rect.Height > 0)
                    {
                        double centerX = rect.Left + rect.Width / 2;
                        double centerY = rect.Top + rect.Height / 2;

                        double originalX = original.X + original.Width / 2;
                        double originalY = original.Y + original.Height / 2;

                        double distance = Math.Sqrt(
                            Math.Pow(centerX - originalX, 2) +
                            Math.Pow(centerY - originalY, 2));

                        score += Math.Max(0, 100 - distance / 10);
                    }

                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestElement = element;
                    }
                }
                catch (Exception ex) when (IsAutomationException(ex))
                {
                    continue;
                }
            }

            // Не используем сомнительное совпадение.
            return bestScore >= 100 ? bestElement : null;
        }
        catch (Exception ex) when (IsAutomationException(ex))
        {
            return null;
        }
    }

    private static bool IsAutomationException(Exception ex)
    {
        return ex is ElementNotAvailableException
            or InvalidOperationException
            or System.Runtime.InteropServices.COMException
            or UnauthorizedAccessException;
    }
}
